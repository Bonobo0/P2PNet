using UnityEngine;

namespace P2PNet
{
    /// <summary>
    /// Transform(로컬 위치/회전/스케일) 동기화.
    ///
    /// - 시뮬레이션하는 피어(State Authority, 예측 오브젝트): FixedUpdateNetwork에서 Transform을 움직이면 Tick 끝(AfterTick)에
    ///   캡처해서 상태로 씁니다. 렌더 프레임에는 이전 Tick과 현재 Tick 사이를 보간해서 그리고, 다음 Tick 전(BeforeTick)에
    ///   시뮬레이션 상태로 되돌립니다. 그래서 FixedUpdateNetwork 밖(Update 등)에서 Transform을 바꾸면 되돌려집니다. 순간이동은
    ///   <see cref="Teleport"/>를 쓰세요.
    /// - 프록시: 두 스냅샷 사이를 보간합니다. 순간이동이면 보간하지 않고 바로 옮깁니다.
    /// - 위치는 Tick마다 네트워크 정밀도로 맞춥니다(SnapToNetworkPrecision). 호스트와 예측하는 클라이언트가 같은 값에서 출발해야
    ///   예측 상태와 권위 상태가 바이트 단위로 같아지기 때문입니다.
    ///
    /// 상태 레이아웃: u8 teleportKey, [양자화 위치], [회전 32비트], [스케일 float×3] (설정에 따라, 모든 피어가 같은 프리팹 설정).
    /// </summary>
    [DisallowMultipleComponent]
    [AddComponentMenu("P2PNet/Network Transform")]
    public class NetworkTransform : NetworkBehaviour, IInterpolatedBehaviour, INetworkTickHooks
    {
        [SerializeField] private bool _syncPosition = true;
        [SerializeField] private bool _syncRotation = true;
        [SerializeField] private bool _syncScale;

        [Tooltip("위치 범위 ±값 (로컬 좌표)")]
        [SerializeField, Min(1f)] private float _positionRange = 512f;

        [Tooltip("위치 정밀도 (m)")]
        [SerializeField, Min(0.0001f)] private float _positionPrecision = 0.01f;

        [Tooltip("시뮬레이션하는 오브젝트를 Tick 사이에서 부드럽게 그립니다.")]
        [SerializeField] private bool _smoothRendering = true;

        [Tooltip("Tick마다 위치/회전을 네트워크 정밀도로 맞춥니다(예측 정확도).")]
        [SerializeField] private bool _snapToNetworkPrecision = true;

        // 런타임 상태: 스크립트 재컴파일 때 에디터가 되살리지 않도록 [NonSerialized] (NetworkObject 참고).
        [System.NonSerialized] private Vector3 _position, _previousPosition;
        [System.NonSerialized] private Quaternion _rotation = Quaternion.identity, _previousRotation = Quaternion.identity;
        [System.NonSerialized] private Vector3 _scale = Vector3.one, _previousScale = Vector3.one;
        [System.NonSerialized] private byte _teleportKey;
        [System.NonSerialized] private bool _captured;

        public bool SyncPosition => _syncPosition;
        public bool SyncRotation => _syncRotation;
        public bool SyncScale => _syncScale;
        public float PositionRange => _positionRange;
        public float PositionPrecision => _positionPrecision;

        /// <summary>마지막 Tick의 시뮬레이션 위치 (렌더 보간 전 값).</summary>
        public Vector3 SimulatedPosition => _position;
        public Quaternion SimulatedRotation => _rotation;

        /// <summary>코드로 만드는 템플릿용 설정.</summary>
        public void Configure(bool position = true, bool rotation = true, bool scale = false, float positionRange = 512f, float positionPrecision = 0.01f)
        {
            _syncPosition = position;
            _syncRotation = rotation;
            _syncScale = scale;
            _positionRange = Mathf.Max(1f, positionRange);
            _positionPrecision = Mathf.Max(0.0001f, positionPrecision);
        }

        public override void Spawned()
        {
            Capture(snap: HasStateAuthority && _snapToNetworkPrecision);
            SetPrevious();
            if (HasStateAuthority) Apply(_position, _rotation, _scale);
        }

        /// <summary>
        /// 순간이동 (State Authority 또는 예측 중인 피어). 렌더 보간 없이 옮기고, 프록시도 보간하지 않고 바로 옮깁니다.
        /// </summary>
        public void Teleport(Vector3 localPosition, Quaternion localRotation)
        {
            _position = _snapToNetworkPrecision ? SnapPosition(localPosition) : localPosition;
            _rotation = _snapToNetworkPrecision ? SnapRotation(localRotation) : localRotation;
            _teleportKey++;
            _captured = true;
            SetPrevious();
            Apply(_position, _rotation, _scale);
        }

        // ---- Tick 훅 ----

        void INetworkTickHooks.BeforeTick()
        {
            EnsureCaptured();
            Apply(_position, _rotation, _scale);
        }

        void INetworkTickHooks.AfterTick()
        {
            SetPrevious();
            Capture(_snapToNetworkPrecision);
            if (_snapToNetworkPrecision) Apply(_position, _rotation, _scale);
        }

        // ---- 상태 ----

        public override void WriteState(BitWriter writer)
        {
            base.WriteState(writer);
            EnsureCaptured();
            writer.WriteByte(_teleportKey);
            if (_syncPosition) writer.WriteQuantizedVector3(_position, -_positionRange, _positionRange, _positionPrecision);
            if (_syncRotation) writer.WriteQuaternion(_rotation);
            if (_syncScale) writer.WriteVector3(_scale);
        }

        public override void ReadState(BitReader reader)
        {
            base.ReadState(reader);
            EnsureCaptured();
            ReadInto(reader, out _teleportKey, ref _position, ref _rotation, ref _scale);
            _captured = true;
            SetPrevious();
            Apply(_position, _rotation, _scale);
        }

        public void Interpolate(BitReader from, BitReader to, float alpha)
        {
            EnsureCaptured();
            Vector3 fromPosition = _position, toPosition = _position, fromScale = _scale, toScale = _scale;
            Quaternion fromRotation = _rotation, toRotation = _rotation;
            ReadInto(from, out byte fromKey, ref fromPosition, ref fromRotation, ref fromScale);
            ReadInto(to, out byte toKey, ref toPosition, ref toRotation, ref toScale);
            if (fromKey != toKey) alpha = 1f; // 순간이동 사이는 보간하지 않습니다.
            Apply(Vector3.Lerp(fromPosition, toPosition, alpha), Quaternion.Slerp(fromRotation, toRotation, alpha), Vector3.Lerp(fromScale, toScale, alpha));
        }

        public override void Render()
        {
            if (!_smoothRendering || Object == null || !Object.IsSimulated || Runner == null) return;
            float alpha = Runner.LocalAlpha;
            Apply(Vector3.Lerp(_previousPosition, _position, alpha), Quaternion.Slerp(_previousRotation, _rotation, alpha), Vector3.Lerp(_previousScale, _scale, alpha));
        }

        private void ReadInto(BitReader reader, out byte key, ref Vector3 position, ref Quaternion rotation, ref Vector3 scale)
        {
            key = reader.ReadByte();
            if (_syncPosition) position = reader.ReadQuantizedUnityVector3(-_positionRange, _positionRange, _positionPrecision);
            if (_syncRotation) rotation = reader.ReadUnityQuaternion();
            if (_syncScale) scale = reader.ReadUnityVector3();
        }

        // ---- 내부 ----

        private void EnsureCaptured()
        {
            if (!_captured) Capture(snap: false);
        }

        private void Capture(bool snap)
        {
            var t = transform;
            _position = snap ? SnapPosition(t.localPosition) : t.localPosition;
            _rotation = snap ? SnapRotation(t.localRotation) : t.localRotation;
            _scale = t.localScale;
            _captured = true;
        }

        private void SetPrevious()
        {
            _previousPosition = _position;
            _previousRotation = _rotation;
            _previousScale = _scale;
        }

        private void Apply(Vector3 position, Quaternion rotation, Vector3 scale)
        {
            var t = transform;
            if (_syncPosition) t.localPosition = position;
            if (_syncRotation) t.localRotation = rotation;
            if (_syncScale) t.localScale = scale;
        }

        private Vector3 SnapPosition(Vector3 value) => new Vector3(Snap(value.x), Snap(value.y), Snap(value.z));

        private float Snap(float value)
        {
            Quantization.Quantize(value, -_positionRange, _positionRange, _positionPrecision, out ulong quantized, out _);
            return Quantization.Dequantize(quantized, -_positionRange, _positionRange, _positionPrecision);
        }

        private static Quaternion SnapRotation(Quaternion value)
        {
            Quantization.CompressQuaternion(value.ToNet(), Quantization.DefaultQuaternionBits, out int largest, out uint a, out uint b, out uint c);
            return Quantization.DecompressQuaternion(largest, a, b, c, Quantization.DefaultQuaternionBits).ToUnity();
        }
    }
}
