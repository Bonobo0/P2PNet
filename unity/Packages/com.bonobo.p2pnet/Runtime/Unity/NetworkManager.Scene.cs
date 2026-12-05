using System;
using System.Collections.Generic;
using UnityEngine;
using UnityEngine.SceneManagement;

namespace P2PNet
{
    /// <summary>
    /// 네트워크 씬 전환 (Unity 쪽).
    ///
    /// - 호스트 <see cref="LoadScene"/> → 모든 피어가 <see cref="SceneManager"/>로 씬을 로드합니다.
    /// - 씬에 배치된 NetworkObject(씬 오브젝트)는 로드 뒤 계층 순서대로 번호를 붙여 (loadId, 순서) ID로 연결합니다.
    ///   호스트는 스폰하고, 클라이언트는 새로 만들지 않고 자기 씬의 같은 오브젝트에 연결합니다. 모든 피어가 같은 빌드여야 합니다.
    /// - 스폰한 오브젝트는 기본적으로 씬과 함께 사라집니다(호스트가 despawn). <see cref="NetworkObject.PersistAcrossScenes"/>면 남습니다.
    /// - 늦게 참가한 클라이언트가 씬을 로드하는 동안 받은 오브젝트는 보존했다가 새 씬으로 옮깁니다.
    /// </summary>
    public sealed partial class NetworkManager
    {
        [NonSerialized] private INetworkSceneManager _sceneManager;
        [NonSerialized] private uint _localSceneLoadId;
        [NonSerialized] private string _localSceneName = string.Empty;
        [NonSerialized] private bool _sceneLoading;
        [NonSerialized] private (string Scene, uint LoadId)? _queuedScene;
        private readonly List<NetworkObject> _sceneObjects = new List<NetworkObject>();
        private readonly List<NetworkObject> _keptDuringLoad = new List<NetworkObject>();
        private readonly List<NetworkObjectEntry> _pendingSceneEntries = new List<NetworkObjectEntry>();
        [NonSerialized] private bool _checkUnclaimedSceneObjects;

        /// <summary>씬 로드 방법 (기본: SceneManager.LoadSceneAsync).</summary>
        public INetworkSceneManager SceneManager
        {
            get => _sceneManager ??= new DefaultNetworkSceneManager();
            set => _sceneManager = value ?? new DefaultNetworkSceneManager();
        }

        /// <summary>이 피어가 네트워크 씬을 로드하는 중인지.</summary>
        public bool IsSceneLoading => _sceneLoading;

        /// <summary>이 피어에 로드된 네트워크 씬 이름.</summary>
        public string CurrentScene => _localSceneName;

        /// <summary>호스트: 모든 플레이어를 새 씬으로 옮깁니다. 씬 이름(Build Settings) 또는 에디터에서는 씬 경로.</summary>
        public void LoadScene(string sceneName)
        {
            RequireSession();
            if (!_session.IsHost) throw new InvalidOperationException("only the host can load a network scene");
            _session.LoadScene(sceneName);
        }

        private void SubscribeScenes()
        {
            _session.SceneLoadRequested += OnSceneLoadRequested;
            _session.SceneReady += OnSceneReadyAll;
            _session.SnapshotReceived += OnSnapshotForScene;
        }

        private void UnsubscribeScenes()
        {
            _session.SceneLoadRequested -= OnSceneLoadRequested;
            _session.SceneReady -= OnSceneReadyAll;
            _session.SnapshotReceived -= OnSnapshotForScene;
        }

        private void ResetSceneState()
        {
            _localSceneLoadId = 0;
            _localSceneName = string.Empty;
            _sceneLoading = false;
            _queuedScene = null;
            _sceneObjects.Clear();
            _keptDuringLoad.Clear();
            _pendingSceneEntries.Clear();
            _checkUnclaimedSceneObjects = false;
        }

        /// <summary>호스트 세션 시작: 지금 활성 씬을 네트워크 씬(loadId 1)으로 정하고 씬 오브젝트를 스폰합니다.</summary>
        private void StartHostScene()
        {
            var active = UnityEngine.SceneManagement.SceneManager.GetActiveScene();
            _session.SetInitialScene(active.name);
            CompleteSceneLoad(active.name, _session.SceneLoadId, active, notify: false);
        }

        private void OnSceneLoadRequested(string scene, uint loadId)
        {
            if (loadId == _localSceneLoadId)
            {
                _session.ReportSceneLoaded(loadId);
                return;
            }
            if (_sceneLoading)
            {
                _queuedScene = (scene, loadId); // 로드가 끝나면 최신 요청만 이어서 로드합니다.
                return;
            }
            // 참가할 때 이미 같은 씬에 있으면 다시 로드하지 않고 씬 오브젝트만 연결합니다.
            if (_localSceneLoadId == 0 && SceneManager.IsActive(scene))
            {
                CompleteSceneLoad(scene, loadId, UnityEngine.SceneManagement.SceneManager.GetActiveScene(), notify: true);
                return;
            }
            BeginSceneLoad(scene, loadId);
        }

        private void BeginSceneLoad(string scene, uint loadId)
        {
            _sceneLoading = true;
            if (_localSceneLoadId == 0)
            {
                // 늦게 참가: 호스트는 씬을 바꾸지 않았으므로 이미 받은 오브젝트를 보존합니다.
                foreach (var obj in _ordered) KeepDuringLoad(obj);
            }
            P2PLog.Info($"loading network scene '{scene}' (load {loadId})");
            try
            {
                SceneManager.Load(scene, loaded => OnLocalSceneLoaded(scene, loadId, loaded));
            }
            catch (Exception ex)
            {
                _sceneLoading = false;
                Debug.LogException(ex, this);
            }
        }

        private void OnLocalSceneLoaded(string scene, uint loadId, Scene loaded)
        {
            _sceneLoading = false;
            if (_session == null) return; // 로드 중에 세션이 끝남
            CompleteSceneLoad(scene, loadId, loaded, notify: true);
            foreach (var obj in _keptDuringLoad)
                if (obj != null && obj.transform.parent == null && !obj.PersistAcrossScenes && loaded.IsValid())
                    UnityEngine.SceneManagement.SceneManager.MoveGameObjectToScene(obj.gameObject, loaded);
            _keptDuringLoad.Clear();

            if (_queuedScene.HasValue)
            {
                var next = _queuedScene.Value;
                _queuedScene = null;
                if (next.LoadId != loadId) OnSceneLoadRequested(next.Scene, next.LoadId);
            }
        }

        private void CompleteSceneLoad(string scene, uint loadId, Scene loaded, bool notify)
        {
            _localSceneLoadId = loadId;
            _localSceneName = scene;
            CollectSceneObjects(loaded);

            if (_session.IsHost)
            {
                for (int i = 0; i < _sceneObjects.Count; i++)
                {
                    var obj = _sceneObjects[i];
                    obj.PrefabId = NetworkPrefabId.SceneObject(loadId, i);
                    _session.Spawn(obj.PrefabId, obj);
                }
            }
            else
            {
                BindPendingSceneObjects();
                _checkUnclaimedSceneObjects = _sceneObjects.Count > 0;
            }

            _session.ReportSceneLoaded(loadId);
            if (notify) Dispatch((cb, runner, s) => cb.OnSceneLoaded(runner, s), scene);
        }

        private void CollectSceneObjects(Scene scene)
        {
            _sceneObjects.Clear();
            if (!scene.IsValid()) return;
            foreach (var root in scene.GetRootGameObjects())
            {
                foreach (var obj in root.GetComponentsInChildren<NetworkObject>(true))
                {
                    if (obj.IsSpawned || obj.Despawning) continue; // 스폰된(옮겨 온) 오브젝트는 씬 오브젝트가 아님
                    _sceneObjects.Add(obj);
                }
            }
            // 에디터에서는 순서가 없어도(씬 리로드를 끈 플레이 모드 등) 순회 순서가 곧 에디터 계층 순서라 결과가 같습니다.
            if (!OrderSceneObjects(_sceneObjects) && !Application.isEditor)
                Debug.LogWarning($"[P2PNet] Scene '{scene.name}' has scene objects without a baked order; " +
                                 "they may pair up with the wrong objects on peers running the editor or another build.", this);
            if (_sceneObjects.Count > NetworkPrefabId.MaxSceneObjects)
                _sceneObjects.RemoveRange(NetworkPrefabId.MaxSceneObjects, _sceneObjects.Count - NetworkPrefabId.MaxSceneObjects);
        }

        /// <summary>
        /// 씬 오브젝트를 구운 순서(<see cref="NetworkObject.SceneOrder"/>)로 정렬합니다. 순서가 없는 오브젝트는 씬에 배치된
        /// 것이 아니라 로드 뒤 런타임에 만든 것이므로 뺍니다. 아무 오브젝트에도 순서가 없으면(처리되지 않은 씬) 순회 순서를
        /// 그대로 두고 false를 돌려줍니다.
        /// </summary>
        internal static bool OrderSceneObjects(List<NetworkObject> objects)
        {
            bool anyBaked = false;
            for (int i = 0; i < objects.Count; i++)
            {
                if (objects[i].SceneOrder < 0) continue;
                anyBaked = true;
                break;
            }
            if (!anyBaked) return objects.Count == 0;
            objects.RemoveAll(o => o.SceneOrder < 0);
            objects.Sort((a, b) => a.SceneOrder.CompareTo(b.SceneOrder));
            return true;
        }

        private void OnSceneReadyAll(string scene, uint loadId) =>
            Dispatch((cb, runner, s) => cb.OnSceneReady(runner, s), scene);

        // ---- 클라이언트: 씬 오브젝트 연결 ----

        /// <summary>스냅샷에 나온 씬 오브젝트 ID에 맞는 로컬 씬 오브젝트를 찾습니다.</summary>
        private bool TryGetLocalSceneObject(uint prefabId, out NetworkObject obj)
        {
            obj = null;
            if (_sceneLoading) return false;
            NetworkPrefabId.DecodeSceneObject(prefabId, out uint loadId14, out int index);
            if (loadId14 != (_localSceneLoadId & 0x3FFF) || index >= _sceneObjects.Count) return false;
            obj = _sceneObjects[index];
            if (obj == null || obj.IsSpawned) return false;
            obj.PrefabId = prefabId;
            return true;
        }

        /// <summary>씬 로드 전에 받은 씬 오브젝트 상태를 로컬 오브젝트에 연결합니다.</summary>
        private void BindPendingSceneObjects()
        {
            for (int i = _pendingSceneEntries.Count - 1; i >= 0; i--)
            {
                var entry = _pendingSceneEntries[i];
                if (!(entry.Handler is PendingSceneObject pending) || !_session.Objects.TryGet(entry.Id, out var current) || current != entry)
                {
                    _pendingSceneEntries.RemoveAt(i);
                    continue;
                }
                if (!TryGetLocalSceneObject(entry.Meta.PrefabId, out var obj)) continue;
                _pendingSceneEntries.RemoveAt(i);
                entry.Handler = obj;
                if (pending.State != null) obj.ReadState(new BitReader(pending.State), pending.Tick);
                OnEntrySpawned(entry);
            }
        }

        /// <summary>클라이언트: 호스트가 씬 오브젝트를 등록한 스냅샷을 받은 뒤, 호스트에 없는 로컬 씬 오브젝트(늦게 참가 전에 제거된 것)를 지웁니다.</summary>
        private void OnSnapshotForScene(SnapshotHeader header)
        {
            if (!_checkUnclaimedSceneObjects || _sceneLoading || _session == null) return;
            bool hostRegistered = false;
            foreach (var entry in _session.Objects.All)
            {
                if (!NetworkPrefabId.IsSceneObject(entry.Meta.PrefabId)) continue;
                NetworkPrefabId.DecodeSceneObject(entry.Meta.PrefabId, out uint loadId14, out _);
                if (loadId14 == (_localSceneLoadId & 0x3FFF))
                {
                    hostRegistered = true;
                    break;
                }
            }
            if (!hostRegistered) return;
            _checkUnclaimedSceneObjects = false;
            foreach (var obj in _sceneObjects)
            {
                if (obj == null || obj.IsSpawned) continue;
                obj.Despawning = true;
                DestroySafe(obj.gameObject);
            }
        }

        private void KeepDuringLoad(NetworkObject obj)
        {
            if (obj == null || obj.PersistAcrossScenes || obj.transform.parent != null || _keptDuringLoad.Contains(obj)) return;
            DontDestroyOnLoad(obj.gameObject);
            _keptDuringLoad.Add(obj);
        }

        /// <summary>스냅샷보다 로컬 씬 로드가 늦을 때 씬 오브젝트 상태를 잠시 보관합니다.</summary>
        internal sealed class PendingSceneObject : INetworkObjectHandler
        {
            public byte[] State;
            public Tick Tick;

            public void WriteState(BitWriter writer)
            {
                if (State != null) writer.WriteBytes(State);
            }

            public void ReadState(BitReader reader, Tick tick)
            {
                State = reader.RemainingAlignedSpan().ToArray();
                Tick = tick;
            }
        }
    }
}
