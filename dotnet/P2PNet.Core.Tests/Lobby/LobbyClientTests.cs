using P2PNet.Core.Tests.Infrastructure;

namespace P2PNet.Core.Tests.Lobby;

public class LobbyClientTests(InProcessServer server) : IClassFixture<InProcessServer>
{
    [Fact]
    public async Task Login_CreateListJoin_EndToEnd()
    {
        var host = await server.LoginAsync("lobby-host-device-00001", "Host");
        Assert.StartsWith("guest_", host.Session.AccountId);
        Assert.Equal("Host", host.Session.DisplayName);

        var created = await host.CreateRoomAsync(new CreateRoomOptions
        {
            Name = "Lobby Test",
            MaxPlayers = 4,
            Metadata = new Dictionary<string, string> { ["mode"] = "lobby-e2e" },
        });
        Assert.Equal("Lobby Test", created.Room.Name);
        Assert.Equal(6, created.Room.Code.Length);
        Assert.Equal("127.0.0.1", created.UdpHost);
        Assert.True(created.UdpPort > 0);
        Assert.InRange(created.ExpiresInSeconds, 1, 30);

        var guest = await server.LoginAsync("lobby-guest-device-0001", "Guest");
        var page = await guest.ListRoomsAsync(new RoomListQuery { Filter = new Dictionary<string, string> { ["mode"] = "lobby-e2e" } });
        var listed = Assert.Single(page.Rooms);
        Assert.Equal(created.Room.Code, listed.Code);
        Assert.Equal("lobby-e2e", listed.Metadata["mode"]);

        var joined = await guest.JoinByCodeAsync(listed.Code);
        Assert.Equal(created.Room.RoomId, joined.Room.RoomId);
        Assert.Equal(2, joined.Room.PlayerCount);
        Assert.NotEqual(created.JoinTicket, joined.JoinTicket);
    }

    [Fact]
    public async Task ServerErrors_BecomeLobbyExceptions()
    {
        var host = await server.LoginAsync("lobby-host-device-00002", "Host");
        var created = await host.CreateRoomAsync(new CreateRoomOptions { Password = "pw", MaxPlayers = 2, IsVisible = false });
        var guest = await server.LoginAsync("lobby-guest-device-0002", "Guest");

        var wrong = await Assert.ThrowsAsync<LobbyException>(() => guest.JoinByCodeAsync(created.Room.Code, "nope"));
        Assert.Equal(403, wrong.StatusCode);
        Assert.Equal("wrong_password", wrong.ErrorCode);

        var missing = await Assert.ThrowsAsync<LobbyException>(() => guest.JoinByCodeAsync("ZZZZZZ"));
        Assert.Equal("room_not_found", missing.ErrorCode);

        var none = await Assert.ThrowsAsync<LobbyException>(() => guest.QuickJoinAsync(new QuickJoinOptions
        {
            Filter = new Dictionary<string, string> { ["mode"] = "nobody-plays-this" },
        }));
        Assert.Equal("no_room_available", none.ErrorCode);

        var badLogin = await Assert.ThrowsAsync<LobbyException>(() => server.CreateLobby().LoginGuestAsync("wrong", "device-0123456789abcdef"));
        Assert.Equal("invalid_credentials", badLogin.ErrorCode);

        var notLoggedIn = await Assert.ThrowsAsync<LobbyException>(() => server.CreateLobby().CreateRoomAsync());
        Assert.Equal("not_logged_in", notLoggedIn.ErrorCode);
    }

    [Fact]
    public async Task QuickJoin_CreateIfNone_ThenOthersJoinSameRoom()
    {
        var filter = new Dictionary<string, string> { ["mode"] = "lobby-quick" };
        var first = await server.LoginAsync("lobby-quick-device-0001", "A");
        var created = await first.QuickJoinAsync(new QuickJoinOptions { Filter = filter, CreateIfNone = new CreateRoomOptions { MaxPlayers = 3 } });
        var second = await server.LoginAsync("lobby-quick-device-0002", "B");
        var joined = await second.QuickJoinAsync(new QuickJoinOptions { Filter = filter });
        Assert.Equal(created.Room.RoomId, joined.Room.RoomId);
    }

    [Fact]
    public async Task ExpiredOrRejectedToken_IsRefreshedAutomatically()
    {
        var lobby = await server.LoginAsync("lobby-refresh-device-01", "Refresher");
        string original = lobby.Session.AccessToken;

        // 서버가 거부하는 토큰으로 바꿔도 401을 받으면 저장된 게스트 자격 증명으로 한 번 다시 로그인합니다.
        lobby.Session.AccessToken = "invalid-token";
        var page = await lobby.ListRoomsAsync();
        Assert.NotNull(page);
        Assert.NotEqual("invalid-token", lobby.Session.AccessToken);

        // 만료가 가까우면 요청 전에 미리 갱신합니다.
        lobby.Session.ExpiresAtUtc = DateTime.UtcNow.AddSeconds(10);
        string beforeRefresh = lobby.Session.AccessToken;
        await lobby.ListRoomsAsync();
        Assert.True(lobby.Session.ExpiresAtUtc > DateTime.UtcNow.AddMinutes(30));
        Assert.NotEqual(beforeRefresh, lobby.Session.AccessToken); // jti가 달라 새 토큰은 항상 다릅니다
        Assert.NotEqual(original, lobby.Session.AccessToken);
    }

    [Fact]
    public async Task NetworkFailure_IsReportedAsStatusZero()
    {
        var lobby = new LobbyClient("http://127.0.0.1:1", new HttpClientTransport()) { RequestTimeout = TimeSpan.FromSeconds(2) };
        var ex = await Assert.ThrowsAsync<LobbyException>(() => lobby.LoginGuestAsync(InProcessServer.AppKey, "device-0123456789abcdef"));
        Assert.Equal(0, ex.StatusCode);
        Assert.Equal("network_error", ex.ErrorCode);
    }

    [Fact]
    public void DeviceId_IsRandom128BitHex()
    {
        string a = DeviceIdentity.NewDeviceId();
        string b = DeviceIdentity.NewDeviceId();
        Assert.Equal(32, a.Length);
        Assert.Matches("^[0-9a-f]{32}$", a);
        Assert.NotEqual(a, b);
    }
}
