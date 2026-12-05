# 8. Scene changes

[한국어](../ko/guide/08-scenes.md)

When the host calls `LoadScene`, every player moves to the same scene. The session and the room are kept.

## The starting scene

- The **active scene** at the moment the host starts the session becomes the first network scene. The host spawns the `NetworkObject`s placed in that scene.
- A joining client receives the name of the host's current scene. If the client's active scene is already that scene, it is not loaded again and only the scene objects are bound. Otherwise the client loads that scene.
- So if the lobby and the game are in one scene, the game starts right away without a scene change. A setup that creates the room in a lobby scene and then moves to a game scene works too.
- `NetworkManager` is `DontDestroyOnLoad` by default (Dont Destroy On Load in the inspector, only when it is a root object). Keep this on for the session to survive scene changes.

## Changing the scene

```csharp
// host
runner.LoadScene("Arena");   // a scene name from Build Settings. In the editor a path like "Assets/Scenes/Arena.unity" works too.
```

Sequence:

1. The host increments the load number (loadId) and tells every client to load.
2. Every peer loads the scene with the `SceneManager` (default: `LoadSceneAsync`, Single).
3. When loading finishes on a peer, `OnSceneLoaded(runner, scene)` is called. At that point the new scene's scene objects are bound to the network.
4. The host receives `OnSceneReady(runner, scene)` once it and every client have finished loading (clients who left are excluded; 30 seconds at most). This is a good time to spawn characters in the new scene.

```csharp
public override void OnSceneReady(NetworkManager runner, string scene)
{
    if (!runner.IsHost || scene != "Arena") return;
    foreach (var player in runner.Players) SpawnAvatar(runner, player);
}
```

- Only the host can call it. A client calling it gets `InvalidOperationException`.
- If `LoadScene` is called again during a load, only the last request is loaded after the current load finishes.
- **Ticks and snapshots do not stop during the change**, because stopping them would break client clock synchronization. What the host does during the load keeps being delivered.
- State: `runner.IsSceneLoading` (this peer is loading), `runner.CurrentScene` (the name of the loaded network scene).
- `OnSceneLoaded` is not raised for the host's first scene (it existed before the session started). A joining client receives it for the first scene binding too.

## Scene objects

`NetworkObject`s placed directly in the scene.

- After the scene loads, they are numbered in the editor's hierarchy order (root object order → hierarchy order under each root, inactive ones included). An ID is built from this number and the loadId to bind the objects across peers.
- This order is recorded on each NetworkObject when the editor processes the scene (player build, scene load in play mode) (`NetworkSceneOrderBaker`). A player build returns root objects in scene-file storage order rather than editor hierarchy order, so the recorded order is what makes the same objects bind in a session that mixes the editor and builds.
- A NetworkObject created from code after the scene loads has no recorded order, so it is not a scene object. To put it on the network, `Spawn` it.
- The host spawns them; a client does not create new ones and binds to the object with the same number in its own scene. So **the scene contents must be the same on every peer (the same build).** Do not write code that changes the order of scene objects at runtime (`SetSiblingIndex` right after load and the like).
- A scene can have up to 65536 of them.
- They start with host authority, no Input Authority and no flags.
- If a snapshot arrives before the scene load, the state is held and bound after loading finishes.
- Scene objects the host already despawned: a late-joining client deletes local scene objects that are not in the host's snapshot.
- Scene objects stay in the scene after the session ends (`Shutdown`).

## Objects that persist across scenes

- Spawned objects **disappear with the scene** by default (they are despawned on the host).
- For objects that must stay, such as player characters, turn on **Persist Across Scenes** on the prefab's `NetworkObject`. They are moved to `DontDestroyOnLoad` when spawned.
- This setting is checked right after Instantiate, so **it must be on in the prefab (template).** Changing it in `onBeforeSpawned` or after spawning has no effect.
- The host moves persistent objects to fit the new scene with `Teleport`.

## Late joiners

- A player who enters a room that is in progress in a game scene first loads that scene and binds the scene objects.
- Spawned objects received while loading are preserved and moved to the new scene once loading finishes.
- `OnPlayerJoined` is raised on the host immediately on join (it does not wait for the client's scene load). Even if the host spawns a character here, the client receives it after its load finishes.

## Custom scene loader

If you need a loading screen, Addressables or extra presentation, implement `INetworkSceneManager` and plug it in.

```csharp
using System;
using P2PNet;
using UnityEngine;
using UnityEngine.SceneManagement;

public sealed class LoadingScreenSceneManager : INetworkSceneManager
{
    private readonly GameObject _loadingScreen;

    public LoadingScreenSceneManager(GameObject loadingScreen) => _loadingScreen = loadingScreen;

    // When joining, the scene is not loaded again if it is already this one.
    public bool IsActive(string sceneName) => SceneManager.GetActiveScene().name == sceneName;

    // Unload the previous scene, make the new scene the active scene, then call onLoaded.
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

// Set it before the session starts (on every peer).
runner.SceneManager = new LoadingScreenSceneManager(loadingScreen);
```

- Scene objects are looked up in the scene passed to `onLoaded`. Call it after making the new scene the active scene.
- If `onLoaded` is never called, that peer stays in the loading state and the host's `OnSceneReady` arrives after the 30-second timeout.
- Keep the loading screen object in `DontDestroyOnLoad`.

## Limitations

- Additive scenes (several scenes loaded at once) are not supported as network scenes. There is always exactly one network scene.
- The automated tests for scene changes use scenes created at runtime. The path that actually loads Build Settings scenes was confirmed in a real game project.
- When a player joins late into a scene where the host has despawned every scene object, there is no snapshot to delete against, so the local scene objects remain.
