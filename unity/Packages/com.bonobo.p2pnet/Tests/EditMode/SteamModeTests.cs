using System;
using System.Collections.Generic;
using NUnit.Framework;
using UnityEngine;

namespace P2PNet.Tests
{
    /// <summary>Steam 운영 모드의 설정과 NetworkManager 진입점(세션 없이 확인할 수 있는 부분).</summary>
    public class SteamModeTests
    {
        private readonly List<UnityEngine.Object> _created = new List<UnityEngine.Object>();

        [TearDown]
        public void TearDown()
        {
            foreach (var obj in _created)
                if (obj != null) UnityEngine.Object.DestroyImmediate(obj);
            _created.Clear();
        }

        private NetworkManager CreateManager(NetworkMode mode)
        {
            var config = NetworkConfig.CreateDefault();
            config.Mode = mode;
            _created.Add(config);
            var go = new GameObject("NetworkManager (steam mode test)");
            _created.Add(go);
            var manager = go.AddComponent<NetworkManager>();
            manager.Config = config;
            return manager;
        }

        [Test]
        public void Config_DefaultsToServerMode_AndMapsSteamSettings()
        {
            var config = NetworkConfig.CreateDefault();
            _created.Add(config);
            Assert.AreEqual(NetworkMode.Server, config.Mode);
            Assert.IsTrue(config.SteamAutoJoinInvites);

            config.SteamChannel = 5;
            config.SteamHostTimeoutSeconds = 1; // 너무 짧은 값은 올립니다(Steam이 소유권을 넘기는 데 걸리는 시간보다 짧으면 안 됨).
            var settings = config.CreateSteamSettings();
            Assert.AreEqual(5, settings.Channel);
            Assert.AreEqual(5, settings.HostTimeoutSeconds);
            Assert.AreEqual(SteamSettings.DefaultChannel, new SteamSettings().Channel);
        }

        [Test]
        public void LaunchArguments_ConnectLobby_IsParsed()
        {
            Assert.IsTrue(NetworkManager.TryParseLaunchLobby(new[] { "game.exe", "-windowed", "+connect_lobby", "109775240000000001" }, out ulong lobby));
            Assert.AreEqual(109775240000000001UL, lobby);
            Assert.IsTrue(NetworkManager.TryParseLaunchLobby(new[] { "+CONNECT_LOBBY", "42" }, out lobby));
            Assert.AreEqual(42UL, lobby);

            Assert.IsFalse(NetworkManager.TryParseLaunchLobby(null, out _));
            Assert.IsFalse(NetworkManager.TryParseLaunchLobby(new[] { "game.exe" }, out _));
            Assert.IsFalse(NetworkManager.TryParseLaunchLobby(new[] { "+connect_lobby" }, out _));          // 값 없음
            Assert.IsFalse(NetworkManager.TryParseLaunchLobby(new[] { "+connect_lobby", "abc" }, out _));
            Assert.IsFalse(NetworkManager.TryParseLaunchLobby(new[] { "+connect_lobby", "0" }, out _));
            Assert.IsFalse(NetworkManager.TryParseLaunchLobby(new[] { "+connect_lobby", "-5" }, out _));
        }

        [Test]
        public void SteamApis_RequireSteamMode_AndServerTicketsAreRejectedInSteamMode()
        {
            var server = CreateManager(NetworkMode.Server);
            Assert.IsFalse(server.IsSteamMode);
            Assert.Throws<InvalidOperationException>(() => server.JoinSteamLobbyAsync(1));
            Assert.Throws<InvalidOperationException>(() => server.StartAsync(new SteamRoomTicket()));
            Assert.AreEqual(0UL, server.SteamLobbyId);
            Assert.IsFalse(server.InviteSteamFriend(1));
            Assert.IsFalse(server.OpenSteamInviteDialog());
            Assert.IsFalse(server.TryGetSteamId(new PlayerRef(1), out _));
            Assert.IsNull(server.SteamConnection);
            Assert.IsNull(server.ServerConnection);

            var steam = CreateManager(NetworkMode.Steam);
            Assert.IsTrue(steam.IsSteamMode);
            Assert.Throws<InvalidOperationException>(() => steam.StartAsync(new JoinTicketInfo()));
        }

        [Test]
        public void SteamLobby_UsesTheConfiguredAppKeyAndPlatform()
        {
            var manager = CreateManager(NetworkMode.Steam);
            var network = new FakeSteamNetwork();
            var platform = network.CreateUser("Alice");
            manager.SteamPlatform = platform;
            manager.Config.AppKey = "my-game";
            manager.Config.SteamLobbyDistance = SteamLobbyDistance.Worldwide;
            manager.Config.RequestTimeoutSeconds = 7;

            var lobby = manager.SteamLobby;
            Assert.AreSame(platform, lobby.Platform);
            Assert.AreEqual("my-game", lobby.AppKey);
            Assert.AreEqual(SteamLobbyDistance.Worldwide, lobby.Distance);
            Assert.AreEqual(7, lobby.RequestTimeout.TotalSeconds);
            Assert.AreSame(lobby, manager.SteamLobby);

            manager.Config.AppKey = "other";
            Assert.AreNotSame(lobby, manager.SteamLobby);
            Assert.AreEqual("other", manager.SteamLobby.AppKey);
        }

        [Test]
        public void SteamLobby_WithoutAPlatform_FailsWithSteamUnavailable()
        {
            var manager = CreateManager(NetworkMode.Steam);
            manager.SteamPlatform = null; // Steamworks.NET 어댑터도, 직접 넣은 구현도 없는 프로젝트
            var error = Assert.Throws<LobbyException>(() => _ = manager.SteamLobby);
            Assert.AreEqual("steam_unavailable", error.ErrorCode);
            StringAssert.Contains("com.rlabrecque.steamworks.net", error.Message);
        }
    }
}
