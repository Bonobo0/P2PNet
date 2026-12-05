using Xunit.Abstractions;

namespace P2PNet.Core.Tests.Protocol;

public class BitStreamTests(ITestOutputHelper output)
{
    private static BitReader ReaderOf(BitWriter writer)
    {
        var bytes = writer.ToArray();
        return new BitReader(bytes, 0, bytes.Length);
    }

    [Fact]
    public void ReadSlice_PointsIntoSameBuffer_AndValidates()
    {
        var w = new BitWriter();
        w.WriteByte(0xEE); // 슬라이스 앞 오프셋
        w.WriteBytesWithLength(new byte[] { 1, 2, 3 }, 16);
        w.WriteBytesWithLength(new byte[] { 4 }, 16);
        var bytes = w.ToArray();
        var r = new BitReader(bytes, 0, bytes.Length);
        var slice = new BitReader();

        Assert.Equal(0xEE, r.ReadByte());
        r.ReadSlice(r.ReadVarUIntBounded(16), slice);
        Assert.Equal(3, slice.RemainingBytes);
        Assert.Equal(1, slice.ReadByte());
        Assert.Equal(2, slice.ReadByte());
        Assert.Equal(3, slice.ReadByte());
        Assert.Throws<ProtocolException>(() => slice.ReadByte()); // 슬라이스 밖은 읽을 수 없음

        r.ReadSlice(r.ReadVarUIntBounded(16), slice);
        Assert.Equal(4, slice.ReadByte());
        Assert.Equal(0, r.RemainingBits);

        var r2 = new BitReader(bytes, 0, bytes.Length);
        r2.ReadBool();
        Assert.Throws<ProtocolException>(() => r2.ReadSlice(1, slice)); // 정렬 안 됨
        var r3 = new BitReader(bytes, 0, 2);
        Assert.Throws<ProtocolException>(() => r3.ReadSlice(5, slice)); // 데이터 부족
    }

    [Fact]
    public void MixedPrimitives_RoundTrip_WithUnalignedPositions()
    {
        var w = new BitWriter(4);
        w.WriteBool(true);
        w.WriteBits(5, 3);
        w.WriteByte(0xAB);
        w.WriteInt16(-12345);
        w.WriteUInt32(0xDEADBEEF);
        w.WriteInt64(long.MinValue);
        w.WriteFloat(-3.25f);
        w.WriteDouble(Math.PI);
        w.WriteBits(ulong.MaxValue, 64);
        w.WriteBytes(new byte[] { 1, 2, 3 });
        w.AlignToByte();
        w.WriteBytes(new byte[] { 9, 8, 7 });

        var r = ReaderOf(w);
        Assert.True(r.ReadBool());
        Assert.Equal(5UL, r.ReadBits(3));
        Assert.Equal(0xAB, r.ReadByte());
        Assert.Equal(-12345, r.ReadInt16());
        Assert.Equal(0xDEADBEEF, r.ReadUInt32());
        Assert.Equal(long.MinValue, r.ReadInt64());
        Assert.Equal(-3.25f, r.ReadFloat());
        Assert.Equal(Math.PI, r.ReadDouble());
        Assert.Equal(ulong.MaxValue, r.ReadBits(64));
        var buf = new byte[3];
        r.ReadBytes(buf);
        Assert.Equal(new byte[] { 1, 2, 3 }, buf);
        r.AlignToByte();
        r.ReadBytes(buf);
        Assert.Equal(new byte[] { 9, 8, 7 }, buf);
        Assert.True(r.RemainingBits < 8);
    }

    [Theory]
    [InlineData(0UL, 1)]
    [InlineData(127UL, 1)]
    [InlineData(128UL, 2)]
    [InlineData(16383UL, 2)]
    [InlineData(16384UL, 3)]
    [InlineData(uint.MaxValue, 5)]
    [InlineData(ulong.MaxValue, 10)]
    public void VarUInt_Boundaries(ulong value, int expectedBytes)
    {
        var w = new BitWriter();
        w.WriteVarUInt(value);
        Assert.Equal(expectedBytes, w.ByteLength);
        Assert.Equal(value, ReaderOf(w).ReadVarUInt());
    }

    [Theory]
    [InlineData(0L)]
    [InlineData(-1L)]
    [InlineData(1L)]
    [InlineData(-64L)]
    [InlineData(63L)]
    [InlineData(long.MinValue)]
    [InlineData(long.MaxValue)]
    public void VarInt_ZigZag_RoundTrip(long value)
    {
        var w = new BitWriter();
        w.WriteVarInt(value);
        Assert.Equal(value, ReaderOf(w).ReadVarInt());
    }

    [Fact]
    public void VarInt_SmallNegativeIsOneByte()
    {
        var w = new BitWriter();
        w.WriteVarInt(-5);
        Assert.Equal(1, w.ByteLength);
    }

    [Fact]
    public void VarUInt_Overlong_IsRejected()
    {
        var bytes = Enumerable.Repeat((byte)0xFF, 11).ToArray();
        Assert.Throws<ProtocolException>(() => new BitReader(bytes).ReadVarUInt());
    }

    [Fact]
    public void Strings_RoundTrip_IncludingNullEmptyAndUnicode()
    {
        var w = new BitWriter();
        w.WriteBool(true); // 정렬되지 않은 위치에서 문자열 쓰기
        w.WriteString(null);
        w.WriteString("");
        w.WriteString("파티 게임 🎉");
        w.WriteString(new string('a', 256));

        var r = ReaderOf(w);
        Assert.True(r.ReadBool());
        Assert.Null(r.ReadString());
        Assert.Equal("", r.ReadString());
        Assert.Equal("파티 게임 🎉", r.ReadString());
        Assert.Equal(new string('a', 256), r.ReadString());
    }

    [Fact]
    public void Strings_OverLimit_WriteThrows_ReadRejects()
    {
        var w = new BitWriter();
        Assert.Throws<ArgumentException>(() => w.WriteString(new string('a', 11), 10));

        w.WriteString(new string('a', 20), 20);
        Assert.Throws<ProtocolException>(() => ReaderOf(w).ReadString(10));
    }

    [Fact]
    public void Strings_InvalidUtf8_IsRejected()
    {
        var bytes = new byte[] { 3, 0xC3, 0x28 }; // length 2 + 잘못된 UTF-8 시퀀스
        Assert.Throws<ProtocolException>(() => new BitReader(bytes).ReadString());
    }

    [Fact]
    public void ReadPastEnd_Throws()
    {
        var r = new BitReader(new byte[] { 1 });
        r.ReadBits(7);
        Assert.Throws<ProtocolException>(() => r.ReadBits(2));
        Assert.Throws<ProtocolException>(() => new BitReader(new byte[] { 10 }).ReadBytesWithLength(100));
    }

    [Fact]
    public void RangedInt_UsesMinimalBits_AndClamps()
    {
        var w = new BitWriter();
        w.WriteRangedInt(5, 0, 7);     // 3 bits
        w.WriteRangedInt(-3, -4, 3);   // 3 bits
        w.WriteRangedInt(100, 0, 10);  // clamp → 10, 4 bits
        Assert.Equal(10, w.BitLength);
        var r = ReaderOf(w);
        Assert.Equal(5, r.ReadRangedInt(0, 7));
        Assert.Equal(-3, r.ReadRangedInt(-4, 3));
        Assert.Equal(10, r.ReadRangedInt(0, 10));
    }

    [Theory]
    [InlineData(0f)]
    [InlineData(-500f)]
    [InlineData(500f)]
    [InlineData(123.456f)]
    [InlineData(-0.004f)]
    public void QuantizedFloat_ErrorWithinHalfPrecision(float value)
    {
        const float min = -500f, max = 500f, precision = 0.01f;
        var w = new BitWriter();
        w.WriteQuantizedFloat(value, min, max, precision);
        Assert.Equal(17, w.BitLength); // 100000 steps → 17 bits
        float read = ReaderOf(w).ReadQuantizedFloat(min, max, precision);
        Assert.InRange(Math.Abs(read - value), 0f, precision / 2f + 1e-4f);
    }

    [Fact]
    public void QuantizedFloat_ClampsOutOfRangeAndNaN()
    {
        var w = new BitWriter();
        w.WriteQuantizedFloat(9999f, -10f, 10f, 0.1f);
        w.WriteQuantizedFloat(-9999f, -10f, 10f, 0.1f);
        w.WriteQuantizedFloat(float.NaN, -10f, 10f, 0.1f);
        var r = ReaderOf(w);
        Assert.Equal(10f, r.ReadQuantizedFloat(-10f, 10f, 0.1f), 3);
        Assert.Equal(-10f, r.ReadQuantizedFloat(-10f, 10f, 0.1f), 3);
        Assert.Equal(-10f, r.ReadQuantizedFloat(-10f, 10f, 0.1f), 3);
    }

    [Fact]
    public void Quaternion_SmallestThree_AccurateWithin_HalfDegree()
    {
        var rng = new Random(1234);
        float maxError = 0f;
        for (int i = 0; i < 5000; i++)
        {
            var q = new NetQuaternion(
                (float)(rng.NextDouble() * 2 - 1),
                (float)(rng.NextDouble() * 2 - 1),
                (float)(rng.NextDouble() * 2 - 1),
                (float)(rng.NextDouble() * 2 - 1)).Normalized();
            var w = new BitWriter();
            w.WriteQuaternion(q);
            Assert.Equal(32, w.BitLength);
            var read = ReaderOf(w).ReadQuaternion();
            maxError = Math.Max(maxError, NetQuaternion.AngleDegrees(q, read));
        }
        output.WriteLine($"smallest-three 10bit max error: {maxError:0.000} deg");
        Assert.True(maxError < 0.5f, $"max error {maxError}");
    }

    [Fact]
    public void Quaternion_IdentityAndNegatedAreEquivalent()
    {
        var w = new BitWriter();
        w.WriteQuaternion(NetQuaternion.Identity);
        w.WriteQuaternion(new NetQuaternion(0, 0, 0, -1));
        var r = ReaderOf(w);
        Assert.True(NetQuaternion.AngleDegrees(NetQuaternion.Identity, r.ReadQuaternion()) < 0.01f);
        Assert.True(NetQuaternion.AngleDegrees(NetQuaternion.Identity, r.ReadQuaternion()) < 0.01f);
    }

    [Fact]
    public void WireFormat_IsStable()
    {
        // Unity EditMode ProtocolTests.WireFormat_MatchesDotNet 과 같은 기대값입니다.
        var w = new BitWriter();
        w.WriteBits(5, 3);
        w.WriteVarUInt(300);
        w.WriteString("ab");
        Assert.Equal(new byte[] { 0x65, 0x15, 0x18, 0x08, 0x13, 0x03 }, w.ToArray());
    }

    [Fact]
    public void Pool_ReturnsResetWriters()
    {
        var w = BitWriter.Rent();
        w.WriteUInt32(123);
        BitWriter.Return(w);
        var again = BitWriter.Rent();
        Assert.Same(w, again);
        Assert.Equal(0, again.BitLength);
        again.WriteBits(1, 1);
        Assert.Equal(new byte[] { 1 }, again.ToArray());
        BitWriter.Return(again);
    }

    [Fact]
    public void TransformSizes_Report()
    {
        var w = new BitWriter();
        w.WriteQuantizedVector3(new NetVector3(12.3f, 1.5f, -40f), -512f, 512f, 0.001f);
        int positionBits = w.BitLength;
        w.WriteQuaternion(NetQuaternion.Identity);
        output.WriteLine($"quantized position (±512m, 1mm): {positionBits} bits; + rotation: {w.BitLength} bits = {w.ByteLength} bytes (raw floats: 28 bytes)");
        Assert.True(w.ByteLength <= 12);
    }
}
