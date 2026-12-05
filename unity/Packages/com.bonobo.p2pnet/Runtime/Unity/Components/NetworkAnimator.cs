using System.Collections.Generic;
using UnityEngine;

namespace P2PNet
{
    /// <summary>
    /// Animator 동기화. 권한 쪽(State Authority, 예측 중인 피어)은 평소처럼 Animator 파라미터를 바꾸고,
    /// 트리거만 <see cref="SetTrigger(string)"/>로 호출하세요. 프록시는 받은 파라미터를 Animator에 적용합니다.
    ///
    /// - float/int/bool 파라미터: 상태로 보냅니다(커브가 제어하는 파라미터는 제외).
    /// - 트리거: 트리거마다 카운터를 보내고, 프록시는 카운터가 바뀌면 트리거를 한 번 겁니다. 재시뮬레이션 중에는 걸지 않습니다.
    /// - 레이어 상태: 레이어마다 현재(전이 중이면 다음) 상태 해시를 보냅니다. 처음 받을 때(늦게 참가) 그 상태로 바로 이동하고,
    ///   그 뒤에는 전이 중이 아닌데 3번 연속 다르면 맞춥니다(파라미터로 따라가지 못한 경우의 보정).
    /// - 프레임 단위로 바뀌는 표현용 상태라 클라이언트 예측 판정에서는 비교하지 않습니다(<see cref="ComparePrediction"/>).
    ///
    /// 파라미터 순서는 AnimatorController에서 정해지므로 모든 피어가 같은 컨트롤러를 써야 합니다.
    /// </summary>
    [DisallowMultipleComponent]
    [RequireComponent(typeof(Animator))]
    [AddComponentMenu("P2PNet/Network Animator")]
    public class NetworkAnimator : NetworkBehaviour
    {
        private const int ResyncAfterMismatches = 3;

        // 런타임 상태: 스크립트 재컴파일 때 에디터가 되살리지 않도록 [NonSerialized] (NetworkObject 참고).
        // 되살리면 _initialized만 남고 파라미터 목록은 비어서 피어마다 상태 레이아웃이 달라질 수 있습니다.
        [System.NonSerialized] private Animator _animator;
        private readonly List<AnimatorControllerParameter> _parameters = new List<AnimatorControllerParameter>();
        private readonly List<int> _triggers = new List<int>();
        [System.NonSerialized] private byte[] _triggerCounters = new byte[0];
        [System.NonSerialized] private byte[] _appliedCounters = new byte[0];
        [System.NonSerialized] private int[] _layerStates = new int[0];
        [System.NonSerialized] private int[] _mismatches = new int[0];
        private readonly Dictionary<int, int> _triggerIndex = new Dictionary<int, int>();
        [System.NonSerialized] private bool _initialized;
        [System.NonSerialized] private bool _received;

        public Animator Animator
        {
            get
            {
                Initialize();
                return _animator;
            }
        }

        public override bool ComparePrediction => false;

        /// <summary>프록시로 보고 있는지(권한 없이 받은 상태를 따라가는 중).</summary>
        private bool IsNetworkProxy => IsSpawned && !Object.IsSimulated;

        /// <summary>트리거를 겁니다. 권한 쪽에서 부르면 모든 피어에서 한 번씩 걸립니다.</summary>
        public void SetTrigger(string name) => SetTrigger(Animator.StringToHash(name));

        public void SetTrigger(int hash)
        {
            Initialize();
            if (!_triggerIndex.TryGetValue(hash, out int index))
            {
                _animator.SetTrigger(hash); // 동기화 대상이 아닌 트리거(컨트롤러에 없음)는 로컬에서만
                return;
            }
            var runner = Runner;
            if (IsNetworkProxy)
            {
                _animator.SetTrigger(hash); // 프록시에서 건 트리거는 화면에만 적용됩니다.
                return;
            }
            _triggerCounters[index]++;
            _appliedCounters[index] = _triggerCounters[index];
            if (runner == null || runner.IsForward) _animator.SetTrigger(hash);
        }

        public override void WriteState(BitWriter writer)
        {
            base.WriteState(writer);
            Initialize();
            foreach (var parameter in _parameters)
            {
                switch (parameter.type)
                {
                    case AnimatorControllerParameterType.Float:
                        writer.WriteFloat(_animator.GetFloat(parameter.nameHash));
                        break;
                    case AnimatorControllerParameterType.Int:
                        writer.WriteVarInt(_animator.GetInteger(parameter.nameHash));
                        break;
                    case AnimatorControllerParameterType.Bool:
                        writer.WriteBool(_animator.GetBool(parameter.nameHash));
                        break;
                }
            }
            foreach (byte counter in _triggerCounters) writer.WriteByte(counter);
            writer.WriteByte((byte)_layerStates.Length);
            for (int layer = 0; layer < _layerStates.Length; layer++) writer.WriteInt32(CurrentStateHash(layer));
        }

        public override void ReadState(BitReader reader)
        {
            base.ReadState(reader);
            Initialize();
            bool apply = !IsSpawned || !Object.IsSimulated; // 시뮬레이션하는 피어(되돌리기)는 자기 Animator를 유지합니다.
            foreach (var parameter in _parameters)
            {
                switch (parameter.type)
                {
                    case AnimatorControllerParameterType.Float:
                        float f = reader.ReadFloat();
                        if (apply) _animator.SetFloat(parameter.nameHash, f);
                        break;
                    case AnimatorControllerParameterType.Int:
                        int i = (int)reader.ReadVarInt();
                        if (apply) _animator.SetInteger(parameter.nameHash, i);
                        break;
                    case AnimatorControllerParameterType.Bool:
                        bool b = reader.ReadBool();
                        if (apply) _animator.SetBool(parameter.nameHash, b);
                        break;
                }
            }

            bool forward = Runner == null || Runner.IsForward;
            for (int t = 0; t < _triggers.Count; t++)
            {
                byte counter = reader.ReadByte();
                _triggerCounters[t] = counter;
                if (!apply) continue;
                // 처음 받은 상태(늦게 참가)의 카운터는 기준값일 뿐 트리거를 걸지 않습니다.
                if (_received && forward && counter != _appliedCounters[t]) _animator.SetTrigger(_triggers[t]);
                _appliedCounters[t] = counter;
            }

            int layers = reader.ReadByte();
            for (int layer = 0; layer < layers; layer++)
            {
                int hash = reader.ReadInt32();
                if (layer >= _layerStates.Length) continue;
                _layerStates[layer] = hash;
                if (apply && hash != 0) SyncLayer(layer, hash, force: !_received);
            }
            _received = true;
        }

        private void SyncLayer(int layer, int hash, bool force)
        {
            if (!_animator.isActiveAndEnabled || _animator.runtimeAnimatorController == null) return;
            if (!force)
            {
                if (_animator.IsInTransition(layer) || CurrentStateHash(layer) == hash)
                {
                    _mismatches[layer] = 0;
                    return;
                }
                if (++_mismatches[layer] < ResyncAfterMismatches) return;
            }
            _mismatches[layer] = 0;
            if (_animator.HasState(layer, hash)) _animator.Play(hash, layer, 0f);
        }

        private int CurrentStateHash(int layer)
        {
            if (!_animator.isActiveAndEnabled || _animator.runtimeAnimatorController == null) return 0;
            return _animator.IsInTransition(layer)
                ? _animator.GetNextAnimatorStateInfo(layer).fullPathHash
                : _animator.GetCurrentAnimatorStateInfo(layer).fullPathHash;
        }

        private void Initialize()
        {
            if (_initialized) return;
            _initialized = true;
            _animator = GetComponent<Animator>();
            _parameters.Clear();
            _triggers.Clear();
            _triggerIndex.Clear();
            if (_animator.runtimeAnimatorController != null)
            {
                foreach (var parameter in _animator.parameters)
                {
                    if (parameter.type == AnimatorControllerParameterType.Trigger)
                    {
                        _triggerIndex[parameter.nameHash] = _triggers.Count;
                        _triggers.Add(parameter.nameHash);
                    }
                    else if (!_animator.IsParameterControlledByCurve(parameter.nameHash))
                    {
                        _parameters.Add(parameter);
                    }
                }
            }
            _triggerCounters = new byte[_triggers.Count];
            _appliedCounters = new byte[_triggers.Count];
            _layerStates = new int[_animator.runtimeAnimatorController != null ? _animator.layerCount : 0];
            _mismatches = new int[_layerStates.Length];
        }
    }
}
