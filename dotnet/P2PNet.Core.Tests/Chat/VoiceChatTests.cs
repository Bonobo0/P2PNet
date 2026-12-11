using P2PNet.Core.Tests.Infrastructure;

namespace P2PNet.Core.Tests.Chat;

/// <summary>음성 채팅: 코덱, 지터 버퍼, 호스트 경유 전달, origin 덮어쓰기, 속도 제한, 음소거.</summary>
public sealed class VoiceChatTests(InProcessServer server) : IClassFixture<InProcessServer>, IDisposable
{
    private readonly RoomFixture _room = new(server);
    private readonly List<VoiceChat> _voices = [];

    public void Dispose()
    {
        foreach (var v in _voices) v.Dispose();
        _room.Dispose();
    }

    private static short[] Sine(int samples, double hz, int rate, int offset = 0, double amplitude = 8000)
    {
        var pcm = new short[samples];
        for (int i = 0; i < samples; i++) pcm[i] = (short)(amplitude * Math.Sin(2 * Math.PI * hz * (i + offset) / rate));
        return pcm;
    }

    private VoiceChat Attach(RoomConnection connection, VoiceChatSettings? settings = null, ITimeSource? time = null)
    {
        var voice = new VoiceChat(connection, settings, time: time);
        _voices.Add(voice);
        return voice;
    }

    private async Task<(RoomConnection Host, RoomConnection A, RoomConnection B)> ThreePlayers(string prefix)
    {
        var (host, code) = await _room.HostRoom($"{prefix}-host-00000001");
        var a = await _room.JoinAs($"{prefix}-a-0000000001", code);
        var b = await _room.JoinAs($"{prefix}-b-0000000001", code);
        _room.WaitLinked(host, a);
        _room.WaitLinked(host, b);
        TestLoop.Until(() => a.Room.PlayerCount == 3 && b.Room.PlayerCount == 3 && host.Room.PlayerCount == 3, "members", _room.All);
        return (host, a, b);
    }

    // ---- 코덱 ----

    [Fact]
    public void ImaAdpcm_RoundTripsWithGoodQuality()
    {
        var codec = new ImaAdpcmCodec();
        Assert.Equal(320, codec.FrameSamples);
        Assert.Equal(164, codec.MaxEncodedBytes);
        var enc = codec.CreateEncoder();
        var dec = codec.CreateDecoder();
        var buffer = new byte[codec.MaxEncodedBytes];
        var output = new short[codec.FrameSamples];
        double signal = 0, noise = 0;
        for (int f = 0; f < 10; f++)
        {
            var pcm = Sine(320, 440, 16000, f * 320);
            int size = enc.Encode(pcm, buffer);
            Assert.Equal(164, size);
            Assert.Equal(320, dec.Decode(buffer.AsSpan(0, size), output));
            if (f == 0) continue; // 처음 프레임은 예측기가 따라잡는 중
            for (int i = 0; i < 320; i++)
            {
                signal += (double)pcm[i] * pcm[i];
                noise += (double)(pcm[i] - output[i]) * (pcm[i] - output[i]);
            }
        }
        double snr = 10 * Math.Log10(signal / noise);
        Assert.True(snr > 20, $"SNR {snr:F1} dB");
    }

    [Fact]
    public void ImaAdpcm_FramesDecodeIndependently()
    {
        var codec = new ImaAdpcmCodec();
        var enc = codec.CreateEncoder();
        var frames = new List<byte[]>();
        for (int f = 0; f < 5; f++)
        {
            var buffer = new byte[codec.MaxEncodedBytes];
            enc.Encode(Sine(320, 300, 16000, f * 320), buffer);
            frames.Add(buffer);
        }
        // 처음부터 이어서 디코딩한 결과와 중간부터 디코딩한 결과가 같아야 합니다(상태가 헤더에 있음).
        var full = codec.CreateDecoder();
        var a = new short[320];
        for (int f = 0; f < 4; f++) full.Decode(frames[f], a);
        var fresh = codec.CreateDecoder();
        var b = new short[320];
        fresh.Decode(frames[3], b);
        Assert.Equal(a, b);
    }

    [Fact]
    public void ImaAdpcm_RejectsBadInput()
    {
        var codec = new ImaAdpcmCodec(8000, 20);
        Assert.Equal(160, codec.FrameSamples);
        var dec = codec.CreateDecoder();
        Assert.Equal(-1, dec.Decode(new byte[10], new short[160]));
        var bad = new byte[codec.MaxEncodedBytes];
        bad[2] = 200; // 스텝 인덱스 범위 밖
        Assert.Equal(-1, dec.Decode(bad, new short[160]));
        Assert.Throws<ArgumentException>(() => new ImaAdpcmCodec(44100));
        Assert.Throws<ArgumentException>(() => new ImaAdpcmCodec(16000, 30));
        Assert.Throws<ArgumentException>(() => codec.CreateEncoder().Encode(new short[10], new byte[200]));
        var pcm = new short[160];
        Assert.Equal(160, dec.DecodeMissing(pcm));
    }

    // ---- 지터 버퍼 ----

    [Theory]
    [InlineData(100L, (ushort)101, 101L)]
    [InlineData(65535L, (ushort)0, 65536L)]
    [InlineData(65536L, (ushort)65535, 65535L)]
    [InlineData(70000L, (ushort)4463, 69999L)]
    public void Unwrap_HandlesWrapAround(long last, ushort seq, long expected) =>
        Assert.Equal(expected, VoiceStream.Unwrap(last, seq));

    [Fact]
    public void Stream_BuffersReordersAndPlays()
    {
        var stream = new VoiceStream(new PlayerRef(2), 16000, 4, targetFrames: 2, maxFrames: 10);
        var out4 = new float[4];
        Assert.False(stream.Read(out4, 16000));
        Assert.True(stream.Push(11, new short[] { 5, 6, 7, 8 }));
        Assert.False(stream.IsPlaying);
        Assert.True(stream.Push(10, new short[] { 1, 2, 3, 4 }));
        Assert.True(stream.IsPlaying);

        // 같은 샘플레이트면 순서대로 그대로 나오고, 다 쓰면 언더런으로 멈춥니다.
        var output = new float[9];
        Assert.True(stream.Read(output, 16000));
        var got = output.Select(f => (int)Math.Round(f * 32768)).ToArray();
        Assert.Equal(new[] { 1, 2, 3, 4, 5, 6, 7, 8, 0 }, got);
        Assert.False(stream.IsPlaying);
        Assert.Equal(1, stream.Underruns);

        // 이미 재생한 순번은 늦은 프레임으로 버립니다.
        Assert.False(stream.Push(10, new short[] { 9, 9, 9, 9 }));
        Assert.Equal(1, stream.LateFrames);

        // 순번이 크게 뒤로 가면(보내는 쪽 재시작) 새 스트림으로 받습니다.
        Assert.True(stream.Push(60000, new short[] { 1, 1, 1, 1 }));
    }

    [Fact]
    public void Stream_SkipsMissingFrame_AndDropsOverflow()
    {
        var stream = new VoiceStream(new PlayerRef(2), 8000, 2, targetFrames: 2, maxFrames: 3);
        stream.Push(0, new short[] { 100, 100 });
        stream.Push(2, new short[] { 300, 300 });
        var output = new float[7];
        stream.Read(output, 8000);
        var got = output.Select(f => (int)Math.Round(f * 32768)).ToArray();
        Assert.Equal(new[] { 100, 100, 0, 0, 300, 300, 0 }, got);

        var over = new VoiceStream(new PlayerRef(3), 8000, 2, targetFrames: 1, maxFrames: 3);
        for (ushort s = 0; s < 6; s++) over.Push(s, new short[] { 1, 1 });
        Assert.Equal(3, over.BufferedFrames);
        Assert.Equal(3, over.OverflowFrames);
    }

    [Fact]
    public void Stream_ResamplesToOutputRate()
    {
        var stream = new VoiceStream(new PlayerRef(2), 16000, 320, targetFrames: 1, maxFrames: 10);
        stream.Push(0, Sine(320, 440, 16000));
        var output = new float[960]; // 48 kHz 20 ms
        Assert.True(stream.Read(output, 48000));
        Assert.True(output.Max() > 0.2f);
        Assert.False(stream.IsPlaying); // 한 프레임을 다 쓰고 언더런
    }

    // ---- 네트워크 ----

    [Fact]
    public async Task ClientVoice_ReachesOthers_ThroughHost()
    {
        var (host, a, b) = await ThreePlayers("voice1");
        var hostVoice = Attach(host);
        var aVoice = Attach(a);
        var bVoice = Attach(b);
        var added = new List<PlayerRef>();
        bVoice.SpeakerAdded += (p, _) => added.Add(p);

        for (int f = 0; f < 5; f++) Assert.True(aVoice.SendFrame(Sine(320, 440, 16000, f * 320)));
        TestLoop.Until(() => bVoice.FramesReceived == 5 && hostVoice.FramesReceived == 5, "voice delivered", _room.All);

        Assert.Equal(new[] { a.LocalPlayer }, added);
        Assert.True(bVoice.IsSpeaking(a.LocalPlayer));
        Assert.True(bVoice.TryGetStream(a.LocalPlayer, out var stream));
        Assert.True(stream.IsPlaying);
        var output = new float[1600];
        Assert.True(stream.Read(output, 16000));
        Assert.True(output.Max() > 0.1f);
        Assert.False(aVoice.TryGetStream(a.LocalPlayer, out _)); // 자기 목소리는 받지 않습니다
        Assert.Equal(5, aVoice.FramesSent);

        Assert.True(hostVoice.SendFrame(Sine(320, 200, 16000)));
        TestLoop.Until(() => aVoice.FramesReceived == 1 && bVoice.TryGetStream(host.LocalPlayer, out _), "host voice", _room.All);
    }

    [Fact]
    public async Task Host_OverwritesOrigin_AndRateLimits()
    {
        var (host, a, b) = await ThreePlayers("voice2");
        var clock = new ManualTimeSource();
        var hostVoice = Attach(host, new VoiceChatSettings { MaxFramesPerSecond = 3 }, clock);
        var bVoice = Attach(b);
        var dropped = 0;
        hostVoice.FrameDropped += _ => dropped++;

        var codec = new ImaAdpcmCodec();
        var enc = codec.CreateEncoder();
        var payload = new byte[codec.MaxEncodedBytes];
        enc.Encode(Sine(320, 440, 16000), payload);
        for (ushort s = 0; s < 5; s++)
            a.Links.Send(host.LocalPlayer, VoiceChat.Encode(a.Control.Epoch, b.LocalPlayer, codec.Id, codec.SampleRate, s, payload), Delivery.ReliableOrdered);
        TestLoop.Until(() => hostVoice.FramesReceived + dropped == 5, "frames processed", _room.All);
        Assert.Equal(3, hostVoice.FramesReceived);
        Assert.Equal(2, dropped);
        TestLoop.Until(() => bVoice.FramesReceived == 3, "relayed", _room.All);
        Assert.Equal(new[] { a.LocalPlayer }, bVoice.Speakers);

        clock.Advance(1.0);
        a.Links.Send(host.LocalPlayer, VoiceChat.Encode(a.Control.Epoch, a.LocalPlayer, codec.Id, codec.SampleRate, 5, payload), Delivery.ReliableOrdered);
        TestLoop.Until(() => hostVoice.FramesReceived == 4, "window reset", _room.All);
    }

    [Fact]
    public async Task Mute_RemovesStream_UnknownCodecIsDropped_LeaveRemovesSpeaker()
    {
        var (host, a, b) = await ThreePlayers("voice3");
        var hostVoice = Attach(host);
        var aVoice = Attach(a);
        var bVoice = Attach(b);
        var removed = new List<PlayerRef>();
        bVoice.SpeakerRemoved += p => removed.Add(p);

        aVoice.SendFrame(new short[320]);
        TestLoop.Until(() => bVoice.TryGetStream(a.LocalPlayer, out _), "stream", _room.All);
        bVoice.Mute(a.LocalPlayer);
        Assert.Equal(new[] { a.LocalPlayer }, removed);
        aVoice.SendFrame(new short[320]);
        TestLoop.Until(() => hostVoice.FramesReceived == 2, "host got both", _room.All);
        TestLoop.For(TimeSpan.FromMilliseconds(100), _room.All);
        Assert.False(bVoice.TryGetStream(a.LocalPlayer, out _));

        // 모르는 코덱(200)은 버립니다.
        a.Links.Send(host.LocalPlayer, VoiceChat.Encode(a.Control.Epoch, a.LocalPlayer, 200, 16000, 9, new byte[10]), Delivery.ReliableOrdered);
        TestLoop.Until(() => hostVoice.FramesDropped == 1, "unknown codec dropped", _room.All);

        bVoice.Unmute(a.LocalPlayer);
        aVoice.SendFrame(new short[320]);
        TestLoop.Until(() => bVoice.TryGetStream(a.LocalPlayer, out _), "stream again", _room.All);
        a.Leave();
        TestLoop.Until(() => !bVoice.TryGetStream(a.LocalPlayer, out _), "speaker removed on leave", _room.All);
    }

    [Fact]
    public void SendFrame_ChecksStateAndSize()
    {
        var conn = _room.NewConnection();
        using var voice = new VoiceChat(conn);
        Assert.False(voice.SendFrame(new short[320]));
        Assert.Throws<ArgumentException>(() => voice.SendFrame(new short[100]));
        Assert.Throws<ArgumentException>(() => new VoiceChatSettings { JitterFrames = 0 }.Validate());
        Assert.Throws<ArgumentException>(() => voice.RegisterCodec(new ZeroIdCodec()));
    }

    [Fact]
    public void Packet_RoundTrips()
    {
        byte[] packet = VoiceChat.Encode(3, new PlayerRef(5), 1, 16000, 65535, new byte[] { 1, 2, 3 });
        Assert.Equal((byte)MessageType.Voice, packet[0]);
        Assert.True(VoiceChat.TryDecode(packet, out uint epoch, out var origin, out byte codec, out int rate, out ushort seq, out var payload));
        Assert.Equal((3u, new PlayerRef(5), (byte)1, 16000, (ushort)65535), (epoch, origin, codec, rate, seq));
        Assert.Equal(new byte[] { 1, 2, 3 }, payload.ToArray());
        Assert.False(VoiceChat.TryDecode(VoiceChat.Encode(3, new PlayerRef(5), 1, 16000, 1, ReadOnlySpan<byte>.Empty), out _, out _, out _, out _, out _, out _));
    }

    private sealed class ZeroIdCodec : IVoiceCodec
    {
        public byte Id => 0;
        public int SampleRate => 16000;
        public int FrameSamples => 320;
        public int MaxEncodedBytes => 10;
        public IVoiceEncoder CreateEncoder() => throw new NotSupportedException();
        public IVoiceDecoder CreateDecoder() => throw new NotSupportedException();
    }
}

public sealed class VoiceResamplerTests
{
    [Fact]
    public void SameRate_CopiesInput()
    {
        var r = new VoiceResampler(16000, 16000);
        var output = new float[4];
        Assert.Equal(3, r.Process(new float[] { 1, 2, 3 }, output));
        Assert.Equal(new float[] { 1, 2, 3, 0 }, output);
    }

    [Fact]
    public void Downsample_ChunkedEqualsWhole()
    {
        var input = Enumerable.Range(0, 480).Select(i => (float)Math.Sin(i * 0.05)).ToArray();
        var whole = new VoiceResampler(48000, 16000);
        var a = new float[whole.MaxOutput(480)];
        int na = whole.Process(input, a);
        Assert.InRange(na, 159, 161);

        var chunked = new VoiceResampler(48000, 16000);
        var b = new List<float>();
        var buf = new float[200];
        foreach (var chunk in input.Chunk(37))
        {
            int n = chunked.Process(chunk, buf);
            b.AddRange(buf.Take(n));
        }
        Assert.Equal(a.Take(na), b);
        Assert.Equal(input[3], a[1], 5); // 48k → 16k는 세 샘플마다 하나
    }

    [Fact]
    public void Upsample_Interpolates()
    {
        var r = new VoiceResampler(8000, 16000);
        var output = new float[r.MaxOutput(3)];
        int n = r.Process(new float[] { 0, 1, 0 }, output);
        // 마지막 샘플 자리는 다음 조각이 와야 보간할 수 있어 다음 호출에서 나옵니다.
        Assert.Equal(new float[] { 0, 0.5f, 1, 0.5f }, output.Take(n));
        n = r.Process(new float[] { 1 }, output);
        Assert.Equal(new float[] { 0, 0.5f }, output.Take(n));
    }
}
