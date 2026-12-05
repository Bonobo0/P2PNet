using Xunit.Abstractions;

namespace P2PNet.Core.Tests.Session;

public class FixedStepClockTests
{
    [Fact]
    public void AccumulatesPartialFrames_AndReportsAlpha()
    {
        var clock = new FixedStepClock(30, 8);
        Assert.Equal(0, clock.Advance(0.02));
        Assert.InRange(clock.Alpha, 0.59, 0.61);
        Assert.Equal(1, clock.Advance(0.02)); // 0.04 누적 → 1 Tick, 나머지 0.0067
        Assert.Equal(3, clock.Advance(0.1));
    }

    [Fact]
    public void CapsTicksPerUpdate_AndDropsBacklog()
    {
        var clock = new FixedStepClock(30, 8);
        Assert.Equal(8, clock.Advance(2.0));
        Assert.True(clock.DroppedTime > 1.5);
        Assert.InRange(clock.Advance(0.0), 0, 0); // 밀린 시간이 남아 있지 않음
    }

    [Fact]
    public void TimeScale_ChangesTickRate()
    {
        var fast = new FixedStepClock(30, 100);
        var slow = new FixedStepClock(30, 100);
        int f = 0, s = 0;
        for (int i = 0; i < 600; i++)
        {
            f += fast.Advance(1 / 60.0, 1.05);
            s += slow.Advance(1 / 60.0, 0.95);
        }
        Assert.InRange(f, 314, 316);
        Assert.InRange(s, 284, 286);
    }
}

/// <summary>
/// 가짜 네트워크(지연 + 지터 + 손실)에서 호스트/클라이언트 시계를 돌려 입력 도착 여유가 목표로 수렴하는지 봅니다.
/// NetworkSession과 같은 규칙을 씁니다: 클라이언트는 매 Tick 자기 Tick을 보내고, 호스트는 매 Tick 여유를 돌려줍니다.
/// </summary>
public class TimeSyncSimulationTests(ITestOutputHelper output)
{
    private sealed class Link(double baseDelay, double jitter, double loss, Random rng)
    {
        private readonly PriorityQueue<int, double> _queue = new();
        public void Send(int value, double now)
        {
            if (rng.NextDouble() < loss) return;
            _queue.Enqueue(value, now + baseDelay + rng.NextDouble() * jitter);
        }
        public IEnumerable<int> Receive(double now)
        {
            while (_queue.TryPeek(out int value, out double at) && at <= now)
            {
                _queue.Dequeue();
                yield return value;
            }
        }
    }

    private sealed class Simulation
    {
        public readonly SessionSettings Settings = new() { TickRate = 30, SendRate = 30, InputMarginTicks = 2 };
        public readonly ClientTimeSync Sync;
        public readonly FixedStepClock HostClock, ClientClock;
        public readonly Link Up, Down;
        public Tick HostTick = new(1), ClientTick, LatestInput;
        public double Now;
        public int Stall;
        public readonly List<(double Time, int Margin)> Margins = [];

        public Simulation(double oneWay, double jitter, double loss, int seed)
        {
            var rng = new Random(seed);
            Sync = new ClientTimeSync(Settings);
            HostClock = new FixedStepClock(30, 8);
            ClientClock = new FixedStepClock(30, 8);
            Up = new Link(oneWay, jitter, loss, rng);
            Down = new Link(oneWay, jitter, loss, rng);
            ClientTick = Sync.InitialTick(HostTick, oneWay * 2 + jitter);
        }

        public void Run(double seconds, double frame = 1 / 60.0, bool clientPaused = false)
        {
            double end = Now + seconds;
            double clientElapsed = 0;
            while (Now < end)
            {
                Now += frame;
                // 호스트
                foreach (int t in Up.Receive(Now)) if (t > LatestInput.Raw) LatestInput = new Tick(t);
                int h = HostClock.Advance(frame);
                for (int i = 0; i < h; i++)
                {
                    HostTick += 1;
                    int margin = LatestInput.IsValid ? LatestInput - HostTick : int.MinValue;
                    if (margin != int.MinValue) Down.Send(margin, Now);
                }
                // 클라이언트 (일시정지 동안은 시간이 쌓였다가 한 번에 들어옴)
                clientElapsed += frame;
                if (clientPaused) continue;
                foreach (int margin in Down.Receive(Now))
                {
                    Margins.Add((Now, margin));
                    int correction = Sync.OnFeedback(margin, Now, 0.2);
                    if (correction > 0) ClientTick += correction;
                    else if (correction < 0) Stall = -correction;
                }
                int c = ClientClock.Advance(clientElapsed, Sync.TimeScale);
                clientElapsed = 0;
                if (Stall > 0)
                {
                    int skip = Math.Min(c, Stall);
                    c -= skip;
                    Stall -= skip;
                }
                for (int i = 0; i < c; i++)
                {
                    ClientTick += 1;
                    Up.Send(ClientTick.Raw, Now);
                }
            }
        }

        public double AverageMargin(double since) => Margins.Where(m => m.Time >= since).Average(m => m.Margin);
    }

    [Theory]
    [InlineData(0.02, 0.0, 0.0)]
    [InlineData(0.05, 0.03, 0.02)]
    [InlineData(0.075, 0.05, 0.05)]  // 150ms RTT, 50ms 지터, 5% 손실
    [InlineData(0.15, 0.02, 0.0)]    // 300ms RTT
    public void Converges_ToTargetMargin(double oneWay, double jitter, double loss)
    {
        var sim = new Simulation(oneWay, jitter, loss, seed: 7);
        // 초기 추정을 일부러 틀리게 해서 수렴 과정을 봅니다.
        sim.ClientTick += 4;
        sim.Run(20);
        double avg = sim.AverageMargin(sim.Now - 5);
        output.WriteLine($"oneWay={oneWay * 1000}ms jitter={jitter * 1000}ms loss={loss:P0}: margin avg {avg:0.00}, scale {sim.Sync.TimeScale:0.000}, resyncs {sim.Sync.ResyncCount}, lead {sim.ClientTick - sim.HostTick}");
        Assert.InRange(avg, 1.0, 3.0 + jitter * 30);
        Assert.InRange(sim.Sync.TimeScale, 0.95, 1.05);
        Assert.True(sim.Sync.ResyncCount <= 1);
    }

    [Fact]
    public void LargeStall_TriggersResync_ThenRecovers()
    {
        var sim = new Simulation(0.05, 0.01, 0, seed: 3);
        sim.Run(5);
        int resyncsBefore = sim.Sync.ResyncCount;
        sim.Run(2, clientPaused: true);  // 클라이언트가 2초 멈춤 → 최대 8 Tick만 따라잡음 → 크게 뒤처짐
        sim.Run(3);
        Assert.True(sim.Sync.ResyncCount > resyncsBefore, "expected a hard resync after stall");
        double avg = sim.AverageMargin(sim.Now - 1.5);
        output.WriteLine($"after stall: margin avg {avg:0.00}, resyncs {sim.Sync.ResyncCount}");
        Assert.InRange(avg, 0.5, 3.5);
    }

    [Fact]
    public void FarAhead_Stalls_InsteadOfJumpingBack()
    {
        var sim = new Simulation(0.03, 0.0, 0, seed: 1);
        sim.ClientTick += 40; // 크게 앞서 있음
        sim.Run(4);
        Assert.True(sim.Sync.ResyncCount >= 1);
        Assert.InRange(sim.AverageMargin(sim.Now - 1.5), 0.5, 3.5);
    }
}

public class InterpolationClockTests
{
    [Fact]
    public void StaysBehindLatest_ByAboutDelay_WithJitter()
    {
        var settings = new SessionSettings { TickRate = 30, SendRate = 30 };
        var clock = new InterpolationClock(settings);
        var rng = new Random(11);
        var pending = new PriorityQueue<int, double>();
        double now = 0;
        int hostTick = 100;
        var lags = new List<double>();
        double lastRender = double.MinValue;
        bool monotonic = true;
        for (int frame = 0; frame < 60 * 10; frame++)
        {
            now += 1 / 60.0;
            if (frame % 2 == 0) pending.Enqueue(++hostTick, now + 0.05 + rng.NextDouble() * 0.04);
            while (pending.TryPeek(out int t, out double at) && at <= now)
            {
                pending.Dequeue();
                clock.OnSnapshot(new Tick(t), now);
            }
            clock.Advance(now);
            if (!clock.IsInitialized) continue;
            if (clock.RenderTick < lastRender - 1e-9) monotonic = false;
            lastRender = clock.RenderTick;
            if (frame > 120) lags.Add(clock.LatestTick.Raw - clock.RenderTick);
            Assert.True(clock.RenderTick <= clock.LatestTick.Raw + 1e-9);
        }
        double avgLag = lags.Average();
        Assert.True(monotonic, "render timeline went backwards");
        Assert.InRange(avgLag, 1.0, 4.5); // 전송 간격 1 Tick × 2 + 지터
        Assert.InRange(clock.JitterTicks, 0.05, 1.5);
    }
}
