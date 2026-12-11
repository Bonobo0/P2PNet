using System;
using System.Collections.Generic;
using System.Diagnostics;

namespace P2PNet.Tests
{
    /// <summary>
    /// 테스트용 인메모리 Steam 백엔드. 실제 Steam 없이 Steam 모드(로비, 소유권 이전, P2P 메시지)를 한 프로세스에서 검증합니다.
    /// dotnet 테스트(P2PNet.Core.Tests가 이 파일을 링크)와 Unity 테스트가 같이 씁니다. UnityEngine을 참조하지 않습니다.
    ///
    /// 실제 Steam과 맞춘 동작:
    /// - 콜백과 이벤트는 각 사용자의 <see cref="FakeSteamPlatform.Poll"/> 안에서만 발생합니다.
    /// - 사용자마다 로비 사본을 따로 둡니다. 다른 사용자가 바꾼 값은 그 사용자의 Poll이 갱신을 처리한 뒤에야 보입니다.
    /// - 로비 데이터는 소유자만 쓸 수 있고, 소유자가 나가면 소유권이 남은 멤버에게 넘어갑니다.
    /// - 처음 메시지를 받는 쪽은 세션 요청을 받아들여야 하고, 받아들이지 않거나 상대가 없으면 보낸 쪽에 세션 실패가 옵니다.
    ///
    /// 스레드 하나에서만 씁니다.
    /// </summary>
    public sealed class FakeSteamNetwork
    {
        internal sealed class Lobby
        {
            public ulong Id;
            public SteamLobbyType Type;
            public int MemberLimit;
            public bool Joinable = true;
            public ulong Owner;
            public readonly List<ulong> Members = new List<ulong>();
            public readonly Dictionary<string, string> Data = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            public readonly Dictionary<ulong, Dictionary<string, string>> MemberData = new Dictionary<ulong, Dictionary<string, string>>();
        }

        private struct Timer
        {
            public long At;
            public Action Action;
        }

        private readonly Dictionary<ulong, Lobby> _lobbies = new Dictionary<ulong, Lobby>();
        private readonly Dictionary<ulong, FakeSteamPlatform> _users = new Dictionary<ulong, FakeSteamPlatform>();
        private readonly List<Timer> _timers = new List<Timer>();
        private readonly HashSet<(ulong, ulong)> _friends = new HashSet<(ulong, ulong)>();
        private readonly Random _random = new Random(12345);
        private ulong _nextUser = 76561198000000001UL;
        private ulong _nextLobby = 109775240000000001UL;

        /// <summary>세션이 맺어진 상대에게 돌려주는 ping.</summary>
        public int PingMs = 20;

        /// <summary>두 사용자 사이의 ping을 따로 정합니다: (묻는 쪽, 상대) → ms. null이면 <see cref="PingMs"/>.</summary>
        public Func<ulong, ulong, int> PingBetween;

        /// <summary>받는 쪽이 세션을 받아들이지 않거나 없을 때, 보낸 쪽에 세션 실패를 알리기까지 걸리는 시간.</summary>
        public double SessionTimeoutSeconds = 0.3;

        /// <summary>unreliable 메시지 손실률(%).</summary>
        public double UnreliableLossPercent;

        /// <summary>다음 로비 생성 결과를 바꿉니다(한 번만 적용).</summary>
        public SteamLobbyResult? FailNextCreate;

        /// <summary>소유자가 나갔을 때 새 소유자를 고릅니다. 기본은 가장 먼저 들어온 멤버입니다(실제 Steam의 규칙은 정해져 있지 않음).</summary>
        public Func<IReadOnlyList<ulong>, ulong> OwnerPicker;

        /// <summary>보낸 초대: (보낸 사용자, 로비, 받는 사용자).</summary>
        public readonly List<(ulong From, ulong Lobby, ulong To)> Invites = new List<(ulong, ulong, ulong)>();

        public int LobbyCount => _lobbies.Count;

        public FakeSteamPlatform CreateUser(string name)
        {
            var user = new FakeSteamPlatform(this, _nextUser++, name);
            _users[user.LocalId] = user;
            return user;
        }

        public bool LobbyExists(ulong lobby) => _lobbies.ContainsKey(lobby);
        public ulong OwnerOf(ulong lobby) => _lobbies.TryGetValue(lobby, out var l) ? l.Owner : 0;
        public IReadOnlyList<ulong> MembersOf(ulong lobby) => _lobbies.TryGetValue(lobby, out var l) ? l.Members.ToArray() : Array.Empty<ulong>();
        public string DataOf(ulong lobby, string key) => _lobbies.TryGetValue(lobby, out var l) && l.Data.TryGetValue(key, out string v) ? v : string.Empty;
        public bool IsJoinable(ulong lobby) => _lobbies.TryGetValue(lobby, out var l) && l.Joinable;
        public SteamLobbyType TypeOf(ulong lobby) => _lobbies.TryGetValue(lobby, out var l) ? l.Type : default;

        public string MemberDataOf(ulong lobby, ulong member, string key) =>
            _lobbies.TryGetValue(lobby, out var l) && l.MemberData.TryGetValue(member, out var data) && data.TryGetValue(key, out string v) ? v : string.Empty;

        /// <summary>두 사용자를 Steam 친구로 만듭니다.</summary>
        public void MakeFriends(FakeSteamPlatform a, FakeSteamPlatform b)
        {
            _friends.Add((a.LocalId, b.LocalId));
            _friends.Add((b.LocalId, a.LocalId));
        }

        internal bool AreFriends(ulong a, ulong b) => _friends.Contains((a, b));

        /// <summary>
        /// 크래시나 전원 차단 흉내: 사용자가 알리지 않고 사라집니다. 로비에서는 Disconnected로 빠지고, 그 사용자에게 보낸 메시지는 버려집니다.
        /// 사용자 자신의 콜백은 더 처리되지 않습니다. lobbyDelaySeconds는 Steam이 끊긴 사용자를 로비에서 빼기까지 걸리는 시간입니다.
        /// </summary>
        public void Disconnect(FakeSteamPlatform user, double lobbyDelaySeconds = 0)
        {
            if (user.Offline) return;
            user.Offline = true;
            ulong id = user.LocalId;
            Action remove = () =>
            {
                foreach (var lobby in new List<Lobby>(_lobbies.Values))
                    if (lobby.Members.Contains(id)) RemoveMember(lobby, id, SteamMemberChange.Disconnected);
            };
            if (lobbyDelaySeconds <= 0) remove();
            else After(lobbyDelaySeconds, remove);
        }

        /// <summary>
        /// 로컬 Steam 연결 끊김 흉내: 사용자는 계속 실행 중이지만 로비에서 빠지고 <see cref="ISteamPlatform.LobbyConnectionLost"/>를 받습니다.
        /// </summary>
        public void DropFromLobbies(FakeSteamPlatform user)
        {
            foreach (var lobby in new List<Lobby>(_lobbies.Values))
            {
                if (!lobby.Members.Contains(user.LocalId)) continue;
                ulong id = lobby.Id;
                RemoveMember(lobby, user.LocalId, SteamMemberChange.Disconnected);
                user.Enqueue(() =>
                {
                    user.RemoveView(id);
                    user.RaiseConnectionLost(id);
                });
            }
        }

        /// <summary>
        /// 일시적인 세션 실패 흉내: user 쪽에서 remote와의 세션이 끊기고 <see cref="ISteamPlatform.SessionFailed"/>가 옵니다.
        /// 두 사용자 모두 살아 있으므로 다음 전송에서 세션이 다시 맺어집니다.
        /// </summary>
        public void BreakSession(FakeSteamPlatform user, ulong remote) => user.Fail(remote);

        /// <summary>사용자가 초대를 수락했거나 친구 목록에서 참가를 누른 상황.</summary>
        public void RequestJoin(FakeSteamPlatform user, ulong lobby) => user.Enqueue(() => user.RaiseJoinRequested(lobby));

        /// <summary>소유자 검사를 건너뛰고 로비 데이터를 바꿉니다(잘못된 데이터에 대한 방어 코드 검증용).</summary>
        public void ForceLobbyData(ulong lobby, string key, string value)
        {
            if (!_lobbies.TryGetValue(lobby, out var l)) return;
            l.Data[key] = value;
            foreach (ulong member in l.Members)
            {
                var user = Find(member);
                user?.Enqueue(() =>
                {
                    user.View(lobby)?.SetData(key, value);
                    user.RaiseDataChanged(lobby);
                });
            }
        }

        // ---- 내부 (FakeSteamPlatform이 호출) ----

        internal FakeSteamPlatform Find(ulong id) => _users.TryGetValue(id, out var user) ? user : null;

        internal bool Lose() => UnreliableLossPercent > 0 && _random.NextDouble() * 100 < UnreliableLossPercent;

        internal void After(double seconds, Action action) =>
            _timers.Add(new Timer { At = Stopwatch.GetTimestamp() + (long)(seconds * Stopwatch.Frequency), Action = action });

        internal void Advance()
        {
            if (_timers.Count == 0) return;
            long now = Stopwatch.GetTimestamp();
            for (int i = 0; i < _timers.Count;)
            {
                if (_timers[i].At > now)
                {
                    i++;
                    continue;
                }
                var action = _timers[i].Action;
                _timers.RemoveAt(i);
                action();
            }
        }

        internal Lobby GetLobby(ulong id) => _lobbies.TryGetValue(id, out var lobby) ? lobby : null;

        internal Lobby CreateLobby(FakeSteamPlatform owner, SteamLobbyType type, int maxMembers)
        {
            var lobby = new Lobby { Id = _nextLobby++, Type = type, MemberLimit = maxMembers, Owner = owner.LocalId };
            lobby.Members.Add(owner.LocalId);
            lobby.MemberData[owner.LocalId] = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            _lobbies[lobby.Id] = lobby;
            return lobby;
        }

        internal SteamLobbyResult AddMember(Lobby lobby, FakeSteamPlatform user)
        {
            if (lobby == null) return SteamLobbyResult.NotFound;
            if (lobby.Members.Contains(user.LocalId)) return SteamLobbyResult.Ok;
            if (!lobby.Joinable) return SteamLobbyResult.NotAllowed;
            if (lobby.Members.Count >= lobby.MemberLimit) return SteamLobbyResult.Full;
            // 이미 있던 멤버에게 알립니다(새 멤버 자신은 입장 콜백에서 현재 사본을 받음).
            foreach (ulong member in lobby.Members)
            {
                var other = Find(member);
                ulong lobbyId = lobby.Id, joined = user.LocalId;
                other?.Enqueue(() =>
                {
                    other.View(lobbyId)?.AddMember(joined);
                    other.RaiseMemberChanged(lobbyId, joined, SteamMemberChange.Entered);
                });
            }
            lobby.Members.Add(user.LocalId);
            lobby.MemberData[user.LocalId] = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            return SteamLobbyResult.Ok;
        }

        internal void RemoveMember(Lobby lobby, ulong userId, SteamMemberChange change)
        {
            if (!lobby.Members.Remove(userId)) return;
            lobby.MemberData.Remove(userId);
            if (lobby.Members.Count == 0)
            {
                _lobbies.Remove(lobby.Id);
                return;
            }
            bool ownerChanged = lobby.Owner == userId;
            if (ownerChanged)
            {
                ulong picked = OwnerPicker != null ? OwnerPicker(lobby.Members.ToArray()) : lobby.Members[0];
                lobby.Owner = lobby.Members.Contains(picked) ? picked : lobby.Members[0];
            }
            ulong lobbyId = lobby.Id, owner = lobby.Owner;
            foreach (ulong member in lobby.Members)
            {
                var other = Find(member);
                other?.Enqueue(() =>
                {
                    var view = other.View(lobbyId);
                    if (view != null)
                    {
                        view.RemoveMember(userId);
                        if (ownerChanged) view.Owner = owner;
                    }
                    other.RaiseMemberChanged(lobbyId, userId, change);
                });
            }
        }

        internal void Broadcast(Lobby lobby, ulong except, Action<FakeSteamPlatform> update)
        {
            foreach (ulong member in lobby.Members)
            {
                var user = Find(member);
                if (user == null) continue;
                ulong lobbyId = lobby.Id;
                bool self = member == except;
                user.Enqueue(() =>
                {
                    if (!self) update(user);
                    user.RaiseDataChanged(lobbyId);
                });
            }
        }

        /// <summary>친구 목록에 보이는 로비: 친구가 멤버인 Public/FriendsOnly 로비(실제 Steam의 친구 게임 정보와 같음).</summary>
        internal List<ulong> FriendLobbies(ulong user)
        {
            var result = new List<ulong>();
            foreach (var lobby in _lobbies.Values)
            {
                if (lobby.Type != SteamLobbyType.Public && lobby.Type != SteamLobbyType.FriendsOnly) continue;
                foreach (ulong member in lobby.Members)
                {
                    if (!AreFriends(user, member)) continue;
                    result.Add(lobby.Id);
                    break;
                }
            }
            result.Sort();
            return result;
        }

        internal List<ulong> Search(SteamLobbyQuery query)
        {
            var result = new List<ulong>();
            foreach (var lobby in _lobbies.Values)
            {
                if (lobby.Type != SteamLobbyType.Public && lobby.Type != SteamLobbyType.Invisible) continue;
                if (!lobby.Joinable || lobby.Members.Count >= lobby.MemberLimit) continue;
                bool match = true;
                foreach (var filter in query.Filters)
                {
                    if (lobby.Data.TryGetValue(filter.Key, out string value) && value == filter.Value) continue;
                    match = false;
                    break;
                }
                if (match) result.Add(lobby.Id);
            }
            result.Sort();
            if (result.Count > query.MaxResults) result.RemoveRange(query.MaxResults, result.Count - query.MaxResults);
            return result;
        }
    }

    /// <summary>가짜 Steam 사용자 한 명의 <see cref="ISteamPlatform"/>.</summary>
    public sealed class FakeSteamPlatform : ISteamPlatform
    {
        internal sealed class LobbyView
        {
            public ulong Owner;
            public int MemberLimit;
            public readonly List<ulong> Members = new List<ulong>();
            public readonly Dictionary<string, string> Data = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            public readonly Dictionary<ulong, Dictionary<string, string>> MemberData = new Dictionary<ulong, Dictionary<string, string>>();

            public static LobbyView Copy(FakeSteamNetwork.Lobby lobby)
            {
                var view = new LobbyView { Owner = lobby.Owner, MemberLimit = lobby.MemberLimit };
                view.Members.AddRange(lobby.Members);
                foreach (var pair in lobby.Data) view.Data[pair.Key] = pair.Value;
                foreach (var pair in lobby.MemberData)
                    view.MemberData[pair.Key] = new Dictionary<string, string>(pair.Value, StringComparer.OrdinalIgnoreCase);
                return view;
            }

            public void SetData(string key, string value)
            {
                if (value == null) Data.Remove(key);
                else Data[key] = value;
            }

            public void AddMember(ulong id)
            {
                if (!Members.Contains(id)) Members.Add(id);
                MemberData[id] = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            }

            public void RemoveMember(ulong id)
            {
                Members.Remove(id);
                MemberData.Remove(id);
            }

            public void SetMemberData(ulong id, string key, string value)
            {
                if (!MemberData.TryGetValue(id, out var data)) MemberData[id] = data = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
                data[key] = value;
            }
        }

        private struct Message
        {
            public ulong From;
            public int Channel;
            public byte[] Data;
            public bool Reliable;
        }

        private readonly FakeSteamNetwork _network;
        private readonly Queue<Action> _inbox = new Queue<Action>();
        private readonly Dictionary<ulong, LobbyView> _views = new Dictionary<ulong, LobbyView>();
        private readonly Dictionary<ulong, LobbyView> _listed = new Dictionary<ulong, LobbyView>();
        private readonly List<Message> _messages = new List<Message>();
        private readonly Dictionary<ulong, List<Message>> _held = new Dictionary<ulong, List<Message>>();
        private readonly HashSet<ulong> _sessions = new HashSet<ulong>();
        private readonly HashSet<ulong> _failing = new HashSet<ulong>();

        internal FakeSteamPlatform(FakeSteamNetwork network, ulong id, string name)
        {
            _network = network;
            LocalId = id;
            LocalName = name;
        }

        /// <summary>크래시한 사용자(<see cref="FakeSteamNetwork.Disconnect"/>).</summary>
        public bool Offline { get; internal set; }

        /// <summary>true면 Poll이 콜백을 처리하지 않습니다(Steam이 응답하지 않는 상황).</summary>
        public bool HoldCallbacks { get; set; }

        /// <summary>false면 Steam을 쓸 수 없는 상태로 보입니다(Steam이 꺼져 있음).</summary>
        public bool Available { get; set; } = true;

        /// <summary>false면 오버레이 초대 창을 열 수 없습니다.</summary>
        public bool OverlayEnabled { get; set; } = true;

        public int InviteDialogsOpened { get; private set; }
        public long MessagesSent { get; private set; }

        /// <summary>이 사용자가 지금 들어가 있는 로비 수(자기 사본 기준).</summary>
        public int JoinedLobbyCount => _views.Count;

        public bool IsAvailable => Available && !Offline;
        public ulong LocalId { get; }
        public string LocalName { get; set; }

        public event Action<ulong> LobbyDataChanged;
        public event Action<ulong, ulong, SteamMemberChange> LobbyMemberChanged;
        public event Action<ulong> LobbyJoinRequested;
        public event Action<ulong> LobbyConnectionLost;
        public event Action<ulong> SessionRequested;
        public event Action<ulong> SessionFailed;

        public void Poll()
        {
            if (Offline || HoldCallbacks) return;
            _network.Advance();
            // 이번 Poll이 시작될 때 쌓여 있던 것만 처리합니다. 처리 중에 생긴 것은 다음 Poll로 넘어갑니다.
            int count = _inbox.Count;
            for (int i = 0; i < count && _inbox.Count > 0; i++) _inbox.Dequeue()();
        }

        internal void Enqueue(Action action)
        {
            if (!Offline) _inbox.Enqueue(action);
        }

        internal LobbyView View(ulong lobby) => _views.TryGetValue(lobby, out var view) ? view : null;
        internal void RemoveView(ulong lobby) => _views.Remove(lobby);
        internal void RaiseDataChanged(ulong lobby) => LobbyDataChanged?.Invoke(lobby);
        internal void RaiseMemberChanged(ulong lobby, ulong member, SteamMemberChange change) => LobbyMemberChanged?.Invoke(lobby, member, change);
        internal void RaiseJoinRequested(ulong lobby) => LobbyJoinRequested?.Invoke(lobby);
        internal void RaiseConnectionLost(ulong lobby) => LobbyConnectionLost?.Invoke(lobby);

        private LobbyView Readable(ulong lobby) =>
            _views.TryGetValue(lobby, out var view) ? view : _listed.TryGetValue(lobby, out var listed) ? listed : null;

        // ---- 로비 ----

        public void CreateLobby(SteamLobbyType type, int maxMembers, Action<SteamLobbyResult, ulong> done)
        {
            if (_network.FailNextCreate.HasValue)
            {
                var failure = _network.FailNextCreate.Value;
                _network.FailNextCreate = null;
                Enqueue(() => done(failure, 0));
                return;
            }
            var lobby = _network.CreateLobby(this, type, maxMembers);
            var view = LobbyView.Copy(lobby);
            Enqueue(() =>
            {
                _views[lobby.Id] = view;
                done(SteamLobbyResult.Ok, lobby.Id);
            });
        }

        public void JoinLobby(ulong lobbyId, Action<SteamLobbyResult> done)
        {
            var lobby = _network.GetLobby(lobbyId);
            var result = _network.AddMember(lobby, this);
            if (result != SteamLobbyResult.Ok)
            {
                Enqueue(() => done(result));
                return;
            }
            var view = LobbyView.Copy(lobby);
            Enqueue(() =>
            {
                _views[lobbyId] = view;
                done(SteamLobbyResult.Ok);
            });
        }

        public void LeaveLobby(ulong lobbyId)
        {
            _views.Remove(lobbyId);
            var lobby = _network.GetLobby(lobbyId);
            if (lobby != null) _network.RemoveMember(lobby, LocalId, SteamMemberChange.Left);
        }

        public void RequestLobbyList(SteamLobbyQuery query, Action<SteamLobbyResult, IReadOnlyList<ulong>> done)
        {
            var found = _network.Search(query);
            var snapshots = new List<LobbyView>(found.Count);
            foreach (ulong id in found) snapshots.Add(LobbyView.Copy(_network.GetLobby(id)));
            Enqueue(() =>
            {
                _listed.Clear();
                for (int i = 0; i < found.Count; i++) _listed[found[i]] = snapshots[i];
                done(SteamLobbyResult.Ok, found);
            });
        }

        public ulong GetLobbyOwner(ulong lobby) => View(lobby)?.Owner ?? 0;

        public bool SetLobbyOwner(ulong lobbyId, ulong newOwner)
        {
            var lobby = _network.GetLobby(lobbyId);
            if (lobby == null || lobby.Owner != LocalId || !lobby.Members.Contains(newOwner)) return false;
            lobby.Owner = newOwner;
            var mine = View(lobbyId);
            if (mine != null) mine.Owner = newOwner;
            _network.Broadcast(lobby, LocalId, user =>
            {
                var view = user.View(lobbyId);
                if (view != null) view.Owner = newOwner;
            });
            return true;
        }

        public int GetLobbyMemberLimit(ulong lobby) => Readable(lobby)?.MemberLimit ?? 0;
        public int GetLobbyMemberCount(ulong lobby) => Readable(lobby)?.Members.Count ?? 0;

        public void GetLobbyMembers(ulong lobby, List<ulong> members)
        {
            members.Clear();
            var view = View(lobby);
            if (view != null) members.AddRange(view.Members);
        }

        public string GetLobbyData(ulong lobby, string key)
        {
            var view = Readable(lobby);
            return view != null && view.Data.TryGetValue(key, out string value) ? value : string.Empty;
        }

        public void GetLobbyData(ulong lobby, List<KeyValuePair<string, string>> data)
        {
            data.Clear();
            var view = Readable(lobby);
            if (view == null) return;
            foreach (var pair in view.Data) data.Add(pair);
        }

        public bool SetLobbyData(ulong lobbyId, string key, string value) => WriteLobbyData(lobbyId, key, value ?? string.Empty);

        public bool DeleteLobbyData(ulong lobbyId, string key) => WriteLobbyData(lobbyId, key, null);

        private bool WriteLobbyData(ulong lobbyId, string key, string value)
        {
            var lobby = _network.GetLobby(lobbyId);
            if (lobby == null || lobby.Owner != LocalId || Offline) return false;
            if (value == null) lobby.Data.Remove(key);
            else lobby.Data[key] = value;
            View(lobbyId)?.SetData(key, value);
            _network.Broadcast(lobby, LocalId, user => user.View(lobbyId)?.SetData(key, value));
            return true;
        }

        public string GetLobbyMemberData(ulong lobby, ulong member, string key)
        {
            var view = View(lobby);
            return view != null && view.MemberData.TryGetValue(member, out var data) && data.TryGetValue(key, out string value) ? value : string.Empty;
        }

        public void SetLobbyMemberData(ulong lobbyId, string key, string value)
        {
            var lobby = _network.GetLobby(lobbyId);
            if (lobby == null || !lobby.MemberData.TryGetValue(LocalId, out var data) || Offline) return;
            data[key] = value;
            View(lobbyId)?.SetMemberData(LocalId, key, value);
            ulong me = LocalId;
            _network.Broadcast(lobby, LocalId, user => user.View(lobbyId)?.SetMemberData(me, key, value));
        }

        public bool SetLobbyJoinable(ulong lobbyId, bool joinable)
        {
            var lobby = _network.GetLobby(lobbyId);
            if (lobby == null || lobby.Owner != LocalId) return false;
            lobby.Joinable = joinable;
            return true;
        }

        public bool SetLobbyType(ulong lobbyId, SteamLobbyType type)
        {
            var lobby = _network.GetLobby(lobbyId);
            if (lobby == null || lobby.Owner != LocalId) return false;
            lobby.Type = type;
            return true;
        }

        public string GetMemberName(ulong member) => _network.Find(member)?.LocalName ?? string.Empty;

        public bool IsFriend(ulong user) => _network.AreFriends(LocalId, user);

        public void RequestFriendLobbies(Action<SteamLobbyResult, IReadOnlyList<ulong>> done)
        {
            var found = _network.FriendLobbies(LocalId);
            var snapshots = new List<LobbyView>(found.Count);
            foreach (ulong id in found) snapshots.Add(LobbyView.Copy(_network.GetLobby(id)));
            Enqueue(() =>
            {
                for (int i = 0; i < found.Count; i++) _listed[found[i]] = snapshots[i];
                done(SteamLobbyResult.Ok, found);
            });
        }

        public bool InviteToLobby(ulong lobby, ulong user)
        {
            if (View(lobby) == null || _network.Find(user) == null) return false;
            _network.Invites.Add((LocalId, lobby, user));
            return true;
        }

        public bool OpenInviteDialog(ulong lobby)
        {
            if (!OverlayEnabled || View(lobby) == null) return false;
            InviteDialogsOpened++;
            return true;
        }

        // ---- P2P 메시지 ----

        public bool SendMessage(ulong remote, int channel, ReadOnlySpan<byte> data, bool reliable)
        {
            if (Offline || remote == LocalId) return false;
            MessagesSent++;
            _sessions.Add(remote); // 보내는 쪽은 세션을 연 것입니다.
            var target = _network.Find(remote);
            if (target == null || target.Offline)
            {
                FailLater(remote);
                return true; // Steam도 일단 보낸 것으로 처리하고 실패는 나중에 알립니다.
            }
            if (!reliable && _network.Lose()) return true;
            target.Deliver(new Message { From = LocalId, Channel = channel, Data = data.ToArray(), Reliable = reliable }, this);
            return true;
        }

        private void Deliver(Message message, FakeSteamPlatform sender)
        {
            if (_sessions.Contains(message.From))
            {
                _messages.Add(message);
                return;
            }
            // 세션을 받아들일 때까지 보류합니다. 처음이면 세션 요청을 알립니다.
            if (!_held.TryGetValue(message.From, out var held))
            {
                _held[message.From] = held = new List<Message>();
                ulong from = message.From;
                Enqueue(() =>
                {
                    if (!_sessions.Contains(from)) SessionRequested?.Invoke(from);
                });
                _network.After(_network.SessionTimeoutSeconds, () =>
                {
                    if (_sessions.Contains(from)) return;
                    _held.Remove(from);
                    sender.Fail(LocalId);
                });
            }
            if (held.Count < 256) held.Add(message);
        }

        private void FailLater(ulong remote)
        {
            if (!_failing.Add(remote)) return;
            _network.After(_network.SessionTimeoutSeconds, () =>
            {
                _failing.Remove(remote);
                var target = _network.Find(remote);
                if (target == null || target.Offline) Fail(remote);
            });
        }

        internal void Fail(ulong remote)
        {
            _sessions.Remove(remote);
            Enqueue(() => SessionFailed?.Invoke(remote));
        }

        public void ReceiveMessages(int channel, SteamMessageHandler handler)
        {
            if (Offline || _messages.Count == 0) return;
            for (int i = 0; i < _messages.Count;)
            {
                var message = _messages[i];
                if (message.Channel != channel)
                {
                    i++;
                    continue;
                }
                _messages.RemoveAt(i);
                handler(message.From, new ReadOnlyMemory<byte>(message.Data), message.Reliable);
            }
        }

        public void AcceptSession(ulong remote)
        {
            _sessions.Add(remote);
            if (!_held.TryGetValue(remote, out var held)) return;
            _held.Remove(remote);
            _messages.AddRange(held);
        }

        public void CloseSession(ulong remote)
        {
            _sessions.Remove(remote);
            _held.Remove(remote);
        }

        public int GetPingMs(ulong remote)
        {
            var target = _network.Find(remote);
            if (target == null || target.Offline || !_sessions.Contains(remote) || !target._sessions.Contains(LocalId)) return -1;
            return _network.PingBetween != null ? _network.PingBetween(LocalId, remote) : _network.PingMs;
        }

        /// <summary>이 사용자와 상대 사이에 세션이 열려 있는지(양쪽 모두 받아들임).</summary>
        public bool HasSessionWith(ulong remote)
        {
            var target = _network.Find(remote);
            return target != null && _sessions.Contains(remote) && target._sessions.Contains(LocalId);
        }
    }
}
