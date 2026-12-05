using System;
using System.Collections.Generic;
using System.Diagnostics;

namespace P2PNet
{
    /// <summary>
    /// 게임 데이터 수신 경로에 지연/지터/손실을 넣는 테스트용 네트워크 조건기.
    /// LiteNetLib 내장 시뮬레이션은 DEBUG 빌드에서만 동작해서(NuGet 릴리스 DLL에서는 꺼짐) 별도로 둡니다.
    /// 규칙: 모든 메시지에 기본 지연을 넣고, 지터와 손실은 Unreliable/Sequenced에만 적용합니다
    /// (reliable은 LiteNetLib가 이미 전달을 보장했으므로 버리거나 순서를 바꾸면 안 됩니다).
    /// </summary>
    internal sealed class LinkConditioner
    {
        private struct Pending
        {
            public long ReleaseAt;
            public long Sequence;
            public PlayerRef From;
            public byte[] Data;
            public Delivery Delivery;
        }

        private readonly LinkSettings _settings;
        private readonly Random _random = new Random();
        private readonly List<Pending> _queue = new List<Pending>();
        private long _lastReliableRelease;
        private long _sequence;

        public LinkConditioner(LinkSettings settings) => _settings = settings;

        public bool Enabled => _settings.SimulatedLatencyMs > 0 || _settings.SimulatedJitterMs > 0 || _settings.SimulatedLossPercent > 0;

        public long DroppedPackets { get; private set; }

        /// <summary>메시지를 큐에 넣습니다. 손실로 버려지면 false.</summary>
        public void Enqueue(PlayerRef from, ReadOnlyMemory<byte> data, Delivery delivery)
        {
            bool unreliable = delivery == Delivery.Unreliable || delivery == Delivery.Sequenced;
            if (unreliable && _settings.SimulatedLossPercent > 0 && _random.NextDouble() * 100 < _settings.SimulatedLossPercent)
            {
                DroppedPackets++;
                return;
            }
            long now = Stopwatch.GetTimestamp();
            double delayMs = _settings.SimulatedLatencyMs;
            if (unreliable && _settings.SimulatedJitterMs > 0) delayMs += _random.NextDouble() * _settings.SimulatedJitterMs;
            long release = now + (long)(delayMs * Stopwatch.Frequency / 1000);
            if (!unreliable)
            {
                // reliable은 순서를 지킵니다.
                if (release < _lastReliableRelease) release = _lastReliableRelease;
                _lastReliableRelease = release;
            }
            _queue.Add(new Pending { ReleaseAt = release, Sequence = _sequence++, From = from, Data = data.ToArray(), Delivery = delivery });
        }

        /// <summary>시간이 된 메시지를 도착 순서대로 전달합니다.</summary>
        public void Release(Action<PlayerRef, ReadOnlyMemory<byte>, Delivery> deliver)
        {
            if (_queue.Count == 0) return;
            long now = Stopwatch.GetTimestamp();
            _queue.Sort((a, b) => a.ReleaseAt != b.ReleaseAt ? a.ReleaseAt.CompareTo(b.ReleaseAt) : a.Sequence.CompareTo(b.Sequence));
            int released = 0;
            while (released < _queue.Count && _queue[released].ReleaseAt <= now) released++;
            if (released == 0) return;
            var due = _queue.GetRange(0, released);
            _queue.RemoveRange(0, released);
            foreach (var item in due) deliver(item.From, item.Data, item.Delivery);
        }

        public void Clear() => _queue.Clear();
    }
}
