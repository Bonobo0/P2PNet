using System;
using System.Collections.Generic;
using System.Text;
using System.Threading;
using System.Threading.Tasks;

namespace P2PNet
{
    /// <summary>
    /// P2PNet 서버 REST API 클라이언트 (인증, 룸 생성/목록/참가).
    /// 게스트로 로그인하면 자격 증명을 기억해 두고, 토큰이 만료되거나 401을 받으면 한 번 다시 로그인합니다.
    /// 내부 await는 호출자 SynchronizationContext로 돌아옵니다(Unity에서는 UnityWebRequest가 메인 스레드에서 호출되어야 하기 때문).
    /// </summary>
    public sealed class LobbyClient
    {
        private readonly string _baseUrl;
        private readonly IHttpTransport _http;
        private string _guestAppKey;
        private string _guestDeviceId;
        private string _guestDisplayName;

        public LobbyClient(string baseUrl, IHttpTransport http)
        {
            if (string.IsNullOrEmpty(baseUrl)) throw new ArgumentException("baseUrl is required", nameof(baseUrl));
            _baseUrl = baseUrl.TrimEnd('/');
            _http = http ?? throw new ArgumentNullException(nameof(http));
        }

        public string BaseUrl => _baseUrl;
        public AuthSession Session { get; private set; }
        public bool IsLoggedIn => Session != null;
        public TimeSpan RequestTimeout { get; set; } = TimeSpan.FromSeconds(15);

        /// <summary>현재 시각 (테스트에서 바꿀 수 있음).</summary>
        public Func<DateTime> UtcNow { get; set; } = () => DateTime.UtcNow;

        public async Task<AuthSession> LoginGuestAsync(string appKey, string deviceId, string displayName = null, CancellationToken cancellationToken = default)
        {
            var body = new Dictionary<string, object> { ["appKey"] = appKey, ["deviceId"] = deviceId };
            if (!string.IsNullOrEmpty(displayName)) body["displayName"] = displayName;
            var json = await SendAsync("POST", "/v1/auth/guest", body, authenticated: false, cancellationToken);
            Session = new AuthSession
            {
                AccessToken = json.GetString("accessToken"),
                AccountId = json.GetString("accountId"),
                DisplayName = json.GetString("displayName"),
                ExpiresAtUtc = UtcNow().AddSeconds(json.GetInt("expiresIn")),
            };
            if (string.IsNullOrEmpty(Session.AccessToken)) throw new LobbyException(200, "invalid_response", "missing accessToken");
            _guestAppKey = appKey;
            _guestDeviceId = deviceId;
            _guestDisplayName = displayName;
            return Session;
        }

        /// <summary>외부에서 받은 P2PNet 토큰으로 세션을 설정합니다(자동 재로그인은 하지 않음).</summary>
        public void SetSession(AuthSession session)
        {
            Session = session;
            _guestAppKey = null;
        }

        public async Task<JoinTicketInfo> CreateRoomAsync(CreateRoomOptions options = null, CancellationToken cancellationToken = default)
        {
            var json = await SendAsync("POST", "/v1/rooms", (options ?? new CreateRoomOptions()).ToJson(), true, cancellationToken);
            return ParseTicket(json);
        }

        public async Task<JoinTicketInfo> JoinByCodeAsync(string code, string password = null, CancellationToken cancellationToken = default)
        {
            var body = new Dictionary<string, object> { ["code"] = code };
            if (!string.IsNullOrEmpty(password)) body["password"] = password;
            var json = await SendAsync("POST", "/v1/rooms/join", body, true, cancellationToken);
            return ParseTicket(json);
        }

        public async Task<JoinTicketInfo> QuickJoinAsync(QuickJoinOptions options = null, CancellationToken cancellationToken = default)
        {
            var body = new Dictionary<string, object>();
            if (options?.Filter != null) body["filter"] = options.Filter;
            if (options?.CreateIfNone != null) body["createIfNone"] = options.CreateIfNone.ToJson();
            var json = await SendAsync("POST", "/v1/rooms/quick-join", body, true, cancellationToken);
            return ParseTicket(json);
        }

        public async Task<RoomListPage> ListRoomsAsync(RoomListQuery query = null, CancellationToken cancellationToken = default)
        {
            query ??= new RoomListQuery();
            var path = new StringBuilder("/v1/rooms?offset=").Append(query.Offset).Append("&limit=").Append(query.Limit);
            if (query.Filter != null)
                foreach (var pair in query.Filter)
                    path.Append("&meta=").Append(Uri.EscapeDataString(pair.Key + ":" + pair.Value));
            var json = await SendAsync("GET", path.ToString(), null, true, cancellationToken);
            var page = new RoomListPage
            {
                Total = json.GetInt("total"),
                Offset = json.GetInt("offset"),
                Limit = json.GetInt("limit"),
            };
            var rooms = json.GetArray("rooms");
            if (rooms != null)
                foreach (var item in rooms)
                    if (item is Dictionary<string, object> room) page.Rooms.Add(RoomSummary.FromJson(room));
            return page;
        }

        private static JoinTicketInfo ParseTicket(Dictionary<string, object> json)
        {
            var room = json.GetObject("room");
            var udp = json.GetObject("udp");
            var info = new JoinTicketInfo
            {
                Room = room == null ? null : RoomSummary.FromJson(room),
                JoinTicket = json.GetString("joinTicket"),
                ExpiresInSeconds = json.GetInt("expiresIn"),
                UdpHost = udp.GetString("host"),
                UdpPort = udp.GetInt("port"),
            };
            if (info.Room == null || string.IsNullOrEmpty(info.JoinTicket) || string.IsNullOrEmpty(info.UdpHost) || info.UdpPort <= 0)
                throw new LobbyException(200, "invalid_response", "incomplete join response");
            return info;
        }

        private async Task<Dictionary<string, object>> SendAsync(string method, string path, Dictionary<string, object> body, bool authenticated, CancellationToken cancellationToken)
        {
            if (authenticated)
            {
                if (Session == null) throw new LobbyException(401, "not_logged_in", "login first");
                if (CanRelogin && Session.ExpiresAtUtc <= UtcNow().AddSeconds(60)) await ReloginAsync(cancellationToken);
            }

            var response = await SendOnceAsync(method, path, body, authenticated, cancellationToken);
            if (authenticated && response.StatusCode == 401 && CanRelogin)
            {
                await ReloginAsync(cancellationToken);
                response = await SendOnceAsync(method, path, body, true, cancellationToken);
            }
            return ParseResponse(response);
        }

        private bool CanRelogin => _guestAppKey != null;

        private Task ReloginAsync(CancellationToken cancellationToken) =>
            LoginGuestAsync(_guestAppKey, _guestDeviceId, _guestDisplayName, cancellationToken);

        private Task<HttpResponseData> SendOnceAsync(string method, string path, Dictionary<string, object> body, bool authenticated, CancellationToken cancellationToken)
        {
            var request = new HttpRequestData
            {
                Method = method,
                Url = _baseUrl + path,
                JsonBody = body == null ? null : Json.Serialize(body),
                BearerToken = authenticated ? Session?.AccessToken : null,
                Timeout = RequestTimeout,
            };
            return _http.SendAsync(request, cancellationToken);
        }

        private static Dictionary<string, object> ParseResponse(HttpResponseData response)
        {
            if (response.StatusCode == 0) throw new LobbyException(0, "network_error", response.Error ?? "network error");

            Dictionary<string, object> json = null;
            if (!string.IsNullOrEmpty(response.Body))
            {
                try
                {
                    json = Json.Parse(response.Body) as Dictionary<string, object>;
                }
                catch (JsonParseException)
                {
                    json = null;
                }
            }

            if (response.IsSuccess)
                return json ?? throw new LobbyException(response.StatusCode, "invalid_response", "response is not a JSON object");

            string code = json.GetString("error") ?? (response.StatusCode == 401 ? "unauthorized" : "http_" + response.StatusCode);
            string message = json.GetString("message") ?? $"HTTP {response.StatusCode}";
            throw new LobbyException(response.StatusCode, code, message);
        }
    }
}
