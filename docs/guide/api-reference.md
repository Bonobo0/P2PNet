# API reference

[한국어](../ko/guide/api-reference.md)

A summary of the public types and members used from game code. All are in the `P2PNet` namespace. Usage is covered in the individual chapters.

## NetworkManager

`MonoBehaviour`. The session entry point. Execution order -1000.

### State

| Member | Description |
|---|---|
| `static NetworkManager Instance` | The first NetworkManager created |
| `NetworkConfig Config { get; set; }` | Configuration. Cannot be changed during a session |
| `NetworkPrefabRegistry Prefabs` | Prefab ID lookup and registration from code |
| `LobbyClient Lobby` | REST lobby client (Server mode) |
| `NetworkSession Session` | The Core session (statistics, advanced settings). null when there is no session |
| `IRoomConnection Connection` | The current room connection (common to both operating modes: `Room`, `Links`, `Control`). null when there is no session |
| `RoomConnection ServerConnection` | The Server mode room connection (server control connection, hole punching/relay links). null in Steam mode or when there is no session |
| `SteamRoomConnection SteamConnection` | The Steam mode room connection. null in Server mode or when there is no session |
| `bool IsSteamMode` | Whether the config is in Steam mode |
| `ISteamPlatform SteamPlatform { get; set; }` | The Steam feature implementation. The Facepunch.Steamworks adapter by default, null if absent |
| `SteamLobbyClient SteamLobby` | Steam lobby client (Steam mode) |
| `ulong SteamLobbyId` | The Steam lobby ID of the current room. 0 if none |
| `RoomView Room` | Current room information |
| `SessionState State` | `WaitingForRoom`, `Linking`, `Handshaking`, `Running`, `Stopped` |
| `bool IsStarting` | Joining (login, connection, handshake) |
| `bool IsRunning`, `IsHost`, `IsClient` | Session state and role |
| `PlayerRef LocalPlayer` | This peer's player |
| `IReadOnlyCollection<PlayerRef> Players` | Players for whom `OnPlayerJoined` was received |
| `Tick Tick` | The current simulation tick (the predicted tick on a client) |
| `bool Paused { get; set; }` | Stops this peer's ticks (simulation, physics, sending input/snapshots, interpolation). Not replicated, so every peer must change it together. Starts as false in every session |
| `float DeltaTime` | Tick interval (seconds) |
| `bool IsResimulation`, `IsForward` | Whether prediction reconciliation is in progress |
| `float LocalAlpha` | Progress between the current tick and the next (0..1) |
| `string DisplayName { get; set; }` | Guest display name |
| `string DeviceId { get; set; }` | Guest device ID (16 to 128 characters) |
| `IReadOnlyList<NetworkObject> SpawnedObjects` | Spawned objects (in NetworkId order) |
| `INetworkSceneManager SceneManager { get; set; }` | Scene loader |
| `bool IsSceneLoading`, `string CurrentScene` | Network scene state |

### Lobby and session

| Method | Description |
|---|---|
| `Task<AuthSession> LoginAsync(ct)` | Guest login (the room API does it automatically) |
| `Task<RoomListPage> ListRoomsAsync(RoomListQuery query = null, ct)` | Public room list |
| `Task CreateRoomAsync(CreateRoomOptions options = null, ct)` | Create a room and start the session as host |
| `Task JoinRoomAsync(string code, string password = null, ct)` | Join by code |
| `Task QuickJoinAsync(QuickJoinOptions options = null, ct)` | Quick join |
| `Task JoinRoomAsync(RoomSummary room, string password = null, ct)` | Join a room picked from the list (Server: code, Steam: lobby ID) |
| `Task StartAsync(JoinTicketInfo ticket, ct)` | Start a session with a ticket you obtained (does not log in). Server mode only |
| `Task JoinSteamLobbyAsync(ulong lobbyId, string password = null, ct)` | Steam mode: join by lobby ID (with the room password if it has one) |
| `Task<IReadOnlyList<RoomSummary>> ListSteamFriendRoomsAsync(ct)` | Steam mode: rooms your Steam friends are in (includes friends-only rooms) |
| `bool SetSteamLobbyType(SteamLobbyType type)` | Steam mode, host: change Public/Invisible/FriendsOnly/Private during play |
| `Task StartAsync(SteamRoomTicket ticket, ct)` | Steam mode: start a session with a ticket obtained from `SteamLobby` |
| `bool InviteSteamFriend(ulong steamId)`, `bool OpenSteamInviteDialog()` | Steam mode: invite a friend, the overlay invite dialog |
| `bool TryGetSteamId(PlayerRef player, out ulong steamId)` | Steam mode: a member's SteamID64 |
| `event Action<ulong> SteamJoinRequested` | Steam mode: the user accepted an invite (lobby ID) |
| `void Shutdown()` | Leave the room and clean up the session. Cancels a join in progress |
| `void SetRoomProperties(bool? isOpen = null, bool? isVisible = null, Dictionary<string,string> metadata = null)` | Host: change room properties |
| `void Kick(PlayerRef player)` | Host: kick |
| `string GetPlayerName(PlayerRef player)` | Display name |
| `void AddCallbacks(INetworkCallbacks)`, `RemoveCallbacks(...)` | Register callbacks |

### Objects and input

| Method | Description |
|---|---|
| `NetworkObject Spawn(NetworkObject prefab, PlayerRef inputAuthority = default, ObjectFlags flags = None, Action<NetworkManager, NetworkObject> onBeforeSpawned = null)` | Host: spawn at the prefab's position |
| `NetworkObject Spawn(NetworkObject prefab, Vector3 position, Quaternion rotation, PlayerRef inputAuthority = default, ObjectFlags flags = None, Action<...> onBeforeSpawned = null)` | Host: spawn at a given position |
| `void Despawn(NetworkObject obj)` | Host: despawn |
| `void SetAuthority(NetworkObject obj, PlayerRef inputAuthority, PlayerRef stateAuthority = default)` | Host: change authority (no stateAuthority = the host) |
| `bool TryGetObject(NetworkId id, out NetworkObject obj)` | Find by ID |
| `bool TryGetInput<T>(NetworkObject obj, out T input)` | The current tick's input of the object's Input Authority |
| `bool TryGetInput<T>(PlayerRef player, out T input)` | A player's input for the current tick |
| `void LoadScene(string sceneName)` | Host: change the network scene |

## NetworkObject

`MonoBehaviour`. The root of a network object.

| Member | Description |
|---|---|
| `PredictionMode PredictionMode { get; set; }` | `Auto`, `Interpolated`, `Predicted` |
| `bool PersistAcrossScenes { get; set; }` | Survives scene changes (must be set before spawning) |
| `NetworkId Id`, `uint PrefabId` | Identifiers |
| `NetworkManager Runner`, `bool IsSpawned` | Ownership |
| `PlayerRef InputAuthority`, `StateAuthority` | Authority (`StateAuthority` None = the current host) |
| `ObjectFlags Flags` | Spawn flags |
| `bool HasStateAuthority`, `HasInputAuthority`, `IsProxy` | This peer's role |
| `bool IsPredicted`, `IsSimulated` | Predicted / whether FixedUpdateNetwork runs |
| `Tick StateTick` | Tick of the last authoritative state (client) |
| `bool IsSceneObject` | An object placed in the scene |
| `IReadOnlyList<NetworkBehaviour> Behaviours` | Behaviour list (in hierarchy order) |
| `NetworkObjectEntry Entry` | The Core registry entry (advanced) |
| `void RequestStateAuthority()` | Client: request authority / host: take it back |
| `void ReleaseStateAuthority()` | Client: return authority |

## NetworkBehaviour

`abstract MonoBehaviour`. The base class for game logic.

| Member | Description |
|---|---|
| `NetworkObject Object`, `NetworkManager Runner`, `NetworkId Id`, `bool IsSpawned` | Ownership |
| `bool HasStateAuthority`, `HasInputAuthority`, `IsProxy` | This peer's role |
| `virtual void Spawned()` | Right after registration |
| `virtual void Despawned(NetworkManager runner)` | Right before removal |
| `virtual void AuthorityChanged()` | Authority/role changed |
| `virtual void FixedUpdateNetwork()` | Simulation tick |
| `virtual void Render()` | Every frame (LateUpdate) |
| `virtual bool ComparePrediction` | When false, excluded from the prediction check (true by default) |
| `virtual void WriteState(BitWriter)`, `ReadState(BitReader)` | Replicated state (default: `[Networked]` fields) |
| `bool GetInput<T>(out T input)` | The Input Authority's input for the current tick |

## Interfaces

| Interface | Members | Purpose |
|---|---|---|
| `INetworkCallbacks` | `OnSessionStarted`, `OnPlayerJoined`, `OnPlayerLeft`, `OnInput`, `OnHostMigrated`, `OnShutdown`, `OnSceneLoaded`, `OnSceneReady`, `OnConnectFailed` | Session callbacks. Inherit `NetworkCallbacks` (a MonoBehaviour) to override only what you need |
| `INetworkInput` | `Write(BitWriter)`, `Read(BitReader)` | Input struct (128 bytes or less) |
| `INetworkStruct` | `Write(BitWriter)`, `Read(BitReader)` | A user struct used as a `[Networked]` field / RPC argument |
| `IInterpolatedBehaviour` | `Interpolate(BitReader from, BitReader to, float alpha)` | Proxy interpolation |
| `INetworkTickHooks` | `BeforeTick()`, `AfterTick()` | Hooks before and after a tick (advanced, used by NetworkTransform) |
| `INetworkSceneManager` | `bool IsActive(string)`, `void Load(string, Action<Scene>)` | Scene loader |

`NetworkInputSink` (the argument of `OnInput`):

| Member | Description |
|---|---|
| `void Set<T>(T input)` | This tick's input. The last value is used. Throws when it exceeds 128 bytes |
| `Tick Tick` | The tick the input will be used for |
| `bool HasInput` | Whether `Set` was called this tick |

## Prefabs

| Type | Members |
|---|---|
| `NetworkPrefabTable` (ScriptableObject) | `bool AutoCollect`, `IReadOnlyList<Entry> Entries` (`Prefab`, `Id`, `Guid`) |
| `NetworkPrefabRegistry` | `Register(NetworkObject prefab, uint id)` (1..0x3FFFFFFF), `Unregister(uint id)`, `Clear()`, `AddTable(table)`, `TryGetPrefab(id, out prefab)`, `TryGetId(prefab, out id)`, `Count` |
| `NetworkPrefabId` (static) | `FromGuid(guid)`, `IsBaked(id)`, `IsSceneObject(id)`, `SceneObject(loadId, index)`, `MaxRuntimeId`, `MaxSceneObjects` |

ID ranges: baked IDs have the top bit (0x80000000) set, scene objects have the 0x40000000 bit, and code registration uses 1..0x3FFFFFFF.

## Built-in components

| Component | Public members |
|---|---|
| `NetworkTransform` | `Teleport(Vector3 localPosition, Quaternion localRotation)`, `Configure(position, rotation, scale, positionRange, positionPrecision)`, `SimulatedPosition`, `SimulatedRotation`, `SyncPosition`, `SyncRotation`, `SyncScale`, `PositionRange`, `PositionPrecision` |
| `NetworkRigidbody` | `Body`, `SimulatedVelocity`, `IsDriven` |
| `NetworkAnimator` | `SetTrigger(string name)`, `SetTrigger(int hash)`, `Animator` |
| `NetworkParticleSystem` | `Play()`, `Stop()`, `Emit(int count)`, `Seed`, `Particles` |
| `NetworkTextChat` | `Send(text)`, `Send(text, PlayerRef target)`, `SendText(text)`, `Mute`/`Unmute`/`IsMuted`, `History`, `ClearHistory()`, `Chat`, event `MessageReceived(TextChatMessage)`, UnityEvent `OnMessage(name, text)`. Fields `MaxTextBytes`, `BurstMessages`, `MessagesPerSecond`, `EchoLocal`, `MaxHistory`, `Manager` ([chapter 14](14-chat.md)) |
| `NetworkVoiceChat` | `PushToTalk`, `CodecOverride`, `IsTransmitting`, `IsCapturing`, `InputLevel`, `IsSpeaking(player)`, `GetSpeakerSource(player)`, `SetSpeakerAnchor(player, transform)`, `GetSpeakerAnchor(player)`, `SpeakerAnchorResolver`, `Mute`/`Unmute`/`IsMuted`, `Voice`, events `SpeakerAdded(PlayerRef, AudioSource)`, `SpeakerRemoved`. Fields `CaptureEnabled`, `MicrophoneDevice`, `TransmitMode`, `VoiceActivityThreshold`, `VoiceActivityHoldSeconds`, `InputGain`, `SelfMuted`, `SampleRate`, `SpeakerTemplate`, `JitterFrames`, `MaxFramesPerSecond`, `Spatial`, `Rolloff`, `MinDistance`, `MaxDistance`, `HearSpeakersWithoutAvatar`, `Manager` |

## Attributes and RPC types

| Type | Members |
|---|---|
| `[Networked]` | `float Min`, `float Max`, `float Precision`, `int MaxLength` |
| `[Rpc]` | Constructor `()` or `(RpcSources sources, RpcTargets targets)`, `RpcChannel Channel` (Reliable by default), `bool InvokeLocal` (true by default) |
| `RpcSources`, `RpcTargets` (Flags) | `StateAuthority = 1`, `InputAuthority = 2`, `Proxies = 4`, `All = 7` |
| `RpcChannel` | `Reliable`, `Unreliable` |
| `RpcInfo` | `PlayerRef Source`, `Tick Tick`, `bool IsInvokeLocal` |
| `RpcStats` | `Sent`, `Received`, `Forwarded`, `Invoked`, `Denied`, `Dropped`, `Buffered` |

## Value types

| Type | Members |
|---|---|
| `PlayerRef` | `int RawValue`, `static None`, `IsNone`, `IsValid`, `==`, `!=` |
| `NetworkId` | `uint Raw`, `static None`, `IsValid` |
| `Tick` | `int Raw`, `static None`, `IsValid`, `Tick + int`, `Tick - int`, `Tick - Tick` (int), comparison operators, `static Max(a, b)` |
| `ObjectFlags` (Flags) | `None`, `DestroyWhenInputAuthorityLeaves`, `DestroyWhenStateAuthorityLeaves` |
| `NetVector2`, `NetVector3`, `NetQuaternion` | Engine-independent math types. Convert to and from Unity types with `ToUnity()`/`ToNet()` |

## Lobby types (Core)

With the development external-network tunnel, set `NetworkConfig.ServerUrl` to the HTTPS address printed by the script and use `ForceRelay=true`. The server puts the Playit public address in `JoinTicketInfo.UdpHost/UdpPort`. For installation and running, see [external-network testing in Server operations](11-server-operations.md#development-external-network-testing-playit-udp--cloudflare-https).

| Type | Members |
|---|---|
| `LobbyClient` | `LoginGuestAsync(appKey, deviceId, displayName, ct)`, `SetSession(AuthSession)`, `CreateRoomAsync`, `JoinByCodeAsync(code, password, ct)`, `QuickJoinAsync`, `ListRoomsAsync`, `Session`, `IsLoggedIn`, `BaseUrl`, `RequestTimeout` |
| `CreateRoomOptions` | `Name`, `int? MaxPlayers`, `bool? IsVisible`, `bool? IsOpen`, `Password`, `Dictionary<string,string> Metadata` |
| `QuickJoinOptions` | `Dictionary<string,string> Filter`, `CreateRoomOptions CreateIfNone` |
| `RoomListQuery` | `int Offset` (0), `int Limit` (20), `Dictionary<string,string> Filter` |
| `RoomListPage` | `List<RoomSummary> Rooms`, `Total`, `Offset`, `Limit` |
| `RoomSummary` | `RoomId`, `Code`, `Name`, `PlayerCount`, `MaxPlayers`, `IsOpen`, `IsVisible`, `HasPassword`, `Metadata` |
| `JoinTicketInfo` | `RoomSummary Room`, `JoinTicket`, `ExpiresInSeconds`, `UdpHost`, `UdpPort` |
| `AuthSession` | `AccessToken`, `AccountId`, `DisplayName`, `DateTime ExpiresAtUtc` |
| `LobbyException` | `int StatusCode` (0 = network error), `string ErrorCode` |
| `DeviceIdentity` (static) | `NewDeviceId()`: 128-bit random value, 32 hex characters |
| `IHttpTransport` | `Task<HttpResponseData> SendAsync(HttpRequestData, ct)`. Implementations: `HttpClientTransport`, `UnityWebRequestHttpTransport` |

## Rooms and sessions (Core)

| Type | Main members |
|---|---|
| `RoomView` | `RoomId`, `Code`, `Name`, `MaxPlayers`, `IsOpen`, `IsVisible`, `HasPassword`, `Metadata`, `Host`, `LocalPlayer`, `IsHost`, `Epoch`, `Members`, `PlayerCount`, `TryGetMember(player, out member)` |
| `MemberInfo` | `Player`, `AccountId`, `DisplayName`, `LinkType Link` |
| `IRoomConnection` | `Control` (IRoomControl), `Links` (IPeerLinks), `Room`, `LocalPlayer`, `IsHost` |
| `IRoomControl` | `Room`, `Epoch`, `LastDisconnectCode`, `SetRoomProperties`, `Kick`, events `Joined`, `MemberJoined`, `MemberLeft`, `PropertiesChanged`, `HostMigrated`, `Closed` |
| `IPeerLinks` | `Settings` (LinkSettings), `HostLink`, `Links`, `TryGetLink(player, out link)`, `SimulatedDrops`, event `LinkChanged` |
| `RoomConnection` | The Server mode `IRoomConnection`. `Control` (ControlConnection), `Links` (PeerLinkManager), `Transport` |
| `SteamRoomConnection` | The Steam mode `IRoomConnection`. `LobbyId`, `Invite(steamId)`, `OpenInviteDialog()`, `SetLobbyType(type)`, `TryGetSteamId`, `TryGetPlayer`, `IsClosed` |
| `SteamLobbyClient` | `CreateRoomAsync`, `JoinLobbyAsync(lobbyId, password)`, `JoinByCodeAsync`, `QuickJoinAsync`, `ListRoomsAsync`, `ListFriendRoomsAsync`, `Abandon(ticket)`. The result is a `SteamRoomTicket` |
| `ISteamPlatform` | The Steam features P2PNet uses (account, friends, lobbies, P2P messages). Implementation: `FacepunchSteamPlatform` (the `P2PNet.Steam` assembly) |
| `TextChat` | Core text chat on an `IRoomConnection`: `Send(text)`, `Send(text, target)`, `Mute`/`Unmute`/`IsMuted`, `DroppedCount`, events `MessageReceived`, `MessageDropped`, static `Sanitize(text, maxBytes)`. Settings `TextChatSettings` |
| `VoiceChat` | Core voice chat: `SendFrame(ReadOnlySpan<short>)`, `Codec`, `RegisterCodec`, `Mute`/`Unmute`, `IsSpeaking`, `TryGetStream`, `Speakers`, counters, events `SpeakerAdded(PlayerRef, VoiceStream)`, `SpeakerRemoved`, `FrameDropped`. Settings `VoiceChatSettings` |
| `VoiceStream` | Per-speaker jitter buffer: `Read(Span<float>, outputRate)`, `IsPlaying`, `BufferedFrames`, `LateFrames`, `Underruns` |
| `IVoiceCodec` | `Id`, `SampleRate`, `FrameSamples`, `MaxEncodedBytes`, `CreateEncoder()`, `CreateDecoder()`. Built-in: `ImaAdpcmCodec(sampleRate, frameMs)` |
| `ControlConnection` | `State`, `ServerRttMs`, `LastDisconnectCode`, events `MemberJoined`, `MemberLeft`, `PropertiesChanged`, `HostMigrated`, `ServerError`, `Disconnected` |
| `PeerLinkManager` | `HostLink`, `Links`, `TryGetLink(player, out link)`, event `LinkChanged` |
| `IPeerLink` | `Remote`, `LinkType Type`, `IsConnected`, `RttMs` |
| `NetworkSession` | `Settings`, `Stats`, `Prediction`, `Rpcs`, `TimeSync`, `Interpolation`, `AuthorityRequestFilter`, `SceneReadyTimeoutSeconds`, `IsMigrating`, events `HostMigrationStarted`, `HostMigrationCompleted`, `ClientJoined`, `ClientRejoined` |

`NetworkSession` and the room connection are created and managed by `NetworkManager`. Game code should use them only to read statistics or for advanced settings such as `AuthorityRequestFilter`. Using Core alone without Unity (bots, headless tools) is covered in [Developer guide: Code structure](../dev/02-codebase.md#using-core-alone).

## Enums

| Enum | Values |
|---|---|
| `ShutdownReason` | `Requested`, `Disconnected`, `Kicked`, `ServerShutdown`, `MigrationFailed`, `Replaced` |
| `DisconnectCode` | `None`, `InvalidRequest`, `ProtocolMismatch`, `InvalidTicket`, `RoomFull`, `RoomClosed`, `Kicked`, `Replaced`, `ServerShutdown`, `InvalidToken`, `LeftRoom` |
| `LinkType` | `None`, `DirectInternal`, `DirectExternal`, `Relay`, `Steam` |
| `NetworkMode` | `Server`, `Steam` |
| `SteamLobbyType` | `Private`, `FriendsOnly`, `Public`, `Invisible` |
| `SteamLobbyDistance` | `Close`, `Default`, `Far`, `Worldwide` |
| `PredictionMode` | `Auto`, `Interpolated`, `Predicted` |
| `HttpBackend` | `Auto`, `UnityWebRequest`, `HttpClient` |
| `SessionState` | `WaitingForRoom`, `Linking`, `Handshaking`, `Running`, `Stopped` |
| `P2PLogLevel` | `Debug`, `Info`, `Warning`, `Error` |
| `Delivery` | `Unreliable`, `ReliableUnordered`, `Sequenced`, `ReliableOrdered`, `ReliableSequenced` |

## Exceptions

| Exception | When |
|---|---|
| `LobbyException` | Failure in the REST stage (login, room requests). `ErrorCode`, `StatusCode` |
| `NetworkConnectException` | Failure in the UDP stage (connection, link, handshake, timeout). `DisconnectCode Code` |
| `ProtocolException` | `BitReader` read invalid data (not enough data, limit exceeded) |
| `InvalidOperationException` | A host-only API called on a client, starting again during a session, a call without a session |

## BitWriter / BitReader

They write and read state, input and RPC arguments bit by bit. LSB-first and not thread-safe. Pair each `ReadXxx` with the `WriteXxx` using the same arguments.

| Write | Size / description |
|---|---|
| `WriteBool(bool)` | 1 bit |
| `WriteByte(byte)` | 8 bits |
| `WriteUInt16`, `WriteInt16`, `WriteUInt32`, `WriteInt32`, `WriteUInt64`, `WriteInt64` | Fixed size |
| `WriteFloat(float)`, `WriteDouble(double)` | 32/64 bits |
| `WriteVarUInt(ulong)`, `WriteVarInt(long)` | Variable length (smaller values take less space); signed values use zigzag |
| `WriteRangedInt(int value, int min, int max)` | Writes only the bits the range needs (values outside are clamped) |
| `WriteBits(ulong value, int bits)` | Arbitrary bit count (64 at most) |
| `WriteQuantizedFloat(float value, float min, float max, float precision)` | Quantized float |
| `WriteVector2`, `WriteVector3` | 2/3 floats (`NetVector*` or Unity types) |
| `WriteQuantizedVector3(value, min, max, precision)` | Quantized per axis |
| `WriteQuaternion(value, int bitsPerComponent = 10)` | smallest-three (32 bits by default) |
| `WriteString(string, int maxBytes = 256)` | UTF-8 with a length prefix. null allowed |
| `WriteBytes(ReadOnlySpan<byte>)` | Raw bytes |
| `WriteBytesWithLength(ReadOnlySpan<byte>, int maxLength)` | Length prefix + bytes |
| `WritePlayerRef(PlayerRef)` | varuint |
| `AlignToByte()` | Advance to the next byte boundary |

Reads are the `ReadXxx` of the same name. Unity types have `Unity` in the name, as in `ReadUnityVector3()`, `ReadUnityVector2()`, `ReadQuantizedUnityVector3(min, max, precision)` and `ReadUnityQuaternion()`. In addition:

- `ReadVarUIntBounded(int max)`, `ReadVarUInt32()`: reads with a range check
- `ReadBytesWithLength(int maxLength)`, `ReadBytes(Span<byte>)`, `SkipBytes(int)`
- `RemainingBits`, `RemainingBytes`

Reading invalid data throws `ProtocolException`. Do not trust received data, and pass small `maxBytes`/`maxLength` values.

To reduce allocations, rent with `BitWriter.Rent()` and give it back with `BitWriter.Return(writer)`.

## Logging

| Member | Description |
|---|---|
| `P2PLog.MinLevel` | Minimum log level (`Info` by default). NetworkManager sets it from `LogLevel` in the config |
| `P2PLog.Sink` | `Action<P2PLogLevel, string>`. NetworkManager sends it to the Unity console |
| `P2PLog.Debug/Info/Warning/Error(string)` | Write a log entry |
