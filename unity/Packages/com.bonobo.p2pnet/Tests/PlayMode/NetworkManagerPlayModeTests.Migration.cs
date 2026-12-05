using System.Collections;
using NUnit.Framework;
using UnityEngine;
using UnityEngine.TestTools;

namespace P2PNet.Tests
{
    public partial class NetworkManagerPlayModeTests
    {
        /// <summary>
        /// Core 호스트가 떠나면 Unity 클라이언트가 새 호스트가 됩니다(다른 봇은 Relay라 Direct인 Unity가 우선).
        /// 새 호스트는 오브젝트를 이어받아 시뮬레이션하고(프록시였던 Rigidbody가 물리로 움직이기 시작), 남은 클라이언트가 다시 붙습니다.
        /// </summary>
        [UnityTest]
        public IEnumerator CoreHostLeaves_UnityClientBecomesHost_AndKeepsSimulatingInheritedObjects()
        {
            TestServer.Require();
            CreateManager();
            _game.InputDx = 1;

            var hostBot = CreateBot("OldHost");
            hostBot.SpawnAvatarsForClients = true;
            yield return WaitTask(hostBot.LoginAsync(), "host bot login");
            var create = hostBot.Lobby.CreateRoomAsync(new CreateRoomOptions { Name = "migration", IsVisible = false });
            yield return WaitTask(create, "create room");
            hostBot.Start(create.Result);
            yield return WaitFor(() => hostBot.Session.IsRunning, "host bot session");
            var oldHost = hostBot.Session.LocalPlayer;
            hostBot.SpawnOwnAvatar();
            hostBot.Session.Spawn(CoreBot.BodyPrefabId, new CoreBot.BotBody { Position = new NetVector3(0f, 5f, 0f) });

            yield return WaitTask(_manager.JoinRoomAsync(create.Result.Room.Code), "Unity joins");
            var local = _manager.LocalPlayer;

            var other = CreateBot("RelayClient", new LinkSettings { ForceRelay = true });
            other.InputDx = 1;
            yield return WaitTask(other.LoginAsync(), "relay bot login");
            var join = other.Lobby.JoinByCodeAsync(create.Result.Room.Code);
            yield return WaitTask(join, "relay bot join");
            other.Start(join.Result);
            yield return WaitFor(() => other.Session.IsRunning, "relay bot session");
            var otherPlayer = other.Session.LocalPlayer;

            yield return WaitFor(() => _manager.SpawnedObjects.Count == 4 && FindByPrefab(CoreBot.BodyPrefabId) != null, "4 objects on the Unity client");
            var body = FindByPrefab(CoreBot.BodyPrefabId);
            var rigidbody = body.GetComponent<Rigidbody>();
            Assert.IsTrue(rigidbody.isKinematic, "body is a proxy before migration");
            Assert.AreEqual(5f, body.transform.position.y, 0.05f);

            // 호스트가 떠남 → 서버가 Direct 링크를 가진 Unity를 새 호스트로 고릅니다.
            hostBot.Connection.Leave();
            yield return WaitFor(() => _game.HostMigrations.Count == 1, "host migration completed");
            Assert.IsTrue(_game.HostMigrations[0], "the Unity peer should become the host");
            Assert.IsTrue(_manager.IsHost);
            yield return WaitFor(() => AvatarOf(oldHost) == null, "old host avatar removed");
            Assert.IsNotNull(AvatarOf(local), "own avatar survives the migration");
            yield return WaitFor(() => _game.Left.Contains(oldHost), "OnPlayerLeft for the old host");

            // 이어받은 물체: 이제 이 피어가 시뮬레이션하므로 중력으로 떨어집니다.
            yield return WaitFor(() => !rigidbody.isKinematic && body.transform.position.y < 4f, "inherited body simulated by the new host");

            // 남은 클라이언트는 새 호스트에 다시 붙어서 스냅샷과 입력을 주고받습니다.
            yield return WaitFor(() => other.Session.IsRunning && !other.Session.IsMigrating, "relay bot rejoined the new host");
            yield return WaitFor(() => other.FindByPrefab(CoreBot.BodyPrefabId)?.Handler is CoreBot.BotBody b && b.Position.Y < 4f,
                "new host snapshots reach the remaining client");
            yield return WaitFor(() => AvatarOf(otherPlayer) != null, "remaining client's avatar exists on the new host");
            int before = AvatarOf(otherPlayer).X;
            yield return WaitFor(() => AvatarOf(otherPlayer).X >= before + 10, "new host applies the remaining client's input");
            Assert.AreEqual(3, _manager.SpawnedObjects.Count);
        }
    }
}
