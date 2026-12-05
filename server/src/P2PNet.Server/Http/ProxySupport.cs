using System.Net;
using Microsoft.AspNetCore.HttpOverrides;

namespace P2PNet.Server.Http;

/// <summary>
/// 리버스 프록시(TLS 종료, 로드밸런서) 설정. 섹션 이름은 "Proxy"입니다.
/// 켜면 믿을 수 있는 프록시에서 온 요청의 X-Forwarded-For/Proto/Host를 적용합니다. 그러면 IP별 rate limit이 실제 클라이언트 IP 기준이 되고,
/// Udp:PublicHost를 비워 둔 경우 참가 티켓의 UDP 호스트가 클라이언트가 접속한 호스트 이름이 됩니다.
/// 믿을 주소 목록에 없는 곳에서 온 헤더는 무시합니다(헤더 위조로 rate limit을 피하지 못하게).
/// </summary>
public sealed class ProxyOptions
{
    public const string SectionName = "Proxy";

    public bool TrustForwardedHeaders { get; set; }

    /// <summary>믿을 프록시 IP (예: 10.0.0.5). loopback은 기본으로 믿습니다.</summary>
    public List<string> KnownProxies { get; set; } = [];

    /// <summary>믿을 프록시 네트워크 CIDR (예: Docker 브리지 172.16.0.0/12).</summary>
    public List<string> KnownNetworks { get; set; } = [];

    /// <summary>X-Forwarded-For에서 뒤에서부터 처리할 프록시 단계 수. 프록시를 여러 개 거치면 늘립니다.</summary>
    public int ForwardLimit { get; set; } = 1;
}

public static class ProxySupport
{
    public static IServiceCollection AddP2PNetProxySupport(this IServiceCollection services, IConfiguration configuration)
    {
        var options = configuration.GetSection(ProxyOptions.SectionName).Get<ProxyOptions>() ?? new ProxyOptions();
        services.AddSingleton(options);
        if (!options.TrustForwardedHeaders) return services;

        // 잘못된 주소는 기동 시점에 실패시킵니다(조용히 무시하면 rate limit이 프록시 IP 기준으로 돌아감).
        var proxies = options.KnownProxies.Select(value => IPAddress.TryParse(value, out var address)
            ? address
            : throw new InvalidOperationException($"Proxy:KnownProxies has an invalid IP address '{value}'")).ToList();
        var networks = options.KnownNetworks.Select(value => System.Net.IPNetwork.TryParse(value, out var network)
            ? network
            : throw new InvalidOperationException($"Proxy:KnownNetworks has an invalid CIDR '{value}'")).ToList();

        services.Configure<ForwardedHeadersOptions>(forwarded =>
        {
            forwarded.ForwardedHeaders = ForwardedHeaders.XForwardedFor | ForwardedHeaders.XForwardedProto | ForwardedHeaders.XForwardedHost;
            forwarded.ForwardLimit = Math.Max(1, options.ForwardLimit);
            foreach (var proxy in proxies) forwarded.KnownProxies.Add(proxy);
            foreach (var network in networks) forwarded.KnownIPNetworks.Add(network);
        });
        return services;
    }

    /// <summary>파이프라인 맨 앞에 둡니다(rate limit과 인증보다 먼저 클라이언트 IP를 바꿔야 함).</summary>
    public static WebApplication UseP2PNetProxySupport(this WebApplication app)
    {
        var options = app.Services.GetRequiredService<ProxyOptions>();
        if (!options.TrustForwardedHeaders) return app;
        app.UseForwardedHeaders();
        app.Logger.LogInformation("Trusting forwarded headers from loopback, {Proxies} proxies and {Networks} networks",
            options.KnownProxies.Count, options.KnownNetworks.Count);
        return app;
    }
}
