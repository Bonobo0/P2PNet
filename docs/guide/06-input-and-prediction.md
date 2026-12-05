# 6. Input and prediction

[한국어](../ko/guide/06-input-and-prediction.md)

## Defining input

Input is a struct that implements `INetworkInput`. It is sent every tick, so keep it small (128 bytes at most).

```csharp
public struct PlayerInput : INetworkInput
{
    public sbyte MoveX, MoveZ;   // direction quantized to -127..127
    public bool Jump;            // true while held
    public bool Fire;

    public void Write(BitWriter writer)
    {
        writer.WriteByte((byte)MoveX);
        writer.WriteByte((byte)MoveZ);
        writer.WriteBool(Jump);
        writer.WriteBool(Fire);
    }

    public void Read(BitReader reader)
    {
        MoveX = (sbyte)reader.ReadByte();
        MoveZ = (sbyte)reader.ReadByte();
        Jump = reader.ReadBool();
        Fire = reader.ReadBool();
    }
}
```

- A client bundles the inputs of the last 3 ticks and sends them unreliably. If one packet is lost, the next one fills the gap.
- When the host has no input for a tick, it **repeats the previous input**. So one-shot information such as "the moment it was pressed" can be processed twice if you put it in the input itself (see [Handling buttons](#handling-buttons) below).

## Sending input: `OnInput`

```csharp
public sealed class MyGame : NetworkCallbacks
{
    private bool _jumpLatch;

    private void Update()
    {
        // Collect every frame so that taps shorter than a tick are not missed.
        var keyboard = UnityEngine.InputSystem.Keyboard.current;
        if (keyboard != null && keyboard.spaceKey.wasPressedThisFrame) _jumpLatch = true;
    }

    public override void OnInput(NetworkManager runner, NetworkInputSink input)
    {
        var keyboard = UnityEngine.InputSystem.Keyboard.current;
        if (keyboard == null) return;
        var move = Vector2.zero;
        if (keyboard.aKey.isPressed) move.x -= 1f;
        if (keyboard.dKey.isPressed) move.x += 1f;
        if (keyboard.sKey.isPressed) move.y -= 1f;
        if (keyboard.wKey.isPressed) move.y += 1f;
        move = Vector2.ClampMagnitude(move, 1f);

        input.Set(new PlayerInput
        {
            MoveX = (sbyte)Mathf.RoundToInt(move.x * 127f),
            MoveZ = (sbyte)Mathf.RoundToInt(move.y * 127f),
            Jump = keyboard.spaceKey.isPressed || _jumpLatch,
            Fire = keyboard.fKey.isPressed,
        });
        _jumpLatch = false;
    }
}
```

- `OnInput` is called **on every forward tick**. Both the host and clients supply the input of their own local player.
- The last `Set` value is the input for this tick. If `Set` is not called, there is no input for this tick.
- It is not called during prediction reconciliation (resimulation). The stored inputs are reused.
- It is called inside `NetworkManager.Update`, so it runs before the `Update` of other scripts in the same frame. That is why `_jumpLatch` in the example above is delivered on the next frame's tick.
- `input.Tick`: the tick this input will be used for.
- If the input exceeds 128 bytes, `Set` throws `InvalidOperationException`.

## Reading input: `GetInput`

```csharp
public override void FixedUpdateNetwork()
{
    if (!GetInput(out PlayerInput input)) return;   // the input of this object's Input Authority
    ...
}
```

- `GetInput` returns the input the object's **Input Authority** player sent for the **current tick**.
- The host can read every player's input. A client can read only its own.
- It returns false when there is no Input Authority or the input has not arrived yet.
- To read a player's input independently of an object, use `runner.TryGetInput(player, out PlayerInput input)`.

## Where `FixedUpdateNetwork` is called

| Peer | Objects it is called on |
|---|---|
| Host | Objects it has State Authority over (every host-authority object and the host's own objects) |
| Client, forward tick | Predicted objects (`IsPredicted`) and objects it has State Authority over |
| Client, resimulation | Only the predicted objects that were rolled back |
| Anyone | Not called on interpolated objects (proxies) |

Within one tick the calls are made in NetworkId order.

## Prediction and reconciliation

A client moves its own character immediately on input (prediction) and checks it against the host's result later.

1. The client runs tick T as a prediction and records the resulting state.
2. The host sends the authoritative state for tick S.
3. The client compares the predicted state it recorded at S with the authoritative state **byte for byte**.
4. If they match, nothing happens.
5. If they differ, every predicted object is rolled back to the state at S (`ReadState`) and `FixedUpdateNetwork` is re-run from S+1 to the current tick. During this `runner.IsResimulation` is true and `runner.Tick` is the tick being re-run.
6. If the span to roll back exceeds `MaxResimulationTicks` (32 by default), nothing is re-run and the object is just set to the authoritative state (`Snaps`).

### Rules for predicted code

- **Same state + same input → same result.** Inside `FixedUpdateNetwork` use only the following.
  - Network state (`[Networked]`, `NetworkTransform` and so on) and `GetInput`
  - `Runner.DeltaTime`, `Runner.Tick` (instead of `Time.deltaTime`, `Time.time`)
  - Deterministic computation. If you need randomness, seed it from the tick and the NetworkId (`new System.Random(Runner.Tick.Raw * 31 + (int)Id.Raw)`).
- **One-shot effects only on forward ticks.** Effects such as sounds, particles and camera shake must not play again during resimulation.

```csharp
if (pressed && Runner.IsForward) PlayJumpSound();
```

  For animation triggers and particles, `NetworkAnimator`/`NetworkParticleSystem` handle this for you.
- **Do not change network state outside `FixedUpdateNetwork`.** It is lost at reconciliation, or the prediction and the authoritative state keep diverging.
- **Exclude presentation state from the comparison.** A behaviour with values that drift slightly every frame (animation progress and the like) should override `ComparePrediction` to return false. This cuts unnecessary rollbacks.

### Precision and quantization

The authoritative state is delivered as quantized values, and the predicted state is serialized the same way for the comparison. If prediction keeps computing with unquantized values, the result after rolling back from the authoritative state differs from the prediction.

- `NetworkTransform`/`NetworkRigidbody` snap position and velocity to network precision every tick (on by default).
- If you have float state that you quantize yourself, snap it to the same precision at the end of `FixedUpdateNetwork`.

```csharp
[Networked(Min = 0, Max = 100, Precision = 0.01f)] private float _stamina;

public override void FixedUpdateNetwork()
{
    Stamina = Mathf.Clamp(Stamina - 5f * Runner.DeltaTime, 0f, 100f);
    Stamina = Mathf.Round(Stamina / 0.01f) * 0.01f;   // snap to network precision
}
```

- For values that can be expressed as integers (cooldown tick counts, scores), integer state is the simplest choice.

### Handling buttons

Do not put "the moment it was pressed" in the input. Store the previous tick's button state in network state and derive it. Then it is processed only once even when input is repeated because of loss or re-run by resimulation.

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

### Checking reconciliation

Available in `runner.Session.Prediction` (client).

| Value | Meaning |
|---|---|
| `Mispredictions` | Number of times the prediction differed from the authoritative state |
| `ResimulatedTicks` | Number of ticks re-run |
| `Snaps` | Number of times the state was set without a rollback because it was too far behind |
| `LateInputs` (host) | Number of inputs dropped because they arrived too late |

If `Mispredictions` keeps rising while you stand still, there is non-deterministic code or unquantized state somewhere.

## Rendering

- `FixedUpdateNetwork` is called every tick (30 Hz by default) and `Render` every frame.
- To draw a simulated object smoothly between ticks, interpolate the previous and current tick values with `runner.LocalAlpha` (0..1). `NetworkTransform` does this for the Transform.
- A proxy interpolates between two snapshots with `IInterpolatedBehaviour.Interpolate`. The reference time is `runner.Session.Interpolation.RenderTick` (behind the latest snapshot by 2 send intervals + jitter).

## Physics and prediction

- During a session `NetworkManager` calls `Physics.Simulate(DeltaTime)` **once** per tick. It is also called on the resimulated ticks of prediction reconciliation.
- `Physics.Simulate` advances the whole scene. Dynamic Rigidbodies that are not network objects also move extra during resimulation, so on clients even decorative physics can end up different.
- A proxy Rigidbody is held kinematic and is not dragged along by resimulation ([chapter 7](07-components.md#networkrigidbody)).
- PhysX is not deterministic across peers. Use predicted physics on the assumption that it is corrected by the authoritative state.
- For characters, moving a kinematic Rigidbody with `MovePosition` keeps prediction stable while still pushing boxes (the `PartyPlayer` sample).

## Related settings

| Setting | Default | Effect |
|---|---|---|
| `TickRate` | 30 | Simulation frequency. Raising it improves responsiveness but increases CPU and bandwidth. |
| `SendRate` | 30 | Snapshot frequency (at most TickRate). Lowering it reduces bandwidth and increases interpolation delay. |
| `InputMarginTicks` | 2 | Margin for input to arrive at the host. Raise it when jitter is high. |
| `MaxResimulationTicks` | 32 | Maximum rollback length. Must be larger than RTT × TickRate. |

`TickRate` and `SendRate` follow the host's values. The rest are each peer's own. The full list is in [chapter 10](10-configuration.md).
