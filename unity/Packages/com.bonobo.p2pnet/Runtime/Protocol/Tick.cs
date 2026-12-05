using System;

namespace P2PNet
{
    /// <summary>
    /// 시뮬레이션 Tick 번호. 호스트 기준으로 1부터 단조 증가합니다(30Hz에서 int 범위는 2년 이상).
    /// 0은 None입니다.
    /// </summary>
    [Serializable]
    public readonly struct Tick : IEquatable<Tick>, IComparable<Tick>
    {
        public readonly int Raw;

        public Tick(int raw)
        {
            if (raw < 0) throw new ArgumentOutOfRangeException(nameof(raw));
            Raw = raw;
        }

        public static Tick None => default;
        public bool IsValid => Raw > 0;

        public static Tick operator +(Tick tick, int ticks) => new Tick(Math.Max(0, tick.Raw + ticks));
        public static Tick operator -(Tick tick, int ticks) => new Tick(Math.Max(0, tick.Raw - ticks));
        public static int operator -(Tick a, Tick b) => a.Raw - b.Raw;
        public static bool operator ==(Tick a, Tick b) => a.Raw == b.Raw;
        public static bool operator !=(Tick a, Tick b) => a.Raw != b.Raw;
        public static bool operator <(Tick a, Tick b) => a.Raw < b.Raw;
        public static bool operator >(Tick a, Tick b) => a.Raw > b.Raw;
        public static bool operator <=(Tick a, Tick b) => a.Raw <= b.Raw;
        public static bool operator >=(Tick a, Tick b) => a.Raw >= b.Raw;

        public static Tick Max(Tick a, Tick b) => a.Raw >= b.Raw ? a : b;

        public bool Equals(Tick other) => Raw == other.Raw;
        public override bool Equals(object obj) => obj is Tick other && Equals(other);
        public override int GetHashCode() => Raw;
        public int CompareTo(Tick other) => Raw.CompareTo(other.Raw);
        public override string ToString() => $"#{Raw}";
    }
}
