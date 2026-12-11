using System.Collections.Generic;
using NUnit.Framework;
using UnityEngine;

namespace P2PNet.Tests
{
    /// <summary>NetworkTextChat/NetworkVoiceChat 컴포넌트: 룸 밖 동작과 설정 변환.</summary>
    public class ChatComponentTests
    {
        private readonly List<Object> _created = new List<Object>();

        [TearDown]
        public void TearDown()
        {
            foreach (var obj in _created)
                if (obj != null) Object.DestroyImmediate(obj);
            _created.Clear();
        }

        private T Create<T>() where T : Component
        {
            var go = new GameObject(typeof(T).Name);
            _created.Add(go);
            return go.AddComponent<T>();
        }

        [Test]
        public void TextChat_OutsideRoom_ReturnsNotInRoom_AndKeepsMutes()
        {
            var chat = Create<NetworkTextChat>();
            Assert.AreEqual(ChatSendResult.NotInRoom, chat.Send("hello"));
            Assert.IsNull(chat.Chat);
            Assert.AreEqual(0, chat.History.Count);
            chat.Mute(new PlayerRef(3));
            Assert.IsTrue(chat.IsMuted(new PlayerRef(3)));
            chat.Unmute(new PlayerRef(3));
            Assert.IsFalse(chat.IsMuted(new PlayerRef(3)));
        }

        [Test]
        public void TextChat_SettingsAreClampedAndValid()
        {
            var chat = Create<NetworkTextChat>();
            chat.MaxTextBytes = 1000;
            chat.BurstMessages = 0;
            chat.MessagesPerSecond = 0;
            chat.EchoLocal = false;
            var settings = chat.CreateSettings();
            settings.Validate();
            Assert.AreEqual(TextChat.MaxTextBytes, settings.MaxTextBytes);
            Assert.AreEqual(1, settings.BurstMessages);
            Assert.IsFalse(settings.EchoLocal);
        }

        [Test]
        public void VoiceChat_OutsideRoom_HasNoVoice()
        {
            var voice = Create<NetworkVoiceChat>();
            Assert.IsNull(voice.Voice);
            Assert.IsFalse(voice.IsCapturing);
            Assert.IsFalse(voice.IsTransmitting);
            Assert.IsNull(voice.GetSpeakerSource(new PlayerRef(2)));
            voice.Mute(new PlayerRef(2));
            Assert.IsTrue(voice.IsMuted(new PlayerRef(2)));
        }

        [Test]
        public void VoiceChat_SettingsAreClampedAndValid()
        {
            var voice = Create<NetworkVoiceChat>();
            voice.JitterFrames = 100;
            voice.MaxFramesPerSecond = 1;
            var settings = voice.CreateSettings();
            settings.Validate();
            Assert.AreEqual(20, settings.JitterFrames);
            Assert.AreEqual(10, settings.MaxFramesPerSecond);
            Assert.GreaterOrEqual(settings.MaxBufferedFrames, settings.JitterFrames);
        }
    }
}
