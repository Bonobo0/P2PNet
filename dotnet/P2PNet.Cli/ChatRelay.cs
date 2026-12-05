namespace P2PNet.Cli;

/// <summary>
/// CLI 채팅. Star 토폴로지를 그대로 씁니다: 클라이언트 → 호스트, 호스트 → 나머지 클라이언트로 전달.
/// 메시지: Header(Custom, epoch) + u8 kind(1=chat) + PlayerRef origin + string text.
/// </summary>
public sealed class ChatRelay
{
    private const byte ChatKind = 1;
    private const int MaxTextBytes = 256;
    private readonly RoomConnection _connection;

    public ChatRelay(RoomConnection connection)
    {
        _connection = connection;
        connection.Links.Received += OnReceived;
        connection.Links.LinkChanged += (remote, link) =>
        {
            if (link != null) Console.WriteLine($"[link] {remote}: {link.Type} (rtt ~{link.RttMs}ms)");
        };
    }

    public void Say(string text)
    {
        var room = _connection.Room;
        if (room == null) return;
        byte[] packet = Encode(room.Epoch, room.LocalPlayer, text);
        if (room.IsHost)
        {
            Print(room.LocalPlayer, text);
            _connection.Links.Broadcast(packet, Delivery.ReliableOrdered);
        }
        else if (_connection.Links.Send(room.Host, packet, Delivery.ReliableOrdered))
        {
            Print(room.LocalPlayer, text);
        }
        else
        {
            Console.WriteLine("[chat] no link to host yet");
        }
    }

    private void OnReceived(PlayerRef from, ReadOnlyMemory<byte> data, Delivery delivery)
    {
        var room = _connection.Room;
        if (room == null || !TryDecode(data, out uint epoch, out var origin, out string text) || epoch != room.Epoch) return;
        if (room.IsHost)
        {
            // 클라이언트가 주장하는 origin은 믿지 않고 실제 보낸 플레이어로 바꿔 전달합니다.
            Print(from, text);
            _connection.Links.Broadcast(Encode(room.Epoch, from, text), Delivery.ReliableOrdered, except: from);
        }
        else if (from == room.Host)
        {
            Print(origin, text);
        }
    }

    private void Print(PlayerRef origin, string text)
    {
        string name = _connection.Room != null && _connection.Room.TryGetMember(origin, out var m) ? m.DisplayName : origin.ToString();
        Console.WriteLine($"<{name}> {text}");
    }

    private static byte[] Encode(uint epoch, PlayerRef origin, string text)
    {
        var writer = new BitWriter();
        new MessageHeader(MessageType.Custom, epoch).Write(writer);
        writer.WriteByte(ChatKind);
        writer.WritePlayerRef(origin);
        writer.WriteString(Truncate(text), MaxTextBytes);
        return writer.ToArray();
    }

    private static bool TryDecode(ReadOnlyMemory<byte> data, out uint epoch, out PlayerRef origin, out string text)
    {
        epoch = 0;
        origin = default;
        text = "";
        try
        {
            var bytes = data.ToArray();
            var reader = new BitReader(bytes);
            var header = MessageHeader.Read(reader);
            if (header.Type != MessageType.Custom || reader.ReadByte() != ChatKind) return false;
            epoch = header.Epoch;
            origin = reader.ReadPlayerRef();
            text = reader.ReadString(MaxTextBytes) ?? "";
            return true;
        }
        catch (ProtocolException)
        {
            return false;
        }
    }

    private static string Truncate(string text)
    {
        while (System.Text.Encoding.UTF8.GetByteCount(text) > MaxTextBytes) text = text[..^1];
        return text;
    }
}
