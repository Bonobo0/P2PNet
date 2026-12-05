namespace P2PNet.Tests
{
    /// <summary>테스트용: 정수 하나를 복제하는 behaviour.</summary>
    public sealed class TestCounterBehaviour : NetworkBehaviour
    {
        public int Value;
        public int ReadCount;

        public override void WriteState(BitWriter writer)
        {
            base.WriteState(writer);
            writer.WriteVarInt(Value);
        }

        public override void ReadState(BitReader reader)
        {
            base.ReadState(reader);
            Value = (int)reader.ReadVarInt();
            ReadCount++;
        }
    }
}
