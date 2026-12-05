using System;
using System.Collections.Generic;

namespace P2PNet.Tests
{
    /// <summary>PlayMode 테스트용 게임 콜백: 호스트가 참가자마다 TestMover를 스폰하고, 로컬 입력은 InputDx 방향입니다.</summary>
    public sealed class TestGameCallbacks : NetworkCallbacks
    {
        public NetworkObject AvatarPrefab;
        public sbyte InputDx = 1;

        public readonly List<PlayerRef> Joined = new List<PlayerRef>();
        public readonly List<PlayerRef> Left = new List<PlayerRef>();
        public int SessionStartedCalls;
        public int InputCalls;
        [NonSerialized] public ShutdownReason? ShutdownReason;
        [NonSerialized] public Exception ConnectError;

        public override void OnSessionStarted(NetworkManager runner) => SessionStartedCalls++;

        public override void OnPlayerJoined(NetworkManager runner, PlayerRef player)
        {
            Joined.Add(player);
            if (runner.IsHost && AvatarPrefab != null)
                runner.Spawn(AvatarPrefab, player, ObjectFlags.DestroyWhenInputAuthorityLeaves);
        }

        public override void OnPlayerLeft(NetworkManager runner, PlayerRef player) => Left.Add(player);

        public override void OnInput(NetworkManager runner, NetworkInputSink input)
        {
            InputCalls++;
            input.Set(new TestMoveInput { Dx = InputDx });
        }

        public override void OnShutdown(NetworkManager runner, ShutdownReason reason) => ShutdownReason = reason;

        public override void OnConnectFailed(NetworkManager runner, Exception error) => ConnectError = error;

        public readonly List<bool> HostMigrations = new List<bool>();

        public override void OnHostMigrated(NetworkManager runner, bool becameHost) => HostMigrations.Add(becameHost);

        public readonly List<string> ScenesLoaded = new List<string>();
        public readonly List<string> ScenesReady = new List<string>();

        public override void OnSceneLoaded(NetworkManager runner, string scene) => ScenesLoaded.Add(scene);

        public override void OnSceneReady(NetworkManager runner, string scene) => ScenesReady.Add(scene);
    }
}
