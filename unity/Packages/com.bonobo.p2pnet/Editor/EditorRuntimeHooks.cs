using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine.SceneManagement;

namespace P2PNet.Editor
{
    /// <summary>
    /// 런타임 어셈블리가 에디터 API를 직접 부르지 않도록(#if UNITY_EDITOR 없이 DLL 하나로 배포) 에디터 기능을 연결합니다.
    /// </summary>
    [InitializeOnLoad]
    internal static class EditorRuntimeHooks
    {
        static EditorRuntimeHooks()
        {
            DefaultNetworkSceneManager.EditorPathLoader = path =>
                EditorSceneManager.LoadSceneAsyncInPlayMode(path, new LoadSceneParameters(LoadSceneMode.Single));
        }
    }
}
