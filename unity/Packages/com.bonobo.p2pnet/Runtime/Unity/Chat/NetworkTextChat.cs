using System;
using System.Collections.Generic;
using UnityEngine;
using UnityEngine.Events;

namespace P2PNet
{
    /// <summary>
    /// 룸 텍스트 채팅 컴포넌트. <see cref="NetworkManager"/>의 연결이 생기면 Core <see cref="TextChat"/>를 붙이고,
    /// 연결이 끝나면 정리합니다. 씬에 하나 두고 UI에서 <see cref="Send(string)"/>를 부르고 <see cref="MessageReceived"/>를 받으세요.
    /// 서버 모드와 Steam 모드 모두에서 동작하며, 메시지는 호스트를 거쳐 전달됩니다.
    /// </summary>
    [DisallowMultipleComponent]
    [DefaultExecutionOrder(-999)]
    [AddComponentMenu("P2PNet/Network Text Chat")]
    public sealed class NetworkTextChat : MonoBehaviour
    {
        [Serializable]
        public sealed class TextChatEvent : UnityEvent<string, string> { }

        [Tooltip("NetworkManager to follow. Empty uses a NetworkManager on this object or its parents, then NetworkManager.Instance.")]
        public NetworkManager Manager;

        [Tooltip("Maximum UTF-8 bytes per message (1-256). Longer text is cut.")]
        [Range(1, TextChat.MaxTextBytes)]
        public int MaxTextBytes = TextChat.MaxTextBytes;

        [Tooltip("Messages a player can send in a burst before the rate limit applies.")]
        [Range(1, 100)]
        public int BurstMessages = 5;

        [Tooltip("Messages per second that refill the burst allowance. The host enforces this for every sender.")]
        [Range(0.1f, 100f)]
        public float MessagesPerSecond = 1f;

        [Tooltip("Also raise MessageReceived for messages this player sends.")]
        public bool EchoLocal = true;

        [Tooltip("How many recent messages to keep in History (0 = none).")]
        [Min(0)]
        public int MaxHistory = 50;

        [Tooltip("Raised with (sender name, text) for every message, for wiring UI in the Inspector.")]
        public TextChatEvent OnMessage = new TextChatEvent();

        /// <summary>메시지를 받았을 때(로컬 에코 포함). 메인 스레드에서 발생합니다.</summary>
        public event Action<TextChatMessage> MessageReceived;

        [NonSerialized] private TextChat _chat;
        [NonSerialized] private IRoomConnection _bound;
        [NonSerialized] private readonly List<TextChatMessage> _history = new List<TextChatMessage>();
        [NonSerialized] private readonly HashSet<PlayerRef> _muted = new HashSet<PlayerRef>();

        /// <summary>지금 연결에 붙은 Core 채팅. 룸 밖이면 null.</summary>
        public TextChat Chat => _chat;

        /// <summary>최근 메시지(오래된 것부터). 룸을 떠나면 비웁니다.</summary>
        public IReadOnlyList<TextChatMessage> History => _history;

        /// <summary>전체 채팅으로 보냅니다. 룸 밖이면 <see cref="ChatSendResult.NotInRoom"/>.</summary>
        public ChatSendResult Send(string text) => Send(text, PlayerRef.None);

        /// <summary>귓속말을 보냅니다. <paramref name="target"/>이 None이면 전체 채팅입니다.</summary>
        public ChatSendResult Send(string text, PlayerRef target)
        {
            Bind();
            return _chat == null ? ChatSendResult.NotInRoom : _chat.Send(text, target);
        }

        /// <summary>UI 버튼에서 부르기 쉬운 전체 채팅 보내기.</summary>
        public void SendText(string text) => Send(text);

        /// <summary>이 플레이어의 메시지를 로컬에서 숨깁니다. 다음 룸에서도 유지됩니다.</summary>
        public void Mute(PlayerRef player)
        {
            if (!player.IsValid) return;
            _muted.Add(player);
            _chat?.Mute(player);
        }

        public void Unmute(PlayerRef player)
        {
            _muted.Remove(player);
            _chat?.Unmute(player);
        }

        public bool IsMuted(PlayerRef player) => _muted.Contains(player);

        public void ClearHistory() => _history.Clear();

        private void Update() => Bind();

        private void OnDisable() => Unbind();

        private void OnDestroy() => Unbind();

        internal TextChatSettings CreateSettings() => new TextChatSettings
        {
            MaxTextBytes = Mathf.Clamp(MaxTextBytes, 1, TextChat.MaxTextBytes),
            BurstMessages = Mathf.Clamp(BurstMessages, 1, 100),
            MessagesPerSecond = Mathf.Clamp(MessagesPerSecond, 0.1f, 100f),
            EchoLocal = EchoLocal,
        };

        internal NetworkManager ResolveManager()
        {
            if (Manager != null) return Manager;
            var own = GetComponentInParent<NetworkManager>();
            return own != null ? own : NetworkManager.Instance;
        }

        private void Bind()
        {
            if (!isActiveAndEnabled) return;
            var manager = ResolveManager();
            var connection = manager != null ? manager.Connection : null;
            if (connection == _bound) return;
            Unbind();
            if (connection == null) return;
            _bound = connection;
            _chat = new TextChat(connection, CreateSettings());
            foreach (var p in _muted) _chat.Mute(p);
            _chat.MessageReceived += OnChatMessage;
        }

        private void Unbind()
        {
            if (_chat != null)
            {
                _chat.MessageReceived -= OnChatMessage;
                _chat.Dispose();
            }
            _chat = null;
            _bound = null;
            _history.Clear();
        }

        private void OnChatMessage(TextChatMessage message)
        {
            if (MaxHistory > 0)
            {
                _history.Add(message);
                if (_history.Count > MaxHistory) _history.RemoveRange(0, _history.Count - MaxHistory);
            }
            try
            {
                MessageReceived?.Invoke(message);
            }
            catch (Exception ex)
            {
                Debug.LogException(ex, this);
            }
            try
            {
                OnMessage?.Invoke(message.SenderName, message.Text);
            }
            catch (Exception ex)
            {
                Debug.LogException(ex, this);
            }
        }
    }
}
