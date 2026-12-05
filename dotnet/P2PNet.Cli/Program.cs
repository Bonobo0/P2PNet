namespace P2PNet.Cli;

public static class Program
{
    private const string Usage = """
        p2pnet-cli [options] <command> [args]

        Commands:
          login                               게스트 로그인 후 계정 정보 출력
          list   [--meta k=v]... [--limit N]  공개 룸 목록
          create [--room-name N] [--max N] [--private] [--closed] [--password P] [--meta k=v]...
          join   <CODE> [--password P]
          quick  [--meta k=v]... [--create] [--max N]

        Options:
          --server URL     서버 REST 주소 (기본 http://localhost:8080, env P2PNET_SERVER)
          --app-key KEY    App Key (기본 dev-app-key, env P2PNET_APP_KEY)
          --profile NAME   로컬 신원 프로필. 프로필마다 다른 게스트 계정 (기본 default)
          --name NAME      표시 이름 (기본 프로필 이름)
          --no-stay        create/join/quick 후 룸에 머물지 않고 티켓만 출력
          --force-relay    홀펀칭 없이 서버 Relay만 사용
          --force-direct   Relay로 폴백하지 않음 (펀칭 실패 시 링크 실패)
          --latency MS     게임 데이터 수신 지연 시뮬레이션 (양쪽에 주면 RTT ≈ 2배)
          --jitter MS      추가 지터 (Unreliable만)
          --loss PCT       손실률 (Unreliable만)
          --tick-rate HZ   호스트 Tick rate (기본 30)
          --show-sync      1초마다 Tick 동기화 상태 출력
          --bot            아바타를 자동 입력으로 움직임 (1초마다 방향 전환)
          --verbose        Core 디버그 로그 출력

        룸 안에서: 그냥 입력하면 채팅, /sync /objects /spawn N /despawn /move -1|0|1 /members /links /open on|off /visible on|off /meta k=v /kick <id> /leave /crash
        """;

    public static async Task<int> Main(string[] argv)
    {
        CliArgs args;
        try
        {
            args = CliArgs.Parse(argv);
        }
        catch (CliUsageException ex)
        {
            Console.Error.WriteLine(ex.Message);
            return 2;
        }

        if (args.Flag("help") || args.Positionals.Count == 0)
        {
            Console.WriteLine($"p2pnet-cli (protocol v{ProtocolInfo.Version})");
            Console.WriteLine(Usage);
            return args.Positionals.Count == 0 && !args.Flag("help") ? 2 : 0;
        }

        var ctx = CliContext.From(args);
        try
        {
            switch (args.Positionals[0].ToLowerInvariant())
            {
                case "login":
                    return await LobbyCommands.LoginAsync(ctx);
                case "list":
                    return await LobbyCommands.ListAsync(ctx);
                case "create":
                    return EnterRoom(ctx, await LobbyCommands.CreateAsync(ctx, await ctx.LoginAsync()));
                case "join":
                    return EnterRoom(ctx, await LobbyCommands.JoinAsync(ctx, await ctx.LoginAsync()));
                case "quick":
                    return EnterRoom(ctx, await LobbyCommands.QuickAsync(ctx, await ctx.LoginAsync()));
                default:
                    Console.Error.WriteLine($"unknown command '{args.Positionals[0]}'");
                    Console.Error.WriteLine(Usage);
                    return 2;
            }
        }
        catch (CliUsageException ex)
        {
            Console.Error.WriteLine(ex.Message);
            return 2;
        }
        catch (LobbyException ex)
        {
            Console.Error.WriteLine($"error: {ex.ErrorCode} ({ex.StatusCode}): {ex.Message}");
            return 1;
        }
    }

    /// <summary>티켓으로 UDP 제어 연결을 맺고 대화형 룸 셸에 들어갑니다. --no-stay면 티켓만 출력하고 끝냅니다.</summary>
    private static int EnterRoom(CliContext ctx, JoinTicketInfo ticket)
    {
        if (ctx.Args.Flag("no-stay")) return 0;
        if (ctx.Args.Flag("verbose"))
        {
            P2PLog.MinLevel = P2PLogLevel.Debug;
            P2PLog.Sink = (level, message) => Console.WriteLine($"[{level}] {message}");
        }
        var links = new LinkSettings
        {
            ForceRelay = ctx.Args.Flag("force-relay"),
            ForceDirect = ctx.Args.Flag("force-direct"),
            SimulatedLatencyMs = ctx.Args.GetInt("latency") ?? 0,
            SimulatedJitterMs = ctx.Args.GetInt("jitter") ?? 0,
            SimulatedLossPercent = ctx.Args.GetInt("loss") ?? 0,
        };
        var connection = new RoomConnection(links: links);
        var session = new NetworkSession(connection, new SessionSettings { TickRate = ctx.Args.GetInt("tick-rate") ?? 30 });
        var chat = new ChatRelay(connection);
        var sync = new SyncMonitor(session, ctx.Args.Flag("show-sync"));
        var world = new ToyWorld(session, bot: ctx.Args.Flag("bot"));
        connection.Join(ticket);
        Console.WriteLine("connecting... (type to chat, /help for commands, Ctrl+C to leave)");
        var shell = new RoomShell(connection)
        {
            Poll = session.Update,
            OnTick = sync.Tick,
            ExtraCommand = line =>
            {
                if (line == "/sync")
                {
                    sync.Print();
                    return true;
                }
                if (line == "/objects")
                {
                    world.Print();
                    return true;
                }
                if (line.StartsWith("/spawn", StringComparison.Ordinal))
                {
                    world.SpawnMovers(int.TryParse(line[6..].Trim(), out int n) ? n : 1);
                    return true;
                }
                if (line == "/despawn")
                {
                    world.DespawnMovers();
                    return true;
                }
                if (line.StartsWith("/move", StringComparison.Ordinal))
                {
                    world.SetDirection(sbyte.TryParse(line[5..].Trim(), out sbyte dx) ? Math.Clamp(dx, (sbyte)-1, (sbyte)1) : (sbyte)0);
                    return true;
                }
                if (line.StartsWith('/')) return false;
                chat.Say(line);
                return true;
            },
        };
        return shell.Run();
    }
}
