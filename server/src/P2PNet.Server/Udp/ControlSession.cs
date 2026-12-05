using System.Diagnostics;
using LiteNetLib;
using P2PNet.Server.Rooms;

namespace P2PNet.Server.Udp;

/// <summary>제어 연결 하나의 상태. NetPeer.Tag에 붙여 둡니다.</summary>
public sealed class ControlSession
{
    public ControlSession(NetPeer peer, Room room, PlayerRef player, UdpOptions options)
    {
        Peer = peer;
        Room = room;
        Player = player;
        long now = Stopwatch.GetTimestamp();
        ControlBudget = new TokenBucket(options.ControlMessagesPerSecond, options.ControlMessagesPerSecond * 2, now);
        RelayBytes = new TokenBucket(options.RelayBytesPerSecondPerPeer, options.RelayBytesPerSecondPerPeer, now);
        RelayPackets = new TokenBucket(options.RelayPacketsPerSecondPerPeer, options.RelayPacketsPerSecondPerPeer, now);
    }

    /// <summary>Relay 대역폭 제한 (바이트/패킷).</summary>
    public TokenBucket RelayBytes { get; }
    public TokenBucket RelayPackets { get; }

    public long RelayDropped { get; set; }

    public NetPeer Peer { get; }
    public Room Room { get; }
    public PlayerRef Player { get; }

    /// <summary>제어 메시지 rate limit.</summary>
    public TokenBucket ControlBudget { get; }

    /// <summary>서버가 먼저 이탈 처리를 끝낸 연결(Leave/Kick/Replaced). 이후 disconnect 이벤트는 무시합니다.</summary>
    public bool Detached { get; set; }

    public int DroppedControlMessages { get; set; }
}
