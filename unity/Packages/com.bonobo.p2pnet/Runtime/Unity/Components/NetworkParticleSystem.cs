using UnityEngine;

namespace P2PNet
{
    /// <summary>
    /// ParticleSystem 동기화. 권한 쪽(State Authority, 예측 중인 피어)에서 <see cref="Play"/>, <see cref="Stop"/>, <see cref="Emit"/>를 부르면
    /// 모든 피어에서 같은 seed로 재생됩니다.
    ///
    /// - 이벤트는 카운터로 상태에 실어 보냅니다(스냅샷 기반이라 순서와 손실에 강함). 프록시는 카운터가 바뀌면 한 번 실행합니다.
    /// - 재시뮬레이션 중에는 효과를 내지 않고 카운터만 맞춥니다(한 번만 보여야 하는 효과).
    /// - 늦게 참가한 피어: 처음 받은 상태에서 루프 파티클이 재생 중이면 바로 재생합니다. 이미 지난 1회성 효과는 재생하지 않습니다.
    /// - 표현용 상태라 클라이언트 예측 판정에서는 비교하지 않습니다.
    ///
    /// 상태 레이아웃: u8 playCounter, u8 stopCounter, u8 emitCounter, u16 lastEmitCount, bool playing, u32 seed.
    /// </summary>
    [DisallowMultipleComponent]
    [RequireComponent(typeof(ParticleSystem))]
    [AddComponentMenu("P2PNet/Network Particle System")]
    public class NetworkParticleSystem : NetworkBehaviour
    {
        // 런타임 상태: 스크립트 재컴파일 때 에디터가 되살리지 않도록 [NonSerialized] (NetworkObject 참고).
        [System.NonSerialized] private ParticleSystem _particles;
        [System.NonSerialized] private byte _playCounter, _stopCounter, _emitCounter;
        [System.NonSerialized] private ushort _lastEmitCount;
        [System.NonSerialized] private bool _playing;
        [System.NonSerialized] private uint _seed;
        [System.NonSerialized] private byte _appliedPlay, _appliedStop, _appliedEmit;
        [System.NonSerialized] private bool _received;

        public ParticleSystem Particles
        {
            get
            {
                Initialize();
                return _particles;
            }
        }

        /// <summary>마지막 Play에 쓴 random seed (모든 피어가 같음).</summary>
        public uint Seed => _seed;

        public override bool ComparePrediction => false;

        private bool IsNetworkProxy => IsSpawned && !Object.IsSimulated;
        private bool Forward => Runner == null || Runner.IsForward;

        public void Play()
        {
            Initialize();
            if (IsNetworkProxy)
            {
                _particles.Play(true); // 프록시에서 부른 효과는 화면에만
                return;
            }
            _playCounter++;
            _appliedPlay = _playCounter;
            _playing = true;
            _seed = NextSeed();
            if (Forward) PlayLocal();
        }

        public void Stop()
        {
            Initialize();
            if (IsNetworkProxy)
            {
                _particles.Stop(true);
                return;
            }
            _stopCounter++;
            _appliedStop = _stopCounter;
            _playing = false;
            if (Forward) _particles.Stop(true, ParticleSystemStopBehavior.StopEmitting);
        }

        public void Emit(int count)
        {
            Initialize();
            count = Mathf.Clamp(count, 0, ushort.MaxValue);
            if (IsNetworkProxy)
            {
                _particles.Emit(count);
                return;
            }
            _emitCounter++;
            _appliedEmit = _emitCounter;
            _lastEmitCount = (ushort)count;
            if (Forward) _particles.Emit(count);
        }

        public override void WriteState(BitWriter writer)
        {
            base.WriteState(writer);
            Initialize();
            writer.WriteByte(_playCounter);
            writer.WriteByte(_stopCounter);
            writer.WriteByte(_emitCounter);
            writer.WriteUInt16(_lastEmitCount);
            writer.WriteBool(_playing);
            writer.WriteUInt32(_seed);
        }

        public override void ReadState(BitReader reader)
        {
            base.ReadState(reader);
            Initialize();
            byte play = reader.ReadByte(), stop = reader.ReadByte(), emit = reader.ReadByte();
            ushort emitCount = reader.ReadUInt16();
            bool playing = reader.ReadBool();
            uint seed = reader.ReadUInt32();

            _playCounter = play;
            _stopCounter = stop;
            _emitCounter = emit;
            _lastEmitCount = emitCount;
            _playing = playing;
            _seed = seed;

            bool apply = !IsSpawned || !Object.IsSimulated; // 시뮬레이션하는 피어는 자기 쪽에서 이미 실행했습니다.
            if (!apply)
            {
                _appliedPlay = play;
                _appliedStop = stop;
                _appliedEmit = emit;
                _received = true;
                return;
            }

            if (!_received)
            {
                // 늦게 참가: 재생 중인 루프 파티클만 복원합니다.
                if (playing && _particles.main.loop) PlayLocal();
            }
            else if (Forward)
            {
                if (play != _appliedPlay) PlayLocal();
                if (emit != _appliedEmit) _particles.Emit(emitCount);
                if (stop != _appliedStop) _particles.Stop(true, ParticleSystemStopBehavior.StopEmitting);
            }
            _appliedPlay = play;
            _appliedStop = stop;
            _appliedEmit = emit;
            _received = true;
        }

        private void PlayLocal()
        {
            // 같은 seed로 모든 피어가 같은 모양을 냅니다. seed는 재생 중이 아닐 때만 바꿀 수 있습니다.
            _particles.Stop(true, ParticleSystemStopBehavior.StopEmittingAndClear);
            _particles.useAutoRandomSeed = false;
            _particles.randomSeed = _seed;
            _particles.Play(true);
        }

        private uint NextSeed()
        {
            // 오브젝트 ID와 재생 횟수로 정합니다(호스트와 예측 클라이언트가 같은 값을 냄).
            uint hash = 2166136261;
            hash = (hash ^ Id.Raw) * 16777619;
            hash = (hash ^ _playCounter) * 16777619;
            return hash;
        }

        private void Initialize()
        {
            if (_particles == null) _particles = GetComponent<ParticleSystem>();
        }
    }
}
