using UnityEngine;

namespace P2PNet.Tests
{
    /// <summary>테스트용 입력: X축 이동 방향.</summary>
    public struct TestMoveInput : INetworkInput
    {
        public sbyte Dx;

        public void Write(BitWriter writer) => writer.WriteByte((byte)Dx);
        public void Read(BitReader reader) => Dx = (sbyte)reader.ReadByte();
    }

    /// <summary>
    /// 테스트용 플레이어: Input Authority의 입력으로 X(정수, 0.1 단위)를 움직입니다.
    /// 정수 상태라 호스트와 클라이언트 예측이 비트 단위로 같습니다.
    /// 상태 레이아웃(behaviour 하나, varint X)은 PlayMode 테스트의 Core 봇(BotMover)과 맞춰야 합니다.
    /// </summary>
    public sealed class TestMoverBehaviour : NetworkBehaviour, IInterpolatedBehaviour
    {
        public const float UnitsPerStep = 0.1f;

        public int X;
        public int SimulatedTicks;
        public int SpawnedCalls;
        public int DespawnedCalls;

        public override void Spawned()
        {
            SpawnedCalls++;
            Apply(X);
        }

        public override void Despawned(NetworkManager runner) => DespawnedCalls++;

        public override void FixedUpdateNetwork()
        {
            SimulatedTicks++;
            if (GetInput(out TestMoveInput input)) X += input.Dx;
            Apply(X);
        }

        public override void WriteState(BitWriter writer) => writer.WriteVarInt(X);

        public override void ReadState(BitReader reader)
        {
            X = (int)reader.ReadVarInt();
            Apply(X);
        }

        public void Interpolate(BitReader from, BitReader to, float alpha)
        {
            float a = (int)from.ReadVarInt();
            float b = (int)to.ReadVarInt();
            transform.position = new Vector3(Mathf.Lerp(a, b, alpha) * UnitsPerStep, 0f, 0f);
        }

        private void Apply(int x) => transform.position = new Vector3(x * UnitsPerStep, 0f, 0f);
    }
}
