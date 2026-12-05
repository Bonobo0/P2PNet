using System;

namespace P2PNet
{
    /// <summary>RPC를 호출할 수 있는 쪽 (오브젝트 기준 역할). 여러 개를 조합할 수 있습니다.</summary>
    [Flags]
    public enum RpcSources : byte
    {
        /// <summary>오브젝트의 State Authority (호스트 권한 오브젝트는 현재 호스트).</summary>
        StateAuthority = 1,

        /// <summary>오브젝트의 Input Authority.</summary>
        InputAuthority = 2,

        /// <summary>State/Input Authority가 아닌 플레이어.</summary>
        Proxies = 4,

        All = StateAuthority | InputAuthority | Proxies,
    }

    /// <summary>RPC를 실행할 쪽 (오브젝트 기준 역할). 여러 개를 조합할 수 있습니다.</summary>
    [Flags]
    public enum RpcTargets : byte
    {
        StateAuthority = 1,
        InputAuthority = 2,
        Proxies = 4,
        All = StateAuthority | InputAuthority | Proxies,
    }

    public enum RpcChannel : byte
    {
        /// <summary>ReliableOrdered (기본).</summary>
        Reliable = 0,

        /// <summary>Unreliable. 잃어버려도 되는 잦은 이벤트용.</summary>
        Unreliable = 1,
    }

    /// <summary>RPC 선언 정보. Source Generator가 [Rpc] 속성에서 만듭니다.</summary>
    public readonly struct RpcMeta
    {
        public readonly RpcSources Sources;
        public readonly RpcTargets Targets;
        public readonly RpcChannel Channel;

        /// <summary>호출한 피어가 대상에 포함되면 로컬에서도 바로 실행합니다.</summary>
        public readonly bool InvokeLocal;

        public RpcMeta(RpcSources sources, RpcTargets targets, RpcChannel channel = RpcChannel.Reliable, bool invokeLocal = true)
        {
            Sources = sources;
            Targets = targets;
            Channel = channel;
            InvokeLocal = invokeLocal;
        }

        public Delivery Delivery => Channel == RpcChannel.Unreliable ? Delivery.Unreliable : Delivery.ReliableOrdered;
    }

    /// <summary>RPC 실행 정보. 핸들러의 마지막 인자로 받을 수 있습니다.</summary>
    public readonly struct RpcInfo
    {
        /// <summary>RPC를 호출한 플레이어.</summary>
        public readonly PlayerRef Source;

        /// <summary>호출한 쪽의 Tick.</summary>
        public readonly Tick Tick;

        /// <summary>네트워크를 거치지 않고 호출한 피어에서 바로 실행됨.</summary>
        public readonly bool IsInvokeLocal;

        public RpcInfo(PlayerRef source, Tick tick, bool isInvokeLocal)
        {
            Source = source;
            Tick = tick;
            IsInvokeLocal = isInvokeLocal;
        }

        public override string ToString() => $"from {Source} at {Tick}{(IsInvokeLocal ? " (local)" : "")}";
    }

    /// <summary>
    /// RPC 대상 조회와 실행. Unity NetworkManager가 구현합니다(생성된 코드로 behaviour에 전달).
    /// 호스트는 클라이언트가 보낸 RPC의 권한과 대상을 자기 쪽 선언 정보로 판단합니다(클라이언트 주장을 믿지 않음).
    /// </summary>
    public interface IRpcHandler
    {
        bool TryGetRpcMeta(NetworkObjectEntry entry, int behaviour, uint rpcId, out RpcMeta meta);

        void InvokeRpc(NetworkObjectEntry entry, int behaviour, uint rpcId, BitReader args, RpcInfo info);
    }

    /// <summary>RPC 통계.</summary>
    public sealed class RpcStats
    {
        public long Sent;
        public long Received;

        /// <summary>호스트가 다른 클라이언트에게 전달한 수.</summary>
        public long Forwarded;

        public long Invoked;

        /// <summary>호출자의 역할이 Sources에 없어서 거부한 수.</summary>
        public long Denied;

        /// <summary>대상 오브젝트나 RPC를 찾지 못해 버린 수.</summary>
        public long Dropped;

        /// <summary>클라이언트: 아직 스폰되지 않은 오브젝트 대상이라 잠시 보관한 수.</summary>
        public long Buffered;
    }

    /// <summary>[Networked] 필드: Source Generator가 직렬화 코드(와 프로퍼티)를 만듭니다.</summary>
    [AttributeUsage(AttributeTargets.Field, Inherited = false)]
    public sealed class NetworkedAttribute : Attribute
    {
        /// <summary>양자화 하한 (float, Vector3). Precision이 0이면 양자화하지 않습니다.</summary>
        public float Min { get; set; }

        /// <summary>양자화 상한.</summary>
        public float Max { get; set; }

        /// <summary>양자화 정밀도 (예: 0.01 = 1cm). 0이면 float 그대로 보냅니다.</summary>
        public float Precision { get; set; }

        /// <summary>string 최대 UTF-8 바이트 수. 0이면 256.</summary>
        public int MaxLength { get; set; }
    }

    /// <summary>
    /// RPC 핸들러. 선언한 메서드(예: Jump)는 실행 쪽 핸들러이고, 호출은 생성된 RpcJump(...)로 합니다.
    /// 모든 RPC는 호스트를 거칩니다. 호스트가 호출자 권한을 확인하고 대상에게 전달합니다.
    /// </summary>
    [AttributeUsage(AttributeTargets.Method, Inherited = false)]
    public sealed class RpcAttribute : Attribute
    {
        public RpcAttribute() : this(RpcSources.All, RpcTargets.All) { }

        public RpcAttribute(RpcSources sources, RpcTargets targets)
        {
            Sources = sources;
            Targets = targets;
        }

        public RpcSources Sources { get; }
        public RpcTargets Targets { get; }
        public RpcChannel Channel { get; set; } = RpcChannel.Reliable;
        public bool InvokeLocal { get; set; } = true;
    }

    /// <summary>[Networked] 필드나 RPC 인자로 쓸 수 있는 사용자 struct.</summary>
    public interface INetworkStruct
    {
        void Write(BitWriter writer);
        void Read(BitReader reader);
    }
}
