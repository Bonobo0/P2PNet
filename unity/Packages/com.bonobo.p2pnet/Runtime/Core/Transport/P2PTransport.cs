using System;
using System.Net;
using System.Net.Sockets;
using LiteNetLib;

namespace P2PNet
{
    /// <summary>전송 계층 설정.</summary>
    public sealed class TransportSettings
    {
        /// <summary>로컬 UDP 포트. 0이면 OS가 고릅니다.</summary>
        public int LocalPort;

        /// <summary>연결 끊김 판정 시간(ms).</summary>
        public int DisconnectTimeoutMs = 5000;

        /// <summary>
        /// LiteNetLib 내장 지연/손실 시뮬레이션. LiteNetLib를 DEBUG(또는 SIMULATE_NETWORK)로 빌드했을 때만 동작합니다
        /// (NuGet 릴리스 DLL에서는 무시됨). 게임 데이터만 흉내 내려면 <see cref="LinkSettings.SimulatedLatencyMs"/>를 쓰세요.
        /// </summary>
        public bool SimulateLatency;
        public int SimulationMinLatencyMs = 30;
        public int SimulationMaxLatencyMs = 100;
        public bool SimulatePacketLoss;
        public int SimulationPacketLossPercent = 5;
    }

    /// <summary>
    /// LiteNetLib NetManager 하나를 소유합니다. 서버 제어 연결과 피어 직접 연결이 같은 소켓을 씁니다
    /// (NAT 홀펀칭으로 만든 포트 매핑을 게임 연결이 그대로 써야 하기 때문).
    /// 이벤트는 <see cref="Poll"/>을 호출한 스레드에서 발생합니다. 수신 reader는 콜백 안에서만 유효합니다.
    /// </summary>
    public sealed class P2PTransport : INetEventListener, INatPunchListener, IDisposable
    {
        private readonly NetManager _net;

        public P2PTransport(TransportSettings settings = null)
        {
            Settings = settings ?? new TransportSettings();
            _net = new NetManager(this)
            {
                ChannelsCount = NetChannels.Count,
                NatPunchEnabled = true,
                AutoRecycle = true,
                DisconnectTimeout = Settings.DisconnectTimeoutMs,
                UpdateTime = 10,
                SimulateLatency = Settings.SimulateLatency,
                SimulationMinLatency = Settings.SimulationMinLatencyMs,
                SimulationMaxLatency = Settings.SimulationMaxLatencyMs,
                SimulatePacketLoss = Settings.SimulatePacketLoss,
                SimulationPacketLossChance = Settings.SimulationPacketLossPercent,
            };
            _net.NatPunchModule.Init(this);
        }

        public TransportSettings Settings { get; }
        public NetManager Net => _net;
        public bool IsRunning => _net.IsRunning;
        public int LocalPort => _net.LocalPort;

        public event Action<NetPeer> PeerConnected;
        public event Action<NetPeer, DisconnectInfo> PeerDisconnected;

        /// <summary>수신 데이터. reader는 콜백이 끝나면 재활용되므로 보관하려면 복사해야 합니다.</summary>
        public event Action<NetPeer, NetPacketReader, byte, DeliveryMethod> Received;

        /// <summary>
        /// 들어온 연결 요청 (호스트가 피어 직접 연결을 받을 때). 처리기가 Accept/Reject하지 않으면 거부합니다.
        /// </summary>
        public event Action<ConnectionRequest> ConnectionRequested;

        public event Action<NetPeer, int> LatencyUpdated;

        /// <summary>NAT 펀칭 성공: (상대 주소, 내부/외부, token).</summary>
        public event Action<IPEndPoint, NatAddressType, string> NatIntroductionSucceeded;

        public void Start()
        {
            if (_net.IsRunning) return;
            if (!_net.Start(Settings.LocalPort))
                throw new InvalidOperationException($"UDP socket could not bind (port {Settings.LocalPort})");
        }

        /// <summary>쌓인 네트워크 이벤트를 처리합니다. 매 프레임(또는 루프마다) 호출하세요.</summary>
        public void Poll()
        {
            if (!_net.IsRunning) return;
            _net.PollEvents();
            _net.NatPunchModule.PollEvents();
        }

        public NetPeer Connect(IPEndPoint endPoint, byte[] connectData)
        {
            Start();
            return _net.Connect(endPoint, new ReadOnlySpan<byte>(connectData));
        }

        public void SendNatIntroduceRequest(IPEndPoint server, string token) => _net.NatPunchModule.SendNatIntroduceRequest(server, token);

        /// <summary>
        /// 소켓을 닫습니다. sendDisconnect=false면 상대에게 알리지 않아 크래시처럼 보입니다(마이그레이션 테스트용).
        /// </summary>
        public void Stop(bool sendDisconnect = true)
        {
            if (_net.IsRunning) _net.Stop(sendDisconnect);
        }

        public void Dispose() => Stop();

        public static IPEndPoint ResolveEndPoint(string host, int port) => NetUtils.MakeEndPoint(host, port);

        // ---- INetEventListener ----

        void INetEventListener.OnPeerConnected(NetPeer peer) => PeerConnected?.Invoke(peer);

        void INetEventListener.OnPeerDisconnected(NetPeer peer, DisconnectInfo disconnectInfo) => PeerDisconnected?.Invoke(peer, disconnectInfo);

        void INetEventListener.OnNetworkError(IPEndPoint endPoint, SocketError socketError) =>
            P2PLog.Debug($"socket error {socketError} ({endPoint})");

        void INetEventListener.OnNetworkReceive(NetPeer peer, NetPacketReader reader, byte channelNumber, DeliveryMethod deliveryMethod) =>
            Received?.Invoke(peer, reader, channelNumber, deliveryMethod);

        void INetEventListener.OnNetworkReceiveUnconnected(IPEndPoint remoteEndPoint, NetPacketReader reader, UnconnectedMessageType messageType) { }

        void INetEventListener.OnNetworkLatencyUpdate(NetPeer peer, int latency) => LatencyUpdated?.Invoke(peer, latency);

        void INetEventListener.OnConnectionRequest(ConnectionRequest request)
        {
            var handler = ConnectionRequested;
            if (handler == null)
            {
                request.Reject(DisconnectData.Create(DisconnectCode.InvalidRequest));
                return;
            }
            handler(request);
        }

        // ---- INatPunchListener ----

        void INatPunchListener.OnNatIntroductionRequest(IPEndPoint localEndPoint, IPEndPoint remoteEndPoint, string token) { }

        void INatPunchListener.OnNatIntroductionSuccess(IPEndPoint targetEndPoint, NatAddressType type, string token) =>
            NatIntroductionSucceeded?.Invoke(targetEndPoint, type, token);
    }

    /// <summary>Protocol <see cref="Delivery"/>와 LiteNetLib DeliveryMethod 변환.</summary>
    public static class DeliveryMapping
    {
        public static DeliveryMethod ToLiteNetLib(this Delivery delivery)
        {
            switch (delivery)
            {
                case Delivery.Unreliable: return DeliveryMethod.Unreliable;
                case Delivery.ReliableUnordered: return DeliveryMethod.ReliableUnordered;
                case Delivery.Sequenced: return DeliveryMethod.Sequenced;
                case Delivery.ReliableSequenced: return DeliveryMethod.ReliableSequenced;
                default: return DeliveryMethod.ReliableOrdered;
            }
        }

        public static Delivery FromLiteNetLib(this DeliveryMethod method)
        {
            switch (method)
            {
                case DeliveryMethod.Unreliable: return Delivery.Unreliable;
                case DeliveryMethod.ReliableUnordered: return Delivery.ReliableUnordered;
                case DeliveryMethod.Sequenced: return Delivery.Sequenced;
                case DeliveryMethod.ReliableSequenced: return Delivery.ReliableSequenced;
                default: return Delivery.ReliableOrdered;
            }
        }
    }
}
