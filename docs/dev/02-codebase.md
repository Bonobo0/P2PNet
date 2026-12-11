# 2. Code structure

[한국어](../ko/dev/02-codebase.md)

## Repository layout

```
P2PNet.sln                         dotnet solution
Directory.Build.props              shared MSBuild properties, Unity package path
Directory.Packages.props           central NuGet version management
Dockerfile, docker-compose.yml     server image (build context = repository root)
.env.example                       server configuration example
server/src/P2PNet.Server/          server
server/tests/P2PNet.Server.Tests/  server tests
dotnet/P2PNet.Protocol/            Protocol csproj (source links only)
dotnet/P2PNet.Core/                Core csproj (source links only)
dotnet/P2PNet.Core.Tests/          Protocol/Core tests
dotnet/P2PNet.Cli/                 headless client
dotnet/P2PNet.SourceGen/           source generator
dotnet/P2PNet.SourceGen.Tests/     generator tests
unity/                             Unity project for the batchmode fallback
unity/Packages/com.bonobo.p2pnet/  UPM package (original Protocol/Core sources)
  Runtime/Protocol                 asmdef P2PNet.Protocol
  Runtime/Core                     asmdef P2PNet.Core
  Runtime/Unity                    asmdef P2PNet.Unity
  Runtime/Steam                    asmdef P2PNet.Steam (Facepunch.Steamworks adapter. Compiled only with P2PNET_FACEPUNCH)
  Runtime/Unity/Components         built-in components
  Runtime/Unity/Lobby              UnityWebRequest HTTP implementation
  Runtime/Unity/Plugins/SourceGen  generator DLL (committed)
  Editor/                          asmdef P2PNet.Editor (prefab table baker, menus)
  Tests/EditMode, Tests/PlayMode   Unity tests
  Tests/Shared                     test MonoBehaviours
  Samples~/PartyDemo               sample
scripts/                           Unity test runner
docs/                              documentation
```

### The original sources are in the Unity package

The C# files of Protocol and Core are in `unity/Packages/com.bonobo.p2pnet/Runtime/{Protocol,Core}`. The csproj files of `dotnet/P2PNet.Protocol` and `dotnet/P2PNet.Core` set `EnableDefaultCompileItems=false` and link these files with `<Compile Include>`.

- Create new files on the Unity package side. They are included in the dotnet build automatically.
- They must compile on both runtimes (Unity Mono/IL2CPP and .NET 10), so they are limited to C# 9 and .NET Standard 2.1.
- `InternalsVisibleTo` is in each folder's `AssemblyInfo.cs`. Core exposes its internals to `P2PNet.Unity`, `P2PNet.Core.Tests`, `P2PNet.Cli` and the Unity test assemblies.

## Assembly relationships

```mermaid
flowchart BT
  LNL["LiteNetLib 2.1.4"]
  Protocol["P2PNet.Protocol<br/>(noEngineReferences)"]
  Core["P2PNet.Core<br/>(noEngineReferences)"]
  Unity["P2PNet.Unity"]
  Editor["P2PNet.Editor"]
  Samples["P2PNet.Samples.PartyDemo"]
  Game["Game asmdef / Assembly-CSharp"]
  Server["P2PNet.Server"]
  Cli["P2PNet.Cli"]
  SG["P2PNet.SourceGen<br/>(analyzer)"]
  Core --> Protocol
  Core --> LNL
  Unity --> Core
  Unity --> LNL
  Editor --> Unity
  Samples --> Unity
  Game --> Unity
  Server --> Protocol
  Server --> LNL
  Cli --> Core
  SG -. "applied to assemblies that reference P2PNet.Unity" .-> Game
```

- `P2PNet.Steam` (not in the diagram) references `P2PNet.Unity` and Facepunch.Steamworks. No other assembly references it; the adapter registers itself with `NetworkManager.SteamPlatformFactory`. The Steam mode logic is in Core ([architecture chapter 9](../architecture.md#9-steam-mode)).
- The server references only Protocol. Core (the client) is not in the server image (`Dockerfile`, `.dockerignore`).
- The Core tests reference both Core and Server and run integration tests against an in-process server.
- The generator DLL is inside the `P2PNet.Unity` asmdef folder, so it applies only to `P2PNet.Unity` and the assemblies that reference it. It does not apply to Protocol/Core.

## File map by subsystem

### Protocol (`Runtime/Protocol`)

| File | Contents |
|---|---|
| `ProtocolInfo.cs`, `NetChannels.cs` | Protocol version, LiteNetLib channel numbers |
| `Enums.cs` | `Delivery`, `LinkType`, `ConnectKind`, `LeaveReason`, `DisconnectCode`, `ServerErrorCode` |
| `PlayerRef.cs`, `NetworkId.cs`, `Tick.cs` | Identifiers, `ObjectFlags`, `ObjectMeta` |
| `Messages/MessageType.cs` | Message type ranges, packet header (type + epoch), `ProtocolLimits` |
| `Messages/ControlMessages.cs` | Control messages, `ControlCodec`, `RoomMetadata`, `RelayHeader` |
| `Messages/ConnectData.cs` | LiteNetLib connect request data, disconnect codes |
| `Messages/SessionMessages.cs` | Hello, SessionInfo, scene messages, `SnapshotHeader`, `ClientInputHeader` |
| `Messages/SnapshotMessages.cs`, `InputMessages.cs`, `RpcMessages.cs` | Snapshots, input, client object state, authority requests, RPC header and IDs |
| `Serialization/` | `BitWriter`, `BitReader`, `Quantization`, `ProtocolException` |
| `Math/` | `NetVector2/3`, `NetQuaternion` |

### Core (`Runtime/Core`)

| File | Contents |
|---|---|
| `Lobby/LobbyClient.cs`, `LobbyModels.cs`, `HttpTransport.cs` | REST client, DTOs, HTTP abstraction |
| `Json/Json.cs` | Own JSON parser (no reflection, IL2CPP-safe) |
| `IRoomConnection.cs` | Interfaces common to both operating modes: `IRoomConnection`, `IRoomControl` (room state and events), `IPeerLinks` (game links). The session depends only on these |
| `RoomConnection.cs` | Server mode: transport + control connection + links bundled together |
| `Room/ControlConnection.cs`, `RoomView.cs` | Server control connection, local copy of the room state |
| `Transport/P2PTransport.cs` | A single LiteNetLib `NetManager` (control and direct links share one socket) |
| `Links/PeerLinkManager.cs`, `.Negotiation.cs`, `PeerLinks.cs`, `LinkConditioner.cs` | Link table, punch → relay negotiation, link implementations, network condition simulation |
| `Session/NetworkSession.cs` | Session state, Update loop, ticks, receive dispatch, handshake |
| `Session/NetworkSession.Prediction.cs`, `Simulation.cs` | Input, prediction, reconciliation, authority transfer |
| `Session/NetworkSession.Replication.cs` | Spawn/Despawn/SetAuthority, cleanup on leave |
| `Session/NetworkSession.Rpc.cs` | RPC routing |
| `Session/NetworkSession.Scene.cs` | Scene changes |
| `Session/NetworkSession.Migration.cs` | Host migration |
| `Session/Clocks.cs`, `SessionSettings.cs` | Fixed-step clock, client clock synchronization, interpolation clock, settings |
| `Replication/` | Object registry, host capture/delta/splitting, client reassembly |
| `Rpc/RpcTypes.cs` | RPC enums, `[Networked]`/`[Rpc]` attributes, `INetworkStruct` |
| `Steam/ISteamPlatform.cs` | Interface for the Steam features Steam mode uses (account, lobbies, P2P messages). Core does not reference Steamworks |
| `Steam/SteamLobbyData.cs`, `SteamRoomState.cs` | Lobby data keys and encoding, the room state published by the host (epoch, PlayerRef table) |
| `Steam/SteamLobbyClient.cs` | Room creation/list/join by code/quick join on Steam lobbies. `InlineAwaitable` (continues on the Steam callback thread) |
| `Steam/SteamRoomConnection.cs`, `.Membership.cs`, `.Links.cs` | Steam mode room connection: lifetime, member table and host succession/kicks/properties, SDR links |
| `Steam/SteamRoomConnection.Admission.cs` | Room admission: password proofs, friends-only/private checks, denials, password lockout |
| `Chat/TextChat.cs` | Text chat on `IRoomConnection` (message 70): host relay, whispers, rate limits, `Sanitize` |
| `Chat/VoiceChat.cs`, `VoiceCodec.cs`, `VoiceStream.cs`, `VoiceResampler.cs` | Voice chat (message 71): host relay and limits, `IVoiceCodec` and `ImaAdpcmCodec`, per-speaker jitter buffer, linear resampler |
| `Diagnostics/P2PLog.cs` | Logging |

### Unity (`Runtime/Unity`)

| File | Contents |
|---|---|
| `NetworkManager.cs` | Lobby API, session lifetime, callback dispatch, device ID, physics mode |
| `NetworkManager.Objects.cs` | Spawn/despawn, tick simulation (`ISimulation`), client object creation (`IObjectSpawner`), RPC handler, render |
| `NetworkManager.Scene.cs` | Network scene loading, scene object binding |
| `NetworkManager.Steam.cs` | Steam mode entry points: `SteamPlatform`, `SteamLobby`, join by lobby ID, invites, auto-join on invite acceptance |
| `NetworkObject.cs`, `NetworkBehaviour.cs` | Bundling per-behaviour state, prediction comparison, lifetime callbacks |
| `NetworkCallbacks.cs` | Callback interface, `ShutdownReason`, `NetworkInputSink` |
| `NetworkConfig.cs` | Configuration ScriptableObject and conversion to Core settings |
| `NetworkPrefabTable.cs` | Prefab table, registry, ID rules |
| `NetworkSceneManager.cs` | Scene loader interface and default implementation |
| `InstanceSlot.cs` | Instance number among concurrently running instances on one device |
| `NetConversions.cs` | Unity type conversions and BitWriter/Reader extensions |
| `Components/` | NetworkTransform, NetworkRigidbody, NetworkAnimator, NetworkParticleSystem |
| `Chat/` | `NetworkTextChat`, `NetworkVoiceChat` (microphone capture, speaker `AudioSource`s), `VoiceAudioOutput` (audio-thread playback) |

### Steam adapter (`Runtime/Steam`)

| File | Contents |
|---|---|
| `FacepunchSteamPlatform.cs` | `ISteamPlatform` implemented with Facepunch.Steamworks (lobbies, relay sockets). Registers with `NetworkManager.SteamPlatformFactory` when loaded |
| `P2PNet.Steam.asmdef` | Compiled only with `P2PNET_FACEPUNCH` (`defineConstraints`). Desktop and editor only, `autoReferenced: false` |
| `Editor/FacepunchDefine.cs` | Adds `P2PNET_FACEPUNCH` to the Standalone target when a `Facepunch.Steamworks.*` DLL is in the project, removes it otherwise. `P2PNET_NO_AUTO_DEFINE` turns this off |

### Server (`server/src/P2PNet.Server`)

| Path | Contents |
|---|---|
| `Program.cs`, `ServerComposition.cs` | Service registration order, middleware pipeline, endpoint mapping |
| `Auth/` | `IAuthProvider`, guest provider, app key validation, JWT issuing and validation |
| `Rooms/` | `RoomManager` (room rules, tickets, cleanup), REST endpoints, room codes, password hashing |
| `Http/` | `ApiError`, rate limiting, reverse proxy support |
| `Udp/UdpServer*.cs` | UDP service: membership, control messages, NAT coordination (`Links`), relay, host selection |

### Source generator (`dotnet/P2PNet.SourceGen`)

| File | Contents |
|---|---|
| `NetworkBehaviourGenerator.cs` | Analysis (`Analyze`, `AnalyzeField`, `AnalyzeRpc`), code emission, property naming rules, RPC IDs |
| `Codecs.cs` | Per-type read/write code, `[Networked]` option validation |
| `Diagnostics.cs` | P2PN001 to P2PN008 |

## Connection flow

```mermaid
sequenceDiagram
  participant C as Client (NetworkManager/Core)
  participant R as Server REST (RoomEndpoints/RoomManager)
  participant U as Server UDP (UdpServer)
  participant H as Host
  C->>R: POST /v1/auth/guest → JWT
  C->>R: POST /v1/rooms/join → joinTicket + udp address (slot reserved)
  C->>U: LiteNetLib connect (ConnectData: Control, ticket)
  U->>U: TryRedeemTicket → add member (UdpServer.Membership)
  U-->>C: RoomState
  U-->>H: MemberJoined, ExpectPeer{token}
  U-->>C: ConnectToHost{host, token}
  C->>U: NAT introduce (token)  (PeerLinkManager.Negotiation)
  H->>U: NAT introduce (token)
  U-->>C: host external address
  C->>H: LiteNetLib connect (ConnectData: Peer, token, epoch) → DirectLink
  Note over C,H: Falls back to RelayLink if it fails within PunchTimeoutMs
  C->>H: Hello (NetworkSession)
  H-->>C: SessionInfo {tickRate, sendRate, hostTick, scene}
  Note over C: Running, OnSessionStarted
```

## The flow of one tick

### Host (`NetworkSession.StepHost`)

1. `Tick += 1`
2. Capture local input: `ISimulation.WriteInput` → Unity: the `OnInput` callback
3. Consume client input: taken from the per-tick input buffer (the previous input is repeated if there is none)
4. `ISimulation.Simulate(tick)` → Unity: `BeforeTick` → `Physics.SyncTransforms` → `FixedUpdateNetwork` → `Physics.Simulate` → `AfterTick` (`NetworkManager.Objects.cs`)
5. The `TickSimulated` event
6. On a send tick, `SendSnapshots`: `HostReplication.Capture` (`WriteState` on every object) → delta against each client's ack → split into parts → sent Unreliable

### Client (`NetworkSession.StepClient`)

1. Receive processing (`Connection.Poll`): snapshot reassembly → `ApplyWorld` (spawn/despawn/meta/proxy state) → `Reconcile` on predicted objects (compare, roll back, resimulate)
2. `Tick += 1` (the clock is adjusted within ±5% using the input arrival margin reported by the host)
3. Capture input → `Simulate` → record the predicted state
4. `SendInput` (the last 3 ticks, Unreliable), send the state of client-authority objects
5. End of frame: `Interpolation.Advance`, expire held RPCs. In Unity's `LateUpdate`, proxy interpolation and `Render`

## Threading model

- **Client (Core/Unity)**: single-threaded. LiteNetLib events are processed on the thread that calls `Poll()` (the Unity main thread). Core does not assume thread safety.
- Do not Dispose a socket while LiteNetLib events are being processed (inside `session.Update()`). The Unity layer only marks the cleanup and does it after `Update` returns.
- **Server**: a dedicated UDP polling thread and ASP.NET request threads access the same room concurrently. Room state is protected by a per-room lock (`room.Sync`). Methods named `...Locked` are called with the lock held.

## Invariants to preserve

- **epoch**: every game message header carries the host epoch. The receiver drops messages whose epoch differs from the current one. The epoch goes up when the host changes or when a room empties and refills because the same account reconnected.
- **Deterministic serialization**: the same state must be the same bytes. Deltas (byte comparison) and the prediction check depend on this.
- **Host validation**: values sent by a client (RPC permission, sender, authority requests) are re-checked by the host against its own information.
- **Layout agreement**: prefabs, behaviour order, `[Networked]` field order and scene contents must be the same on every peer.
- **Distrust of received data**: read with `BitReader` and check length and count limits. Invalid input is a `ProtocolException` and the packet is dropped.
- **Minimal allocation on the tick path**: use `BitWriter.Rent()`/`Return()`, and avoid LINQ and closures on the tick path.

## Using Core alone

You can build bots and headless tools on Core without Unity. The CLI (`dotnet/P2PNet.Cli`) and `CoreBot` in the PlayMode tests are examples.

```csharp
using P2PNet;

var lobby = new LobbyClient("http://localhost:8080", new HttpClientTransport());
await lobby.LoginGuestAsync("dev-app-key", DeviceIdentity.NewDeviceId(), "bot");
var ticket = await lobby.JoinByCodeAsync("K663VS");

var connection = new RoomConnection(links: new LinkSettings { SimulatedLatencyMs = 50 });
var session = new NetworkSession(connection, new SessionSettings { TickRate = 30 });
session.Simulation = myGame;          // ISimulation: WriteInput(tick, writer), Simulate(tick)
session.Objects.Spawner = myGame;     // IObjectSpawner: creates an INetworkObjectHandler for new objects in a snapshot
session.RpcHandler = myGame;          // IRpcHandler (if you use RPCs)
connection.Join(ticket);

while (!done)
{
    session.Update();                 // network processing → advance ticks → send
    Thread.Sleep(1);
}
session.Dispose();
connection.Dispose();
```

- The object state format must match the Unity game. A Unity `NetworkObject` writes state with a length prefix per behaviour ([protocol.md 6.1](../protocol.md#61-unity-object-state-the-state-bytes-of-snapshotclientobjectstate)). `BotMover`, `BotGenerated` and `BotBody` in `CoreBot` are examples that match the layout of the Unity test behaviours by hand.
- To exchange RPCs, build the ID with `RpcIds.Compute("Namespace.Type", "Method")` and write the arguments with the same encoding as the generator.
- `NetworkSession.Dispose()` does not Dispose the `RoomConnection`. Clean up both.
