using System.Globalization;

namespace P2PNet.LoadTest;

/// <summary>Command line options. "--key value", "--key=value" and "--flag".</summary>
public sealed class LoadOptions
{
    public string ServerUrl = Environment.GetEnvironmentVariable("P2PNET_SERVER") ?? "http://localhost:8080";
    public string AppKey = Environment.GetEnvironmentVariable("P2PNET_APP_KEY") ?? "dev-app-key";
    /// <summary>Game rooms to run.</summary>
    public int Rooms = 10;
    /// <summary>Players per room, host included.</summary>
    public int Players = 8;
    /// <summary>New rooms started per second.</summary>
    public double RampPerSecond = 2;
    /// <summary>Seconds to keep every room running after the last one started.</summary>
    public int Duration = 60;
    /// <summary>Moving objects the host keeps per player (each changes every tick, so every snapshot carries it).</summary>
    public int ObjectsPerPlayer = 1;
    /// <summary>State bytes per object. Project Alpha measured ~70-220 B per moving character.</summary>
    public int StateBytes = 120;
    /// <summary>Input bytes per tick per player.</summary>
    public int InputBytes = 8;
    public int TickRate = 30;
    public int SendRate = 30;
    /// <summary>Game traffic through the server relay (the server's real load). Off: peers try direct links first.</summary>
    public bool ForceRelay = true;
    /// <summary>Worker threads polling the peers. 0 = processor count.</summary>
    public int Threads = 0;
    public int ReportSeconds = 5;
    public string? CsvPath;
    /// <summary>Concurrent REST calls (logins, room create/join).</summary>
    public int RestConcurrency = 16;

    public const string Usage = """
        p2pnet-loadtest [options]

          --server URL          REST base (default http://localhost:8080, env P2PNET_SERVER)
          --app-key KEY         default dev-app-key (env P2PNET_APP_KEY)
          --rooms N             game rooms (default 10)
          --players N           players per room incl. host (default 8)
          --ramp R              rooms started per second (default 2)
          --duration S          seconds to run after the last room started (default 60)
          --objects N           moving objects per player (default 1)
          --state-bytes N       state bytes per object (default 120)
          --input-bytes N       input bytes per tick (default 8)
          --tick-rate HZ        default 30
          --send-rate HZ        snapshots per second (default 30)
          --direct              allow direct peer links (default: relay only, the server's worst case)
          --threads N           polling threads (default: processor count)
          --report S            report interval in seconds (default 5)
          --csv PATH            also write the reports as CSV
          --rest-concurrency N  parallel REST calls (default 16)

        The server limits guest logins per IP (RateLimits:Auth, default 10 per 10 s). Raise it on the test
        server, e.g. RateLimits__Auth__PermitLimit=100000, or the ramp is limited to one player per second.
        Room joins are also limited per IP (RateLimits:RoomJoin, default 20 per 60 s); raise it the same way,
        e.g. RateLimits__RoomJoin__PermitLimit=100000.
        """;

    public static LoadOptions Parse(string[] argv)
    {
        var o = new LoadOptions();
        for (int i = 0; i < argv.Length; i++)
        {
            string arg = argv[i];
            if (!arg.StartsWith("--", StringComparison.Ordinal)) throw new ArgumentException($"unexpected argument '{arg}'");
            string key = arg[2..];
            string? value = null;
            int eq = key.IndexOf('=');
            if (eq >= 0) { value = key[(eq + 1)..]; key = key[..eq]; }
            string Next() => value ?? (i + 1 < argv.Length ? argv[++i] : throw new ArgumentException($"--{key} needs a value"));
            int Int() => int.Parse(Next(), CultureInfo.InvariantCulture);
            switch (key)
            {
                case "help": throw new HelpRequested();
                case "server": o.ServerUrl = Next(); break;
                case "app-key": o.AppKey = Next(); break;
                case "rooms": o.Rooms = Int(); break;
                case "players": o.Players = Int(); break;
                case "ramp": o.RampPerSecond = double.Parse(Next(), CultureInfo.InvariantCulture); break;
                case "duration": o.Duration = Int(); break;
                case "objects": o.ObjectsPerPlayer = Int(); break;
                case "state-bytes": o.StateBytes = Int(); break;
                case "input-bytes": o.InputBytes = Int(); break;
                case "tick-rate": o.TickRate = Int(); break;
                case "send-rate": o.SendRate = Int(); break;
                case "direct": o.ForceRelay = false; break;
                case "threads": o.Threads = Int(); break;
                case "report": o.ReportSeconds = Int(); break;
                case "csv": o.CsvPath = Next(); break;
                case "rest-concurrency": o.RestConcurrency = Int(); break;
                default: throw new ArgumentException($"unknown option --{key}");
            }
        }
        if (o.Rooms < 1 || o.Players < 2 || o.Players > 64) throw new ArgumentException("--rooms >= 1, --players 2..64");
        if (o.StateBytes < 1 || o.StateBytes > 900) throw new ArgumentException("--state-bytes 1..900 (P2PNet object state limit)");
        if (o.InputBytes < 1 || o.InputBytes > 128) throw new ArgumentException("--input-bytes 1..128 (P2PNet input limit)");
        if (o.RampPerSecond <= 0) throw new ArgumentException("--ramp > 0");
        if (o.Threads <= 0) o.Threads = Environment.ProcessorCount;
        return o;
    }

    public sealed class HelpRequested : Exception { }
}
