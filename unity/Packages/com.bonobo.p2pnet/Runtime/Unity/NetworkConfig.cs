using System;
using UnityEngine;

namespace P2PNet
{
    /// <summary>로비 REST 요청에 쓸 HTTP 구현.</summary>
    public enum HttpBackend
    {
        /// <summary>https는 UnityWebRequest, http(개발 서버)는 HttpClient. 릴리스 빌드에서 loopback이 아닌 http는 UnityWebRequest(Player Settings의 HTTP 허용 여부를 따름)를 씁니다.</summary>
        Auto,
        UnityWebRequest,
        HttpClient,
    }

    /// <summary>운영 모드: 로비와 게임 데이터 전송을 무엇으로 하는지.</summary>
    public enum NetworkMode
    {
        /// <summary>P2PNet 서버: REST 로비, NAT 홀펀칭 직접 연결, 실패하면 서버 Relay (기본값).</summary>
        Server = 0,

        /// <summary>
        /// Steam: Steam 로비로 룸 생성/초대/참가, Steam Datagram Relay로 게임 데이터 전송. P2PNet 서버가 필요 없습니다.
        /// Facepunch.Steamworks DLL과 실행 중인 Steam 클라이언트가 필요합니다.
        /// </summary>
        Steam = 1,
    }

    /// <summary>
    /// NetworkManager 설정. 에셋으로 만들어 NetworkManager에 연결하거나 Resources/NetworkConfig에 두면 자동으로 읽습니다.
    /// 세션 값(TickRate 등)은 호스트 값이 적용되고, 클라이언트는 호스트를 따릅니다.
    /// </summary>
    [CreateAssetMenu(menuName = "P2PNet/Network Config", fileName = "NetworkConfig", order = 0)]
    public sealed class NetworkConfig : ScriptableObject
    {
        public const string ResourcesPath = "NetworkConfig";

        [Header("Mode")]
        [Tooltip("Server: P2PNet 서버(REST 로비, 홀펀칭/Relay). Steam: Steam 로비와 Steam Datagram Relay(서버 불필요).")]
        public NetworkMode Mode = NetworkMode.Server;

        [Header("Server")]
        [Tooltip("P2PNet 서버 REST 주소 (예: https://p2pnet.example.com). Steam 모드에서는 쓰지 않습니다.")]
        public string ServerUrl = "http://127.0.0.1:8080";

        [Tooltip("Server 모드: 서버 Auth:AppKeys에 등록된 앱 키. Steam 모드: 룸 검색 네임스페이스(같은 값으로 만든 룸만 목록/코드 참가/빠른 참가에 나옴).")]
        public string AppKey = "dev-app-key";

        public HttpBackend HttpBackend = HttpBackend.Auto;

        [Min(1)] public int RequestTimeoutSeconds = 15;

        [Tooltip("룸 참가(UDP 연결, 링크, 핸드셰이크)를 기다리는 최대 시간")]
        [Min(1)] public float ConnectTimeoutSeconds = 20;

        [Header("Player")]
        [Tooltip("비우면 서버가 Guest-xxxx 이름을 붙입니다.")]
        public string DefaultDisplayName = "";

        [Header("Session (host values apply)")]
        [Range(1, 120)] public int TickRate = 30;
        [Range(1, 120)] public int SendRate = 30;
        [Range(0, 30)] public int InputMarginTicks = 2;
        [Range(1, 60)] public int MaxResimulationTicks = 32;
        [Min(1)] public float MigrationTimeoutSeconds = 10;

        [Header("Links")]
        [Tooltip("홀펀칭을 생략하고 항상 서버 Relay를 씁니다.")]
        public bool ForceRelay;

        [Min(100)] public int PunchTimeoutMs = 3000;
        [Min(1000)] public int DisconnectTimeoutMs = 5000;

        [Tooltip("로컬 UDP 포트. 0이면 OS가 고릅니다.")]
        public int LocalPort;

        [Header("Steam (Mode = Steam)")]
        [Tooltip("Steam 앱 ID. 0이면 실행 폴더(에디터는 프로젝트 폴더)의 steam_appid.txt를 씁니다. 게임이 Steam을 먼저 초기화했으면(SteamClient.Init) 쓰지 않습니다.")]
        public uint SteamAppId;

        [Tooltip("룸 목록과 빠른 참가의 검색 거리. 룸 코드 참가는 항상 전 세계에서 찾습니다.")]
        public SteamLobbyDistance SteamLobbyDistance = SteamLobbyDistance.Default;

        [Tooltip("Steam 초대를 수락하거나 친구 목록에서 '게임 참가'를 누르면 자동으로 그 룸에 참가합니다(진행 중인 세션은 떠남). 끄면 NetworkManager.SteamJoinRequested 이벤트만 발생합니다.")]
        public bool SteamAutoJoinInvites = true;

        [Tooltip("게임 데이터를 싣는 Steam 릴레이 소켓의 가상 포트. 게임이 같은 가상 포트로 직접 릴레이 소켓을 열면 겹치지 않게 바꿉니다. 모든 피어가 같은 값이어야 합니다.")]
        [Min(0)] public int SteamChannel = SteamSettings.DefaultChannel;

        [Tooltip("호스트와의 Steam 세션이 실패한 뒤 복구나 호스트 승계를 기다리는 시간(초). 넘기면 세션을 끝냅니다.")]
        [Min(5)] public float SteamHostTimeoutSeconds = 30;

        [Header("Simulation")]
        [Tooltip("세션 동안 Physics.simulationMode를 Script로 바꾸고 Tick마다 Physics.Simulate를 호출합니다.")]
        public bool SimulatePhysics = true;

        [Tooltip("포커스를 잃어도 네트워크 루프가 멈추지 않도록 Application.runInBackground를 켭니다.")]
        public bool RunInBackground = true;

        [Header("Prefabs")]
        public NetworkPrefabTable PrefabTable;

        [Header("Debug")]
        [Tooltip("게임 데이터 수신 지연(ms). 양쪽에 주면 RTT는 약 2배")]
        [Min(0)] public int SimulatedLatencyMs;
        [Min(0)] public int SimulatedJitterMs;
        [Range(0, 50)] public float SimulatedLossPercent;
        public P2PLogLevel LogLevel = P2PLogLevel.Info;

        /// <summary>기본값으로 채운 런타임 설정(에셋 아님).</summary>
        public static NetworkConfig CreateDefault()
        {
            var config = CreateInstance<NetworkConfig>();
            config.name = "NetworkConfig (default)";
            config.hideFlags = HideFlags.DontSave;
            return config;
        }

        public SessionSettings CreateSessionSettings()
        {
            int tickRate = Mathf.Clamp(TickRate, 1, 120);
            var settings = new SessionSettings
            {
                TickRate = tickRate,
                SendRate = Mathf.Clamp(SendRate, 1, tickRate),
                InputMarginTicks = Mathf.Clamp(InputMarginTicks, 0, 30),
                MaxResimulationTicks = Mathf.Clamp(MaxResimulationTicks, 1, 60),
                MigrationTimeoutSeconds = Math.Max(1, MigrationTimeoutSeconds),
            };
            settings.Validate();
            return settings;
        }

        public LinkSettings CreateLinkSettings() => new LinkSettings
        {
            ForceRelay = ForceRelay,
            PunchTimeoutMs = Math.Max(100, PunchTimeoutMs),
            SimulatedLatencyMs = Math.Max(0, SimulatedLatencyMs),
            SimulatedJitterMs = Math.Max(0, SimulatedJitterMs),
            SimulatedLossPercent = Mathf.Clamp(SimulatedLossPercent, 0, 100),
        };

        public TransportSettings CreateTransportSettings() => new TransportSettings
        {
            LocalPort = Mathf.Clamp(LocalPort, 0, 65535),
            DisconnectTimeoutMs = Math.Max(1000, DisconnectTimeoutMs),
        };

        public SteamSettings CreateSteamSettings() => new SteamSettings
        {
            Channel = Math.Max(0, SteamChannel),
            HostTimeoutSeconds = Math.Max(5, SteamHostTimeoutSeconds),
        };

        /// <summary>
        /// 평문 http를 HttpClient로 보내도 되는 빌드인지(에디터 또는 Development Build). 테스트에서 릴리스 빌드를 흉내 낼 때 바꿉니다.
        /// </summary>
        internal static Func<bool> IsDevelopmentBuild = DefaultIsDevelopmentBuild;

        private static bool DefaultIsDevelopmentBuild() => Application.isEditor || Debug.isDebugBuild;

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
        private static void ResetStatics() => IsDevelopmentBuild = DefaultIsDevelopmentBuild;

        /// <summary>
        /// <see cref="HttpBackend"/>에 맞는 HTTP 구현을 만듭니다. HttpClient 구현은 호출자가 Dispose합니다.
        /// 릴리스 빌드에서 loopback이 아닌 http:// 주소는 HttpClient로 보내지 않습니다. 기기 ID와 토큰이 평문으로 나가기 때문입니다.
        /// 이때는 오류를 로그로 남기고 UnityWebRequest를 써서 Player Settings의 HTTP 허용 여부를 따릅니다(기본값은 차단).
        /// </summary>
        public IHttpTransport CreateHttpTransport()
        {
            var backend = HttpBackend;
            bool secure = IsHttpsUrl(ServerUrl);
            if (backend == HttpBackend.Auto)
                backend = secure ? HttpBackend.UnityWebRequest : HttpBackend.HttpClient;
            if (backend == HttpBackend.HttpClient && !secure && !IsLoopbackUrl(ServerUrl) && !IsDevelopmentBuild())
            {
                Debug.LogError($"[P2PNet] ServerUrl '{ServerUrl}' is plain http:// to a non-loopback host. " +
                               "Release builds do not send lobby requests over HttpClient without TLS; use https:// " +
                               "(falling back to UnityWebRequest, which follows Player Settings > Allow downloads over HTTP).");
                backend = HttpBackend.UnityWebRequest;
            }
            return backend == HttpBackend.UnityWebRequest ? (IHttpTransport)new UnityWebRequestHttpTransport() : new HttpClientTransport();
        }

        private static bool IsHttpsUrl(string url) =>
            !string.IsNullOrEmpty(url) && url.StartsWith("https://", StringComparison.OrdinalIgnoreCase);

        private static bool IsLoopbackUrl(string url) =>
            Uri.TryCreate(url, UriKind.Absolute, out var uri) && uri.IsLoopback;
    }
}
