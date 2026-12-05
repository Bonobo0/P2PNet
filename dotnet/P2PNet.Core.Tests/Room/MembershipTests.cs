using Microsoft.Extensions.DependencyInjection;
using P2PNet.Core.Tests.Infrastructure;
using P2PNet.Server.Rooms;

namespace P2PNet.Core.Tests.Room;

/// <summary>실제 LiteNetLib 소켓(loopback)으로 서버 제어 채널과 룸 멤버십을 검증합니다.</summary>
public sealed class MembershipTests(InProcessServer server) : IClassFixture<InProcessServer>, IDisposable
{
    private readonly List<RoomConnection> _connections = [];

    public void Dispose()
    {
        foreach (var c in _connections) c.Dispose();
    }

    private RoomConnection NewConnection()
    {
        var c = new RoomConnection();
        _connections.Add(c);
        return c;
    }

    private RoomConnection[] All => _connections.ToArray();

    private async Task<(LobbyClient Lobby, JoinTicketInfo Ticket)> CreateRoom(string device, CreateRoomOptions? options = null)
    {
        var lobby = await server.LoginAsync(device, device);
        return (lobby, await lobby.CreateRoomAsync(options ?? new CreateRoomOptions()));
    }

    private async Task<RoomConnection> JoinAs(string device, string code)
    {
        var lobby = await server.LoginAsync(device, device);
        var ticket = await lobby.JoinByCodeAsync(code);
        var conn = NewConnection();
        conn.Join(ticket);
        TestLoop.Until(() => conn.Control.State == ControlState.Connected, $"{device} joined", All);
        return conn;
    }

    private async Task<(RoomConnection Host, string Code)> HostRoom(string device, CreateRoomOptions? options = null)
    {
        var (_, ticket) = await CreateRoom(device, options);
        var host = NewConnection();
        host.Join(ticket);
        TestLoop.Until(() => host.Control.State == ControlState.Connected, "host joined", All);
        return (host, ticket.Room.Code);
    }

    [Fact]
    public async Task ThreeClients_SeeConsistentMembership_FirstIsHost()
    {
        var (host, code) = await HostRoom("mem-host-000000000001");
        Assert.True(host.IsHost);
        Assert.Equal(1u, host.Room.Epoch);
        Assert.Equal(code, host.Room.Code);

        var joinedEvents = new List<PlayerRef>();
        host.Control.MemberJoined += m => joinedEvents.Add(m.Player);

        var a = await JoinAs("mem-guest-a-000000001", code);
        var b = await JoinAs("mem-guest-b-000000001", code);
        TestLoop.Until(() => host.Room.PlayerCount == 3 && a.Room.PlayerCount == 3, "all see 3 members", All);

        Assert.False(a.IsHost);
        Assert.Equal(host.LocalPlayer, a.Room.Host);
        Assert.Equal(host.LocalPlayer, b.Room.Host);
        Assert.Equal([a.LocalPlayer, b.LocalPlayer], joinedEvents);
        Assert.Equal(host.Room.Members.Keys, b.Room.Members.Keys);
        Assert.Equal("mem-guest-a-000000001", b.Room.Members[a.LocalPlayer].DisplayName);
        Assert.True(host.LocalPlayer.RawValue < a.LocalPlayer.RawValue && a.LocalPlayer.RawValue < b.LocalPlayer.RawValue);
    }

    [Fact]
    public async Task InvalidOrReusedTicket_IsRejected()
    {
        var (_, ticket) = await CreateRoom("mem-ticket-00000000001");

        var forged = NewConnection();
        forged.Join(new JoinTicketInfo { Room = ticket.Room, JoinTicket = "forged-ticket", UdpHost = ticket.UdpHost, UdpPort = ticket.UdpPort });
        TestLoop.Until(() => forged.Control.State == ControlState.Disconnected, "forged rejected", All);
        Assert.Equal(DisconnectCode.InvalidTicket, forged.Control.LastDisconnectCode);

        var first = NewConnection();
        first.Join(ticket);
        TestLoop.Until(() => first.Control.State == ControlState.Connected, "first joined", All);

        var reuse = NewConnection();
        reuse.Join(ticket);
        TestLoop.Until(() => reuse.Control.State == ControlState.Disconnected, "reuse rejected", All);
        Assert.Equal(DisconnectCode.InvalidTicket, reuse.Control.LastDisconnectCode);
    }

    [Fact]
    public async Task RoomProperties_OnlyHostCanChange_AndChangesAreBroadcast()
    {
        var (host, code) = await HostRoom("mem-props-host-000001", new CreateRoomOptions { Metadata = new() { ["mode"] = "props-test" } });
        var guest = await JoinAs("mem-props-guest-00001", code);

        ServerErrorMessage? error = null;
        guest.Control.ServerError += e => error = e;
        guest.Control.SetRoomProperties(isOpen: false);
        TestLoop.Until(() => error != null, "not-host error", All);
        Assert.Equal(ServerErrorCode.NotHost, error!.Code);
        Assert.True(host.Room.IsOpen);

        int changes = 0;
        guest.Control.PropertiesChanged += _ => changes++;
        host.Control.SetRoomProperties(isVisible: false, metadata: new() { ["mode"] = "props-test", ["round"] = "2" });
        TestLoop.Until(() => changes == 1 && !host.Room.IsVisible, "properties broadcast", All);
        Assert.False(guest.Room.IsVisible);
        Assert.Equal("2", guest.Room.Metadata["round"]);

        // 로비 목록에도 바로 반영됩니다.
        var lobby = await server.LoginAsync("mem-props-lister-0001", "lister");
        var page = await lobby.ListRoomsAsync(new RoomListQuery { Filter = new() { ["mode"] = "props-test" } });
        Assert.Empty(page.Rooms);
    }

    [Fact]
    public async Task Kick_OnlyHost_KickedPlayerIsDisconnectedAndBanned()
    {
        var (host, code) = await HostRoom("mem-kick-host-0000001");
        var victim = await JoinAs("mem-kick-victim-00001", code);
        var other = await JoinAs("mem-kick-other-000001", code);

        ServerErrorMessage? error = null;
        other.Control.ServerError += e => error = e;
        other.Control.Kick(victim.LocalPlayer);
        TestLoop.Until(() => error != null, "not-host kick error", All);
        Assert.Equal(ServerErrorCode.NotHost, error!.Code);

        LeaveReason? reason = null;
        other.Control.MemberLeft += (_, r) => reason = r;
        host.Control.Kick(victim.LocalPlayer);
        TestLoop.Until(() => victim.Control.State == ControlState.Disconnected && reason != null, "victim kicked", All);
        Assert.Equal(DisconnectCode.Kicked, victim.Control.LastDisconnectCode);
        Assert.Equal(LeaveReason.Kicked, reason);
        Assert.False(other.Room.Members.ContainsKey(victim.LocalPlayer));

        var lobby = await server.LoginAsync("mem-kick-victim-00001", "victim");
        var banned = await Assert.ThrowsAsync<LobbyException>(() => lobby.JoinByCodeAsync(code));
        Assert.Equal("banned", banned.ErrorCode);
    }

    [Fact]
    public async Task Leave_AndDisconnect_AreBroadcast_EmptyRoomIsRemoved()
    {
        var (host, code) = await HostRoom("mem-leave-host-000001");
        var guest = await JoinAs("mem-leave-guest-00001", code);
        var crasher = await JoinAs("mem-leave-crash-00001", code);

        var reasons = new Dictionary<PlayerRef, LeaveReason>();
        host.Control.MemberLeft += (p, r) => reasons[p] = r;

        guest.Leave();
        TestLoop.Until(() => reasons.ContainsKey(guest.LocalPlayer) && guest.Control.State == ControlState.Disconnected, "guest left", All);
        Assert.Equal(LeaveReason.Left, reasons[guest.LocalPlayer]);
        Assert.Equal(DisconnectCode.LeftRoom, guest.Control.LastDisconnectCode);

        crasher.Crash(); // disconnect 패킷 없이 소켓을 닫음 → 서버 타임아웃(2초)으로 감지
        TestLoop.Until(() => reasons.ContainsKey(crasher.LocalPlayer), "crash detected", All);
        Assert.Equal(LeaveReason.Disconnected, reasons[crasher.LocalPlayer]);

        var rooms = server.Services.GetRequiredService<RoomManager>();
        Assert.NotNull(rooms.FindByCode(code));
        host.Leave();
        TestLoop.Until(() => rooms.FindByCode(code) == null, "room removed", All);
    }

    [Fact]
    public async Task HostLeaving_PromotesNextMember_AndBumpsEpoch()
    {
        var (host, code) = await HostRoom("mem-migrate-host-0001");
        var a = await JoinAs("mem-migrate-a-0000001", code);
        var b = await JoinAs("mem-migrate-b-0000001", code);

        (PlayerRef NewHost, PlayerRef OldHost, uint Epoch)? seen = null;
        b.Control.HostMigrated += (n, o, e) => seen = (n, o, e);
        PlayerRef oldHost = host.LocalPlayer;
        host.Leave();
        TestLoop.Until(() => seen != null && a.IsHost, "host migrated", All);

        Assert.Equal(a.LocalPlayer, seen!.Value.NewHost);
        Assert.Equal(oldHost, seen.Value.OldHost);
        Assert.Equal(2u, seen.Value.Epoch);
        Assert.Equal(2u, a.Room.Epoch);
        Assert.Equal(a.LocalPlayer, b.Room.Host);
        Assert.False(b.Room.Members.ContainsKey(oldHost));
    }

    /// <summary>
    /// 같은 계정이 다시 참가하면 이전 연결은 Replaced로 끊깁니다. 이전 연결이 혼자 있던 호스트여도 룸은 남고,
    /// 새 연결이 호스트를 이어받습니다(예전에는 룸이 먼저 비어서 지워지고 새 연결은 RoomClosed로 거부됐음).
    /// </summary>
    [Fact]
    public async Task SameAccount_Rejoining_ReplacesTheLoneHost_AndKeepsTheRoom()
    {
        const string device = "mem-replace-host-0001";
        var (first, code) = await HostRoom(device);
        uint epoch = first.Room.Epoch;

        var second = await JoinAs(device, code);
        TestLoop.Until(() => first.Control.State == ControlState.Disconnected, "first connection replaced", All);
        Assert.Equal(DisconnectCode.Replaced, first.Control.LastDisconnectCode);
        Assert.True(second.IsHost);
        Assert.Equal(1, second.Room.PlayerCount);
        Assert.NotEqual(first.LocalPlayer, second.LocalPlayer);
        Assert.True(second.Room.Epoch > epoch);

        var rooms = server.Services.GetRequiredService<RoomManager>();
        Assert.NotNull(rooms.FindByCode(code));
        var guest = await JoinAs("mem-replace-guest-001", code);
        TestLoop.Until(() => second.Room.PlayerCount == 2, "guest joined the new host", All);
        Assert.Equal(second.LocalPlayer, guest.Room.Host);
    }

    /// <summary>다른 멤버가 있으면 기존 규칙대로 호스트가 넘어가고, 다시 들어온 연결은 일반 멤버가 됩니다.</summary>
    [Fact]
    public async Task SameAccount_Rejoining_WithOthersPresent_MigratesHost()
    {
        const string device = "mem-replace-host-0002";
        var (first, code) = await HostRoom(device);
        var guest = await JoinAs("mem-replace-guest-002", code);

        var second = await JoinAs(device, code);
        TestLoop.Until(() => first.Control.State == ControlState.Disconnected && guest.IsHost, "host replaced and migrated", All);
        Assert.Equal(DisconnectCode.Replaced, first.Control.LastDisconnectCode);
        Assert.False(second.IsHost);
        TestLoop.Until(() => second.Room.Host == guest.LocalPlayer && guest.Room.PlayerCount == 2, "membership settled", All);
        Assert.False(guest.Room.Members.ContainsKey(first.LocalPlayer));
    }

    [Fact]
    public async Task ProtocolMismatch_IsRejected()
    {
        var (_, ticket) = await CreateRoom("mem-proto-host-000001");
        var conn = NewConnection();
        conn.Transport.Start();
        var data = ConnectData.Control(ticket.JoinTicket);
        data.ProtocolVersion = ProtocolInfo.Version + 1;
        bool disconnected = false;
        DisconnectCode code = DisconnectCode.None;
        conn.Transport.PeerDisconnected += (_, info) =>
        {
            disconnected = true;
            code = DisconnectData.Parse(info.AdditionalData.RawData, info.AdditionalData.Position, info.AdditionalData.AvailableBytes);
        };
        conn.Transport.Connect(P2PTransport.ResolveEndPoint(ticket.UdpHost, ticket.UdpPort), data.ToArray());
        TestLoop.Until(() => disconnected, "rejected", All);
        Assert.Equal(DisconnectCode.ProtocolMismatch, code);
    }
}
