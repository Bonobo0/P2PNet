using System.Diagnostics;
using System.Net;
using System.Net.Sockets;
using LiteNetLib;
using Microsoft.Extensions.Options;
using P2PNet.Server.Rooms;

namespace P2PNet.Server.Udp;

/// <summary>
/// LiteNetLib UDP 서비스: 제어 연결(룸 멤버십), NAT 홀펀칭 중개, Relay.
/// 모든 LiteNetLib 이벤트는 전용 폴링 스레드 하나에서 처리합니다. 룸 상태 변경은 room.Sync lock 안에서 합니다.
/// </summary>
public sealed partial class UdpServer : BackgroundService, INetEventListener
{
    private readonly RoomManager _rooms;
    private readonly UdpEndpointInfo _endpoint;
    private readonly UdpOptions _options;
    private readonly ILogger<UdpServer> _logger;
    private readonly NetManager _net;

    public UdpServer(RoomManager rooms, UdpEndpointInfo endpoint, IOptions<UdpOptions> options, ILogger<UdpServer> logger)
    {
        _rooms = rooms;
        _endpoint = endpoint;
        _options = options.Value;
        _logger = logger;
        _net = new NetManager(this)
        {
            ChannelsCount = NetChannels.Count,
            NatPunchEnabled = true,
            AutoRecycle = true,
            DisconnectTimeout = _options.DisconnectTimeoutMs,
            UpdateTime = 10,
        };
        InitPunch();
    }

    public int LocalPort => _net.LocalPort;

    /// <summary>테스트용 통계.</summary>
    public UdpServerStats Stats { get; } = new();

    public override Task StartAsync(CancellationToken cancellationToken)
    {
        // HTTP 응답에 실제 포트를 넣을 수 있도록 호스트 시작 전에 바인딩합니다.
        if (!_net.Start(IPAddress.Any, IPAddress.IPv6Any, _options.Port))
            throw new InvalidOperationException($"UDP bind failed on port {_options.Port}");
        _endpoint.SetBoundPort(_net.LocalPort);
        _logger.LogInformation("UDP listening on port {Port}", _net.LocalPort);
        return base.StartAsync(cancellationToken);
    }

    protected override Task ExecuteAsync(CancellationToken stoppingToken) =>
        Task.Factory.StartNew(() => Loop(stoppingToken), stoppingToken, TaskCreationOptions.LongRunning, TaskScheduler.Default);

    private void Loop(CancellationToken stoppingToken)
    {
        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                _net.PollEvents();
                _net.NatPunchModule.PollEvents();
                TickPunch();
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "UDP poll failed");
            }
            Thread.Sleep(Math.Max(1, _options.PollIntervalMs));
        }
    }

    public override async Task StopAsync(CancellationToken cancellationToken)
    {
        await base.StopAsync(cancellationToken);
        byte[] shutdown = DisconnectData.Create(DisconnectCode.ServerShutdown);
        _net.DisconnectAll(shutdown, 0, shutdown.Length);
        _net.Stop();
    }

    // ---- INetEventListener ----

    public void OnConnectionRequest(ConnectionRequest request) => HandleConnectionRequest(request);

    public void OnPeerConnected(NetPeer peer)
    {
        if (peer.Tag is ControlSession session) HandleMemberConnected(session);
    }

    public void OnPeerDisconnected(NetPeer peer, DisconnectInfo disconnectInfo)
    {
        if (peer.Tag is ControlSession session) HandleMemberDisconnected(session, disconnectInfo.Reason);
    }

    public void OnNetworkReceive(NetPeer peer, NetPacketReader reader, byte channelNumber, DeliveryMethod deliveryMethod)
    {
        if (peer.Tag is not ControlSession session) return;
        byte[] data = reader.RawData;
        int offset = reader.Position;
        int length = reader.AvailableBytes;
        if (length == 0) return;
        // Unreliable 패킷에는 LiteNetLib 채널 번호가 없어서(항상 0) 채널이 아니라 메시지 타입으로 나눕니다.
        if (data[offset] == (byte)MessageType.RelayData) HandleRelay(session, data, offset, length, deliveryMethod);
        else HandleControl(session, data, offset, length);
    }

    public void OnNetworkError(IPEndPoint endPoint, SocketError socketError) =>
        _logger.LogDebug("UDP socket error {Error} from {EndPoint}", socketError, endPoint);

    public void OnNetworkReceiveUnconnected(IPEndPoint remoteEndPoint, NetPacketReader reader, UnconnectedMessageType messageType) { }

    public void OnNetworkLatencyUpdate(NetPeer peer, int latency) { }

    // ---- 전송 도우미 ----

    private void SendControl(NetPeer? peer, IControlMessage message, uint epoch)
    {
        if (peer is null || peer.ConnectionState != ConnectionState.Connected) return;
        var writer = BitWriter.Rent();
        try
        {
            ControlCodec.Encode(writer, message, epoch);
            peer.Send(writer.AsSpan(), NetChannels.Control, DeliveryMethod.ReliableOrdered);
        }
        finally
        {
            BitWriter.Return(writer);
        }
    }

    /// <summary>룸 멤버 전원에게 보냅니다(except 제외). 호출자는 room.Sync를 잡고 있어야 합니다.</summary>
    private void BroadcastLocked(Room room, IControlMessage message, PlayerRef except = default)
    {
        var writer = BitWriter.Rent();
        try
        {
            ControlCodec.Encode(writer, message, room.Epoch);
            foreach (var member in room.Members)
            {
                if (member.Player == except || member.Peer is null || member.Peer.ConnectionState != ConnectionState.Connected) continue;
                member.Peer.Send(writer.AsSpan(), NetChannels.Control, DeliveryMethod.ReliableOrdered);
            }
        }
        finally
        {
            BitWriter.Return(writer);
        }
    }

    private void SendError(ControlSession session, ServerErrorCode code, MessageType requestType, string message) =>
        SendControl(session.Peer, new ServerErrorMessage { Code = code, RequestType = requestType, Message = message }, session.Room.Epoch);

    private static void Reject(ConnectionRequest request, DisconnectCode code) => request.Reject(DisconnectData.Create(code));

    private static long Now => Stopwatch.GetTimestamp();
}

/// <summary>UDP 서버 카운터. 폴링 스레드에서 갱신하고 테스트에서 읽습니다.</summary>
public sealed class UdpServerStats
{
    public long RelayedPackets;
    public long RelayedBytes;
    public long RelayDroppedRateLimited;
    public long RelayDroppedInvalid;
    public long ControlDroppedRateLimited;
    public long PunchIntroductions;
}
