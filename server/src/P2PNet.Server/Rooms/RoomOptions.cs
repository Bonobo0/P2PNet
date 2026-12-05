namespace P2PNet.Server.Rooms;

/// <summary>룸 설정. 섹션 이름은 "Rooms"입니다.</summary>
public sealed class RoomOptions
{
    public const string SectionName = "Rooms";

    /// <summary>joinTicket 유효 시간(초). 이 시간 안에 UDP 제어 연결로 티켓을 제출해야 합니다.</summary>
    public int TicketLifetimeSeconds { get; set; } = 30;

    /// <summary>생성 후 아무도 UDP로 참가하지 않은 룸을 정리하기까지의 시간(초).</summary>
    public int UnclaimedRoomTimeoutSeconds { get; set; } = 60;

    /// <summary>만료 티켓/빈 룸 정리 주기(초).</summary>
    public int CleanupIntervalSeconds { get; set; } = 5;

    /// <summary>서버 전체 룸 수 상한.</summary>
    public int MaxRooms { get; set; } = 10000;

    /// <summary>한 계정이 만들었지만 아직 아무도 참가하지 않은 룸의 최대 개수.</summary>
    public int MaxUnclaimedRoomsPerAccount { get; set; } = 3;

    /// <summary>
    /// 한 계정이 동시에 차지할 수 있는 룸의 최대 개수. 멤버인 룸, 유효한 참가 예약이 있는 룸,
    /// 만들었지만 아직 아무도 참가하지 않은 룸을 모두 셉니다. 생성과 참가에 모두 적용합니다.
    /// </summary>
    public int MaxRoomsPerAccount { get; set; } = 3;

    /// <summary>룸 비밀번호 PBKDF2 반복 횟수. 룸 비밀번호는 짧게 쓰이는 공유 비밀이라 계정 비밀번호보다 낮게 잡습니다.</summary>
    public int PasswordIterations { get; set; } = 20000;

    /// <summary>룸 비밀번호를 연속으로 이만큼 틀리면 룸을 잠급니다(모든 계정 합산).</summary>
    public int MaxPasswordFailures { get; set; } = 5;

    /// <summary>첫 비밀번호 잠금 시간(초). 잠길 때마다 두 배로 늘어납니다.</summary>
    public int PasswordLockoutSeconds { get; set; } = 10;

    /// <summary>비밀번호 잠금 시간 상한(초).</summary>
    public int PasswordLockoutMaxSeconds { get; set; } = 300;

    public const int MaxNameLength = 32;
    public const int MaxPasswordLength = 64;
    public const int DefaultListLimit = 20;
    public const int MaxListLimit = 50;
}
