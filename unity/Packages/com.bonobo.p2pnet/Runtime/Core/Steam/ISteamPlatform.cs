using System;
using System.Collections.Generic;

namespace P2PNet
{
    /// <summary>Steam 로비 종류. 값은 Steamworks ELobbyType과 같습니다.</summary>
    public enum SteamLobbyType
    {
        /// <summary>초대로만 참가합니다. 검색과 친구 목록에 나오지 않아서 룸 코드로는 참가할 수 없습니다.</summary>
        Private = 0,

        /// <summary>친구와 초대받은 사람이 참가합니다. 검색에 나오지 않아서 룸 코드로는 참가할 수 없습니다.</summary>
        FriendsOnly = 1,

        /// <summary>검색에 나오고 친구가 친구 목록에서 참가할 수 있습니다(기본값).</summary>
        Public = 2,

        /// <summary>검색에는 나오지만 친구 목록에는 보이지 않습니다.</summary>
        Invisible = 3,
    }

    /// <summary>로비 검색 거리. 값은 Steamworks ELobbyDistanceFilter와 같습니다.</summary>
    public enum SteamLobbyDistance
    {
        Close = 0,
        Default = 1,
        Far = 2,
        Worldwide = 3,
    }

    /// <summary>로비 생성/입장/검색 결과.</summary>
    public enum SteamLobbyResult
    {
        Ok,
        NotFound,
        Full,

        /// <summary>참가가 막혀 있음(참가 불가로 설정된 로비 등).</summary>
        NotAllowed,
        Banned,
        RateLimited,

        /// <summary>Steam 백엔드에 연결돼 있지 않음.</summary>
        NoConnection,
        Timeout,
        Error,
    }

    /// <summary>로비 멤버 변화.</summary>
    public enum SteamMemberChange
    {
        Entered,
        Left,

        /// <summary>나간다고 알리지 않고 연결이 끊김.</summary>
        Disconnected,
        Kicked,
    }

    /// <summary>로비 검색 조건.</summary>
    public sealed class SteamLobbyQuery
    {
        /// <summary>로비 데이터 키가 값과 정확히 같아야 하는 조건.</summary>
        public readonly List<KeyValuePair<string, string>> Filters = new List<KeyValuePair<string, string>>();

        public int MaxResults = 50;
        public SteamLobbyDistance Distance = SteamLobbyDistance.Default;
    }

    /// <summary>
    /// 받은 P2P 메시지 처리기. data는 배열 기반이어야 하고(<see cref="System.Runtime.InteropServices.MemoryMarshal.TryGetArray{T}"/>),
    /// 콜백 안에서만 유효합니다.
    /// </summary>
    public delegate void SteamMessageHandler(ulong remote, ReadOnlyMemory<byte> data, bool reliable);

    /// <summary>
    /// Steam 모드가 쓰는 Steam 기능(계정, 로비, Steam Datagram Relay 메시지)의 추상화.
    /// Core는 Steamworks를 참조하지 않습니다. Unity에서는 P2PNet.Steam 어셈블리(Facepunch.Steamworks)가 구현하고,
    /// 테스트는 인메모리 구현을 씁니다.
    ///
    /// 규칙:
    /// - 모든 호출과 콜백/이벤트는 <see cref="Poll"/>을 부르는 스레드(메인 스레드) 하나에서 일어납니다.
    /// - 콜백과 이벤트는 <see cref="Poll"/> 안에서만 발생합니다(요청한 호출 안에서 바로 부르지 않음).
    /// - ID는 SteamID64입니다. 0은 없음입니다.
    /// </summary>
    public interface ISteamPlatform
    {
        /// <summary>Steam이 초기화됐고 로그인된 상태인지.</summary>
        bool IsAvailable { get; }

        ulong LocalId { get; }

        /// <summary>로컬 사용자의 Steam 닉네임.</summary>
        string LocalName { get; }

        /// <summary>Steam 콜백을 처리합니다. 매 프레임 호출합니다.</summary>
        void Poll();

        // ---- 로비 ----

        /// <summary>로비를 만들고 들어갑니다. 성공하면 로컬 사용자가 소유자입니다.</summary>
        void CreateLobby(SteamLobbyType type, int maxMembers, Action<SteamLobbyResult, ulong> done);

        /// <summary>로비에 들어갑니다. 성공 콜백 시점에 로비 데이터를 읽을 수 있어야 합니다.</summary>
        void JoinLobby(ulong lobby, Action<SteamLobbyResult> done);

        void LeaveLobby(ulong lobby);

        /// <summary>
        /// 참가할 수 있고 자리가 남은 로비를 찾습니다. 콜백 시점에 찾은 로비의 데이터와 멤버 수를 읽을 수 있어야 합니다.
        /// </summary>
        void RequestLobbyList(SteamLobbyQuery query, Action<SteamLobbyResult, IReadOnlyList<ulong>> done);

        /// <summary>로비 소유자. 로컬 사용자가 멤버가 아니면 0.</summary>
        ulong GetLobbyOwner(ulong lobby);

        /// <summary>소유자만: 소유권을 다른 멤버에게 넘깁니다.</summary>
        bool SetLobbyOwner(ulong lobby, ulong newOwner);

        int GetLobbyMemberLimit(ulong lobby);
        int GetLobbyMemberCount(ulong lobby);

        /// <summary>현재 멤버(로컬 사용자 포함)로 목록을 채웁니다.</summary>
        void GetLobbyMembers(ulong lobby, List<ulong> members);

        /// <summary>로비 데이터. 없으면 빈 문자열.</summary>
        string GetLobbyData(ulong lobby, string key);

        /// <summary>모든 로비 데이터로 목록을 채웁니다.</summary>
        void GetLobbyData(ulong lobby, List<KeyValuePair<string, string>> data);

        /// <summary>소유자만: 로비 데이터를 씁니다. 소유자에게는 바로 반영됩니다.</summary>
        bool SetLobbyData(ulong lobby, string key, string value);

        bool DeleteLobbyData(ulong lobby, string key);

        /// <summary>멤버별 데이터(그 멤버만 쓸 수 있음). 없으면 빈 문자열.</summary>
        string GetLobbyMemberData(ulong lobby, ulong member, string key);

        /// <summary>로컬 사용자의 멤버 데이터를 씁니다.</summary>
        void SetLobbyMemberData(ulong lobby, string key, string value);

        /// <summary>소유자만: 참가를 받을지 정합니다.</summary>
        bool SetLobbyJoinable(ulong lobby, bool joinable);

        /// <summary>소유자만: 로비 종류를 바꿉니다.</summary>
        bool SetLobbyType(ulong lobby, SteamLobbyType type);

        /// <summary>사용자의 Steam 닉네임. 아직 모르면 빈 문자열.</summary>
        string GetMemberName(ulong member);

        /// <summary>사용자가 로컬 사용자의 Steam 친구인지.</summary>
        bool IsFriend(ulong user);

        /// <summary>
        /// Steam 친구가 들어가 있는 로비(친구 목록에 보이는 Public, FriendsOnly 로비)를 찾습니다.
        /// 콜백 시점에 찾은 로비의 데이터와 멤버 수를 읽을 수 있어야 합니다(<see cref="RequestLobbyList"/>와 같음).
        /// </summary>
        void RequestFriendLobbies(Action<SteamLobbyResult, IReadOnlyList<ulong>> done);

        /// <summary>친구를 로비에 초대합니다.</summary>
        bool InviteToLobby(ulong lobby, ulong user);

        /// <summary>Steam 오버레이의 초대 창을 엽니다. 오버레이를 쓸 수 없으면 false.</summary>
        bool OpenInviteDialog(ulong lobby);

        /// <summary>로비 데이터나 멤버 데이터, 소유자가 바뀜: (로비).</summary>
        event Action<ulong> LobbyDataChanged;

        /// <summary>멤버가 들어오거나 나감: (로비, 멤버, 변화).</summary>
        event Action<ulong, ulong, SteamMemberChange> LobbyMemberChanged;

        /// <summary>사용자가 초대를 수락하거나 친구 목록에서 참가를 누름: (로비).</summary>
        event Action<ulong> LobbyJoinRequested;

        /// <summary>Steam과의 연결이 끊겨 로비에서 빠짐: (로비).</summary>
        event Action<ulong> LobbyConnectionLost;

        // ---- P2P 메시지 (Steam Datagram Relay) ----

        /// <summary>
        /// 사용자에게 메시지를 보냅니다. 세션이 없으면 만들고, 실패한 세션은 다시 맺습니다.
        /// reliable 메시지끼리는 보낸 순서대로 도착합니다.
        /// </summary>
        bool SendMessage(ulong remote, int channel, ReadOnlySpan<byte> data, bool reliable);

        /// <summary>채널에 쌓인 메시지를 모두 처리기로 넘깁니다.</summary>
        void ReceiveMessages(int channel, SteamMessageHandler handler);

        /// <summary>상대가 보낸 세션 요청을 받아들입니다.</summary>
        void AcceptSession(ulong remote);

        void CloseSession(ulong remote);

        /// <summary>상대와의 왕복 지연(ms). 모르면 -1.</summary>
        int GetPingMs(ulong remote);

        /// <summary>세션이 없는 상대가 메시지를 보냄: (상대). 받아들이려면 <see cref="AcceptSession"/>을 부릅니다.</summary>
        event Action<ulong> SessionRequested;

        /// <summary>세션을 맺지 못했거나 끊김: (상대).</summary>
        event Action<ulong> SessionFailed;
    }
}
