using P2PNet.Core.Tests.Infrastructure;
using Xunit.Abstractions;

namespace P2PNet.Core.Tests.Prediction;

/// <summary>입력 전달, 클라이언트 예측, Reconciliation, State Authority 이양을 실제 소켓으로 검증합니다.</summary>
public sealed class PredictionTests(InProcessServer server, ITestOutputHelper output) : IClassFixture<InProcessServer>, IDisposable
{
    private readonly RoomFixture _room = new(server);
    private readonly List<NetworkSession> _sessions = [];

    public void Dispose()
    {
        foreach (var s in _sessions) s.Dispose();
        _room.Dispose();
    }

    private (NetworkSession Session, ToyGame Game) Start(RoomConnection connection)
    {
        var session = new NetworkSession(connection);
        _sessions.Add(session);
        return (session, new ToyGame(session));
    }

    private IEnumerable<Action> Pollers => _sessions.Select(s => (Action)s.Update);

    private void RunFor(TimeSpan duration)
    {
        var start = DateTime.UtcNow;
        TestLoop.Until(() => DateTime.UtcNow - start > duration, $"{duration.TotalSeconds}s", Pollers, duration + TimeSpan.FromSeconds(10));
    }

    private static MoveInput Pattern(Tick tick, int stopAt) => tick.Raw >= stopAt
        ? default
        : new MoveInput { Dx = (sbyte)((tick.Raw / 15) % 3 - 1), Jump = tick.Raw % 45 == 0 };

    [Fact]
    public async Task PredictedAvatar_UnderLatencyAndLoss_ConvergesToHostState()
    {
        var bad = new LinkSettings { SimulatedLatencyMs = 75, SimulatedJitterMs = 20, SimulatedLossPercent = 5 };
        var (host, code) = await _room.HostRoom("pred-host-000000000001", links: bad);
        var (hostSession, hostGame) = Start(host);
        var clientConn = await _room.JoinAs("pred-client-00000000001", code, bad);
        var (client, clientGame) = Start(clientConn);
        TestLoop.Until(() => client.IsRunning, "client running", Pollers);

        var avatar = hostSession.Spawn(ToyGame.AvatarPrefab, new Avatar(), inputAuthority: clientConn.LocalPlayer);
        TestLoop.Until(() => client.Objects.TryGet(avatar.Id, out var e) && e.Predicted, "predicted avatar replicated", Pollers);

        int stopAt = client.Tick.Raw + 30 * 4;   // 4초 동안 움직이고 멈춤
        clientGame.Script = tick => Pattern(tick, stopAt);
        RunFor(TimeSpan.FromSeconds(6));

        var hostAvatar = (Avatar)avatar.Handler;
        Assert.True(client.Objects.TryGet(avatar.Id, out var remote));
        var clientAvatar = (Avatar)remote.Handler;
        output.WriteLine($"host X={hostAvatar.X} jumps={hostAvatar.Jumps} | client X={clientAvatar.X} jumps={clientAvatar.Jumps} | " +
                         $"mispredictions {client.Prediction.Mispredictions}, resim ticks {client.Prediction.ResimulatedTicks}, snaps {client.Prediction.Snaps}, " +
                         $"host repeated {hostSession.Prediction.RepeatedInputs} late {hostSession.Prediction.LateInputs}, snapshots {client.Stats.SnapshotsReceived}");

        // 멈춘 뒤에는 예측과 권위 상태가 정확히 같아야 합니다.
        Assert.NotEqual(0, hostAvatar.X);
        Assert.Equal(hostAvatar.X, clientAvatar.X);
        Assert.Equal(hostAvatar.Jumps, clientAvatar.Jumps);
        Assert.Equal(0, client.Prediction.Snaps);
        // 오예측은 드물어야 합니다(스폰 직후 1회 + 손실로 입력이 늦은 경우).
        Assert.True(client.Prediction.Mispredictions < client.Stats.SnapshotsReceived / 5,
            $"too many mispredictions: {client.Prediction.Mispredictions}/{client.Stats.SnapshotsReceived}");
        // 1회성 이벤트는 순방향 Tick마다 한 번만 나고, 재시뮬레이션에서는 다시 나오지 않습니다.
        // (손실로 호스트가 입력을 놓치면 예측한 이벤트가 권위 결과와 다를 수 있습니다. 그것은 오예측으로 보정됩니다.)
        Assert.True(clientGame.ForwardJumpEvents > 0);
        Assert.Equal(clientGame.ForwardJumpTicks.Count, clientGame.ForwardJumpTicks.Distinct().Count());
    }

    [Fact]
    public async Task ClientSeesOwnInput_Immediately()
    {
        var latency = new LinkSettings { SimulatedLatencyMs = 100 };
        var (host, code) = await _room.HostRoom("instant-host-0000000001", links: latency);
        var (hostSession, _) = Start(host);
        var clientConn = await _room.JoinAs("instant-client-000000001", code, latency);
        var (client, clientGame) = Start(clientConn);
        TestLoop.Until(() => client.IsRunning, "client running", Pollers);
        var avatar = hostSession.Spawn(ToyGame.AvatarPrefab, new Avatar(), inputAuthority: clientConn.LocalPlayer);
        TestLoop.Until(() => client.Objects.TryGet(avatar.Id, out var e) && e.Predicted, "avatar", Pollers);
        RunFor(TimeSpan.FromMilliseconds(300));

        int moveFrom = client.Tick.Raw + 3;
        clientGame.Script = tick => new MoveInput { Dx = (sbyte)(tick.Raw >= moveFrom ? 1 : 0) };
        clientGame.ForwardAvatarX.Clear();
        RunFor(TimeSpan.FromMilliseconds(500));

        // 입력을 넣은 바로 그 Tick에 클라이언트 화면(예측 상태)이 움직입니다. 왕복 200ms를 기다리지 않습니다.
        var first = clientGame.ForwardAvatarX.First(s => s.Tick.Raw == moveFrom);
        var before = clientGame.ForwardAvatarX.First(s => s.Tick.Raw == moveFrom - 1);
        Assert.Equal(before.X + 10, first.X);
    }

    [Fact]
    public async Task HostOverride_CausesMisprediction_AndResimulation()
    {
        var latency = new LinkSettings { SimulatedLatencyMs = 50 };
        var (host, code) = await _room.HostRoom("override-host-000000001", links: latency);
        var (hostSession, _) = Start(host);
        var clientConn = await _room.JoinAs("override-client-00000001", code, latency);
        var (client, clientGame) = Start(clientConn);
        TestLoop.Until(() => client.IsRunning, "client running", Pollers);
        var avatar = hostSession.Spawn(ToyGame.AvatarPrefab, new Avatar(), inputAuthority: clientConn.LocalPlayer);
        clientGame.Script = _ => new MoveInput { Dx = 1 };
        TestLoop.Until(() => client.Objects.TryGet(avatar.Id, out var e) && e.Predicted, "avatar", Pollers);
        RunFor(TimeSpan.FromSeconds(1));

        long mispredictionsBefore = client.Prediction.Mispredictions;
        int resimBefore = clientGame.ResimulatedCalls;
        ((Avatar)avatar.Handler).X += 100000; // 호스트 쪽 텔레포트: 클라이언트가 예측할 수 없는 변화
        RunFor(TimeSpan.FromMilliseconds(500));

        clientGame.Script = _ => default;
        RunFor(TimeSpan.FromMilliseconds(700));
        Assert.True(client.Prediction.Mispredictions > mispredictionsBefore);
        Assert.True(clientGame.ResimulatedCalls > resimBefore);
        Assert.True(client.Objects.TryGet(avatar.Id, out var remote));
        Assert.Equal(((Avatar)avatar.Handler).X, ((Avatar)remote.Handler).X);
        Assert.True(((Avatar)remote.Handler).X > 100000);
    }

    [Fact]
    public async Task StateAuthority_CanBeRequestedAndReleased_AndOthersSeeClientSimulation()
    {
        var (host, code) = await _room.HostRoom("owner-host-00000000001");
        var (hostSession, _) = Start(host);
        var ownerConn = await _room.JoinAs("owner-client-a-00000001", code);
        var (owner, _) = Start(ownerConn);
        var watcherConn = await _room.JoinAs("owner-client-b-00000001", code);
        var (watcher, _) = Start(watcherConn);
        TestLoop.Until(() => owner.IsRunning && watcher.IsRunning, "clients running", Pollers);

        // Input Authority가 없는 오브젝트는 게임이 필터로 허용해야 가져갈 수 있습니다.
        hostSession.AuthorityRequestFilter = (_, entry) => entry.Meta.InputAuthority.IsNone;
        var ballEntry = hostSession.Spawn(ToyGame.BallPrefab, new Ball());
        var hostBall = (Ball)ballEntry.Handler;
        TestLoop.Until(() => owner.Objects.TryGet(ballEntry.Id, out _) && watcher.Objects.TryGet(ballEntry.Id, out _), "ball replicated", Pollers);

        // 다른 플레이어가 Input Authority인 오브젝트는 요청해도 거부됩니다.
        var avatar = hostSession.Spawn(ToyGame.AvatarPrefab, new Avatar(), inputAuthority: watcherConn.LocalPlayer);
        TestLoop.Until(() => owner.Objects.TryGet(avatar.Id, out _), "avatar replicated", Pollers);
        owner.RequestStateAuthority(avatar.Id);

        owner.RequestStateAuthority(ballEntry.Id);
        TestLoop.Until(() => owner.Objects.TryGet(ballEntry.Id, out var b) && owner.HasStateAuthority(b), "authority granted", Pollers);
        Assert.Equal(1, hostSession.Prediction.AuthorityRequestsDenied);
        Assert.False(hostSession.HasStateAuthority(ballEntry));
        Assert.True(watcher.Objects.TryGet(ballEntry.Id, out var watcherBall));
        TestLoop.Until(() => watcherBall.Meta.StateAuthority == ownerConn.LocalPlayer, "watcher sees new owner", Pollers);

        // 소유자가 시뮬레이션한 상태가 호스트를 거쳐 다른 클라이언트에 전달됩니다.
        int hostXAtGrant = hostBall.X;
        RunFor(TimeSpan.FromSeconds(1));
        Assert.True(owner.Objects.TryGet(ballEntry.Id, out var ownerBall));
        int ownerX = ((Ball)ownerBall.Handler).X;
        Assert.True(hostSession.Prediction.ClientStatesApplied > 10);
        Assert.InRange(hostBall.X, ownerX - 10, ownerX);            // 호스트는 소유자 상태를 조금 늦게 받음
        Assert.True(((Ball)watcherBall.Handler).X > hostXAtGrant);  // 관전자도 움직임을 봄

        owner.ReleaseStateAuthority(ballEntry.Id);
        TestLoop.Until(() => hostSession.HasStateAuthority(ballEntry), "authority returned", Pollers);
        int afterRelease = hostBall.X;
        RunFor(TimeSpan.FromMilliseconds(500));
        Assert.True(hostBall.X > afterRelease + 5, "host resumes simulating the ball");
    }

    [Fact]
    public async Task StateAuthority_DefaultPolicy_DeniesClientWithoutInputAuthority_AndIgnoresItsState()
    {
        var (host, code) = await _room.HostRoom("deny-host-000000000001");
        var (hostSession, _) = Start(host);
        var attackerConn = await _room.JoinAs("deny-client-0000000001", code);
        var (attacker, _) = Start(attackerConn);
        TestLoop.Until(() => attacker.IsRunning, "client running", Pollers);

        // Input Authority 없이 스폰한 호스트 권한 오브젝트(보스, 스위치 같은 공유 오브젝트)
        var ballEntry = hostSession.Spawn(ToyGame.BallPrefab, new Ball());
        var hostBall = (Ball)ballEntry.Handler;
        TestLoop.Until(() => attacker.Objects.TryGet(ballEntry.Id, out _), "ball replicated", Pollers);

        // 필터가 없으면 Input Authority가 아닌 클라이언트의 요청은 거부됩니다.
        attacker.RequestStateAuthority(ballEntry.Id);
        TestLoop.Until(() => hostSession.Prediction.AuthorityRequestsDenied == 1, "request denied", Pollers);
        RunFor(TimeSpan.FromMilliseconds(300));
        Assert.Equal(0, hostSession.Prediction.AuthorityRequestsApproved);
        Assert.True(hostSession.HasStateAuthority(ballEntry));
        Assert.True(attacker.Objects.TryGet(ballEntry.Id, out var attackerBall));
        Assert.True(attackerBall.Meta.StateAuthority.IsNone);

        // 권한 없이 보낸 상태 패킷은 호스트가 무시합니다.
        const int forgedX = -1_000_000;
        for (int i = 0; i < 10; i++)
        {
            SendForgedObjectState(attackerConn, new Tick(attacker.Tick.Raw + 1000), ballEntry.Id, forgedX);
            RunFor(TimeSpan.FromMilliseconds(50));
        }
        Assert.Equal(0, hostSession.Prediction.ClientStatesApplied);
        Assert.True(hostBall.X >= 0);

        // 대조군: 게임이 필터로 허용하면 같은 패킷이 적용됩니다(위조 패킷 형식이 맞다는 확인).
        hostSession.AuthorityRequestFilter = (_, entry) => entry.Meta.InputAuthority.IsNone;
        attacker.RequestStateAuthority(ballEntry.Id);
        TestLoop.Until(() => attacker.HasStateAuthority(attackerBall), "authority granted with filter", Pollers);
        SendForgedObjectState(attackerConn, new Tick(attacker.Tick.Raw + 1000), ballEntry.Id, forgedX);
        TestLoop.Until(() => hostBall.X == forgedX, "forged state applied after opt-in", Pollers);
    }

    private static void SendForgedObjectState(RoomConnection from, Tick tick, NetworkId id, int x)
    {
        var state = new BitWriter();
        state.WriteVarInt(x);
        var writer = new BitWriter();
        new MessageHeader(MessageType.ClientObjectState, from.Control.Epoch).Write(writer);
        writer.WriteVarUInt((ulong)tick.Raw);
        writer.AlignToByte();
        writer.WriteByte(1);
        ClientObjectStateCodec.WriteEntry(writer, id, state.AsSpan());
        Assert.True(from.Links.Send(from.Room.Host, writer.AsSpan(), Delivery.ReliableOrdered));
    }

    [Fact]
    public async Task HostSeesClientInputs_AndRepeatsLastInputWhenMissing()
    {
        var (host, code) = await _room.HostRoom("input-host-00000000001");
        var (hostSession, _) = Start(host);
        var clientConn = await _room.JoinAs("input-client-0000000001", code);
        var (client, clientGame) = Start(clientConn);
        TestLoop.Until(() => client.IsRunning, "client running", Pollers);
        var avatar = hostSession.Spawn(ToyGame.AvatarPrefab, new Avatar(), inputAuthority: clientConn.LocalPlayer);
        clientGame.Script = _ => new MoveInput { Dx = 1 };
        RunFor(TimeSpan.FromSeconds(1));
        int x1 = ((Avatar)avatar.Handler).X;
        Assert.InRange(x1, 150, 350); // 약 30 Tick × 10

        // 클라이언트가 입력 전송을 멈추면(크래시 흉내) 호스트는 직전 입력을 반복합니다.
        long repeatedBefore = hostSession.Prediction.RepeatedInputs;
        _sessions.Remove(client);
        client.Dispose();
        clientConn.Crash();
        RunFor(TimeSpan.FromMilliseconds(500));
        Assert.True(hostSession.Prediction.RepeatedInputs > repeatedBefore + 5);
        Assert.True(((Avatar)avatar.Handler).X > x1 + 50);
    }
}
