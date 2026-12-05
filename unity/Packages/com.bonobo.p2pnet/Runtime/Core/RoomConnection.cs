using System;

namespace P2PNet
{
    /// <summary>
    /// 룸 하나에 대한 네트워크 연결 묶음: 전송(NetManager), 서버 제어 연결, 게임 링크.
    /// 로비에서 받은 <see cref="JoinTicketInfo"/>로 <see cref="Join"/>하고, 매 프레임 <see cref="Poll"/>을 호출합니다.
    /// </summary>
    public sealed class RoomConnection : IRoomConnection
    {
        public RoomConnection(TransportSettings transport = null, LinkSettings links = null)
        {
            Transport = new P2PTransport(transport);
            Control = new ControlConnection(Transport);
            Links = new PeerLinkManager(Transport, Control, links);
        }

        public P2PTransport Transport { get; }
        public ControlConnection Control { get; }
        public PeerLinkManager Links { get; }

        IRoomControl IRoomConnection.Control => Control;
        IPeerLinks IRoomConnection.Links => Links;

        public RoomView Room => Control.Room;
        public PlayerRef LocalPlayer => Control.LocalPlayer;
        public bool IsHost => Control.IsHost;

        public void Join(JoinTicketInfo ticket)
        {
            if (ticket == null) throw new ArgumentNullException(nameof(ticket));
            Transport.Start();
            Control.Connect(ticket);
        }

        /// <summary>네트워크 이벤트를 처리하고 링크 협상 타이머를 진행합니다.</summary>
        public void Poll()
        {
            Transport.Poll();
            Links.Update();
        }

        public void Leave() => Control.Leave();

        /// <summary>알리지 않고 소켓을 닫습니다(크래시 흉내). 서버는 타임아웃으로 감지합니다.</summary>
        public void Crash() => Transport.Stop(sendDisconnect: false);

        public void Dispose() => Transport.Dispose();
    }
}
