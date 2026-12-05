namespace P2PNet
{
    /// <summary>
    /// 클라이언트 → 호스트: 게임 링크가 확정된 뒤 세션 참가를 요청합니다(ReliableOrdered).
    /// 링크가 바뀌면(Direct 끊김 → Relay 등) 다시 보냅니다. 호스트는 중복 Hello를 멱등하게 처리합니다.
    /// </summary>
    public struct HelloMessage
    {
        /// <summary>호스트 마이그레이션 전부터 세션에 있던 클라이언트 (새 호스트가 "참가"가 아니라 "재접속"으로 처리).</summary>
        public const byte FlagRejoin = 1;

        public byte Flags;

        public bool IsRejoin => (Flags & FlagRejoin) != 0;

        public void Write(BitWriter writer) => writer.WriteByte(Flags);
        public static HelloMessage Read(BitReader reader) => new HelloMessage { Flags = reader.ReadByte() };
    }

    /// <summary>호스트 → 클라이언트: 세션 설정, 현재 Tick, 현재 네트워크 씬 (ReliableOrdered).</summary>
    public struct SessionInfoMessage
    {
        public int TickRate;
        public int SendRate;
        public Tick HostTick;

        /// <summary>현재 씬 로드 번호. 0이면 네트워크 씬이 없음(각자 자기 씬).</summary>
        public uint SceneLoadId;
        public string SceneName;

        public void Write(BitWriter writer)
        {
            writer.WriteByte((byte)TickRate);
            writer.WriteByte((byte)SendRate);
            writer.WriteVarUInt((ulong)HostTick.Raw);
            writer.WriteVarUInt(SceneLoadId);
            writer.WriteString(SceneName, SceneMessages.MaxSceneNameBytes);
        }

        public static SessionInfoMessage Read(BitReader reader)
        {
            var msg = new SessionInfoMessage
            {
                TickRate = reader.ReadByte(),
                SendRate = reader.ReadByte(),
                HostTick = new Tick(reader.ReadVarUIntBounded(int.MaxValue)),
                SceneLoadId = reader.ReadVarUInt32(),
                SceneName = reader.ReadString(SceneMessages.MaxSceneNameBytes),
            };
            if (msg.TickRate < 1 || msg.SendRate < 1 || msg.SendRate > msg.TickRate) throw new ProtocolException("Invalid tick/send rate");
            return msg;
        }
    }

    /// <summary>씬 전환 메시지: SceneLoad(66, H→C) = varuint loadId + string scene, SceneReady(67, C→H) = varuint loadId.</summary>
    public static class SceneMessages
    {
        public const int MaxSceneNameBytes = 256;

        public static void WriteLoad(BitWriter writer, uint loadId, string scene)
        {
            writer.WriteVarUInt(loadId);
            writer.WriteString(scene, MaxSceneNameBytes);
        }

        public static void ReadLoad(BitReader reader, out uint loadId, out string scene)
        {
            loadId = reader.ReadVarUInt32();
            scene = reader.ReadString(MaxSceneNameBytes);
            if (loadId == 0 || string.IsNullOrEmpty(scene)) throw new ProtocolException("Invalid scene load");
        }
    }

    /// <summary>
    /// 스냅샷 헤더 (호스트 → 클라이언트, Unreliable). 헤더 뒤에 오브젝트 상태가 이어집니다(Task 9).
    /// 스냅샷이 MaxGamePacketBytes를 넘으면 여러 파트로 나누고, 파트마다 이 헤더를 반복합니다.
    /// </summary>
    public struct SnapshotHeader
    {
        /// <summary>입력 도착 여유를 아직 모름(클라이언트 입력을 받은 적 없음).</summary>
        public const int UnknownMargin = int.MinValue;

        public const int MaxParts = 32;

        public Tick Tick;

        /// <summary>델타 기준 Tick. None이면 전체 상태.</summary>
        public Tick Baseline;

        /// <summary>
        /// 이 클라이언트의 입력 도착 여유 = (호스트가 받은 최신 입력 Tick − 현재 호스트 Tick).
        /// 클라이언트는 이 값이 목표 margin에 머물도록 시계 속도를 조정합니다.
        /// </summary>
        public int InputMargin;

        /// <summary>호스트가 이 Tick까지 이 클라이언트 입력을 처리함 (예측 보정 기준, Task 10).</summary>
        public Tick LastProcessedInput;

        /// <summary>다음에 할당할 NetworkId. 새 호스트가 ID 할당을 이어갑니다.</summary>
        public uint NextNetworkId;

        public byte PartIndex;
        public byte PartCount;

        public bool HasMargin => InputMargin != UnknownMargin;

        public void Write(BitWriter writer)
        {
            writer.WriteVarUInt((ulong)Tick.Raw);
            writer.WriteVarUInt((ulong)Baseline.Raw);
            writer.WriteBool(HasMargin);
            if (HasMargin) writer.WriteVarInt(InputMargin);
            writer.WriteVarUInt((ulong)LastProcessedInput.Raw);
            writer.WriteVarUInt(NextNetworkId);
            writer.WriteRangedInt(PartIndex, 0, MaxParts - 1);
            writer.WriteRangedInt(PartCount, 1, MaxParts);
        }

        public static SnapshotHeader Read(BitReader reader)
        {
            var header = new SnapshotHeader
            {
                Tick = new Tick(reader.ReadVarUIntBounded(int.MaxValue)),
                Baseline = new Tick(reader.ReadVarUIntBounded(int.MaxValue)),
            };
            header.InputMargin = reader.ReadBool() ? ClampMargin(reader.ReadVarInt()) : UnknownMargin;
            header.LastProcessedInput = new Tick(reader.ReadVarUIntBounded(int.MaxValue));
            header.NextNetworkId = reader.ReadVarUInt32();
            header.PartIndex = (byte)reader.ReadRangedInt(0, MaxParts - 1);
            header.PartCount = (byte)reader.ReadRangedInt(1, MaxParts);
            if (!header.Tick.IsValid || header.Baseline >= header.Tick || header.PartIndex >= header.PartCount)
                throw new ProtocolException("Invalid snapshot header");
            return header;
        }

        private static int ClampMargin(long value) => value < -100000 ? -100000 : value > 100000 ? 100000 : (int)value;
    }

    /// <summary>
    /// 클라이언트 입력 헤더 (클라이언트 → 호스트, Unreliable, 매 Tick). 헤더 뒤에 최근 입력들이 이어집니다(Task 10).
    /// </summary>
    public struct ClientInputHeader
    {
        /// <summary>클라이언트가 방금 시뮬레이션한(예측) Tick. 호스트가 입력 도착 여유를 계산하는 데 씁니다.</summary>
        public Tick ClientTick;

        /// <summary>클라이언트가 완전히 받은 최신 스냅샷 Tick (호스트의 델타 베이스라인).</summary>
        public Tick AckSnapshot;

        public void Write(BitWriter writer)
        {
            writer.WriteVarUInt((ulong)ClientTick.Raw);
            writer.WriteVarUInt((ulong)AckSnapshot.Raw);
        }

        public static ClientInputHeader Read(BitReader reader)
        {
            var header = new ClientInputHeader
            {
                ClientTick = new Tick(reader.ReadVarUIntBounded(int.MaxValue)),
                AckSnapshot = new Tick(reader.ReadVarUIntBounded(int.MaxValue)),
            };
            if (!header.ClientTick.IsValid) throw new ProtocolException("Invalid client tick");
            return header;
        }
    }
}
