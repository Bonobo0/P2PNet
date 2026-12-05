namespace P2PNet
{
    /// <summary>Core 어셈블리 정보.</summary>
    public static class CoreInfo
    {
        /// <summary>LiteNetLib 참조가 정상인지 확인하는 용도로 쓰는 전송 라이브러리 이름.</summary>
        public static string TransportName => typeof(LiteNetLib.NetManager).Assembly.GetName().Name;
    }
}
