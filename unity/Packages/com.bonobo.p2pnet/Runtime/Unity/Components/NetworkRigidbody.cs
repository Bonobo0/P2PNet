using UnityEngine;

namespace P2PNet
{
    /// <summary>
    /// 3D Rigidbody 동기화: 속도(linearVelocity), 각속도, sleep. 위치/회전은 같은 오브젝트의 <see cref="NetworkTransform"/>이 맡습니다.
    ///
    /// - 시뮬레이션하는 피어: 원래 Rigidbody 설정대로 물리가 움직입니다(Physics.Simulate는 NetworkManager가 Tick마다 호출).
    ///   Tick 전에 속도를 시뮬레이션 상태로 되돌리고(예측 보정 뒤 재시뮬레이션용), Tick 뒤에 캡처합니다.
    /// - 프록시: kinematic으로 바꿔 로컬 물리가 움직이지 않게 하고 NetworkTransform 보간을 따릅니다. 권한이 바뀌면 원래 설정으로 돌아갑니다.
    /// - Rigidbody.interpolation은 끕니다(렌더 보간은 NetworkTransform이 함).
    ///
    /// 상태 레이아웃: 양자화 속도, 양자화 각속도, bool sleeping.
    /// 한계: 클라이언트에서 예측하는 물체와 프록시(kinematic)의 충돌은 호스트와 결과가 달라 보정이 생깁니다.
    /// </summary>
    [DisallowMultipleComponent]
    [RequireComponent(typeof(Rigidbody))]
    [AddComponentMenu("P2PNet/Network Rigidbody")]
    public class NetworkRigidbody : NetworkBehaviour, INetworkTickHooks
    {
        [SerializeField, Min(1f)] private float _velocityRange = 64f;
        [SerializeField, Min(0.0001f)] private float _velocityPrecision = 0.01f;

        // 런타임 상태: 스크립트 재컴파일 때 에디터가 되살리지 않도록 [NonSerialized] (NetworkObject 참고).
        [System.NonSerialized] private Rigidbody _body;
        [System.NonSerialized] private bool _originalKinematic;
        [System.NonSerialized] private bool _initialized;
        [System.NonSerialized] private Vector3 _velocity;
        [System.NonSerialized] private Vector3 _angularVelocity;
        [System.NonSerialized] private bool _sleeping;

        public Rigidbody Body
        {
            get
            {
                Initialize();
                return _body;
            }
        }

        public Vector3 SimulatedVelocity => _velocity;

        /// <summary>이 피어에서 물리로 움직이는지(프록시면 kinematic으로 고정).</summary>
        public bool IsDriven => Object != null && Object.IsSpawned && Object.IsSimulated;

        public override void Spawned()
        {
            Initialize();
            if (GetComponent<NetworkTransform>() == null)
                Debug.LogError($"[P2PNet] {name}: NetworkRigidbody needs a NetworkTransform on the same object", this);
            if (IsDriven) Capture();
            UpdateMode();
        }

        public override void Despawned(NetworkManager runner)
        {
            if (_body != null) _body.isKinematic = _originalKinematic;
        }

        void INetworkTickHooks.BeforeTick()
        {
            UpdateMode();
            if (_body.isKinematic) return;
            _body.linearVelocity = _velocity;
            _body.angularVelocity = _angularVelocity;
            if (_sleeping) _body.Sleep();
        }

        void INetworkTickHooks.AfterTick() => Capture();

        public override void Render() => UpdateMode();

        public override void WriteState(BitWriter writer)
        {
            base.WriteState(writer);
            Initialize();
            writer.WriteQuantizedVector3(_velocity, -_velocityRange, _velocityRange, _velocityPrecision);
            writer.WriteQuantizedVector3(_angularVelocity, -_velocityRange, _velocityRange, _velocityPrecision);
            writer.WriteBool(_sleeping);
        }

        public override void ReadState(BitReader reader)
        {
            base.ReadState(reader);
            Initialize();
            _velocity = reader.ReadQuantizedUnityVector3(-_velocityRange, _velocityRange, _velocityPrecision);
            _angularVelocity = reader.ReadQuantizedUnityVector3(-_velocityRange, _velocityRange, _velocityPrecision);
            _sleeping = reader.ReadBool();
            // 예측 보정(되돌리기)이면 재시뮬레이션 전에 BeforeTick이 속도를 적용합니다.
        }

        private void Initialize()
        {
            if (_initialized) return;
            _initialized = true;
            _body = GetComponent<Rigidbody>();
            _originalKinematic = _body.isKinematic;
            _body.interpolation = RigidbodyInterpolation.None;
        }

        private void Capture()
        {
            Initialize();
            if (_body.isKinematic)
            {
                _velocity = Vector3.zero;
                _angularVelocity = Vector3.zero;
                _sleeping = false;
                return;
            }
            _velocity = Snap(_body.linearVelocity);
            _angularVelocity = Snap(_body.angularVelocity);
            _sleeping = _body.IsSleeping();
        }

        private void UpdateMode()
        {
            Initialize();
            bool kinematic = IsDriven ? _originalKinematic : true;
            if (_body.isKinematic != kinematic) _body.isKinematic = kinematic;
        }

        /// <summary>네트워크 정밀도로 맞춥니다(예측과 권위 상태가 같은 값에서 출발하도록).</summary>
        private Vector3 Snap(Vector3 value) => new Vector3(Snap(value.x), Snap(value.y), Snap(value.z));

        private float Snap(float value)
        {
            Quantization.Quantize(value, -_velocityRange, _velocityRange, _velocityPrecision, out ulong quantized, out _);
            return Quantization.Dequantize(quantized, -_velocityRange, _velocityRange, _velocityPrecision);
        }
    }
}
