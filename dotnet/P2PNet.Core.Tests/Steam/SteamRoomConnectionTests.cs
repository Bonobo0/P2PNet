using P2PNet.Tests;

namespace P2PNet.Core.Tests.Steam;

/// <summary>
/// Steam 모드 룸 연결: 멤버십(PlayerRef 할당), 게임 데이터 링크, 이탈/크래시, 강퇴, 룸 속성, 호스트 승계.
/// 중앙 서버 없이 가짜 Steam 로비만으로 서버 모드와 같은 이벤트가 나오는지 봅니다.
/// </summary>
public sealed class SteamRoomConnectionTests : IDisposable
{
    private readonly SteamWorld _world = new();

    public void Dispose() => _world.Dispose();

    private FakeSteamNetwork Network => _world.Network;

    private static byte[] Packet(byte tag) => [tag, 10, 20, 30];

    /// <summary>클라이언트가 호스트에 게임 데이터를 한 번 보내서 "게임 상태를 가진 멤버"(승계 후보)로 표시되게 합니다.</summary>
    private void Link(SteamPeer client, SteamPeer host)
    {
        int before = host.Received.Count;
        Assert.True(client.Connection!.Send(host.Player, Packet(0xEE), Delivery.ReliableOrdered));
        _world.Until(() => host.Received.Count > before, $"{client} linked to {host}");
        _world.Until(() => client.Room.Members[client.Player].Link == LinkType.Steam, $"{client} sees itself linked");
    }

    [Fact]
    public void Creator_JoinsImmediately_AsHostWithPlayerRefOne()
    {
        var host = _world.Host("Alice", new CreateRoomOptions { Name = "Party", MaxPlayers = 4, Metadata = new() { ["mode"] = "race" } });
        var room = host.Room;
        Assert.True(host.Connection!.IsHost);
        Assert.Equal(new PlayerRef(1), host.Player);
        Assert.Equal(host.Player, room.Host);
        Assert.Equal(1u, room.Epoch);
        Assert.Equal(1u, host.Connection.Epoch);
        Assert.Equal(1, host.JoinedEvents);
        Assert.Equal("Party", room.Name);
        Assert.Equal(4, room.MaxPlayers);
        Assert.Equal(SteamLobbyData.CodeLength, room.Code.Length);
        Assert.Equal(host.Connection.LobbyId.ToString(), room.RoomId);
        Assert.True(room.IsOpen);
        Assert.True(room.IsVisible);
        Assert.False(room.HasPassword);
        Assert.Equal("race", room.Metadata["mode"]);
        Assert.Equal(1, room.PlayerCount);
        Assert.Equal("Alice", room.Members[host.Player].DisplayName);
        Assert.Equal(host.Id.ToString(), room.Members[host.Player].AccountId);
        Assert.Empty(host.Connection.Links.Links);
        Assert.Null(host.Connection.HostLink);
    }

    [Fact]
    public void ThreePeers_SeeConsistentMembership_AndPlayerRefsIncrease()
    {
        var host = _world.Host("Host");
        var a = _world.Join("A", host);
        var b = _world.Join("B", host);
        _world.Until(() => host.Room.PlayerCount == 3 && a.Room.PlayerCount == 3 && b.Room.PlayerCount == 3, "all see 3 members");

        Assert.False(a.Connection!.IsHost);
        Assert.Equal(new PlayerRef(2), a.Player);
        Assert.Equal(new PlayerRef(3), b.Player);
        Assert.Equal(host.Player, a.Room.Host);
        Assert.Equal(host.Player, b.Room.Host);
        Assert.Equal(1u, b.Room.Epoch);
        Assert.Equal(host.Room.Members.Keys, a.Room.Members.Keys);
        Assert.Equal(host.Room.Members.Keys, b.Room.Members.Keys);
        Assert.Equal("A", b.Room.Members[a.Player].DisplayName);
        Assert.Equal(a.Id.ToString(), b.Room.Members[a.Player].AccountId);
        Assert.Equal(host.Room.Code, b.Room.Code);

        // 호스트는 멤버마다 MemberJoined를 받고, 먼저 들어온 A는 B의 참가를 받습니다. 자기 자신의 참가는 Joined로만 옵니다.
        Assert.Equal([a.Player, b.Player], host.MembersJoined);
        Assert.Equal([b.Player], a.MembersJoined);
        Assert.Empty(b.MembersJoined);
        Assert.Equal(1, a.JoinedEvents);

        // SteamID ↔ PlayerRef
        Assert.True(host.Connection!.TryGetSteamId(b.Player, out ulong steamId));
        Assert.Equal(b.Id, steamId);
        Assert.True(a.Connection.TryGetPlayer(host.Id, out var hostPlayer));
        Assert.Equal(host.Player, hostPlayer);
        Assert.False(a.Connection.TryGetPlayer(12345UL, out _));
    }

    [Fact]
    public void Links_FormStarTopology_HostToEveryClient_ClientToHostOnly()
    {
        var host = _world.Host("Host");
        var a = _world.Join("A", host);
        var b = _world.Join("B", host);
        _world.Until(() => host.Connection!.Links.Links.Count == 2, "host has both client links");

        var hostLink = a.Connection!.HostLink;
        Assert.NotNull(hostLink);
        Assert.Equal(LinkType.Steam, hostLink.Type);
        Assert.Equal(host.Player, hostLink.Remote);
        Assert.True(hostLink.IsConnected);
        Assert.Single(a.Connection.Links.Links);
        Assert.Single(b.Connection!.Links.Links);
        Assert.Null(host.Connection!.HostLink);
        Assert.True(host.Connection.TryGetLink(a.Player, out _));
        Assert.True(host.Connection.TryGetLink(b.Player, out _));
        // 클라이언트끼리는 링크가 없습니다.
        Assert.False(a.Connection.Send(b.Player, Packet(1), Delivery.ReliableOrdered));
        // 호스트는 멤버 링크를 만든 뒤에 MemberJoined를 냅니다(서버 모드와 같은 순서).
        Assert.Equal(["joined 1", "link+2", "member+2", "link+3", "member+3"], host.Events);
        Assert.Equal(["joined 2", "link+1", "member+3"], a.Events);
    }

    [Fact]
    public void GameData_FlowsBothWays_WithSenderIdentifiedBySteam()
    {
        var host = _world.Host("Host");
        var a = _world.Join("A", host);
        var b = _world.Join("B", host);

        Assert.True(a.Connection!.Send(host.Player, Packet(1), Delivery.ReliableOrdered));
        Assert.True(b.Connection!.Send(host.Player, Packet(2), Delivery.Unreliable));
        _world.Until(() => host.Received.Count == 2, "host received both");
        var fromA = host.Received.Single(r => r.From == a.Player);
        var fromB = host.Received.Single(r => r.From == b.Player);
        Assert.Equal(Packet(1), fromA.Data);
        Assert.Equal(Delivery.ReliableOrdered, fromA.Delivery);
        Assert.Equal(Packet(2), fromB.Data);
        Assert.Equal(Delivery.Unreliable, fromB.Delivery);

        Assert.True(host.Connection!.Send(a.Player, Packet(3), Delivery.ReliableOrdered));
        host.Connection.Broadcast(Packet(4), Delivery.ReliableOrdered, except: a.Player);
        _world.Until(() => a.Received.Count == 1 && b.Received.Count == 1, "clients received");
        Assert.Equal((host.Player, 3), (a.Received[0].From, a.Received[0].Data[0]));
        Assert.Equal((host.Player, 4), (b.Received[0].From, b.Received[0].Data[0]));

        // 호스트가 첫 게임 데이터를 받은 멤버는 모든 피어에게 Steam 링크로 표시됩니다.
        _world.Until(() => b.Room.Members[a.Player].Link == LinkType.Steam && a.Room.Members[b.Player].Link == LinkType.Steam, "link state published");
        Assert.True(a.Connection.HostLink.RttMs >= 0);
        Assert.Equal(Network.PingMs, host.Connection.Links.Links[a.Player].RttMs);
    }

    [Fact]
    public void Messages_FromOutsidersAndNonHosts_AreDropped()
    {
        var host = _world.Host("Host");
        var a = _world.Join("A", host);
        var b = _world.Join("B", host);
        var outsider = _world.AddPeer("Outsider");
        int channel = host.Connection!.Settings.Channel;

        // 룸 멤버가 아닌 사용자가 호스트에게 보냅니다: 호스트는 세션을 받아들이지 않습니다.
        outsider.Platform.SendMessage(host.Id, channel, Packet(9), reliable: true);
        // 다른 클라이언트가 클라이언트에게 직접 보냅니다: 클라이언트는 호스트 것만 받습니다.
        b.Platform.SendMessage(a.Id, channel, Packet(8), reliable: true);
        // 비어 있거나 너무 큰 메시지
        a.Platform.SendMessage(host.Id, channel, [], reliable: true);
        a.Platform.SendMessage(host.Id, channel, new byte[ProtocolLimits.MaxGamePacketBytes + 17], reliable: true);
        // 다른 채널
        a.Platform.SendMessage(host.Id, channel + 1, Packet(7), reliable: true);

        Assert.True(a.Connection!.Send(host.Player, Packet(1), Delivery.ReliableOrdered));
        _world.Until(() => host.Received.Count == 1, "valid packet received");
        _world.RunFor(TimeSpan.FromMilliseconds(100));
        Assert.Equal(Packet(1), host.Received.Single().Data);
        Assert.Empty(a.Received);
        Assert.False(host.Platform.HasSessionWith(outsider.Id));
        Assert.False(a.Platform.HasSessionWith(b.Id));
    }

    [Fact]
    public void MemberLeaves_OthersGetMemberLeft_AndLeaverGetsNoClosedEvent()
    {
        var host = _world.Host("Host");
        var a = _world.Join("A", host);
        var b = _world.Join("B", host);
        _world.Until(() => a.Room.PlayerCount == 3, "a sees 3");
        var leftPlayer = a.Player;

        a.Connection!.Leave();
        Assert.True(a.Connection.IsClosed);
        Assert.Equal(DisconnectCode.LeftRoom, a.Connection.LastDisconnectCode);
        Assert.Empty(a.Closed);
        _world.Until(() => host.MembersLeft.Count == 1 && b.MembersLeft.Count == 1, "leave announced");

        Assert.Equal((leftPlayer, LeaveReason.Left), host.MembersLeft[0]);
        Assert.Equal((leftPlayer, LeaveReason.Left), b.MembersLeft[0]);
        Assert.Equal(2, host.Room.PlayerCount);
        Assert.False(host.Connection!.TryGetLink(leftPlayer, out _));
        Assert.Equal(1u, b.Room.Epoch);
        Assert.Equal([host.Id, b.Id], Network.MembersOf(host.Connection.LobbyId));
        // 떠난 뒤의 호출은 조용히 무시됩니다.
        a.Connection.Leave();
        a.Connection.Poll();
    }

    [Fact]
    public void MemberCrashes_IsReportedAsDisconnected()
    {
        var host = _world.Host("Host");
        var a = _world.Join("A", host);
        var b = _world.Join("B", host);
        var crashed = a.Player;

        _world.Crash(a);
        _world.Until(() => host.MembersLeft.Count == 1 && b.MembersLeft.Count == 1, "crash announced");
        Assert.Equal((crashed, LeaveReason.Disconnected), host.MembersLeft[0]);
        Assert.Equal((crashed, LeaveReason.Disconnected), b.MembersLeft[0]);
    }

    [Fact]
    public void Rejoin_GetsANewPlayerRef_AndOldOneIsNeverReused()
    {
        var host = _world.Host("Host");
        var a = _world.Join("A", host);
        var first = a.Player;
        a.Connection!.Leave();

        // 같은 Steam 계정이 호스트가 이탈을 처리하기 전에 다시 들어옵니다.
        var ticket = _world.Await(a.Lobby.JoinLobbyAsync(host.Connection!.LobbyId));
        _world.Connect(a, ticket);
        _world.Until(() => a.Connection!.Room != null, "rejoined");

        Assert.Equal(new PlayerRef(3), a.Player);
        Assert.NotEqual(first, a.Player);
        _world.Until(() => host.Room.PlayerCount == 2, "host sees one A");
        Assert.Equal([(first, LeaveReason.Left)], host.MembersLeft);
        Assert.Equal([first, a.Player], host.MembersJoined);
        Assert.False(host.Room.Members.ContainsKey(first));
    }

    [Fact]
    public void Kick_ClosesTheKickedPeer_AndBansTheAccount()
    {
        var host = _world.Host("Host");
        var a = _world.Join("A", host);
        var b = _world.Join("B", host);
        _world.Until(() => b.Room.PlayerCount == 3, "b sees 3");
        var kicked = a.Player;

        // 호스트만 강퇴할 수 있습니다.
        b.Connection!.Kick(kicked);
        _world.RunFor(TimeSpan.FromMilliseconds(100));
        Assert.Equal(3, host.Room.PlayerCount);
        // 자기 자신이나 없는 플레이어는 강퇴할 수 없습니다.
        host.Connection!.Kick(host.Player);
        host.Connection.Kick(new PlayerRef(99));
        Assert.Equal(3, host.Room.PlayerCount);

        host.Connection.Kick(kicked);
        Assert.Equal([(kicked, LeaveReason.Kicked)], host.MembersLeft); // 호스트에게는 바로 반영됩니다.
        _world.Until(() => a.Closed.Count == 1 && b.MembersLeft.Count == 1, "kick applied");
        Assert.Equal([DisconnectCode.Kicked], a.Closed);
        Assert.Equal(DisconnectCode.Kicked, a.Connection!.LastDisconnectCode);
        Assert.True(a.Connection.IsClosed);
        Assert.Equal((kicked, LeaveReason.Kicked), b.MembersLeft[0]);
        // 강퇴된 클라이언트는 스스로 Steam 로비를 떠납니다.
        _world.Until(() => Network.MembersOf(host.Connection.LobbyId).Count == 2, "kicked peer left the lobby");

        // 다시 들어올 수 없습니다.
        var error = _world.AwaitError(a.Lobby.JoinLobbyAsync(host.Connection.LobbyId));
        Assert.Equal("banned", error.ErrorCode);
        Assert.Equal("banned", _world.AwaitError(a.Lobby.JoinByCodeAsync(host.Room.Code)).ErrorCode);
    }

    [Fact]
    public void BannedAccount_BypassingTheClientCheck_IsNeverAcceptedByTheHost()
    {
        var host = _world.Host("Host");
        var a = _world.Join("A", host);
        host.Connection!.Kick(a.Player);
        _world.Until(() => a.Closed.Count == 1, "kicked");
        ulong lobby = host.Connection.LobbyId;

        // 로비 클라이언트의 검사를 건너뛰고 Steam 로비에 직접 들어온 변조 클라이언트.
        bool joined = false;
        a.Platform.JoinLobby(lobby, result => joined = result == SteamLobbyResult.Ok);
        _world.Until(() => joined, "raw lobby join");
        a.Platform.SetLobbyMemberData(lobby, SteamLobbyData.MemberKeyJoin, SteamLobbyData.FormatJoin("deadbeef"));
        int channel = host.Connection.Settings.Channel;
        a.Platform.SendMessage(host.Id, channel, Packet(6), reliable: true);
        _world.RunFor(TimeSpan.FromMilliseconds(300));

        Assert.Equal(1, host.Room.PlayerCount);
        Assert.Empty(host.Received);
        Assert.False(host.Platform.HasSessionWith(a.Id));
        Assert.True(SteamRoomState.TryParse(Network.DataOf(lobby, SteamLobbyData.KeyState), out var state));
        Assert.False(state.TryGet(a.Id, out _));

        // 정상 연결 코드로 붙어도 강퇴된 계정임을 알고 끝냅니다.
        _world.Connect(a, new SteamRoomTicket { LobbyId = lobby, Nonce = "deadbeef" });
        _world.Until(() => a.Closed.Count == 2, "banned connection closed");
        Assert.Equal(DisconnectCode.Kicked, a.Closed[1]);
    }

    [Fact]
    public void Member_WithoutJoinMarkerOrWithOtherProtocol_IsNotAccepted()
    {
        var host = _world.Host("Host");
        ulong lobby = host.Connection!.LobbyId;

        // P2PNet 클라이언트가 아닌 로비 멤버(입장 표시 없음)와 다른 프로토콜 버전의 클라이언트.
        var plain = _world.AddPeer("Plain");
        var old = _world.AddPeer("Old");
        int joined = 0;
        plain.Platform.JoinLobby(lobby, _ => joined++);
        old.Platform.JoinLobby(lobby, _ => joined++);
        _world.Until(() => joined == 2, "raw joins");
        old.Platform.SetLobbyMemberData(lobby, SteamLobbyData.MemberKeyJoin, $"{ProtocolInfo.Version + 1}.abcd1234");
        plain.Platform.SetLobbyMemberData(lobby, SteamLobbyData.MemberKeyJoin, "not-a-marker");
        _world.RunFor(TimeSpan.FromMilliseconds(200));

        Assert.Equal(1, host.Room.PlayerCount);
        Assert.Empty(host.MembersJoined);
        // 그 뒤에 들어온 정상 클라이언트는 받아들입니다.
        var a = _world.Join("A", host);
        Assert.Equal(new PlayerRef(2), a.Player);
    }

    [Fact]
    public void SetRoomProperties_AppliesOnHost_ReachesClients_AndLobbySearch()
    {
        var host = _world.Host("Host", new CreateRoomOptions { Metadata = new() { ["mode"] = "race", ["map"] = "canyon" } });
        var a = _world.Join("A", host);
        ulong lobby = host.Connection!.LobbyId;
        var viewer = _world.AddPeer("Viewer");
        Assert.Single(_world.Await(viewer.Lobby.ListRoomsAsync()).Rooms);

        // 호스트가 아닌 피어의 요청은 무시합니다.
        a.Connection!.SetRoomProperties(isOpen: false);
        _world.RunFor(TimeSpan.FromMilliseconds(100));
        Assert.True(host.Room.IsOpen);
        Assert.True(Network.IsJoinable(lobby));

        host.Connection.SetRoomProperties(isOpen: false, metadata: new() { ["mode"] = "tag" });
        Assert.False(host.Room.IsOpen);
        Assert.Equal(1, host.PropertyChanges);
        _world.Until(() => !a.Room.IsOpen && a.Room.Metadata.Count == 1, "client sees closed room and new metadata");
        Assert.Equal("tag", a.Room.Metadata["mode"]);
        Assert.False(a.Room.Metadata.ContainsKey("map")); // 메타데이터는 통째로 바뀝니다.
        Assert.True(a.PropertyChanges >= 1);

        // 닫힌 룸: Steam 로비가 참가를 막고, 목록에서 사라집니다.
        Assert.False(Network.IsJoinable(lobby));
        Assert.Empty(_world.Await(viewer.Lobby.ListRoomsAsync()).Rooms);
        Assert.Equal("room_closed", _world.AwaitError(viewer.Lobby.JoinLobbyAsync(lobby)).ErrorCode);

        host.Connection.SetRoomProperties(isOpen: true, isVisible: false);
        _world.Until(() => a.Room.IsOpen && !a.Room.IsVisible, "client sees open, hidden room");
        Assert.Empty(_world.Await(viewer.Lobby.ListRoomsAsync()).Rooms);            // 목록에는 없지만
        Assert.Equal(lobby, _world.Await(viewer.Lobby.JoinByCodeAsync(host.Room.Code)).LobbyId); // 코드로는 들어옵니다.

        Assert.Throws<ArgumentException>(() => host.Connection.SetRoomProperties(metadata: new() { [""] = "x" }));
    }

    [Fact]
    public void HostLeaves_HandsLobbyToLowestPingLinkedMember_AndEveryoneMigrates()
    {
        var host = _world.Host("Host");
        var a = _world.Join("A", host);
        var b = _world.Join("B", host);
        Link(a, host);
        Link(b, host);
        // 호스트에서 본 지연: A 80ms, B 30ms.
        Network.PingBetween = (from, to) => from == host.Id && to == a.Id ? 80 : 30;
        var oldHost = host.Player;
        a.Events.Clear();
        b.Events.Clear();

        host.Connection!.Leave();
        _world.Until(() => a.Migrations.Count == 1 && b.Migrations.Count == 1, "both migrated");

        Assert.Equal((b.Player, oldHost, 2u), a.Migrations[0]);
        Assert.Equal((b.Player, oldHost, 2u), b.Migrations[0]);
        Assert.True(b.Connection!.IsHost);
        Assert.False(a.Connection!.IsHost);
        Assert.Equal(2u, a.Room.Epoch);
        Assert.Equal(b.Player, a.Room.Host);
        Assert.Equal(b.Id, Network.OwnerOf(b.Connection.LobbyId));
        Assert.Equal([a.Player, b.Player], a.Room.Members.Keys);
        Assert.Equal([(oldHost, LeaveReason.Left)], a.MembersLeft);

        // 이벤트 순서는 서버 모드와 같습니다: 이전 호스트 이탈 → 호스트 교체 → 새 호스트 기준 링크.
        Assert.Equal(["link-1", "member-1", "host 1->3@2", "link+3"], a.Events);
        Assert.Equal(["link-1", "member-1", "host 1->3@2", "link+2"], b.Events);

        // 새 호스트 기준으로 게임 데이터가 오갑니다.
        Assert.True(a.Connection.Send(b.Player, Packet(5), Delivery.ReliableOrdered));
        _world.Until(() => b.Received.Any(r => r.From == a.Player && r.Data[0] == 5), "new host receives from A");
        Assert.True(b.Connection.Send(a.Player, Packet(6), Delivery.ReliableOrdered));
        _world.Until(() => a.Received.Any(r => r.From == b.Player && r.Data[0] == 6), "A receives from new host");

        // 새 멤버는 이전 호스트의 번호를 다시 쓰지 않습니다.
        var c = _world.Join("C", b);
        Assert.Equal(new PlayerRef(4), c.Player);
        Assert.Equal(2u, c.Room.Epoch);
    }

    [Fact]
    public void HostCrashes_SteamMovesOwnership_AndNewOwnerTakesOver()
    {
        var host = _world.Host("Host");
        var a = _world.Join("A", host);
        var b = _world.Join("B", host);
        Link(a, host);
        Link(b, host);
        var oldHost = host.Player;

        _world.Crash(host);
        _world.Until(() => a.Migrations.Count == 1 && b.Migrations.Count == 1, "both migrated");

        Assert.True(a.Connection!.IsHost); // 가짜 Steam은 먼저 들어온 멤버에게 소유권을 줍니다.
        Assert.Equal((a.Player, oldHost, 2u), b.Migrations[0]);
        Assert.Equal([(oldHost, LeaveReason.Disconnected)], b.MembersLeft);
        Assert.Equal([(oldHost, LeaveReason.Disconnected)], a.MembersLeft);
        Assert.Equal(2, a.Room.PlayerCount);
        Assert.Empty(a.Closed);
        Assert.Empty(b.Closed);
    }

    [Fact]
    public void NewOwnerWithoutGameState_HandsTheLobbyToALinkedMember()
    {
        var host = _world.Host("Host");
        var joining = _world.Join("Joining", host); // 룸에는 들어왔지만 아직 호스트와 게임 데이터를 주고받지 않은 피어
        var b = _world.Join("B", host);
        Link(b, host);
        // Steam이 게임 상태가 없는 피어에게 소유권을 줍니다.
        Network.OwnerPicker = _ => joining.Id;

        _world.Crash(host);
        _world.Until(() => joining.Migrations.Count == 1 && b.Migrations.Count == 1, "migrated");

        // 그 피어는 호스트가 되지 않고, 게임을 이어갈 수 있는 B에게 넘깁니다.
        Assert.True(b.Connection!.IsHost);
        Assert.False(joining.Connection!.IsHost);
        Assert.Equal(b.Player, joining.Room.Host);
        Assert.Equal(2u, joining.Room.Epoch);
        Assert.Equal(b.Id, Network.OwnerOf(b.Connection.LobbyId));
        Assert.Equal([joining.Player, b.Player], b.Room.Members.Keys);
    }

    [Fact]
    public void NewOwnerWithoutGameState_BecomesHost_WhenNobodyElseHasIt()
    {
        var host = _world.Host("Host");
        var a = _world.Join("A", host);
        var b = _world.Join("B", host);

        _world.Crash(host);
        _world.Until(() => a.Migrations.Count == 1 && b.Migrations.Count == 1, "migrated");
        Assert.True(a.Connection!.IsHost);
        Assert.Equal(2u, b.Room.Epoch);
        Assert.Equal(a.Player, b.Room.Host);
    }

    [Fact]
    public void PeerStillJoining_WhenHostLeaves_IsAcceptedByTheNewHost()
    {
        var host = _world.Host("Host");
        var a = _world.Join("A", host);
        Link(a, host);

        // C는 Steam 로비에는 들어왔지만 호스트가 받아 주기 전에 호스트가 떠납니다.
        var c = _world.AddPeer("C");
        var ticket = _world.Await(c.Lobby.JoinLobbyAsync(host.Connection!.LobbyId));
        host.Crashed = true; // 호스트는 C의 입장을 처리하지 못한 채
        Network.Disconnect(host.Platform);
        _world.Connect(c, ticket);

        _world.Until(() => c.Connection!.Room != null && a.Connection!.IsHost, "C accepted by the new host");
        Assert.Equal(a.Player, c.Room.Host);
        Assert.Equal(2u, c.Room.Epoch);
        Assert.Equal(new PlayerRef(3), c.Player);
        Assert.Empty(c.Migrations); // C에게는 처음부터 A가 호스트입니다.
        Assert.Equal([a.Player, c.Player], a.Room.Members.Keys);
    }

    [Fact]
    public void LastMemberLeaves_LobbyDisappears()
    {
        var host = _world.Host("Host");
        var a = _world.Join("A", host);
        ulong lobby = host.Connection!.LobbyId;
        host.Connection.Leave();
        _world.Until(() => a.Connection!.IsHost, "A took over");
        a.Connection!.Leave();
        Assert.False(Network.LobbyExists(lobby));
    }

    [Fact]
    public void LostSteamConnection_ClosesTheRoomConnection()
    {
        var host = _world.Host("Host");
        var a = _world.Join("A", host);

        Network.DropFromLobbies(a.Platform);
        _world.Until(() => a.Closed.Count == 1, "closed");
        Assert.Equal([DisconnectCode.None], a.Closed);
        Assert.True(a.Connection!.IsClosed);
        Assert.Empty(a.Connection.Links.Links);
        _world.Until(() => host.MembersLeft.Count == 1, "host sees A gone");
        Assert.Equal(LeaveReason.Disconnected, host.MembersLeft[0].Reason);
    }

    [Fact]
    public void UnreachableHost_ThatStaysInTheLobby_TimesOut()
    {
        var host = _world.Host("Host");
        var a = _world.Join("A", host);
        Link(a, host);

        // 호스트가 응답하지 않는데 Steam이 로비에서 빼지 않아 소유권도 넘어오지 않는 상황.
        _world.Crash(host, lobbyDelaySeconds: 60);
        a.Connection!.Send(host.Player, Packet(1), Delivery.Unreliable);
        _world.Until(() => a.Closed.Count == 1, "host timeout", TimeSpan.FromSeconds(5));
        Assert.Equal([DisconnectCode.None], a.Closed);
        Assert.Empty(a.Migrations);
    }

    [Fact]
    public void TransientSessionFailure_RecreatesHostLink_AndRecovers()
    {
        var host = _world.Host("Host");
        var a = _world.Join("A", host);
        Link(a, host);
        var before = a.Connection!.HostLink;
        a.Events.Clear();

        Network.BreakSession(a.Platform, host.Id);
        _world.Until(() => a.Events.Contains("link+1"), "host link recreated");
        // 새 링크 객체라서 세션이 Hello를 다시 보냅니다.
        Assert.NotSame(before, a.Connection.HostLink);
        Assert.False(before.IsConnected);

        // 호스트가 보낸 데이터가 다시 도착하면 타이머가 풀려서, 제한 시간이 지나도 연결이 유지됩니다.
        host.Connection!.Send(a.Player, Packet(2), Delivery.ReliableOrdered);
        _world.Until(() => a.Received.Any(r => r.Data[0] == 2), "data after recovery");
        _world.RunFor(TimeSpan.FromSeconds(2));
        Assert.Empty(a.Closed);
        Assert.True(a.Connection.Send(host.Player, Packet(3), Delivery.ReliableOrdered));
        _world.Until(() => host.Received.Any(r => r.Data[0] == 3), "client data after recovery");
    }

    [Fact]
    public void MalformedOrForgedRoomState_IsIgnored()
    {
        var host = _world.Host("Host");
        var a = _world.Join("A", host);
        ulong lobby = host.Connection!.LobbyId;
        string good = Network.DataOf(lobby, SteamLobbyData.KeyState);

        Network.ForceLobbyData(lobby, SteamLobbyData.KeyState, "garbage");
        _world.RunFor(TimeSpan.FromMilliseconds(100));
        Assert.Empty(a.Closed);
        Assert.Equal(2, a.Room.PlayerCount);

        // 더 낮은 epoch/revision으로 되돌린 상태도 적용하지 않습니다.
        Network.ForceLobbyData(lobby, SteamLobbyData.KeyState, $"1;0;{host.Id};2;1:{host.Id}:1:aaaa");
        _world.RunFor(TimeSpan.FromMilliseconds(100));
        Assert.Empty(a.Closed);
        Assert.Equal(2, a.Room.PlayerCount);

        // 로비 소유자가 아닌 계정을 호스트로 적은 같은 epoch의 상태.
        Assert.True(SteamRoomState.TryParse(good, out var forged));
        forged.Host = a.Id;
        forged.Revision += 100;
        Network.ForceLobbyData(lobby, SteamLobbyData.KeyState, forged.Encode());
        _world.RunFor(TimeSpan.FromMilliseconds(100));
        Assert.Equal(host.Player, a.Room.Host);
        Assert.False(a.Connection!.IsHost);
        Assert.Empty(a.Migrations);

        // 호스트는 다음 변경 때 자기 상태를 다시 게시합니다.
        var b = _world.Join("B", host);
        Assert.Equal(new PlayerRef(3), b.Player);
        _world.Until(() => a.Room.PlayerCount == 3, "a sees B");
    }

    [Fact]
    public void Invites_GoThroughSteam()
    {
        var host = _world.Host("Host");
        var friend = _world.AddPeer("Friend");
        ulong lobby = host.Connection!.LobbyId;

        Assert.True(host.Connection.Invite(friend.Id));
        Assert.Equal([(host.Id, lobby, friend.Id)], Network.Invites);
        Assert.False(host.Connection.Invite(424242UL)); // 없는 사용자
        Assert.True(host.Connection.OpenInviteDialog());
        Assert.Equal(1, host.Platform.InviteDialogsOpened);
        host.Platform.OverlayEnabled = false;
        Assert.False(host.Connection.OpenInviteDialog());

        // 친구가 초대를 수락하면 로비 ID가 옵니다. 그 ID로 참가합니다.
        ulong requested = 0;
        friend.Platform.LobbyJoinRequested += id => requested = id;
        Network.RequestJoin(friend.Platform, lobby);
        _world.Until(() => requested != 0, "join requested");
        var ticket = _world.Await(friend.Lobby.JoinLobbyAsync(requested));
        _world.Connect(friend, ticket);
        _world.Until(() => friend.Connection!.Room != null, "friend joined");
        Assert.Equal(new PlayerRef(2), friend.Player);

        host.Connection.Leave();
        Assert.False(host.Connection.Invite(friend.Id));
    }

    [Fact]
    public void Connection_RequiresATicketFromTheLobbyClient_AndStartsOnce()
    {
        var alice = _world.AddPeer("Alice");
        Assert.Throws<ArgumentNullException>(() => new SteamRoomConnection(alice.Platform, null));
        Assert.Throws<ArgumentException>(() => new SteamRoomConnection(alice.Platform, new SteamRoomTicket { LobbyId = 5 }));
        Assert.Throws<ArgumentException>(() => new SteamRoomConnection(alice.Platform, new SteamRoomTicket { Nonce = "abcd" }));

        var ticket = _world.Await(alice.Lobby.CreateRoomAsync());
        var connection = _world.Connect(alice, ticket, start: false);
        Assert.Null(connection.Room);
        Assert.Equal(PlayerRef.None, connection.LocalPlayer);
        Assert.Equal(0u, connection.Epoch);
        connection.Poll(); // 시작 전 Poll은 아무 일도 하지 않습니다.
        connection.Start();
        Assert.NotNull(connection.Room);
        Assert.Throws<InvalidOperationException>(() => connection.Start());
    }
}
