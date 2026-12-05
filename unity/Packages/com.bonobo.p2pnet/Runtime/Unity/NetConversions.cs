using UnityEngine;

namespace P2PNet
{
    /// <summary>Protocol 수학 타입과 Unity 타입 변환, BitWriter/BitReader용 Unity 타입 확장.</summary>
    public static class NetConversions
    {
        public static Vector3 ToUnity(this NetVector3 value) => new Vector3(value.X, value.Y, value.Z);
        public static NetVector3 ToNet(this Vector3 value) => new NetVector3(value.x, value.y, value.z);
        public static Vector2 ToUnity(this NetVector2 value) => new Vector2(value.X, value.Y);
        public static NetVector2 ToNet(this Vector2 value) => new NetVector2(value.x, value.y);
        public static Quaternion ToUnity(this NetQuaternion value) => new Quaternion(value.X, value.Y, value.Z, value.W);
        public static NetQuaternion ToNet(this Quaternion value) => new NetQuaternion(value.x, value.y, value.z, value.w);

        // ---- 쓰기 ----

        public static void WriteVector3(this BitWriter writer, Vector3 value) => writer.WriteVector3(value.ToNet());
        public static void WriteVector2(this BitWriter writer, Vector2 value) => writer.WriteVector2(value.ToNet());

        public static void WriteQuantizedVector3(this BitWriter writer, Vector3 value, float min, float max, float precision) =>
            writer.WriteQuantizedVector3(value.ToNet(), min, max, precision);

        /// <summary>smallest-three 압축 회전 (기본 32비트).</summary>
        public static void WriteQuaternion(this BitWriter writer, Quaternion value, int bitsPerComponent = Quantization.DefaultQuaternionBits) =>
            writer.WriteQuaternion(value.ToNet(), bitsPerComponent);

        // ---- 읽기 ----

        public static Vector3 ReadUnityVector3(this BitReader reader) => reader.ReadVector3().ToUnity();
        public static Vector2 ReadUnityVector2(this BitReader reader) => reader.ReadVector2().ToUnity();

        public static Vector3 ReadQuantizedUnityVector3(this BitReader reader, float min, float max, float precision) =>
            reader.ReadQuantizedVector3(min, max, precision).ToUnity();

        public static Quaternion ReadUnityQuaternion(this BitReader reader, int bitsPerComponent = Quantization.DefaultQuaternionBits) =>
            reader.ReadQuaternion(bitsPerComponent).ToUnity();
    }
}
