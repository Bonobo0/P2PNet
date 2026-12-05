---
title: Unity NetworkManager - frame loop, session lifecycle, callbacks, physics
doc_id: agents.unity.manager
audience: ai-agent
layer: unity
summary: NetworkManager as the Unity session entry point - execution order, Update/LateUpdate frame loop, ISimulation/IObjectSpawner/IRpcHandler implementation, Simulate ordering with Physics.SyncTransforms, deferred disposal, exception isolation, physics and runInBackground handling, callback registration and timing, config lookup, and runtime state properties.
keywords: [NetworkManager, frame loop, DefaultExecutionOrder, Update, LateUpdate, Simulate, BeforeTick, AfterTick, Physics.SyncTransforms, Physics.Simulate, simulationMode Script, runInBackground, callbacks, INetworkCallbacks, NetworkCallbacks, OnSessionStarted, OnPlayerJoined, OnPlayerLeft, OnInput, OnShutdown, OnConnectFailed, AddCallbacks, deferred dispose, exception isolation, Instance, DontDestroyOnLoad]
source_paths:
  - unity/Packages/com.bonobo.p2pnet/Runtime/Unity/NetworkManager.cs
  - unity/Packages/com.bonobo.p2pnet/Runtime/Unity/NetworkManager.Objects.cs
  - unity/Packages/com.bonobo.p2pnet/Runtime/Unity/NetworkManager.Scene.cs
  - unity/Packages/com.bonobo.p2pnet/Runtime/Unity/NetworkCallbacks.cs
related: [agents.client.steam, agents.unity.objects, agents.unity.config, agents.client.session, agents.client.lobby, agents.client.migration]
canonical_human_docs: [docs/architecture.md#71-frame-loop, docs/guide/02-concepts.md#frame-loop, docs/guide/03-lobby-and-rooms.md#session-lifetime-and-callbacks]
---

# Unity NetworkManager - frame loop, session lifecycle, callbacks, physics

## Role of NetworkManager

Operating modes: the room APIs branch on `NetworkConfig.Mode` (`LobbyClient` + `RoomConnection` in server mode, `SteamLobbyClient` + `SteamRoomConnection` in Steam mode); everything after the connection is created (session lifetime, callbacks, objects, scenes) is shared and uses `IRoomConnection`. `Connection` is `IRoomConnection`; `ServerConnection` / `SteamConnection` expose the mode-specific object. Steam-specific members live in `NetworkManager.Steam.cs` (see [steam-mode.md](steam-mode.md)).

`NetworkManager` (MonoBehaviour, partial across `NetworkManager.cs`, `.Objects.cs`, `.Scene.cs`) is the Unity session entry point. It:

- Wraps the lobby (`Lobby`), creates `RoomConnection` and `NetworkSession` per session.
- Implements Core's `ISimulation` (input and Tick simulation), `IObjectSpawner` (client instantiation), and `IRpcHandler` (RPC dispatch to behaviours).
- Dispatches callbacks, manages spawn/despawn, scene loading, device ID, and physics mode.
- `[DefaultExecutionOrder(-1000)]`: runs before other scripts.
- `NetworkManager.Instance` = first created. Multiple managers in one scene are supported (tests use several peers), but games should use one.
- Inspector: `Config` (null → `Resources/NetworkConfig` → temporary default), `Dont Destroy On Load` (default true, root only).

## Frame loop

```mermaid
flowchart TD
  U["NetworkManager.Update → session.Update()"] --> P["network events: snapshot apply, reconcile, RPC execute"]
  P --> T{"Tick due?"}
  T -- each Tick --> I["WriteInput → OnInput callbacks"]
  I --> B["BeforeTick hooks (INetworkTickHooks)"]
  B --> S["Physics.SyncTransforms()"]
  S --> F["FixedUpdateNetwork (NetworkId order)"]
  F --> PH["Physics.Simulate(DeltaTime) once"]
  PH --> A["AfterTick hooks"]
  A --> N["host: snapshots / client: input"]
  N --> T
  T -- none --> O["other scripts' Update"]
  O --> L["NetworkManager.LateUpdate: proxy Interpolate → Render on all objects"]
```

1. `Update`: `NetworkSession.Update()` does event processing, Tick advancement (0..8 Ticks per frame), and sending. Per Tick Core calls:
   - `ISimulation.WriteInput`: calls every callback's `OnInput(runner, sink)`; the last `sink.Set` is the Tick's input.
   - `ISimulation.Simulate` (`NetworkManager.Objects.cs`): collects simulated objects in NetworkId order and runs `BeforeTick` → `Physics.SyncTransforms()` → `FixedUpdateNetwork` → `Physics.Simulate(DeltaTime)` once → `AfterTick`.
     - Host: State Authority objects. Client forward Tick: own-authority + predicted objects. Resimulation: only rolled-back predicted objects.
2. `LateUpdate`: on clients, non-simulated objects (proxies) are interpolated at `Interpolation.RenderTick` (`IInterpolatedBehaviour.Interpolate`), then every spawned object's behaviours get `Render()`.

### Why Physics.SyncTransforms is called after BeforeTick

`BeforeTick` (e.g., `NetworkTransform`) restores Transforms from render-interpolated values to simulation values. Without `SyncTransforms`, the Rigidbody pose syncs at the start of `Physics.Simulate` instead, cancelling a kinematic `MovePosition` issued in `FixedUpdateNetwork`; moves not aligned with the precision grid (diagonals) then stall every other Tick. Regression test: `UnityHost_KinematicMovePosition_AdvancesEveryTick`. Do not remove it.

## Deferred disposal rule

Sockets are never disposed while LiteNetLib events are processing. `Stopped` events and `Shutdown()` called inside callbacks only mark the session; cleanup runs after `session.Update()` returns. Calling `runner.Shutdown()` from a callback is safe.

## Exception isolation

Every user callback and behaviour method (`Spawned`, `FixedUpdateNetwork`, `Render`, `WriteState`/`ReadState`, RPC handlers, callbacks) is wrapped; exceptions are logged and swallowed so one object cannot stop snapshot sending or other objects. Malformed state logs once per object.

## Physics and background execution

- `NetworkConfig.SimulatePhysics` (true): on session start `Physics.simulationMode = Script`; restored on session end and when the manager is destroyed. Each Tick calls `Physics.Simulate(DeltaTime)` once (also during resimulation).
- With `SimulatePhysics = false`, the game manages physics itself; `NetworkRigidbody` won't move.
- `Physics.Simulate`/`simulationMode` are global: multiple managers in one process (tests) would double-step physics — disable `SimulatePhysics` on all peers in such tests.
- `NetworkConfig.RunInBackground` (true) sets `Application.runInBackground` so Ticks and timeouts continue unfocused. Turning it off makes a backgrounded host freeze everyone.

## Session lifecycle

- Room APIs (`CreateRoomAsync`, `JoinRoomAsync`, `QuickJoinAsync`, `StartAsync`) → guest login if needed → lobby REST → `RoomConnection.Join` → wait for session `Started` (bounded by `ConnectTimeoutSeconds`). Details: [lobby-and-room-api.md](lobby-and-room-api.md).
- Failures throw `LobbyException` or `NetworkConnectException` (with server `DisconnectCode`) and raise `OnConnectFailed`. Cancellation (`CancellationToken`, `Shutdown()`) throws `OperationCanceledException` without `OnConnectFailed`.
- On start: prefab table from config added to `runner.Prefabs`, initial scene registered and scene objects spawned (host) or bound (client).
- `Shutdown()`: sends `LeaveRoom` then closes the socket right away, so the server usually logs "disconnected" (same outcome). All spawned objects are despawned; scene objects remain.
- `OnShutdown(reason)` fires once a started session ends; objects are already cleaned up.

## Callbacks (`INetworkCallbacks` / `NetworkCallbacks`)

| Callback | When | Who |
|---|---|---|
| `OnSessionStarted(runner)` | Ticks start (host: after room creation; client: after handshake). Not again after migration | all |
| `OnPlayerJoined(runner, player)` | once per member present at session start (including self) and per later member; **room membership** based; not re-raised by migration | all |
| `OnPlayerLeft(runner, player)` | member left (leave, disconnect, kick, old host) | all |
| `OnInput(runner, sink)` | each forward Tick, local input | all |
| `OnHostMigrated(runner, becameHost)` | migration complete | all |
| `OnSceneLoaded(runner, scene)` / `OnSceneReady(runner, scene)` | scene loaded on this peer / all ready (host) | see [scene-management.md](scene-management.md) |
| `OnShutdown(runner, reason)` | started session ended | that peer |
| `OnConnectFailed(runner, error)` | login/room/connect failed | that peer |

- Registration: `INetworkCallbacks` components on the same GameObject are auto-registered in `NetworkManager.Awake`. Others (or components added after Awake) use `runner.AddCallbacks(obj)` / `RemoveCallbacks(obj)`.
- `NetworkCallbacks` is a MonoBehaviour base with empty virtuals; override what you need.
- All callbacks run on the main thread.
- Typical host spawn: in `OnPlayerJoined`, `if (runner.IsHost) runner.Spawn(prefab, pos, rot, player, ObjectFlags.DestroyWhenInputAuthorityLeaves);`.

## Runtime state properties

| Member | Meaning |
|---|---|
| `Config` | settable only when no session is starting/running (else `InvalidOperationException`) |
| `Prefabs`, `Lobby`, `Session`, `Connection`, `Room` | subsystems (`Session`/`Connection` null without session) |
| `State` | `SessionState` |
| `IsStarting`, `IsRunning`, `IsHost`, `IsClient` | |
| `LocalPlayer`, `Players` | |
| `Tick` (client: predicted Tick), `DeltaTime`, `IsResimulation`, `IsForward`, `LocalAlpha` | timing |
| `DisplayName`, `DeviceId` | guest identity |
| `SpawnedObjects` (NetworkId order), `TryGetObject(id, out obj)` | objects |
| `SceneManager`, `IsSceneLoading`, `CurrentScene` | scenes |

## Static state and domain reload

Static fields are reset in `[RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]`; runtime fields carry `[NonSerialized]` so recompiles with Enter Play Mode Options (no domain/scene reload) don't restore stale values.
