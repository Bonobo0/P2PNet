using System;
using System.Collections;
using System.Collections.Generic;
using System.Threading.Tasks;
using NUnit.Framework;
using UnityEngine;
using UnityEngine.TestTools;

namespace P2PNet.Tests
{
    /// <summary>
    /// Unity NetworkManager와 Core 봇을 실제 서버(loopback)로 연결하는 통합 테스트.
    /// 서버가 필요합니다: scripts/unity-test.sh PlayMode --with-server
    /// </summary>
    public partial class NetworkManagerPlayModeTests
    {
        private const float Timeout = 20f;

        private readonly List<UnityEngine.Object> _created = new List<UnityEngine.Object>();
        private readonly List<CoreBot> _bots = new List<CoreBot>();
        private NetworkManager _manager;
        private TestGameCallbacks _game;
        private NetworkObject _moverTemplate;
        private NetworkObject _generatedTemplate;
        private NetworkObject _bodyTemplate;
        private NetworkConfig _config;
        private SimulationMode _physicsModeBefore;

        [SetUp]
        public void SetUp()
        {
            _physicsModeBefore = Physics.simulationMode;
        }

        [TearDown]
        public void TearDown()
        {
            ShutdownPeers(); // 추가 Unity 피어(클라이언트)를 호스트보다 먼저 내려서 마이그레이션이 일어나지 않게 합니다.
            if (_manager != null) _manager.Shutdown();
            foreach (var bot in _bots) bot.Dispose();
            _bots.Clear();
            foreach (var obj in _created)
                if (obj != null) UnityEngine.Object.Destroy(obj);
            _created.Clear();
            if (_config != null) UnityEngine.Object.Destroy(_config);
            _scenes?.Cleanup();
            _scenes = null;
        }

        private void CreateManager()
        {
            // 네트워크 템플릿: 비활성 GameObject로 만들어 등록합니다(스폰된 인스턴스는 활성화됨).
            var template = new GameObject("TestMover");
            template.SetActive(false);
            UnityEngine.Object.DontDestroyOnLoad(template); // 활성 씬 밖에 둬야 씬 오브젝트로 잡히지 않습니다.
            _moverTemplate = template.AddComponent<NetworkObject>();
            template.AddComponent<TestMoverBehaviour>();
            _created.Add(template);

            // Source Generator가 만든 직렬화/RPC 코드를 쓰는 템플릿
            var generated = new GameObject("TestGenerated");
            generated.SetActive(false);
            UnityEngine.Object.DontDestroyOnLoad(generated); // 활성 씬 밖에 둬야 씬 오브젝트로 잡히지 않습니다.
            _generatedTemplate = generated.AddComponent<NetworkObject>();
            generated.AddComponent<TestGeneratedBehaviour>();
            _created.Add(generated);

            _config = NetworkConfig.CreateDefault();
            _config.ServerUrl = TestServer.Url;
            _config.AppKey = TestServer.AppKey;
            _config.ConnectTimeoutSeconds = 15;
            _config.LogLevel = P2PLogLevel.Warning;

            var go = new GameObject("NetworkManager (test)");
            _created.Add(go);
            _game = go.AddComponent<TestGameCallbacks>();
            _manager = go.AddComponent<NetworkManager>();
            _manager.Config = _config;
            _manager.DeviceId = DeviceIdentity.NewDeviceId();
            _manager.DisplayName = "UnityPeer";
            _manager.Prefabs.Register(_moverTemplate, CoreBot.MoverPrefabId);
            _manager.Prefabs.Register(_generatedTemplate, CoreBot.GeneratedPrefabId);

            // 물리 오브젝트: NetworkTransform + Rigidbody(중력) + NetworkRigidbody. 컴포넌트 순서가 상태 레이아웃입니다.
            var body = new GameObject("TestBody");
            body.SetActive(false);
            UnityEngine.Object.DontDestroyOnLoad(body); // 활성 씬 밖에 둬야 씬 오브젝트로 잡히지 않습니다.
            _bodyTemplate = body.AddComponent<NetworkObject>();
            body.AddComponent<NetworkTransform>();
            body.AddComponent<BoxCollider>();
            body.AddComponent<Rigidbody>().useGravity = true;
            body.AddComponent<NetworkRigidbody>();
            _created.Add(body);
            _manager.Prefabs.Register(_bodyTemplate, CoreBot.BodyPrefabId);
        }

        private NetworkObject FindByPrefab(uint prefabId)
        {
            foreach (var obj in _manager.SpawnedObjects)
                if (obj != null && obj.PrefabId == prefabId) return obj;
            return null;
        }

        private TestGeneratedBehaviour FindGenerated()
        {
            foreach (var obj in _manager.SpawnedObjects)
                if (obj != null && obj.PrefabId == CoreBot.GeneratedPrefabId) return obj.GetComponent<TestGeneratedBehaviour>();
            return null;
        }

        private CoreBot CreateBot(string name, LinkSettings links = null)
        {
            var bot = new CoreBot(name, links);
            _bots.Add(bot);
            return bot;
        }

        /// <summary>조건이 참이 될 때까지 봇을 돌리며 프레임을 넘깁니다.</summary>
        private IEnumerator WaitFor(Func<bool> condition, string what)
        {
            float deadline = Time.realtimeSinceStartup + Timeout;
            while (!condition())
            {
                if (Time.realtimeSinceStartup > deadline) Assert.Fail($"timed out waiting for {what}");
                foreach (var bot in _bots) bot.Update();
                yield return null;
            }
        }

        private IEnumerator WaitTask(Task task, string what)
        {
            yield return WaitFor(() => task.IsCompleted, what);
            if (task.IsFaulted) Assert.Fail($"{what} failed: {task.Exception?.GetBaseException()}");
            Assert.IsFalse(task.IsCanceled, $"{what} was canceled");
        }

        private TestMoverBehaviour AvatarOf(PlayerRef player)
        {
            foreach (var obj in _manager.SpawnedObjects)
                if (obj != null && obj.InputAuthority == player) return obj.GetComponent<TestMoverBehaviour>();
            return null;
        }

        [UnityTest]
        public IEnumerator UnityHost_CoreClient_SpawnsAvatars_AppliesRemoteInput_AndCleansUp()
        {
            TestServer.Require();
            CreateManager();
            _game.AvatarPrefab = _moverTemplate;
            _game.InputDx = 1;

            yield return WaitTask(_manager.CreateRoomAsync(new CreateRoomOptions { Name = "unity-host-test", IsVisible = false }), "CreateRoomAsync");
            Assert.IsTrue(_manager.IsHost);
            Assert.AreEqual(1, _game.SessionStartedCalls);
            Assert.AreEqual(Physics.simulationMode, SimulationMode.Script);
            CollectionAssert.AreEqual(new[] { _manager.LocalPlayer }, _game.Joined);
            Assert.AreEqual(1, _manager.SpawnedObjects.Count);

            var bot = CreateBot("CoreClient");
            bot.InputDx = -1;
            var login = bot.LoginAsync();
            yield return WaitTask(login, "bot login");
            var join = bot.Lobby.JoinByCodeAsync(_manager.Room.Code);
            yield return WaitTask(join, "bot join");
            bot.Start(join.Result);
            yield return WaitFor(() => bot.Session.IsRunning && bot.Session.Objects.Count == 2, "bot session with 2 avatars");

            var botPlayer = bot.Session.LocalPlayer;
            Assert.Contains(botPlayer, _game.Joined);

            // 호스트는 봇 입력(-1)으로 봇 아바타를, 자기 입력(+1)으로 자기 아바타를 움직입니다.
            yield return WaitFor(() => AvatarOf(botPlayer) != null && AvatarOf(botPlayer).X <= -10, "bot avatar moved by remote input on the host");
            var hostAvatar = AvatarOf(_manager.LocalPlayer);
            Assert.Greater(hostAvatar.X, 10);
            Assert.Less(AvatarOf(botPlayer).transform.position.x, -0.9f);
            Assert.IsTrue(hostAvatar.Object.HasStateAuthority);
            Assert.IsFalse(AvatarOf(botPlayer).Object.HasInputAuthority);
            Assert.AreEqual(1, hostAvatar.SpawnedCalls);

            // 봇은 호스트 아바타를 스냅샷으로 받고, 자기 아바타는 예측합니다.
            yield return WaitFor(() => CoreBot.XOf(bot.FindAvatarOf(_manager.LocalPlayer)) > 10, "host avatar replicated to the bot");
            Assert.IsTrue(bot.FindAvatarOf(botPlayer).Predicted);
            Assert.Less(CoreBot.XOf(bot.FindAvatarOf(botPlayer)), -10);

            // 봇이 떠나면 아바타가 제거되고 OnPlayerLeft가 옵니다.
            var botAvatar = AvatarOf(botPlayer);
            bot.Connection.Leave();
            yield return WaitFor(() => _game.Left.Contains(botPlayer), "OnPlayerLeft for the bot");
            yield return WaitFor(() => _manager.SpawnedObjects.Count == 1, "bot avatar despawned");
            yield return null; // Destroy는 프레임 끝에 적용됩니다.
            Assert.IsTrue(botAvatar == null); // GameObject가 파괴됨(Unity null)
            Assert.AreEqual(1, botAvatar.DespawnedCalls);

            _manager.Shutdown();
            Assert.AreEqual(ShutdownReason.Requested, _game.ShutdownReason);
            Assert.AreEqual(0, _manager.SpawnedObjects.Count);
            Assert.IsFalse(_manager.IsRunning);
            Assert.AreEqual(_physicsModeBefore, Physics.simulationMode);
            yield return null;
            Assert.IsTrue(hostAvatar == null);
        }

        [UnityTest]
        public IEnumerator CoreHost_UnityClient_PredictsOwnAvatar_InterpolatesProxy()
        {
            TestServer.Require();
            CreateManager();
            _game.InputDx = 1;

            var bot = CreateBot("CoreHost");
            bot.InputDx = -1;
            bot.SpawnAvatarsForClients = true;
            yield return WaitTask(bot.LoginAsync(), "bot login");
            var create = bot.Lobby.CreateRoomAsync(new CreateRoomOptions { Name = "core-host-test", IsVisible = false });
            yield return WaitTask(create, "bot create room");
            bot.Start(create.Result);
            yield return WaitFor(() => bot.Session.IsRunning, "bot host session");
            bot.SpawnOwnAvatar();
            var hostPlayer = bot.Session.LocalPlayer;

            yield return WaitTask(_manager.JoinRoomAsync(create.Result.Room.Code), "JoinRoomAsync");
            Assert.IsTrue(_manager.IsClient);
            // loopback에서는 홀펀칭된 직접 연결이 되어야 합니다(Relay 폴백이면 Unity 쪽 펀칭 경로에 문제가 있음).
            var link = _manager.Connection.Links.HostLink;
            Assert.IsNotNull(link);
            Assert.That(link.Type, Is.EqualTo(LinkType.DirectInternal).Or.EqualTo(LinkType.DirectExternal), $"host link is {link}");
            var local = _manager.LocalPlayer;
            CollectionAssert.AreEquivalent(new[] { hostPlayer, local }, _game.Joined);

            yield return WaitFor(() => AvatarOf(local) != null && AvatarOf(hostPlayer) != null, "both avatars instantiated on the Unity client");
            var mine = AvatarOf(local);
            var theirs = AvatarOf(hostPlayer);
            Assert.IsTrue(mine.Object.IsPredicted);
            Assert.IsTrue(mine.Object.HasInputAuthority);
            Assert.IsFalse(theirs.Object.IsPredicted);
            Assert.IsTrue(theirs.Object.IsProxy);
            Assert.AreEqual(CoreBot.MoverPrefabId, mine.Object.PrefabId);

            // 내 아바타: 로컬 예측으로 앞서 움직이고, 호스트도 같은 입력으로 움직입니다.
            yield return WaitFor(() => mine.X >= 20 && CoreBot.XOf(bot.FindAvatarOf(local)) >= 10, "own avatar predicted and applied on the host");
            Assert.Greater(mine.SimulatedTicks, 0);
            Assert.Greater(mine.transform.position.x, 1.9f);

            // 상대 아바타: 스냅샷으로 받은 값(-1씩)을 보간해서 보여줍니다.
            yield return WaitFor(() => theirs.X <= -10 && theirs.transform.position.x < -0.5f, "host avatar replicated and interpolated");
            Assert.AreEqual(0, theirs.SimulatedTicks);
            Assert.Less(_manager.Session.Prediction.Snaps, 3);

            // 클라이언트는 스폰할 수 없습니다.
            Assert.Throws<InvalidOperationException>(() => _manager.Spawn(_moverTemplate));

            _manager.Shutdown();
            Assert.AreEqual(ShutdownReason.Requested, _game.ShutdownReason);
            Assert.AreEqual(1, mine.DespawnedCalls);
            yield return WaitFor(() => bot.FindAvatarOf(local) == null, "client avatar removed on the host after leaving");
            yield return null;
            Assert.IsTrue(mine == null && theirs == null);
        }

        [UnityTest]
        public IEnumerator UnityHost_CoreClient_GeneratedStateAndRpcs_RouteThroughTheHost()
        {
            TestServer.Require();
            CreateManager();
            yield return WaitTask(_manager.CreateRoomAsync(new CreateRoomOptions { Name = "rpc-unity-host", IsVisible = false }), "CreateRoomAsync");
            var hostPlayer = _manager.LocalPlayer;

            var bot = CreateBot("RpcClient");
            yield return WaitTask(bot.LoginAsync(), "bot login");
            var join = bot.Lobby.JoinByCodeAsync(_manager.Room.Code);
            yield return WaitTask(join, "bot join");
            bot.Start(join.Result);
            yield return WaitFor(() => bot.Session.IsRunning, "bot session");
            var botPlayer = bot.Session.LocalPlayer;

            // [Networked] 상태: onBeforeSpawned에서 채운 값이 첫 스냅샷으로 봇에게 갑니다.
            var spawned = _manager.Spawn(_generatedTemplate, botPlayer, ObjectFlags.None, (runner, o) =>
            {
                var g = o.GetComponent<TestGeneratedBehaviour>();
                g.Score = 5;
                g.Title = "hello";
                g.Team = TestTeam.Blue;
                g.Position = new Vector3(1f, 2f, 3f);
                g.Tint = new Color32(1, 2, 3, 4);
                g.Owner = botPlayer;
            });
            var host = spawned.GetComponent<TestGeneratedBehaviour>();
            yield return WaitFor(() => bot.FindByPrefab(CoreBot.GeneratedPrefabId)?.Handler is CoreBot.BotGenerated g && g.Title == "hello", "generated state replicated to the bot");
            var entry = bot.FindByPrefab(CoreBot.GeneratedPrefabId);
            var remote = (CoreBot.BotGenerated)entry.Handler;
            Assert.AreEqual(5, remote.Score);
            Assert.AreEqual((byte)TestTeam.Blue, remote.Team);
            Assert.AreEqual(botPlayer, remote.Owner);
            Assert.Less(NetVector3.Distance(new NetVector3(1f, 2f, 3f), remote.Position), 0.02f);
            CollectionAssert.AreEqual(new byte[] { 1, 2, 3, 4 }, remote.Tint);

            // 클라이언트 → 호스트: 호스트가 실제 발신자를 채워서 실행합니다.
            bot.SendRpc(entry, "Shout", CoreBot.ShoutArgs("from-bot", 7));
            yield return WaitFor(() => host.Shouts.Count == 1, "bot shout runs on the Unity host");
            Assert.AreEqual($"from-bot:7:{botPlayer.RawValue}", host.Shouts[0]);
            Assert.IsFalse(host.LastInfo.IsInvokeLocal);

            // 호스트 → 모두: 호스트는 바로 실행하고 봇에게 전달합니다.
            host.RpcShout("from-host", 9);
            Assert.AreEqual($"from-host:9:{hostPlayer.RawValue}", host.Shouts[1]);
            Assert.IsTrue(host.LastInfo.IsInvokeLocal);
            yield return WaitFor(() => bot.RpcCalls.Exists(c => c.RpcId == CoreBot.RpcId("Shout")), "host shout reaches the bot");
            var shout = bot.RpcCalls.Find(c => c.RpcId == CoreBot.RpcId("Shout"));
            Assert.AreEqual("from-host:9", CoreBot.DecodeShout(shout.Args));
            Assert.AreEqual(hostPlayer, shout.Info.Source);

            // Input Authority(봇) → State Authority(호스트): 호스트에서만 실행되고 결과는 상태로 돌아옵니다.
            Assert.IsFalse(bot.SendRpc(entry, "RequestScore", CoreBot.IntArg(10)));
            yield return WaitFor(() => host.Score == 15 && remote.Score == 15, "score request applied on the host and replicated");
            Assert.AreEqual(1, host.ScoreRequests);

            // 호스트는 Input Authority가 아니므로 RequestScore를 호출할 수 없습니다.
            host.RpcRequestScore(100);
            Assert.AreEqual(1, host.ScoreRequests);
            Assert.AreEqual(15, host.Score);
            Assert.GreaterOrEqual(_manager.Session.Rpcs.Denied, 1);
        }

        [UnityTest]
        public IEnumerator CoreHost_UnityClient_GeneratedRpcs_BothDirections()
        {
            TestServer.Require();
            CreateManager();

            var bot = CreateBot("RpcHost");
            yield return WaitTask(bot.LoginAsync(), "bot login");
            var create = bot.Lobby.CreateRoomAsync(new CreateRoomOptions { Name = "rpc-core-host", IsVisible = false });
            yield return WaitTask(create, "bot create room");
            bot.Start(create.Result);
            yield return WaitFor(() => bot.Session.IsRunning, "bot host session");
            var hostPlayer = bot.Session.LocalPlayer;

            yield return WaitTask(_manager.JoinRoomAsync(create.Result.Room.Code), "JoinRoomAsync");
            var local = _manager.LocalPlayer;
            yield return WaitFor(() => bot.Session.JoinedClients.GetEnumerator().MoveNext(), "unity client joined the bot session");

            var entry = bot.Session.Spawn(CoreBot.GeneratedPrefabId, new CoreBot.BotGenerated { Score = 1, Title = "bot-made", Owner = local }, local);
            yield return WaitFor(() => FindGenerated() != null, "generated object instantiated on the Unity client");
            var mine = FindGenerated();
            Assert.AreEqual("bot-made", mine.Title);
            Assert.AreEqual(local, mine.Owner);
            Assert.IsTrue(mine.HasInputAuthority);
            Assert.IsFalse(mine.HasStateAuthority);

            // Unity 클라이언트(Input Authority) → Core 호스트(State Authority)
            mine.RpcRequestScore(4);
            Assert.AreEqual(0, mine.ScoreRequests); // 클라이언트는 대상이 아님
            yield return WaitFor(() => bot.RpcCalls.Exists(c => c.RpcId == CoreBot.RpcId("RequestScore")), "score request reaches the core host");
            Assert.AreEqual(local, bot.RpcCalls.Find(c => c.RpcId == CoreBot.RpcId("RequestScore")).Info.Source);
            yield return WaitFor(() => mine.Score == 5, "new score replicated back to the Unity client");

            // Core 호스트 → Unity 클라이언트
            bot.SendRpc(entry, "Shout", CoreBot.ShoutArgs("from-core-host", 2));
            yield return WaitFor(() => mine.Shouts.Contains($"from-core-host:2:{hostPlayer.RawValue}"), "core host shout on the Unity client");

            // Unity 클라이언트 → 모두: 로컬에서 바로 실행되고, 호스트에도 도착합니다.
            mine.RpcShout("from-unity", 3);
            Assert.Contains($"from-unity:3:{local.RawValue}", mine.Shouts);
            yield return WaitFor(() => bot.RpcCalls.Exists(c => c.RpcId == CoreBot.RpcId("Shout") && c.Info.Source == local), "unity shout reaches the core host");
            Assert.AreEqual("from-unity:3", CoreBot.DecodeShout(bot.RpcCalls.Find(c => c.RpcId == CoreBot.RpcId("Shout")).Args));
            // 호스트는 발신자에게 되돌려 보내지 않습니다.
            yield return null;
            yield return null;
            Assert.AreEqual(1, mine.Shouts.FindAll(s => s.StartsWith("from-unity")).Count);
        }

        [UnityTest]
        public IEnumerator UnityHost_RigidbodyFallsWithTickDrivenPhysics_AndReplicatesToCoreClient()
        {
            TestServer.Require();
            CreateManager();
            yield return WaitTask(_manager.CreateRoomAsync(new CreateRoomOptions { Name = "physics-host", IsVisible = false }), "CreateRoomAsync");
            Assert.AreEqual(SimulationMode.Script, Physics.simulationMode);

            var bot = CreateBot("PhysicsClient");
            yield return WaitTask(bot.LoginAsync(), "bot login");
            var join = bot.Lobby.JoinByCodeAsync(_manager.Room.Code);
            yield return WaitTask(join, "bot join");
            bot.Start(join.Result);
            yield return WaitFor(() => bot.Session.IsRunning, "bot session");

            var box = _manager.Spawn(_bodyTemplate, new Vector3(0f, 10f, 0f), Quaternion.identity);
            var rigidbody = box.GetComponent<Rigidbody>();
            Assert.IsFalse(rigidbody.isKinematic); // 호스트가 시뮬레이션합니다.

            yield return WaitFor(() => bot.FindByPrefab(CoreBot.BodyPrefabId)?.Handler is CoreBot.BotBody b && b.Position.Y < 9f && b.Velocity.Y < -1f,
                "falling body replicated to the bot");
            var remote = (CoreBot.BotBody)bot.FindByPrefab(CoreBot.BodyPrefabId).Handler;
            Assert.Less(box.GetComponent<NetworkTransform>().SimulatedPosition.y, 9.5f);
            Assert.Less(rigidbody.linearVelocity.y, -1f);
            Assert.AreEqual(0f, remote.Position.X, 0.01f);
            // 자유 낙하: v ≈ g·t, y ≈ 10 − v²/(2g). 스냅샷 하나 차이 안에서 맞아야 합니다.
            float expectedY = 10f - remote.Velocity.Y * remote.Velocity.Y / (2f * 9.81f);
            Assert.AreEqual(expectedY, remote.Position.Y, 0.3f);
        }

        /// <summary>
        /// 회귀: kinematic Rigidbody를 MovePosition으로 옮기면 Tick마다 움직여야 합니다. 예전에는 BeforeTick/스냅이 바꾼 Transform이
        /// Physics.Simulate 시작 때 동기화되면서 MovePosition 목표를 취소해서, 정밀도에 맞지 않는 이동(대각선 등)이 한 Tick 걸러 멈췄습니다.
        /// </summary>
        [UnityTest]
        public IEnumerator UnityHost_KinematicMovePosition_AdvancesEveryTick()
        {
            TestServer.Require();
            CreateManager();
            var template = new GameObject("TestKinematic");
            template.SetActive(false);
            UnityEngine.Object.DontDestroyOnLoad(template); // 활성 씬 밖에 둬야 씬 오브젝트로 잡히지 않습니다.
            _created.Add(template);
            var prefab = template.AddComponent<NetworkObject>();
            template.AddComponent<NetworkTransform>().Configure(position: true, rotation: false);
            var body = template.AddComponent<Rigidbody>();
            body.isKinematic = true;
            body.useGravity = false;
            template.AddComponent<BoxCollider>();
            template.AddComponent<TestKinematicMover>();
            _manager.Prefabs.Register(prefab, 105);

            yield return WaitTask(_manager.CreateRoomAsync(new CreateRoomOptions { Name = "kinematic-host", IsVisible = false }), "CreateRoomAsync");
            var mover = _manager.Spawn(prefab, Vector3.zero, Quaternion.identity).GetComponent<TestKinematicMover>();
            var transformSync = mover.GetComponent<NetworkTransform>();
            yield return WaitFor(() => mover.SimulatedTicks >= 30, "30 simulated ticks");

            // 스냅 뒤 Tick당 0.14씩(0.1417 → 0.01 격자) 움직여야 합니다. 멈추는 Tick이 있으면 평균이 절반 가까이로 떨어집니다.
            int ticks = mover.SimulatedTicks;
            float x = transformSync.SimulatedPosition.x;
            Assert.AreEqual(0.14f * ticks, x, 0.14f * 1.5f, $"moved {x} in {ticks} ticks");
        }

        [UnityTest]
        public IEnumerator CoreHost_UnityClient_ProxyRigidbodyIsKinematic_AndFollowsHostState()
        {
            TestServer.Require();
            CreateManager();

            var bot = CreateBot("PhysicsHost");
            bot.AnimateBodies = true;
            yield return WaitTask(bot.LoginAsync(), "bot login");
            var create = bot.Lobby.CreateRoomAsync(new CreateRoomOptions { Name = "physics-proxy", IsVisible = false });
            yield return WaitTask(create, "bot create room");
            bot.Start(create.Result);
            yield return WaitFor(() => bot.Session.IsRunning, "bot host session");
            bot.Session.Spawn(CoreBot.BodyPrefabId, new CoreBot.BotBody { Position = new NetVector3(0f, 5f, 0f) });

            yield return WaitTask(_manager.JoinRoomAsync(create.Result.Room.Code), "JoinRoomAsync");
            yield return WaitFor(() => FindByPrefab(CoreBot.BodyPrefabId) != null, "body instantiated on the Unity client");
            var body = FindByPrefab(CoreBot.BodyPrefabId);
            var rigidbody = body.GetComponent<Rigidbody>();

            float min = float.MaxValue, max = float.MinValue;
            float until = Time.realtimeSinceStartup + 1.5f;
            while (Time.realtimeSinceStartup < until)
            {
                bot.Update();
                yield return null;
                float y = body.transform.position.y;
                min = Mathf.Min(min, y);
                max = Mathf.Max(max, y);
            }
            Assert.IsTrue(rigidbody.isKinematic, "proxy bodies must not be moved by local physics");
            Assert.IsTrue(body.IsProxy);
            Assert.GreaterOrEqual(min, 3.9f, "the proxy fell under local gravity");
            Assert.LessOrEqual(max, 6.1f);
            Assert.Greater(max - min, 0.5f, "the proxy should follow the host's sine motion");
        }

        [UnityTest]
        public IEnumerator JoinWithUnknownCode_FailsWithLobbyException_AndCallback()
        {
            TestServer.Require();
            CreateManager();
            var join = _manager.JoinRoomAsync("ZZZZZZ");
            yield return WaitFor(() => join.IsCompleted, "join failure");
            Assert.IsTrue(join.IsFaulted);
            var error = join.Exception.GetBaseException() as LobbyException;
            Assert.IsNotNull(error, join.Exception.ToString());
            Assert.AreEqual("room_not_found", error.ErrorCode);
            Assert.AreSame(error, _game.ConnectError);
            Assert.IsFalse(_manager.IsStarting);
            Assert.IsNull(_manager.Session);
        }
    }
}
