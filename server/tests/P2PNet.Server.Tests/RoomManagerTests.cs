using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using P2PNet.Server.Rooms;

namespace P2PNet.Server.Tests;

public sealed class ManualTimeProvider : TimeProvider
{
    public DateTimeOffset Now { get; set; } = new(2026, 1, 1, 0, 0, 0, TimeSpan.Zero);
    public override DateTimeOffset GetUtcNow() => Now;
    public void Advance(TimeSpan by) => Now += by;
}

public sealed class SequenceCodeGenerator(params string[] codes) : IRoomCodeGenerator
{
    private int _index;
    public string Next() => codes[Math.Min(_index++, codes.Length - 1)];
}

public class RoomManagerTests
{
    private readonly ManualTimeProvider _time = new();

    private RoomManager CreateManager(IRoomCodeGenerator? codes = null, RoomOptions? options = null) =>
        new(Options.Create(options ?? new RoomOptions { PasswordIterations = 1000 }), codes ?? new RandomRoomCodeGenerator(), _time,
            NullLogger<RoomManager>.Instance);

    /// <summary>Task 5의 UDP 참가를 흉내 냅니다: 티켓을 사용하고 멤버로 추가합니다.</summary>
    private static RoomMember Claim(RoomManager rooms, string ticket)
    {
        Assert.True(rooms.TryRedeemTicket(ticket, (room, t) =>
        {
            var member = new RoomMember
            {
                Player = new PlayerRef(room.NextPlayerId++),
                AccountId = t.AccountId,
                DisplayName = t.DisplayName,
                JoinOrder = room.NextJoinOrder++,
            };
            room.Members.Add(member);
            room.Claimed = true;
            return member;
        }, out var result, out _));
        return result;
    }

    [Fact]
    public void Create_ReturnsRoomAndTicket_WithDefaults()
    {
        var rooms = CreateManager();
        var outcome = rooms.Create(new CreateRoomSpec(), "acc-1", "Alice");
        Assert.True(outcome.Succeeded);
        Assert.Equal("Alice's room", outcome.Room!.Name);
        Assert.Equal(8, outcome.Room.MaxPlayers);
        Assert.True(outcome.Room.IsVisible);
        Assert.Equal(1, outcome.Room.PlayerCount); // 생성자 예약 포함
        Assert.Equal(6, outcome.Room.Code.Length);
        Assert.All(outcome.Room.Code, c => Assert.Contains(c, RandomRoomCodeGenerator.Alphabet));
        Assert.Equal(43, outcome.Ticket!.Token.Length);
    }

    [Theory]
    [InlineData(1)]
    [InlineData(9)]
    public void Create_InvalidMaxPlayers_Rejected(int maxPlayers)
    {
        var outcome = CreateManager().Create(new CreateRoomSpec(MaxPlayers: maxPlayers), "acc", "A");
        Assert.Equal(RoomError.InvalidArgument, outcome.Error);
    }

    [Fact]
    public void Create_OversizedMetadata_Rejected()
    {
        var metadata = Enumerable.Range(0, 5).ToDictionary(i => $"k{i}", _ => new string('x', 250));
        var outcome = CreateManager().Create(new CreateRoomSpec(Metadata: metadata), "acc", "A");
        Assert.Equal(RoomError.InvalidArgument, outcome.Error);
    }

    [Fact]
    public void Create_CodeCollision_RetriesWithNextCode()
    {
        var rooms = CreateManager(new SequenceCodeGenerator("AAAAAA", "AAAAAA", "BBBBBB"));
        var first = rooms.Create(new CreateRoomSpec(), "acc-1", "A");
        var second = rooms.Create(new CreateRoomSpec(), "acc-2", "B");
        Assert.Equal("AAAAAA", first.Room!.Code);
        Assert.Equal("BBBBBB", second.Room!.Code);
    }

    [Fact]
    public void Create_CodeSpaceExhausted_Fails()
    {
        var rooms = CreateManager(new SequenceCodeGenerator("AAAAAA"));
        Assert.True(rooms.Create(new CreateRoomSpec(), "acc-1", "A").Succeeded);
        Assert.Equal(RoomError.TooManyRooms, rooms.Create(new CreateRoomSpec(), "acc-2", "B").Error);
    }

    [Fact]
    public void Create_TooManyUnclaimedRoomsPerAccount_Rejected()
    {
        var rooms = CreateManager(options: new RoomOptions { MaxUnclaimedRoomsPerAccount = 2, PasswordIterations = 1000 });
        Assert.True(rooms.Create(new CreateRoomSpec(), "acc", "A").Succeeded);
        Assert.True(rooms.Create(new CreateRoomSpec(), "acc", "A").Succeeded);
        Assert.Equal(RoomError.TooManyRooms, rooms.Create(new CreateRoomSpec(), "acc", "A").Error);
        Assert.True(rooms.Create(new CreateRoomSpec(), "other", "B").Succeeded);
    }

    [Fact]
    public void Create_ClaimedRoomsStillCountTowardPerAccountCap()
    {
        var rooms = CreateManager(options: new RoomOptions { MaxRoomsPerAccount = 3, PasswordIterations = 1000 });
        var members = new List<(Room Room, RoomMember Member)>();
        for (int i = 0; i < 3; i++)
        {
            var created = rooms.Create(new CreateRoomSpec(), "mallory", "M");
            Assert.True(created.Succeeded);
            var member = Claim(rooms, created.Ticket!.Token);
            Assert.True(rooms.TryGetRoom(created.Room!.RoomId, out var room));
            members.Add((room, member));
        }

        // 참가(claim)한 룸도 계속 계정 상한에 들어갑니다.
        for (int i = 0; i < 5; i++)
            Assert.Equal(RoomError.TooManyRooms, rooms.Create(new CreateRoomSpec(), "mallory", "M").Error);
        var otherMode = new Dictionary<string, string> { ["mode"] = "other" };
        Assert.Equal(RoomError.TooManyRooms, rooms.QuickJoin(otherMode, new CreateRoomSpec(), "mallory", "M").Error);
        Assert.Equal(3, rooms.RoomCount);
        Assert.True(rooms.Create(new CreateRoomSpec(), "alice", "A").Succeeded);

        // 룸 하나에서 나가면 다시 만들 수 있습니다.
        var (left, leftMember) = members[0];
        lock (left.Sync) left.Members.Remove(leftMember);
        Assert.True(rooms.Create(new CreateRoomSpec(), "mallory", "M").Succeeded);
    }

    [Fact]
    public void Join_RejectedWhenAccountAlreadyHoldsMaxRooms()
    {
        var rooms = CreateManager(options: new RoomOptions { MaxRoomsPerAccount = 2, PasswordIterations = 1000 });
        var codes = new List<string>();
        for (int i = 0; i < 3; i++)
        {
            var created = rooms.Create(new CreateRoomSpec(), $"host-{i}", "H");
            Claim(rooms, created.Ticket!.Token);
            codes.Add(created.Room!.Code);
        }

        Claim(rooms, rooms.JoinByCode(codes[0], null, "guest", "G").Ticket!.Token);
        var reserved = rooms.JoinByCode(codes[1], null, "guest", "G"); // 유효한 예약도 셉니다.
        Assert.True(reserved.Succeeded);

        Assert.Equal(RoomError.TooManyRooms, rooms.JoinByCode(codes[2], null, "guest", "G").Error);
        Assert.Equal(RoomError.TooManyRooms, rooms.Create(new CreateRoomSpec(), "guest", "G").Error);
        // 이미 차지한 룸에 다시 참가하는 것은 허용합니다.
        Assert.True(rooms.JoinByCode(codes[0], null, "guest", "G").Succeeded);
        Assert.True(rooms.JoinByCode(codes[1], null, "guest", "G").Succeeded);

        // 예약이 만료되면 자리가 풀립니다.
        _time.Advance(TimeSpan.FromSeconds(new RoomOptions().TicketLifetimeSeconds + 1));
        Assert.True(rooms.JoinByCode(codes[2], null, "guest", "G").Succeeded);
    }

    [Fact]
    public void QuickJoin_AtAccountCap_StillRejoinsHeldRoomBehindFullerRooms()
    {
        var rooms = CreateManager(options: new RoomOptions { MaxRoomsPerAccount = 1, PasswordIterations = 1000 });
        var held = rooms.Create(new CreateRoomSpec(), "me", "Me");
        Claim(rooms, held.Ticket!.Token);

        var fuller = rooms.Create(new CreateRoomSpec(), "host", "Host");
        Claim(rooms, fuller.Ticket!.Token);
        Claim(rooms, rooms.JoinByCode(fuller.Room!.Code, null, "g1", "G1").Ticket!.Token);

        var outcome = rooms.QuickJoin(null, null, "me", "Me");
        Assert.True(outcome.Succeeded);
        Assert.Equal(held.Room!.RoomId, outcome.Room!.RoomId);

        // 차지한 룸이 조건에 맞지 않으면 한도 오류를 돌려줍니다.
        var otherMode = new Dictionary<string, string> { ["mode"] = "x" };
        Assert.True(rooms.TryGetRoom(fuller.Room.RoomId, out var fullerRoom));
        lock (fullerRoom.Sync) fullerRoom.Metadata["mode"] = "x";
        Assert.Equal(RoomError.TooManyRooms, rooms.QuickJoin(otherMode, null, "me", "Me").Error);
    }

    [Fact]
    public void JoinByCode_IsCaseInsensitive_AndIgnoresDashes()
    {
        var rooms = CreateManager(new SequenceCodeGenerator("ABC234"));
        rooms.Create(new CreateRoomSpec(), "host", "Host");
        Assert.True(rooms.JoinByCode("abc-234", null, "guest", "Guest").Succeeded);
        Assert.Equal(RoomError.RoomNotFound, rooms.JoinByCode("ZZZ999", null, "guest", "Guest").Error);
        Assert.Equal(RoomError.RoomNotFound, rooms.JoinByCode("not a code", null, "guest", "Guest").Error);
    }

    [Fact]
    public void JoinByCode_Password_Verified()
    {
        var rooms = CreateManager();
        var created = rooms.Create(new CreateRoomSpec(Password: "secret"), "host", "Host");
        Assert.True(created.Room!.HasPassword);
        Assert.Equal(RoomError.WrongPassword, rooms.JoinByCode(created.Room.Code, null, "g1", "G").Error);
        Assert.Equal(RoomError.WrongPassword, rooms.JoinByCode(created.Room.Code, "Secret", "g1", "G").Error);
        Assert.True(rooms.JoinByCode(created.Room.Code, "secret", "g1", "G").Succeeded);
    }

    [Fact]
    public void JoinByCode_WrongPasswordsFromManyAccounts_LockRoomBeforePbkdf2()
    {
        var rooms = CreateManager(options: new RoomOptions { PasswordIterations = 1000, MaxPasswordFailures = 5, PasswordLockoutSeconds = 10 });
        var created = rooms.Create(new CreateRoomSpec(Password: "secret"), "host", "Host");
        string code = created.Room!.Code;

        // 계정마다 한 번씩 틀려도 룸 단위로 합산됩니다.
        for (int i = 0; i < 4; i++)
            Assert.Equal(RoomError.WrongPassword, rooms.JoinByCode(code, $"guess-{i}", $"attacker-{i}", "M").Error);
        var locked = rooms.JoinByCode(code, "guess-4", "attacker-4", "M");
        Assert.Equal(RoomError.PasswordLocked, locked.Error);
        Assert.Equal(TimeSpan.FromSeconds(10), locked.RetryAfter);
        Assert.Equal(5, rooms.PasswordVerifications);

        // 잠긴 동안에는 새 계정의 시도도, 맞는 비밀번호도 PBKDF2 없이 거절됩니다.
        for (int i = 5; i < 100; i++)
            Assert.Equal(RoomError.PasswordLocked, rooms.JoinByCode(code, $"guess-{i}", $"attacker-{i}", "M").Error);
        Assert.Equal(RoomError.PasswordLocked, rooms.JoinByCode(code, "secret", "friend", "F").Error);
        Assert.Equal(5, rooms.PasswordVerifications);

        _time.Advance(TimeSpan.FromSeconds(10));
        Assert.True(rooms.JoinByCode(code, "secret", "friend", "F").Succeeded);
    }

    [Fact]
    public void JoinByCode_RepeatedLockouts_BackOffUpToMax()
    {
        var rooms = CreateManager(options: new RoomOptions
        {
            PasswordIterations = 1000, MaxPasswordFailures = 2, PasswordLockoutSeconds = 10, PasswordLockoutMaxSeconds = 30,
        });
        string code = rooms.Create(new CreateRoomSpec(Password: "secret"), "host", "Host").Room!.Code;

        foreach (int expected in new[] { 10, 20, 30, 30 })
        {
            Assert.Equal(RoomError.WrongPassword, rooms.JoinByCode(code, "x", "a1", "A").Error);
            var locked = rooms.JoinByCode(code, "y", "a2", "A");
            Assert.Equal(RoomError.PasswordLocked, locked.Error);
            Assert.Equal(TimeSpan.FromSeconds(expected), locked.RetryAfter);
            _time.Advance(TimeSpan.FromSeconds(expected));
        }

        // 맞는 비밀번호가 들어오면 잠금 단계가 처음으로 돌아갑니다.
        Assert.True(rooms.JoinByCode(code, "secret", "friend", "F").Succeeded);
        Assert.Equal(RoomError.WrongPassword, rooms.JoinByCode(code, "x", "a1", "A").Error);
        Assert.Equal(TimeSpan.FromSeconds(10), rooms.JoinByCode(code, "y", "a2", "A").RetryAfter);
    }

    [Fact]
    public void JoinByCode_PasswordLock_DoesNotBlockExistingMembers()
    {
        var rooms = CreateManager(options: new RoomOptions { PasswordIterations = 1000, MaxPasswordFailures = 1 });
        var created = rooms.Create(new CreateRoomSpec(Password: "secret"), "host", "Host");
        string code = created.Room!.Code;
        Claim(rooms, created.Ticket!.Token);

        Assert.Equal(RoomError.PasswordLocked, rooms.JoinByCode(code, "wrong", "attacker", "M").Error);
        Assert.True(rooms.JoinByCode(code, "secret", "host", "Host").Succeeded);
        Assert.Equal(RoomError.PasswordLocked, rooms.JoinByCode(code, "secret", "friend", "F").Error);
    }

    [Fact]
    public void Capacity_CountsMembersAndActiveReservations()
    {
        var rooms = CreateManager();
        var created = rooms.Create(new CreateRoomSpec(MaxPlayers: 3), "host", "Host");
        string code = created.Room!.Code;
        Claim(rooms, created.Ticket!.Token);                              // 멤버 1
        Assert.True(rooms.JoinByCode(code, null, "g1", "G1").Succeeded);   // 예약 1
        Assert.True(rooms.JoinByCode(code, null, "g2", "G2").Succeeded);   // 예약 2 → 가득 참
        Assert.Equal(RoomError.RoomFull, rooms.JoinByCode(code, null, "g3", "G3").Error);

        // 같은 계정의 재요청은 자리를 추가로 쓰지 않습니다.
        Assert.True(rooms.JoinByCode(code, null, "g2", "G2").Succeeded);

        // 예약 만료 후에는 자리가 비고 정리됩니다.
        _time.Advance(TimeSpan.FromSeconds(31));
        Assert.True(rooms.JoinByCode(code, null, "g3", "G3").Succeeded);
    }

    [Fact]
    public void ExistingMember_CanRejoin_EvenWhenClosedOrFull()
    {
        var rooms = CreateManager();
        var created = rooms.Create(new CreateRoomSpec(MaxPlayers: 2), "host", "Host");
        Claim(rooms, created.Ticket!.Token);
        var guestTicket = rooms.JoinByCode(created.Room!.Code, null, "g1", "G1").Ticket!;
        Claim(rooms, guestTicket.Token);
        rooms.TryGetRoom(created.Room.RoomId, out var room);
        lock (room.Sync) room.IsOpen = false;

        Assert.Equal(RoomError.RoomClosed, rooms.JoinByCode(created.Room.Code, null, "g2", "G2").Error);
        Assert.True(rooms.JoinByCode(created.Room.Code, null, "g1", "G1").Succeeded);
    }

    [Fact]
    public void Ticket_IsSingleUse_AndExpires()
    {
        var rooms = CreateManager();
        var created = rooms.Create(new CreateRoomSpec(), "host", "Host");
        string token = created.Ticket!.Token;
        Claim(rooms, token);
        Assert.False(rooms.TryRedeemTicket(token, (_, _) => 0, out _, out var reuseError));
        Assert.Equal(RoomError.InvalidArgument, reuseError);

        var late = rooms.JoinByCode(created.Room!.Code, null, "g1", "G1").Ticket!;
        _time.Advance(TimeSpan.FromSeconds(30));
        Assert.False(rooms.TryRedeemTicket(late.Token, (_, _) => 0, out _, out var expiredError));
        Assert.Equal(RoomError.InvalidArgument, expiredError);
        Assert.False(rooms.TryRedeemTicket("garbage", (_, _) => 0, out _, out _));
    }

    [Fact]
    public void Reissue_InvalidatesPreviousTicketOfSameAccount()
    {
        var rooms = CreateManager();
        var created = rooms.Create(new CreateRoomSpec(), "host", "Host");
        var first = rooms.JoinByCode(created.Room!.Code, null, "g1", "G1").Ticket!;
        var second = rooms.JoinByCode(created.Room.Code, null, "g1", "G1").Ticket!;
        Assert.False(rooms.TryRedeemTicket(first.Token, (_, _) => 0, out _, out _));
        Assert.True(rooms.TryRedeemTicket(second.Token, (_, _) => 0, out _, out _));
    }

    [Fact]
    public void ListPublic_FiltersHiddenClosedFullAndMetadata_SortsByPlayers()
    {
        var rooms = CreateManager();
        // 인원이 같으면 먼저 만든 룸이 앞에 오므로 생성 시각을 벌려 둡니다.
        var big = rooms.Create(new CreateRoomSpec(Name: "big", Metadata: new Dictionary<string, string> { ["mode"] = "race" }), "h1", "H1");
        rooms.JoinByCode(big.Room!.Code, null, "x", "X");
        _time.Advance(TimeSpan.FromSeconds(1));
        rooms.Create(new CreateRoomSpec(Name: "small", Metadata: new Dictionary<string, string> { ["mode"] = "race" }), "h2", "H2");
        _time.Advance(TimeSpan.FromSeconds(1));
        rooms.Create(new CreateRoomSpec(Name: "other", Metadata: new Dictionary<string, string> { ["mode"] = "tag" }), "h3", "H3");
        rooms.Create(new CreateRoomSpec(Name: "hidden", IsVisible: false), "h4", "H4");
        rooms.Create(new CreateRoomSpec(Name: "closed", IsOpen: false), "h5", "H5");
        var full = rooms.Create(new CreateRoomSpec(Name: "full", MaxPlayers: 2), "h6", "H6");
        rooms.JoinByCode(full.Room!.Code, null, "y", "Y");

        var all = rooms.ListPublic(null, 0, 50, out int total);
        Assert.Equal(3, total);
        Assert.Equal(["big", "small", "other"], all.Select(r => r.Name));

        var race = rooms.ListPublic(new Dictionary<string, string> { ["mode"] = "race" }, 0, 50, out int raceTotal);
        Assert.Equal(2, raceTotal);
        Assert.Equal(["big", "small"], race.Select(r => r.Name));

        var page = rooms.ListPublic(null, 1, 1, out _);
        Assert.Equal("small", Assert.Single(page).Name);
    }

    [Fact]
    public void QuickJoin_PrefersFullestMatchingRoom_SkipsPasswordRooms()
    {
        var rooms = CreateManager();
        var locked = rooms.Create(new CreateRoomSpec(Name: "locked", Password: "pw"), "h0", "H0");
        rooms.JoinByCode(locked.Room!.Code, "pw", "a", "A");
        rooms.JoinByCode(locked.Room.Code, "pw", "b", "B");
        var busy = rooms.Create(new CreateRoomSpec(Name: "busy"), "h1", "H1");
        rooms.JoinByCode(busy.Room!.Code, null, "c", "C");
        rooms.Create(new CreateRoomSpec(Name: "quiet"), "h2", "H2");

        var outcome = rooms.QuickJoin(null, null, "me", "Me");
        Assert.Equal("busy", outcome.Room!.Name);
    }

    [Fact]
    public void QuickJoin_NoMatch_CreatesWithFilterMetadata_OrFails()
    {
        var rooms = CreateManager();
        var filter = new Dictionary<string, string> { ["mode"] = "race" };
        Assert.Equal(RoomError.NoRoomAvailable, rooms.QuickJoin(filter, null, "me", "Me").Error);

        var created = rooms.QuickJoin(filter, new CreateRoomSpec(Name: "auto", Password: "ignored"), "me", "Me");
        Assert.True(created.Succeeded);
        Assert.Equal("race", created.Room!.Metadata["mode"]);
        Assert.False(created.Room.HasPassword);

        var joined = rooms.QuickJoin(filter, null, "you", "You");
        Assert.Equal(created.Room.RoomId, joined.Room!.RoomId);
    }

    [Fact]
    public void Cleanup_RemovesUnclaimedRoomsAfterTimeout_AndEmptyClaimedRooms()
    {
        var rooms = CreateManager(options: new RoomOptions { UnclaimedRoomTimeoutSeconds = 60, PasswordIterations = 1000 });
        var unclaimed = rooms.Create(new CreateRoomSpec(), "h1", "H1");
        var claimed = rooms.Create(new CreateRoomSpec(), "h2", "H2");
        var member = Claim(rooms, claimed.Ticket!.Token);

        _time.Advance(TimeSpan.FromSeconds(31)); // 티켓 만료, 아직 룸 유지
        rooms.Cleanup();
        Assert.True(rooms.TryGetRoom(unclaimed.Room!.RoomId, out _));

        _time.Advance(TimeSpan.FromSeconds(30));
        rooms.Cleanup();
        Assert.False(rooms.TryGetRoom(unclaimed.Room.RoomId, out _));
        Assert.Null(rooms.FindByCode(unclaimed.Room.Code));
        Assert.True(rooms.TryGetRoom(claimed.Room!.RoomId, out var room));

        lock (room.Sync) room.Members.Remove(member);
        rooms.Cleanup();
        Assert.False(rooms.TryGetRoom(claimed.Room.RoomId, out _));
    }

    [Fact]
    public void ConcurrentJoins_NeverExceedCapacity()
    {
        var rooms = CreateManager();
        var created = rooms.Create(new CreateRoomSpec(MaxPlayers: 8), "host", "Host");
        int successes = 0;
        Parallel.For(0, 64, i =>
        {
            if (rooms.JoinByCode(created.Room!.Code, null, $"g{i}", "G").Succeeded) Interlocked.Increment(ref successes);
        });
        Assert.Equal(7, successes);
    }
}
