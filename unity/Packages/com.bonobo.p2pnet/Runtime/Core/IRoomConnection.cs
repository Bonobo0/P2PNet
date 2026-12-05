using System;
using System.Collections.Generic;

namespace P2PNet
{
    /// <summary>
    /// 룸 제어면: 룸 상태 모델(멤버, 호스트, 속성, epoch)과 그 변경 이벤트.
    /// 서버 모드는 <see cref="ControlConnection"/>(서버 제어 연결), Steam 모드는 <see cref="SteamRoomConnection"/>(Steam 로비)이 구현합니다.
    /// 모든 이벤트는 <see cref="IRoomConnection.Poll"/>을 호출한 스레드에서 발생합니다.
    /// </summary>
    public interface IRoomControl
    {
        /// <summary>현재 룸 상태. 참가가 확정되기 전에는 null.</summary>
        RoomView Room { get; }
        PlayerRef LocalPlayer { get; }
        bool IsHost { get; }

        /// <summary>현재 호스트 epoch. 참가 전에는 0.</summary>
        uint Epoch { get; }

        /// <summary>마지막 연결 종료 원인.</summary>
        DisconnectCode LastDisconnectCode { get; }

        /// <summary>참가가 확정됨(룸 상태와 로컬 PlayerRef를 받음).</summary>
        event Action<RoomView> Joined;
        event Action<MemberInfo> MemberJoined;
        event Action<PlayerRef, LeaveReason> MemberLeft;
        event Action<RoomView> PropertiesChanged;

        /// <summary>호스트 교체: (새 호스트, 이전 호스트, 새 epoch).</summary>
        event Action<PlayerRef, PlayerRef, uint> HostMigrated;

        /// <summary>룸과의 연결이 끝남(거부, 강퇴, 연결 끊김). 앱이 <see cref="IRoomConnection.Leave"/>로 떠날 때는 발생하지 않을 수 있습니다.</summary>
        event Action<DisconnectCode> Closed;

        /// <summary>호스트: 룸 공개/참가 허용/메타데이터를 바꿉니다. null인 항목은 그대로 둡니다.</summary>
        void SetRoomProperties(bool? isOpen = null, bool? isVisible = null, Dictionary<string, string> metadata = null);

        /// <summary>호스트: 멤버를 강퇴합니다.</summary>
        void Kick(PlayerRef player);
    }

    /// <summary>
    /// 게임 데이터면: 원격 플레이어별 링크. Star 토폴로지라 호스트는 모든 클라이언트에 대한 링크를,
    /// 클라이언트는 호스트에 대한 링크 하나를 갖습니다.
    /// </summary>
    public interface IPeerLinks
    {
        LinkSettings Settings { get; }

        IReadOnlyDictionary<PlayerRef, IPeerLink> Links { get; }

        /// <summary>클라이언트 입장에서 호스트 링크. 없으면 null.</summary>
        IPeerLink HostLink { get; }

        /// <summary>링크가 생기거나 바뀜: (원격 플레이어, 새 링크). 링크가 사라지면 null.</summary>
        event Action<PlayerRef, IPeerLink> LinkChanged;

        /// <summary>
        /// 게임 데이터 수신: (보낸 플레이어, 바이트, delivery). 버퍼는 배열 기반이고 콜백 안에서만 유효합니다.
        /// </summary>
        event Action<PlayerRef, ReadOnlyMemory<byte>, Delivery> Received;

        bool TryGetLink(PlayerRef remote, out IPeerLink link);

        /// <summary>링크가 없거나 끊겨 있으면 false.</summary>
        bool Send(PlayerRef remote, ReadOnlySpan<byte> data, Delivery delivery);

        /// <summary>연결된 모든 링크로 보냅니다. except는 제외.</summary>
        void Broadcast(ReadOnlySpan<byte> data, Delivery delivery, PlayerRef except = default);

        /// <summary>네트워크 조건 시뮬레이션(LinkSettings.SimulatedLossPercent)으로 버려진 패킷 수 (디버그).</summary>
        long SimulatedDrops { get; }
    }

    /// <summary>
    /// 룸 하나에 대한 연결 묶음(제어면 + 게임 링크). <see cref="NetworkSession"/>은 이 인터페이스 위에서 동작하므로
    /// 운영 모드(중앙 서버, Steam)가 달라도 세션 로직은 같습니다.
    /// </summary>
    public interface IRoomConnection : IDisposable
    {
        IRoomControl Control { get; }
        IPeerLinks Links { get; }
        RoomView Room { get; }
        PlayerRef LocalPlayer { get; }
        bool IsHost { get; }

        /// <summary>네트워크 이벤트를 처리합니다. 매 프레임(또는 루프마다) 호출하세요.</summary>
        void Poll();

        /// <summary>룸을 정상적으로 떠납니다.</summary>
        void Leave();
    }
}
