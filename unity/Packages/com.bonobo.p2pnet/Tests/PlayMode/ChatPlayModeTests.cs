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

        private sealed class Peer
        {
            public NetworkManager Manager;
            public NetworkTextChat Text;
            public NetworkVoiceChat Voice;
            public readonly List<TextChatMessage> Messages = new List<TextChatMessage>();
            public readonly List<PlayerRef> Speakers = new List<PlayerRef>();
        }

        private readonly List<UnityEngine.Object> _created = new List<UnityEngine.Object>();
        private readonly List<Peer> _peers = new List<Peer>();
        private FakeSteamNetwork _network;

        [SetUp]
        public void SetUp() => _network = new FakeSteamNetwork();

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

        private Peer CreatePeer(string name)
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
            var peer = new Peer { Manager = go.AddComponent<NetworkManager>() };
            peer.Manager.Config = config;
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

            var clientPlayer = client.Manager.LocalPlayer;
            client.Manager.Shutdown();
            yield return WaitFor(() => host.Voice.GetSpeakerSource(clientPlayer) == null, "speaker removed after leave");
        }
    }
}
