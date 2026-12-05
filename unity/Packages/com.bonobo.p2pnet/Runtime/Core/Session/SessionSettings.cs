using System;
using System.Diagnostics;

namespace P2PNet
{
    /// <summary>게임 세션(Tick) 설정. 호스트 값이 SessionInfo로 클라이언트에 전달됩니다.</summary>
    public sealed class SessionSettings
    {
        /// <summary>시뮬레이션 Tick rate (Hz).</summary>
        public int TickRate = 30;

        /// <summary>스냅샷 전송 rate (Hz). TickRate의 약수가 아니면 가장 가까운 Tick 간격으로 보냅니다.</summary>
        public int SendRate = 30;

        /// <summary>클라이언트 입력이 호스트에 도착할 때 확보할 여유 Tick (지터 흡수용).</summary>
        public int InputMarginTicks = 2;

        /// <summary>한 번의 Update에서 실행할 최대 Tick 수 (멈춤 후 따라잡을 때 폭주 방지).</summary>
        public int MaxTicksPerUpdate = 8;

        /// <summary>목표와의 차이가 이 Tick 수 이상이면 속도 조정 대신 즉시 재동기화합니다.</summary>
        public int ResyncThresholdTicks = 10;

        /// <summary>시계 속도 조정 한계 (±5%).</summary>
        public double MaxTimeScaleAdjust = 0.05;

        /// <summary>보간 지연 = 전송 간격 × 이 값 + 관측 지터.</summary>
        public double InterpolationSendIntervals = 2.0;

        /// <summary>재시뮬레이션 최대 Tick 수 (Task 10).</summary>
        public int MaxResimulationTicks = 32;

        /// <summary>호스트 마이그레이션 후 새 호스트와 세션을 다시 맞출 때까지 기다리는 시간(초). 넘기면 세션을 끝냅니다.</summary>
        public double MigrationTimeoutSeconds = 10;

        public double DeltaTime => 1.0 / TickRate;

        /// <summary>스냅샷 사이 Tick 수.</summary>
        public int SendIntervalTicks => Math.Max(1, (int)Math.Round((double)TickRate / Math.Max(1, SendRate)));

        public SessionSettings Clone() => (SessionSettings)MemberwiseClone();

        public void Validate()
        {
            if (TickRate < 1 || TickRate > 120) throw new ArgumentException("TickRate must be 1-120");
            if (SendRate < 1 || SendRate > TickRate) throw new ArgumentException("SendRate must be 1-TickRate");
            if (InputMarginTicks < 0 || InputMarginTicks > 30) throw new ArgumentException("InputMarginTicks must be 0-30");
        }
    }

    /// <summary>세션 시계. 초 단위 단조 증가 시간.</summary>
    public interface ITimeSource
    {
        double Now { get; }
    }

    public sealed class StopwatchTimeSource : ITimeSource
    {
        private readonly Stopwatch _watch = Stopwatch.StartNew();
        public double Now => _watch.Elapsed.TotalSeconds;
    }

    /// <summary>테스트용 수동 시계.</summary>
    public sealed class ManualTimeSource : ITimeSource
    {
        public double Now { get; set; }
        public void Advance(double seconds) => Now += seconds;
    }
}
