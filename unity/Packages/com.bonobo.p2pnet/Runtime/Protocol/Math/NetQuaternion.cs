using System;

namespace P2PNet
{
    /// <summary>엔진 독립 쿼터니언. Unity 계층에서 Quaternion과 변환합니다.</summary>
    [Serializable]
    public struct NetQuaternion : IEquatable<NetQuaternion>
    {
        public float X;
        public float Y;
        public float Z;
        public float W;

        public NetQuaternion(float x, float y, float z, float w)
        {
            X = x;
            Y = y;
            Z = z;
            W = w;
        }

        public static NetQuaternion Identity => new NetQuaternion(0, 0, 0, 1);

        public NetQuaternion Normalized()
        {
            float len = (float)Math.Sqrt(X * X + Y * Y + Z * Z + W * W);
            if (len < 1e-8f) return Identity;
            float inv = 1f / len;
            return new NetQuaternion(X * inv, Y * inv, Z * inv, W * inv);
        }

        public static float Dot(NetQuaternion a, NetQuaternion b) => a.X * b.X + a.Y * b.Y + a.Z * b.Z + a.W * b.W;

        /// <summary>최단 경로 정규화 선형 보간. 짧은 틱 간격 보간에는 slerp와 차이가 거의 없습니다.</summary>
        public static NetQuaternion Nlerp(NetQuaternion a, NetQuaternion b, float t)
        {
            if (Dot(a, b) < 0f) b = new NetQuaternion(-b.X, -b.Y, -b.Z, -b.W);
            return new NetQuaternion(
                a.X + (b.X - a.X) * t,
                a.Y + (b.Y - a.Y) * t,
                a.Z + (b.Z - a.Z) * t,
                a.W + (b.W - a.W) * t).Normalized();
        }

        /// <summary>두 회전 사이의 각도(도).</summary>
        public static float AngleDegrees(NetQuaternion a, NetQuaternion b)
        {
            float dot = Math.Min(Math.Abs(Dot(a.Normalized(), b.Normalized())), 1f);
            return (float)(2.0 * Math.Acos(dot) * 180.0 / Math.PI);
        }

        public bool Equals(NetQuaternion other) => X.Equals(other.X) && Y.Equals(other.Y) && Z.Equals(other.Z) && W.Equals(other.W);
        public override bool Equals(object obj) => obj is NetQuaternion other && Equals(other);
        public override int GetHashCode() => HashCode.Combine(X, Y, Z, W);
        public static bool operator ==(NetQuaternion a, NetQuaternion b) => a.Equals(b);
        public static bool operator !=(NetQuaternion a, NetQuaternion b) => !a.Equals(b);
        public override string ToString() => $"({X:0.###}, {Y:0.###}, {Z:0.###}, {W:0.###})";
    }
}
