using System;
using NUnit.Framework;

namespace P2PNet.Tests
{
    /// <summary>
    /// Unity(Mono/.NET Standard 2.1) 런타임에서 프로토콜 직렬화가 .NET과 같은 결과를 내는지 확인합니다.
    /// 상세 케이스는 dotnet/P2PNet.Core.Tests에 있고, 여기서는 런타임 차이가 날 수 있는 부분만 봅니다.
    /// </summary>
    public class ProtocolTests
    {
        [Test]
        public void BitStream_RoundTrip_OnUnityRuntime()
        {
            var w = BitWriter.Rent();
            w.WriteBool(true);
            w.WriteVarInt(-123456789);
            w.WriteFloat(1.5f);
            w.WriteString("파티 게임 🎉");
            w.WriteQuantizedVector3(new NetVector3(1.234f, -5f, 100f), -512f, 512f, 0.001f);
            w.WriteQuaternion(NetQuaternion.Identity);
            byte[] bytes = w.ToArray();
            BitWriter.Return(w);

            var r = new BitReader(bytes);
            Assert.IsTrue(r.ReadBool());
            Assert.AreEqual(-123456789L, r.ReadVarInt());
            Assert.AreEqual(1.5f, r.ReadFloat());
            Assert.AreEqual("파티 게임 🎉", r.ReadString());
            var v = r.ReadQuantizedVector3(-512f, 512f, 0.001f);
            Assert.AreEqual(1.234f, v.X, 0.0006f);
            Assert.AreEqual(-5f, v.Y, 0.0006f);
            Assert.AreEqual(100f, v.Z, 0.0006f);
            Assert.Less(NetQuaternion.AngleDegrees(NetQuaternion.Identity, r.ReadQuaternion()), 0.01f);
        }

        [Test]
        public void WireFormat_MatchesDotNet()
        {
            // dotnet 테스트와 같은 입력의 바이트 결과를 고정해 두어 두 런타임의 와이어 포맷이 같음을 보장합니다.
            var w = new BitWriter();
            w.WriteBits(5, 3);
            w.WriteVarUInt(300);
            w.WriteString("ab");
            CollectionAssert.AreEqual(new byte[] { 0x65, 0x15, 0x18, 0x08, 0x13, 0x03 }, w.ToArray());
        }

        [Test]
        public void ControlMessage_RoundTrip_AndGarbageRejected()
        {
            var msg = new HostMigrationMessage { NewHost = new PlayerRef(2), OldHost = new PlayerRef(1) };
            byte[] bytes = ControlCodec.Encode(msg, 5);
            Assert.IsTrue(ControlCodec.TryDecode(bytes, 0, bytes.Length, out var header, out var decoded));
            Assert.AreEqual(5u, header.Epoch);
            Assert.AreEqual(new PlayerRef(2), ((HostMigrationMessage)decoded).NewHost);

            var rng = new Random(7);
            var garbage = new byte[64];
            for (int i = 0; i < 2000; i++)
            {
                rng.NextBytes(garbage);
                ControlCodec.TryDecode(garbage, 0, rng.Next(0, garbage.Length), out _, out _);
            }
        }
    }
}
