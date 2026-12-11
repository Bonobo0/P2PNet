namespace P2PNet
{
    /// <summary>전송 방식. LiteNetLib DeliveryMethod와 1:1로 매핑됩니다.</summary>
    public enum Delivery : byte
    {
        Unreliable = 0,
        ReliableUnordered = 1,
        Sequenced = 2,
        ReliableOrdered = 3,
        ReliableSequenced = 4,
    }

    /// <summary>호스트와 클라이언트 사이 게임 데이터 경로.</summary>
    public enum LinkType : byte
    {
        None = 0,
        /// <summary>같은 LAN(내부 주소)으로 직접 연결.</summary>
        DirectInternal = 1,
        /// <summary>NAT 홀펀칭된 외부 주소로 직접 연결.</summary>
        DirectExternal = 2,
        /// <summary>서버 Relay 경유.</summary>
        Relay = 3,
        /// <summary>
        /// Steam 네트워킹(Steam Datagram Relay) 경유. Steam 모드에서만 쓰고 로컬에서만 표시합니다.
        /// 서버 제어 메시지에는 실리지 않습니다(서버는 Relay보다 큰 값을 거부함).
        /// </summary>
        Steam = 4,
    }

    /// <summary>UDP 연결 요청 종류.</summary>
    public enum ConnectKind : byte
    {
        /// <summary>클라이언트 → 서버 제어 연결 (joinTicket 사용).</summary>
        Control = 1,
        /// <summary>클라이언트 → 호스트 직접 연결 (펀칭 token 사용).</summary>
        Peer = 2,
    }

    /// <summary>멤버가 룸을 떠난 이유.</summary>
    public enum LeaveReason : byte
    {
        Left = 0,
        Disconnected = 1,
        Kicked = 2,
    }

    /// <summary>
    /// 서버/호스트가 연결을 끊거나 거부할 때 DisconnectInfo.AdditionalData 첫 바이트로 보내는 코드.
    /// </summary>
    public enum DisconnectCode : byte
    {
        None = 0,
        InvalidRequest = 1,
        ProtocolMismatch = 2,
        InvalidTicket = 3,
        RoomFull = 4,
        RoomClosed = 5,
        Kicked = 6,
        Replaced = 7,
        ServerShutdown = 8,
        InvalidToken = 9,
        LeftRoom = 10,

        /// <summary>Steam 모드: 호스트가 입장을 거부함(비밀번호 틀림, 친구 전용/비공개 룸).</summary>
        Rejected = 11,
    }

    /// <summary>서버가 제어 요청을 거부할 때 보내는 오류 코드.</summary>
    public enum ServerErrorCode : byte
    {
        None = 0,
        NotHost = 1,
        InvalidArgument = 2,
        PlayerNotFound = 3,
        RateLimited = 4,
    }
}
