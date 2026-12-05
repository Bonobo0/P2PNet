using System.Diagnostics;

namespace P2PNet.LoadTest;

public enum PeerPhase { Idle, Joining, Running, Failed, Disconnected, Left }

/// <summary>
/// One simulated player: a guest account, a room connection and a session running <see cref="LoadWorld"/>.
/// Everything except the REST calls runs on the worker thread that owns the peer (P2PNet raises its events on the
/// polling thread). The reporter reads only the sampled fields.
/// </summary>
public sealed class LoadPeer
{
    private static readonly Stopwatch Clock = Stopwatch.StartNew();
    private const double JoinTimeoutSeconds = 25;

    private readonly LoadOptions _options;
    private RoomConnection? _connection;
    private NetworkSession? _session;
    private double _joinStarted, _leaveDeadline = double.MaxValue;

    public LoadPeer(LoadOptions options, int room, int index, HttpClient http)
    {
        _options = options;
        Room = room;
        Index = index;
        Lobby = new LobbyClient(options.ServerUrl, new HttpClientTransport(http, ownsClient: false));
    }

    public int Room { get; }
    public int Index { get; }
    public bool IsHost => Index == 0;
    public LobbyClient Lobby { get; }

    // ---- sampled on the worker thread, read by the reporter ----
    public volatile PeerPhase Phase;
    public volatile string? Error;
    public double JoinSeconds = -1;
    public long BytesSent, BytesReceived, SnapshotsSent, SnapshotsReceived, InputsSent, InputsReceived, LateInputs;
    public int ServerRttMs, HostLinkRttMs = -1, Clients;
    public LinkType HostLinkType;

    public Task LoginAsync() =>
        Lobby.LoginGuestAsync(_options.AppKey, DeviceIdentity.NewDeviceId(), $"lt{Room}-{Index}");

    /// <summary>Worker thread: opens the UDP connection with the ticket and starts the session.</summary>
    public void Start(JoinTicketInfo ticket)
    {
        var links = new LinkSettings { ForceRelay = _options.ForceRelay };
        _connection = new RoomConnection(links: links);
        _session = new NetworkSession(_connection, new SessionSettings { TickRate = _options.TickRate, SendRate = _options.SendRate });
        _ = new LoadWorld(_session, _options);
        _connection.Control.Disconnected += (code, reason) =>
        {
            if (Phase == PeerPhase.Left) return;
            Fail(Phase == PeerPhase.Running ? PeerPhase.Disconnected : PeerPhase.Failed, $"{code} ({reason})");
        };
        _session.StateChanged += state =>
        {
            if (state != SessionState.Running || Phase != PeerPhase.Joining) return;
            Phase = PeerPhase.Running;
            JoinSeconds = Clock.Elapsed.TotalSeconds - _joinStarted;
        };
        _joinStarted = Clock.Elapsed.TotalSeconds;
        Phase = PeerPhase.Joining;
        _connection.Join(ticket);
    }

    /// <summary>Worker thread, every loop.</summary>
    public void Update()
    {
        if (_session == null || _connection == null) return;
        if (Phase is PeerPhase.Failed or PeerPhase.Disconnected) { Close(); return; }
        try
        {
            _session.Update();
        }
        catch (Exception ex)
        {
            Fail(PeerPhase.Failed, ex.GetType().Name + ": " + ex.Message);
            return;
        }
        double now = Clock.Elapsed.TotalSeconds;
        if (Phase == PeerPhase.Joining && now - _joinStarted > JoinTimeoutSeconds)
            Fail(PeerPhase.Failed, $"join timed out ({_session.State})");
        if (Phase == PeerPhase.Left && now > _leaveDeadline) Close();
    }

    /// <summary>Worker thread: copies the counters the reporter reads.</summary>
    public void Sample()
    {
        var session = _session;
        var connection = _connection;
        if (session == null || connection == null) return;
        var stats = session.Stats;
        BytesSent = stats.BytesSent;
        BytesReceived = stats.BytesReceived;
        SnapshotsSent = stats.SnapshotsSent;
        SnapshotsReceived = stats.SnapshotsReceived;
        InputsSent = stats.InputsSent;
        InputsReceived = stats.InputsReceived;
        LateInputs = session.Prediction.LateInputs;
        ServerRttMs = connection.Control.ServerRttMs;
        Clients = session.IsHost ? session.JoinedClients.Count() : 0;
        var hostLink = session.IsHost ? null : connection.Links.HostLink;
        HostLinkType = hostLink?.Type ?? LinkType.None;
        HostLinkRttMs = hostLink is { IsConnected: true } ? hostLink.RttMs : -1;
    }

    /// <summary>Worker thread: graceful leave; the socket closes two seconds later.</summary>
    public void Leave()
    {
        if (_connection == null) return;
        if (Phase is PeerPhase.Running or PeerPhase.Joining)
        {
            try { _connection.Leave(); } catch (InvalidOperationException) { }
        }
        Phase = PeerPhase.Left;
        _leaveDeadline = Clock.Elapsed.TotalSeconds + 2;
    }

    public void Fail(PeerPhase phase, string error)
    {
        if (Phase is PeerPhase.Failed or PeerPhase.Disconnected) return;
        Error = error;
        Phase = phase;
    }

    private void Close()
    {
        try { _connection?.Dispose(); } catch (ObjectDisposedException) { }
        _connection = null;
        _session = null;
    }
}
