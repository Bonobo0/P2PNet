using System;
using System.Collections.Generic;

namespace P2PNet
{
    /// <summary>
    /// 복제되는 오브젝트의 상태 직렬화. Unity NetworkObject(또는 테스트용 토이 오브젝트)가 구현합니다.
    /// 상태는 Core 입장에서 불투명한 바이트이며, 같은 상태는 항상 같은 바이트로 써야 변경 감지가 정확합니다.
    /// </summary>
    public interface INetworkObjectHandler
    {
        /// <summary>현재 상태를 씁니다 (State Authority 쪽).</summary>
        void WriteState(BitWriter writer);

        /// <summary>권위 상태를 적용합니다 (프록시 쪽). tick은 그 상태가 유효한 호스트 Tick입니다.</summary>
        void ReadState(BitReader reader, Tick tick);
    }

    /// <summary>
    /// 선택 구현: 예측 판정에서 상태 일부(애니메이션, 파티클처럼 화면 표현용 상태)를 빼고 비교합니다.
    /// 구현하지 않으면 상태 바이트 전체가 같아야 예측이 맞은 것으로 봅니다.
    /// </summary>
    public interface IPredictionComparer
    {
        bool PredictionMatches(byte[] predicted, byte[] authoritative);
    }

    /// <summary>클라이언트에서 스냅샷에 새 오브젝트가 나타나거나 사라질 때 실제 오브젝트를 만들고 지웁니다.</summary>
    public interface IObjectSpawner
    {
        INetworkObjectHandler Spawn(NetworkId id, ObjectMeta meta);
        void Despawn(NetworkId id, INetworkObjectHandler handler);
    }

    /// <summary>보간 버퍼에 쌓는 상태 샘플.</summary>
    public readonly struct StateSample
    {
        public readonly Tick Tick;
        public readonly byte[] State;

        public StateSample(Tick tick, byte[] state)
        {
            Tick = tick;
            State = state;
        }
    }

    /// <summary>레지스트리에 등록된 네트워크 오브젝트 하나.</summary>
    public sealed class NetworkObjectEntry
    {
        public const int HistoryCapacity = 32;

        private readonly StateSample[] _history = new StateSample[HistoryCapacity];
        private int _historyStart;
        private int _historyCount;

        internal NetworkObjectEntry(NetworkId id, ObjectMeta meta, INetworkObjectHandler handler)
        {
            Id = id;
            Meta = meta;
            Handler = handler;
        }

        public NetworkId Id { get; }
        public ObjectMeta Meta { get; internal set; }
        public INetworkObjectHandler Handler { get; internal set; }

        /// <summary>
        /// 클라이언트: 이 오브젝트를 예측 시뮬레이션합니다(보통 로컬 플레이어가 Input Authority인 오브젝트).
        /// 스냅샷 상태를 바로 적용하지 않고, 예측과 다를 때만 되돌려서 다시 시뮬레이션합니다.
        /// false(기본)면 스냅샷 상태를 그대로 받아 보간해서 보여줍니다.
        /// </summary>
        public bool Predicted { get; set; }

        /// <summary>마지막으로 적용한 권위 상태 Tick (클라이언트).</summary>
        public Tick LatestStateTick { get; internal set; }

        /// <summary>마지막 권위 상태 바이트 (클라이언트). 호스트에서는 null.</summary>
        public byte[] LatestState { get; internal set; }

        public int HistoryCount => _historyCount;

        public StateSample GetHistory(int index)
        {
            if ((uint)index >= (uint)_historyCount) throw new ArgumentOutOfRangeException(nameof(index));
            return _history[(_historyStart + index) % HistoryCapacity];
        }

        internal void PushHistory(Tick tick, byte[] state)
        {
            if (_historyCount > 0 && GetHistory(_historyCount - 1).Tick >= tick) return;
            int index = (_historyStart + _historyCount) % HistoryCapacity;
            _history[index] = new StateSample(tick, state);
            if (_historyCount < HistoryCapacity) _historyCount++;
            else _historyStart = (_historyStart + 1) % HistoryCapacity;
        }

        /// <summary>
        /// 보간할 두 상태를 찾습니다. renderTick 이하의 가장 최신 샘플(from)과 그다음 샘플(to), 그리고 0..1 비율.
        /// 샘플이 하나뿐이거나 renderTick이 범위 밖이면 가까운 쪽 하나를 from=to로 돌려줍니다.
        /// </summary>
        public bool TryGetInterpolation(double renderTick, out StateSample from, out StateSample to, out float alpha)
        {
            from = default;
            to = default;
            alpha = 0;
            if (_historyCount == 0) return false;
            var first = GetHistory(0);
            if (renderTick <= first.Tick.Raw)
            {
                from = to = first;
                return true;
            }
            for (int i = _historyCount - 1; i >= 0; i--)
            {
                var sample = GetHistory(i);
                if (sample.Tick.Raw > renderTick) continue;
                from = sample;
                if (i == _historyCount - 1)
                {
                    to = sample;
                    return true;
                }
                to = GetHistory(i + 1);
                alpha = (float)((renderTick - from.Tick.Raw) / (to.Tick.Raw - from.Tick.Raw));
                return true;
            }
            from = to = first;
            return true;
        }

        public override string ToString() => $"{Id} {Meta}";
    }

    /// <summary>어느 시점의 전체 오브젝트 상태 (호스트 캡처 또는 클라이언트 복원).</summary>
    internal sealed class WorldState
    {
        public Tick Tick;
        public uint NextNetworkId;
        public readonly Dictionary<NetworkId, ObjectRecord> Objects = new Dictionary<NetworkId, ObjectRecord>();
    }

    internal struct ObjectRecord
    {
        public ObjectMeta Meta;

        /// <summary>상태 바이트. 바뀌지 않은 Tick끼리는 같은 배열 참조를 공유합니다.</summary>
        public byte[] State;
    }
}
