using System;
using System.Collections.Generic;
using System.Diagnostics;

namespace P2PNet
{
    /// <summary>Steam 모드 연결 설정.</summary>
    public sealed class SteamSettings
    {
        public const int DefaultChannel = 17;

        /// <summary>
        /// 게임 데이터를 싣는 채널 번호(Facepunch 어댑터에서는 Steam 릴레이 소켓의 가상 포트). 게임이 같은 번호를 다른 용도로 쓰면 겹치지 않는 번호로 바꿉니다.
        /// 모든 피어가 같은 값을 써야 합니다.
        /// </summary>
        public int Channel = DefaultChannel;

        /// <summary>
        /// 클라이언트: 호스트와의 Steam 세션이 실패한 뒤 복구나 호스트 승계를 기다리는 시간(초). 넘기면 연결을 끝냅니다.
        /// Steam이 끊긴 호스트를 로비에서 빼고 소유권을 넘길 때까지 걸리는 시간보다 길어야 합니다.
        /// </summary>
        public double HostTimeoutSeconds = 30;

        /// <summary>로비 상태를 다시 맞춰 보는 주기(초). 놓친 Steam 콜백을 보정합니다.</summary>
        public double ReconcileIntervalSeconds = 1;

        /// <summary>게임 상태가 없는 새 소유자가 다른 멤버에게 소유권을 넘긴 뒤 결과를 기다리는 시간(초).</summary>
        public double HandoverWaitSeconds = 2;

        /// <summary>
        /// 호스트: 입장 대기자의 증명(비밀번호 룸)이나 친구 보증(친구 전용/비공개 룸)이 오기를 기다리는 시간(초). 넘기면 거부합니다.
        /// </summary>
        public double AdmissionWaitSeconds = 5;

        /// <summary>호스트: 룸 비밀번호를 연속으로 이만큼 틀리면 룸의 비밀번호 입장을 잠시 잠급니다(모든 계정 합산, 서버 모드와 같음).</summary>
        public int MaxPasswordFailures = 5;

        /// <summary>첫 비밀번호 잠금 시간(초). 잠길 때마다 두 배로 늘어납니다(최대 <see cref="PasswordLockoutMaxSeconds"/>).</summary>
        public double PasswordLockoutSeconds = 10;

        public double PasswordLockoutMaxSeconds = 300;
    }

    /// <summary>
    /// Steam 모드의 룸 연결. 중앙 서버 없이 Steam 로비가 제어면(멤버십, 호스트, 룸 속성)을, Steam Datagram Relay가
    /// 게임 데이터 전송을 맡습니다. <see cref="RoomConnection"/>과 같은 <see cref="IRoomConnection"/>이라 세션 로직은 그대로입니다.
    ///
    /// - 호스트 = 로비 소유자. 호스트가 PlayerRef 표와 epoch를 로비 데이터에 게시하고(<see cref="SteamRoomState"/>),
    ///   나머지 피어는 그 값을 읽어 룸 상태를 맞춥니다. 로비 데이터는 Steam이 소유자만 쓰게 막습니다.
    /// - 호스트가 나가면 Steam이 소유권을 다른 멤버에게 넘깁니다. 새 소유자가 epoch를 올려 게시하면 그것이 호스트 마이그레이션입니다.
    /// - 게임 데이터는 호스트와 클라이언트 사이에서만 오갑니다. 호스트는 표에 있는 멤버, 클라이언트는 현재 호스트의 세션만 받습니다.
    ///
    /// <see cref="SteamLobbyClient"/>가 준 <see cref="SteamRoomTicket"/>으로 만들고, <see cref="Start"/> 뒤 매 프레임
    /// <see cref="Poll"/>을 호출합니다. 모든 이벤트는 Poll(또는 Start)을 호출한 스레드에서 발생합니다.
    /// </summary>
    public sealed partial class SteamRoomConnection : IRoomConnection, IRoomControl, IPeerLinks
    {
        private enum Phase
        {
            Idle,

            /// <summary>로비에는 들어갔고, 호스트가 PlayerRef를 줄 때까지 기다림.</summary>
            Joining,
            Joined,
            Closed,
        }

        private readonly ISteamPlatform _platform;
        private readonly ulong _lobby;
        private readonly string _nonce;
        private readonly byte[] _passwordKey;
        private Phase _phase = Phase.Idle;
        private bool _subscribed;
        private long _nextReconcile;

        public SteamRoomConnection(ISteamPlatform platform, SteamRoomTicket ticket, LinkSettings links = null, SteamSettings settings = null)
        {
            _platform = platform ?? throw new ArgumentNullException(nameof(platform));
            if (ticket == null) throw new ArgumentNullException(nameof(ticket));
            if (ticket.LobbyId == 0 || !SteamLobbyData.IsNonce(ticket.Nonce))
                throw new ArgumentException("the ticket was not issued by SteamLobbyClient", nameof(ticket));
            _lobby = ticket.LobbyId;
            _nonce = ticket.Nonce;
            _passwordKey = ticket.PasswordKey;
            Settings = settings ?? new SteamSettings();
            LinkSettings = links ?? new LinkSettings();
            _conditioner = new LinkConditioner(LinkSettings);
            _deliver = (from, data, delivery) => Received?.Invoke(from, data, delivery);
            _onMessage = OnMessage;
        }

        public ISteamPlatform Platform => _platform;
        public SteamSettings Settings { get; }

        /// <summary>Steam 로비 ID (SteamID64). 초대나 외부 도구에 씁니다.</summary>
        public ulong LobbyId => _lobby;

        public IRoomControl Control => this;
        public IPeerLinks Links => this;

        public RoomView Room => _room;
        public PlayerRef LocalPlayer => _room?.LocalPlayer ?? PlayerRef.None;
        public bool IsHost => _room != null && _room.IsHost;
        public uint Epoch => _room?.Epoch ?? 0;
        public DisconnectCode LastDisconnectCode { get; private set; }

        /// <summary>연결이 끝났는지(떠남, 강퇴, Steam 연결 끊김).</summary>
        public bool IsClosed => _phase == Phase.Closed;

        public event Action<RoomView> Joined;
        public event Action<MemberInfo> MemberJoined;
        public event Action<PlayerRef, LeaveReason> MemberLeft;
        public event Action<RoomView> PropertiesChanged;
        public event Action<PlayerRef, PlayerRef, uint> HostMigrated;
        public event Action<DisconnectCode> Closed;

        private bool Active => _phase == Phase.Joining || _phase == Phase.Joined;

        private static long Now => Stopwatch.GetTimestamp();
        private static long Ticks(double seconds) => (long)(seconds * Stopwatch.Frequency);

        /// <summary>
        /// 룸 참가를 시작합니다. 만든 쪽은 바로 호스트로 참가가 확정되고(<see cref="Joined"/>), 나머지는 호스트가 PlayerRef를
        /// 게시하면 확정됩니다.
        /// </summary>
        public void Start()
        {
            if (_phase != Phase.Idle) throw new InvalidOperationException("the connection was already started");
            _phase = Phase.Joining;
            _platform.LobbyDataChanged += OnLobbyDataChanged;
            _platform.LobbyMemberChanged += OnLobbyMemberChanged;
            _platform.LobbyConnectionLost += OnLobbyConnectionLost;
            _platform.SessionRequested += OnSessionRequested;
            _platform.SessionFailed += OnSessionFailed;
            _subscribed = true;
            // 이전 룸에서 남은 메시지를 버립니다.
            _platform.ReceiveMessages(Settings.Channel, DiscardMessage);
            _nextReconcile = Now + Ticks(Settings.ReconcileIntervalSeconds);
            Evaluate();
        }

        /// <summary>Steam 콜백과 받은 메시지를 처리하고, 주기적으로 로비 상태를 다시 맞춥니다.</summary>
        public void Poll()
        {
            _platform.Poll();
            if (!Active) return;
            _platform.ReceiveMessages(Settings.Channel, _onMessage);
            if (!Active) return;
            _conditioner.Release(_deliver);
            if (!Active) return;

            long now = Now;
            if (now >= _nextReconcile)
            {
                _nextReconcile = now + Ticks(Settings.ReconcileIntervalSeconds);
                Evaluate();
                if (!Active) return;
                RefreshNames();
            }
            CheckHostTimeout(now);
        }

        /// <summary>
        /// 룸을 떠납니다. 호스트면 게임 상태를 가진 멤버 중 지연이 가장 작은 멤버에게 로비 소유권을 넘기고 나갑니다.
        /// 이 호출로는 <see cref="Closed"/>가 발생하지 않습니다.
        /// </summary>
        public void Leave()
        {
            if (_phase == Phase.Closed) return;
            bool wasJoined = _phase == Phase.Joined;
            _phase = Phase.Closed;
            LastDisconnectCode = DisconnectCode.LeftRoom;
            try
            {
                if (wasJoined && _state != null && _state.Host == _platform.LocalId) HandOverBeforeLeaving();
            }
            catch (Exception ex)
            {
                P2PLog.Warning("steam: could not hand over the lobby before leaving: " + ex.Message);
            }
            Unsubscribe();
            DropLinks(notify: false);
            _platform.LeaveLobby(_lobby);
        }

        public void Dispose() => Leave();

        /// <summary>룸 멤버의 SteamID64.</summary>
        public bool TryGetSteamId(PlayerRef player, out ulong steamId)
        {
            if (_state != null && _state.TryGet(player, out var member))
            {
                steamId = member.Id;
                return true;
            }
            steamId = 0;
            return false;
        }

        /// <summary>SteamID64에 해당하는 룸 멤버.</summary>
        public bool TryGetPlayer(ulong steamId, out PlayerRef player)
        {
            player = _state?.PlayerOf(steamId) ?? PlayerRef.None;
            return player.IsValid;
        }

        /// <summary>Steam 친구를 이 룸에 초대합니다.</summary>
        public bool Invite(ulong steamId) => Active && _platform.InviteToLobby(_lobby, steamId);

        /// <summary>Steam 오버레이의 초대 창을 엽니다. 오버레이를 쓸 수 없으면 false.</summary>
        public bool OpenInviteDialog() => Active && _platform.OpenInviteDialog(_lobby);

        /// <summary>스스로 떠난 것이 아닌 종료(강퇴, 로비 사라짐, Steam 연결 끊김, 호스트 응답 없음).</summary>
        private void Close(DisconnectCode code)
        {
            if (_phase == Phase.Closed) return;
            _phase = Phase.Closed;
            LastDisconnectCode = code;
            Unsubscribe();
            DropLinks(notify: true);
            try
            {
                _platform.LeaveLobby(_lobby);
            }
            catch (Exception ex)
            {
                P2PLog.Debug("steam: leaving the lobby failed: " + ex.Message);
            }
            P2PLog.Info($"steam: room connection closed ({code})");
            Closed?.Invoke(code);
        }

        private void Unsubscribe()
        {
            if (!_subscribed) return;
            _subscribed = false;
            _platform.LobbyDataChanged -= OnLobbyDataChanged;
            _platform.LobbyMemberChanged -= OnLobbyMemberChanged;
            _platform.LobbyConnectionLost -= OnLobbyConnectionLost;
            _platform.SessionRequested -= OnSessionRequested;
            _platform.SessionFailed -= OnSessionFailed;
        }

        private void OnLobbyDataChanged(ulong lobby)
        {
            if (lobby != _lobby) return;
            _propertiesStale = true;
            Evaluate();
        }

        private void OnLobbyMemberChanged(ulong lobby, ulong member, SteamMemberChange change)
        {
            if (lobby != _lobby) return;
            if (_lastChange.Count > 64) _lastChange.Clear();
            _lastChange[member] = change;
            Evaluate();
        }

        private void OnLobbyConnectionLost(ulong lobby)
        {
            if (lobby != _lobby || !Active) return;
            P2PLog.Warning("steam: lost the connection to Steam and dropped out of the lobby");
            Close(DisconnectCode.None);
        }

        public override string ToString() => $"SteamRoom({_lobby}, {_phase}, {_room})";
    }
}
