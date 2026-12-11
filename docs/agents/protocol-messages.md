---
title: Protocol messages - header, type ranges, connect data, control, relay, game messages
doc_id: agents.protocol.messages
audience: ai-agent
layer: protocol
summary: Complete wire reference for every P2PNet packet - message header and epoch, MessageType ranges, LiteNetLib connect payload, DisconnectCode values, control message bodies, RelayData, Hello/SessionInfo/Snapshot/ClientInput/ClientObjectState/AuthorityRequest/Rpc/Scene messages, TextChat/Voice extension messages, and the Unity object state layout.
keywords: [wire format, message header, MessageType, epoch, ConnectData, DisconnectCode, RoomState, MemberJoined, ExpectPeer, ConnectToHost, LinkReport, HostMigration, ServerError, RelayData, Hello, SessionInfo, Snapshot, SnapshotHeader, ClientInput, ClientObjectState, AuthorityRequest, Rpc, SceneLoad, SceneReady, TextChat, Voice, Custom message, state layout]
source_paths:
  - unity/Packages/com.bonobo.p2pnet/Runtime/Protocol/Messages/MessageType.cs
  - unity/Packages/com.bonobo.p2pnet/Runtime/Protocol/Messages/ConnectData.cs
  - unity/Packages/com.bonobo.p2pnet/Runtime/Protocol/Messages/ControlMessages.cs
  - unity/Packages/com.bonobo.p2pnet/Runtime/Protocol/Messages/SessionMessages.cs
  - unity/Packages/com.bonobo.p2pnet/Runtime/Protocol/Messages/SnapshotMessages.cs
  - unity/Packages/com.bonobo.p2pnet/Runtime/Protocol/Messages/InputMessages.cs
  - unity/Packages/com.bonobo.p2pnet/Runtime/Protocol/Messages/RpcMessages.cs
  - unity/Packages/com.bonobo.p2pnet/Runtime/Protocol/Enums.cs
  - unity/Packages/com.bonobo.p2pnet/Runtime/Core/Chat/TextChat.cs
  - unity/Packages/com.bonobo.p2pnet/Runtime/Core/Chat/VoiceChat.cs
  - unity/Packages/com.bonobo.p2pnet/Runtime/Core/Chat/VoiceCodec.cs
  - unity/Packages/com.bonobo.p2pnet/Runtime/Protocol/NetChannels.cs
related: [agents.protocol.encoding, agents.server.udp, agents.client.replication, agents.client.rpc, agents.dev.recipes]
canonical_human_docs: [docs/protocol.md]
---

# Protocol messages - header, type ranges, connect data, control, relay, game messages

Encoding notation (`varuint`, `string(max)`, `align`, …) is defined in [protocol-encoding.md](protocol-encoding.md).

## Packet header (`MessageHeader`)

Every control and game message starts with:

```
u8       MessageType
varuint  Epoch        // host epoch; +1 per migration. Game messages with a non-current epoch are dropped
...      body
```

## MessageType ranges

| Range | Direction | Types |
|---|---|---|
| 1–19 | server → client (control) | RoomState(1), MemberJoined(2), MemberLeft(3), RoomPropertiesChanged(4), ExpectPeer(5), ConnectToHost(6), PeerLinkState(7), HostMigration(8), ServerError(9) |
| 20–39 | client → server (control) | SetRoomProperties(20), KickPlayer(21), LeaveRoom(22), LinkReport(23) |
| 40 | both | RelayData(40) |
| 60– | host ↔ client (game) | Hello(60), SessionInfo(61), Snapshot(62), ClientInput(63), ClientObjectState(64), Rpc(65), SceneLoad(66), SceneReady(67), AuthorityRequest(68) |
| 70– | host ↔ client (extension, no session) | TextChat(70), Voice(71) |
| 100 | app-defined | Custom(100) |

## LiteNetLib channels (`NetChannels`)

| Channel | Constant | Use |
|---|---|---|
| 0 | `NetChannels.Control` | server ↔ client control, ReliableOrdered |
| 1 | `NetChannels.Game` | direct-link game messages and `RelayData` |

`NetChannels.Count = 2`; server and client must agree. Receivers classify control vs relay on the server by the first byte (MessageType) because Unreliable packets always arrive as channel 0.

## Delivery enum (`Delivery`, maps 1:1 to LiteNetLib DeliveryMethod)

0 Unreliable, 1 ReliableUnordered, 2 Sequenced, 3 ReliableOrdered, 4 ReliableSequenced.

## Connect data (LiteNetLib connect request)

```
varuint   ProtocolVersion
u8        ConnectKind      // 1 = Control (to server), 2 = Peer (to host)
string    Token (128)      // Control: joinTicket; Peer: punch token
varuint   Epoch            // Peer: host epoch being connected to
PlayerRef Player           // Peer: connecting player
```

The host accepts a Peer connection only if token, player, and epoch match an `ExpectPeer` it received; otherwise it rejects with `InvalidToken`.

## DisconnectCode (first byte of `DisconnectInfo.AdditionalData`)

| Code | Name | Typical sender / cause |
|---|---|---|
| 0 | None | unknown / timeout |
| 1 | InvalidRequest | malformed connect data |
| 2 | ProtocolMismatch | version differs |
| 3 | InvalidTicket | ticket expired/used/unknown |
| 4 | RoomFull | full at UDP redemption |
| 5 | RoomClosed | closed or room gone |
| 6 | Kicked | kicked or banned |
| 7 | Replaced | same account connected again |
| 8 | ServerShutdown | server stopping |
| 9 | InvalidToken | host rejected direct connection |
| 10 | LeftRoom | server acknowledging `LeaveRoom` |

## ServerErrorCode (in `ServerError`)

0 None, 1 NotHost, 2 InvalidArgument, 3 PlayerNotFound, 4 RateLimited.

## Control message bodies (channel 0, ReliableOrdered)

| Message | Body |
|---|---|
| MemberInfo (struct) | `PlayerRef player, string accountId(128), string displayName(64), u8 link` |
| RoomState (1) | `string roomId(64), string code(16), string name(64), u8 maxPlayers, bool isOpen, bool isVisible, bool hasPassword, metadata, PlayerRef host, PlayerRef localPlayer, varuint count (≤64), MemberInfo[count]` |
| MemberJoined (2) | `MemberInfo` |
| MemberLeft (3) | `PlayerRef player, u8 reason` (0 Left, 1 Disconnected, 2 Kicked) |
| SetRoomProperties (20) / RoomPropertiesChanged (4) | `bool hasOpen, [bool isOpen], bool hasVisible, [bool isVisible], bool hasMetadata, [metadata]` |
| ExpectPeer (5) | `PlayerRef peer, string token(128)` |
| ConnectToHost (6) | `PlayerRef host, string token(128)` |
| LinkReport (23) | `PlayerRef remote, u8 link, varuint rttMs (≤60000)` |
| PeerLinkState (7) | `PlayerRef peer, u8 link` |
| HostMigration (8) | `PlayerRef newHost, PlayerRef oldHost` (new epoch is in the header) |
| ServerError (9) | `u8 code, u8 requestType, string message(256)` |
| KickPlayer (21) | `PlayerRef target` |
| LeaveRoom (22) | empty |

- `metadata` = `varuint count (≤16)` then `(string key(64), string value(256)) × count`. Keys non-empty; total key+value UTF-8 bytes ≤1024.
- `link` = `LinkType`: 0 None, 1 DirectInternal, 2 DirectExternal, 3 Relay.
- Decoding entry point: `ControlCodec.ReadBody` switch. Each message implements `IControlMessage { MessageType Type; void Write(BitWriter); }` plus `static Read(BitReader)`.

## RelayData (channel 1)

```
Header(RelayData, epoch)
PlayerRef peer        // client→server: destination; server→client: source
u8        delivery    // Delivery enum
align
bytes     payload     // original game packet including its own header, byte-aligned
```

- Server does not parse payload; it rewrites `peer` to the source and forwards with the same delivery.
- Max payload = `MaxGamePacketBytes` (1000) + 16 bytes header slack; larger dropped.

## Extension messages (TextChat 70, Voice 71)

Sent and handled by `TextChat` / `VoiceChat` (`Runtime/Core/Chat`) directly on `IRoomConnection.Links`, not by `NetworkSession` (which ignores unknown types after its epoch check). Same rules as Rpc: client → host only; host overwrites `origin` with the real sender and forwards; clients accept only from `Room.Host`; epoch must equal `Control.Epoch`.

| Message | Direction / delivery | Body |
|---|---|---|
| TextChat (70) | C→H, H→C, ReliableOrdered | `PlayerRef origin, PlayerRef target (0 = all), string text(256)` |
| Voice (71) | C→H, H→C, Unreliable | `PlayerRef origin, u8 codecId, varuint sampleRate, u16 sequence, varuint length (1..900), bytes payload` |

- TextChat: host rate-limits per sender (token bucket, `TextChatSettings.BurstMessages` 5 / `MessagesPerSecond` 1). A whisper (`target ≠ 0`) is forwarded only to the target; unknown target → dropped. Text is sanitized by `TextChat.Sanitize` (control chars → space, trimmed, cut at 256 UTF-8 bytes on a character boundary).
- Voice: host caps each sender at `VoiceChatSettings.MaxFramesPerSecond` (60) frames per second and forwards to everyone except the sender. `codecId` 1 = `ImaAdpcmCodec`; 0 invalid; 128–255 reserved for app codecs registered with `VoiceChat.RegisterCodec`. Unknown codec → frame dropped.
- IMA ADPCM payload: `i16 predictor (LE), u8 stepIndex (0..88), u8 reserved 0`, then 4-bit codes, earlier sample in the low nibble. Each frame decodes on its own (16 kHz × 20 ms → 164 bytes).
- Receivers keep one `VoiceStream` (jitter buffer) per speaker, ordered by `sequence` (`VoiceStream.Unwrap`), conceal up to `MaxConcealedFrames` (3) missing frames with `DecodeMissing`, drop frames older than what was played.

## Custom messages (type 100)

App-defined body, no protocol change needed. Example (CLI chat, `dotnet/P2PNet.Cli/ChatRelay.cs`): `u8 kind(1) + PlayerRef origin + string text(256)`. The host replaces `origin` with the true sender before forwarding. Receivers must check epoch and sender themselves (`Links.Received`).

## Game messages (direct link channel 1, or inside RelayData)

Each packet ≤ `ProtocolLimits.MaxGamePacketBytes` (1000). Receivers drop packets whose header epoch ≠ current epoch (checked before dispatch in `NetworkSession.OnReceived`).

| Message | Direction / delivery | Body |
|---|---|---|
| Hello (60) | C→H, ReliableOrdered | `u8 flags` (bit0 = Rejoin: client was in the session before a migration). Sent whenever the link is established or changes |
| SessionInfo (61) | H→C, ReliableOrdered | `u8 tickRate, u8 sendRate, Tick hostTick, varuint sceneLoadId (0 = none), string sceneName(256)` |
| SceneLoad (66) | H→C, ReliableOrdered | `varuint loadId (≠0), string scene(256, non-empty)` |
| SceneReady (67) | C→H, ReliableOrdered | `varuint loadId` (ignored if not the current loadId) |
| Snapshot (62) | H→C, Unreliable | `SnapshotHeader` + object data |
| ClientInput (63) | C→H, Unreliable, every Tick | `ClientInputHeader` + inputs |
| ClientObjectState (64) | C→H, Unreliable, every Tick | states of client-State-Authority objects |
| Rpc (65) | C→H or H→C, ReliableOrdered or Unreliable per declaration | RPC header + args |
| AuthorityRequest (68) | C→H, ReliableOrdered | `varuint networkId, bool take` |

### SnapshotHeader

```
Tick     tick
Tick     baseline            // 0 = full state
bool     hasMargin
[varint  inputMargin]        // latest input Tick from this client − host Tick
Tick     lastProcessedInput
varuint  nextNetworkId
ranged(0,31) partIndex
ranged(1,32) partCount
```

### Snapshot part body

Part = `MessageHeader + SnapshotHeader + align + body`:

```
varuint entryCount (≤1024)
align
entry × entryCount             // each entry byte-aligned
  varuint networkId (≠0)
  bool hasMeta, bool hasState
  [ObjectMeta: varuint prefabId, PlayerRef stateAuthority (0 = current host), PlayerRef inputAuthority, u8 flags]
  [varuint stateLength (≤900), align, bytes]
  align
varuint removedCount (≤4096)
varuint networkId × removedCount
```

- With a baseline, only changed objects are entries (`hasMeta` if meta changed, `hasState` if state bytes changed). Objects in the baseline but now gone go in `removed`.
- Without a baseline, every object is sent with meta and state.
- A new ID (not in baseline) must have both meta and state; otherwise the snapshot is rejected.
- `ObjectFlags`: 1 = DestroyWhenInputAuthorityLeaves, 2 = DestroyWhenStateAuthorityLeaves.
- Up to 32 parts, each ≤1000 bytes. The removed list goes after all entries.

### ClientInputHeader and body

```
Tick clientTick      // Tick just simulated (predicted)
Tick ackSnapshot     // latest fully received snapshot Tick
align
u8 count (≤4)                                   // usually last 3 Ticks
(u8 back, u8 length (≤128), bytes) × count      // input Tick = clientTick − back
```

### ClientObjectState body

```
Tick tick
align
u8 count (≤64)
(varuint networkId, varuint length (≤900), align, bytes) × count
```

The host applies a state only if `meta.StateAuthority == sender` and the Tick is newer than the last applied one.

### AuthorityRequest semantics

`take = true` requests State Authority, `false` releases it. No direct reply; the result appears in the next snapshot's `ObjectMeta`.

### Rpc header and body

```
varuint   networkId (≠0)
u8        behaviourIndex   // behaviour order within the NetworkObject (hierarchy order)
u32       rpcId            // FNV-1a 32 of "Full.Type.Name.Method" (RpcIds.Compute)
PlayerRef source           // C→H: 0 (host fills in true sender); H→C: sender
Tick      tick             // sender's Tick
align
bytes     args (≤900, rest of packet)   // declaration order; same encodings as [Networked]
```

Clients send only to the host. The host checks permissions against its own declaration, fills `source`, and forwards to targets excluding the sender. Clients accept RPCs only from the host.

## Unity object state layout (state bytes)

Core treats state bytes as opaque. Unity's `NetworkObject` concatenates its `NetworkBehaviour`s (including children) in hierarchy order:

```
(varuint length (≤900), bytes) × behaviourCount     // behaviourCount comes from the prefab, not sent
```

Non-Unity peers (Core bots, tests) that interact with Unity prefabs must reproduce this layout exactly (example: `CoreBot.BotMover` in `PKG/Tests/PlayMode/CoreBot.cs`). Changing behaviour order or `[Networked]` field order is a build-compatibility change, independent of `ProtocolInfo.Version`.
