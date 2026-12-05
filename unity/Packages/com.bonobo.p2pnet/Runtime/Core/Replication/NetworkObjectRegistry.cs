using System;
using System.Collections.Generic;

namespace P2PNet
{
    /// <summary>
    /// 세션의 네트워크 오브젝트 목록. 호스트는 Spawn/Despawn으로 직접 관리하고,
    /// 클라이언트는 스냅샷으로 복원한 상태와 비교해 오브젝트를 만들고/지우고/상태를 적용합니다.
    /// </summary>
    public sealed class NetworkObjectRegistry
    {
        private readonly Dictionary<NetworkId, NetworkObjectEntry> _objects = new Dictionary<NetworkId, NetworkObjectEntry>();
        private readonly List<NetworkObjectEntry> _removeBuffer = new List<NetworkObjectEntry>();
        private uint _nextId = 1;

        public int Count => _objects.Count;
        public IEnumerable<NetworkObjectEntry> All => _objects.Values;

        /// <summary>호스트가 다음에 할당할 ID. 스냅샷으로 클라이언트에도 전달되어 새 호스트가 이어받습니다.</summary>
        public uint NextNetworkId => _nextId;

        /// <summary>클라이언트에서 새 오브젝트를 만들 때 씁니다. 없으면 상태를 보관만 하는 빈 오브젝트를 만듭니다.</summary>
        public IObjectSpawner Spawner { get; set; }

        public event Action<NetworkObjectEntry> Spawned;
        public event Action<NetworkObjectEntry> Despawned;

        /// <summary>권한(메타)이 바뀜: (오브젝트, 이전 메타).</summary>
        public event Action<NetworkObjectEntry, ObjectMeta> MetaChanged;

        public bool TryGet(NetworkId id, out NetworkObjectEntry entry) => _objects.TryGetValue(id, out entry);

        internal NetworkObjectEntry Add(ObjectMeta meta, INetworkObjectHandler handler)
        {
            var id = new NetworkId(_nextId++);
            var entry = new NetworkObjectEntry(id, meta, handler);
            _objects[id] = entry;
            Spawned?.Invoke(entry);
            return entry;
        }

        internal bool Remove(NetworkId id)
        {
            if (!_objects.TryGetValue(id, out var entry)) return false;
            _objects.Remove(id);
            Despawned?.Invoke(entry);
            return true;
        }

        internal void SetMeta(NetworkObjectEntry entry, ObjectMeta meta)
        {
            if (entry.Meta.Equals(meta)) return;
            var old = entry.Meta;
            entry.Meta = meta;
            MetaChanged?.Invoke(entry, old);
        }

        internal void EnsureNextId(uint next)
        {
            if (next > _nextId) _nextId = next;
        }

        /// <summary>
        /// 클라이언트: 복원한 스냅샷 상태에 맞춰 오브젝트를 만들고, 권한을 갱신하고, 상태를 적용하고, 사라진 오브젝트를 지웁니다.
        /// localPlayer가 State Authority인 오브젝트에는 스냅샷 상태를 적용하지 않습니다(클라이언트 권한 오브젝트).
        /// </summary>
        internal void ApplyWorld(WorldState world, PlayerRef localPlayer)
        {
            EnsureNextId(world.NextNetworkId);
            foreach (var pair in world.Objects)
            {
                var record = pair.Value;
                if (!_objects.TryGetValue(pair.Key, out var entry))
                {
                    var handler = Spawner?.Spawn(pair.Key, record.Meta) ?? new BufferedObjectHandler();
                    entry = new NetworkObjectEntry(pair.Key, record.Meta, handler);
                    _objects[pair.Key] = entry;
                    ApplyState(entry, record.State, world.Tick, localPlayer, isNew: true);
                    Spawned?.Invoke(entry);
                    continue;
                }
                bool wasLocalAuthority = entry.Meta.StateAuthority.IsValid && entry.Meta.StateAuthority == localPlayer;
                SetMeta(entry, record.Meta);
                bool isLocalAuthority = entry.Meta.StateAuthority.IsValid && entry.Meta.StateAuthority == localPlayer;
                // 로컬 권한을 잃은 오브젝트는 권위 상태를 즉시 받습니다.
                ApplyState(entry, record.State, world.Tick, localPlayer, isNew: wasLocalAuthority && !isLocalAuthority);
            }

            _removeBuffer.Clear();
            foreach (var entry in _objects.Values)
                if (!world.Objects.ContainsKey(entry.Id)) _removeBuffer.Add(entry);
            foreach (var entry in _removeBuffer)
            {
                _objects.Remove(entry.Id);
                Spawner?.Despawn(entry.Id, entry.Handler);
                Despawned?.Invoke(entry);
            }
        }

        private static void ApplyState(NetworkObjectEntry entry, byte[] state, Tick tick, PlayerRef localPlayer, bool isNew)
        {
            entry.PushHistory(tick, state);
            if (entry.Meta.StateAuthority.IsValid && entry.Meta.StateAuthority == localPlayer) return;
            bool changed = !ReferenceEquals(entry.LatestState, state);
            entry.LatestState = state;
            entry.LatestStateTick = tick;
            // Predicted 오브젝트는 Reconcile이 예측과 비교한 뒤 필요할 때만 되돌립니다.
            if (entry.Predicted && !isNew) return;
            if (changed || isNew) entry.Handler.ReadState(new BitReader(state), tick);
        }

        /// <summary>모든 오브젝트를 지웁니다(세션 종료).</summary>
        internal void Clear()
        {
            foreach (var entry in _objects.Values) Despawned?.Invoke(entry);
            _objects.Clear();
            _nextId = 1;
        }
    }

    /// <summary>Spawner가 없을 때 쓰는 기본 핸들러: 받은 상태를 그대로 보관만 합니다.</summary>
    public sealed class BufferedObjectHandler : INetworkObjectHandler
    {
        public byte[] State = Array.Empty<byte>();
        public Tick Tick;

        public void WriteState(BitWriter writer) => writer.WriteBytes(State);

        public void ReadState(BitReader reader, Tick tick)
        {
            State = reader.RemainingAlignedSpan().ToArray();
            Tick = tick;
        }
    }
}
