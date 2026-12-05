---
title: Public API quick reference
doc_id: agents.api
audience: ai-agent
layer: unity+core+protocol
summary: Compact reference of public P2PNet types and members used by game code and tools - NetworkManager, NetworkObject, NetworkBehaviour, interfaces, prefab types, built-in components, attributes and RPC types, value types, lobby and room types, Core session types, enums, exceptions, logging.
keywords: [API reference, NetworkManager members, NetworkObject members, NetworkBehaviour members, INetworkCallbacks, INetworkInput, INetworkStruct, IInterpolatedBehaviour, INetworkTickHooks, INetworkSceneManager, NetworkInputSink, NetworkPrefabRegistry, PlayerRef, NetworkId, Tick, ObjectFlags, LobbyClient, RoomView, NetworkSession, enums, exceptions, P2PLog]
source_paths:
  - unity/Packages/com.bonobo.p2pnet/Runtime/Unity
  - unity/Packages/com.bonobo.p2pnet/Runtime/Core
  - unity/Packages/com.bonobo.p2pnet/Runtime/Protocol
related: [agents.client.steam, agents.unity.manager, agents.unity.objects, agents.client.lobby, agents.protocol.encoding]
canonical_human_docs: [docs/guide/api-reference.md]
---

# Public API quick reference

All types are in namespace `P2PNet`. Assemblies: `P2PNet.Protocol` (`PlayerRef`, `NetworkId`, `Tick`, `BitWriter`/`BitReader`, enums), `P2PNet.Core` (lobby, session, `[Networked]`/`[Rpc]` attributes), `P2PNet.Unity` (MonoBehaviours). asmdef users must reference all three.

## NetworkManager (MonoBehaviour, execution order −1000)

### State members
`static Instance`, `Config {get;set}` (not during a session), `Prefabs` (`NetworkPrefabRegistry`), `Lobby` (`LobbyClient`), `Session` (`NetworkSession`, null without session), `Connection` (`IRoomConnection`, null without session), `ServerConnection` (`RoomConnection`, server mode only), `SteamConnection` (`SteamRoomConnection`, Steam mode only), `IsSteamMode`, `SteamPlatform {get;set}`, `SteamLobby`, `SteamLobbyId`, `Room` (`RoomView`), `State` (`SessionState`), `IsStarting`, `IsRunning`, `IsHost`, `IsClient`, `LocalPlayer`, `Players` (`IReadOnlyCollection<PlayerRef>`), `Tick`, `Paused {get;set}` (local, not replicated; false at session start), `DeltaTime`, `IsResimulation`, `IsForward`, `LocalAlpha`, `DisplayName {get;set}`, `DeviceId {get;set}` (16–128 chars), `SpawnedObjects` (NetworkId order), `SceneManager {get;set}`, `IsSceneLoading`, `CurrentScene`.

### Lobby and session methods
| Method | Notes |
|---|---|
| `Task<AuthSession> LoginAsync(ct)` | guest login |
| `Task<RoomListPage> ListRoomsAsync(RoomListQuery query = null, ct)` | |
| `Task CreateRoomAsync(CreateRoomOptions options = null, ct)` | host session |
| `Task JoinRoomAsync(string code, string password = null, ct)` | |
| `Task QuickJoinAsync(QuickJoinOptions options = null, ct)` | |
| `Task StartAsync(JoinTicketInfo ticket, ct)` | no login |
| `void Shutdown()` | leave/cancel |
| `void SetRoomProperties(bool? isOpen = null, bool? isVisible = null, Dictionary<string,string> metadata = null)` | host |
| `void Kick(PlayerRef player)` | host |
| `string GetPlayerName(PlayerRef player)` | |
| `AddCallbacks(INetworkCallbacks)`, `RemoveCallbacks(...)` | |

### Object and input methods
| Method | Notes |
|---|---|
| `NetworkObject Spawn(NetworkObject prefab, PlayerRef inputAuthority = default, ObjectFlags flags = None, Action<NetworkManager, NetworkObject> onBeforeSpawned = null)` | host; prefab transform |
| `NetworkObject Spawn(NetworkObject prefab, Vector3 position, Quaternion rotation, PlayerRef inputAuthority = default, ObjectFlags flags = None, Action<...> onBeforeSpawned = null)` | host |
| `void Despawn(NetworkObject obj)` | host |
| `void SetAuthority(NetworkObject obj, PlayerRef inputAuthority, PlayerRef stateAuthority = default)` | host; stateAuthority none = host |
| `bool TryGetObject(NetworkId id, out NetworkObject obj)` | |
| `bool TryGetInput<T>(NetworkObject obj, out T input)` / `TryGetInput<T>(PlayerRef player, out T input)` | current Tick |
| `void LoadScene(string sceneName)` | host |

## NetworkObject (MonoBehaviour, root)
`PredictionMode {get;set}`, `PersistAcrossScenes {get;set}`, `Id`, `uint PrefabId`, `Runner`, `IsSpawned`, `InputAuthority`, `StateAuthority` (None = current host), `Flags`, `HasStateAuthority`, `HasInputAuthority`, `IsProxy`, `IsPredicted`, `IsSimulated`, `StateTick`, `IsSceneObject`, `Behaviours`, `Entry`, `RequestStateAuthority()`, `ReleaseStateAuthority()`.

## NetworkBehaviour (abstract MonoBehaviour)
`Object`, `Runner`, `Id`, `IsSpawned`, `HasStateAuthority`, `HasInputAuthority`, `IsProxy`; virtuals `Spawned()`, `Despawned(NetworkManager)`, `AuthorityChanged()`, `FixedUpdateNetwork()`, `Render()`, `bool ComparePrediction` (true), `WriteState(BitWriter)`, `ReadState(BitReader)`; `bool GetInput<T>(out T)`.

## Interfaces
| Interface | Members | Use |
|---|---|---|
| `INetworkCallbacks` | `OnSessionStarted`, `OnPlayerJoined`, `OnPlayerLeft`, `OnInput`, `OnHostMigrated`, `OnShutdown`, `OnSceneLoaded`, `OnSceneReady`, `OnConnectFailed` | inherit `NetworkCallbacks` to override selectively |
| `INetworkInput` | `Write(BitWriter)`, `Read(BitReader)` | input struct ≤128 bytes |
| `INetworkStruct` | `Write(BitWriter)`, `Read(BitReader)` | custom `[Networked]`/RPC struct |
| `IInterpolatedBehaviour` | `Interpolate(BitReader from, BitReader to, float alpha)` | proxy interpolation |
| `INetworkTickHooks` | `BeforeTick()`, `AfterTick()` | advanced Tick hooks |
| `INetworkSceneManager` | `bool IsActive(string)`, `void Load(string, Action<Scene>)` | scene loader |
| `ISimulation` (Core) | `WriteInput(Tick, BitWriter)`, `Simulate(Tick)` | headless games |
| `IObjectSpawner` (Core) | `Spawn(NetworkId, ObjectMeta)`, `Despawn(NetworkId, INetworkObjectHandler)` | |
| `INetworkObjectHandler` (Core) | `WriteState(BitWriter)`, `ReadState(BitReader, Tick)` | |
| `IRpcHandler` (Core) | `TryGetRpcMeta(...)`, `InvokeRpc(...)` | |
| `IHttpTransport` (Core) | `Task<HttpResponseData> SendAsync(HttpRequestData, ct)` | `HttpClientTransport`, `UnityWebRequestHttpTransport` |

`NetworkInputSink`: `Set<T>(T input)` (last wins; >128 bytes throws), `Tick`, `HasInput`.

## Prefab types
| Type | Members |
|---|---|
| `NetworkPrefabTable` (ScriptableObject) | `AutoCollect`, `Entries` (`Prefab`, `Id`, `Guid`) |
| `NetworkPrefabRegistry` | `Register(NetworkObject, uint id)` (1..0x3FFFFFFF), `Unregister(uint)`, `Clear()`, `AddTable(table)`, `TryGetPrefab(id, out prefab)`, `TryGetId(prefab, out id)`, `Count` |
| `NetworkPrefabId` (static) | `FromGuid(guid)`, `IsBaked(id)`, `IsSceneObject(id)`, `SceneObject(loadId, index)`, `MaxRuntimeId`, `MaxSceneObjects` |

## Built-in components
| Component | Public members |
|---|---|
| `NetworkTransform` | `Teleport(Vector3 localPosition, Quaternion localRotation)`, `Configure(position, rotation, scale, positionRange, positionPrecision)`, `SimulatedPosition`, `SimulatedRotation`, `SyncPosition`, `SyncRotation`, `SyncScale`, `PositionRange`, `PositionPrecision` |
| `NetworkRigidbody` | `Body`, `SimulatedVelocity`, `IsDriven` |
| `NetworkAnimator` | `SetTrigger(string)`, `SetTrigger(int hash)`, `Animator` |
| `NetworkParticleSystem` | `Play()`, `Stop()`, `Emit(int count)`, `Seed`, `Particles` |

## Attributes and RPC types
| Type | Members |
|---|---|
| `[Networked]` | `float Min`, `float Max`, `float Precision`, `int MaxLength` |
| `[Rpc]` | ctor `()` or `(RpcSources, RpcTargets)`, `RpcChannel Channel` (Reliable), `bool InvokeLocal` (true) |
| `RpcSources`, `RpcTargets` (Flags) | `StateAuthority = 1`, `InputAuthority = 2`, `Proxies = 4`, `All = 7` |
| `RpcChannel` | `Reliable`, `Unreliable` |
| `RpcInfo` | `PlayerRef Source`, `Tick Tick`, `bool IsInvokeLocal` |
| `RpcStats` | `Sent`, `Received`, `Forwarded`, `Invoked`, `Denied`, `Dropped`, `Buffered` |

## Value types
| Type | Members |
|---|---|
| `PlayerRef` | `int RawValue`, `static None`, `IsNone`, `IsValid`, `==`, `!=` |
| `NetworkId` | `uint Raw`, `static None`, `IsValid` |
| `Tick` | `int Raw`, `static None`, `IsValid`, `Tick ± int`, `Tick − Tick` (int), comparisons, `static Max(a, b)` |
| `ObjectFlags` (Flags) | `None`, `DestroyWhenInputAuthorityLeaves`, `DestroyWhenStateAuthorityLeaves` |
| `NetVector2`, `NetVector3`, `NetQuaternion` | engine-independent; `ToUnity()` / `ToNet()` |

## Lobby types (Core)
| Type | Members |
|---|---|
| `LobbyClient` | `LoginGuestAsync(appKey, deviceId, displayName, ct)`, `SetSession(AuthSession)`, `CreateRoomAsync`, `JoinByCodeAsync(code, password, ct)`, `QuickJoinAsync`, `ListRoomsAsync`, `Session`, `IsLoggedIn`, `BaseUrl`, `RequestTimeout` |
| `CreateRoomOptions` | `Name`, `int? MaxPlayers`, `bool? IsVisible`, `bool? IsOpen`, `Password`, `Metadata` |
| `QuickJoinOptions` | `Filter`, `CreateIfNone` |
| `RoomListQuery` | `Offset` (0), `Limit` (20), `Filter` |
| `RoomListPage` | `Rooms`, `Total`, `Offset`, `Limit` |
| `RoomSummary` | `RoomId`, `Code`, `Name`, `PlayerCount`, `MaxPlayers`, `IsOpen`, `IsVisible`, `HasPassword`, `Metadata` |
| `JoinTicketInfo` | `Room`, `JoinTicket`, `ExpiresInSeconds`, `UdpHost`, `UdpPort` |
| `AuthSession` | `AccessToken`, `AccountId`, `DisplayName`, `ExpiresAtUtc` |
| `LobbyException` | `StatusCode` (0 = network), `ErrorCode` |
| `DeviceIdentity` | `NewDeviceId()` |

## Room and session types (Core)
| Type | Members |
|---|---|
| `RoomView` | `RoomId`, `Code`, `Name`, `MaxPlayers`, `IsOpen`, `IsVisible`, `HasPassword`, `Metadata`, `Host`, `LocalPlayer`, `IsHost`, `Epoch`, `Members`, `PlayerCount`, `TryGetMember` |
| `MemberInfo` | `Player`, `AccountId`, `DisplayName`, `LinkType Link` |
| `IRoomConnection` | `Control` (`IRoomControl`), `Links` (`IPeerLinks`), `Room`, `LocalPlayer`, `IsHost`, `Poll()`, `Leave()`, `Dispose()` |
| `IRoomControl` | `Room`, `Epoch`, `LastDisconnectCode`, `SetRoomProperties`, `Kick`, events `Joined`, `MemberJoined`, `MemberLeft`, `PropertiesChanged`, `HostMigrated`, `Closed` |
| `IPeerLinks` | `Settings`, `HostLink`, `Links`, `TryGetLink`, `Send`, `Broadcast`, `SimulatedDrops`, events `LinkChanged`, `Received` |
| `RoomConnection` | server-mode `IRoomConnection`: `Transport`, `Control`, `Links`, `Room`, `LocalPlayer`, `IsHost`, `Join(ticket)`, `Poll()`, `Dispose()` |
| `SteamRoomConnection` | Steam-mode `IRoomConnection`: `LobbyId`, `Start()`, `Invite`, `OpenInviteDialog`, `TryGetSteamId`, `TryGetPlayer`, `IsClosed`, `Settings` |
| `SteamLobbyClient` | `CreateRoomAsync`, `JoinLobbyAsync`, `JoinByCodeAsync`, `QuickJoinAsync`, `ListRoomsAsync`, `Abandon`, `Update()`, `RequestTimeout`, `Distance` |
| `ControlConnection` | `State`, `ServerRttMs`, `LastDisconnectCode`, events `MemberJoined`, `MemberLeft`, `PropertiesChanged`, `HostMigrated`, `ServerError`, `Disconnected` |
| `PeerLinkManager` | `HostLink`, `Links`, `Settings`, `TryGetLink`, `Send`, `Broadcast`, events `LinkChanged`, `Received` |
| `IPeerLink` | `Remote`, `Type`, `IsConnected`, `RttMs` |
| `NetworkSession` | `Settings`, `State`, `Tick`, `PredictedTick`, `IsResimulation`, `Stats`, `Prediction`, `Rpcs`, `TimeSync`, `Interpolation`, `Objects`, `Simulation`, `RpcHandler`, `AuthorityRequestFilter`, `SceneReadyTimeoutSeconds`, `IsMigrating`, `StopReason`, `Update()`, `Dispose()`, `Spawn/Despawn/SetAuthority`, `TryGetInput`, `RequestStateAuthority/ReleaseStateAuthority`, `LoadScene`, `ReportSceneLoaded`, events `Started`, `StateChanged`, `Stopped`, `TickSimulated`, `ClientJoined`, `ClientRejoined`, `SnapshotReceived`, `HostMigrationStarted`, `HostMigrationCompleted`, `SceneLoadRequested`, `SceneReady` |

Game code should only read stats or set advanced options (`AuthorityRequestFilter`) on `runner.Session`; `NetworkManager` owns these objects.

## Enums
| Enum | Values |
|---|---|
| `ShutdownReason` | `Requested`, `Disconnected`, `Kicked`, `ServerShutdown`, `MigrationFailed`, `Replaced` |
| `SessionStopReason` (Core) | `None`, `Disconnected`, `MigrationFailed`, `Disposed` |
| `DisconnectCode` | `None`, `InvalidRequest`, `ProtocolMismatch`, `InvalidTicket`, `RoomFull`, `RoomClosed`, `Kicked`, `Replaced`, `ServerShutdown`, `InvalidToken`, `LeftRoom` |
| `ServerErrorCode` | `None`, `NotHost`, `InvalidArgument`, `PlayerNotFound`, `RateLimited` |
| `LinkType` | `None`, `DirectInternal`, `DirectExternal`, `Relay` |
| `PredictionMode` | `Auto`, `Interpolated`, `Predicted` |
| `HttpBackend` | `Auto`, `UnityWebRequest`, `HttpClient` |
| `SessionState` | `WaitingForRoom`, `Linking`, `Handshaking`, `Running`, `Stopped` |
| `P2PLogLevel` | `Debug`, `Info`, `Warning`, `Error` |
| `Delivery` | `Unreliable`, `ReliableUnordered`, `Sequenced`, `ReliableOrdered`, `ReliableSequenced` |
| `LeaveReason` | `Left`, `Disconnected`, `Kicked` |
| `ConnectKind` | `Control`, `Peer` |

## Exceptions
| Exception | When |
|---|---|
| `LobbyException` | REST stage (`ErrorCode`, `StatusCode`) |
| `NetworkConnectException` | UDP stage: connect, link, handshake, timeout (`DisconnectCode Code`) |
| `ProtocolException` | `BitReader` read malformed/over-limit data |
| `InvalidOperationException` | host-only API on client, starting while a session runs, calling without a session, changing `Config` during a session |
| `ArgumentException` | unregistered prefab in `Spawn`; invalid `SessionSettings` |

## Logging
`P2PLog.MinLevel` (default `Info`; NetworkManager sets from config), `P2PLog.Sink` (`Action<P2PLogLevel, string>`; NetworkManager routes to Unity console), `P2PLog.Debug/Info/Warning/Error(string)`.

`BitWriter`/`BitReader` methods: [protocol-encoding.md](protocol-encoding.md#bitwriter-write-methods).
