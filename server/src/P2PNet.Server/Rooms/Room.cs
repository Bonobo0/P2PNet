using LiteNetLib;

namespace P2PNet.Server.Rooms;

/// <summary>
/// 룸 상태. 모든 가변 필드는 <see cref="Sync"/> lock 안에서만 읽고 씁니다.
/// HTTP 요청 스레드(로비)와 UDP 폴링 스레드(멤버십, Relay)가 동시에 접근합니다.
/// </summary>
public sealed class Room
{
    public Room(string id, string code, string creatorAccountId, DateTimeOffset createdAt)
    {
        Id = id;
        Code = code;
        CreatorAccountId = creatorAccountId;
        CreatedAt = createdAt;
    }

    public readonly object Sync = new();

    public string Id { get; }
    public string Code { get; }
    public string CreatorAccountId { get; }
    public DateTimeOffset CreatedAt { get; }

    public string Name { get; set; } = "";
    public int MaxPlayers { get; set; } = ProtocolLimits.MaxPlayersPerRoom;
    public bool IsOpen { get; set; } = true;
    public bool IsVisible { get; set; } = true;
    public PasswordHash? Password { get; set; }

    /// <summary>마지막 잠금(또는 성공) 이후 연속으로 틀린 비밀번호 횟수.</summary>
    public int PasswordFailures { get; set; }

    /// <summary>지금까지 걸린 비밀번호 잠금 횟수. 다음 잠금 시간을 늘리는 데 씁니다. 맞는 비밀번호가 들어오면 0.</summary>
    public int PasswordLockouts { get; set; }

    /// <summary>이 시각 전까지는 비밀번호 검증 없이 참가를 거절합니다.</summary>
    public DateTimeOffset PasswordLockedUntil { get; set; }
    public Dictionary<string, string> Metadata { get; set; } = new(StringComparer.Ordinal);

    /// <summary>UDP로 참가가 확정된 멤버 (참가 순서).</summary>
    public List<RoomMember> Members { get; } = [];

    /// <summary>발급됐지만 아직 제출되지 않은 참가 티켓 (계정별 1개). 정원을 미리 예약합니다.</summary>
    public Dictionary<string, JoinTicket> PendingTickets { get; } = new(StringComparer.Ordinal);

    /// <summary>호스트가 강퇴한 계정. 룸이 살아 있는 동안 다시 참가할 수 없습니다.</summary>
    public HashSet<string> BannedAccounts { get; } = new(StringComparer.Ordinal);

    public PlayerRef Host { get; set; }

    /// <summary>호스트 epoch. 마이그레이션마다 1씩 올립니다. 첫 호스트는 1입니다.</summary>
    public uint Epoch { get; set; }

    /// <summary>한 번이라도 UDP 멤버가 들어온 적이 있는지. 정리 정책에 씁니다.</summary>
    public bool Claimed { get; set; }

    /// <summary>RoomManager에서 제거된 룸. 제거 후에는 어떤 변경도 하지 않습니다.</summary>
    public bool Removed { get; set; }

    public int NextPlayerId { get; set; } = 1;
    public int NextJoinOrder { get; set; } = 1;

    /// <summary>룸 전체 Relay 대역폭 제한. UDP 서비스가 처음 Relay할 때 만듭니다(UDP 폴링 스레드 전용).</summary>
    public Udp.TokenBucket? RelayBudget { get; set; }

    public RoomMember? FindMember(PlayerRef player) => Members.Find(m => m.Player == player);

    public RoomMember? FindMemberByAccount(string accountId) => Members.Find(m => m.AccountId == accountId);

    /// <summary>만료되지 않은 예약 중 아직 멤버가 아닌 계정의 수.</summary>
    public int ActiveReservations(DateTimeOffset now)
    {
        int count = 0;
        foreach (var ticket in PendingTickets.Values)
            if (ticket.ExpiresAt > now && FindMemberByAccount(ticket.AccountId) is null)
                count++;
        return count;
    }

    /// <summary>정원 계산에 쓰는 인원 = 확정 멤버 + 유효 예약.</summary>
    public int OccupiedSlots(DateTimeOffset now) => Members.Count + ActiveReservations(now);

    public RoomInfo ToInfo(DateTimeOffset now) => new(
        Id, Code, Name, OccupiedSlots(now), MaxPlayers, IsOpen, IsVisible, Password is not null,
        new Dictionary<string, string>(Metadata, StringComparer.Ordinal), CreatedAt);
}

/// <summary>UDP로 참가가 확정된 룸 멤버.</summary>
public sealed class RoomMember
{
    public required PlayerRef Player { get; init; }
    public required string AccountId { get; init; }
    public required string DisplayName { get; init; }
    public required int JoinOrder { get; init; }

    /// <summary>서버 제어 연결. 호스트 이탈 감지와 Relay 전달에 씁니다.</summary>
    public NetPeer? Peer { get; set; }

    /// <summary>호스트와의 게임 링크 종류 (클라이언트가 LinkReport로 보고). 호스트 자신은 None.</summary>
    public LinkType Link { get; set; }

    public int LinkRttMs { get; set; }

    public MemberInfo ToMemberInfo() => new()
    {
        Player = Player,
        AccountId = AccountId,
        DisplayName = DisplayName,
        Link = Link,
    };
}

/// <summary>REST로 발급한 1회용 참가 티켓.</summary>
public sealed record JoinTicket(string Token, string RoomId, string AccountId, string DisplayName, DateTimeOffset ExpiresAt);

/// <summary>목록/응답용 룸 정보 스냅샷.</summary>
public sealed record RoomInfo(
    string RoomId,
    string Code,
    string Name,
    int PlayerCount,
    int MaxPlayers,
    bool IsOpen,
    bool IsVisible,
    bool HasPassword,
    Dictionary<string, string> Metadata,
    DateTimeOffset CreatedAt);
