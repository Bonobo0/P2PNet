using System.Text.RegularExpressions;
using NUnit.Framework;
using UnityEngine;
using UnityEngine.TestTools;

namespace P2PNet.Tests
{
    /// <summary>Unity 안에서 Source Generator가 만든 코드(TestGeneratedBehaviour)를 검증합니다.</summary>
    public class GeneratedBehaviourTests
    {
        private GameObject _a;
        private GameObject _b;

        [TearDown]
        public void TearDown()
        {
            if (_a != null) Object.DestroyImmediate(_a);
            if (_b != null) Object.DestroyImmediate(_b);
        }

        private static (GameObject, NetworkObject, TestGeneratedBehaviour) Create(string name)
        {
            var go = new GameObject(name);
            var obj = go.AddComponent<NetworkObject>();
            var behaviour = go.AddComponent<TestGeneratedBehaviour>();
            return (go, obj, behaviour);
        }

        private static uint Id(string method) => RpcIds.Compute("P2PNet.Tests.TestGeneratedBehaviour", method);

        [Test]
        public void NetworkedFields_RoundTripThroughNetworkObjectState()
        {
            NetworkObject sourceObj, targetObj;
            TestGeneratedBehaviour source, target;
            (_a, sourceObj, source) = Create("Source");
            (_b, targetObj, target) = Create("Target");

            source.Score = -42;
            source.Position = new Vector3(1.25f, -3.5f, 99.99f);
            source.Title = "hello";
            source.Team = TestTeam.Blue;
            source.Tint = new Color32(10, 20, 30, 255);
            source.Owner = new PlayerRef(3);

            var writer = new BitWriter();
            sourceObj.WriteState(writer);
            targetObj.ReadState(new BitReader(writer.ToArray()), new Tick(1));

            Assert.AreEqual(-42, target.Score);
            Assert.Less(Vector3.Distance(source.Position, target.Position), 0.011f);
            Assert.AreEqual("hello", target.Title);
            Assert.AreEqual(TestTeam.Blue, target.Team);
            Assert.AreEqual(new Color32(10, 20, 30, 255), target.Tint);
            Assert.AreEqual(new PlayerRef(3), target.Owner);
        }

        [Test]
        public void RpcMeta_And_Dispatch_AreGenerated()
        {
            TestGeneratedBehaviour behaviour;
            (_a, _, behaviour) = Create("Rpc");

            Assert.IsTrue(behaviour.TryGetRpcMetaInternal(Id("Shout"), out var shout));
            Assert.AreEqual(RpcSources.All, shout.Sources);
            Assert.AreEqual(RpcTargets.All, shout.Targets);
            Assert.IsTrue(shout.InvokeLocal);
            Assert.IsTrue(behaviour.TryGetRpcMetaInternal(Id("RequestScore"), out var request));
            Assert.AreEqual(RpcSources.InputAuthority, request.Sources);
            Assert.AreEqual(RpcTargets.StateAuthority, request.Targets);
            Assert.IsFalse(behaviour.TryGetRpcMetaInternal(0x1234u, out _));

            var args = new BitWriter();
            args.WriteString("hi", 256);
            args.WriteVarInt(3);
            var info = new RpcInfo(new PlayerRef(5), new Tick(10), false);
            Assert.IsTrue(behaviour.InvokeRpcInternal(Id("Shout"), new BitReader(args.ToArray()), info));
            CollectionAssert.AreEqual(new[] { "hi:3:5" }, behaviour.Shouts);
            Assert.AreEqual(new Tick(10), behaviour.LastInfo.Tick);
        }

        [Test]
        public void CallingRpcOnUnspawnedObject_WarnsAndDoesNothing()
        {
            TestGeneratedBehaviour behaviour;
            (_a, _, behaviour) = Create("Unspawned");
            LogAssert.Expect(LogType.Warning, new Regex("not a spawned network object"));
            behaviour.RpcShout("nobody", 1);
            Assert.AreEqual(0, behaviour.Shouts.Count);
        }
    }
}
