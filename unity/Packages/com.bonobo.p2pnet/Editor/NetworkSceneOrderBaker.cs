using System.Collections.Generic;
using UnityEditor.Build;
using UnityEditor.Build.Reporting;
using UnityEngine;
using UnityEngine.SceneManagement;

namespace P2PNet.Editor
{
    /// <summary>
    /// 씬을 처리할 때(플레이어 빌드, 에디터 플레이 모드에서 씬 로드) 씬 오브젝트에 에디터 계층 순서를
    /// <see cref="NetworkObject.SceneOrder"/>로 기록합니다. 플레이어의 GetRootGameObjects는 씬 파일의 저장 순서를
    /// 돌려주므로, 이 순서가 없으면 에디터와 빌드가 같은 번호를 서로 다른 오브젝트에 붙입니다.
    /// 처리된 씬 사본에만 기록하고 씬 에셋은 바꾸지 않습니다.
    /// </summary>
    internal sealed class NetworkSceneOrderBaker : IProcessSceneWithReport
    {
        public int callbackOrder => 0;

        public void OnProcessScene(Scene scene, BuildReport report) => Bake(scene.GetRootGameObjects());

        /// <summary>
        /// 런타임 수집(NetworkManager.CollectSceneObjects)과 같은 순회로 번호를 붙입니다. roots는 에디터 계층 순서의
        /// 루트 오브젝트입니다. 붙인 개수를 돌려줍니다.
        /// </summary>
        internal static int Bake(IEnumerable<GameObject> roots)
        {
            int order = 0;
            foreach (var root in roots)
                foreach (var obj in root.GetComponentsInChildren<NetworkObject>(true))
                    obj.SceneOrder = order++;
            return order;
        }
    }
}
