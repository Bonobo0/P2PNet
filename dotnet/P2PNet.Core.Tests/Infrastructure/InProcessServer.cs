using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;

namespace P2PNet.Core.Tests.Infrastructure;

/// <summary>
/// Core 통합 테스트용 인프로세스 서버. REST는 TestServer로, UDP는 실제 loopback 소켓(빈 포트)으로 동작합니다.
/// </summary>
public class InProcessServer : WebApplicationFactory<Program>
{
    public const string AppKey = "core-test-app-key";
    public const string SigningKey = "core-test-signing-key-0123456789abcdef-0123";

    private readonly Dictionary<string, string> _settings = new()
    {
        ["Auth:AppKeys:0"] = AppKey,
        ["Auth:JwtSigningKey"] = SigningKey,
        ["RateLimits:Auth:PermitLimit"] = "10000",
        ["RateLimits:Player:PermitLimit"] = "10000",
        ["RateLimits:RoomJoin:PermitLimit"] = "10000",
        ["Rooms:PasswordIterations"] = "1000",
        ["Udp:Port"] = "0",
        ["Udp:PublicHost"] = "127.0.0.1",
        ["Udp:DisconnectTimeoutMs"] = "2000",
    };

    public InProcessServer() { }

    internal InProcessServer(IDictionary<string, string> overrides)
    {
        foreach (var pair in overrides) _settings[pair.Key] = pair.Value;
    }

    protected override void ConfigureWebHost(IWebHostBuilder builder)
    {
        builder.UseEnvironment("Development");
        foreach (var pair in _settings) builder.UseSetting(pair.Key, pair.Value);
    }

    /// <summary>TestServer로 가는 HttpClient를 쓰는 LobbyClient.</summary>
    public LobbyClient CreateLobby() => new("http://localhost", new HttpClientTransport(CreateClient(), ownsClient: true));

    public async Task<LobbyClient> LoginAsync(string deviceId, string displayName)
    {
        var lobby = CreateLobby();
        await lobby.LoginGuestAsync(AppKey, deviceId, displayName);
        return lobby;
    }
}
