namespace P2PNet.Tests
{
    /// <summary>테스트용: 예측 판정에서 빠지는 표현용 상태(정수 하나).</summary>
    public sealed class TestCosmeticBehaviour : NetworkBehaviour
    {
        public int Frame;

        public override bool ComparePrediction => false;

        public override void WriteState(BitWriter writer) => writer.WriteVarInt(Frame);

        public override void ReadState(BitReader reader) => Frame = (int)reader.ReadVarInt();
    }
}
