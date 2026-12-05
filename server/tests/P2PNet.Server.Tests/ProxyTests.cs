using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.Extensions.DependencyInjection;

namespace P2PNet.Server.Tests;

/// <summary>리버스 프록시 뒤 동작: 믿을 수 있는 프록시의 X-Forwarded-* 만 적용되는지.</summary>
public class ProxyTests
{
    /// <summary>테스트 서버의 연결 원격 주소를 정합니다(실제 프록시가 보내는 연결을 흉내).</summary>
    private sealed class RemoteAddressFilter(IPAddress address) : IStartupFilter
    {
        public Action<IApplicationBuilder> Configure(Action<IApplicationBuilder> next) => app =>
        {
            app.Use((context, nextMiddleware) =>
            {
                context.Connection.RemoteIpAddress = address;
                return nextMiddleware(context);
            });
            next(app);
        };
    }

    private static WebApplicationFactoryHandle Create(string remote, IDictionary<string, string?> settings)
    {
        var all = new Dictionary<string, string?>(settings)
        {
            ["RateLimits:Auth:PermitLimit"] = "2",
            ["RateLimits:Auth:WindowSeconds"] = "60",
        };
        var factory = new TestServerFactory("Development", all);
        var configured = factory.WithWebHostBuilder(builder =>
            builder.ConfigureServices(services => services.AddSingleton<IStartupFilter>(new RemoteAddressFilter(IPAddress.Parse(remote)))));
        return new WebApplicationFactoryHandle(factory, configured.CreateClient());
    }

    private sealed class WebApplicationFactoryHandle(TestServerFactory factory, HttpClient client) : IAsyncDisposable
    {
        public HttpClient Client { get; } = client;

        public async ValueTask DisposeAsync()
        {
            Client.Dispose();
            await factory.DisposeAsync();
        }
    }

    private static async Task<HttpStatusCode> Login(HttpClient client, string forwardedFor)
    {
        using var request = new HttpRequestMessage(HttpMethod.Post, "/v1/auth/guest")
        {
            Content = JsonContent.Create(new { appKey = TestServerFactory.AppKey, deviceId = "proxy-device-0123456789" }),
        };
        request.Headers.Add("X-Forwarded-For", forwardedFor);
        using var response = await client.SendAsync(request);
        return response.StatusCode;
    }

    private static readonly Dictionary<string, string?> Trusted = new()
    {
        ["Proxy:TrustForwardedHeaders"] = "true",
        ["Proxy:KnownProxies:0"] = "10.0.0.5",
    };

    [Fact]
    public async Task TrustedProxy_RateLimitsPerForwardedClientIp()
    {
        await using var server = Create("10.0.0.5", Trusted);
        Assert.Equal(HttpStatusCode.OK, await Login(server.Client, "203.0.113.1"));
        Assert.Equal(HttpStatusCode.OK, await Login(server.Client, "203.0.113.1"));
        Assert.Equal(HttpStatusCode.TooManyRequests, await Login(server.Client, "203.0.113.1"));
        // 다른 클라이언트는 자기 몫이 따로 있습니다(프록시 IP 하나로 묶이지 않음).
        Assert.Equal(HttpStatusCode.OK, await Login(server.Client, "203.0.113.2"));
    }

    [Fact]
    public async Task UntrustedSender_ForwardedHeaderIsIgnored()
    {
        // 목록에 없는 주소가 보낸 X-Forwarded-For는 무시 → 헤더를 바꿔도 같은 IP로 제한됩니다.
        await using var server = Create("10.0.0.9", Trusted);
        Assert.Equal(HttpStatusCode.OK, await Login(server.Client, "203.0.113.1"));
        Assert.Equal(HttpStatusCode.OK, await Login(server.Client, "203.0.113.2"));
        Assert.Equal(HttpStatusCode.TooManyRequests, await Login(server.Client, "203.0.113.3"));
    }

    [Fact]
    public async Task Disabled_ByDefault_ForwardedHeaderIsIgnored()
    {
        await using var server = Create("10.0.0.5", new Dictionary<string, string?>());
        Assert.Equal(HttpStatusCode.OK, await Login(server.Client, "203.0.113.1"));
        Assert.Equal(HttpStatusCode.OK, await Login(server.Client, "203.0.113.2"));
        Assert.Equal(HttpStatusCode.TooManyRequests, await Login(server.Client, "203.0.113.3"));
    }

    [Fact]
    public async Task TrustedNetwork_ForwardedHost_BecomesUdpHostInJoinTicket()
    {
        await using var server = Create("172.18.0.3", new Dictionary<string, string?>
        {
            ["Proxy:TrustForwardedHeaders"] = "true",
            ["Proxy:KnownNetworks:0"] = "172.16.0.0/12",
        });
        using var login = new HttpRequestMessage(HttpMethod.Post, "/v1/auth/guest")
        {
            Content = JsonContent.Create(new { appKey = TestServerFactory.AppKey, deviceId = "proxy-host-device-0123" }),
        };
        using var loginResponse = await server.Client.SendAsync(login);
        loginResponse.EnsureSuccessStatusCode();
        string token = JsonDocument.Parse(await loginResponse.Content.ReadAsStringAsync()).RootElement.GetProperty("accessToken").GetString()!;

        using var create = new HttpRequestMessage(HttpMethod.Post, "/v1/rooms") { Content = JsonContent.Create(new { name = "behind proxy" }) };
        create.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
        create.Headers.Add("X-Forwarded-Host", "play.example.com");
        create.Headers.Add("X-Forwarded-Proto", "https");
        create.Headers.Add("X-Forwarded-For", "198.51.100.20");
        using var response = await server.Client.SendAsync(create);
        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        var udp = JsonDocument.Parse(await response.Content.ReadAsStringAsync()).RootElement.GetProperty("udp");
        Assert.Equal("play.example.com", udp.GetProperty("host").GetString());
    }

    [Theory]
    [InlineData("Proxy:KnownProxies:0", "not-an-ip")]
    [InlineData("Proxy:KnownNetworks:0", "10.0.0.0/99")]
    public void InvalidProxyConfig_FailsAtStartup(string key, string value)
    {
        using var factory = new TestServerFactory("Development", new Dictionary<string, string?>
        {
            ["Proxy:TrustForwardedHeaders"] = "true",
            [key] = value,
        });
        var error = Assert.ThrowsAny<Exception>(() => factory.CreateClient());
        Assert.Contains(key.Split(':')[1], error.ToString());
    }
}
