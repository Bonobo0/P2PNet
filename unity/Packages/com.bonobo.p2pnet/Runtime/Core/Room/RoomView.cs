using System.Collections.Generic;

namespace P2PNet
{
    /// <summary>서버 제어 메시지로 유지하는 현재 룸 상태 (클라이언트 쪽 사본).</summary>
    public sealed class RoomView
    {
        private readonly SortedDictionary<PlayerRef, MemberInfo> _members = new SortedDictionary<PlayerRef, MemberInfo>();

        public string RoomId { get; internal set; }
        public string Code { get; internal set; }
        public string Name { get; internal set; }
        public int MaxPlayers { get; internal set; }
        public bool IsOpen { get; internal set; }
        public bool IsVisible { get; internal set; }
        public bool HasPassword { get; internal set; }

        /// <summary>Steam 모드 전용: Steam 로비 종류. 서버 모드에서는 null입니다.</summary>
        public SteamLobbyType? SteamLobbyType { get; internal set; }
        public Dictionary<string, string> Metadata { get; internal set; } = new Dictionary<string, string>();

        public PlayerRef Host { get; internal set; }
        public PlayerRef LocalPlayer { get; internal set; }

        /// <summary>현재 호스트 epoch. 호스트가 바뀔 때마다 1씩 오릅니다.</summary>
        public uint Epoch { get; internal set; }

        public bool IsHost => LocalPlayer.IsValid && Host == LocalPlayer;

        /// <summary>PlayerRef 순으로 정렬된 멤버.</summary>
        public IReadOnlyDictionary<PlayerRef, MemberInfo> Members => _members;

        public int PlayerCount => _members.Count;

        public bool TryGetMember(PlayerRef player, out MemberInfo member) => _members.TryGetValue(player, out member);

        internal void SetMember(MemberInfo member) => _members[member.Player] = member;

        internal bool RemoveMember(PlayerRef player) => _members.Remove(player);

        internal static RoomView FromState(RoomStateMessage state, uint epoch)
        {
            var view = new RoomView
            {
                RoomId = state.RoomId,
                Code = state.Code,
                Name = state.Name,
                MaxPlayers = state.MaxPlayers,
                IsOpen = state.IsOpen,
                IsVisible = state.IsVisible,
                HasPassword = state.HasPassword,
                Metadata = state.Metadata ?? new Dictionary<string, string>(),
                Host = state.Host,
                LocalPlayer = state.LocalPlayer,
                Epoch = epoch,
            };
            foreach (var member in state.Members) view.SetMember(member);
            return view;
        }

        public override string ToString() => $"{Code} \"{Name}\" {PlayerCount}/{MaxPlayers} host={Host} epoch={Epoch}";
    }
}
