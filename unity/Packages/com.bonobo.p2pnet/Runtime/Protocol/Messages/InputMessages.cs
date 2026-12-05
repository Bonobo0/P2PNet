using System;

namespace P2PNet
{
    /// <summary>
    /// ClientInput 본문 (ClientInputHeader 뒤, 바이트 정렬).
    /// <code>
    /// align
    /// u8 count (≤ MaxRedundantInputs)
    /// (u8 back, u8 length, bytes) × count     // tick = clientTick − back
    /// </code>
    /// 최근 입력을 중복해서 보내므로 패킷 하나가 유실돼도 다음 패킷으로 복구됩니다.
    /// </summary>
    public static class ClientInputCodec
    {
        public const int MaxInputBytes = 128;
        public const int MaxRedundantInputs = 4;

        public static void WriteEntry(BitWriter writer, int back, ReadOnlySpan<byte> input)
        {
            if (back < 0 || back > byte.MaxValue) throw new ArgumentOutOfRangeException(nameof(back));
            if (input.Length > MaxInputBytes) throw new ArgumentException($"input is {input.Length} bytes (max {MaxInputBytes})");
            writer.WriteByte((byte)back);
            writer.WriteByte((byte)input.Length);
            writer.WriteBytes(input);
        }

        public static void ReadEntry(BitReader reader, out int back, out ReadOnlySpan<byte> input)
        {
            back = reader.ReadByte();
            int length = reader.ReadByte();
            if (length > MaxInputBytes) throw new ProtocolException("Input too large");
            var span = reader.RemainingAlignedSpan();
            if (span.Length < length) throw new ProtocolException("Truncated input");
            input = span.Slice(0, length);
            reader.SkipBytes(length);
        }
    }

    /// <summary>
    /// ClientObjectState (클라이언트 → 호스트, Unreliable): 클라이언트가 State Authority를 가진 오브젝트의 상태.
    /// <code>
    /// Tick tick
    /// align
    /// u8 count
    /// (varuint networkId, varuint length(≤900), align, bytes) × count
    /// </code>
    /// </summary>
    public static class ClientObjectStateCodec
    {
        public const int MaxObjectsPerPacket = 64;

        public static void WriteEntry(BitWriter writer, NetworkId id, ReadOnlySpan<byte> state)
        {
            if (state.Length > SnapshotCodec.MaxObjectStateBytes) throw new ArgumentException("state too large");
            writer.WriteVarUInt(id.Raw);
            writer.WriteVarUInt((ulong)state.Length);
            writer.AlignToByte();
            writer.WriteBytes(state);
        }

        public static void ReadEntry(BitReader reader, out NetworkId id, out ReadOnlySpan<byte> state)
        {
            id = new NetworkId(reader.ReadVarUInt32());
            int length = reader.ReadVarUIntBounded(SnapshotCodec.MaxObjectStateBytes);
            reader.AlignToByte();
            var span = reader.RemainingAlignedSpan();
            if (!id.IsValid || span.Length < length) throw new ProtocolException("Invalid client object state");
            state = span.Slice(0, length);
            reader.SkipBytes(length);
        }
    }

    /// <summary>AuthorityRequest (클라이언트 → 호스트, ReliableOrdered): State Authority를 요청하거나 반납합니다.</summary>
    public struct AuthorityRequestMessage
    {
        public NetworkId Object;

        /// <summary>true = 권한 요청, false = 반납.</summary>
        public bool Take;

        public void Write(BitWriter writer)
        {
            writer.WriteVarUInt(Object.Raw);
            writer.WriteBool(Take);
        }

        public static AuthorityRequestMessage Read(BitReader reader)
        {
            var msg = new AuthorityRequestMessage { Object = new NetworkId(reader.ReadVarUInt32()), Take = reader.ReadBool() };
            if (!msg.Object.IsValid) throw new ProtocolException("Invalid object");
            return msg;
        }
    }
}
