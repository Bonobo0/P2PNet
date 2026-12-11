namespace P2PNet
{
    /// <summary>모든 패킷의 첫 바이트. 대역별로 용도를 나눕니다.</summary>
    public enum MessageType : byte
    {
        None = 0,

        // 서버 → 클라이언트 제어 (1-19)
        RoomState = 1,
        MemberJoined = 2,
        MemberLeft = 3,
        RoomPropertiesChanged = 4,
        ExpectPeer = 5,
        ConnectToHost = 6,
        PeerLinkState = 7,
        HostMigration = 8,
        ServerError = 9,

        // 클라이언트 → 서버 제어 (20-39)
        SetRoomProperties = 20,
        KickPlayer = 21,
        LeaveRoom = 22,
        LinkReport = 23,

        // Relay (양방향, 40)
        RelayData = 40,

        // 호스트 ↔ 클라이언트 게임 메시지 (60-)
        Hello = 60,
        SessionInfo = 61,
        Snapshot = 62,
        ClientInput = 63,
        ClientObjectState = 64,
        Rpc = 65,
        SceneLoad = 66,
        SceneReady = 67,
        AuthorityRequest = 68,

        // 확장 메시지 (70-): 세션 없이 IRoomConnection 위에서 동작합니다.
        /// <summary>텍스트 채팅. Core의 TextChat이 보내고 받습니다.</summary>
        TextChat = 70,
        /// <summary>음성 프레임. Core의 VoiceChat이 보내고 받습니다.</summary>
        Voice = 71,

        /// <summary>애플리케이션 정의 메시지 (CLI 채팅, 게임별 커스텀 데이터). 본문 형식은 앱이 정합니다.</summary>
        Custom = 100,
    }

    /// <summary>패킷 헤더: 메시지 타입 + 호스트 epoch.</summary>
    public struct MessageHeader
    {
        public MessageType Type;

        /// <summary>
        /// 호스트 epoch. 호스트 마이그레이션마다 서버가 1씩 올립니다.
        /// 수신 측은 현재 epoch와 다른 게임 메시지를 버립니다.
        /// </summary>
        public uint Epoch;

        public MessageHeader(MessageType type, uint epoch)
        {
            Type = type;
            Epoch = epoch;
        }

        public void Write(BitWriter writer)
        {
            writer.WriteByte((byte)Type);
            writer.WriteVarUInt(Epoch);
        }

        public static MessageHeader Read(BitReader reader)
        {
            var type = (MessageType)reader.ReadByte();
            uint epoch = reader.ReadVarUInt32();
            return new MessageHeader(type, epoch);
        }
    }

    /// <summary>프로토콜 크기 제한.</summary>
    public static class ProtocolLimits
    {
        public const int MaxRoomIdBytes = 64;
        public const int MaxRoomCodeBytes = 16;
        public const int MaxRoomNameBytes = 64;
        public const int MaxDisplayNameBytes = 64;
        public const int MaxAccountIdBytes = 128;
        public const int MaxTokenBytes = 128;
        public const int MaxMembers = 64;
        public const int MaxMetadataEntries = 16;
        public const int MaxMetadataKeyBytes = 64;
        public const int MaxMetadataValueBytes = 256;
        /// <summary>메타데이터 전체(키+값 UTF-8 바이트 합) 최대 크기.</summary>
        public const int MaxMetadataTotalBytes = 1024;
        public const int MaxErrorMessageBytes = 256;

        /// <summary>
        /// 게임 패킷 하나의 최대 크기. LiteNetLib 초기 MTU(1024)에서 헤더와 Relay 헤더를 빼고도 남도록 잡습니다.
        /// </summary>
        public const int MaxGamePacketBytes = 1000;

        public const int MaxPlayersPerRoom = 8;
        public const int MinPlayersPerRoom = 2;
    }
}
