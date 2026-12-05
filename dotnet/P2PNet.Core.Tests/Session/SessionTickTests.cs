using P2PNet.Core.Tests.Infrastructure;
using Xunit.Abstractions;

namespace P2PNet.Core.Tests.Session;

/// <summary>실제 소켓 위에서 NetworkSession의 핸드셰이크, Tick 진행, 시간 동기화를 검증합니다.</summary>
public sealed class SessionTickTests(InProcessServer server, ITestOutputHelper output) : IClassFixture<InProcessServer>, IDisposable
{
    private readonly RoomFixture _room = new(server);
    private readonly List<NetworkSession> _sessions = [];

    public void Dispose()
    {
        foreach (var s in _sessions) s.Dispose();
        _room.Dispose();
    }

    private NetworkSession Session(RoomConnection connection, SessionSettings? settings = null)
    {
        var session = new NetworkSession(connection, settings);
        _sessions.Add(session);
        return session;
    }

    private IEnumerable<Action> Pollers => _sessions.Select(s => (Action)s.Update);

    [Fact]
    public async Task Client_HandshakesAndRuns_AheadOfHost()
    {
        var (host, code) = await _room.HostRoom("tick-host-000000000001");
        var hostSession = Session(host);
        Assert.Equal(SessionState.Running, hostSession.State);

        var states = new List<SessionState>();
        var clientConn = await _room.JoinAs("tick-client-00000000001", code);
        var client = Session(clientConn);
        client.StateChanged += states.Add;
        PlayerRef joined = default;
        hostSession.ClientJoined += p => joined = p;

        TestLoop.Until(() => client.IsRunning && client.LatestSnapshotTick.IsValid, "client running", Pollers);
        Assert.Equal(clientConn.LocalPlayer, joined);
        Assert.Contains(SessionState.Handshaking, states);
        Assert.Equal(SessionState.Running, states[^1]);
        Assert.Equal(30, client.Settings.TickRate);
        Assert.True(client.Tick >= hostSession.Tick, $"client {client.Tick} should lead host {hostSession.Tick}");

        int hostTicks = 0;
        hostSession.TickSimulated += _ => hostTicks++;
        var start = DateTime.UtcNow;
        TestLoop.Until(() => DateTime.UtcNow - start > TimeSpan.FromSeconds(1), "one second", Pollers);
        Assert.InRange(hostTicks, 24, 36); // 30Hz
        Assert.True(client.Stats.InputsSent > 20 && hostSession.Stats.InputsReceived > 20);
        Assert.True(client.Stats.SnapshotsReceived > 20);
    }

    [Fact]
    public async Task WithLatencyAndJitter_InputMarginConvergesToTarget()
    {
        var conditions = new LinkSettings { SimulatedLatencyMs = 50, SimulatedJitterMs = 20, SimulatedLossPercent = 2 };
        var (host, code) = await _room.HostRoom("sync-host-000000000001", links: conditions);
        var hostSession = Session(host);
        var clientConn = await _room.JoinAs("sync-client-00000000001", code, conditions);
        var client = Session(clientConn);
        TestLoop.Until(() => client.IsRunning, "client running", Pollers);

        var margins = new List<int>();
        var start = DateTime.UtcNow;
        TestLoop.Until(() =>
        {
            if (DateTime.UtcNow - start > TimeSpan.FromSeconds(2) && hostSession.GetInputMargin(clientConn.LocalPlayer) is int m) margins.Add(m);
            return DateTime.UtcNow - start > TimeSpan.FromSeconds(5);
        }, "5 seconds of sync", Pollers, TimeSpan.FromSeconds(15));

        double avg = margins.Average();
        int lead = client.Tick - hostSession.Tick;
        output.WriteLine($"host-side margin avg {avg:0.00} (target {client.Settings.InputMarginTicks}), lead {lead} ticks, " +
                         $"scale {client.TimeSync.TimeScale:0.000}, resyncs {client.TimeSync.ResyncCount}, " +
                         $"interp delay {client.Interpolation.DelayTicks:0.0} jitter {client.Interpolation.JitterTicks:0.00}");
        Assert.InRange(avg, 0.5, 4.0);
        Assert.InRange(lead, 2, 9); // 편도 50~70ms ≈ 1.5~2 Tick + margin 2 (+ 측정 시점 차이)
        Assert.True(client.TimeSync.ResyncCount <= 1);

        // 보간 타임라인은 최신 스냅샷보다 뒤에 있어야 합니다.
        double behind = client.LatestSnapshotTick.Raw - client.Interpolation.RenderTick;
        Assert.InRange(behind, 0.0, 8.0);
    }

    [Fact]
    public async Task StaleEpochMessages_AreDropped()
    {
        var (host, code) = await _room.HostRoom("epoch-host-00000000001");
        var hostSession = Session(host);
        var clientConn = await _room.JoinAs("epoch-client-0000000001", code);
        var client = Session(clientConn);
        TestLoop.Until(() => client.IsRunning && hostSession.GetInputMargin(clientConn.LocalPlayer) != null, "client inputs arriving", Pollers);

        var writer = new BitWriter();
        new MessageHeader(MessageType.ClientInput, host.Control.Epoch + 5).Write(writer);
        new ClientInputHeader { ClientTick = new Tick(999999), AckSnapshot = Tick.None }.Write(writer);
        clientConn.Links.Send(host.LocalPlayer, writer.ToArray(), Delivery.ReliableOrdered);
        TestLoop.Until(() => hostSession.Stats.DroppedStaleEpoch > 0, "stale epoch dropped", Pollers);
        Assert.True(hostSession.GetInputMargin(clientConn.LocalPlayer) < 1000);
    }

    [Fact]
    public async Task CustomTickRate_IsAdoptedByClient()
    {
        var (host, code) = await _room.HostRoom("rate-host-000000000001");
        var hostSession = Session(host, new SessionSettings { TickRate = 60, SendRate = 20 });
        var clientConn = await _room.JoinAs("rate-client-00000000001", code);
        var client = Session(clientConn); // 기본 30Hz로 만들어도 호스트 설정을 따름
        TestLoop.Until(() => client.IsRunning, "client running", Pollers);
        Assert.Equal(60, client.Settings.TickRate);
        Assert.Equal(20, client.Settings.SendRate);
        Assert.Equal(3, client.Settings.SendIntervalTicks);

        long before = hostSession.Stats.SnapshotsSent;
        var start = DateTime.UtcNow;
        TestLoop.Until(() => DateTime.UtcNow - start > TimeSpan.FromSeconds(1), "one second", Pollers);
        Assert.InRange(hostSession.Stats.SnapshotsSent - before, 15, 25); // 20Hz
    }

    [Fact]
    public async Task Paused_StopsTicksAndSnapshots_AndResumesWithoutCatchingUp()
    {
        var (host, code) = await _room.HostRoom("pause-host-00000000001");
        var hostSession = Session(host);
        var client = Session(await _room.JoinAs("pause-client-0000000001", code));
        TestLoop.Until(() => client.IsRunning && client.LatestSnapshotTick.IsValid, "client running", Pollers);

        hostSession.Paused = true;
        client.Paused = true;
        var settle = DateTime.UtcNow;
        TestLoop.Until(() => DateTime.UtcNow - settle > TimeSpan.FromMilliseconds(100), "in-flight snapshots arrive", Pollers);
        var hostTick = hostSession.Tick;
        var clientTick = client.Tick;
        long sent = hostSession.Stats.SnapshotsSent;
        long received = client.Stats.SnapshotsReceived;

        var start = DateTime.UtcNow;
        TestLoop.Until(() => DateTime.UtcNow - start > TimeSpan.FromMilliseconds(600), "paused for a while", Pollers);
        Assert.Equal(hostTick, hostSession.Tick);
        Assert.Equal(clientTick, client.Tick);
        Assert.Equal(sent, hostSession.Stats.SnapshotsSent);
        Assert.Equal(received, client.Stats.SnapshotsReceived);
        Assert.Equal(SessionState.Running, client.State); // 연결과 시간 제한 검사는 계속됨

        hostSession.Paused = false;
        client.Paused = false;
        int hostTicks = 0;
        hostSession.TickSimulated += _ => hostTicks++;
        start = DateTime.UtcNow;
        TestLoop.Until(() => DateTime.UtcNow - start > TimeSpan.FromMilliseconds(300), "resumed", Pollers);
        Assert.InRange(hostTicks, 4, 14); // 30Hz * 0.3 s ≈ 9. 멈춘 0.6 s(≈18 Tick)를 따라잡았다면 훨씬 많음
        Assert.True(client.Stats.SnapshotsReceived > received, "client receives snapshots again");
        Assert.True(client.Tick > clientTick, "client ticks again");
    }
}
