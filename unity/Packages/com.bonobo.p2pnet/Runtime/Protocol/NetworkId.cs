using System;

namespace P2PNet
{
    /// <summary>네트워크 오브젝트 식별자. 호스트가 1부터 할당하며 0은 None입니다.</summary>
    [Serializable]
    public readonly struct NetworkId : IEquatable<NetworkId>, IComparable<NetworkId>
    {
        public readonly uint Raw;

        public NetworkId(uint raw) => Raw = raw;

        public static NetworkId None => default;
        public bool IsValid => Raw != 0;

        public bool Equals(NetworkId other) => Raw == other.Raw;
        public override bool Equals(object obj) => obj is NetworkId other && Equals(other);
        public override int GetHashCode() => (int)Raw;
        public int CompareTo(NetworkId other) => Raw.CompareTo(other.Raw);
        public static bool operator ==(NetworkId a, NetworkId b) => a.Raw == b.Raw;
        public static bool operator !=(NetworkId a, NetworkId b) => a.Raw != b.Raw;
        public override string ToString() => $"[Obj:{Raw}]";
    }

    [Flags]
    public enum ObjectFlags : byte
    {
        None = 0,

        /// <summary>Input Authority 플레이어가 룸을 떠나면 호스트가 제거합니다 (플레이어 캐릭터 등).</summary>
        DestroyWhenInputAuthorityLeaves = 1,

        /// <summary>State Authority(클라이언트) 플레이어가 떠나면 호스트가 제거합니다. 아니면 호스트가 권한을 넘겨받습니다.</summary>
        DestroyWhenStateAuthorityLeaves = 2,
    }

    /// <summary>
    /// 오브젝트 메타데이터: 어떤 프리팹인지와 권한. 스냅샷에서 새 오브젝트이거나 메타가 바뀐 경우에만 보냅니다.
    /// StateAuthority가 None이면 "현재 호스트"를 뜻합니다(호스트가 바뀌어도 그대로 유효).
    /// </summary>
    public struct ObjectMeta : IEquatable<ObjectMeta>
    {
        public uint PrefabId;
        public PlayerRef StateAuthority;
        public PlayerRef InputAuthority;
        public ObjectFlags Flags;

        public bool IsHostAuthority => StateAuthority.IsNone;

        public void Write(BitWriter writer)
        {
            writer.WriteVarUInt(PrefabId);
            writer.WritePlayerRef(StateAuthority);
            writer.WritePlayerRef(InputAuthority);
            writer.WriteByte((byte)Flags);
        }

        public static ObjectMeta Read(BitReader reader) => new ObjectMeta
        {
            PrefabId = reader.ReadVarUInt32(),
            StateAuthority = reader.ReadPlayerRef(),
            InputAuthority = reader.ReadPlayerRef(),
            Flags = (ObjectFlags)reader.ReadByte(),
        };

        public bool Equals(ObjectMeta other) =>
            PrefabId == other.PrefabId && StateAuthority == other.StateAuthority && InputAuthority == other.InputAuthority && Flags == other.Flags;

        public override bool Equals(object obj) => obj is ObjectMeta other && Equals(other);
        public override int GetHashCode() => HashCode.Combine(PrefabId, StateAuthority, InputAuthority, Flags);
        public override string ToString() => $"prefab={PrefabId} state={(IsHostAuthority ? "host" : StateAuthority.ToString())} input={InputAuthority} flags={Flags}";
    }
}
