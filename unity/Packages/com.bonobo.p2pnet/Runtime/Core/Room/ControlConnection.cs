using System;
using System.Collections.Generic;
using System.Net;
using LiteNetLib;

namespace P2PNet
{
    public enum ControlState
    {
        Idle,
        Connecting,
        Connected,
        Disconnected,
    }

    /// <summary>
    /// 서버 제어 연결. joinTicket으로 룸에 참가하고, 제어 메시지를 받아 <see cref="RoomView"/>를 유지합니다.
    /// 모든 이벤트는 <see cref="P2PTransport.Poll"/>을 호출한 스레드에서 발생합니다.
    /// </summary>
    public sealed class ControlConnection : IRoomControl
    {
        private readonly P2PTransport _transport;
        private NetPeer _serverPeer;

        public ControlConnection(P2PTransport transport)
        {
            _transport = transport ?? throw new ArgumentNullException(nameof(transport));
            _transport.PeerConnected += OnPeerConnected;
            _transport.PeerDisconnected += OnPeerDisconnected;
            _transport.Received += OnReceived;
        }

        public ControlState State { get; private set; } = ControlState.Idle;
        public RoomView Room { get; private set; }
        public PlayerRef LocalPlayer => Room?.LocalPlayer ?? PlayerRef.None;
        public bool IsHost => Room != null && Room.IsHost;
        public uint Epoch => Room?.Epoch ?? 0;
        public NetPeer ServerPeer => _serverPeer;
        public IPEndPoint ServerEndPoint { get; private set; }

        /// <summary>서버와의 RTT(ms). 연결 전에는 0.</summary>
        public int ServerRttMs => _serverPeer?.RoundTripTime ?? 0;

        /// <summary>마지막 연결 종료 원인 (서버가 보낸 코드와 LiteNetLib 원인).</summary>
        public DisconnectCode LastDisconnectCode { get; private set; }
        public DisconnectReason LastDisconnectReason { get; private set; }

        /// <summary>RoomState를 받아 참가가 확정됨.</summary>
        public event Action<RoomView> Joined;
        public event Action<MemberInfo> MemberJoined;
        public event Action<PlayerRef, LeaveReason> MemberLeft;
        public event Action<RoomView> PropertiesChanged;

        /// <summary>호스트 교체: (새 호스트, 이전 호스트, 새 epoch).</summary>
        public event Action<PlayerRef, PlayerRef, uint> HostMigrated;
        public event Action<PlayerRef, LinkType> LinkStateChanged;
        public event Action<ServerErrorMessage> ServerError;
        public event Action<ExpectPeerMessage> ExpectPeer;
        public event Action<ConnectToHostMessage> ConnectToHost;

        /// <summary>연결 종료 (거부, 강퇴, 이탈, 타임아웃 포함).</summary>
        public event Action<DisconnectCode, DisconnectReason> Disconnected;

        /// <summary><see cref="Disconnected"/>와 같은 시점에 발생합니다(<see cref="IRoomControl"/>용, LiteNetLib 원인 없음).</summary>
        public event Action<DisconnectCode> Closed;

        /// <summary>서버가 Relay로 전달한 게임 데이터: (출발지, 바이트, delivery). 버퍼는 콜백 안에서만 유효합니다.</summary>
        public event Action<PlayerRef, ReadOnlyMemory<byte>, Delivery> RelayReceived;

        public void Connect(string host, int port, string joinTicket)
        {
            if (State == ControlState.Connecting || State == ControlState.Connected)
                throw new InvalidOperationException("already connected");
            if (string.IsNullOrEmpty(joinTicket)) throw new ArgumentException("joinTicket is required", nameof(joinTicket));
            ServerEndPoint = P2PTransport.ResolveEndPoint(host, port);
            Room = null;
            LastDisconnectCode = DisconnectCode.None;
            State = ControlState.Connecting;
            _serverPeer = _transport.Connect(ServerEndPoint, ConnectData.Control(joinTicket).ToArray());
            if (_serverPeer == null)
            {
                State = ControlState.Disconnected;
                throw new InvalidOperationException("could not start connection to server");
            }
        }

        public void Connect(JoinTicketInfo ticket) => Connect(ticket.UdpHost, ticket.UdpPort, ticket.JoinTicket);

        /// <summary>룸을 정상적으로 떠납니다. 서버가 멤버를 제거한 뒤 연결을 끊습니다.</summary>
        public void Leave()
        {
            if (State == ControlState.Connected) Send(new LeaveRoomMessage());
            else Disconnect();
        }

        /// <summary>서버에 알리지 않고 즉시 끊습니다(서버는 타임아웃 또는 disconnect 패킷으로 감지).</summary>
        public void Disconnect()
        {
            if (_serverPeer != null && _serverPeer.ConnectionState != ConnectionState.Disconnected)
                _serverPeer.Disconnect(DisconnectData.Create(DisconnectCode.LeftRoom));
        }

        public void SetRoomProperties(bool? isOpen = null, bool? isVisible = null, Dictionary<string, string> metadata = null)
        {
            if (metadata != null)
            {
                string error = RoomMetadata.Validate(metadata);
                if (error != null) throw new ArgumentException(error, nameof(metadata));
            }
            Send(new RoomPropertiesMessage { MessageKind = MessageType.SetRoomProperties, IsOpen = isOpen, IsVisible = isVisible, Metadata = metadata });
        }

        public void Kick(PlayerRef player) => Send(new KickPlayerMessage { Target = player });

        public void ReportLink(PlayerRef remote, LinkType link, int rttMs) =>
            Send(new LinkReportMessage { Remote = remote, Link = link, RttMs = rttMs });

        public void Send(IControlMessage message)
        {
            if (State != ControlState.Connected || _serverPeer == null) return;
            var writer = BitWriter.Rent();
            try
            {
                ControlCodec.Encode(writer, message, Epoch);
                _serverPeer.Send(writer.AsSpan(), NetChannels.Control, DeliveryMethod.ReliableOrdered);
            }
            finally
            {
                BitWriter.Return(writer);
            }
        }

        /// <summary>서버 Relay로 게임 데이터를 보냅니다. target은 호스트(클라이언트 입장) 또는 클라이언트(호스트 입장).</summary>
        public void SendRelay(PlayerRef target, ReadOnlySpan<byte> payload, Delivery delivery)
        {
            if (State != ControlState.Connected || _serverPeer == null) return;
            var writer = BitWriter.Rent();
            try
            {
                new MessageHeader(MessageType.RelayData, Epoch).Write(writer);
                new RelayHeader { Peer = target, Delivery = delivery }.Write(writer);
                writer.WriteBytes(payload);
                _serverPeer.Send(writer.AsSpan(), NetChannels.Game, delivery.ToLiteNetLib());
            }
            finally
            {
                BitWriter.Return(writer);
            }
        }

        private void OnPeerConnected(NetPeer peer)
        {
            if (peer != _serverPeer) return;
            // 참가 확정은 RoomState를 받은 시점입니다.
            P2PLog.Debug($"control connected to {peer.Address}:{peer.Port}");
        }

        private void OnPeerDisconnected(NetPeer peer, DisconnectInfo info)
        {
            if (peer != _serverPeer) return;
            var additional = info.AdditionalData;
            LastDisconnectCode = additional != null && additional.AvailableBytes > 0
                ? DisconnectData.Parse(additional.RawData, additional.Position, additional.AvailableBytes)
                : DisconnectCode.None;
            LastDisconnectReason = info.Reason;
            State = ControlState.Disconnected;
            _serverPeer = null;
            P2PLog.Info($"control disconnected: {info.Reason} {LastDisconnectCode}");
            Disconnected?.Invoke(LastDisconnectCode, info.Reason);
            Closed?.Invoke(LastDisconnectCode);
        }

        private void OnReceived(NetPeer peer, NetPacketReader reader, byte channel, DeliveryMethod method)
        {
            if (peer != _serverPeer || reader.AvailableBytes == 0) return;
            // Unreliable 패킷은 LiteNetLib 채널 번호가 항상 0이므로 메시지 타입으로 Relay를 구분합니다.
            if (reader.RawData[reader.Position] == (byte)MessageType.RelayData)
            {
                HandleRelay(reader, method);
                return;
            }
            if (!ControlCodec.TryDecode(reader.RawData, reader.Position, reader.AvailableBytes, out var header, out var message))
            {
                P2PLog.Warning("invalid control message from server");
                return;
            }
            Handle(header, message);
        }

        private void HandleRelay(NetPacketReader reader, DeliveryMethod method)
        {
            try
            {
                var bits = new BitReader(reader.RawData, reader.Position, reader.AvailableBytes);
                var header = MessageHeader.Read(bits);
                if (header.Type != MessageType.RelayData) return;
                var relay = RelayHeader.Read(bits);
                int payloadOffset = reader.Position + bits.BitPosition / 8;
                int payloadLength = reader.AvailableBytes - bits.BitPosition / 8;
                RelayReceived?.Invoke(relay.Peer, new ReadOnlyMemory<byte>(reader.RawData, payloadOffset, payloadLength), relay.Delivery);
            }
            catch (ProtocolException)
            {
                P2PLog.Warning("invalid relay packet from server");
            }
        }

        private void Handle(MessageHeader header, IControlMessage message)
        {
            switch (message)
            {
                case RoomStateMessage state:
                    Room = RoomView.FromState(state, header.Epoch);
                    State = ControlState.Connected;
                    Joined?.Invoke(Room);
                    break;

                case MemberJoinedMessage joined when Room != null:
                    Room.SetMember(joined.Member);
                    MemberJoined?.Invoke(joined.Member);
                    break;

                case MemberLeftMessage left when Room != null:
                    Room.RemoveMember(left.Player);
                    MemberLeft?.Invoke(left.Player, left.Reason);
                    break;

                case RoomPropertiesMessage props when Room != null && header.Type == MessageType.RoomPropertiesChanged:
                    if (props.IsOpen.HasValue) Room.IsOpen = props.IsOpen.Value;
                    if (props.IsVisible.HasValue) Room.IsVisible = props.IsVisible.Value;
                    if (props.Metadata != null) Room.Metadata = props.Metadata;
                    PropertiesChanged?.Invoke(Room);
                    break;

                case HostMigrationMessage migration when Room != null:
                    Room.Host = migration.NewHost;
                    Room.Epoch = header.Epoch;
                    foreach (var member in Room.Members.Values) member.Link = LinkType.None;
                    HostMigrated?.Invoke(migration.NewHost, migration.OldHost, header.Epoch);
                    break;

                case PeerLinkStateMessage link when Room != null:
                    if (Room.TryGetMember(link.Peer, out var linked)) linked.Link = link.Link;
                    LinkStateChanged?.Invoke(link.Peer, link.Link);
                    break;

                case ServerErrorMessage error:
                    P2PLog.Warning($"server error {error.Code} for {error.RequestType}: {error.Message}");
                    ServerError?.Invoke(error);
                    break;

                case ExpectPeerMessage expect:
                    ExpectPeer?.Invoke(expect);
                    break;

                case ConnectToHostMessage connect:
                    ConnectToHost?.Invoke(connect);
                    break;
            }
        }
    }
}
