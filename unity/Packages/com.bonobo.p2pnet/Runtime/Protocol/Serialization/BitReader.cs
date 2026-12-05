using System;
using System.Text;

namespace P2PNet
{
    /// <summary>
    /// <see cref="BitWriter"/>로 쓴 데이터를 읽습니다.
    /// 데이터가 부족하거나 값이 한계를 넘으면 <see cref="ProtocolException"/>을 던집니다.
    /// </summary>
    public sealed class BitReader
    {
        private byte[] _buffer;
        private int _startBit;
        private int _endBit;
        private int _bitPosition;

        public BitReader() { }

        public BitReader(byte[] data) : this(data, 0, data?.Length ?? 0) { }

        public BitReader(byte[] data, int offset, int length) => SetBuffer(data, offset, length);

        public void SetBuffer(byte[] data, int offset, int length)
        {
            if (data == null) throw new ArgumentNullException(nameof(data));
            if (offset < 0 || length < 0 || offset + length > data.Length) throw new ArgumentOutOfRangeException(nameof(length));
            _buffer = data;
            _startBit = offset * 8;
            _endBit = (offset + length) * 8;
            _bitPosition = _startBit;
        }

        /// <summary>남은 비트 수.</summary>
        public int RemainingBits => _endBit - _bitPosition;

        /// <summary>남은 바이트 수(올림 없이 정수 바이트).</summary>
        public int RemainingBytes => RemainingBits >> 3;

        /// <summary>시작 위치 기준 현재 비트 오프셋.</summary>
        public int BitPosition => _bitPosition - _startBit;

        private void Require(int bits)
        {
            if (bits > RemainingBits) throw new ProtocolException($"Unexpected end of data (need {bits} bits, have {RemainingBits})");
        }

        public ulong ReadBits(int bits)
        {
            if ((uint)bits > 64) throw new ProtocolException("Invalid bit count");
            if (bits == 0) return 0;
            Require(bits);
            ulong result = 0;
            int shift = 0;
            while (bits > 0)
            {
                int byteIndex = _bitPosition >> 3;
                int bitOffset = _bitPosition & 7;
                int take = Math.Min(8 - bitOffset, bits);
                ulong chunk = (ulong)((_buffer[byteIndex] >> bitOffset) & ((1 << take) - 1));
                result |= chunk << shift;
                shift += take;
                bits -= take;
                _bitPosition += take;
            }
            return result;
        }

        public bool ReadBool() => ReadBits(1) != 0;
        public byte ReadByte() => (byte)ReadBits(8);
        public ushort ReadUInt16() => (ushort)ReadBits(16);
        public short ReadInt16() => (short)(ushort)ReadBits(16);
        public uint ReadUInt32() => (uint)ReadBits(32);
        public int ReadInt32() => (int)(uint)ReadBits(32);
        public ulong ReadUInt64() => ReadBits(64);
        public long ReadInt64() => (long)ReadBits(64);
        public float ReadFloat() => BitConverter.Int32BitsToSingle((int)(uint)ReadBits(32));
        public double ReadDouble() => BitConverter.Int64BitsToDouble((long)ReadBits(64));

        public ulong ReadVarUInt()
        {
            ulong result = 0;
            for (int shift = 0; shift < 70; shift += 7)
            {
                ulong b = ReadBits(8);
                if (shift == 63 && b > 1) throw new ProtocolException("VarUInt overflow");
                result |= (b & 0x7F) << shift;
                if ((b & 0x80) == 0) return result;
            }
            throw new ProtocolException("VarUInt too long");
        }

        public long ReadVarInt()
        {
            ulong raw = ReadVarUInt();
            return (long)(raw >> 1) ^ -(long)(raw & 1);
        }

        /// <summary>varint를 읽고 [0, max] 범위를 검사합니다.</summary>
        public int ReadVarUIntBounded(int max)
        {
            ulong value = ReadVarUInt();
            if (value > (ulong)max) throw new ProtocolException($"Value {value} exceeds limit {max}");
            return (int)value;
        }

        public uint ReadVarUInt32()
        {
            ulong value = ReadVarUInt();
            if (value > uint.MaxValue) throw new ProtocolException("VarUInt32 overflow");
            return (uint)value;
        }

        public int ReadRangedInt(int min, int max)
        {
            int bits = Quantization.BitsRequired((ulong)((long)max - min));
            ulong raw = ReadBits(bits);
            long value = (long)raw + min;
            if (value > max) throw new ProtocolException("Ranged int out of range");
            return (int)value;
        }

        public void AlignToByte()
        {
            int pad = (8 - ((_bitPosition - _startBit) & 7)) & 7;
            if (pad > 0) ReadBits(pad);
        }

        public void ReadBytes(Span<byte> destination)
        {
            Require(destination.Length * 8);
            if ((_bitPosition & 7) == 0)
            {
                new ReadOnlySpan<byte>(_buffer, _bitPosition >> 3, destination.Length).CopyTo(destination);
                _bitPosition += destination.Length * 8;
                return;
            }
            for (int i = 0; i < destination.Length; i++) destination[i] = (byte)ReadBits(8);
        }

        public byte[] ReadBytesWithLength(int maxLength)
        {
            int length = ReadVarUIntBounded(maxLength);
            Require(length * 8);
            var result = new byte[length];
            ReadBytes(result);
            return result;
        }

        /// <summary>현재 위치부터 끝까지를 바이트 정렬된 상태로 가리키는 span. 정렬되어 있지 않으면 예외.</summary>
        public ReadOnlySpan<byte> RemainingAlignedSpan()
        {
            if ((_bitPosition & 7) != 0) throw new ProtocolException("Reader is not byte aligned");
            return new ReadOnlySpan<byte>(_buffer, _bitPosition >> 3, (_endBit - _bitPosition) >> 3);
        }

        /// <summary>
        /// 정렬된 상태에서 다음 byteCount 바이트를 destination이 가리키게 하고(복사 없음) 그만큼 건너뜁니다.
        /// 길이 접두사로 나눈 하위 블록(예: 오브젝트 상태 안의 behaviour별 상태)을 따로 읽을 때 씁니다.
        /// </summary>
        public void ReadSlice(int byteCount, BitReader destination)
        {
            if (destination == null) throw new ArgumentNullException(nameof(destination));
            if (byteCount < 0) throw new ProtocolException("Negative slice length");
            if ((_bitPosition & 7) != 0) throw new ProtocolException("Reader is not byte aligned");
            Require(byteCount * 8);
            destination.SetBuffer(_buffer, _bitPosition >> 3, byteCount);
            _bitPosition += byteCount * 8;
        }

        /// <summary>정렬된 상태에서 n 바이트를 건너뜁니다.</summary>
        public void SkipBytes(int count)
        {
            Require(count * 8);
            _bitPosition += count * 8;
        }

        public string ReadString(int maxBytes = BitWriter.DefaultMaxStringBytes)
        {
            ulong header = ReadVarUInt();
            if (header == 0) return null;
            ulong length = header - 1;
            if (length > (ulong)maxBytes) throw new ProtocolException($"String too long ({length} > {maxBytes})");
            int byteCount = (int)length;
            if (byteCount == 0) return string.Empty;
            Require(byteCount * 8);
            if ((_bitPosition & 7) == 0)
            {
                string aligned;
                try
                {
                    aligned = StrictUtf8.GetString(_buffer, _bitPosition >> 3, byteCount);
                }
                catch (ArgumentException)
                {
                    throw new ProtocolException("Invalid UTF-8 string");
                }
                _bitPosition += byteCount * 8;
                return aligned;
            }
            byte[] tmp = new byte[byteCount];
            ReadBytes(tmp);
            try
            {
                return StrictUtf8.GetString(tmp);
            }
            catch (ArgumentException)
            {
                throw new ProtocolException("Invalid UTF-8 string");
            }
        }

        private static readonly Encoding StrictUtf8 = new UTF8Encoding(false, true);

        public float ReadQuantizedFloat(float min, float max, float precision)
        {
            int bits = Quantization.BitsRequired(min, max, precision);
            return Quantization.Dequantize(ReadBits(bits), min, max, precision);
        }

        public NetVector3 ReadVector3() => new NetVector3(ReadFloat(), ReadFloat(), ReadFloat());

        public NetVector3 ReadQuantizedVector3(float min, float max, float precision)
        {
            float x = ReadQuantizedFloat(min, max, precision);
            float y = ReadQuantizedFloat(min, max, precision);
            float z = ReadQuantizedFloat(min, max, precision);
            return new NetVector3(x, y, z);
        }

        public NetVector2 ReadVector2() => new NetVector2(ReadFloat(), ReadFloat());

        public NetQuaternion ReadQuaternion(int bitsPerComponent = Quantization.DefaultQuaternionBits)
        {
            int largest = (int)ReadBits(2);
            uint a = (uint)ReadBits(bitsPerComponent);
            uint b = (uint)ReadBits(bitsPerComponent);
            uint c = (uint)ReadBits(bitsPerComponent);
            return Quantization.DecompressQuaternion(largest, a, b, c, bitsPerComponent);
        }

        public PlayerRef ReadPlayerRef()
        {
            ulong raw = ReadVarUInt();
            if (raw > PlayerRef.MaxRawValue) throw new ProtocolException("PlayerRef out of range");
            return new PlayerRef((int)raw);
        }
    }
}
