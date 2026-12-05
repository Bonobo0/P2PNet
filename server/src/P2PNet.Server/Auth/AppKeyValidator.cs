using System.Security.Cryptography;
using System.Text;
using Microsoft.Extensions.Options;

namespace P2PNet.Server.Auth;

/// <summary>App Key를 상수 시간으로 비교합니다. 비교 전에 SHA-256으로 길이를 맞춥니다.</summary>
public sealed class AppKeyValidator
{
    private readonly byte[][] _keyHashes;

    public AppKeyValidator(IOptions<AuthOptions> options)
    {
        _keyHashes = options.Value.AppKeys
            .Where(k => !string.IsNullOrWhiteSpace(k))
            .Select(k => SHA256.HashData(Encoding.UTF8.GetBytes(k)))
            .ToArray();
    }

    public bool HasKeys => _keyHashes.Length > 0;

    public bool IsValid(string? appKey)
    {
        if (string.IsNullOrEmpty(appKey) || appKey.Length > 256) return false;
        byte[] candidate = SHA256.HashData(Encoding.UTF8.GetBytes(appKey));
        bool match = false;
        foreach (var hash in _keyHashes)
            match |= CryptographicOperations.FixedTimeEquals(candidate, hash);
        return match;
    }
}
