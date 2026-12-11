using System;
using System.Globalization;
using System.Threading;
using System.Threading.Tasks;
using UnityEngine;

namespace P2PNet
{
    /// <summary>
    /// Steam 운영 모드 (<see cref="NetworkConfig.Mode"/> = <see cref="NetworkMode.Steam"/>).
    ///
    /// - 룸 API(<see cref="CreateRoomAsync"/>, <see cref="JoinRoomAsync"/>, <see cref="QuickJoinAsync"/>, <see cref="ListRoomsAsync"/>)는
    ///   Server 모드와 같은 이름으로 Steam 로비를 씁니다. 여기에는 Steam에만 있는 것(로비 ID 참가, 초대)이 있습니다.
    /// - 이 어셈블리는 Steamworks를 참조하지 않습니다. Facepunch.Steamworks 어댑터(P2PNet.Steam 어셈블리)가 있으면
    ///   <see cref="SteamPlatformFactory"/>에 자신을 등록합니다. 다른 Steam 래퍼를 쓰거나 테스트할 때는
    ///   <see cref="SteamPlatform"/>에 <see cref="ISteamPlatform"/> 구현을 직접 넣습니다.
    /// </summary>
    public sealed partial class NetworkManager
    {
        private const string SteamUnavailableCode = "steam_unavailable";

        /// <summary>
        /// 기본 Steam 플랫폼을 만드는 훅. P2PNet.Steam 어셈블리가 로드될 때 등록합니다(Facepunch.Steamworks DLL이 있어 P2PNET_FACEPUNCH 심볼이 켜졌을 때만 컴파일됨).
        /// </summary>
        public static Func<ISteamPlatform> SteamPlatformFactory;

        private static bool _launchLobbyChecked;

        [NonSerialized] private ISteamPlatform _steam;
        [NonSerialized] private bool _steamResolved;
        [NonSerialized] private SteamLobbyClient _steamLobby;
        [NonSerialized] private string _steamLobbyKey;
        [NonSerialized] private ulong _pendingSteamJoin;
        [NonSerialized] private bool _pendingSteamJoinShutdown;

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
        private static void ResetSteamStatics() => _launchLobbyChecked = false;

        /// <summary>설정이 Steam 모드인지.</summary>
        public bool IsSteamMode => _config != null && _config.Mode == NetworkMode.Steam;

        /// <summary>
        /// Steam 기능 구현. 기본값은 <see cref="SteamPlatformFactory"/>가 만든 것(Facepunch.Steamworks)이고, 없으면 null입니다.
        /// 직접 넣을 수도 있습니다(세션 중에는 바꿀 수 없음).
        /// </summary>
        public ISteamPlatform SteamPlatform
        {
            get
            {
                if (_steam == null && !_steamResolved) ResolveSteam();
                return _steam;
            }
            set
            {
                if (_session != null || _starting) throw new InvalidOperationException("cannot change the Steam platform while a session is starting or running");
                ReleaseSteam();
                _steam = value;
                _steamResolved = true;
                if (_steam != null) _steam.LobbyJoinRequested += OnSteamJoinRequested;
            }
        }

        /// <summary>Steam 로비 클라이언트 (설정의 AppKey로 만듦). Steam을 쓸 수 없으면 <see cref="LobbyException"/>(steam_unavailable).</summary>
        public SteamLobbyClient SteamLobby
        {
            get
            {
                var platform = SteamPlatform;
                if (platform == null)
                    throw new LobbyException(0, SteamUnavailableCode,
                        "Steam mode needs a Steam platform: add the Facepunch.Steamworks DLLs to the project (Assets/Plugins) or set NetworkManager.SteamPlatform");
                string key = _config.AppKey;
                if (_steamLobby == null || _steamLobbyKey != key || _steamLobby.Platform != platform)
                {
                    _steamLobby = new SteamLobbyClient(platform, key);
                    _steamLobbyKey = key;
                }
                _steamLobby.RequestTimeout = TimeSpan.FromSeconds(Math.Max(1, _config.RequestTimeoutSeconds));
                _steamLobby.Distance = _config.SteamLobbyDistance;
                return _steamLobby;
            }
        }

        /// <summary>현재 룸의 Steam 로비 ID (SteamID64). Steam 모드 세션이 없으면 0.</summary>
        public ulong SteamLobbyId => _steamConnection?.LobbyId ?? 0;

        /// <summary>
        /// 사용자가 Steam 초대를 수락했거나 친구 목록에서 "게임 참가"를 누름: (로비 ID). 초대로 게임이 실행됐을 때(+connect_lobby)도 발생합니다.
        /// <see cref="NetworkConfig.SteamAutoJoinInvites"/>가 켜져 있으면 이 이벤트 뒤에 자동으로 참가합니다.
        /// </summary>
        public event Action<ulong> SteamJoinRequested;

        /// <summary>Steam 로비 ID로 참가합니다(초대 수락, 친구 목록, 룸 목록의 <see cref="RoomSummary.RoomId"/>). Steam 모드 전용입니다.</summary>
        public Task JoinSteamLobbyAsync(ulong lobbyId, CancellationToken cancellationToken = default) =>
            JoinSteamLobbyAsync(lobbyId, null, cancellationToken);

        /// <summary>
        /// 비밀번호가 걸린 Steam 로비에 참가합니다. 호스트가 비밀번호(와 친구 전용/비공개 조건)를 확인한 뒤 완료됩니다.
        /// 틀리면 <see cref="LobbyException"/>(wrong_password, 여러 번 틀리면 rate_limited).
        /// </summary>
        public Task JoinSteamLobbyAsync(ulong lobbyId, string password, CancellationToken cancellationToken = default)
        {
            RequireSteamMode();
            return StartWithSteamAsync((lobby, ct) => lobby.JoinLobbyAsync(lobbyId, password, ct), cancellationToken);
        }

        /// <summary>
        /// Steam 친구가 들어가 있는 룸 목록(같은 AppKey·버전, 열려 있고 자리가 있는 것). 친구 전용 룸과 목록에 숨긴 공개 룸도 나옵니다(비공개 룸은 빠짐).
        /// Steam 모드 전용입니다.
        /// </summary>
        public Task<System.Collections.Generic.IReadOnlyList<RoomSummary>> ListSteamFriendRoomsAsync(CancellationToken cancellationToken = default)
        {
            RequireSteamMode();
            return SteamLobby.ListFriendRoomsAsync(cancellationToken);
        }

        /// <summary>
        /// 현재 룸의 공개 범위를 바꿉니다(호스트 전용). 친구 전용/비공개로 바꾸면 이후 참가자만 확인하고, 이미 들어온 멤버는 그대로 둡니다.
        /// 호스트가 아니거나 Steam 모드 세션이 없으면 false.
        /// </summary>
        public bool SetSteamLobbyType(SteamLobbyType type) => _steamConnection != null && _steamConnection.SetLobbyType(type);

        /// <summary>룸 목록에서 고른 룸에 참가합니다. Steam 모드는 로비 ID로, Server 모드는 룸 코드로 참가합니다.</summary>
        public Task JoinRoomAsync(RoomSummary room, string password = null, CancellationToken cancellationToken = default)
        {
            if (room == null) throw new ArgumentNullException(nameof(room));
            if (IsSteamMode && ulong.TryParse(room.RoomId, NumberStyles.None, CultureInfo.InvariantCulture, out ulong lobbyId))
                return JoinSteamLobbyAsync(lobbyId, password, cancellationToken);
            return JoinRoomAsync(room.Code, password, cancellationToken);
        }

        /// <summary>이미 받은 Steam 룸 티켓으로 세션을 시작합니다(직접 <see cref="SteamLobby"/>를 쓸 때).</summary>
        public Task StartAsync(SteamRoomTicket ticket, CancellationToken cancellationToken = default)
        {
            if (ticket == null) throw new ArgumentNullException(nameof(ticket));
            RequireSteamMode();
            return StartWithSteamAsync((_, __) => Task.FromResult(ticket), cancellationToken);
        }

        /// <summary>Steam 친구를 현재 룸에 초대합니다. Steam 모드 세션이 없으면 false.</summary>
        public bool InviteSteamFriend(ulong steamId) => _steamConnection != null && _steamConnection.Invite(steamId);

        /// <summary>Steam 오버레이의 친구 초대 창을 엽니다. 세션이 없거나 오버레이를 쓸 수 없으면 false(에디터에서는 오버레이가 뜨지 않음).</summary>
        public bool OpenSteamInviteDialog() => _steamConnection != null && _steamConnection.OpenInviteDialog();

        /// <summary>룸 멤버의 SteamID64. Steam 모드 세션이 아니거나 없는 멤버면 false.</summary>
        public bool TryGetSteamId(PlayerRef player, out ulong steamId)
        {
            steamId = 0;
            return _steamConnection != null && _steamConnection.TryGetSteamId(player, out steamId);
        }

        // ---- 내부 ----

        private void RequireSteamMode()
        {
            if (!IsSteamMode) throw new InvalidOperationException("this API needs NetworkConfig.Mode = Steam");
        }

        private AuthSession SteamLogin()
        {
            var platform = SteamLobby.Platform;
            if (!platform.IsAvailable)
                throw new LobbyException(0, SteamUnavailableCode, "Steam is not running or the user is not logged in");
            return new AuthSession
            {
                AccountId = platform.LocalId.ToString(CultureInfo.InvariantCulture),
                DisplayName = platform.LocalName,
                ExpiresAtUtc = DateTime.MaxValue,
            };
        }

        private Task StartWithSteamAsync(Func<SteamLobbyClient, CancellationToken, Task<SteamRoomTicket>> getTicket, CancellationToken cancellationToken) =>
            RunStartAsync(async ct =>
            {
                var lobby = SteamLobby;
                var ticket = await getTicket(lobby, ct);
                if (ct.IsCancellationRequested)
                {
                    // 로비에는 이미 들어갔습니다. 쓰지 않을 거면 나와야 합니다.
                    lobby.Abandon(ticket);
                    ct.ThrowIfCancellationRequested();
                }
                await ConnectAsync(() =>
                {
                    _steamConnection = new SteamRoomConnection(lobby.Platform, ticket, _config.CreateLinkSettings(), _config.CreateSteamSettings());
                    return _steamConnection;
                }, () => _steamConnection.Start(), "could not start the Steam room connection", ct);
            }, cancellationToken);

        private void ResolveSteam()
        {
            _steamResolved = true;
            var factory = SteamPlatformFactory;
            if (factory == null) return;
            try
            {
                _steam = factory();
            }
            catch (Exception ex)
            {
                Debug.LogException(ex, this);
            }
            if (_steam != null) _steam.LobbyJoinRequested += OnSteamJoinRequested;
        }

        private void ReleaseSteam()
        {
            if (_steam != null) _steam.LobbyJoinRequested -= OnSteamJoinRequested;
            _steam = null;
            _steamResolved = false;
            _steamLobby = null;
            _steamLobbyKey = null;
            _pendingSteamJoin = 0;
            _pendingSteamJoinShutdown = false;
        }

        /// <summary>
        /// 매 프레임: Steam 콜백을 처리하고(세션이 없을 때. 세션이 있으면 세션이 처리), 로비 요청의 시간 제한과 참가 요청을 진행합니다.
        /// Steam 모드가 아니면 Steam을 건드리지 않습니다.
        /// </summary>
        private void UpdateSteam()
        {
            if (!IsSteamMode) return;
            var platform = SteamPlatform; // 처음이면 여기서 Steam을 초기화합니다(초대 수락을 받으려면 세션 전에도 필요).
            if (platform == null) return;
            if (!_launchLobbyChecked)
            {
                _launchLobbyChecked = true;
                CheckLaunchLobby();
            }
            // IsAvailable이 초기화를 시도합니다(Steam을 나중에 켜도 몇 초 간격으로 다시 시도). 세션이 없어도 초대 수락을 받으려면 필요합니다.
            if (_session == null && platform.IsAvailable)
            {
                try
                {
                    platform.Poll();
                }
                catch (Exception ex)
                {
                    Debug.LogException(ex, this);
                }
            }
            _steamLobby?.Update();
            ProcessSteamJoinRequest();
        }

        /// <summary>Steam이 초대로 게임을 실행하면 명령줄에 "+connect_lobby &lt;로비 ID&gt;"를 붙입니다.</summary>
        private void CheckLaunchLobby()
        {
            if (Application.isEditor) return;
            if (TryParseLaunchLobby(Environment.GetCommandLineArgs(), out ulong lobbyId)) OnSteamJoinRequested(lobbyId);
        }

        internal static bool TryParseLaunchLobby(string[] args, out ulong lobbyId)
        {
            lobbyId = 0;
            if (args == null) return false;
            for (int i = 0; i < args.Length - 1; i++)
            {
                if (!string.Equals(args[i], "+connect_lobby", StringComparison.OrdinalIgnoreCase)) continue;
                return ulong.TryParse(args[i + 1], NumberStyles.None, CultureInfo.InvariantCulture, out lobbyId) && lobbyId != 0;
            }
            return false;
        }

        private void OnSteamJoinRequested(ulong lobbyId)
        {
            if (lobbyId == 0 || !IsSteamMode) return;
            try
            {
                SteamJoinRequested?.Invoke(lobbyId);
            }
            catch (Exception ex)
            {
                Debug.LogException(ex, this);
            }
            if (!_config.SteamAutoJoinInvites || lobbyId == SteamLobbyId) return;
            // Steam 콜백(세션 Update 안일 수 있음)에서 바로 세션을 정리하지 않고 다음 UpdateSteam에서 처리합니다.
            _pendingSteamJoin = lobbyId;
            _pendingSteamJoinShutdown = false;
        }

        private void ProcessSteamJoinRequest()
        {
            if (_pendingSteamJoin == 0) return;
            if (_session != null || _starting)
            {
                // 진행 중인 세션/참가를 먼저 끝냅니다. 참가 취소는 비동기 흐름이 정리될 때까지 한두 프레임 걸립니다.
                if (!_pendingSteamJoinShutdown)
                {
                    _pendingSteamJoinShutdown = true;
                    Shutdown();
                }
                return;
            }
            ulong lobbyId = _pendingSteamJoin;
            _pendingSteamJoin = 0;
            _pendingSteamJoinShutdown = false;
            JoinRequestedLobby(lobbyId);
        }

        private async void JoinRequestedLobby(ulong lobbyId)
        {
            try
            {
                await JoinSteamLobbyAsync(lobbyId);
            }
            catch (OperationCanceledException)
            {
            }
            catch (Exception ex)
            {
                // 실패는 OnConnectFailed로 이미 알렸습니다.
                Debug.LogWarning($"[P2PNet] could not join the Steam lobby {lobbyId}: {ex.Message}", this);
            }
        }
    }
}
