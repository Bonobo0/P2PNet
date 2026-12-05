namespace P2PNet.Cli;

/// <summary>Tick 동기화 상태 출력 (/sync, --show-sync).</summary>
public sealed class SyncMonitor
{
    private readonly NetworkSession _session;
    private readonly bool _periodic;
    private DateTime _nextPrint = DateTime.MinValue;

    public SyncMonitor(NetworkSession session, bool periodic)
    {
        _session = session;
        _periodic = periodic;
        session.Started += () => Console.WriteLine($"[session] running at {session.Tick} ({session.Settings.TickRate}Hz, snapshots {session.Settings.SendRate}Hz){(session.IsHost ? " as host" : "")}");
        session.ClientJoined += p => Console.WriteLine($"[session] {p} joined the session");
        session.ClientRejoined += p => Console.WriteLine($"[session] {p} rejoined after host migration");
        session.HostMigrationStarted += (newHost, oldHost) => Console.WriteLine($"[session] host migration {oldHost} -> {newHost} ...");
        session.HostMigrationCompleted += becameHost =>
            Console.WriteLine(becameHost
                ? $"[session] you are the new host; continuing at {session.Tick} with {session.Objects.Count} objects"
                : $"[session] reconnected to the new host at {session.Tick}");
        session.Stopped += reason => Console.WriteLine($"[session] stopped: {reason}");
    }

    public void Tick()
    {
        if (!_periodic || !_session.IsRunning || DateTime.UtcNow < _nextPrint) return;
        _nextPrint = DateTime.UtcNow.AddSeconds(1);
        Print();
    }

    public void Print()
    {
        var s = _session;
        if (!s.IsRunning)
        {
            Console.WriteLine($"[sync] {s.State}");
            return;
        }
        if (s.IsHost)
        {
            var margins = s.JoinedClients.Select(p => $"{p}={(s.GetInputMargin(p)?.ToString() ?? "?")}");
            Console.WriteLine($"[sync] host tick {s.Tick}  input margins: {string.Join(" ", margins)}  sent {s.Stats.SnapshotsSent} snapshots  " +
                              $"repeated inputs {s.Prediction.RepeatedInputs}  late inputs {s.Prediction.LateInputs}");
        }
        else
        {
            int lead = s.LatestSnapshotTick.IsValid ? s.Tick - s.LatestSnapshotTick : 0;
            Console.WriteLine($"[sync] predicted {s.Tick}  latest snapshot {s.LatestSnapshotTick}  lead {lead}  " +
                              $"margin {s.TimeSync.LastMargin} (avg {s.TimeSync.SmoothedMargin:0.0}, target {s.TimeSync.TargetMargin})  " +
                              $"scale {s.TimeSync.TimeScale:0.000}  resyncs {s.TimeSync.ResyncCount}  " +
                              $"interp {s.Interpolation.RenderTick:0.0} (delay {s.Interpolation.DelayTicks:0.0})  " +
                              $"link {s.Connection.Links.HostLink?.Type} rtt {s.Connection.Links.HostLink?.RttMs}ms");
            Console.WriteLine($"[predict] mispredictions {s.Prediction.Mispredictions}  resimulated ticks {s.Prediction.ResimulatedTicks}  snaps {s.Prediction.Snaps}");
        }
    }
}
