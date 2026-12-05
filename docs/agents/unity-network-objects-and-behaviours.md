---
title: Unity NetworkObject, NetworkBehaviour, state layout, prefab IDs, spawning
doc_id: agents.unity.objects
audience: ai-agent
layer: unity
summary: NetworkObject and NetworkBehaviour APIs and lifecycle, per-behaviour length-prefixed state layout, custom WriteState/ReadState and IInterpolatedBehaviour, prediction comparison, prefab registration (baked tables vs code), prefab ID ranges, host Spawn/Despawn/SetAuthority, client instantiation, destroy semantics, ObjectFlags, PredictionMode.
keywords: [NetworkObject, NetworkBehaviour, Spawned, Despawned, FixedUpdateNetwork, Render, AuthorityChanged, WriteState, ReadState, IInterpolatedBehaviour, Interpolate, ComparePrediction, IPredictionComparer, state layout, behaviour order, prefab table, NetworkPrefabTable, NetworkPrefabRegistry, NetworkPrefabId, FromGuid, baker, Rebake Prefab Tables, Spawn, Despawn, SetAuthority, onBeforeSpawned, ObjectFlags, PredictionMode, unknown prefab id, 900 bytes]
source_paths:
  - unity/Packages/com.bonobo.p2pnet/Runtime/Unity/NetworkObject.cs
  - unity/Packages/com.bonobo.p2pnet/Runtime/Unity/NetworkBehaviour.cs
  - unity/Packages/com.bonobo.p2pnet/Runtime/Unity/NetworkManager.Objects.cs
  - unity/Packages/com.bonobo.p2pnet/Runtime/Unity/NetworkPrefabTable.cs
  - unity/Packages/com.bonobo.p2pnet/Editor/NetworkPrefabTableBaker.cs
related: [agents.client.replication, agents.client.prediction, agents.sourcegen, agents.unity.components, agents.client.scenes]
canonical_human_docs: [docs/architecture.md#72-object-state-layout, docs/architecture.md#73-spawning-and-prefab-ids, docs/guide/04-network-objects.md, docs/guide/05-state-and-rpc.md]
---

# Unity NetworkObject, NetworkBehaviour, state layout, prefab IDs, spawning

## NetworkObject rules

- One per prefab or scene object, on the **root**. Nested `NetworkObject`s are not supported.
- Its state = all `NetworkBehaviour`s on the same GameObject and children, in **hierarchy order**. That order is the wire layout; all peers need the same prefab (same build).
- The behaviour list is collected on first use (`Attach`/`WriteState`/`ReadState`); templates assembled at runtime with `AddComponent` work. Never add/remove behaviours after spawn.
- Disabled behaviours/inactive GameObjects stay in the list (state still serialized) but get no `FixedUpdateNetwork`, `Render`, or interpolation. In edit mode check `enabled && gameObject.activeInHierarchy`.
- Implements Core `INetworkObjectHandler` and `IPredictionComparer`.
- Only the first 256 behaviours can receive RPCs.

### NetworkObject inspector and properties

| Member | Meaning |
|---|---|
| `PredictionMode` (inspector, default `Auto`) | `Auto`, `Interpolated`, `Predicted` |
| `PersistAcrossScenes` (inspector, default false) | survive network scene change; set on the prefab |
| `Id` | `NetworkId` (None before spawn) |
| `IsSpawned`, `Runner`, `PrefabId` | |
| `InputAuthority`, `StateAuthority` | `StateAuthority == None` → current host |
| `HasStateAuthority`, `HasInputAuthority`, `IsProxy` | this peer's role |
| `IsPredicted` | client predicts it |
| `IsSimulated` | this peer runs `FixedUpdateNetwork` (State Authority or predicted) |
| `StateTick` | last authoritative state Tick (client) |
| `Flags`, `IsSceneObject`, `Behaviours`, `Entry` | |
| `RequestStateAuthority()` / `ReleaseStateAuthority()` | client request/release; on host, reclaim |

## Object state layout

```
object state = [varuint len₀][behaviour₀ state] [varuint len₁][behaviour₁ state] ...
```

- Lengths let interpolation read each behaviour's from/to slices independently (`BitReader.ReadSlice`, zero-copy). A behaviour that reads too little or too much cannot corrupt others; its error logs once per object and is ignored.
- Total ≤900 bytes. Exceeding logs `WriteState failed ... state is N bytes (max 900)` and that behaviour's state becomes empty.
- Prediction comparison: `NetworkObject.PredictionMatches` compares per behaviour, skipping behaviours with `ComparePrediction == false` (e.g., NetworkAnimator, NetworkParticleSystem).
- Layout changes (add/remove/reorder behaviours or `[Networked]` fields, change types) break compatibility between builds.

## NetworkBehaviour API

| Member | Called / meaning |
|---|---|
| `Spawned()` | after registration; on clients, first authoritative state already applied |
| `FixedUpdateNetwork()` | every Tick this peer simulates the object |
| `Render()` | every frame in LateUpdate after interpolation; presentation only |
| `AuthorityChanged()` | authority/role changed (including via migration) |
| `Despawned(NetworkManager runner)` | before Destroy; also on session end |
| `WriteState(BitWriter)` / `ReadState(BitReader)` | default calls generated `SerializeNetworked`/`DeserializeNetworked` |
| `virtual bool ComparePrediction` | default true; false excludes from misprediction check |
| `GetInput<T>(out T)` | Input Authority's current-Tick input |
| `Object`, `Runner`, `Id`, `IsSpawned`, `HasStateAuthority`, `HasInputAuthority`, `IsProxy` | |

Generated-code hooks on `NetworkBehaviour` (used by the source generator; keep in sync with `GeneratorHarness` stubs): `SerializeNetworked`, `DeserializeNetworked`, `SendRpc`, `TryGetRpcMeta`, `InvokeRpc`.

Unity messages (`Awake`, `Start`, `Update`) still run, but change network state only in `FixedUpdateNetwork` (or `onBeforeSpawned`/`Spawned`). Values changed on proxies are overwritten by the next snapshot.

### Optional interfaces

| Interface | Members | Use |
|---|---|---|
| `IInterpolatedBehaviour` | `Interpolate(BitReader from, BitReader to, float alpha)` | proxies only, each frame; must not modify network state fields |
| `INetworkTickHooks` | `BeforeTick()`, `AfterTick()` | Tick-path Transform handling (NetworkTransform/Rigidbody) |

### When ReadState is called

1. Proxy receives a snapshot. 2. Prediction rollback. 3. Authority change. The reader is valid only during the call.

### Custom serialization example

```csharp
public sealed class Elevator : NetworkBehaviour, IInterpolatedBehaviour
{
    private float _height;   // 0..20 m
    public override void FixedUpdateNetwork() => _height = Mathf.PingPong(Runner.Tick.Raw * Runner.DeltaTime, 20f);
    public override void WriteState(BitWriter w) { base.WriteState(w); w.WriteQuantizedFloat(_height, 0f, 20f, 0.01f); }
    public override void ReadState(BitReader r) { base.ReadState(r); _height = r.ReadQuantizedFloat(0f, 20f, 0.01f); Apply(_height); }
    public void Interpolate(BitReader from, BitReader to, float alpha)
    {
        float a = from.ReadQuantizedFloat(0f, 20f, 0.01f), b = to.ReadQuantizedFloat(0f, 20f, 0.01f);
        transform.localPosition = new Vector3(0f, Mathf.Lerp(a, b, alpha), 0f);
    }
    public override void Render() { if (Object.IsSimulated) Apply(_height); }
    private void Apply(float h) => transform.localPosition = new Vector3(0f, h, 0f);
}
```

Call `base.WriteState/ReadState` first when also using `[Networked]` fields. Same state must always produce the same bytes.

## Prefab registration and IDs

Clients instantiate by prefab ID from snapshots, so all peers must map the same ID to the same prefab.

### Prefab ID ranges (`NetworkPrefabId`)

| Kind | Range / rule |
|---|---|
| Baked (editor) | FNV-1a 32 of prefab asset GUID with top bit set (0x80000000), `FromGuid(guid)`, `IsBaked(id)` |
| Scene object | bit 0x40000000: `0x40000000 | (loadId & 0x3FFF) << 16 | index`, `SceneObject(loadId, index)`, `IsSceneObject(id)` |
| Code-registered | 1..0x3FFFFFFF (`MaxRuntimeId`) |

### Baked prefab tables (recommended)

- Menu **P2PNet → Create Config Assets**: creates `Assets/P2PNet/Resources/NetworkConfig.asset` (auto-loaded) and `Assets/P2PNet/NetworkPrefabTable.asset`, linked via `NetworkConfig.PrefabTable`.
- Baker (`Editor/NetworkPrefabTableBaker.cs`) collects prefabs whose **root** has `NetworkObject`; `AutoCollect` tables rebake when prefabs are added/removed/moved. Manual: **P2PNet → Rebake Prefab Tables**.
- Renaming/moving a prefab keeps its GUID → same ID. Hash collision → baker error and the later prefab is excluded; duplicate the prefab for a new GUID.
- `AutoCollect = false` → maintain entries manually; IDs still from GUID.
- `NetworkPrefabTable` members: `AutoCollect`, `Entries` (`Prefab`, `Id`, `Guid`).

### Code registration

```csharp
runner.Prefabs.Register(playerTemplate, 1);   // 1..0x3FFFFFFF; all peers, before the session starts
```

Inactive template GameObjects are allowed (spawned instances are activated). `NetworkPrefabRegistry`: `Register`, `Unregister(id)`, `Clear()`, `AddTable(table)`, `TryGetPrefab(id, out prefab)`, `TryGetId(prefab, out id)`, `Count`. The sample Party Demo registers IDs 1 (player) and 2 (box) by code.

Unknown ID on a client → error `unknown prefab id 0x...` and the state is held without a GameObject (`BufferedObjectHandler`).

## Spawning (host only)

```csharp
var obj = runner.Spawn(prefab, new Vector3(0, 1, 0), Quaternion.identity,
    inputAuthority: player,
    flags: ObjectFlags.DestroyWhenInputAuthorityLeaves,
    onBeforeSpawned: (r, o) => o.GetComponent<Player>().Team = team);
```

- Overload `Spawn(prefab, inputAuthority, flags, onBeforeSpawned)` uses the prefab's own position/rotation.
- Position/rotation apply only to the host instance; clients need a state behaviour (`NetworkTransform`) to receive them.
- Order on host: Instantiate (activate inactive template) → `onBeforeSpawned` (initial `[Networked]` values, included in the first snapshot) → register in Core → `Objects.Spawned` → `Attach` → `Spawned()` (before `Spawn` returns).
- Client: snapshot with new ID → `IObjectSpawner.Spawn` instantiates the same prefab → first authoritative `ReadState` → `Spawned()`.
- Instance name: `PrefabName #NetworkId`.
- Errors: no session → `InvalidOperationException("the session is not running")`; client → `"only the host can spawn network objects"`; unregistered prefab → `ArgumentException` (`... is not a registered network prefab`; pass the prefab asset, not a scene instance).

## Despawning and destroy semantics

- `runner.Despawn(obj)` (host only) → on all peers `Despawned(runner)` then `Destroy` (handled in `Objects.Despawned`).
- Host `Destroy` of a spawned object → network despawn.
- Client `Destroy` → warning `... was destroyed locally, but only the host can despawn network objects. Its state is kept without a GameObject.`; ask the host via RPC.
- Client calling `Despawn` → `InvalidOperationException("only the host can despawn network objects")`.
- `Shutdown()` despawns all spawned objects; scene objects stay.

## ObjectFlags

| Flag | Effect when a player leaves |
|---|---|
| `None` | leaver's authority cleared; object stays host-owned |
| `DestroyWhenInputAuthorityLeaves` | host despawns when Input Authority leaves (player characters) |
| `DestroyWhenStateAuthorityLeaves` | host despawns when client State Authority leaves; otherwise host takes over |

## Changing authority (host)

```csharp
runner.SetAuthority(ball, inputAuthority: player);                          // input only
runner.SetAuthority(ball, inputAuthority: player, stateAuthority: player);  // state to client
runner.SetAuthority(ball, PlayerRef.None);                                  // reclaim all
```

Client requests and the approval filter: [input-prediction-and-authority.md](input-prediction-and-authority.md#state-authority-transfer).

## PredictionMode recalculation

`Auto` predicts when the local player is Input Authority. Recomputed on authority change and migration completion. `Predicted` on others' objects has no input (`GetInput` false). Host never predicts.

## Lifecycle summary

Host: Spawn → Instantiate → `onBeforeSpawned` → register → `Spawned()` → per Tick `FixedUpdateNetwork`, per frame `Render` → Despawn/Destroy/flag cleanup/Shutdown → `Despawned` → Destroy.

Client: new object in snapshot → Instantiate → `ReadState` → `Spawned()` → interpolated: `Interpolate` + `Render` per frame; predicted: `FixedUpdateNetwork` per Tick (+ replays) + `Render` → removed from snapshot → `Despawned` → Destroy.

## Querying objects

`runner.SpawnedObjects` (NetworkId order), `runner.TryGetObject(id, out obj)`.
