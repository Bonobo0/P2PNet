using System;

namespace P2PNet
{
    /// <summary>
    /// 룸 안에서 플레이어를 가리키는 식별자. 서버가 UDP 참가 시점에 1부터 순서대로 할당하며
    /// 룸이 살아 있는 동안 재사용하지 않습니다. 0은 None입니다.
    /// </summary>
    [Serializable]
    public readonly struct PlayerRef : IEquatable<PlayerRef>, IComparable<PlayerRef>
    {
        public const int MaxRawValue = 65535;

        public readonly int RawValue;

        public PlayerRef(int rawValue)
        {
            if (rawValue < 0 || rawValue > MaxRawValue) throw new ArgumentOutOfRangeException(nameof(rawValue));
            RawValue = rawValue;
        }

        public static PlayerRef None => default;
        public bool IsNone => RawValue == 0;
        public bool IsValid => RawValue != 0;

        public bool Equals(PlayerRef other) => RawValue == other.RawValue;
        public override bool Equals(object obj) => obj is PlayerRef other && Equals(other);
        public override int GetHashCode() => RawValue;
        public int CompareTo(PlayerRef other) => RawValue.CompareTo(other.RawValue);
        public static bool operator ==(PlayerRef a, PlayerRef b) => a.RawValue == b.RawValue;
        public static bool operator !=(PlayerRef a, PlayerRef b) => a.RawValue != b.RawValue;
        public override string ToString() => IsNone ? "[Player:None]" : $"[Player:{RawValue}]";
    }
}
