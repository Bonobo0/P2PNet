using Microsoft.Extensions.DependencyInjection;
using P2PNet.Core.Tests.Infrastructure;
using P2PNet.Server.Udp;

namespace P2PNet.Core.Tests.Links;

/// <summary>서버 Relay 경로: 양방향 전달, 방향/룸 격리, 대역폭 제한.</summary>
public sealed class RelayTests(InProcessServer server) : IClassFixture<InProcessServer>, IDisposable
{
    private static readonly LinkSettings Relay = new() { ForceRelay = true };
    private readonly RoomFixture _room = new(server) { Links = Relay };

    public void Dispose() => _room.Dispose();

    private UdpServerStats Stats => server.Services.GetRequiredService<UdpServer>().Stats;

    private static byte[] Payload(string text) => System.Text.Encoding.UTF8.GetBytes(text);

    [Fact]
    public async Task HostAndClient_ExchangeReliableAndUnreliable_ThroughRelay()
    {
        var (host, code) = await _room.HostRoom("relay-host-00000000001");
        var client = await _room.JoinAs("relay-client-000000001", code);
        _room.WaitLinked(host, client, LinkType.Relay);

        var hostGot = new List<(PlayerRef From, string Text, Delivery Delivery)>();
        var clientGot = new List<(PlayerRef From, string Text, Delivery Delivery)>();
        host.Links.Received += (from, data, d) => hostGot.Add((from, System.Text.Encoding.UTF8.GetString(data.Span), d));
        client.Links.Received += (from, data, d) => clientGot.Add((from, System.Text.Encoding.UTF8.GetString(data.Span), d));

        Assert.True(client.Links.Send(host.LocalPlayer, Payload("c2h-reliable"), Delivery.ReliableOrdered));
        Assert.True(client.Links.Send(host.LocalPlayer, Payload("c2h-unreliable"), Delivery.Unreliable));
        Assert.True(host.Links.Send(client.LocalPlayer, Payload("h2c-reliable"), Delivery.ReliableOrdered));
        host.Links.Broadcast(Payload("h2c-broadcast"), Delivery.ReliableUnordered);

        TestLoop.Until(() => hostGot.Count == 2 && clientGot.Count == 2, "relayed messages", _room.All);
        Assert.All(hostGot, m => Assert.Equal(client.LocalPlayer, m.From));
        Assert.All(clientGot, m => Assert.Equal(host.LocalPlayer, m.From));
        Assert.Contains(hostGot, m => m is { Text: "c2h-reliable", Delivery: Delivery.ReliableOrdered });
        Assert.Contains(hostGot, m => m is { Text: "c2h-unreliable", Delivery: Delivery.Unreliable });
        Assert.Contains(clientGot, m => m.Text == "h2c-reliable");
        Assert.Contains(clientGot, m => m is { Text: "h2c-broadcast", Delivery: Delivery.ReliableUnordered });
    }

    [Fact]
    public async Task ReliableOrdered_PreservesOrder_ForManyMessages()
    {
        var (host, code) = await _room.HostRoom("relay-order-host-00001");
        var client = await _room.JoinAs("relay-order-client-001", code);
        _room.WaitLinked(host, client);

        var received = new List<int>();
        host.Links.Received += (_, data, _) => received.Add(BitConverter.ToInt32(data.Span));
        for (int i = 0; i < 200; i++) client.Links.Send(host.LocalPlayer, BitConverter.GetBytes(i), Delivery.ReliableOrdered);
        TestLoop.Until(() => received.Count == 200, "200 ordered messages", _room.All);
        Assert.Equal(Enumerable.Range(0, 200), received);
    }

    [Fact]
    public async Task ClientToClient_AndUnknownTargets_AreDropped()
    {
        var (host, code) = await _room.HostRoom("relay-iso-host-000001");
        var a = await _room.JoinAs("relay-iso-a-0000000001", code);
        var b = await _room.JoinAs("relay-iso-b-0000000001", code);
        var (otherHost, otherCode) = await _room.HostRoom("relay-iso-other-host01");
        var otherClient = await _room.JoinAs("relay-iso-other-cli001", otherCode);

        int bGot = 0, otherGot = 0, hostGot = 0;
        b.Links.Received += (_, _, _) => bGot++;
        otherHost.Links.Received += (_, _, _) => otherGot++;
        otherClient.Links.Received += (_, _, _) => otherGot++;
        host.Links.Received += (_, _, _) => hostGot++;

        long invalidBefore = Interlocked.Read(ref Stats.RelayDroppedInvalid);
        a.Control.SendRelay(b.LocalPlayer, Payload("client to client"), Delivery.ReliableOrdered);  // 클라이언트끼리 금지
        a.Control.SendRelay(new PlayerRef(999), Payload("nobody"), Delivery.ReliableOrdered);       // 룸에 없는 플레이어
        a.Control.SendRelay(a.LocalPlayer, Payload("self"), Delivery.ReliableOrdered);              // 자기 자신
        a.Control.SendRelay(host.LocalPlayer, Payload("valid"), Delivery.ReliableOrdered);          // 비교용 정상 패킷

        TestLoop.Until(() => hostGot == 1, "valid packet reaches host", _room.All);
        TestLoop.For(TimeSpan.FromMilliseconds(200), _room.All);
        Assert.Equal(0, bGot);
        Assert.Equal(0, otherGot);
        Assert.True(Interlocked.Read(ref Stats.RelayDroppedInvalid) - invalidBefore >= 3);
    }

    [Fact]
    public async Task Relay_FollowsNewHost_AfterMigration()
    {
        var (host, code) = await _room.HostRoom("relay-mig-host-000001");
        var a = await _room.JoinAs("relay-mig-a-0000000001", code);
        var b = await _room.JoinAs("relay-mig-b-0000000001", code);
        _room.WaitLinked(host, a);
        _room.WaitLinked(host, b);

        host.Leave();
        TestLoop.Until(() => a.IsHost && b.Room.Host == a.LocalPlayer, "a promoted", _room.All);
        _room.WaitLinked(a, b, LinkType.Relay);

        var got = new List<PlayerRef>();
        a.Links.Received += (from, _, _) => got.Add(from);
        Assert.True(b.Links.Send(a.LocalPlayer, Payload("to new host"), Delivery.ReliableOrdered));
        TestLoop.Until(() => got.Count == 1, "new host receives", _room.All);
        Assert.Equal(b.LocalPlayer, got[0]);
    }
}

/// <summary>대역폭 제한은 낮은 한도로 띄운 별도 서버에서 검증합니다.</summary>
public sealed class RelayRateLimitTests : IDisposable
{
    private readonly InProcessServer _server = new(new Dictionary<string, string>
    {
        ["Udp:RelayPacketsPerSecondPerPeer"] = "50",
        ["Udp:RelayBytesPerSecondPerPeer"] = "0",
        ["Udp:RelayBytesPerSecondPerRoom"] = "0",
    });

    public void Dispose() => _server.Dispose();

    [Fact]
    public async Task Burst_OverPacketLimit_IsDropped()
    {
        using var room = new RoomFixture(_server) { Links = new LinkSettings { ForceRelay = true } };
        var (host, code) = await room.HostRoom("relay-rate-host-000001");
        var client = await room.JoinAs("relay-rate-client-00001", code);
        room.WaitLinked(host, client);

        int received = 0;
        host.Links.Received += (_, _, _) => received++;
        for (int i = 0; i < 200; i++) client.Links.Send(host.LocalPlayer, new byte[100], Delivery.Unreliable);
        TestLoop.For(TimeSpan.FromMilliseconds(500), room.All);

        var stats = _server.Services.GetRequiredService<UdpServer>().Stats;
        Assert.InRange(received, 40, 90); // 버스트 50 + 0.5초 동안 약 25 보충
        Assert.True(Interlocked.Read(ref stats.RelayDroppedRateLimited) >= 100);
    }
}
