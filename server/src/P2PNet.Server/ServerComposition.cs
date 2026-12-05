using Microsoft.AspNetCore.Authentication.JwtBearer;
using P2PNet.Server.Auth;
using P2PNet.Server.Http;
using P2PNet.Server.Rooms;
using P2PNet.Server.Udp;

namespace P2PNet.Server;

/// <summary>서비스 등록과 엔드포인트 매핑. Program.cs와 테스트가 같은 구성을 씁니다.</summary>
public static class ServerComposition
{
    public static WebApplicationBuilder AddP2PNetServer(this WebApplicationBuilder builder)
    {
        var services = builder.Services;
        services.AddSingleton(TimeProvider.System);

        services.Configure<AuthOptions>(builder.Configuration.GetSection(AuthOptions.SectionName));
        services.AddSingleton<SigningKeyProvider>();
        services.AddSingleton<TokenService>();
        services.AddSingleton<AppKeyValidator>();
        services.AddSingleton<IAuthProvider, GuestAuthProvider>();

        services.AddAuthentication(JwtBearerDefaults.AuthenticationScheme).AddJwtBearer();
        services.AddOptions<JwtBearerOptions>(JwtBearerDefaults.AuthenticationScheme)
            .Configure<TokenService>((options, tokens) =>
            {
                options.MapInboundClaims = false;
                options.TokenValidationParameters = tokens.CreateValidationParameters();
            });
        services.AddAuthorization();
        services.AddP2PNetProxySupport(builder.Configuration);
        services.AddP2PNetRateLimiting(builder.Configuration);

        services.Configure<RoomOptions>(builder.Configuration.GetSection(RoomOptions.SectionName));
        services.Configure<UdpOptions>(builder.Configuration.GetSection(UdpOptions.SectionName));
        services.AddSingleton<IRoomCodeGenerator, RandomRoomCodeGenerator>();
        services.AddSingleton<RoomManager>();
        services.AddSingleton<UdpEndpointInfo>();
        services.AddHostedService<RoomJanitor>();
        services.AddSingleton<UdpServer>();
        services.AddHostedService(sp => sp.GetRequiredService<UdpServer>());
        return builder;
    }

    public static WebApplication UseP2PNetServer(this WebApplication app)
    {
        // 서명 키 검증을 기동 시점에 강제합니다(Production에서 키가 없으면 여기서 실패).
        var keys = app.Services.GetRequiredService<SigningKeyProvider>();
        var appKeys = app.Services.GetRequiredService<AppKeyValidator>();
        if (!appKeys.HasKeys)
            app.Logger.LogWarning("Auth:AppKeys is empty; guest authentication will reject every request.");
        if (keys.IsEphemeral)
            app.Logger.LogInformation("Using ephemeral JWT signing key (Development).");

        app.UseP2PNetProxySupport(); // 클라이언트 IP/호스트를 먼저 바로잡습니다.
        app.UseAuthentication();
        app.UseAuthorization();
        app.UseRateLimiter();

        app.MapGet("/healthz", () => Results.Ok(new { status = "ok", protocol = ProtocolInfo.Version }));
        app.MapAuthEndpoints();
        app.MapRoomEndpoints();
        return app;
    }
}
