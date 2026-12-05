using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;

namespace P2PNet.Server.Tests;

/// <summary>
/// 테스트용 서버. 고정 App Key/서명 키와 넉넉한 rate limit을 기본값으로 씁니다.
/// 필요한 설정은 생성자 인자로 덮어씁니다.
/// </summary>
public class TestServerFactory : WebApplicationFactory<Program>
{
    public const string AppKey = "test-app-key";
    public const string SigningKey = "test-signing-key-0123456789abcdef-0123456789";

    private readonly Dictionary<string, string?> _settings = new()
    {
        ["Auth:AppKeys:0"] = AppKey,
        ["Auth:JwtSigningKey"] = SigningKey,
        ["RateLimits:Auth:PermitLimit"] = "1000",
        ["RateLimits:Player:PermitLimit"] = "1000",
        ["RateLimits:RoomJoin:PermitLimit"] = "1000",
        // 테스트 클래스가 병렬로 서버를 띄우므로 UDP는 빈 포트를 씁니다.
        ["Udp:Port"] = "0",
    };

    private readonly string _environment;

    public TestServerFactory() : this("Development") { }

    // xUnit class fixture는 public 생성자가 하나여야 하므로 설정을 받는 생성자는 internal입니다.
    internal TestServerFactory(string environment, IDictionary<string, string?>? overrides = null)
    {
        _environment = environment;
        if (overrides != null)
            foreach (var pair in overrides) _settings[pair.Key] = pair.Value;
    }

    protected override void ConfigureWebHost(IWebHostBuilder builder)
    {
        builder.UseEnvironment(_environment);
        foreach (var pair in _settings) builder.UseSetting(pair.Key, pair.Value);
    }
}
