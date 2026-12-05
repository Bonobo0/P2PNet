using P2PNet.Core.Tests.Infrastructure;
using P2PNet.Core.Tests.Replication;

namespace P2PNet.Core.Tests.Session;

/// <summary>RPC 라우팅(호스트 경유, 권한, 대상, 스폰 전 보관)을 실제 소켓으로 검증합니다.</summary>
public sealed class RpcTests(InProcessServer server) : IClassFixture<InProcessServer>, IDisposable
{
    private const uint ToAll = 0x1001;
    private const uint InputOnly = 0x1002;
    private const uint ToInputAuthority = 0x1003;
    private const uint UnreliableToAll = 0x1004;
    private const uint NoLocal = 0x1005;

    private readonly RoomFixture _room = new(server);
    private readonly List<NetworkSession> _sessions = [];

    /// <summary>생성된 코드 역할: RPC 선언을 알려주고, 받은 RPC(인자 int 하나)를 기록합니다.</summary>
    private sealed class RecordingHandler : IRpcHandler
    {
        public readonly Dictionary<uint, RpcMeta> Metas = new()
        {
            [ToAll] = new RpcMeta(RpcSources.All, RpcTargets.All),
            [InputOnly] = new RpcMeta(RpcSources.InputAuthority, RpcTargets.All),
            [ToInputAuthority] = new RpcMeta(RpcSources.StateAuthority, RpcTargets.InputAuthority),
            [UnreliableToAll] = new RpcMeta(RpcSources.All, RpcTargets.All, RpcChannel.Unreliable),
            [NoLocal] = new RpcMeta(RpcSources.All, RpcTargets.All, invokeLocal: false),
        };

        public readonly List<(uint RpcId, int Value, RpcInfo Info, NetworkId Object, int Behaviour)> Calls = [];

        public bool TryGetRpcMeta(NetworkObjectEntry entry, int behaviour, uint rpcId, out RpcMeta meta) => Metas.TryGetValue(rpcId, out meta);

        public void InvokeRpc(NetworkObjectEntry entry, int behaviour, uint rpcId, BitReader args, RpcInfo info) =>
            Calls.Add((rpcId, (int)args.ReadVarInt(), info, entry.Id, behaviour));

        public int Count(uint rpcId) => Calls.Count(c => c.RpcId == rpcId);
    }

    private sealed class Peer
    {
        public required NetworkSession Session;
        public required RecordingHandler Handler;
        public ToySpawner Spawner = new();
    }

    public void Dispose()
    {
        foreach (var s in _sessions) s.Dispose();
        _room.Dispose();
    }

    private Peer NewPeer(RoomConnection connection)
    {
        var peer = new Peer { Session = new NetworkSession(connection), Handler = new RecordingHandler() };
        peer.Session.RpcHandler = peer.Handler;
        peer.Session.Objects.Spawner = peer.Spawner;
        _sessions.Add(peer.Session);
        return peer;
    }

    private IEnumerable<Action> Pollers => _sessions.Select(s => (Action)s.Update);

    private void Wait(Func<bool> condition, string what) => TestLoop.Until(condition, what, Pollers);

    /// <summary>잠시 폴링만 합니다(더 오는 메시지가 없는지 확인할 때).</summary>
    private void Settle(int milliseconds = 200)
    {
        var watch = System.Diagnostics.Stopwatch.StartNew();
        while (watch.ElapsedMilliseconds < milliseconds)
        {
            foreach (var session in _sessions) session.Update();
            Thread.Sleep(2);
        }
    }

    private static byte[] Arg(int value)
    {
        var writer = new BitWriter();
        writer.WriteVarInt(value);
        return writer.ToArray();
    }

    /// <summary>호스트 + 클라이언트 A(아바타의 Input Authority) + 클라이언트 B(프록시)와 A의 아바타.</summary>
    private async Task<(Peer Host, Peer A, Peer B, NetworkObjectEntry Avatar)> SetUp(string prefix, LinkSettings? bLinks = null)
    {
        var (hostConn, code) = await _room.HostRoom($"{prefix}-host-0000000001");
        var host = NewPeer(hostConn);
        var a = NewPeer(await _room.JoinAs($"{prefix}-a-000000000001", code));
        var b = NewPeer(await _room.JoinAs($"{prefix}-b-000000000001", code, bLinks));
        Wait(() => host.Session.IsRunning && a.Session.IsRunning && b.Session.IsRunning && host.Session.JoinedClients.Count() == 2, "3 peers running");
        var avatar = host.Session.Spawn(prefabId: 1, new ToyObject(), inputAuthority: a.Session.LocalPlayer);
        Wait(() => a.Session.Objects.TryGet(avatar.Id, out _) && b.Session.Objects.TryGet(avatar.Id, out _), "avatar replicated");
        return (host, a, b, avatar);
    }

    private static NetworkObjectEntry EntryOf(Peer peer, NetworkId id)
    {
        Assert.True(peer.Session.Objects.TryGet(id, out var entry));
        return entry;
    }

    [Fact]
    public async Task ClientRpcToAll_RunsLocally_OnHost_AndOnOtherClient_WithHostStampedSource()
    {
        var (host, a, b, avatar) = await SetUp("rpc-all");
        var aEntry = EntryOf(a, avatar.Id);

        bool local = a.Session.SendRpc(aEntry, behaviour: 2, ToAll, a.Handler.Metas[ToAll], Arg(42), out var localInfo);
        Assert.True(local); // 호출자도 대상(All)이므로 로컬 실행
        Assert.True(localInfo.IsInvokeLocal);
        Assert.Equal(a.Session.LocalPlayer, localInfo.Source);

        Wait(() => host.Handler.Count(ToAll) == 1 && b.Handler.Count(ToAll) == 1, "rpc on host and B");
        Settle();

        Assert.Equal(0, a.Handler.Count(ToAll)); // 호스트는 발신자에게 되돌려 보내지 않음
        foreach (var call in new[] { host.Handler.Calls.Single(), b.Handler.Calls.Single() })
        {
            Assert.Equal(42, call.Value);
            Assert.Equal(a.Session.LocalPlayer, call.Info.Source);
            Assert.False(call.Info.IsInvokeLocal);
            Assert.Equal(avatar.Id, call.Object);
            Assert.Equal(2, call.Behaviour);
        }
        Assert.Equal(1, host.Session.Rpcs.Forwarded);
    }

    [Fact]
    public async Task RpcFromWrongRole_IsDeniedLocally_AndByHostEvenIfClientLies()
    {
        var (host, a, b, avatar) = await SetUp("rpc-deny");
        var bEntry = EntryOf(b, avatar.Id);

        // B는 Input Authority가 아니므로 로컬에서 거부됩니다.
        Assert.False(b.Session.SendRpc(bEntry, 0, InputOnly, b.Handler.Metas[InputOnly], Arg(1), out _));
        Assert.Equal(1, b.Session.Rpcs.Denied);

        // 조작된 클라이언트: 선언을 All로 속여서 보내도 호스트는 자기 선언(InputAuthority)으로 거부합니다.
        Assert.True(b.Session.SendRpc(bEntry, 0, InputOnly, new RpcMeta(RpcSources.All, RpcTargets.All), Arg(2), out _));
        Wait(() => host.Session.Rpcs.Denied == 1, "host denies forged rpc");
        Settle();
        Assert.Equal(0, host.Handler.Count(InputOnly));
        Assert.Equal(0, a.Handler.Count(InputOnly));

        // 진짜 Input Authority(A)는 호출할 수 있습니다.
        Assert.True(a.Session.SendRpc(EntryOf(a, avatar.Id), 0, InputOnly, a.Handler.Metas[InputOnly], Arg(3), out _));
        Wait(() => host.Handler.Count(InputOnly) == 1 && b.Handler.Count(InputOnly) == 1, "input authority rpc delivered");
        Assert.Equal(3, b.Handler.Calls.Single().Value);
    }

    [Fact]
    public async Task HostRpcToInputAuthority_ReachesOnlyThatClient_AndNotHostItself()
    {
        var (host, a, b, avatar) = await SetUp("rpc-ia");

        bool local = host.Session.SendRpc(avatar, 1, ToInputAuthority, host.Handler.Metas[ToInputAuthority], Arg(7), out _);
        Assert.False(local); // 호스트는 State Authority지만 Input Authority가 아니므로 대상이 아님

        Wait(() => a.Handler.Count(ToInputAuthority) == 1, "rpc on input authority");
        Settle();
        Assert.Equal(0, b.Handler.Count(ToInputAuthority));
        Assert.Equal(host.Session.LocalPlayer, a.Handler.Calls.Single().Info.Source);

        // 클라이언트 A는 State Authority가 아니므로 이 RPC를 호출할 수 없습니다.
        Assert.False(a.Session.SendRpc(EntryOf(a, avatar.Id), 1, ToInputAuthority, a.Handler.Metas[ToInputAuthority], Arg(8), out _));
    }

    [Fact]
    public async Task UnreliableAndNoLocalRpcs_AreDelivered_AndNoLocalSkipsCaller()
    {
        var (host, a, b, avatar) = await SetUp("rpc-unrel");

        Assert.True(host.Session.SendRpc(avatar, 0, UnreliableToAll, host.Handler.Metas[UnreliableToAll], Arg(5), out _));
        Wait(() => a.Handler.Count(UnreliableToAll) == 1 && b.Handler.Count(UnreliableToAll) == 1, "unreliable rpc delivered");

        Assert.False(a.Session.SendRpc(EntryOf(a, avatar.Id), 0, NoLocal, a.Handler.Metas[NoLocal], Arg(6), out _));
        Wait(() => host.Handler.Count(NoLocal) == 1 && b.Handler.Count(NoLocal) == 1, "no-local rpc delivered to others");
        Settle();
        Assert.Equal(0, a.Handler.Count(NoLocal));
    }

    [Fact]
    public async Task RpcSentRightAfterSpawn_IsBufferedUntilTheSnapshotCreatesTheObject()
    {
        // B의 스냅샷(unreliable)만 지터로 늦춰서, 같은 순간에 보낸 reliable RPC가 먼저 도착하게 합니다.
        var (host, a, b, _) = await SetUp("rpc-buffer", new LinkSettings { SimulatedJitterMs = 80 });

        var fresh = host.Session.Spawn(prefabId: 1, new ToyObject());
        Assert.True(host.Session.SendRpc(fresh, 0, ToAll, host.Handler.Metas[ToAll], Arg(99), out _));

        Wait(() => b.Handler.Count(ToAll) == 1 && a.Handler.Count(ToAll) == 1, "rpc delivered after spawn");
        var call = b.Handler.Calls.Single();
        Assert.Equal(fresh.Id, call.Object);
        Assert.Equal(99, call.Value);
        Assert.True(b.Session.Rpcs.Buffered >= 1, $"expected the rpc to wait for the snapshot (buffered {b.Session.Rpcs.Buffered})");

        // 존재하지 않는 오브젝트 대상 RPC는 보관했다가 만료됩니다.
        Assert.Equal(0, b.Session.Rpcs.Dropped);
    }

    [Fact]
    public void RpcIds_AreStableFnv1a()
    {
        // 생성기(P2PNet.SourceGen)와 같은 규칙: FNV-1a 32("Type.Method")
        uint expected = 2166136261;
        foreach (char c in "Game.Player.Jump")
        {
            expected ^= c;
            expected *= 16777619;
        }
        Assert.Equal(expected, RpcIds.Compute("Game.Player", "Jump"));
        Assert.NotEqual(RpcIds.Compute("Game.Player", "Jump"), RpcIds.Compute("Game.Player", "Land"));
    }

    [Fact]
    public void RpcHeader_RoundTrips_AndRejectsNoneObject()
    {
        var writer = new BitWriter();
        new RpcHeader { Object = new NetworkId(9), Behaviour = 3, RpcId = 0xDEADBEEF, Source = new PlayerRef(4), Tick = new Tick(1234) }.Write(writer);
        var header = RpcHeader.Read(new BitReader(writer.ToArray()));
        Assert.Equal(new NetworkId(9), header.Object);
        Assert.Equal(3, header.Behaviour);
        Assert.Equal(0xDEADBEEFu, header.RpcId);
        Assert.Equal(new PlayerRef(4), header.Source);
        Assert.Equal(new Tick(1234), header.Tick);

        var bad = new BitWriter();
        new RpcHeader { Object = NetworkId.None }.Write(bad);
        Assert.Throws<ProtocolException>(() => RpcHeader.Read(new BitReader(bad.ToArray())));
    }
}
