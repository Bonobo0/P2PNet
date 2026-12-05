---
title: Server rooms, join tickets, and lobby REST API
doc_id: agents.server.rooms
audience: ai-agent
layer: server
summary: RoomManager room model and rules (codes, capacity, passwords, metadata, reservations, cleanup), join ticket lifecycle, and every lobby REST endpoint with request/response bodies and error codes.
keywords: [rooms, RoomManager, room code, join ticket, reservation, REST API, /v1/rooms, create room, join by code, quick join, room list, metadata, password, PBKDF2, room_full, too_many_rooms, banned, RoomJanitor]
source_paths:
  - server/src/P2PNet.Server/Rooms/RoomManager.cs
  - server/src/P2PNet.Server/Rooms/Room.cs
  - server/src/P2PNet.Server/Rooms/RoomEndpoints.cs
  - server/src/P2PNet.Server/Rooms/RoomJanitor.cs
  - server/src/P2PNet.Server/Rooms/RoomOptions.cs
  - server/src/P2PNet.Server/Rooms/RoomSecurity.cs
  - server/src/P2PNet.Server/Http/ApiError.cs
related: [agents.server.auth, agents.server.udp, agents.client.lobby, agents.server.ops]
canonical_human_docs: [docs/architecture.md#23-rooms-and-join-tickets, docs/protocol.md#7-rest-api, docs/guide/11-server-operations.md#room-rules-and-limits]
---

# Server rooms, join tickets, and lobby REST API

## Room model (`Room`, `RoomManager`)

| Property | Rule |
|---|---|
| `roomId` | internal ID (`r_...`) |
| `code` | 6 chars from `ABCDEFGHJKLMNPQRSTUVWXYZ23456789`, generated with `RandomNumberGenerator` (`RandomRoomCodeGenerator`, injectable via `IRoomCodeGenerator`). Lookup is case-insensitive; spaces and `-` stripped |
| `name` | control chars stripped, max 32 chars; default `"{displayName}'s room"` |
| `maxPlayers` | 2–8, default 8 |
| `isOpen` | false → nobody can join |
| `isVisible` | true → appears in list and quick join |
| password | optional, ≤64 chars, empty string = none; stored as PBKDF2-SHA256 (`Rooms:PasswordIterations`, default 20000), compared with `FixedTimeEquals` |
| `metadata` | string map: ≤16 entries, key 1–64 bytes, value ≤256 bytes, total ≤1024 UTF-8 bytes |
| members | `RoomMember` entries keyed by `PlayerRef`, with join order, link type, LiteNetLib peer |
| epoch | host generation (starts at 1) |
| bans | account IDs kicked from this room (persist while the room exists) |

Name, maxPlayers, and password are immutable after creation. Open/visible/metadata can be changed by the host over UDP (`SetRoomProperties`).

## Concurrency: per-room lock

Rooms are accessed by HTTP request threads and the UDP polling thread. All mutations happen under `room.Sync`. Methods suffixed `Locked` require the lock already held. When adding room logic, take the lock in the entry point (REST handler or UDP handler), never inside helpers.

## Join ticket lifecycle

1. A REST create/join/quick-join call validates auth, password, ban, capacity, open state.
2. The server creates a **reservation** and a join ticket: 32 random bytes, lifetime `Rooms:TicketLifetimeSeconds` (30), single use, bound to (account, room).
3. Reservations count toward capacity and toward `playerCount` in list results.
4. A new ticket request by the same account invalidates its previous ticket.
5. The client must open a UDP control connection with the ticket before expiry. Redemption (`TryRedeemTicket`, UDP side) converts the reservation into membership and assigns a `PlayerRef`. See [server-udp-control-and-membership.md](server-udp-control-and-membership.md).
6. An account that is already a member may get a rejoin ticket even if the room is closed or full.

## Room cleanup (`RoomJanitor`)

- Runs every `Rooms:CleanupIntervalSeconds` (5): drops expired tickets/reservations and stale rooms.
- Room with no UDP member within `Rooms:UnclaimedRoomTimeoutSeconds` (60) of creation → removed (`never claimed`).
- Last member leaves → removed immediately (`empty`).
- Exception: when the sole host is `Replaced` by the same account's new connection, the room is not deleted.

## Room creation limits

- `Rooms:MaxRooms` (10000) total rooms per server.
- `Rooms:MaxUnclaimedRoomsPerAccount` (3): rooms created by one account that nobody has entered via UDP yet.
- `Rooms:MaxRoomsPerAccount` (3): rooms one account holds at once, counted regardless of `Claimed`: rooms where it is a UDP member, rooms where it has a valid join ticket, and rooms it created that nobody has entered yet. Checked on create, join-by-code and quick-join (re-joining a room the account already holds is allowed). Per-account checks are serialized with a striped account lock (`RoomManager.AccountLock`).
- Any exceeded → 429 `too_many_rooms`.

## REST endpoints (all under `/v1/rooms`, JWT required, per-account rate limit)

Mapped in `Rooms/RoomEndpoints.cs` as a group with `.RequireAuthorization().RequireRateLimiting(RateLimiting.PlayerPolicy)`. JSON is camelCase. Errors are `{ "error": "<code>", "message": "..." }` built via `ApiError`.

### POST /v1/rooms (create room, 201)

```json
request  { "name": "Party", "maxPlayers": 8, "isVisible": true, "isOpen": true, "password": "optional", "metadata": { "mode": "race" } }
response { "room": RoomInfo, "joinTicket": "...", "expiresIn": 30, "udp": { "host": "...", "port": 9050 } }
```

`RoomInfo`: `roomId`, `code`, `name`, `playerCount` (members + valid reservations), `maxPlayers`, `isOpen`, `isVisible`, `hasPassword`, `metadata`, `createdAt`.

`udp.host` = `Udp:PublicHost` if set, else the request's `Host` header (or `X-Forwarded-Host` behind a trusted proxy). `udp.port` = `Udp:PublicPort` if non-zero, else the bound UDP port.

### GET /v1/rooms (public room list)

`GET /v1/rooms?offset=0&limit=20&meta=mode:race` → `{ "rooms": [RoomInfo], "total", "offset", "limit" }`

- Includes only rooms that are visible, open, and not full. Password rooms are listed (`hasPassword`).
- `meta=key:value` may repeat; all must match exactly.
- `limit` 1–50. Sorted by player count descending, then creation time ascending.

### POST /v1/rooms/join (join by code)

`{ "code": "ABC234", "password": "..." }` → same shape as create response.

### POST /v1/rooms/quick-join

`{ "filter": { "mode": "race" }, "createIfNone": { ...create request... } }` → same shape as create response.

- Candidates: visible, open, no password, space left, metadata exactly matching `filter`.
- Picks most players, then oldest.
- None and `createIfNone` null → 404 `no_room_available`.
- When creating, merges `filter` into metadata and forces visible/open/no password, so later quick joins find it.

## REST room error codes

| HTTP | error | Cause |
|---|---|---|
| 400 | `invalid_request` | missing/malformed field (message explains) |
| 401 | `unauthorized` | missing/expired/invalid JWT |
| 403 | `wrong_password` | password mismatch |
| 403 | `banned` | account was kicked from this room |
| 404 | `room_not_found` | no room with that code |
| 404 | `no_room_available` | quick join found nothing and no `createIfNone` |
| 409 | `room_full` | capacity reached (reservations count) |
| 409 | `room_closed` | `isOpen = false` |
| 429 | `too_many_rooms` | `MaxRooms`, `MaxUnclaimedRoomsPerAccount` or `MaxRoomsPerAccount` exceeded |
| 429 | `rate_limited` | per-account rate limit, per-IP join limit, or room password lockout; `Retry-After` header |

## Other HTTP endpoints

| Method | Path | Response |
|---|---|---|
| GET | `/healthz` | `{"status":"ok","protocol":1}` (protocol = `ProtocolInfo.Version`), mapped in `ServerComposition` |

## Server logs emitted by room handling

| Log | Meaning |
|---|---|
| `Room r_... (CODE) created by guest_...` | room created |
| `Room r_... (CODE) removed: empty` / `never claimed` | room deleted |

Login and REST join requests are not logged.

## Tests for room logic

- `server/tests/P2PNet.Server.Tests/RoomManagerTests.cs`: unit tests constructing `RoomManager` directly with `ManualTimeProvider`.
- `RoomApiTests.cs`: endpoint tests through `TestServerFactory`.
- UDP membership effects are tested in `dotnet/P2PNet.Core.Tests/Room/MembershipTests.cs`.
