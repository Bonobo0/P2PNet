using UnityEngine;

namespace P2PNet.Tests
{
    /// <summary>테스트용: 위치를 복제하고 프록시에서 보간하는 behaviour.</summary>
    public sealed class TestPositionBehaviour : NetworkBehaviour, IInterpolatedBehaviour
    {
        public const float Range = 100f;
        public const float Precision = 0.01f;

        public Vector3 Position;

        public override void WriteState(BitWriter writer) => writer.WriteQuantizedVector3(Position, -Range, Range, Precision);

        public override void ReadState(BitReader reader)
        {
            Position = reader.ReadQuantizedUnityVector3(-Range, Range, Precision);
            transform.localPosition = Position;
        }

        public void Interpolate(BitReader from, BitReader to, float alpha)
        {
            var a = from.ReadQuantizedUnityVector3(-Range, Range, Precision);
            var b = to.ReadQuantizedUnityVector3(-Range, Range, Precision);
            transform.localPosition = Vector3.Lerp(a, b, alpha);
        }
    }
}
