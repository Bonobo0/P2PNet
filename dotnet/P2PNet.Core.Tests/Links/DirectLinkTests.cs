using System.Diagnostics;
using Microsoft.Extensions.DependencyInjection;
using P2PNet.Core.Tests.Infrastructure;
using P2PNet.Server.Rooms;
using P2PNet.Server.Udp;

namespace P2PNet.Core.Tests.Links;

/// <summary>NAT 홀펀칭(loopback)과 Direct 우선 연결, Relay 폴백.</summary>
public sealed class DirectLinkTests(InProcessServer server) : IClassFixture<InProcessServer>, IDisposable
{
    private readonly RoomFixture _room = new(server);

    public void Dispose() => _room.Dispose();

    private UdpServerStats Stats => server.Services.GetRequiredService<UdpServer>().Stats;

    [Fact]
    public async Task Loopback_PunchesDirectLink_AndDataBypassesRelay()
    {
        var (host, code) = await _room.HostRoom("direct-host-0000000001");
        var client = await _room.JoinAs("direct-client-000000001", code);
        var watch = Stopwatch.StartNew();
        _room.WaitLinked(host, client);
        watch.Stop();

        var clientLink = client.Links.HostLink!;
        Assert.True(host.Links.TryGetLink(client.LocalPlayer, out var hostLink));
        Assert.IsType<DirectLink>(clientLink);
        Assert.IsType<DirectLink>(hostLink);
        Assert.Contains(clientLink.Type, new[] { LinkType.DirectInternal, LinkType.DirectExternal });
        Assert.True(watch.ElapsedMilliseconds < 3000, $"direct link took {watch.ElapsedMilliseconds}ms");
        Assert.True(Interlocked.Read(ref Stats.PunchIntroductions) > 0);

        // 서버가 LinkReport를 받아 다른 멤버에게 알립니다.
        TestLoop.Until(() => host.Room.TryGetMember(client.LocalPlayer, out var m) && m.Link == clientLink.Type, "link state broadcast", _room.All);
        var rooms = server.Services.GetRequiredService<RoomManager>();
        var serverRoom = rooms.FindByCode(code)!;
        lock (serverRoom.Sync) Assert.Equal(clientLink.Type, serverRoom.FindMember(client.LocalPlayer)!.Link);

        long relayedBefore = Interlocked.Read(ref Stats.RelayedPackets);
        var got = new List<string>();
        host.Links.Received += (_, data, _) => got.Add(System.Text.Encoding.UTF8.GetString(data.Span));
        client.Links.Received += (_, data, _) => got.Add(System.Text.Encoding.UTF8.GetString(data.Span));
        client.Links.Send(host.LocalPlayer, "c2h"u8, Delivery.ReliableOrdered);
        client.Links.Send(host.LocalPlayer, "c2h-u"u8, Delivery.Unreliable);
        host.Links.Send(client.LocalPlayer, "h2c"u8, Delivery.ReliableOrdered);
        TestLoop.Until(() => got.Count == 3, "direct messages", _room.All);
        Assert.Equal(["c2h", "c2h-u", "h2c"], got.Order());
        Assert.Equal(relayedBefore, Interlocked.Read(ref Stats.RelayedPackets));
    }

    [Fact]
    public async Task PunchBlocked_FallsBackToRelay_WithinTimeout()
    {
        var blocked = new LinkSettings { SuppressPunchForTesting = true, PunchTimeoutMs = 800 };
        var (host, code) = await _room.HostRoom("fallback-host-00000001");
        var client = await _room.JoinAs("fallback-client-000001", code, blocked);
        var watch = Stopwatch.StartNew();
        _room.WaitLinked(host, client, LinkType.Relay);
        watch.Stop();

        Assert.IsType<RelayLink>(client.Links.HostLink);
        Assert.InRange(watch.ElapsedMilliseconds, 500, 2500);

        int got = 0;
        host.Links.Received += (_, _, _) => got++;
        client.Links.Send(host.LocalPlayer, "via relay"u8, Delivery.ReliableOrdered);
        TestLoop.Until(() => got == 1, "relay fallback delivers", _room.All);
    }

    [Fact]
    public async Task ForceDirect_WithBlockedPunch_ReportsLinkFailure()
    {
        var settings = new LinkSettings { SuppressPunchForTesting = true, ForceDirect = true, PunchTimeoutMs = 500 };
        var (_, code) = await _room.HostRoom("forcedirect-host-00001");
        var lobby = await server.LoginAsync("forcedirect-cli-000001", "client");
        var ticket = await lobby.JoinByCodeAsync(code);
        var client = _room.NewConnection(settings);
        string? reason = null;
        client.Links.LinkFailed += (_, r) => reason = r;
        client.Join(ticket);
        TestLoop.Until(() => reason != null, "link failure", _room.All);
        Assert.Null(client.Links.HostLink);
        Assert.Contains("timeout", reason);
    }

    [Fact]
    public async Task ForceRelay_SkipsPunching()
    {
        var (host, code) = await _room.HostRoom("forcerelay-host-000001");
        var client = await _room.JoinAs("forcerelay-client-0001", code, new LinkSettings { ForceRelay = true });
        _room.WaitLinked(host, client, LinkType.Relay);
        TestLoop.For(TimeSpan.FromMilliseconds(300), _room.All);
        Assert.IsType<RelayLink>(client.Links.HostLink);
    }

    [Fact]
    public async Task HostRejects_DirectConnection_WithUnknownToken()
    {
        var (host, _) = await _room.HostRoom("badtoken-host-00000001");
        var intruder = _room.NewConnection();
        intruder.Transport.Start();
        bool rejected = false;
        DisconnectCode code = DisconnectCode.None;
        intruder.Transport.PeerDisconnected += (_, info) =>
        {
            rejected = true;
            code = DisconnectData.Parse(info.AdditionalData.RawData, info.AdditionalData.Position, info.AdditionalData.AvailableBytes);
        };
        var hostEndPoint = P2PTransport.ResolveEndPoint("127.0.0.1", host.Transport.LocalPort);
        intruder.Transport.Connect(hostEndPoint, ConnectData.Peer("guessed-token", host.Room.Epoch, new PlayerRef(2)).ToArray());
        TestLoop.Until(() => rejected, "intruder rejected", _room.All);
        Assert.Equal(DisconnectCode.InvalidToken, code);
        Assert.Empty(host.Links.Links);
    }

    [Fact]
    public async Task EightPlayers_AllGetDirectLinks()
    {
        var (host, code) = await _room.HostRoom("eight-host-00000000001");
        var clients = new List<RoomConnection>();
        for (int i = 0; i < 7; i++) clients.Add(await _room.JoinAs($"eight-client-{i:D10}", code));
        foreach (var c in clients) _room.WaitLinked(host, c);
        Assert.All(clients, c => Assert.IsType<DirectLink>(c.Links.HostLink));
        Assert.Equal(7, host.Links.Links.Count);
        Assert.All(host.Links.Links.Values, l => Assert.IsType<DirectLink>(l));
    }
}
