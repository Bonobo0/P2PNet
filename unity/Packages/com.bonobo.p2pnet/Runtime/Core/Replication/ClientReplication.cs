using System;
using System.Collections.Generic;

namespace P2PNet
{
    /// <summary>
    /// 클라이언트 스냅샷 수신: 파트를 모으고, 베이스라인 + 변경분으로 전체 상태를 복원합니다.
    /// 복원한 상태는 최근 64 Tick 보관하며(호스트의 다음 델타 베이스라인), 완성된 Tick만 ack합니다.
    /// </summary>
    internal sealed class ClientReplication
    {
        public const int HistorySize = HostReplication.HistorySize;
        private const int MaxPendingTicks = 8;

        private sealed class Pending
        {
            public SnapshotHeader Header;
            public byte[][] Parts;
            public int Received;
        }

        private readonly WorldState[] _history = new WorldState[HistorySize];
        private readonly Dictionary<int, Pending> _pending = new Dictionary<int, Pending>();
        private readonly List<int> _stale = new List<int>();

        public WorldState Latest { get; private set; }

        public long MissingBaseline { get; private set; }
        public long IncompleteDropped { get; private set; }

        /// <summary>
        /// 파트 하나를 받습니다. 스냅샷이 완성되면 복원한 상태를 돌려줍니다.
        /// body는 SnapshotHeader 뒤 바이트 정렬된 본문입니다.
        /// </summary>
        public WorldState Accept(SnapshotHeader header, ReadOnlySpan<byte> body)
        {
            if (Latest != null && header.Tick <= Latest.Tick) return null;

            if (header.PartCount == 1) return Complete(header, new[] { body.ToArray() });

            if (!_pending.TryGetValue(header.Tick.Raw, out var pending))
            {
                pending = new Pending { Header = header, Parts = new byte[header.PartCount][] };
                _pending[header.Tick.Raw] = pending;
                TrimPending();
            }
            if (pending.Header.PartCount != header.PartCount || pending.Header.Baseline != header.Baseline)
                throw new ProtocolException("Inconsistent snapshot parts");
            if (pending.Parts[header.PartIndex] != null) return null;
            pending.Parts[header.PartIndex] = body.ToArray();
            pending.Received++;
            if (pending.Received < header.PartCount) return null;
            _pending.Remove(header.Tick.Raw);
            return Complete(pending.Header, pending.Parts);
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
            _pending.Clear();
            Latest = null;
        }

        private WorldState Complete(SnapshotHeader header, byte[][] parts)
        {
            WorldState baseline = null;
            if (header.Baseline.IsValid)
            {
                baseline = Get(header.Baseline);
                if (baseline == null)
                {
                    // 베이스라인을 이미 버렸거나 받은 적 없음. ack가 진행되지 않으므로 호스트가 곧 전체 상태를 보냅니다.
                    MissingBaseline++;
                    return null;
                }
            }

            var world = new WorldState { Tick = header.Tick, NextNetworkId = header.NextNetworkId };
            if (baseline != null)
                foreach (var pair in baseline.Objects) world.Objects[pair.Key] = pair.Value;

            foreach (var part in parts) ApplyPart(world, part);

            _history[world.Tick.Raw % HistorySize] = world;
            Latest = world;
            DropOlderPending(world.Tick);
            return world;
        }

        private static void ApplyPart(WorldState world, byte[] part)
        {
            var reader = new BitReader(part);
            int entries = reader.ReadVarUIntBounded(SnapshotCodec.MaxEntriesPerPart);
            reader.AlignToByte();
            for (int i = 0; i < entries; i++)
            {
                SnapshotCodec.ReadEntry(reader, out var id, out var meta, out var state, out bool hasState);
                bool exists = world.Objects.TryGetValue(id, out var record);
                if (!exists && (!meta.HasValue || !hasState)) throw new ProtocolException($"New object {id} without meta/state");
                if (meta.HasValue) record.Meta = meta.Value;
                if (hasState) record.State = state.ToArray();
                world.Objects[id] = record;
            }
            int removed = reader.ReadVarUIntBounded(SnapshotCodec.MaxRemovedPerPart);
            for (int i = 0; i < removed; i++) world.Objects.Remove(new NetworkId(reader.ReadVarUInt32()));
        }

        private void TrimPending()
        {
            if (_pending.Count <= MaxPendingTicks) return;
            int oldest = int.MaxValue;
            foreach (int tick in _pending.Keys) oldest = Math.Min(oldest, tick);
            _pending.Remove(oldest);
            IncompleteDropped++;
        }

        private void DropOlderPending(Tick completed)
        {
            _stale.Clear();
            foreach (int tick in _pending.Keys)
                if (tick <= completed.Raw) _stale.Add(tick);
            foreach (int tick in _stale)
            {
                _pending.Remove(tick);
                IncompleteDropped++;
            }
        }
    }
}
