using System.Collections.Concurrent;
using Microsoft.Extensions.Options;

namespace P2PNet.Server.Rooms;

public enum RoomError
{
    None,
    InvalidArgument,
    RoomNotFound,
    WrongPassword,
    RoomFull,
    RoomClosed,
    TooManyRooms,
    NoRoomAvailable,
    Banned,
    PasswordLocked,
}

/// <summary>룸 생성 요청 (검증 전 값).</summary>
public sealed record CreateRoomSpec(
    string? Name = null,
    int? MaxPlayers = null,
    bool? IsVisible = null,
    bool? IsOpen = null,
    string? Password = null,
    IReadOnlyDictionary<string, string>? Metadata = null);

/// <summary>참가 결과: 룸 정보 + 티켓, 또는 오류.</summary>
public sealed record JoinOutcome(RoomError Error, string? Message, RoomInfo? Room, JoinTicket? Ticket, TimeSpan? RetryAfter = null)
{
    public bool Succeeded => Error == RoomError.None;
    public static JoinOutcome Fail(RoomError error, string message) => new(error, message, null, null);
}

/// <summary>
/// 메모리 기반 룸 저장소. 룸 코드/ID 색인과 참가 티켓 색인을 관리합니다.
/// 개별 룸 변경은 해당 룸의 lock 안에서 합니다.
/// </summary>
public sealed class RoomManager(IOptions<RoomOptions> options, IRoomCodeGenerator codes, TimeProvider time, ILogger<RoomManager> logger)
{
    private const int MaxCodeAttempts = 16;
    private const int AccountLockStripes = 64;

    private readonly ConcurrentDictionary<string, Room> _byId = new(StringComparer.Ordinal);
    private readonly ConcurrentDictionary<string, Room> _byCode = new(StringComparer.Ordinal);
    private readonly ConcurrentDictionary<string, JoinTicket> _tickets = new(StringComparer.Ordinal);
    private readonly object _createLock = new();

    private long _passwordVerifications;

    // 계정별 룸 수 검사와 티켓 발급 사이에 같은 계정의 다른 요청이 끼어들지 않게 합니다.
    // lock 순서: 계정 lock → _createLock → room.Sync.
    private readonly object[] _accountLocks = Enumerable.Range(0, AccountLockStripes).Select(_ => new object()).ToArray();

    private RoomOptions Options => options.Value;

    /// <summary>PBKDF2 비밀번호 검증을 실제로 실행한 횟수. 잠금이 검증 전에 걸리는지 테스트에서 확인합니다.</summary>
    internal long PasswordVerifications => Interlocked.Read(ref _passwordVerifications);
    private DateTimeOffset Now => time.GetUtcNow();

    public int RoomCount => _byId.Count;

    public bool TryGetRoom(string roomId, out Room room) => _byId.TryGetValue(roomId, out room!);

    public Room? FindByCode(string code)
    {
        string? normalized = RandomRoomCodeGenerator.Normalize(code);
        return normalized != null && _byCode.TryGetValue(normalized, out var room) ? room : null;
    }

    public IEnumerable<Room> AllRooms => _byId.Values;

    public JoinOutcome Create(CreateRoomSpec spec, string accountId, string displayName)
    {
        var validation = Validate(spec, displayName, out string name, out int maxPlayers);
        if (validation != null) return JoinOutcome.Fail(RoomError.InvalidArgument, validation);

        PasswordHash? password = string.IsNullOrEmpty(spec.Password) ? null : RoomSecurity.HashPassword(spec.Password, Options.PasswordIterations);

        Room room;
        JoinOutcome outcome;
        lock (AccountLock(accountId))
        lock (_createLock)
        {
            if (_byId.Count >= Options.MaxRooms)
                return JoinOutcome.Fail(RoomError.TooManyRooms, "server room limit reached");
            if (CountUnclaimedRoomsOf(accountId) >= Options.MaxUnclaimedRoomsPerAccount)
                return JoinOutcome.Fail(RoomError.TooManyRooms, "too many rooms waiting for players; join one of them first");
            if (RoomsHeldBy(accountId).Count >= Options.MaxRoomsPerAccount)
                return JoinOutcome.Fail(RoomError.TooManyRooms, TooManyRoomsHeldMessage);

            string? code = null;
            for (int i = 0; i < MaxCodeAttempts && code == null; i++)
            {
                string candidate = codes.Next();
                if (!_byCode.ContainsKey(candidate)) code = candidate;
            }
            if (code == null) return JoinOutcome.Fail(RoomError.TooManyRooms, "could not allocate a room code");

            room = new Room(RoomSecurity.NewRoomId(), code, accountId, Now)
            {
                Name = name,
                MaxPlayers = maxPlayers,
                IsVisible = spec.IsVisible ?? true,
                IsOpen = spec.IsOpen ?? true,
                Password = password,
                Metadata = spec.Metadata is null ? new(StringComparer.Ordinal) : new(spec.Metadata, StringComparer.Ordinal),
            };
            _byCode[code] = room;
            _byId[room.Id] = room;

            // 계정 lock을 잡은 채로 생성자 예약을 걸어야 같은 계정의 동시 요청이 상한을 넘지 못합니다.
            lock (room.Sync) outcome = IssueTicket(room, accountId, displayName);
        }

        logger.LogInformation("Room {RoomId} ({Code}) created by {Account}", room.Id, room.Code, accountId);
        return outcome;
    }

    public JoinOutcome JoinByCode(string? code, string? password, string accountId, string displayName)
    {
        var room = code is null ? null : FindByCode(code);
        if (room is null) return JoinOutcome.Fail(RoomError.RoomNotFound, "room not found");
        lock (AccountLock(accountId))
        {
            var held = RoomsHeldBy(accountId);
            lock (room.Sync)
            {
                if (room.Removed) return JoinOutcome.Fail(RoomError.RoomNotFound, "room not found");
                var passwordFailure = CheckPasswordLocked(room, password, accountId);
                if (passwordFailure is not null) return passwordFailure;
                return TryJoinLocked(room, accountId, displayName, held);
            }
        }
    }

    /// <summary>필터(메타데이터 완전 일치)에 맞는 공개 룸 중 사람이 가장 많은 룸에 참가합니다. 없으면 create가 있을 때 새로 만듭니다.</summary>
    public JoinOutcome QuickJoin(IReadOnlyDictionary<string, string>? filter, CreateRoomSpec? createIfNone, string accountId, string displayName)
    {
        lock (AccountLock(accountId)) return QuickJoinLocked(filter, createIfNone, accountId, displayName);
    }

    private JoinOutcome QuickJoinLocked(IReadOnlyDictionary<string, string>? filter, CreateRoomSpec? createIfNone, string accountId, string displayName)
    {
        var held = RoomsHeldBy(accountId);
        DateTimeOffset now = Now;
        var candidates = new List<(Room Room, int Count, DateTimeOffset Created)>();
        foreach (var room in _byId.Values)
        {
            lock (room.Sync)
            {
                if (!IsJoinablePublic(room, now, filter)) continue;
                candidates.Add((room, room.OccupiedSlots(now), room.CreatedAt));
            }
        }

        JoinOutcome? limited = null;
        foreach (var candidate in candidates.OrderByDescending(c => c.Count).ThenBy(c => c.Created))
        {
            lock (candidate.Room.Sync)
            {
                // 목록을 만든 뒤 상태가 바뀌었을 수 있어 다시 확인합니다.
                if (!IsJoinablePublic(candidate.Room, Now, filter)) continue;
                var outcome = TryJoinLocked(candidate.Room, accountId, displayName, held);
                if (outcome.Succeeded) return outcome;
                // 한도에 걸려도 뒤쪽에 이미 차지한 룸(재참가 가능)이 있을 수 있어 계속 찾습니다.
                if (outcome.Error == RoomError.TooManyRooms) limited = outcome;
            }
        }

        if (createIfNone is null) return limited ?? JoinOutcome.Fail(RoomError.NoRoomAvailable, "no matching public room");
        var spec = createIfNone;
        if (filter != null && filter.Count > 0)
        {
            // 새 룸은 필터 조건을 메타데이터로 갖게 해서 다음 빠른 참가 대상이 되게 합니다.
            var metadata = new Dictionary<string, string>(spec.Metadata ?? new Dictionary<string, string>(), StringComparer.Ordinal);
            foreach (var pair in filter) metadata[pair.Key] = pair.Value;
            spec = spec with { Metadata = metadata, Password = null, IsVisible = true, IsOpen = true };
        }
        return Create(spec, accountId, displayName);
    }

    public IReadOnlyList<RoomInfo> ListPublic(IReadOnlyDictionary<string, string>? filter, int offset, int limit, out int total)
    {
        DateTimeOffset now = Now;
        var rooms = new List<RoomInfo>();
        foreach (var room in _byId.Values)
        {
            lock (room.Sync)
            {
                if (IsListable(room, now, filter)) rooms.Add(room.ToInfo(now));
            }
        }
        total = rooms.Count;
        return rooms
            .OrderByDescending(r => r.PlayerCount)
            .ThenBy(r => r.CreatedAt)
            .ThenBy(r => r.RoomId, StringComparer.Ordinal)
            .Skip(Math.Max(0, offset))
            .Take(Math.Clamp(limit, 1, RoomOptions.MaxListLimit))
            .ToList();
    }

    /// <summary>
    /// 티켓을 1회 사용 처리합니다. 유효하면 룸 lock을 잡은 상태에서 claim 콜백을 호출하고 결과를 돌려줍니다.
    /// 예약된 자리는 콜백 안에서 멤버로 전환해야 합니다(예약과 멤버 추가 사이에 다른 참가가 끼어들지 않게).
    /// </summary>
    public bool TryRedeemTicket<T>(string? token, Func<Room, JoinTicket, T> claim, out T result, out RoomError error)
    {
        result = default!;
        error = RoomError.None;
        if (string.IsNullOrEmpty(token) || !_tickets.TryRemove(token, out var ticket))
        {
            error = RoomError.InvalidArgument;
            return false;
        }
        if (!_byId.TryGetValue(ticket.RoomId, out var room))
        {
            error = RoomError.RoomNotFound;
            return false;
        }
        lock (room.Sync)
        {
            if (room.PendingTickets.TryGetValue(ticket.AccountId, out var pending) && pending.Token == ticket.Token)
                room.PendingTickets.Remove(ticket.AccountId);
            if (room.Removed)
            {
                error = RoomError.RoomNotFound;
                return false;
            }
            if (ticket.ExpiresAt <= Now)
            {
                error = RoomError.InvalidArgument;
                return false;
            }
            result = claim(room, ticket);
            return true;
        }
    }

    /// <summary>룸을 색인에서 제거합니다. 호출자는 room.Sync를 잡고 있어야 합니다.</summary>
    public void RemoveLocked(Room room, string reason)
    {
        if (room.Removed) return;
        room.Removed = true;
        foreach (var ticket in room.PendingTickets.Values) _tickets.TryRemove(ticket.Token, out _);
        room.PendingTickets.Clear();
        _byId.TryRemove(room.Id, out _);
        _byCode.TryRemove(new KeyValuePair<string, Room>(room.Code, room));
        logger.LogInformation("Room {RoomId} ({Code}) removed: {Reason}", room.Id, room.Code, reason);
    }

    /// <summary>만료 티켓과 버려진 룸을 정리합니다. <see cref="RoomJanitor"/>가 주기적으로 호출합니다.</summary>
    public void Cleanup()
    {
        DateTimeOffset now = Now;
        foreach (var pair in _tickets)
            if (pair.Value.ExpiresAt <= now) _tickets.TryRemove(pair);

        var unclaimedCutoff = now - TimeSpan.FromSeconds(Options.UnclaimedRoomTimeoutSeconds);
        foreach (var room in _byId.Values)
        {
            lock (room.Sync)
            {
                foreach (var accountId in room.PendingTickets.Where(p => p.Value.ExpiresAt <= now).Select(p => p.Key).ToList())
                    room.PendingTickets.Remove(accountId);

                if (room.Members.Count > 0 || room.PendingTickets.Count > 0) continue;
                if (room.Claimed)
                    RemoveLocked(room, "empty");
                else if (room.CreatedAt <= unclaimedCutoff)
                    RemoveLocked(room, "never claimed");
            }
        }
    }

    /// <summary>
    /// 룸 비밀번호를 확인합니다. 호출자는 room.Sync를 잡고 있어야 합니다.
    /// 연속으로 틀리면 룸 단위로 잠그고, 잠긴 동안에는 PBKDF2를 돌리지 않고 바로 거절합니다.
    /// 계정을 여러 개 만들어 나눠 시도해도 룸 하나에 대한 추측 속도와 CPU 사용량이 제한됩니다.
    /// 이미 멤버인 계정(재접속)은 잠금 대상이 아니고 실패도 세지 않습니다.
    /// </summary>
    private JoinOutcome? CheckPasswordLocked(Room room, string? password, string accountId)
    {
        if (room.Password is null) return null;
        DateTimeOffset now = Now;
        bool member = room.FindMemberByAccount(accountId) is not null;
        if (!member && room.PasswordLockedUntil > now)
            return PasswordLockedOutcome(room.PasswordLockedUntil - now);

        Interlocked.Increment(ref _passwordVerifications);
        if (RoomSecurity.Verify(room.Password, password))
        {
            if (!member)
            {
                room.PasswordFailures = 0;
                room.PasswordLockouts = 0;
            }
            return null;
        }
        if (member) return JoinOutcome.Fail(RoomError.WrongPassword, "wrong password");

        room.PasswordFailures++;
        if (room.PasswordFailures >= Math.Max(1, Options.MaxPasswordFailures))
        {
            // 잠글 때마다 잠금 시간을 두 배로 늘립니다(상한 PasswordLockoutMaxSeconds).
            double baseSeconds = Math.Max(1, Options.PasswordLockoutSeconds);
            double seconds = Math.Min(Math.Max(baseSeconds, Options.PasswordLockoutMaxSeconds), baseSeconds * Math.Pow(2, room.PasswordLockouts));
            room.PasswordFailures = 0;
            room.PasswordLockouts = Math.Min(room.PasswordLockouts + 1, 30);
            room.PasswordLockedUntil = now.AddSeconds(seconds);
            logger.LogWarning("Room {RoomId} ({Code}) password locked for {Seconds}s after repeated failures", room.Id, room.Code, seconds);
            return PasswordLockedOutcome(TimeSpan.FromSeconds(seconds));
        }
        return JoinOutcome.Fail(RoomError.WrongPassword, "wrong password");
    }

    private static JoinOutcome PasswordLockedOutcome(TimeSpan retryAfter) =>
        new(RoomError.PasswordLocked, "too many wrong passwords for this room; try again later", null, null, retryAfter);

    /// <param name="held">호출 전에 계정 lock 안에서 구한 <see cref="RoomsHeldBy"/> 결과.</param>
    private JoinOutcome TryJoinLocked(Room room, string accountId, string displayName, HashSet<Room> held)
    {
        if (room.BannedAccounts.Contains(accountId)) return JoinOutcome.Fail(RoomError.Banned, "you were kicked from this room");
        // 이미 차지한 룸에 다시 참가하는 것은 룸 수를 늘리지 않습니다.
        if (!held.Contains(room) && held.Count >= Options.MaxRoomsPerAccount)
            return JoinOutcome.Fail(RoomError.TooManyRooms, TooManyRoomsHeldMessage);
        bool alreadyMember = room.FindMemberByAccount(accountId) is not null;
        if (!alreadyMember)
        {
            if (!room.IsOpen) return JoinOutcome.Fail(RoomError.RoomClosed, "room is closed");
            // 같은 계정의 기존 예약은 새 티켓으로 대체하므로 정원 계산에서 뺍니다.
            int occupied = room.OccupiedSlots(Now);
            if (room.PendingTickets.TryGetValue(accountId, out var existing) && existing.ExpiresAt > Now) occupied--;
            if (occupied >= room.MaxPlayers) return JoinOutcome.Fail(RoomError.RoomFull, "room is full");
        }
        return IssueTicket(room, accountId, displayName);
    }

    private JoinOutcome IssueTicket(Room room, string accountId, string displayName)
    {
        if (room.PendingTickets.TryGetValue(accountId, out var previous))
            _tickets.TryRemove(previous.Token, out _);
        var ticket = new JoinTicket(RoomSecurity.NewToken(), room.Id, accountId, displayName, Now.AddSeconds(Options.TicketLifetimeSeconds));
        room.PendingTickets[accountId] = ticket;
        _tickets[ticket.Token] = ticket;
        return new JoinOutcome(RoomError.None, null, room.ToInfo(Now), ticket);
    }

    private const string TooManyRoomsHeldMessage = "too many rooms for this account; leave one first";

    private object AccountLock(string accountId) =>
        _accountLocks[(uint)StringComparer.Ordinal.GetHashCode(accountId) % AccountLockStripes];

    /// <summary>
    /// 계정이 차지한 살아 있는 룸: 멤버인 룸, 유효한 참가 예약이 있는 룸, 만들었지만 아직 아무도 참가하지 않은 룸.
    /// 룸 lock을 하나씩 잡으므로 다른 룸 lock을 잡은 채로 부르면 안 됩니다.
    /// </summary>
    private HashSet<Room> RoomsHeldBy(string accountId)
    {
        DateTimeOffset now = Now;
        var held = new HashSet<Room>(ReferenceEqualityComparer.Instance);
        foreach (var room in _byId.Values)
        {
            lock (room.Sync)
            {
                if (room.Removed) continue;
                bool holds = (room.CreatorAccountId == accountId && !room.Claimed)
                    || room.FindMemberByAccount(accountId) is not null
                    || (room.PendingTickets.TryGetValue(accountId, out var ticket) && ticket.ExpiresAt > now);
                if (holds) held.Add(room);
            }
        }
        return held;
    }

    private int CountUnclaimedRoomsOf(string accountId)
    {
        int count = 0;
        foreach (var room in _byId.Values)
            if (room.CreatorAccountId == accountId && !room.Claimed && !room.Removed) count++;
        return count;
    }

    private static bool IsListable(Room room, DateTimeOffset now, IReadOnlyDictionary<string, string>? filter) =>
        !room.Removed && room.IsVisible && room.IsOpen && room.OccupiedSlots(now) < room.MaxPlayers && MatchesFilter(room, filter);

    private static bool IsJoinablePublic(Room room, DateTimeOffset now, IReadOnlyDictionary<string, string>? filter) =>
        IsListable(room, now, filter) && room.Password is null;

    private static bool MatchesFilter(Room room, IReadOnlyDictionary<string, string>? filter)
    {
        if (filter is null) return true;
        foreach (var pair in filter)
            if (!room.Metadata.TryGetValue(pair.Key, out var value) || value != pair.Value) return false;
        return true;
    }

    private static string? Validate(CreateRoomSpec spec, string displayName, out string name, out int maxPlayers)
    {
        name = Auth.DisplayNames.Sanitize(spec.Name) ?? Auth.DisplayNames.Sanitize($"{displayName}'s room") ?? "Room";
        if (name.Length > RoomOptions.MaxNameLength) name = name[..RoomOptions.MaxNameLength];
        maxPlayers = spec.MaxPlayers ?? ProtocolLimits.MaxPlayersPerRoom;
        if (maxPlayers < ProtocolLimits.MinPlayersPerRoom || maxPlayers > ProtocolLimits.MaxPlayersPerRoom)
            return $"maxPlayers must be between {ProtocolLimits.MinPlayersPerRoom} and {ProtocolLimits.MaxPlayersPerRoom}";
        if (spec.Password is { Length: > RoomOptions.MaxPasswordLength })
            return $"password must be at most {RoomOptions.MaxPasswordLength} characters";
        if (spec.Metadata is not null)
        {
            string? error = RoomMetadata.Validate(spec.Metadata);
            if (error != null) return error;
        }
        return null;
    }
}
