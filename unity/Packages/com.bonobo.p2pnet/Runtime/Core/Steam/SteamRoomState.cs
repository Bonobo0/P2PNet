using System.Collections.Generic;
using System.Globalization;
using System.Text;

namespace P2PNet
{
    /// <summary>룸 제어 상태의 멤버 한 명.</summary>
    internal sealed class SteamRoomMember
    {
        public PlayerRef Player;
        public ulong Id;

        /// <summary>호스트와 게임 데이터를 주고받은 적이 있는지(게임 상태를 가진 피어). 호스트 승계 후보를 고를 때 씁니다.</summary>
        public bool Linked;

        /// <summary>이 멤버가 입장할 때 멤버 데이터에 적은 값. 같은 계정의 예전 입장 기록과 구분합니다.</summary>
        public string Nonce;

        public SteamRoomMember Clone() => (SteamRoomMember)MemberwiseClone();
    }

    /// <summary>
    /// 호스트(로비 소유자)가 로비 데이터 <see cref="SteamLobbyData.KeyState"/>에 게시하는 룸 제어 상태.
    /// 서버 모드에서 서버가 하던 일(PlayerRef 할당, 호스트와 epoch 결정)의 결과를 값 하나에 담아서, 다른 피어가 항상
    /// 일관된 한 시점의 상태를 봅니다.
    ///
    /// 형식: <c>epoch;revision;hostId;nextPlayer;ref:id:linked:nonce,ref:id:linked:nonce,...</c> (모두 10진수, nonce는 hex)
    /// </summary>
    internal sealed class SteamRoomState
    {
        private const int MaxTextLength = 4096;

        /// <summary>호스트 epoch. 호스트가 바뀔 때마다 1씩 오릅니다.</summary>
        public uint Epoch;

        /// <summary>같은 epoch 안에서 게시할 때마다 오르는 번호.</summary>
        public uint Revision;

        public ulong Host;

        /// <summary>다음에 할당할 PlayerRef. 재사용하지 않습니다.</summary>
        public int NextPlayer;

        public readonly List<SteamRoomMember> Members = new List<SteamRoomMember>();

        /// <summary>룸을 만든 직후의 상태: 만든 쪽이 PlayerRef 1번이자 호스트.</summary>
        public static SteamRoomState Initial(ulong host, string nonce)
        {
            var state = new SteamRoomState { Epoch = 1, Revision = 1, Host = host, NextPlayer = 2 };
            state.Members.Add(new SteamRoomMember { Player = new PlayerRef(1), Id = host, Linked = true, Nonce = nonce });
            return state;
        }

        public bool TryGet(ulong id, out SteamRoomMember member)
        {
            for (int i = 0; i < Members.Count; i++)
            {
                if (Members[i].Id != id) continue;
                member = Members[i];
                return true;
            }
            member = null;
            return false;
        }

        public bool TryGet(PlayerRef player, out SteamRoomMember member)
        {
            for (int i = 0; i < Members.Count; i++)
            {
                if (Members[i].Player != player) continue;
                member = Members[i];
                return true;
            }
            member = null;
            return false;
        }

        public PlayerRef PlayerOf(ulong id) => TryGet(id, out var member) ? member.Player : PlayerRef.None;

        public SteamRoomState Clone()
        {
            var copy = new SteamRoomState { Epoch = Epoch, Revision = Revision, Host = Host, NextPlayer = NextPlayer };
            foreach (var member in Members) copy.Members.Add(member.Clone());
            return copy;
        }

        public string Encode()
        {
            var builder = new StringBuilder(64 + Members.Count * 40);
            var culture = CultureInfo.InvariantCulture;
            builder.Append(Epoch.ToString(culture)).Append(';')
                .Append(Revision.ToString(culture)).Append(';')
                .Append(Host.ToString(culture)).Append(';')
                .Append(NextPlayer.ToString(culture)).Append(';');
            for (int i = 0; i < Members.Count; i++)
            {
                var member = Members[i];
                if (i > 0) builder.Append(',');
                builder.Append(member.Player.RawValue.ToString(culture)).Append(':')
                    .Append(member.Id.ToString(culture)).Append(':')
                    .Append(member.Linked ? '1' : '0').Append(':')
                    .Append(member.Nonce);
            }
            return builder.ToString();
        }

        /// <summary>로비 데이터에서 읽은 값을 풉니다. 형식이나 값이 하나라도 틀리면 false(그 상태는 무시).</summary>
        public static bool TryParse(string text, out SteamRoomState state)
        {
            state = null;
            if (string.IsNullOrEmpty(text) || text.Length > MaxTextLength) return false;
            string[] parts = text.Split(';');
            if (parts.Length != 5) return false;
            var culture = CultureInfo.InvariantCulture;
            var result = new SteamRoomState();
            if (!uint.TryParse(parts[0], NumberStyles.None, culture, out result.Epoch) || result.Epoch == 0) return false;
            if (!uint.TryParse(parts[1], NumberStyles.None, culture, out result.Revision)) return false;
            if (!ulong.TryParse(parts[2], NumberStyles.None, culture, out result.Host) || result.Host == 0) return false;
            if (!int.TryParse(parts[3], NumberStyles.None, culture, out result.NextPlayer)) return false;

            string[] members = parts[4].Split(',');
            if (members.Length == 0 || members.Length > ProtocolLimits.MaxMembers) return false;
            int maxPlayer = 0;
            foreach (string entry in members)
            {
                string[] fields = entry.Split(':');
                if (fields.Length != 4) return false;
                if (!int.TryParse(fields[0], NumberStyles.None, culture, out int player) || player < 1 || player > PlayerRef.MaxRawValue) return false;
                if (!ulong.TryParse(fields[1], NumberStyles.None, culture, out ulong id) || id == 0) return false;
                if (fields[2] != "0" && fields[2] != "1") return false;
                if (!SteamLobbyData.IsNonce(fields[3])) return false;
                var playerRef = new PlayerRef(player);
                if (result.TryGet(id, out _) || result.TryGet(playerRef, out _)) return false;
                result.Members.Add(new SteamRoomMember { Player = playerRef, Id = id, Linked = fields[2] == "1", Nonce = fields[3] });
                if (player > maxPlayer) maxPlayer = player;
            }
            // 호스트는 멤버여야 하고, 다음 PlayerRef는 이미 쓴 번호보다 커야 합니다.
            if (!result.TryGet(result.Host, out _)) return false;
            if (result.NextPlayer <= maxPlayer || result.NextPlayer > PlayerRef.MaxRawValue + 1) return false;
            state = result;
            return true;
        }
    }
}
