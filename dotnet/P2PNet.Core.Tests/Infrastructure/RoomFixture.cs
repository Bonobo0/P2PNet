namespace P2PNet.Core.Tests.Infrastructure;

/// <summary>테스트 하나에서 쓰는 RoomConnection 묶음. 룸 생성/참가 도우미를 제공하고 끝나면 정리합니다.</summary>
public sealed class RoomFixture(InProcessServer server) : IDisposable
{
    private readonly List<RoomConnection> _connections = [];

    public InProcessServer Server => server;
    public RoomConnection[] All => _connections.ToArray();

    public TransportSettings? Transport { get; set; }
    public LinkSettings? Links { get; set; }

    public RoomConnection NewConnection(LinkSettings? links = null)
    {
        var c = new RoomConnection(Transport, links ?? Links);
        _connections.Add(c);
        return c;
    }

    public async Task<(RoomConnection Host, string Code)> HostRoom(string device, CreateRoomOptions? options = null, LinkSettings? links = null)
    {
        var lobby = await server.LoginAsync(device, device);
        var ticket = await lobby.CreateRoomAsync(options ?? new CreateRoomOptions());
        var host = NewConnection(links);
        host.Join(ticket);
        TestLoop.Until(() => host.Control.State == ControlState.Connected, $"{device} hosting", All);
        return (host, ticket.Room.Code);
    }

    public async Task<RoomConnection> JoinAs(string device, string code, LinkSettings? links = null)
    {
        var lobby = await server.LoginAsync(device, device);
        var ticket = await lobby.JoinByCodeAsync(code);
        var conn = NewConnection(links);
        conn.Join(ticket);
        TestLoop.Until(() => conn.Control.State == ControlState.Connected, $"{device} joined", All);
        return conn;
    }

    /// <summary>클라이언트가 호스트 링크를 갖고, 호스트도 그 클라이언트 링크를 가질 때까지 기다립니다.</summary>
    public void WaitLinked(RoomConnection host, RoomConnection client, LinkType? expected = null)
    {
        TestLoop.Until(() =>
                client.Links.HostLink != null &&
                host.Links.TryGetLink(client.LocalPlayer, out var back) &&
                (expected == null || (client.Links.HostLink.Type == expected && back.Type == expected)),
            $"link {client.LocalPlayer} <-> host ({expected?.ToString() ?? "any"})", All);
    }

    public void Dispose()
    {
        foreach (var c in _connections) c.Dispose();
    }
}
