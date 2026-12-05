using UnityEngine;

namespace P2PNet
{
    /// <summary>
    /// 네트워크 오브젝트에 붙는 게임 로직.
    /// 같은 GameObject나 자식에 <see cref="NetworkObject"/>가 있어야 합니다(중첩 NetworkObject는 지원하지 않음).
    ///
    /// 상태: <see cref="WriteState"/>/<see cref="ReadState"/>가 이 behaviour의 복제 상태입니다. 기본 구현은 [Networked] 필드
    /// (Source Generator가 만드는 <see cref="SerializeNetworked"/>)를 씁니다. 같은 상태는 항상 같은 바이트로 써야 합니다.
    ///
    /// 생명주기: Spawned → (Tick마다) FixedUpdateNetwork → (프레임마다) Render → Despawned.
    /// </summary>
    public abstract class NetworkBehaviour : MonoBehaviour
    {
        private NetworkObject _object;

        /// <summary>이 behaviour가 속한 네트워크 오브젝트.</summary>
        public NetworkObject Object
        {
            get
            {
                if (_object == null) _object = GetComponentInParent<NetworkObject>(true);
                return _object;
            }
            internal set => _object = value;
        }

        /// <summary>오브젝트를 소유한 NetworkManager. 스폰 전에는 null입니다.</summary>
        public NetworkManager Runner => Object != null ? Object.Runner : null;

        public NetworkId Id => Object != null ? Object.Id : NetworkId.None;
        public bool IsSpawned => Object != null && Object.IsSpawned;

        /// <summary>이 피어가 상태를 결정하는지 (호스트 권한 오브젝트는 현재 호스트).</summary>
        public bool HasStateAuthority => Object != null && Object.HasStateAuthority;

        /// <summary>이 피어의 입력이 오브젝트를 움직이는지.</summary>
        public bool HasInputAuthority => Object != null && Object.HasInputAuthority;

        /// <summary>State/Input Authority가 모두 없음 (다른 사람의 오브젝트를 보고만 있음).</summary>
        public bool IsProxy => Object != null && Object.IsProxy;

        /// <summary>오브젝트가 네트워크에 등록된 직후. 클라이언트는 첫 권위 상태가 이미 적용되어 있습니다.</summary>
        public virtual void Spawned() { }

        /// <summary>오브젝트가 제거되기 직전(Destroy 전).</summary>
        public virtual void Despawned(NetworkManager runner) { }

        /// <summary>
        /// 권한이 바뀜: State/Input Authority 변경, 또는 호스트 마이그레이션으로 이 피어의 역할이 바뀜
        /// (새 호스트는 호스트 권한 오브젝트를 이어받아 시뮬레이션하기 시작합니다).
        /// </summary>
        public virtual void AuthorityChanged() { }

        /// <summary>
        /// Tick마다 호출되는 시뮬레이션. 이 피어가 오브젝트를 시뮬레이션할 때만 호출됩니다
        /// (State Authority, 또는 클라이언트의 Predicted 오브젝트). 보정 중이면 <see cref="NetworkManager.IsResimulation"/>이 true이므로
        /// 사운드/파티클 같은 1회성 효과는 <see cref="NetworkManager.IsForward"/>일 때만 내세요.
        /// </summary>
        public virtual void FixedUpdateNetwork() { }

        /// <summary>프레임마다 NetworkManager의 LateUpdate에서 호출됩니다(보간 적용 뒤). 화면 표현용입니다.</summary>
        public virtual void Render() { }

        /// <summary>
        /// false면 클라이언트 예측 판정에서 이 behaviour의 상태를 비교하지 않습니다. 애니메이션/파티클처럼 프레임 단위로 바뀌어
        /// 호스트와 바이트가 달라지기 쉬운 표현용 상태에 씁니다(불필요한 되돌리기 방지).
        /// </summary>
        public virtual bool ComparePrediction => true;

        /// <summary>복제 상태를 씁니다. 추가 상태가 있으면 override하고 base를 먼저 호출하세요.</summary>
        public virtual void WriteState(BitWriter writer) => SerializeNetworked(writer);

        /// <summary>
        /// 권위 상태를 적용합니다 (프록시 수신, 예측 보정 시 되돌리기, 권한 이양). reader는 호출 안에서만 유효합니다.
        /// </summary>
        public virtual void ReadState(BitReader reader) => DeserializeNetworked(reader);

        /// <summary>[Networked] 필드 직렬화. Source Generator가 override합니다.</summary>
        protected virtual void SerializeNetworked(BitWriter writer) { }

        /// <summary>[Networked] 필드 역직렬화. Source Generator가 override합니다.</summary>
        protected virtual void DeserializeNetworked(BitReader reader) { }

        /// <summary>현재 Tick의 Input Authority 플레이어 입력. 호스트는 모든 플레이어, 클라이언트는 자기 입력만 알 수 있습니다.</summary>
        public bool GetInput<T>(out T input) where T : struct, INetworkInput
        {
            input = default;
            var runner = Runner;
            return runner != null && runner.TryGetInput(Object, out input);
        }

        // ---- RPC (Source Generator가 생성한 코드가 씁니다) ----

        /// <summary>오브젝트 안에서의 순서(계층 순). RPC가 어느 behaviour로 갈지 정합니다.</summary>
        internal int BehaviourIndex { get; set; } = -1;

        /// <summary>
        /// 생성된 RpcXxx 메서드가 호출합니다. 인자를 호스트(또는 호스트가 대상에게)로 보내고,
        /// 이 피어도 대상이면 true를 돌려줘서 생성 코드가 핸들러를 바로 실행하게 합니다.
        /// </summary>
        [System.ComponentModel.EditorBrowsable(System.ComponentModel.EditorBrowsableState.Never)]
        protected bool SendRpc(uint rpcId, RpcMeta meta, BitWriter args, out RpcInfo info)
        {
            info = default;
            var obj = Object;
            var runner = Runner;
            if (obj == null || runner == null || !obj.IsSpawned)
            {
                Debug.LogWarning($"[P2PNet] RPC {GetType().Name}.{rpcId:X8} ignored: {name} is not a spawned network object", this);
                return false;
            }
            return runner.SendRpc(obj, BehaviourIndex, rpcId, meta, args, out info);
        }

        /// <summary>RPC 선언 정보 조회. Source Generator가 override합니다.</summary>
        [System.ComponentModel.EditorBrowsable(System.ComponentModel.EditorBrowsableState.Never)]
        protected virtual bool TryGetRpcMeta(uint rpcId, out RpcMeta meta)
        {
            meta = default;
            return false;
        }

        /// <summary>받은 RPC를 핸들러로 전달합니다. Source Generator가 override합니다. 모르는 rpcId면 false.</summary>
        [System.ComponentModel.EditorBrowsable(System.ComponentModel.EditorBrowsableState.Never)]
        protected virtual bool InvokeRpc(uint rpcId, BitReader reader, RpcInfo info) => false;

        internal bool TryGetRpcMetaInternal(uint rpcId, out RpcMeta meta) => TryGetRpcMeta(rpcId, out meta);

        internal bool InvokeRpcInternal(uint rpcId, BitReader reader, RpcInfo info) => InvokeRpc(rpcId, reader, info);
    }

    /// <summary>
    /// Tick 앞뒤 훅 (고급). 이 피어가 오브젝트를 시뮬레이션하는 Tick마다
    /// 모든 오브젝트의 BeforeTick → FixedUpdateNetwork → Physics.Simulate → AfterTick 순서로 호출됩니다.
    /// NetworkTransform은 BeforeTick에서 렌더 보간으로 움직인 Transform을 시뮬레이션 상태로 되돌리고,
    /// AfterTick에서 결과를 캡처합니다.
    /// </summary>
    public interface INetworkTickHooks
    {
        void BeforeTick();
        void AfterTick();
    }

    /// <summary>
    /// 프록시(시뮬레이션하지 않는 오브젝트)를 두 권위 상태 사이로 보간해서 보여주는 behaviour.
    /// 클라이언트에서 매 프레임 Render 전에 호출됩니다.
    /// </summary>
    public interface IInterpolatedBehaviour
    {
        /// <summary>
        /// from/to는 이 behaviour가 <see cref="NetworkBehaviour.WriteState"/>로 쓴 두 상태, alpha는 0..1입니다.
        /// 화면 표현(Transform 등)만 바꾸고 네트워크 상태 필드는 바꾸지 마세요. reader는 호출 안에서만 유효합니다.
        /// </summary>
        void Interpolate(BitReader from, BitReader to, float alpha);
    }
}
