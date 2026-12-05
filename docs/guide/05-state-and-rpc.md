# 5. State and RPCs

[한국어](../ko/guide/05-state-and-rpc.md)

## NetworkBehaviour

Write game logic by inheriting from `NetworkBehaviour`. A `NetworkObject` must be on the same GameObject or a parent.

| Member | When it is called / meaning |
|---|---|
| `Spawned()` | Right after registration on the network. On a client the first authoritative state is already applied |
| `FixedUpdateNetwork()` | Every tick in which this peer simulates the object ([chapter 6](06-input-and-prediction.md)) |
| `Render()` | Every frame in LateUpdate, after interpolation is applied. For visual presentation |
| `AuthorityChanged()` | Authority changed, or the role changed because of host migration |
| `Despawned(runner)` | Right before removal (before Destroy). Also called when the session ends |
| `WriteState(writer)` / `ReadState(reader)` | Write/read replicated state. The default is the `[Networked]` fields |
| `ComparePrediction` | When false, this behaviour's state is not compared in the prediction check (presentation state) |
| `Object`, `Runner`, `Id`, `IsSpawned` | The owning object and manager |
| `HasStateAuthority`, `HasInputAuthority`, `IsProxy` | This peer's role |
| `GetInput<T>(out T)` | The Input Authority's input for the current tick |

- Disabled behaviours and behaviours on inactive GameObjects do not receive `FixedUpdateNetwork`, `Render` or interpolation. State serialization continues.
- Unity messages such as `Awake`, `Start` and `Update` work as usual. However, change network state only in `FixedUpdateNetwork`.
- Exceptions thrown in these callbacks are caught and only logged. The network loop does not stop.

## `[Networked]` fields

Put `[Networked]` on a field and the source generator produces serialization code and a property.

```csharp
using P2PNet;
using UnityEngine;

public sealed partial class Player : NetworkBehaviour            // partial is required (outer types too)
{
    [Networked] private int _score;                               // → public int Score { get; set; }
    [Networked] private PlayerRef _carrier;                       // → Carrier
    [Networked(Min = -50, Max = 50, Precision = 0.01f)]
    private Vector3 _spawnPoint;                                  // quantized to 1 cm per axis
    [Networked(MaxLength = 24)] private string _title;            // up to 24 UTF-8 bytes
    [field: Networked] public Team Team { get; set; }             // can also go on an auto-property

    public override void FixedUpdateNetwork()
    {
        if (HasStateAuthority && ReachedGoal()) Score += 1;
    }

    private bool ReachedGoal() => transform.position.z > 20f;
}

public enum Team : byte { Red, Blue }
```

### What is generated

- `SerializeNetworked`/`DeserializeNetworked` overrides: they write and read the fields **in declaration order**. This order is the state layout. An inherited behaviour writes the base class fields first.
- Properties: `_score`, `m_score`, `score` → `Score`. No property is generated for a field that already starts with an uppercase letter (`Score`). If a member with the same name exists or the name equals the class name (for example `_stamina` in `class Stamina`), a P2PN008 warning is reported and only the property is skipped (serialization still happens).
- The generated file is visible in the IDE as `<full type name>.P2PNet.g.cs`.
- There is no change tracking (dirty flags). On every capture the host compares the object state bytes and sends only the objects that changed.

### Supported types

Types that can be used for `[Networked]` fields and RPC arguments.

| Type | Encoding |
|---|---|
| `bool` | 1 bit |
| `byte`, `sbyte` | 8 bits |
| `short`, `int`, `long` | zigzag varint (smaller values take less space) |
| `ushort`, `uint`, `ulong`, `char` | varuint |
| `float` | 32 bits, or quantized with `Min/Max/Precision` |
| `double` | 64 bits |
| `string` | UTF-8 with a length prefix. 256 bytes by default, adjustable with `MaxLength`. null is transmitted too |
| `enum` | varint/varuint depending on the sign of the underlying type |
| `Tick`, `NetworkId`, `PlayerRef` | varuint |
| `Vector3`, `NetVector3` | 3 floats, or quantized with `Min/Max/Precision` |
| `Vector2`, `NetVector2` | 2 floats |
| `Quaternion`, `NetQuaternion` | smallest-three, 32 bits |
| `Color` / `Color32` | 4 floats / 4 bytes |
| `Vector2Int`, `Vector3Int` | 2 / 3 varints |
| A struct implementing `INetworkStruct` | Your own `Write`/`Read` |

Arrays and lists are not supported. To bundle several values, use `INetworkStruct`.

```csharp
public struct Loadout : INetworkStruct
{
    public byte Weapon;
    public byte Skin;

    public void Write(BitWriter writer)
    {
        writer.WriteByte(Weapon);
        writer.WriteByte(Skin);
    }

    public void Read(BitReader reader)
    {
        Weapon = reader.ReadByte();
        Skin = reader.ReadByte();
    }
}

// inside a behaviour
[Networked] private Loadout _loadout;   // → Loadout property
```

### Options

| Option | Applies to | Meaning |
|---|---|---|
| `Precision` | `float`, `Vector3`, `NetVector3` | Quantization step (for example 0.01 = 1 cm). 0 means no quantization |
| `Min`, `Max` | Same as above | Quantization range. Values outside the range are clamped. Requires `Precision > 0` and `Max > Min` |
| `MaxLength` | `string` | Maximum number of UTF-8 bytes. 0 means 256 |

- `(Max - Min) / Precision` cannot exceed 2³².
- A quantized value differs slightly from the original on the receiving side. For values that are predicted, see [chapter 6](06-input-and-prediction.md#precision-and-quantization).

### Who changes the values

- Values are changed by the State Authority (usually the host) and by a client predicting the object, in `FixedUpdateNetwork` (or `onBeforeSpawned`, `Spawned`).
- A value changed on a proxy is overwritten by the next snapshot. A value changed outside `FixedUpdateNetwork` on a predicted object can be lost at reconciliation.
- Adding, removing, reordering or retyping fields is a **state layout change**. Different builds cannot play together.

### Size limits

- The whole state of one object (all behaviours together) is 900 bytes or less. Beyond that a `WriteState` error is logged and that behaviour's state is emptied.
- One snapshot is at most 32 parts (about 30 KB). The object counts typical of a party game do not reach this size.

## Serializing by hand

Override `WriteState`/`ReadState` to write state in any format you want. If you also use `[Networked]` fields, call base first.

```csharp
public sealed class Elevator : NetworkBehaviour, IInterpolatedBehaviour
{
    private float _height;   // 0..20m

    public override void FixedUpdateNetwork() =>
        _height = Mathf.PingPong(Runner.Tick.Raw * Runner.DeltaTime, 20f);

    public override void WriteState(BitWriter writer)
    {
        base.WriteState(writer);
        writer.WriteQuantizedFloat(_height, 0f, 20f, 0.01f);
    }

    public override void ReadState(BitReader reader)
    {
        base.ReadState(reader);
        _height = reader.ReadQuantizedFloat(0f, 20f, 0.01f);
        Apply(_height);
    }

    // Proxy: shows a blend between two authoritative states. It does not change network state fields.
    public void Interpolate(BitReader from, BitReader to, float alpha)
    {
        float a = from.ReadQuantizedFloat(0f, 20f, 0.01f);
        float b = to.ReadQuantizedFloat(0f, 20f, 0.01f);
        transform.localPosition = new Vector3(0f, Mathf.Lerp(a, b, alpha), 0f);
    }

    public override void Render()
    {
        if (Object.IsSimulated) Apply(_height);
    }

    private void Apply(float height) => transform.localPosition = new Vector3(0f, height, 0f);
}
```

Rules:

- **The same state must always be written as the same bytes.** Bytes are compared when the host looks for changed objects and when a client checks its prediction.
- `ReadState` is called in three cases: when a proxy receives a snapshot, when prediction reconciliation rolls back, and when authority changes.
- The reader is valid only during the call. Do not keep it.
- If the reading side reads differently from the writing side (reads less or more), other behaviours are not affected, because each behaviour is length-prefixed. Instead, this behaviour's error is logged once per object.
- `IInterpolatedBehaviour` is called every frame only on objects the client does not simulate (proxies).

The methods of `BitWriter`/`BitReader` are in the [API reference](api-reference.md#bitwriter--bitreader).

## RPCs

An RPC sends a one-shot event. **The method you declare is the handler on the receiving side**, and you call it through the generated `Rpc<Name>(...)`.

```csharp
public sealed partial class Player : NetworkBehaviour
{
    // Only your own character (Input Authority) can send it, and everyone runs it.
    [Rpc(RpcSources.InputAuthority, RpcTargets.All, Channel = RpcChannel.Unreliable)]
    private void Emote(byte kind, RpcInfo info)
    {
        ShowEmote(kind, info.Source);
    }

    // A client asks the host, and the host validates and changes the state.
    [Rpc(RpcSources.InputAuthority, RpcTargets.StateAuthority)]
    private void RequestColor(byte color, RpcInfo info)
    {
        if (color < 8) ColorIndex = color;   // validate arguments on the host.
    }

    [Networked] private byte _colorIndex;

    // Called from a UI button or input handling code.
    public void OnEmoteButton()
    {
        if (HasInputAuthority) RpcEmote(1);   // the generated call method
    }

    private void ShowEmote(byte kind, PlayerRef from) { /* visual effect */ }
}
```

### Roles: Sources and Targets

Roles are **relative to that object**. One player can hold several roles.

| Value | Meaning |
|---|---|
| `StateAuthority` | The object's State Authority. The current host for a host-authority object |
| `InputAuthority` | The object's Input Authority |
| `Proxies` | Players who are neither |
| `All` | All three |

- `Sources`: the roles allowed to call. If the calling peer does not have the role, nothing is sent and a warning (`is not allowed to call it`) is logged.
- `Targets`: the roles that run it.
- A bare `[Rpc]` means `Sources = All`, `Targets = All`.

### Properties

| Property | Default | Meaning |
|---|---|---|
| `Channel` | `Reliable` | `Reliable` (ordered) or `Unreliable` (may be lost, for frequent effects) |
| `InvokeLocal` | true | If the calling peer is among the targets, run immediately without going over the network |

### Delivery rules

- Every RPC **goes through the host.** A client sends to the host, and the host forwards to the target clients.
- The host does not trust authority claims sent by a client. It re-checks the sender's role against **its own declaration**, and the host also fills in `RpcInfo.Source`.
- The host does not send the RPC back to the sender. With `InvokeLocal = false`, the calling peer does not run it even if it is a target.
- A client runs only RPCs sent by the host. If the target object is not spawned yet (the RPC arrived before the snapshot), it is held for up to 2 seconds, up to 128 RPCs, and run after the spawn. The host can therefore call an RPC right after `Spawn`.
- Calls made during prediction reconciliation (resimulation) are ignored, because they were already sent on the forward tick.
- A call on an object that is not spawned logs a warning and is ignored.
- **Late joiners and peers in the middle of a migration do not receive past RPCs.** Keep results that must persist in `[Networked]` state.

### `RpcInfo`

The handler can take it as its **last argument** (it does not appear on the call method).

| Field | Meaning |
|---|---|
| `Source` | The player who called |
| `Tick` | The caller's tick |
| `IsInvokeLocal` | It ran on the calling peer without going over the network |

### Limits

- Arguments total 900 bytes or less. A string argument is up to 256 bytes by default (RPC arguments have no `MaxLength` option).
- A handler must be `void`, an instance method, non-generic, and have no `ref`/`out`/`in`/`params` arguments.
- A handler name cannot start with `Rpc` and cannot be overloaded.
- There is no limit on RPC count or frequency. Send data that changes every frame as state.
- The RPC ID is a hash of `"Namespace.Type.Method"`. Renaming a type or method breaks compatibility with other builds.
- Statistics: `runner.Session.Rpcs` (`Sent`, `Received`, `Forwarded`, `Invoked`, `Denied`, `Dropped`, `Buffered`).

### Common shapes

| Purpose | Declaration |
|---|---|
| Client request → handled by the host | `[Rpc(RpcSources.InputAuthority, RpcTargets.StateAuthority)]` |
| Host announcement → everyone | `[Rpc(RpcSources.StateAuthority, RpcTargets.All)]` |
| One-shot effect of your own character → everyone | `[Rpc(RpcSources.InputAuthority, RpcTargets.All, Channel = RpcChannel.Unreliable)]` |
| Host → only the controlling player | `[Rpc(RpcSources.StateAuthority, RpcTargets.InputAuthority)]` |
| Anyone → everyone (chat and the like) | `[Rpc(RpcSources.All, RpcTargets.All)]` — anyone can call it, so validate arguments on the host |

## State or RPC?

| Situation | Use |
|---|---|
| The current value matters (score, health, color, owner) | `[Networked]` state |
| Late joiners need to know it too | State |
| It changes every tick (position, velocity) | State (`NetworkTransform` and so on) |
| Show it once and it is done (emote, sound, notification) | RPC (`Unreliable` if it may be lost) |
| A client asks the host for something (use an item, ready up) | RPC → the host changes state |
| Animation triggers, playing particles | `NetworkAnimator`, `NetworkParticleSystem` ([chapter 7](07-components.md)): sent as counters inside state, so robust to loss and late joins |

## Source generator diagnostics

Errors and warnings the generator reports at compile time.

| ID | Severity | Message summary | How to fix |
|---|---|---|---|
| P2PN001 | Error | `'X' must be declared partial` | Add `partial` to the class and its outer types. |
| P2PN002 | Error | `does not derive from P2PNet.NetworkBehaviour` | Use `[Networked]`/`[Rpc]` only in classes derived from `NetworkBehaviour`. |
| P2PN003 | Error | `cannot be sent over the network` | Use a supported type or wrap it in an `INetworkStruct` struct. Arrays are not supported. |
| P2PN004 | Error | `[Networked] options ... are invalid` | `Min/Max/Precision` only on float/Vector3, `Precision > 0`, `Max > Min`, `MaxLength` only on string. |
| P2PN005 | Error | `must be an instance field` | Cannot be used on static, readonly or const fields or on properties without a setter. |
| P2PN006 | Error | `RPC 'X' is invalid: ...` | void, instance, non-generic, no `ref/out/in/params`, `RpcInfo` as the last argument. |
| P2PN007 | Error | `RPC 'X': ...` | The name starts with `Rpc`, it is overloaded, or an `RpcX` member already exists. Rename it. |
| P2PN008 | Warning | `no property is generated` | A member with the same name exists or the name equals the class name, so only the property was skipped. Use the field directly or rename it. |

If the generator does not seem to run (errors that `RpcXxx` does not exist and the like), see [chapter 12](12-troubleshooting.md#compilation-and-code-generation).
