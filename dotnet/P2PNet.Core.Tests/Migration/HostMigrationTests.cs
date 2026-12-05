using P2PNet.Core.Tests.Infrastructure;
using P2PNet.Core.Tests.Prediction;
using Xunit.Abstractions;

namespace P2PNet.Core.Tests.Migration;

/// <summary>호스트 정상 이탈/크래시/참가 중 마이그레이션/타임아웃을 실제 소켓으로 검증합니다.</summary>
public sealed class HostMigrationTests(InProcessServer server, ITestOutputHelper output) : IClassFixture<InProcessServer>, IDisposable
{
    private readonly RoomFixture _room = new(server);
    private readonly List<NetworkSession> _sessions = [];
    private readonly List<RoomConnection> _bareConnections = [];

    public void Dispose()
    {
        foreach (var s in _sessions) s.Dispose();
        _room.Dispose();
    }

    private sealed class Peer(RoomConnection connection, NetworkSession session, ToyGame game)
    {
        public RoomConnection Connection { get; } = connection;
        public NetworkSession Session { get; } = session;
        public ToyGame Game { get; } = game;
        public readonly List<bool> Completed = [];
        public readonly List<PlayerRef> Joined = [];
        public readonly List<PlayerRef> Rejoined = [];
        public PlayerRef Player => Connection.LocalPlayer;
    }

    private Peer Wrap(RoomConnection connection, SessionSettings? settings = null)
    {
        var session = new NetworkSession(connection, settings);
        _sessions.Add(session);
        var peer = new Peer(connection, session, new ToyGame(session));
        session.HostMigrationCompleted += peer.Completed.Add;
        session.ClientJoined += peer.Joined.Add;
        session.ClientRejoined += peer.Rejoined.Add;
        return peer;
    }

    private IEnumerable<Action> Pollers =>
        _sessions.Select(s => (Action)s.Update).Concat(_bareConnections.Select(c => (Action)c.Poll)).ToList();

    private void Until(Func<bool> condition, string description, TimeSpan? timeout = null) =>
        TestLoop.Until(condition, description, Pollers, timeout ?? TimeSpan.FromSeconds(15));

    private void RunFor(TimeSpan duration)
    {
        var start = DateTime.UtcNow;
        Until(() => DateTime.UtcNow - start > duration, $"{duration.TotalSeconds}s");
    }

    private async Task<(Peer Host, Peer A, Peer B, NetworkObjectEntry Ball, NetworkObjectEntry HostAvatar, NetworkObjectEntry AvatarA, NetworkObjectEntry AvatarB)> SetupThree(string prefix)
    {
        var (hostConn, code) = await _room.HostRoom($"{prefix}-host-00000001");
        var host = Wrap(hostConn);
        var a = Wrap(await _room.JoinAs($"{prefix}-a-0000000001", code));
        var b = Wrap(await _room.JoinAs($"{prefix}-b-0000000001", code));
        Until(() => a.Session.IsRunning && b.Session.IsRunning, "clients running");

        var ball = host.Session.Spawn(ToyGame.BallPrefab, new Ball());
        var hostAvatar = host.Session.Spawn(ToyGame.AvatarPrefab, new Avatar(), inputAuthority: host.Player, flags: ObjectFlags.DestroyWhenInputAuthorityLeaves);
        var avatarA = host.Session.Spawn(ToyGame.AvatarPrefab, new Avatar(), inputAuthority: a.Player, flags: ObjectFlags.DestroyWhenInputAuthorityLeaves);
        var avatarB = host.Session.Spawn(ToyGame.AvatarPrefab, new Avatar(), inputAuthority: b.Player, flags: ObjectFlags.DestroyWhenInputAuthorityLeaves);
        a.Game.Script = _ => new MoveInput { Dx = 1 };
        b.Game.Script = _ => new MoveInput { Dx = -1 };
        Until(() => a.Session.Objects.Count == 4 && b.Session.Objects.Count == 4, "objects replicated");
        RunFor(TimeSpan.FromMilliseconds(500));
        return (host, a, b, ball, hostAvatar, avatarA, avatarB);
    }

    private static int BallX(Peer peer, NetworkId id) => peer.Session.Objects.TryGet(id, out var e) ? ((Ball)e.Handler).X : -1;
    private static int AvatarX(Peer peer, NetworkId id) => peer.Session.Objects.TryGet(id, out var e) ? ((Avatar)e.Handler).X : int.MinValue;

    private void AssertMigratedToA(Peer a, Peer b, NetworkObjectEntry ball, NetworkObjectEntry hostAvatar, NetworkObjectEntry avatarA, NetworkObjectEntry avatarB, int ballXBefore)
    {
        Until(() => b.Session.IsRunning && !b.Session.IsMigrating && b.Session.LatestSnapshotTick.IsValid, "B rejoined new host");
        Assert.True(a.Session.IsHost);
        Assert.Equal(2u, a.Connection.Room.Epoch);
        Assert.Equal([true], a.Completed);
        Assert.Equal([false], b.Completed);
        Assert.Equal([b.Player], a.Rejoined);   // 재접속으로 처리 (새 아바타 스폰 같은 참가 처리를 다시 하지 않도록)
        Assert.Empty(a.Joined);

        // 이전 호스트의 아바타는 제거되고, 나머지 오브젝트는 그대로 이어집니다.
        Until(() => !b.Session.Objects.TryGet(hostAvatar.Id, out _), "host avatar despawned on B");
        Assert.False(a.Session.Objects.TryGet(hostAvatar.Id, out _));
        Assert.Equal(3, a.Session.Objects.Count);
        Assert.Equal(3, b.Session.Objects.Count);

        // 새 호스트가 공(호스트 권한)을 계속 시뮬레이션하고, B도 그 결과를 봅니다.
        int ballOnA = BallX(a, ball.Id);
        Assert.True(ballOnA >= ballXBefore, $"ball went backwards: {ballOnA} < {ballXBefore}");
        RunFor(TimeSpan.FromMilliseconds(700));
        Assert.True(BallX(a, ball.Id) > ballOnA + 10);
        Until(() => Math.Abs(BallX(b, ball.Id) - BallX(a, ball.Id)) < 15, "B follows the ball");

        // B의 입력이 새 호스트에 전달되고, 멈추면 B의 예측과 새 호스트 권위 상태가 일치합니다.
        int bOnA = AvatarX(a, avatarB.Id);
        RunFor(TimeSpan.FromMilliseconds(500));
        Assert.True(AvatarX(a, avatarB.Id) < bOnA, "new host applies B's input");
        a.Game.Script = _ => default;
        b.Game.Script = _ => default;
        RunFor(TimeSpan.FromMilliseconds(800));
        Assert.Equal(AvatarX(a, avatarB.Id), AvatarX(b, avatarB.Id));
        Assert.Equal(AvatarX(a, avatarA.Id), AvatarX(b, avatarA.Id));

        // 새 호스트가 만드는 오브젝트 ID는 기존 ID와 겹치지 않습니다.
        var spawned = a.Session.Spawn(ToyGame.BallPrefab, new Ball());
        Assert.True(spawned.Id.Raw > avatarB.Id.Raw);
        Until(() => b.Session.Objects.TryGet(spawned.Id, out _), "new object replicated");
    }

    [Fact]
    public async Task GracefulHostLeave_PromotesClient_AndPreservesState()
    {
        var (host, a, b, ball, hostAvatar, avatarA, avatarB) = await SetupThree("mig-leave");
        int ballBefore = BallX(a, ball.Id);
        host.Connection.Leave();
        Until(() => a.Session.IsHost, "A promoted");
        output.WriteLine($"A promoted at {a.Session.Tick} (last snapshot ball X {ballBefore})");
        AssertMigratedToA(a, b, ball, hostAvatar, avatarA, avatarB, ballBefore);
    }

    [Fact]
    public async Task HostCrash_IsDetected_AndStaleEpochMessagesAreIgnored()
    {
        var (host, a, b, ball, hostAvatar, avatarA, avatarB) = await SetupThree("mig-crash");
        int ballBefore = BallX(a, ball.Id);
        _sessions.Remove(host.Session);
        host.Session.Dispose();
        host.Connection.Crash();
        var crashedAt = DateTime.UtcNow;
        Until(() => a.Session.IsHost, "A promoted after crash");
        output.WriteLine($"crash detected and migrated in {(DateTime.UtcNow - crashedAt).TotalMilliseconds:0}ms");
        AssertMigratedToA(a, b, ball, hostAvatar, avatarA, avatarB, ballBefore);

        // 이전 epoch로 보낸 메시지는 새 호스트가 버립니다.
        long dropped = a.Session.Stats.DroppedStaleEpoch;
        var writer = new BitWriter();
        new MessageHeader(MessageType.ClientInput, 1).Write(writer);
        new ClientInputHeader { ClientTick = new Tick(99999), AckSnapshot = Tick.None }.Write(writer);
        b.Connection.Links.Send(a.Player, writer.ToArray(), Delivery.ReliableOrdered);
        Until(() => a.Session.Stats.DroppedStaleEpoch > dropped, "stale epoch dropped");
    }

    [Fact]
    public async Task HostCrash_WhileClientIsJoining_PicksLinkedMember_AndJoinerGetsFullState()
    {
        var (hostConn, code) = await _room.HostRoom("mig-join-host-000001");
        var host = Wrap(hostConn);
        var a = Wrap(await _room.JoinAs("mig-join-a-0000000001", code));
        Until(() => a.Session.IsRunning, "A running");
        var ball = host.Session.Spawn(ToyGame.BallPrefab, new Ball());
        Until(() => a.Session.Objects.TryGet(ball.Id, out _), "ball on A");

        // C가 제어 연결만 맺은 직후(세션 핸드셰이크 전)에 호스트가 죽습니다.
        var lobby = await server.LoginAsync("mig-join-c-0000000001", "C");
        var ticket = await lobby.JoinByCodeAsync(code);
        var cConn = _room.NewConnection();
        var c = Wrap(cConn);
        cConn.Join(ticket);
        Until(() => cConn.Control.State == ControlState.Connected, "C in room");
        Assert.False(c.Session.IsRunning);
        _sessions.Remove(host.Session);
        host.Session.Dispose();
        host.Connection.Crash();

        Until(() => a.Session.IsHost || c.Session.IsHost, "new host chosen");
        Assert.True(a.Session.IsHost, "the member that was already in the session should become host");
        Until(() => c.Session.IsRunning && c.Session.Objects.TryGet(ball.Id, out _), "C joined new host with full state");
        Assert.Equal([c.Player], a.Joined);   // C는 처음 참가하는 것이므로 Joined
        Assert.Empty(a.Rejoined);
    }

    [Fact]
    public async Task MigrationTimeout_StopsSession_AndLeavesRoom()
    {
        var (hostConn, code) = await _room.HostRoom("mig-timeout-host-0001");
        var host = Wrap(hostConn);
        var aConn = await _room.JoinAs("mig-timeout-a-00000001", code);
        var a = Wrap(aConn);
        var b = Wrap(await _room.JoinAs("mig-timeout-b-00000001", code), new SessionSettings { MigrationTimeoutSeconds = 2 });
        Until(() => a.Session.IsRunning && b.Session.IsRunning, "clients running");

        // 새 호스트가 될 A의 세션이 응답하지 않게 합니다(연결은 살아 있음).
        _sessions.Remove(a.Session);
        a.Session.Dispose();
        _bareConnections.Add(aConn);

        SessionStopReason? reason = null;
        b.Session.Stopped += r => reason = r;
        host.Connection.Leave();
        Until(() => reason != null, "B gives up");
        Assert.Equal(SessionStopReason.MigrationFailed, reason);
        Until(() => b.Connection.Control.State == ControlState.Disconnected, "B left the room");
        Assert.Equal(DisconnectCode.LeftRoom, b.Connection.Control.LastDisconnectCode);
    }
}
