using System.Security.Cryptography;
using P2PNet.Tests;

namespace P2PNet.Core.Tests.Steam;

/// <summary>Steam 모드 입장 제한: 룸 비밀번호, 친구 전용/비공개 룸, 거부 기록, 로비 종류 변경, 친구 룸 목록.</summary>
public sealed class SteamAdmissionTests : IDisposable
{
    private readonly SteamWorld _world = new();

    public void Dispose() => _world.Dispose();

    private FakeSteamNetwork Network => _world.Network;

    private SteamPeer JoinWith(string name, SteamPeer host, string? password)
    {
        var peer = _world.AddPeer(name);
        var ticket = _world.Await(peer.Lobby.JoinLobbyAsync(host.Connection!.LobbyId, password), $"{name} joins");
        _world.Connect(peer, ticket);
        _world.Until(() => peer.Connection!.Room != null, $"{name} enters the room");
        return peer;
    }

    // ---- 비밀번호 ----

    [Fact]
    public void Password_LobbyDataHoldsOnlyTheSalt_AndSummaryShowsIt()
    {
        var host = _world.Host("Host", new CreateRoomOptions { Password = "open sesame" });
        ulong lobby = host.Connection!.LobbyId;

        string salt = Network.DataOf(lobby, SteamLobbyData.KeyPassword);
        Assert.Equal(32, salt.Length);
        Assert.True(SteamLobbyData.TryParseSalt(salt, out _));
        // 비밀번호는 로비 데이터 어디에도 없습니다.
        foreach (string key in new[] { SteamLobbyData.KeyName, SteamLobbyData.KeyState, SteamLobbyData.KeyPassword, SteamLobbyData.KeyCode })
            Assert.DoesNotContain("open sesame", Network.DataOf(lobby, key));
        Assert.True(host.Room.HasPassword);

        var page = _world.Await(_world.AddPeer("Browser").Lobby.ListRoomsAsync());
        Assert.True(Assert.Single(page.Rooms).HasPassword);
    }

    [Fact]
    public void Password_RightPassword_JoinsAndClearsTheProof()
    {
        var host = _world.Host("Host", new CreateRoomOptions { Password = "open sesame" });
        var guest = JoinWith("Guest", host, "open sesame");

        Assert.Equal(new PlayerRef(2), guest.Player);
        Assert.True(guest.Room.HasPassword);
        _world.Until(() => Network.MemberDataOf(host.Connection!.LobbyId, guest.Id, SteamLobbyData.MemberKeyProof) == "", "proof cleared");
    }

    [Fact]
    public void Password_WrongOrMissing_IsRejectedWithWrongPassword()
    {
        var host = _world.Host("Host", new CreateRoomOptions { Password = "open sesame" });
        ulong lobby = host.Connection!.LobbyId;

        var guest = _world.AddPeer("Guest");
        var missing = _world.AwaitError(guest.Lobby.JoinLobbyAsync(lobby));
        Assert.Equal("wrong_password", missing.ErrorCode);
        Assert.Equal(403, missing.StatusCode);

        var wrong = _world.AwaitError(guest.Lobby.JoinLobbyAsync(lobby, "open says me"));
        Assert.Equal("wrong_password", wrong.ErrorCode);
        // 거부된 참가자는 로비를 떠나고, 호스트의 표에는 들어가지 않았습니다.
        _world.Until(() => !Network.MembersOf(lobby).Contains(guest.Id), "rejected guest leaves the lobby");
        Assert.Single(host.Room.Members);
        Assert.Empty(host.MembersJoined);

        // 같은 계정이 맞는 비밀번호로 다시 들어오면 받아들입니다.
        var ticket = _world.Await(guest.Lobby.JoinLobbyAsync(lobby, "open sesame"));
        _world.Connect(guest, ticket);
        _world.Until(() => guest.Connection!.Room != null, "guest joins with the right password");
    }

    [Fact]
    public void Password_RepeatedFailures_LockTheRoomForAWhile()
    {
        var host = _world.Host("Host", new CreateRoomOptions { Password = "pw" });
        ulong lobby = host.Connection!.LobbyId;
        var guest = _world.AddPeer("Guest");

        for (int i = 0; i < 4; i++)
            Assert.Equal("wrong_password", _world.AwaitError(guest.Lobby.JoinLobbyAsync(lobby, "nope" + i)).ErrorCode);
        var locked = _world.AwaitError(guest.Lobby.JoinLobbyAsync(lobby, "nope"));
        Assert.Equal("rate_limited", locked.ErrorCode);
        Assert.Equal(429, locked.StatusCode);

        // 잠긴 동안에는 맞는 비밀번호도 거부합니다.
        Assert.Equal("rate_limited", _world.AwaitError(guest.Lobby.JoinLobbyAsync(lobby, "pw")).ErrorCode);

        _world.RunFor(TimeSpan.FromSeconds(0.6));
        var ticket = _world.Await(guest.Lobby.JoinLobbyAsync(lobby, "pw"));
        Assert.Equal(lobby, ticket.LobbyId);
    }

    [Fact]
    public void Password_ForgedProof_IsRejected()
    {
        // 정상 클라이언트를 거치지 않고 아무 증명이나 쓴 참가자.
        var host = _world.Host("Host", new CreateRoomOptions { Password = "pw" });
        ulong lobby = host.Connection!.LobbyId;
        var intruder = _world.AddPeer("Intruder");
        bool joined = false;
        intruder.Platform.JoinLobby(lobby, result => joined = result == SteamLobbyResult.Ok);
        _world.Until(() => joined, "intruder enters the Steam lobby");
        intruder.Platform.SetLobbyMemberData(lobby, SteamLobbyData.MemberKeyProof, new string('a', 32));
        intruder.Platform.SetLobbyMemberData(lobby, SteamLobbyData.MemberKeyJoin, SteamLobbyData.FormatJoin("01234567"));

        _world.Until(() => Network.DataOf(lobby, SteamLobbyData.KeyDenied).Contains(intruder.Id + ":01234567:w"), "host rejects the forged proof");
        _world.RunFor(TimeSpan.FromSeconds(0.2));
        Assert.Single(host.Room.Members);
    }

    [Fact]
    public void Password_NewHostKeepsCheckingAfterMigration()
    {
        var host = _world.Host("Host", new CreateRoomOptions { Password = "pw" });
        ulong lobby = host.Connection!.LobbyId;
        var member = JoinWith("Member", host, "pw");
        _world.StartSession(host);
        _world.StartSession(member);
        _world.Until(() => host.Room.Members[member.Player].Link == LinkType.Steam, "member linked");

        host.Connection!.Leave();
        host.Crashed = true;
        _world.Until(() => member.Connection!.IsHost, "member takes over");

        var stranger = _world.AddPeer("Stranger");
        Assert.Equal("wrong_password", _world.AwaitError(stranger.Lobby.JoinLobbyAsync(lobby, "guess")).ErrorCode);
        var friend = JoinWith("Friend", member, "pw");
        Assert.Equal(2, member.Room.Members.Count);
        Assert.True(friend.Room.HasPassword);
    }

    [Fact]
    public void Password_IsRequiredForCodeJoin_AndQuickJoinSkipsPasswordRooms()
    {
        var host = _world.Host("Host", new CreateRoomOptions { Password = "pw" });
        var guest = _world.AddPeer("Guest");

        Assert.Equal("wrong_password", _world.AwaitError(guest.Lobby.JoinByCodeAsync(host.Room.Code)).ErrorCode);
        var ticket = _world.Await(guest.Lobby.JoinByCodeAsync(host.Room.Code, "pw"));
        _world.Connect(guest, ticket);
        _world.Until(() => guest.Connection!.Room != null, "guest joins by code");

        var quick = _world.AddPeer("Quick");
        Assert.Equal("no_room_available", _world.AwaitError(quick.Lobby.QuickJoinAsync()).ErrorCode);
    }

    [Fact]
    public void PasswordKey_MatchesPbkdf2Sha256_AndProofIsBoundToAccountAndNonce()
    {
        byte[] salt = Enumerable.Range(1, 16).Select(i => (byte)i).ToArray();
        byte[] key = SteamLobbyData.DerivePasswordKey("pässwörd", salt);
        byte[] expected = Rfc2898DeriveBytes.Pbkdf2("pässwörd"u8.ToArray(), salt, SteamLobbyData.PasswordIterations, HashAlgorithmName.SHA256, 32);
        Assert.Equal(expected, key);

        string proof = SteamLobbyData.ComputeJoinProof(key, 10, 20, "abcdef01");
        Assert.Equal(32, proof.Length);
        Assert.True(SteamLobbyData.VerifyJoinProof(key, 10, 20, "abcdef01", proof));
        Assert.True(SteamLobbyData.VerifyJoinProof(key, 10, 20, "abcdef01", proof.ToUpperInvariant()));
        Assert.False(SteamLobbyData.VerifyJoinProof(key, 10, 21, "abcdef01", proof));
        Assert.False(SteamLobbyData.VerifyJoinProof(key, 10, 20, "abcdef02", proof));
        Assert.False(SteamLobbyData.VerifyJoinProof(key, 11, 20, "abcdef01", proof));
        Assert.False(SteamLobbyData.VerifyJoinProof(SteamLobbyData.DerivePasswordKey("other", salt), 10, 20, "abcdef01", proof));
        Assert.False(SteamLobbyData.VerifyJoinProof(key, 10, 20, "abcdef01", ""));
    }

    [Fact]
    public void DeniedList_RoundTrips_AndFormatIsStable()
    {
        var denied = new List<SteamDenial>
        {
            new(76561198000000002UL, "0a1b2c3d", SteamDenyReason.WrongPassword),
            new(76561198000000003UL, "ffffffff", SteamDenyReason.NotFriend),
        };
        string text = SteamLobbyData.FormatDenied(denied);
        // 형식이 바뀌면 이미 떠 있는 다른 버전의 피어와 맞지 않게 됩니다(docs/protocol.md 8장).
        Assert.Equal("76561198000000002:0a1b2c3d:w,76561198000000003:ffffffff:f", text);

        var parsed = new List<SteamDenial>();
        SteamLobbyData.ParseDenied(text + ",garbage,5:zz:w,6:aa:x", parsed);
        Assert.Equal(2, parsed.Count);
        Assert.Equal(SteamDenyReason.NotFriend, parsed[1].Reason);
        Assert.Equal("ffffffff", parsed[1].Nonce);
    }

    // ---- 친구 전용 / 비공개 ----

    [Theory]
    [InlineData(SteamLobbyType.FriendsOnly, "friends_only")]
    [InlineData(SteamLobbyType.Private, "invite_only")]
    public void RestrictedRoom_RejectsStrangers(SteamLobbyType type, string errorCode)
    {
        var host = _world.Host("Host", new CreateRoomOptions { SteamLobbyType = type });
        Assert.Equal(type, host.Room.SteamLobbyType);
        Assert.Equal(type, Network.TypeOf(host.Connection!.LobbyId));

        var stranger = _world.AddPeer("Stranger");
        var error = _world.AwaitError(stranger.Lobby.JoinLobbyAsync(host.Connection!.LobbyId));
        Assert.Equal(errorCode, error.ErrorCode);
        Assert.Equal(403, error.StatusCode);
        Assert.Single(host.Room.Members);
    }

    [Fact]
    public void FriendsOnlyRoom_AcceptsFriendsOfTheHost_AndFriendsVouchedByMembers()
    {
        var host = _world.Host("Host", new CreateRoomOptions { SteamLobbyType = SteamLobbyType.FriendsOnly });
        ulong lobby = host.Connection!.LobbyId;

        var friend = _world.AddPeer("Friend");
        Network.MakeFriends(host.Platform, friend.Platform);
        var ticket = _world.Await(friend.Lobby.JoinLobbyAsync(lobby));
        _world.Connect(friend, ticket);
        _world.Until(() => friend.Connection!.Room != null, "host's friend joins");

        // 호스트와는 친구가 아니지만 이미 들어온 멤버의 친구.
        var friendOfFriend = _world.AddPeer("FriendOfFriend");
        Network.MakeFriends(friend.Platform, friendOfFriend.Platform);
        var second = _world.Await(friendOfFriend.Lobby.JoinLobbyAsync(lobby));
        _world.Connect(friendOfFriend, second);
        _world.Until(() => friendOfFriend.Connection!.Room != null, "friend of a member joins");
        Assert.Equal(3, host.Room.PlayerCount);
        // 보증은 받아들여진 뒤 지웁니다.
        _world.Until(() => Network.MemberDataOf(lobby, friend.Id, SteamLobbyData.MemberKeyVouch) == "", "vouch cleared");
    }

    [Fact]
    public void FriendsOnlyRoom_WithPassword_NeedsBoth()
    {
        var host = _world.Host("Host", new CreateRoomOptions { SteamLobbyType = SteamLobbyType.FriendsOnly, Password = "pw" });
        ulong lobby = host.Connection!.LobbyId;
        var friend = _world.AddPeer("Friend");
        Network.MakeFriends(host.Platform, friend.Platform);

        Assert.Equal("wrong_password", _world.AwaitError(friend.Lobby.JoinLobbyAsync(lobby, "bad")).ErrorCode);
        var stranger = _world.AddPeer("Stranger");
        Assert.Equal("friends_only", _world.AwaitError(stranger.Lobby.JoinLobbyAsync(lobby, "pw")).ErrorCode);
        Assert.Equal(lobby, _world.Await(friend.Lobby.JoinLobbyAsync(lobby, "pw")).LobbyId);
    }

    [Fact]
    public void SetLobbyType_ChangesSteamTypeAndRoomView_ForEveryone()
    {
        var host = _world.Host("Host");
        var guest = _world.Join("Guest", host);
        Assert.Equal(SteamLobbyType.Public, guest.Room.SteamLobbyType);

        Assert.True(host.Connection!.SetLobbyType(SteamLobbyType.FriendsOnly));
        Assert.Equal(SteamLobbyType.FriendsOnly, Network.TypeOf(host.Connection.LobbyId));
        Assert.Equal(SteamLobbyType.FriendsOnly, host.Room.SteamLobbyType);
        _world.Until(() => guest.Room.SteamLobbyType == SteamLobbyType.FriendsOnly, "guest sees the new type");

        // 이제 낯선 사람은 들어올 수 없습니다.
        var stranger = _world.AddPeer("Stranger");
        Assert.Equal("friends_only", _world.AwaitError(stranger.Lobby.JoinLobbyAsync(host.Connection.LobbyId)).ErrorCode);

        // 호스트가 아니면 바꿀 수 없습니다.
        Assert.False(guest.Connection!.SetLobbyType(SteamLobbyType.Public));
        Assert.Equal(SteamLobbyType.FriendsOnly, Network.TypeOf(host.Connection.LobbyId));
    }

    [Fact]
    public void ListFriendRooms_ShowsRoomsWithFriends_ButNotPrivateOnes()
    {
        var me = _world.AddPeer("Me");
        var publicHost = _world.Host("PublicHost", new CreateRoomOptions { Name = "Public", IsVisible = false });
        var friendsHost = _world.Host("FriendsHost", new CreateRoomOptions { Name = "Friends", SteamLobbyType = SteamLobbyType.FriendsOnly });
        var privateHost = _world.Host("PrivateHost", new CreateRoomOptions { Name = "Private", SteamLobbyType = SteamLobbyType.Private });
        _world.Host("StrangerHost", new CreateRoomOptions { Name = "Stranger" });
        foreach (var host in new[] { publicHost, friendsHost, privateHost }) Network.MakeFriends(me.Platform, host.Platform);

        var rooms = _world.Await(me.Lobby.ListFriendRoomsAsync());
        Assert.Equal(["Friends", "Public"], rooms.Select(r => r.Name).OrderBy(n => n));
        Assert.Equal(SteamLobbyType.FriendsOnly, rooms.Single(r => r.Name == "Friends").SteamLobbyType);
    }

    [Fact]
    public void RejectedPeer_ConnectionClosesWithRejected()
    {
        // 판정을 기다리지 않고 바로 연결을 시작한 피어도 거부를 보고 끝냅니다.
        var host = _world.Host("Host", new CreateRoomOptions { SteamLobbyType = SteamLobbyType.Private });
        ulong lobby = host.Connection!.LobbyId;
        var stranger = _world.AddPeer("Stranger");
        bool joined = false;
        stranger.Platform.JoinLobby(lobby, result => joined = result == SteamLobbyResult.Ok);
        _world.Until(() => joined, "stranger enters the Steam lobby");
        string nonce = SteamLobbyData.NewNonce();
        stranger.Platform.SetLobbyMemberData(lobby, SteamLobbyData.MemberKeyJoin, SteamLobbyData.FormatJoin(nonce));
        var ticket = new SteamRoomTicket { LobbyId = lobby, Room = new RoomSummary(), Nonce = nonce };
        _world.Connect(stranger, ticket);

        _world.Until(() => stranger.Connection!.IsClosed, "stranger's connection closes");
        Assert.Equal([DisconnectCode.Rejected], stranger.Closed);
    }
}
