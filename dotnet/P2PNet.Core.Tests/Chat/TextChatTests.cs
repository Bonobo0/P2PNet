using P2PNet.Core.Tests.Infrastructure;

namespace P2PNet.Core.Tests.Chat;

/// <summary>텍스트 채팅: 호스트 경유 전달, origin 덮어쓰기, 귓속말, 속도 제한, 음소거, 문자열 정리.</summary>
public sealed class TextChatTests(InProcessServer server) : IClassFixture<InProcessServer>, IDisposable
{
    private readonly RoomFixture _room = new(server);
    private readonly List<TextChat> _chats = [];

    public void Dispose()
    {
        foreach (var c in _chats) c.Dispose();
        _room.Dispose();
    }

    private (TextChat Chat, List<TextChatMessage> Got) Attach(RoomConnection connection, TextChatSettings? settings = null, ITimeSource? time = null)
    {
        var chat = new TextChat(connection, settings, time);
        var got = new List<TextChatMessage>();
        chat.MessageReceived += m => got.Add(m);
        _chats.Add(chat);
        return (chat, got);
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

    [Fact]
    public async Task ClientMessage_ReachesEveryone_ThroughHost()
    {
        var (host, a, b) = await ThreePlayers("chat1");
        var (hostChat, hostGot) = Attach(host);
        var (aChat, aGot) = Attach(a);
        var (_, bGot) = Attach(b);

        Assert.Equal(ChatSendResult.Sent, aChat.Send("  안녕\n하세요  "));
        TestLoop.Until(() => hostGot.Count == 1 && bGot.Count == 1, "chat delivered", _room.All);

        Assert.Single(aGot);
        Assert.True(aGot[0].IsLocal);
        foreach (var m in new[] { hostGot[0], bGot[0] })
        {
            Assert.Equal(a.LocalPlayer, m.Sender);
            Assert.Equal("안녕 하세요", m.Text);
            Assert.False(m.IsLocal);
            Assert.False(m.IsWhisper);
            Assert.Equal("chat1-a-0000000001", m.SenderName);
        }

        Assert.Equal(ChatSendResult.Sent, hostChat.Send("from host"));
        TestLoop.Until(() => aGot.Count == 2 && bGot.Count == 2, "host chat delivered", _room.All);
        Assert.Equal(host.LocalPlayer, bGot[1].Sender);
        Assert.Equal(2, hostGot.Count); // 로컬 에코
    }

    [Fact]
    public async Task Host_OverwritesSpoofedOrigin()
    {
        var (host, a, b) = await ThreePlayers("chat2");
        var (_, hostGot) = Attach(host);
        var (_, bGot) = Attach(b);
        Attach(a);

        // A가 B인 척 보낸 패킷
        a.Links.Send(host.LocalPlayer, TextChat.Encode(a.Control.Epoch, b.LocalPlayer, PlayerRef.None, "spoof"), Delivery.ReliableOrdered);
        TestLoop.Until(() => hostGot.Count == 1 && bGot.Count == 1, "spoof relayed", _room.All);
        Assert.Equal(a.LocalPlayer, hostGot[0].Sender);
        Assert.Equal(a.LocalPlayer, bGot[0].Sender);
    }

    [Fact]
    public async Task Whisper_GoesOnlyToTarget()
    {
        var (host, a, b) = await ThreePlayers("chat3");
        var (hostChat, hostGot) = Attach(host);
        var (aChat, aGot) = Attach(a);
        var (_, bGot) = Attach(b);

        Assert.Equal(ChatSendResult.Sent, aChat.Send("psst", b.LocalPlayer));
        TestLoop.Until(() => bGot.Count == 1, "whisper delivered", _room.All);
        TestLoop.For(TimeSpan.FromMilliseconds(200), _room.All);
        Assert.Empty(hostGot);
        Assert.True(bGot[0].IsWhisper);
        Assert.Equal(b.LocalPlayer, bGot[0].Target);
        Assert.Equal(a.LocalPlayer, bGot[0].Sender);
        Assert.True(aGot[0].IsWhisper);

        Assert.Equal(ChatSendResult.Sent, aChat.Send("to host", host.LocalPlayer));
        Assert.Equal(ChatSendResult.Sent, hostChat.Send("to a", a.LocalPlayer));
        TestLoop.Until(() => hostGot.Count == 2 && aGot.Count == 3, "whispers with host", _room.All);
        Assert.Contains(hostGot, m => m.Text == "to host" && m.Sender == a.LocalPlayer && !m.IsLocal);
        TestLoop.For(TimeSpan.FromMilliseconds(200), _room.All);
        Assert.Single(bGot);

        Assert.Equal(ChatSendResult.UnknownTarget, aChat.Send("nobody", new PlayerRef(999)));
    }

    [Fact]
    public async Task Host_RateLimitsEachSender()
    {
        var (host, a, b) = await ThreePlayers("chat4");
        var clock = new ManualTimeSource();
        var (_, hostGot) = Attach(host, new TextChatSettings { BurstMessages = 2, MessagesPerSecond = 1 }, clock);
        var dropped = new List<PlayerRef>();
        _chats[0].MessageDropped += p => dropped.Add(p);
        Attach(b);

        // 로컬 제한을 건너뛰도록 직접 보냅니다.
        for (int i = 0; i < 4; i++)
            a.Links.Send(host.LocalPlayer, TextChat.Encode(a.Control.Epoch, a.LocalPlayer, PlayerRef.None, $"m{i}"), Delivery.ReliableOrdered);
        TestLoop.Until(() => hostGot.Count + dropped.Count == 4, "burst processed", _room.All);
        Assert.Equal(new[] { "m0", "m1" }, hostGot.Select(m => m.Text));
        Assert.Equal(2, dropped.Count);

        clock.Advance(1.0);
        a.Links.Send(host.LocalPlayer, TextChat.Encode(a.Control.Epoch, a.LocalPlayer, PlayerRef.None, "later"), Delivery.ReliableOrdered);
        TestLoop.Until(() => hostGot.Count == 3, "refilled", _room.All);
    }

    [Fact]
    public async Task LocalSend_IsRateLimited_AndStaleEpochIsDropped()
    {
        var (host, a, _) = await ThreePlayers("chat5");
        var clock = new ManualTimeSource();
        var (hostChat, hostGot) = Attach(host);
        var (aChat, _) = Attach(a, new TextChatSettings { BurstMessages = 1, MessagesPerSecond = 0.5 }, clock);

        Assert.Equal(ChatSendResult.Sent, aChat.Send("one"));
        Assert.Equal(ChatSendResult.RateLimited, aChat.Send("two"));
        Assert.Equal(ChatSendResult.Empty, aChat.Send(" \t\n "));
        clock.Advance(2);
        Assert.Equal(ChatSendResult.Sent, aChat.Send("three"));
        TestLoop.Until(() => hostGot.Count == 2, "two delivered", _room.All);

        a.Links.Send(host.LocalPlayer, TextChat.Encode(a.Control.Epoch + 1, a.LocalPlayer, PlayerRef.None, "stale"), Delivery.ReliableOrdered);
        TestLoop.Until(() => hostChat.DroppedCount == 1, "stale dropped", _room.All);
        Assert.Equal(2, hostGot.Count);
    }

    [Fact]
    public async Task Mute_HidesSenderLocally_ButHostStillRelays()
    {
        var (host, a, b) = await ThreePlayers("chat6");
        var (hostChat, hostGot) = Attach(host);
        var (aChat, _) = Attach(a);
        var (_, bGot) = Attach(b);

        hostChat.Mute(a.LocalPlayer);
        Assert.True(hostChat.IsMuted(a.LocalPlayer));
        aChat.Send("hello");
        TestLoop.Until(() => bGot.Count == 1, "relayed", _room.All);
        Assert.Empty(hostGot);

        hostChat.Unmute(a.LocalPlayer);
        aChat.Send("again");
        TestLoop.Until(() => hostGot.Count == 1, "unmuted", _room.All);
    }

    [Fact]
    public void NotInRoom_ReturnsNotInRoom()
    {
        var conn = _room.NewConnection();
        using var chat = new TextChat(conn);
        Assert.Equal(ChatSendResult.NotInRoom, chat.Send("hi"));
    }

    [Theory]
    [InlineData("a\u0000b\u0007c", "a b c")]
    [InlineData("  trim  ", "trim")]
    [InlineData("", "")]
    public void Sanitize_ReplacesControlCharacters(string input, string expected) =>
        Assert.Equal(expected, TextChat.Sanitize(input));

    [Fact]
    public void Sanitize_TruncatesWithoutSplittingCharacters()
    {
        Assert.Equal("가나", TextChat.Sanitize("가나다", 8)); // 한 글자 3바이트
        Assert.Equal("a", TextChat.Sanitize("a😀", 4)); // 이모지 4바이트는 통째로 빠집니다
        Assert.Equal("a😀", TextChat.Sanitize("a😀b", 5));
        Assert.Equal("ab", TextChat.Sanitize("a\uD800b")); // 짝 없는 서로게이트
        string big = new('x', 400);
        Assert.Equal(TextChat.MaxTextBytes, TextChat.Sanitize(big).Length);
    }

    [Fact]
    public void Settings_AreValidated()
    {
        Assert.Throws<ArgumentException>(() => new TextChatSettings { MaxTextBytes = 0 }.Validate());
        Assert.Throws<ArgumentException>(() => new TextChatSettings { MaxTextBytes = 300 }.Validate());
        Assert.Throws<ArgumentException>(() => new TextChatSettings { MessagesPerSecond = 0 }.Validate());
        new TextChatSettings().Validate();
    }

    [Fact]
    public void Codec_RoundTrips()
    {
        byte[] packet = TextChat.Encode(7, new PlayerRef(3), new PlayerRef(4), "héllo");
        Assert.Equal((byte)MessageType.TextChat, packet[0]);
        Assert.True(TextChat.TryDecode(packet, out uint epoch, out var origin, out var target, out string text));
        Assert.Equal(7u, epoch);
        Assert.Equal(new PlayerRef(3), origin);
        Assert.Equal(new PlayerRef(4), target);
        Assert.Equal("héllo", text);
        Assert.False(TextChat.TryDecode(packet.AsMemory(0, 3), out _, out _, out _, out _));
    }
}
