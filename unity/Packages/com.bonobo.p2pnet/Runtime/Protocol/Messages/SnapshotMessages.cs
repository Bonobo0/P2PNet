using System;

namespace P2PNet
{
    /// <summary>
    /// 스냅샷 파트 본문. SnapshotHeader 뒤에 옵니다.
    /// <code>
    /// varuint entryCount
    /// align
    /// entry × entryCount   (각 entry는 바이트 정렬된 블록)
    ///   varuint networkId
    ///   bool hasMeta, bool hasState
    ///   [ObjectMeta]
    ///   [varuint stateLength, align, bytes]
    ///   align
    /// varuint removedCount
    /// varuint networkId × removedCount
    /// </code>
    /// 베이스라인과 비교해 바뀐(또는 새) 오브젝트만 entry로 싣고, 베이스라인에는 있지만 지금 없는 오브젝트는 removed로 싣습니다.
    /// </summary>
    public static class SnapshotCodec
    {
        /// <summary>오브젝트 상태 하나의 최대 크기. 스냅샷 파트 하나에 들어가야 합니다.</summary>
        public const int MaxObjectStateBytes = 900;

        public const int MaxEntriesPerPart = 1024;
        public const int MaxRemovedPerPart = 4096;

        public static void WriteEntry(BitWriter writer, NetworkId id, ObjectMeta? meta, ReadOnlySpan<byte> state, bool hasState)
        {
            if (hasState && state.Length > MaxObjectStateBytes)
                throw new ArgumentException($"object {id} state is {state.Length} bytes (max {MaxObjectStateBytes})");
            writer.WriteVarUInt(id.Raw);
            writer.WriteBool(meta.HasValue);
            writer.WriteBool(hasState);
            if (meta.HasValue) meta.Value.Write(writer);
            if (hasState)
            {
                writer.WriteVarUInt((ulong)state.Length);
                writer.AlignToByte();
                writer.WriteBytes(state);
            }
            writer.AlignToByte();
        }

        /// <summary>entry 하나를 읽습니다. state는 원본 버퍼를 가리키므로 보관하려면 복사해야 합니다.</summary>
        public static void ReadEntry(BitReader reader, out NetworkId id, out ObjectMeta? meta, out ReadOnlySpan<byte> state, out bool hasState)
        {
            id = new NetworkId(reader.ReadVarUInt32());
            if (!id.IsValid) throw new ProtocolException("Invalid network id");
            bool hasMeta = reader.ReadBool();
            hasState = reader.ReadBool();
            meta = hasMeta ? ObjectMeta.Read(reader) : (ObjectMeta?)null;
            state = default;
            if (hasState)
            {
                int length = reader.ReadVarUIntBounded(MaxObjectStateBytes);
                reader.AlignToByte();
                state = reader.RemainingAlignedSpan().Slice(0, Math.Min(length, reader.RemainingBytes));
                if (state.Length != length) throw new ProtocolException("Truncated object state");
                reader.SkipBytes(length);
            }
            reader.AlignToByte();
        }
    }
}
