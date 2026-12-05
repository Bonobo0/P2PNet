---
title: Unity built-in components - NetworkTransform, NetworkRigidbody, NetworkAnimator, NetworkParticleSystem
doc_id: agents.unity.components
audience: ai-agent
layer: unity
summary: State layouts, settings, simulation vs presentation split, BeforeTick/AfterTick behavior, Teleport, precision snapping, kinematic proxies, trigger/emit counters, late-join behavior, ComparePrediction=false, recommended component combinations, and how to author a new built-in component.
keywords: [NetworkTransform, NetworkRigidbody, NetworkAnimator, NetworkParticleSystem, Teleport, SnapToNetworkPrecision, SimulatedPosition, smooth rendering, LocalAlpha, kinematic proxy, linearVelocity, SetTrigger, trigger counter, layer state hash, Play, Stop, Emit, seed, late join, ComparePrediction, Physics.Simulate, MovePosition, presentation state]
source_paths:
  - unity/Packages/com.bonobo.p2pnet/Runtime/Unity/Components/NetworkTransform.cs
  - unity/Packages/com.bonobo.p2pnet/Runtime/Unity/Components/NetworkRigidbody.cs
  - unity/Packages/com.bonobo.p2pnet/Runtime/Unity/Components/NetworkAnimator.cs
  - unity/Packages/com.bonobo.p2pnet/Runtime/Unity/Components/NetworkParticleSystem.cs
related: [agents.unity.objects, agents.client.prediction, agents.unity.manager, agents.dev.recipes]
canonical_human_docs: [docs/architecture.md#741-networktransform--networkrigidbody, docs/architecture.md#742-networkanimator--networkparticlesystem-presentation-state, docs/guide/07-components.md]
---

# Unity built-in components - NetworkTransform, NetworkRigidbody, NetworkAnimator, NetworkParticleSystem

All four are `NetworkBehaviour`s in `PKG/Runtime/Unity/Components/`, `[DisallowMultipleComponent]`. Component order is part of the object state layout; all peers must use the same prefab configuration.

| Component | Syncs | Requires |
|---|---|---|
| `NetworkTransform` | local position, rotation, optional scale | — |
| `NetworkRigidbody` | velocity, angular velocity, sleep | `Rigidbody` + `NetworkTransform` on same object |
| `NetworkAnimator` | Animator parameters, triggers, layer states | `Animator` |
| `NetworkParticleSystem` | Play/Stop/Emit events, random seed | `ParticleSystem` |

## NetworkTransform

### NetworkTransform settings

| Setting | Default | Meaning |
|---|---|---|
| Sync Position | true | local position |
| Sync Rotation | true | local rotation, smallest-three 32 bits |
| Sync Scale | false | 3 floats |
| Position Range | 512 | ±range in local space; clamped outside |
| Position Precision | 0.01 | metres |
| Smooth Rendering | true | interpolate simulated objects between Ticks |
| Snap To Network Precision | true | quantize position/rotation every Tick |

- State: `u8 teleportKey`, position (17 bits/axis at defaults), rotation 32 bits, optional scale.
- Smaller range/precision → smaller state (e.g., ±64 m at 0.02).
- Syncs **local** coordinates; parenting is not synced.
- Code templates: `Configure(position, rotation, scale, positionRange, positionPrecision)`.
- Public: `Teleport(localPosition, localRotation)`, `SimulatedPosition`, `SimulatedRotation`, `SyncPosition`, `SyncRotation`, `SyncScale`, `PositionRange`, `PositionPrecision`.

### NetworkTransform simulation vs presentation split

Keeps the last two Ticks' simulated values (previous/current):

1. `FixedUpdateNetwork` and physics move the Transform.
2. `AfterTick`: capture Transform into state and snap to network precision — host and predicting clients start from identical quantized values so byte comparison works.
3. `Render` (simulated objects): write lerp(previous, current, `LocalAlpha`) into the Transform → smooth at 30 Hz.
4. `BeforeTick`: restore the Transform to the simulated value.

Proxies: `IInterpolatedBehaviour` Lerp/Slerp between two snapshots.

### NetworkTransform pitfalls

- Transform changes outside `FixedUpdateNetwork` (Update, coroutines) are reverted at the next `BeforeTick`.
- Use `Teleport` for respawn/warp (changes `teleportKey`, so proxies jump without interpolating). Call from State Authority or a predicting peer.
- During a render frame `transform.position` is the interpolated display value; read `SimulatedPosition` for simulation.
- Host spawn position is captured in `Spawned()` and sent in the first snapshot.

## NetworkRigidbody

| Setting | Default |
|---|---|
| Velocity Range | ±64 |
| Velocity Precision | 0.01 |

- Simulating peer: physics drives the Rigidbody normally. `BeforeTick` restores velocity to the simulated state (so resimulation starts from authoritative velocity); `AfterTick` captures it. Uses `linearVelocity`.
- Proxy: forced kinematic so local gravity/collisions cannot move it; follows `NetworkTransform` interpolation. Original settings restored when authority changes or the peer becomes host.
- `Rigidbody.interpolation` is turned off (NetworkTransform handles render smoothing).
- Public: `Body`, `SimulatedVelocity`, `IsDriven` (physics moves it on this peer).
- Apply forces in `FixedUpdateNetwork` under `HasStateAuthority`.
- Limitations: predicted body vs kinematic proxy collisions differ from host → corrections; PhysX nondeterministic; no `Rigidbody2D`.
- Verified: host-Tick physics falling box matches free-fall on Core client; Core host moving bodies are followed kinematically by Unity clients (PlayMode).

## Physics character pattern

Kinematic Rigidbody moved with `MovePosition` in `FixedUpdateNetwork` (sample `PartyPlayer`): pushes dynamic boxes, remains deterministic for prediction.

```csharp
public override void FixedUpdateNetwork()
{
    if (!GetInput(out PlayerInput input)) return;
    var body = GetComponent<Rigidbody>();   // isKinematic = true, useGravity = false
    var move = new Vector3(input.MoveX, 0f, input.MoveZ) / 127f;
    body.MovePosition(transform.position + move * (6f * Runner.DeltaTime));
}
```

## Presentation components: counters instead of event messages

`NetworkAnimator` and `NetworkParticleSystem` send one-shot effects as **counters inside state**, not messages. Robust to loss and reordering; late joiners take the first state as a baseline and do not replay past effects.

- Authority side (State Authority or predicting peer) calls `SetTrigger`/`Play`/`Stop`/`Emit` → counter increments and the effect runs locally immediately.
- During resimulation only the counter changes; no effect.
- Proxies run the effect once when the received counter changes.
- Calls on a proxy affect only that screen.
- Both have `ComparePrediction = false` to avoid rollbacks from frame-varying Animator state.

## NetworkAnimator

- Authority uses Animator normally for parameters; use `net.SetTrigger("Jump")` (or `SetTrigger(int hash)`) instead of `animator.SetTrigger`.
- State: float (32 bits), int (varint), bool (1 bit) parameters every state (curve-driven parameters excluded); per-trigger u8 counter; per-layer current (or next, if transitioning) state hash 32 bits.
- Parameter list comes from the AnimatorController; all peers need the same controller (parameter order).
- First state: jump directly to the layer state. Afterwards, if not transitioning and the hash differs 3 times in a row → `Play` to resync.
- Unknown trigger name → local only.
- Public: `SetTrigger(string)`, `SetTrigger(int)`, `Animator`.

## NetworkParticleSystem

- State: `u8 play, u8 stop, u8 emit, u16 emitCount, bool playing, u32 seed`.
- `Play()`: seed from (NetworkId, play counter); clears particles and plays with that `randomSeed` so all peers see identical shapes.
- `Emit(count)`: 0–65535. `Stop()`: `StopEmitting` (live particles remain).
- Late join restores only playing **looped** effects; past one-shot emits are not replayed.
- Disable **Play On Awake** on the ParticleSystem.
- Public: `Play()`, `Stop()`, `Emit(int)`, `Seed`, `Particles`.

## Verification of presentation components

- `PresentationComponentTests` (PlayMode unit): parameters, single trigger fire, late-join layer state, same seed, emit dedup.
- `NetworkManagerPlayModeTests.Presentation.cs`: three Unity managers (host, client, late joiner) over real UDP loopback with `SimulatePhysics = false`; triggers/emit propagate once, counts propagate, late joiner jumps to state without replay, `Stop()` propagates.

## Recommended combinations

| Object | Components |
|---|---|
| Walking character | `NetworkObject` + `NetworkTransform` + kinematic `Rigidbody` + game script (+ `NetworkAnimator`) |
| Pushable box, ball | `NetworkObject` + `NetworkTransform` + `Rigidbody` + `NetworkRigidbody` |
| FX object (pad, trap) | `NetworkObject` + `Animator` + `NetworkAnimator` + `ParticleSystem` + `NetworkParticleSystem` + script |
| Static game state | `NetworkObject` + script with `[Networked]` fields (scene-placed) |

Host-owned FX pad example: only the host runs `FixedUpdateNetwork`, sets Animator ints/bools, calls `fx.Play()` before `Emit` (Play clears particles), `net.SetTrigger("Pulse")`, `fx.Emit(40)`, `fx.Stop()`; clients see identical effects from state. Test-host version: `Assets/P2PNetTest/Scripts/FxPad.cs`.

## Authoring a new built-in component (checklist)

- Inherit `NetworkBehaviour`; add `[DisallowMultipleComponent]`, `[AddComponentMenu("P2PNet/...")]`, `[RequireComponent]` as needed.
- Document the state layout in the class comment, including fields that must match across peers.
- Deterministic `WriteState`/`ReadState`.
- `[System.NonSerialized]` on runtime/cache fields.
- Split by role: simulating (`Object.IsSimulated`) writes state; proxy (`IsSpawned && !Object.IsSimulated`) applies (use `IInterpolatedBehaviour` for smoothness); unspawned (tests call WriteState/ReadState directly) records like authority and applies like proxy (see `NetworkAnimator`).
- Tick-path Transform changes via `INetworkTickHooks`.
- Presentation state → `ComparePrediction => false`; one-shots only when `Runner.IsForward`.
- Tests: EditMode round-trip (`TransformComponentTests`), PlayMode unit (`PresentationComponentTests`), PlayMode network with `CreatePeer`.
- Docs: `docs/architecture.md` §7.4.x, `docs/guide/07-components.md`, `api-reference.md`, this file.
