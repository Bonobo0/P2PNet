---
title: Connectivity - transport, control connection, peer links, NAT punching, relay fallback
doc_id: agents.client.links
audience: ai-agent
layer: core
summary: How a Core client connects - single-socket P2PTransport, RoomConnection and ControlConnection, PeerLinkManager link table, Direct-first negotiation with hole punching and relay fallback, host-side token checks, link switching, LinkSettings, and receive-side network condition simulation.
keywords: [P2PTransport, NetManager, single socket, RoomConnection, ControlConnection, PeerLinkManager, IPeerLink, DirectLink, RelayLink, hole punching, NAT introduce, NatAddressType, relay fallback, PunchTimeoutMs, ForceRelay, ForceDirect, SuppressPunchForTesting, LinkConditioner, simulated latency, jitter, packet loss, LinkReport]
source_paths:
  - unity/Packages/com.bonobo.p2pnet/Runtime/Core/Transport/P2PTransport.cs
  - unity/Packages/com.bonobo.p2pnet/Runtime/Core/RoomConnection.cs
  - unity/Packages/com.bonobo.p2pnet/Runtime/Core/Room/ControlConnection.cs
  - unity/Packages/com.bonobo.p2pnet/Runtime/Core/Links/PeerLinkManager.cs
  - unity/Packages/com.bonobo.p2pnet/Runtime/Core/Links/PeerLinkManager.Negotiation.cs
  - unity/Packages/com.bonobo.p2pnet/Runtime/Core/Links/PeerLinks.cs
  - unity/Packages/com.bonobo.p2pnet/Runtime/Core/Links/LinkConditioner.cs
related: [agents.client.steam, agents.server.udp, agents.protocol.messages, agents.client.session, agents.client.migration]
canonical_human_docs: [docs/architecture.md#31-connection-flow, docs/architecture.md#3-client-core]
---

# Connectivity - transport, control connection, peer links, NAT punching, relay fallback

This document describes server mode (`NetworkConfig.Mode = Server`, the default). In Steam mode the same session layer runs on Steam lobbies and Steam Datagram Relay; see [steam-mode.md](steam-mode.md).

`NetworkSession` depends only on `IRoomConnection` / `IRoomControl` / `IPeerLinks` (`PKG/Runtime/Core/IRoomConnection.cs`). `RoomConnection`, `ControlConnection` and `PeerLinkManager` described here are the server-mode implementations.

## Core connectivity components

```mermaid
flowchart TB
  Lobby["LobbyClient"] -->|joinTicket| Control["ControlConnection"]
  Control --> Transport["P2PTransport (one NetManager + NatPunchModule)"]
  Links["PeerLinkManager (DirectLink / RelayLink)"] --> Transport
  Control --> Links
  Session["NetworkSession"] --> Links
```

| Component | Responsibility |
|---|---|
| `P2PTransport` | Owns the **single** LiteNetLib `NetManager`. Used for the server control connection and direct peer connections. Events dispatched in `Poll()` on the caller's thread |
| `RoomConnection` | Bundles `Transport`, `Control`, `Links`; `Join(ticket)`, `Poll()`, `Room`, `LocalPlayer`, `IsHost`. Constructed with `TransportSettings` and `LinkSettings` |
| `ControlConnection` | Connects to the server with the join ticket, maintains `RoomView` from control messages, sends control messages (`Send(message)`, channel 0 ReliableOrdered). Exposes `State`, `ServerRttMs`, `LastDisconnectCode`, events `MemberJoined`, `MemberLeft`, `PropertiesChanged`, `HostMigrated`, `ServerError`, `Disconnected` |
| `PeerLinkManager` | One `IPeerLink` per remote player. Host has a link per client; client has one link to the host (`HostLink`). Runs negotiation |
| `IPeerLink` | `Remote`, `LinkType Type`, `IsConnected`, `RttMs`. Implementations `DirectLink`, `RelayLink` |
| `LinkConditioner` | Receive-side latency/jitter/loss simulation for game data |

## Why a single socket

Hole punching only works if the direct connection reuses the same external NAT port mapping that the server saw for the control connection. So the control connection and direct links share one `NetManager`. This also lets the server verify that a NAT introduce request came from the same address as the member's control connection.

## Sending and receiving game data through links

- `Links.Send(player, bytes, delivery)` — same API regardless of link type. `Links.Broadcast(...)` for host → all.
- `Links.Received` event: `(PlayerRef from, ReadOnlyMemory<byte> data, Delivery)`. Relay payloads arrive unwrapped with the true source.
- `Links.LinkChanged` event: `(PlayerRef, IPeerLink)`.
- `Links.TryGetLink(player, out link)`, `Links.Links` dictionary.
- Direct links use channel 1. Relay links wrap packets in `RelayData` and send over the control connection, channel 1.
- Every game packet ≤ `MaxGamePacketBytes` (1000).

## Direct-first negotiation sequence

1. Server sends `ExpectPeer{peer, token}` to the host and `ConnectToHost{host, token}` to the client.
2. Host immediately creates a `RelayLink` for that client (so traffic can flow right away), and records the expected token/player/epoch (`ExpectedPeer`).
3. Client (`ClientNegotiation`) and host send `NatIntroduceRequest(token)` to the server every `PunchRetryIntervalMs` (500).
4. Server responds with `NatIntroduce` carrying the other side's internal and external addresses.
5. Punching tries both internal (same LAN) and external addresses. The first success's `NatAddressType` decides `DirectInternal` vs `DirectExternal`.
6. Client connects with `ConnectData{Kind=Peer, token, epoch, player}`. Host accepts only if token, player, and epoch match; else rejects `InvalidToken`.
7. If no direct connection within `PunchTimeoutMs` (3000) or `ForceRelay` is set → client uses `RelayLink` (sends `Hello` via `RelayData`).
8. Each side sends `LinkReport{remote, link, rttMs}` to the server; the server broadcasts `PeerLinkState` and uses it for host selection.
9. Client sends `Hello` over the chosen link; the session handshake proceeds ([session-tick-and-time-sync.md](session-tick-and-time-sync.md)).

During negotiation (up to `PunchTimeoutMs`) the client has no host link; the session starts only after the link is decided.

## Link switching after the session started

- Host: upgrades a client's link from Relay to Direct when punching succeeds later.
- If a Direct link disconnects later, both sides automatically fall back to Relay.
- When the client's link changes, it re-sends `Hello`; the host treats duplicate Hellos idempotently.
- Info-level log: `link [Player:1]: Direct(...)` / `Relay(...)`.

## LinkSettings (Core, `PeerLinkManager.cs`)

| Field | Default | Meaning |
|---|---|---|
| `ForceRelay` | false | skip punching, always relay (testing relay, or UDP proxies) |
| `ForceDirect` | false | never fall back; fail if punching fails (debug) |
| `PunchTimeoutMs` | 3000 | wait before relay fallback |
| `PunchRetryIntervalMs` | 500 | NAT introduce request interval |
| `SuppressPunchForTesting` | false | never send introduce requests (simulates symmetric NAT) |
| `SimulatedLatencyMs` | 0 | receive delay for game data |
| `SimulatedJitterMs` | 0 | extra random delay, Unreliable only |
| `SimulatedLossPercent` | 0 | drop rate, Unreliable only |

## TransportSettings (Core, `P2PTransport.cs`)

| Field | Default | Meaning |
|---|---|---|
| `LocalPort` | 0 | local UDP port (0 = OS chooses) |
| `DisconnectTimeoutMs` | 5000 | LiteNetLib disconnect timeout for server and direct links |
| `SimulateLatency`, `SimulatePacketLoss`, `Simulation*` | off | LiteNetLib built-in simulation — **does not work with the NuGet release DLL** (DEBUG-only in LiteNetLib). Do not use |

## Network condition simulation (`LinkConditioner`)

- Applied on the **receive** path of game data (Direct and Relay), not on the server control connection.
- Reliable messages: only delayed, order preserved, never dropped. Jitter and loss apply to Unreliable only.
- Setting latency on both peers gives roughly 2× RTT.
- `Links.SimulatedDrops` counts drops.
- Unity: `NetworkConfig` Debug section. CLI: `--latency`, `--jitter`, `--loss`. Must be 0 in shipping builds.

## Debug options summary

| Goal | Use |
|---|---|
| Test relay path only | `ForceRelay = true` (Unity config / CLI `--force-relay`) |
| Simulate punch failure | `LinkSettings.SuppressPunchForTesting = true` |
| Fail instead of relaying | `ForceDirect = true` (CLI `--force-direct`) |
| Observe link | client `runner.Connection.Links.HostLink.Type` / `RttMs`; per member `runner.Room.Members[p].Link`; CLI `/links` |

## Verification status for NAT traversal

Hole punching is verified on loopback and same-machine only. Real NAT (carrier-grade, symmetric) is not verified; relay fallback covers failures. Relay costs one extra server round trip in latency.

## Tests for connectivity

`dotnet/P2PNet.Core.Tests/Links/DirectLinkTests.cs` (punching, token rejection, Direct→Relay fallback on disconnect), `Links/RelayTests.cs` (routing, limits, epoch), `Room/MembershipTests.cs`. Fixture `RoomFixture.WaitLinked(host, client, expectedLinkType)`.
