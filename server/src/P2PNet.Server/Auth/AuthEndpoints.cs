using System.Security.Claims;
using Microsoft.IdentityModel.JsonWebTokens;
using P2PNet.Server.Http;

namespace P2PNet.Server.Auth;

public sealed record AuthResponse(string AccessToken, string TokenType, int ExpiresIn, string AccountId, string DisplayName);

public sealed record MeResponse(string AccountId, string DisplayName, string Provider);

/// <summary>토큰 클레임에서 계정 정보를 꺼내는 도우미.</summary>
public static class PlayerClaims
{
    public static string AccountId(this ClaimsPrincipal user) =>
        user.FindFirst(JwtRegisteredClaimNames.Sub)?.Value ?? throw new InvalidOperationException("missing sub claim");

    public static string DisplayName(this ClaimsPrincipal user) =>
        user.FindFirst(JwtRegisteredClaimNames.Name)?.Value ?? "Player";

    public static string Provider(this ClaimsPrincipal user) =>
        user.FindFirst(TokenService.ProviderClaim)?.Value ?? "unknown";
}

public static class AuthEndpoints
{
    public static IEndpointRouteBuilder MapAuthEndpoints(this IEndpointRouteBuilder app)
    {
        app.MapPost("/v1/auth/{provider}", async (string provider, AuthRequest? body, IEnumerable<IAuthProvider> providers,
                TokenService tokens, CancellationToken cancellationToken) =>
            {
                var selected = providers.FirstOrDefault(p => string.Equals(p.Name, provider, StringComparison.OrdinalIgnoreCase));
                if (selected is null) return ApiError.NotFound("unknown_provider", $"auth provider '{provider}' is not configured");
                if (body is null) return ApiError.BadRequest("request body is required");

                var result = await selected.AuthenticateAsync(body, cancellationToken);
                if (!result.Succeeded)
                {
                    return result.Error == "invalid_credentials"
                        ? ApiError.Unauthorized(result.Error, result.Message ?? "authentication failed")
                        : ApiError.BadRequest(result.Message ?? "invalid request");
                }

                var identity = result.Identity!;
                var token = tokens.Issue(identity);
                return Results.Ok(new AuthResponse(token.AccessToken, "Bearer", token.ExpiresInSeconds, identity.AccountId, identity.DisplayName));
            })
            .RequireRateLimiting(RateLimiting.AuthPolicy);

        app.MapGet("/v1/me", (ClaimsPrincipal user) => Results.Ok(new MeResponse(user.AccountId(), user.DisplayName(), user.Provider())))
            .RequireAuthorization()
            .RequireRateLimiting(RateLimiting.PlayerPolicy);

        return app;
    }
}
