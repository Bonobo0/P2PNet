using System;

namespace P2PNet
{
    /// <summary>float 범위 양자화와 smallest-three 쿼터니언 압축.</summary>
    public static class Quantization
    {
        public const int DefaultQuaternionBits = 10;
        private const float QuaternionComponentMax = 0.70710678118f; // 1/sqrt(2)

        /// <summary>0..maxValue 를 표현하는 데 필요한 비트 수.</summary>
        public static int BitsRequired(ulong maxValue)
        {
            int bits = 0;
            while (maxValue > 0)
            {
                bits++;
                maxValue >>= 1;
            }
            return bits;
        }

        public static int BitsRequired(float min, float max, float precision)
        {
            ValidateRange(min, max, precision);
            double steps = Math.Ceiling((max - (double)min) / precision);
            return BitsRequired((ulong)steps);
        }

        private static void ValidateRange(float min, float max, float precision)
        {
            if (!(max > min)) throw new ArgumentException("max must be greater than min");
            if (!(precision > 0)) throw new ArgumentException("precision must be positive");
            if ((max - (double)min) / precision > (1UL << 32)) throw new ArgumentException("range/precision needs more than 32 bits");
        }

        public static void Quantize(float value, float min, float max, float precision, out ulong quantized, out int bits)
        {
            bits = BitsRequired(min, max, precision);
            if (float.IsNaN(value)) value = min;
            if (value < min) value = min;
            if (value > max) value = max;
            ulong steps = (ulong)Math.Ceiling((max - (double)min) / precision);
            ulong q = (ulong)Math.Round((value - (double)min) / precision);
            quantized = q > steps ? steps : q;
        }

        public static float Dequantize(ulong quantized, float min, float max, float precision)
        {
            double value = min + quantized * (double)precision;
            if (value > max) value = max;
            return (float)value;
        }

        public static void CompressQuaternion(NetQuaternion q, int bits, out int largestIndex, out uint a, out uint b, out uint c)
        {
            if (bits < 2 || bits > 30) throw new ArgumentOutOfRangeException(nameof(bits));
            q = q.Normalized();
            float x = q.X, y = q.Y, z = q.Z, w = q.W;
            float ax = Math.Abs(x), ay = Math.Abs(y), az = Math.Abs(z), aw = Math.Abs(w);
            largestIndex = 0;
            float largest = ax;
            if (ay > largest) { largest = ay; largestIndex = 1; }
            if (az > largest) { largest = az; largestIndex = 2; }
            if (aw > largest) { largestIndex = 3; }

            float sign;
            switch (largestIndex)
            {
                case 0: sign = x < 0 ? -1f : 1f; a = Pack(y * sign, bits); b = Pack(z * sign, bits); c = Pack(w * sign, bits); break;
                case 1: sign = y < 0 ? -1f : 1f; a = Pack(x * sign, bits); b = Pack(z * sign, bits); c = Pack(w * sign, bits); break;
                case 2: sign = z < 0 ? -1f : 1f; a = Pack(x * sign, bits); b = Pack(y * sign, bits); c = Pack(w * sign, bits); break;
                default: sign = w < 0 ? -1f : 1f; a = Pack(x * sign, bits); b = Pack(y * sign, bits); c = Pack(z * sign, bits); break;
            }
        }

        public static NetQuaternion DecompressQuaternion(int largestIndex, uint a, uint b, uint c, int bits)
        {
            float fa = Unpack(a, bits), fb = Unpack(b, bits), fc = Unpack(c, bits);
            float sum = fa * fa + fb * fb + fc * fc;
            float d = sum >= 1f ? 0f : (float)Math.Sqrt(1f - sum);
            NetQuaternion result;
            switch (largestIndex)
            {
                case 0: result = new NetQuaternion(d, fa, fb, fc); break;
                case 1: result = new NetQuaternion(fa, d, fb, fc); break;
                case 2: result = new NetQuaternion(fa, fb, d, fc); break;
                default: result = new NetQuaternion(fa, fb, fc, d); break;
            }
            return result.Normalized();
        }

        // 단계 수를 짝수(2^bits - 2)로 잡아 0이 정확히 표현되게 합니다. identity 회전이 흔하기 때문입니다.
        private static uint Pack(float value, int bits)
        {
            uint max = (1u << bits) - 2;
            float normalized = (value + QuaternionComponentMax) / (2f * QuaternionComponentMax);
            if (normalized < 0f) normalized = 0f;
            if (normalized > 1f) normalized = 1f;
            return (uint)Math.Round(normalized * max);
        }

        private static float Unpack(uint value, int bits)
        {
            uint max = (1u << bits) - 2;
            if (value > max) value = max;
            return value / (float)max * (2f * QuaternionComponentMax) - QuaternionComponentMax;
        }
    }
}
