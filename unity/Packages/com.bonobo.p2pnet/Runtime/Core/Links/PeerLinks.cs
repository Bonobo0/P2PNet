using System;
using LiteNetLib;

namespace P2PNet
{
    /// <summary>
    /// 원격 플레이어와의 게임 데이터 경로. Direct(홀펀칭된 직접 연결)와 Relay(서버 경유)가 같은 API를 씁니다.
    /// </summary>
    public interface IPeerLink
    {
        PlayerRef Remote { get; }
        LinkType Type { get; }
        bool IsConnected { get; }

        /// <summary>왕복 지연(ms) 추정치. Relay는 서버를 두 번 거치므로 대략 추정합니다.</summary>
        int RttMs { get; }

        void Send(ReadOnlySpan<byte> data, Delivery delivery);
    }

    /// <summary>서버 Relay 경유 링크. 제어 연결이 살아 있으면 항상 쓸 수 있습니다.</summary>
    public sealed class RelayLink : IPeerLink
    {
        private readonly ControlConnection _control;

        public RelayLink(ControlConnection control, PlayerRef remote)
        {
            _control = control;
            Remote = remote;
        }

        public PlayerRef Remote { get; }
        public LinkType Type => LinkType.Relay;
        public bool IsConnected => _control.State == ControlState.Connected;

        /// <summary>상대의 서버 RTT를 모르므로 내 서버 RTT의 두 배로 추정합니다.</summary>
        public int RttMs => _control.ServerRttMs * 2;

        public void Send(ReadOnlySpan<byte> data, Delivery delivery) => _control.SendRelay(Remote, data, delivery);

        public override string ToString() => $"Relay({Remote})";
    }

    /// <summary>호스트와 클라이언트 사이의 직접 LiteNetLib 연결.</summary>
    public sealed class DirectLink : IPeerLink
    {
        public DirectLink(NetPeer peer, PlayerRef remote, LinkType type)
        {
            Peer = peer;
            Remote = remote;
            Type = type;
        }

        public NetPeer Peer { get; }
        public PlayerRef Remote { get; }
        public LinkType Type { get; }
        public bool IsConnected => Peer.ConnectionState == ConnectionState.Connected;
        public int RttMs => Peer.RoundTripTime;

        public void Send(ReadOnlySpan<byte> data, Delivery delivery)
        {
            if (IsConnected) Peer.Send(data, NetChannels.Game, delivery.ToLiteNetLib());
        }

        public override string ToString() => $"Direct({Remote}, {Type}, {Peer.Address}:{Peer.Port})";
    }
}
