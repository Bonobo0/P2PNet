---
title: P2PNet glossary
doc_id: agents.glossary
audience: ai-agent
layer: cross-cutting
summary: Definitions of P2PNet terms (host, epoch, PlayerRef, link, baseline, proxy, State/Input Authority, Tick, resimulation).
keywords: [glossary, terminology, definitions, epoch, PlayerRef, NetworkId, Tick, baseline, ack, proxy, authority, link, relay, resimulation]
related: [agents.overview]
canonical_human_docs: [docs/guide/02-concepts.md]
---

# P2PNet glossary

## Roles and identities

| Term | Definition |
|---|---|
| Server | The `P2PNet.Server` process. Lobby REST, UDP control, NAT coordination, relay, host selection. Never simulates gameplay. |
| Host | The player instance with authority over host-owned objects. Initially the first member to join via UDP (normally the room creator). |
| Client | Any non-host player. Exchanges game data only with the host. |
| Peer | Any game instance (host or client). |
| Member | A player whose UDP control connection redeemed a join ticket. Membership is server-side truth. |
| Guest account | Account derived by the server from `appKey + deviceId`: `guest_` + HMAC-SHA256(signing key, `appKey:deviceId`). Same device ID → same account. |
| Device ID | 16–128 character secret identifying a guest; acts like the guest account's password. |
| `PlayerRef` | Per-room player number assigned by the server at UDP join, starting at 1. 0 = `PlayerRef.None`. Never reused while the room lives; a rejoining player gets a new number. Wire: varuint, max 65535. |
| `NetworkId` | Per-object ID assigned by the host, starting at 1. 0 = None. `nextNetworkId` travels in snapshots so a new host continues allocation without collisions. |
| Prefab ID | `uint` identifying which prefab to instantiate. Baked IDs have bit 0x80000000; scene objects have bit 0x40000000; code-registered IDs are 1..0x3FFFFFFF. |
| Room code | 6 characters from `ABCDEFGHJKLMNPQRSTUVWXYZ23456789`; case-insensitive input, spaces and `-` ignored. |
| `roomId` | Internal room identifier (`r_...`). |

## Time and session

| Term | Definition |
|---|---|
| Tick | Fixed simulation step, default 30 Hz. `Tick` is a monotonically increasing integer starting at 1; 0 = None. Host's Tick is the reference. |
| Send Tick | A Tick on which the host sends snapshots (every `SendIntervalTicks` = round(TickRate/SendRate)). |
| `DeltaTime` | 1 / TickRate seconds. Use instead of `Time.deltaTime` in simulation. |
| Input margin | (latest client input Tick received by host − host Tick). The host reports it in every snapshot; the client keeps it near `InputMarginTicks` (default 2) by scaling its clock ±5%. |
| Resync | Immediate clock correction when the margin error exceeds `ResyncThresholdTicks` (10). Behind → jump forward; ahead → stall (never rewind). |
| Render Tick | Interpolation time for proxies: estimated host Tick − interpolation delay (2 send intervals + 2 × observed jitter). |
| `LocalAlpha` | Fraction (0..1) between the current and next local Tick, used to smooth simulated objects between Ticks. |
| Epoch | Host generation number in every packet header. Starts at 1, incremented by the server on host change. Messages from other epochs are dropped. |
| Session state | `WaitingForRoom` → `Linking` → `Handshaking` → `Running` → `Stopped`. |

## Authority and simulation

| Term | Definition |
|---|---|
| State Authority | The peer that simulates and finalizes an object's state. Default: current host (`StateAuthority == None` means "current host"). Can be transferred to a client. |
| Input Authority | The player whose input drives an object. Default none; set at spawn. |
| Proxy | From one peer's view, an object where it has neither State nor Input Authority. |
| Predicted object | Client simulates it locally ahead of the host and reconciles with authoritative state. `PredictionMode.Auto` predicts when the local player is Input Authority. |
| Interpolated object | Client renders it by interpolating between two received snapshots; it does not run `FixedUpdateNetwork`. |
| Simulated (`IsSimulated`) | The peer runs `FixedUpdateNetwork` for the object: it has State Authority or predicts it. |
| Reconciliation | On receiving authoritative state for Tick S, compare predicted bytes recorded at S; if different, roll predicted objects back to S and resimulate S+1..current. |
| Resimulation (`IsResimulation`) | The replay phase of reconciliation. One-shot effects must not run. `IsForward` is the opposite. |
| Snap | Reconciliation fallback when the rollback span exceeds `MaxResimulationTicks`: apply authoritative state without replay. |
| Misprediction | A Tick where predicted state bytes differ from authoritative bytes. |

## Replication

| Term | Definition |
|---|---|
| Snapshot | Host → client unreliable message with world state for one Tick. Spawns and despawns are embedded; there are no separate spawn messages. |
| Baseline | The last snapshot Tick a client fully received and acknowledged (ack carried in `ClientInput`). Deltas are computed against it. |
| Full snapshot | Snapshot with baseline 0: every object with meta and state. Sent when the baseline is unknown or out of the 64-Tick history. |
| Delta snapshot | Only objects whose meta or state bytes changed since the baseline, plus removed IDs. Granularity is per object, not per field. |
| Part | A snapshot split to fit `MaxGamePacketBytes` (1000). Up to 32 parts. A Tick is acked only when all parts arrive. |
| `ObjectMeta` | prefabId, stateAuthority, inputAuthority, flags. |
| State bytes | Opaque per-object payload. In Unity: concatenated length-prefixed behaviour states. Core never interprets it. |

## Connectivity

| Term | Definition |
|---|---|
| Control connection | Each peer's LiteNetLib connection to the server UDP port, opened with the join ticket. Kept for the entire session. |
| Join ticket | 32 random bytes from REST, valid 30 s, single use, bound to (account, room). |
| Punch token | Random token from the server for one host↔client pairing, valid 10 s, single use. |
| Link | The game data path between client and host: `DirectInternal`, `DirectExternal`, or `Relay`. |
| `DirectInternal` / `DirectExternal` | Direct LiteNetLib connection via LAN address / hole-punched public address. |
| `Relay` | Game packets wrapped in `RelayData` and forwarded by the server over the control connection (channel 1). |
| Hole punching | Both sides send NAT introduce requests with the punch token; the server exchanges their internal/external addresses via `NatIntroduce`. |
