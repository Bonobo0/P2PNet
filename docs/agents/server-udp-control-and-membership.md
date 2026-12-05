---
title: Server UDP service - control connection, membership, NAT coordination, relay
doc_id: agents.server.udp
audience: ai-agent
layer: server
summary: The LiteNetLib UDP service on port 9050 - connect validation, ticket redemption, PlayerRef assignment, control message handling, kick and same-account replacement, host selection and migration trigger, NAT introduction coordination, relay routing and rate limits.
keywords: [UDP server, UdpServer, LiteNetLib, control connection, membership, ticket redemption, PlayerRef, kick, Replaced, HostSelector, ConnectCoordinator, NAT introduce, relay router, token bucket, rate limit, channel, ControlSession]
source_paths:
  - server/src/P2PNet.Server/Udp/UdpServer.cs
  - server/src/P2PNet.Server/Udp/UdpServer.Membership.cs
  - server/src/P2PNet.Server/Udp/UdpServer.Links.cs
  - server/src/P2PNet.Server/Udp/UdpServer.Relay.cs
  - server/src/P2PNet.Server/Udp/ControlSession.cs
  - server/src/P2PNet.Server/Udp/TokenBucket.cs
  - server/src/P2PNet.Server/Udp/UdpOptions.cs
related: [agents.server.rooms, agents.protocol.messages, agents.client.links, agents.client.migration]
canonical_human_docs: [docs/architecture.md#24-udp-service-9050, docs/protocol.md#4-control-message-bodies-litenetlib-channel-0-reliableordered]
---

# Server UDP service - control connection, membership, NAT coordination, relay

## UDP service structure

- One LiteNetLib `NetManager` with `NatPunchEnabled = true`, polled by a `BackgroundService` every `Udp:PollIntervalMs` (5 ms) on its own thread.
- Port `Udp:Port` (9050; 0 = OS-chosen, used in tests). Startup log: `UDP listening on port 9050`. Bind failure: `UDP bind failed on port 9050`.
- Per-peer state lives in `ControlSession`.
- Partial class files: `UdpServer.cs` (lifecycle, receive dispatch, `UdpServerStats`), `.Membership.cs` (connect, control messages, `HostSelector`), `.Links.cs` (punch tokens, NAT introduce), `.Relay.cs` (relay router).

### Channels and message classification

| Channel | Use |
|---|---|
| 0 | control messages, ReliableOrdered |
| 1 | `RelayData` game traffic |

Separate channels prevent game traffic from head-of-line blocking reliable control messages. On receive, the server classifies by the **first byte (MessageType)**, not the LiteNetLib channel number, because LiteNetLib's Unreliable packets carry no channel and always arrive as channel 0.

## Connection request validation

The connect payload is `ConnectData{ProtocolVersion, Kind=Control, Token=joinTicket}` ([protocol-messages.md](protocol-messages.md#connect-data-litenetlib-connect-request)). The server rejects with a `DisconnectCode` in the first byte of the reject data when:

| Check | DisconnectCode |
|---|---|
| Malformed payload / wrong kind | `InvalidRequest` (1) |
| `ProtocolVersion != ProtocolInfo.Version` | `ProtocolMismatch` (2) |
| Ticket unknown, expired, or already used | `InvalidTicket` (3) |
| Room full at redemption | `RoomFull` (4) |
| Room closed or gone | `RoomClosed` (5) |
| Account banned from room | `Kicked` (6) |

## Membership on ticket redemption

- `TryRedeemTicket` (under room lock) converts the reservation to a `RoomMember` and assigns the next `PlayerRef` (1, 2, 3 …, never reused in the room).
- First member becomes host; first host epoch = 1.
- The new member receives `RoomState` (room info, `host`, `localPlayer`, all members).
- Other members receive `MemberJoined`.
- Then the connect coordinator issues punch tokens (below).
- Log: `Room r_...: [Player:1] Name joined as host`.

## Control messages handled by the server (`HandleControl`)

| Message | Sender | Server action |
|---|---|---|
| `SetRoomProperties` (20) | host only | apply open/visible/metadata (metadata replaced wholesale), broadcast `RoomPropertiesChanged`; lobby list reflects immediately |
| `KickPlayer` (21) | host only | disconnect target with `Kicked`, add to ban list, broadcast `MemberLeft(reason=Kicked)` |
| `LeaveRoom` (22) | any | graceful leave; if sender is host → host migration |
| `LinkReport` (23) | any | record link type and RTT for the member; broadcast `PeerLinkState`; used by host selection |

- Non-host sending host-only messages → `ServerError{code=NotHost}` (client logs `server error NotHost`). Other error codes: `InvalidArgument`, `PlayerNotFound`, `RateLimited`.
- Reply helpers: `SendError(session, ServerErrorCode.X, ...)`, `SendControl(peer, message, room.Epoch)`, `BroadcastLocked(room, message, except)`.
- Rate limit: `Udp:ControlMessagesPerSecond` (30) per peer with burst 2× (60). Excess is dropped.

## Same-account reconnect (`Replaced`)

When an account that is already a member connects with a new ticket:

1. The old connection is disconnected with `DisconnectCode.Replaced` (7) and processed as leaving.
2. The new connection joins with a **new** `PlayerRef`.
3. If the old connection was the sole host, the room is kept; the new connection becomes host and the epoch increments.
4. If other members exist, host migration proceeds normally and the new connection joins as a regular member.

Log: `Room r_...: [Player:1] replaced by a new connection of the same account`. This is why concurrent game instances must use different device IDs.

## Disconnect and leave handling

| Event | Log | Broadcast |
|---|---|---|
| LiteNetLib timeout (`Udp:DisconnectTimeoutMs`, 5000) | `[Player:2] disconnected (Timeout)` | `MemberLeft(reason=Disconnected)` |
| `LeaveRoom` | `[Player:2] left` | `MemberLeft(reason=Left)` |
| Kick | `[Player:2] kicked by host` | `MemberLeft(reason=Kicked)` |

On `LeaveRoom` the server disconnects the peer with `DisconnectCode.LeftRoom` (10); on kick with `Kicked` (6); on server stop every peer receives `ServerShutdown` (8).

If the departed member was host and others remain → host migration. If no members remain → room removed.

## Host selection and migration trigger (`HostSelector`)

```csharp
candidates.OrderBy(m => LinkRank(m.Link))            // Direct* = 0, Relay = 1, None = 2
          .ThenBy(m => m.Peer?.RoundTripTime ?? int.MaxValue)  // lower server RTT
          .ThenBy(m => m.JoinOrder)                   // earlier join
          .First();
```

Rationale: a member with a Direct link to the old host likely has a punch-friendly NAT; a member with no link is still joining and has no game state.

On host loss the server: removes the old host, picks the new host, increments `room.Epoch`, sends `HostMigration{newHost, oldHost}` (new epoch in header) to everyone, then issues `ExpectPeer`/`ConnectToHost` pairs for each remaining client toward the new host. Log: `Room r_...: host migrated [Player:1] -> [Player:2] (epoch 2)`. Client-side handling: [host-migration.md](host-migration.md). Unit tests: `HostSelectorTests`.

## NAT introduction coordination (`UdpServer.Links.cs`)

1. On each new member (and after migration) the server creates a `PunchTicket` token (random, 10 s expiry) for the (host, client) pair.
2. Sends `ExpectPeer{peer=client, token}` to the host and `ConnectToHost{host, token}` to the client.
3. Both peers call LiteNetLib `SendNatIntroduceRequest` with the token every 500 ms.
4. `INatPunchListener.OnNatIntroductionRequest` collects requests. It verifies that each request's external address equals the member's control-connection address (same socket on the client), so a stolen token alone is useless.
5. When both requests for a token are present, the server calls `NatIntroduce`, giving each side the other's internal and external address. At most 12 introductions per token.

The server needs no extra open ports for punching.

## Relay router (`UdpServer.Relay.cs`)

- Receives `RelayData{peer=destination, delivery, payload}` on channel 1 ([protocol-messages.md](protocol-messages.md#relaydata-channel-1)).
- Validates: same room, and direction is host→client or client→host (no client↔client).
- Rewrites the header's `peer` to the **source** `PlayerRef` and forwards with the same delivery method. Payload is not parsed.
- Payload max: `MaxGamePacketBytes` (1000) + 16 bytes header slack; larger is dropped.
- Reliable delivery is hop-by-hop (sender→server and server→receiver retransmit independently). A reliable packet dropped by the rate limiter is therefore lost permanently; a warning is logged: `relay rate limit exceeded by [Player:n] (reliable traffic dropped)`.

### Relay rate limits

| Setting | Default | Scope |
|---|---|---|
| `Udp:RelayBytesPerSecondPerPeer` | 262144 (256 KB/s) | token bucket per peer; 0 = unlimited |
| `Udp:RelayPacketsPerSecondPerPeer` | 600 | per peer; 0 = unlimited |
| `Udp:RelayBytesPerSecondPerRoom` | 524288 (512 KB/s) | per room; 0 = unlimited |

Defaults fit an 8-player room at 30 Hz with all snapshots relayed (~210 KB/s host upload). Exceeding traffic is dropped and counted.

## Server UDP statistics (`UdpServerStats`)

Relay packets/bytes, packets dropped by relay limits, dropped control messages, NAT introduce count. Accessible as `UdpServer.Stats` (used by tests).

## Where UDP behavior is tested

- `dotnet/P2PNet.Core.Tests/Room/MembershipTests.cs` (connect, kick, replace, properties, rate limits) with real sockets.
- `Links/DirectLinkTests.cs`, `Links/RelayTests.cs` (punching, relay routing and limits).
- `Migration/HostMigrationTests.cs`.
- `server/tests/P2PNet.Server.Tests/HostSelectorTests.cs`.
