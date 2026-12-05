using System.Security.Claims;
using System.Security.Cryptography;
using System.Text;
using Microsoft.Extensions.Options;
using Microsoft.IdentityModel.JsonWebTokens;
using Microsoft.IdentityModel.Tokens;

namespace P2PNet.Server.Auth;

/// <summary>
/// JWT 서명 키를 결정합니다. 설정에 키가 있으면 그 키를 쓰고, 없으면 Development에서만 임시 키를 만듭니다.
/// </summary>
public sealed class SigningKeyProvider
{
    public SymmetricSecurityKey Key { get; }
    public bool IsEphemeral { get; }

    public SigningKeyProvider(IOptions<AuthOptions> options, IHostEnvironment environment, ILogger<SigningKeyProvider> logger)
    {
        string? configured = options.Value.JwtSigningKey;
        if (!string.IsNullOrEmpty(configured))
        {
            byte[] bytes = Encoding.UTF8.GetBytes(configured);
            if (bytes.Length < AuthOptions.MinSigningKeyBytes)
                throw new InvalidOperationException($"Auth:JwtSigningKey must be at least {AuthOptions.MinSigningKeyBytes} bytes");
            Key = new SymmetricSecurityKey(bytes);
            return;
        }

        if (!environment.IsDevelopment())
            throw new InvalidOperationException("Auth:JwtSigningKey is required outside Development (set env Auth__JwtSigningKey)");

        logger.LogWarning("Auth:JwtSigningKey is not set; using an ephemeral development key. Tokens become invalid on restart.");
        Key = new SymmetricSecurityKey(RandomNumberGenerator.GetBytes(64));
        IsEphemeral = true;
    }
}

/// <summary>P2PNet 액세스 토큰(HS256 JWT)을 발급합니다.</summary>
public sealed class TokenService(SigningKeyProvider keys, IOptions<AuthOptions> options, TimeProvider time)
{
    public const string ProviderClaim = "idp";

    private readonly JsonWebTokenHandler _handler = new();

    public IssuedToken Issue(AuthIdentity identity)
    {
        var opts = options.Value;
        DateTime now = time.GetUtcNow().UtcDateTime;
        DateTime expires = now.AddMinutes(opts.TokenLifetimeMinutes);
        var descriptor = new SecurityTokenDescriptor
        {
            Issuer = opts.Issuer,
            Audience = opts.Audience,
            IssuedAt = now,
            NotBefore = now,
            Expires = expires,
            Subject = new ClaimsIdentity(
            [
                new Claim(JwtRegisteredClaimNames.Sub, identity.AccountId),
                new Claim(JwtRegisteredClaimNames.Name, identity.DisplayName),
                new Claim(ProviderClaim, identity.Provider),
                new Claim(JwtRegisteredClaimNames.Jti, Guid.NewGuid().ToString("N")),
            ]),
            SigningCredentials = new SigningCredentials(keys.Key, SecurityAlgorithms.HmacSha256),
        };
        return new IssuedToken(_handler.CreateToken(descriptor), (int)(expires - now).TotalSeconds);
    }

    public TokenValidationParameters CreateValidationParameters() => new()
    {
        ValidateIssuer = true,
        ValidIssuer = options.Value.Issuer,
        ValidateAudience = true,
        ValidAudience = options.Value.Audience,
        ValidateIssuerSigningKey = true,
        IssuerSigningKey = keys.Key,
        ValidAlgorithms = [SecurityAlgorithms.HmacSha256],
        ValidateLifetime = true,
        ClockSkew = TimeSpan.FromSeconds(30),
        NameClaimType = JwtRegisteredClaimNames.Name,
    };
}

public sealed record IssuedToken(string AccessToken, int ExpiresInSeconds);
