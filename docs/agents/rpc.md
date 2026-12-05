---
title: RPC - declaration, routing through the host, permissions, buffering, IDs
doc_id: agents.client.rpc
audience: ai-agent
layer: core+unity
summary: How [Rpc] works end to end - handler declaration vs generated RpcXxx sender, RpcSources/RpcTargets roles, channels and InvokeLocal, host-mediated routing with host-side permission checks, client buffering before spawn, resimulation suppression, RpcInfo, size and naming limits, RPC ID hashing, stats, and state-vs-RPC guidance.
keywords: [RPC, Rpc attribute, RpcSources, RpcTargets, RpcChannel, InvokeLocal, RpcInfo, routing, host relay, permission check, TryGetRpcMeta, InvokeRpc, SendRpc, IRpcHandler, RpcIds.Compute, FNV-1a, buffering, late join, RpcStats, Denied, Dropped, Buffered]
source_paths:
  - unity/Packages/com.bonobo.p2pnet/Runtime/Core/Session/NetworkSession.Rpc.cs
  - unity/Packages/com.bonobo.p2pnet/Runtime/Core/Rpc/RpcTypes.cs
  - unity/Packages/com.bonobo.p2pnet/Runtime/Protocol/Messages/RpcMessages.cs
  - unity/Packages/com.bonobo.p2pnet/Runtime/Unity/NetworkBehaviour.cs
  - unity/Packages/com.bonobo.p2pnet/Runtime/Unity/NetworkManager.Objects.cs
  - dotnet/P2PNet.SourceGen/NetworkBehaviourGenerator.cs
related: [agents.sourcegen, agents.protocol.messages, agents.unity.objects, agents.client.replication]
canonical_human_docs: [docs/architecture.md#54-rpc, docs/guide/05-state-and-rpc.md#rpcs]
---

# RPC - declaration, routing through the host, permissions, buffering, IDs

## Declaring an RPC

The declared method is the **receiving handler**. The source generator creates a sender named `Rpc<MethodName>(...)` without the `RpcInfo` parameter.

```csharp
public sealed partial class Player : NetworkBehaviour      // partial required
{
    [Rpc(RpcSources.InputAuthority, RpcTargets.All, Channel = RpcChannel.Unreliable)]
    private void Emote(byte kind, RpcInfo info) { ShowEmote(kind, info.Source); }

    [Rpc(RpcSources.InputAuthority, RpcTargets.StateAuthority)]
    private void RequestColor(byte color, RpcInfo info) { if (color < 8) ColorIndex = color; }  // validate on host

    [Networked] private byte _colorIndex;

    public void OnEmoteButton() { if (HasInputAuthority) RpcEmote(1); }   // generated sender
}
```

## Roles: RpcSources and RpcTargets (flags, relative to the object)

| Value | Bit | Meaning |
|---|---|---|
| `StateAuthority` | 1 | object's State Authority (current host for host-owned objects) |
| `InputAuthority` | 2 | object's Input Authority |
| `Proxies` | 4 | players that are neither |
| `All` | 7 | all three |

- One player can hold multiple roles.
- `Sources`: who may call. If the caller lacks every listed role, it is not sent; warning `is not allowed to call it (sources ...)`.
- `Targets`: who executes.
- `[Rpc]` with no arguments = `Sources = All`, `Targets = All`.

## RPC attribute properties

| Property | Default | Meaning |
|---|---|---|
| `Channel` | `RpcChannel.Reliable` (ReliableOrdered) | or `Unreliable` (lossy, frequent effects) |
| `InvokeLocal` | true | if caller is among targets, execute locally immediately without the network |

## RpcInfo (optional last handler parameter)

| Field | Meaning |
|---|---|
| `Source` | calling player (filled by host, not trusted from client) |
| `Tick` | caller's Tick |
| `IsInvokeLocal` | executed locally on the caller |

## Routing rules (`NetworkSession.Rpc.cs`)

All RPCs go **through the host**.

- **Call**: local role not in Sources → not sent. Client sends to host; host sends directly to target clients. If caller is a target and `InvokeLocal` → run locally.
- **Host receive**: checks the sender's role using its **own** declaration via generated `TryGetRpcMeta` (never the client's claim). If allowed, fills `source`, forwards to target clients (excluding the sender), and executes if the host is a target. Denied → `Rpcs.Denied`.
- The host never echoes back to the sender. With `InvokeLocal = false` the caller does not execute even if targeted.
- **Client receive**: executes only RPCs from the host. If the target object is not spawned yet (reliable RPC beat the unreliable snapshot), it buffers up to **2 s and 128 RPCs**, then executes after the snapshot spawns it. Therefore the host may call an RPC right after `Spawn`.
- Calls during resimulation are ignored (already sent on the forward Tick).
- Calling on an unspawned object logs `RPC ... ignored: ... is not a spawned network object` and does nothing.
- Handler exceptions are caught and logged.
- Unknown RPC ID → `... has no RPC XXXXXXXX (peers built from different code?)`; counted as `Dropped`.

## Core RPC interfaces

```csharp
public interface IRpcHandler
{
    bool TryGetRpcMeta(NetworkObjectEntry entry, int behaviour, uint rpcId, out RpcMeta meta);
    void InvokeRpc(NetworkObjectEntry entry, int behaviour, uint rpcId, BitReader args, RpcInfo info);
}
// send: session.SendRpc(entry, behaviourIndex, rpcId, meta, args, out RpcInfo info)
```

Unity's `NetworkManager` implements `IRpcHandler` and dispatches to `NetworkBehaviour.TryGetRpcMeta/InvokeRpc` (generated overrides). Generated senders call `NetworkBehaviour.SendRpc`. Because `behaviourIndex` is a `u8`, only the first 256 behaviours of a `NetworkObject` can receive RPCs; more logs `has N network behaviours; RPCs only reach the first 256` (`NetworkObject.cs`).

## RPC ID hashing

`rpcId = FNV-1a 32("Full.Type.Name.Method")` via `RpcIds.Compute(typeFullName, methodName)`. The generator's `RpcIdOf` must produce identical values. Renaming the type, namespace, or method changes the ID → incompatible with other builds. Overloads are forbidden (P2PN007).

## RPC limits

- Args total ≤900 bytes. String args max 256 bytes (no `MaxLength` option for RPC args).
- Handler: `void`, instance, non-generic, no `ref/out/in/params`, `RpcInfo` only as last parameter (P2PN006).
- Name must not start with `Rpc`, must not be overloaded, must not collide with an existing `RpcXxx` member (P2PN007).
- Argument types: same as `[Networked]` ([source-generator.md](source-generator.md#supported-types-and-encodings)).
- No rate/count limit — per-frame data belongs in state.

## Limitation: RPCs are not persistent

Late joiners and peers mid-migration do not receive past RPCs. Persistent outcomes must live in `[Networked]` state.

## Common RPC declarations

| Use | Declaration |
|---|---|
| Client request → host handles | `[Rpc(RpcSources.InputAuthority, RpcTargets.StateAuthority)]` |
| Host announcement → everyone | `[Rpc(RpcSources.StateAuthority, RpcTargets.All)]` |
| Own character one-shot effect → everyone | `[Rpc(RpcSources.InputAuthority, RpcTargets.All, Channel = RpcChannel.Unreliable)]` |
| Host → controlling player only | `[Rpc(RpcSources.StateAuthority, RpcTargets.InputAuthority)]` |
| Anyone → everyone (chat) | `[Rpc(RpcSources.All, RpcTargets.All)]` — validate args on host |

## State vs RPC decision table

| Situation | Use |
|---|---|
| Current value matters (score, HP, color, owner) | `[Networked]` |
| Late joiners must know | state |
| Changes every Tick | state (`NetworkTransform` etc.) |
| One-time presentation (emote, sound) | RPC (`Unreliable` if loss OK) |
| Client asks host to act | RPC → host changes state |
| Animation triggers, particles | `NetworkAnimator`/`NetworkParticleSystem` (counters in state) |

## RpcStats (`runner.Session.Rpcs`)

`Sent`, `Received`, `Forwarded`, `Invoked`, `Denied` (permission), `Dropped` (no target / unknown ID), `Buffered` (arrived before spawn).

## Non-Unity peers and RPCs

Compute IDs with `RpcIds.Compute("Namespace.Type", "Method")`, find `behaviourIndex` from the Unity prefab hierarchy order, encode args in declaration order with generator encodings (see `CoreBot`).

## Tests for RPC

`dotnet/P2PNet.Core.Tests/Session/RpcTests.cs` (routing, denial, buffering), generator RPC tests in `dotnet/P2PNet.SourceGen.Tests`, PlayMode Unity↔CoreBot RPC tests.
