using System;
using System.Collections.Generic;

namespace P2PNet
{
    /// <summary>
    /// 게임 시뮬레이션 콜백. Unity NetworkManager(또는 테스트/CLI)가 구현해서 <see cref="NetworkSession.Simulation"/>에 넣습니다.
    /// </summary>
    public interface ISimulation
    {
        /// <summary>
        /// 로컬 플레이어의 이번 Tick 입력을 씁니다. 순방향 Tick마다 한 번 호출되고, 재시뮬레이션에서는 저장된 입력을 다시 씁니다.
        /// 최대 <see cref="ClientInputCodec.MaxInputBytes"/>바이트.
        /// </summary>
        void WriteInput(Tick tick, BitWriter writer);

        /// <summary>
        /// Tick 하나를 시뮬레이션합니다. 입력은 <see cref="NetworkSession.TryGetInput"/>으로 읽습니다.
        /// 호스트: 자신이 State Authority인 모든 오브젝트. 클라이언트: Predicted 오브젝트와 자기가 State Authority인 오브젝트.
        /// <see cref="NetworkSession.IsResimulation"/>이면 보정 중이므로 효과음/파티클 같은 1회성 이벤트를 내지 마세요.
        /// </summary>
        void Simulate(Tick tick);
    }

    /// <summary>입력 구조체용 직렬화 계약. <see cref="NetworkSession.TryGetInput{T}"/>로 읽습니다.</summary>
    public interface INetworkInput
    {
        void Write(BitWriter writer);
        void Read(BitReader reader);
    }

    /// <summary>예측/보정 통계.</summary>
    public sealed class PredictionStats
    {
        /// <summary>권위 상태와 예측이 달라 재시뮬레이션한 횟수.</summary>
        public long Mispredictions;
        public long ResimulatedTicks;

        /// <summary>재시뮬레이션 구간이 MaxResimulationTicks를 넘어 권위 상태로 바로 맞춘 횟수.</summary>
        public long Snaps;

        /// <summary>호스트: 너무 늦게 도착해 버린 입력 수.</summary>
        public long LateInputs;

        /// <summary>호스트: 입력이 없어 직전 입력을 반복한 Tick 수.</summary>
        public long RepeatedInputs;

        public long ClientStatesApplied;
        public long AuthorityRequestsApproved;
        public long AuthorityRequestsDenied;
    }

    /// <summary>Tick별 입력 바이트 링 버퍼 (고정 크기 슬롯 재사용).</summary>
    internal sealed class InputRing
    {
        private readonly int[] _ticks;
        private readonly byte[][] _data;
        private readonly int[] _lengths;

        public InputRing(int capacity = 64)
        {
            _ticks = new int[capacity];
            _data = new byte[capacity][];
            _lengths = new int[capacity];
            for (int i = 0; i < capacity; i++) _data[i] = new byte[ClientInputCodec.MaxInputBytes];
        }

        public int Capacity => _ticks.Length;

        public void Set(Tick tick, ReadOnlySpan<byte> input)
        {
            if (input.Length > ClientInputCodec.MaxInputBytes) throw new ArgumentException("input too large");
            int slot = tick.Raw % _ticks.Length;
            _ticks[slot] = tick.Raw;
            input.CopyTo(_data[slot]);
            _lengths[slot] = input.Length;
        }

        public bool Contains(Tick tick) => tick.IsValid && _ticks[tick.Raw % _ticks.Length] == tick.Raw;

        public bool TryGet(Tick tick, out byte[] buffer, out int length)
        {
            int slot = tick.Raw % _ticks.Length;
            if (!tick.IsValid || _ticks[slot] != tick.Raw)
            {
                buffer = null;
                length = 0;
                return false;
            }
            buffer = _data[slot];
            length = _lengths[slot];
            return true;
        }

        public void Clear() => Array.Clear(_ticks, 0, _ticks.Length);
    }

    /// <summary>클라이언트 예측 상태 기록: Tick별 Predicted 오브젝트 상태 (오예측 판정용).</summary>
    internal sealed class PredictionHistory
    {
        private readonly int[] _ticks;
        private readonly Dictionary<NetworkId, byte[]>[] _states;

        public PredictionHistory(int capacity = 64)
        {
            _ticks = new int[capacity];
            _states = new Dictionary<NetworkId, byte[]>[capacity];
            for (int i = 0; i < capacity; i++) _states[i] = new Dictionary<NetworkId, byte[]>();
        }

        public Dictionary<NetworkId, byte[]> Begin(Tick tick)
        {
            int slot = tick.Raw % _ticks.Length;
            _ticks[slot] = tick.Raw;
            _states[slot].Clear();
            return _states[slot];
        }

        public Dictionary<NetworkId, byte[]> Get(Tick tick)
        {
            int slot = tick.Raw % _ticks.Length;
            return tick.IsValid && _ticks[slot] == tick.Raw ? _states[slot] : null;
        }

        public void Clear() => Array.Clear(_ticks, 0, _ticks.Length);
    }
}
