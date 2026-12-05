---
title: Input, client prediction, reconciliation, and State Authority transfer
doc_id: agents.client.prediction
audience: ai-agent
layer: core+unity
summary: The input pipeline (INetworkInput, redundant sends, host input buffers, repeat-last-input), ISimulation contract, which objects simulate where, byte-exact misprediction detection, rollback and resimulation, snaps, determinism rules for predicted code, button edge handling, quantization snapping, State Authority request/release and ClientObjectState, PredictionStats.
keywords: [input, INetworkInput, OnInput, NetworkInputSink, GetInput, TryGetInput, ISimulation, WriteInput, Simulate, prediction, reconciliation, rollback, resimulation, IsResimulation, IsForward, misprediction, snap, MaxResimulationTicks, determinism, quantization, button press, PredictionMode, State Authority transfer, RequestStateAuthority, AuthorityRequestFilter, ClientObjectState, LateInputs, PredictionStats, physics prediction]
source_paths:
  - unity/Packages/com.bonobo.p2pnet/Runtime/Core/Session/NetworkSession.Prediction.cs
  - unity/Packages/com.bonobo.p2pnet/Runtime/Core/Session/Simulation.cs
  - unity/Packages/com.bonobo.p2pnet/Runtime/Protocol/Messages/InputMessages.cs
  - unity/Packages/com.bonobo.p2pnet/Runtime/Unity/NetworkManager.Objects.cs
  - unity/Packages/com.bonobo.p2pnet/Runtime/Unity/NetworkCallbacks.cs
related: [agents.client.replication, agents.unity.objects, agents.unity.components, agents.dev.troubleshooting]
canonical_human_docs: [docs/architecture.md#53-input-and-prediction, docs/guide/06-input-and-prediction.md]
---

# Input, client prediction, reconciliation, and State Authority transfer

## Input type contract (`INetworkInput`)

```csharp
public struct PlayerInput : INetworkInput
{
    public sbyte MoveX, MoveZ;   // -127..127
    public bool Jump;
    public void Write(BitWriter w) { w.WriteByte((byte)MoveX); w.WriteByte((byte)MoveZ); w.WriteBool(Jump); }
    public void Read(BitReader r)  { MoveX = (sbyte)r.ReadByte(); MoveZ = (sbyte)r.ReadByte(); Jump = r.ReadBool(); }
}
```

- ≤128 bytes per Tick (`ClientInputCodec.MaxInputBytes`); `NetworkInputSink.Set` throws `InvalidOperationException` if larger.
- Keep it small — it is sent every Tick.

## Input pipeline

1. **Capture** (every forward Tick, host and client): `ISimulation.WriteInput(tick, writer)`. Unity calls every callback's `OnInput(runner, NetworkInputSink)`; the **last** `Set<T>()` wins. No `Set` → no input this Tick. `sink.Tick` is the target Tick; `sink.HasInput`.
2. Not called during resimulation; stored inputs are replayed.
3. `OnInput` runs inside `NetworkManager.Update`, which executes before other scripts' `Update` (execution order −1000). Latch short taps in `Update` and consume them in the next `OnInput`.
4. **Send** (client): last 3 Ticks redundantly in each Unreliable `ClientInput` (≤4 entries) with `ackSnapshot`.
5. **Store**: ring buffer of 64 Ticks per player (`InputRing`).
6. **Consume** (host): client input Tick T is written into host Tick T. If missing at Tick T, the previous input repeats. Inputs for already-passed Ticks are discarded and counted in `LateInputs`.

## Reading input

- `NetworkBehaviour.GetInput<T>(out T)` — input of the object's Input Authority for the current Tick.
- `runner.TryGetInput<T>(PlayerRef, out T)` / `TryGetInput<T>(NetworkObject, out T)`; Core: `session.TryGetInput<T>(player|entry, out T)`.
- Host can read every player's input; a client can read **only its own**. No Input Authority or input not arrived → false.

## Simulation contract (`ISimulation`)

```csharp
public interface ISimulation
{
    void WriteInput(Tick tick, BitWriter writer);  // local input, forward Ticks only
    void Simulate(Tick tick);                      // simulate one Tick; read inputs via TryGetInput
}
```

## Which objects run FixedUpdateNetwork

| Peer | Objects simulated |
|---|---|
| Host | objects where host is State Authority (all host-owned, including the host's own) |
| Client, forward Tick | predicted objects (`IsPredicted`) and objects the client is State Authority of |
| Client, resimulation | only the rolled-back predicted objects |
| Anyone | interpolated proxies are never simulated |

Within a Tick, order is ascending NetworkId.

## Prediction modes (`PredictionMode` on NetworkObject)

| Mode | Client behavior |
|---|---|
| `Auto` (default) | predict if local player is Input Authority, else interpolate |
| `Interpolated` | always interpolate; input latency ≈ RTT but no corrections |
| `Predicted` | always predict, even others' objects (e.g., a ball the player collides with). Others' inputs are unknown (`GetInput` false), so suited to input-free objects |

The host never predicts. Prediction mode is recomputed when authority changes or migration completes. Runtime change: `obj.PredictionMode = ...`.

## Reconciliation algorithm

1. Client predicts Tick T and records predicted state bytes per predicted object (`PredictionHistory`, 64 Ticks).
2. Snapshot for Tick S arrives with authoritative bytes.
3. Compare authoritative bytes with predicted bytes recorded at S, **byte for byte** (via `IPredictionComparer`, which lets behaviours with `ComparePrediction = false` be skipped).
4. Equal → nothing.
5. Different (misprediction) → roll back **all** predicted objects to S (`ReadState`), then rerun `Simulate` for S+1..current. During replay `Tick` is the replay Tick and `IsResimulation = true`.
6. If S+1..current exceeds `MaxResimulationTicks` (32) → apply authoritative state without replay (`Snaps`).
7. Unity: proxy Rigidbodies are kinematic, so global `Physics.Simulate` steps during replay don't drag them.

Because detection is byte comparison, serialization (including quantization) must be deterministic.

## Determinism rules for predicted code

- Same state + same input ⇒ same result. Inside `FixedUpdateNetwork` use only network state, `GetInput`, `Runner.DeltaTime`, `Runner.Tick`, deterministic math.
- Never `Time.deltaTime`/`Time.time`. Seed randomness from Tick and NetworkId: `new System.Random(Runner.Tick.Raw * 31 + (int)Id.Raw)`.
- One-shot effects (sound, particles, camera shake) only when `Runner.IsForward` (`NetworkAnimator`/`NetworkParticleSystem` handle this automatically).
- Never modify network state outside `FixedUpdateNetwork` (also allowed: `onBeforeSpawned`, `Spawned`). It is lost on rollback or causes persistent divergence.
- Behaviours with frame-varying cosmetic state: override `ComparePrediction => false`.
- If `Mispredictions` keeps rising while idle, something is nondeterministic or unquantized.

## Quantization snapping for predicted values

Authoritative state arrives quantized; predicted state is compared after the same serialization. Keep predicted values on the network grid each Tick:

```csharp
[Networked(Min = 0, Max = 100, Precision = 0.01f)] private float _stamina;
public override void FixedUpdateNetwork()
{
    Stamina = Mathf.Clamp(Stamina - 5f * Runner.DeltaTime, 0f, 100f);
    Stamina = Mathf.Round(Stamina / 0.01f) * 0.01f;   // snap to network precision
}
```

`NetworkTransform`/`NetworkRigidbody` do this automatically (`SnapToNetworkPrecision`, default on). Prefer integer state (cooldown Ticks, scores).

## Button edge detection pattern

Because the host repeats the last input on loss and the client replays on resimulation, never put "pressed this frame" in input. Store the previous held state in network state:

```csharp
[Networked] private bool _jumpHeld;
public override void FixedUpdateNetwork()
{
    if (!GetInput(out PlayerInput input)) return;
    bool pressed = input.Jump && !_jumpHeld;
    _jumpHeld = input.Jump;
    if (pressed) StartJump();
}
```

## Physics and prediction

- `NetworkManager` calls `Physics.Simulate(DeltaTime)` **once per Tick**, including resimulation Ticks. It simulates the whole scene, so non-network dynamic bodies also advance extra steps on clients.
- PhysX is not deterministic across peers; predicted physics relies on correction.
- Stable character pattern: kinematic Rigidbody moved with `MovePosition` (sample `PartyPlayer`) — pushes dynamic boxes while staying deterministic.
- Predicted body colliding with a kinematic proxy gives different results than the host → corrections.

## State Authority transfer

- Client: `obj.RequestStateAuthority()` / `ReleaseStateAuthority()` (Core: `session.RequestStateAuthority(id)` / `ReleaseStateAuthority(id)`) → `AuthorityRequest{networkId, take}` ReliableOrdered. No direct reply; result appears in the next snapshot's meta.
- Host: `obj.RequestStateAuthority()` on the host reclaims authority given to a client.
- Host decision via `session.AuthorityRequestFilter: Func<PlayerRef, NetworkObjectEntry, bool>`. Default (filter null): approve only if the object is host-owned and the requester is its Input Authority. Objects with no Input Authority (shared enemies, doors, switches) are denied by default; games must opt in with a filter. A denied client's `ClientObjectState` packets are ignored. The filter applies only to host-owned objects (or ones the requester already owns). Keep it narrow: the approved client can write any state for that object. Set it on the host after the session starts:

```csharp
public override void OnSessionStarted(NetworkManager runner)
{
    if (!runner.IsHost) return;
    runner.Session.AuthorityRequestFilter = (player, entry) => entry.Meta.PrefabId == BallPrefabId && entry.Meta.InputAuthority.IsNone;
}
```

- Owner client simulates and sends `ClientObjectState` every Tick. Host applies only if `meta.StateAuthority == sender` and the Tick is newer, then forwards in the next capture.
- On authority change the host bumps the object's `LatestStateTick` to the current Tick, so late state from the previous owner cannot overwrite.
- The host does **not** validate client-owned state; don't use for cheat-sensitive objects.
- Known limitation: the host shows client-owned objects at latest value without interpolation.
- When authority changes: every behaviour gets `AuthorityChanged()`, `IsPredicted` is recomputed, and an object that just lost local authority gets the next authoritative state applied immediately.
- Counters: `Prediction.AuthorityRequestsApproved` / `Denied`.

## PredictionStats (`runner.Session.Prediction`)

| Field | Meaning |
|---|---|
| `Mispredictions` | predicted ≠ authoritative |
| `ResimulatedTicks` | Ticks replayed |
| `Snaps` | corrections without replay |
| `LateInputs` (host) | inputs dropped as too late → increase `InputMarginTicks` |
| repeated inputs, client state applied, authority approved/denied | |

## Settings affecting prediction

| Setting | Default | Effect |
|---|---|---|
| `TickRate` | 30 | sim frequency (host value) |
| `SendRate` | 30 | snapshot frequency (host value) |
| `InputMarginTicks` | 2 | input arrival margin; increase for high jitter |
| `MaxResimulationTicks` | 32 | rollback cap; must exceed RTT × TickRate |

## Measured prediction behavior

150 ms RTT, 20 ms jitter, 5% loss, direction change every second for 6 s: 1–4 mispredictions, 5–21 resimulated Ticks, 0 snaps; after stopping, predicted and host state match exactly (`PredictionTests`, toy game `ToyGame`).
