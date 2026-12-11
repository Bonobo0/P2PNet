using System;
using System.Collections.Generic;
using System.Text;

namespace P2PNet
{
    /// <summary><see cref="TextChat.Send"/> 결과.</summary>
    public enum ChatSendResult
    {
        /// <summary>보냈습니다(호스트는 다른 플레이어에게 전달까지 마쳤습니다).</summary>
        Sent,
        /// <summary>룸에 들어가 있지 않습니다.</summary>
        NotInRoom,
        /// <summary>다듬고 나니 보낼 글자가 없습니다.</summary>
        Empty,
        /// <summary>너무 자주 보냈습니다. <see cref="TextChatSettings.BurstMessages"/>와 <see cref="TextChatSettings.MessagesPerSecond"/>를 보세요.</summary>
        RateLimited,
        /// <summary>귓속말 대상이 룸에 없습니다.</summary>
        UnknownTarget,
        /// <summary>호스트와의 링크가 아직 없습니다.</summary>
        NoLink,
    }

    /// <summary>받은(또는 내가 보낸) 채팅 메시지 하나.</summary>
    public readonly struct TextChatMessage
    {
        /// <summary>보낸 플레이어. 호스트가 실제 보낸 링크로 채운 값입니다.</summary>
        public readonly PlayerRef Sender;

        /// <summary>귓속말 대상. 전체 채팅이면 <see cref="PlayerRef.None"/>입니다.</summary>
        public readonly PlayerRef Target;

        /// <summary>받은 시점의 보낸 사람 표시 이름. 멤버 정보가 없으면 플레이어 번호 문자열입니다.</summary>
        public readonly string SenderName;

        public readonly string Text;

        /// <summary>내가 보낸 메시지를 화면에 바로 보여 주기 위한 로컬 에코면 true.</summary>
        public readonly bool IsLocal;

        public bool IsWhisper => Target.IsValid;

        public TextChatMessage(PlayerRef sender, PlayerRef target, string senderName, string text, bool isLocal)
        {
            Sender = sender;
            Target = target;
            SenderName = senderName;
            Text = text;
            IsLocal = isLocal;
        }

        public override string ToString() => IsWhisper ? $"<{SenderName} → {Target}> {Text}" : $"<{SenderName}> {Text}";
    }

    /// <summary>텍스트 채팅 설정.</summary>
    public sealed class TextChatSettings
    {
        /// <summary>메시지 하나의 최대 UTF-8 바이트 수. 1~<see cref="TextChat.MaxTextBytes"/>.</summary>
        public int MaxTextBytes = TextChat.MaxTextBytes;

        /// <summary>한 번에 몰아서 보낼 수 있는 메시지 수(토큰 버킷 크기).</summary>
        public int BurstMessages = 5;

        /// <summary>버킷이 다시 차는 속도(초당 메시지 수).</summary>
        public double MessagesPerSecond = 1.0;

        /// <summary>내가 보낸 메시지도 <see cref="TextChat.MessageReceived"/>로 받을지 여부.</summary>
        public bool EchoLocal = true;

        public TextChatSettings Clone() => (TextChatSettings)MemberwiseClone();

        public void Validate()
        {
            if (MaxTextBytes < 1 || MaxTextBytes > TextChat.MaxTextBytes)
                throw new ArgumentException($"MaxTextBytes must be 1-{TextChat.MaxTextBytes}");
            if (BurstMessages < 1 || BurstMessages > 100) throw new ArgumentException("BurstMessages must be 1-100");
            if (!(MessagesPerSecond > 0) || MessagesPerSecond > 100) throw new ArgumentException("MessagesPerSecond must be in (0, 100]");
        }
    }

    /// <summary>
    /// 룸 텍스트 채팅. 게임 메시지와 같은 Star 토폴로지를 씁니다: 클라이언트 → 호스트 → 나머지.
    /// 호스트는 보낸 사람(origin)을 실제 링크의 플레이어로 덮어쓰고, 보낸 사람마다 속도 제한을 겁니다.
    /// <see cref="NetworkSession"/>과 독립적이라 세션 없이도 쓸 수 있습니다.
    /// 이벤트는 <see cref="IRoomConnection.Poll"/> 안에서(메인 스레드에서) 발생합니다.
    /// </summary>
    /// <remarks>
    /// 패킷: Header(TextChat=70, epoch) + PlayerRef origin + PlayerRef target(None=전체) + string text(최대 256바이트).
    /// 전달은 ReliableOrdered입니다. 귓속말도 호스트를 거치므로 호스트는 모든 메시지를 볼 수 있습니다.
    /// </remarks>
    public sealed class TextChat : IDisposable
    {
        /// <summary>프로토콜이 허용하는 메시지 최대 UTF-8 바이트 수.</summary>
        public const int MaxTextBytes = 256;

        private readonly IRoomConnection _connection;
        private readonly TextChatSettings _settings;
        private readonly ITimeSource _time;
        private readonly Dictionary<PlayerRef, RateBucket> _buckets = new Dictionary<PlayerRef, RateBucket>();
        private readonly HashSet<PlayerRef> _muted = new HashSet<PlayerRef>();
        private bool _disposed;

        /// <summary>메시지를 받았을 때(로컬 에코 포함). 음소거한 플레이어의 메시지는 오지 않습니다.</summary>
        public event Action<TextChatMessage> MessageReceived;

        /// <summary>호스트에서 클라이언트의 메시지를 속도 제한으로 버렸을 때(보낸 플레이어).</summary>
        public event Action<PlayerRef> MessageDropped;

        public TextChatSettings Settings => _settings;
        public IRoomConnection Connection => _connection;

        /// <summary>속도 제한이나 형식 오류로 버린 메시지 수.</summary>
        public long DroppedCount { get; private set; }

        public TextChat(IRoomConnection connection, TextChatSettings settings = null, ITimeSource time = null)
        {
            _connection = connection ?? throw new ArgumentNullException(nameof(connection));
            _settings = (settings ?? new TextChatSettings()).Clone();
            _settings.Validate();
            _time = time ?? new StopwatchTimeSource();
            _connection.Links.Received += OnReceived;
            _connection.Control.MemberLeft += OnMemberLeft;
        }

        public void Dispose()
        {
            if (_disposed) return;
            _disposed = true;
            _connection.Links.Received -= OnReceived;
            _connection.Control.MemberLeft -= OnMemberLeft;
            _buckets.Clear();
            MessageReceived = null;
            MessageDropped = null;
        }

        /// <summary>이 플레이어의 메시지를 로컬에서만 숨깁니다. 호스트라도 다른 사람에게는 계속 전달합니다.</summary>
        public void Mute(PlayerRef player)
        {
            if (player.IsValid) _muted.Add(player);
        }

        public void Unmute(PlayerRef player) => _muted.Remove(player);

        public bool IsMuted(PlayerRef player) => _muted.Contains(player);

        /// <summary>전체 채팅으로 보냅니다.</summary>
        public ChatSendResult Send(string text) => Send(text, PlayerRef.None);

        /// <summary>
        /// 메시지를 보냅니다. <paramref name="target"/>이 유효하면 그 플레이어에게만 가는 귓속말입니다.
        /// 제어 문자는 공백으로 바뀌고, 앞뒤 공백을 자르고, 설정 길이를 넘는 부분은 잘립니다.
        /// </summary>
        public ChatSendResult Send(string text, PlayerRef target)
        {
            if (_disposed) throw new ObjectDisposedException(nameof(TextChat));
            var room = _connection.Room;
            var local = _connection.LocalPlayer;
            if (room == null || !local.IsValid) return ChatSendResult.NotInRoom;
            string clean = Sanitize(text, _settings.MaxTextBytes);
            if (clean.Length == 0) return ChatSendResult.Empty;
            if (target == local) target = PlayerRef.None;
            if (target.IsValid && !room.TryGetMember(target, out _)) return ChatSendResult.UnknownTarget;
            if (!_connection.IsHost && !_connection.Links.TryGetLink(room.Host, out _)) return ChatSendResult.NoLink;
            if (!TryConsume(local)) return ChatSendResult.RateLimited;

            byte[] packet = Encode(_connection.Control.Epoch, local, target, clean);
            if (_connection.IsHost)
            {
                if (target.IsValid) _connection.Links.Send(target, packet, Delivery.ReliableOrdered);
                else _connection.Links.Broadcast(packet, Delivery.ReliableOrdered);
            }
            else if (!_connection.Links.Send(room.Host, packet, Delivery.ReliableOrdered))
            {
                return ChatSendResult.NoLink;
            }
            if (_settings.EchoLocal) Raise(new TextChatMessage(local, target, NameOf(local), clean, isLocal: true));
            return ChatSendResult.Sent;
        }

        private void OnReceived(PlayerRef from, ReadOnlyMemory<byte> data, Delivery delivery)
        {
            if (_disposed || data.Length == 0 || data.Span[0] != (byte)MessageType.TextChat) return;
            var room = _connection.Room;
            if (room == null) return;
            if (!TryDecode(data, out uint epoch, out var origin, out var target, out string text) || epoch != _connection.Control.Epoch)
            {
                DroppedCount++;
                return;
            }

            if (_connection.IsHost)
            {
                // 클라이언트가 주장하는 origin은 믿지 않습니다. 실제 링크의 플레이어로 바꿉니다.
                if (!room.TryGetMember(from, out _)) return;
                if (!TryConsume(from))
                {
                    DroppedCount++;
                    InvokeDropped(from);
                    return;
                }
                string clean = Sanitize(text, _settings.MaxTextBytes);
                if (clean.Length == 0) return;
                if (target == from) target = PlayerRef.None;
                var local = _connection.LocalPlayer;
                if (target.IsValid && target != local)
                {
                    if (!room.TryGetMember(target, out _)) return;
                    _connection.Links.Send(target, Encode(_connection.Control.Epoch, from, target, clean), Delivery.ReliableOrdered);
                    return;
                }
                if (!target.IsValid)
                    _connection.Links.Broadcast(Encode(_connection.Control.Epoch, from, target, clean), Delivery.ReliableOrdered, except: from);
                Raise(new TextChatMessage(from, target, NameOf(from), clean, isLocal: false));
            }
            else if (from == room.Host)
            {
                if (target.IsValid && target != _connection.LocalPlayer) return;
                Raise(new TextChatMessage(origin, target, NameOf(origin), text, isLocal: false));
            }
        }

        private void OnMemberLeft(PlayerRef player, LeaveReason reason) => _buckets.Remove(player);

        private void Raise(in TextChatMessage message)
        {
            if (!message.IsLocal && _muted.Contains(message.Sender)) return;
            var handler = MessageReceived;
            if (handler == null) return;
            try
            {
                handler(message);
            }
            catch (Exception ex)
            {
                P2PLog.Error($"TextChat.MessageReceived handler threw: {ex}");
            }
        }

        private void InvokeDropped(PlayerRef player)
        {
            try
            {
                MessageDropped?.Invoke(player);
            }
            catch (Exception ex)
            {
                P2PLog.Error($"TextChat.MessageDropped handler threw: {ex}");
            }
        }

        private string NameOf(PlayerRef player)
        {
            var room = _connection.Room;
            if (room != null && room.TryGetMember(player, out var member) && !string.IsNullOrEmpty(member.DisplayName))
                return member.DisplayName;
            return player.ToString();
        }

        private bool TryConsume(PlayerRef player)
        {
            double now = _time.Now;
            if (!_buckets.TryGetValue(player, out var bucket))
                bucket = new RateBucket { Tokens = _settings.BurstMessages, LastRefill = now };
            bucket.Tokens = Math.Min(_settings.BurstMessages, bucket.Tokens + (now - bucket.LastRefill) * _settings.MessagesPerSecond);
            bucket.LastRefill = now;
            bool ok = bucket.Tokens >= 1.0;
            if (ok) bucket.Tokens -= 1.0;
            _buckets[player] = bucket;
            return ok;
        }

        private struct RateBucket
        {
            public double Tokens;
            public double LastRefill;
        }

        internal static byte[] Encode(uint epoch, PlayerRef origin, PlayerRef target, string text)
        {
            var writer = BitWriter.Rent();
            try
            {
                new MessageHeader(MessageType.TextChat, epoch).Write(writer);
                writer.WritePlayerRef(origin);
                writer.WritePlayerRef(target);
                writer.WriteString(text, MaxTextBytes);
                return writer.ToArray();
            }
            finally
            {
                BitWriter.Return(writer);
            }
        }

        internal static bool TryDecode(ReadOnlyMemory<byte> data, out uint epoch, out PlayerRef origin, out PlayerRef target, out string text)
        {
            epoch = 0;
            origin = default;
            target = default;
            text = "";
            byte[] array;
            int offset;
            if (System.Runtime.InteropServices.MemoryMarshal.TryGetArray(data, out var segment))
            {
                array = segment.Array;
                offset = segment.Offset;
            }
            else
            {
                array = data.ToArray();
                offset = 0;
            }
            try
            {
                var reader = new BitReader(array, offset, data.Length);
                var header = MessageHeader.Read(reader);
                if (header.Type != MessageType.TextChat) return false;
                epoch = header.Epoch;
                origin = reader.ReadPlayerRef();
                target = reader.ReadPlayerRef();
                text = reader.ReadString(MaxTextBytes) ?? "";
                return true;
            }
            catch (ProtocolException)
            {
                return false;
            }
        }

        /// <summary>제어 문자를 공백으로 바꾸고, 앞뒤 공백을 자르고, UTF-8 <paramref name="maxBytes"/>바이트에 맞게 자릅니다(서로게이트 쌍은 나누지 않습니다).</summary>
        public static string Sanitize(string text, int maxBytes = MaxTextBytes)
        {
            if (string.IsNullOrEmpty(text)) return string.Empty;
            var sb = new StringBuilder(text.Length);
            int bytes = 0;
            for (int i = 0; i < text.Length; i++)
            {
                char c = text[i];
                int width;
                string piece;
                if (char.IsHighSurrogate(c))
                {
                    if (i + 1 >= text.Length || !char.IsLowSurrogate(text[i + 1])) continue;
                    piece = text.Substring(i, 2);
                    width = 4;
                    i++;
                }
                else if (char.IsLowSurrogate(c))
                {
                    continue;
                }
                else
                {
                    if (char.IsControl(c)) c = ' ';
                    piece = null;
                    width = c < 0x80 ? 1 : c < 0x800 ? 2 : 3;
                    if (bytes + width > maxBytes) break;
                    sb.Append(c);
                    bytes += width;
                    continue;
                }
                if (bytes + width > maxBytes) break;
                sb.Append(piece);
                bytes += width;
            }
            return sb.ToString().Trim();
        }
    }
}
