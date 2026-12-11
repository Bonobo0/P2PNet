using System;
using System.Collections.Generic;
using System.Security.Cryptography;

namespace P2PNet
{
    /// <summary>로비 API 오류. StatusCode 0은 네트워크 오류입니다.</summary>
    public sealed class LobbyException : Exception
    {
        public int StatusCode { get; }

        /// <summary>서버 오류 코드 (room_not_found, wrong_password, room_full, room_closed, rate_limited ...).</summary>
        public string ErrorCode { get; }

        public LobbyException(int statusCode, string errorCode, string message) : base(message)
        {
            StatusCode = statusCode;
            ErrorCode = errorCode;
        }
    }

    /// <summary>로그인 결과.</summary>
    public sealed class AuthSession
    {
        public string AccessToken;
        public string AccountId;
        public string DisplayName;
        public DateTime ExpiresAtUtc;
    }

    /// <summary>룸 정보.</summary>
    public sealed class RoomSummary
    {
        public string RoomId;
        public string Code;
        public string Name;
        public int PlayerCount;
        public int MaxPlayers;
        public bool IsOpen;
        public bool IsVisible;
        public bool HasPassword;
        public Dictionary<string, string> Metadata = new Dictionary<string, string>();

        /// <summary>Steam 모드 전용: Steam 로비 종류. 서버 모드와 로비 종류를 적지 않은 룸에서는 null입니다.</summary>
        public SteamLobbyType? SteamLobbyType;

        internal static RoomSummary FromJson(Dictionary<string, object> json) => new RoomSummary
        {
            RoomId = json.GetString("roomId"),
            Code = json.GetString("code"),
            Name = json.GetString("name"),
            PlayerCount = json.GetInt("playerCount"),
            MaxPlayers = json.GetInt("maxPlayers"),
            IsOpen = json.GetBool("isOpen"),
            IsVisible = json.GetBool("isVisible"),
            HasPassword = json.GetBool("hasPassword"),
            Metadata = json.GetStringMap("metadata"),
        };

        public override string ToString() => $"{Code} \"{Name}\" {PlayerCount}/{MaxPlayers}{(HasPassword ? " (password)" : "")}";
    }

    /// <summary>룸 생성/참가 결과. JoinTicket을 제한 시간 안에 UDP 제어 연결로 제출해야 합니다.</summary>
    public sealed class JoinTicketInfo
    {
        public RoomSummary Room;
        public string JoinTicket;
        public int ExpiresInSeconds;
        public string UdpHost;
        public int UdpPort;
    }

    public sealed class RoomListPage
    {
        public List<RoomSummary> Rooms = new List<RoomSummary>();
        public int Total;
        public int Offset;
        public int Limit;
    }

    public sealed class CreateRoomOptions
    {
        public string Name;
        public int? MaxPlayers;
        public bool? IsVisible;
        public bool? IsOpen;
        public string Password;
        public Dictionary<string, string> Metadata;

        /// <summary>
        /// Steam 모드 전용: Steam 로비 종류. null이면 <see cref="P2PNet.SteamLobbyType.Public"/>입니다.
        /// Private와 FriendsOnly 로비는 검색에 나오지 않아서 룸 코드로 참가할 수 없습니다(초대나 친구 목록으로 참가).
        /// 서버 모드에서는 쓰지 않습니다.
        /// </summary>
        public SteamLobbyType? SteamLobbyType;

        internal Dictionary<string, object> ToJson()
        {
            var json = new Dictionary<string, object>();
            if (Name != null) json["name"] = Name;
            if (MaxPlayers.HasValue) json["maxPlayers"] = MaxPlayers.Value;
            if (IsVisible.HasValue) json["isVisible"] = IsVisible.Value;
            if (IsOpen.HasValue) json["isOpen"] = IsOpen.Value;
            if (!string.IsNullOrEmpty(Password)) json["password"] = Password;
            if (Metadata != null) json["metadata"] = Metadata;
            return json;
        }
    }

    public sealed class QuickJoinOptions
    {
        /// <summary>메타데이터 완전 일치 조건. null이면 아무 공개 룸.</summary>
        public Dictionary<string, string> Filter;

        /// <summary>맞는 룸이 없을 때 만들 룸. null이면 no_room_available 오류.</summary>
        public CreateRoomOptions CreateIfNone;
    }

    public sealed class RoomListQuery
    {
        public int Offset;
        public int Limit = 20;
        public Dictionary<string, string> Filter;
    }

    /// <summary>게스트 인증용 기기 식별자.</summary>
    public static class DeviceIdentity
    {
        /// <summary>새 기기 ID(128비트 랜덤, hex 32자)를 만듭니다. 한 번 만들어 저장해 두고 계속 쓰세요.</summary>
        public static string NewDeviceId()
        {
            var bytes = new byte[16];
            using (var rng = RandomNumberGenerator.Create()) rng.GetBytes(bytes);
            var chars = new char[32];
            const string hex = "0123456789abcdef";
            for (int i = 0; i < bytes.Length; i++)
            {
                chars[i * 2] = hex[bytes[i] >> 4];
                chars[i * 2 + 1] = hex[bytes[i] & 0xF];
            }
            return new string(chars);
        }
    }
}
