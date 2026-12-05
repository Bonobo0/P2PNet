using System;
using System.Collections.Generic;
using UnityEngine;

namespace P2PNet
{
    /// <summary>네트워크 오브젝트 스폰/제거, Tick 시뮬레이션, 렌더.</summary>
    public sealed partial class NetworkManager : ISimulation, IObjectSpawner, IRpcHandler
    {
        private readonly Dictionary<NetworkId, NetworkObject> _objects = new Dictionary<NetworkId, NetworkObject>();
        private readonly List<NetworkObject> _ordered = new List<NetworkObject>();
        private readonly List<NetworkObject> _simulationBuffer = new List<NetworkObject>();
        private readonly List<NetworkObject> _renderBuffer = new List<NetworkObject>();
        private readonly NetworkInputSink _inputSink = new NetworkInputSink();

        /// <summary>스폰된 네트워크 오브젝트 (NetworkId 순).</summary>
        public IReadOnlyList<NetworkObject> SpawnedObjects => _ordered;

        public bool TryGetObject(NetworkId id, out NetworkObject obj) => _objects.TryGetValue(id, out obj) && obj != null;

        // ---- 스폰 (호스트) ----

        /// <summary>호스트: 프리팹의 기본 위치/회전으로 스폰합니다.</summary>
        public NetworkObject Spawn(NetworkObject prefab, PlayerRef inputAuthority = default, ObjectFlags flags = ObjectFlags.None,
            Action<NetworkManager, NetworkObject> onBeforeSpawned = null)
        {
            if (prefab == null) throw new ArgumentNullException(nameof(prefab));
            var t = prefab.transform;
            return Spawn(prefab, t.position, t.rotation, inputAuthority, flags, onBeforeSpawned);
        }

        /// <summary>
        /// 호스트: 네트워크 오브젝트를 만듭니다. 다음 스냅샷부터 모든 클라이언트에 나타납니다.
        /// onBeforeSpawned는 등록 전에 호출되므로 초기 상태를 여기서 채우면 첫 스냅샷에 실립니다.
        /// 위치/회전은 로컬 인스턴스에만 적용됩니다. 클라이언트와 맞추려면 NetworkTransform 같은 상태 behaviour를 쓰세요.
        /// </summary>
        public NetworkObject Spawn(NetworkObject prefab, Vector3 position, Quaternion rotation, PlayerRef inputAuthority = default,
            ObjectFlags flags = ObjectFlags.None, Action<NetworkManager, NetworkObject> onBeforeSpawned = null)
        {
            if (prefab == null) throw new ArgumentNullException(nameof(prefab));
            if (!IsRunning) throw new InvalidOperationException("the session is not running");
            if (!_session.IsHost) throw new InvalidOperationException("only the host can spawn network objects");
            if (!Prefabs.TryGetId(prefab, out uint prefabId))
                throw new ArgumentException($"{prefab.name} is not a registered network prefab (add it to the NetworkPrefabTable or call Prefabs.Register)", nameof(prefab));

            var obj = InstantiateObject(prefab, prefabId, position, rotation);
            try
            {
                onBeforeSpawned?.Invoke(this, obj);
            }
            catch (Exception ex)
            {
                Debug.LogException(ex, obj);
            }
            _session.Spawn(prefabId, obj, inputAuthority, flags);
            return obj;
        }

        /// <summary>호스트: 네트워크 오브젝트를 제거합니다. 모든 피어에서 Despawned 후 Destroy됩니다.</summary>
        public void Despawn(NetworkObject obj)
        {
            if (obj == null) throw new ArgumentNullException(nameof(obj));
            if (!obj.IsSpawned || obj.Runner != this) throw new ArgumentException("object is not spawned by this NetworkManager", nameof(obj));
            if (!_session.IsHost) throw new InvalidOperationException("only the host can despawn network objects");
            _session.Despawn(obj.Id);
        }

        /// <summary>호스트: 오브젝트의 Input/State Authority를 바꿉니다. stateAuthority를 비우면 호스트가 가집니다.</summary>
        public void SetAuthority(NetworkObject obj, PlayerRef inputAuthority, PlayerRef stateAuthority = default)
        {
            if (obj == null || !obj.IsSpawned) throw new ArgumentException("object is not spawned", nameof(obj));
            RequireSession();
            _session.SetAuthority(obj.Id, inputAuthority, stateAuthority);
        }

        internal void RequestStateAuthority(NetworkObject obj)
        {
            RequireSession();
            if (_session.IsHost) _session.SetAuthority(obj.Id, obj.InputAuthority, PlayerRef.None);
            else _session.RequestStateAuthority(obj.Id);
        }

        internal void ReleaseStateAuthority(NetworkObject obj)
        {
            RequireSession();
            if (!_session.IsHost) _session.ReleaseStateAuthority(obj.Id);
        }

        // ---- 입력 ----

        /// <summary>현재 Tick의 오브젝트 Input Authority 입력.</summary>
        public bool TryGetInput<T>(NetworkObject obj, out T input) where T : struct, INetworkInput
        {
            input = default;
            return _session != null && obj != null && obj.Entry != null && _session.TryGetInput(obj.Entry, out input);
        }

        /// <summary>현재 Tick의 플레이어 입력. 호스트는 모든 플레이어, 클라이언트는 자기 입력만 알 수 있습니다.</summary>
        public bool TryGetInput<T>(PlayerRef player, out T input) where T : struct, INetworkInput
        {
            input = default;
            return _session != null && _session.TryGetInput(player, out input);
        }

        // ---- RPC ----

        internal bool SendRpc(NetworkObject obj, int behaviour, uint rpcId, RpcMeta meta, BitWriter args, out RpcInfo info)
        {
            info = default;
            if (_session == null || obj.Entry == null || behaviour < 0) return false;
            return _session.SendRpc(obj.Entry, behaviour, rpcId, meta, args.AsSpan(), out info);
        }

        bool IRpcHandler.TryGetRpcMeta(NetworkObjectEntry entry, int behaviour, uint rpcId, out RpcMeta meta)
        {
            meta = default;
            var target = BehaviourOf(entry, behaviour);
            return target != null && target.TryGetRpcMetaInternal(rpcId, out meta);
        }

        void IRpcHandler.InvokeRpc(NetworkObjectEntry entry, int behaviour, uint rpcId, BitReader args, RpcInfo info)
        {
            var target = BehaviourOf(entry, behaviour);
            if (target == null)
            {
                Debug.LogWarning($"[P2PNet] RPC {rpcId:X8} for {entry.Id} behaviour {behaviour} has no target", this);
                return;
            }
            try
            {
                if (!target.InvokeRpcInternal(rpcId, args, info))
                    Debug.LogWarning($"[P2PNet] {target.GetType().Name} has no RPC {rpcId:X8} (peers built from different code?)", target);
            }
            catch (ProtocolException ex)
            {
                Debug.LogWarning($"[P2PNet] RPC {target.GetType().Name}.{rpcId:X8} had invalid arguments: {ex.Message}", target);
            }
            catch (Exception ex)
            {
                Debug.LogException(ex, target);
            }
        }

        private static NetworkBehaviour BehaviourOf(NetworkObjectEntry entry, int behaviour)
        {
            if (!(entry.Handler is NetworkObject obj) || obj == null) return null;
            var behaviours = obj.Behaviours;
            return (uint)behaviour < (uint)behaviours.Count ? behaviours[behaviour] : null;
        }

        // ---- ISimulation (Core가 Tick마다 호출) ----

        void ISimulation.WriteInput(Tick tick, BitWriter writer)
        {
            _inputSink.Begin(tick);
            var callbacks = Callbacks;
            for (int i = 0; i < callbacks.Length; i++)
            {
                var callback = callbacks[i];
                if (!IsAlive(callback)) continue;
                try
                {
                    callback.OnInput(this, _inputSink);
                }
                catch (Exception ex)
                {
                    Debug.LogException(ex, callback as UnityEngine.Object);
                }
            }
            if (_inputSink.HasInput) writer.WriteBytes(_inputSink.Bytes);
        }

        void ISimulation.Simulate(Tick tick)
        {
            var session = _session;
            if (session == null) return;
            bool host = session.IsHost;
            bool resimulation = session.IsResimulation;
            _simulationBuffer.Clear();
            for (int i = 0; i < _ordered.Count; i++)
            {
                var obj = _ordered[i];
                if (obj == null || !obj.IsSpawned) continue;
                var entry = obj.Entry;
                bool authority = session.HasStateAuthority(entry);
                // 호스트: 권한 있는 오브젝트. 클라이언트 순방향: 자기 권한 + 예측. 재시뮬레이션: 되돌린 예측 오브젝트만.
                bool simulate = host ? authority : resimulation ? entry.Predicted && !authority : authority || entry.Predicted;
                if (simulate) _simulationBuffer.Add(obj);
            }

            // BeforeTick(렌더 보간으로 움직인 Transform 복원) → FixedUpdateNetwork → 물리 → AfterTick(결과 캡처)
            for (int i = 0; i < _simulationBuffer.Count; i++) _simulationBuffer[i].BeforeTick();
            // BeforeTick(과 스냅, 예측 되돌리기)이 Transform을 시뮬레이션 상태로 옮겼으므로 Rigidbody 자세를 지금 맞춥니다.
            // 미루면 Physics.Simulate 시작 때 이 Transform 변경이 동기화되면서 FixedUpdateNetwork의 MovePosition(kinematic 목표)이
            // 취소됩니다. 그러면 스냅으로 위치가 조금이라도 바뀐 다음 Tick마다 한 번씩 멈춥니다(예: 대각선 이동이 한 Tick 걸러 움직임).
            // FixedUpdateNetwork 안의 물리 쿼리도 시뮬레이션 상태를 봅니다.
            if (_physicsActive) Physics.SyncTransforms();
            for (int i = 0; i < _simulationBuffer.Count; i++)
                if (_simulationBuffer[i] != null && _simulationBuffer[i].IsSpawned) _simulationBuffer[i].SimulateTick();
            if (_physicsActive)
            {
                try
                {
                    Physics.Simulate((float)session.DeltaTime);
                }
                catch (Exception ex)
                {
                    Debug.LogException(ex, this);
                }
            }
            for (int i = 0; i < _simulationBuffer.Count; i++)
                if (_simulationBuffer[i] != null && _simulationBuffer[i].IsSpawned) _simulationBuffer[i].AfterTick();
        }

        // ---- IObjectSpawner (클라이언트: 스냅샷에 새 오브젝트가 나타남) ----

        INetworkObjectHandler IObjectSpawner.Spawn(NetworkId id, ObjectMeta meta)
        {
            if (NetworkPrefabId.IsSceneObject(meta.PrefabId))
            {
                // 씬 오브젝트: 새로 만들지 않고 로컬 씬의 같은 오브젝트에 연결합니다. 씬이 아직 없으면 상태만 보관합니다.
                if (TryGetLocalSceneObject(meta.PrefabId, out var sceneObject)) return sceneObject;
                return new PendingSceneObject();
            }
            if (!Prefabs.TryGetPrefab(meta.PrefabId, out var prefab))
            {
                Debug.LogError($"[P2PNet] {id}: unknown prefab id 0x{meta.PrefabId:X8}. Every peer must register the same prefabs (NetworkPrefabTable or Prefabs.Register).", this);
                return new BufferedObjectHandler();
            }
            var t = prefab.transform;
            return InstantiateObject(prefab, meta.PrefabId, t.position, t.rotation);
        }

        // 제거는 Objects.Despawned 이벤트(OnEntryDespawned)에서 호스트/클라이언트 공통으로 처리합니다.
        void IObjectSpawner.Despawn(NetworkId id, INetworkObjectHandler handler) { }

        private NetworkObject InstantiateObject(NetworkObject prefab, uint prefabId, Vector3 position, Quaternion rotation)
        {
            var obj = Instantiate(prefab, position, rotation);
            obj.name = prefab.name;
            obj.PrefabId = prefabId;
            if (obj.PersistAcrossScenes && Application.isPlaying) DontDestroyOnLoad(obj.gameObject);
            else if (_sceneLoading) KeepDuringLoad(obj); // 로드 중인 씬으로 옮길 때까지 보존
            // 비활성 템플릿으로 등록한 프리팹도 스폰된 인스턴스는 켭니다.
            if (!obj.gameObject.activeSelf) obj.gameObject.SetActive(true);
            return obj;
        }

        // ---- 레지스트리 이벤트 ----

        private void OnEntrySpawned(NetworkObjectEntry entry)
        {
            if (entry.Handler is PendingSceneObject)
            {
                _pendingSceneEntries.Add(entry);
                return;
            }
            if (!(entry.Handler is NetworkObject obj) || obj == null) return;
            obj.Attach(this, entry);
            RefreshPrediction(obj);
            Track(obj);
            obj.name = obj.name + " #" + entry.Id.Raw;
            obj.InvokeSpawned();
        }

        private void OnEntryDespawned(NetworkObjectEntry entry)
        {
            if (!(entry.Handler is NetworkObject obj)) return;
            Untrack(obj, entry.Id);
            if (obj == null) return;
            obj.Detach();
            if (obj.Despawning) return;
            obj.Despawning = true;
            DestroySafe(obj.gameObject);
        }

        private void OnEntryMetaChanged(NetworkObjectEntry entry, ObjectMeta previous)
        {
            if (!(entry.Handler is NetworkObject obj) || obj == null) return;
            RefreshPrediction(obj);
            if (obj.IsSpawned) obj.InvokeAuthorityChanged();
        }

        /// <summary>호스트 마이그레이션 뒤: 역할이 바뀐 피어에서 모든 오브젝트의 예측 여부와 권한 콜백을 다시 계산합니다.</summary>
        private void OnObjectsAfterMigration()
        {
            _renderBuffer.Clear();
            _renderBuffer.AddRange(_ordered);
            foreach (var obj in _renderBuffer)
            {
                if (obj == null || !obj.IsSpawned) continue;
                RefreshPrediction(obj);
                obj.InvokeAuthorityChanged();
            }
            _renderBuffer.Clear();
        }

        /// <summary>NetworkObject.OnDestroy: 게임 코드나 씬 언로드로 스폰된 오브젝트가 사라짐.</summary>
        internal void OnNetworkObjectDestroyed(NetworkObject obj)
        {
            var entry = obj.Entry;
            obj.Despawning = true;
            if (entry == null || _session == null)
            {
                obj.Detach();
                return;
            }
            if (_session.IsHost && _session.Objects.TryGet(entry.Id, out var current) && current == entry)
            {
                _session.Despawn(entry.Id); // OnEntryDespawned가 Detach합니다.
                return;
            }
            // 씬 전환 중에는 씬과 함께 사라지는 것이 정상입니다(호스트가 곧 despawn).
            if (!_sceneLoading)
                Debug.LogWarning($"[P2PNet] {obj.name} was destroyed locally, but only the host can despawn network objects. Its state is kept without a GameObject.", this);
            Untrack(obj, entry.Id);
            obj.Detach();
            entry.Handler = new BufferedObjectHandler();
        }

        // ---- 예측 ----

        internal void RefreshPrediction(NetworkObject obj)
        {
            var entry = obj.Entry;
            if (entry == null || _session == null) return;
            if (_session.IsHost)
            {
                entry.Predicted = false;
                return;
            }
            switch (obj.PredictionMode)
            {
                case PredictionMode.Predicted:
                    entry.Predicted = true;
                    break;
                case PredictionMode.Interpolated:
                    entry.Predicted = false;
                    break;
                default:
                    entry.Predicted = _session.HasInputAuthority(entry);
                    break;
            }
        }

        // ---- 렌더 ----

        private void RenderObjects()
        {
            var session = _session;
            if (session == null || !_sessionStarted || !session.IsRunning) return;
            bool client = !session.IsHost;
            double renderTick = client ? session.Interpolation.RenderTick : 0;
            _renderBuffer.Clear();
            _renderBuffer.AddRange(_ordered);
            for (int i = 0; i < _renderBuffer.Count; i++)
            {
                var obj = _renderBuffer[i];
                if (obj == null || !obj.IsSpawned) continue;
                if (client && !obj.IsSimulated) obj.Interpolate(renderTick);
                obj.RenderFrame();
            }
        }

        // ---- 추적 ----

        private void Track(NetworkObject obj)
        {
            var id = obj.Id;
            _objects[id] = obj;
            int index = _ordered.Count;
            while (index > 0 && _ordered[index - 1].Id.Raw > id.Raw) index--;
            _ordered.Insert(index, obj);
        }

        private void Untrack(NetworkObject obj, NetworkId id)
        {
            if (_objects.TryGetValue(id, out var tracked) && ReferenceEquals(tracked, obj)) _objects.Remove(id);
            _ordered.Remove(obj);
        }

        private void DestroyAllObjects()
        {
            _renderBuffer.Clear();
            _renderBuffer.AddRange(_ordered);
            _objects.Clear();
            _ordered.Clear();
            foreach (var obj in _renderBuffer)
            {
                if (obj == null) continue;
                obj.Detach();
                if (obj.Despawning || obj.IsSceneObject) continue; // 씬에 배치된 오브젝트는 씬에 남깁니다.
                obj.Despawning = true;
                DestroySafe(obj.gameObject);
            }
            _renderBuffer.Clear();
        }
    }
}
