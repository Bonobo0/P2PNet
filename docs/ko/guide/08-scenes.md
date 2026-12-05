# 8. 씬 전환

[English](../../guide/08-scenes.md)

호스트가 `LoadScene`을 부르면 모든 플레이어가 같은 씬으로 옮겨갑니다. 세션과 룸은 그대로 유지됩니다.

## 시작 씬

- 호스트가 세션을 시작할 때의 **활성 씬**이 첫 네트워크 씬이 됩니다. 호스트는 그 씬에 배치된 `NetworkObject`를 스폰합니다.
- 클라이언트가 참가하면 호스트의 현재 씬 이름을 받습니다. 클라이언트의 활성 씬이 이미 그 씬이면 다시 로드하지 않고 씬 오브젝트만 연결합니다. 다르면 그 씬을 로드합니다.
- 그래서 로비와 게임을 한 씬에서 하면 씬 전환 없이 바로 시작됩니다. 로비 씬에서 룸을 만들고 게임 씬으로 넘어가는 구성도 됩니다.
- `NetworkManager`는 기본으로 `DontDestroyOnLoad`입니다(인스펙터의 Dont Destroy On Load, 루트 오브젝트일 때만). 씬을 바꿔도 세션이 유지되려면 이 설정을 켜 두세요.

## 씬 바꾸기

```csharp
// 호스트
runner.LoadScene("Arena");   // Build Settings의 씬 이름. 에디터에서는 "Assets/Scenes/Arena.unity" 경로도 됩니다.
```

진행 순서:

1. 호스트가 로드 번호(loadId)를 올리고 모든 클라이언트에 로드를 지시합니다.
2. 모든 피어가 `SceneManager`(기본: `LoadSceneAsync`, Single)로 씬을 로드합니다.
3. 각 피어에서 로드가 끝나면 `OnSceneLoaded(runner, scene)`가 호출됩니다. 이때 새 씬의 씬 오브젝트가 네트워크에 연결되어 있습니다.
4. 호스트는 자신과 모든 클라이언트가 로드를 마치면(나간 클라이언트는 빼고, 최대 30초) `OnSceneReady(runner, scene)`를 받습니다. 새 씬에서 캐릭터를 스폰하기 좋은 시점입니다.

```csharp
public override void OnSceneReady(NetworkManager runner, string scene)
{
    if (!runner.IsHost || scene != "Arena") return;
    foreach (var player in runner.Players) SpawnAvatar(runner, player);
}
```

- 호스트만 부를 수 있습니다. 클라이언트가 부르면 `InvalidOperationException`입니다.
- 로드 중에 다시 `LoadScene`을 부르면, 로드가 끝난 뒤 마지막 요청만 이어서 로드합니다.
- **Tick과 스냅샷은 전환 중에도 멈추지 않습니다.** 멈추면 클라이언트 시계 동기화가 깨지기 때문입니다. 로드 중에 호스트가 한 일도 계속 전달됩니다.
- 상태 확인: `runner.IsSceneLoading`(이 피어가 로드 중), `runner.CurrentScene`(로드된 네트워크 씬 이름).
- 호스트의 첫 씬에는 `OnSceneLoaded`가 오지 않습니다(세션 시작 전부터 있던 씬). 참가한 클라이언트는 첫 씬 연결 때도 받습니다.

## 씬 오브젝트

씬에 직접 배치한 `NetworkObject`입니다.

- 씬을 로드한 뒤, 에디터의 계층 순서(루트 오브젝트 순서 → 각 루트 아래 계층 순서, 비활성 포함)로 번호를 붙입니다. 이 번호와 loadId로 ID를 만들어 피어 사이를 연결합니다.
- 이 순서는 에디터가 씬을 처리할 때(플레이어 빌드, 플레이 모드에서 씬 로드) 각 NetworkObject에 기록해 둡니다(`NetworkSceneOrderBaker`). 플레이어 빌드는 루트 오브젝트를 에디터 계층 순서가 아니라 씬 파일 저장 순서로 돌려주기 때문에, 기록한 순서가 있어야 에디터와 빌드가 섞인 세션에서도 같은 오브젝트끼리 연결됩니다.
- 씬을 로드한 뒤 코드로 만든 NetworkObject는 기록된 순서가 없으므로 씬 오브젝트가 아닙니다. 네트워크에 올리려면 `Spawn`하세요.
- 호스트는 스폰하고, 클라이언트는 새로 만들지 않고 자기 씬의 같은 번호 오브젝트에 연결합니다. 그래서 **모든 피어의 씬 구성이 같아야 합니다(같은 빌드).** 런타임에 씬 오브젝트의 순서를 바꾸는 코드(로드 직후 `SetSiblingIndex` 등)를 쓰지 마세요.
- 씬 하나에 65536개까지 쓸 수 있습니다.
- 권한은 호스트, Input Authority 없음, 플래그 없음으로 시작합니다.
- 씬 로드보다 스냅샷이 먼저 오면 상태를 보관했다가 로드가 끝난 뒤 연결합니다.
- 호스트가 이미 제거한 씬 오브젝트: 늦게 들어온 클라이언트는 호스트 스냅샷에 없는 로컬 씬 오브젝트를 지웁니다.
- 세션이 끝나도(`Shutdown`) 씬 오브젝트는 씬에 남습니다.

## 씬을 넘어 유지되는 오브젝트

- 스폰한 오브젝트는 기본적으로 **씬과 함께 사라집니다**(호스트에서 despawn됨).
- 플레이어 캐릭터처럼 남겨야 하는 오브젝트는 프리팹의 `NetworkObject`에서 **Persist Across Scenes**를 켭니다. 스폰할 때 `DontDestroyOnLoad`로 옮겨집니다.
- 이 설정은 Instantiate 직후에 확인하므로 **프리팹(템플릿)에서 켜 두어야 합니다.** `onBeforeSpawned`나 스폰 뒤에 바꾸면 적용되지 않습니다.
- 유지하는 오브젝트의 위치는 새 씬에 맞게 호스트가 `Teleport`로 옮깁니다.

## 늦게 참가한 플레이어

- 게임 씬에서 진행 중인 룸에 들어오면, 먼저 그 씬을 로드하고 씬 오브젝트를 연결합니다.
- 로드하는 동안 받은 스폰 오브젝트는 보존했다가, 로드가 끝나면 새 씬으로 옮깁니다.
- `OnPlayerJoined`는 호스트에서 참가 즉시 옵니다(클라이언트의 씬 로드를 기다리지 않음). 호스트가 여기서 캐릭터를 스폰해도 클라이언트는 로드가 끝난 뒤 받습니다.

## 커스텀 씬 로더

로딩 화면, Addressables, 추가 연출이 필요하면 `INetworkSceneManager`를 구현해서 넣습니다.

```csharp
using System;
using P2PNet;
using UnityEngine;
using UnityEngine.SceneManagement;

public sealed class LoadingScreenSceneManager : INetworkSceneManager
{
    private readonly GameObject _loadingScreen;

    public LoadingScreenSceneManager(GameObject loadingScreen) => _loadingScreen = loadingScreen;

    // 참가할 때 이미 이 씬이면 다시 로드하지 않습니다.
    public bool IsActive(string sceneName) => SceneManager.GetActiveScene().name == sceneName;

    // 이전 씬을 내리고 새 씬을 활성 씬으로 만든 뒤 onLoaded를 부릅니다.
    public void Load(string sceneName, Action<Scene> onLoaded)
    {
        _loadingScreen.SetActive(true);
        var operation = SceneManager.LoadSceneAsync(sceneName, LoadSceneMode.Single);
        operation.completed += _ =>
        {
            _loadingScreen.SetActive(false);
            onLoaded(SceneManager.GetActiveScene());
        };
    }
}

// 세션 시작 전에 넣습니다(모든 피어).
runner.SceneManager = new LoadingScreenSceneManager(loadingScreen);
```

- `onLoaded`에 넘긴 씬에서 씬 오브젝트를 찾습니다. 새 씬을 활성 씬으로 만든 뒤 부르세요.
- `onLoaded`를 부르지 않으면 그 피어는 계속 로드 중으로 남고, 호스트의 `OnSceneReady`는 30초 제한 시간 뒤에 옵니다.
- 로딩 화면 오브젝트는 `DontDestroyOnLoad`에 두세요.

## 한계

- Additive 씬(여러 씬을 동시에 올리는 구성)은 네트워크 씬으로 지원하지 않습니다. 네트워크 씬은 항상 하나입니다.
- 씬 전환의 자동 테스트는 런타임에 만든 씬으로 합니다. Build Settings 씬을 실제로 로드하는 경로는 실제 게임 프로젝트에서 확인했습니다.
- 호스트가 씬 오브젝트를 모두 제거한 씬에 늦게 들어오면, 지울 기준이 되는 스냅샷이 없어 로컬 씬 오브젝트가 남습니다.
