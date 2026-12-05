namespace P2PNet.Server.Auth;

/// <summary>인증 설정. 섹션 이름은 "Auth"입니다. 환경변수로는 Auth__JwtSigningKey 형식으로 지정합니다.</summary>
public sealed class AuthOptions
{
    public const string SectionName = "Auth";

    /// <summary>게스트 인증에 쓰는 App Key 목록. 클라이언트 빌드에 들어가므로 비밀값이 아니라 앱 식별자입니다.</summary>
    public List<string> AppKeys { get; set; } = [];

    /// <summary>JWT HS256 서명 키. UTF-8 기준 32바이트 이상이어야 합니다. Production에서는 필수입니다.</summary>
    public string? JwtSigningKey { get; set; }

    public string Issuer { get; set; } = "p2pnet";
    public string Audience { get; set; } = "p2pnet-clients";

    /// <summary>발급하는 액세스 토큰의 수명(분).</summary>
    public int TokenLifetimeMinutes { get; set; } = 60;

    public const int MinSigningKeyBytes = 32;
}
