# P2PNet wire protocol

[한국어](ko/protocol.md)

The current version is `ProtocolInfo.Version = 1`. When the wire format changes, raise the version and update this document with it.

Chapters 1 to 7 cover Server mode, and chapter 8 the lobby data format of Steam mode. Game messages (chapter 6) are the same in both modes.

## 1. Basic encoding

Every packet is read and written with `BitWriter`/`BitReader`. Bits are filled **LSB-first**: written from the low bit of each byte, moving to the next byte when it is full.

| Notation | Encoding |
|---|---|
| `bool` | 1 bit |
| `u8`, `u16`, `u32`, `u64` | Fixed bit count. Not aligned |
| `varuint` | A continuation bit (0x80) on each 7-bit group. One group is written as 8 bits. 10 groups at most |
| `varint` | zigzag (`(v << 1) ^ (v >> 63)`) followed by `varuint` |
| `ranged(min,max)` | `value - min` written in `bits(max - min)` bits |
| `string(max)` | UTF-8 bytes after a `varuint` header. Header 0 = null, n+1 = length n. Invalid UTF-8 is rejected |
| `qfloat(min,max,p)` | `round((v - min) / p)` written in `bits(ceil((max - min) / p))` bits. Out-of-range values are clamped, NaN becomes min |
| `quat(b)` | smallest-three. 2 bits for the index of the largest component + the other three components (signs adjusted so the largest component is positive) quantized to b bits each over [-1/√2, 1/√2]. Default b = 10, 32 bits in total. The number of steps is 2^b − 2, so 0 is represented exactly |
| `PlayerRef` | `varuint` (0 = None, 1..65535) |
| `align` | Pad with 0 up to the next byte boundary |

Fixed example (the `WireFormat_IsStable` test): `bits(5, 3)`, `varuint(300)`, `string("ab")` → `65 15 18 08 13 03`

## 2. Packet header

Every control message and game message starts with the header.

```
u8       MessageType
varuint  Epoch        // host epoch. +1 on every migration. Game messages not of the current epoch are dropped
...      body
```

| Range | Direction | Types |
|---|---|---|
| 1-19 | Server → client | RoomState(1), MemberJoined(2), MemberLeft(3), RoomPropertiesChanged(4), ExpectPeer(5), ConnectToHost(6), PeerLinkState(7), HostMigration(8), ServerError(9) |
| 20-39 | Client → server | SetRoomProperties(20), KickPlayer(21), LeaveRoom(22), LinkReport(23) |
| 40 | Both directions | RelayData(40) |
| 60- | Host ↔ client | Hello(60), SessionInfo(61), Snapshot(62), ClientInput(63), ClientObjectState(64), Rpc(65), SceneLoad(66), SceneReady(67), AuthorityRequest(68); extensions TextChat(70), Voice(71) |

## 3. Connect data (LiteNetLib connect request)

```
varuint  ProtocolVersion
u8       ConnectKind      // 1 = Control (server), 2 = Peer (host)
string   Token (128)      // Control: joinTicket, Peer: punch token
varuint  Epoch            // Peer: the host epoch being connected to
PlayerRef Player          // Peer: the connecting player
```

When rejecting or dropping a connection, a `DisconnectCode` is put in the first byte of `DisconnectInfo.AdditionalData`.

| Code | Name |
|---|---|
| 1 | InvalidRequest |
| 2 | ProtocolMismatch |
| 3 | InvalidTicket |
| 4 | RoomFull |
| 5 | RoomClosed |
| 6 | Kicked |
| 7 | Replaced (a new connection of the same account replaces this one) |
| 8 | ServerShutdown |
| 9 | InvalidToken |
| 10 | LeftRoom |
| 11 | Rejected (Steam mode only: the host refused the join. Wrong password, or the room is friends-only or private. Not sent on the wire; the peer closes itself when it sees its denial in `p2p.deny`) |

## 4. Control message bodies (LiteNetLib channel 0, ReliableOrdered)

| Message | Body |
|---|---|
| MemberInfo (struct) | `PlayerRef player, string accountId(128), string displayName(64), u8 link` |
| RoomState | `string roomId(64), string code(16), string name(64), u8 maxPlayers, bool isOpen, bool isVisible, bool hasPassword, metadata, PlayerRef host, PlayerRef localPlayer, varuint count, MemberInfo[count]` (count ≤ 64) |
| MemberJoined | `MemberInfo` |
| MemberLeft | `PlayerRef player, u8 reason` (0 Left, 1 Disconnected, 2 Kicked) |
| SetRoomProperties / RoomPropertiesChanged | `bool hasOpen, [bool isOpen], bool hasVisible, [bool isVisible], bool hasMetadata, [metadata]` |
| ExpectPeer | `PlayerRef peer, string token(128)` |
| ConnectToHost | `PlayerRef host, string token(128)` |
| LinkReport | `PlayerRef remote, u8 link, varuint rttMs(≤60000)` |
| PeerLinkState | `PlayerRef peer, u8 link` |
| HostMigration | `PlayerRef newHost, PlayerRef oldHost` (the new epoch is in the header) |
| ServerError | `u8 code, u8 requestType, string message(256)` |
| KickPlayer | `PlayerRef target` |
| LeaveRoom | No body |

- `metadata` encoding: `varuint count(≤16)`, followed by `(string key(64), string value(256)) × count`. Keys must not be empty, and the UTF-8 bytes of keys and values must total 1024 or less.
- `link`: 0 None, 1 DirectInternal, 2 DirectExternal, 3 Relay.

## 5. Relay (LiteNetLib channel 1)

```
Header(RelayData, epoch)
PlayerRef peer        // client→server: destination, server→client: source
u8        delivery    // 0 Unreliable, 1 ReliableUnordered, 2 Sequenced, 3 ReliableOrdered, 4 ReliableSequenced
align
bytes     payload     // the original game packet (including its own header), byte-aligned
```

The server does not interpret the payload. It only rewrites the peer in the header to the source and forwards with the same delivery.

- The maximum payload size is `MaxGamePacketBytes` (1000) plus 16 bytes of header room. Anything larger is dropped.
- To separate relay and control messages on the control connection, the **first byte (MessageType)** is examined, not the LiteNetLib channel number, because LiteNetLib's Unreliable packets do not carry a channel number and always arrive as 0. When sending, relay goes on channel 1 and control messages on channel 0, which separates the reliable streams.
- `Custom` (100) is an application-defined message. Example: CLI chat `u8 kind(1) + PlayerRef origin + string text(256)`. The host rewrites origin to the real sender when forwarding.

## 6. Game messages

Game messages are sent over a direct link (LiteNetLib channel 1) or carried in a relay payload. One packet does not exceed `ProtocolLimits.MaxGamePacketBytes` (1000 bytes). The receiver drops it when the header's epoch differs from the current epoch.

`Tick` is written as a `varuint`. 0 is None.

| Message | Direction / delivery | Body |
|---|---|---|
| Hello(60) | C→H, ReliableOrdered | `u8 flags` (bit0 = Rejoin: a client that was in the session before the migration). Sent every time the link is established or changes |
| SessionInfo(61) | H→C, ReliableOrdered | `u8 tickRate, u8 sendRate, Tick hostTick, varuint sceneLoadId (0 = none), string sceneName(256)` |
| SceneLoad(66) | H→C, ReliableOrdered | `varuint loadId (≠0), string scene(256, must not be empty)` |
| SceneReady(67) | C→H, ReliableOrdered | `varuint loadId` (ignored if it is not the current loadId) |
| Snapshot(62) | H→C, Unreliable | SnapshotHeader + object data (Task 9) |
| ClientInput(63) | C→H, Unreliable, every tick | ClientInputHeader + inputs (Task 10) |

SnapshotHeader:
```
Tick     tick
Tick     baseline            // 0 = full state
bool     hasMargin
[varint  inputMargin]        // the latest input tick sent by this client − the host tick
Tick     lastProcessedInput
varuint  nextNetworkId
ranged(0,31) partIndex
ranged(1,32) partCount
```

ClientInputHeader:
```
Tick clientTick      // the tick just simulated as a prediction
Tick ackSnapshot     // the latest snapshot tick received completely
```

Snapshot part = `MessageHeader + SnapshotHeader + align + body`. Body:
```
varuint entryCount (≤1024)
align
entry × entryCount          // each entry is byte-aligned
  varuint networkId (≠0)
  bool hasMeta, bool hasState
  [ObjectMeta: varuint prefabId, PlayerRef stateAuthority(0=current host), PlayerRef inputAuthority, u8 flags]
  [varuint stateLength(≤900), align, bytes]
  align
varuint removedCount (≤4096)
varuint networkId × removedCount
```

- With a baseline, **only changed objects** are carried as entries. `hasMeta` is set when the meta changed and `hasState` when the state bytes changed. Objects that were in the baseline but no longer exist go in removed. Without a baseline, every object is sent with meta and state.
- The entry of a new object (an ID not in the baseline) must have both meta and state. If either is missing it is rejected.
- `ObjectFlags`: 1 = DestroyWhenInputAuthorityLeaves, 2 = DestroyWhenStateAuthorityLeaves.
- There are at most 32 parts, split so that no part exceeds 1000 bytes. The removed list goes after all entries.

ClientInput body (after ClientInputHeader):
```
align
u8 count (≤4)                       // usually the last 3 ticks
(u8 back, u8 length(≤128), bytes) × count      // input tick = clientTick − back
```

ClientObjectState(64) (C→H, Unreliable, every tick): the state of objects the client has State Authority over.
```
Tick tick
align
u8 count (≤64)
(varuint networkId, varuint length(≤900), align, bytes) × count
```
The host applies only state for which `meta.StateAuthority == the sending player` and whose tick is newer than before.

AuthorityRequest(68) (C→H, ReliableOrdered): `varuint networkId, bool take` (true = request, false = release). There is no separate response; the result is conveyed by the ObjectMeta in the next snapshot.

Rpc(65) (C→H or H→C, ReliableOrdered/Unreliable according to the declaration):
```
varuint  networkId (≠0)
u8       behaviourIndex        // order of the behaviour within the NetworkObject (hierarchy order)
u32      rpcId                 // FNV-1a 32("full name of the declaring type.method name"), RpcIds.Compute
PlayerRef source               // C→H: 0 (the host fills in the real sender), H→C: the sender
Tick     tick                  // the sender's tick
align
bytes    args (≤900, all the rest)   // arguments in declaration order. Same encoding as [Networked] (architecture.md 7.5)
```
- A client sends only to the host. The host checks permission against its own declaration and fills in source when forwarding to the targets. It does not send it back to the sender.
- A client accepts only Rpcs sent by the host.

### 6.1 Unity object state (the state bytes of Snapshot/ClientObjectState)

Core does not interpret the state bytes. A Unity `NetworkObject` writes its `NetworkBehaviour`s, including those on children, one after another in hierarchy order.
```
(varuint length(≤900), bytes) × behaviourCount     // behaviourCount is determined by the prefab structure (not transmitted)
```
For a non-Unity peer (Core bot, tests) to handle the same object as a Unity prefab, it must follow this layout exactly (example: `CoreBot.BotMover` in the PlayMode tests).

### 6.2 Extension messages (TextChat, Voice)

These are sent and received by the optional `TextChat` and `VoiceChat` classes (Core, `Runtime/Core/Chat`), not by `NetworkSession`. They use the same header and epoch check, so a peer that does not use them simply ignores them. As with Rpc, a client sends only to the host, the host overwrites the origin with the player the packet really came from, and a client accepts these messages only from the host.

TextChat(70) (C→H, H→C, ReliableOrdered):
```
PlayerRef origin       // C→H: ignored (the host uses the real sender), H→C: the sender
PlayerRef target       // 0 = everyone, otherwise a whisper to that player
string    text (≤256)  // control characters replaced by spaces, trimmed
```
- The host rate-limits each sender with a token bucket (`TextChatSettings.BurstMessages` 5, `MessagesPerSecond` 1) and drops the excess. A whisper goes only to its target (the host relays it and can read it). A message whose target is not a member is dropped.

Voice(71) (C→H, H→C, Unreliable):
```
PlayerRef origin
u8        codecId           // 1 = IMA ADPCM (ImaAdpcmCodec), 128-255 = application codecs
varuint   sampleRate        // Hz
u16       sequence          // per sender, wraps at 65536
varuint   length (1..900)
bytes     payload           // one encoded frame
```
- The host accepts at most `VoiceChatSettings.MaxFramesPerSecond` (60) frames per second from each sender and forwards the rest to every other member.
- Receivers order frames by `sequence` in a per-speaker jitter buffer (`VoiceStream`), conceal up to `MaxConcealedFrames` (3) missing frames, and drop frames older than what has been played.
- IMA ADPCM frame: `i16 predictor (little-endian), u8 stepIndex (0..88), u8 0`, then 4 bits per sample, the earlier sample in the low nibble. The header carries the decoder state, so each frame decodes on its own. 16 kHz × 20 ms = 320 samples = 164 bytes.

## 7. REST API

JSON (camelCase) is used. Endpoints that require authentication take an `Authorization: Bearer <accessToken>` header. The error response format is `{"error": "<code>", "message": "..."}`.

### Authentication
`POST /v1/auth/guest`

```json
Request  { "appKey": "dev-app-key", "deviceId": "<16-128 characters, random recommended>", "displayName": "Alice" }
Response { "accessToken": "...", "tokenType": "Bearer", "expiresIn": 3600, "accountId": "guest_...", "displayName": "Alice" }
```

| Status | error | Cause |
|---|---|---|
| 400 | `invalid_request` | Missing field or malformed value |
| 401 | `invalid_credentials` | Wrong app key |
| 404 | `unknown_provider` | Provider not registered |
| 429 | `rate_limited` | Too many requests. Includes a `Retry-After` header |

`GET /v1/me` → `{ "accountId", "displayName", "provider" }`

### Rooms
`POST /v1/rooms` (201)

```json
Request  { "name": "Party", "maxPlayers": 8, "isVisible": true, "isOpen": true, "password": "optional", "metadata": { "mode": "race" } }
Response { "room": RoomInfo, "joinTicket": "...", "expiresIn": 30, "udp": { "host": "…", "port": 9050 } }
```

- `RoomInfo` fields: `roomId`, `code`, `name`, `playerCount`, `maxPlayers`, `isOpen`, `isVisible`, `hasPassword`, `metadata`, `createdAt`.
- `playerCount` includes both confirmed members and join reservations that are still valid.

| Endpoint | Request | Response |
|---|---|---|
| `GET /v1/rooms?offset=0&limit=20&meta=mode:race` | Query. `meta` can be given several times and all must match | `{ "rooms": [RoomInfo], "total", "offset", "limit" }` |
| `POST /v1/rooms/join` | `{ "code": "ABC234", "password": "…" }` | Same format as the create response |
| `POST /v1/rooms/quick-join` | `{ "filter": { "mode": "race" }, "createIfNone": { …create request… } }` | Same format as the create response |

- The result of `GET /v1/rooms` contains only rooms that are visible (`isVisible`), open (`isOpen`) and have free slots. It is sorted by most players first.
- The code is case-insensitive, and spaces and `-` are ignored.
- Quick join picks the public room without a password that has the most players. When no room matches and a new one is created, the filter is put in as metadata.

| Status | error | Cause |
|---|---|---|
| 400 | `invalid_request` | Missing field or malformed value |
| 403 | `wrong_password` | Password mismatch |
| 403 | `banned` | The account was kicked from this room |
| 404 | `room_not_found` | No such room code |
| 404 | `no_room_available` | No room matches quick join |
| 409 | `room_full` | Capacity exceeded |
| 409 | `room_closed` | Closed room |
| 429 | `too_many_rooms` | The server room limit is exceeded, the account has more than 3 rooms nobody has joined yet, or the account occupies more than 3 rooms (member/reservation/unjoined created rooms). Returned by create, join by code and quick join |
| 429 | `rate_limited` | Too many requests (including the per-IP join limit), or the room is locked after too many wrong passwords. Includes a `Retry-After` header |

- A joinTicket is valid for 30 seconds and can be used only once. If the same account requests again, the earlier ticket becomes invalid.
- An account that is already a member can obtain a rejoin ticket even when the room is closed or full.

## 8. Steam mode lobby data

In Steam mode (`NetworkConfig.Mode = Steam`), chapters 2 to 5 (connect data, control messages, relay) and chapter 7 (REST) are not used. Room information lives in Steam lobby data, and game messages (chapter 6) are sent unchanged over Steam relay sockets (8.4). The code is `Runtime/Core/Steam/SteamLobbyData.cs` and `SteamRoomState.cs`.

### 8.1 Lobby data (writable only by the owner)

| Key | Value |
|---|---|
| `p2p.app` | `NetworkConfig.AppKey`. The search namespace |
| `p2p.v` | `ProtocolInfo.Version` (decimal) |
| `p2p.code` | The 6-character room code. Same alphabet as server mode (`ABCDEFGHJKLMNPQRSTUVWXYZ23456789`) |
| `p2p.name` | Room name (control characters removed, 32 characters or less) |
| `p2p.open` | Joins allowed, `1`/`0` |
| `p2p.vis` | Shown in the list / quick join, `1`/`0` |
| `p2p.state` | Room state (8.2) |
| `p2p.ban` | List of kicked SteamID64s. Decimal, comma-separated, the most recent 64 |
| `p2p.type` | Steam lobby type: `0` Private, `1` FriendsOnly, `2` Public, `3` Invisible. Missing means Public |
| `p2p.pw` | Password salt (32 lowercase hex characters = 16 bytes). Present only in password rooms. The password itself and its hash are never in lobby data |
| `p2p.deny` | Joins the host refused (8.5). `steamId:nonce:reason`, comma-separated, the most recent 32, newest last |
| `p2p.m.<key>` | One room metadata entry. The value is stored as is |

- Metadata key encoding: of the UTF-8 bytes, lowercase letters, digits, `_` and `-` are written as is and the rest as `%hh` (lowercase hex). Uppercase letters are escaped too, so different keys do not collide even though Steam does not distinguish key case. Example: `Mode` → `p2p.m.%4dode`.
- When reading, metadata entries beyond the protocol limits (16 entries, keys 64 bytes, values 256 bytes, 1024 bytes total) are discarded.
- List search conditions: `p2p.app`, `p2p.v`, `p2p.vis = 1`, `p2p.open = 1`, and each `p2p.m.<key>` of the filter equal to its value. Join by code searches by `p2p.app` and `p2p.code`.

### 8.2 Room state (`p2p.state`)

```
epoch;revision;hostId;nextPlayer;member,member,...
member = playerRef:steamId:linked:nonce
```

- Every number is an unsigned decimal. `linked` is `0`/`1`, and `nonce` is 1 to 16 lowercase hex characters.
- `epoch` goes up by 1 every time the host changes (the first host is 1). `revision` goes up on every publish within the same epoch.
- `nextPlayer` is the next `PlayerRef` to assign. It must be greater than every `playerRef` in the table.
- Rejection conditions (the whole value is ignored if any applies): wrong number of fields, epoch 0, host 0 or the host not in the table, a `playerRef` outside 1..65535, SteamID 0, a duplicate `playerRef` or SteamID, more than 64 members, more than 4096 characters in total.
- Example: `3;12;76561198000000001;3;1:76561198000000001:1:0a1b2c3d,2:76561198000000002:0:ffffffff` (`RoomState_RoundTrips_AndFormatIsStable`).

### 8.3 Member data (writable only by that member)

| Key | Value |
|---|---|
| `p2p.j` | `<ProtocolInfo.Version>.<nonce>`. A new nonce (8 hex characters) is written on every entry |
| `p2p.jp` | Password rooms only: the join proof for this entry (8.5). Written before `p2p.j` and cleared once the member is in the table |
| `p2p.f` | Friends-only and private rooms only: SteamID64s of pending lobby members who are this member's Steam friends (8.5). Decimal, comma-separated, at most 16 |

The host adds to the table only members that have this value with a matching version.

### 8.4 Sending game messages

- Game data goes over Steam Datagram Relay sockets (`ISteamNetworkingSockets` relay sockets through Facepunch.Steamworks). Each peer listens on the virtual port `NetworkConfig.SteamChannel` (17 by default) and connects to a remote with `ConnectRelay(steamId, SteamChannel)` on the first send. When both sides connect at the same time, the side with the lower SteamID keeps its outgoing connection and closes the incoming one.
- Every Steam message is `u8 flags` (bit 0 = sent reliably, other bits 0) followed by the game packet of chapter 6 as is (no relay header).
- Reliable deliveries (`ReliableOrdered`, `ReliableUnordered`, `ReliableSequenced`) are sent as Steam reliable and the rest as unreliable. The receiving side sees them as `ReliableOrdered` or `Unreliable`. Reliable messages sent before the connection is up are queued (256 at most); unreliable ones are dropped.
- The receiving side drops messages whose length is 0 or exceeds `MaxGamePacketBytes + 16`, messages from senders not in the table, and (on a client) messages from a sender that is not the current host. An incoming connection that is not accepted within 15 seconds is closed.
- This framing is not compatible with the Steamworks.NET adapter of 0.2.x (ISteamNetworkingMessages). All players of a room must use builds of the same version.

### 8.5 Admission (password, friends-only, private)

The Steam lobby itself lets anyone who knows the lobby ID in (a friends-only or private lobby only keeps it out of search). So the host checks each new member before adding it to `p2p.state`. Peers that are not yet in the table receive no game messages, so admission is the only gate. The code is `SteamRoomConnection.Admission.cs`.

- Password key: `key = PBKDF2-HMAC-SHA256(UTF-8 password, salt from p2p.pw, 20000 iterations, 32 bytes)`. The creator and everyone who joined with the right password hold the key, so a new host can keep checking after migration.
- Join proof (`p2p.jp`): the first 16 bytes of `HMAC-SHA256(key, "p2pnet-join\n" + lobbyId + "\n" + memberSteamId + "\n" + nonce)` as 32 lowercase hex characters. `nonce` is the one in this entry's `p2p.j`, so an old proof cannot be replayed. Example values are pinned in `SteamAdmissionTests`.
- Friends-only (`p2p.type = 1`) and private (`0`) rooms: a new member is admitted if it is the host's Steam friend, or if a current member lists it in `p2p.f` (a member's friend). Steam's own rule is the same: friends of members can see and join friends-only lobbies, and private lobbies are reached by invites, which also come from members.
- The host waits `SteamSettings.AdmissionWaitSeconds` (5 by default) for a missing proof or vouch, then denies. A wrong proof is denied at once and counts as a failure. After `MaxPasswordFailures` (5) failures in a row, from any accounts, the room is locked for `PasswordLockoutSeconds` (10), doubling up to `PasswordLockoutMaxSeconds` (300). This matches the server's `Rooms:*` lockout.
- Denial: the host appends `steamId:nonce:reason` to `p2p.deny`. `reason` is `w` (wrong or missing password), `l` (locked), `f` (not a friend, friends-only room) or `i` (not invited, private room). The joining peer sees its own `steamId:nonce`, leaves the lobby, and fails with `wrong_password` (403), `rate_limited` (429), `friends_only` (403) or `invite_only` (403). A peer whose direct connection is denied closes with `DisconnectCode.Rejected`.
- Example: `76561198000000002:0a1b2c3d:w,76561198000000003:ffffffff:f`.
- Every lobby member can read `p2p.pw` and other members' `p2p.jp`, so a weak password can be guessed offline from a proof. PBKDF2 makes each guess slow, but use a password that is not a common word when that matters.
