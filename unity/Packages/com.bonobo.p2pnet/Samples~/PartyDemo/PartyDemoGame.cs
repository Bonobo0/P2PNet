using UnityEngine;
#if ENABLE_INPUT_SYSTEM && P2PNET_INPUT_SYSTEM
using UnityEngine.InputSystem;
#endif

namespace P2PNet.Samples.PartyDemo
{
    /// <summary>
    /// 게임 규칙: 호스트가 참가한 플레이어마다 캐릭터를 스폰하고, 로컬 입력(WASD/방향키/게임패드)을 보냅니다.
    /// E 키(게임패드 South)는 자기 캐릭터의 이모트 RPC를 보냅니다.
    /// </summary>
    public sealed class PartyDemoGame : NetworkCallbacks
    {
        public NetworkObject PlayerPrefab;
        public NetworkObject BoxPrefab;
        public int BoxCount = 5;

        /// <summary>호스트: 밀 수 있는 상자를 스폰합니다(호스트 권한이라 마이그레이션 뒤에도 남음).</summary>
        public override void OnSessionStarted(NetworkManager runner)
        {
            if (!runner.IsHost || BoxPrefab == null) return;
            for (int i = 0; i < BoxCount; i++)
            {
                var position = new Vector3((i - (BoxCount - 1) * 0.5f) * 2.5f, 0.5f, 6f);
                runner.Spawn(BoxPrefab, position, Quaternion.Euler(0f, i * 17f, 0f));
            }
        }

        /// <summary>자동화/데모용 입력 덮어쓰기. null이면 키보드와 게임패드를 읽습니다.</summary>
        [System.NonSerialized] public Vector2? OverrideMove;

        public override void OnPlayerJoined(NetworkManager runner, PlayerRef player)
        {
            if (!runner.IsHost || PlayerPrefab == null) return;
            float angle = player.RawValue * 45f * Mathf.Deg2Rad;
            // 스폰 위치는 호스트 인스턴스에 적용되고 NetworkTransform이 클라이언트에 전달합니다.
            var position = new Vector3(Mathf.Cos(angle), 0f, Mathf.Sin(angle)) * 3f + Vector3.up * PartyDemoBootstrap.PlayerScale;
            runner.Spawn(PlayerPrefab, position, Quaternion.identity, player, ObjectFlags.DestroyWhenInputAuthorityLeaves);
        }

        public override void OnHostMigrated(NetworkManager runner, bool becameHost)
        {
            if (!becameHost) return;
            // 새 호스트: 캐릭터가 없는 플레이어가 있으면 다시 만들어 줍니다(이전 호스트 캐릭터는 이미 제거됨).
            foreach (var player in runner.Players)
            {
                bool hasAvatar = false;
                foreach (var obj in runner.SpawnedObjects)
                    if (obj != null && obj.InputAuthority == player) hasAvatar = true;
                if (!hasAvatar) OnPlayerJoined(runner, player);
            }
        }

        public override void OnInput(NetworkManager runner, NetworkInputSink input) =>
            input.Set(PartyInput.FromMove(OverrideMove ?? ReadMove()));

        /// <summary>자기 캐릭터로 이모트 RPC를 보냅니다(E 키 / 게임패드 South).</summary>
        public void Emote()
        {
            var runner = GetComponent<NetworkManager>();
            if (runner == null || !runner.IsRunning) return;
            foreach (var obj in runner.SpawnedObjects)
            {
                if (obj == null || !obj.HasInputAuthority) continue;
                var player = obj.GetComponent<PartyPlayer>();
                if (player != null) player.RpcEmote();
            }
        }

        private void Update()
        {
            if (EmotePressed()) Emote();
        }

        private static bool EmotePressed()
        {
#if ENABLE_INPUT_SYSTEM && P2PNET_INPUT_SYSTEM
            var keyboard = Keyboard.current;
            if (keyboard != null && keyboard.eKey.wasPressedThisFrame) return true;
            var gamepad = Gamepad.current;
            return gamepad != null && gamepad.buttonSouth.wasPressedThisFrame;
#elif ENABLE_LEGACY_INPUT_MANAGER
            return Input.GetKeyDown(KeyCode.E);
#else
            return false;
#endif
        }

        private static Vector2 ReadMove()
        {
            var move = Vector2.zero;
#if ENABLE_INPUT_SYSTEM && P2PNET_INPUT_SYSTEM
            var keyboard = Keyboard.current;
            if (keyboard != null)
            {
                if (keyboard.aKey.isPressed || keyboard.leftArrowKey.isPressed) move.x -= 1f;
                if (keyboard.dKey.isPressed || keyboard.rightArrowKey.isPressed) move.x += 1f;
                if (keyboard.sKey.isPressed || keyboard.downArrowKey.isPressed) move.y -= 1f;
                if (keyboard.wKey.isPressed || keyboard.upArrowKey.isPressed) move.y += 1f;
            }
            var gamepad = Gamepad.current;
            if (gamepad != null) move += gamepad.leftStick.ReadValue();
#elif ENABLE_LEGACY_INPUT_MANAGER
            move = new Vector2(Input.GetAxisRaw("Horizontal"), Input.GetAxisRaw("Vertical"));
#endif
            return Vector2.ClampMagnitude(move, 1f);
        }
    }
}
