using System;

namespace P2PNet
{
    /// <summary>
    /// 잘못되거나 잘린 패킷을 읽을 때 발생합니다.
    /// 수신 측 디스패처는 이 예외를 잡아 패킷을 버립니다.
    /// </summary>
    public sealed class ProtocolException : Exception
    {
        public ProtocolException(string message) : base(message) { }
    }
}
