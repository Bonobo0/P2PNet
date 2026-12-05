using System.Collections.Generic;
using NUnit.Framework;
using P2PNet.Editor;
using UnityEngine;

namespace P2PNet.Tests
{
    /// <summary>
    /// 씬 오브젝트 순서: 플레이어 빌드는 루트를 씬 파일 저장 순서로 돌려주므로, 에디터 계층 순서로 구운
    /// SceneOrder로 정렬해야 에디터와 빌드가 같은 번호를 같은 오브젝트에 붙입니다.
    /// 씬을 만들지 않고 루트 목록을 직접 넘겨 에디터/빌드의 루트 순서를 흉내 냅니다.
    /// </summary>
    public class SceneOrderTests
    {
        private readonly List<Object> _created = new List<Object>();

        [TearDown]
        public void TearDown()
        {
            foreach (var obj in _created)
                if (obj != null) Object.DestroyImmediate(obj);
            _created.Clear();
        }

        private GameObject Root(string name, params string[] networkedChildren)
        {
            var go = new GameObject(name);
            _created.Add(go);
            if (networkedChildren.Length == 0) go.AddComponent<NetworkObject>();
            foreach (var child in networkedChildren)
            {
                var c = new GameObject(child);
                c.transform.SetParent(go.transform, false);
                c.AddComponent<NetworkObject>();
            }
            return go;
        }

        /// <summary>CollectSceneObjects와 같은 순회.</summary>
        private static List<NetworkObject> Collect(params GameObject[] roots)
        {
            var list = new List<NetworkObject>();
            foreach (var root in roots) list.AddRange(root.GetComponentsInChildren<NetworkObject>(true));
            return list;
        }

        private static string Names(List<NetworkObject> objects)
        {
            var names = new List<string>();
            foreach (var obj in objects) names.Add(obj.name);
            return string.Join(",", names);
        }

        [Test]
        public void BakedOrder_Survives_DifferentRootOrder()
        {
            var state = Root("State");
            var gimmicks = Root("Gimmicks", "Crate", "Gate");
            Assert.AreEqual(3, NetworkSceneOrderBaker.Bake(new[] { state, gimmicks })); // 에디터 계층 순서

            var collected = Collect(gimmicks, state); // 빌드의 루트 순서
            Assert.AreEqual("Crate,Gate,State", Names(collected));
            Assert.IsTrue(NetworkManager.OrderSceneObjects(collected));
            Assert.AreEqual("State,Crate,Gate", Names(collected));
        }

        [Test]
        public void UnbakedScene_KeepsTraversalOrder()
        {
            var collected = Collect(Root("A"), Root("B"));
            Assert.IsFalse(NetworkManager.OrderSceneObjects(collected));
            Assert.AreEqual("A,B", Names(collected));
            Assert.IsTrue(NetworkManager.OrderSceneObjects(new List<NetworkObject>()));
        }

        [Test]
        public void ObjectsCreatedAfterBaking_AreNotSceneObjects()
        {
            var a = Root("A");
            var b = Root("B");
            NetworkSceneOrderBaker.Bake(new[] { a, b });
            var runtime = Root("Runtime");

            var collected = Collect(runtime, a, b);
            Assert.IsTrue(NetworkManager.OrderSceneObjects(collected));
            Assert.AreEqual("A,B", Names(collected));
        }
    }
}
