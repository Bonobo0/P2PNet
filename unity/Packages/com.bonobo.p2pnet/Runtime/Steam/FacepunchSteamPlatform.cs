using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Threading.Tasks;
using Steamworks;
using Steamworks.Data;
using UnityEngine;

namespace P2PNet
{
    /// <summary>
    /// Facepunch.Steamworks로 구현한 <see cref="ISteamPlatform"/>.
    /// 로비는 ISteamMatchmaking, 게임 데이터는 ISteamNetworkingSockets의 Steam Datagram Relay 연결을 씁니다.
    ///
    /// - 이 어셈블리(P2PNet.Steam)는 P2PNET_FACEPUNCH 심볼이 있을 때만 컴파일됩니다. P2PNet 에디터 스크립트가
    ///   프로젝트에 Facepunch.Steamworks DLL이 있으면 Standalone 빌드 대상에 이 심볼을 넣습니다.
    ///   로드되면 <see cref="NetworkManager.SteamPlatformFactory"/>에 자신을 등록합니다.
    /// - 게임이 이미 Steam을 초기화했으면(SteamClient.Init) 그대로 쓰고, 종료할 때 Steam을 내리지 않습니다.
    ///   초기화돼 있지 않으면 여기서 SteamClient.Init(앱 ID, 콜백 수동 처리)을 하고, 앱이 끝날 때(에디터는 플레이 모드를 나갈 때) Shutdown합니다.
    ///   앱 ID는 <see cref="AppId"/>, <see cref="NetworkConfig.SteamAppId"/>, steam_appid.txt 순서로 찾습니다.
    /// - 프로세스에 하나만 둡니다(<see cref="Shared"/>). 모든 호출은 메인 스레드에서 합니다.
    /// - Facepunch의 이벤트와 비동기 결과는 큐에 모았다가 <see cref="Poll"/> 안에서 넘깁니다(게임이 비동기 콜백으로 초기화했어도 같음).
    ///
    /// 게임 데이터: 피어마다 채널(가상 포트)별로 연결 하나를 둡니다. 처음 보낼 때 상대의 릴레이 소켓에 연결하고,
    /// 들어오는 연결은 <see cref="SessionRequested"/>로 알려서 <see cref="AcceptSession"/>으로 받습니다.
    /// 양쪽이 동시에 연결하면 SteamID가 작은 쪽이 연 연결을 남깁니다. 메시지 앞에 1바이트(비트 0: reliable)를 붙입니다.
    /// </summary>
    public sealed class FacepunchSteamPlatform : ISteamPlatform, IDisposable
    {
        private const double InitRetrySeconds = 2;
        private const double FriendLobbyTimeoutSeconds = 5;
        private const double InboundAcceptSeconds = 15;
        private const int MaxReceiveBytes = 64 * 1024;
        private const int MaxPending = 256;
        private const byte FlagReliable = 1;

        private static FacepunchSteamPlatform _shared;

        /// <summary>프로세스 공용 인스턴스. 처음 쓸 때 만듭니다.</summary>
        public static FacepunchSteamPlatform Shared => _shared ??= new FacepunchSteamPlatform();

        /// <summary>
        /// Steam 앱 ID. 0이면 <see cref="NetworkConfig.SteamAppId"/>, 그것도 0이면 실행 폴더(에디터는 프로젝트 폴더)의 steam_appid.txt를 씁니다.
        /// 게임이 Steam을 먼저 초기화했으면 쓰지 않습니다.
        /// </summary>
        public static uint AppId;

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
        private static void Register()
        {
            // Domain Reload가 꺼진 에디터: 이전 플레이의 인스턴스가 남아 있으면 정리합니다.
            _shared?.Dispose();
            _shared = null;
            AppId = 0;
            NetworkManager.SteamPlatformFactory = () => Shared;
            Application.quitting -= OnQuitting;
            Application.quitting += OnQuitting;
        }

        private static void OnQuitting()
        {
            _shared?.Dispose();
            _shared = null;
        }

        // Facepunch 이벤트/비동기 결과 큐. 게임이 비동기 콜백으로 Steam을 초기화했으면 다른 스레드에서 들어올 수 있습니다.
        private readonly object _queueLock = new object();
        private readonly List<Action> _queue = new List<Action>();
        private readonly List<Action> _queueBuffer = new List<Action>();

        private readonly Queue<KeyValuePair<SteamLobbyQuery, Action<SteamLobbyResult, IReadOnlyList<ulong>>>> _searches =
            new Queue<KeyValuePair<SteamLobbyQuery, Action<SteamLobbyResult, IReadOnlyList<ulong>>>>();
        private readonly HashSet<ulong> _joinedLobbies = new HashSet<ulong>();
        private readonly List<FriendLobbyRequest> _friendRequests = new List<FriendLobbyRequest>();

        // P2P 연결
        private readonly Dictionary<int, SocketManager> _listeners = new Dictionary<int, SocketManager>();
        private readonly Dictionary<PeerKey, Peer> _peers = new Dictionary<PeerKey, Peer>();
        private readonly Dictionary<uint, Peer> _byConnection = new Dictionary<uint, Peer>();
        private readonly List<Peer> _peerBuffer = new List<Peer>();
        private SteamMessageHandler _handler;
        private int _receiveChannel;
        private byte[] _sendBuffer = new byte[2048];
        private byte[] _receiveBuffer = new byte[2048];

        private bool _ready;
        private bool _ownsSteam;
        private bool _disposed;
        private bool _initFailureLogged;
        private double _nextInitAttempt;
        private bool _searching;
        private bool _receiving;
        private bool _subscribed;
        private ulong _localId;

        private FacepunchSteamPlatform()
        {
        }

        public event Action<ulong> LobbyDataChanged;
        public event Action<ulong, ulong, SteamMemberChange> LobbyMemberChanged;
        public event Action<ulong> LobbyJoinRequested;
        public event Action<ulong> LobbyConnectionLost;
        public event Action<ulong> SessionRequested;
        public event Action<ulong> SessionFailed;

        /// <summary>이 인스턴스가 SteamClient.Init을 했는지(게임이 먼저 초기화했으면 false).</summary>
        public bool OwnsSteam => _ownsSteam;

        /// <summary>Steam을 쓸 수 있는지. 아직 초기화하지 못했으면 몇 초 간격으로 다시 시도합니다(Steam을 나중에 켠 경우).</summary>
        public bool IsAvailable
        {
            get
            {
                if (!_ready && !_disposed) TryInitialize();
                return _ready;
            }
        }

        public ulong LocalId => IsAvailable ? _localId : 0;

        public string LocalName => IsAvailable ? SteamClient.Name ?? string.Empty : string.Empty;

        private void TryInitialize()
        {
            double now = Time.realtimeSinceStartupAsDouble;
            if (now < _nextInitAttempt) return;
            _nextInitAttempt = now + InitRetrySeconds;
            try
            {
                if (SteamClient.IsValid)
                {
                    _ownsSteam = false; // 게임이 이미 초기화했습니다.
                }
                else
                {
                    uint appId = ResolveAppId();
                    if (appId == 0)
                    {
                        LogInitFailure("[P2PNet] Steam could not be initialized: no Steam app ID. Set NetworkConfig.SteamAppId, " +
                                       "FacepunchSteamPlatform.AppId, or put steam_appid.txt in the project/game folder.");
                        return;
                    }
                    SteamClient.Init(appId, false); // 콜백은 Poll에서 처리합니다.
                    _ownsSteam = true;
                }
            }
            catch (DllNotFoundException ex)
            {
                LogInitFailure("[P2PNet] The Steam native library could not be loaded: " + ex.Message, error: true);
                return;
            }
            catch (Exception ex)
            {
                LogInitFailure("[P2PNet] Steam could not be initialized: " + ex.Message +
                               ". Is the Steam client running and logged in?");
                return;
            }

            _localId = SteamClient.SteamId.Value;
            Subscribe();
            // 릴레이 네트워크 접속을 미리 시작해서 첫 연결이 빨리 맺어지게 합니다.
            SteamNetworkingUtils.InitRelayNetworkAccess();
            _ready = true;
            _initFailureLogged = false;
            Debug.Log($"[P2PNet] Steam ready: {SteamClient.Name} ({_localId}), app {SteamClient.AppId.Value}" +
                      (_ownsSteam ? string.Empty : " (initialized by the game)"));
        }

        private void LogInitFailure(string message, bool error = false)
        {
            if (_initFailureLogged) return;
            _initFailureLogged = true;
            if (error) Debug.LogError(message);
            else Debug.LogWarning(message);
        }

        private static uint ResolveAppId()
        {
            if (AppId != 0) return AppId;
            var config = NetworkManager.Instance != null ? NetworkManager.Instance.Config : null;
            if (config != null && config.SteamAppId != 0) return config.SteamAppId;
            return ReadAppIdFile(Path.Combine(Directory.GetCurrentDirectory(), "steam_appid.txt"));
        }

        internal static uint ReadAppIdFile(string path)
        {
            try
            {
                if (!File.Exists(path)) return 0;
                string text = File.ReadAllText(path).Trim();
                return uint.TryParse(text, NumberStyles.None, CultureInfo.InvariantCulture, out uint id) ? id : 0;
            }
            catch (Exception)
            {
                return 0;
            }
        }

        private void Subscribe()
        {
            if (_subscribed) return;
            _subscribed = true;
            SteamMatchmaking.OnLobbyDataChanged += OnLobbyData;
            SteamMatchmaking.OnLobbyMemberDataChanged += OnLobbyMemberData;
            SteamMatchmaking.OnLobbyMemberJoined += OnMemberJoined;
            SteamMatchmaking.OnLobbyMemberLeave += OnMemberLeft;
            SteamMatchmaking.OnLobbyMemberDisconnected += OnMemberDisconnected;
            SteamMatchmaking.OnLobbyMemberKicked += OnMemberKicked;
            SteamMatchmaking.OnLobbyMemberBanned += OnMemberKicked;
            SteamFriends.OnGameLobbyJoinRequested += OnJoinRequested;
            SteamUser.OnSteamServersDisconnected += OnServersDisconnected;
        }

        private void Unsubscribe()
        {
            if (!_subscribed) return;
            _subscribed = false;
            SteamMatchmaking.OnLobbyDataChanged -= OnLobbyData;
            SteamMatchmaking.OnLobbyMemberDataChanged -= OnLobbyMemberData;
            SteamMatchmaking.OnLobbyMemberJoined -= OnMemberJoined;
            SteamMatchmaking.OnLobbyMemberLeave -= OnMemberLeft;
            SteamMatchmaking.OnLobbyMemberDisconnected -= OnMemberDisconnected;
            SteamMatchmaking.OnLobbyMemberKicked -= OnMemberKicked;
            SteamMatchmaking.OnLobbyMemberBanned -= OnMemberKicked;
            SteamFriends.OnGameLobbyJoinRequested -= OnJoinRequested;
            SteamUser.OnSteamServersDisconnected -= OnServersDisconnected;
        }

        public void Dispose()
        {
            if (_disposed) return;
            _disposed = true;
            if (_ready)
            {
                foreach (var peer in new List<Peer>(_peers.Values)) ClosePeer(peer);
                foreach (var listener in _listeners.Values)
                {
                    try
                    {
                        listener.Close();
                    }
                    catch (Exception ex)
                    {
                        Debug.LogException(ex);
                    }
                }
            }
            _listeners.Clear();
            _peers.Clear();
            _byConnection.Clear();
            Unsubscribe();
            lock (_queueLock) _queue.Clear();
            _searches.Clear();
            _friendRequests.Clear();
            _joinedLobbies.Clear();
            if (_ready && _ownsSteam)
            {
                try
                {
                    SteamClient.Shutdown();
                }
                catch (Exception ex)
                {
                    Debug.LogException(ex);
                }
            }
            _ready = false;
        }

        public void Poll()
        {
            if (!_ready) return;
            try
            {
                SteamClient.RunCallbacks();
            }
            catch (Exception ex)
            {
                Debug.LogException(ex);
            }
            DrainQueue();
            UpdateFriendRequests();
            ExpireInbound();
        }

        /// <summary>콜백은 Poll 안에서만 부릅니다. 바로 실패한 요청의 결과와 Facepunch 이벤트도 큐를 거칩니다.</summary>
        private void Enqueue(Action action)
        {
            lock (_queueLock) _queue.Add(action);
        }

        private void DrainQueue()
        {
            // 처리 중에 새로 들어온 것은 다음 Poll에서 처리합니다.
            lock (_queueLock)
            {
                if (_queue.Count == 0) return;
                _queueBuffer.Clear();
                _queueBuffer.AddRange(_queue);
                _queue.Clear();
            }
            foreach (var action in _queueBuffer)
            {
                if (_disposed) break;
                Invoke(action);
            }
            _queueBuffer.Clear();
        }

        private static void Invoke(Action action)
        {
            try
            {
                action();
            }
            catch (Exception ex)
            {
                Debug.LogException(ex);
            }
        }

        /// <summary>Facepunch 비동기 호출의 결과를 큐로 넘깁니다(완료한 스레드에서 바로).</summary>
        private void Complete<T>(Task<T> task, Action<T, Exception> done)
        {
            task.ContinueWith(t =>
            {
                if (t.IsFaulted) Enqueue(() => done(default, t.Exception?.GetBaseException()));
                else if (t.IsCanceled) Enqueue(() => done(default, new TaskCanceledException()));
                else
                {
                    var result = t.Result;
                    Enqueue(() => done(result, null));
                }
            }, TaskContinuationOptions.ExecuteSynchronously);
        }

        // ---- 로비 ----

        public void CreateLobby(SteamLobbyType type, int maxMembers, Action<SteamLobbyResult, ulong> done)
        {
            if (!IsAvailable)
            {
                Enqueue(() => done(SteamLobbyResult.NoConnection, 0));
                return;
            }
            Complete(SteamMatchmaking.CreateLobbyAsync(maxMembers), (lobby, error) =>
            {
                if (error != null) Debug.LogException(error);
                if (!lobby.HasValue)
                {
                    done(SteamLobbyResult.Error, 0);
                    return;
                }
                // Facepunch는 보이지 않는 로비로 만듭니다. 요청한 종류로 바꿉니다.
                var created = lobby.Value;
                ApplyType(created, type);
                _joinedLobbies.Add(created.Id.Value);
                done(SteamLobbyResult.Ok, created.Id.Value);
            });
        }

        public void JoinLobby(ulong lobby, Action<SteamLobbyResult> done)
        {
            if (!IsAvailable)
            {
                Enqueue(() => done(SteamLobbyResult.NoConnection));
                return;
            }
            Complete(new Lobby(lobby).Join(), (enter, error) =>
            {
                if (error != null)
                {
                    Debug.LogException(error);
                    done(SteamLobbyResult.Error);
                    return;
                }
                var result = FromEnter(enter);
                if (result == SteamLobbyResult.Ok) _joinedLobbies.Add(lobby);
                done(result);
            });
        }

        public void LeaveLobby(ulong lobby)
        {
            _joinedLobbies.Remove(lobby);
            if (_ready && lobby != 0) new Lobby(lobby).Leave();
        }

        public void RequestLobbyList(SteamLobbyQuery query, Action<SteamLobbyResult, IReadOnlyList<ulong>> done)
        {
            if (!IsAvailable)
            {
                Enqueue(() => done(SteamLobbyResult.NoConnection, Array.Empty<ulong>()));
                return;
            }
            // Steam은 한 번에 검색 하나만 처리합니다(새 검색이 이전 검색을 취소함). 차례대로 보냅니다.
            _searches.Enqueue(new KeyValuePair<SteamLobbyQuery, Action<SteamLobbyResult, IReadOnlyList<ulong>>>(query, done));
            StartNextSearch();
        }

        private void StartNextSearch()
        {
            if (_searching || _searches.Count == 0 || !_ready) return;
            var next = _searches.Dequeue();
            var query = next.Key;
            var done = next.Value;
            var request = SteamMatchmaking.LobbyList.WithMaxResults(Math.Max(1, query.MaxResults));
            foreach (var filter in query.Filters) request = request.WithKeyValue(filter.Key, filter.Value);
            switch (query.Distance)
            {
                case SteamLobbyDistance.Close: request = request.FilterDistanceClose(); break;
                case SteamLobbyDistance.Far: request = request.FilterDistanceFar(); break;
                case SteamLobbyDistance.Worldwide: request = request.FilterDistanceWorldwide(); break;
            }
            _searching = true;
            Task<Lobby[]> task;
            try
            {
                task = request.RequestAsync();
            }
            catch (Exception ex)
            {
                _searching = false;
                Debug.LogException(ex);
                Enqueue(() => done(SteamLobbyResult.Error, Array.Empty<ulong>()));
                Enqueue(StartNextSearch);
                return;
            }
            Complete(task, (found, error) =>
            {
                _searching = false;
                try
                {
                    if (error != null)
                    {
                        Debug.LogException(error);
                        done(SteamLobbyResult.Error, Array.Empty<ulong>());
                        return;
                    }
                    var lobbies = new List<ulong>(found?.Length ?? 0);
                    if (found != null)
                        foreach (var lobby in found)
                            if (lobby.Id.Value != 0) lobbies.Add(lobby.Id.Value);
                    done(SteamLobbyResult.Ok, lobbies);
                }
                finally
                {
                    StartNextSearch();
                }
            });
        }

        public ulong GetLobbyOwner(ulong lobby) => _ready ? new Lobby(lobby).Owner.Id.Value : 0;

        public bool SetLobbyOwner(ulong lobby, ulong newOwner)
        {
            if (!_ready || newOwner == 0) return false;
            var target = new Lobby(lobby);
            if (target.Owner.Id.Value != _localId) return false;
            target.Owner = new Friend(newOwner);
            return true;
        }

        public int GetLobbyMemberLimit(ulong lobby) => _ready ? new Lobby(lobby).MaxMembers : 0;

        public int GetLobbyMemberCount(ulong lobby) => _ready ? new Lobby(lobby).MemberCount : 0;

        public void GetLobbyMembers(ulong lobby, List<ulong> members)
        {
            members.Clear();
            if (!_ready) return;
            foreach (var member in new Lobby(lobby).Members)
                if (member.Id.Value != 0) members.Add(member.Id.Value);
        }

        public string GetLobbyData(ulong lobby, string key) =>
            _ready ? new Lobby(lobby).GetData(key) ?? string.Empty : string.Empty;

        public void GetLobbyData(ulong lobby, List<KeyValuePair<string, string>> data)
        {
            data.Clear();
            if (!_ready) return;
            foreach (var pair in new Lobby(lobby).Data)
                if (!string.IsNullOrEmpty(pair.Key)) data.Add(new KeyValuePair<string, string>(pair.Key, pair.Value ?? string.Empty));
        }

        public bool SetLobbyData(ulong lobby, string key, string value) =>
            _ready && new Lobby(lobby).SetData(key, value ?? string.Empty);

        public bool DeleteLobbyData(ulong lobby, string key) => _ready && new Lobby(lobby).DeleteData(key);

        public string GetLobbyMemberData(ulong lobby, ulong member, string key) =>
            _ready ? new Lobby(lobby).GetMemberData(new Friend(member), key) ?? string.Empty : string.Empty;

        public void SetLobbyMemberData(ulong lobby, string key, string value)
        {
            if (_ready) new Lobby(lobby).SetMemberData(key, value ?? string.Empty);
        }

        public bool SetLobbyJoinable(ulong lobby, bool joinable) => _ready && new Lobby(lobby).SetJoinable(joinable);

        public bool SetLobbyType(ulong lobby, SteamLobbyType type) => _ready && ApplyType(new Lobby(lobby), type);

        private static bool ApplyType(Lobby lobby, SteamLobbyType type)
        {
            switch (type)
            {
                case SteamLobbyType.Private: return lobby.SetPrivate();
                case SteamLobbyType.FriendsOnly: return lobby.SetFriendsOnly();
                case SteamLobbyType.Invisible: return lobby.SetInvisible();
                default: return lobby.SetPublic();
            }
        }

        public string GetMemberName(ulong member)
        {
            if (!_ready || member == 0) return string.Empty;
            if (member == _localId) return SteamClient.Name ?? string.Empty;
            string name = new Friend(member).Name;
            if (!string.IsNullOrEmpty(name) && name != "[unknown]") return name;
            // 아직 모르는 사용자: Steam에 요청해 두고 다음에 다시 물어봅니다.
            SteamFriends.RequestUserInformation(member, true);
            return string.Empty;
        }

        public bool IsFriend(ulong user) => _ready && user != 0 && user != _localId && new Friend(user).IsFriend;

        public void RequestFriendLobbies(Action<SteamLobbyResult, IReadOnlyList<ulong>> done)
        {
            if (!IsAvailable)
            {
                Enqueue(() => done(SteamLobbyResult.NoConnection, Array.Empty<ulong>()));
                return;
            }
            // 친구가 들어가 있는 로비. 로비 데이터는 RequestLobbyData(Refresh)로 받아 온 뒤에 넘깁니다.
            var request = new FriendLobbyRequest { Done = done, Deadline = Time.realtimeSinceStartupAsDouble + FriendLobbyTimeoutSeconds };
            foreach (var friend in SteamFriends.GetFriends())
            {
                // 다른 게임의 로비는 데이터 요청이 실패하거나, 받아도 SteamLobbyClient가 앱 키로 걸러 냅니다.
                var lobby = friend.GameInfo?.Lobby;
                if (!lobby.HasValue || lobby.Value.Id.Value == 0) continue;
                ulong id = lobby.Value.Id.Value;
                if (request.Lobbies.Contains(id)) continue;
                request.Lobbies.Add(id);
                if (!lobby.Value.Refresh()) request.Lobbies.Remove(id);
                else request.Waiting.Add(id);
            }
            _friendRequests.Add(request);
        }

        private void UpdateFriendRequests()
        {
            if (_friendRequests.Count == 0) return;
            double now = Time.realtimeSinceStartupAsDouble;
            for (int i = 0; i < _friendRequests.Count; i++)
            {
                var request = _friendRequests[i];
                if (request.Waiting.Count > 0 && now < request.Deadline) continue;
                _friendRequests.RemoveAt(i--);
                // 시간 안에 데이터가 오지 않은 로비는 뺍니다.
                foreach (ulong id in request.Waiting) request.Lobbies.Remove(id);
                var lobbies = new List<ulong>(request.Lobbies);
                Invoke(() => request.Done(SteamLobbyResult.Ok, lobbies));
            }
        }

        public bool InviteToLobby(ulong lobby, ulong user) => _ready && user != 0 && new Lobby(lobby).InviteFriend(user);

        public bool OpenInviteDialog(ulong lobby)
        {
#pragma warning disable CS0618 // 새 Facepunch는 IsOverlayOpened로 이름을 바꿨지만 값은 같습니다(오버레이가 붙어 있는지). 예전 버전과 함께 쓰려고 옛 이름을 씁니다.
            if (!_ready || !SteamUtils.IsOverlayEnabled) return false;
#pragma warning restore CS0618
            SteamFriends.OpenGameInviteOverlay(lobby);
            return true;
        }

        private void OnLobbyData(Lobby lobby) => Enqueue(() =>
        {
            ulong id = lobby.Id.Value;
            foreach (var request in _friendRequests) request.Waiting.Remove(id);
            LobbyDataChanged?.Invoke(id);
        });

        private void OnLobbyMemberData(Lobby lobby, Friend member) => Enqueue(() => LobbyDataChanged?.Invoke(lobby.Id.Value));

        private void OnMemberJoined(Lobby lobby, Friend member) =>
            Enqueue(() => LobbyMemberChanged?.Invoke(lobby.Id.Value, member.Id.Value, SteamMemberChange.Entered));

        private void OnMemberLeft(Lobby lobby, Friend member) =>
            Enqueue(() => LobbyMemberChanged?.Invoke(lobby.Id.Value, member.Id.Value, SteamMemberChange.Left));

        private void OnMemberDisconnected(Lobby lobby, Friend member) =>
            Enqueue(() => LobbyMemberChanged?.Invoke(lobby.Id.Value, member.Id.Value, SteamMemberChange.Disconnected));

        private void OnMemberKicked(Lobby lobby, Friend member, Friend by) =>
            Enqueue(() => LobbyMemberChanged?.Invoke(lobby.Id.Value, member.Id.Value, SteamMemberChange.Kicked));

        private void OnJoinRequested(Lobby lobby, SteamId friend) => Enqueue(() => LobbyJoinRequested?.Invoke(lobby.Id.Value));

        private void OnServersDisconnected() => Enqueue(() =>
        {
            // Steam 서버와 끊기면 로비에서 빠집니다.
            var lobbies = new List<ulong>(_joinedLobbies);
            _joinedLobbies.Clear();
            foreach (ulong lobby in lobbies) LobbyConnectionLost?.Invoke(lobby);
        });

        private static SteamLobbyResult FromEnter(RoomEnter response)
        {
            switch (response)
            {
                case RoomEnter.Success: return SteamLobbyResult.Ok;
                case RoomEnter.DoesntExist: return SteamLobbyResult.NotFound;
                case RoomEnter.Full: return SteamLobbyResult.Full;
                case RoomEnter.Banned:
                case RoomEnter.CommunityBan:
                case RoomEnter.MemberBlockedYou:
                case RoomEnter.YouBlockedMember: return SteamLobbyResult.Banned;
                case RoomEnter.RatelimitExceeded: return SteamLobbyResult.RateLimited;
                case RoomEnter.NotAllowed:
                case RoomEnter.Limited:
                case RoomEnter.ClanDisabled: return SteamLobbyResult.NotAllowed;
                default: return SteamLobbyResult.Error;
            }
        }

        // ---- P2P 메시지 (Steam Datagram Relay 연결) ----

        private SocketManager EnsureListener(int channel)
        {
            if (_listeners.TryGetValue(channel, out var listener)) return listener;
            try
            {
                listener = SteamNetworkingSockets.CreateRelaySocket(channel, new ListenerEvents(this, channel));
            }
            catch (Exception ex)
            {
                Debug.LogException(ex);
                listener = null;
            }
            if (listener == null) Debug.LogWarning($"[P2PNet] could not open the Steam relay socket for channel {channel}");
            _listeners[channel] = listener; // 실패해도 다시 시도하지 않습니다(매 프레임 오류를 막음).
            return listener;
        }

        public bool SendMessage(ulong remote, int channel, ReadOnlySpan<byte> data, bool reliable)
        {
            if (!_ready || remote == 0 || remote == _localId || data.Length == 0 || data.Length >= MaxReceiveBytes) return false;
            EnsureListener(channel);
            var key = new PeerKey(remote, channel);
            if (!_peers.TryGetValue(key, out var peer) && !TryConnect(key, out peer)) return false;
            if (!peer.Outgoing && !peer.Accepted) Accept(peer); // 보내기로 했으면 들어온 연결도 받습니다.

            int size = data.Length + 1;
            if (size > _sendBuffer.Length) _sendBuffer = new byte[Math.Max(size, _sendBuffer.Length * 2)];
            _sendBuffer[0] = reliable ? FlagReliable : (byte)0;
            data.CopyTo(new Span<byte>(_sendBuffer, 1, data.Length));
            if (!peer.Connected)
            {
                // 연결되기 전: reliable만 모아 두었다가 연결되면 보냅니다.
                if (!reliable) return true;
                if (peer.Pending.Count >= MaxPending) return false;
                var copy = new byte[size];
                Buffer.BlockCopy(_sendBuffer, 0, copy, 0, size);
                peer.Pending.Add(copy);
                return true;
            }
            return Send(peer, _sendBuffer, size);
        }

        private static bool Send(Peer peer, byte[] buffer, int size)
        {
            var type = (buffer[0] & FlagReliable) != 0 ? SendType.Reliable | SendType.NoNagle : SendType.Unreliable | SendType.NoNagle;
            return peer.Connection.SendMessage(buffer, 0, size, type) == Result.OK;
        }

        private bool TryConnect(PeerKey key, out Peer peer)
        {
            peer = null;
            var events = new ConnectionEvents(this);
            ConnectionManager manager;
            try
            {
                manager = SteamNetworkingSockets.ConnectRelay(key.Remote, key.Channel, events);
            }
            catch (Exception ex)
            {
                Debug.LogException(ex);
                return false;
            }
            if (manager == null) return false;
            peer = new Peer(key, manager.Connection, manager);
            events.Peer = peer;
            AddPeer(peer);
            return true;
        }

        private void AddPeer(Peer peer)
        {
            _peers[peer.Key] = peer;
            _byConnection[peer.Connection.Id] = peer;
        }

        private void RemovePeer(Peer peer)
        {
            if (_peers.TryGetValue(peer.Key, out var current) && current == peer) _peers.Remove(peer.Key);
            _byConnection.Remove(peer.Connection.Id);
            peer.Closed = true;
        }

        private void ClosePeer(Peer peer)
        {
            RemovePeer(peer);
            try
            {
                peer.Connection.Close();
            }
            catch (Exception ex)
            {
                Debug.LogException(ex);
            }
        }

        private static void Accept(Peer peer)
        {
            if (peer.Outgoing || peer.Accepted) return;
            peer.Accepted = true;
            var result = peer.Connection.Accept();
            if (result != Result.OK) Debug.LogWarning($"[P2PNet] could not accept the Steam connection from {peer.Key.Remote}: {result}");
        }

        private static void Flush(Peer peer)
        {
            if (peer.Pending.Count == 0) return;
            foreach (var message in peer.Pending) Send(peer, message, message.Length);
            peer.Pending.Clear();
        }

        public void ReceiveMessages(int channel, SteamMessageHandler handler)
        {
            if (!_ready || _receiving || handler == null) return; // 처리기 안에서 다시 부르면 수신 버퍼가 겹칩니다.
            var listener = EnsureListener(channel);
            _receiving = true;
            _handler = handler;
            _receiveChannel = channel;
            try
            {
                listener?.Receive(64);
                _peerBuffer.Clear();
                foreach (var peer in _peers.Values)
                    if (peer.Outgoing && peer.Connected && peer.Key.Channel == channel) _peerBuffer.Add(peer);
                foreach (var peer in _peerBuffer)
                    if (!peer.Closed) peer.Manager.Receive(64);
            }
            catch (Exception ex)
            {
                Debug.LogException(ex);
            }
            finally
            {
                _peerBuffer.Clear();
                _handler = null;
                _receiving = false;
            }
        }

        private void Deliver(ulong remote, IntPtr data, int size)
        {
            if (_handler == null || remote == 0 || size <= 1 || size > MaxReceiveBytes || data == IntPtr.Zero) return;
            if (size > _receiveBuffer.Length) _receiveBuffer = new byte[Math.Max(size, _receiveBuffer.Length * 2)];
            System.Runtime.InteropServices.Marshal.Copy(data, _receiveBuffer, 0, size);
            bool reliable = (_receiveBuffer[0] & FlagReliable) != 0;
            try
            {
                _handler(remote, new ReadOnlyMemory<byte>(_receiveBuffer, 1, size - 1), reliable);
            }
            catch (Exception ex)
            {
                Debug.LogException(ex);
            }
        }

        public void AcceptSession(ulong remote)
        {
            if (!_ready || remote == 0) return;
            foreach (var peer in _peers.Values)
                if (peer.Key.Remote == remote && !peer.Outgoing) Accept(peer);
        }

        public void CloseSession(ulong remote)
        {
            if (!_ready || remote == 0) return;
            _peerBuffer.Clear();
            foreach (var peer in _peers.Values)
                if (peer.Key.Remote == remote) _peerBuffer.Add(peer);
            foreach (var peer in _peerBuffer) ClosePeer(peer);
            _peerBuffer.Clear();
        }

        public int GetPingMs(ulong remote)
        {
            if (!_ready || remote == 0) return -1;
            foreach (var peer in _peers.Values)
            {
                if (peer.Key.Remote != remote || !peer.Connected) continue;
                int ping = peer.Connection.QuickStatus().Ping;
                if (ping >= 0) return ping;
            }
            return -1;
        }

        /// <summary>받지 않은 채 오래된 들어온 연결을 닫습니다.</summary>
        private void ExpireInbound()
        {
            if (_peers.Count == 0) return;
            double now = Time.realtimeSinceStartupAsDouble;
            _peerBuffer.Clear();
            foreach (var peer in _peers.Values)
                if (!peer.Outgoing && !peer.Accepted && now - peer.CreatedAt > InboundAcceptSeconds) _peerBuffer.Add(peer);
            foreach (var peer in _peerBuffer) ClosePeer(peer);
            _peerBuffer.Clear();
        }

        // 리스너/연결 콜백: Facepunch가 RunCallbacks 안에서 부릅니다. 상태 변화는 큐를 거쳐 Poll에서 처리합니다.

        private void OnInboundConnecting(int channel, Connection connection, ConnectionInfo info)
        {
            ulong remote = info.Identity.SteamId.Value;
            Enqueue(() => HandleInboundConnecting(channel, connection, remote));
        }

        private void HandleInboundConnecting(int channel, Connection connection, ulong remote)
        {
            if (remote == 0 || remote == _localId)
            {
                connection.Close();
                return;
            }
            var key = new PeerKey(remote, channel);
            var peer = new Peer(key, connection, null) { CreatedAt = Time.realtimeSinceStartupAsDouble };
            if (_peers.TryGetValue(key, out var existing))
            {
                if (existing.Outgoing && !existing.Connected && _localId < remote)
                {
                    // 양쪽이 동시에 연결: SteamID가 작은 쪽(나)이 연 연결을 남깁니다. 상대도 같은 규칙으로 자기 연결을 닫습니다.
                    connection.Close();
                    return;
                }
                // 내 연결을 버리고 상대의 연결을 씁니다(동시 연결에서 졌거나, 상대가 다시 연결함). 대기 중인 메시지는 옮깁니다.
                bool wasTalking = existing.Outgoing || existing.Accepted;
                peer.Pending.AddRange(existing.Pending);
                ClosePeer(existing);
                AddPeer(peer);
                if (wasTalking)
                {
                    Accept(peer);
                    return;
                }
            }
            else
            {
                AddPeer(peer);
            }
            SessionRequested?.Invoke(remote);
        }

        private void OnConnectionUp(Connection connection) => Enqueue(() =>
        {
            if (!_byConnection.TryGetValue(connection.Id, out var peer) || peer.Closed) return;
            peer.Connected = true;
            Flush(peer);
        });

        private void OnConnectionDown(Connection connection) => Enqueue(() =>
        {
            if (!_byConnection.TryGetValue(connection.Id, out var peer) || peer.Closed)
            {
                connection.Close();
                return;
            }
            bool notify = peer.Outgoing || peer.Accepted;
            ClosePeer(peer);
            if (notify) SessionFailed?.Invoke(peer.Key.Remote);
        });

        private readonly struct PeerKey : IEquatable<PeerKey>
        {
            public readonly ulong Remote;
            public readonly int Channel;

            public PeerKey(ulong remote, int channel)
            {
                Remote = remote;
                Channel = channel;
            }

            public bool Equals(PeerKey other) => Remote == other.Remote && Channel == other.Channel;
            public override bool Equals(object obj) => obj is PeerKey other && Equals(other);
            public override int GetHashCode() => Remote.GetHashCode() * 31 + Channel;
        }

        private sealed class Peer
        {
            public readonly PeerKey Key;
            public readonly Connection Connection;

            /// <summary>내가 연 연결이면 그 관리자, 들어온 연결이면 null.</summary>
            public readonly ConnectionManager Manager;

            public readonly List<byte[]> Pending = new List<byte[]>();
            public bool Accepted;
            public bool Connected;
            public bool Closed;
            public double CreatedAt;

            public Peer(PeerKey key, Connection connection, ConnectionManager manager)
            {
                Key = key;
                Connection = connection;
                Manager = manager;
            }

            public bool Outgoing => Manager != null;
        }

        private sealed class FriendLobbyRequest
        {
            public Action<SteamLobbyResult, IReadOnlyList<ulong>> Done;
            public double Deadline;
            public readonly List<ulong> Lobbies = new List<ulong>();
            public readonly HashSet<ulong> Waiting = new HashSet<ulong>();
        }

        private sealed class ListenerEvents : ISocketManager
        {
            private readonly FacepunchSteamPlatform _owner;
            private readonly int _channel;

            public ListenerEvents(FacepunchSteamPlatform owner, int channel)
            {
                _owner = owner;
                _channel = channel;
            }

            public void OnConnecting(Connection connection, ConnectionInfo info) => _owner.OnInboundConnecting(_channel, connection, info);
            public void OnConnected(Connection connection, ConnectionInfo info) => _owner.OnConnectionUp(connection);
            public void OnDisconnected(Connection connection, ConnectionInfo info) => _owner.OnConnectionDown(connection);

            public void OnMessage(Connection connection, NetIdentity identity, IntPtr data, int size, long messageNum, long recvTime, int channel) =>
                _owner.Deliver(identity.SteamId.Value, data, size);
        }

        private sealed class ConnectionEvents : IConnectionManager
        {
            private readonly FacepunchSteamPlatform _owner;
            public Peer Peer;

            public ConnectionEvents(FacepunchSteamPlatform owner) => _owner = owner;

            public void OnConnecting(ConnectionInfo info) { }

            public void OnConnected(ConnectionInfo info)
            {
                if (Peer != null) _owner.OnConnectionUp(Peer.Connection);
            }

            public void OnDisconnected(ConnectionInfo info)
            {
                if (Peer != null) _owner.OnConnectionDown(Peer.Connection);
            }

            public void OnMessage(IntPtr data, int size, long messageNum, long recvTime, int channel)
            {
                if (Peer != null) _owner.Deliver(Peer.Key.Remote, data, size);
            }
        }
    }
}
