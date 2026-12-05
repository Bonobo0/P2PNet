using System.Security.Cryptography;
using System.Text;

namespace P2PNet.Server.Auth;

/// <summary>
/// 게스트 인증. 클라이언트가 처음 실행할 때 만든 랜덤 deviceId(128비트 이상 권장)를 저장해 두고 계속 쓰면
/// 같은 계정을 받습니다. deviceId는 계정의 자격 증명 역할을 하므로 클라이언트 밖으로 노출하면 안 됩니다.
/// </summary>
public sealed class GuestAuthProvider(AppKeyValidator appKeys) : IAuthProvider
{
    public const int MinDeviceIdLength = 16;
    public const int MaxDeviceIdLength = 128;

    public string Name => "guest";

    public Task<AuthResult> AuthenticateAsync(AuthRequest request, CancellationToken cancellationToken)
    {
        if (string.IsNullOrEmpty(request.AppKey))
            return Task.FromResult(AuthResult.Invalid("appKey is required"));
        string? deviceId = request.DeviceId;
        if (string.IsNullOrEmpty(deviceId) || deviceId.Length < MinDeviceIdLength || deviceId.Length > MaxDeviceIdLength)
            return Task.FromResult(AuthResult.Invalid($"deviceId must be {MinDeviceIdLength}-{MaxDeviceIdLength} characters"));
        if (deviceId.Any(char.IsControl))
            return Task.FromResult(AuthResult.Invalid("deviceId contains control characters"));
        if (!appKeys.IsValid(request.AppKey))
            return Task.FromResult(AuthResult.Rejected("unknown appKey"));

        string accountId = CreateAccountId(request.AppKey, deviceId);
        string displayName = DisplayNames.Sanitize(request.DisplayName) ?? $"Guest-{accountId.Substring(6, 4)}";
        return Task.FromResult(AuthResult.Success(new AuthIdentity(accountId, displayName, Name)));
    }

    /// <summary>accountId = "guest_" + base64url(SHA-256("p2pnet-guest:" + appKey + ":" + deviceId))[..22].</summary>
    public static string CreateAccountId(string appKey, string deviceId)
    {
        byte[] hash = SHA256.HashData(Encoding.UTF8.GetBytes($"p2pnet-guest:{appKey}:{deviceId}"));
        string encoded = Convert.ToBase64String(hash).TrimEnd('=').Replace('+', '-').Replace('/', '_');
        return "guest_" + encoded[..22];
    }
}

/// <summary>표시 이름 정리 규칙. 공백을 다듬고 제어 문자를 막고 길이를 제한합니다.</summary>
public static class DisplayNames
{
    public const int MaxLength = 32;

    /// <summary>정리된 이름을 반환합니다. 비어 있거나 쓸 수 없으면 null.</summary>
    public static string? Sanitize(string? name)
    {
        if (string.IsNullOrWhiteSpace(name)) return null;
        var builder = new StringBuilder(name.Length);
        foreach (char c in name.Trim())
        {
            if (char.IsControl(c)) continue;
            builder.Append(c);
        }
        string result = builder.ToString().Trim();
        if (result.Length == 0) return null;
        if (result.Length > MaxLength) result = result[..MaxLength];
        // 잘린 위치가 서로게이트 쌍 가운데면 앞쪽 반을 버립니다.
        if (char.IsHighSurrogate(result[^1])) result = result[..^1];
        return result;
    }
}
