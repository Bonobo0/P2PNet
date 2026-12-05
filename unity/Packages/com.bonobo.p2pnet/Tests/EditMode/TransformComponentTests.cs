using NUnit.Framework;
using UnityEngine;

namespace P2PNet.Tests
{
    /// <summary>NetworkTransform / NetworkRigidbody 상태와 Tick 훅 (네트워크 없이).</summary>
    public class TransformComponentTests
    {
        private GameObject _a;
        private GameObject _b;

        [TearDown]
        public void TearDown()
        {
            if (_a != null) Object.DestroyImmediate(_a);
            if (_b != null) Object.DestroyImmediate(_b);
        }

        private static GameObject Create(string name, bool rigidbody = false)
        {
            var go = new GameObject(name);
            go.AddComponent<NetworkObject>();
            go.AddComponent<NetworkTransform>();
            if (rigidbody) go.AddComponent<NetworkRigidbody>();
            return go;
        }

        private static byte[] StateOf(GameObject go)
        {
            var writer = new BitWriter();
            go.GetComponent<NetworkObject>().WriteState(writer);
            return writer.ToArray();
        }

        [Test]
        public void State_RoundTrips_AndReadStateMovesTheTransform()
        {
            _a = Create("A");
            _b = Create("B");
            _a.transform.localPosition = new Vector3(1.234f, -5f, 300f);
            _a.transform.localRotation = Quaternion.Euler(0f, 90f, 30f);

            _b.GetComponent<NetworkObject>().ReadState(new BitReader(StateOf(_a)), new Tick(1));

            Assert.Less(Vector3.Distance(_a.transform.localPosition, _b.transform.localPosition), 0.011f);
            Assert.Less(Quaternion.Angle(_a.transform.localRotation, _b.transform.localRotation), 0.5f);
        }

        [Test]
        public void TickHooks_RestoreSimulationStateBeforeTick_AndSnapAfterTick()
        {
            _a = Create("A");
            var hooks = (INetworkTickHooks)_a.GetComponent<NetworkTransform>();
            var nt = _a.GetComponent<NetworkTransform>();

            // Tick: FixedUpdateNetwork가 움직인 결과를 AfterTick이 캡처하고 네트워크 정밀도(0.01)로 맞춥니다.
            hooks.BeforeTick();
            _a.transform.localPosition = new Vector3(1.23456f, 0f, 0f);
            hooks.AfterTick();
            Assert.AreEqual(1.23f, nt.SimulatedPosition.x, 0.0001f);
            Assert.AreEqual(1.23f, _a.transform.localPosition.x, 0.0001f);

            // 렌더 보간이 Transform을 바꿔도 다음 Tick 전에 시뮬레이션 상태로 돌아갑니다.
            _a.transform.localPosition = new Vector3(0.5f, 0f, 0f);
            hooks.BeforeTick();
            Assert.AreEqual(1.23f, _a.transform.localPosition.x, 0.0001f);
        }

        [Test]
        public void Teleport_ChangesKey_AndProxyDoesNotInterpolateAcrossIt()
        {
            _a = Create("A");
            _b = Create("Proxy");
            var nt = _a.GetComponent<NetworkTransform>();
            _a.transform.localPosition = Vector3.zero;
            ((INetworkTickHooks)nt).AfterTick();
            var before = StateOf(_a);
            nt.Teleport(new Vector3(100f, 0f, 0f), Quaternion.identity);
            var after = StateOf(_a);

            var proxy = _b.GetComponent<NetworkObject>();
            proxy.InterpolateStates(before, after, 0.25f);
            Assert.AreEqual(100f, _b.transform.localPosition.x, 0.01f); // 순간이동은 바로 옮김

            ((INetworkTickHooks)nt).AfterTick();
            _a.transform.localPosition = new Vector3(110f, 0f, 0f);
            ((INetworkTickHooks)nt).AfterTick();
            proxy.InterpolateStates(after, StateOf(_a), 0.5f);
            Assert.AreEqual(105f, _b.transform.localPosition.x, 0.01f); // 같은 key 사이는 보간
        }

        [Test]
        public void Rigidbody_State_RoundTrips_AndUnspawnedBodyIsTreatedAsProxy()
        {
            _a = Create("Body", rigidbody: true);
            var body = _a.GetComponent<Rigidbody>();
            Assert.IsFalse(body.isKinematic);

            // 스폰되지 않은(시뮬레이션하지 않는) 오브젝트는 프록시처럼 kinematic으로 고정됩니다.
            _a.GetComponent<NetworkRigidbody>().Render();
            Assert.IsTrue(body.isKinematic);

            var state = StateOf(_a);
            _b = Create("Copy", rigidbody: true);
            Assert.DoesNotThrow(() => _b.GetComponent<NetworkObject>().ReadState(new BitReader(state), new Tick(1)));
            // 양자화 격자 때문에 0은 정확히 0이 아니라 1e-6 정도로 복원됩니다.
            Assert.Less(_b.GetComponent<NetworkRigidbody>().SimulatedVelocity.magnitude, 0.001f);
        }
    }
}
