using System;
using System.Collections.Generic;

namespace P2PNet
{
    /// <summary>음성 채팅 설정.</summary>
    public sealed class VoiceChatSettings
    {
        /// <summary>호스트가 보낸 사람 한 명에게서 받아 줄 초당 최대 프레임 수. 넘는 프레임은 버립니다.</summary>
        public int MaxFramesPerSecond = 60;

        /// <summary>재생을 시작하기 전에 모을 프레임 수(지터 버퍼 깊이, 20 ms 프레임이면 3 = 60 ms).</summary>
        public int JitterFrames = 3;

        /// <summary>말하는 사람마다 버퍼에 둘 최대 프레임 수. 넘으면 오래된 것부터 버려 지연을 줄입니다.</summary>
        public int MaxBufferedFrames = 25;

        /// <summary>마지막 프레임을 받은 뒤 이 시간(초) 동안은 말하는 중으로 봅니다.</summary>
        public double SpeakingHoldSeconds = 0.25;

        /// <summary>이 순번 차이 이하의 손실은 디코더의 손실 은닉으로 메웁니다.</summary>
        public int MaxConcealedFrames = 3;

        public VoiceChatSettings Clone() => (VoiceChatSettings)MemberwiseClone();

        public void Validate()
        {
            if (MaxFramesPerSecond < 1 || MaxFramesPerSecond > 500) throw new ArgumentException("MaxFramesPerSecond must be 1-500");
            if (JitterFrames < 1 || JitterFrames > 50) throw new ArgumentException("JitterFrames must be 1-50");
            if (MaxBufferedFrames < JitterFrames || MaxBufferedFrames > 500) throw new ArgumentException("MaxBufferedFrames must be JitterFrames-500");
            if (SpeakingHoldSeconds < 0 || SpeakingHoldSeconds > 10) throw new ArgumentException("SpeakingHoldSeconds must be 0-10");
            if (MaxConcealedFrames < 0 || MaxConcealedFrames > 10) throw new ArgumentException("MaxConcealedFrames must be 0-10");
        }
    }

    /// <summary>
    /// 룸 음성 채팅의 전송 계층. 마이크 입력과 스피커 출력은 하지 않습니다(Unity는 <c>NetworkVoiceChat</c>가 합니다).
    /// 클라이언트는 프레임을 호스트에게 보내고, 호스트는 보낸 사람(origin)을 실제 링크의 플레이어로 덮어써서 나머지에게 전달합니다.
    /// 받은 프레임은 디코딩해서 말하는 사람별 <see cref="VoiceStream"/>(지터 버퍼)에 넣습니다.
    /// 이벤트는 <see cref="IRoomConnection.Poll"/> 안에서(메인 스레드에서) 발생합니다.
    /// </summary>
    /// <remarks>
    /// 패킷: Header(Voice=71, epoch) + PlayerRef origin + u8 codecId + VarUInt sampleRate + u16 sequence + bytes(VarUInt 길이 + 본문, 최대 900).
    /// 전달은 Unreliable입니다. 순서 정리와 손실 처리는 순번으로 받는 쪽이 합니다.
    /// </remarks>
    public sealed class VoiceChat : IDisposable
    {
        /// <summary>프레임 본문(인코딩한 음성)의 최대 바이트 수.</summary>
        public const int MaxPayloadBytes = 900;

        private readonly IRoomConnection _connection;
        private readonly VoiceChatSettings _settings;
        private readonly ITimeSource _time;
        private readonly Dictionary<byte, IVoiceCodec> _codecs = new Dictionary<byte, IVoiceCodec>();
        private readonly Dictionary<PlayerRef, Speaker> _speakers = new Dictionary<PlayerRef, Speaker>();
        private readonly Dictionary<PlayerRef, RateWindow> _rates = new Dictionary<PlayerRef, RateWindow>();
        private readonly HashSet<PlayerRef> _muted = new HashSet<PlayerRef>();
        private readonly List<PlayerRef> _scratch = new List<PlayerRef>();
        private IVoiceCodec _codec;
        private IVoiceEncoder _encoder;
        private byte[] _encodeBuffer;
        private short[] _decodeBuffer = new short[960];
        private ushort _sequence;
        private uint _epoch;
        private bool _disposed;

        /// <summary>새 말하는 사람의 스트림이 생겼을 때. Unity는 여기서 AudioSource를 붙입니다.</summary>
        public event Action<PlayerRef, VoiceStream> SpeakerAdded;

        /// <summary>말하는 사람의 스트림이 사라졌을 때(퇴장, 음소거, 형식 변경, 호스트 변경, Dispose).</summary>
        public event Action<PlayerRef> SpeakerRemoved;

        /// <summary>호스트에서 클라이언트의 프레임을 속도 제한으로 버렸을 때(보낸 플레이어).</summary>
        public event Action<PlayerRef> FrameDropped;

        public VoiceChatSettings Settings => _settings;
        public IRoomConnection Connection => _connection;

        /// <summary>보낼 때 쓰는 코덱. 바꾸면 받는 쪽도 그 Id의 코덱을 등록해 두어야 합니다.</summary>
        public IVoiceCodec Codec
        {
            get => _codec;
            set
            {
                if (value == null) throw new ArgumentNullException(nameof(value));
                if (value.MaxEncodedBytes > MaxPayloadBytes)
                    throw new ArgumentException($"codec frames can exceed {MaxPayloadBytes} bytes");
                RegisterCodec(value);
                _codec = value;
                _encoder = value.CreateEncoder();
                _encodeBuffer = new byte[value.MaxEncodedBytes];
            }
        }

        /// <summary>보낸 프레임 수.</summary>
        public long FramesSent { get; private set; }

        /// <summary>받아서 재생 버퍼에 넣은 프레임 수.</summary>
        public long FramesReceived { get; private set; }

        /// <summary>속도 제한, 형식 오류, 모르는 코덱으로 버린 프레임 수.</summary>
        public long FramesDropped { get; private set; }

        /// <summary>지금 스트림이 있는 말하는 사람들.</summary>
        public IReadOnlyCollection<PlayerRef> Speakers => _speakers.Keys;

        public VoiceChat(IRoomConnection connection, VoiceChatSettings settings = null, IVoiceCodec codec = null, ITimeSource time = null)
        {
            _connection = connection ?? throw new ArgumentNullException(nameof(connection));
            _settings = (settings ?? new VoiceChatSettings()).Clone();
            _settings.Validate();
            _time = time ?? new StopwatchTimeSource();
            Codec = codec ?? new ImaAdpcmCodec();
            _connection.Links.Received += OnReceived;
            _connection.Control.MemberLeft += OnMemberLeft;
            _connection.Control.HostMigrated += OnHostMigrated;
        }

        public void Dispose()
        {
            if (_disposed) return;
            _disposed = true;
            _connection.Links.Received -= OnReceived;
            _connection.Control.MemberLeft -= OnMemberLeft;
            _connection.Control.HostMigrated -= OnHostMigrated;
            RemoveAllSpeakers();
            _rates.Clear();
            SpeakerAdded = null;
            SpeakerRemoved = null;
            FrameDropped = null;
        }

        /// <summary>받을 때 쓸 코덱을 추가합니다. 같은 Id가 있으면 바꿉니다.</summary>
        public void RegisterCodec(IVoiceCodec codec)
        {
            if (codec == null) throw new ArgumentNullException(nameof(codec));
            if (codec.Id == 0) throw new ArgumentException("codec id 0 is reserved");
            _codecs[codec.Id] = codec;
        }

        /// <summary>이 플레이어의 음성을 로컬에서만 끕니다. 스트림을 없애고, 호스트라도 다른 사람에게는 계속 전달합니다.</summary>
        public void Mute(PlayerRef player)
        {
            if (!player.IsValid || !_muted.Add(player)) return;
            RemoveSpeaker(player);
        }

        public void Unmute(PlayerRef player) => _muted.Remove(player);

        public bool IsMuted(PlayerRef player) => _muted.Contains(player);

        /// <summary>마지막 프레임을 받은 지 <see cref="VoiceChatSettings.SpeakingHoldSeconds"/>가 지나지 않았으면 true.</summary>
        public bool IsSpeaking(PlayerRef player) =>
            _speakers.TryGetValue(player, out var s) && _time.Now - s.LastFrameTime <= _settings.SpeakingHoldSeconds;

        public bool TryGetStream(PlayerRef player, out VoiceStream stream)
        {
            if (_speakers.TryGetValue(player, out var s))
            {
                stream = s.Stream;
                return true;
            }
            stream = null;
            return false;
        }

        /// <summary>
        /// 마이크 프레임 하나(<see cref="Codec"/>의 SampleRate, FrameSamples개)를 인코딩해서 보냅니다.
        /// 룸에 없거나 호스트 링크가 없으면 false. 말을 멈출 때는 그냥 보내지 않으면 됩니다.
        /// </summary>
        public bool SendFrame(ReadOnlySpan<short> pcm)
        {
            if (_disposed) throw new ObjectDisposedException(nameof(VoiceChat));
            if (pcm.Length != _codec.FrameSamples) throw new ArgumentException($"expected {_codec.FrameSamples} samples, got {pcm.Length}");
            var room = _connection.Room;
            var local = _connection.LocalPlayer;
            if (room == null || !local.IsValid) return false;
            if (!_connection.IsHost && !_connection.Links.TryGetLink(room.Host, out _)) return false;

            int size = _encoder.Encode(pcm, _encodeBuffer);
            if (size <= 0 || size > MaxPayloadBytes) return false;
            byte[] packet = Encode(_connection.Control.Epoch, local, _codec.Id, _codec.SampleRate, _sequence++, new ReadOnlySpan<byte>(_encodeBuffer, 0, size));
            bool sent;
            if (_connection.IsHost)
            {
                _connection.Links.Broadcast(packet, Delivery.Unreliable);
                sent = true;
            }
            else
            {
                sent = _connection.Links.Send(room.Host, packet, Delivery.Unreliable);
            }
            if (sent) FramesSent++;
            return sent;
        }

        private void OnReceived(PlayerRef from, ReadOnlyMemory<byte> data, Delivery delivery)
        {
            if (_disposed || data.Length == 0 || data.Span[0] != (byte)MessageType.Voice) return;
            var room = _connection.Room;
            if (room == null) return;
            if (!TryDecode(data, out uint epoch, out var origin, out byte codecId, out int sampleRate, out ushort sequence, out var payload)
                || epoch != _connection.Control.Epoch)
            {
                FramesDropped++;
                return;
            }

            if (_connection.IsHost)
            {
                if (!room.TryGetMember(from, out _)) return;
                if (!TryCount(from))
                {
                    FramesDropped++;
                    InvokeDropped(from);
                    return;
                }
                // 클라이언트가 주장하는 origin은 믿지 않습니다.
                byte[] forward = Encode(_connection.Control.Epoch, from, codecId, sampleRate, sequence, payload.Span);
                _connection.Links.Broadcast(forward, Delivery.Unreliable, except: from);
                Deliver(from, codecId, sampleRate, sequence, payload.Span);
            }
            else if (from == room.Host && origin != _connection.LocalPlayer && origin.IsValid)
            {
                Deliver(origin, codecId, sampleRate, sequence, payload.Span);
            }
        }

        private void Deliver(PlayerRef speaker, byte codecId, int sampleRate, ushort sequence, ReadOnlySpan<byte> payload)
        {
            if (_muted.Contains(speaker)) return;
            if (!_codecs.TryGetValue(codecId, out var codec) || codec.SampleRate != sampleRate)
            {
                FramesDropped++;
                return;
            }
            if (!_speakers.TryGetValue(speaker, out var s) || s.CodecId != codecId || s.SampleRate != sampleRate)
            {
                if (s != null) RemoveSpeaker(speaker);
                s = new Speaker
                {
                    CodecId = codecId,
                    SampleRate = sampleRate,
                    Decoder = codec.CreateDecoder(),
                    Stream = new VoiceStream(speaker, sampleRate, codec.FrameSamples, _settings.JitterFrames, _settings.MaxBufferedFrames),
                };
                _speakers[speaker] = s;
                Invoke(SpeakerAdded, speaker, s.Stream);
            }

            if (_decodeBuffer.Length < codec.FrameSamples) _decodeBuffer = new short[codec.FrameSamples];
            var pcm = new Span<short>(_decodeBuffer, 0, codec.FrameSamples);

            if (s.HasLast && s.LastSequence - VoiceStream.Unwrap(s.LastSequence, sequence) > _settings.MaxBufferedFrames)
            {
                // 순번이 크게 뒤로 갔으면 보내는 쪽이 새로 시작한 것으로 봅니다.
                s.HasLast = false;
            }
            if (s.HasLast)
            {
                long seq = VoiceStream.Unwrap(s.LastSequence, sequence);
                long gap = seq - s.LastSequence - 1;
                if (seq <= s.LastSequence)
                {
                    // 늦게 온 프레임: 아직 재생 전이면 버퍼가 받아 줍니다.
                }
                else if (gap > 0 && gap <= _settings.MaxConcealedFrames)
                {
                    for (long i = 1; i <= gap; i++)
                    {
                        int n = s.Decoder.DecodeMissing(pcm);
                        if (n > 0) s.Stream.Push((ushort)(s.LastSequence + i), pcm.Slice(0, n));
                    }
                }
            }

            int count;
            try
            {
                count = s.Decoder.Decode(payload, pcm);
            }
            catch (Exception ex)
            {
                P2PLog.Debug($"voice decode failed for {speaker}: {ex.Message}");
                count = -1;
            }
            if (count <= 0)
            {
                FramesDropped++;
                return;
            }
            long unwrapped = s.HasLast ? VoiceStream.Unwrap(s.LastSequence, sequence) : sequence;
            if (!s.HasLast || unwrapped > s.LastSequence) s.LastSequence = unwrapped;
            s.HasLast = true;
            s.LastFrameTime = _time.Now;
            if (s.Stream.Push(sequence, pcm.Slice(0, count))) FramesReceived++;
        }

        private void OnMemberLeft(PlayerRef player, LeaveReason reason)
        {
            _rates.Remove(player);
            RemoveSpeaker(player);
        }

        private void OnHostMigrated(PlayerRef oldHost, PlayerRef newHost, uint epoch)
        {
            // 새 호스트 아래에서는 순번이 이어지지 않을 수 있으니 스트림을 새로 시작합니다.
            if (epoch == _epoch) return;
            _epoch = epoch;
            _rates.Clear();
            RemoveAllSpeakers();
        }

        private void RemoveAllSpeakers()
        {
            _scratch.Clear();
            _scratch.AddRange(_speakers.Keys);
            foreach (var p in _scratch) RemoveSpeaker(p);
        }

        private void RemoveSpeaker(PlayerRef player)
        {
            if (!_speakers.TryGetValue(player, out var s)) return;
            _speakers.Remove(player);
            s.Stream.Reset();
            var handler = SpeakerRemoved;
            if (handler == null) return;
            try
            {
                handler(player);
            }
            catch (Exception ex)
            {
                P2PLog.Error($"VoiceChat.SpeakerRemoved handler threw: {ex}");
            }
        }

        private static void Invoke(Action<PlayerRef, VoiceStream> handler, PlayerRef player, VoiceStream stream)
        {
            if (handler == null) return;
            try
            {
                handler(player, stream);
            }
            catch (Exception ex)
            {
                P2PLog.Error($"VoiceChat.SpeakerAdded handler threw: {ex}");
            }
        }

        private void InvokeDropped(PlayerRef player)
        {
            try
            {
                FrameDropped?.Invoke(player);
            }
            catch (Exception ex)
            {
                P2PLog.Error($"VoiceChat.FrameDropped handler threw: {ex}");
            }
        }

        private bool TryCount(PlayerRef player)
        {
            double now = _time.Now;
            _rates.TryGetValue(player, out var w);
            if (now - w.Start >= 1.0 || w.Count == 0)
            {
                w.Start = now;
                w.Count = 0;
            }
            bool ok = w.Count < _settings.MaxFramesPerSecond;
            if (ok) w.Count++;
            _rates[player] = w;
            return ok;
        }

        private sealed class Speaker
        {
            public byte CodecId;
            public int SampleRate;
            public IVoiceDecoder Decoder;
            public VoiceStream Stream;
            public bool HasLast;
            public long LastSequence;
            public double LastFrameTime;
        }

        private struct RateWindow
        {
            public double Start;
            public int Count;
        }

        internal static byte[] Encode(uint epoch, PlayerRef origin, byte codecId, int sampleRate, ushort sequence, ReadOnlySpan<byte> payload)
        {
            var writer = BitWriter.Rent();
            try
            {
                new MessageHeader(MessageType.Voice, epoch).Write(writer);
                writer.WritePlayerRef(origin);
                writer.WriteByte(codecId);
                writer.WriteVarUInt((ulong)sampleRate);
                writer.WriteUInt16(sequence);
                writer.WriteBytesWithLength(payload, MaxPayloadBytes);
                return writer.ToArray();
            }
            finally
            {
                BitWriter.Return(writer);
            }
        }

        internal static bool TryDecode(ReadOnlyMemory<byte> data, out uint epoch, out PlayerRef origin, out byte codecId,
            out int sampleRate, out ushort sequence, out ReadOnlyMemory<byte> payload)
        {
            epoch = 0;
            origin = default;
            codecId = 0;
            sampleRate = 0;
            sequence = 0;
            payload = default;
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
                if (header.Type != MessageType.Voice) return false;
                epoch = header.Epoch;
                origin = reader.ReadPlayerRef();
                codecId = reader.ReadByte();
                sampleRate = reader.ReadVarUIntBounded(192000);
                sequence = reader.ReadUInt16();
                byte[] bytes = reader.ReadBytesWithLength(MaxPayloadBytes);
                if (codecId == 0 || sampleRate < 1000 || bytes == null || bytes.Length == 0) return false;
                payload = bytes;
                return true;
            }
            catch (ProtocolException)
            {
                return false;
            }
        }
    }
}
