namespace P2PNet.Core.Tests.Protocol;

public class ControlMessageTests
{
    private static T RoundTrip<T>(T message, uint epoch = 7) where T : IControlMessage
    {
        byte[] bytes = ControlCodec.Encode(message, epoch);
        Assert.True(ControlCodec.TryDecode(bytes, 0, bytes.Length, out var header, out var decoded));
        Assert.Equal(message.Type, header.Type);
        Assert.Equal(epoch, header.Epoch);
        return Assert.IsType<T>(decoded);
    }

    private static MemberInfo Member(int id, LinkType link = LinkType.Relay) => new()
    {
        Player = new PlayerRef(id),
        AccountId = $"acc-{id}",
        DisplayName = $"플레이어{id}",
        Link = link,
    };

    [Fact]
    public void RoomState_RoundTrip()
    {
        var msg = new RoomStateMessage
        {
            RoomId = "room-1",
            Code = "ABC234",
            Name = "파티룸",
            MaxPlayers = 8,
            IsOpen = true,
            IsVisible = false,
            HasPassword = true,
            Metadata = new() { ["mode"] = "race", ["map"] = "beach" },
            Host = new PlayerRef(1),
            LocalPlayer = new PlayerRef(2),
            Members = { Member(1, LinkType.None), Member(2, LinkType.DirectExternal) },
        };
        var read = RoundTrip(msg);
        Assert.Equal("room-1", read.RoomId);
        Assert.Equal("ABC234", read.Code);
        Assert.Equal("파티룸", read.Name);
        Assert.Equal(8, read.MaxPlayers);
        Assert.True(read.IsOpen);
        Assert.False(read.IsVisible);
        Assert.True(read.HasPassword);
        Assert.Equal("beach", read.Metadata["map"]);
        Assert.Equal(new PlayerRef(1), read.Host);
        Assert.Equal(new PlayerRef(2), read.LocalPlayer);
        Assert.Equal(2, read.Members.Count);
        Assert.Equal("플레이어2", read.Members[1].DisplayName);
        Assert.Equal(LinkType.DirectExternal, read.Members[1].Link);
    }

    [Fact]
    public void SmallMessages_RoundTrip()
    {
        Assert.Equal(new PlayerRef(3), RoundTrip(new MemberJoinedMessage { Member = Member(3) }).Member.Player);

        var left = RoundTrip(new MemberLeftMessage { Player = new PlayerRef(4), Reason = LeaveReason.Kicked });
        Assert.Equal(LeaveReason.Kicked, left.Reason);

        var props = RoundTrip(new RoomPropertiesMessage { IsOpen = false, Metadata = new() { ["round"] = "3" } });
        Assert.False(props.IsOpen);
        Assert.Null(props.IsVisible);
        Assert.Equal("3", props.Metadata["round"]);

        var changed = RoundTrip(new RoomPropertiesMessage { MessageKind = MessageType.RoomPropertiesChanged, IsVisible = true });
        Assert.Equal(MessageType.RoomPropertiesChanged, changed.Type);
        Assert.True(changed.IsVisible);
        Assert.Null(changed.Metadata);

        var expect = RoundTrip(new ExpectPeerMessage { Peer = new PlayerRef(5), Token = "tok" });
        Assert.Equal("tok", expect.Token);

        var connect = RoundTrip(new ConnectToHostMessage { Host = new PlayerRef(1), Token = "tok2" });
        Assert.Equal(new PlayerRef(1), connect.Host);

        var report = RoundTrip(new LinkReportMessage { Remote = new PlayerRef(1), Link = LinkType.DirectInternal, RttMs = 42 });
        Assert.Equal(42, report.RttMs);

        var link = RoundTrip(new PeerLinkStateMessage { Peer = new PlayerRef(2), Link = LinkType.Relay });
        Assert.Equal(LinkType.Relay, link.Link);

        var migration = RoundTrip(new HostMigrationMessage { NewHost = new PlayerRef(2), OldHost = new PlayerRef(1) }, epoch: 3);
        Assert.Equal(new PlayerRef(2), migration.NewHost);

        var error = RoundTrip(new ServerErrorMessage { Code = ServerErrorCode.NotHost, RequestType = MessageType.KickPlayer, Message = "only host" });
        Assert.Equal(ServerErrorCode.NotHost, error.Code);
        Assert.Equal(MessageType.KickPlayer, error.RequestType);

        Assert.Equal(new PlayerRef(6), RoundTrip(new KickPlayerMessage { Target = new PlayerRef(6) }).Target);
        RoundTrip(new LeaveRoomMessage());
    }

    [Fact]
    public void ConnectData_RoundTrip()
    {
        var bytes = ConnectData.Peer("punch-token", 4, new PlayerRef(9)).ToArray();
        Assert.True(ConnectData.TryRead(bytes, 0, bytes.Length, out var data));
        Assert.Equal(ConnectKind.Peer, data.Kind);
        Assert.Equal("punch-token", data.Token);
        Assert.Equal(4u, data.Epoch);
        Assert.Equal(new PlayerRef(9), data.Player);
        Assert.Equal(ProtocolInfo.Version, data.ProtocolVersion);

        Assert.False(ConnectData.TryRead(new byte[] { 1, 99 }, 0, 2, out _));
        Assert.False(ConnectData.TryRead(ConnectData.Control("").ToArray(), 0, 4, out _));
    }

    [Fact]
    public void RelayHeader_IsByteAligned()
    {
        var w = new BitWriter();
        new RelayHeader { Peer = new PlayerRef(300), Delivery = Delivery.ReliableOrdered }.Write(w);
        w.WriteBytes(new byte[] { 0xAA, 0xBB });
        var bytes = w.ToArray();
        var r = new BitReader(bytes);
        var header = RelayHeader.Read(r);
        Assert.Equal(new PlayerRef(300), header.Peer);
        Assert.Equal(Delivery.ReliableOrdered, header.Delivery);
        Assert.Equal(new byte[] { 0xAA, 0xBB }, r.RemainingAlignedSpan().ToArray());
    }

    [Fact]
    public void Metadata_Validation()
    {
        Assert.Null(RoomMetadata.Validate(new Dictionary<string, string> { ["a"] = "b" }));
        Assert.NotNull(RoomMetadata.Validate(new Dictionary<string, string> { [""] = "b" }));
        var big = Enumerable.Range(0, 5).ToDictionary(i => $"k{i}", _ => new string('x', 250));
        Assert.Contains("1024", RoomMetadata.Validate(big));
        var many = Enumerable.Range(0, 17).ToDictionary(i => $"k{i}", _ => "v");
        Assert.NotNull(RoomMetadata.Validate(many));
    }

    [Fact]
    public void TruncatedMessages_AreRejected()
    {
        var msg = new RoomStateMessage { RoomId = "r", Code = "C", Name = "n", MaxPlayers = 4, Host = new PlayerRef(1), LocalPlayer = new PlayerRef(1), Members = { Member(1) } };
        var bytes = ControlCodec.Encode(msg, 1);
        for (int len = 0; len < bytes.Length; len++)
            Assert.False(ControlCodec.TryDecode(bytes, 0, len, out _, out _), $"length {len} should be rejected");
    }

    [Fact]
    public void RandomBytes_NeverThrow()
    {
        var rng = new Random(42);
        var buffer = new byte[256];
        int decoded = 0;
        for (int i = 0; i < 20000; i++)
        {
            int len = rng.Next(0, buffer.Length);
            rng.NextBytes(buffer);
            buffer[0] = (byte)rng.Next(0, 30); // 제어 메시지 타입 대역을 집중적으로 시험
            if (ControlCodec.TryDecode(buffer, 0, len, out _, out _)) decoded++;
            ConnectData.TryRead(buffer, 0, len, out _);
        }
        Assert.True(decoded >= 0);
    }
}
