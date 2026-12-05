using System.Collections.Generic;
using System.Text.RegularExpressions;
using NUnit.Framework;
using P2PNet.Editor;
using UnityEngine;
using UnityEngine.TestTools;

namespace P2PNet.Tests
{
    public class UnityLayerTests
    {
        private readonly List<Object> _created = new List<Object>();

        [TearDown]
        public void TearDown()
        {
            foreach (var obj in _created)
                if (obj != null) Object.DestroyImmediate(obj);
            _created.Clear();
        }

        private NetworkObject CreateObject(string name)
        {
            var go = new GameObject(name);
            _created.Add(go);
            var obj = go.AddComponent<NetworkObject>();
            go.AddComponent<TestCounterBehaviour>();
            var child = new GameObject("Child");
            child.transform.SetParent(go.transform, false);
            child.AddComponent<TestPositionBehaviour>();
            return obj;
        }

        private static byte[] StateOf(NetworkObject obj)
        {
            var writer = new BitWriter();
            obj.WriteState(writer);
            return writer.ToArray();
        }

        [Test]
        public void PrefabId_FromGuid_IsStable_Baked_AndCaseInsensitive()
        {
            const string guid = "3f2a9c0d1b7e4a56b8c9d0e1f2a3b4c5";
            uint id = NetworkPrefabId.FromGuid(guid);
            Assert.AreEqual(id, NetworkPrefabId.FromGuid(guid.ToUpperInvariant()));
            Assert.IsTrue(NetworkPrefabId.IsBaked(id));
            Assert.AreNotEqual(id, NetworkPrefabId.FromGuid("3f2a9c0d1b7e4a56b8c9d0e1f2a3b4c6"));
            // FNV-1a 32("a") = 0xE40C292C (표준 테스트 벡터, 최상위 비트가 이미 1)
            Assert.AreEqual(0xE40C292Cu, NetworkPrefabId.FromGuid("a"));
        }

        [Test]
        public void PrefabRegistry_Register_ValidatesIds_AndLooksUpBothWays()
        {
            var a = CreateObject("A");
            var b = CreateObject("B");
            var registry = new NetworkPrefabRegistry();
            registry.Register(a, 1);
            registry.Register(a, 1); // 같은 쌍은 다시 등록해도 됨
            Assert.Throws<System.ArgumentOutOfRangeException>(() => registry.Register(b, 0));
            Assert.Throws<System.ArgumentOutOfRangeException>(() => registry.Register(b, NetworkPrefabId.BakedBit | 5));
            Assert.Throws<System.ArgumentException>(() => registry.Register(b, 1)); // id 충돌
            Assert.Throws<System.ArgumentException>(() => registry.Register(a, 2)); // 같은 프리팹 다른 id
            registry.Register(b, 2);

            Assert.IsTrue(registry.TryGetPrefab(2, out var found));
            Assert.AreSame(b, found);
            Assert.IsTrue(registry.TryGetId(a, out uint id));
            Assert.AreEqual(1u, id);
            Assert.IsTrue(registry.Unregister(1));
            Assert.IsFalse(registry.TryGetId(a, out _));
        }

        [Test]
        public void Baker_BuildEntries_UsesGuidIds_AndSkipsDuplicates()
        {
            var a = CreateObject("A");
            var b = CreateObject("B");
            var infos = new List<NetworkPrefabTableBaker.PrefabInfo>
            {
                new NetworkPrefabTableBaker.PrefabInfo(a, "00000000000000000000000000000001", "Assets/A.prefab"),
                new NetworkPrefabTableBaker.PrefabInfo(b, "00000000000000000000000000000002", "Assets/B.prefab"),
                new NetworkPrefabTableBaker.PrefabInfo(a, "00000000000000000000000000000001", "Assets/A.prefab"),
            };
            var entries = NetworkPrefabTableBaker.BuildEntries(infos, out var errors);
            Assert.AreEqual(0, errors.Count);
            Assert.AreEqual(2, entries.Count);
            Assert.AreEqual(NetworkPrefabId.FromGuid("00000000000000000000000000000001"), entries[0].Id);
            Assert.AreSame(b, entries[1].Prefab);
        }

        /// <summary>같은 기기에서 동시에 실행 중인 인스턴스는 서로 다른 슬롯(= 다른 게스트 기기 ID)을 받습니다.</summary>
        [Test]
        public void InstanceSlot_SecondInstanceGetsNextSlot_AndSlotIsFreedWhenReleased()
        {
            Assert.AreEqual(InstanceSlot.BasePort("com.example.game|Game"), InstanceSlot.BasePort("com.example.game|Game"), "base port must be stable per app");
            Assert.AreNotEqual(InstanceSlot.BasePort("com.example.game|Game"), InstanceSlot.BasePort("com.example.other|Other"));

            // 이 기기에서 연속 3개 포트가 비어 있는 시작 포트를 고릅니다(다른 프로그램이 쓰는 포트와 겹치지 않게).
            int basePort = -1;
            for (int attempt = 0; attempt < 20 && basePort < 0; attempt++)
            {
                int candidate = InstanceSlot.BasePort("p2pnet-test|slot-" + System.Guid.NewGuid());
                Assert.That(candidate, Is.InRange(20000, 40000 - InstanceSlot.MaxSlots));
                if (InstanceSlot.Claim(candidate, 3, out var probe) != 0) continue;
                probe.Stop();
                bool free = true;
                for (int i = 1; i < 3 && free; i++)
                {
                    free = InstanceSlot.TryListen(candidate + i, out var other);
                    other?.Stop();
                }
                if (free) basePort = candidate;
            }
            Assert.GreaterOrEqual(basePort, 0, "no free port range found");

            System.Net.Sockets.TcpListener first = null, second = null, third = null;
            try
            {
                Assert.AreEqual(0, InstanceSlot.Claim(basePort, 3, out first));
                Assert.AreEqual(1, InstanceSlot.Claim(basePort, 3, out second));
                first.Stop();
                first = null;
                Assert.AreEqual(0, InstanceSlot.Claim(basePort, 3, out third), "a freed slot is reused");

                // 모두 사용 중이면 count를 돌려줍니다.
                Assert.AreEqual(2, InstanceSlot.Claim(basePort, 2, out var none));
                Assert.IsNull(none);
            }
            finally
            {
                first?.Stop();
                second?.Stop();
                third?.Stop();
            }
        }

        [Test]
        public void NetConversions_RoundTrip()
        {
            var writer = new BitWriter();
            var position = new Vector3(1.25f, -3.5f, 42f);
            var rotation = Quaternion.Euler(10f, 200f, -30f);
            writer.WriteVector3(position);
            writer.WriteQuantizedVector3(position, -64f, 64f, 0.01f);
            writer.WriteQuaternion(rotation);
            writer.WriteVector2(new Vector2(0.5f, -0.25f));

            var reader = new BitReader(writer.ToArray());
            Assert.AreEqual(position, reader.ReadUnityVector3());
            Assert.Less(Vector3.Distance(position, reader.ReadQuantizedUnityVector3(-64f, 64f, 0.01f)), 0.01f);
            Assert.Less(Quaternion.Angle(rotation, reader.ReadUnityQuaternion()), 0.5f);
            Assert.AreEqual(new Vector2(0.5f, -0.25f), reader.ReadUnityVector2());
            Assert.AreEqual(position, position.ToNet().ToUnity());
        }

        [Test]
        public void NetworkObject_State_SplitsPerBehaviour_InHierarchyOrder()
        {
            var source = CreateObject("Source");
            source.GetComponent<TestCounterBehaviour>().Value = -17;
            source.GetComponentInChildren<TestPositionBehaviour>().Position = new Vector3(1f, 2f, 3f);
            Assert.AreEqual(2, source.Behaviours.Count);

            var target = CreateObject("Target");
            target.ReadState(new BitReader(StateOf(source)), new Tick(5));

            Assert.AreEqual(-17, target.GetComponent<TestCounterBehaviour>().Value);
            var position = target.GetComponentInChildren<TestPositionBehaviour>();
            Assert.Less(Vector3.Distance(new Vector3(1f, 2f, 3f), position.Position), 0.01f);
            Assert.Less(Vector3.Distance(new Vector3(1f, 2f, 3f), position.transform.localPosition), 0.01f);
            Assert.AreSame(target, position.Object);

            // 같은 상태는 같은 바이트 (변경 감지 전제)
            CollectionAssert.AreEqual(StateOf(source), StateOf(source));
        }

        [Test]
        public void NetworkObject_InterpolateStates_OnlyTouchesInterpolatedBehaviours()
        {
            var source = CreateObject("Source");
            var counter = source.GetComponent<TestCounterBehaviour>();
            var mover = source.GetComponentInChildren<TestPositionBehaviour>();
            counter.Value = 1;
            mover.Position = Vector3.zero;
            var from = StateOf(source);
            counter.Value = 2;
            mover.Position = new Vector3(10f, 0f, -4f);
            var to = StateOf(source);

            var proxy = CreateObject("Proxy");
            proxy.InterpolateStates(from, to, 0.5f);
            var proxyMover = proxy.GetComponentInChildren<TestPositionBehaviour>();
            Assert.Less(Vector3.Distance(new Vector3(5f, 0f, -2f), proxyMover.transform.localPosition), 0.02f);
            Assert.AreEqual(Vector3.zero, proxyMover.Position); // 네트워크 상태는 그대로
            Assert.AreEqual(0, proxy.GetComponent<TestCounterBehaviour>().ReadCount);
        }

        [Test]
        public void NetworkObject_ReadState_WithTruncatedData_LogsOnceAndDoesNotThrow()
        {
            var source = CreateObject("Source");
            source.GetComponent<TestCounterBehaviour>().Value = 300;
            var state = StateOf(source);
            var truncated = new byte[2];
            System.Array.Copy(state, truncated, truncated.Length);

            var target = CreateObject("Target");
            LogAssert.Expect(LogType.Error, new Regex("ReadState failed"));
            Assert.DoesNotThrow(() => target.ReadState(new BitReader(truncated), new Tick(1)));
            Assert.DoesNotThrow(() => target.ReadState(new BitReader(truncated), new Tick(2))); // 두 번째는 로그 없음
        }

        [Test]
        public void PredictionMatches_IgnoresCosmeticBehaviours()
        {
            var obj = CreateObject("Predicted");
            var cosmetic = obj.gameObject.AddComponent<TestCosmeticBehaviour>();
            var counter = obj.GetComponent<TestCounterBehaviour>();

            counter.Value = 1;
            cosmetic.Frame = 10;
            var predicted = StateOf(obj);
            cosmetic.Frame = 99; // 표현용 상태만 다름
            var sameGameplay = StateOf(obj);
            counter.Value = 2; // 게임 상태가 다름
            var different = StateOf(obj);

            Assert.IsTrue(obj.PredictionMatches(predicted, sameGameplay));
            Assert.IsFalse(obj.PredictionMatches(predicted, different));
            Assert.IsFalse(obj.PredictionMatches(predicted, new byte[] { 1 })); // 잘못된 데이터는 불일치
        }

        [Test]
        public void InputSink_KeepsLastValue_AndRejectsOversizedInput()
        {
            var sink = new NetworkInputSink();
            sink.Begin(new Tick(3));
            Assert.IsFalse(sink.HasInput);
            sink.Set(new SmallInput { Value = 7 });
            sink.Set(new SmallInput { Value = 9 });
            Assert.IsTrue(sink.HasInput);
            var input = new SmallInput();
            input.Read(new BitReader(sink.Bytes.ToArray()));
            Assert.AreEqual(9, input.Value);
            Assert.Throws<System.InvalidOperationException>(() => sink.Set(new HugeInput()));
            Assert.IsFalse(sink.HasInput);
        }

        [Test]
        public void Config_CreatesSettings_WithClampedValues()
        {
            var config = NetworkConfig.CreateDefault();
            try
            {
                config.TickRate = 20;
                config.SendRate = 60; // TickRate보다 클 수 없음
                config.ForceRelay = true;
                config.ServerUrl = "https://example.com";
                var session = config.CreateSessionSettings();
                Assert.AreEqual(20, session.TickRate);
                Assert.AreEqual(20, session.SendRate);
                Assert.IsTrue(config.CreateLinkSettings().ForceRelay);
                Assert.IsInstanceOf<UnityWebRequestHttpTransport>(config.CreateHttpTransport());
                config.ServerUrl = "http://127.0.0.1:8080";
                var http = config.CreateHttpTransport();
                Assert.IsInstanceOf<HttpClientTransport>(http);
                ((HttpClientTransport)http).Dispose();
            }
            finally
            {
                Object.DestroyImmediate(config);
            }
        }

        [Test]
        public void Config_ReleaseBuild_RefusesPlainHttpToNonLoopbackHost()
        {
            var config = NetworkConfig.CreateDefault();
            var previous = NetworkConfig.IsDevelopmentBuild;
            try
            {
                NetworkConfig.IsDevelopmentBuild = () => false;
                foreach (var backend in new[] { HttpBackend.Auto, HttpBackend.HttpClient })
                {
                    config.HttpBackend = backend;
                    config.ServerUrl = "http://example.com";
                    LogAssert.Expect(LogType.Error, new Regex("plain http:// to a non-loopback host"));
                    Assert.IsInstanceOf<UnityWebRequestHttpTransport>(config.CreateHttpTransport(), backend.ToString());

                    foreach (var loopback in new[] { "http://127.0.0.1:8080", "http://localhost:8080", "http://[::1]:8080" })
                    {
                        config.ServerUrl = loopback;
                        var http = config.CreateHttpTransport();
                        Assert.IsInstanceOf<HttpClientTransport>(http, loopback);
                        ((HttpClientTransport)http).Dispose();
                    }
                }

                // 에디터/Development Build에서는 개발 서버용 http를 그대로 허용
                NetworkConfig.IsDevelopmentBuild = () => true;
                config.HttpBackend = HttpBackend.Auto;
                config.ServerUrl = "http://example.com";
                var dev = config.CreateHttpTransport();
                Assert.IsInstanceOf<HttpClientTransport>(dev);
                ((HttpClientTransport)dev).Dispose();
                LogAssert.NoUnexpectedReceived();
            }
            finally
            {
                NetworkConfig.IsDevelopmentBuild = previous;
                Object.DestroyImmediate(config);
            }
        }

        private struct SmallInput : INetworkInput
        {
            public byte Value;
            public void Write(BitWriter writer) => writer.WriteByte(Value);
            public void Read(BitReader reader) => Value = reader.ReadByte();
        }

        private struct HugeInput : INetworkInput
        {
            public void Write(BitWriter writer)
            {
                for (int i = 0; i < ClientInputCodec.MaxInputBytes + 1; i++) writer.WriteByte(1);
            }

            public void Read(BitReader reader) { }
        }
    }
}
