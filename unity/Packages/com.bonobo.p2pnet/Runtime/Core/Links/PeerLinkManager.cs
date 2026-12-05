using System;
using System.Collections.Generic;
using LiteNetLib;

namespace P2PNet
{
    /// <summary>게임 링크 설정.</summary>
    public sealed class LinkSettings
    {
        /// <summary>홀펀칭을 생략하고 항상 Relay를 씁니다(디버그/테스트).</summary>
        public bool ForceRelay;

        /// <summary>Relay로 폴백하지 않습니다. 펀칭이 실패하면 연결 실패로 처리합니다(디버그/테스트).</summary>
        public bool ForceDirect;

        /// <summary>펀칭을 기다리는 시간(ms). 넘기면 Relay로 폴백합니다.</summary>
        public int PunchTimeoutMs = 3000;

        /// <summary>NAT introduce 요청 재시도 간격(ms).</summary>
        public int PunchRetryIntervalMs = 500;

        /// <summary>
        /// 테스트용: NAT introduce 요청을 보내지 않아 펀칭이 절대 성공하지 않게 합니다(대칭 NAT 흉내).
        /// 타임아웃 후 Relay 폴백 경로를 검증할 때 씁니다.
        /// </summary>
        public bool SuppressPunchForTesting;

        /// <summary>
        /// 디버그용 수신 지연(ms). 게임 데이터(Direct/Relay)에만 적용합니다. 양쪽에 같은 값을 주면 RTT는 약 2배가 됩니다.
        /// </summary>
        public int SimulatedLatencyMs;

        /// <summary>디버그용 추가 지터(0..ms, Unreliable만).</summary>
        public int SimulatedJitterMs;

        /// <summary>디버그용 손실률(%, Unreliable만).</summary>
        public double SimulatedLossPercent;
    }

    /// <summary>
    /// 원격 플레이어별 게임 링크를 관리하고, 링크 종류와 관계없이 같은 Send/Received API를 제공합니다.
    /// Star 토폴로지: 호스트는 모든 클라이언트에 대한 링크를, 클라이언트는 호스트에 대한 링크 하나를 갖습니다.
    /// </summary>
    public sealed partial class PeerLinkManager : IPeerLinks
    {
        private readonly P2PTransport _transport;
        private readonly ControlConnection _control;
        private readonly Dictionary<PlayerRef, IPeerLink> _links = new Dictionary<PlayerRef, IPeerLink>();
        private readonly LinkConditioner _conditioner;
        private readonly Action<PlayerRef, ReadOnlyMemory<byte>, Delivery> _deliver;

        public PeerLinkManager(P2PTransport transport, ControlConnection control, LinkSettings settings = null)
        {
            _transport = transport;
            _control = control;
            Settings = settings ?? new LinkSettings();
            _conditioner = new LinkConditioner(Settings);
            _deliver = (from, data, delivery) => Received?.Invoke(from, data, delivery);

            _control.Joined += OnJoined;
            _control.MemberJoined += OnMemberJoined;
            _control.MemberLeft += OnMemberLeft;
            _control.HostMigrated += OnHostMigrated;
            _control.Disconnected += OnControlDisconnected;
            _control.RelayReceived += OnRelayReceived;
            _transport.Received += OnTransportReceived;
            _transport.PeerDisconnected += OnTransportPeerDisconnected;
            InitNegotiation();
        }

        public LinkSettings Settings { get; }

        public IReadOnlyDictionary<PlayerRef, IPeerLink> Links => _links;

        /// <summary>링크가 생기거나 바뀜: (원격 플레이어, 새 링크). 링크가 사라지면 null.</summary>
        public event Action<PlayerRef, IPeerLink> LinkChanged;

        /// <summary>게임 데이터 수신: (보낸 플레이어, 바이트, delivery). 버퍼는 콜백 안에서만 유효합니다.</summary>
        public event Action<PlayerRef, ReadOnlyMemory<byte>, Delivery> Received;

        /// <summary>클라이언트가 호스트와 링크를 만들지 못함 (ForceDirect에서 펀칭 실패 등).</summary>
        public event Action<PlayerRef, string> LinkFailed;

        public bool TryGetLink(PlayerRef remote, out IPeerLink link) => _links.TryGetValue(remote, out link);

        /// <summary>클라이언트 입장에서 호스트 링크. 없으면 null.</summary>
        public IPeerLink HostLink => _control.Room != null && _links.TryGetValue(_control.Room.Host, out var link) ? link : null;

        public bool Send(PlayerRef remote, ReadOnlySpan<byte> data, Delivery delivery)
        {
            if (!_links.TryGetValue(remote, out var link) || !link.IsConnected) return false;
            link.Send(data, delivery);
            return true;
        }

        /// <summary>연결된 모든 링크로 보냅니다(호스트 → 모든 클라이언트). except는 제외.</summary>
        public void Broadcast(ReadOnlySpan<byte> data, Delivery delivery, PlayerRef except = default)
        {
            foreach (var pair in _links)
                if (pair.Key != except && pair.Value.IsConnected) pair.Value.Send(data, delivery);
        }

        private bool IsHost => _control.IsHost;

        private void SetLink(IPeerLink link)
        {
            if (_links.TryGetValue(link.Remote, out var previous))
            {
                if (ReferenceEquals(previous, link)) return;
                // Direct가 있으면 Relay로 덮어쓰지 않습니다.
                if (previous is DirectLink && previous.IsConnected && link is RelayLink) return;
                if (previous is DirectLink oldDirect && !ReferenceEquals(oldDirect, link)) CloseDirect(oldDirect);
            }
            _links[link.Remote] = link;
            P2PLog.Info($"link {link.Remote}: {link}");
            LinkChanged?.Invoke(link.Remote, link);
            if (!IsHost && _control.Room != null && link.Remote == _control.Room.Host)
                _control.ReportLink(link.Remote, link.Type, link.RttMs);
        }

        private void RemoveLink(PlayerRef remote)
        {
            if (!_links.TryGetValue(remote, out var link)) return;
            _links.Remove(remote);
            if (link is DirectLink direct) CloseDirect(direct);
            LinkChanged?.Invoke(remote, null);
        }

        private void ClearLinks()
        {
            foreach (var remote in new List<PlayerRef>(_links.Keys)) RemoveLink(remote);
        }

        private void CloseDirect(DirectLink link)
        {
            link.Peer.Tag = null;
            if (link.Peer.ConnectionState != ConnectionState.Disconnected) link.Peer.Disconnect();
        }

        // ---- 제어 이벤트 ----

        private void OnJoined(RoomView room)
        {
            if (room.IsHost)
            {
                foreach (var member in room.Members.Keys)
                    if (member != room.LocalPlayer) SetLink(new RelayLink(_control, member));
            }
            // 클라이언트는 서버의 ConnectToHost 지시를 받은 뒤 호스트 링크를 협상합니다.
        }

        private void OnMemberJoined(MemberInfo member)
        {
            // 호스트는 새 멤버에게 Relay로 바로 보낼 수 있습니다. Direct가 성립하면 교체합니다.
            if (IsHost && member.Player != _control.LocalPlayer) SetLink(new RelayLink(_control, member.Player));
        }

        private void OnMemberLeft(PlayerRef player, LeaveReason reason)
        {
            CancelNegotiation(player);
            RemoveLink(player);
        }

        private void OnHostMigrated(PlayerRef newHost, PlayerRef oldHost, uint epoch)
        {
            // 링크는 모두 이전 호스트 기준이므로 버리고 새 호스트 기준으로 다시 만듭니다.
            CancelAllNegotiations();
            ClearLinks();
            if (IsHost)
                foreach (var member in _control.Room.Members.Keys)
                    if (member != _control.LocalPlayer) SetLink(new RelayLink(_control, member));
        }

        private void OnControlDisconnected(DisconnectCode code, DisconnectReason reason)
        {
            CancelAllNegotiations();
            ClearLinks();
        }

        // ---- 수신 ----

        private void OnRelayReceived(PlayerRef from, ReadOnlyMemory<byte> data, Delivery delivery)
        {
            var room = _control.Room;
            if (room == null) return;
            // 서버가 방향을 검증하지만, 클라이언트는 현재 호스트에게서 온 데이터만 받습니다.
            if (!IsHost && from != room.Host) return;
            if (IsHost && !room.Members.ContainsKey(from)) return;
            Deliver(from, data, delivery);
        }

        private void OnTransportReceived(NetPeer peer, NetPacketReader reader, byte channel, DeliveryMethod method)
        {
            // Direct 피어에서는 게임 메시지만 옵니다(Unreliable은 채널 번호가 0이므로 채널로 거르지 않음).
            if (!(peer.Tag is DirectLink link)) return;
            Deliver(link.Remote, new ReadOnlyMemory<byte>(reader.RawData, reader.Position, reader.AvailableBytes), method.FromLiteNetLib());
        }

        private void Deliver(PlayerRef from, ReadOnlyMemory<byte> data, Delivery delivery)
        {
            if (_conditioner.Enabled) _conditioner.Enqueue(from, data, delivery);
            else Received?.Invoke(from, data, delivery);
        }

        /// <summary>시뮬레이션 지연으로 버려진 패킷 수 (디버그).</summary>
        public long SimulatedDrops => _conditioner.DroppedPackets;

        private void OnTransportPeerDisconnected(NetPeer peer, DisconnectInfo info)
        {
            if (peer.Tag is PendingDirect pending)
            {
                peer.Tag = null;
                OnPendingDirectFailed(pending, info);
                return;
            }
            if (!(peer.Tag is DirectLink link)) return;
            peer.Tag = null;
            if (!_links.TryGetValue(link.Remote, out var current) || !ReferenceEquals(current, link)) return;
            P2PLog.Info($"direct link to {link.Remote} lost ({info.Reason}); falling back to relay");
            _links.Remove(link.Remote);
            var room = _control.Room;
            if (room != null && room.Members.ContainsKey(link.Remote) && _control.State == ControlState.Connected)
                SetLink(new RelayLink(_control, link.Remote));
            else
                LinkChanged?.Invoke(link.Remote, null);
        }
    }
}
