using System;
using System.Collections.Generic;
using System.Globalization;

namespace P2PNet
{
    /// <summary>
    /// 멤버십, 호스트 승계, 룸 속성, 강퇴.
    ///
    /// 처리 방식은 "지금 로비가 어떤 상태인가"를 보고 맞추는 것입니다(<see cref="Evaluate"/>). Steam 콜백은 다시 맞춰 볼 계기일 뿐이라,
    /// 콜백을 놓치거나 순서가 바뀌어도 다음 평가에서 같은 결과에 도달합니다.
    ///
    /// - 호스트(로비 소유자이고 자기가 게시한 상태의 호스트): 로비 멤버 목록과 표를 비교해 멤버를 받거나 빼고 게시합니다.
    /// - 그 밖의 피어: 게시된 상태가 지금 것보다 새로우면 적용합니다.
    /// - 로비 소유권이 자기에게 왔는데 아직 호스트가 아니면 호스트를 이어받습니다(<see cref="TryPromote"/>).
    /// </summary>
    public sealed partial class SteamRoomConnection
    {
        private readonly List<ulong> _memberBuffer = new List<ulong>();
        private readonly List<KeyValuePair<string, string>> _dataBuffer = new List<KeyValuePair<string, string>>();
        private readonly Dictionary<ulong, SteamMemberChange> _lastChange = new Dictionary<ulong, SteamMemberChange>();
        private readonly List<ulong> _bans = new List<ulong>();
        private readonly HashSet<ulong> _handoverTried = new HashSet<ulong>();

        /// <summary>
        /// 떠난 이전 호스트의 (SteamID → 입장 nonce). 소유권 이전과 로비 이탈은 따로 도착하는 Steam 콜백이라, 새 호스트가 이어받는
        /// 시점에 이전 호스트가 아직 로비 멤버 목록에 남아 있을 수 있습니다. 그 입장 기록으로는 다시 받아들이지 않습니다.
        /// </summary>
        private readonly Dictionary<ulong, string> _retired = new Dictionary<ulong, string>();
        private readonly List<ulong> _retiredBuffer = new List<ulong>();

        /// <summary>지금 적용된 룸 제어 상태. 호스트에게는 권위 사본이고, 나머지에게는 마지막으로 받아들인 게시 상태입니다.</summary>
        private SteamRoomState _state;

        private RoomView _room;
        private string _publishedRaw;
        private SteamRoomState _published;
        private string _bansRaw;
        private bool _dirty;
        private bool _evaluating;
        private bool _evaluateAgain;
        private bool _propertiesStale = true;
        private long _handoverUntil;
        private long _ownerMissingSince = -1;

        // ---- 평가 ----

        private void Evaluate()
        {
            if (!Active) return;
            if (_evaluating)
            {
                // 이벤트 처리기 안에서 다시 불린 경우: 지금 평가가 끝난 뒤 한 번 더 봅니다.
                _evaluateAgain = true;
                return;
            }
            _evaluating = true;
            try
            {
                int rounds = 0;
                do
                {
                    _evaluateAgain = false;
                    EvaluateOnce();
                } while (_evaluateAgain && Active && ++rounds < 8);
            }
            finally
            {
                _evaluating = false;
            }
        }

        private void EvaluateOnce()
        {
            ulong local = _platform.LocalId;
            ulong owner = _platform.GetLobbyOwner(_lobby);
            if (owner == 0)
            {
                // 로비가 사라졌거나 로비에서 빠졌습니다. 잠깐 비어 보이는 것일 수 있어 조금 기다렸다가 판단합니다.
                long now = Now;
                if (_ownerMissingSince < 0) _ownerMissingSince = now;
                else if (now - _ownerMissingSince > Ticks(Math.Max(1.0, Settings.ReconcileIntervalSeconds * 2)))
                {
                    P2PLog.Warning("steam: the lobby no longer exists");
                    Close(DisconnectCode.None);
                }
                return;
            }
            _ownerMissingSince = -1;
            RefreshBans();
            if (_room == null && CheckRejected()) return;

            if (_state != null && _state.Host == local && owner == local)
            {
                ReconcileAsHost();
                return;
            }

            var published = ReadPublished();
            if (published != null && IsNewer(published, owner)) ApplyPublished(published);
            if (!Active) return;
            if (owner == local && (_state == null || _state.Host != local)) TryPromote(published);
            if (!Active) return;
            if (_room != null && !_room.IsHost && _propertiesStale) RefreshProperties();
            if (!Active) return;
            if (_room != null && !_room.IsHost) UpdateVouches();
        }

        private SteamRoomState ReadPublished()
        {
            string raw = _platform.GetLobbyData(_lobby, SteamLobbyData.KeyState);
            if (raw == _publishedRaw) return _published;
            _publishedRaw = raw;
            if (!SteamRoomState.TryParse(raw, out _published))
            {
                _published = null;
                if (!string.IsNullOrEmpty(raw)) P2PLog.Warning("steam: ignoring malformed room state in lobby data");
            }
            return _published;
        }

        /// <summary>
        /// 게시된 상태가 적용된 상태보다 새로운지. epoch가 크거나, 같은 호스트의 더 큰 revision이면 새 상태입니다.
        /// 같은 epoch에 호스트가 다르면(두 피어가 같은 번호로 이어받은 드문 경우) 실제 로비 소유자가 쓴 쪽을 따릅니다.
        /// </summary>
        private bool IsNewer(SteamRoomState published, ulong owner)
        {
            if (_state == null) return true;
            if (published.Epoch != _state.Epoch) return published.Epoch > _state.Epoch;
            if (published.Host == _state.Host) return published.Revision > _state.Revision;
            return published.Host == owner;
        }

        // ---- 게시된 상태 적용 (호스트가 아닌 피어) ----

        private void ApplyPublished(SteamRoomState published)
        {
            ulong local = _platform.LocalId;
            bool hasMe = published.TryGet(local, out var me) && me.Nonce == _nonce;
            if (_room == null)
            {
                if (!hasMe)
                {
                    // 호스트가 아직 받아 주지 않았습니다. 강퇴된 계정이면 기다려도 들어갈 수 없습니다.
                    if (_bans.Contains(local)) Close(DisconnectCode.Kicked);
                    return;
                }
                _state = published.Clone();
                EnterRoom();
                return;
            }
            if (!hasMe || me.Player != _room.LocalPlayer)
            {
                bool kicked = _bans.Contains(local);
                P2PLog.Info(kicked ? "steam: kicked from the room" : "steam: the host removed this peer from the room");
                Close(kicked ? DisconnectCode.Kicked : DisconnectCode.None);
                return;
            }

            var previous = _state;
            _state = published.Clone();
            ApplyTransition(previous);
        }

        private void EnterRoom()
        {
            var room = new RoomView
            {
                RoomId = _lobby.ToString(CultureInfo.InvariantCulture),
                Code = _platform.GetLobbyData(_lobby, SteamLobbyData.KeyCode),
                Name = _platform.GetLobbyData(_lobby, SteamLobbyData.KeyName),
                MaxPlayers = _platform.GetLobbyMemberLimit(_lobby),
                IsOpen = _platform.GetLobbyData(_lobby, SteamLobbyData.KeyOpen) != "0",
                IsVisible = _platform.GetLobbyData(_lobby, SteamLobbyData.KeyVisible) == "1",
                HasPassword = !string.IsNullOrEmpty(_platform.GetLobbyData(_lobby, SteamLobbyData.KeyPassword)),
                SteamLobbyType = SteamLobbyData.ReadType(_platform, _lobby),
                Metadata = SteamLobbyData.ReadMetadata(_platform, _lobby, _dataBuffer),
                Host = _state.PlayerOf(_state.Host),
                LocalPlayer = _state.PlayerOf(_platform.LocalId),
                Epoch = _state.Epoch,
            };
            foreach (var member in _state.Members) room.SetMember(ToInfo(member));
            _room = room;
            _propertiesStale = false;
            _phase = Phase.Joined;
            // 입장 증명은 받아들여진 뒤에는 필요 없습니다. 오래 남겨 두지 않습니다.
            if (_passwordKey != null) _platform.SetLobbyMemberData(_lobby, SteamLobbyData.MemberKeyProof, string.Empty);
            P2PLog.Info($"steam: joined room {room} as {room.LocalPlayer}");
            Joined?.Invoke(room);
            if (_phase != Phase.Joined) return;
            ResetLinks();
        }

        /// <summary>
        /// 이전 상태에서 <see cref="_state"/>로 넘어가면서 룸 뷰와 링크를 맞추고 이벤트를 냅니다.
        /// 순서는 서버 모드와 같습니다: 멤버 이탈 → 호스트 교체 → 멤버 참가.
        /// </summary>
        private void ApplyTransition(SteamRoomState previous)
        {
            var current = _state;

            // 1. 떠난 멤버. 같은 PlayerRef가 다른 계정이 된 경우도 이탈로 봅니다(호스트는 PlayerRef를 재사용하지 않음).
            List<SteamRoomMember> removed = null;
            foreach (var old in previous.Members)
            {
                if (current.TryGet(old.Player, out var same) && same.Id == old.Id) continue;
                (removed ??= new List<SteamRoomMember>()).Add(old);
            }
            if (removed != null)
            {
                foreach (var old in removed)
                {
                    RemoveMemberLocal(old, ReasonOf(old.Id));
                    if (!Active) return;
                }
            }

            // 2. 호스트 교체
            if (current.Host != previous.Host)
            {
                var newHost = current.PlayerOf(current.Host);
                var oldHost = previous.PlayerOf(previous.Host);
                // 이 피어가 곧이어 호스트가 될 수도 있으므로, 표에서 빠진 이전 호스트의 입장 기록을 기억해 둡니다.
                if (previous.TryGet(previous.Host, out var departed) && departed.Id != _platform.LocalId && !current.TryGet(departed.Id, out _))
                    _retired[departed.Id] = departed.Nonce;
                _room.Host = newHost;
                _room.Epoch = current.Epoch;
                // 링크는 모두 이전 호스트 기준입니다. 세션이 마이그레이션을 처리한 뒤에 새 호스트 기준으로 다시 만듭니다
                // (새 링크가 먼저 생기면 세션이 이전 상태에서 Hello를 보내고, 그 응답을 받지 못합니다).
                DropLinks(notify: true);
                _hostFailedAt = -1;
                _handoverTried.Clear();
                _handoverUntil = 0;
                P2PLog.Info($"steam: host migrated {oldHost} -> {newHost} (epoch {current.Epoch})");
                HostMigrated?.Invoke(newHost, oldHost, current.Epoch);
                if (!Active) return;
                ResetLinks();
                if (!Active) return;
            }
            else
            {
                _room.Epoch = current.Epoch;
            }

            // 3. 새 멤버와 링크 표시
            var members = current.Members.ToArray();
            foreach (var member in members)
            {
                if (_room.TryGetMember(member.Player, out var info))
                {
                    info.Link = member.Linked ? LinkType.Steam : LinkType.None;
                    continue;
                }
                AddMemberLocal(member);
                if (!Active) return;
            }
        }

        private void AddMemberLocal(SteamRoomMember member)
        {
            var info = ToInfo(member);
            _room.SetMember(info);
            // 호스트는 새 멤버의 링크를 바로 만듭니다(상대의 Hello를 받을 준비). 순서는 서버 모드와 같습니다: 링크 → MemberJoined.
            if (_room.IsHost && member.Id != _platform.LocalId) EnsureLink(member.Player, member.Id);
            MemberJoined?.Invoke(info);
        }

        private void RemoveMemberLocal(SteamRoomMember member, LeaveReason reason)
        {
            _room.RemoveMember(member.Player);
            RemoveLink(member.Player, notify: true);
            _lastChange.Remove(member.Id);
            P2PLog.Debug($"steam: {member.Player} left ({reason})");
            MemberLeft?.Invoke(member.Player, reason);
        }

        private LeaveReason ReasonOf(ulong id)
        {
            if (_bans.Contains(id)) return LeaveReason.Kicked;
            if (_lastChange.TryGetValue(id, out var change))
            {
                if (change == SteamMemberChange.Disconnected) return LeaveReason.Disconnected;
                if (change == SteamMemberChange.Kicked) return LeaveReason.Kicked;
            }
            return LeaveReason.Left;
        }

        private MemberInfo ToInfo(SteamRoomMember member) => new MemberInfo
        {
            Player = member.Player,
            AccountId = member.Id.ToString(CultureInfo.InvariantCulture),
            DisplayName = NameOf(member.Id),
            Link = member.Linked ? LinkType.Steam : LinkType.None,
        };

        private string NameOf(ulong id) => (id == _platform.LocalId ? _platform.LocalName : _platform.GetMemberName(id)) ?? string.Empty;

        /// <summary>Steam이 닉네임을 늦게 알려준 멤버의 이름을 채웁니다.</summary>
        private void RefreshNames()
        {
            if (_room == null || _state == null) return;
            foreach (var member in _state.Members)
            {
                if (!_room.TryGetMember(member.Player, out var info) || !string.IsNullOrEmpty(info.DisplayName)) continue;
                string name = NameOf(member.Id);
                if (name.Length > 0) info.DisplayName = name;
            }
        }

        // ---- 호스트: 멤버 표 관리 ----

        private void ReconcileAsHost()
        {
            ulong local = _platform.LocalId;
            _memberBuffer.Clear();
            _platform.GetLobbyMembers(_lobby, _memberBuffer);
            try
            {
                // 떠났거나, 강퇴됐거나, 나갔다가 다시 들어온(입장 nonce가 바뀐) 멤버를 표에서 뺍니다.
                for (int i = _state.Members.Count - 1; i >= 0; i--)
                {
                    if (i >= _state.Members.Count) continue; // 이벤트 처리기가 표를 바꾼 경우
                    var member = _state.Members[i];
                    if (member.Id == local) continue;
                    bool banned = _bans.Contains(member.Id);
                    if (!banned && _memberBuffer.Contains(member.Id))
                    {
                        string join = _platform.GetLobbyMemberData(_lobby, member.Id, SteamLobbyData.MemberKeyJoin);
                        if (!SteamLobbyData.TryParseJoin(join, out _, out string current) || current == member.Nonce) continue;
                    }
                    _state.Members.RemoveAt(i);
                    _dirty = true;
                    RemoveMemberLocal(member, banned ? LeaveReason.Kicked : ReasonOf(member.Id));
                    if (!Active) return;
                }

                // 로비에서 완전히 빠진 이전 호스트의 기록은 지웁니다(나중에 다시 들어오면 새 nonce로 옵니다).
                if (_retired.Count > 0)
                {
                    _retiredBuffer.Clear();
                    foreach (var pair in _retired)
                        if (!_memberBuffer.Contains(pair.Key)) _retiredBuffer.Add(pair.Key);
                    foreach (ulong id in _retiredBuffer) _retired.Remove(id);
                }

                // 새 멤버를 받습니다. 입장 표시(프로토콜 버전과 nonce)가 도착한 멤버만 대상입니다.
                RefreshDenied();
                bool hasPassword = !string.IsNullOrEmpty(_platform.GetLobbyData(_lobby, SteamLobbyData.KeyPassword));
                var type = SteamLobbyData.ReadType(_platform, _lobby);
                if (SteamLobbyData.IsRestricted(type)) CollectVouches();
                long now = Now;
                int capacity = _room.MaxPlayers > 0 ? Math.Min(_room.MaxPlayers, ProtocolLimits.MaxMembers) : ProtocolLimits.MaxPlayersPerRoom;
                for (int i = 0; i < _memberBuffer.Count; i++)
                {
                    ulong id = _memberBuffer[i];
                    if (id == local || id == 0 || _bans.Contains(id) || _state.TryGet(id, out _)) continue;
                    string join = _platform.GetLobbyMemberData(_lobby, id, SteamLobbyData.MemberKeyJoin);
                    if (!SteamLobbyData.TryParseJoin(join, out int version, out string nonce)) continue;
                    if (version != ProtocolInfo.Version) continue;
                    if (_retired.TryGetValue(id, out string retired) && retired == nonce) continue; // 떠나는 중인 이전 호스트
                    var admission = Admit(id, nonce, hasPassword, type, now, out var denyReason);
                    if (admission == AdmissionResult.Wait) continue;
                    if (admission == AdmissionResult.Deny)
                    {
                        Deny(id, nonce, denyReason);
                        continue;
                    }
                    if (_state.Members.Count >= capacity || _state.NextPlayer > PlayerRef.MaxRawValue) continue;
                    var member = new SteamRoomMember { Player = new PlayerRef(_state.NextPlayer++), Id = id, Nonce = nonce };
                    _state.Members.Add(member);
                    _dirty = true;
                    P2PLog.Info($"steam: accepted {id} as {member.Player}");
                    AddMemberLocal(member);
                    if (!Active) return;
                }
                PrunePending();
            }
            finally
            {
                // 이벤트 처리기가 예외를 던져도 바뀐 표는 게시합니다.
                if (_dirty && Active) Publish();
            }
        }

        private void Publish()
        {
            _state.Revision++;
            if (_platform.SetLobbyData(_lobby, SteamLobbyData.KeyState, _state.Encode())) _dirty = false;
            else P2PLog.Warning("steam: could not publish the room state (lost lobby ownership?)");
        }

        /// <summary>호스트: 멤버에게서 첫 게임 데이터를 받음. 그 멤버는 이제 게임 상태를 가진 승계 후보입니다.</summary>
        private void MarkLinked(SteamRoomMember member)
        {
            member.Linked = true;
            if (_room.TryGetMember(member.Player, out var info)) info.Link = LinkType.Steam;
            _dirty = true;
            if (_platform.GetLobbyOwner(_lobby) == _platform.LocalId) Publish();
        }

        // ---- 호스트 승계 ----

        /// <summary>로비 소유권이 이 피어에게 왔습니다(이전 호스트가 넘겼거나, 나가서 Steam이 넘김).</summary>
        private void TryPromote(SteamRoomState published)
        {
            ulong local = _platform.LocalId;
            // 가장 최근 상태를 기준으로 이어받습니다.
            var basis = _state;
            if (published != null && (basis == null || published.Epoch > basis.Epoch ||
                                      (published.Epoch == basis.Epoch && published.Revision > basis.Revision)))
                basis = published;
            if (basis == null)
            {
                // 만든 쪽이 상태를 게시하기 전에 나간 로비: 처음부터 시작합니다.
                _state = SteamRoomState.Initial(local, _nonce);
                Publish();
                EnterRoom();
                return;
            }

            bool inTable = basis.TryGet(local, out var me) && me.Nonce == _nonce;
            if (!inTable || !me.Linked)
            {
                // 이 피어는 아직 게임 상태가 없습니다(참가 중). 이 피어가 호스트가 되면 진행 중인 게임이 사라지므로,
                // 게임 상태를 가진 멤버가 있으면 그쪽으로 소유권을 넘깁니다.
                long now = Now;
                if (now < _handoverUntil) return;
                var target = PickSuccessor(basis, skipTried: true, preferLowPing: false);
                if (target != null)
                {
                    _handoverTried.Add(target.Id);
                    if (_platform.SetLobbyOwner(_lobby, target.Id))
                    {
                        _handoverUntil = now + Ticks(Settings.HandoverWaitSeconds);
                        P2PLog.Info($"steam: this peer has no game state yet; handing the lobby over to {target.Player}");
                    }
                    else
                    {
                        _evaluateAgain = true; // 다음 후보를 봅니다.
                    }
                    return;
                }
            }
            Claim(basis);
        }

        /// <summary>
        /// 승계 후보: 게임 상태를 가졌고(Linked) 지금 로비에 있는 멤버. 떠나는 호스트는 지연이 가장 작은 멤버를,
        /// 그 밖에는 가장 먼저 들어온 멤버(작은 PlayerRef)를 고릅니다.
        /// </summary>
        private SteamRoomMember PickSuccessor(SteamRoomState basis, bool skipTried, bool preferLowPing)
        {
            ulong local = _platform.LocalId;
            _memberBuffer.Clear();
            _platform.GetLobbyMembers(_lobby, _memberBuffer);
            SteamRoomMember best = null;
            int bestPing = int.MaxValue;
            foreach (var member in basis.Members)
            {
                if (member.Id == local || !member.Linked) continue;
                if (member.Id == basis.Host && basis.Host != local) continue; // 소유권을 내놓은 이전 호스트
                if (!_memberBuffer.Contains(member.Id) || _bans.Contains(member.Id)) continue;
                if (skipTried && _handoverTried.Contains(member.Id)) continue;
                int ping = int.MaxValue;
                if (preferLowPing)
                {
                    int measured = _platform.GetPingMs(member.Id);
                    if (measured >= 0) ping = measured;
                }
                if (best == null || ping < bestPing || (ping == bestPing && member.Player.RawValue < best.Player.RawValue))
                {
                    best = member;
                    bestPing = ping;
                }
            }
            return best;
        }

        /// <summary>호스트를 이어받습니다: epoch를 올리고, 떠난 멤버를 뺀 표를 게시합니다.</summary>
        private void Claim(SteamRoomState basis)
        {
            ulong local = _platform.LocalId;
            _memberBuffer.Clear();
            _platform.GetLobbyMembers(_lobby, _memberBuffer);
            var next = new SteamRoomState { Epoch = basis.Epoch + 1, Revision = 0, Host = local, NextPlayer = basis.NextPlayer };
            foreach (var member in basis.Members)
            {
                if (member.Id == local)
                {
                    if (member.Nonce == _nonce) next.Members.Add(member.Clone());
                    continue;
                }
                // 소유권이 넘어왔다는 것은 이전 호스트가 떠났다는 뜻입니다(아직 멤버 목록에 남아 있어도).
                if (member.Id == basis.Host)
                {
                    _retired[member.Id] = member.Nonce;
                    continue;
                }
                if (!_memberBuffer.Contains(member.Id) || _bans.Contains(member.Id)) continue;
                next.Members.Add(member.Clone());
            }
            if (!next.TryGet(local, out var mine))
            {
                if (next.NextPlayer > PlayerRef.MaxRawValue)
                {
                    Close(DisconnectCode.None);
                    return;
                }
                mine = new SteamRoomMember { Player = new PlayerRef(next.NextPlayer++), Id = local, Nonce = _nonce };
                next.Members.Add(mine);
            }
            mine.Linked = true;

            // 호스트가 된 뒤에는 로비 데이터에서 속성을 다시 읽지 않으므로, 아직 반영하지 않은 변경을 지금 반영합니다.
            if (_room != null && _propertiesStale) RefreshProperties();
            if (!Active) return;

            var previous = _state;
            _state = next;
            _handoverTried.Clear();
            _handoverUntil = 0;
            _hostFailedAt = -1;
            // 먼저 게시해서 다른 피어가 곧바로 새 호스트를 따르게 합니다.
            Publish();
            P2PLog.Info($"steam: took over as host (epoch {next.Epoch}, {next.Members.Count} members)");
            if (_room == null || previous == null) EnterRoom();
            else ApplyTransition(previous);
            _evaluateAgain = true; // 기다리던 멤버를 바로 받습니다.
        }

        /// <summary>떠나는 호스트: 게임을 이어갈 멤버에게 로비 소유권을 넘깁니다. 후보가 없으면 Steam이 남은 멤버 중에서 고릅니다.</summary>
        private void HandOverBeforeLeaving()
        {
            if (_platform.GetLobbyOwner(_lobby) != _platform.LocalId) return;
            if (_dirty) Publish();
            var successor = PickSuccessor(_state, skipTried: false, preferLowPing: true);
            if (successor == null) return;
            if (_platform.SetLobbyOwner(_lobby, successor.Id))
                P2PLog.Info($"steam: leaving; handed the lobby over to {successor.Player}");
        }

        // ---- 강퇴 ----

        private void RefreshBans()
        {
            string raw = _platform.GetLobbyData(_lobby, SteamLobbyData.KeyBans);
            if (raw == _bansRaw) return;
            _bansRaw = raw;
            SteamLobbyData.ParseBans(raw, _bans);
        }

        /// <summary>
        /// 호스트: 멤버를 강퇴합니다. 표에서 빼고 강퇴 목록에 올려서, 그 계정은 이 룸에 다시 들어올 수 없습니다.
        /// Steam 로비에는 강제 퇴장 기능이 없어서, 강퇴된 클라이언트가 스스로 로비를 떠납니다(정상 클라이언트는 그렇게 함).
        /// </summary>
        public void Kick(PlayerRef player)
        {
            if (!IsActiveHost("kick players")) return;
            if (!_state.TryGet(player, out var member) || member.Id == _platform.LocalId)
            {
                P2PLog.Warning($"steam: cannot kick {player}: not another member of this room");
                return;
            }
            if (!_bans.Contains(member.Id)) _bans.Add(member.Id);
            while (_bans.Count > SteamLobbyData.MaxBans) _bans.RemoveAt(0);
            _bansRaw = SteamLobbyData.FormatBans(_bans);
            _platform.SetLobbyData(_lobby, SteamLobbyData.KeyBans, _bansRaw);
            _state.Members.Remove(member);
            _dirty = true;
            Publish();
            P2PLog.Info($"steam: kicked {player}");
            RemoveMemberLocal(member, LeaveReason.Kicked);
        }

        private bool IsActiveHost(string action)
        {
            ulong local = _platform.LocalId;
            if (_phase == Phase.Joined && _state != null && _state.Host == local && _platform.GetLobbyOwner(_lobby) == local) return true;
            P2PLog.Warning($"steam: only the host can {action}");
            return false;
        }

        // ---- 룸 속성 ----

        /// <summary>호스트: 참가 허용/목록 노출/메타데이터를 바꿉니다. metadata는 통째로 바뀝니다.</summary>
        public void SetRoomProperties(bool? isOpen = null, bool? isVisible = null, Dictionary<string, string> metadata = null)
        {
            if (metadata != null)
            {
                string error = RoomMetadata.Validate(metadata);
                if (error != null) throw new ArgumentException(error, nameof(metadata));
            }
            if (!IsActiveHost("change room properties")) return;

            if (isOpen.HasValue)
            {
                _platform.SetLobbyJoinable(_lobby, isOpen.Value);
                _platform.SetLobbyData(_lobby, SteamLobbyData.KeyOpen, isOpen.Value ? "1" : "0");
                _room.IsOpen = isOpen.Value;
            }
            if (isVisible.HasValue)
            {
                _platform.SetLobbyData(_lobby, SteamLobbyData.KeyVisible, isVisible.Value ? "1" : "0");
                _room.IsVisible = isVisible.Value;
            }
            if (metadata != null)
            {
                var updated = new Dictionary<string, string>(metadata.Count, StringComparer.Ordinal);
                var keys = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                foreach (var pair in metadata)
                {
                    updated[pair.Key] = pair.Value ?? string.Empty;
                    keys.Add(SteamLobbyData.EncodeMetadataKey(pair.Key));
                }
                // 새 맵에 없는 키는 지웁니다.
                _dataBuffer.Clear();
                _platform.GetLobbyData(_lobby, _dataBuffer);
                foreach (var pair in _dataBuffer)
                    if (pair.Key.StartsWith(SteamLobbyData.MetadataPrefix, StringComparison.OrdinalIgnoreCase) && !keys.Contains(pair.Key))
                        _platform.DeleteLobbyData(_lobby, pair.Key);
                _dataBuffer.Clear();
                foreach (var pair in updated)
                    _platform.SetLobbyData(_lobby, SteamLobbyData.EncodeMetadataKey(pair.Key), pair.Value);
                _room.Metadata = updated;
            }
            PropertiesChanged?.Invoke(_room);
        }

        /// <summary>호스트가 아닌 피어: 로비 데이터에서 룸 속성을 다시 읽고, 바뀌었으면 알립니다.</summary>
        private void RefreshProperties()
        {
            _propertiesStale = false;
            bool open = _platform.GetLobbyData(_lobby, SteamLobbyData.KeyOpen) != "0";
            bool visible = _platform.GetLobbyData(_lobby, SteamLobbyData.KeyVisible) == "1";
            var type = SteamLobbyData.ReadType(_platform, _lobby);
            var metadata = SteamLobbyData.ReadMetadata(_platform, _lobby, _dataBuffer);
            if (open == _room.IsOpen && visible == _room.IsVisible && type == _room.SteamLobbyType && SameMap(metadata, _room.Metadata)) return;
            _room.IsOpen = open;
            _room.IsVisible = visible;
            _room.SteamLobbyType = type;
            _room.Metadata = metadata;
            PropertiesChanged?.Invoke(_room);
        }

        private static bool SameMap(Dictionary<string, string> a, Dictionary<string, string> b)
        {
            if (a == null || b == null) return a == b;
            if (a.Count != b.Count) return false;
            foreach (var pair in a)
                if (!b.TryGetValue(pair.Key, out string value) || value != pair.Value) return false;
            return true;
        }
    }
}
