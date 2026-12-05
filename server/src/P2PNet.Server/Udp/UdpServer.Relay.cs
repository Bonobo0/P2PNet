using LiteNetLib;
using P2PNet.Server.Rooms;

namespace P2PNet.Server.Udp;

/// <summary>
/// Relay: 펀칭에 실패한 호스트 ↔ 클라이언트 게임 데이터를 서버가 전달합니다.
/// 같은 룸 안에서 호스트 ↔ 클라이언트 방향만 허용하고(클라이언트끼리는 금지), 피어/룸별 대역폭을 제한합니다.
/// payload는 해석하지 않고, 헤더의 peer를 출발지로 바꿔 같은 delivery로 보냅니다.
/// </summary>
public sealed partial class UdpServer
{
    /// <summary>Relay 헤더(타입 1 + epoch varint 최대 5 + PlayerRef 최대 3 + delivery 1) 여유를 둔 최대 패킷 크기.</summary>
    private const int MaxRelayPacketBytes = ProtocolLimits.MaxGamePacketBytes + 16;

    private void HandleRelay(ControlSession session, byte[] data, int offset, int length, DeliveryMethod method)
    {
        if (length > MaxRelayPacketBytes)
        {
            Interlocked.Increment(ref Stats.RelayDroppedInvalid);
            return;
        }

        RelayHeader relay;
        int payloadOffset;
        try
        {
            var reader = new BitReader(data, offset, length);
            var header = MessageHeader.Read(reader);
            if (header.Type != MessageType.RelayData) throw new ProtocolException("not relay data");
            relay = RelayHeader.Read(reader);
            payloadOffset = offset + reader.BitPosition / 8;
        }
        catch (ProtocolException)
        {
            Interlocked.Increment(ref Stats.RelayDroppedInvalid);
            return;
        }
        int payloadLength = offset + length - payloadOffset;

        var room = session.Room;
        NetPeer? target;
        uint epoch;
        lock (room.Sync)
        {
            if (session.Detached || room.Removed) return;
            target = ResolveRelayTargetLocked(room, session.Player, relay.Peer);
            epoch = room.Epoch;
        }
        if (target is null)
        {
            Interlocked.Increment(ref Stats.RelayDroppedInvalid);
            return;
        }

        long now = Now;
        room.RelayBudget ??= new TokenBucket(_options.RelayBytesPerSecondPerRoom, _options.RelayBytesPerSecondPerRoom, now);
        bool reliable = method != DeliveryMethod.Unreliable && method != DeliveryMethod.Sequenced;
        if (!session.RelayPackets.TryConsume(1, now) || !session.RelayBytes.TryConsume(length, now) || !room.RelayBudget.TryConsume(length, now))
        {
            // reliable 패킷은 hop-by-hop이라 여기서 버리면 유실됩니다. 초과 트래픽은 발신자의 버그나 남용으로 보고 그대로 버립니다.
            session.RelayDropped++;
            Interlocked.Increment(ref Stats.RelayDroppedRateLimited);
            if (reliable && session.RelayDropped % 100 == 1)
                _logger.LogWarning("Room {RoomId}: relay rate limit exceeded by {Player} (reliable traffic dropped)", room.Id, session.Player);
            return;
        }

        var writer = BitWriter.Rent();
        try
        {
            new MessageHeader(MessageType.RelayData, epoch).Write(writer);
            new RelayHeader { Peer = session.Player, Delivery = relay.Delivery }.Write(writer);
            writer.WriteBytes(new ReadOnlySpan<byte>(data, payloadOffset, payloadLength));
            target.Send(writer.AsSpan(), NetChannels.Game, ToDeliveryMethod(relay.Delivery));
        }
        finally
        {
            BitWriter.Return(writer);
        }
        Interlocked.Increment(ref Stats.RelayedPackets);
        Interlocked.Add(ref Stats.RelayedBytes, payloadLength);
    }

    /// <summary>호스트 → 클라이언트, 클라이언트 → 호스트만 허용합니다. 허용되지 않으면 null.</summary>
    private static NetPeer? ResolveRelayTargetLocked(Room room, PlayerRef source, PlayerRef target)
    {
        if (source == target) return null;
        bool sourceIsHost = source == room.Host;
        bool targetIsHost = target == room.Host;
        if (sourceIsHost == targetIsHost) return null; // 클라이언트 ↔ 클라이언트(또는 호스트 자신) 금지
        var member = room.FindMember(target);
        var peer = member?.Peer;
        return peer is not null && peer.ConnectionState == ConnectionState.Connected ? peer : null;
    }

    private static DeliveryMethod ToDeliveryMethod(Delivery delivery) => delivery switch
    {
        Delivery.Unreliable => DeliveryMethod.Unreliable,
        Delivery.ReliableUnordered => DeliveryMethod.ReliableUnordered,
        Delivery.Sequenced => DeliveryMethod.Sequenced,
        Delivery.ReliableSequenced => DeliveryMethod.ReliableSequenced,
        _ => DeliveryMethod.ReliableOrdered,
    };
}
