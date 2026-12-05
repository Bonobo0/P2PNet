using System;
using System.Collections.Generic;

namespace P2PNet
{
    /// <summary>
    /// 호스트 스냅샷 생성. 전송 Tick마다 전체 오브젝트 상태를 캡처해 최근 64 Tick을 보관하고,
    /// 클라이언트마다 그 클라이언트가 ack한 Tick을 베이스라인으로 델타 스냅샷을 만듭니다.
    /// 베이스라인이 없거나(늦은 참가) 너무 오래됐으면 전체 상태를 보냅니다.
    /// </summary>
    internal sealed class HostReplication
    {
        public const int HistorySize = 64;

        /// <summary>SnapshotHeader + 메시지 헤더 최대 크기 추정치.</summary>
        private const int HeaderReserveBytes = 48;

        private readonly WorldState[] _history = new WorldState[HistorySize];
        private readonly BitWriter _scratch = new BitWriter(1024);
        private readonly List<byte[]> _encodedEntries = new List<byte[]>();
        private readonly List<NetworkId> _removed = new List<NetworkId>();

        public WorldState Latest { get; private set; }

        public long FullSnapshots { get; private set; }
        public long DeltaSnapshots { get; private set; }

        /// <summary>현재 오브젝트 상태를 캡처합니다. 이전 캡처와 같은 상태는 배열을 재사용합니다.</summary>
        public WorldState Capture(Tick tick, uint nextNetworkId, IEnumerable<NetworkObjectEntry> objects)
        {
            var world = new WorldState { Tick = tick, NextNetworkId = nextNetworkId };
            var previous = Latest;
            foreach (var entry in objects)
            {
                _scratch.Reset();
                entry.Handler.WriteState(_scratch);
                var span = _scratch.AsSpan();
                if (span.Length > SnapshotCodec.MaxObjectStateBytes)
                    throw new InvalidOperationException($"{entry.Id} state is {span.Length} bytes (max {SnapshotCodec.MaxObjectStateBytes})");
                byte[] state = previous != null && previous.Objects.TryGetValue(entry.Id, out var prev) && span.SequenceEqual(prev.State)
                    ? prev.State
                    : span.ToArray();
                world.Objects[entry.Id] = new ObjectRecord { Meta = entry.Meta, State = state };
            }
            _history[tick.Raw % HistorySize] = world;
            Latest = world;
            return world;
        }

        public WorldState Get(Tick tick)
        {
            if (!tick.IsValid) return null;
            var world = _history[tick.Raw % HistorySize];
            return world != null && world.Tick == tick ? world : null;
        }

        public void Clear()
        {
            Array.Clear(_history, 0, _history.Length);
            Latest = null;
        }

        /// <summary>
        /// 한 클라이언트용 스냅샷 패킷(들)을 만듭니다. 각 패킷은 메시지 헤더부터 완성된 바이트입니다.
        /// template의 Tick/InputMargin 등은 호출자가 채우고, Baseline/PartIndex/PartCount는 여기서 채웁니다.
        /// </summary>
        public List<byte[]> Build(WorldState current, Tick ackedTick, SnapshotHeader template, uint epoch, int maxPacketBytes)
        {
            var baseline = Get(ackedTick);
            if (baseline != null && baseline.Tick >= current.Tick) baseline = null;
            if (baseline == null) FullSnapshots++;
            else DeltaSnapshots++;

            _encodedEntries.Clear();
            _removed.Clear();
            foreach (var pair in current.Objects)
            {
                ObjectRecord record = pair.Value;
                ObjectMeta? meta = record.Meta;
                bool hasState = true;
                if (baseline != null && baseline.Objects.TryGetValue(pair.Key, out var old))
                {
                    if (old.Meta.Equals(record.Meta)) meta = null;
                    hasState = !ReferenceEquals(old.State, record.State) && !old.State.AsSpan().SequenceEqual(record.State);
                    if (meta == null && !hasState) continue;
                }
                _scratch.Reset();
                SnapshotCodec.WriteEntry(_scratch, pair.Key, meta, hasState ? record.State : Array.Empty<byte>(), hasState);
                _encodedEntries.Add(_scratch.ToArray());
            }
            if (baseline != null)
                foreach (var id in baseline.Objects.Keys)
                    if (!current.Objects.ContainsKey(id)) _removed.Add(id);

            return Pack(template, baseline?.Tick ?? Tick.None, epoch, maxPacketBytes);
        }

        private List<byte[]> Pack(SnapshotHeader template, Tick baselineTick, uint epoch, int maxPacketBytes)
        {
            int bodyLimit = maxPacketBytes - HeaderReserveBytes;
            // 파트별 (entry 시작, entry 개수, removed 시작, removed 개수)
            var parts = new List<(int EntryStart, int EntryCount, int RemovedStart, int RemovedCount)>();
            int entryIndex = 0, removedIndex = 0;
            do
            {
                int size = 3 + 3; // entryCount + removedCount varuint 여유
                int entryStart = entryIndex;
                while (entryIndex < _encodedEntries.Count && size + _encodedEntries[entryIndex].Length <= bodyLimit &&
                       entryIndex - entryStart < SnapshotCodec.MaxEntriesPerPart)
                {
                    size += _encodedEntries[entryIndex].Length;
                    entryIndex++;
                }
                if (entryIndex == entryStart && entryIndex < _encodedEntries.Count)
                    throw new InvalidOperationException("snapshot entry does not fit in a packet");
                int removedStart = removedIndex;
                if (entryIndex == _encodedEntries.Count)
                {
                    while (removedIndex < _removed.Count && size + 5 <= bodyLimit && removedIndex - removedStart < SnapshotCodec.MaxRemovedPerPart)
                    {
                        size += 5;
                        removedIndex++;
                    }
                }
                parts.Add((entryStart, entryIndex - entryStart, removedStart, removedIndex - removedStart));
            } while (entryIndex < _encodedEntries.Count || removedIndex < _removed.Count);

            if (parts.Count > SnapshotHeader.MaxParts)
                throw new InvalidOperationException($"snapshot needs {parts.Count} parts (max {SnapshotHeader.MaxParts}); too many or too large objects");

            var packets = new List<byte[]>(parts.Count);
            for (int p = 0; p < parts.Count; p++)
            {
                var part = parts[p];
                _scratch.Reset();
                new MessageHeader(MessageType.Snapshot, epoch).Write(_scratch);
                var header = template;
                header.Baseline = baselineTick;
                header.PartIndex = (byte)p;
                header.PartCount = (byte)parts.Count;
                header.Write(_scratch);
                _scratch.AlignToByte();
                _scratch.WriteVarUInt((ulong)part.EntryCount);
                _scratch.AlignToByte();
                for (int i = 0; i < part.EntryCount; i++) _scratch.WriteBytes(_encodedEntries[part.EntryStart + i]);
                _scratch.WriteVarUInt((ulong)part.RemovedCount);
                for (int i = 0; i < part.RemovedCount; i++) _scratch.WriteVarUInt(_removed[part.RemovedStart + i].Raw);
                packets.Add(_scratch.ToArray());
            }
            return packets;
        }
    }
}
