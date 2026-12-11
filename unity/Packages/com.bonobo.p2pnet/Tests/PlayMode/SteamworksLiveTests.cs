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
    /// 실제 Steam(Facepunch.Steamworks 어댑터)으로 하는 확인. Facepunch.Steamworks DLL이 없거나 Steam 클라이언트가 꺼져 있으면 Ignore로 끝납니다.
    /// Steam 계정 하나로 할 수 있는 것만 봅니다: 초기화, 로비 생성과 룸 정보 게시, 호스트 세션, 룸 속성 변경, 검색, 정리.
    /// 두 계정이 필요한 것(참가, SDR 메시지, 호스트 승계)은 가짜 Steam 테스트(SteamModePlayModeTests, dotnet Steam 테스트)와 수동 확인으로 봅니다.
    /// </summary>
    public class SteamworksLiveTests
    {
        private const float Timeout = 30f;

        private readonly List<UnityEngine.Object> _created = new List<UnityEngine.Object>();
        private NetworkManager _manager;

        [TearDown]
        public void TearDown()
        {
            if (_manager != null) _manager.Shutdown();
            foreach (var obj in _created)
                if (obj != null) UnityEngine.Object.Destroy(obj);
            _created.Clear();
        }

        private IEnumerator WaitFor(Func<bool> condition, string what)
        {
            float deadline = Time.realtimeSinceStartup + Timeout;
            while (!condition())
            {
                if (Time.realtimeSinceStartup > deadline) Assert.Fail($"timed out waiting for {what}");
                yield return null;
            }
        }

        private IEnumerator WaitTask(Task task, string what)
        {
            yield return WaitFor(() => task.IsCompleted, what);
            if (task.IsFaulted) Assert.Fail($"{what} failed: {task.Exception?.GetBaseException()}");
            Assert.IsFalse(task.IsCanceled, $"{what} was canceled");
        }

        [UnityTest]
        public IEnumerator RealSteam_CreateRoom_PublishesRoomInfo_HostsASession_AndCleansUp()
        {
            if (NetworkManager.SteamPlatformFactory == null)
                Assert.Ignore("the Facepunch.Steamworks adapter (P2PNet.Steam) is not compiled: add the Facepunch.Steamworks DLLs to Assets/Plugins (P2PNET_FACEPUNCH)");

            var config = NetworkConfig.CreateDefault();
            config.Mode = NetworkMode.Steam;
            // 공용 App ID(480)를 같이 쓰는 다른 게임이나 다른 테스트 실행과 섞이지 않게 실행마다 다른 네임스페이스를 씁니다.
            config.AppKey = "p2pnet-live-test-" + Guid.NewGuid().ToString("N");
            config.SteamLobbyDistance = SteamLobbyDistance.Worldwide;
            config.SimulatePhysics = false;
            config.LogLevel = P2PLogLevel.Warning;
            _created.Add(config);
            var go = new GameObject("NetworkManager (live steam)");
            _created.Add(go);
            var game = go.AddComponent<TestGameCallbacks>();
            _manager = go.AddComponent<NetworkManager>();
            _manager.Config = config;

            var platform = _manager.SteamPlatform;
            Assert.IsNotNull(platform);
            if (!platform.IsAvailable)
                Assert.Ignore("Steam is not available: start the Steam client, log in, and put steam_appid.txt in the project root");
            Assert.AreNotEqual(0UL, platform.LocalId);
            Assert.IsNotEmpty(platform.LocalName);
            Debug.Log($"[P2PNet live] Steam user {platform.LocalName} ({platform.LocalId})");

            yield return WaitTask(_manager.CreateRoomAsync(new CreateRoomOptions
            {
                Name = "p2pnet live test",
                MaxPlayers = 4,
                Metadata = new Dictionary<string, string> { ["mode"] = "live", ["Map Name"] = "canyon" },
            }), "CreateRoomAsync");

            Assert.IsTrue(_manager.IsHost);
            Assert.AreEqual(1, game.SessionStartedCalls);
            ulong lobby = _manager.SteamLobbyId;
            Assert.AreNotEqual(0UL, lobby);
            var room = _manager.Room;
            Assert.AreEqual(new PlayerRef(1), _manager.LocalPlayer);
            Assert.AreEqual(1u, room.Epoch);
            Assert.AreEqual(SteamLobbyData.CodeLength, room.Code.Length);
            Assert.AreEqual(4, room.MaxPlayers);
            Assert.AreEqual(platform.LocalName, _manager.GetPlayerName(_manager.LocalPlayer));
            Assert.IsTrue(_manager.TryGetSteamId(_manager.LocalPlayer, out ulong steamId));
            Assert.AreEqual(platform.LocalId, steamId);

            // 로비 데이터가 실제 Steam 로비에 그대로 적혔는지(키 대소문자 처리 포함).
            Assert.AreEqual(platform.LocalId, platform.GetLobbyOwner(lobby));
            Assert.AreEqual(config.AppKey, platform.GetLobbyData(lobby, SteamLobbyData.KeyApp));
            Assert.AreEqual(room.Code, platform.GetLobbyData(lobby, SteamLobbyData.KeyCode));
            Assert.IsTrue(SteamRoomState.TryParse(platform.GetLobbyData(lobby, SteamLobbyData.KeyState), out var state));
            Assert.AreEqual(platform.LocalId, state.Host);
            var summary = SteamLobbyData.ReadSummary(platform, lobby);
            Assert.AreEqual("p2pnet live test", summary.Name);
            Assert.AreEqual(1, summary.PlayerCount);
            Assert.AreEqual(4, summary.MaxPlayers);
            Assert.AreEqual("live", summary.Metadata["mode"]);
            Assert.AreEqual("canyon", summary.Metadata["Map Name"]);
            Assert.AreEqual(2, summary.Metadata.Count);

            // 세션 Tick이 Steam 콜백 처리와 함께 돕니다.
            var startTick = _manager.Tick;
            yield return WaitFor(() => _manager.Tick - startTick > 10, "host ticks");

            // 룸 속성 변경: 메타데이터는 통째로 바뀝니다.
            _manager.SetRoomProperties(metadata: new Dictionary<string, string> { ["mode"] = "changed" });
            var updated = SteamLobbyData.ReadMetadata(platform, lobby);
            Assert.AreEqual(1, updated.Count);
            Assert.AreEqual("changed", updated["mode"]);

            // 검색: Steam 백엔드에 로비 데이터가 반영될 때까지 조금 걸릴 수 있어 몇 번 다시 봅니다.
            RoomListPage page = null;
            for (int attempt = 0; attempt < 5 && (page == null || page.Rooms.Count == 0); attempt++)
            {
                var list = _manager.ListRoomsAsync(new RoomListQuery { Filter = new Dictionary<string, string> { ["mode"] = "changed" } });
                yield return WaitTask(list, "ListRoomsAsync");
                page = list.Result;
                if (page.Rooms.Count == 0) yield return new WaitForSecondsRealtime(1f);
            }
            Debug.Log($"[P2PNet live] lobby search returned {page.Rooms.Count} room(s) for this run's app key");
            // Steam이 자기가 들어가 있는 로비를 검색 결과에 넣는지는 보장되지 않아서, 나온 경우에만 내용을 확인합니다.
            if (page.Rooms.Count > 0)
            {
                Assert.AreEqual(1, page.Rooms.Count);
                Assert.AreEqual(lobby.ToString(), page.Rooms[0].RoomId);
                Assert.AreEqual(room.Code, page.Rooms[0].Code);
            }

            _manager.Shutdown();
            Assert.AreEqual(ShutdownReason.Requested, game.ShutdownReason);
            Assert.AreEqual(0UL, _manager.SteamLobbyId);
            // 떠난 뒤의 로비 정보는 Steam 클라이언트가 한동안 캐시합니다(소유자가 그대로 보일 수 있음). 그래서 값은 기록만 하고,
            // 실제로 떠났는지는 같은 로비에 다시 들어갈 수 있는지로 확인합니다(이미 멤버면 Steam이 바로 성공을 돌려주므로 구분되지 않아 기록용).
            yield return new WaitForSecondsRealtime(0.5f);
            var members = new List<ulong>();
            platform.GetLobbyMembers(lobby, members);
            Debug.Log($"[P2PNet live] after leaving: cached owner {platform.GetLobbyOwner(lobby)}, members {members.Count}");
            Assert.IsFalse(members.Contains(platform.LocalId), "the local user must not be a lobby member after Shutdown");
        }
    }
}
