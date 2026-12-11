using System.Diagnostics;
using P2PNet.Core.Tests.Prediction;
using P2PNet.Tests;

namespace P2PNet.Core.Tests.Steam;

/// <summary>가짜 Steam 사용자 한 명과 그 위의 로비 클라이언트, 룸 연결, 세션.</summary>
public sealed class SteamPeer(string name, FakeSteamPlatform platform, SteamLobbyClient lobby)
{
    public string Name { get; } = name;
    public FakeSteamPlatform Platform { get; } = platform;
    public SteamLobbyClient Lobby { get; } = lobby;
    public SteamRoomConnection? Connection { get; set; }
    public NetworkSession? Session { get; set; }
    public ToyGame? Game { get; set; }

    /// <summary>크래시한 피어는 더 폴링하지 않습니다.</summary>
    public bool Crashed { get; set; }

    public ulong Id => Platform.LocalId;
    public PlayerRef Player => Connection!.LocalPlayer;
    public RoomView Room => Connection!.Room;

    public readonly List<PlayerRef> MembersJoined = [];
    public readonly List<(PlayerRef Player, LeaveReason Reason)> MembersLeft = [];
    public readonly List<(PlayerRef New, PlayerRef Old, uint Epoch)> Migrations = [];
    public readonly List<DisconnectCode> Closed = [];
    public readonly List<bool> MigrationsCompleted = [];
    public readonly List<PlayerRef> ClientsJoined = [];
    public readonly List<PlayerRef> ClientsRejoined = [];
    public readonly List<SessionStopReason> Stopped = [];
    public int JoinedEvents;
    public int PropertyChanges;

    /// <summary>연결 이벤트를 발생 순서대로 적은 기록 (순서를 검증할 때 씁니다).</summary>
    public readonly List<string> Events = [];

    /// <summary>받은 게임 데이터: (보낸 플레이어, 내용).</summary>
    public readonly List<(PlayerRef From, byte[] Data, Delivery Delivery)> Received = [];

    public override string ToString() => Name;
}

/// <summary>
/// Steam 모드 테스트 환경. 모든 피어를 한 스레드에서 번갈아 폴링합니다(실제로는 피어마다 프로세스가 다름).
/// 로비 요청(Task)은 <see cref="Await{T}"/>로 폴링하면서 기다립니다.
/// </summary>
public sealed class SteamWorld : IDisposable
{
    public const string AppKey = "test-app";

    public FakeSteamNetwork Network { get; } = new();
    public List<SteamPeer> Peers { get; } = [];

    /// <summary>테스트가 빨리 끝나도록 주기와 제한 시간을 짧게 잡은 설정.</summary>
    public Func<SteamSettings> Settings { get; set; } = () => new SteamSettings
    {
        ReconcileIntervalSeconds = 0.05,
        HandoverWaitSeconds = 0.3,
        HostTimeoutSeconds = 1.5,
        AdmissionWaitSeconds = 0.3,
        PasswordLockoutSeconds = 0.5,
    };

    public LinkSettings? Links { get; set; }

    public SteamPeer AddPeer(string name, string appKey = AppKey)
    {
        var platform = Network.CreateUser(name);
        var peer = new SteamPeer(name, platform, new SteamLobbyClient(platform, appKey) { AdmissionTimeout = TimeSpan.FromSeconds(5) });
        Peers.Add(peer);
        return peer;
    }

    public void Pump()
    {
        foreach (var peer in Peers)
        {
            if (peer.Crashed) continue;
            if (peer.Session != null) peer.Session.Update();
            else if (peer.Connection != null) peer.Connection.Poll();
            else peer.Platform.Poll();
            peer.Lobby.Update();
        }
    }

    public void Until(Func<bool> condition, string description, TimeSpan? timeout = null)
    {
        var limit = timeout ?? TimeSpan.FromSeconds(10);
        var watch = Stopwatch.StartNew();
        while (!condition())
        {
            if (watch.Elapsed > limit) throw new TimeoutException($"timed out after {limit.TotalSeconds:0.#}s waiting for: {description}");
            Pump();
            Thread.Sleep(1);
        }
    }

    public void RunFor(TimeSpan duration)
    {
        var watch = Stopwatch.StartNew();
        while (watch.Elapsed < duration)
        {
            Pump();
            Thread.Sleep(1);
        }
    }

    /// <summary>Task가 끝날 때까지 폴링합니다. 실패하면 원래 예외를 던집니다.</summary>
    public T Await<T>(Task<T> task, string description = "steam request")
    {
        Until(() => task.IsCompleted, description);
        return task.GetAwaiter().GetResult();
    }

    public LobbyException AwaitError<T>(Task<T> task, string description = "steam request failure")
    {
        Until(() => task.IsCompleted, description);
        return Assert.Throws<LobbyException>(() => task.GetAwaiter().GetResult());
    }

    /// <summary>룸 연결을 만들고 이벤트를 기록합니다. 아직 시작하지 않습니다.</summary>
    public SteamRoomConnection Connect(SteamPeer peer, SteamRoomTicket ticket, bool start = true)
    {
        var connection = new SteamRoomConnection(peer.Platform, ticket, Links, Settings());
        peer.Connection = connection;
        connection.Joined += room =>
        {
            peer.JoinedEvents++;
            peer.Events.Add($"joined {room.LocalPlayer.RawValue}");
        };
        connection.MemberJoined += member =>
        {
            peer.MembersJoined.Add(member.Player);
            peer.Events.Add($"member+{member.Player.RawValue}");
        };
        connection.MemberLeft += (player, reason) =>
        {
            peer.MembersLeft.Add((player, reason));
            peer.Events.Add($"member-{player.RawValue}");
        };
        connection.HostMigrated += (newHost, oldHost, epoch) =>
        {
            peer.Migrations.Add((newHost, oldHost, epoch));
            peer.Events.Add($"host {oldHost.RawValue}->{newHost.RawValue}@{epoch}");
        };
        connection.PropertiesChanged += _ => peer.PropertyChanges++;
        connection.Closed += code =>
        {
            peer.Closed.Add(code);
            peer.Events.Add($"closed {code}");
        };
        connection.LinkChanged += (remote, link) => peer.Events.Add(link == null ? $"link-{remote.RawValue}" : $"link+{remote.RawValue}");
        connection.Received += (from, data, delivery) => peer.Received.Add((from, data.ToArray(), delivery));
        if (start) connection.Start();
        return connection;
    }

    /// <summary>룸을 만들고 호스트로 참가합니다.</summary>
    public SteamPeer Host(string name, CreateRoomOptions? options = null)
    {
        var peer = AddPeer(name);
        var ticket = Await(peer.Lobby.CreateRoomAsync(options), $"{name} creates a room");
        Connect(peer, ticket);
        Until(() => peer.Connection!.Room != null, $"{name} hosting");
        return peer;
    }

    /// <summary>로비에 들어가 호스트가 받아 줄 때까지 기다립니다.</summary>
    public SteamPeer Join(string name, SteamPeer host, bool waitJoined = true)
    {
        var peer = AddPeer(name);
        var ticket = Await(peer.Lobby.JoinLobbyAsync(host.Connection!.LobbyId), $"{name} joins the lobby");
        Connect(peer, ticket);
        if (waitJoined) Until(() => peer.Connection!.Room != null, $"{name} accepted by the host");
        return peer;
    }

    /// <summary>피어에 세션과 토이 게임을 붙입니다.</summary>
    public NetworkSession StartSession(SteamPeer peer, SessionSettings? settings = null)
    {
        var session = new NetworkSession(peer.Connection!, settings);
        peer.Session = session;
        peer.Game = new ToyGame(session);
        session.HostMigrationCompleted += peer.MigrationsCompleted.Add;
        session.ClientJoined += peer.ClientsJoined.Add;
        session.ClientRejoined += peer.ClientsRejoined.Add;
        session.Stopped += peer.Stopped.Add;
        return session;
    }

    /// <summary>알리지 않고 사라진 피어(크래시). lobbyDelaySeconds 뒤에 Steam이 로비에서 뺍니다.</summary>
    public void Crash(SteamPeer peer, double lobbyDelaySeconds = 0)
    {
        peer.Crashed = true;
        Network.Disconnect(peer.Platform, lobbyDelaySeconds);
    }

    public void Dispose()
    {
        foreach (var peer in Peers)
        {
            if (peer.Crashed) continue;
            peer.Session?.Dispose();
            peer.Connection?.Dispose();
        }
    }
}
