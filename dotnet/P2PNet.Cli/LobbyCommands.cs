namespace P2PNet.Cli;

/// <summary>로비 명령: login, create, list, join, quick.</summary>
public static class LobbyCommands
{
    public static async Task<int> LoginAsync(CliContext ctx)
    {
        await ctx.LoginAsync();
        return 0;
    }

    public static async Task<JoinTicketInfo> CreateAsync(CliContext ctx, LobbyClient lobby)
    {
        var args = ctx.Args;
        var ticket = await lobby.CreateRoomAsync(new CreateRoomOptions
        {
            Name = args.Get("room-name"),
            MaxPlayers = args.GetInt("max"),
            IsVisible = args.Flag("private") ? false : null,
            IsOpen = args.Flag("closed") ? false : null,
            Password = args.Get("password"),
            Metadata = args.GetMap("meta"),
        });
        PrintTicket("created", ticket);
        return ticket;
    }

    public static async Task<int> ListAsync(CliContext ctx)
    {
        var lobby = await ctx.LoginAsync();
        var page = await lobby.ListRoomsAsync(new RoomListQuery
        {
            Limit = ctx.Args.GetInt("limit") ?? 20,
            Offset = ctx.Args.GetInt("offset") ?? 0,
            Filter = ctx.Args.GetMap("meta"),
        });
        Console.WriteLine($"{page.Total} public room(s)");
        foreach (var room in page.Rooms)
        {
            string meta = room.Metadata.Count == 0 ? "" : "  " + string.Join(", ", room.Metadata.Select(p => $"{p.Key}={p.Value}"));
            Console.WriteLine($"  {room}{meta}");
        }
        return 0;
    }

    public static async Task<JoinTicketInfo> JoinAsync(CliContext ctx, LobbyClient lobby)
    {
        string code = ctx.Args.Positionals.Count > 1 ? ctx.Args.Positionals[1] : throw new CliUsageException("usage: join <CODE> [--password P]");
        var ticket = await lobby.JoinByCodeAsync(code, ctx.Args.Get("password"));
        PrintTicket("joined", ticket);
        return ticket;
    }

    public static async Task<JoinTicketInfo> QuickAsync(CliContext ctx, LobbyClient lobby)
    {
        var ticket = await lobby.QuickJoinAsync(new QuickJoinOptions
        {
            Filter = ctx.Args.GetMap("meta"),
            CreateIfNone = ctx.Args.Flag("create") ? new CreateRoomOptions { MaxPlayers = ctx.Args.GetInt("max") } : null,
        });
        PrintTicket("quick-joined", ticket);
        return ticket;
    }

    private static void PrintTicket(string verb, JoinTicketInfo ticket)
    {
        Console.WriteLine($"{verb} room {ticket.Room}  id={ticket.Room.RoomId}");
        Console.WriteLine($"  share code: {ticket.Room.Code}");
        Console.WriteLine($"  udp: {ticket.UdpHost}:{ticket.UdpPort}  ticket expires in {ticket.ExpiresInSeconds}s");
    }
}
