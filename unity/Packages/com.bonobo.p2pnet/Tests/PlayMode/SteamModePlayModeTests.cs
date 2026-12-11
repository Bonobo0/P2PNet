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
    /// Steam 운영 모드: Unity NetworkManager 여러 개를 한 프로세스에서 가짜 Steam(<see cref="FakeSteamNetwork"/>)으로 연결합니다.
    /// P2PNet 서버도 실제 Steam도 필요 없습니다. 실제 Steam(Facepunch.Steamworks)과의 연결은 SteamworksLiveTests가 확인합니다.
    /// </summary>
    public class SteamModePlayModeTests
    {
        private const float Timeout = 15f;
        private const uint MoverPrefabId = 100;

        private sealed class Peer
        {
            public NetworkManager Manager;
            public TestGameCallbacks Game;
            public FakeSteamPlatform Platform;
        }

        private readonly List<UnityEngine.Object> _created = new List<UnityEngine.Object>();
        private readonly List<Peer> _peers = new List<Peer>();
        private FakeSteamNetwork _network;
        private NetworkObject _moverTemplate;

        [SetUp]
        public void SetUp()
        {
            _network = new FakeSteamNetwork();
            var template = new GameObject("TestMover");
            template.SetActive(false);
            UnityEngine.Object.DontDestroyOnLoad(template); // 활성 씬 밖에 둬야 씬 오브젝트로 잡히지 않습니다.
            _moverTemplate = template.AddComponent<NetworkObject>();
            template.AddComponent<TestMoverBehaviour>();
            _created.Add(template);
        }

        [TearDown]
        public void TearDown()
        {
            // 나중에 만든 피어(클라이언트)부터 내려서 정리 중에 마이그레이션이 일어나지 않게 합니다.
            for (int i = _peers.Count - 1; i >= 0; i--)
                if (_peers[i].Manager != null) _peers[i].Manager.Shutdown();
            _peers.Clear();
            foreach (var obj in _created)
                if (obj != null) UnityEngine.Object.Destroy(obj);
            _created.Clear();
        }

        private Peer CreatePeer(string name)
        {
            var config = NetworkConfig.CreateDefault();
            config.Mode = NetworkMode.Steam;
            config.AppKey = "steam-playmode-test";
            config.ConnectTimeoutSeconds = 10;
            config.LogLevel = P2PLogLevel.Warning;
            config.SimulatePhysics = false; // Physics.Simulate는 전역이라 여러 피어가 같이 돌리면 안 됩니다.
            _created.Add(config);

            var go = new GameObject(name);
            _created.Add(go);
            var peer = new Peer { Game = go.AddComponent<TestGameCallbacks>(), Manager = go.AddComponent<NetworkManager>(), Platform = _network.CreateUser(name) };
            peer.Manager.Config = config;
            peer.Manager.SteamPlatform = peer.Platform;
            peer.Manager.Prefabs.Register(_moverTemplate, MoverPrefabId);
            peer.Game.AvatarPrefab = _moverTemplate;
            _peers.Add(peer);
            return peer;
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

        private static TestMoverBehaviour AvatarOf(Peer on, PlayerRef player)
        {
            foreach (var obj in on.Manager.SpawnedObjects)
                if (obj != null && obj.InputAuthority == player) return obj.GetComponent<TestMoverBehaviour>();
            return null;
        }

        [UnityTest]
        public IEnumerator CreateAndJoinByCode_RunsTheSessionOverSteam_WithoutAServer()
        {
            var host = CreatePeer("SteamHost");
            var client = CreatePeer("SteamClient");
            host.Game.InputDx = 1;
            client.Game.InputDx = -1;

            yield return WaitTask(host.Manager.CreateRoomAsync(new CreateRoomOptions { Name = "steam room", MaxPlayers = 4 }), "CreateRoomAsync");
            Assert.IsTrue(host.Manager.IsHost);
            Assert.AreEqual(1, host.Game.SessionStartedCalls);
            Assert.AreNotEqual(0UL, host.Manager.SteamLobbyId);
            Assert.IsNotNull(host.Manager.SteamConnection);
            Assert.IsNull(host.Manager.ServerConnection);
            Assert.AreSame(host.Manager.SteamConnection, host.Manager.Connection);
            Assert.AreEqual("steam room", host.Manager.Room.Name);
            Assert.AreEqual("SteamHost", host.Manager.GetPlayerName(host.Manager.LocalPlayer));

            yield return WaitTask(client.Manager.JoinRoomAsync(host.Manager.Room.Code), "JoinRoomAsync");
            Assert.IsTrue(client.Manager.IsClient);
            Assert.AreEqual(host.Manager.SteamLobbyId, client.Manager.SteamLobbyId);
            var link = client.Manager.Connection.Links.HostLink;
            Assert.IsNotNull(link);
            Assert.AreEqual(LinkType.Steam, link.Type);
            var hostPlayer = host.Manager.LocalPlayer;
            var clientPlayer = client.Manager.LocalPlayer;
            CollectionAssert.AreEquivalent(new[] { hostPlayer, clientPlayer }, client.Game.Joined);
            Assert.IsTrue(host.Manager.TryGetSteamId(clientPlayer, out ulong clientSteamId));
            Assert.AreEqual(client.Platform.LocalId, clientSteamId);
            Assert.AreEqual("SteamClient", host.Manager.GetPlayerName(clientPlayer));

            // 호스트가 참가자마다 아바타를 스폰하고, 클라이언트 입력(-1)이 호스트에 적용되고, 호스트 아바타(+1)는 클라이언트에 복제됩니다.
            yield return WaitFor(() => AvatarOf(host, clientPlayer) != null && AvatarOf(host, clientPlayer).X <= -10, "client input applied on the host");
            yield return WaitFor(() => AvatarOf(client, hostPlayer) != null && AvatarOf(client, hostPlayer).X >= 10, "host avatar replicated to the client");
            Assert.IsTrue(AvatarOf(client, clientPlayer).Object.IsPredicted);
            Assert.IsTrue(AvatarOf(client, hostPlayer).Object.IsProxy);

            // 초대는 Steam으로 나갑니다.
            var friend = _network.CreateUser("Friend");
            Assert.IsTrue(host.Manager.InviteSteamFriend(friend.LocalId));
            Assert.AreEqual(1, _network.Invites.Count);
            Assert.IsTrue(client.Manager.OpenSteamInviteDialog());

            client.Manager.Shutdown();
            Assert.AreEqual(ShutdownReason.Requested, client.Game.ShutdownReason);
            Assert.AreEqual(0UL, client.Manager.SteamLobbyId);
            yield return WaitFor(() => host.Game.Left.Contains(clientPlayer), "OnPlayerLeft on the host");
            yield return WaitFor(() => host.Manager.SpawnedObjects.Count == 1, "client avatar despawned");

            host.Manager.Shutdown();
            Assert.AreEqual(0, _network.LobbyCount);
        }

        [UnityTest]
        public IEnumerator HostLeaves_ClientBecomesHost_AndTheOtherClientFollows()
        {
            var host = CreatePeer("SteamHost");
            var a = CreatePeer("SteamA");
            var b = CreatePeer("SteamB");
            yield return WaitTask(host.Manager.CreateRoomAsync(), "CreateRoomAsync");
            yield return WaitTask(a.Manager.JoinSteamLobbyAsync(host.Manager.SteamLobbyId), "A JoinSteamLobbyAsync");
            yield return WaitTask(b.Manager.JoinSteamLobbyAsync(host.Manager.SteamLobbyId), "B JoinSteamLobbyAsync");
            var hostPlayer = host.Manager.LocalPlayer;
            yield return WaitFor(() => a.Manager.SpawnedObjects.Count == 3 && b.Manager.SpawnedObjects.Count == 3, "avatars replicated");

            host.Manager.Shutdown();
            yield return WaitFor(() => a.Game.HostMigrations.Count == 1 && b.Game.HostMigrations.Count == 1, "OnHostMigrated on both");

            Assert.IsTrue(a.Manager.IsHost, "the first client takes over");
            CollectionAssert.AreEqual(new[] { true }, a.Game.HostMigrations);
            CollectionAssert.AreEqual(new[] { false }, b.Game.HostMigrations);
            Assert.AreEqual(2u, b.Manager.Room.Epoch);
            Assert.AreEqual(a.Manager.LocalPlayer, b.Manager.Room.Host);
            Assert.Contains(hostPlayer, a.Game.Left);
            Assert.Contains(hostPlayer, b.Game.Left);

            // 이전 호스트의 아바타는 사라지고, B의 입력은 새 호스트에 적용됩니다.
            yield return WaitFor(() => a.Manager.SpawnedObjects.Count == 2 && b.Manager.SpawnedObjects.Count == 2, "old host avatar despawned");
            var bOnA = AvatarOf(a, b.Manager.LocalPlayer);
            int before = bOnA.X;
            yield return WaitFor(() => bOnA.X >= before + 10, "B's input applied by the new host");
            Assert.IsNull(a.Game.ShutdownReason);
            Assert.IsNull(b.Game.ShutdownReason);
        }

        [UnityTest]
        public IEnumerator AcceptedInvite_JoinsTheLobby_LeavingTheCurrentRoom()
        {
            var host = CreatePeer("SteamHost");
            var friend = CreatePeer("SteamFriend");
            var requests = new List<ulong>();
            friend.Manager.SteamJoinRequested += requests.Add;
            yield return WaitTask(host.Manager.CreateRoomAsync(new CreateRoomOptions { SteamLobbyType = SteamLobbyType.FriendsOnly }), "CreateRoomAsync");
            // 친구는 자기 룸에 있다가 초대를 수락합니다.
            yield return WaitTask(friend.Manager.CreateRoomAsync(), "friend CreateRoomAsync");
            ulong own = friend.Manager.SteamLobbyId;

            _network.RequestJoin(friend.Platform, host.Manager.SteamLobbyId);
            yield return WaitFor(() => friend.Manager.IsClient && friend.Manager.SteamLobbyId == host.Manager.SteamLobbyId, "friend joined the invited lobby");

            CollectionAssert.AreEqual(new[] { host.Manager.SteamLobbyId }, requests);
            Assert.AreEqual(ShutdownReason.Requested, friend.Game.ShutdownReason); // 있던 룸은 떠났습니다.
            Assert.IsFalse(_network.LobbyExists(own));
            Assert.AreEqual(2, host.Manager.Room.PlayerCount);

            // 자동 참가를 끄면 이벤트만 옵니다.
            friend.Manager.Shutdown();
            friend.Manager.Config.SteamAutoJoinInvites = false;
            _network.RequestJoin(friend.Platform, host.Manager.SteamLobbyId);
            yield return WaitFor(() => requests.Count == 2, "second join request");
            yield return null;
            yield return null;
            Assert.IsFalse(friend.Manager.IsStarting || friend.Manager.IsRunning);
        }

        [UnityTest]
        public IEnumerator ListRooms_JoinFromList_AndUnsupportedOptions()
        {
            var host = CreatePeer("SteamHost");
            var client = CreatePeer("SteamClient");
            yield return WaitTask(host.Manager.CreateRoomAsync(new CreateRoomOptions { Name = "listed", Metadata = new Dictionary<string, string> { ["mode"] = "race" } }), "CreateRoomAsync");

            var login = client.Manager.LoginAsync();
            yield return WaitTask(login, "LoginAsync");
            Assert.AreEqual(client.Platform.LocalId.ToString(), login.Result.AccountId);
            Assert.AreEqual("SteamClient", login.Result.DisplayName);

            var list = client.Manager.ListRoomsAsync(new RoomListQuery { Filter = new Dictionary<string, string> { ["mode"] = "race" } });
            yield return WaitTask(list, "ListRoomsAsync");
            Assert.AreEqual(1, list.Result.Rooms.Count);
            Assert.AreEqual("listed", list.Result.Rooms[0].Name);

            // Steam 모드는 룸 비밀번호를 지원하지 않습니다.
            var withPassword = client.Manager.JoinRoomAsync(host.Manager.Room.Code, "secret");
            yield return WaitFor(() => withPassword.IsCompleted, "password join");
            Assert.IsInstanceOf<LobbyException>(withPassword.Exception?.GetBaseException());
            Assert.AreEqual("invalid_request", ((LobbyException)withPassword.Exception.GetBaseException()).ErrorCode);
            Assert.IsInstanceOf<LobbyException>(client.Game.ConnectError);
            Assert.IsFalse(client.Manager.IsStarting);

            yield return WaitTask(client.Manager.JoinRoomAsync(list.Result.Rooms[0]), "JoinRoomAsync(RoomSummary)");
            Assert.IsTrue(client.Manager.IsClient);

            // 호스트가 룸을 닫으면 클라이언트의 룸 정보에도 반영됩니다.
            host.Manager.SetRoomProperties(isOpen: false);
            yield return WaitFor(() => !client.Manager.Room.IsOpen, "client sees the closed room");
        }

        [UnityTest]
        public IEnumerator Kick_ShutsTheKickedPeerDown_WithKickedReason()
        {
            var host = CreatePeer("SteamHost");
            var client = CreatePeer("SteamClient");
            yield return WaitTask(host.Manager.CreateRoomAsync(), "CreateRoomAsync");
            yield return WaitTask(client.Manager.JoinRoomAsync(host.Manager.Room.Code), "JoinRoomAsync");
            var kicked = client.Manager.LocalPlayer;

            host.Manager.Kick(kicked);
            yield return WaitFor(() => client.Game.ShutdownReason.HasValue, "OnShutdown on the kicked peer");
            Assert.AreEqual(ShutdownReason.Kicked, client.Game.ShutdownReason);
            Assert.IsFalse(client.Manager.IsRunning);
            Assert.Contains(kicked, host.Game.Left);

            var rejoin = client.Manager.JoinRoomAsync(host.Manager.Room.Code);
            yield return WaitFor(() => rejoin.IsCompleted, "rejoin attempt");
            Assert.AreEqual("banned", (rejoin.Exception?.GetBaseException() as LobbyException)?.ErrorCode);
        }

        [UnityTest]
        public IEnumerator SteamNotRunning_FailsWithSteamUnavailable_AndCancelLeavesNoLobbyBehind()
        {
            var peer = CreatePeer("SteamOffline");
            peer.Platform.Available = false;
            var create = peer.Manager.CreateRoomAsync();
            yield return WaitFor(() => create.IsCompleted, "create without Steam");
            Assert.AreEqual("steam_unavailable", (create.Exception?.GetBaseException() as LobbyException)?.ErrorCode);
            Assert.IsInstanceOf<LobbyException>(peer.Game.ConnectError);

            // Steam 응답을 기다리는 동안 Shutdown하면 참가가 취소되고, 뒤늦게 만들어진 로비는 떠납니다.
            peer.Platform.Available = true;
            peer.Platform.HoldCallbacks = true;
            var canceled = peer.Manager.CreateRoomAsync();
            yield return null;
            Assert.IsTrue(peer.Manager.IsStarting);
            peer.Manager.Shutdown();
            yield return WaitFor(() => canceled.IsCompleted, "canceled create");
            Assert.IsTrue(canceled.IsCanceled);
            peer.Platform.HoldCallbacks = false;
            yield return WaitFor(() => _network.LobbyCount == 0, "late lobby left");
            Assert.IsFalse(peer.Manager.IsStarting);
        }
    }
}
