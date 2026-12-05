using System;
using System.Collections.Generic;
using UnityEngine;

namespace P2PNet
{
    /// <summary>클라이언트에서 오브젝트를 어떻게 보여줄지.</summary>
    public enum PredictionMode
    {
        /// <summary>로컬 플레이어가 Input Authority이면 예측, 아니면 보간.</summary>
        Auto,

        /// <summary>항상 권위 상태를 보간해서 보여줍니다(지연은 있지만 부드러움).</summary>
        Interpolated,

        /// <summary>항상 로컬에서 예측 시뮬레이션하고 권위 상태로 보정합니다.</summary>
        Predicted,
    }

    /// <summary>
    /// 네트워크로 복제되는 GameObject. 프리팹 루트에 붙이고,
    /// <see cref="NetworkManager.Spawn(NetworkObject, PlayerRef, ObjectFlags, Action{NetworkManager, NetworkObject})"/>로 호스트가 만듭니다.
    ///
    /// 오브젝트 상태 = 자식 포함 <see cref="NetworkBehaviour"/>들의 상태를 계층 순서대로 이어 붙인 것입니다.
    /// behaviour마다 길이(varint)를 앞에 붙이므로 보간 시 behaviour별로 따로 읽을 수 있습니다.
    /// </summary>
    [DisallowMultipleComponent]
    [AddComponentMenu("P2PNet/Network Object")]
    public sealed class NetworkObject : MonoBehaviour, INetworkObjectHandler, IPredictionComparer
    {
        [SerializeField, Tooltip("클라이언트에서 예측할지 보간할지")]
        private PredictionMode _predictionMode = PredictionMode.Auto;

        [SerializeField, Tooltip("네트워크 씬을 바꿔도 없어지지 않습니다(DontDestroyOnLoad). 스폰한 오브젝트에만 적용됩니다.")]
        private bool _persistAcrossScenes;

        /// <summary>씬 전환 뒤에도 남는 오브젝트(플레이어 캐릭터 등). 스폰 전에 정해야 합니다.</summary>
        public bool PersistAcrossScenes
        {
            get => _persistAcrossScenes;
            set => _persistAcrossScenes = value;
        }

        [SerializeField, HideInInspector]
        private int _sceneOrder = -1;

        /// <summary>씬에 배치된 NetworkObject (프리팹에서 스폰한 것이 아님).</summary>
        public bool IsSceneObject => NetworkPrefabId.IsSceneObject(PrefabId);

        /// <summary>
        /// 씬 오브젝트에 번호를 붙일 순서. 에디터가 씬을 처리할 때(빌드, 플레이 모드 로드) 에디터 계층 순서로 기록합니다
        /// (<c>NetworkSceneOrderBaker</c>). 플레이어 빌드의 GetRootGameObjects는 에디터 계층 순서가 아니라 씬 파일의
        /// 저장 순서를 돌려주므로, 순회 순서만 쓰면 에디터와 빌드 사이에서 씬 오브젝트가 엇갈려 연결됩니다.
        /// 처리되지 않은 씬에서는 -1.
        /// </summary>
        internal int SceneOrder
        {
            get => _sceneOrder;
            set => _sceneOrder = value;
        }

        // 런타임 캐시는 [NonSerialized]입니다. 스크립트 재컴파일 때 에디터가 private 필드도 되살리는데, null 배열이 빈 배열이 되면
        // 씬에 배치한 오브젝트가 (도메인/씬 리로드를 끈 플레이 모드에서) behaviour 없이 동작하게 됩니다.
        [NonSerialized] private NetworkBehaviour[] _behaviours;
        [NonSerialized] private INetworkTickHooks[] _tickHooks;
        [NonSerialized] private bool _hasInterpolated;
        [NonSerialized] private bool _allCompared = true;
        private readonly BitReader _slice = new BitReader();
        private readonly BitReader _fromReader = new BitReader();
        private readonly BitReader _toReader = new BitReader();
        private readonly BitReader _fromSlice = new BitReader();
        private readonly BitReader _toSlice = new BitReader();
        [NonSerialized] private bool _stateErrorLogged;

        /// <summary>NetworkManager가 Destroy를 시작함 (OnDestroy에서 다시 Despawn하지 않도록).</summary>
        [NonSerialized] internal bool Despawning;

        public PredictionMode PredictionMode
        {
            get => _predictionMode;
            set
            {
                _predictionMode = value;
                if (Runner != null) Runner.RefreshPrediction(this);
            }
        }

        /// <summary>스폰에 쓴 프리팹 ID.</summary>
        public uint PrefabId { get; internal set; }

        public NetworkManager Runner { get; private set; }

        /// <summary>Core 레지스트리 항목 (메타, 보간 기록). 스폰 전에는 null.</summary>
        public NetworkObjectEntry Entry { get; private set; }

        public NetworkId Id => Entry != null ? Entry.Id : NetworkId.None;
        public bool IsSpawned => Entry != null && Runner != null;

        public PlayerRef InputAuthority => Entry != null ? Entry.Meta.InputAuthority : PlayerRef.None;

        /// <summary>State Authority 플레이어. None이면 현재 호스트입니다.</summary>
        public PlayerRef StateAuthority => Entry != null ? Entry.Meta.StateAuthority : PlayerRef.None;

        public ObjectFlags Flags => Entry != null ? Entry.Meta.Flags : ObjectFlags.None;

        public bool HasStateAuthority => IsSpawned && Runner.Session != null && Runner.Session.HasStateAuthority(Entry);
        public bool HasInputAuthority => IsSpawned && Runner.Session != null && Runner.Session.HasInputAuthority(Entry);

        /// <summary>클라이언트가 이 오브젝트를 예측 시뮬레이션하는지.</summary>
        public bool IsPredicted => Entry != null && Entry.Predicted;

        /// <summary>이 피어가 FixedUpdateNetwork를 돌리는지 (State Authority 또는 예측).</summary>
        public bool IsSimulated => HasStateAuthority || IsPredicted;

        public bool IsProxy => IsSpawned && !HasStateAuthority && !HasInputAuthority;

        /// <summary>마지막으로 받은 권위 상태의 Tick (클라이언트).</summary>
        public Tick StateTick => Entry != null ? Entry.LatestStateTick : Tick.None;

        public IReadOnlyList<NetworkBehaviour> Behaviours
        {
            get
            {
                EnsureBehaviours();
                return _behaviours;
            }
        }

        /// <summary>클라이언트: State Authority를 요청합니다. 호스트: 클라이언트에게 준 권한을 회수합니다.</summary>
        public void RequestStateAuthority()
        {
            if (!IsSpawned) throw new InvalidOperationException("object is not spawned");
            Runner.RequestStateAuthority(this);
        }

        /// <summary>클라이언트: State Authority를 호스트에게 돌려줍니다.</summary>
        public void ReleaseStateAuthority()
        {
            if (!IsSpawned) throw new InvalidOperationException("object is not spawned");
            Runner.ReleaseStateAuthority(this);
        }

        /// <summary>
        /// behaviour 목록을 모읍니다. Awake가 아니라 처음 쓸 때 모읍니다(런타임에 컴포넌트를 붙여 만든 템플릿도 지원).
        /// 스폰 뒤에는 목록을 바꾸면 안 됩니다(모든 피어의 상태 레이아웃이 같아야 함).
        /// </summary>
        internal void EnsureBehaviours()
        {
            if (_behaviours != null) return;
            _behaviours = GetComponentsInChildren<NetworkBehaviour>(true);
            _hasInterpolated = false;
            _allCompared = true;
            if (_behaviours.Length > byte.MaxValue + 1)
                Debug.LogError($"[P2PNet] {name} has {_behaviours.Length} network behaviours; RPCs only reach the first 256", this);
            var hooks = new List<INetworkTickHooks>();
            for (int i = 0; i < _behaviours.Length; i++)
            {
                var behaviour = _behaviours[i];
                behaviour.Object = this;
                behaviour.BehaviourIndex = i;
                if (behaviour is IInterpolatedBehaviour) _hasInterpolated = true;
                if (behaviour is INetworkTickHooks hook) hooks.Add(hook);
                if (!behaviour.ComparePrediction) _allCompared = false;
            }
            _tickHooks = hooks.ToArray();
        }

        // ---- INetworkObjectHandler (Core가 호출) ----

        /// <summary>behaviour 상태를 길이 접두사와 함께 이어 씁니다.</summary>
        public void WriteState(BitWriter writer)
        {
            EnsureBehaviours();
            var temp = BitWriter.Rent();
            try
            {
                for (int i = 0; i < _behaviours.Length; i++)
                {
                    temp.Reset();
                    var behaviour = _behaviours[i];
                    try
                    {
                        behaviour.WriteState(temp);
                        if (temp.ByteLength > SnapshotCodec.MaxObjectStateBytes)
                            throw new InvalidOperationException($"state is {temp.ByteLength} bytes (max {SnapshotCodec.MaxObjectStateBytes})");
                    }
                    catch (Exception ex)
                    {
                        temp.Reset();
                        LogStateError(behaviour, "WriteState", ex);
                    }
                    writer.WriteBytesWithLength(temp.AsSpan(), SnapshotCodec.MaxObjectStateBytes);
                }
            }
            finally
            {
                BitWriter.Return(temp);
            }
        }

        /// <summary>권위 상태를 behaviour별로 나눠 적용합니다. 잘못된 데이터는 로그만 남기고 무시합니다.</summary>
        public void ReadState(BitReader reader, Tick tick)
        {
            EnsureBehaviours();
            for (int i = 0; i < _behaviours.Length; i++)
            {
                try
                {
                    ReadSlice(reader, _slice);
                }
                catch (ProtocolException ex)
                {
                    LogStateError(_behaviours[i], "ReadState", ex);
                    return;
                }
                try
                {
                    _behaviours[i].ReadState(_slice);
                }
                catch (Exception ex)
                {
                    LogStateError(_behaviours[i], "ReadState", ex);
                }
            }
        }

        /// <summary>예측 판정: ComparePrediction이 false인 behaviour(애니메이션 등)는 빼고 비교합니다.</summary>
        public bool PredictionMatches(byte[] predicted, byte[] authoritative)
        {
            EnsureBehaviours();
            if (_allCompared) return predicted.AsSpan().SequenceEqual(authoritative);
            _fromReader.SetBuffer(predicted, 0, predicted.Length);
            _toReader.SetBuffer(authoritative, 0, authoritative.Length);
            try
            {
                for (int i = 0; i < _behaviours.Length; i++)
                {
                    ReadSlice(_fromReader, _fromSlice);
                    ReadSlice(_toReader, _toSlice);
                    if (_behaviours[i].ComparePrediction && !_fromSlice.RemainingAlignedSpan().SequenceEqual(_toSlice.RemainingAlignedSpan()))
                        return false;
                }
                return true;
            }
            catch (ProtocolException)
            {
                return false;
            }
        }

        private static void ReadSlice(BitReader reader, BitReader slice)
        {
            int length = reader.ReadVarUIntBounded(SnapshotCodec.MaxObjectStateBytes);
            reader.ReadSlice(length, slice);
        }

        // ---- NetworkManager가 호출 ----

        internal void Attach(NetworkManager runner, NetworkObjectEntry entry)
        {
            EnsureBehaviours();
            Runner = runner;
            Entry = entry;
            Despawning = false;
        }

        internal void InvokeSpawned()
        {
            for (int i = 0; i < _behaviours.Length; i++)
            {
                try
                {
                    _behaviours[i].Spawned();
                }
                catch (Exception ex)
                {
                    Debug.LogException(ex, _behaviours[i]);
                }
            }
        }

        internal void InvokeAuthorityChanged()
        {
            EnsureBehaviours();
            for (int i = 0; i < _behaviours.Length; i++)
            {
                if (_behaviours[i] == null) continue;
                try
                {
                    _behaviours[i].AuthorityChanged();
                }
                catch (Exception ex)
                {
                    Debug.LogException(ex, _behaviours[i]);
                }
            }
        }

        internal void Detach()
        {
            var runner = Runner;
            if (runner == null) return;
            EnsureBehaviours();
            for (int i = 0; i < _behaviours.Length; i++)
            {
                if (_behaviours[i] == null) continue;
                try
                {
                    _behaviours[i].Despawned(runner);
                }
                catch (Exception ex)
                {
                    Debug.LogException(ex, _behaviours[i]);
                }
            }
            Runner = null;
            Entry = null;
        }

        internal void SimulateTick()
        {
            for (int i = 0; i < _behaviours.Length; i++)
            {
                var behaviour = _behaviours[i];
                if (!IsRunnable(behaviour)) continue;
                try
                {
                    behaviour.FixedUpdateNetwork();
                }
                catch (Exception ex)
                {
                    Debug.LogException(ex, behaviour);
                }
            }
        }

        internal void BeforeTick() => RunHooks(before: true);

        internal void AfterTick() => RunHooks(before: false);

        private void RunHooks(bool before)
        {
            EnsureBehaviours();
            for (int i = 0; i < _tickHooks.Length; i++)
            {
                var hook = _tickHooks[i];
                if (hook is NetworkBehaviour behaviour && behaviour == null) continue;
                try
                {
                    if (before) hook.BeforeTick();
                    else hook.AfterTick();
                }
                catch (Exception ex)
                {
                    Debug.LogException(ex, hook as UnityEngine.Object);
                }
            }
        }

        internal void RenderFrame()
        {
            for (int i = 0; i < _behaviours.Length; i++)
            {
                var behaviour = _behaviours[i];
                if (!IsRunnable(behaviour)) continue;
                try
                {
                    behaviour.Render();
                }
                catch (Exception ex)
                {
                    Debug.LogException(ex, behaviour);
                }
            }
        }

        /// <summary>클라이언트 프록시: 보간 기록에서 renderTick 주변 두 상태를 찾아 IInterpolatedBehaviour에 넘깁니다.</summary>
        internal void Interpolate(double renderTick)
        {
            EnsureBehaviours();
            if (!_hasInterpolated || Entry == null) return;
            if (!Entry.TryGetInterpolation(renderTick, out var from, out var to, out float alpha)) return;
            InterpolateStates(from.State, to.State, alpha);
        }

        /// <summary>두 오브젝트 상태 바이트 사이를 behaviour별로 보간합니다.</summary>
        internal void InterpolateStates(byte[] from, byte[] to, float alpha)
        {
            EnsureBehaviours();
            if (!_hasInterpolated || from == null || to == null) return;
            _fromReader.SetBuffer(from, 0, from.Length);
            _toReader.SetBuffer(to, 0, to.Length);
            for (int i = 0; i < _behaviours.Length; i++)
            {
                try
                {
                    ReadSlice(_fromReader, _fromSlice);
                    ReadSlice(_toReader, _toSlice);
                }
                catch (ProtocolException ex)
                {
                    LogStateError(_behaviours[i], "Interpolate", ex);
                    return;
                }
                if (!(_behaviours[i] is IInterpolatedBehaviour interpolated) || !IsRunnable(_behaviours[i])) continue;
                try
                {
                    interpolated.Interpolate(_fromSlice, _toSlice, alpha);
                }
                catch (Exception ex)
                {
                    LogStateError(_behaviours[i], "Interpolate", ex);
                }
            }
        }

        private void LogStateError(NetworkBehaviour behaviour, string stage, Exception ex)
        {
            // 매 Tick 반복되는 오류로 로그가 넘치지 않게 오브젝트당 한 번만 남깁니다.
            if (_stateErrorLogged) return;
            _stateErrorLogged = true;
            string name = behaviour != null ? behaviour.GetType().Name : "?";
            Debug.LogError($"[P2PNet] {stage} failed on {this.name}/{name} ({Id}): {ex.Message}\n{ex}", this);
        }

        /// <summary>
        /// 켜져 있는 behaviour만 FixedUpdateNetwork/Render/Interpolate를 받습니다(상태 직렬화는 항상 합니다).
        /// isActiveAndEnabled는 에디트 모드에서 false라서 직접 확인합니다.
        /// </summary>
        private static bool IsRunnable(NetworkBehaviour behaviour) =>
            behaviour != null && behaviour.enabled && behaviour.gameObject.activeInHierarchy;

        private void OnDestroy()
        {
            // 게임 코드가 스폰된 오브젝트를 Destroy한 경우: 호스트는 네트워크에서도 제거합니다.
            if (!Despawning && Runner != null) Runner.OnNetworkObjectDestroyed(this);
        }
    }
}
