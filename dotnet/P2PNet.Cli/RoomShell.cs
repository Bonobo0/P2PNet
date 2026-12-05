using System.Collections.Concurrent;

namespace P2PNet.Cli;

/// <summary>
/// 룸에 접속한 상태로 머무는 대화형 셸. 네트워크 폴링은 메인 루프에서, 표준 입력은 별도 스레드에서 읽습니다.
/// 명령: /members, /open on|off, /visible on|off, /meta k=v, /kick &lt;id&gt;, /leave, /crash, /help
/// </summary>
public sealed class RoomShell(RoomConnection connection)
{
    private readonly ConcurrentQueue<string> _input = new();
    private volatile bool _stop;

    /// <summary>추가 명령 처리기(다음 Task에서 채팅 등). 처리했으면 true.</summary>
    public Func<string, bool>? ExtraCommand { get; set; }

    /// <summary>매 루프마다 호출되는 훅.</summary>
    public Action? OnTick { get; set; }

    /// <summary>네트워크 폴링. 세션이 있으면 session.Update(연결 폴링 포함)를 넣습니다.</summary>
    public Action? Poll { get; set; }

    public int Run()
    {
        var control = connection.Control;
        control.Joined += room =>
        {
            Console.WriteLine($"[room] joined {room}  you are {room.LocalPlayer}{(room.IsHost ? " (host)" : "")}");
            PrintMembers();
        };
        control.MemberJoined += m => Console.WriteLine($"[room] + {m.Player} {m.DisplayName}");
        control.MemberLeft += (p, reason) => Console.WriteLine($"[room] - {p} ({reason})");
        control.PropertiesChanged += room =>
            Console.WriteLine($"[room] properties: open={room.IsOpen} visible={room.IsVisible} meta={FormatMeta(room.Metadata)}");
        control.HostMigrated += (newHost, oldHost, epoch) =>
            Console.WriteLine($"[room] host {oldHost} -> {newHost} (epoch {epoch}){(newHost == connection.LocalPlayer ? "  you are now the host" : "")}");
        control.LinkStateChanged += (p, link) => Console.WriteLine($"[link] {p}: {link}");
        control.ServerError += e => Console.WriteLine($"[server] {e.Code}: {e.Message}");
        control.Disconnected += (code, reason) =>
        {
            Console.WriteLine($"[room] disconnected: {code} ({reason})");
            _stop = true;
        };

        Console.CancelKeyPress += (_, e) =>
        {
            e.Cancel = true;
            _input.Enqueue("/leave");
        };
        var reader = new Thread(ReadInput) { IsBackground = true, Name = "stdin" };
        reader.Start();

        DateTime leaveDeadline = DateTime.MaxValue;
        while (!_stop)
        {
            if (Poll != null) Poll();
            else connection.Poll();
            OnTick?.Invoke();
            while (_input.TryDequeue(out var line))
            {
                if (line == "/leave") leaveDeadline = DateTime.UtcNow.AddSeconds(2);
                Handle(line);
            }
            if (DateTime.UtcNow > leaveDeadline) break;
            Thread.Sleep(5);
        }
        connection.Dispose();
        return 0;
    }

    private void ReadInput()
    {
        while (true)
        {
            string? line = Console.ReadLine();
            if (line == null)
            {
                // 표준 입력이 닫혀도(백그라운드 실행) 룸에는 계속 머뭅니다.
                return;
            }
            line = line.Trim();
            if (line.Length > 0) _input.Enqueue(line);
        }
    }

    private void Handle(string line)
    {
        var control = connection.Control;
        string[] parts = line.Split(' ', 2, StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        string cmd = parts[0].ToLowerInvariant();
        string arg = parts.Length > 1 ? parts[1] : "";
        try
        {
            switch (cmd)
            {
                case "/members":
                    PrintMembers();
                    break;
                case "/open":
                    control.SetRoomProperties(isOpen: ParseOnOff(arg));
                    break;
                case "/visible":
                    control.SetRoomProperties(isVisible: ParseOnOff(arg));
                    break;
                case "/meta":
                {
                    var meta = new Dictionary<string, string>(connection.Room?.Metadata ?? new Dictionary<string, string>());
                    int eq = arg.IndexOf('=');
                    if (eq <= 0) throw new CliUsageException("usage: /meta key=value");
                    meta[arg[..eq]] = arg[(eq + 1)..];
                    control.SetRoomProperties(metadata: meta);
                    break;
                }
                case "/kick":
                    control.Kick(new PlayerRef(int.Parse(arg)));
                    break;
                case "/leave":
                    Console.WriteLine("[room] leaving...");
                    control.Leave();
                    break;
                case "/crash":
                    Console.WriteLine("[room] closing socket without notice (crash simulation)");
                    connection.Crash();
                    _stop = true;
                    break;
                case "/links":
                    PrintLinks();
                    break;
                case "/help":
                    Console.WriteLine("/members  /links  /open on|off  /visible on|off  /meta k=v  /kick <id>  /leave  /crash");
                    break;
                default:
                    if (ExtraCommand?.Invoke(line) != true) Console.WriteLine("unknown command (/help)");
                    break;
            }
        }
        catch (Exception ex) when (ex is CliUsageException or FormatException or ArgumentException)
        {
            Console.WriteLine(ex.Message);
        }
    }

    private void PrintMembers()
    {
        var room = connection.Room;
        if (room == null) return;
        foreach (var member in room.Members.Values)
        {
            string tags = (member.Player == room.Host ? " [host]" : "") + (member.Player == room.LocalPlayer ? " [you]" : "");
            string link = member.Player == room.Host ? "" : $" link={member.Link}";
            Console.WriteLine($"  {member.Player} {member.DisplayName}{tags}{link}");
        }
    }

    private void PrintLinks()
    {
        Console.WriteLine($"  server rtt {connection.Control.ServerRttMs}ms");
        if (connection.Links.Links.Count == 0) Console.WriteLine("  (no game links)");
        foreach (var pair in connection.Links.Links)
            Console.WriteLine($"  {pair.Key}: {pair.Value.Type} rtt {pair.Value.RttMs}ms{(pair.Value.IsConnected ? "" : " (down)")}");
    }

    private static bool ParseOnOff(string value) => value.ToLowerInvariant() switch
    {
        "on" or "true" or "1" => true,
        "off" or "false" or "0" => false,
        _ => throw new CliUsageException("expected on|off"),
    };

    private static string FormatMeta(Dictionary<string, string> meta) =>
        meta.Count == 0 ? "{}" : string.Join(",", meta.Select(p => $"{p.Key}={p.Value}"));
}
