---
title: Replication and snapshots (HostReplication, ClientReplication, NetworkObjectRegistry)
doc_id: agents.client.replication
audience: ai-agent
layer: core
summary: State-based replication - why spawns/despawns live in snapshots, host capture with byte-array reuse, 64-Tick history, per-client baseline/ack, object-level deltas, part splitting, client reassembly and baseline handling, ApplyWorld spawn/despawn/meta/state application, interpolation buffer, size limits, host spawn API, and leave cleanup.
keywords: [replication, snapshot, delta, baseline, ack, HostReplication, ClientReplication, NetworkObjectRegistry, ApplyWorld, INetworkObjectHandler, IObjectSpawner, BufferedObjectHandler, ObjectMeta, ObjectFlags, NetworkId, nextNetworkId, parts, full snapshot, late join, Spawn, Despawn, SetAuthority, interpolation buffer, bandwidth]
source_paths:
  - unity/Packages/com.bonobo.p2pnet/Runtime/Core/Replication/HostReplication.cs
  - unity/Packages/com.bonobo.p2pnet/Runtime/Core/Replication/ClientReplication.cs
  - unity/Packages/com.bonobo.p2pnet/Runtime/Core/Replication/NetworkObjectRegistry.cs
  - unity/Packages/com.bonobo.p2pnet/Runtime/Core/Replication/NetworkObjects.cs
  - unity/Packages/com.bonobo.p2pnet/Runtime/Core/Session/NetworkSession.Replication.cs
  - unity/Packages/com.bonobo.p2pnet/Runtime/Protocol/Messages/SnapshotMessages.cs
  - unity/Packages/com.bonobo.p2pnet/Runtime/Protocol/NetworkId.cs
related: [agents.protocol.messages, agents.client.prediction, agents.unity.objects, agents.client.session]
canonical_human_docs: [docs/architecture.md#52-snapshots-state-based-replication]
---

# Replication and snapshots (HostReplication, ClientReplication, NetworkObjectRegistry)

## Design: spawns and despawns are part of snapshots

There are no separate reliable Spawn/Despawn messages. New objects (with meta and state) and removed IDs are included in snapshots. Consequences:

- No ordering problem between unreliable snapshots and reliable events.
- Late join is the same as "no baseline": the client gets a full snapshot.
- A lost snapshot is repaired by the next one (each carries the latest state relative to the acked baseline).

## Core object contracts (`NetworkObjects.cs`)

```csharp
public interface INetworkObjectHandler
{
    void WriteState(BitWriter writer);             // serialize current state (must be deterministic)
    void ReadState(BitReader reader, Tick tick);   // apply authoritative state
}
public interface IPredictionComparer { bool PredictionMatches(byte[] predicted, byte[] authoritative); }
public interface IObjectSpawner
{
    INetworkObjectHandler Spawn(NetworkId id, ObjectMeta meta);   // client: create local object for a new snapshot entry
    void Despawn(NetworkId id, INetworkObjectHandler handler);
}
```

- `NetworkObjectEntry`: per-object record (`Id`, `Meta`, handler, state history of 32 samples (`HistoryCapacity`), `Predicted` flag, `LatestStateTick`).
- `ObjectMeta`: `PrefabId`, `StateAuthority` (None = current host), `InputAuthority`, `Flags`.
- `ObjectFlags`: `None`, `DestroyWhenInputAuthorityLeaves` (1), `DestroyWhenStateAuthorityLeaves` (2).
- Unity's `NetworkObject` implements `INetworkObjectHandler` and `IPredictionComparer`; `NetworkManager` implements `IObjectSpawner`.

## Host capture (`HostReplication`)

- On every send Tick, calls `WriteState` on every object and records the bytes.
- If an object's bytes equal its previous capture, the **same `byte[]` instance** is reused. Later comparisons are mostly reference equality, and memory is saved.
- Keeps the last **64 Ticks** of captures.
- Per client: baseline = last snapshot Tick the client acked (`ClientInputHeader.ackSnapshot`). If the baseline is inside the history → delta; otherwise → full snapshot (baseline 0).
- Delta granularity is **per object**: a changed object sends its entire state bytes. There is no per-field dirty tracking; small state is achieved by varints and quantization from the generator.
- Entries: changed or new objects (new ones include meta + state; meta changes set `hasMeta`). Removed: IDs in baseline but no longer present.
- Header also carries input margin, last processed input Tick, and `nextNetworkId`.
- Split into parts so each packet ≤ `MaxGamePacketBytes` (1000). More than 32 parts (~30 KB) throws.

## Client reassembly (`ClientReplication`)

- Collects parts per Tick (up to 8 Ticks pending). Reconstructs when all parts arrive; older incomplete Ticks are discarded.
- If the referenced baseline is missing, the snapshot is dropped; because the client then stops acking, the host soon sends a full snapshot. Counter: `session.SnapshotsMissingBaseline`.
- Acks only fully assembled Ticks.
- Keeps received snapshots per Tick so baseline + changes rebuild the full world.

## Applying the world (`NetworkObjectRegistry.ApplyWorld`)

Compares the reconstructed world with current objects:

- New ID → `IObjectSpawner.Spawn` then `ReadState`.
- Missing ID → `IObjectSpawner.Despawn`.
- Meta changed → `MetaChanged` event (authority changes).
- State bytes reference changed → `ReadState` (only for those objects).
- Objects where the local player is State Authority → not applied (client owns them).
- Predicted objects (`entry.Predicted`) → not applied directly; reconciliation handles them, except newly created objects and objects that just lost local authority.
- Every snapshot sample is pushed to the per-object interpolation buffer (32 samples).
- Unknown prefab on the Unity side → `BufferedObjectHandler` stores state without a GameObject (logs `unknown prefab id 0x...`).

## Host spawn API (`NetworkSession.Replication.cs`)

| Method | Purpose |
|---|---|
| `Spawn(uint prefabId, INetworkObjectHandler handler, PlayerRef inputAuthority = default, ObjectFlags flags = None, PlayerRef stateAuthority = default)` | host only; assigns next `NetworkId` |
| `Despawn(NetworkId id)` | host only |
| `SetAuthority(NetworkId id, PlayerRef inputAuthority, PlayerRef stateAuthority = default)` | host only |
| `HasStateAuthority(entry)`, `HasInputAuthority(entry)` | role checks |
| `ReplicatedStateAt(Tick, NetworkId)` | captured bytes for tests |
| `Objects` (`NetworkObjectRegistry`) | events `Spawned`, `Despawned`, `MetaChanged`; `Spawner` |

`NetworkId`s start at 1. `nextNetworkId` in each snapshot lets a new host continue without collisions (after migration it is also raised to ≥ max existing ID + 1).

## Cleanup when a member leaves

The host, on `MemberLeft`, for each object:

- Input Authority = leaver and `DestroyWhenInputAuthorityLeaves` → despawn.
- State Authority = leaver and `DestroyWhenStateAuthorityLeaves` → despawn; otherwise host takes State Authority back.
- Otherwise the leaver's authority fields are cleared (object stays host-owned).

## Size limits for replication

| Limit | Value |
|---|---|
| Object state (all behaviours) | ≤900 bytes; exceeding logs `WriteState failed ... state is N bytes (max 900)` in Unity and empties that behaviour state |
| Entries per part | ≤1024 |
| Removed IDs | ≤4096 |
| Parts per Tick | ≤32 (~30 KB) |
| Host history | 64 Ticks |
| Client pending Ticks | 8 |
| Interpolation buffer | 32 samples per object |

## Measured replication performance

- Loopback, 20 moving objects, ~9-byte state each: ~7.7 KB/s.
- Delta snapshot of an unchanged world: 10 bytes.
- At 30% loss, every completed Tick's reconstructed state matches the host capture byte-for-byte (`ReplicationTests`).

## Replication statistics

`session.FullSnapshotsSent`, `DeltaSnapshotsSent`, `SnapshotsMissingBaseline`, `session.Stats` (bytes, snapshots sent/received). Many full snapshots relative to deltas indicates acks are frequently breaking (loss, missing baselines).

## Tests for replication

`dotnet/P2PNet.Core.Tests/Replication/ReplicationTests.cs` (codec, delta, loss), `SessionReplicationTests.cs` (end-to-end with sockets), helpers `ToyObject`, `ToySpawner`.
