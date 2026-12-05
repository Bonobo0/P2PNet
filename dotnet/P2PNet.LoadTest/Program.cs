using System.Diagnostics;
using System.Globalization;
using System.Text;

namespace P2PNet.LoadTest;

/// <summary>
/// Runs many headless game rooms against a P2PNet server and reports how the server holds up:
/// join success and time, server RTT, relay snapshot and input delivery, and the generator's own CPU (when the
/// generator is saturated, its numbers stop describing the server).
/// </summary>
public static class Program
{
    private static LoadOptions _o = null!;
    private static readonly List<LoadPeer> Peers = [];
    private static readonly object PeersLock = new();
    private static readonly Dictionary<string, int> RestErrors = [];
    private static int _roomsStarted, _roomsFailed;

    public static async Task<int> Main(string[] argv)
    {
        try
        {
            _o = LoadOptions.Parse(argv);
        }
        catch (LoadOptions.HelpRequested)
        {
            Console.WriteLine(LoadOptions.Usage);
            return 0;
        }
        catch (Exception ex) when (ex is ArgumentException or FormatException)
        {
            Console.Error.WriteLine(ex.Message);
            Console.Error.WriteLine(LoadOptions.Usage);
            return 2;
        }

        P2PLog.MinLevel = P2PLogLevel.Warning;
        P2PLog.Sink = (level, message) => { if (level >= P2PLogLevel.Error) Console.Error.WriteLine($"[{level}] {message}"); };
        ThreadPool.SetMinThreads(Math.Max(64, _o.RestConcurrency * 2), 64);

        Console.WriteLine($"p2pnet-loadtest  server {_o.ServerUrl}  rooms {_o.Rooms} x {_o.Players} players  ramp {_o.RampPerSecond}/s  " +
                          $"{(_o.ForceRelay ? "relay only" : "direct allowed")}  {_o.ObjectsPerPlayer} obj x {_o.StateBytes} B/player  " +
                          $"input {_o.InputBytes} B  {_o.TickRate} Hz tick / {_o.SendRate} Hz send  threads {_o.Threads}");
        Console.WriteLine($"expected per room: host upload ~{ExpectedHostUploadKBps():0} KB/s through the server");

        using var http = new HttpClient(new SocketsHttpHandler { MaxConnectionsPerServer = Math.Max(4, _o.RestConcurrency) })
        {
            Timeout = Timeout.InfiniteTimeSpan,
        };
        var workers = Enumerable.Range(0, _o.Threads).Select(i => new Worker(i)).ToArray();
        var rest = new SemaphoreSlim(_o.RestConcurrency);
        using var stop = new CancellationTokenSource();
        Console.CancelKeyPress += (_, e) => { e.Cancel = true; stop.Cancel(); };

        var reporter = new Reporter(_o, () => { lock (PeersLock) return Peers.ToArray(); }, () => (_roomsStarted, _roomsFailed), RestErrorsText);
        var reportTask = reporter.RunAsync(stop.Token);

        // Ramp: start a room every 1/ramp seconds.
        var roomTasks = new List<Task>();
        var ramp = Stopwatch.StartNew();
        for (int room = 0; room < _o.Rooms && !stop.IsCancellationRequested; room++)
        {
            double due = room / _o.RampPerSecond;
            double wait = due - ramp.Elapsed.TotalSeconds;
            if (wait > 0)
            {
                try { await Task.Delay(TimeSpan.FromSeconds(wait), stop.Token); }
                catch (OperationCanceledException) { break; }
            }
            roomTasks.Add(RunRoomAsync(room, http, workers, rest, stop.Token));
        }
        await Task.WhenAll(roomTasks);
        Console.WriteLine($"[load] all rooms started after {ramp.Elapsed.TotalSeconds:0}s; holding for {_o.Duration}s");
        try { await Task.Delay(TimeSpan.FromSeconds(_o.Duration), stop.Token); }
        catch (OperationCanceledException) { }

        // Final report, then leave.
        reporter.ReportNow("final");
        var snapshot = reporter.Summary();
        stop.Cancel();
        try { await reportTask; } catch (OperationCanceledException) { }
        LoadPeer[] all;
        lock (PeersLock) all = Peers.ToArray();
        foreach (var group in all.GroupBy(p => p.Room % workers.Length))
            workers[group.Key].Post(() => { foreach (var p in group) p.Leave(); });
        await Task.Delay(3000);
        foreach (var w in workers) w.Stop();
        Console.WriteLine(snapshot);
        return 0;
    }

    private static double ExpectedHostUploadKBps()
    {
        // Each client gets every object every snapshot: entry header ~4 B + state + per-behaviour framing.
        double snapshot = _o.Players * _o.ObjectsPerPlayer * (_o.StateBytes + 5) + 40;
        return snapshot * (_o.Players - 1) * _o.SendRate / 1024.0;
    }

    private static async Task RunRoomAsync(int room, HttpClient http, Worker[] workers, SemaphoreSlim rest, CancellationToken ct)
    {
        var worker = workers[room % workers.Length];
        var host = new LoadPeer(_o, room, 0, http);
        try
        {
            var ticket = await Rest(rest, async () =>
            {
                await host.LoginAsync();
                return await host.Lobby.CreateRoomAsync(new CreateRoomOptions
                {
                    Name = $"loadtest-{room}",
                    MaxPlayers = _o.Players,
                    IsVisible = false,
                }, ct);
            }, ct);
            Track(host, worker);
            worker.Post(() => host.Start(ticket));
            Interlocked.Increment(ref _roomsStarted);

            // Clients join once the host is in the room (its session must be running to accept them).
            var waited = Stopwatch.StartNew();
            while (host.Phase == PeerPhase.Joining || host.Phase == PeerPhase.Idle)
            {
                if (waited.Elapsed.TotalSeconds > 30) break;
                await Task.Delay(100, ct);
            }
            if (host.Phase != PeerPhase.Running)
            {
                Interlocked.Increment(ref _roomsFailed);
                return;
            }
            string code = ticket.Room.Code;
            var joins = Enumerable.Range(1, _o.Players - 1).Select(async i =>
            {
                var client = new LoadPeer(_o, room, i, http);
                try
                {
                    var clientTicket = await Rest(rest, async () =>
                    {
                        await client.LoginAsync();
                        return await client.Lobby.JoinByCodeAsync(code, null, ct);
                    }, ct);
                    Track(client, worker);
                    worker.Post(() => client.Start(clientTicket));
                }
                catch (LobbyException ex)
                {
                    CountRestError(ex.ErrorCode);
                }
            });
            await Task.WhenAll(joins);
        }
        catch (LobbyException ex)
        {
            CountRestError(ex.ErrorCode);
            Interlocked.Increment(ref _roomsFailed);
        }
        catch (OperationCanceledException) { }
        catch (Exception ex)
        {
            CountRestError(ex.GetType().Name);
            Interlocked.Increment(ref _roomsFailed);
        }
    }

    /// <summary>A REST call under the concurrency limit, retried on rate limiting.</summary>
    private static async Task<T> Rest<T>(SemaphoreSlim gate, Func<Task<T>> call, CancellationToken ct)
    {
        for (int attempt = 0; ; attempt++)
        {
            await gate.WaitAsync(ct);
            try
            {
                return await call();
            }
            catch (LobbyException ex) when (ex.ErrorCode == "rate_limited" && attempt < 20)
            {
                CountRestError("rate_limited (retried)");
            }
            finally
            {
                gate.Release();
            }
            await Task.Delay(TimeSpan.FromSeconds(Math.Min(10, 1 + attempt)), ct);
        }
    }

    private static void Track(LoadPeer peer, Worker worker)
    {
        lock (PeersLock) Peers.Add(peer);
        worker.Add(peer);
    }

    private static void CountRestError(string code)
    {
        lock (RestErrors) RestErrors[code] = RestErrors.TryGetValue(code, out int n) ? n + 1 : 1;
    }

    private static string RestErrorsText()
    {
        lock (RestErrors) return RestErrors.Count == 0 ? "" : string.Join(", ", RestErrors.Select(p => $"{p.Key} x{p.Value}"));
    }
}

/// <summary>Periodic console / CSV report over all peers.</summary>
public sealed class Reporter(LoadOptions o, Func<LoadPeer[]> peers, Func<(int started, int failed)> rooms, Func<string> restErrors)
{
    private readonly Stopwatch _clock = Stopwatch.StartNew();
    private readonly Process _process = Process.GetCurrentProcess();
    private TimeSpan _lastCpu;
    private double _lastTime;
    private long _lastSnapsSent, _lastSnapsRecv, _lastInSent, _lastInRecv, _lastBytesSent, _lastBytesRecv, _lastLate;
    private bool _wroteHeader;
    private readonly List<string> _rows = [];
    private double _worstSnapshotDelivery = 1, _worstInputDelivery = 1, _peakCpu;
    private int _peakRunning;

    public async Task RunAsync(CancellationToken ct)
    {
        _lastCpu = _process.TotalProcessorTime;
        while (!ct.IsCancellationRequested)
        {
            await Task.Delay(TimeSpan.FromSeconds(o.ReportSeconds), ct);
            ReportNow(null);
        }
    }

    public void ReportNow(string? label)
    {
        var all = peers();
        double now = _clock.Elapsed.TotalSeconds;
        double dt = Math.Max(.001, now - _lastTime);
        _process.Refresh();
        var cpu = _process.TotalProcessorTime;
        double cpuPct = (cpu - _lastCpu).TotalSeconds / dt / Environment.ProcessorCount * 100;
        _lastCpu = cpu;
        _lastTime = now;

        int running = 0, joining = 0, failed = 0, dropped = 0, relay = 0, direct = 0;
        long snapsSent = 0, snapsRecv = 0, inSent = 0, inRecv = 0, bytesSent = 0, bytesRecv = 0, late = 0;
        var rtt = new List<int>();
        var linkRtt = new List<int>();
        var joinTimes = new List<double>();
        var errors = new Dictionary<string, int>();
        foreach (var p in all)
        {
            switch (p.Phase)
            {
                case PeerPhase.Running: running++; break;
                case PeerPhase.Joining: case PeerPhase.Idle: joining++; break;
                case PeerPhase.Failed: failed++; break;
                case PeerPhase.Disconnected: dropped++; break;
            }
            if (p.Error is { } e) errors[e] = errors.TryGetValue(e, out int n) ? n + 1 : 1;
            snapsSent += p.SnapshotsSent; snapsRecv += p.SnapshotsReceived;
            inSent += p.InputsSent; inRecv += p.InputsReceived;
            bytesSent += p.BytesSent; bytesRecv += p.BytesReceived; late += p.LateInputs;
            if (p.JoinSeconds >= 0) joinTimes.Add(p.JoinSeconds);
            if (p.Phase != PeerPhase.Running) continue;
            if (p.ServerRttMs > 0) rtt.Add(p.ServerRttMs);
            if (!p.IsHost)
            {
                if (p.HostLinkType == LinkType.Relay) relay++;
                else if (p.HostLinkType != LinkType.None) direct++;
                if (p.HostLinkRttMs >= 0) linkRtt.Add(p.HostLinkRttMs);
            }
        }
        double snapDelivery = Ratio(snapsRecv - _lastSnapsRecv, snapsSent - _lastSnapsSent);
        double inputDelivery = Ratio(inRecv - _lastInRecv, inSent - _lastInSent);
        double upMBps = (bytesSent - _lastBytesSent) / dt / 1048576.0;
        double downMBps = (bytesRecv - _lastBytesRecv) / dt / 1048576.0;
        long lateNow = late - _lastLate;
        _lastSnapsSent = snapsSent; _lastSnapsRecv = snapsRecv; _lastInSent = inSent; _lastInRecv = inRecv;
        _lastBytesSent = bytesSent; _lastBytesRecv = bytesRecv; _lastLate = late;
        var (started, roomFailed) = rooms();
        bool steady = joining == 0 && running > 0;
        if (steady) { _worstSnapshotDelivery = Math.Min(_worstSnapshotDelivery, snapDelivery); _worstInputDelivery = Math.Min(_worstInputDelivery, inputDelivery); }
        _peakCpu = Math.Max(_peakCpu, cpuPct);
        _peakRunning = Math.Max(_peakRunning, running);

        var line = new StringBuilder();
        line.Append(CultureInfo.InvariantCulture, $"[{label ?? $"{now,4:0}s"}] rooms {started - roomFailed}/{o.Rooms}  peers run {running} join {joining} fail {failed} drop {dropped}");
        line.Append(CultureInfo.InvariantCulture, $" | links relay {relay} direct {direct}");
        line.Append(CultureInfo.InvariantCulture, $" | server rtt p50 {Pct(rtt, .5)} p95 {Pct(rtt, .95)} max {Pct(rtt, 1)} ms  link rtt p95 {Pct(linkRtt, .95)} ms");
        line.Append(CultureInfo.InvariantCulture, $" | snapshots {snapDelivery:P1} inputs {inputDelivery:P1} late {lateNow}");
        line.Append(CultureInfo.InvariantCulture, $" | peers up {upMBps:0.00} down {downMBps:0.00} MB/s | join p95 {PctD(joinTimes, .95):0.0}s | gen cpu {cpuPct:0}%");
        Console.WriteLine(line);
        if (errors.Count > 0) Console.WriteLine("    peer errors: " + string.Join(", ", errors.OrderByDescending(p => p.Value).Take(5).Select(p => $"{p.Key} x{p.Value}")));
        string rest = restErrors();
        if (rest.Length > 0) Console.WriteLine("    rest: " + rest);
        if (cpuPct > 85) Console.WriteLine("    warning: the generator is CPU bound; add generator machines or threads before trusting these numbers");

        if (o.CsvPath == null) return;
        if (!_wroteHeader)
        {
            File.WriteAllText(o.CsvPath, "time_s,rooms_ok,running,joining,failed,dropped,relay_links,direct_links,server_rtt_p50,server_rtt_p95,server_rtt_max,link_rtt_p95,snapshot_delivery,input_delivery,late_inputs,peers_up_MBps,peers_down_MBps,join_p95_s,generator_cpu_pct\n");
            _wroteHeader = true;
        }
        File.AppendAllText(o.CsvPath, string.Join(",", new object[]
        {
            now.ToString("0", CultureInfo.InvariantCulture), started - roomFailed, running, joining, failed, dropped, relay, direct,
            Pct(rtt, .5), Pct(rtt, .95), Pct(rtt, 1), Pct(linkRtt, .95),
            snapDelivery.ToString("0.0000", CultureInfo.InvariantCulture), inputDelivery.ToString("0.0000", CultureInfo.InvariantCulture), lateNow,
            upMBps.ToString("0.000", CultureInfo.InvariantCulture), downMBps.ToString("0.000", CultureInfo.InvariantCulture),
            PctD(joinTimes, .95).ToString("0.00", CultureInfo.InvariantCulture), cpuPct.ToString("0", CultureInfo.InvariantCulture),
        }) + "\n");
    }

    public string Summary() =>
        $"summary: peak running peers {_peakRunning}, worst steady snapshot delivery {_worstSnapshotDelivery:P1}, " +
        $"worst steady input delivery {_worstInputDelivery:P1}, generator peak cpu {_peakCpu:0}%";

    private static double Ratio(long got, long sent) => sent <= 0 ? 1 : Math.Min(1, got / (double)sent);

    private static int Pct(List<int> values, double p)
    {
        if (values.Count == 0) return 0;
        values.Sort();
        return values[Math.Clamp((int)Math.Ceiling(p * values.Count) - 1, 0, values.Count - 1)];
    }

    private static double PctD(List<double> values, double p)
    {
        if (values.Count == 0) return 0;
        values.Sort();
        return values[Math.Clamp((int)Math.Ceiling(p * values.Count) - 1, 0, values.Count - 1)];
    }
}
