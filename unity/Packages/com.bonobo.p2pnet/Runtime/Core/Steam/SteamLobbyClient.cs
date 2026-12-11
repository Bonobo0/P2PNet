using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.Threading;
using System.Threading.Tasks;

namespace P2PNet
{
    /// <summary>
    /// Steam 로비에 들어간 결과. <see cref="SteamRoomConnection"/>에 넘겨 룸 연결을 시작합니다.
    /// 연결을 만들지 않을 거면 <see cref="SteamLobbyClient.Abandon"/>으로 로비를 떠나야 합니다.
    /// </summary>
    public sealed class SteamRoomTicket
    {
        /// <summary>Steam 로비 ID (SteamID64).</summary>
        public ulong LobbyId;

        /// <summary>입장 시점의 룸 정보.</summary>
        public RoomSummary Room;

        /// <summary>이 피어가 만든 로비인지(호스트로 시작).</summary>
        public bool Created;

        /// <summary>이번 입장을 구분하는 값. 멤버 데이터에 이미 적혀 있습니다.</summary>
        internal string Nonce;

        /// <summary>비밀번호 룸의 룸 키(<see cref="SteamLobbyData.DerivePasswordKey"/>). 호스트가 되면 입장 증명을 확인하는 데 씁니다.</summary>
        internal byte[] PasswordKey;
    }

    /// <summary>
    /// Task가 완료된 그 스레드에서 이어지는 코드를 바로 실행하는 await. 일반 await는 이어지는 코드를 SynchronizationContext로
    /// 보내고, ConfigureAwait(false)는 Unity 메인 스레드처럼 SynchronizationContext가 있는 스레드에서 완료되면 스레드 풀로 보냅니다.
    /// 어느 쪽도 "Steam 콜백을 처리한 스레드에서 다음 Steam 호출을 한다"를 보장하지 않습니다.
    /// </summary>
    internal readonly struct InlineAwaitable<T>
    {
        private readonly Task<T> _task;

        public InlineAwaitable(Task<T> task) => _task = task;

        public Awaiter GetAwaiter() => new Awaiter(_task);

        public readonly struct Awaiter : System.Runtime.CompilerServices.INotifyCompletion
        {
            private readonly Task<T> _task;

            public Awaiter(Task<T> task) => _task = task;

            public bool IsCompleted => _task.IsCompleted;

            public T GetResult() => _task.GetAwaiter().GetResult();

            public void OnCompleted(Action continuation) =>
                _task.ContinueWith((_, state) => ((Action)state)(), continuation, CancellationToken.None,
                    TaskContinuationOptions.ExecuteSynchronously, TaskScheduler.Default);
        }
    }

    internal static class InlineAwaitExtensions
    {
        public static InlineAwaitable<T> Inline<T>(this Task<T> task) => new InlineAwaitable<T>(task);
    }

    /// <summary>
    /// Steam 모드의 로비 클라이언트 (<see cref="LobbyClient"/>에 해당). 룸 생성/목록/코드 참가/빠른 참가/초대 참가를 Steam 로비로 합니다.
    /// 오류는 서버 모드와 같은 <see cref="LobbyException"/> 코드로 알립니다.
    ///
    /// 스레드: 만든 스레드에서만 쓰고, 그 스레드에서 <see cref="ISteamPlatform.Poll"/>과 <see cref="Update"/>를 부릅니다.
    /// 요청의 나머지 단계(로비 데이터 쓰기 등)는 Poll/Update 안에서 이어서 실행되고, 반환한 Task도 그 안에서 완료됩니다.
    /// SynchronizationContext나 스레드 풀을 거치지 않으므로 Steam API가 다른 스레드에서 불리지 않습니다.
    /// </summary>
    public sealed class SteamLobbyClient
    {
        private readonly int _threadId = Environment.CurrentManagedThreadId;
        private readonly ISteamPlatform _platform;
        private readonly List<PendingCall> _pending = new List<PendingCall>();
        private readonly List<KeyValuePair<string, string>> _dataBuffer = new List<KeyValuePair<string, string>>();
        private readonly List<ulong> _banBuffer = new List<ulong>();
        private readonly List<SteamDenial> _deniedBuffer = new List<SteamDenial>();

        public SteamLobbyClient(ISteamPlatform platform, string appKey)
        {
            _platform = platform ?? throw new ArgumentNullException(nameof(platform));
            if (string.IsNullOrEmpty(appKey)) throw new ArgumentException("appKey is required", nameof(appKey));
            AppKey = appKey;
        }

        public ISteamPlatform Platform => _platform;

        /// <summary>로비 검색 네임스페이스. 같은 앱 키로 만든 룸만 목록/코드 참가/빠른 참가에 나옵니다.</summary>
        public string AppKey { get; }

        /// <summary>Steam 요청 하나의 시간 제한.</summary>
        public TimeSpan RequestTimeout { get; set; } = TimeSpan.FromSeconds(15);

        /// <summary>
        /// 비밀번호 룸과 친구 전용/비공개 룸에 참가할 때 호스트의 입장 판정을 기다리는 시간.
        /// 호스트는 친구 관계를 확인하는 데 최대 <see cref="SteamSettings.AdmissionWaitSeconds"/>를 씁니다.
        /// </summary>
        public TimeSpan AdmissionTimeout { get; set; } = TimeSpan.FromSeconds(20);

        /// <summary>룸 목록과 빠른 참가의 검색 거리. 룸 코드 참가는 항상 전 세계에서 찾습니다.</summary>
        public SteamLobbyDistance Distance { get; set; } = SteamLobbyDistance.Default;

        /// <summary>
        /// 진행 중인 요청의 시간 제한과 다른 스레드에서 요청한 취소를 처리합니다. <see cref="ISteamPlatform.Poll"/> 뒤에 매 프레임 호출합니다.
        /// </summary>
        public void Update()
        {
            if (_pending.Count == 0) return;
            long now = Stopwatch.GetTimestamp();
            for (int i = _pending.Count - 1; i >= 0; i--)
            {
                if (i >= _pending.Count) continue;
                var call = _pending[i];
                if (call.CancelRequested) call.Cancel();
                else if (now >= call.Deadline) call.TimeOut();
            }
        }

        // ---- 룸 API ----

        /// <summary>
        /// Steam 로비를 만들고 룸 정보를 적습니다. 만든 쪽이 호스트가 됩니다.
        /// <see cref="CreateRoomOptions.Password"/>를 주면 비밀번호 룸이 됩니다. 로비 데이터에는 솔트만 적고, 호스트가 참가자의
        /// 입장 증명(비밀번호에서 만든 키의 HMAC)을 확인합니다. <see cref="CreateRoomOptions.SteamLobbyType"/>이 FriendsOnly나
        /// Private면 호스트는 멤버 누군가의 Steam 친구만 받아들입니다.
        /// </summary>
        public async Task<SteamRoomTicket> CreateRoomAsync(CreateRoomOptions options = null, CancellationToken cancellationToken = default)
        {
            options ??= new CreateRoomOptions();
            RequireAvailable();
            string password = string.IsNullOrEmpty(options.Password) ? null : options.Password;
            if (password != null && password.Length > SteamLobbyData.MaxPasswordLength)
                throw Invalid($"password must be at most {SteamLobbyData.MaxPasswordLength} characters");
            int maxPlayers = options.MaxPlayers ?? ProtocolLimits.MaxPlayersPerRoom;
            if (maxPlayers < ProtocolLimits.MinPlayersPerRoom || maxPlayers > ProtocolLimits.MaxPlayersPerRoom)
                throw Invalid($"maxPlayers must be between {ProtocolLimits.MinPlayersPerRoom} and {ProtocolLimits.MaxPlayersPerRoom}");
            string metadataError = RoomMetadata.Validate(options.Metadata);
            if (metadataError != null) throw Invalid(metadataError);
            string name = SteamLobbyData.SanitizeName(options.Name) ?? SteamLobbyData.SanitizeName(_platform.LocalName + "'s room") ?? "Room";
            var type = options.SteamLobbyType ?? SteamLobbyType.Public;

            var created = await Call<(SteamLobbyResult Result, ulong Lobby)>(
                done => _platform.CreateLobby(type, maxPlayers, (result, id) => done((result, id))),
                late => { if (late.Result == SteamLobbyResult.Ok) _platform.LeaveLobby(late.Lobby); },
                cancellationToken).Inline();
            if (created.Result != SteamLobbyResult.Ok) throw ToException(created.Result, "could not create the Steam lobby");

            ulong lobby = created.Lobby;
            try
            {
                byte[] passwordKey = null;
                string salt = null;
                if (password != null)
                {
                    salt = SteamLobbyData.NewSalt();
                    SteamLobbyData.TryParseSalt(salt, out byte[] saltBytes);
                    passwordKey = SteamLobbyData.DerivePasswordKey(password, saltBytes);
                }
                string nonce = SteamLobbyData.NewNonce();
                _platform.SetLobbyMemberData(lobby, SteamLobbyData.MemberKeyJoin, SteamLobbyData.FormatJoin(nonce));
                SetData(lobby, SteamLobbyData.KeyApp, AppKey);
                SetData(lobby, SteamLobbyData.KeyVersion, ProtocolInfo.Version.ToString(CultureInfo.InvariantCulture));
                SetData(lobby, SteamLobbyData.KeyCode, SteamLobbyData.NewCode());
                SetData(lobby, SteamLobbyData.KeyName, name);
                SetData(lobby, SteamLobbyData.KeyOpen, (options.IsOpen ?? true) ? "1" : "0");
                SetData(lobby, SteamLobbyData.KeyVisible, (options.IsVisible ?? true) ? "1" : "0");
                SetData(lobby, SteamLobbyData.KeyType, SteamLobbyData.FormatType(type));
                if (salt != null) SetData(lobby, SteamLobbyData.KeyPassword, salt);
                if (options.Metadata != null)
                    foreach (var pair in options.Metadata)
                        SetData(lobby, SteamLobbyData.EncodeMetadataKey(pair.Key), pair.Value ?? string.Empty);
                // 상태를 마지막에 씁니다. 상태가 보이는 시점에는 나머지 룸 정보가 이미 있습니다.
                SetData(lobby, SteamLobbyData.KeyState, SteamRoomState.Initial(_platform.LocalId, nonce).Encode());
                if (options.IsOpen == false) _platform.SetLobbyJoinable(lobby, false);
                return new SteamRoomTicket
                {
                    LobbyId = lobby, Created = true, Nonce = nonce, PasswordKey = passwordKey,
                    Room = SteamLobbyData.ReadSummary(_platform, lobby, _dataBuffer),
                };
            }
            catch
            {
                _platform.LeaveLobby(lobby);
                throw;
            }
        }

        /// <summary>로비 ID로 참가합니다(초대 수락, 친구 목록에서 참가, 룸 목록의 <see cref="RoomSummary.RoomId"/>).</summary>
        public Task<SteamRoomTicket> JoinLobbyAsync(ulong lobbyId, CancellationToken cancellationToken = default) =>
            JoinLobbyAsync(lobbyId, null, cancellationToken);

        /// <summary>
        /// 로비 ID로 참가합니다. 비밀번호 룸이면 password가 필요합니다(없거나 틀리면 wrong_password, 너무 많이 틀려 잠기면 rate_limited).
        /// 비밀번호 룸과 친구 전용/비공개 룸은 호스트가 입장을 받아들일 때까지 기다렸다가 완료됩니다
        /// (멤버 누구의 친구도 아니면 friends_only 또는 invite_only).
        /// </summary>
        public async Task<SteamRoomTicket> JoinLobbyAsync(ulong lobbyId, string password, CancellationToken cancellationToken = default)
        {
            RequireAvailable();
            if (lobbyId == 0) throw Invalid("lobby id is required");
            var result = await Call<SteamLobbyResult>(
                done => _platform.JoinLobby(lobbyId, done),
                late => { if (late == SteamLobbyResult.Ok) _platform.LeaveLobby(lobbyId); },
                cancellationToken).Inline();
            if (result != SteamLobbyResult.Ok) throw ToException(result, "could not join the Steam lobby");
            try
            {
                // 이 앱의 P2PNet 룸인지, 프로토콜이 맞는지, 강퇴된 계정인지 확인합니다. 호스트도 같은 검사를 다시 합니다.
                string versionText = _platform.GetLobbyData(lobbyId, SteamLobbyData.KeyVersion);
                if (string.IsNullOrEmpty(versionText) || _platform.GetLobbyData(lobbyId, SteamLobbyData.KeyApp) != AppKey)
                    throw new LobbyException(404, "room_not_found", "the Steam lobby is not a room of this app");
                if (!int.TryParse(versionText, NumberStyles.None, CultureInfo.InvariantCulture, out int version) || version != ProtocolInfo.Version)
                    throw new LobbyException(409, "protocol_mismatch", $"the room uses protocol {versionText}, this client uses {ProtocolInfo.Version}");
                SteamLobbyData.ParseBans(_platform.GetLobbyData(lobbyId, SteamLobbyData.KeyBans), _banBuffer);
                if (_banBuffer.Contains(_platform.LocalId))
                    throw new LobbyException(403, "banned", "this account was kicked from the room");

                byte[] passwordKey = null;
                string salt = _platform.GetLobbyData(lobbyId, SteamLobbyData.KeyPassword);
                if (!string.IsNullOrEmpty(salt))
                {
                    if (!SteamLobbyData.TryParseSalt(salt, out byte[] saltBytes))
                        throw new LobbyException(0, "steam_error", "the room's password data is malformed");
                    if (string.IsNullOrEmpty(password)) throw new LobbyException(403, "wrong_password", "this room requires a password");
                    if (password.Length > SteamLobbyData.MaxPasswordLength) throw new LobbyException(403, "wrong_password", "wrong password");
                    passwordKey = SteamLobbyData.DerivePasswordKey(password, saltBytes);
                }
                var type = SteamLobbyData.ReadType(_platform, lobbyId);

                string nonce = SteamLobbyData.NewNonce();
                // 증명을 입장 표시보다 먼저 씁니다. 호스트가 입장 표시를 볼 때는 증명도 이미 와 있습니다.
                _platform.SetLobbyMemberData(lobbyId, SteamLobbyData.MemberKeyProof,
                    passwordKey != null ? SteamLobbyData.ComputeJoinProof(passwordKey, lobbyId, _platform.LocalId, nonce) : string.Empty);
                _platform.SetLobbyMemberData(lobbyId, SteamLobbyData.MemberKeyJoin, SteamLobbyData.FormatJoin(nonce));
                if (passwordKey != null || SteamLobbyData.IsRestricted(type))
                    await AwaitAdmissionAsync(lobbyId, nonce, type, cancellationToken).Inline();
                return new SteamRoomTicket
                {
                    LobbyId = lobbyId, Nonce = nonce, PasswordKey = passwordKey,
                    Room = SteamLobbyData.ReadSummary(_platform, lobbyId, _dataBuffer),
                };
            }
            catch
            {
                _platform.LeaveLobby(lobbyId);
                throw;
            }
        }

        /// <summary>룸 코드로 참가합니다. 검색에 나오는 로비(Public, Invisible)만 찾을 수 있습니다.</summary>
        public Task<SteamRoomTicket> JoinByCodeAsync(string code, CancellationToken cancellationToken = default) =>
            JoinByCodeAsync(code, null, cancellationToken);

        /// <summary>룸 코드로 참가합니다. 비밀번호 룸이면 password가 필요합니다.</summary>
        public async Task<SteamRoomTicket> JoinByCodeAsync(string code, string password, CancellationToken cancellationToken = default)
        {
            RequireAvailable();
            string normalized = SteamLobbyData.NormalizeCode(code);
            if (normalized == null) throw NotFound();
            var query = NewQuery(SteamLobbyDistance.Worldwide, 5);
            query.Filters.Add(new KeyValuePair<string, string>(SteamLobbyData.KeyCode, normalized));
            var lobbies = await SearchAsync(query, cancellationToken).Inline();
            if (lobbies.Count == 0) throw NotFound();
            return await JoinLobbyAsync(lobbies[0], password, cancellationToken).Inline();
        }

        /// <summary>조건에 맞는 공개 룸 중 사람이 가장 많은 룸에 참가합니다. 없으면 <see cref="QuickJoinOptions.CreateIfNone"/>으로 만듭니다.</summary>
        public async Task<SteamRoomTicket> QuickJoinAsync(QuickJoinOptions options = null, CancellationToken cancellationToken = default)
        {
            RequireAvailable();
            string filterError = RoomMetadata.Validate(options?.Filter);
            if (filterError != null) throw Invalid(filterError);
            var page = await ListRoomsAsync(new RoomListQuery { Filter = options?.Filter, Limit = 20 }, cancellationToken).Inline();
            foreach (var room in page.Rooms)
            {
                if (room.HasPassword) continue; // 비밀번호 룸은 빠른 참가 대상이 아닙니다(서버 모드와 같음).
                if (!ulong.TryParse(room.RoomId, NumberStyles.None, CultureInfo.InvariantCulture, out ulong lobby)) continue;
                try
                {
                    return await JoinLobbyAsync(lobby, cancellationToken).Inline();
                }
                catch (LobbyException ex) when (ex.ErrorCode == "room_full" || ex.ErrorCode == "room_not_found" || ex.ErrorCode == "room_closed")
                {
                    // 목록을 받은 뒤 찼거나 닫힌 룸: 다음 후보로 넘어갑니다.
                }
            }
            if (options?.CreateIfNone == null) throw new LobbyException(404, "no_room_available", "no matching room is available");

            // 다음 사람의 빠른 참가 대상이 되도록 공개/열림으로 만들고 필터를 메타데이터에 합칩니다.
            var source = options.CreateIfNone;
            var metadata = source.Metadata == null
                ? new Dictionary<string, string>(StringComparer.Ordinal)
                : new Dictionary<string, string>(source.Metadata, StringComparer.Ordinal);
            if (options.Filter != null)
                foreach (var pair in options.Filter) metadata[pair.Key] = pair.Value;
            var create = new CreateRoomOptions
            {
                Name = source.Name,
                MaxPlayers = source.MaxPlayers,
                IsVisible = true,
                IsOpen = true,
                Metadata = metadata,
                SteamLobbyType = SteamLobbyType.Public,
            };
            return await CreateRoomAsync(create, cancellationToken).Inline();
        }

        /// <summary>
        /// 공개 룸 목록(보이고, 열려 있고, 자리가 남고, 프로토콜이 같은 룸). 사람이 많은 순입니다.
        /// Steam 검색은 한 번에 최대 50개까지라 Offset + Limit이 50을 넘는 부분은 나오지 않습니다. Total은 찾은 개수입니다.
        /// </summary>
        public async Task<RoomListPage> ListRoomsAsync(RoomListQuery query = null, CancellationToken cancellationToken = default)
        {
            RequireAvailable();
            query ??= new RoomListQuery();
            string filterError = RoomMetadata.Validate(query.Filter);
            if (filterError != null) throw Invalid(filterError);
            int offset = Math.Max(0, query.Offset);
            int limit = Math.Max(1, Math.Min(query.Limit, 50));

            var search = NewQuery(Distance, Math.Min(50, offset + limit));
            search.Filters.Add(new KeyValuePair<string, string>(SteamLobbyData.KeyVersion, ProtocolInfo.Version.ToString(CultureInfo.InvariantCulture)));
            search.Filters.Add(new KeyValuePair<string, string>(SteamLobbyData.KeyVisible, "1"));
            search.Filters.Add(new KeyValuePair<string, string>(SteamLobbyData.KeyOpen, "1"));
            if (query.Filter != null)
                foreach (var pair in query.Filter)
                    search.Filters.Add(new KeyValuePair<string, string>(SteamLobbyData.EncodeMetadataKey(pair.Key), pair.Value ?? string.Empty));

            var lobbies = await SearchAsync(search, cancellationToken).Inline();
            var rooms = new List<RoomSummary>(lobbies.Count);
            foreach (ulong lobby in lobbies)
            {
                var summary = SteamLobbyData.ReadSummary(_platform, lobby, _dataBuffer);
                // 검색 조건을 결과에서도 다시 확인합니다(Steam이 돌려준 값을 그대로 믿지 않음).
                if (summary == null || !summary.IsVisible || !summary.IsOpen || summary.PlayerCount >= summary.MaxPlayers) continue;
                if (_platform.GetLobbyData(lobby, SteamLobbyData.KeyApp) != AppKey) continue;
                rooms.Add(summary);
            }
            // 사람이 많은 순(같으면 Steam이 준 순서 = 가까운 순).
            var order = new Dictionary<RoomSummary, int>(rooms.Count);
            for (int i = 0; i < rooms.Count; i++) order[rooms[i]] = i;
            rooms.Sort((a, b) => a.PlayerCount != b.PlayerCount ? b.PlayerCount.CompareTo(a.PlayerCount) : order[a].CompareTo(order[b]));

            var page = new RoomListPage { Total = rooms.Count, Offset = offset, Limit = limit };
            for (int i = offset; i < rooms.Count && page.Rooms.Count < limit; i++) page.Rooms.Add(rooms[i]);
            return page;
        }

        /// <summary>
        /// Steam 친구가 들어가 있는 이 앱의 룸(친구 목록에 보이는 Public, FriendsOnly 로비 중 열려 있고 자리가 남은 룸).
        /// 목록 노출(<see cref="RoomSummary.IsVisible"/>)과 상관없이 나옵니다. 비공개(Private) 룸은 초대로만 참가하므로 나오지 않습니다.
        /// 사람이 많은 순입니다.
        /// </summary>
        public async Task<IReadOnlyList<RoomSummary>> ListFriendRoomsAsync(CancellationToken cancellationToken = default)
        {
            RequireAvailable();
            var found = await Call<(SteamLobbyResult Result, IReadOnlyList<ulong> Lobbies)>(
                done => _platform.RequestFriendLobbies((result, lobbies) => done((result, lobbies))),
                null, cancellationToken).Inline();
            if (found.Result != SteamLobbyResult.Ok) throw ToException(found.Result, "could not list friends' Steam lobbies");
            string version = ProtocolInfo.Version.ToString(CultureInfo.InvariantCulture);
            var rooms = new List<RoomSummary>();
            foreach (ulong lobby in found.Lobbies ?? Array.Empty<ulong>())
            {
                if (_platform.GetLobbyData(lobby, SteamLobbyData.KeyApp) != AppKey) continue;
                if (_platform.GetLobbyData(lobby, SteamLobbyData.KeyVersion) != version) continue;
                var summary = SteamLobbyData.ReadSummary(_platform, lobby, _dataBuffer);
                if (summary == null || !summary.IsOpen || summary.PlayerCount >= summary.MaxPlayers) continue;
                rooms.Add(summary);
            }
            rooms.Sort((a, b) => b.PlayerCount.CompareTo(a.PlayerCount));
            return rooms;
        }

        /// <summary>참가 결과를 쓰지 않을 때 로비를 떠납니다(참가 직후 취소 등).</summary>
        public void Abandon(SteamRoomTicket ticket)
        {
            if (ticket != null && ticket.LobbyId != 0) _platform.LeaveLobby(ticket.LobbyId);
        }

        // ---- 내부 ----

        /// <summary>
        /// 호스트가 이번 입장(nonce)을 받아들이거나(게시한 상태에 들어감) 거부할 때(<see cref="SteamLobbyData.KeyDenied"/>)까지 기다립니다.
        /// </summary>
        private async Task<bool> AwaitAdmissionAsync(ulong lobby, string nonce, SteamLobbyType? type, CancellationToken cancellationToken)
        {
            Action<ulong> handler = null;
            try
            {
                var verdict = await Call<Admission>(done =>
                {
                    handler = id =>
                    {
                        if (id != lobby) return;
                        var current = CheckAdmission(lobby, nonce);
                        if (current != Admission.Pending) done(current);
                    };
                    _platform.LobbyDataChanged += handler;
                    var now = CheckAdmission(lobby, nonce);
                    if (now != Admission.Pending) done(now);
                }, null, cancellationToken, AdmissionTimeout).Inline();
                switch (verdict)
                {
                    case Admission.Accepted:
                        return true;
                    case Admission.Locked:
                        throw new LobbyException(429, "rate_limited", "too many wrong passwords for this room; try again later");
                    case Admission.NotFriend:
                        throw new LobbyException(403, type == SteamLobbyType.Private ? "invite_only" : "friends_only",
                            "the host only accepts Steam friends of the room's members");
                    default:
                        throw new LobbyException(403, "wrong_password", "wrong password");
                }
            }
            finally
            {
                if (handler != null) _platform.LobbyDataChanged -= handler;
            }
        }

        private enum Admission
        {
            Pending,
            Accepted,
            WrongPassword,
            Locked,
            NotFriend,
        }

        private Admission CheckAdmission(ulong lobby, string nonce)
        {
            ulong local = _platform.LocalId;
            SteamLobbyData.ParseDenied(_platform.GetLobbyData(lobby, SteamLobbyData.KeyDenied), _deniedBuffer);
            foreach (var denial in _deniedBuffer)
            {
                if (denial.Id != local || denial.Nonce != nonce) continue;
                switch (denial.Reason)
                {
                    case SteamDenyReason.PasswordLocked: return Admission.Locked;
                    case SteamDenyReason.NotFriend:
                    case SteamDenyReason.NotInvited: return Admission.NotFriend;
                    default: return Admission.WrongPassword;
                }
            }
            if (SteamRoomState.TryParse(_platform.GetLobbyData(lobby, SteamLobbyData.KeyState), out var state) &&
                state.TryGet(local, out var me) && me.Nonce == nonce)
                return Admission.Accepted;
            SteamLobbyData.ParseBans(_platform.GetLobbyData(lobby, SteamLobbyData.KeyBans), _banBuffer);
            if (_banBuffer.Contains(local)) throw new LobbyException(403, "banned", "this account was kicked from the room");
            return Admission.Pending;
        }

        private SteamLobbyQuery NewQuery(SteamLobbyDistance distance, int maxResults)
        {
            var query = new SteamLobbyQuery { Distance = distance, MaxResults = maxResults };
            query.Filters.Add(new KeyValuePair<string, string>(SteamLobbyData.KeyApp, AppKey));
            return query;
        }

        private async Task<IReadOnlyList<ulong>> SearchAsync(SteamLobbyQuery query, CancellationToken cancellationToken)
        {
            var found = await Call<(SteamLobbyResult Result, IReadOnlyList<ulong> Lobbies)>(
                done => _platform.RequestLobbyList(query, (result, lobbies) => done((result, lobbies))),
                null, cancellationToken).Inline();
            if (found.Result != SteamLobbyResult.Ok) throw ToException(found.Result, "could not search Steam lobbies");
            return found.Lobbies ?? Array.Empty<ulong>();
        }

        private void SetData(ulong lobby, string key, string value)
        {
            if (!_platform.SetLobbyData(lobby, key, value))
                throw new LobbyException(0, "steam_error", $"could not write lobby data '{key}'");
        }

        private void RequireAvailable()
        {
            if (!_platform.IsAvailable)
                throw new LobbyException(0, "steam_unavailable", "Steam is not running or the user is not logged in");
        }

        private static LobbyException Invalid(string message) => new LobbyException(400, "invalid_request", message);

        private static LobbyException NotFound() =>
            new LobbyException(404, "room_not_found", "no room with this code (wrong code, closed, full, or not searchable)");

        private static LobbyException ToException(SteamLobbyResult result, string what)
        {
            switch (result)
            {
                case SteamLobbyResult.NotFound: return new LobbyException(404, "room_not_found", what + ": the lobby no longer exists");
                case SteamLobbyResult.Full: return new LobbyException(409, "room_full", what + ": the lobby is full");
                case SteamLobbyResult.NotAllowed: return new LobbyException(409, "room_closed", what + ": the lobby does not accept joins");
                case SteamLobbyResult.Banned: return new LobbyException(403, "banned", what + ": banned from the lobby");
                case SteamLobbyResult.RateLimited: return new LobbyException(429, "rate_limited", what + ": too many requests");
                case SteamLobbyResult.NoConnection: return new LobbyException(0, "network_error", what + ": no connection to Steam");
                case SteamLobbyResult.Timeout: return new LobbyException(0, "network_error", what + ": Steam did not respond");
                default: return new LobbyException(0, "steam_error", what + ": Steam returned an error");
            }
        }

        /// <summary>
        /// 플랫폼 콜백 하나를 Task로 바꿉니다. 취소되거나 시간 제한이 지난 뒤에 결과가 오면 onLate로 뒷정리를 합니다
        /// (예: 뒤늦게 들어가진 로비에서 나오기).
        /// </summary>
        private Task<T> Call<T>(Action<Action<T>> start, Action<T> onLate, CancellationToken cancellationToken, TimeSpan? timeout = null)
        {
            // 이어지는 코드가 Poll/Update를 부른 스레드에서 바로 실행되도록 RunContinuationsAsynchronously를 쓰지 않습니다.
            double seconds = (timeout ?? RequestTimeout).TotalSeconds;
            var call = new PendingCall<T>(this, onLate, Stopwatch.GetTimestamp() + (long)(seconds * Stopwatch.Frequency));
            _pending.Add(call);
            if (cancellationToken.CanBeCanceled) call.Registration = cancellationToken.Register(call.RequestCancel);
            if (call.Task.IsCompleted) return call.Task; // 이미 취소된 토큰: Steam 요청을 시작하지 않습니다.
            try
            {
                start(call.Complete);
            }
            catch (Exception ex)
            {
                call.Fail(ex);
            }
            return call.Task;
        }

        private abstract class PendingCall
        {
            public long Deadline;

            /// <summary>다른 스레드에서 취소를 요청함. <see cref="Update"/>가 처리합니다.</summary>
            public volatile bool CancelRequested;

            public abstract void TimeOut();
            public abstract void Cancel();
        }

        private sealed class PendingCall<T> : PendingCall
        {
            private readonly SteamLobbyClient _owner;
            private readonly Action<T> _onLate;
            private readonly TaskCompletionSource<T> _completion = new TaskCompletionSource<T>();
            private bool _finished;

            public CancellationTokenRegistration Registration;

            public PendingCall(SteamLobbyClient owner, Action<T> onLate, long deadline)
            {
                _owner = owner;
                _onLate = onLate;
                Deadline = deadline;
            }

            public Task<T> Task => _completion.Task;

            public void Complete(T value)
            {
                if (!Finish())
                {
                    _onLate?.Invoke(value);
                    return;
                }
                _completion.TrySetResult(value);
            }

            /// <summary>
            /// CancellationToken 콜백. 이 클라이언트의 스레드에서 취소하면 바로 끝내고, 다른 스레드에서 취소하면 표시만 해 둡니다
            /// (요청 목록과 이어지는 코드를 다른 스레드에서 건드리지 않기 위해서입니다).
            /// </summary>
            public void RequestCancel()
            {
                if (Environment.CurrentManagedThreadId == _owner._threadId) Cancel();
                else CancelRequested = true;
            }

            public override void Cancel()
            {
                if (Finish()) _completion.TrySetCanceled();
            }

            public void Fail(Exception error)
            {
                if (Finish()) _completion.TrySetException(error);
            }

            public override void TimeOut() => Fail(new LobbyException(0, "network_error", "Steam did not respond in time"));

            private bool Finish()
            {
                if (_finished) return false;
                _finished = true;
                _owner._pending.Remove(this);
                Registration.Dispose();
                return true;
            }
        }
    }
}
