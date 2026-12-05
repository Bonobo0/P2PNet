---
title: Network scene management (SceneLoad/SceneReady, scene objects, persistence)
doc_id: agents.client.scenes
audience: ai-agent
layer: core+unity
summary: Network scene transitions across Core and Unity - LoadScene flow with loadId, SceneLoad/SceneReady messages and 30 s ready timeout, why Ticks keep running, scene object numbering and prefab IDs, binding on clients, late joiners, PersistAcrossScenes, custom INetworkSceneManager, and limitations.
keywords: [scene, LoadScene, SceneLoad, SceneReady, loadId, OnSceneLoaded, OnSceneReady, scene objects, scene object id, 0x40000000, PersistAcrossScenes, DontDestroyOnLoad, INetworkSceneManager, DefaultNetworkSceneManager, late join, IsSceneLoading, CurrentScene, additive scenes, SceneOrder, NetworkSceneOrderBaker, scene object order, editor vs build]
source_paths:
  - unity/Packages/com.bonobo.p2pnet/Runtime/Core/Session/NetworkSession.Scene.cs
  - unity/Packages/com.bonobo.p2pnet/Runtime/Unity/NetworkManager.Scene.cs
  - unity/Packages/com.bonobo.p2pnet/Runtime/Unity/NetworkSceneManager.cs
  - unity/Packages/com.bonobo.p2pnet/Runtime/Unity/NetworkPrefabTable.cs
  - unity/Packages/com.bonobo.p2pnet/Runtime/Protocol/Messages/SessionMessages.cs
  - unity/Packages/com.bonobo.p2pnet/Editor/NetworkSceneOrderBaker.cs
related: [agents.unity.objects, agents.client.migration, agents.protocol.messages]
canonical_human_docs: [docs/architecture.md#55-scene-changes-networksessionscenecs-networkmanagerscenecs, docs/guide/08-scenes.md]
---

# Network scene management (SceneLoad/SceneReady, scene objects, persistence)

## Scene transition flow

1. Host calls `runner.LoadScene(sceneName)` (Core `session.LoadScene(scene)` returns the new `loadId`). The host increments `loadId` and sends `SceneLoad{loadId, scene}` to all clients. The host itself receives `SceneLoadRequested(scene, loadId)`.
2. Each peer loads via `INetworkSceneManager` (default `DefaultNetworkSceneManager`: `SceneManager.LoadSceneAsync(name, LoadSceneMode.Single)`), then calls `session.ReportSceneLoaded(loadId)`. Clients send `SceneReady{loadId}`.
3. On each peer when loading completes: Unity `OnSceneLoaded(runner, scene)`; new scene objects are already bound.
4. Host raises `SceneReady` (Unity `OnSceneReady(runner, scene)`) when itself and all clients present at the time are ready (departed clients excluded), or after `SceneReadyTimeoutSeconds` (30). Good moment to spawn characters.

- `LoadScene` is host-only; clients get `InvalidOperationException`.
- Calling `LoadScene` again during loading → after the current load, only the last request is loaded.
- Scene name: Build Settings name; in the editor an asset path (`Assets/Scenes/Arena.unity`) also works.
- `runner.IsSceneLoading`, `runner.CurrentScene`; Core `SceneName`, `SceneLoadId`.
- The host's initial scene does not raise `OnSceneLoaded`; joining clients do get it for the initial bind.

## Ticks and snapshots keep running during loads

Stopping would break client clock sync. Instead the Unity layer manages objects during transitions:

- Spawned objects are destroyed with the old scene by default. On the host this despawns them; on clients, objects destroyed first are silently kept as state until the despawn arrives.
- `NetworkObject.PersistAcrossScenes` → moved to `DontDestroyOnLoad` at spawn. Must be set on the prefab/template (checked right after Instantiate; changing in `onBeforeSpawned` or later has no effect). Host should `Teleport` persistent objects into place in the new scene.
- Objects received while loading are kept in DontDestroyOnLoad and moved into the new scene after the load.

## Scene object numbering and IDs

Scene objects are `NetworkObject`s placed directly in a scene (no prefab table entry needed).

- After a load, number them by the **editor** hierarchy order: root object order, then hierarchy order under each root (inactive included).
- Player builds return root objects from `GetRootGameObjects` in scene-file storage order, which can differ from the editor hierarchy. So `NetworkSceneOrderBaker` (`IProcessSceneWithReport`, runs for player builds and for scene loads in editor Play Mode) writes the editor order into each `NetworkObject.SceneOrder` (serialized, hidden), and `CollectSceneObjects` sorts by it (`NetworkManager.OrderSceneObjects`). Objects without an order (created at runtime after the load) are not scene objects. If no object in the scene has an order (editor Play Mode with scene reload disabled), traversal order is used, which in the editor is the hierarchy order. Before this fix, editor-vs-build sessions paired scene objects with the wrong objects (`ReadState failed ... Unexpected end of data` on clients).
- Prefab ID = `0x40000000 | (loadId & 0x3FFF) << 16 | index` (`NetworkPrefabId.SceneObject(loadId, index)`, `IsSceneObject(id)`). Max 65536 per scene (`MaxSceneObjects`).
- Host spawns them (State Authority host, no Input Authority, no flags). Clients **bind** to their own scene's object with the same index instead of instantiating.
- Snapshot before load complete → state kept and bound after the load.
- After receiving a snapshot that includes registered scene objects, clients destroy local scene objects not present in it (already removed on host).
- All peers must have identical scene contents (same build). Never reorder scene objects at runtime after load (e.g., `SetSiblingIndex`).
- Scene objects remain in the scene after `Shutdown`.

## Session start and late joiners

- Host: the active scene at session start becomes `loadId` 1 (`SetInitialScene`) and its scene objects are spawned.
- Joining client: `SessionInfo` carries the current scene. If the client's active scene already matches (`INetworkSceneManager.IsActive`) → bind only; else load it.
- Host's `OnPlayerJoined` fires immediately on join (not after the client loads). Objects spawned then reach the client after its load.
- One-scene lobby+game works with no transition; lobby scene → game scene also works.
- `NetworkManager` is `DontDestroyOnLoad` by default (inspector "Dont Destroy On Load", root objects only); keep it on so the session survives loads.

## Scene state across host migration

All peers track scene info, so the new host continues it. A pending ready-wait is treated as complete. Current scene and scene object bindings are preserved.

## Custom scene loader (`INetworkSceneManager`)

```csharp
public interface INetworkSceneManager
{
    bool IsActive(string sceneName);                     // already in this scene? (skip reload on join)
    void Load(string sceneName, Action<Scene> onLoaded); // load, make it active, then call onLoaded
}
// set before the session starts, on all peers:
runner.SceneManager = new LoadingScreenSceneManager(loadingScreen);
```

- Call `onLoaded` with the new **active** scene; scene objects are discovered in it.
- Not calling `onLoaded` leaves the peer loading forever; host's `OnSceneReady` fires after the 30 s timeout.
- Keep loading-screen objects in DontDestroyOnLoad.
- Use for loading screens, Addressables, transitions.

## Scene limitations

- Additive multi-scene setups are not supported as network scenes; exactly one network scene.
- Automated tests use a runtime scene loader (`TestSceneManager` in `.Scenes.cs`); loading real Build Settings scenes was verified in a real game project.
- If the host removed every scene object, a late joiner never gets a "snapshot with registered scene objects", so local scene objects remain.

## Tests for scenes

`dotnet/P2PNet.Core.Tests/Session/SceneTests.cs`, `PKG/Tests/PlayMode/NetworkManagerPlayModeTests.Scenes.cs`.
