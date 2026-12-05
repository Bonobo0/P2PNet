using P2PNet.Core.Tests.Infrastructure;
using Xunit.Abstractions;

namespace P2PNet.Core.Tests.Replication;

/// <summary>NetworkSession 위에서 스폰/상태/디스폰이 클라이언트에 복제되는지 실제 소켓으로 검증합니다.</summary>
public sealed class SessionReplicationTests(InProcessServer server, ITestOutputHelper output) : IClassFixture<InProcessServer>, IDisposable
{
    private readonly RoomFixture _room = new(server);
    private readonly List<NetworkSession> _sessions = [];

    public void Dispose()
    {
        foreach (var s in _sessions) s.Dispose();
        _room.Dispose();
    }

    private NetworkSession Session(RoomConnection connection, IObjectSpawner? spawner = null)
    {
        var session = new NetworkSession(connection);
        if (spawner != null) session.Objects.Spawner = spawner;
        _sessions.Add(session);
        return session;
    }

    private IEnumerable<Action> Pollers => _sessions.Select(s => (Action)s.Update);

    private static byte[] StateOf(INetworkObjectHandler handler)
    {
        var writer = new BitWriter();
        handler.WriteState(writer);
        return writer.ToArray();
    }

    [Fact]
    public async Task MovingObjects_ReplicateUnderLoss_AndLateJoinerGetsFullState()
    {
        var (host, code) = await _room.HostRoom("repl-host-000000000001");
        var hostSession = Session(host);

        var hostObjects = new List<(NetworkObjectEntry Entry, ToyObject Toy)>();
        for (int i = 0; i < 20; i++)
        {
            var toy = new ToyObject { Value = i };
            hostObjects.Add((hostSession.Spawn(prefabId: 7, toy, flags: ObjectFlags.None), toy));
        }
        // 호스트 Tick마다 오브젝트를 움직입니다.
        hostSession.TickSimulated += tick =>
        {
            foreach (var (_, toy) in hostObjects)
            {
                float angle = tick.Raw * 0.05f + toy.Value;
                toy.Position = new NetVector3(MathF.Cos(angle) * 10, 0, MathF.Sin(angle) * 10);
            }
        };

        var lossy = new LinkSettings { SimulatedLatencyMs = 20, SimulatedJitterMs = 10, SimulatedLossPercent = 10 };
        var clientConn = await _room.JoinAs("repl-client-00000000001", code, lossy);
        var spawner = new ToySpawner();
        var client = Session(clientConn, spawner);
        TestLoop.Until(() => client.IsRunning && spawner.Objects.Count == 20, "20 objects replicated", Pollers);

        var start = DateTime.UtcNow;
        TestLoop.Until(() => DateTime.UtcNow - start > TimeSpan.FromSeconds(2), "2s of replication", Pollers);

        // 클라이언트 오브젝트 상태 = 호스트가 그 Tick에 캡처한 상태
        foreach (var (entry, _) in hostObjects)
        {
            Assert.True(client.Objects.TryGet(entry.Id, out var remote));
            Assert.Equal(7u, remote.Meta.PrefabId);
            var captured = hostSession.ReplicatedStateAt(remote.LatestStateTick, entry.Id);
            Assert.NotNull(captured);
            Assert.Equal(captured, StateOf(spawner.Objects[entry.Id]));
            Assert.True(client.LatestSnapshotTick - remote.LatestStateTick <= 1);
        }
        double seconds = 2.0;
        output.WriteLine($"host sent {hostSession.Stats.SnapshotPacketsSent} packets, {hostSession.Stats.BytesSent / seconds / 1024:0.0} KB/s total " +
                         $"(full {hostSession.FullSnapshotsSent}, delta {hostSession.DeltaSnapshotsSent}), client received {client.Stats.SnapshotsReceived} snapshots");

        // 디스폰은 다음 스냅샷에서 반영됩니다.
        foreach (var (entry, _) in hostObjects.Take(5)) hostSession.Despawn(entry.Id);
        TestLoop.Until(() => spawner.Objects.Count == 15, "despawns replicated", Pollers);
        Assert.Equal(5, spawner.Despawned.Count);

        // 늦게 들어온 참가자는 전체 상태를 받습니다.
        var lateConn = await _room.JoinAs("repl-late-000000000001", code);
        var lateSpawner = new ToySpawner();
        var late = Session(lateConn, lateSpawner);
        TestLoop.Until(() => late.IsRunning && lateSpawner.Objects.Count == 15, "late joiner has 15 objects", Pollers);
        Assert.Equal(hostSession.Objects.NextNetworkId, late.Objects.NextNetworkId);
    }

    [Fact]
    public async Task AuthorityChanges_AndLeaverCleanup_AreReplicated()
    {
        var (host, code) = await _room.HostRoom("auth-host-000000000001");
        var hostSession = Session(host);
        var clientConn = await _room.JoinAs("auth-client-00000000001", code);
        var spawner = new ToySpawner();
        var client = Session(clientConn, spawner);
        TestLoop.Until(() => client.IsRunning, "client running", Pollers);

        var avatar = hostSession.Spawn(1, new ToyObject(), inputAuthority: clientConn.LocalPlayer, flags: ObjectFlags.DestroyWhenInputAuthorityLeaves);
        var ball = hostSession.Spawn(2, new ToyObject(), inputAuthority: clientConn.LocalPlayer);
        TestLoop.Until(() => spawner.Objects.Count == 2, "objects replicated", Pollers);
        Assert.True(client.Objects.TryGet(avatar.Id, out var remoteAvatar));
        Assert.True(client.HasInputAuthority(remoteAvatar));
        Assert.False(client.HasStateAuthority(remoteAvatar));
        Assert.True(hostSession.HasStateAuthority(avatar));

        var changes = new List<NetworkId>();
        client.Objects.MetaChanged += (e, _) => changes.Add(e.Id);
        hostSession.SetAuthority(ball.Id, inputAuthority: PlayerRef.None);
        TestLoop.Until(() => changes.Contains(ball.Id), "authority change replicated", Pollers);

        // 클라이언트가 떠나면 입력 권한 오브젝트(avatar)는 제거되고 나머지는 남습니다.
        hostSession.SetAuthority(ball.Id, inputAuthority: clientConn.LocalPlayer);
        clientConn.Leave();
        TestLoop.Until(() => hostSession.Objects.Count == 1, "leaver cleanup", Pollers);
        Assert.False(hostSession.Objects.TryGet(avatar.Id, out _));
        Assert.True(hostSession.Objects.TryGet(ball.Id, out var ballAfter));
        Assert.Equal(PlayerRef.None, ballAfter.Meta.InputAuthority);
    }
}
