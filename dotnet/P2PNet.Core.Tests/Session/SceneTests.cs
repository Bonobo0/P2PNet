using P2PNet.Core.Tests.Infrastructure;

namespace P2PNet.Core.Tests.Session;

/// <summary>씬 전환 프로토콜(SceneLoad/SceneReady, SessionInfo의 현재 씬)을 실제 소켓으로 검증합니다.</summary>
public sealed class SceneTests(InProcessServer server) : IClassFixture<InProcessServer>, IDisposable
{
    private readonly RoomFixture _room = new(server);
    private readonly List<NetworkSession> _sessions = [];

    private sealed class Peer
    {
        public required NetworkSession Session;
        public readonly List<(string Scene, uint LoadId)> Requests = [];
        public readonly List<(string Scene, uint LoadId)> Ready = [];
    }

    public void Dispose()
    {
        foreach (var s in _sessions) s.Dispose();
        _room.Dispose();
    }

    private Peer NewPeer(RoomConnection connection)
    {
        var peer = new Peer { Session = new NetworkSession(connection) };
        peer.Session.SceneLoadRequested += (scene, id) => peer.Requests.Add((scene, id));
        peer.Session.SceneReady += (scene, id) => peer.Ready.Add((scene, id));
        _sessions.Add(peer.Session);
        return peer;
    }

    private void Wait(Func<bool> condition, string what) => TestLoop.Until(condition, what, _sessions.Select(s => (Action)s.Update));

    private void Settle(int milliseconds = 200)
    {
        var watch = System.Diagnostics.Stopwatch.StartNew();
        while (watch.ElapsedMilliseconds < milliseconds)
        {
            foreach (var session in _sessions) session.Update();
            Thread.Sleep(2);
        }
    }

    private async Task<(Peer Host, Peer A, Peer B, string Code)> SetUp(string prefix)
    {
        var (hostConn, code) = await _room.HostRoom($"{prefix}-host-00000001");
        var host = NewPeer(hostConn);
        Wait(() => host.Session.IsRunning, "host running");
        host.Session.SetInitialScene("Lobby");
        var a = NewPeer(await _room.JoinAs($"{prefix}-a-0000000001", code));
        var b = NewPeer(await _room.JoinAs($"{prefix}-b-0000000001", code));
        Wait(() => a.Session.IsRunning && b.Session.IsRunning && host.Session.JoinedClients.Count() == 2, "clients running");
        return (host, a, b, code);
    }

    [Fact]
    public async Task ClientsGetInitialScene_ThenLoadScene_ReachesEveryone_AndSceneReadyWaitsForAll()
    {
        var (host, a, b, _) = await SetUp("scene-load");
        // 참가할 때 SessionInfo로 현재 씬을 받습니다.
        Assert.Equal(("Lobby", 1u), a.Requests.Single());
        Assert.Equal(("Lobby", 1u), b.Requests.Single());

        uint loadId = host.Session.LoadScene("Arena");
        Assert.Equal(2u, loadId);
        Assert.Equal(("Arena", 2u), host.Requests.Single()); // 호스트 자신도 로드 요청을 받음
        Assert.True(host.Session.IsSceneTransitioning);
        Wait(() => a.Requests.Count == 2 && b.Requests.Count == 2, "scene load reached the clients");
        Assert.Equal(("Arena", 2u), a.Requests[1]);
        Assert.Equal("Arena", b.Session.SceneName);

        host.Session.ReportSceneLoaded(2);
        a.Session.ReportSceneLoaded(2);
        a.Session.ReportSceneLoaded(1); // 지난 로드 번호는 무시
        Settle();
        Assert.Empty(host.Ready); // B가 아직 로드 중

        b.Session.ReportSceneLoaded(2);
        Wait(() => host.Ready.Count == 1, "scene ready on the host");
        Assert.Equal(("Arena", 2u), host.Ready.Single());
        Assert.False(host.Session.IsSceneTransitioning);
        Assert.Empty(a.Ready); // SceneReady는 호스트 이벤트
    }

    [Fact]
    public async Task LateJoiner_LoadsCurrentScene_AndSilentClientTimesOut()
    {
        var (host, a, b, code) = await SetUp("scene-late");
        host.Session.SceneReadyTimeoutSeconds = 0.5;
        host.Session.LoadScene("Arena");
        host.Session.ReportSceneLoaded(2);
        Wait(() => a.Requests.Count == 2, "load reached A");
        a.Session.ReportSceneLoaded(2);
        // B는 답하지 않습니다 → 제한 시간 뒤 SceneReady
        Wait(() => host.Ready.Count == 1, "scene ready after timeout");

        var late = NewPeer(await _room.JoinAs("scene-late-c-000000001", code));
        Wait(() => late.Session.IsRunning && late.Requests.Count == 1, "late joiner scene request");
        Assert.Equal(("Arena", 2u), late.Requests.Single());
    }

    [Fact]
    public void SessionInfo_CarriesScene()
    {
        var writer = new BitWriter();
        new SessionInfoMessage { TickRate = 30, SendRate = 15, HostTick = new Tick(9), SceneLoadId = 3, SceneName = "Arena" }.Write(writer);
        var info = SessionInfoMessage.Read(new BitReader(writer.ToArray()));
        Assert.Equal(3u, info.SceneLoadId);
        Assert.Equal("Arena", info.SceneName);

        var load = new BitWriter();
        SceneMessages.WriteLoad(load, 0, "Bad");
        Assert.Throws<ProtocolException>(() => SceneMessages.ReadLoad(new BitReader(load.ToArray()), out _, out _));
    }
}
