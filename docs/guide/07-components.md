# 7. Built-in components

[한국어](../ko/guide/07-components.md)

The four `NetworkBehaviour`s that ship in the package. All of them go on an object that has a `NetworkObject`.

| Component | What it synchronizes | Required components |
|---|---|---|
| `NetworkTransform` | Local position, rotation and (optionally) scale | None |
| `NetworkRigidbody` | Velocity, angular velocity, sleep | `Rigidbody`, and a `NetworkTransform` on the same object |
| `NetworkAnimator` | Animator parameters, triggers, layer states | `Animator` |
| `NetworkParticleSystem` | Play/Stop/Emit events and the random seed | `ParticleSystem` |

- Only one of each component can be added per object (`DisallowMultipleComponent`).
- Component order is part of the state layout too. Every peer must use the same prefab.

## NetworkTransform

### Settings

| Field | Default | Meaning |
|---|---|---|
| Sync Position | true | Synchronize local position |
| Sync Rotation | true | Synchronize local rotation (smallest-three, 32 bits) |
| Sync Scale | false | Synchronize local scale (3 floats) |
| Position Range | 512 | Position range ±value (local coordinates). Values outside are clamped |
| Position Precision | 0.01 | Position precision (m) |
| Smooth Rendering | true | Draw simulated objects smoothly between ticks |
| Snap To Network Precision | true | Snap position/rotation to network precision every tick (prediction accuracy) |

- Size with the default settings: 17 bits per position axis (±512 in steps of 0.01), 32 bits of rotation, an 8-bit teleport counter.
- Narrowing the range and precision to fit your game makes the state smaller. Example: if the map is ±64 m and 2 cm is enough, use `Position Range = 64`, `Position Precision = 0.02`.
- It synchronizes **local coordinates**. The parent-child relationship itself is not synchronized, so code that reparents a network object under another object must run the same way on every peer.
- When building a template in code, configure it with `Configure(position, rotation, scale, positionRange, positionPrecision)`.

### Behaviour

Simulating peers (State Authority, a predicting client):

1. `FixedUpdateNetwork` and physics move the Transform.
2. When the tick ends (`AfterTick`) the Transform is captured and written as state, and snapped to network precision.
3. Every frame (`Render`) it is drawn interpolated between the previous and current tick by `LocalAlpha`.
4. Before the next tick (`BeforeTick`) the Transform is restored to the simulation value.

Proxies (interpolating clients): shown by Lerp/Slerp between two snapshots.

### Things to watch out for

- **Change the Transform only inside `FixedUpdateNetwork`.** A position changed in `Update` or a coroutine is reverted before the next tick, because render interpolation makes the Transform's current value differ from the simulation value.
- To move it from code (respawn, warp), use `Teleport(localPosition, localRotation)`. It moves immediately without render interpolation, and proxies also move immediately instead of interpolating between the two positions. Call it on the State Authority or a predicting peer.
- Read the simulation values from `SimulatedPosition` and `SimulatedRotation`. During a render frame `transform.position` is the interpolated on-screen value.
- The position given to `Spawn(prefab, position, rotation)` on the host is captured in `Spawned()` and carried in the first snapshot.

```csharp
public override void FixedUpdateNetwork()
{
    if (transform.position.y < -10f)
        GetComponent<NetworkTransform>().Teleport(new Vector3(0f, 2f, 0f), Quaternion.identity);   // respawn after falling
}
```

## NetworkRigidbody

The `NetworkTransform` on the same object handles position/rotation, and `NetworkRigidbody` sends velocity and angular velocity (±64, in steps of 0.01) and the sleep state.

| Field | Default | Meaning |
|---|---|---|
| Velocity Range | 64 | Velocity/angular velocity range ±value |
| Velocity Precision | 0.01 | Precision |

Behaviour:

- **Simulating peers**: physics moves the Rigidbody according to its original settings. Before the tick the velocity is restored to the simulation state (so resimulation after reconciliation starts from the authoritative velocity), and it is captured after the tick.
- **Proxies**: held kinematic. Local gravity and collisions cannot move them; they follow the `NetworkTransform` interpolation. When authority changes or this peer becomes the new host, the original settings are restored.
- `Rigidbody.interpolation` is turned off. Render interpolation is done by `NetworkTransform`.

Properties: `Body` (the Rigidbody), `SimulatedVelocity`, `IsDriven` (whether physics drives it on this peer).

Put code that applies forces in `FixedUpdateNetwork`.

```csharp
[RequireComponent(typeof(NetworkRigidbody))]
public sealed class Ball : NetworkBehaviour
{
    public override void FixedUpdateNetwork()
    {
        if (!HasStateAuthority) return;
        var body = GetComponent<NetworkRigidbody>().Body;
        if (body.position.y < 0.5f) body.AddForce(Vector3.up * 3f, ForceMode.Impulse);
    }
}
```

Limitations:

- When a body a client predicts hits a proxy (kinematic), the result differs from the host's and a correction follows.
- 2D physics (`Rigidbody2D`) is not supported.

## Physics simulation

When `SimulatePhysics` in the config (true by default) is on:

- `Physics.simulationMode` is switched to `Script` when the session starts and restored to the original value when it ends.
- Every tick, `Physics.Simulate(DeltaTime)` is called once after `FixedUpdateNetwork`. Just before that, `Physics.SyncTransforms()` is called so that the Transforms restored at the start of the tick are reflected in the Rigidbody poses.
- It is also called on the resimulated ticks of prediction reconciliation. `Physics.Simulate` advances the whole scene, so see the cautions in [chapter 6](06-input-and-prediction.md#physics-and-prediction).

If you manage physics yourself or the game does not use physics, turn `SimulatePhysics` off. `NetworkRigidbody` then does not move.

Character pattern (the `PartyPlayer` sample): moving a kinematic Rigidbody with `MovePosition` from input pushes the dynamic bodies (boxes) it hits. The character itself moves deterministically, so prediction is stable.

```csharp
public override void FixedUpdateNetwork()
{
    if (!GetInput(out PlayerInput input)) return;
    var body = GetComponent<Rigidbody>();   // isKinematic = true, useGravity = false
    var move = new Vector3(input.MoveX, 0f, input.MoveZ) / 127f;
    body.MovePosition(transform.position + move * (6f * Runner.DeltaTime));
}
```

## NetworkAnimator

The authority side uses the Animator as usual and only fires triggers through `NetworkAnimator.SetTrigger`.

```csharp
var animator = GetComponent<Animator>();
var net = GetComponent<NetworkAnimator>();

// in FixedUpdateNetwork (State Authority or predicting)
animator.SetFloat("Speed", speed);
animator.SetBool("Grounded", grounded);
if (jumpPressed) net.SetTrigger("Jump");      // instead of animator.SetTrigger
```

What is synchronized:

| Target | How |
|---|---|
| float / int / bool parameters | The current value in every state (float 32 bits, int varint, bool 1 bit) |
| Triggers | An 8-bit counter per trigger. A proxy fires it once when the counter changes |
| Layer states | A 32-bit hash of the current (or, in a transition, the next) state per layer |

- The parameter list is read from the AnimatorController. **Every peer must use the same controller.**
- Parameters driven by animation curves are not sent.
- Late joiners: jump straight to the layer states from the first state, and do not fire triggers that already happened.
- When a proxy fails to follow through parameters (for example when a transition condition depends on a local value): if the state hash differs 3 times in a row while not in a transition, it `Play`s that state.
- `SetTrigger` during resimulation only raises the counter and does not fire on the Animator. The trigger fires only once.
- `SetTrigger` called on a proxy applies only to that screen.
- A trigger name that is not in the controller is fired locally only.
- `ComparePrediction = false`, so it is excluded from the prediction check.
- The `Animator` property returns the target Animator.

## NetworkParticleSystem

When the authority side calls `Play`, `Stop` or `Emit`, it plays with the same seed on every peer.

```csharp
var fx = GetComponent<NetworkParticleSystem>();
fx.Play();      // start a looping effect (new seed)
fx.Emit(30);    // 30 particles at once
fx.Stop();      // stop emitting (live particles remain)
```

- Events are sent as **counters inside state**, not as messages. They run exactly once even when snapshots are lost or reordered.
- `Play` derives the seed from (NetworkId, play count), clears the particles and plays with that seed. The host and a predicting client produce the same seed. The current seed is the `Seed` property.
- `Emit(count)`: 0 to 65535 particles.
- `Stop`: only stops emission (`StopEmitting`).
- Late joiners: only a **looping** effect that is playing is restored. Past one-shot Emits are not replayed.
- During resimulation no effect is produced; only the counters are brought in line.
- Calling it on a proxy applies only to that screen.
- **Turn off Play On Awake** on the ParticleSystem. If it is on, each peer plays on its own when the object spawns.
- `ComparePrediction = false`.

## Combining components

| Object | Combination |
|---|---|
| Walking character | `NetworkObject` + `NetworkTransform` (rotation off if not needed) + kinematic `Rigidbody` + game script + (optional) `NetworkAnimator` |
| Pushable box, ball | `NetworkObject` + `NetworkTransform` + `Rigidbody` + `NetworkRigidbody` |
| Effect object (pad, trap) | `NetworkObject` + `Animator` + `NetworkAnimator` + `ParticleSystem` + `NetworkParticleSystem` + game script |
| Game state that does not move | `NetworkObject` + a script with `[Networked]` fields (placed in the scene) |

Example: a pad that reacts when players step on it (placed in the scene, host authority). Only the host receives `FixedUpdateNetwork`, so the host decides the effects and clients see the same effects from the state they receive.

```csharp
[RequireComponent(typeof(NetworkAnimator), typeof(NetworkParticleSystem))]
public sealed class FxPad : NetworkBehaviour
{
    private static readonly int Occupied = Animator.StringToHash("Occupied");
    private static readonly int Players = Animator.StringToHash("Players");

    [SerializeField] private float _radius = 2.5f;

    public override void FixedUpdateNetwork()
    {
        var net = GetComponent<NetworkAnimator>();
        var fx = GetComponent<NetworkParticleSystem>();
        var animator = net.Animator;

        int count = 0;
        foreach (var obj in Runner.SpawnedObjects)
            if (obj != null && obj.InputAuthority.IsValid && Vector3.Distance(obj.transform.position, transform.position) < _radius)
                count++;

        int previous = animator.GetInteger(Players);
        if (count == previous) return;
        animator.SetInteger(Players, count);
        animator.SetBool(Occupied, count > 0);
        if (previous == 0) fx.Play();      // Play clears the particles, so it comes before Emit
        if (count > previous)
        {
            net.SetTrigger("Pulse");
            fx.Emit(40);
        }
        if (count == 0) fx.Stop();
    }
}
```
