namespace P2PNet
{
    /// <summary>
    /// LiteNetLib 채널 번호. 서버와 클라이언트의 ChannelsCount가 같아야 합니다.
    /// 제어 메시지와 게임 데이터를 나눠 게임 트래픽이 reliable 제어 메시지를 막지 않게 합니다.
    /// </summary>
    public static class NetChannels
    {
        /// <summary>서버 ↔ 클라이언트 제어 메시지 (ReliableOrdered).</summary>
        public const byte Control = 0;

        /// <summary>게임 데이터: Direct 링크의 게임 메시지와 서버 경유 RelayData.</summary>
        public const byte Game = 1;

        public const byte Count = 2;
    }
}
