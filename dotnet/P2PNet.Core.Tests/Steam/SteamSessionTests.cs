using P2PNet.Core.Tests.Prediction;

namespace P2PNet.Core.Tests.Steam;

/// <summary>
/// Steam 모드 위에서 NetworkSession이 서버 모드와 똑같이 도는지: 핸드셰이크, 복제, 예측, 호스트 마이그레이션(정상 이탈/크래시), 강퇴.
/// </summary>
public sealed class SteamSessionTests : IDisposable
{
    private readonly SteamWorld _world = new();

    public void Dispose() => _world.Dispose();

    private sealed record Scene(SteamPeer Host, SteamPeer A, SteamPeer B, NetworkObjectEntry Ball, NetworkObjectEntry HostAvatar, NetworkObjectEntry AvatarA, NetworkObjectEntry AvatarB);

    private Scene SetupThree()
    {
        var host = _world.Host("Host");
        _world.StartSession(host);
        var a = _world.Join("A", host);
        _world.StartSession(a);
        var b = _world.Join("B", host);
        _world.StartSession(b);
        _world.Until(() => a.Session!.IsRunning && b.Session!.IsRunning, "clients running");

        var ball = host.Session!.Spawn(ToyGame.BallPrefab, new Ball());
        const ObjectFlags flags = ObjectFlags.DestroyWhenInputAuthorityLeaves;
        var hostAvatar = host.Session.Spawn(ToyGame.AvatarPrefab, new Avatar(), inputAuthority: host.Player, flags: flags);
        var avatarA = host.Session.Spawn(ToyGame.AvatarPrefab, new Avatar(), inputAuthority: a.Player, flags: flags);
        var avatarB = host.Session.Spawn(ToyGame.AvatarPrefab, new Avatar(), inputAuthority: b.Player, flags: flags);
        a.Game!.Script = _ => new MoveInput { Dx = 1 };
        b.Game!.Script = _ => new MoveInput { Dx = -1 };
        _world.Until(() => a.Session!.Objects.Count == 4 && b.Session!.Objects.Count == 4, "objects replicated");
        _world.RunFor(TimeSpan.FromMilliseconds(400));
        return new Scene(host, a, b, ball, hostAvatar, avatarA, avatarB);
    }

    private static int BallX(SteamPeer peer, NetworkId id) => peer.Session!.Objects.TryGet(id, out var e) ? ((Ball)e.Handler).X : -1;
    private static int AvatarX(SteamPeer peer, NetworkId id) => peer.Session!.Objects.TryGet(id, out var e) ? ((Avatar)e.Handler).X : int.MinValue;

    [Fact]
    public void Session_Handshakes_Replicates_AndPredicts_OverSteamLinks()
    {
        var s = SetupThree();
        Assert.True(s.Host.Session!.IsHost);
        Assert.Equal([s.A.Player, s.B.Player], s.Host.Session.JoinedClients.OrderBy(p => p.RawValue));
        Assert.Equal([s.A.Player, s.B.Player], s.Host.ClientsJoined.OrderBy(p => p.RawValue));
        Assert.Equal(LinkType.Steam, s.A.Connection!.HostLink.Type);

        // A의 입력(+1)이 호스트에 적용되고, B는 A의 아바타를 스냅샷으로 봅니다.
        _world.Until(() => AvatarX(s.Host, s.AvatarA.Id) >= 100 && AvatarX(s.B, s.AvatarA.Id) >= 100, "A's input applied and replicated");
        Assert.True(AvatarX(s.Host, s.AvatarB.Id) <= -100);
        Assert.True(BallX(s.A, s.Ball.Id) > 0);

        // A는 자기 아바타를 예측합니다. 가짜 Steam은 지연이 없어 예측이 호스트와 맞습니다.
        Assert.True(s.A.Session!.Objects.TryGet(s.AvatarA.Id, out var mine) && mine.Predicted);
        Assert.True(AvatarX(s.A, s.AvatarA.Id) >= AvatarX(s.Host, s.AvatarA.Id));
        Assert.Equal(0, s.A.Session.Prediction.Snaps);
        Assert.True(s.A.Session.Stats.SnapshotsReceived > 5);
        Assert.True(s.Host.Session.Stats.InputsReceived > 5);

        // 호스트와 게임 데이터를 주고받은 멤버는 Steam 링크로 표시됩니다(호스트 승계 후보).
        _world.Until(() => s.B.Room.Members[s.A.Player].Link == LinkType.Steam, "A marked linked");
    }

    private void AssertMigratedToA(Scene s, int ballXBefore, LeaveReason reason)
    {
        var (a, b) = (s.A, s.B);
        _world.Until(() => a.MigrationsCompleted.Count == 1 && b.MigrationsCompleted.Count == 1, "migration completed on both");
        _world.Until(() => b.Session!.IsRunning && !b.Session.IsMigrating && b.Session.LatestSnapshotTick.IsValid, "B rejoined the new host");
        Assert.True(a.Session!.IsHost);
        Assert.Equal(2u, a.Room.Epoch);
        Assert.Equal([true], a.MigrationsCompleted);
        Assert.Equal([false], b.MigrationsCompleted);
        Assert.Equal([b.Player], a.ClientsRejoined); // 재접속으로 처리 (참가 처리를 다시 하지 않도록)
        Assert.Empty(a.ClientsJoined);
        Assert.Contains((s.Host.Player, reason), b.MembersLeft);

        // 이전 호스트의 아바타는 제거되고, 나머지 오브젝트는 그대로 이어집니다.
        _world.Until(() => !b.Session!.Objects.TryGet(s.HostAvatar.Id, out _), "host avatar despawned on B");
        Assert.False(a.Session.Objects.TryGet(s.HostAvatar.Id, out _));
        Assert.Equal(3, a.Session.Objects.Count);
        Assert.Equal(3, b.Session!.Objects.Count);

        // 공(호스트 권한)은 새 호스트가 이어서 시뮬레이션하고, B의 입력은 새 호스트에 적용됩니다.
        int avatarBBefore = AvatarX(a, s.AvatarB.Id);
        _world.Until(() => BallX(a, s.Ball.Id) > ballXBefore + 10 && BallX(b, s.Ball.Id) > ballXBefore + 10, "ball keeps moving under the new host");
        _world.Until(() => AvatarX(a, s.AvatarB.Id) < avatarBBefore - 50, "B's input applied by the new host");
        Assert.Empty(a.Stopped);
        Assert.Empty(b.Stopped);
        Assert.Empty(a.Closed);
        Assert.Empty(b.Closed);
    }

    [Fact]
    public void HostLeaves_GameContinuesOnNewHost()
    {
        var s = SetupThree();
        int ballX = BallX(s.A, s.Ball.Id);

        s.Host.Session!.Dispose();
        s.Host.Connection!.Leave();
        s.Host.Session = null;

        AssertMigratedToA(s, ballX, LeaveReason.Left);
    }

    [Fact]
    public void HostCrashes_GameContinuesOnNewHost()
    {
        var s = SetupThree();
        int ballX = BallX(s.A, s.Ball.Id);

        _world.Crash(s.Host);

        AssertMigratedToA(s, ballX, LeaveReason.Disconnected);
    }

    [Fact]
    public void Kick_StopsTheKickedSession_AndHostCleansUpItsObjects()
    {
        var s = SetupThree();

        s.Host.Connection!.Kick(s.A.Player);
        _world.Until(() => s.A.Stopped.Count == 1, "kicked session stopped");
        Assert.Equal([SessionStopReason.Disconnected], s.A.Stopped);
        Assert.Equal(DisconnectCode.Kicked, s.A.Connection!.LastDisconnectCode);

        _world.Until(() => !s.B.Session!.Objects.TryGet(s.AvatarA.Id, out _), "kicked player's avatar despawned");
        Assert.False(s.Host.Session!.Objects.TryGet(s.AvatarA.Id, out _));
        Assert.DoesNotContain(s.A.Player, s.Host.Session.JoinedClients);
        Assert.True(s.B.Session!.IsRunning);
    }

    [Fact]
    public void ClientLeaves_HostCleansUp_AndOthersKeepRunning()
    {
        var s = SetupThree();
        s.B.Session!.Dispose();
        s.B.Connection!.Leave();
        s.B.Session = null;

        _world.Until(() => !s.A.Session!.Objects.TryGet(s.AvatarB.Id, out _), "B's avatar despawned");
        Assert.DoesNotContain(s.B.Player, s.Host.Session!.JoinedClients);
        Assert.Equal(1u, s.A.Room.Epoch);
        Assert.True(s.A.Session!.IsRunning);
    }

    [Fact]
    public void LateJoiner_AfterMigration_JoinsTheNewHost()
    {
        var s = SetupThree();
        _world.Crash(s.Host);
        _world.Until(() => s.A.Session!.IsHost && s.B.Session!.IsRunning && !s.B.Session.IsMigrating, "migrated");

        var c = _world.Join("C", s.A);
        _world.StartSession(c);
        _world.Until(() => c.Session!.IsRunning && c.Session.Objects.Count == 3, "late joiner synced with the new host");
        Assert.Equal(new PlayerRef(4), c.Player);
        Assert.Equal([c.Player], s.A.ClientsJoined);
        Assert.Equal(2u, c.Room.Epoch);
    }

    [Fact]
    public void SimulatedLatencyAndLoss_ApplyToSteamLinks()
    {
        _world.Links = new LinkSettings { SimulatedLatencyMs = 30, SimulatedJitterMs = 10, SimulatedLossPercent = 10 };
        var host = _world.Host("Host");
        _world.StartSession(host);
        var a = _world.Join("A", host);
        _world.StartSession(a);
        _world.Until(() => a.Session!.IsRunning, "client running under simulated conditions");

        var avatar = host.Session!.Spawn(ToyGame.AvatarPrefab, new Avatar(), inputAuthority: a.Player);
        a.Game!.Script = _ => new MoveInput { Dx = 1 };
        _world.Until(() => AvatarX(host, avatar.Id) >= 300, "input applied despite loss", TimeSpan.FromSeconds(15));
        Assert.True(a.Connection!.SimulatedDrops + host.Connection!.SimulatedDrops > 0);
        // 지연이 있으므로 예측이 권위 상태보다 앞서 있습니다.
        Assert.True(AvatarX(a, avatar.Id) > AvatarX(host, avatar.Id));
    }
}
