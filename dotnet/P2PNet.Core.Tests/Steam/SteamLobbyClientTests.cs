using P2PNet.Tests;

namespace P2PNet.Core.Tests.Steam;

/// <summary>Steam 로비 클라이언트: 룸 생성, 로비 ID/코드 참가, 목록, 빠른 참가, 오류 코드, 취소와 시간 제한.</summary>
public sealed class SteamLobbyClientTests : IDisposable
{
    private readonly SteamWorld _world = new();

    public void Dispose() => _world.Dispose();

    private FakeSteamNetwork Network => _world.Network;

    [Fact]
    public void CreateRoom_WritesRoomInfoToLobbyData_AndCreatorOwnsTheLobby()
    {
        var alice = _world.AddPeer("Alice");
        var ticket = _world.Await(alice.Lobby.CreateRoomAsync(new CreateRoomOptions
        {
            Name = "  Friday party ",
            MaxPlayers = 4,
            Metadata = new Dictionary<string, string> { ["mode"] = "race", ["Map"] = "canyon" },
        }));

        Assert.True(ticket.Created);
        Assert.True(Network.LobbyExists(ticket.LobbyId));
        Assert.Equal(alice.Id, Network.OwnerOf(ticket.LobbyId));
        Assert.Equal(SteamWorld.AppKey, Network.DataOf(ticket.LobbyId, SteamLobbyData.KeyApp));
        Assert.Equal(ProtocolInfo.Version.ToString(), Network.DataOf(ticket.LobbyId, SteamLobbyData.KeyVersion));
        Assert.Equal("Friday party", Network.DataOf(ticket.LobbyId, SteamLobbyData.KeyName));
        Assert.Equal("1", Network.DataOf(ticket.LobbyId, SteamLobbyData.KeyOpen));
        Assert.Equal("1", Network.DataOf(ticket.LobbyId, SteamLobbyData.KeyVisible));
        Assert.Equal("race", Network.DataOf(ticket.LobbyId, "p2p.m.mode"));

        // 상태: 만든 쪽이 PlayerRef 1번이자 호스트, epoch 1.
        Assert.True(SteamRoomState.TryParse(Network.DataOf(ticket.LobbyId, SteamLobbyData.KeyState), out var state));
        Assert.Equal(1u, state.Epoch);
        Assert.Equal(alice.Id, state.Host);
        Assert.Equal(new PlayerRef(1), state.PlayerOf(alice.Id));

        var room = ticket.Room;
        Assert.Equal(ticket.LobbyId.ToString(), room.RoomId);
        Assert.Equal(SteamLobbyData.CodeLength, room.Code.Length);
        Assert.Equal("Friday party", room.Name);
        Assert.Equal(1, room.PlayerCount);
        Assert.Equal(4, room.MaxPlayers);
        Assert.True(room.IsOpen);
        Assert.True(room.IsVisible);
        Assert.False(room.HasPassword);
        Assert.Equal(new Dictionary<string, string> { ["mode"] = "race", ["Map"] = "canyon" }, room.Metadata);
    }

    [Fact]
    public void CreateRoom_DefaultsNameToPersonaName_AndMaxPlayersToEight()
    {
        var alice = _world.AddPeer("Alice");
        var ticket = _world.Await(alice.Lobby.CreateRoomAsync());
        Assert.Equal("Alice's room", ticket.Room.Name);
        Assert.Equal(ProtocolLimits.MaxPlayersPerRoom, ticket.Room.MaxPlayers);
    }

    [Fact]
    public void CreateRoom_RejectsInvalidOptions_WithoutCreatingALobby()
    {
        var alice = _world.AddPeer("Alice");
        var password = _world.AwaitError(alice.Lobby.CreateRoomAsync(new CreateRoomOptions { Password = new string('p', 65) }));
        Assert.Equal("invalid_request", password.ErrorCode);
        Assert.Contains("password", password.Message);

        Assert.Equal("invalid_request", _world.AwaitError(alice.Lobby.CreateRoomAsync(new CreateRoomOptions { MaxPlayers = 1 })).ErrorCode);
        Assert.Equal("invalid_request", _world.AwaitError(alice.Lobby.CreateRoomAsync(new CreateRoomOptions { MaxPlayers = 9 })).ErrorCode);
        var bigValue = new Dictionary<string, string> { ["k"] = new string('x', 300) };
        Assert.Equal("invalid_request", _world.AwaitError(alice.Lobby.CreateRoomAsync(new CreateRoomOptions { Metadata = bigValue })).ErrorCode);
        Assert.Equal(0, Network.LobbyCount);
    }

    [Fact]
    public void Requests_FailWithSteamUnavailable_WhenSteamIsNotRunning()
    {
        var alice = _world.AddPeer("Alice");
        alice.Platform.Available = false;
        Assert.Equal("steam_unavailable", _world.AwaitError(alice.Lobby.CreateRoomAsync()).ErrorCode);
        Assert.Equal("steam_unavailable", _world.AwaitError(alice.Lobby.JoinByCodeAsync("ABC234")).ErrorCode);
        Assert.Equal("steam_unavailable", _world.AwaitError(alice.Lobby.ListRoomsAsync()).ErrorCode);
        Assert.Equal("steam_unavailable", _world.AwaitError(alice.Lobby.QuickJoinAsync()).ErrorCode);
    }

    [Fact]
    public void CreateRoom_MapsSteamFailures()
    {
        var alice = _world.AddPeer("Alice");
        Network.FailNextCreate = SteamLobbyResult.NoConnection;
        var error = _world.AwaitError(alice.Lobby.CreateRoomAsync());
        Assert.Equal("network_error", error.ErrorCode);
        Assert.Equal(0, error.StatusCode);

        Network.FailNextCreate = SteamLobbyResult.RateLimited;
        Assert.Equal("rate_limited", _world.AwaitError(alice.Lobby.CreateRoomAsync()).ErrorCode);
    }

    [Fact]
    public void JoinByCode_FindsTheRoom_IgnoringCaseSpacesAndDashes()
    {
        var alice = _world.AddPeer("Alice");
        var created = _world.Await(alice.Lobby.CreateRoomAsync());
        string code = created.Room.Code;

        var bob = _world.AddPeer("Bob");
        var joined = _world.Await(bob.Lobby.JoinByCodeAsync($" {code[..3].ToLowerInvariant()}-{code[3..].ToLowerInvariant()} "));
        Assert.Equal(created.LobbyId, joined.LobbyId);
        Assert.False(joined.Created);
        Assert.Equal(2, joined.Room.PlayerCount);
        Assert.Equal([alice.Id, bob.Id], Network.MembersOf(created.LobbyId));
    }

    [Fact]
    public void JoinByCode_UnknownOrMalformedCode_IsRoomNotFound()
    {
        var alice = _world.AddPeer("Alice");
        _world.Await(alice.Lobby.CreateRoomAsync());
        var bob = _world.AddPeer("Bob");
        Assert.Equal("room_not_found", _world.AwaitError(bob.Lobby.JoinByCodeAsync("ZZZZZZ")).ErrorCode);
        Assert.Equal("room_not_found", _world.AwaitError(bob.Lobby.JoinByCodeAsync("not a code")).ErrorCode);
        Assert.Equal(404, _world.AwaitError(bob.Lobby.JoinByCodeAsync("")).StatusCode);
    }

    [Fact]
    public void RoomsOfAnotherAppKey_AreInvisible_AndCannotBeJoined()
    {
        var alice = _world.AddPeer("Alice");
        var created = _world.Await(alice.Lobby.CreateRoomAsync());

        // 같은 Steam App ID(예: 480)를 쓰는 다른 게임.
        var stranger = _world.AddPeer("Stranger", appKey: "other-game");
        Assert.Empty(_world.Await(stranger.Lobby.ListRoomsAsync()).Rooms);
        Assert.Equal("room_not_found", _world.AwaitError(stranger.Lobby.JoinByCodeAsync(created.Room.Code)).ErrorCode);
        // 로비 ID를 알아도 이 앱의 룸이 아니므로 들어갔다가 바로 나옵니다.
        Assert.Equal("room_not_found", _world.AwaitError(stranger.Lobby.JoinLobbyAsync(created.LobbyId)).ErrorCode);
        Assert.Equal([alice.Id], Network.MembersOf(created.LobbyId));
        Assert.Equal(0, stranger.Platform.JoinedLobbyCount);
    }

    [Fact]
    public void JoinLobby_MapsFullClosedAndMissingLobbies()
    {
        var alice = _world.AddPeer("Alice");
        var full = _world.Await(alice.Lobby.CreateRoomAsync(new CreateRoomOptions { MaxPlayers = 2 }));
        var bob = _world.AddPeer("Bob");
        _world.Await(bob.Lobby.JoinLobbyAsync(full.LobbyId));
        var carol = _world.AddPeer("Carol");
        var fullError = _world.AwaitError(carol.Lobby.JoinLobbyAsync(full.LobbyId));
        Assert.Equal("room_full", fullError.ErrorCode);
        Assert.Equal(409, fullError.StatusCode);

        var dave = _world.AddPeer("Dave");
        var closed = _world.Await(dave.Lobby.CreateRoomAsync(new CreateRoomOptions { IsOpen = false }));
        Assert.False(Network.IsJoinable(closed.LobbyId));
        Assert.Equal("room_closed", _world.AwaitError(carol.Lobby.JoinLobbyAsync(closed.LobbyId)).ErrorCode);

        Assert.Equal("room_not_found", _world.AwaitError(carol.Lobby.JoinLobbyAsync(123456789UL)).ErrorCode);
        Assert.Equal("invalid_request", _world.AwaitError(carol.Lobby.JoinLobbyAsync(0)).ErrorCode);
    }

    [Fact]
    public void JoinLobby_OtherProtocolVersion_IsProtocolMismatch_AndLeavesTheLobby()
    {
        var alice = _world.AddPeer("Alice");
        var created = _world.Await(alice.Lobby.CreateRoomAsync());
        alice.Platform.SetLobbyData(created.LobbyId, SteamLobbyData.KeyVersion, (ProtocolInfo.Version + 1).ToString());

        var bob = _world.AddPeer("Bob");
        var error = _world.AwaitError(bob.Lobby.JoinLobbyAsync(created.LobbyId));
        Assert.Equal("protocol_mismatch", error.ErrorCode);
        Assert.Equal([alice.Id], Network.MembersOf(created.LobbyId));
        // 다른 버전의 룸은 목록에도 나오지 않습니다.
        Assert.Empty(_world.Await(bob.Lobby.ListRoomsAsync()).Rooms);
    }

    [Fact]
    public void JoinLobby_BannedAccount_IsRejected_AndLeavesTheLobby()
    {
        var alice = _world.AddPeer("Alice");
        var created = _world.Await(alice.Lobby.CreateRoomAsync());
        var bob = _world.AddPeer("Bob");
        alice.Platform.SetLobbyData(created.LobbyId, SteamLobbyData.KeyBans, bob.Id.ToString());

        var error = _world.AwaitError(bob.Lobby.JoinLobbyAsync(created.LobbyId));
        Assert.Equal("banned", error.ErrorCode);
        Assert.Equal(403, error.StatusCode);
        Assert.Equal([alice.Id], Network.MembersOf(created.LobbyId));
    }

    [Fact]
    public void ListRooms_ShowsVisibleOpenRoomsWithSpace_FilteredAndMostPopulatedFirst()
    {
        var hosts = Enumerable.Range(0, 5).Select(i => _world.AddPeer("Host" + i)).ToArray();
        var race = _world.Await(hosts[0].Lobby.CreateRoomAsync(new CreateRoomOptions { Name = "race", Metadata = new() { ["mode"] = "race" } }));
        var busy = _world.Await(hosts[1].Lobby.CreateRoomAsync(new CreateRoomOptions { Name = "busy", Metadata = new() { ["mode"] = "race" } }));
        var tag = _world.Await(hosts[2].Lobby.CreateRoomAsync(new CreateRoomOptions { Name = "tag", Metadata = new() { ["mode"] = "tag" } }));
        var hidden = _world.Await(hosts[3].Lobby.CreateRoomAsync(new CreateRoomOptions { Name = "hidden", IsVisible = false, Metadata = new() { ["mode"] = "race" } }));
        var friends = _world.Await(hosts[4].Lobby.CreateRoomAsync(new CreateRoomOptions { Name = "friends", SteamLobbyType = SteamLobbyType.FriendsOnly }));
        var guest = _world.AddPeer("Guest");
        _world.Await(guest.Lobby.JoinLobbyAsync(busy.LobbyId));

        var viewer = _world.AddPeer("Viewer");
        var all = _world.Await(viewer.Lobby.ListRoomsAsync());
        Assert.Equal(["busy", "race", "tag"], all.Rooms.Select(r => r.Name));
        Assert.Equal(3, all.Total);
        Assert.Equal(2, all.Rooms[0].PlayerCount);
        Assert.Equal(busy.LobbyId.ToString(), all.Rooms[0].RoomId);

        var races = _world.Await(viewer.Lobby.ListRoomsAsync(new RoomListQuery { Filter = new() { ["mode"] = "race" } }));
        Assert.Equal(["busy", "race"], races.Rooms.Select(r => r.Name));

        var second = _world.Await(viewer.Lobby.ListRoomsAsync(new RoomListQuery { Offset = 1, Limit = 1 }));
        Assert.Equal(["race"], second.Rooms.Select(r => r.Name));
        Assert.Equal(1, second.Offset);

        // 목록에 없는 룸: 코드로는 들어갈 수 있고(검색되는 로비), 친구 전용 로비는 코드로 찾을 수 없습니다.
        Assert.Equal(hidden.LobbyId, _world.Await(viewer.Lobby.JoinByCodeAsync(hidden.Room.Code)).LobbyId);
        Assert.Equal("room_not_found", _world.AwaitError(guest.Lobby.JoinByCodeAsync(friends.Room.Code)).ErrorCode);
        // 친구 전용 로비도 로비 ID(초대, 친구 목록)로는 들어갑니다. 호스트는 멤버의 친구만 받아들입니다(SteamAdmissionTests).
        _world.Connect(hosts[4], friends);
        var invited = _world.AddPeer("Invited");
        Network.MakeFriends(hosts[4].Platform, invited.Platform);
        Assert.Equal(friends.LobbyId, _world.Await(invited.Lobby.JoinLobbyAsync(friends.LobbyId)).LobbyId);
        _ = race;
        _ = tag;
    }

    [Fact]
    public void ListRooms_HidesFullAndClosedRooms()
    {
        var alice = _world.AddPeer("Alice");
        var small = _world.Await(alice.Lobby.CreateRoomAsync(new CreateRoomOptions { MaxPlayers = 2 }));
        var bob = _world.AddPeer("Bob");
        var viewer = _world.AddPeer("Viewer");
        Assert.Single(_world.Await(viewer.Lobby.ListRoomsAsync()).Rooms);

        _world.Await(bob.Lobby.JoinLobbyAsync(small.LobbyId));
        Assert.Empty(_world.Await(viewer.Lobby.ListRoomsAsync()).Rooms);
    }

    [Fact]
    public void QuickJoin_JoinsTheMostPopulatedMatch_OrCreatesOne()
    {
        var alice = _world.AddPeer("Alice");
        var bob = _world.AddPeer("Bob");
        var options = new QuickJoinOptions
        {
            Filter = new() { ["mode"] = "race" },
            CreateIfNone = new CreateRoomOptions { Name = "Quick race", MaxPlayers = 3, IsVisible = false, Metadata = new() { ["map"] = "canyon" } },
        };

        // 맞는 룸이 없으면 만듭니다. 필터가 메타데이터에 합쳐지고, 다음 사람이 찾을 수 있게 공개로 만들어집니다.
        var created = _world.Await(alice.Lobby.QuickJoinAsync(options));
        Assert.True(created.Created);
        Assert.Equal("Quick race", created.Room.Name);
        Assert.Equal(3, created.Room.MaxPlayers);
        Assert.True(created.Room.IsVisible);
        Assert.Equal(new Dictionary<string, string> { ["map"] = "canyon", ["mode"] = "race" }, created.Room.Metadata);

        var joined = _world.Await(bob.Lobby.QuickJoinAsync(options));
        Assert.False(joined.Created);
        Assert.Equal(created.LobbyId, joined.LobbyId);

        // 다른 조건은 맞는 룸이 없습니다.
        var carol = _world.AddPeer("Carol");
        var none = _world.AwaitError(carol.Lobby.QuickJoinAsync(new QuickJoinOptions { Filter = new() { ["mode"] = "tag" } }));
        Assert.Equal("no_room_available", none.ErrorCode);
        Assert.Equal(404, none.StatusCode);
    }

    [Fact]
    public void QuickJoin_PrefersFullerRoom()
    {
        var a = _world.AddPeer("A");
        var b = _world.AddPeer("B");
        var quiet = _world.Await(a.Lobby.CreateRoomAsync());
        var busy = _world.Await(b.Lobby.CreateRoomAsync());
        _world.Await(_world.AddPeer("C").Lobby.JoinLobbyAsync(busy.LobbyId));

        var joined = _world.Await(_world.AddPeer("D").Lobby.QuickJoinAsync());
        Assert.Equal(busy.LobbyId, joined.LobbyId);
        _ = quiet;
    }

    [Fact]
    public void CanceledCreate_LeavesTheLobbyThatArrivesLate()
    {
        var alice = _world.AddPeer("Alice");
        alice.Platform.HoldCallbacks = true; // Steam 응답이 늦는 상황
        using var cts = new CancellationTokenSource();
        var task = alice.Lobby.CreateRoomAsync(cancellationToken: cts.Token);
        _world.RunFor(TimeSpan.FromMilliseconds(20));
        Assert.False(task.IsCompleted);

        cts.Cancel();
        Assert.True(task.IsCanceled);
        // 취소한 뒤에 생성 결과가 오면 로비에서 나와서 빈 로비가 남지 않습니다.
        alice.Platform.HoldCallbacks = false;
        _world.Until(() => Network.LobbyCount == 0, "late lobby left");
        Assert.Equal(0, alice.Platform.JoinedLobbyCount);
    }

    [Fact]
    public void CanceledJoin_LeavesTheLobbyThatArrivesLate()
    {
        var alice = _world.AddPeer("Alice");
        var created = _world.Await(alice.Lobby.CreateRoomAsync());
        var bob = _world.AddPeer("Bob");
        bob.Platform.HoldCallbacks = true;
        using var cts = new CancellationTokenSource();
        var task = bob.Lobby.JoinLobbyAsync(created.LobbyId, cts.Token);
        cts.Cancel();
        Assert.True(task.IsCanceled);
        bob.Platform.HoldCallbacks = false;
        _world.Until(() => Network.MembersOf(created.LobbyId).Count == 1, "bob left the lobby he no longer wants");
    }

    [Fact]
    public void RequestSteps_RunOnThePollingThread_EvenWithASynchronizationContext()
    {
        // Unity 메인 스레드처럼 SynchronizationContext가 있는 스레드에서 폴링합니다. 요청의 뒷부분(로비 데이터 쓰기)이
        // 그 컨텍스트나 스레드 풀로 넘어가면 Steam API가 다른 스레드에서 불립니다.
        var previous = SynchronizationContext.Current;
        var context = new CountingContext();
        SynchronizationContext.SetSynchronizationContext(context);
        try
        {
            var alice = _world.AddPeer("Alice");
            var bob = _world.AddPeer("Bob");
            int thread = Environment.CurrentManagedThreadId;
            var threads = new HashSet<int>();
            alice.Platform.LobbyDataChanged += _ => threads.Add(Environment.CurrentManagedThreadId);

            var create = alice.Lobby.CreateRoomAsync();
            Assert.False(create.IsCompleted);
            alice.Platform.Poll(); // 생성 콜백 하나로 룸 정보 쓰기까지 끝납니다.
            Assert.True(create.IsCompletedSuccessfully);
            var created = _world.Await(create);
            Assert.NotEmpty(Network.DataOf(created.LobbyId, SteamLobbyData.KeyState));

            // 여러 단계(검색 → 참가)를 잇는 요청도 폴링만으로 끝납니다.
            var join = bob.Lobby.JoinByCodeAsync(created.Room.Code);
            for (int i = 0; i < 4 && !join.IsCompleted; i++) bob.Platform.Poll();
            Assert.True(join.IsCompletedSuccessfully);

            alice.Platform.Poll();
            Assert.Equal([thread], threads);
            Assert.Equal(0, context.Posts);
        }
        finally
        {
            SynchronizationContext.SetSynchronizationContext(previous);
        }
    }

    private sealed class CountingContext : SynchronizationContext
    {
        public int Posts;

        public override void Post(SendOrPostCallback d, object? state)
        {
            Interlocked.Increment(ref Posts);
            base.Post(d, state);
        }
    }

    [Fact]
    public void CancelFromAnotherThread_IsAppliedOnThePollingThread()
    {
        var alice = _world.AddPeer("Alice");
        alice.Platform.HoldCallbacks = true;
        using var cts = new CancellationTokenSource();
        var task = alice.Lobby.CreateRoomAsync(cancellationToken: cts.Token);

        var canceller = new Thread(cts.Cancel);
        canceller.Start();
        canceller.Join();
        Assert.False(task.IsCompleted); // 다른 스레드의 취소는 표시만 합니다.

        alice.Lobby.Update();
        Assert.True(task.IsCanceled);
        alice.Platform.HoldCallbacks = false;
        _world.Until(() => Network.LobbyCount == 0, "late lobby left");
    }

    [Fact]
    public void AlreadyCanceledToken_DoesNotTouchSteam()
    {
        var alice = _world.AddPeer("Alice");
        using var cts = new CancellationTokenSource();
        cts.Cancel();
        var task = alice.Lobby.CreateRoomAsync(cancellationToken: cts.Token);
        Assert.True(task.IsCanceled);
        _world.RunFor(TimeSpan.FromMilliseconds(20));
        Assert.Equal(0, Network.LobbyCount);
    }

    [Fact]
    public void Request_TimesOut_WhenSteamDoesNotRespond_AndCleansUpLateResult()
    {
        var alice = _world.AddPeer("Alice");
        alice.Lobby.RequestTimeout = TimeSpan.FromMilliseconds(100);
        alice.Platform.HoldCallbacks = true;
        var error = _world.AwaitError(alice.Lobby.CreateRoomAsync());
        Assert.Equal("network_error", error.ErrorCode);
        Assert.Equal(0, error.StatusCode);

        alice.Platform.HoldCallbacks = false;
        _world.Until(() => Network.LobbyCount == 0, "late lobby left after the timeout");
    }

    [Fact]
    public void Abandon_LeavesTheLobby()
    {
        var alice = _world.AddPeer("Alice");
        var ticket = _world.Await(alice.Lobby.CreateRoomAsync());
        alice.Lobby.Abandon(ticket);
        Assert.Equal(0, Network.LobbyCount);
    }
}
