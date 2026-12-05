namespace P2PNet
{
    /// <summary>
    /// Rpc(65) 메시지 헤더. 뒤에 align + 인자 바이트(나머지 전부)가 옵니다.
    /// 클라이언트 → 호스트에서는 Source를 비워 보내고, 호스트가 실제 발신자로 채워 전달합니다.
    /// </summary>
    public struct RpcHeader
    {
        /// <summary>RPC 인자의 최대 크기. 헤더를 붙여도 게임 패킷 하나(1000바이트)에 들어갑니다.</summary>
        public const int MaxArgsBytes = 900;

        public NetworkId Object;

        /// <summary>오브젝트 안에서 behaviour의 순서(계층 순).</summary>
        public byte Behaviour;

        /// <summary>RPC 식별자: FNV-1a 32("선언 타입 전체 이름.메서드 이름"). <see cref="RpcIds"/>.</summary>
        public uint RpcId;

        public PlayerRef Source;

        /// <summary>호출한 쪽의 Tick.</summary>
        public Tick Tick;

        public void Write(BitWriter writer)
        {
            writer.WriteVarUInt(Object.Raw);
            writer.WriteByte(Behaviour);
            writer.WriteUInt32(RpcId);
            writer.WritePlayerRef(Source);
            writer.WriteVarUInt((ulong)Tick.Raw);
        }

        public static RpcHeader Read(BitReader reader)
        {
            var header = new RpcHeader
            {
                Object = new NetworkId(reader.ReadVarUInt32()),
                Behaviour = reader.ReadByte(),
                RpcId = reader.ReadUInt32(),
                Source = reader.ReadPlayerRef(),
                Tick = new Tick(reader.ReadVarUIntBounded(int.MaxValue)),
            };
            if (!header.Object.IsValid) throw new ProtocolException("RPC target object is None");
            return header;
        }
    }

    /// <summary>RPC 식별자 계산. Source Generator와 같은 규칙이어야 합니다.</summary>
    public static class RpcIds
    {
        /// <param name="declaringType">RPC를 선언한 타입의 C# 전체 이름 (예: "Game.Player", 중첩 타입은 "Game.Outer.Inner").</param>
        public static uint Compute(string declaringType, string methodName)
        {
            uint hash = 2166136261;
            hash = Mix(hash, declaringType);
            hash = Mix(hash, ".");
            return Mix(hash, methodName);
        }

        private static uint Mix(uint hash, string text)
        {
            foreach (char c in text)
            {
                hash ^= c;
                hash *= 16777619;
            }
            return hash;
        }
    }
}
