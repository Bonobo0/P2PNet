namespace P2PNet.Server.Auth;

/// <summary>
/// POST /v1/auth/{provider} 요청 본문. provider마다 쓰는 필드가 다릅니다.
/// 게스트: AppKey + DeviceId (+ DisplayName). 외부 provider: AppKey + Token (+ DisplayName).
/// </summary>
public sealed record AuthRequest(string? AppKey, string? DeviceId, string? DisplayName, string? Token);

/// <summary>인증된 계정. AccountId는 provider 안에서 안정적이어야 합니다.</summary>
public sealed record AuthIdentity(string AccountId, string DisplayName, string Provider);

/// <summary>provider 인증 결과. 실패하면 Error 코드와 메시지를 채웁니다.</summary>
public sealed record AuthResult(AuthIdentity? Identity, string? Error, string? Message)
{
    public bool Succeeded => Identity is not null;

    public static AuthResult Success(AuthIdentity identity) => new(identity, null, null);

    /// <summary>입력 형식 오류 (HTTP 400).</summary>
    public static AuthResult Invalid(string message) => new(null, "invalid_request", message);

    /// <summary>자격 증명 거부 (HTTP 401).</summary>
    public static AuthResult Rejected(string message) => new(null, "invalid_credentials", message);
}

/// <summary>
/// 인증 확장 포인트. 외부 인증(Steam, Firebase, 자체 서버 등)은 이 인터페이스를 구현해 DI에 등록하면
/// POST /v1/auth/{Name} 으로 노출됩니다. 검증에 성공하면 서버가 P2PNet JWT를 발급합니다.
/// </summary>
public interface IAuthProvider
{
    /// <summary>URL에 쓰이는 provider 이름 (소문자, 예: "guest").</summary>
    string Name { get; }

    Task<AuthResult> AuthenticateAsync(AuthRequest request, CancellationToken cancellationToken);
}
