using System;
using System.Collections.Generic;

namespace P2PNet
{
    /// <summary>
    /// 입장 제한: 비밀번호 룸과 친구 전용/비공개 룸.
    ///
    /// - 비밀번호 룸: 로비 데이터에는 솔트만 있습니다(<see cref="SteamLobbyData.KeyPassword"/>). 참가자는 비밀번호로 만든 룸 키로
    ///   입장 증명을 멤버 데이터에 쓰고(<see cref="SteamLobbyData.MemberKeyProof"/>), 호스트가 자기 룸 키로 확인합니다.
    ///   룸 키는 비밀번호를 아는 멤버만 가지므로, 호스트가 바뀌어도 새 호스트가 같은 확인을 합니다.
    /// - 친구 전용/비공개 룸: 호스트 자신이나 이미 받아들인 멤버 누군가의 Steam 친구만 받아들입니다. 멤버는 대기자 중 자기 친구를
    ///   멤버 데이터로 보증합니다(<see cref="SteamLobbyData.MemberKeyVouch"/>). Steam은 이런 로비도 로비 ID만 알면 들어올 수 있게
    ///   두므로 호스트가 한 번 더 가립니다.
    /// - 거부는 로비 데이터 <see cref="SteamLobbyData.KeyDenied"/>에 (계정, 입장 nonce, 사유)로 적습니다. 참가자는 그것을 보고 오류로
    ///   끝냅니다(<see cref="SteamLobbyClient"/>).
    /// </summary>
    public sealed partial class SteamRoomConnection
    {
        private enum AdmissionResult
        {
            Admit,
            Wait,
            Deny,
        }

        private readonly List<SteamDenial> _denied = new List<SteamDenial>();
        private readonly Dictionary<ulong, KeyValuePair<string, long>> _pendingSince = new Dictionary<ulong, KeyValuePair<string, long>>();
        private readonly HashSet<ulong> _vouched = new HashSet<ulong>();
        private readonly List<ulong> _idBuffer = new List<ulong>();
        private readonly List<ulong> _pruneBuffer = new List<ulong>();
        private string _deniedRaw;
        private string _vouchRaw;
        private int _passwordFailures;
        private int _passwordLockouts;
        private long _passwordLockedUntil;

        /// <summary>
        /// 호스트: Steam 로비 종류를 바꿉니다. FriendsOnly나 Private로 바꾸면 그 뒤로 들어오는 사람은 멤버 누군가의 Steam 친구여야 합니다
        /// (이미 들어온 멤버는 그대로). Public/Invisible로 바꾸면 룸 코드와 룸 목록으로 다시 찾을 수 있습니다.
        /// 호스트가 아니거나 Steam이 거부하면 false.
        /// </summary>
        public bool SetLobbyType(SteamLobbyType type)
        {
            if (!IsActiveHost("change the lobby type")) return false;
            if (!_platform.SetLobbyType(_lobby, type))
            {
                P2PLog.Warning("steam: could not change the lobby type");
                return false;
            }
            _platform.SetLobbyData(_lobby, SteamLobbyData.KeyType, SteamLobbyData.FormatType(type));
            _room.SteamLobbyType = type;
            PropertiesChanged?.Invoke(_room);
            return true;
        }

        private void RefreshDenied()
        {
            string raw = _platform.GetLobbyData(_lobby, SteamLobbyData.KeyDenied);
            if (raw == _deniedRaw) return;
            _deniedRaw = raw;
            SteamLobbyData.ParseDenied(raw, _denied);
        }

        private bool IsDenied(ulong id, string nonce)
        {
            foreach (var denial in _denied)
                if (denial.Id == id && denial.Nonce == nonce) return true;
            return false;
        }

        /// <summary>참가 중인 피어: 호스트가 이번 입장을 거부했는지.</summary>
        private bool CheckRejected()
        {
            RefreshDenied();
            if (!IsDenied(_platform.LocalId, _nonce)) return false;
            P2PLog.Info("steam: the host rejected this join (wrong password or not a friend of the room's members)");
            Close(DisconnectCode.Rejected);
            return true;
        }

        // ---- 호스트 ----

        /// <summary>호스트: 이번 평가에서 쓸 친구 보증 목록을 모읍니다(받아들인 멤버들의 멤버 데이터).</summary>
        private void CollectVouches()
        {
            _vouched.Clear();
            ulong local = _platform.LocalId;
            foreach (var member in _state.Members)
            {
                if (member.Id == local) continue;
                SteamLobbyData.ParseIds(_platform.GetLobbyMemberData(_lobby, member.Id, SteamLobbyData.MemberKeyVouch), _idBuffer, SteamLobbyData.MaxVouches);
                foreach (ulong id in _idBuffer) _vouched.Add(id);
            }
        }

        /// <summary>호스트: 입장 표시가 있는 대기자를 받아들일지 정합니다.</summary>
        private AdmissionResult Admit(ulong id, string nonce, bool hasPassword, SteamLobbyType? type, long now, out SteamDenyReason reason)
        {
            reason = SteamDenyReason.WrongPassword;
            if (IsDenied(id, nonce)) return AdmissionResult.Wait; // 이미 거부함: 참가자가 스스로 나갑니다.
            if (!hasPassword && !SteamLobbyData.IsRestricted(type)) return AdmissionResult.Admit;

            if (!_pendingSince.TryGetValue(id, out var pending) || pending.Key != nonce)
            {
                pending = new KeyValuePair<string, long>(nonce, now);
                _pendingSince[id] = pending;
            }
            bool waited = now - pending.Value >= Ticks(Settings.AdmissionWaitSeconds);

            if (hasPassword)
            {
                if (_passwordKey == null)
                {
                    // 비밀번호를 모르는 호스트(정상적으로는 생기지 않음): 아무나 들이지 않도록 거부합니다.
                    P2PLog.Warning("steam: this host does not know the room password; rejecting joins");
                    return AdmissionResult.Deny;
                }
                if (now < _passwordLockedUntil)
                {
                    reason = SteamDenyReason.PasswordLocked;
                    return AdmissionResult.Deny;
                }
                string proof = _platform.GetLobbyMemberData(_lobby, id, SteamLobbyData.MemberKeyProof);
                if (string.IsNullOrEmpty(proof) && !waited) return AdmissionResult.Wait;
                if (!SteamLobbyData.VerifyJoinProof(_passwordKey, _lobby, id, nonce, proof))
                {
                    RecordPasswordFailure(now, ref reason);
                    return AdmissionResult.Deny;
                }
                _passwordFailures = 0;
                _passwordLockouts = 0;
            }

            if (SteamLobbyData.IsRestricted(type) && !_platform.IsFriend(id) && !_vouched.Contains(id))
            {
                if (!waited) return AdmissionResult.Wait;
                reason = type == SteamLobbyType.Private ? SteamDenyReason.NotInvited : SteamDenyReason.NotFriend;
                return AdmissionResult.Deny;
            }
            return AdmissionResult.Admit;
        }

        /// <summary>서버 모드와 같은 잠금: 연속으로 틀리면 잠그고, 잠길 때마다 잠금 시간을 두 배로 늘립니다.</summary>
        private void RecordPasswordFailure(long now, ref SteamDenyReason reason)
        {
            reason = SteamDenyReason.WrongPassword;
            _passwordFailures++;
            if (_passwordFailures < Math.Max(1, Settings.MaxPasswordFailures)) return;
            double baseSeconds = Math.Max(0.01, Settings.PasswordLockoutSeconds);
            double seconds = Math.Min(Math.Max(baseSeconds, Settings.PasswordLockoutMaxSeconds), baseSeconds * Math.Pow(2, _passwordLockouts));
            _passwordFailures = 0;
            _passwordLockouts = Math.Min(_passwordLockouts + 1, 30);
            _passwordLockedUntil = now + Ticks(seconds);
            reason = SteamDenyReason.PasswordLocked;
            P2PLog.Warning($"steam: room password locked for {seconds:0.#}s after repeated failures");
        }

        private void Deny(ulong id, string nonce, SteamDenyReason reason)
        {
            _pendingSince.Remove(id);
            _denied.Add(new SteamDenial(id, nonce, reason));
            while (_denied.Count > SteamLobbyData.MaxDenied) _denied.RemoveAt(0);
            _deniedRaw = SteamLobbyData.FormatDenied(_denied);
            _platform.SetLobbyData(_lobby, SteamLobbyData.KeyDenied, _deniedRaw);
            P2PLog.Info($"steam: rejected {id} ({reason})");
        }

        /// <summary>호스트: 로비를 떠났거나 받아들인 대기자의 대기 기록을 지웁니다.</summary>
        private void PrunePending()
        {
            if (_pendingSince.Count == 0) return;
            _pruneBuffer.Clear();
            foreach (var pair in _pendingSince)
                if (!_memberBuffer.Contains(pair.Key) || _state.TryGet(pair.Key, out _)) _pruneBuffer.Add(pair.Key);
            foreach (ulong id in _pruneBuffer) _pendingSince.Remove(id);
        }

        // ---- 멤버 ----

        /// <summary>
        /// 호스트가 아닌 멤버: 친구 전용/비공개 룸이면 입장 대기자 중 자기 Steam 친구를 보증합니다. 바뀐 경우에만 씁니다.
        /// </summary>
        private void UpdateVouches()
        {
            string value = string.Empty;
            if (SteamLobbyData.IsRestricted(SteamLobbyData.ReadType(_platform, _lobby)))
            {
                ulong local = _platform.LocalId;
                _memberBuffer.Clear();
                _platform.GetLobbyMembers(_lobby, _memberBuffer);
                _idBuffer.Clear();
                foreach (ulong id in _memberBuffer)
                {
                    if (_idBuffer.Count >= SteamLobbyData.MaxVouches) break;
                    if (id == local || id == 0 || _state.TryGet(id, out _) || !_platform.IsFriend(id)) continue;
                    _idBuffer.Add(id);
                }
                value = SteamLobbyData.FormatIds(_idBuffer, SteamLobbyData.MaxVouches);
            }
            if (value == (_vouchRaw ?? string.Empty)) return;
            _vouchRaw = value;
            _platform.SetLobbyMemberData(_lobby, SteamLobbyData.MemberKeyVouch, value);
        }
    }
}
