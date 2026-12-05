# 4. Network objects

[한국어](../ko/guide/04-network-objects.md)

## NetworkObject

`NetworkObject` is the root component of a GameObject that is replicated over the network.

- Put exactly one on the **root** of a prefab (or of an object placed in the scene). Nested `NetworkObject`s are not supported.
- The `NetworkBehaviour`s on the same GameObject and its children make up this object's state. **The hierarchy order is the state layout**, so every peer must use the same prefab (the same build).
- The behaviour list is collected on first use. Do not add or remove `NetworkBehaviour`s after spawning. Disabled behaviours are in the list too (their state is still serialized; they only stop receiving `FixedUpdateNetwork`/`Render`).
- A `NetworkBehaviour` can receive up to 256 RPCs (more than that logs an error).

Inspector settings:

| Field | Default | Meaning |
|---|---|---|
| Prediction Mode | Auto | Whether clients predict or interpolate ([below](#predictionmode)) |
| Persist Across Scenes | false | Survives a network scene change (spawned objects only) ([chapter 8](08-scenes.md)) |

Runtime properties:

| Property | Meaning |
|---|---|
| `Id` | `NetworkId`. Assigned by the host from 1. `NetworkId.None` before spawning |
| `IsSpawned` | Registered on the network |
| `Runner` | The owning `NetworkManager`. null before spawning |
| `PrefabId` | The prefab ID used to spawn it |
| `InputAuthority`, `StateAuthority` | The authority players. `StateAuthority` of `None` means the current host |
| `HasStateAuthority`, `HasInputAuthority`, `IsProxy` | This peer's role |
| `IsPredicted` | The client simulates it with prediction |
| `IsSimulated` | This peer runs `FixedUpdateNetwork` on it (State Authority or prediction) |
| `StateTick` | The tick of the last authoritative state received (client) |
| `Flags` | The `ObjectFlags` given when spawning |
| `IsSceneObject` | An object placed in the scene |
| `Behaviours` | This object's `NetworkBehaviour` list (in hierarchy order) |

## Registering prefabs

A client looks at the **prefab ID** in the snapshot and instantiates the same prefab. Every peer must therefore know the same prefab under the same ID. There are two ways.

### Prefab table (recommended)

1. Create the table with **P2PNet → Create Config Assets** and link it in the config.
2. A prefab with a `NetworkObject` on its root is added to the table automatically when saved in the project. The table is rebaked whenever prefabs are added, deleted or moved.
3. When a session starts, the config's `PrefabTable` is added to `runner.Prefabs`.

- The ID is a hash of the prefab asset GUID (FNV-1a 32-bit, top bit set). With the same build it is the same on every peer. Renaming a prefab or moving it to another folder keeps the ID as long as the GUID is the same.
- If two prefabs' hashes collide, the baker reports an error and drops the later prefab. Duplicate that prefab to get a new GUID.
- Turning off `AutoCollect` on the table lets you manage the list by hand. The ID is still computed from the GUID.
- To rebake manually, run **P2PNet → Rebake Prefab Tables**.

### Registering in code

```csharp
runner.Prefabs.Register(playerTemplate, 1);   // id: 1..0x3FFFFFFF
```

- An inactive template GameObject works too. Spawned instances are activated. The Party Demo sample uses this approach.
- Every peer must register with the same ID before starting a session.
- There are also `Unregister(id)`, `Clear()`, `TryGetId(prefab, out id)` and `TryGetPrefab(id, out prefab)`.

A client that receives an unknown prefab ID logs an `unknown prefab id` error and keeps only the state, without a GameObject.

## Spawning

Only the host can spawn.

```csharp
var obj = runner.Spawn(
    prefab,                                   // the NetworkObject of a registered prefab
    new Vector3(0f, 1f, 0f), Quaternion.identity,
    inputAuthority: player,                   // the player who provides input (omit if none)
    flags: ObjectFlags.DestroyWhenInputAuthorityLeaves,
    onBeforeSpawned: (r, o) => o.GetComponent<Player>().Team = team);   // initial state that goes into the first snapshot
```

- The `Spawn(prefab, inputAuthority, flags, onBeforeSpawned)` overload uses the prefab's position/rotation.
- The position/rotation arguments apply **only to the host instance**. A `NetworkTransform` is needed to deliver them to clients.
- `onBeforeSpawned` is called before registration. `[Networked]` values set here are carried in the first snapshot and are already applied when `Spawned()` runs on clients.
- On the host, `Spawned()` is called before `Spawn` returns.
- On a client, when the next snapshot arrives the same prefab is instantiated, the first authoritative state is applied, and then `Spawned()` is called.
- A spawned instance is named `PrefabName #NetworkId` (for debugging).
- Errors: `InvalidOperationException("the session is not running")` when there is no session, `"only the host can spawn network objects"` on a client, `ArgumentException` for an unregistered prefab.

Lookup:

- `runner.SpawnedObjects`: spawned objects (in NetworkId order).
- `runner.TryGetObject(id, out obj)`: find by ID.

## Despawning

```csharp
runner.Despawn(obj);   // host only
```

- `Despawned(runner)` is called on every peer and then the GameObject is destroyed.
- Calling `Destroy` on a spawned object on the host also removes it from the network.
- Calling `Destroy` on a client only logs a warning, and the state is kept without a GameObject. Clients have no permission to despawn. If a despawn is needed, ask the host with an RPC.
- `Shutdown()` removes every spawned object. Objects placed in the scene stay in the scene.

## ObjectFlags

| Flag | Meaning |
|---|---|
| `None` | Default |
| `DestroyWhenInputAuthorityLeaves` | The host despawns it when the Input Authority player leaves the room. Use it for player characters. |
| `DestroyWhenStateAuthorityLeaves` | The host despawns it when the State Authority client leaves. Without it the host takes over authority. |

Without flags, only the departed player's authority is cleared and the object stays under host authority.

## Changing authority

### Decided by the host

```csharp
// ball: a spawned NetworkObject
runner.SetAuthority(ball, inputAuthority: player);                          // hand over input only (state stays with the host)
runner.SetAuthority(ball, inputAuthority: player, stateAuthority: player);  // state goes to the client too
runner.SetAuthority(ball, PlayerRef.None);                                  // take everything back
```

### Requested by a client

```csharp
ball.RequestStateAuthority();   // client: request it (inside a behaviour: Object.RequestStateAuthority())
ball.ReleaseStateAuthority();   // client: give it back
```

- Default approval rule: approved only when the object is under host authority and the requester is that object's Input Authority. Objects with no Input Authority (shared objects such as enemies, bosses, doors and switches) are denied by default.
- The host ignores state packets (`ClientObjectState`) sent by a client that was denied.
- To let clients take objects with no Input Authority, allow it explicitly with a filter on the host after the session starts. The filter applies only to objects under host authority (or already held by the requester). The client can write the state of an approved object freely, so allow only the objects that need it.

```csharp
public override void OnSessionStarted(NetworkManager runner)
{
    if (!runner.IsHost) return;
    runner.Session.AuthorityRequestFilter = (player, entry) =>
        entry.Meta.PrefabId == BallPrefabId && entry.Meta.InputAuthority.IsNone;   // only balls nobody is controlling can be taken
}
```

- Calling `RequestStateAuthority()` on the host takes back State Authority given to a client.
- The approved/denied counts are available as `runner.Session.Prediction.AuthorityRequestsApproved`/`Denied`.

### Objects a client has State Authority over

- That client runs `FixedUpdateNetwork` and sends the state to the host every tick. The host applies it and forwards it to the other clients in snapshots.
- On the host's screen this object is not interpolated; it is shown with the latest received value (a known limitation).
- The host does not validate that client's values. Do not use this for objects where cheating matters.
- When the owning client leaves, the object is despawned or taken over by the host depending on the `DestroyWhenStateAuthorityLeaves` flag.

### When authority changes

- Every behaviour receives `AuthorityChanged()`. It is also received when this peer's role changes because of host migration.
- Whether the object is predicted (`IsPredicted`) is recomputed.
- For an object that just lost authority, the authoritative state in the next snapshot is applied immediately.

## PredictionMode

| Value | Client behaviour |
|---|---|
| `Auto` (default) | Predicted when the local player has Input Authority, interpolated otherwise |
| `Interpolated` | Always interpolated. Even for an object you provide input to, there is input delay (one RTT) but no reconciliation |
| `Predicted` | Always predicted. Other players' objects are simulated locally too and corrected with the authoritative state. Use it for things that collide with your own character often, such as a ball |

- The host never predicts regardless of the mode (it is the authority).
- You can change it at runtime with `obj.PredictionMode = ...`.
- When predicting someone else's object with `Predicted`, that player's input is unknown. A client can read only its own input, so `GetInput` returns false. Use it for things that move without input (balls, projectiles).

## Scene objects

A `NetworkObject` placed directly in the scene also becomes a network object. It does not need to be in the prefab table.

- When a session starts (and every time a network scene is loaded) the host spawns the scene's `NetworkObject`s in hierarchy order.
- A client does not create new ones; it binds to the objects in the same order in its own scene.
- They start with the host as State Authority, no Input Authority and no flags. Change this with `SetAuthority` if needed.
- They stay in the scene after the session ends.
- The detailed rules are in [chapter 8](08-scenes.md#scene-objects).

## Lifecycle summary

Host:

1. `Spawn` → Instantiate (activated if the template is inactive) → `onBeforeSpawned`
2. Registration → `Spawned()` on every behaviour
3. `FixedUpdateNetwork` every tick, `Render` every frame
4. `Despawn` (or `Destroy`, flag-based cleanup, `Shutdown`) → `Despawned(runner)` → Destroy

Client:

1. A new object in the snapshot → instantiate the same prefab → `ReadState` with the first state → `Spawned()`
2. Interpolated objects: `Interpolate` → `Render` every frame. Predicted objects: `FixedUpdateNetwork` every tick (plus re-runs during reconciliation), `Render` every frame
3. Gone from the snapshot → `Despawned(runner)` → Destroy
