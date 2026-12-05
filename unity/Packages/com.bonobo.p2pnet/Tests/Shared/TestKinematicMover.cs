using UnityEngine;

namespace P2PNet.Tests
{
    /// <summary>
    /// 테스트용: kinematic Rigidbody를 Tick마다 MovePosition으로 +X 방향 <see cref="Step"/>만큼 옮깁니다(파티 데모 플레이어와 같은 방식).
    /// Step은 일부러 네트워크 정밀도(0.01)에 맞지 않는 값이라, 매 Tick NetworkTransform 스냅으로 Transform이 조금씩 바뀝니다.
    /// </summary>
    [RequireComponent(typeof(Rigidbody))]
    public sealed class TestKinematicMover : NetworkBehaviour
    {
        public const float Step = 0.1417f;

        public int SimulatedTicks;
        private Rigidbody _body;

        public override void Spawned() => _body = GetComponent<Rigidbody>();

        public override void FixedUpdateNetwork()
        {
            SimulatedTicks++;
            _body.MovePosition(transform.position + Vector3.right * Step);
        }
    }
}
