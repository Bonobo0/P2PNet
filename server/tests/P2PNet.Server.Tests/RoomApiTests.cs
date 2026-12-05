using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using P2PNet.Server.Auth;

namespace P2PNet.Server.Tests;

public class RoomApiTests(TestServerFactory factory) : IClassFixture<TestServerFactory>
{
    private async Task<HttpClient> LoggedInClient(string deviceId, string name)
    {
        var client = factory.CreateClient();
        var response = await client.PostAsJsonAsync("/v1/auth/guest", new { appKey = TestServerFactory.AppKey, deviceId, displayName = name });
        response.EnsureSuccessStatusCode();
        var auth = (await response.Content.ReadFromJsonAsync<AuthResponse>())!;
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", auth.AccessToken);
        return client;
    }

    private static async Task<JsonElement> Json(HttpResponseMessage response) =>
        JsonDocument.Parse(await response.Content.ReadAsStringAsync()).RootElement;

    [Fact]
    public async Task RoomEndpoints_RequireAuth()
    {
        using var client = factory.CreateClient();
        Assert.Equal(HttpStatusCode.Unauthorized, (await client.GetAsync("/v1/rooms")).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await client.PostAsJsonAsync("/v1/rooms", new { })).StatusCode);
    }

    [Fact]
    public async Task Create_List_JoinByCode_Flow()
    {
        using var host = await LoggedInClient("api-host-device-000001", "Host");
        var create = await host.PostAsJsonAsync("/v1/rooms", new { name = "API 파티", maxPlayers = 4, metadata = new { mode = "api-flow" } });
        Assert.Equal(HttpStatusCode.Created, create.StatusCode);
        var created = await Json(create);
        string code = created.GetProperty("room").GetProperty("code").GetString()!;
        Assert.Equal("API 파티", created.GetProperty("room").GetProperty("name").GetString());
        Assert.Equal(4, created.GetProperty("room").GetProperty("maxPlayers").GetInt32());
        Assert.False(string.IsNullOrEmpty(created.GetProperty("joinTicket").GetString()));
        Assert.InRange(created.GetProperty("expiresIn").GetInt32(), 1, 30);
        Assert.True(created.GetProperty("udp").GetProperty("port").GetInt32() > 0);
        Assert.Equal("localhost", created.GetProperty("udp").GetProperty("host").GetString());

        using var guest = await LoggedInClient("api-guest-device-000001", "Guest");
        var list = await Json(await guest.GetAsync("/v1/rooms?meta=mode:api-flow"));
        var room = Assert.Single(list.GetProperty("rooms").EnumerateArray());
        Assert.Equal(code, room.GetProperty("code").GetString());
        Assert.Equal("api-flow", room.GetProperty("metadata").GetProperty("mode").GetString());

        var join = await guest.PostAsJsonAsync("/v1/rooms/join", new { code = code.ToLowerInvariant() });
        Assert.Equal(HttpStatusCode.OK, join.StatusCode);
        Assert.Equal(2, (await Json(join)).GetProperty("room").GetProperty("playerCount").GetInt32());
    }

    [Fact]
    public async Task Join_ErrorCodes()
    {
        using var host = await LoggedInClient("api-host-device-000002", "Host");
        var created = await Json(await host.PostAsJsonAsync("/v1/rooms", new { maxPlayers = 2, password = "pw", isVisible = false }));
        string code = created.GetProperty("room").GetProperty("code").GetString()!;

        using var guest = await LoggedInClient("api-guest-device-000002", "Guest");
        var notFound = await guest.PostAsJsonAsync("/v1/rooms/join", new { code = "ZZZZZZ" });
        Assert.Equal(HttpStatusCode.NotFound, notFound.StatusCode);
        Assert.Equal("room_not_found", (await Json(notFound)).GetProperty("error").GetString());

        var wrong = await guest.PostAsJsonAsync("/v1/rooms/join", new { code, password = "nope" });
        Assert.Equal(HttpStatusCode.Forbidden, wrong.StatusCode);
        Assert.Equal("wrong_password", (await Json(wrong)).GetProperty("error").GetString());

        Assert.Equal(HttpStatusCode.OK, (await guest.PostAsJsonAsync("/v1/rooms/join", new { code, password = "pw" })).StatusCode);

        using var third = await LoggedInClient("api-third-device-000002", "Third");
        var full = await third.PostAsJsonAsync("/v1/rooms/join", new { code, password = "pw" });
        Assert.Equal(HttpStatusCode.Conflict, full.StatusCode);
        Assert.Equal("room_full", (await Json(full)).GetProperty("error").GetString());

        var missing = await guest.PostAsJsonAsync("/v1/rooms/join", new { });
        Assert.Equal(HttpStatusCode.BadRequest, missing.StatusCode);

        var badMax = await guest.PostAsJsonAsync("/v1/rooms", new { maxPlayers = 20 });
        Assert.Equal(HttpStatusCode.BadRequest, badMax.StatusCode);
    }

    [Fact]
    public async Task QuickJoin_CreatesThenJoinsSameRoom()
    {
        using var first = await LoggedInClient("api-quick-device-000001", "First");
        var filter = new { mode = "api-quick" };
        var none = await first.PostAsJsonAsync("/v1/rooms/quick-join", new { filter });
        Assert.Equal(HttpStatusCode.NotFound, none.StatusCode);
        Assert.Equal("no_room_available", (await Json(none)).GetProperty("error").GetString());

        var created = await Json(await first.PostAsJsonAsync("/v1/rooms/quick-join", new { filter, createIfNone = new { maxPlayers = 4 } }));
        string roomId = created.GetProperty("room").GetProperty("roomId").GetString()!;

        using var second = await LoggedInClient("api-quick-device-000002", "Second");
        var joined = await Json(await second.PostAsJsonAsync("/v1/rooms/quick-join", new { filter }));
        Assert.Equal(roomId, joined.GetProperty("room").GetProperty("roomId").GetString());
    }

    [Fact]
    public async Task List_InvalidMetaFilter_Returns400()
    {
        using var client = await LoggedInClient("api-list-device-000001", "Lister");
        Assert.Equal(HttpStatusCode.BadRequest, (await client.GetAsync("/v1/rooms?meta=nocolon")).StatusCode);
        var page = await Json(await client.GetAsync("/v1/rooms?limit=1000&offset=-5"));
        Assert.Equal(50, page.GetProperty("limit").GetInt32());
        Assert.Equal(0, page.GetProperty("offset").GetInt32());
    }
}

/// <summary>/v1/rooms/join 비밀번호 추측 방어: 룸별 잠금과 IP별 참가 제한.</summary>
public class RoomJoinLimitTests
{
    private static async Task<HttpClient> LoggedInClient(TestServerFactory factory, string deviceId)
    {
        var client = factory.CreateClient();
        var response = await client.PostAsJsonAsync("/v1/auth/guest", new { appKey = TestServerFactory.AppKey, deviceId });
        response.EnsureSuccessStatusCode();
        var auth = (await response.Content.ReadFromJsonAsync<AuthResponse>())!;
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", auth.AccessToken);
        return client;
    }

    private static async Task<string> CreatePasswordRoom(TestServerFactory factory)
    {
        using var host = await LoggedInClient(factory, "limit-host-device-000001");
        var created = await host.PostAsJsonAsync("/v1/rooms", new { password = "secret", isVisible = false });
        created.EnsureSuccessStatusCode();
        return JsonDocument.Parse(await created.Content.ReadAsStringAsync()).RootElement.GetProperty("room").GetProperty("code").GetString()!;
    }

    [Fact]
    public async Task WrongPasswordsFromManyAccounts_LockRoom()
    {
        await using var factory = new TestServerFactory("Development", new Dictionary<string, string?>
        {
            ["Rooms:MaxPasswordFailures"] = "3",
            ["Rooms:PasswordLockoutSeconds"] = "60",
        });
        string code = await CreatePasswordRoom(factory);

        for (int i = 0; i < 2; i++)
        {
            using var attacker = await LoggedInClient(factory, $"limit-attacker-device-{i:D6}");
            var wrong = await attacker.PostAsJsonAsync("/v1/rooms/join", new { code, password = $"guess-{i}" });
            Assert.Equal(HttpStatusCode.Forbidden, wrong.StatusCode);
        }
        for (int i = 2; i < 6; i++)
        {
            using var attacker = await LoggedInClient(factory, $"limit-attacker-device-{i:D6}");
            var locked = await attacker.PostAsJsonAsync("/v1/rooms/join", new { code, password = i == 5 ? "secret" : $"guess-{i}" });
            Assert.Equal(HttpStatusCode.TooManyRequests, locked.StatusCode);
            Assert.Equal("rate_limited", JsonDocument.Parse(await locked.Content.ReadAsStringAsync()).RootElement.GetProperty("error").GetString());
            Assert.InRange(int.Parse(locked.Headers.GetValues("Retry-After").Single()), 1, 60);
        }
    }

    [Fact]
    public async Task JoinAttempts_RateLimitedPerIp_AcrossAccounts()
    {
        await using var factory = new TestServerFactory("Development", new Dictionary<string, string?>
        {
            ["RateLimits:RoomJoin:PermitLimit"] = "3",
            ["RateLimits:RoomJoin:WindowSeconds"] = "60",
        });
        string code = await CreatePasswordRoom(factory);

        for (int i = 0; i < 3; i++)
        {
            using var guest = await LoggedInClient(factory, $"limit-ip-device-{i:D6}");
            Assert.Equal(HttpStatusCode.Forbidden, (await guest.PostAsJsonAsync("/v1/rooms/join", new { code, password = "nope" })).StatusCode);
        }
        using var next = await LoggedInClient(factory, "limit-ip-device-999999");
        var limited = await next.PostAsJsonAsync("/v1/rooms/join", new { code, password = "nope" });
        Assert.Equal(HttpStatusCode.TooManyRequests, limited.StatusCode);
        Assert.True(limited.Headers.Contains("Retry-After"));

        // IP별 제한은 참가 엔드포인트에만 걸립니다.
        Assert.Equal(HttpStatusCode.OK, (await next.GetAsync("/v1/rooms")).StatusCode);
    }
}
