using UnityEngine;

namespace P2PNet.Samples.PartyDemo
{
    /// <summary>플레이어 입력 한 Tick: 이동 방향(-127..127 양자화). 2바이트.</summary>
    public struct PartyInput : INetworkInput
    {
        public sbyte MoveX;
        public sbyte MoveZ;

        public Vector2 Move => new Vector2(MoveX, MoveZ) / 127f;

        public static PartyInput FromMove(Vector2 move)
        {
            move = Vector2.ClampMagnitude(move, 1f);
            return new PartyInput
            {
                MoveX = (sbyte)Mathf.RoundToInt(move.x * 127f),
                MoveZ = (sbyte)Mathf.RoundToInt(move.y * 127f),
            };
        }

        public void Write(BitWriter writer)
        {
            writer.WriteByte((byte)MoveX);
            writer.WriteByte((byte)MoveZ);
        }

        public void Read(BitReader reader)
        {
            MoveX = (sbyte)reader.ReadByte();
            MoveZ = (sbyte)reader.ReadByte();
        }
    }
}
