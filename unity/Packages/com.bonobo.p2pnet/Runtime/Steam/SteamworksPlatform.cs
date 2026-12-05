using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using Steamworks;
using UnityEngine;

namespace P2PNet
{
    /// <summary>
    /// Steamworks.NET(com.rlabrecque.steamworks.net)으로 구현한 <see cref="ISteamPlatform"/>.
    /// 로비는 ISteamMatchmaking, 게임 데이터는 ISteamNetworkingMessages(Steam Datagram Relay)를 씁니다.
    ///
    /// - 이 어셈블리(P2PNet.Steam)는 Steamworks.NET 패키지가 프로젝트에 있을 때만 컴파일됩니다(asmdef의 versionDefines).
    ///   로드되면 <see cref="NetworkManager.SteamPlatformFactory"/>에 자신을 등록합니다.
    /// - 게임이 이미 Steam을 초기화했으면(SteamManager 등) 그대로 쓰고, 종료할 때 Steam을 내리지 않습니다.
    ///   초기화돼 있지 않으면 여기서 SteamAPI.Init을 하고, 앱이 끝날 때(에디터는 플레이 모드를 나갈 때) Shutdown합니다.
    /// - 프로세스에 하나만 둡니다(<see cref="Shared"/>). 모든 호출은 메인 스레드에서 합니다.
    /// </summary>
    public sealed class SteamworksPlatform : ISteamPlatform, IDisposable
    {
        private const double InitRetrySeconds = 2;
        private const int ReceiveBatch = 64;
        private const int MaxReceiveBytes = 64 * 1024;
        private const int LobbyValueBufferBytes = Constants.k_cubChatMetadataMax;
        private const int LobbyKeyBufferBytes = Constants.k_nMaxLobbyKeyLength + 1;

        private static SteamworksPlatform _shared;

        /// <summary>프로세스 공용 인스턴스. 처음 쓸 때 만듭니다.</summary>
        public static SteamworksPlatform Shared => _shared ??= new SteamworksPlatform();

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
        private static void Register()
        {
            // Domain Reload가 꺼진 에디터: 이전 플레이의 인스턴스가 남아 있으면 정리합니다.
            _shared?.Dispose();
            _shared = null;
            NetworkManager.SteamPlatformFactory = () => Shared;
            Application.quitting -= OnQuitting;
            Application.quitting += OnQuitting;
        }

        private static void OnQuitting()
        {
            _shared?.Dispose();
            _shared = null;
        }

        private readonly List<object> _calls = new List<object>();
        private readonly List<Action> _deferred = new List<Action>();
        private readonly List<Action> _deferredBuffer = new List<Action>();
        private readonly Queue<KeyValuePair<SteamLobbyQuery, Action<SteamLobbyResult, IReadOnlyList<ulong>>>> _searches =
            new Queue<KeyValuePair<SteamLobbyQuery, Action<SteamLobbyResult, IReadOnlyList<ulong>>>>();
        private readonly Dictionary<ulong, SteamNetworkingIdentity> _identities = new Dictionary<ulong, SteamNetworkingIdentity>();
        private readonly IntPtr[] _messagePointers = new IntPtr[ReceiveBatch];

        private Callback<LobbyDataUpdate_t> _lobbyDataUpdate;
        private Callback<LobbyChatUpdate_t> _lobbyChatUpdate;
        private Callback<GameLobbyJoinRequested_t> _lobbyJoinRequested;
        private Callback<LobbyKicked_t> _lobbyKicked;
        private Callback<SteamNetworkingMessagesSessionRequest_t> _sessionRequest;
        private Callback<SteamNetworkingMessagesSessionFailed_t> _sessionFailed;

        private bool _ready;
        private bool _ownsSteam;
        private bool _disposed;
        private bool _initFailureLogged;
        private double _nextInitAttempt;
        private bool _searching;
        private bool _receiving;
        private ulong _localId;
        private byte[] _sendBuffer = new byte[2048];
        private GCHandle _sendHandle;
        private byte[] _receiveBuffer = new byte[2048];

        private SteamworksPlatform()
        {
            _sendHandle = GCHandle.Alloc(_sendBuffer, GCHandleType.Pinned);
        }

        public event Action<ulong> LobbyDataChanged;
        public event Action<ulong, ulong, SteamMemberChange> LobbyMemberChanged;
        public event Action<ulong> LobbyJoinRequested;
        public event Action<ulong> LobbyConnectionLost;
        public event Action<ulong> SessionRequested;
        public event Action<ulong> SessionFailed;

        /// <summary>이 인스턴스가 SteamAPI.Init을 했는지(게임이 먼저 초기화했으면 false).</summary>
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

        public string LocalName => IsAvailable ? SteamFriends.GetPersonaName() : string.Empty;

        private void TryInitialize()
        {
            double now = Time.realtimeSinceStartupAsDouble;
            if (now < _nextInitAttempt) return;
            _nextInitAttempt = now + InitRetrySeconds;
            try
            {
                if (CallbackDispatcher.IsInitialized)
                {
                    _ownsSteam = false; // 게임이 이미 초기화했습니다.
                }
                else
                {
                    var result = SteamAPI.InitEx(out string error);
                    if (result != ESteamAPIInitResult.k_ESteamAPIInitResult_OK)
                    {
                        if (!_initFailureLogged)
                        {
                            _initFailureLogged = true;
                            Debug.LogWarning($"[P2PNet] Steam could not be initialized ({result}): {error}. " +
                                             "Is the Steam client running and logged in, and is steam_appid.txt in the project/game folder?");
                        }
                        return;
                    }
                    _ownsSteam = true;
                }
            }
            catch (DllNotFoundException ex)
            {
                if (!_initFailureLogged)
                {
                    _initFailureLogged = true;
                    Debug.LogError("[P2PNet] The Steam native library could not be loaded: " + ex.Message);
                }
                return;
            }

            _localId = (ulong)SteamUser.GetSteamID();
            _lobbyDataUpdate = Callback<LobbyDataUpdate_t>.Create(OnLobbyDataUpdate);
            _lobbyChatUpdate = Callback<LobbyChatUpdate_t>.Create(OnLobbyChatUpdate);
            _lobbyJoinRequested = Callback<GameLobbyJoinRequested_t>.Create(OnLobbyJoinRequested);
            _lobbyKicked = Callback<LobbyKicked_t>.Create(OnLobbyKicked);
            _sessionRequest = Callback<SteamNetworkingMessagesSessionRequest_t>.Create(OnSessionRequest);
            _sessionFailed = Callback<SteamNetworkingMessagesSessionFailed_t>.Create(OnSessionFailed);
            // 릴레이 네트워크 접속을 미리 시작해서 첫 연결이 빨리 맺어지게 합니다.
            SteamNetworkingUtils.InitRelayNetworkAccess();
            _ready = true;
            _initFailureLogged = false;
            Debug.Log($"[P2PNet] Steam ready: {SteamFriends.GetPersonaName()} ({_localId}), app {SteamUtils.GetAppID()}" +
                      (_ownsSteam ? string.Empty : " (initialized by the game)"));
        }

        public void Dispose()
        {
            if (_disposed) return;
            _disposed = true;
            _lobbyDataUpdate?.Dispose();
            _lobbyChatUpdate?.Dispose();
            _lobbyJoinRequested?.Dispose();
            _lobbyKicked?.Dispose();
            _sessionRequest?.Dispose();
            _sessionFailed?.Dispose();
            _calls.Clear();
            _deferred.Clear();
            _searches.Clear();
            if (_sendHandle.IsAllocated) _sendHandle.Free();
            if (_ready && _ownsSteam)
            {
                try
                {
                    SteamAPI.Shutdown();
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
            SteamAPI.RunCallbacks();
            if (_deferred.Count == 0) return;
            _deferredBuffer.Clear();
            _deferredBuffer.AddRange(_deferred);
            _deferred.Clear();
            foreach (var action in _deferredBuffer) Invoke(action);
            _deferredBuffer.Clear();
        }

        /// <summary>콜백은 Poll 안에서만 부릅니다. 바로 실패한 요청의 결과도 다음 Poll로 미룹니다.</summary>
        private void Defer(Action action) => _deferred.Add(action);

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

        // ---- 로비 ----

        public void CreateLobby(SteamLobbyType type, int maxMembers, Action<SteamLobbyResult, ulong> done)
        {
            if (!IsAvailable)
            {
                Defer(() => done(SteamLobbyResult.NoConnection, 0));
                return;
            }
            var handle = SteamMatchmaking.CreateLobby((ELobbyType)(int)type, maxMembers);
            if (handle == SteamAPICall_t.Invalid)
            {
                Defer(() => done(SteamLobbyResult.Error, 0));
                return;
            }
            CallResult<LobbyCreated_t> call = null;
            call = CallResult<LobbyCreated_t>.Create((result, ioFailure) =>
            {
                _calls.Remove(call);
                if (ioFailure) done(SteamLobbyResult.Error, 0);
                else if (result.m_eResult == EResult.k_EResultOK) done(SteamLobbyResult.Ok, result.m_ulSteamIDLobby);
                else done(FromResult(result.m_eResult), 0);
            });
            _calls.Add(call);
            call.Set(handle);
        }

        public void JoinLobby(ulong lobby, Action<SteamLobbyResult> done)
        {
            if (!IsAvailable)
            {
                Defer(() => done(SteamLobbyResult.NoConnection));
                return;
            }
            var handle = SteamMatchmaking.JoinLobby(new CSteamID(lobby));
            if (handle == SteamAPICall_t.Invalid)
            {
                Defer(() => done(SteamLobbyResult.Error));
                return;
            }
            CallResult<LobbyEnter_t> call = null;
            call = CallResult<LobbyEnter_t>.Create((result, ioFailure) =>
            {
                _calls.Remove(call);
                done(ioFailure ? SteamLobbyResult.Error : FromEnterResponse((EChatRoomEnterResponse)result.m_EChatRoomEnterResponse));
            });
            _calls.Add(call);
            call.Set(handle);
        }

        public void LeaveLobby(ulong lobby)
        {
            if (_ready && lobby != 0) SteamMatchmaking.LeaveLobby(new CSteamID(lobby));
        }

        public void RequestLobbyList(SteamLobbyQuery query, Action<SteamLobbyResult, IReadOnlyList<ulong>> done)
        {
            if (!IsAvailable)
            {
                Defer(() => done(SteamLobbyResult.NoConnection, Array.Empty<ulong>()));
                return;
            }
            // Steam은 한 번에 검색 하나만 처리합니다(새 검색이 이전 검색을 취소함). 차례대로 보냅니다.
            _searches.Enqueue(new KeyValuePair<SteamLobbyQuery, Action<SteamLobbyResult, IReadOnlyList<ulong>>>(query, done));
            StartNextSearch();
        }

        private void StartNextSearch()
        {
            while (!_searching && _searches.Count > 0)
            {
                var next = _searches.Dequeue();
                var query = next.Key;
                var done = next.Value;
                foreach (var filter in query.Filters)
                    SteamMatchmaking.AddRequestLobbyListStringFilter(filter.Key, filter.Value, ELobbyComparison.k_ELobbyComparisonEqual);
                SteamMatchmaking.AddRequestLobbyListDistanceFilter((ELobbyDistanceFilter)(int)query.Distance);
                SteamMatchmaking.AddRequestLobbyListResultCountFilter(Math.Max(1, query.MaxResults));
                var handle = SteamMatchmaking.RequestLobbyList();
                if (handle == SteamAPICall_t.Invalid)
                {
                    Defer(() => done(SteamLobbyResult.Error, Array.Empty<ulong>()));
                    continue;
                }
                _searching = true;
                CallResult<LobbyMatchList_t> call = null;
                call = CallResult<LobbyMatchList_t>.Create((result, ioFailure) =>
                {
                    _calls.Remove(call);
                    _searching = false;
                    try
                    {
                        if (ioFailure)
                        {
                            done(SteamLobbyResult.Error, Array.Empty<ulong>());
                        }
                        else
                        {
                            var lobbies = new List<ulong>((int)result.m_nLobbiesMatching);
                            for (int i = 0; i < result.m_nLobbiesMatching; i++)
                            {
                                var id = SteamMatchmaking.GetLobbyByIndex(i);
                                if (id.IsValid()) lobbies.Add((ulong)id);
                            }
                            done(SteamLobbyResult.Ok, lobbies);
                        }
                    }
                    finally
                    {
                        StartNextSearch();
                    }
                });
                _calls.Add(call);
                call.Set(handle);
            }
        }

        public ulong GetLobbyOwner(ulong lobby) => _ready ? (ulong)SteamMatchmaking.GetLobbyOwner(new CSteamID(lobby)) : 0;

        public bool SetLobbyOwner(ulong lobby, ulong newOwner) =>
            _ready && SteamMatchmaking.SetLobbyOwner(new CSteamID(lobby), new CSteamID(newOwner));

        public int GetLobbyMemberLimit(ulong lobby) => _ready ? SteamMatchmaking.GetLobbyMemberLimit(new CSteamID(lobby)) : 0;

        public int GetLobbyMemberCount(ulong lobby) => _ready ? SteamMatchmaking.GetNumLobbyMembers(new CSteamID(lobby)) : 0;

        public void GetLobbyMembers(ulong lobby, List<ulong> members)
        {
            members.Clear();
            if (!_ready) return;
            var id = new CSteamID(lobby);
            int count = SteamMatchmaking.GetNumLobbyMembers(id);
            for (int i = 0; i < count; i++)
            {
                ulong member = (ulong)SteamMatchmaking.GetLobbyMemberByIndex(id, i);
                if (member != 0) members.Add(member);
            }
        }

        public string GetLobbyData(ulong lobby, string key) =>
            _ready ? SteamMatchmaking.GetLobbyData(new CSteamID(lobby), key) ?? string.Empty : string.Empty;

        public void GetLobbyData(ulong lobby, List<KeyValuePair<string, string>> data)
        {
            data.Clear();
            if (!_ready) return;
            var id = new CSteamID(lobby);
            int count = SteamMatchmaking.GetLobbyDataCount(id);
            for (int i = 0; i < count; i++)
                if (SteamMatchmaking.GetLobbyDataByIndex(id, i, out string key, LobbyKeyBufferBytes, out string value, LobbyValueBufferBytes) && !string.IsNullOrEmpty(key))
                    data.Add(new KeyValuePair<string, string>(key, value ?? string.Empty));
        }

        public bool SetLobbyData(ulong lobby, string key, string value) =>
            _ready && SteamMatchmaking.SetLobbyData(new CSteamID(lobby), key, value ?? string.Empty);

        public bool DeleteLobbyData(ulong lobby, string key) => _ready && SteamMatchmaking.DeleteLobbyData(new CSteamID(lobby), key);

        public string GetLobbyMemberData(ulong lobby, ulong member, string key) =>
            _ready ? SteamMatchmaking.GetLobbyMemberData(new CSteamID(lobby), new CSteamID(member), key) ?? string.Empty : string.Empty;

        public void SetLobbyMemberData(ulong lobby, string key, string value)
        {
            if (_ready) SteamMatchmaking.SetLobbyMemberData(new CSteamID(lobby), key, value ?? string.Empty);
        }

        public bool SetLobbyJoinable(ulong lobby, bool joinable) => _ready && SteamMatchmaking.SetLobbyJoinable(new CSteamID(lobby), joinable);

        public string GetMemberName(ulong member)
        {
            if (!_ready || member == 0) return string.Empty;
            if (member == _localId) return SteamFriends.GetPersonaName();
            var id = new CSteamID(member);
            string name = SteamFriends.GetFriendPersonaName(id);
            if (!string.IsNullOrEmpty(name) && name != "[unknown]") return name;
            // 아직 모르는 사용자: Steam에 요청해 두고 다음에 다시 물어봅니다.
            SteamFriends.RequestUserInformation(id, true);
            return string.Empty;
        }

        public bool InviteToLobby(ulong lobby, ulong user) =>
            _ready && user != 0 && SteamMatchmaking.InviteUserToLobby(new CSteamID(lobby), new CSteamID(user));

        public bool OpenInviteDialog(ulong lobby)
        {
            if (!_ready || !SteamUtils.IsOverlayEnabled()) return false;
            SteamFriends.ActivateGameOverlayInviteDialog(new CSteamID(lobby));
            return true;
        }

        private void OnLobbyDataUpdate(LobbyDataUpdate_t update)
        {
            if (update.m_bSuccess != 0) LobbyDataChanged?.Invoke(update.m_ulSteamIDLobby);
        }

        private void OnLobbyChatUpdate(LobbyChatUpdate_t update)
        {
            var flags = (EChatMemberStateChange)update.m_rgfChatMemberStateChange;
            SteamMemberChange change;
            if ((flags & EChatMemberStateChange.k_EChatMemberStateChangeEntered) != 0) change = SteamMemberChange.Entered;
            else if ((flags & (EChatMemberStateChange.k_EChatMemberStateChangeKicked | EChatMemberStateChange.k_EChatMemberStateChangeBanned)) != 0) change = SteamMemberChange.Kicked;
            else if ((flags & EChatMemberStateChange.k_EChatMemberStateChangeDisconnected) != 0) change = SteamMemberChange.Disconnected;
            else change = SteamMemberChange.Left;
            LobbyMemberChanged?.Invoke(update.m_ulSteamIDLobby, update.m_ulSteamIDUserChanged, change);
        }

        private void OnLobbyJoinRequested(GameLobbyJoinRequested_t request) => LobbyJoinRequested?.Invoke((ulong)request.m_steamIDLobby);

        private void OnLobbyKicked(LobbyKicked_t kicked) => LobbyConnectionLost?.Invoke(kicked.m_ulSteamIDLobby);

        private static SteamLobbyResult FromResult(EResult result)
        {
            switch (result)
            {
                case EResult.k_EResultNoConnection: return SteamLobbyResult.NoConnection;
                case EResult.k_EResultTimeout: return SteamLobbyResult.Timeout;
                case EResult.k_EResultLimitExceeded:
                case EResult.k_EResultRateLimitExceeded: return SteamLobbyResult.RateLimited;
                case EResult.k_EResultAccessDenied: return SteamLobbyResult.NotAllowed;
                default: return SteamLobbyResult.Error;
            }
        }

        private static SteamLobbyResult FromEnterResponse(EChatRoomEnterResponse response)
        {
            switch (response)
            {
                case EChatRoomEnterResponse.k_EChatRoomEnterResponseSuccess: return SteamLobbyResult.Ok;
                case EChatRoomEnterResponse.k_EChatRoomEnterResponseDoesntExist: return SteamLobbyResult.NotFound;
                case EChatRoomEnterResponse.k_EChatRoomEnterResponseFull: return SteamLobbyResult.Full;
                case EChatRoomEnterResponse.k_EChatRoomEnterResponseBanned:
                case EChatRoomEnterResponse.k_EChatRoomEnterResponseCommunityBan:
                case EChatRoomEnterResponse.k_EChatRoomEnterResponseMemberBlockedYou:
                case EChatRoomEnterResponse.k_EChatRoomEnterResponseYouBlockedMember: return SteamLobbyResult.Banned;
                case EChatRoomEnterResponse.k_EChatRoomEnterResponseRatelimitExceeded: return SteamLobbyResult.RateLimited;
                case EChatRoomEnterResponse.k_EChatRoomEnterResponseNotAllowed:
                case EChatRoomEnterResponse.k_EChatRoomEnterResponseLimited:
                case EChatRoomEnterResponse.k_EChatRoomEnterResponseClanDisabled: return SteamLobbyResult.NotAllowed;
                default: return SteamLobbyResult.Error;
            }
        }

        // ---- P2P 메시지 ----

        private SteamNetworkingIdentity IdentityOf(ulong remote)
        {
            if (_identities.TryGetValue(remote, out var identity)) return identity;
            if (_identities.Count > 256) _identities.Clear();
            identity = new SteamNetworkingIdentity();
            identity.SetSteamID64(remote);
            _identities[remote] = identity;
            return identity;
        }

        public bool SendMessage(ulong remote, int channel, ReadOnlySpan<byte> data, bool reliable)
        {
            if (!_ready || remote == 0 || data.Length == 0) return false;
            if (data.Length > _sendBuffer.Length)
            {
                // 고정(pinned)된 버퍼라 크기를 바꾸려면 다시 고정해야 합니다.
                _sendHandle.Free();
                _sendBuffer = new byte[Math.Max(data.Length, _sendBuffer.Length * 2)];
                _sendHandle = GCHandle.Alloc(_sendBuffer, GCHandleType.Pinned);
            }
            data.CopyTo(_sendBuffer);
            // 끊긴 세션은 다음 전송에서 다시 맺습니다. 그 사이에 사라진 reliable 메시지는 SessionFailed를 받은 쪽이 다시 보냅니다.
            int flags = (reliable ? Constants.k_nSteamNetworkingSend_ReliableNoNagle : Constants.k_nSteamNetworkingSend_UnreliableNoNagle)
                        | Constants.k_nSteamNetworkingSend_AutoRestartBrokenSession;
            var identity = IdentityOf(remote);
            var result = SteamNetworkingMessages.SendMessageToUser(ref identity, _sendHandle.AddrOfPinnedObject(), (uint)data.Length, flags, channel);
            return result == EResult.k_EResultOK;
        }

        public void ReceiveMessages(int channel, SteamMessageHandler handler)
        {
            if (!_ready || _receiving) return; // 처리기 안에서 다시 부르면 수신 버퍼가 겹칩니다.
            _receiving = true;
            try
            {
                while (true)
                {
                    int count = SteamNetworkingMessages.ReceiveMessagesOnChannel(channel, _messagePointers, ReceiveBatch);
                    if (count <= 0) break;
                    for (int i = 0; i < count; i++)
                    {
                        IntPtr pointer = _messagePointers[i];
                        try
                        {
                            var message = SteamNetworkingMessage_t.FromIntPtr(pointer);
                            int size = message.m_cbSize;
                            if (size <= 0 || size > MaxReceiveBytes || message.m_pData == IntPtr.Zero) continue;
                            if (size > _receiveBuffer.Length) _receiveBuffer = new byte[Math.Max(size, _receiveBuffer.Length * 2)];
                            Marshal.Copy(message.m_pData, _receiveBuffer, 0, size);
                            ulong remote = message.m_identityPeer.GetSteamID64();
                            if (remote == 0) continue;
                            bool reliable = (message.m_nFlags & Constants.k_nSteamNetworkingSend_Reliable) != 0;
                            handler(remote, new ReadOnlyMemory<byte>(_receiveBuffer, 0, size), reliable);
                        }
                        catch (Exception ex)
                        {
                            Debug.LogException(ex);
                        }
                        finally
                        {
                            SteamNetworkingMessage_t.Release(pointer);
                        }
                    }
                    if (count < ReceiveBatch) break;
                }
            }
            finally
            {
                _receiving = false;
            }
        }

        public void AcceptSession(ulong remote)
        {
            if (!_ready || remote == 0) return;
            var identity = IdentityOf(remote);
            SteamNetworkingMessages.AcceptSessionWithUser(ref identity);
        }

        public void CloseSession(ulong remote)
        {
            if (!_ready || remote == 0) return;
            var identity = IdentityOf(remote);
            SteamNetworkingMessages.CloseSessionWithUser(ref identity);
        }

        public int GetPingMs(ulong remote)
        {
            if (!_ready || remote == 0) return -1;
            var identity = IdentityOf(remote);
            var state = SteamNetworkingMessages.GetSessionConnectionInfo(ref identity, out _, out var status);
            return state == ESteamNetworkingConnectionState.k_ESteamNetworkingConnectionState_Connected ? status.m_nPing : -1;
        }

        private void OnSessionRequest(SteamNetworkingMessagesSessionRequest_t request)
        {
            var identity = request.m_identityRemote;
            ulong remote = identity.GetSteamID64();
            if (remote != 0) SessionRequested?.Invoke(remote);
        }

        private void OnSessionFailed(SteamNetworkingMessagesSessionFailed_t failed)
        {
            var identity = failed.m_info.m_identityRemote;
            ulong remote = identity.GetSteamID64();
            if (remote != 0) SessionFailed?.Invoke(remote);
        }
    }
}
