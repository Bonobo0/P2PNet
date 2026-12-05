using System;
using System.Collections.Generic;
using System.Text;

namespace P2PNet
{
    /// <summary>
    /// LSB-first 비트 스트림 writer. 재사용을 위해 <see cref="Rent"/>/<see cref="Return"/> 풀을 제공합니다.
    /// 스레드 안전하지 않습니다.
    /// </summary>
    public sealed class BitWriter
    {
        /// <summary>문자열 기본 최대 바이트 수(UTF-8).</summary>
        public const int DefaultMaxStringBytes = 256;

        [ThreadStatic] private static Stack<BitWriter> _pool;

        private byte[] _buffer;
        private int _bitPosition;

        public BitWriter(int initialCapacity = 256)
        {
            _buffer = new byte[Math.Max(16, initialCapacity)];
        }

        /// <summary>현재 스레드 풀에서 초기화된 writer를 빌립니다.</summary>
        public static BitWriter Rent()
        {
            var pool = _pool;
            if (pool != null && pool.Count > 0)
            {
                var writer = pool.Pop();
                writer.Reset();
                return writer;
            }
            return new BitWriter();
        }

        /// <summary>writer를 풀에 반환합니다. 반환한 뒤에는 사용하면 안 됩니다.</summary>
        public static void Return(BitWriter writer)
        {
            if (writer == null) return;
            if (writer._buffer.Length > 64 * 1024) return; // 너무 커진 버퍼는 버립니다.
            var pool = _pool ??= new Stack<BitWriter>();
            if (pool.Count < 32) pool.Push(writer);
        }

        public int BitLength => _bitPosition;
        public int ByteLength => (_bitPosition + 7) >> 3;
        public byte[] Buffer => _buffer;

        public void Reset()
        {
            Array.Clear(_buffer, 0, ByteLength);
            _bitPosition = 0;
        }

        public ReadOnlySpan<byte> AsSpan() => new ReadOnlySpan<byte>(_buffer, 0, ByteLength);

        public byte[] ToArray()
        {
            var result = new byte[ByteLength];
            System.Buffer.BlockCopy(_buffer, 0, result, 0, result.Length);
            return result;
        }

        private void EnsureBits(int additionalBits)
        {
            int requiredBytes = (_bitPosition + additionalBits + 7) >> 3;
            if (requiredBytes <= _buffer.Length) return;
            int newSize = _buffer.Length * 2;
            while (newSize < requiredBytes) newSize *= 2;
            Array.Resize(ref _buffer, newSize);
        }

        public void WriteBits(ulong value, int bits)
        {
            if ((uint)bits > 64) throw new ArgumentOutOfRangeException(nameof(bits));
            if (bits == 0) return;
            if (bits < 64) value &= (1UL << bits) - 1;
            EnsureBits(bits);
            while (bits > 0)
            {
                int byteIndex = _bitPosition >> 3;
                int bitOffset = _bitPosition & 7;
                int take = Math.Min(8 - bitOffset, bits);
                int mask = (1 << take) - 1;
                _buffer[byteIndex] = (byte)((_buffer[byteIndex] & ~(mask << bitOffset)) | (((int)value & mask) << bitOffset));
                value >>= take;
                bits -= take;
                _bitPosition += take;
            }
        }

        public void WriteBool(bool value) => WriteBits(value ? 1UL : 0UL, 1);
        public void WriteByte(byte value) => WriteBits(value, 8);
        public void WriteUInt16(ushort value) => WriteBits(value, 16);
        public void WriteInt16(short value) => WriteBits((ushort)value, 16);
        public void WriteUInt32(uint value) => WriteBits(value, 32);
        public void WriteInt32(int value) => WriteBits((uint)value, 32);
        public void WriteUInt64(ulong value) => WriteBits(value, 64);
        public void WriteInt64(long value) => WriteBits((ulong)value, 64);
        public void WriteFloat(float value) => WriteBits((uint)BitConverter.SingleToInt32Bits(value), 32);
        public void WriteDouble(double value) => WriteBits((ulong)BitConverter.DoubleToInt64Bits(value), 64);

        /// <summary>7비트 그룹 + continuation 비트 가변 길이 정수.</summary>
        public void WriteVarUInt(ulong value)
        {
            while (value >= 0x80)
            {
                WriteBits((value & 0x7F) | 0x80, 8);
                value >>= 7;
            }
            WriteBits(value, 8);
        }

        /// <summary>zigzag 인코딩된 부호 있는 가변 길이 정수.</summary>
        public void WriteVarInt(long value) => WriteVarUInt((ulong)((value << 1) ^ (value >> 63)));

        /// <summary>[min, max] 범위 정수를 필요한 비트 수만큼 씁니다.</summary>
        public void WriteRangedInt(int value, int min, int max)
        {
            if (max < min) throw new ArgumentException("max < min");
            if (value < min) value = min;
            if (value > max) value = max;
            WriteBits((ulong)((long)value - min), Quantization.BitsRequired((ulong)((long)max - min)));
        }

        /// <summary>바이트 경계로 정렬합니다. 큰 blob을 쓰기 전에 사용합니다.</summary>
        public void AlignToByte()
        {
            int pad = (8 - (_bitPosition & 7)) & 7;
            if (pad > 0) WriteBits(0, pad);
        }

        public void WriteBytes(ReadOnlySpan<byte> data)
        {
            if (data.Length == 0) return;
            if ((_bitPosition & 7) == 0)
            {
                EnsureBits(data.Length * 8);
                data.CopyTo(new Span<byte>(_buffer, _bitPosition >> 3, data.Length));
                _bitPosition += data.Length * 8;
                return;
            }
            for (int i = 0; i < data.Length; i++) WriteBits(data[i], 8);
        }

        /// <summary>길이(varint)를 앞에 붙여 바이트 배열을 씁니다.</summary>
        public void WriteBytesWithLength(ReadOnlySpan<byte> data, int maxLength)
        {
            if (data.Length > maxLength) throw new ArgumentException($"Byte array too long ({data.Length} > {maxLength})");
            WriteVarUInt((ulong)data.Length);
            WriteBytes(data);
        }

        /// <summary>UTF-8 문자열. null은 0, 그 외에는 길이+1을 앞에 씁니다.</summary>
        public void WriteString(string value, int maxBytes = DefaultMaxStringBytes)
        {
            if (value == null)
            {
                WriteVarUInt(0);
                return;
            }
            int byteCount = Encoding.UTF8.GetByteCount(value);
            if (byteCount > maxBytes) throw new ArgumentException($"String too long ({byteCount} > {maxBytes} bytes)");
            WriteVarUInt((ulong)byteCount + 1);
            if (byteCount == 0) return;
            if (byteCount <= 512)
            {
                Span<byte> tmp = stackalloc byte[byteCount];
                Encoding.UTF8.GetBytes(value, tmp);
                WriteBytes(tmp);
            }
            else
            {
                WriteBytes(Encoding.UTF8.GetBytes(value));
            }
        }

        public void WriteQuantizedFloat(float value, float min, float max, float precision)
        {
            Quantization.Quantize(value, min, max, precision, out ulong q, out int bits);
            WriteBits(q, bits);
        }

        public void WriteVector3(NetVector3 value)
        {
            WriteFloat(value.X);
            WriteFloat(value.Y);
            WriteFloat(value.Z);
        }

        public void WriteQuantizedVector3(NetVector3 value, float min, float max, float precision)
        {
            WriteQuantizedFloat(value.X, min, max, precision);
            WriteQuantizedFloat(value.Y, min, max, precision);
            WriteQuantizedFloat(value.Z, min, max, precision);
        }

        public void WriteVector2(NetVector2 value)
        {
            WriteFloat(value.X);
            WriteFloat(value.Y);
        }

        /// <summary>smallest-three 압축 쿼터니언 (2 + 3 * bitsPerComponent 비트).</summary>
        public void WriteQuaternion(NetQuaternion value, int bitsPerComponent = Quantization.DefaultQuaternionBits)
        {
            Quantization.CompressQuaternion(value, bitsPerComponent, out int largest, out uint a, out uint b, out uint c);
            WriteBits((ulong)largest, 2);
            WriteBits(a, bitsPerComponent);
            WriteBits(b, bitsPerComponent);
            WriteBits(c, bitsPerComponent);
        }

        public void WritePlayerRef(PlayerRef player) => WriteVarUInt((ulong)player.RawValue);
    }
}
