using System;
using System.Collections;
using System.Collections.Generic;
using NUnit.Framework;
using UnityEngine;
using UnityEngine.SceneManagement;
using UnityEngine.TestTools;

namespace P2PNet.Tests
{
    /// <summary>
    /// 테스트용 씬 로더: Build Settings 없이 런타임 씬을 만들고, 씬마다 정해진 수의 씬 NetworkObject(TestMover, X = 1000 + i)를 배치합니다.
    /// 이전에 만든 씬은 내린 뒤 완료를 알립니다(실제 Single 로드처럼).
    /// </summary>
    internal sealed class TestSceneManager : INetworkSceneManager
    {
        private readonly Dictionary<string, int> _objectCounts;
        private readonly Scene _original = SceneManager.GetActiveScene();
        private Scene _current;
        private string _currentName;

        public readonly List<string> Loads = new List<string>();

        public TestSceneManager(Dictionary<string, int> objectCounts) => _objectCounts = objectCounts;

        public bool IsActive(string sceneName) => _currentName == sceneName;

        public void Load(string sceneName, Action<Scene> onLoaded)
        {
            Loads.Add(sceneName);
            var previous = _current;
            var scene = SceneManager.CreateScene($"{sceneName}-{Loads.Count}-{Guid.NewGuid():N}");
            SceneManager.SetActiveScene(scene);
            int count = _objectCounts.TryGetValue(sceneName, out int n) ? n : 0;
            for (int i = 0; i < count; i++)
            {
                var go = new GameObject($"{sceneName} mover {i}");
                go.AddComponent<NetworkObject>();
                go.AddComponent<TestMoverBehaviour>().X = 1000 + i;
            }
            _current = scene;
            _currentName = sceneName;
            if (previous.IsValid() && previous.isLoaded) SceneManager.UnloadSceneAsync(previous).completed += _ => onLoaded(scene);
            else onLoaded(scene);
        }

        public void Cleanup()
        {
            if (_original.IsValid()) SceneManager.SetActiveScene(_original);
            if (_current.IsValid() && _current.isLoaded) SceneManager.UnloadSceneAsync(_current);
        }
    }

    public partial class NetworkManagerPlayModeTests
    {
        private TestSceneManager _scenes;

        private List<NetworkObject> SceneObjects()
        {
            var list = new List<NetworkObject>();
            foreach (var obj in _manager.SpawnedObjects)
                if (obj != null && obj.IsSceneObject) list.Add(obj);
            return list;
        }

        private static List<NetworkObjectEntry> BotSceneObjects(CoreBot bot, uint loadId)
        {
            var list = new List<NetworkObjectEntry>();
            foreach (var entry in bot.Session.Objects.All)
            {
                if (!NetworkPrefabId.IsSceneObject(entry.Meta.PrefabId)) continue;
                NetworkPrefabId.DecodeSceneObject(entry.Meta.PrefabId, out uint id, out _);
                if (id == loadId) list.Add(entry);
            }
            return list;
        }

        [UnityTest]
        public IEnumerator UnityHost_LoadScene_SpawnsSceneObjects_DespawnsOldOnes_AndKeepsPersistentObjects()
        {
            TestServer.Require();
            CreateManager();
            _scenes = new TestSceneManager(new Dictionary<string, int> { ["Arena"] = 2, ["Arena2"] = 1 });
            _manager.SceneManager = _scenes;

            var persistentGo = new GameObject("PersistentMover");
            persistentGo.SetActive(false);
            UnityEngine.Object.DontDestroyOnLoad(persistentGo);
            var persistentTemplate = persistentGo.AddComponent<NetworkObject>();
            persistentTemplate.PersistAcrossScenes = true;
            persistentGo.AddComponent<TestMoverBehaviour>();
            _created.Add(persistentGo);
            _manager.Prefabs.Register(persistentTemplate, 103);

            yield return WaitTask(_manager.CreateRoomAsync(new CreateRoomOptions { Name = "scene-host", IsVisible = false }), "CreateRoomAsync");
            var bot = CreateBot("SceneClient");
            yield return WaitTask(bot.LoginAsync(), "bot login");
            var join = bot.Lobby.JoinByCodeAsync(_manager.Room.Code);
            yield return WaitTask(join, "bot join");
            bot.Start(join.Result);
            yield return WaitFor(() => bot.Session.IsRunning, "bot session");
            Assert.AreEqual(1u, bot.SceneRequests[0].LoadId); // 참가할 때 호스트의 현재 씬(loadId 1)을 받음

            var persistent = _manager.Spawn(persistentTemplate);

            _manager.LoadScene("Arena");
            yield return WaitFor(() => _game.ScenesReady.Contains("Arena"), "Arena ready on the host (bot reported)");
            CollectionAssert.AreEqual(new[] { "Arena" }, _game.ScenesLoaded);
            Assert.AreEqual(2, SceneObjects().Count);
            yield return WaitFor(() => BotSceneObjects(bot, 2).Count == 2, "Arena scene objects replicated");
            var xs = new List<int>();
            foreach (var entry in BotSceneObjects(bot, 2)) xs.Add(CoreBot.XOf(entry));
            xs.Sort();
            CollectionAssert.AreEqual(new[] { 1000, 1001 }, xs);

            // Arena 안에서 스폰한(보존 안 함) 오브젝트는 다음 씬 전환 때 씬과 함께 사라집니다.
            var local = _manager.Spawn(_moverTemplate);
            Assert.AreEqual(_scenes.Loads.Count, 1);
            _manager.LoadScene("Arena2");
            yield return WaitFor(() => _game.ScenesReady.Contains("Arena2"), "Arena2 ready");
            yield return WaitFor(() => BotSceneObjects(bot, 2).Count == 0 && BotSceneObjects(bot, 3).Count == 1, "old scene objects despawned, new ones spawned");
            yield return null;
            Assert.IsTrue(local == null, "runtime object in the unloaded scene is destroyed");
            Assert.IsTrue(persistent != null && persistent.IsSpawned, "persistent object survives the scene change");
            Assert.AreEqual(1000, CoreBot.XOf(BotSceneObjects(bot, 3)[0]));
            Assert.AreEqual("Arena2", _manager.CurrentScene);
            Assert.AreEqual(3u, _manager.Session.SceneLoadId);
        }

        [UnityTest]
        public IEnumerator CoreHost_UnityClient_LateJoin_BindsSceneObjects_AndFollowsSceneChanges()
        {
            TestServer.Require();
            CreateManager();
            _scenes = new TestSceneManager(new Dictionary<string, int> { ["Arena"] = 3, ["Arena2"] = 1 });
            _manager.SceneManager = _scenes;

            var bot = CreateBot("SceneHost");
            yield return WaitTask(bot.LoginAsync(), "bot login");
            var create = bot.Lobby.CreateRoomAsync(new CreateRoomOptions { Name = "scene-core-host", IsVisible = false });
            yield return WaitTask(create, "bot create room");
            bot.Start(create.Result);
            yield return WaitFor(() => bot.Session.IsRunning, "bot host session");
            bot.Session.SetInitialScene("BotLobby");
            Assert.AreEqual(2u, bot.Session.LoadScene("Arena"));
            // 호스트가 씬 오브젝트 0, 1을 등록합니다(2번은 호스트에 없음 → 늦게 참가한 쪽에서 지워져야 함).
            var hostSceneObjects = new List<NetworkObjectEntry>();
            for (int i = 0; i < 2; i++)
                hostSceneObjects.Add(bot.Session.Spawn(NetworkPrefabId.SceneObject(2, i), new CoreBot.BotMover { X = 10 * (i + 1) }));

            yield return WaitTask(_manager.JoinRoomAsync(create.Result.Room.Code), "JoinRoomAsync");
            yield return WaitFor(() => SceneObjects().Count == 2, "scene objects bound on the Unity client");
            CollectionAssert.AreEqual(new[] { "Arena" }, _scenes.Loads);
            var bound = SceneObjects();
            bound.Sort((a, b) => a.GetComponent<TestMoverBehaviour>().X.CompareTo(b.GetComponent<TestMoverBehaviour>().X));
            Assert.AreEqual(10, bound[0].GetComponent<TestMoverBehaviour>().X);
            Assert.AreEqual(20, bound[1].GetComponent<TestMoverBehaviour>().X);
            StringAssert.StartsWith("Arena mover 0", bound[0].name); // 새로 만든 게 아니라 씬의 오브젝트
            yield return WaitFor(() => GameObject.Find("Arena mover 2") == null, "unclaimed scene object removed");
            CollectionAssert.AreEqual(new[] { "Arena" }, _game.ScenesLoaded);

            // 호스트가 씬을 바꿉니다: 이전 씬 오브젝트를 제거하고 새 씬 오브젝트를 등록합니다.
            Assert.AreEqual(3u, bot.Session.LoadScene("Arena2"));
            foreach (var entry in hostSceneObjects) bot.Session.Despawn(entry.Id);
            bot.Session.Spawn(NetworkPrefabId.SceneObject(3, 0), new CoreBot.BotMover { X = 77 });
            yield return WaitFor(() => _game.ScenesLoaded.Contains("Arena2") && SceneObjects().Count == 1 &&
                                       SceneObjects()[0].GetComponent<TestMoverBehaviour>().X == 77, "Arena2 scene object bound");
            Assert.AreEqual("Arena2", _manager.CurrentScene);
            yield return WaitFor(() => bot.Session.IsSceneTransitioning == false, "core host sees the client ready");
        }
    }
}
