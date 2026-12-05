using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using UnityEngine;

namespace P2PNet
{
    /// <summary>
    /// Unity 쪽 세션 진입점.
    ///
    /// - 로비: 게스트 로그인, 룸 생성/코드 참가/빠른 참가/목록 (<see cref="CreateRoomAsync"/>, <see cref="JoinRoomAsync"/> ...).
    /// - 세션: Core <see cref="NetworkSession"/>을 매 프레임 Update에서 돌리고, Tick마다 네트워크 오브젝트의 FixedUpdateNetwork와
    ///   Physics.Simulate를 실행하고, LateUpdate에서 보간과 Render를 합니다.
    /// - 오브젝트: 호스트가 <see cref="Spawn(NetworkObject, PlayerRef, ObjectFlags, Action{NetworkManager, NetworkObject})"/>로 만들면
    ///   클라이언트에서는 스냅샷을 보고 같은 프리팹을 만듭니다.
    ///
    /// 실행 순서가 -1000이라 다른 스크립트의 Update보다 먼저 네트워크 상태가 갱신됩니다.
    /// </summary>
    [DefaultExecutionOrder(-1000)]
    [DisallowMultipleComponent]
    [AddComponentMenu("P2PNet/Network Manager")]
    public sealed partial class NetworkManager : MonoBehaviour
    {
        private const string DeviceIdPrefsKey = "P2PNet.DeviceId";

        [SerializeField] private NetworkConfig _config;

        [SerializeField, Tooltip("씬을 바꿔도 NetworkManager를 유지합니다.")]
        private bool _dontDestroyOnLoad = true;

        private static NetworkManager _instance;

        private readonly List<INetworkCallbacks> _callbacks = new List<INetworkCallbacks>();
        private INetworkCallbacks[] _callbackCache;
        private readonly HashSet<PlayerRef> _players = new HashSet<PlayerRef>();
        private readonly List<PlayerRef> _playerBuffer = new List<PlayerRef>();

        // 런타임 상태는 [NonSerialized]입니다. 에디터는 스크립트를 다시 컴파일할 때 private 필드도 직렬화해서 되살리는데,
        // 그러면 null 문자열이 ""가 되고, Enter Play Mode Options(도메인/씬 리로드 끔)에서는 그 값이 그대로 플레이 모드로 넘어갑니다.
        [NonSerialized] private bool _ownsConfig;
        [NonSerialized] private IHttpTransport _http;
        [NonSerialized] private LobbyClient _lobby;
        [NonSerialized] private string _lobbyKey;
        [NonSerialized] private string _loginKey;
        [NonSerialized] private string _deviceId;
        [NonSerialized] private string _displayName;

        [NonSerialized] private IRoomConnection _connection;
        [NonSerialized] private RoomConnection _serverConnection;
        [NonSerialized] private SteamRoomConnection _steamConnection;
        [NonSerialized] private NetworkSession _session;
        [NonSerialized] private CancellationTokenSource _startCts;
        [NonSerialized] private TaskCompletionSource<bool> _startCompletion;
        [NonSerialized] private double _startDeadline;
        [NonSerialized] private bool _starting;
        [NonSerialized] private bool _sessionStarted;
        [NonSerialized] private bool _inSessionUpdate;
        [NonSerialized] private bool _shutdownRequested;
        [NonSerialized] private SessionStopReason? _pendingStop;

        [NonSerialized] private bool _physicsActive;
        [NonSerialized] private SimulationMode _previousSimulationMode;

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
        private static void ResetStatics() => _instance = null;

        /// <summary>처음 만들어진 NetworkManager.</summary>
        public static NetworkManager Instance => _instance;

        public NetworkConfig Config
        {
            get => _config;
            set
            {
                if (value == null) throw new ArgumentNullException(nameof(value));
                if (_session != null || _starting) throw new InvalidOperationException("cannot change the config while a session is starting or running");
                if (_ownsConfig && _config != null && _config != value) DestroySafe(_config);
                _ownsConfig = false;
                _config = value;
            }
        }

        /// <summary>프리팹 ID 조회. 설정의 PrefabTable은 세션 시작 시 자동으로 추가됩니다.</summary>
        public NetworkPrefabRegistry Prefabs { get; } = new NetworkPrefabRegistry();

        /// <summary>REST 로비 클라이언트 (설정의 ServerUrl/HttpBackend로 만듦).</summary>
        public LobbyClient Lobby
        {
            get
            {
                string key = _config.ServerUrl + "|" + _config.HttpBackend;
                if (_lobby == null || _lobbyKey != key)
                {
                    DisposeHttp();
                    _http = _config.CreateHttpTransport();
                    _lobby = new LobbyClient(_config.ServerUrl, _http);
                    _lobbyKey = key;
                    _loginKey = null;
                }
                _lobby.RequestTimeout = TimeSpan.FromSeconds(Math.Max(1, _config.RequestTimeoutSeconds));
                return _lobby;
            }
        }

        public NetworkSession Session => _session;
        /// <summary>현재 룸 연결(운영 모드 공통: 룸 상태, 게임 링크). 세션이 없으면 null.</summary>
        public IRoomConnection Connection => _connection;

        /// <summary>Server 모드의 룸 연결(서버 제어 연결, 홀펀칭/Relay 링크). Steam 모드이거나 세션이 없으면 null.</summary>
        public RoomConnection ServerConnection => _serverConnection;

        /// <summary>Steam 모드의 룸 연결(Steam 로비, Steam Datagram Relay 링크). Server 모드이거나 세션이 없으면 null.</summary>
        public SteamRoomConnection SteamConnection => _steamConnection;
        public RoomView Room => _connection?.Room;
        public SessionState State => _session?.State ?? SessionState.Stopped;

        /// <summary>룸 참가 중(로그인, 연결, 핸드셰이크)인지.</summary>
        public bool IsStarting => _starting && !_sessionStarted;

        public bool IsRunning => _session != null && _sessionStarted && _session.IsRunning;
        public bool IsHost => _session != null && _sessionStarted && _session.IsHost;
        public bool IsClient => _session != null && _sessionStarted && !_session.IsHost;
        public PlayerRef LocalPlayer => _session?.LocalPlayer ?? PlayerRef.None;

        /// <summary>현재 시뮬레이션 Tick. 클라이언트는 예측 Tick입니다.</summary>
        public Tick Tick => _session?.Tick ?? Tick.None;

        /// <summary>
        /// 게임 일시정지(<see cref="NetworkSession.Paused"/>): Tick, 물리, 스냅샷, 보간이 멈춥니다. 세션마다 false로 시작하고,
        /// 모든 피어가 같이 켜고 꺼야 합니다. Unity 쪽 표현(Time.timeScale, 애니메이션)은 바꾸지 않습니다.
        /// </summary>
        public bool Paused
        {
            get => _session != null && _session.Paused;
            set { if (_session != null) _session.Paused = value; }
        }

        public float DeltaTime => (float)(_session?.DeltaTime ?? 1.0 / Math.Max(1, _config != null ? _config.TickRate : 30));

        /// <summary>예측 보정으로 과거 Tick을 다시 시뮬레이션하는 중인지.</summary>
        public bool IsResimulation => _session != null && _session.IsResimulation;

        public bool IsForward => !IsResimulation;

        /// <summary>현재 Tick과 다음 Tick 사이 진행률(0..1). 로컬 시뮬레이션 오브젝트의 렌더 보간에 씁니다.</summary>
        public float LocalAlpha => (float)(_session?.LocalAlpha ?? 0);

        /// <summary>세션에 있는 플레이어 (OnPlayerJoined를 받은 플레이어).</summary>
        public IReadOnlyCollection<PlayerRef> Players => _players;

        /// <summary>게스트 표시 이름. 비우면 설정의 DefaultDisplayName, 그것도 비면 서버가 이름을 붙입니다.</summary>
        public string DisplayName
        {
            get => !string.IsNullOrEmpty(_displayName) ? _displayName
                : _config != null && !string.IsNullOrEmpty(_config.DefaultDisplayName) ? _config.DefaultDisplayName : null;
            set => _displayName = value;
        }

        /// <summary>
        /// 게스트 계정을 식별하는 기기 ID. 기본값은 PlayerPrefs에 저장한 랜덤 값입니다. 에디터에서는 프로젝트 경로별로 따로 저장해서
        /// 복제한 프로젝트(Multiplayer Play Mode 등)가 서로 다른 계정을 씁니다. 데스크톱 빌드를 같은 기기에서 동시에 여러 개 띄우면
        /// 두 번째 인스턴스부터 인스턴스별 ID를 씁니다(<see cref="InstanceSlot"/>). 같은 계정이 같은 룸에 다시 들어오면 서버가 이전 연결을
        /// 끊기 때문입니다(<see cref="ShutdownReason.Replaced"/>).
        /// </summary>
        public string DeviceId
        {
            get => string.IsNullOrEmpty(_deviceId) ? _deviceId = LoadOrCreateDeviceId() : _deviceId;
            set
            {
                if (value != null && (value.Length < 16 || value.Length > 128)) throw new ArgumentException("device id must be 16-128 characters");
                _deviceId = value;
                _loginKey = null;
            }
        }

        // ---- 콜백 ----

        public void AddCallbacks(INetworkCallbacks callbacks)
        {
            if (callbacks == null || _callbacks.Contains(callbacks)) return;
            _callbacks.Add(callbacks);
            _callbackCache = null;
        }

        public void RemoveCallbacks(INetworkCallbacks callbacks)
        {
            if (callbacks != null && _callbacks.Remove(callbacks)) _callbackCache = null;
        }

        private INetworkCallbacks[] Callbacks => _callbackCache ??= _callbacks.ToArray();

        // ---- 로비 ----

        /// <summary>
        /// 게스트로 로그인합니다. 룸 API는 로그인이 안 돼 있으면 자동으로 로그인합니다.
        /// Steam 모드에서는 Steam 계정이 곧 신원이라 서버에 로그인하지 않고, Steam을 쓸 수 있는지만 확인합니다.
        /// </summary>
        public async Task<AuthSession> LoginAsync(CancellationToken cancellationToken = default)
        {
            if (IsSteamMode) return SteamLogin();
            string deviceId = DeviceId, displayName = DisplayName;
            var session = await Lobby.LoginGuestAsync(_config.AppKey, deviceId, displayName, cancellationToken);
            _loginKey = deviceId + "|" + displayName;
            return session;
        }

        public async Task<RoomListPage> ListRoomsAsync(RoomListQuery query = null, CancellationToken cancellationToken = default)
        {
            if (IsSteamMode) return await SteamLobby.ListRoomsAsync(query, cancellationToken);
            await EnsureLoggedInAsync(cancellationToken);
            return await Lobby.ListRoomsAsync(query, cancellationToken);
        }

        /// <summary>룸을 만들고 호스트로 세션을 시작합니다. 세션이 돌기 시작하면 완료됩니다.</summary>
        public Task CreateRoomAsync(CreateRoomOptions options = null, CancellationToken cancellationToken = default) =>
            IsSteamMode
                ? StartWithSteamAsync((lobby, ct) => lobby.CreateRoomAsync(options, ct), cancellationToken)
                : StartWithTicketAsync(ct => Lobby.CreateRoomAsync(options, ct), cancellationToken, login: true);

        /// <summary>
        /// 룸 코드로 참가합니다. 호스트와 핸드셰이크가 끝나면 완료됩니다.
        /// Steam 모드는 룸 비밀번호를 지원하지 않습니다(password를 주면 invalid_request).
        /// </summary>
        public Task JoinRoomAsync(string code, string password = null, CancellationToken cancellationToken = default)
        {
            if (string.IsNullOrWhiteSpace(code)) throw new ArgumentException("room code is required", nameof(code));
            if (IsSteamMode)
                return StartWithSteamAsync((lobby, ct) =>
                {
                    if (!string.IsNullOrEmpty(password))
                        throw new LobbyException(400, "invalid_request", "room passwords are not supported in Steam mode");
                    return lobby.JoinByCodeAsync(code.Trim(), ct);
                }, cancellationToken);
            return StartWithTicketAsync(ct => Lobby.JoinByCodeAsync(code.Trim(), password, ct), cancellationToken, login: true);
        }

        /// <summary>조건에 맞는 공개 룸에 참가합니다(없으면 CreateIfNone으로 만들고 호스트가 됨).</summary>
        public Task QuickJoinAsync(QuickJoinOptions options = null, CancellationToken cancellationToken = default) =>
            IsSteamMode
                ? StartWithSteamAsync((lobby, ct) => lobby.QuickJoinAsync(options, ct), cancellationToken)
                : StartWithTicketAsync(ct => Lobby.QuickJoinAsync(options, ct), cancellationToken, login: true);

        /// <summary>이미 받은 참가 티켓으로 세션을 시작합니다(직접 LobbyClient를 쓸 때). Server 모드 전용입니다.</summary>
        public Task StartAsync(JoinTicketInfo ticket, CancellationToken cancellationToken = default)
        {
            if (ticket == null) throw new ArgumentNullException(nameof(ticket));
            if (IsSteamMode) throw new InvalidOperationException("server join tickets cannot be used in Steam mode; use StartAsync(SteamRoomTicket)");
            return StartWithTicketAsync(_ => Task.FromResult(ticket), cancellationToken, login: false);
        }

        private async Task EnsureLoggedInAsync(CancellationToken cancellationToken)
        {
            if (Lobby.IsLoggedIn && _loginKey == DeviceId + "|" + DisplayName) return;
            await LoginAsync(cancellationToken);
        }

        private Task StartWithTicketAsync(Func<CancellationToken, Task<JoinTicketInfo>> getTicket, CancellationToken cancellationToken, bool login) =>
            RunStartAsync(async ct =>
            {
                if (login) await EnsureLoggedInAsync(ct);
                var ticket = await getTicket(ct);
                ct.ThrowIfCancellationRequested();
                await ConnectAsync(() =>
                {
                    _serverConnection = new RoomConnection(_config.CreateTransportSettings(), _config.CreateLinkSettings());
                    return _serverConnection;
                }, () => _serverConnection.Join(ticket), "could not open the UDP connection", ct);
            }, cancellationToken);

        /// <summary>로그인/룸 요청/연결을 하나의 "참가 중" 구간으로 묶습니다(취소, OnConnectFailed, IsStarting).</summary>
        private async Task RunStartAsync(Func<CancellationToken, Task> start, CancellationToken cancellationToken)
        {
            if (_starting || _session != null) throw new InvalidOperationException("a session is already starting or running; call Shutdown first");
            _starting = true;
            _startCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            var ct = _startCts.Token;
            try
            {
                await start(ct);
            }
            catch (OperationCanceledException)
            {
                throw;
            }
            catch (Exception ex)
            {
                DispatchConnectFailed(ex);
                throw;
            }
            finally
            {
                _starting = false;
                _startCts?.Dispose();
                _startCts = null;
            }
        }

        private async Task ConnectAsync(Func<IRoomConnection> create, Action join, string failure, CancellationToken ct)
        {
            ApplyRuntimeSettings();
            _connection = create();
            _session = new NetworkSession(_connection, _config.CreateSessionSettings());
            Subscribe();
            var completion = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
            _startCompletion = completion;
            _startDeadline = Time.realtimeSinceStartupAsDouble + Math.Max(1, _config.ConnectTimeoutSeconds);
            try
            {
                join();
            }
            catch (Exception ex)
            {
                _startCompletion = null;
                CleanupSession();
                throw new NetworkConnectException(failure + ": " + ex.Message, DisconnectCode.None, ex);
            }

            using (ct.Register(() => completion.TrySetCanceled(), useSynchronizationContext: true))
            {
                try
                {
                    await completion.Task;
                }
                catch
                {
                    // 취소: 아직 정리되지 않았으면 여기서 정리합니다(실패/타임아웃은 Update에서 이미 정리됨).
                    if (_startCompletion == completion)
                    {
                        _startCompletion = null;
                        if (!_sessionStarted) CleanupSession();
                    }
                    throw;
                }
            }
            if (_startCompletion == completion) _startCompletion = null;
        }

        /// <summary>
        /// 룸을 떠나고 세션을 정리합니다. 스폰된 네트워크 오브젝트는 모두 제거됩니다. 참가 중이면 참가를 취소합니다.
        /// 콜백이나 FixedUpdateNetwork 안에서 호출하면 이번 프레임 네트워크 처리가 끝난 뒤 정리합니다.
        /// </summary>
        public void Shutdown()
        {
            if (_inSessionUpdate)
            {
                _shutdownRequested = true;
                return;
            }
            try
            {
                _startCts?.Cancel();
            }
            catch (ObjectDisposedException)
            {
            }
            if (_session == null) return;

            bool started = _sessionStarted;
            var completion = _startCompletion;
            _startCompletion = null;
            try
            {
                _connection.Leave();
            }
            catch (Exception ex)
            {
                Debug.LogException(ex, this);
            }
            CleanupSession();
            if (!started) completion?.TrySetCanceled();
            else Dispatch((cb, runner, reason) => cb.OnShutdown(runner, reason), ShutdownReason.Requested);
        }

        // ---- 룸 제어 ----

        /// <summary>호스트: 룸 공개/참가 허용/메타데이터를 바꿉니다.</summary>
        public void SetRoomProperties(bool? isOpen = null, bool? isVisible = null, Dictionary<string, string> metadata = null)
        {
            RequireSession();
            _connection.Control.SetRoomProperties(isOpen, isVisible, metadata);
        }

        /// <summary>호스트: 플레이어를 강퇴합니다.</summary>
        public void Kick(PlayerRef player)
        {
            RequireSession();
            _connection.Control.Kick(player);
        }

        public string GetPlayerName(PlayerRef player)
        {
            var room = Room;
            return room != null && room.TryGetMember(player, out var member) ? member.DisplayName : null;
        }

        // ---- Unity 생명주기 ----

        private void Awake()
        {
            if (_instance == null) _instance = this;
            if (_config == null) _config = Resources.Load<NetworkConfig>(NetworkConfig.ResourcesPath);
            if (_config == null)
            {
                _config = NetworkConfig.CreateDefault();
                _ownsConfig = true;
            }
            foreach (var callbacks in GetComponents<INetworkCallbacks>()) AddCallbacks(callbacks);
            if (_dontDestroyOnLoad && Application.isPlaying && transform.parent == null) DontDestroyOnLoad(gameObject);
        }

        private void Update()
        {
            UpdateSteam();
            var session = _session;
            if (session == null) return;
            _inSessionUpdate = true;
            try
            {
                session.Update();
            }
            catch (Exception ex)
            {
                Debug.LogException(ex, this);
            }
            finally
            {
                _inSessionUpdate = false;
            }

            if (_pendingStop.HasValue)
            {
                var reason = _pendingStop.Value;
                _pendingStop = null;
                HandleSessionStopped(reason);
                return;
            }
            if (_shutdownRequested)
            {
                _shutdownRequested = false;
                Shutdown();
                return;
            }
            if (!_sessionStarted && _startCompletion != null && Time.realtimeSinceStartupAsDouble > _startDeadline)
            {
                var state = session.State;
                var completion = _startCompletion;
                _startCompletion = null;
                CleanupSession();
                completion.TrySetException(new NetworkConnectException($"timed out while joining the room (state: {state})"));
            }
        }

        private void LateUpdate() => RenderObjects();

        private void OnApplicationQuit() => Shutdown();

        private void OnDestroy()
        {
            _inSessionUpdate = false;
            Shutdown();
            ReleaseSteam();
            DisposeHttp();
            RestorePhysics();
            if (_ownsConfig && _config != null) DestroySafe(_config);
            if (_instance == this) _instance = null;
        }

        // ---- 세션 이벤트 ----

        private void Subscribe()
        {
            _session.Objects.Spawner = this;
            _session.Simulation = this;
            _session.RpcHandler = this;
            _session.Started += OnSessionStarted;
            _session.Stopped += OnSessionStopped;
            _session.HostMigrationCompleted += OnHostMigrationCompleted;
            _session.Objects.Spawned += OnEntrySpawned;
            _session.Objects.Despawned += OnEntryDespawned;
            _session.Objects.MetaChanged += OnEntryMetaChanged;
            _connection.Control.MemberJoined += OnMemberJoined;
            _connection.Control.MemberLeft += OnMemberLeft;
            SubscribeScenes();
        }

        private void Unsubscribe()
        {
            _session.Objects.Spawner = null;
            _session.Simulation = null;
            _session.RpcHandler = null;
            _session.Started -= OnSessionStarted;
            _session.Stopped -= OnSessionStopped;
            _session.HostMigrationCompleted -= OnHostMigrationCompleted;
            _session.Objects.Spawned -= OnEntrySpawned;
            _session.Objects.Despawned -= OnEntryDespawned;
            _session.Objects.MetaChanged -= OnEntryMetaChanged;
            _connection.Control.MemberJoined -= OnMemberJoined;
            _connection.Control.MemberLeft -= OnMemberLeft;
            UnsubscribeScenes();
        }

        private void OnSessionStarted()
        {
            _sessionStarted = true;
            EnablePhysics();
            if (_session.IsHost) StartHostScene(); // 클라이언트는 SessionInfo의 씬으로 SceneLoadRequested를 받습니다.
            _startCompletion?.TrySetResult(true);
            Dispatch((cb, runner, _) => cb.OnSessionStarted(runner), 0);
            // 세션 시작 시점에 룸에 있는 멤버(자신 포함)를 알립니다.
            var room = Room;
            if (room == null) return;
            _playerBuffer.Clear();
            foreach (var player in room.Members.Keys) _playerBuffer.Add(player);
            foreach (var player in _playerBuffer) AnnouncePlayer(player);
        }

        private void OnSessionStopped(SessionStopReason reason)
        {
            // LiteNetLib 이벤트 처리 도중이므로 소켓 정리는 session.Update가 끝난 뒤에 합니다.
            if (_inSessionUpdate) _pendingStop = reason;
            else HandleSessionStopped(reason);
        }

        private void HandleSessionStopped(SessionStopReason reason)
        {
            if (_session == null) return;
            var code = _connection.Control.LastDisconnectCode;
            if (!_sessionStarted)
            {
                var completion = _startCompletion;
                _startCompletion = null;
                CleanupSession();
                completion?.TrySetException(new NetworkConnectException(DescribeConnectFailure(code), code));
                return;
            }
            ShutdownReason shutdownReason;
            if (reason == SessionStopReason.MigrationFailed) shutdownReason = ShutdownReason.MigrationFailed;
            else if (code == DisconnectCode.Kicked) shutdownReason = ShutdownReason.Kicked;
            else if (code == DisconnectCode.ServerShutdown) shutdownReason = ShutdownReason.ServerShutdown;
            else if (code == DisconnectCode.Replaced) shutdownReason = ShutdownReason.Replaced;
            else shutdownReason = ShutdownReason.Disconnected;
            CleanupSession();
            Dispatch((cb, runner, r) => cb.OnShutdown(runner, r), shutdownReason);
        }

        private static string DescribeConnectFailure(DisconnectCode code)
        {
            switch (code)
            {
                case DisconnectCode.InvalidTicket: return "the join ticket was rejected or expired";
                case DisconnectCode.RoomFull: return "the room is full";
                case DisconnectCode.RoomClosed: return "the room is closed";
                case DisconnectCode.ProtocolMismatch: return "client and server protocol versions differ";
                case DisconnectCode.Kicked: return "kicked from the room";
                case DisconnectCode.Replaced: return "another connection of the same account joined this room";
                case DisconnectCode.None: return "the connection to the room was lost";
                default: return "the server closed the connection (" + code + ")";
            }
        }

        private void OnHostMigrationCompleted(bool becameHost)
        {
            // 새 호스트: Core가 예측을 끄고 호스트 권한 오브젝트를 넘겨받았습니다. 프록시였던 Rigidbody는 다음 Tick부터
            // 물리로 움직이고(NetworkRigidbody), NetworkTransform은 마지막 권위 상태에서 시뮬레이션을 이어갑니다.
            OnObjectsAfterMigration();
            if (becameHost) P2PLog.Info($"became the host at {_session.Tick} with {_ordered.Count} objects");
            Dispatch((cb, runner, host) => cb.OnHostMigrated(runner, host), becameHost);
        }

        private void OnMemberJoined(MemberInfo member)
        {
            if (_sessionStarted) AnnouncePlayer(member.Player);
        }

        private void OnMemberLeft(PlayerRef player, LeaveReason reason)
        {
            if (_players.Remove(player)) Dispatch((cb, runner, p) => cb.OnPlayerLeft(runner, p), player);
        }

        private void AnnouncePlayer(PlayerRef player)
        {
            if (player.IsValid && _players.Add(player)) Dispatch((cb, runner, p) => cb.OnPlayerJoined(runner, p), player);
        }

        private void DispatchConnectFailed(Exception error) => Dispatch((cb, runner, e) => cb.OnConnectFailed(runner, e), error);

        /// <summary>콜백 호출. 한 콜백의 예외가 다른 콜백과 네트워크 루프를 막지 않게 합니다.</summary>
        private void Dispatch<T>(Action<INetworkCallbacks, NetworkManager, T> action, T arg)
        {
            var callbacks = Callbacks;
            for (int i = 0; i < callbacks.Length; i++)
            {
                var callback = callbacks[i];
                if (!IsAlive(callback)) continue;
                try
                {
                    action(callback, this, arg);
                }
                catch (Exception ex)
                {
                    Debug.LogException(ex, callback as UnityEngine.Object);
                }
            }
        }

        private static bool IsAlive(INetworkCallbacks callback) => !(callback is UnityEngine.Object unityObject) || unityObject != null;

        // ---- 정리 ----

        private void CleanupSession()
        {
            if (_session == null) return;
            var session = _session;
            var connection = _connection;
            Unsubscribe();
            DestroyAllObjects();
            try
            {
                session.Dispose();
            }
            catch (Exception ex)
            {
                Debug.LogException(ex, this);
            }
            try
            {
                connection.Dispose();
            }
            catch (Exception ex)
            {
                Debug.LogException(ex, this);
            }
            _session = null;
            _connection = null;
            _serverConnection = null;
            _steamConnection = null;
            _sessionStarted = false;
            _pendingStop = null;
            _shutdownRequested = false;
            _players.Clear();
            ResetSceneState();
            RestorePhysics();
        }

        private void DisposeHttp()
        {
            (_http as IDisposable)?.Dispose();
            _http = null;
            _lobby = null;
            _lobbyKey = null;
            _loginKey = null;
        }

        private void RequireSession()
        {
            if (_session == null || !_sessionStarted) throw new InvalidOperationException("no running session");
        }

        // ---- 설정 적용 ----

        private void ApplyRuntimeSettings()
        {
            P2PLog.MinLevel = _config.LogLevel;
            P2PLog.Sink = UnityLogSink;
            if (_config.RunInBackground) Application.runInBackground = true;
            Prefabs.AddTable(_config.PrefabTable);
        }

        private static void UnityLogSink(P2PLogLevel level, string message)
        {
            switch (level)
            {
                case P2PLogLevel.Error:
                    Debug.LogError("[P2PNet] " + message);
                    break;
                case P2PLogLevel.Warning:
                    Debug.LogWarning("[P2PNet] " + message);
                    break;
                default:
                    Debug.Log("[P2PNet] " + message);
                    break;
            }
        }

        private void EnablePhysics()
        {
            if (_physicsActive || !_config.SimulatePhysics) return;
            _previousSimulationMode = Physics.simulationMode;
            Physics.simulationMode = SimulationMode.Script;
            _physicsActive = true;
        }

        private void RestorePhysics()
        {
            if (!_physicsActive) return;
            Physics.simulationMode = _previousSimulationMode;
            _physicsActive = false;
        }

        private static string LoadOrCreateDeviceId()
        {
            string key = DeviceIdPrefsKey;
            // 런타임 판정입니다(#if 대신): 컴파일된 DLL 하나를 에디터와 모든 플레이어에서 같이 씁니다.
            if (Application.isEditor)
            {
                // 같은 기기의 여러 에디터(복제 프로젝트)가 서로 다른 게스트 계정을 쓰도록 프로젝트 경로별로 저장합니다.
                // (한 프로젝트는 에디터 하나만 열 수 있으므로 인스턴스 슬롯은 필요 없습니다.)
                key += "." + StableHash(Application.dataPath).ToString("x8");
            }
            else if (IsDesktopPlayer(Application.platform))
            {
                // 같은 빌드를 동시에 여러 개 띄우면 PlayerPrefs를 같이 쓰므로, 두 번째 인스턴스부터는 슬롯별 기기 ID를 씁니다.
                // 첫 인스턴스(슬롯 0)는 예전과 같은 키라 기존 게스트 계정이 유지됩니다.
                int slot = InstanceSlot.Current;
                if (slot >= InstanceSlot.MaxSlots)
                {
                    Debug.LogWarning($"[P2PNet] {InstanceSlot.MaxSlots}+ instances are running; this one uses a temporary guest identity");
                    return DeviceIdentity.NewDeviceId();
                }
                if (slot > 0)
                {
                    key += "." + slot;
                    Debug.Log($"[P2PNet] another instance of this app is running; using guest identity slot {slot}");
                }
            }
            string id = PlayerPrefs.GetString(key, string.Empty);
            if (id.Length < 16 || id.Length > 128)
            {
                id = DeviceIdentity.NewDeviceId();
                PlayerPrefs.SetString(key, id);
                PlayerPrefs.Save();
            }
            return id;
        }

        /// <summary>UNITY_STANDALONE에 해당하는 플레이어(Windows, macOS, Linux).</summary>
        private static bool IsDesktopPlayer(RuntimePlatform platform) =>
            platform == RuntimePlatform.WindowsPlayer || platform == RuntimePlatform.OSXPlayer || platform == RuntimePlatform.LinuxPlayer;

        private static uint StableHash(string value)
        {
            uint hash = 2166136261;
            foreach (char c in value)
            {
                hash ^= c;
                hash *= 16777619;
            }
            return hash;
        }

        private static void DestroySafe(UnityEngine.Object target)
        {
            if (Application.isPlaying) Destroy(target);
            else DestroyImmediate(target);
        }
    }
}
