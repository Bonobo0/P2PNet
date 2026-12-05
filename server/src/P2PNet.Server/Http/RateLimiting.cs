using System.Globalization;
using System.Threading.RateLimiting;
using Microsoft.AspNetCore.RateLimiting;
using Microsoft.Extensions.Options;
using Microsoft.IdentityModel.JsonWebTokens;

namespace P2PNet.Server.Http;

/// <summary>HTTP rate limit 설정. 섹션 이름은 "RateLimits"입니다.</summary>
public sealed class RateLimitOptions
{
    public const string SectionName = "RateLimits";

    /// <summary>인증 엔드포인트: IP별 제한.</summary>
    public WindowLimit Auth { get; set; } = new() { PermitLimit = 10, WindowSeconds = 10 };

    /// <summary>로그인 후 엔드포인트: 계정별 제한.</summary>
    public WindowLimit Player { get; set; } = new() { PermitLimit = 30, WindowSeconds = 10 };

    /// <summary>룸 코드 참가(/v1/rooms/join): IP별 제한. 계정별 제한(Player)과 함께 적용됩니다.</summary>
    public WindowLimit RoomJoin { get; set; } = new() { PermitLimit = 20, WindowSeconds = 60 };

    public sealed class WindowLimit
    {
        public int PermitLimit { get; set; }
        public int WindowSeconds { get; set; }
    }
}

public static class RateLimiting
{
    public const string AuthPolicy = "auth";
    public const string PlayerPolicy = "player";

    public static IServiceCollection AddP2PNetRateLimiting(this IServiceCollection services, IConfiguration configuration)
    {
        services.Configure<RateLimitOptions>(configuration.GetSection(RateLimitOptions.SectionName));
        services.AddRateLimiter(options =>
        {
            options.RejectionStatusCode = StatusCodes.Status429TooManyRequests;
            options.OnRejected = async (context, cancellationToken) =>
            {
                var response = context.HttpContext.Response;
                if (context.Lease.TryGetMetadata(MetadataName.RetryAfter, out TimeSpan retryAfter))
                    response.Headers.RetryAfter = ((int)Math.Ceiling(retryAfter.TotalSeconds)).ToString(CultureInfo.InvariantCulture);
                await response.WriteAsJsonAsync(new ApiError("rate_limited", "too many requests"), cancellationToken);
            };

            options.AddPolicy(AuthPolicy, context => Window(context, "ip:" + ClientAddress(context), o => o.Auth));
            options.AddPolicy(PlayerPolicy, context =>
            {
                string? account = context.User.FindFirst(JwtRegisteredClaimNames.Sub)?.Value;
                string key = account is null ? "ip:" + ClientAddress(context) : "acct:" + account;
                return Window(context, key, o => o.Player);
            });

            // 엔드포인트 정책은 하나만 적용되므로, IP별 참가 제한은 계정별 정책과 따로 전역 limiter로 겁니다.
            // 게스트 계정을 여러 개 만들어 계정별 제한을 피하는 비밀번호 추측을 막습니다.
            options.GlobalLimiter = PartitionedRateLimiter.Create<HttpContext, string>(context =>
                context.GetEndpoint()?.Metadata.GetMetadata<RoomJoinIpLimitMetadata>() is null
                    ? RateLimitPartition.GetNoLimiter("none")
                    : Window(context, "join-ip:" + ClientAddress(context), o => o.RoomJoin));
        });
        return services;
    }

    /// <summary>엔드포인트에 IP별 룸 참가 제한(RateLimits:RoomJoin)을 겁니다.</summary>
    public static TBuilder RequireRoomJoinIpRateLimiting<TBuilder>(this TBuilder builder) where TBuilder : IEndpointConventionBuilder =>
        builder.WithMetadata(RoomJoinIpLimitMetadata.Instance);

    private sealed class RoomJoinIpLimitMetadata
    {
        public static readonly RoomJoinIpLimitMetadata Instance = new();
    }

    private static string ClientAddress(HttpContext context) => context.Connection.RemoteIpAddress?.ToString() ?? "unknown";

    private static RateLimitPartition<string> Window(HttpContext context, string key, Func<RateLimitOptions, RateLimitOptions.WindowLimit> select)
    {
        var limit = select(context.RequestServices.GetRequiredService<IOptions<RateLimitOptions>>().Value);
        return RateLimitPartition.GetFixedWindowLimiter(key, _ => new FixedWindowRateLimiterOptions
        {
            PermitLimit = Math.Max(1, limit.PermitLimit),
            Window = TimeSpan.FromSeconds(Math.Max(1, limit.WindowSeconds)),
            QueueLimit = 0,
            AutoReplenishment = true,
        });
    }
}
