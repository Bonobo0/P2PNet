using System;

namespace P2PNet
{
    /// <summary>고정 스텝 accumulator. 경과 시간(× time scale)을 모아 실행할 Tick 수를 돌려줍니다.</summary>
    public sealed class FixedStepClock
    {
        private readonly int _maxTicksPerUpdate;
        private double _accumulator;

        public FixedStepClock(int tickRate, int maxTicksPerUpdate)
        {
            DeltaTime = 1.0 / tickRate;
            _maxTicksPerUpdate = Math.Max(1, maxTicksPerUpdate);
        }

        public double DeltaTime { get; }

        /// <summary>현재 Tick과 다음 Tick 사이 진행률 (0..1). 렌더 보간에 씁니다.</summary>
        public double Alpha => Math.Min(1.0, _accumulator / DeltaTime);

        /// <summary>최대 Tick 수에 걸려 버린 시간(초). 오래 멈췄다는 신호입니다.</summary>
        public double DroppedTime { get; private set; }

        public int Advance(double elapsedSeconds, double timeScale = 1.0)
        {
            if (elapsedSeconds <= 0) return 0;
            _accumulator += elapsedSeconds * timeScale;
            int ticks = 0;
            while (_accumulator >= DeltaTime && ticks < _maxTicksPerUpdate)
            {
                _accumulator -= DeltaTime;
                ticks++;
            }
            if (_accumulator >= DeltaTime)
            {
                DroppedTime += _accumulator - (_accumulator % DeltaTime);
                _accumulator %= DeltaTime;
            }
            return ticks;
        }

        public void Reset()
        {
            _accumulator = 0;
            DroppedTime = 0;
        }
    }

    /// <summary>
    /// 클라이언트 예측 Tick을 호스트보다 적당히 앞서게 유지합니다.
    /// 호스트는 스냅샷마다 "입력 도착 여유"(받은 최신 입력 Tick − 호스트 Tick)를 알려주고,
    /// 클라이언트는 그 값이 목표 margin에 머물도록 시계 속도를 ±MaxTimeScaleAdjust 안에서 조정합니다.
    /// RTT를 따로 추정하지 않아도 지연 변화를 따라가는 방식입니다(Overwatch류).
    /// </summary>
    public sealed class ClientTimeSync
    {
        private const double SmoothingFactor = 0.1;
        private const double Gain = 0.02;      // 목표와 1 Tick 차이당 속도 2%
        private const double DeadBand = 0.5;   // 이 이하 오차는 무시

        private readonly SessionSettings _settings;
        private double _ignoreUntil;

        public ClientTimeSync(SessionSettings settings) => _settings = settings;

        public double TimeScale { get; private set; } = 1.0;
        public double SmoothedMargin { get; private set; }
        public int LastMargin { get; private set; }
        public int ResyncCount { get; private set; }
        public bool HasFeedback { get; private set; }

        public int TargetMargin => _settings.InputMarginTicks;

        /// <summary>처음 예측 Tick: 호스트 Tick + 편도 지연 + 목표 margin.</summary>
        public Tick InitialTick(Tick hostTick, double rttSeconds)
        {
            SmoothedMargin = TargetMargin;
            TimeScale = 1.0;
            HasFeedback = false;
            int oneWay = (int)Math.Ceiling(Math.Max(0, rttSeconds) * 0.5 * _settings.TickRate);
            // 늦는 것(입력 누락 → 오예측)보다 약간 앞서는 것이 낫기 때문에 1 Tick 여유를 더합니다.
            return hostTick + (oneWay + TargetMargin + 1);
        }

        /// <summary>
        /// 호스트 피드백을 반영합니다. 반환값은 즉시 적용할 Tick 보정입니다.
        /// 양수: 그만큼 앞으로 건너뜀, 음수: 그만큼 Tick 진행을 멈춤, 0: 속도 조정만.
        /// </summary>
        public int OnFeedback(int margin, double now, double rttSeconds)
        {
            if (now < _ignoreUntil) return 0;
            LastMargin = margin;
            HasFeedback = true;
            int error = margin - TargetMargin;
            if (Math.Abs(error) >= _settings.ResyncThresholdTicks)
            {
                ResyncCount++;
                SmoothedMargin = TargetMargin;
                TimeScale = 1.0;
                // 이미 전송 중인 피드백은 보정 전 상태라서 한동안 무시합니다.
                _ignoreUntil = now + Math.Max(0.25, rttSeconds * 1.5 + 2.0 / _settings.SendRate);
                return -error;
            }

            SmoothedMargin += (margin - SmoothedMargin) * SmoothingFactor;
            double smoothedError = SmoothedMargin - TargetMargin;
            if (Math.Abs(smoothedError) < DeadBand)
            {
                TimeScale = 1.0;
            }
            else
            {
                double adjust = Math.Max(-_settings.MaxTimeScaleAdjust, Math.Min(_settings.MaxTimeScaleAdjust, smoothedError * Gain));
                TimeScale = 1.0 - adjust; // 너무 앞서 있으면(여유 큼) 느리게, 늦으면 빠르게
            }
            return 0;
        }
    }

    /// <summary>
    /// 프록시(보간) 오브젝트를 그릴 연속 Tick 타임라인.
    /// 스냅샷 도착 시각에서 "호스트 Tick ↔ 로컬 시간" 오프셋을 추정하고, 전송 간격 × N + 지터만큼 늦게 따라갑니다.
    /// 가장 빨리 도착한 스냅샷 기준으로 오프셋을 잡아(비대칭 필터) 늦게 온 패킷이 타임라인을 끌어내리지 않게 합니다.
    /// </summary>
    public sealed class InterpolationClock
    {
        private const double FastRise = 0.5;
        private const double SlowFall = 0.02;
        private const double JitterSmoothing = 0.05;
        private const double CorrectionGain = 0.1;
        private const double MaxCorrection = 0.1;
        private const double SnapThresholdTicks = 5;

        private readonly SessionSettings _settings;
        private double _offset;          // hostTick ≈ now * rate + _offset
        private double _jitterTicks;
        private double _lastAdvanceTime;

        public InterpolationClock(SessionSettings settings) => _settings = settings;

        public bool IsInitialized { get; private set; }

        /// <summary>현재 그려야 할 호스트 Tick (소수 포함).</summary>
        public double RenderTick { get; private set; }

        public Tick LatestTick { get; private set; }

        /// <summary>현재 보간 지연(Tick).</summary>
        public double DelayTicks => _settings.SendIntervalTicks * _settings.InterpolationSendIntervals + _jitterTicks * 2;

        public double JitterTicks => _jitterTicks;

        public void OnSnapshot(Tick tick, double now)
        {
            double sample = tick.Raw - now * _settings.TickRate;
            if (!IsInitialized)
            {
                IsInitialized = true;
                _offset = sample;
                _jitterTicks = 0;
                LatestTick = tick;
                RenderTick = Target(now);
                _lastAdvanceTime = now;
                return;
            }
            if (tick > LatestTick) LatestTick = tick;
            double lateness = _offset - sample; // 양수 = 기준보다 늦게 도착
            _offset += (sample - _offset) * (sample > _offset ? FastRise : SlowFall);
            _jitterTicks += (Math.Max(0, lateness) - _jitterTicks) * JitterSmoothing;
        }

        /// <summary>타임라인을 진행합니다. now는 OnSnapshot과 같은 시계입니다.</summary>
        public void Advance(double now)
        {
            if (!IsInitialized) return;
            double elapsed = Math.Max(0, now - _lastAdvanceTime);
            _lastAdvanceTime = now;
            double target = Target(now);
            double error = target - RenderTick;
            if (Math.Abs(error) > SnapThresholdTicks)
            {
                RenderTick = target;
            }
            else
            {
                double scale = 1.0 + Math.Max(-MaxCorrection, Math.Min(MaxCorrection, error * CorrectionGain));
                RenderTick += elapsed * _settings.TickRate * scale;
            }
            // 받은 적 없는 미래 상태는 그리지 않습니다(외삽 금지).
            if (RenderTick > LatestTick.Raw) RenderTick = LatestTick.Raw;
        }

        private double Target(double now) => now * _settings.TickRate + _offset - DelayTicks;

        public void Reset()
        {
            IsInitialized = false;
            LatestTick = Tick.None;
            RenderTick = 0;
        }
    }
}
