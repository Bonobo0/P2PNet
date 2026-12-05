using System.Diagnostics;
using System.Net;
using LiteNetLib;
using P2PNet.Server.Rooms;

namespace P2PNet.Server.Udp;

/// <summary>
/// 게임 링크 협상(NAT 홀펀칭 중개).
/// 1. 새 멤버(또는 마이그레이션 후 모든 멤버)마다 1회용 펀칭 token을 발급해 호스트에게 ExpectPeer, 클라이언트에게 ConnectToHost를 보냅니다.
/// 2. 양쪽이 같은 token으로 NatIntroduceRequest를 보내면, 요청이 온 외부 주소를 제어 연결 주소와 대조해 누가 보냈는지 확인합니다
///    (홀펀칭은 제어 연결과 같은 소켓을 쓰므로 NAT 매핑도 같습니다).
/// 3. 양쪽 주소가 모이면 NatIntroduce로 서로의 내부/외부 주소를 알려줍니다. 재시도 요청마다 다시 소개하되 횟수는 제한합니다.
/// 모든 상태는 UDP 폴링 스레드에서만 다룹니다.
/// </summary>
public sealed partial class UdpServer : INatPunchListener
{
    /// <summary>펀칭 token 수명. 이 시간 안에 NAT introduce와 직접 연결을 끝내야 합니다.</summary>
    public static readonly TimeSpan PunchTokenLifetime = TimeSpan.FromSeconds(10);

    /// <summary>token 하나로 NatIntroduce를 보내는 최대 횟수 (재시도 폭주 방지).</summary>
    private const int MaxIntroductionsPerToken = 12;

    private readonly Dictionary<string, PunchTicket> _punchTickets = new(StringComparer.Ordinal);
    private long _nextPunchPurge;

    private sealed class PunchTicket(string token, Room room, PlayerRef host, PlayerRef client, long expiresAt)
    {
        public string Token { get; } = token;
        public Room Room { get; } = room;
        public PlayerRef Host { get; } = host;
        public PlayerRef Client { get; } = client;
        public long ExpiresAt { get; } = expiresAt;
        public IPEndPoint? HostInternal, HostExternal, ClientInternal, ClientExternal;
        public int Introductions;
    }

    private void InitPunch() => _net.NatPunchModule.Init(this);

    private void TickPunch()
    {
        long now = Now;
        if (now < _nextPunchPurge) return;
        _nextPunchPurge = now + Stopwatch.Frequency;
        List<string>? expired = null;
        foreach (var pair in _punchTickets)
            if (pair.Value.ExpiresAt <= now) (expired ??= []).Add(pair.Key);
        if (expired != null)
            foreach (var token in expired) _punchTickets.Remove(token);
    }

    private void OnMemberJoinedLocked(Room room, RoomMember member)
    {
        if (member.Player != room.Host) IssuePunchLocked(room, member);
    }

    private void OnMemberLeftLocked(Room room, RoomMember member)
    {
        List<string>? stale = null;
        foreach (var pair in _punchTickets)
            if (pair.Value.Room == room && (pair.Value.Client == member.Player || pair.Value.Host == member.Player))
                (stale ??= []).Add(pair.Key);
        if (stale != null)
            foreach (var token in stale) _punchTickets.Remove(token);
    }

    private void OnHostChangedLocked(Room room)
    {
        foreach (var member in room.Members)
            if (member.Player != room.Host) IssuePunchLocked(room, member);
    }

    private void IssuePunchLocked(Room room, RoomMember client)
    {
        var host = room.FindMember(room.Host);
        if (host?.Peer is null || client.Peer is null) return;
        string token = RoomSecurity.NewToken(16);
        _punchTickets[token] = new PunchTicket(token, room, room.Host, client.Player,
            Now + (long)(PunchTokenLifetime.TotalSeconds * Stopwatch.Frequency));
        SendControl(host.Peer, new ExpectPeerMessage { Peer = client.Player, Token = token }, room.Epoch);
        SendControl(client.Peer, new ConnectToHostMessage { Host = room.Host, Token = token }, room.Epoch);
    }

    // ---- INatPunchListener ----

    void INatPunchListener.OnNatIntroductionRequest(IPEndPoint localEndPoint, IPEndPoint remoteEndPoint, string token)
    {
        if (token is null || !_punchTickets.TryGetValue(token, out var ticket) || ticket.ExpiresAt <= Now) return;

        var room = ticket.Room;
        lock (room.Sync)
        {
            if (room.Removed) return;
            if (SentBy(room, ticket.Host, remoteEndPoint))
            {
                ticket.HostInternal = localEndPoint;
                ticket.HostExternal = remoteEndPoint;
            }
            else if (SentBy(room, ticket.Client, remoteEndPoint))
            {
                ticket.ClientInternal = localEndPoint;
                ticket.ClientExternal = remoteEndPoint;
            }
            else
            {
                return; // token을 알더라도 해당 멤버의 제어 연결 주소가 아니면 무시합니다.
            }
        }

        if (ticket.HostExternal is null || ticket.ClientExternal is null) return;
        if (ticket.Introductions >= MaxIntroductionsPerToken) return;
        ticket.Introductions++;
        Interlocked.Increment(ref Stats.PunchIntroductions);
        _net.NatPunchModule.NatIntroduce(
            ticket.HostInternal ?? ticket.HostExternal, ticket.HostExternal,
            ticket.ClientInternal ?? ticket.ClientExternal, ticket.ClientExternal,
            token);
    }

    void INatPunchListener.OnNatIntroductionSuccess(IPEndPoint targetEndPoint, NatAddressType type, string token) { }

    private static bool SentBy(Room room, PlayerRef player, IPEndPoint endPoint)
    {
        var peer = room.FindMember(player)?.Peer;
        return peer is not null && peer.Port == endPoint.Port && Normalize(peer.Address).Equals(Normalize(endPoint.Address));
    }

    private static IPAddress Normalize(IPAddress address) => address.IsIPv4MappedToIPv6 ? address.MapToIPv4() : address;
}
