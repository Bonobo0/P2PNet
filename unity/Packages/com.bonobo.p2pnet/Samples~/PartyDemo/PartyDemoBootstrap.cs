using UnityEngine;

namespace P2PNet.Samples.PartyDemo
{
    /// <summary>
    /// 파티 데모 진입점. 빈 씬의 GameObject에 이 컴포넌트 하나만 붙이고 Play하면 됩니다.
    /// 카메라/조명/바닥, NetworkManager, 플레이어 템플릿(캡슐 + NetworkObject + PartyPlayer)을 코드로 만듭니다.
    ///
    /// 서버: 저장소 루트에서 `dotnet run --project server/src/P2PNet.Server` (REST :8080, UDP :9050).
    /// 두 번째 플레이어는 빌드한 플레이어나 복제 프로젝트에서 같은 방법으로 실행하고 룸 코드로 참가합니다.
    /// 플레이어 프리팹 ID는 코드로 등록하므로(1) 모든 피어가 같은 빌드를 써야 합니다.
    /// </summary>
    [DefaultExecutionOrder(-2000)]
    public sealed class PartyDemoBootstrap : MonoBehaviour
    {
        public const uint PlayerPrefabId = 1;
        public const uint BoxPrefabId = 2;

        /// <summary>캡슐 크기. 높이는 2 × PlayerScale이므로 바닥에 서려면 중심 y = PlayerScale.</summary>
        public const float PlayerScale = 0.9f;

        [Tooltip("비우면 Resources/NetworkConfig 또는 기본값(http://127.0.0.1:8080)을 씁니다.")]
        [SerializeField] private NetworkConfig _config;

        public NetworkManager Manager { get; private set; }
        public PartyDemoLobbyUI Lobby { get; private set; }
        public PartyDemoGame Game { get; private set; }

        private void Awake()
        {
            SetUpScene();

            Manager = NetworkManager.Instance;
            if (Manager == null) Manager = FindAnyObjectByType<NetworkManager>();
            if (Manager == null) Manager = new GameObject("NetworkManager").AddComponent<NetworkManager>();
            if (_config != null && !Manager.IsRunning) Manager.Config = _config;

            var template = BuildPlayerTemplate(Manager.transform);
            if (!Manager.Prefabs.TryGetPrefab(PlayerPrefabId, out _)) Manager.Prefabs.Register(template, PlayerPrefabId);
            var box = BuildBoxTemplate(Manager.transform);
            if (!Manager.Prefabs.TryGetPrefab(BoxPrefabId, out _)) Manager.Prefabs.Register(box, BoxPrefabId);

            Game = Manager.gameObject.AddComponent<PartyDemoGame>();
            Game.PlayerPrefab = template;
            Game.BoxPrefab = box;
            Manager.AddCallbacks(Game);

            Lobby = Manager.gameObject.AddComponent<PartyDemoLobbyUI>();
            Lobby.Manager = Manager;
            Manager.AddCallbacks(Lobby); // NetworkManager.Awake 뒤에 붙였으므로 직접 등록합니다.
        }

        /// <summary>비활성 템플릿: 스폰할 때마다 복제되고, 복제본은 활성화됩니다.</summary>
        private static NetworkObject BuildPlayerTemplate(Transform parent)
        {
            var template = GameObject.CreatePrimitive(PrimitiveType.Capsule);
            template.SetActive(false);
            template.name = "PartyPlayer";
            template.transform.SetParent(parent, false);
            template.transform.localScale = Vector3.one * PlayerScale;
            var obj = template.AddComponent<NetworkObject>();
            template.AddComponent<NetworkTransform>().Configure(position: true, rotation: false);
            var body = template.AddComponent<Rigidbody>();
            body.isKinematic = true; // 입력으로 MovePosition. 부딪힌 상자를 밉니다.
            body.useGravity = false;
            template.AddComponent<PartyPlayer>();
            return obj;
        }

        /// <summary>밀 수 있는 상자: 호스트가 물리로 시뮬레이션하고, 클라이언트는 보간해서 봅니다.</summary>
        private static NetworkObject BuildBoxTemplate(Transform parent)
        {
            var template = GameObject.CreatePrimitive(PrimitiveType.Cube);
            template.SetActive(false);
            template.name = "PartyBox";
            template.transform.SetParent(parent, false);
            template.GetComponent<Renderer>().material.color = new Color(0.85f, 0.72f, 0.52f);
            var obj = template.AddComponent<NetworkObject>();
            template.AddComponent<NetworkTransform>();
            var body = template.AddComponent<Rigidbody>();
            body.mass = 0.5f;
            body.linearDamping = 1.5f;
            body.angularDamping = 1.5f;
            template.AddComponent<NetworkRigidbody>();
            return obj;
        }

        private static void SetUpScene()
        {
            var camera = Camera.main;
            if (camera == null)
            {
                camera = new GameObject("Main Camera").AddComponent<Camera>();
                camera.tag = "MainCamera";
            }
            camera.transform.SetPositionAndRotation(new Vector3(0f, 12f, -12f), Quaternion.Euler(45f, 0f, 0f));

            if (FindAnyObjectByType<Light>() == null)
            {
                var light = new GameObject("Directional Light").AddComponent<Light>();
                light.type = LightType.Directional;
                light.transform.rotation = Quaternion.Euler(50f, -30f, 0f);
            }

            if (GameObject.Find("PartyGround") == null)
            {
                var ground = GameObject.CreatePrimitive(PrimitiveType.Plane);
                ground.name = "PartyGround";
                ground.transform.localScale = new Vector3(PartyPlayer.ArenaHalfSize / 5f + 0.2f, 1f, PartyPlayer.ArenaHalfSize / 5f + 0.2f);
                ground.GetComponent<Renderer>().material.color = new Color(0.32f, 0.38f, 0.44f);
            }
        }
    }
}
