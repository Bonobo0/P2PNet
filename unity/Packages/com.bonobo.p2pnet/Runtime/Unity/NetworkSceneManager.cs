using System;
using UnityEngine;
using UnityEngine.SceneManagement;

namespace P2PNet
{
    /// <summary>
    /// 네트워크 씬 로드 방법. 기본 구현은 SceneManager.LoadSceneAsync(Single)입니다.
    /// Addressables나 로딩 화면을 쓰려면 직접 구현해서 <see cref="NetworkManager.SceneManager"/>에 넣으세요.
    /// </summary>
    public interface INetworkSceneManager
    {
        /// <summary>이미 그 씬이 활성 씬인지 (참가할 때 같은 씬이면 다시 로드하지 않음).</summary>
        bool IsActive(string sceneName);

        /// <summary>씬을 로드하고(이전 씬은 내림) 끝나면 새 활성 씬으로 onLoaded를 호출합니다. 바로 호출해도 됩니다.</summary>
        void Load(string sceneName, Action<Scene> onLoaded);
    }

    public sealed class DefaultNetworkSceneManager : INetworkSceneManager
    {
        /// <summary>
        /// 에디터 전용: Build Settings에 없는 씬을 경로(Assets/...unity)로 로드합니다. P2PNet.Editor가 채우고 플레이어에서는 null입니다.
        /// 런타임 어셈블리에 #if UNITY_EDITOR를 두지 않아야 컴파일된 DLL 하나를 에디터와 플레이어에서 같이 쓸 수 있습니다.
        /// </summary>
        internal static Func<string, AsyncOperation> EditorPathLoader;

        public bool IsActive(string sceneName)
        {
            var active = SceneManager.GetActiveScene();
            return active.name == sceneName || active.path == sceneName;
        }

        public void Load(string sceneName, Action<Scene> onLoaded)
        {
            AsyncOperation operation;
            if (EditorPathLoader != null && sceneName.EndsWith(".unity", StringComparison.OrdinalIgnoreCase)
                && SceneUtility.GetBuildIndexByScenePath(sceneName) < 0)
                operation = EditorPathLoader(sceneName);
            else
                operation = SceneManager.LoadSceneAsync(sceneName, LoadSceneMode.Single);
            if (operation == null)
            {
                Debug.LogError($"[P2PNet] scene '{sceneName}' could not be loaded (is it in Build Settings?)");
                return;
            }
            operation.completed += _ => onLoaded(SceneManager.GetActiveScene());
        }
    }
}
