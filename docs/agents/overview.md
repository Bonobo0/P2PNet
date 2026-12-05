---
title: P2PNet system overview
doc_id: agents.overview
audience: ai-agent
layer: cross-cutting
summary: What P2PNet is, its five layers, the star topology, the end-to-end join and tick flows, and the global invariants every change must preserve.
keywords: [architecture, overview, host-authoritative, star topology, components, layers, data flow, invariants]
source_paths:
  - server/src/P2PNet.Server
  - unity/Packages/com.bonobo.p2pnet/Runtime/Protocol
  - unity/Packages/com.bonobo.p2pnet/Runtime/Core
  - unity/Packages/com.bonobo.p2pnet/Runtime/Unity
  - dotnet/P2PNet.SourceGen
related: [agents.client.steam, agents.repository, agents.glossary, agents.client.links, agents.client.session]
canonical_human_docs: [docs/architecture.md, docs/guide/02-concepts.md]
---

# P2PNet system overview

## What P2PNet is

P2PNet is a host-authoritative peer-to-peer multiplayer stack for Unity 6 party games with 2–8 players per room. One player's game instance (the **host**) runs the authoritative simulation. All other players (**clients**) connect only to the host (star topology); clients never talk to each other directly. The public Unity API is tick-based with `[Networked]` state and `[Rpc]` calls.

A central **server** does not simulate gameplay. It only provides:

- Authentication (guest login, JWT).
- Lobby (create, list, join by code, quick join).
- NAT hole-punching coordination.
- UDP relay for connections where hole punching fails.
- Host migration decisions (picking the new host, bumping the epoch).

This is the default operating mode (server mode). In Steam mode (`NetworkConfig.Mode = Steam`) no P2PNet server is used: Steam lobbies provide rooms, invites and host ownership, and Steam Datagram Relay carries game data. See [steam-mode.md](steam-mode.md).

## The five layers of P2PNet

| Layer | Location | Assembly | Responsibility |
|---|---|---|---|
| Server | `server/src/P2PNet.Server` | net10.0 app | REST API (:8080), UDP control channel (:9050), NAT punch coordination, relay, rate limits |
| Protocol | `PKG/Runtime/Protocol` | `P2PNet.Protocol` (netstandard2.1, `noEngineReferences`) | Bit streams, quantization, message definitions shared by server and client |
| Core | `PKG/Runtime/Core` | `P2PNet.Core` (netstandard2.1, `noEngineReferences`, references LiteNetLib) | Engine-independent client: transport, lobby, link negotiation, Tick, snapshots, prediction, RPC, scenes, migration |
| Unity | `PKG/Runtime/Unity` | `P2PNet.Unity` | Thin adapter: `NetworkManager`, `NetworkObject`, `NetworkBehaviour`, sync components, Unity type conversion, `Physics.Simulate` |
| SourceGen | `dotnet/P2PNet.SourceGen` | netstandard2.0 Roslyn analyzer | Generates serialization for `[Networked]` fields and senders for `[Rpc]` methods |

`PKG/` = `unity/Packages/com.bonobo.p2pnet/`.

Core does not depend on `UnityEngine`. All connection, room, Tick, snapshot, prediction, and migration logic is verified with `dotnet test` and the headless `p2pnet-cli` against a real server. The Unity layer adds only MonoBehaviour lifecycle, `Physics.Simulate`, and Unity type conversion.

## Network topology and channels

```mermaid
flowchart LR
  subgraph Server["P2PNet.Server (one process)"]
    REST["HTTP :8080 Auth/Lobby"]
    UDP["UDP :9050 LiteNetLib Control/NAT/Relay"]
    RM["RoomManager (in-memory, per-room lock)"]
    REST --> RM
    UDP --> RM
  end
  H["Host"] <-->|control| UDP
  A["Client A"] <-->|control| UDP
  B["Client B"] <-->|control| UDP
  A <-.->|Direct game link| H
  B <-->|Relay game link| UDP
```

- Every peer (host and clients) keeps one UDP **control connection** to the server for the whole session, including during host migration.
- Game data between a client and the host travels over a **link**: `DirectInternal` (same LAN), `DirectExternal` (hole-punched), or `Relay` (through the server).
- LiteNetLib channel 0 = control messages (ReliableOrdered). Channel 1 = game data (direct-link game messages and `RelayData`).
- Each client uses exactly one LiteNetLib `NetManager` (one UDP socket) for both the server control connection and the direct host link. Hole punching only works if the same external port mapping is reused.

## End-to-end flow: joining a room

1. Client logs in: `POST /v1/auth/guest` → JWT.
2. Client requests a room: `POST /v1/rooms` (create) or `/v1/rooms/join` or `/v1/rooms/quick-join` → `joinTicket` (32 random bytes, valid 30 s, single use) plus UDP endpoint.
3. Client opens a UDP control connection with `ConnectData{Kind=Control, Token=joinTicket}`. The server redeems the ticket, assigns a `PlayerRef` (1, 2, 3 …, never reused in the room), and sends `RoomState`. The first member becomes host with epoch 1.
4. The server sends `ExpectPeer{peer, token}` to the host and `ConnectToHost{host, token}` to the new client (punch token: random, expires in 10 s).
5. Both sides send NAT introduce requests every 500 ms. The server calls `NatIntroduce` once it has matching requests from both.
6. If a direct connection succeeds within `PunchTimeoutMs` (default 3000 ms) the link is Direct; otherwise it falls back to Relay. The host creates a Relay link immediately and upgrades to Direct when possible.
7. Client sends `Hello`; host replies `SessionInfo{tickRate, sendRate, hostTick, scene}` and starts sending snapshots (first one is full).
8. Client enters `Running`; Unity raises `OnSessionStarted` and `OnPlayerJoined` for existing members.

Detailed per-step behavior: [connectivity-links-nat-relay.md](connectivity-links-nat-relay.md), [session-tick-and-time-sync.md](session-tick-and-time-sync.md).

## End-to-end flow: one simulation Tick

Host (`NetworkSession.StepHost`): Tick += 1 → capture local input (`OnInput`) → consume client inputs for this Tick (repeat last input if missing) → `Simulate` (Unity: `BeforeTick` → `Physics.SyncTransforms` → `FixedUpdateNetwork` → `Physics.Simulate` → `AfterTick`) → on send Ticks, capture state, build per-client delta, split into ≤1000-byte parts, send unreliable.

Client (`NetworkSession.StepClient`): receive and reassemble snapshots → apply world (spawn/despawn/meta/proxy state) → reconcile predicted objects → Tick += 1 (clock rate adjusted ±5%) → capture input → simulate predicted/owned objects → send last 3 Ticks of input unreliable → send owned object state.

## Default numbers worth remembering

| Value | Default | Setting |
|---|---|---|
| Tick rate / send rate | 30 Hz / 30 Hz | `TickRate`, `SendRate` (host's values win) |
| Input margin | 2 Ticks | `InputMarginTicks` |
| Max resimulation | 32 Ticks | `MaxResimulationTicks` |
| Punch timeout | 3000 ms | `PunchTimeoutMs` |
| Join timeout | 20 s | `ConnectTimeoutSeconds` |
| Migration timeout | 10 s | `MigrationTimeoutSeconds` |
| Max game packet | 1000 bytes | `ProtocolLimits.MaxGamePacketBytes` |
| Max object state | 900 bytes | per object, all behaviours combined |
| Max input | 128 bytes | per Tick |
| Snapshot history | 64 Ticks | host-side baseline window |
| Max snapshot parts | 32 (~30 KB) | per Tick |
| Players per room | 2–8 | `ProtocolLimits.Min/MaxPlayersPerRoom` |

## Global invariants (must hold after every change)

- **Epoch filtering**: every game message header carries the host epoch. Receivers drop messages whose epoch differs from the current one. The server increments the epoch on host migration and when a room empties and refills via same-account reconnect.
- **Deterministic serialization**: the same state must always serialize to the same bytes. Delta detection (byte comparison) and misprediction detection both depend on it.
- **Host re-validation**: the host never trusts client-supplied claims (RPC sender, RPC permissions, authority requests). It re-checks with its own data.
- **Layout agreement**: all peers must run the same build — same prefabs, behaviour order, `[Networked]` field order, RPC names, and scene contents. There is no runtime schema negotiation.
- **Untrusted input**: all received data is read with `BitReader` and bounded length/count checks; malformed input throws `ProtocolException` and the packet is dropped.
- **Single-threaded client**: Core assumes one thread. LiteNetLib events are processed on the thread that calls `Poll()`/`Update()`.
- **Server concurrency**: the HTTP thread pool and the UDP polling thread both touch rooms; room state is guarded by a per-room lock.
- **In-memory server**: one server instance only; restarting loses all rooms.

## Security model summary

| Threat | Mitigation |
|---|---|
| Unauthorized room join | Join ticket only after REST auth and password check; ticket single-use, 30 s |
| Unauthorized direct connection to host | Host accepts only connections whose token/player/epoch match a server-issued `ExpectPeer`; token single-use, 10 s |
| NAT introduce hijack | Server compares the introduce request's external address with the member's control-connection address; max 12 introductions per token |
| Relay abuse | Only host↔client within the same room; per-peer and per-room token buckets |
| API abuse | Per-IP rate limit on auth, per-account rate limit on room endpoints |
| Malformed packets | Bounded reads, packet dropped on `ProtocolException` |

Not provided: UDP payload encryption. REST TLS must be provided by a reverse proxy.

## Implementation status

All major areas are implemented: build/test pipeline, protocol, guest auth + `IAuthProvider`, lobby REST and `LobbyClient`, reverse proxy support, UDP control and membership, relay, hole punching (loopback tests plus real NATs in a real game project), Tick/time sync/interpolation, delta replication, input/prediction/reconciliation/authority transfer, RPC, source generator, host migration (server + Core + Unity), Unity object model and prefab tables, all four built-in components, scene transitions (tested with a runtime scene loader), Docker packaging (restore/publish verified, `docker build` not run).
