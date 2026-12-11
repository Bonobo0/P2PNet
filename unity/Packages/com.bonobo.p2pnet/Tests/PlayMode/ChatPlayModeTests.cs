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
    /// NetworkTextChat/NetworkVoiceChat를 NetworkManager 두 개(가짜 Steam)로 연결해 확인합니다. 서버도 마이크도 필요 없습니다.
    /// </summary>
    public class ChatPlayModeTests
    {
        private const float Timeout = 15f;
        private const uint AvatarPrefabId = 100;

        private sealed class Peer
        {
            public NetworkManager Manager;
            public NetworkTextChat Text;
            public NetworkVoiceChat Voice;
            public TestGameCallbacks Game;
            public readonly List<TextChatMessage> Messages = new List<TextChatMessage>();
            public readonly List<PlayerRef> Speakers = new List<PlayerRef>();
        }

        private readonly List<UnityEngine.Object> _created = new List<UnityEngine.Object>();
        private readonly List<Peer> _peers = new List<Peer>();
        private FakeSteamNetwork _network;
        private NetworkObject _avatarTemplate;

        [SetUp]
        public void SetUp()
        {
            _network = new FakeSteamNetwork();
            var template = new GameObject("ChatAvatar");
            template.SetActive(false);
            UnityEngine.Object.DontDestroyOnLoad(template); // 활성 씬 밖에 둬야 씬 오브젝트로 잡히지 않습니다.
            _avatarTemplate = template.AddComponent<NetworkObject>();
            template.AddComponent<TestMoverBehaviour>();
            _created.Add(template);
        }

        [TearDown]
        public void TearDown()
        {
            for (int i = _peers.Count - 1; i >= 0; i--)
                if (_peers[i].Manager != null) _peers[i].Manager.Shutdown();
            _peers.Clear();
            foreach (var obj in _created)
                if (obj != null) UnityEngine.Object.Destroy(obj);
            _created.Clear();
        }

        private Peer CreatePeer(string name, bool withAvatars = false)
        {
            var config = NetworkConfig.CreateDefault();
            config.Mode = NetworkMode.Steam;
            config.AppKey = "chat-playmode-test";
            config.ConnectTimeoutSeconds = 10;
            config.LogLevel = P2PLogLevel.Warning;
            config.SimulatePhysics = false;
            _created.Add(config);

            var go = new GameObject(name);
            _created.Add(go);
            var peer = new Peer();
            if (withAvatars) peer.Game = go.AddComponent<TestGameCallbacks>();
            peer.Manager = go.AddComponent<NetworkManager>();
            peer.Manager.Config = config;
            if (withAvatars)
            {
                peer.Manager.Prefabs.Register(_avatarTemplate, AvatarPrefabId);
                peer.Game.AvatarPrefab = _avatarTemplate;
            }
            peer.Manager.SteamPlatform = _network.CreateUser(name);
            peer.Text = go.AddComponent<NetworkTextChat>();
            peer.Text.MessageReceived += m => peer.Messages.Add(m);
            peer.Voice = go.AddComponent<NetworkVoiceChat>();
            peer.Voice.CaptureEnabled = false; // 테스트 기기에 마이크가 없어도 됩니다. 프레임은 직접 보냅니다.
            peer.Voice.SpeakerAdded += (p, _) => peer.Speakers.Add(p);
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
        }

        [UnityTest]
        public IEnumerator TextAndVoice_FlowBetweenHostAndClient()
        {
            var host = CreatePeer("ChatHost");
            var client = CreatePeer("ChatClient");
            yield return WaitTask(host.Manager.CreateRoomAsync(new CreateRoomOptions { Name = "chat", MaxPlayers = 4 }), "CreateRoomAsync");
            yield return WaitTask(client.Manager.JoinRoomAsync(host.Manager.Room.Code), "JoinRoomAsync");
            yield return WaitFor(() => host.Text.Chat != null && client.Text.Chat != null, "chat bound");

            Assert.AreEqual(ChatSendResult.Sent, client.Text.Send("hello host"));
            yield return WaitFor(() => host.Messages.Count == 1, "client message on the host");
            Assert.AreEqual("hello host", host.Messages[0].Text);
            Assert.AreEqual(client.Manager.LocalPlayer, host.Messages[0].Sender);
            Assert.AreEqual("ChatClient", host.Messages[0].SenderName);
            Assert.AreEqual(1, client.Text.History.Count); // 로컬 에코

            Assert.AreEqual(ChatSendResult.Sent, host.Text.Send("hi client"));
            yield return WaitFor(() => client.Messages.Count == 2, "host message on the client");
            Assert.AreEqual(host.Manager.LocalPlayer, client.Messages[1].Sender);

            yield return WaitFor(() => client.Voice.Voice != null && host.Voice.Voice != null, "voice bound");
            var pcm = new short[client.Voice.Voice.Codec.FrameSamples];
            for (int i = 0; i < pcm.Length; i++) pcm[i] = (short)(8000 * Math.Sin(i * 0.2));
            for (int f = 0; f < 5; f++) Assert.IsTrue(client.Voice.Voice.SendFrame(pcm));
            yield return WaitFor(() => host.Speakers.Contains(client.Manager.LocalPlayer), "client voice on the host");
            var source = host.Voice.GetSpeakerSource(client.Manager.LocalPlayer);
            Assert.IsNotNull(source);
            Assert.IsTrue(source.isPlaying);
            Assert.IsTrue(host.Voice.IsSpeaking(client.Manager.LocalPlayer));
            // 세션이 없어 아바타가 없으면 2D로 들립니다.
            Assert.AreEqual(0f, source.spatialBlend);
            Assert.IsFalse(source.mute);
            Assert.IsNull(host.Voice.GetSpeakerAnchor(client.Manager.LocalPlayer));

            var clientPlayer = client.Manager.LocalPlayer;
            client.Manager.Shutdown();
            yield return WaitFor(() => host.Voice.GetSpeakerSource(clientPlayer) == null, "speaker removed after leave");
        }

        private static NetworkObject AvatarOf(Peer on, PlayerRef player)
        {
            foreach (var obj in on.Manager.SpawnedObjects)
                if (obj != null && obj.InputAuthority == player) return obj;
            return null;
        }

        [UnityTest]
        public IEnumerator Voice_PlaysAtTheSpeakersAvatar_AndFallsBackTo2D()
        {
            var host = CreatePeer("VoiceHost", withAvatars: true);
            var client = CreatePeer("VoiceClient", withAvatars: true);
            client.Game.InputDx = 1;
            yield return WaitTask(host.Manager.CreateRoomAsync(new CreateRoomOptions { Name = "voice", MaxPlayers = 4 }), "CreateRoomAsync");
            yield return WaitTask(client.Manager.JoinRoomAsync(host.Manager.Room.Code), "JoinRoomAsync");
            var clientPlayer = client.Manager.LocalPlayer;
            yield return WaitFor(() => AvatarOf(host, clientPlayer) != null, "client avatar on the host");
            yield return WaitFor(() => client.Voice.Voice != null && host.Voice.Voice != null, "voice bound");

            var pcm = new short[client.Voice.Voice.Codec.FrameSamples];
            for (int i = 0; i < pcm.Length; i++) pcm[i] = (short)(8000 * Math.Sin(i * 0.2));
            for (int f = 0; f < 5; f++) Assert.IsTrue(client.Voice.Voice.SendFrame(pcm));
            yield return WaitFor(() => host.Voice.GetSpeakerSource(clientPlayer) != null, "client voice on the host");
            yield return null; // LateUpdate에서 위치를 맞춥니다.

            var avatar = AvatarOf(host, clientPlayer);
            var source = host.Voice.GetSpeakerSource(clientPlayer);
            Assert.AreSame(avatar.transform, host.Voice.GetSpeakerAnchor(clientPlayer));
            Assert.AreEqual(1f, source.spatialBlend);
            Assert.AreEqual(AudioRolloffMode.Linear, source.rolloffMode);
            Assert.AreEqual(host.Voice.MinDistance, source.minDistance);
            Assert.AreEqual(host.Voice.MaxDistance, source.maxDistance);
            Assert.AreEqual(0f, source.dopplerLevel);

            // 아바타가 움직이면 소리 위치도 따라갑니다(클라이언트 입력 +1).
            yield return WaitFor(() => avatar.transform.position.x >= 5, "client avatar moved on the host");
            yield return null;
            Assert.Less(Vector3.Distance(avatar.transform.position, source.transform.position), 1.5f);

            // 직접 정한 위치가 아바타보다 우선합니다.
            var head = new GameObject("Head");
            _created.Add(head);
            head.transform.position = new Vector3(0, 50, 0);
            host.Voice.SetSpeakerAnchor(clientPlayer, head.transform);
            yield return null;
            Assert.AreSame(head.transform, host.Voice.GetSpeakerAnchor(clientPlayer));
            Assert.AreEqual(new Vector3(0, 50, 0), source.transform.position);
            host.Voice.SetSpeakerAnchor(clientPlayer, null);

            // Spatial을 끄면 2D로 듣습니다.
            host.Voice.Spatial = false;
            yield return null;
            Assert.AreEqual(0f, source.spatialBlend);
            Assert.IsNull(host.Voice.GetSpeakerAnchor(clientPlayer));
            host.Voice.Spatial = true;
            yield return null;
            Assert.AreEqual(1f, source.spatialBlend);
        }

        [UnityTest]
        public IEnumerator Voice_WithoutAvatar_IsSilent_WhenHearSpeakersWithoutAvatarIsOff()
        {
            var host = CreatePeer("QuietHost");
            var client = CreatePeer("QuietClient");
            host.Voice.HearSpeakersWithoutAvatar = false;
            yield return WaitTask(host.Manager.CreateRoomAsync(new CreateRoomOptions { Name = "quiet", MaxPlayers = 4 }), "CreateRoomAsync");
            yield return WaitTask(client.Manager.JoinRoomAsync(host.Manager.Room.Code), "JoinRoomAsync");
            yield return WaitFor(() => client.Voice.Voice != null && host.Voice.Voice != null, "voice bound");
            var pcm = new short[client.Voice.Voice.Codec.FrameSamples];
            for (int f = 0; f < 5; f++) Assert.IsTrue(client.Voice.Voice.SendFrame(pcm));
            var clientPlayer = client.Manager.LocalPlayer;
            yield return WaitFor(() => host.Voice.GetSpeakerSource(clientPlayer) != null, "client voice on the host");
            yield return null;
            Assert.IsTrue(host.Voice.GetSpeakerSource(clientPlayer).mute);
        }
    }
}
