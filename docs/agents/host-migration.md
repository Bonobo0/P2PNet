---
title: Host migration (server, Core, Unity)
doc_id: agents.client.migration
audience: ai-agent
layer: server+core+unity
summary: End-to-end host migration - detection (LeaveRoom vs timeout), server host selection and epoch bump, new-host promotion from the last complete snapshot, client relinking with Hello(Rejoin), object authority handover and cleanup, Unity role switching and callbacks, timeouts, what survives, game-code responsibilities, and tests.
keywords: [host migration, host leaves, host crash, epoch, HostMigration message, HostSelector, promotion, Rejoin, ClientRejoined, HostMigrationStarted, HostMigrationCompleted, OnHostMigrated, MigrationFailed, MigrationTimeoutSeconds, CleanupObjectsOf, NextNetworkId, AuthorityChanged, kinematic restore]
source_paths:
  - unity/Packages/com.bonobo.p2pnet/Runtime/Core/Session/NetworkSession.Migration.cs
  - server/src/P2PNet.Server/Udp/UdpServer.Membership.cs
  - unity/Packages/com.bonobo.p2pnet/Runtime/Unity/NetworkManager.cs
  - unity/Packages/com.bonobo.p2pnet/Runtime/Unity/NetworkManager.Objects.cs
related: [agents.client.steam, agents.server.udp, agents.client.session, agents.client.replication, agents.unity.manager]
canonical_human_docs: [docs/architecture.md#6-host-migration, docs/guide/09-host-migration.md]
---

# Host migration (server, Core, Unity)

New host selection below is server mode. In Steam mode the new host is decided by Steam lobby ownership transfer (see [steam-mode.md](steam-mode.md#host-succession-in-steam-mode)); promotion, rejoin and game-code responsibilities are the same.

## When migration happens

| Trigger | Detection time |
|---|---|
| Host calls `Shutdown()` (sends `LeaveRoom`) | immediate |
| Host process dies / network drops | server UDP timeout `Udp:DisconnectTimeoutMs` (5000 default) |

If the host was alone, the room closes (except same-account `Replaced`, see [server-udp-control-and-membership.md](server-udp-control-and-membership.md#same-account-reconnect-replaced)).

## Migration sequence

```mermaid
sequenceDiagram
  participant S as Server
  participant N as New host
  participant B as Client B
  Note over S: host control connection lost or LeaveRoom
  S->>S: pick new host, epoch++
  S->>N: HostMigration{newHost, oldHost} (epoch n+1)
  S->>B: HostMigration{newHost, oldHost} (epoch n+1)
  N->>N: promote from last complete snapshot
  S->>N: ExpectPeer{B, token}
  S->>B: ConnectToHost{N, token}
  B->>N: Direct-first negotiation, relay fallback
  B->>N: Hello(Rejoin)
  N-->>B: SessionInfo + full snapshot (epoch n+1)
```

- The server control connections stay up, so `PlayerRef`s and the room code do not change.
- The old host is removed from members → `OnPlayerLeft(oldHost)` on all peers.
- The epoch bump makes every peer drop old-epoch game packets.

## New host selection order (server `HostSelector`)

1. Link to old host: Direct → Relay → none (no link = still joining, no game state).
2. Lower server RTT.
3. Earlier join order.

## New host promotion (`NetworkSession.Migration.cs`)

- Continues from the **last complete snapshot** Tick plus elapsed time, so game time doesn't jump back. Keeps the old host's TickRate/SendRate.
- Turns off `Predicted` on all objects.
- Takes State Authority of objects the old host owned (StateAuthority None = current host).
- `CleanupObjectsOf(oldHost)`: objects with Input Authority = old host and `DestroyWhenInputAuthorityLeaves` are despawned.
- Client-State-Authority objects stay as they are.
- `NextNetworkId` set to ≥ (max existing ID + 1).
- Non-replicated host-only state (fields in host scripts, host-only timers) is lost.

## Other clients during migration

- Discard snapshot and prediction history of the old host; return to `Linking`.
- Objects stay on screen until the new host's full snapshot arrives.
- Link to the new host (same negotiation), then send `Hello(Rejoin)`.
- New host raises `ClientRejoined` (not `ClientJoined`), so games don't re-run "join" logic (e.g., avatar spawning).

## Core migration events

- `HostMigrationStarted(newHost, oldHost)`, `HostMigrationCompleted(becameHost)`.
- `Stopped(SessionStopReason.MigrationFailed)` if the client fails to resync within `MigrationTimeoutSeconds` (10). Unity maps this to `OnShutdown(MigrationFailed)` and leaves the room.
- `session.IsMigrating`.
- `Started` fires only once (first session entry), not after migration.

## Unity-layer migration behavior

GameObjects are kept; only roles change.

- New host: once Core disables prediction and takes host-owned objects, they become `FixedUpdateNetwork` and physics targets on the next Tick. Kinematic proxy `NetworkRigidbody`s revert to their original settings and move physically. `NetworkTransform` continues from the last **authoritative** state (not the render-interpolated position).
- All peers: recompute prediction mode, call every behaviour's `AuthorityChanged()`, then `OnHostMigrated(runner, becameHost)`. Old host's input-authority objects are removed per flags; old host reported via `OnPlayerLeft`.
- `OnSessionStarted` and `OnPlayerJoined` are not raised again.
- Current network scene and scene object bindings are kept.
- A returning old host joins as a regular member with a new `PlayerRef`.

## What survives migration

| Survives | Lost |
|---|---|
| room code, settings, member `PlayerRef`s | host-only non-replicated state |
| spawned objects and `[Networked]` state (as of new host's last snapshot) | last few Ticks the new host did not receive |
| client-State-Authority objects | in-flight RPCs |
| current network scene and bindings | old host's character (if `DestroyWhenInputAuthorityLeaves`) |

## Game-code responsibilities for migration

1. Keep game state in network state: e.g., a scene-placed `GameState` behaviour with `[Networked] int _round; [Networked] Tick _roundEndsAt;` (store deadlines as Ticks so the new host computes the same remaining time).
2. Never cache "I am host"; check `runner.IsHost` / `HasStateAuthority` each time.
3. In `OnHostMigrated(runner, becameHost: true)` rebuild host-only caches and respawn missing avatars:

```csharp
public override void OnHostMigrated(NetworkManager runner, bool becameHost)
{
    if (!becameHost) return;
    foreach (var player in runner.Players)
    {
        bool hasAvatar = false;
        foreach (var obj in runner.SpawnedObjects)
            if (obj != null && obj.InputAuthority == player) hasAvatar = true;
        if (!hasAvatar) SpawnAvatar(runner, player);
    }
}
```

4. Notify UI in `OnHostMigrated`; `runner.Room.Host` is the new host.

## Measured migration timings

Loopback with server `DisconnectTimeoutMs` = 2000: crash → new host promoted ≈1.5 s; graceful leave immediate. After migration a host-owned ball keeps moving, the old host's avatar is removed, and other clients' avatar predictions match the new host exactly (`HostMigrationTests`).

## How to test migration manually

- Host presses Leave (`Shutdown`) → immediate.
- Kill the host build → after server timeout.
- CLI host `/crash` → closes socket without notifying.
- Server log: `host migrated [Player:1] -> [Player:2] (epoch 2)`.

## Automated migration tests

- `dotnet/P2PNet.Core.Tests/Migration/HostMigrationTests.cs`.
- PlayMode `NetworkManagerPlayModeTests.Migration.cs`: Core host leaves → Unity client with Direct link becomes host, inherited box starts falling under gravity, a Relay-connected client receives the new host's snapshots and its input is applied.
- When writing PlayMode tests, tear down clients before the host to avoid unintended migrations.
