# P2PNet architecture

[한국어](ko/architecture.md)

P2PNet is a host-authoritative P2P networking stack for party games (up to 8 players per room). The game instance of the player who creates the room becomes the **host** and holds simulation authority. The remaining **clients** connect only to the host, in a star topology. The central server does not simulate the game and is responsible for just four things.

- Authentication
- Lobby (room creation, search, join)
- NAT hole punching coordination
- Relay for connections where punching failed

The details of the wire format are in [protocol.md](protocol.md).

The setup above is the default operating mode (**Server mode**). In **Steam mode**, Steam lobbies and Steam Datagram Relay play the same roles instead of the central server (chapter 9). The session layer (chapters 4 to 6) uses the same code in both modes.

## 1. Components

```mermaid
flowchart LR
  subgraph Server["P2PNet.Server (single process / container)"]
    REST["HTTP :8080<br/>Auth · Lobby"]
    UDP["UDP :9050 (LiteNetLib)<br/>Control · NAT Punch · Relay"]
    RM["RoomManager<br/>(in-memory, per-room lock)"]
    REST --> RM
    UDP --> RM
  end
  H["Host (Unity)"] <-->|control connection| UDP
  A["Client A"] <-->|control connection| UDP
  B["Client B"] <-->|control connection| UDP
  A <-.->|Direct P2P game link| H
  B <-->|Relay game link| UDP
```

| Layer | Location | Role |
|---|---|---|
| Server | `server/src/P2PNet.Server` | REST API, UDP control channel, hole punching coordination, relay, rate limiting |
| Protocol | `Runtime/Protocol` (asmdef `P2PNet.Protocol`) | Bit stream, quantization, message definitions. Shared by server and client |
| Core | `Runtime/Core` (asmdef `P2PNet.Core`) | Engine-independent client: transport, lobby, link negotiation, ticks, snapshots, prediction, migration |
| Unity | `Runtime/Unity` (asmdef `P2PNet.Unity`) | `NetworkManager`, `NetworkObject`, `NetworkBehaviour`, synchronization components |
| SourceGen | `dotnet/P2PNet.SourceGen` | Code generation for `[Networked]` fields and `[Rpc]` methods |

Core does not depend on `UnityEngine`. Connection, room, tick, snapshot, prediction and migration logic is all verified against a real server with `dotnet test` and `p2pnet-cli`. The Unity layer is a thin adapter that attaches three things to Core.

- The MonoBehaviour lifecycle
- `Physics.Simulate`
- Unity type conversions

## 2. Server

### 2.1 HTTP API (:8080)

| Method | Path | Auth | Description |
|---|---|---|---|
| GET | `/healthz` | - | Health check |
| POST | `/v1/auth/{provider}` | - | Issue a token. The default provider is `guest` (`{appKey, deviceId, displayName}`) |
| GET | `/v1/me` | JWT | Account information of the token |
| POST | `/v1/rooms` | JWT | Create a room → room info + joinTicket |
| GET | `/v1/rooms` | JWT | Public room list (rooms that are open, visible and have free slots. Paged) |
| POST | `/v1/rooms/join` | JWT | Join by room code (+ password) → joinTicket |
| POST | `/v1/rooms/quick-join` | JWT | Join a public room matching the criteria. Optionally create one if there is none |

Every response is JSON (camelCase). Errors are sent in the form `{ "error": "<code>", "message": "..." }` with an appropriate HTTP status code.

### 2.2 Authentication

- An `IAuthProvider` is selected by the `{provider}` name. When the provider validates the request it returns an `AuthIdentity(accountId, displayName, provider)`.
- `TokenService` issues a short-lived (1 hour by default) HS256 JWT for the identity. The claims are `sub`, `name` and `idp`. Every protected endpoint validates this token with JwtBearer.
- How `GuestAuthProvider` works:
  - It checks, with a constant-time comparison, that `appKey` is in the configured app key list.
  - The accountId is `guest_` + HMAC-SHA256(signing key, `appKey:deviceId`). The same device gets the same account, and the deviceId cannot be derived back from the token.
- External authentication (Steam, Firebase, your own server and so on) is added by registering an `IAuthProvider` implementation. The provider validates the external token, and from then on the P2PNet JWT is used.
- When there is no signing key (`Auth:JwtSigningKey`, at least 32 bytes):
  - In Production, startup fails.
  - In Development, a temporary key is generated per process and a warning is logged.

### 2.3 Rooms and join tickets

- A room has two identifiers.
  - `roomId`: the internal identifier
  - `code`: 6 characters for sharing, drawn with `RandomNumberGenerator` from the alphabet `ABCDEFGHJKLMNPQRSTUVWXYZ23456789`.
- Properties: `name`, `maxPlayers` (2 to 8), `isOpen`, `isVisible`, an optional password (PBKDF2-SHA256 hash), `metadata` (a string map, 1 KB or less).
- A join request over REST issues a **joinTicket**: a 32-byte random value, valid for 30 seconds only and usable once. The ticket is bound to (account, room).
- Actual membership is established when the UDP control connection submits the ticket. At that point the server assigns a `PlayerRef` (increasing from 1 within the room, never reused).
- The first member becomes the host.
- When a room is cleaned up:
  - The room is removed when every member has left.
  - It is also cleaned up if there is no UDP join within the time limit after creation.
- Room state is accessed concurrently by HTTP threads and the UDP polling thread, so it is protected by a per-room lock.

### 2.4 UDP service (:9050)

A `BackgroundService` polls a single LiteNetLib `NetManager` (`NatPunchEnabled = true`). Two channels are used.

| Channel | Purpose |
|---|---|
| 0 | Control messages (server ↔ client) |
| 1 | Relayed game data |

Control messages and game data use separate channels so that game traffic does not block reliable control messages (head-of-line blocking).

- **Connect request**: `ConnectData(Kind=Control, Token=joinTicket)`. It is accepted only when the protocol version, ticket, capacity and `isOpen` conditions all pass. On rejection a `DisconnectCode` is sent.
- **Control messages**: RoomState, MemberJoined/Left, RoomPropertiesChanged and ServerError are sent. Only the host can send SetRoomProperties and KickPlayer.
  - A kicked account cannot join again while the room is alive (REST `banned`, UDP `Kicked`).
  - When the same account connects again with a new ticket, the earlier connection is dropped with `Replaced` and handled as a leave, and the new one is accepted with a new `PlayerRef`. Even if the earlier connection was a host alone in the room, the room is not deleted: the new connection becomes the host and the epoch goes up. If there are other members, the host is handed over as usual and the new connection enters as an ordinary member.
  - Control messages are processed at up to 30 per second per peer (burst 60) and the rest are dropped.
  - The first host's epoch is 1. When the host leaves, the server picks a new host, raises the epoch and sends `HostMigration` (the selection rules are in chapter 6).
- **ConnectCoordinator**:
  - When a new member enters, it issues a punch token (random, expiring in 10 seconds). It sends `ExpectPeer` to the host and `ConnectToHost` to the new member.
  - When `INatPunchListener.OnNatIntroductionRequest` has collected the two requests with the same token (host and client), it calls `NatIntroduce`.
- **RelayRouter**:
  - It validates the destination of a `RelayData` packet. It forwards only within the same room and in the host ↔ client direction. It rewrites the header with the source `PlayerRef` and forwards with the same delivery.
  - It applies a per-peer token bucket (bytes/s, packets/s) and a per-room bytes/s cap. The excess is dropped and counted.
  - Default limits (`Udp:Relay*`): 256 KB/s and 600 packets/s per peer, 512 KB/s per room. They are sized so that an 8-player room at 30 Hz fits even when the host sends every snapshot through the relay (about 210 KB/s).
  - Reliable packets are handled hop by hop (retransmitted separately on the sender → server and server → receiver legs). So a reliable packet dropped for exceeding the limit is not recovered. Exceeding the limit is treated as abnormal traffic and logged as a warning.
- **Host departure detection**: when the host's control connection drops or a LeaveRoom arrives, host migration starts (chapter 6).

### 2.5 Security model

| Threat | Mitigation |
|---|---|
| Unauthorized room join | A joinTicket is issued only after REST authentication and password verification. Tickets are single-use and expire in 30 seconds |
| Unauthorized direct connection to the host | The host accepts only connections with a token the server announced through `ExpectPeer`. Tokens are single-use and expire in 10 seconds |
| Relay abuse | Only the host ↔ client direction within the same room is allowed. Per-peer and per-room bandwidth limits |
| API abuse | Rate limits per IP (auth endpoints) and per account (room endpoints) |
| Malformed packets | Length and count limits are checked on every read. On failure the packet is dropped |

Constraints:
- UDP payloads are not encrypted.
- REST needs TLS applied at a reverse proxy in front.
- Behind a reverse proxy, the `Proxy` section must be turned on for the IP rate limit to be based on the real client IP (2.6 below).
- Server state is in memory only, so rooms are lost on restart.

### 2.6 Reverse proxy (`Http/ProxySupport.cs`)

- Only REST goes through the proxy. UDP (9050) is exposed directly without a proxy (hole punching and relay need to see real addresses).
- The `Proxy` settings (off by default):

| Key | Default | Meaning |
|---|---|---|
| `TrustForwardedHeaders` | `false` | Apply `X-Forwarded-For/Proto/Host` from trusted proxies |
| `KnownProxies` | `[]` | List of trusted proxy IPs. When enabled, loopback is trusted by default (the ASP.NET default) |
| `KnownNetworks` | `[]` | List of trusted network CIDRs (for example the Docker bridge `172.16.0.0/12`) |
| `ForwardLimit` | `1` | How many hops of `X-Forwarded-For` to process, counting from the end. Raise it when requests pass through several proxies |

- When enabled, `UseForwardedHeaders` changes `RemoteIpAddress`, the scheme and `Host` at the very front of the pipeline (before authentication and the rate limiter).
  - The per-IP rate limit (auth endpoints) is applied to the real client IP.
  - If `Udp:PublicHost` is left empty, the UDP host in join tickets becomes `X-Forwarded-Host` (the domain the client connected to). In production it is safer to set `Udp:PublicHost` explicitly.
- Headers from addresses not on the list are ignored. "Trust every address" is not supported, because forged headers could bypass the rate limit.
- An invalid IP/CIDR fails with an exception at startup (silently ignoring it would make the rate limit fall back to the proxy IP).
- Verification: `ProxyTests` (trusted proxy / untrusted address / CIDR / off / invalid configuration / Forwarded-Host → UDP host). Separate rate limiting per header (client A 200·200·429, B 200) and UDP host substitution were also confirmed on a real Kestrel process.

For development external-network testing, `scripts/external-test.sh` can combine a Cloudflare Quick Tunnel (REST HTTPS) with a Playit UDP tunnel. A separate development server (REST loopback 18081, UDP 19051) puts Playit's public UDP host/port explicitly in join tickets. A UDP proxy changes the client address the server sees, so `ForceRelay` is used to verify the control connection and game data forwarding. This path does not verify whether direct P2P hole punching succeeds. The production structure with UDP exposed directly is unchanged.

## 3. Client Core

```mermaid
flowchart TB
  subgraph Core["P2PNet.Core"]
    Lobby["LobbyClient<br/>(IHttpTransport)"]
    Transport["P2PTransport<br/>1 NetManager + NatPunchModule"]
    Control["ControlConnection<br/>room state model"]
    Links["PeerLinkManager<br/>DirectLink / RelayLink"]
    Nego["ConnectionNegotiator"]
    Session["NetworkSession<br/>Tick · snapshots · input · prediction · RPC · scenes · migration"]
  end
  Lobby -->|joinTicket| Control
  Control --> Transport
  Links --> Transport
  Nego --> Links
  Control --> Nego
  Session --> Links
```

- **P2PTransport**: uses just **one** LiteNetLib `NetManager` for the server control connection and direct peer connections, because hole punching has to happen on the same socket (the same external port mapping) as the game connection. Events are processed in the caller's `Poll()` (`Update` in Unity, the loop in the CLI).
- **LobbyClient**: makes the REST calls. The HTTP implementation is abstracted as `IHttpTransport`. Core/tests use `HttpClient` and Unity uses `UnityWebRequest`. JSON is handled by Core's built-in parser (IL2CPP-safe).
- **ControlConnection**: connects to the server with the joinTicket, receives control messages and maintains the room state model (members, host, properties).
- **PeerLinkManager**: keeps one `IPeerLink` per remote player. `Send(player, bytes, delivery)` is the same API regardless of link type. The host has a link to every client, and a client has a single link to the host.
- **ConnectionNegotiator**: runs the direct-first connection flow of chapter 7.
- **NetworkSession**: the tick-based game session (chapters 4 and 5). It does not know `RoomConnection` directly and depends only on `IRoomConnection` (the `IRoomControl` control surface + the `IPeerLinks` game links). `RoomConnection` of Server mode and `SteamRoomConnection` of Steam mode implement this interface (chapter 9).

### 3.1 Connection flow

```mermaid
sequenceDiagram
  participant C as Client
  participant S as Server
  participant H as Host
  C->>S: POST /v1/rooms/join {code, password}
  S-->>C: joinTicket, udpEndpoint
  C->>S: UDP Connect(Control, joinTicket)
  S-->>C: RoomState (LocalPlayer, Host, Members)
  S->>H: MemberJoined + ExpectPeer{peer, token}
  S->>C: ConnectToHost{host, token}
  par retried every 500 ms
    C->>S: NatIntroduceRequest(token)
    H->>S: NatIntroduceRequest(token)
  end
  S->>C: NatIntroduce(host internal/external address)
  S->>H: NatIntroduce(client internal/external address)
  alt punching succeeds within the time limit (3 s by default)
    C->>H: Connect(Peer, token) → host accepts after checking the token
  else timeout or ForceRelay
    C->>S: RelayData(target=Host, Hello)
  end
  C->>S: LinkReport{Direct*/Relay, RTT}
  C->>H: Hello
  H-->>C: SessionInfo + Full snapshot
```

- Punching tries both the internal address (same LAN) and the external address. The `NatAddressType` of whichever succeeds first distinguishes `DirectInternal` from `DirectExternal`.
- The server compares the external address a NAT introduce request came from with the address of the member's control connection to confirm whether the request is the host's or the client's. Hole punching and the control connection use the same socket, so the addresses match. Stealing the token alone is therefore not enough to get introduced. At most 12 NatIntroduces are sent per token.
- The host accepts only direct connections whose token, player and epoch all match what it received in `ExpectPeer`, and rejects the rest with `InvalidToken`.
- During negotiation (up to `PunchTimeoutMs`) the client has no host link. The game session starts by sending `Hello` after the link is established.
- If the direct connection drops later, both sides switch to a relay link automatically.
- Test hook: with `LinkSettings.SuppressPunchForTesting` on, introduce requests are not sent. It is used to imitate situations where punching fails, such as a symmetric NAT.
- When falling back to the relay, the control connection is used as is, carrying `RelayData` on channel 1.
- Debug options: `ForceRelay` (skip punching), `ForceDirect` (fail without fallback).

## 4. Ticks and time synchronization

- The defaults are 30 Hz simulation and 30 Hz sending, changeable in the settings. `Tick` is a monotonically increasing integer on the host's timeline.
- **Host**: advances ticks with a fixed-step accumulator. One tick is processed in this order.
  1. Consume input.
  2. Run `FixedUpdateNetwork`.
  3. Advance physics one step (`Physics.Simulate(dt)` in Unity).
  4. Send a snapshot when the send interval is reached.
- A **client** advances by predicting ticks ahead of the host.
  - With every snapshot the host reports this client's **input arrival margin**. The margin is (the last input tick received − the current host tick).
  - The client adjusts its time scale within ±5% so that this value stays at the target margin (2 ticks by default). It follows latency changes without estimating the RTT separately.
  - If the difference from the target exceeds a threshold (10 ticks by default), it resynchronizes immediately.
- **Interpolation timeline**: proxy objects render (estimated host tick − interpolation delay). The interpolation delay is 2 send intervals + the observed jitter.
- Tests inject the clock through `ITimeSource` and verify convergence with a fake clock that has latency and jitter.
- **Handshake**: the client sends `Hello` once the host link is established. The host answers with `SessionInfo{tickRate, sendRate, hostTick}`. The client follows the host's rates.
  - Initial predicted tick = hostTick + ⌈(Hello round-trip time / 2) × tickRate⌉ + margin + 1.
  - Hello is sent again when the link changes. The host handles duplicate Hellos idempotently.
- **Resynchronization direction**: when too far behind, ticks are skipped forward. The host fills the input of skipped ticks with the previous input. When too far ahead, ticks are not rewound; progress stalls for that amount instead, because rewinding would overlap with input ticks already sent. Right after a resynchronization, feedback reflecting the pre-correction state is still arriving, so feedback is ignored for RTT × 1.5.
- **Interpolation offset estimation**: the "host tick ↔ local time" offset is estimated from snapshot arrival times. An asymmetric filter is used: samples that arrive early are applied quickly (0.5) and late samples slowly (0.02). Jitter is an EMA of how late arrivals are, and twice that goes into the interpolation delay. The render tick follows the target at ±10% speed and snaps to it when more than 5 ticks apart. It never extrapolates to a future tick that has not been received.
- **Network condition simulation**: `LinkSettings.SimulatedLatencyMs/JitterMs/LossPercent` apply on the receive path of game data. Jitter and loss apply only to Unreliable; reliable messages are only delayed, keeping their order. LiteNetLib's built-in simulation works only in DEBUG builds, so it cannot be used with the NuGet release DLL.

## 5. Objects, snapshots, prediction

### 5.1 Authority model

| Authority | Meaning | Default |
|---|---|---|
| State Authority | The side that simulates the object's state and decides it | The host |
| Input Authority | The player who provides input to the object | None (or set when spawning) |

- Player character: the State Authority is the host and the Input Authority is that client. The client predicts with its own input.
- **State Authority transfer**: a client sends `AuthorityRequest` and the host approves. An object a client has State Authority over is simulated by that client. Its state is sent to the host as `ClientObjectState`, and the host forwards it to the other clients in snapshots.
- `NetworkId`s are assigned by the host. Snapshots contain `nextNetworkId`, so a new host continues ID assignment without collisions.

### 5.2 Snapshots (state-based replication)

Spawn/Despawn are not sent as separate reliable messages; they are **part of the snapshot.** So there is no ordering problem between unreliable snapshots and reliable events, and late join is handled as the single case "no baseline".

- The host keeps the serialized state per object for the last 64 ticks.
- The baseline per client is the snapshot tick that client last acked. The ack is carried in `ClientInput`.
- What a snapshot contains:
  - Header: tick, baseline tick, input arrival margin, last processed input tick, `nextNetworkId`
  - **Changed or newly created objects**: a new object is sent together with its prefabId and authority information.
  - **IDs of objects that disappeared relative to the baseline**
- A snapshot that exceeds `MaxGamePacketBytes` (1000) is split into several parts. The client acks only ticks for which every part has arrived.
- The client keeps received snapshots per tick. The full state is reconstructed from the baseline + the changes.
- **Implementation** (`Runtime/Core/Replication`):
  - `HostReplication` captures `INetworkObjectHandler.WriteState` of every object on each send tick. If the state equals the previous capture, the same `byte[]` is reused, so comparisons mostly end as reference comparisons and memory is saved. It keeps the last 64 ticks and builds a delta if the tick the client acked is among them, and a full state otherwise.
  - Deltas are **per object**. When an object's state changes, that object's whole state bytes are sent. There is no per-field dirty tracking; this is compensated by the source generator keeping the state bytes small with varints and quantization (7.5).
  - `ClientReplication` collects parts per tick (at most 8 ticks pending). When all parts are in, it reconstructs, and older incomplete ticks are discarded. Without the baseline the snapshot is discarded; acks then stop, so the host soon sends a full state.
  - `NetworkObjectRegistry.ApplyWorld` compares the reconstructed state with the current objects and calls `IObjectSpawner.Spawn/Despawn`, meta changes (`MetaChanged`) and `ReadState`. `ReadState` is called only on objects whose state byte reference changed. It is not applied to objects the local player has State Authority over. Every snapshot is added to the interpolation buffer (32 samples per object).
  - One object state must be 900 bytes or less. A snapshot beyond 32 parts (about 30 KB) throws. This size is not a problem at the object counts typical of an 8-player party game.
- **Spawn API** (host): `Spawn(prefabId, handler, inputAuthority, flags, stateAuthority)`, `Despawn(id)`, `SetAuthority(id, input, state)`.
  - When a member leaves, the host, according to the `DestroyWhen*Leaves` flags, despawns that member's objects or takes authority back and makes them host-authority.
- Measurement (loopback, 20 moving objects, about 9 bytes of object state): about 7.7 KB/s. The delta snapshot of an unchanged world is 10 bytes. Even at 30% loss, the reconstructed state of every completed tick matches the host capture byte for byte (ReplicationTests).

### 5.3 Input and prediction

- Input is a user-defined struct (`INetworkInput`). The client samples input every tick and sends **the last 3 ticks redundantly**, unreliably.
- The host consumes each player's input buffer in tick order. If there is no input for a tick, it repeats the previous input.
- Each object has a mode.
  - `Interpolated`: displayed by interpolating snapshots.
  - `Predicted`: takes part in resimulation.
- **Reconciliation**: when snapshot T is received, it is processed in this order.
  1. Roll Predicted objects back to the state at T.
  2. Re-run `FixedUpdateNetwork` from T+1 to the current tick with the stored local inputs. `IsResimulation = true` during this.
  3. The maximum number of ticks to resimulate is limited (32 by default).
  4. In the Unity layer a proxy Rigidbody is always kinematic, so it is not dragged along by resimulation physics steps (7.4.1).
- Events that must happen only once, such as effects and sounds, run only when `IsForward`.
- **Implementation** (`NetworkSession.Prediction.cs`, `Simulation.cs`):
  - The game implements `ISimulation{WriteInput(tick, writer), Simulate(tick)}`. Inside `Simulate`, input is read with `TryGetInput<T>(player|entry)`.
    - Host: can read every player's input. If there is no input for the tick, the previous input is returned.
    - Client: can read only its own input.
  - One input is 128 bytes or less. Inputs are kept in a 64-tick ring buffer.
  - The host uses a client's input for tick T at its own tick T. Input for a tick that has already passed is dropped and counted as `LateInputs`.
  - **Misprediction check**: the authoritative state bytes of snapshot S are compared with the predicted state bytes the client recorded at tick S. State serialization (including quantization) must therefore be deterministic for the check to be accurate.
    - If they differ, every Predicted object is rolled back to S and S+1..current tick is simulated again. During this, `Tick` points at the tick being resimulated and `IsResimulation = true`.
    - If the span to roll back exceeds `MaxResimulationTicks`, the object is only set to the authoritative state and processing moves on (`Snaps`).
  - Snapshot state is not applied directly to `NetworkObjectEntry.Predicted` objects. Newly created objects and objects that just lost local authority are exceptions.
  - **State Authority transfer**: when a client sends `RequestStateAuthority(id)`, the host decides with `AuthorityRequestFilter`. The default rule approves only "a host-authority object whose Input Authority is the requester". Objects with no Input Authority can be taken only if the game explicitly allows it with the filter. `ReleaseStateAuthority` gives it back.
    - The owner sends `ClientObjectState` every tick. The host applies it and forwards it to the other clients in the next capture.
    - When authority changes, the host raises that object's `LatestStateTick` to the current tick, so late state sent by the previous owner cannot overwrite the new state.
- Measurement (150 ms RTT, 20 ms jitter, 5% loss, direction changes every second for 6 seconds): 1 to 4 mispredictions, 5 to 21 resimulated ticks, 0 snaps. After stopping, the predicted state and the host state match exactly (PredictionTests).

### 5.4 RPC

- Declaration: `[Rpc(RpcSources, RpcTargets, Channel = ..., InvokeLocal = ...)] void Jump(int power, RpcInfo info)`. The declared method is the **handler on the executing side**, and the call goes through `RpcJump(power)` produced by the source generator. `RpcInfo` (sender, send tick, whether it ran locally) can be taken as the last argument.
- Roles are relative to the object: `StateAuthority` (the current host for host-authority objects), `InputAuthority`, `Proxies` (players who are neither), `All`. One player can hold several roles.
- Every RPC **goes through the host** (`NetworkSession.Rpc.cs`).
  - Calling: if the local role is not in Sources, nothing is sent. A client sends to the host, and the host sends directly to the target clients. If the calling peer is a target and `InvokeLocal` (true by default) is set, it runs immediately without going over the network.
  - Host receive: it checks the sender's role against **its own declaration** (`TryGetRpcMeta` in generated code). It does not trust the declaration or sender value sent by the client. On success it fills in the sender, forwards to the target clients (excluding the sender), and runs it if the host is a target.
  - Client receive: it runs only RPCs sent by the host. If the target object does not exist yet (a reliable RPC arrived before the unreliable snapshot), the RPC is held for up to 2 seconds, up to 128 RPCs, and run after the snapshot is applied. The host can therefore call an RPC right after `Spawn`.
  - Calls during resimulation are ignored, because they were already sent on the forward tick.
  - Handler exceptions are caught and only logged.
- The default is ReliableOrdered, and `Channel = RpcChannel.Unreliable` can be chosen. Arguments are up to 900 bytes.
- The RPC ID is FNV-1a 32("full name of the declaring type.method name") (`RpcIds.Compute`). The generator and Core use the same rule. Overloads are not allowed.
- Limitation: an RPC is a one-shot event, so late joiners and peers in the middle of a migration do not receive it. Keep results that must persist in `[Networked]` state.

### 5.5 Scene changes (`NetworkSession.Scene.cs`, `NetworkManager.Scene.cs`)

1. When the host calls `LoadScene(scene)`, it raises the loadId and sends `SceneLoad{loadId, scene}` to every client. The host itself also receives `SceneLoadRequested`.
2. Each peer loads with the `INetworkSceneManager` (default: `SceneManager.LoadSceneAsync(Single)`) and calls `ReportSceneLoaded(loadId)`. A client sends `SceneReady{loadId}`.
3. Once the host itself and every client that was in the session at the time are ready (clients who left are excluded; 30-second limit by default), the host raises `SceneReady` (Unity: `OnSceneReady`). This is a good time to spawn characters in the new scene.

- **Ticks and snapshots do not stop during the change**, because stopping them would break client clock synchronization. Instead the Unity layer handles objects during the change as follows.
  - Spawned objects disappear with the scene by default. Ones that disappear on the host are despawned; ones that disappear first on a client keep only their state, without a warning, until the despawn arrives. With `NetworkObject.PersistAcrossScenes` they stay in DontDestroyOnLoad.
  - Objects newly received during the load are preserved in DontDestroyOnLoad and moved to the new scene when loading finishes.
- **Scene objects** (NetworkObjects placed in the scene): after loading they are numbered in editor hierarchy order (root order → hierarchy order) and bound through the prefab ID `0x40000000 | (loadId & 0x3FFF) << 16 | index`. The host spawns them; a client does not create new ones and binds to the same objects in its own scene. If a snapshot arrives before the scene load, the state is held and bound after loading. Local scene objects still unbound after receiving the snapshot in which the host registered them (ones already removed on the host) are deleted. Every peer must be the same build.
  - `GetRootGameObjects` in a player build returns scene-file storage order, which can differ from the editor hierarchy order. So when the editor processes a scene (`IProcessSceneWithReport`: builds, play mode loads) it records the hierarchy order in `NetworkObject.SceneOrder` (a serialized field), and the runtime sorts by this value. Objects without an order (created at runtime after loading) are excluded from scene objects. If the whole scene has no order (play mode in the editor with scene reload off), traversal order is used, which in the editor is the hierarchy order.
- Session start: the host makes the current active scene loadId 1 and spawns that scene's scene objects. A late joiner receives the current scene in `SessionInfo`; if it is already in that scene it only binds without loading again, and otherwise it loads.
- Every peer holds the scene information, so the new host takes it over after host migration (a wait that was in progress is treated as complete).
- Limitations: joining late into a scene where the host has removed every scene object means no "snapshot with registered scene objects" arrives, so the local scene objects remain. Presentation such as a loading screen during the load is added by implementing `INetworkSceneManager` yourself.

## 6. Host migration

```mermaid
sequenceDiagram
  participant S as Server
  participant N as New host
  participant B as Client B
  Note over S: Host control connection lost, or LeaveRoom
  S->>S: Select new host, epoch++
  S->>N: HostMigration{newHost, oldHost} (epoch n+1)
  S->>B: HostMigration{newHost, oldHost} (epoch n+1)
  N->>N: Promote to host from the last complete snapshot
  S->>N: ExpectPeer{B, token}
  S->>B: ConnectToHost{N, token}
  B->>N: Same negotiation as 3.1 (direct first, relay fallback)
  N-->>B: SessionInfo + Full snapshot (epoch n+1)
```

- The server control connection is kept during migration. That is why `PlayerRef` values and the room code do not change.
- **New host selection order**:
  1. Link to the previous host: Direct (likely a NAT that can be punched) → Relay → none. A member with no link is still joining and has no game state.
  2. The member with the lower RTT to the server
  3. The member who joined earlier
- **Implementation** (`NetworkSession.Migration.cs`):
  - So that game time is continuous, the new host sets its tick to (the last snapshot tick + the time elapsed since then). It keeps the previous host's TickRate/SendRate.
  - The new host turns off `Predicted` on every object. Objects whose Input Authority was the previous host are cleaned up with `CleanupObjectsOf(oldHost)`. `NextNetworkId` is set to at least (the largest existing ID + 1).
  - The other clients discard the snapshot history and prediction history based on the previous host and go back to the `Linking` state. Objects stay on screen as they are until the new host's full snapshot arrives.
  - After establishing a link to the new host, a client sends `Hello(Rejoin)`. The new host reports this as `ClientRejoined`, not `ClientJoined`, so the game does not repeat "join" handling (spawning an avatar, for example).
  - Events: `HostMigrationStarted(new, old)`, `HostMigrationCompleted(becameHost)`, `Stopped(MigrationFailed)`. `Started` is raised only once, when first entering the session.
- Measurement (loopback, server DisconnectTimeout 2 seconds): about 1.5 seconds from host crash to promotion of the new host; a normal leave is immediate. After migration the ball (host authority) keeps moving and the previous host's avatar is removed. Other clients' avatar predictions again match the new host's authoritative state exactly (HostMigrationTests).
- **epoch**: carried in the header of every game message. The receiver drops messages whose epoch differs from the current one.
- **Promotion**: the new host continues from the tick of the last complete snapshot.
  - Objects the previous host had State Authority over are taken over by the new host.
  - Objects whose Input Authority was the previous host and that have `DestroyWhenInputAuthorityLeaves` are despawned.
  - Objects a client has State Authority over are left as they are.
- A client that cannot establish a link to the new host within the time limit (10 seconds by default) ends its session with `OnShutdown(MigrationFailed)`.
- Limitation: host-only state that is not replicated over the network is lost. Game code has to rebuild it in the `OnHostMigrated` callback.
- **Unity layer**: GameObjects are kept and only roles change.
  - New host: once Core turns off prediction and takes over the host-authority objects, those objects are subject to `FixedUpdateNetwork` and physics from the next tick. A NetworkRigidbody that was kinematic as a proxy goes back to its original settings and is driven by physics, and NetworkTransform continues from the last authoritative state (not the render-interpolated position).
  - Every peer: recomputes whether objects are predicted, calls `AuthorityChanged()` on every behaviour, then raises `OnHostMigrated(runner, becameHost)`. Objects whose Input Authority was the previous host are despawned according to their flags, and the previous host is announced with `OnPlayerLeft`.
  - The current network scene and the scene object bindings are kept.
  - Verification (PlayMode): when the Core host leaves, the Unity client with a direct link becomes the new host, the body it took over starts falling under gravity, and another client connected through the relay receives the new host's snapshots and has its input applied.

## 7. Unity layer

| Component | Role |
|---|---|
| `NetworkManager` | Session entry point. Lobby API, `Spawn`/`Despawn`, callbacks, room control. Implements Core's `ISimulation`/`IObjectSpawner` |
| `NetworkConfig` | ScriptableObject: server URL, app key, HTTP backend, tick/send rate, timeouts, link/debug options, prefab table |
| `NetworkPrefabTable` | The prefab list and IDs baked by the editor. Runtime lookup is `NetworkPrefabRegistry` |
| `NetworkObject` | Implements Core's `INetworkObjectHandler`. Authority queries, `PredictionMode`, bundling behaviour state |
| `NetworkBehaviour` | `Spawned`, `Despawned`, `FixedUpdateNetwork`, `Render`, `GetInput<T>`, `WriteState`/`ReadState`, authority properties |
| `INetworkCallbacks` / `NetworkCallbacks` | `OnSessionStarted`, `OnPlayerJoined/Left`, `OnInput`, `OnHostMigrated`, `OnShutdown`, `OnConnectFailed` |
| `NetworkTransform` | Synchronizes local position (quantized), rotation (32 bits) and scale; render interpolation for simulated objects, proxy interpolation, `Teleport` |
| `NetworkRigidbody` | 3D Rigidbody velocity (`linearVelocity`), angular velocity, sleep. Proxies are kinematic |
| `NetworkAnimator` | float/int/bool parameters, trigger counters, layer state hashes (late join and correction) |
| `NetworkParticleSystem` | Play/Stop/Emit counters and the seed, restoring looping particles on late join |

### 7.1 Frame loop

`NetworkManager` has `DefaultExecutionOrder(-1000)`, so it runs before other scripts.

1. `Update`: calls `NetworkSession.Update()`. Network event processing, tick advancement and sending all happen here. On each tick Core calls two callbacks.
   - `ISimulation.WriteInput`: calls `OnInput(runner, sink)` on every callback and uses the last value of `sink` as this tick's input.
   - `ISimulation.Simulate`: collects the objects to simulate in NetworkId order and calls `BeforeTick` (INetworkTickHooks) → `Physics.SyncTransforms()` → `FixedUpdateNetwork` → `Physics.Simulate(DeltaTime)` once → `AfterTick`. SyncTransforms is there so that the Transforms restored by BeforeTick are reflected in the Rigidbody poses first. Without it they are synchronized at the start of Simulate, which cancels a kinematic `MovePosition` made in FixedUpdateNetwork, and movement that does not fall on the precision grid (diagonals and the like) stops every other tick. The targets are State Authority objects on the host; on a client's forward tick, the objects it has authority over and predicted objects; during resimulation, only the predicted objects that were rolled back.
2. `LateUpdate`: a client interpolates the objects it does not simulate (proxies) at `Interpolation.RenderTick` (`IInterpolatedBehaviour`) and calls `Render` on every object.

- Session cleanup (socket Dispose) is not done while LiteNetLib events are being processed. A `Stopped` event or a `Shutdown()` inside a callback is only marked and handled after `session.Update()` returns.
- Exceptions from user callbacks and behaviours are caught and only logged, so that one object's exception does not stop snapshot sending or other objects.
- Physics: when a session starts, `Physics.simulationMode` is switched to `Script`, and when it ends the original value is restored (`NetworkConfig.SimulatePhysics`).
- `Application.runInBackground` is turned on (`NetworkConfig.RunInBackground`), so that ticks and timeouts do not stop when focus is lost.

### 7.2 Object state layout

Object state is the state of the `NetworkBehaviour`s under the `NetworkObject` (children included) concatenated **in hierarchy order**. Each behaviour is prefixed with a varint length.

```
object state = [len₀][behaviour₀ state] [len₁][behaviour₁ state] ...
```

- Because of the length, the two states (from/to) can be read separately per behaviour when interpolating (`BitReader.ReadSlice`, no copy). If one behaviour reads less or more, other behaviours are not affected.
- The behaviour list is collected on first use (`Attach`/`WriteState`/`ReadState`). Templates built by adding components at runtime work too. The list must not change after spawning. Nested `NetworkObject`s are not supported.
- The default implementation of `NetworkBehaviour.WriteState/ReadState` calls `SerializeNetworked/DeserializeNetworked` (generated from `[Networked]` fields by the source generator, 7.5). Override them to write state yourself.
- Invalid state (length exceeded, not enough data, a behaviour exception) is logged only once per object and ignored, because an exception reaching Core's snapshot apply loop would cut off the application of the remaining objects.
- For prediction to be accurate, the host and the client must do the same computation from the same state. Snap values that are sent quantized to network precision every tick (`SnapToNetworkPrecision` of NetworkTransform/NetworkRigidbody, 7.4.1). Then the authoritative state and the prediction are byte-identical even after a rollback.

### 7.3 Spawning and prefab IDs

- Host `Spawn(prefab, position, rotation, inputAuthority, flags, onBeforeSpawned)`: instantiates the prefab, fills in the initial state with `onBeforeSpawned`, then registers it with Core. On registration the `Objects.Spawned` event calls `Attach` → `Spawned()`. The position/rotation arguments apply only to the local instance, so a state behaviour (NetworkTransform and so on) is needed to match clients.
- Client: when a new object appears in a snapshot, `IObjectSpawner.Spawn` instantiates the same prefab. `Spawned()` is called after the first authoritative state is applied. An unknown prefab ID logs an error and only the state is kept (`BufferedObjectHandler`).
- Removal is handled in the `Objects.Despawned` event on both host and client: `Despawned()` → `Destroy`.
- If game code `Destroy`s a spawned object, the host removes it from the network too. A client logs a warning and keeps only the state (clients have no permission to despawn).
- `PredictionMode`: `Auto` (predicted with local Input Authority), `Interpolated`, `Predicted`. It is recomputed when authority changes or a migration finishes.
- Prefab IDs
  - IDs baked by the editor: the FNV-1a 32-bit hash of the prefab GUID with the top bit set (`NetworkPrefabId.FromGuid`). Every peer uses the same build, so they match. If hashes collide, the baker reports an error.
  - IDs registered in code: in `Prefabs.Register(template, id)` the id is 1..0x3FFFFFFF (`NetworkPrefabId.MaxRuntimeId`). The 0x40000000 bit is used by scene object IDs. An inactive template GameObject works too (spawned instances are activated).
  - The baker (`P2PNet/Rebake Prefab Tables`) collects prefabs with a `NetworkObject` on the root. When prefabs are added/deleted/moved, `AutoCollect` tables are rebaked automatically. `P2PNet/Create Config Assets` creates `Assets/P2PNet/Resources/NetworkConfig.asset` (loaded automatically) and the table.

### 7.4 Session lifetime and callbacks

- `CreateRoomAsync` / `JoinRoomAsync` / `QuickJoinAsync`: guest login if needed → lobby REST → `RoomConnection.Join` → wait until the session is `Started`. On failure they throw `LobbyException` or `NetworkConnectException` (including the server's `DisconnectCode`) and call `OnConnectFailed`. The time limit is `ConnectTimeoutSeconds`. It can be cancelled with `Shutdown()`.
- `OnPlayerJoined` is based on **room membership**. It is called once for each member already present when the session starts (including yourself) and once for each member who joins afterwards, and it is not called again by host migration. Every peer receives it. Character spawning is usually done here under `if (runner.IsHost)`.
- `OnShutdown(reason)`: called when a started session ends. The reason is `Requested`/`Disconnected`/`Kicked`/`ServerShutdown`/`MigrationFailed`/`Replaced` (another connection of the same account entered). Spawned objects are already cleaned up at this point.
- Lobby HTTP backend: `HttpBackend.Auto` uses UnityWebRequest for https and HttpClient for http (a development server), because Unity 6's default Player Setting blocks plain HTTP through UnityWebRequest. In a release build (`Application.isEditor` and `Debug.isDebugBuild` both false), an http address that is not loopback logs an error and uses UnityWebRequest even with `Auto`/`HttpClient`. The intent is not to send the device ID and token in plain text and to follow Unity's HTTP blocking setting. The decision is made by `NetworkConfig.IsDevelopmentBuild` (a static hook that tests can change).
- The guest device ID is a random value stored in PlayerPrefs. In the editor a hash of `Application.dataPath` is appended to the key so that cloned projects (Multiplayer Play Mode and the like) use different accounts.
  - Several desktop builds launched at the same time on one device share PlayerPrefs. Left alone, they would all be the same account, and when one instance enters another instance's room the server would treat it as a reconnect and drop the host.
  - So `InstanceSlot` claims an instance number by listening on a loopback TCP port (16 ports starting from a port derived from the app identifier). Slot 0 uses the existing key (`P2PNet.DeviceId`) and slot n uses `P2PNet.DeviceId.n`.
  - The OS releases the port when the process ends (including abnormal termination). A lock file was not used because cross-process locking is not guaranteed on Mono/IL2CPP.
  - Verification: two macOS Mono builds launched at the same time for room creation/join, and slot reuse after a normal exit and after `kill -9`. It was also confirmed to work in Windows, macOS and Linux player builds and IL2CPP builds of a real game project.
- Known limitations: the host does not interpolate client-authority objects (ClientObjectState) and shows the latest value as is. `Shutdown` closes the socket right after sending LeaveRoom, so the server usually records it as "disconnected" (the outcome is the same).

### 7.4.1 NetworkTransform / NetworkRigidbody

- **Simulation state and on-screen display are separated.** NetworkTransform holds the simulation values of the last two ticks (previous/current) separately.
  - `AfterTick`: captures the Transform moved by FixedUpdateNetwork and physics and snaps it to network precision (`SnapToNetworkPrecision`), because the host and a predicting client must start from the same quantized values for the byte comparison of predictions to match.
  - `Render` (simulated objects): writes to the Transform a value interpolated between the previous and current tick by `LocalAlpha`. So the screen is smooth even with 30 Hz ticks.
  - `BeforeTick`: restores the Transform changed by render interpolation to the simulation value. So **a Transform changed outside FixedUpdateNetwork is reverted.** Use `Teleport` to move it from code (the teleportKey changes, so proxies also move immediately without interpolating).
  - Proxies: Lerp/Slerp between two snapshots through `IInterpolatedBehaviour`.
  - State: `u8 teleportKey`, position (±512, 0.01 by default), rotation smallest-three 32 bits, scale (optional). Every peer must use the same prefab settings.
- **NetworkRigidbody**: the NetworkTransform on the same object handles position/rotation, and this sends velocity and angular velocity (±64, 0.01) and sleep.
  - Simulating peers: physics moves it according to the original Rigidbody settings. `BeforeTick` restores the velocity to the simulation state (so that resimulation after a prediction correction starts from the authoritative velocity).
  - Proxies: held kinematic so that local physics (gravity and the like) cannot move them; they follow the NetworkTransform interpolation. The original settings are restored when authority changes. `Rigidbody.interpolation` is turned off.
  - Limitations: when a body predicted on a client hits a proxy (kinematic), the result differs from the host's and a correction follows. PhysX is not deterministic across peers, so predicted physics assumes correction.
- Verification: the position/velocity of a box falling under the host's tick physics match the free-fall formula on a Core client, and a body moved by a Core host follows the host values as kinematic on a Unity client (PlayMode).

### 7.4.2 NetworkAnimator / NetworkParticleSystem (presentation state)

- One-shot effects too are sent as **counters inside state, not as event messages.** Being snapshot-based, this is robust to loss and reordering, and a late joiner receives the first state only as a "reference value" (effects that already happened are not replayed).
- When the authority side (State Authority, a predicting peer) calls `SetTrigger`/`Play`/`Stop`/`Emit`, the counter goes up and it runs locally right away. During resimulation only the counter is raised and no effect is produced. A proxy runs it once when the received counter changes. Called on a proxy, it applies only on screen.
- NetworkAnimator: float/int/bool parameters (excluding curve-driven parameters) are carried in every state, triggers as a u8 counter per trigger, and a hash of the current (or, in a transition, the next) state per layer. On the first state it jumps straight to that state; afterwards, if the hash differs 3 times in a row while not in a transition, it corrects with `Play`. Every peer must use the same AnimatorController (parameter order).
- NetworkParticleSystem: `u8 play, u8 stop, u8 emit, u16 emitCount, bool playing, u32 seed`. The seed is derived from (NetworkId, playCounter), so the host and a predicting client produce the same value. `randomSeed` is set before playing so every peer sees the same shape.
- These two components have `ComparePrediction = false`. NetworkObject implements `IPredictionComparer`, so the state of such behaviours is not compared in the prediction check. This avoids unnecessary rollbacks caused by Animator state that changes frame by frame.
- Verification (PlayMode):
  - Unit (`PresentationComponentTests`): passes state bytes directly and checks parameters, a single trigger firing, late-join layer state, the same seed, and no duplicate Emit.
  - Network (`NetworkManagerPlayModeTests.Presentation.cs`): three Unity NetworkManagers in one process (host, client, late-joining client) connected through the test server and real UDP (loopback direct connection). Because Physics.Simulate is global, all run with `SimulatePhysics = false`.
    - When the host changes Speed/Grounded/Combo and calls `SetTrigger("Jump")`, `Play()` and `Emit(5)`, the client Animator goes to Jumping, the parameters match, and 5 particles appear with the same seed. Later snapshots do not run the trigger or the Emit again, and a second `Emit(3)` is delivered including its count.
    - The late-joining client goes straight to the Jumping state without the trigger, and plays the looping particles that are playing with the same seed but does not replay past Emits (0 particles).
    - Parameter changes and `Stop()` are delivered to both clients (StopEmitting, so live particles remain).

### 7.5 Source generator (`dotnet/P2PNet.SourceGen`)

```csharp
public partial class Player : NetworkBehaviour
{
    [Networked] private int _score;                                              // → public int Score { get; set; }
    [Networked(Min = -50, Max = 50, Precision = 0.01f)] private Vector3 _position;  // quantized to 1 cm
    [field: Networked] public PlayerRef Owner { get; set; }                       // auto-properties work too

    [Rpc(RpcSources.InputAuthority, RpcTargets.StateAuthority)]
    private void RequestJump(int power, RpcInfo info) { ... }                    // call: RpcRequestJump(3)
}
```

- `IIncrementalGenerator`, netstandard2.0, Microsoft.CodeAnalysis 4.3.0 (a Unity requirement). Generated code compiles as C# 9.
- For each `[Networked]` field it generates read/write code **in declaration order** in the `SerializeNetworked`/`DeserializeNetworked` overrides. This order is the behaviour's state layout. An inherited behaviour writes the base fields first. For `_score`/`m_score`/`score` fields it also generates a `Score` property (C# 9 has no partial properties). If the name collides, it reports a P2PN008 warning and skips only the property.
- There is no change tracking (dirty), because replication builds deltas by comparing object state bytes (5.2).
- Supported types and encodings (the same for RPC arguments):

| Type | Encoding |
|---|---|
| bool | 1 bit |
| byte, sbyte | 8 bits |
| short, int, long | zigzag varint |
| ushort, uint, ulong, char | varuint |
| float, double | 32/64 bits. float can be quantized with `Min/Max/Precision` |
| string | UTF-8, length+1 varuint prefix, 256 bytes by default (`MaxLength`) |
| enum | varint/varuint depending on the sign of the underlying type |
| Tick, NetworkId | varuint |
| PlayerRef | varuint |
| NetVector3/Vector3 | 3 floats, or quantized with `Min/Max/Precision` |
| NetVector2/Vector2 | 2 floats |
| NetQuaternion/Quaternion | smallest-three, 32 bits |
| Color / Color32 | 4 floats / 4 bytes |
| Vector2Int, Vector3Int | 2/3 varints |
| `INetworkStruct` struct | User `Write`/`Read` |

- Diagnostics: P2PN001 not partial (including outer types), P2PN002 not a NetworkBehaviour, P2PN003 unsupported type, P2PN004 invalid options, P2PN005 static/readonly/const field, P2PN006 invalid RPC signature (static, return value, generic, ref/out/in/params, RpcInfo position), P2PN007 RPC name (starts with `Rpc`, overload, collision with `RpcXxx`), P2PN008 property name collision (same as an existing member or the type name, warning).
- Distribution: `dotnet build dotnet/P2PNet.SourceGen -c Release` copies the DLL to `Runtime/Unity/Plugins/SourceGen/`. The `.meta` is fixed with the `RoslynAnalyzer` label and disabled on every platform. Because the DLL is inside the P2PNet.Unity asmdef folder, it applies only to assemblies that reference P2PNet.Unity (asmdefs, Assembly-CSharp). `scripts/unity-test.sh` does a Release build before running to bring the DLL up to date.

### 7.6 Miscellaneous

- Editor settings with Domain Reload off are supported. Static state is initialized in `SubsystemRegistration`.
- The sample `Samples~/PartyDemo`: adding a single `PartyDemoBootstrap` to an empty scene creates the camera/floor/NetworkManager/player template in code and shows an IMGUI lobby (room creation, join by code, quick join, public room list).

## 8. Implementation status

| Area | Status |
|---|---|
| Scaffolding, build, Unity test pipeline | Done |
| Protocol serialization, control messages | Done |
| Authentication (guest JWT, IAuthProvider) | Done |
| Lobby REST, LobbyClient, CLI | Done |
| Reverse proxy (X-Forwarded-For/Proto/Host, trusted proxies/CIDR) | Done (integration tests + checked on a real Kestrel process. Operation behind a real reverse proxy was confirmed in the deployment of a real game project) |
| UDP control channel, room membership | Done |
| Relay (PeerLinkManager, RelayLink) | Done |
| Hole punching, direct-first connection | Done (loopback automated tests + real NAT environments confirmed with a real game project) |
| Ticks, handshake, time synchronization, interpolation timeline | Done |
| Object replication, delta snapshots, interpolation buffer | Done |
| Input, prediction, reconciliation, State Authority transfer | Done |
| RPC (routing through the host, permission checks, buffering before spawn) | Done |
| Source generator ([Networked], [Rpc], diagnostics) | Done (confirmed to apply to asmdefs/Assembly-CSharp in the Unity editor) |
| Host migration (server + Core + Unity) | Done |
| Unity NetworkManager, NetworkObject, NetworkBehaviour, prefab table, sample | Done (Unity↔Core bot PlayMode integration tests) |
| NetworkTransform, NetworkRigidbody | Done |
| NetworkAnimator, NetworkParticleSystem | Done (PlayMode unit tests + a 3-peer Unity host/client network test) |
| Scene changes (SceneLoad/SceneReady, scene objects, late join) | Done (automated tests verify with a runtime scene loader; loading real Build Settings scenes was confirmed in a real game project) |
| Text and voice chat (TextChat, VoiceChat, Unity components) | Done (dotnet tests over in-process rooms, PlayMode tests with fake Steam. Microphone capture and speaker playback have not been run in a real editor) |
| Steam room passwords, friends-only and private rooms | Done (fake Steam tests. Not yet checked with real Steam accounts) |
| Steam mode (Steam lobbies, Steam Datagram Relay, host succession, invites) | Done. Since 0.3 the adapter is Facepunch.Steamworks; the real-Steam checks below were done with the earlier Steamworks.NET adapter. Automated tests use an in-memory fake Steam. With real Steam, initialization, lobby creation, publishing room info, changing properties, search, a host session and leaving were confirmed in the macOS editor with one account. Joining across several accounts, SDR send/receive and a real host change were confirmed in four-player play in a real game project. It worked in Windows, macOS and Linux player builds and IL2CPP builds, and invites worked too. The invite overlay (it does not appear with the test App ID) is not confirmed |
| Docker packaging (Dockerfile, compose, .env.example) | Done. Restore/publish with the same build context and Production startup (signing key required, REST, UDP relay, migration) were checked. `docker build` and running the container were confirmed in the deployment of a real game project (the repository's development environment has no Docker). |

## 9. Steam mode

With `NetworkConfig.Mode = Steam` the P2PNet server is not used. What the server did is divided up as follows.

| What the server does in server mode | Steam mode |
|---|---|
| Authentication | The Steam account (SteamID64). Steam vouches for the sender |
| Room creation/list/join by code/quick join | Steam lobbies and lobby data search (`SteamLobbyClient`) |
| Membership, `PlayerRef` assignment, deciding the host and epoch | The room state the host (lobby owner) publishes in lobby data (`SteamRoomConnection`) |
| NAT traversal, relay | Steam Datagram Relay (relay sockets of ISteamNetworkingSockets) |
| Room passwords | The host checks a join proof in member data (9.6) |
| Detecting host departure and selecting a new host | Steam lobby ownership transfer |

### 9.1 Structure

```mermaid
flowchart TB
  subgraph Core["P2PNet.Core (no Steamworks reference)"]
    Session["NetworkSession"]
    IRC["IRoomConnection<br/>IRoomControl + IPeerLinks"]
    RC["RoomConnection<br/>(Server mode)"]
    SRC["SteamRoomConnection<br/>(Steam mode)"]
    SLC["SteamLobbyClient"]
    ISP["ISteamPlatform"]
  end
  subgraph Steam["P2PNet.Steam (compiled only with Facepunch.Steamworks)"]
    SWP["FacepunchSteamPlatform"]
  end
  Session --> IRC
  RC -.implements.-> IRC
  SRC -.implements.-> IRC
  SRC --> ISP
  SLC --> ISP
  SWP -.implements.-> ISP
```

- **`ISteamPlatform`** (`Runtime/Core/Steam`): the interface for the Steam features P2PNet uses (account, lobbies, P2P messages). Core does not reference Steamworks, so the whole Steam mode logic is verified with `dotnet test`. Callbacks and events are raised only inside `Poll()`.
- **`FacepunchSteamPlatform`** (`Runtime/Steam`, asmdef `P2PNet.Steam`): the Facepunch.Steamworks implementation. The asmdef's `defineConstraints` require `P2PNET_FACEPUNCH`, which the editor script `Editor/FacepunchDefine.cs` adds to the Standalone target when a `Facepunch.Steamworks.*` DLL is in the project and removes when it is gone. When loaded it registers itself with `NetworkManager.SteamPlatformFactory`. If the game has already initialized Steam (`SteamClient.Init`), it uses that as is and does not shut it down on exit; otherwise it initializes with `FacepunchSteamPlatform.AppId`, `NetworkConfig.SteamAppId` or `steam_appid.txt`. Facepunch events and async results are queued and handed over inside `Poll()`. The binary package ships this folder as source, because Facepunch has a differently named assembly per platform (Win64, Win32, Posix).
- **`SteamLobbyClient`**: the counterpart of `LobbyClient`. The result is a `SteamRoomTicket` (lobby ID and entry nonce), and errors are reported with the same `LobbyException` codes as server mode.
- **`SteamRoomConnection`**: the counterpart of `RoomConnection`. It implements both the control surface (`IRoomControl`) and the game links (`IPeerLinks`).
- Unity: `NetworkManager.Steam.cs`. The room API branches into `LobbyClient` or `SteamLobbyClient` depending on the mode, and what follows (`ConnectAsync`, session lifetime, callbacks) is shared.

### 9.2 Threading rules

The Steam API is called only from the main thread. A `SteamLobbyClient` request chains several steps (create the lobby → write lobby data), but a plain `await` sends the continuation to the SynchronizationContext, and `ConfigureAwait(false)` sends it to the thread pool when the operation completes on the Unity main thread. So a custom awaiter (`InlineAwaitable`) that continues right on the completing thread is used. Every step of a request runs inside `ISteamPlatform.Poll()` or `SteamLobbyClient.Update()`. A cancellation coming from another thread is only marked and handled by `Update()` (`RequestSteps_RunOnThePollingThread_EvenWithASynchronizationContext`).

### 9.3 Room state and membership

The lobby data format is in [chapter 8 of protocol.md](protocol.md#8-steam-mode-lobby-data).

- The host is the lobby owner. Steam allows only the owner to write lobby data, so only the host can publish the room state.
- The room state (`SteamRoomState`: epoch, revision, host, next `PlayerRef`, member table) is stored in **one** lobby data value, so that other peers always see a consistent state from a single point in time.
- Join procedure:
  1. The client enters the Steam lobby and writes an entry marker (`protocol version.nonce`) in its member data.
  2. The host adds that member to the table (assigning a `PlayerRef`) and publishes the state.
  3. The join is confirmed when the client finds its own SteamID and nonce in the table (`Joined`).
- The nonce is new on every entry. If the same account leaves and comes back, the host sees that the nonce changed, removes the earlier entry and assigns a new `PlayerRef`. `PlayerRef` values are not reused.
- The host does not accept members without an entry marker, members with a different protocol version, or accounts on the kick list.
- **Processing approach**: state is not patched bit by bit on each Steam callback; the connection looks at "what state is the lobby in right now" and reconciles to it (`Evaluate`). A callback is only a trigger to reconcile again, and reconciliation also runs once every second (`ReconcileIntervalSeconds`). Missing a callback or receiving them out of order leads to the same result.
- Other peers apply a published state only when it is newer than what they have applied: a larger epoch, or a larger revision from the same host. If the host differs within the same epoch, the one written by the actual lobby owner is followed. Malformed values are ignored.
- The event order is the same as server mode: member left → host changed → member joined. The host raises `MemberJoined` after creating the new member's link.

### 9.4 Game links

- Each peer listens on a relay socket at virtual port `SteamChannel`. The first send to a remote opens a relay connection to it (`ConnectRelay`), so there is no negotiation stage in the session; reliable messages sent before the connection is up are queued. When both sides connect at once, the connection opened by the lower SteamID is kept. Each message carries a 1-byte flag header (protocol.md 8.4). A client creates the host link when its join is confirmed, and the host creates a member's link when it accepts that member. The session always starts with the client's `Hello`.
- Session requests are accepted only from members in the table on the host, and only from the current host on a client. Received messages are filtered by the same criteria. Steam vouches for the sender by SteamID.
- Only messages of `MaxGamePacketBytes + 16` or less are accepted. `Delivery` is mapped to two kinds: reliable (delivered as ReliableOrdered) and unreliable.
- `LinkType.Steam` is for local display. It is not carried in server control messages (the server rejects values greater than `Relay`).
- When the host receives the first game data from a member, it marks that member as `linked` and publishes it. This means "a peer that has game state" and is used when choosing host succession candidates.
- When a Steam session fails (`SessionFailed`), the client recreates the host link object. The session sees that the link changed and sends `Hello` again, and that send re-establishes the Steam session. If the host's data does not come back and the host does not change within `SteamHostTimeoutSeconds`, the connection ends.
- `LinkSettings.Simulated*` (latency/jitter/loss) also apply on the receive path of Steam links.

### 9.5 Host succession

- **Normal leave**: the departing host hands ownership with `SetLobbyOwner` to the `linked` member with the lowest latency and leaves.
- **Crash**: Steam removes the disconnected host from the lobby and gives ownership to one of the remaining members. Steam decides which one.
- The peer that received ownership raises the epoch based on the latest state and publishes a table without the members who are not in the lobby and without the previous host (`Claim`). The other peers see that state and raise `HostMigrated`. From there it is the same as chapter 6.
- If the peer that received ownership is not yet `linked` (it is still joining and has no game state), it hands ownership on to a `linked` member. It becomes the host itself only when there is no such member.
- Ownership transfer and leaving the lobby are callbacks that arrive separately. At the moment the new host takes over, the previous host may still be in the lobby member list, so the previous host's entry nonce is remembered and it is not accepted again on that record.

### 9.6 Kicks and room properties

- Kick: the host puts the account on the kick list (lobby data, the most recent 64) and removes it from the table. The kicked client ends with `Closed(Kicked)` and leaves the Steam lobby itself. The lobby client checks the kick list before joining (`banned`), and the host also refuses accounts on the list.
- Steam lobbies have no API to forcibly remove a member. A tampered client can occupy a lobby slot, but it does not get a `PlayerRef` and the host does not accept its session.
- Room properties (`isOpen`, `isVisible`, metadata) are in lobby data. `isOpen` is also reflected in `SetLobbyJoinable`. A non-host peer re-reads lobby data when it changes and raises `PropertiesChanged`.
- Room passwords, friends-only and private rooms: the host is the gate (protocol.md 8.5). A password room keeps only a salt in lobby data. A joining peer derives a key from the password with PBKDF2 and writes an HMAC proof bound to the lobby, its SteamID and its entry nonce in its member data; the host checks it with the key it holds, and every member who joined with the password holds the key, so checking continues after host succession. Wrong passwords lock the room with the same doubling lockout as the server. In friends-only and private rooms the host admits its own Steam friends and anyone a current member lists as a friend. Refusals go in the `p2p.deny` lobby data; the joining peer sees its own entry, leaves the lobby and fails with `wrong_password`, `rate_limited`, `friends_only` or `invite_only`. `SetLobbyType` changes the type during play; members already in stay.
- Friends' rooms: `ListFriendRoomsAsync` reads the lobbies Steam reports for friends who are in this game (including friends-only lobbies and hidden public rooms, not private ones).

### 9.7 Verification

- dotnet (`P2PNet.Core.Tests/Steam`, in-memory `FakeSteamNetwork`): lobby data encoding, lobby client (create, join by code/ID, list, quick join, errors, cancellation, timeouts, threading), room connection (membership, links, leave/crash, rejoin, kick, properties, succession, tampered state), session (replication, prediction, migration on normal leave/crash, kick, late join, network conditions).
- Unity PlayMode (`SteamModePlayModeTests`, fake Steam): with two or three `NetworkManager`s, create/join by code/avatar replication, succession after the host leaves, auto-join on invite acceptance, joining from the list, kick, Steam not running and cancellation.
- Admission (`SteamAdmissionTests`): password proofs (pinned values), wrong passwords and lockout, friends-only and private rooms with vouching, denial handling on the joining side, `SetLobbyType`, checking after host succession, friends' rooms.
- Real Steam (`SteamworksLiveTests`): runs only when the Facepunch.Steamworks adapter is compiled and the Steam client is running, and is Ignored otherwise. It covers only what can be done with one account. The Facepunch adapter has been type-checked against Facepunch.Steamworks but not yet run against real Steam.

## 10. Text and voice chat

`TextChat` and `VoiceChat` (`Runtime/Core/Chat`) are optional extensions that work on any `IRoomConnection` (server mode and Steam mode) without `NetworkSession`. They read and write their own message types (TextChat 70, Voice 71, protocol.md 6.2) on `Connection.Links`; `NetworkSession` ignores those types after its epoch check, so chat works before, during and after a session and peers that do not use it are unaffected. Unity wraps them in `NetworkTextChat` and `NetworkVoiceChat` (`Runtime/Unity/Chat`), which bind to `NetworkManager.Instance.Connection` in `Update`.

### 10.1 Routing

- Star topology, like Rpc: a client sends only to the host. The host replaces the origin with the real sender, delivers to itself and forwards to the other members (a whisper only to its target). Clients accept only packets from `Room.Host` with the current `Control.Epoch`.
- The host applies the limits, so a tampered client cannot flood others: a token bucket per sender for text (`TextChatSettings`), a per-second frame cap per sender for voice (`VoiceChatSettings.MaxFramesPerSecond`). Text is also sanitized on both ends (`TextChat.Sanitize`).
- Per-player state (rate buckets, voice streams) is dropped on `MemberLeft`. On `HostMigrated` voice streams are reset because sequences restart with the new route.
- Mutes are local: a muted player's messages are dropped on receipt, and the components keep mutes across rooms.

### 10.2 Voice pipeline

```
Microphone (AudioClip ring) → downmix → VoiceResampler → frames (FrameSamples) → [voice activity / push-to-talk]
  → IVoiceEncoder → Voice(71) → host → members
  → per speaker: IVoiceDecoder → VoiceStream (jitter buffer + resampler) → VoiceAudioOutput.OnAudioFilterRead
```

- Codec: `IVoiceCodec` with a one-byte id. The default `ImaAdpcmCodec` (id 1) is IMA ADPCM, 4 bits per sample, 16 kHz × 20 ms frames of 164 bytes (about 66 kbit/s), no native code, every frame decodable on its own so lost frames do not corrupt later ones. Applications can register their own codec (for example Opus) with `RegisterCodec` and an id of 128 or more.
- `VoiceStream` (one per speaker, thread-safe): frames are placed by `sequence`; playback starts after `JitterFrames` (3) frames are buffered and pauses to rebuffer on underrun; gaps up to `MaxConcealedFrames` are filled with `DecodeMissing` (a fade from the last sample); frames older than what was played are dropped; on overflow the oldest frame is dropped. The reader resamples to the output rate.
- Playback: each speaker gets a child `AudioSource` that copies the settings of `SpeakerTemplate` (so 3D sound and mixer groups work) and plays a looping clip of ones; `VoiceAudioOutput.OnAudioFilterRead` multiplies it by the stream samples on the audio thread. Multiplying keeps the source's distance attenuation and panning.
- 3D position: in `LateUpdate` each speaker's `AudioSource` is moved to an anchor: `SetSpeakerAnchor`, then `SpeakerAnchorResolver`, then the first spawned `NetworkObject` whose Input Authority is that player (re-looked-up every 0.5 s while missing). Without an anchor the source plays 2D (or is muted if `HearSpeakersWithoutAvatar` is off). Defaults: `Linear` rolloff 2–30 m, Doppler off.
- Capture: `Microphone` is unavailable on WebGL; the component logs once and works listen-only.

### 10.3 Verification

- dotnet (`P2PNet.Core.Tests/Chat`, over in-process rooms): text delivery, whisper routing, origin overwrite, rate limits, sanitizing, mutes, leaving members; codec quality (SNR), independent frames, malformed input, stream ordering/underrun/late frames/restart/overflow, resampler, voice delivery and limits.
- Unity: EditMode component settings (`ChatComponentTests`), PlayMode text and voice between two `NetworkManager`s over fake Steam, including voice following the speaker's avatar (`ChatPlayModeTests`). These were compiled against Unity's assemblies but not run in this change. Microphone capture and audible playback need a manual check in the editor.
