using System;

namespace P2PNet
{
    /// <summary>엔진 독립 3D 벡터. Unity 계층에서 Vector3와 변환합니다.</summary>
    [Serializable]
    public struct NetVector3 : IEquatable<NetVector3>
    {
        public float X;
        public float Y;
        public float Z;

        public NetVector3(float x, float y, float z)
        {
            X = x;
            Y = y;
            Z = z;
        }

        public static NetVector3 Zero => default;
        public float SqrMagnitude => X * X + Y * Y + Z * Z;
        public float Magnitude => (float)Math.Sqrt(SqrMagnitude);

        public static NetVector3 operator +(NetVector3 a, NetVector3 b) => new NetVector3(a.X + b.X, a.Y + b.Y, a.Z + b.Z);
        public static NetVector3 operator -(NetVector3 a, NetVector3 b) => new NetVector3(a.X - b.X, a.Y - b.Y, a.Z - b.Z);
        public static NetVector3 operator *(NetVector3 a, float s) => new NetVector3(a.X * s, a.Y * s, a.Z * s);
        public static bool operator ==(NetVector3 a, NetVector3 b) => a.Equals(b);
        public static bool operator !=(NetVector3 a, NetVector3 b) => !a.Equals(b);

        public static NetVector3 Lerp(NetVector3 a, NetVector3 b, float t) =>
            new NetVector3(a.X + (b.X - a.X) * t, a.Y + (b.Y - a.Y) * t, a.Z + (b.Z - a.Z) * t);

        public static float Distance(NetVector3 a, NetVector3 b) => (a - b).Magnitude;

        public bool Equals(NetVector3 other) => X.Equals(other.X) && Y.Equals(other.Y) && Z.Equals(other.Z);
        public override bool Equals(object obj) => obj is NetVector3 other && Equals(other);
        public override int GetHashCode() => HashCode.Combine(X, Y, Z);
        public override string ToString() => $"({X:0.###}, {Y:0.###}, {Z:0.###})";
    }

    /// <summary>엔진 독립 2D 벡터.</summary>
    [Serializable]
    public struct NetVector2 : IEquatable<NetVector2>
    {
        public float X;
        public float Y;

        public NetVector2(float x, float y)
        {
            X = x;
            Y = y;
        }

        public bool Equals(NetVector2 other) => X.Equals(other.X) && Y.Equals(other.Y);
        public override bool Equals(object obj) => obj is NetVector2 other && Equals(other);
        public override int GetHashCode() => HashCode.Combine(X, Y);
        public static bool operator ==(NetVector2 a, NetVector2 b) => a.Equals(b);
        public static bool operator !=(NetVector2 a, NetVector2 b) => !a.Equals(b);
        public override string ToString() => $"({X:0.###}, {Y:0.###})";
    }
}
