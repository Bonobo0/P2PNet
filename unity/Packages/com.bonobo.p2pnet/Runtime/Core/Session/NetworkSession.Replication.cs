using System;
using System.Collections.Generic;

namespace P2PNet
{
    /// <summary>오브젝트 복제 API (호스트 Spawn/Despawn, 권한 변경).</summary>
    public sealed partial class NetworkSession
    {
        private readonly HostReplication _hostReplication = new HostReplication();
        private readonly ClientReplication _clientReplication = new ClientReplication();
        private readonly List<NetworkObjectEntry> _objectBuffer = new List<NetworkObjectEntry>();

        /// <summary>세션의 네트워크 오브젝트. 클라이언트는 스냅샷으로 채워집니다.</summary>
        public NetworkObjectRegistry Objects { get; } = new NetworkObjectRegistry();

        /// <summary>호스트 전체/델타 스냅샷 수 (진단).</summary>
        public long FullSnapshotsSent => _hostReplication.FullSnapshots;
        public long DeltaSnapshotsSent => _hostReplication.DeltaSnapshots;
        public long SnapshotsMissingBaseline => _clientReplication.MissingBaseline;

        /// <summary>호스트: 해당 Tick에 캡처해 보낸 오브젝트 상태 (최근 64 Tick, 진단/테스트용). 없으면 null.</summary>
        public byte[] ReplicatedStateAt(Tick tick, NetworkId id)
        {
            var world = _hostReplication.Get(tick);
            return world != null && world.Objects.TryGetValue(id, out var record) ? record.State : null;
        }

        /// <summary>
        /// 호스트: 오브젝트를 스폰합니다. 다음 스냅샷부터 모든 클라이언트에 나타납니다.
        /// stateAuthority를 비우면 호스트가 권한을 갖습니다(호스트가 바뀌어도 새 호스트가 이어받음).
        /// </summary>
        public NetworkObjectEntry Spawn(uint prefabId, INetworkObjectHandler handler, PlayerRef inputAuthority = default,
            ObjectFlags flags = ObjectFlags.None, PlayerRef stateAuthority = default)
        {
            if (!IsHost) throw new InvalidOperationException("only the host can spawn network objects");
            if (handler == null) throw new ArgumentNullException(nameof(handler));
            var meta = new ObjectMeta { PrefabId = prefabId, InputAuthority = inputAuthority, StateAuthority = stateAuthority, Flags = flags };
            return Objects.Add(meta, handler);
        }

        /// <summary>호스트: 오브젝트를 제거합니다. 다음 스냅샷에서 클라이언트에서도 사라집니다.</summary>
        public bool Despawn(NetworkId id)
        {
            if (!IsHost) throw new InvalidOperationException("only the host can despawn network objects");
            return Objects.Remove(id);
        }

        /// <summary>호스트: 오브젝트 권한을 바꿉니다.</summary>
        public void SetAuthority(NetworkId id, PlayerRef inputAuthority, PlayerRef stateAuthority = default)
        {
            if (!IsHost) throw new InvalidOperationException("only the host can change authority");
            if (!Objects.TryGet(id, out var entry)) throw new ArgumentException($"unknown object {id}");
            var meta = entry.Meta;
            meta.InputAuthority = inputAuthority;
            meta.StateAuthority = stateAuthority;
            Objects.SetMeta(entry, meta);
        }

        /// <summary>이 피어가 오브젝트의 State Authority인지 (호스트 권한 오브젝트는 현재 호스트).</summary>
        public bool HasStateAuthority(NetworkObjectEntry entry) =>
            entry.Meta.IsHostAuthority ? IsHost : entry.Meta.StateAuthority == LocalPlayer;

        public bool HasInputAuthority(NetworkObjectEntry entry) =>
            entry.Meta.InputAuthority.IsValid && entry.Meta.InputAuthority == LocalPlayer;

        /// <summary>호스트: 떠난 플레이어의 오브젝트를 정리합니다(플래그에 따라 제거하거나 권한 회수).</summary>
        private void CleanupObjectsOf(PlayerRef player)
        {
            if (!IsHost) return;
            _objectBuffer.Clear();
            _objectBuffer.AddRange(Objects.All);
            foreach (var entry in _objectBuffer)
            {
                var meta = entry.Meta;
                bool destroy =
                    (meta.InputAuthority == player && (meta.Flags & ObjectFlags.DestroyWhenInputAuthorityLeaves) != 0) ||
                    (meta.StateAuthority == player && (meta.Flags & ObjectFlags.DestroyWhenStateAuthorityLeaves) != 0);
                if (destroy)
                {
                    Objects.Remove(entry.Id);
                    continue;
                }
                bool changed = false;
                if (meta.InputAuthority == player)
                {
                    meta.InputAuthority = PlayerRef.None;
                    changed = true;
                }
                if (meta.StateAuthority == player)
                {
                    meta.StateAuthority = PlayerRef.None; // 호스트가 권한을 넘겨받습니다.
                    changed = true;
                }
                if (changed) Objects.SetMeta(entry, meta);
            }
        }
    }
}
