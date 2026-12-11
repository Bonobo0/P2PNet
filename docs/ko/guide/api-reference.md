# API 레퍼런스

[English](../../guide/api-reference.md)

게임 코드에서 쓰는 공개 타입과 멤버를 요약합니다. 모두 `P2PNet` 네임스페이스입니다. 사용법은 각 장에 있습니다.

## NetworkManager

`MonoBehaviour`. 세션 진입점입니다. 실행 순서 -1000.

### 상태

| 멤버 | 설명 |
|---|---|
| `static NetworkManager Instance` | 처음 만들어진 NetworkManager |
| `NetworkConfig Config { get; set; }` | 설정. 세션 중에는 바꿀 수 없음 |
| `NetworkPrefabRegistry Prefabs` | 프리팹 ID 조회와 코드 등록 |
| `LobbyClient Lobby` | REST 로비 클라이언트 (Server 모드) |
| `NetworkSession Session` | Core 세션(통계, 고급 설정). 세션이 없으면 null |
| `IRoomConnection Connection` | 현재 룸 연결(운영 모드 공통: `Room`, `Links`, `Control`). 세션이 없으면 null |
| `RoomConnection ServerConnection` | Server 모드의 룸 연결(서버 제어 연결, 홀펀칭/Relay 링크). Steam 모드이거나 세션이 없으면 null |
| `SteamRoomConnection SteamConnection` | Steam 모드의 룸 연결. Server 모드이거나 세션이 없으면 null |
| `bool IsSteamMode` | 설정이 Steam 모드인지 |
| `ISteamPlatform SteamPlatform { get; set; }` | Steam 기능 구현. 기본은 Facepunch.Steamworks 어댑터, 없으면 null |
| `SteamLobbyClient SteamLobby` | Steam 로비 클라이언트 (Steam 모드) |
| `ulong SteamLobbyId` | 현재 룸의 Steam 로비 ID. 없으면 0 |
| `RoomView Room` | 현재 룸 정보 |
| `SessionState State` | `WaitingForRoom`, `Linking`, `Handshaking`, `Running`, `Stopped` |
| `bool IsStarting` | 참가 중(로그인, 연결, 핸드셰이크) |
| `bool IsRunning`, `IsHost`, `IsClient` | 세션 상태와 역할 |
| `PlayerRef LocalPlayer` | 이 피어의 플레이어 |
| `IReadOnlyCollection<PlayerRef> Players` | `OnPlayerJoined`를 받은 플레이어 |
| `Tick Tick` | 현재 시뮬레이션 Tick(클라이언트는 예측 Tick) |
| `bool Paused { get; set; }` | 이 피어의 Tick 진행을 멈춤(시뮬레이션, 물리, 입력/스냅샷 전송, 보간). 복제되지 않으므로 모든 피어가 같이 바꿔야 함. 세션마다 false로 시작 |
| `float DeltaTime` | Tick 간격(초) |
| `bool IsResimulation`, `IsForward` | 예측 보정 중인지 |
| `float LocalAlpha` | 현재 Tick과 다음 Tick 사이 진행률(0..1) |
| `string DisplayName { get; set; }` | 게스트 표시 이름 |
| `string DeviceId { get; set; }` | 게스트 기기 ID(16~128자) |
| `IReadOnlyList<NetworkObject> SpawnedObjects` | 스폰된 오브젝트(NetworkId 순) |
| `INetworkSceneManager SceneManager { get; set; }` | 씬 로더 |
| `bool IsSceneLoading`, `string CurrentScene` | 네트워크 씬 상태 |

### 로비와 세션

| 메서드 | 설명 |
|---|---|
| `Task<AuthSession> LoginAsync(ct)` | 게스트 로그인(룸 API는 자동으로 함) |
| `Task<RoomListPage> ListRoomsAsync(RoomListQuery query = null, ct)` | 공개 룸 목록 |
| `Task CreateRoomAsync(CreateRoomOptions options = null, ct)` | 룸 생성, 호스트로 세션 시작 |
| `Task JoinRoomAsync(string code, string password = null, ct)` | 코드로 참가 |
| `Task QuickJoinAsync(QuickJoinOptions options = null, ct)` | 빠른 참가 |
| `Task JoinRoomAsync(RoomSummary room, string password = null, ct)` | 목록에서 고른 룸에 참가(Server: 코드, Steam: 로비 ID) |
| `Task StartAsync(JoinTicketInfo ticket, ct)` | 받은 티켓으로 세션 시작(로그인하지 않음). Server 모드 전용 |
| `Task JoinSteamLobbyAsync(ulong lobbyId, string password = null, ct)` | Steam 모드: 로비 ID로 참가(비밀번호 룸이면 비밀번호와 함께) |
| `Task<IReadOnlyList<RoomSummary>> ListSteamFriendRoomsAsync(ct)` | Steam 모드: Steam 친구가 있는 룸(친구 전용 룸 포함) |
| `bool SetSteamLobbyType(SteamLobbyType type)` | Steam 모드, 호스트: 플레이 중에 Public/Invisible/FriendsOnly/Private 바꾸기 |
| `Task StartAsync(SteamRoomTicket ticket, ct)` | Steam 모드: `SteamLobby`로 받은 티켓으로 세션 시작 |
| `bool InviteSteamFriend(ulong steamId)`, `bool OpenSteamInviteDialog()` | Steam 모드: 친구 초대, 오버레이 초대 창 |
| `bool TryGetSteamId(PlayerRef player, out ulong steamId)` | Steam 모드: 멤버의 SteamID64 |
| `event Action<ulong> SteamJoinRequested` | Steam 모드: 사용자가 초대를 수락함(로비 ID) |
| `void Shutdown()` | 룸을 떠나고 세션 정리. 참가 중이면 취소 |
| `void SetRoomProperties(bool? isOpen = null, bool? isVisible = null, Dictionary<string,string> metadata = null)` | 호스트: 룸 속성 변경 |
| `void Kick(PlayerRef player)` | 호스트: 강퇴 |
| `string GetPlayerName(PlayerRef player)` | 표시 이름 |
| `void AddCallbacks(INetworkCallbacks)`, `RemoveCallbacks(...)` | 콜백 등록 |

### 오브젝트와 입력

| 메서드 | 설명 |
|---|---|
| `NetworkObject Spawn(NetworkObject prefab, PlayerRef inputAuthority = default, ObjectFlags flags = None, Action<NetworkManager, NetworkObject> onBeforeSpawned = null)` | 호스트: 프리팹 위치로 스폰 |
| `NetworkObject Spawn(NetworkObject prefab, Vector3 position, Quaternion rotation, PlayerRef inputAuthority = default, ObjectFlags flags = None, Action<...> onBeforeSpawned = null)` | 호스트: 위치를 정해 스폰 |
| `void Despawn(NetworkObject obj)` | 호스트: 제거 |
| `void SetAuthority(NetworkObject obj, PlayerRef inputAuthority, PlayerRef stateAuthority = default)` | 호스트: 권한 변경(stateAuthority 없음 = 호스트) |
| `bool TryGetObject(NetworkId id, out NetworkObject obj)` | ID로 찾기 |
| `bool TryGetInput<T>(NetworkObject obj, out T input)` | 오브젝트 Input Authority의 현재 Tick 입력 |
| `bool TryGetInput<T>(PlayerRef player, out T input)` | 플레이어의 현재 Tick 입력 |
| `void LoadScene(string sceneName)` | 호스트: 네트워크 씬 전환 |

## NetworkObject

`MonoBehaviour`. 네트워크 오브젝트의 루트.

| 멤버 | 설명 |
|---|---|
| `PredictionMode PredictionMode { get; set; }` | `Auto`, `Interpolated`, `Predicted` |
| `bool PersistAcrossScenes { get; set; }` | 씬 전환 뒤에도 남음(스폰 전에 정해야 함) |
| `NetworkId Id`, `uint PrefabId` | 식별자 |
| `NetworkManager Runner`, `bool IsSpawned` | 소속 |
| `PlayerRef InputAuthority`, `StateAuthority` | 권한(`StateAuthority` None = 현재 호스트) |
| `ObjectFlags Flags` | 스폰 플래그 |
| `bool HasStateAuthority`, `HasInputAuthority`, `IsProxy` | 이 피어의 역할 |
| `bool IsPredicted`, `IsSimulated` | 예측 / FixedUpdateNetwork 실행 여부 |
| `Tick StateTick` | 마지막 권위 상태 Tick(클라이언트) |
| `bool IsSceneObject` | 씬에 배치된 오브젝트 |
| `IReadOnlyList<NetworkBehaviour> Behaviours` | behaviour 목록(계층 순) |
| `NetworkObjectEntry Entry` | Core 레지스트리 항목(고급) |
| `void RequestStateAuthority()` | 클라이언트: 권한 요청 / 호스트: 회수 |
| `void ReleaseStateAuthority()` | 클라이언트: 권한 반환 |

## NetworkBehaviour

`abstract MonoBehaviour`. 게임 로직의 기반 클래스.

| 멤버 | 설명 |
|---|---|
| `NetworkObject Object`, `NetworkManager Runner`, `NetworkId Id`, `bool IsSpawned` | 소속 |
| `bool HasStateAuthority`, `HasInputAuthority`, `IsProxy` | 이 피어의 역할 |
| `virtual void Spawned()` | 등록 직후 |
| `virtual void Despawned(NetworkManager runner)` | 제거 직전 |
| `virtual void AuthorityChanged()` | 권한/역할 변경 |
| `virtual void FixedUpdateNetwork()` | 시뮬레이션 Tick |
| `virtual void Render()` | 프레임마다(LateUpdate) |
| `virtual bool ComparePrediction` | false면 예측 판정에서 제외(기본 true) |
| `virtual void WriteState(BitWriter)`, `ReadState(BitReader)` | 복제 상태(기본: `[Networked]` 필드) |
| `bool GetInput<T>(out T input)` | Input Authority의 현재 Tick 입력 |

## 인터페이스

| 인터페이스 | 멤버 | 용도 |
|---|---|---|
| `INetworkCallbacks` | `OnSessionStarted`, `OnPlayerJoined`, `OnPlayerLeft`, `OnInput`, `OnHostMigrated`, `OnShutdown`, `OnSceneLoaded`, `OnSceneReady`, `OnConnectFailed` | 세션 콜백. `NetworkCallbacks`(MonoBehaviour)를 상속하면 필요한 것만 override |
| `INetworkInput` | `Write(BitWriter)`, `Read(BitReader)` | 입력 struct (128바이트 이하) |
| `INetworkStruct` | `Write(BitWriter)`, `Read(BitReader)` | `[Networked]` 필드/RPC 인자로 쓰는 사용자 struct |
| `IInterpolatedBehaviour` | `Interpolate(BitReader from, BitReader to, float alpha)` | 프록시 보간 |
| `INetworkTickHooks` | `BeforeTick()`, `AfterTick()` | Tick 앞뒤 훅(고급, NetworkTransform이 사용) |
| `INetworkSceneManager` | `bool IsActive(string)`, `void Load(string, Action<Scene>)` | 씬 로더 |

`NetworkInputSink` (`OnInput`의 인자):

| 멤버 | 설명 |
|---|---|
| `void Set<T>(T input)` | 이번 Tick 입력. 마지막 값이 쓰임. 128바이트 초과 시 예외 |
| `Tick Tick` | 입력이 쓰일 Tick |
| `bool HasInput` | 이번 Tick에 `Set`을 불렀는지 |

## 프리팹

| 타입 | 멤버 |
|---|---|
| `NetworkPrefabTable` (ScriptableObject) | `bool AutoCollect`, `IReadOnlyList<Entry> Entries` (`Prefab`, `Id`, `Guid`) |
| `NetworkPrefabRegistry` | `Register(NetworkObject prefab, uint id)` (1..0x3FFFFFFF), `Unregister(uint id)`, `Clear()`, `AddTable(table)`, `TryGetPrefab(id, out prefab)`, `TryGetId(prefab, out id)`, `Count` |
| `NetworkPrefabId` (static) | `FromGuid(guid)`, `IsBaked(id)`, `IsSceneObject(id)`, `SceneObject(loadId, index)`, `MaxRuntimeId`, `MaxSceneObjects` |

ID 범위: 구운 ID는 최상위 비트(0x80000000)가 켜져 있고, 씬 오브젝트는 0x40000000 비트, 코드 등록은 1..0x3FFFFFFF입니다.

## 내장 컴포넌트

| 컴포넌트 | 공개 멤버 |
|---|---|
| `NetworkTransform` | `Teleport(Vector3 localPosition, Quaternion localRotation)`, `Configure(position, rotation, scale, positionRange, positionPrecision)`, `SimulatedPosition`, `SimulatedRotation`, `SyncPosition`, `SyncRotation`, `SyncScale`, `PositionRange`, `PositionPrecision` |
| `NetworkRigidbody` | `Body`, `SimulatedVelocity`, `IsDriven` |
| `NetworkAnimator` | `SetTrigger(string name)`, `SetTrigger(int hash)`, `Animator` |
| `NetworkParticleSystem` | `Play()`, `Stop()`, `Emit(int count)`, `Seed`, `Particles` |
| `NetworkTextChat` | `Send(text)`, `Send(text, PlayerRef target)`, `SendText(text)`, `Mute`/`Unmute`/`IsMuted`, `History`, `ClearHistory()`, `Chat`, 이벤트 `MessageReceived(TextChatMessage)`, UnityEvent `OnMessage(이름, 텍스트)`. 필드 `MaxTextBytes`, `BurstMessages`, `MessagesPerSecond`, `EchoLocal`, `MaxHistory`, `Manager` ([14장](14-chat.md)) |
| `NetworkVoiceChat` | `PushToTalk`, `CodecOverride`, `IsTransmitting`, `IsCapturing`, `InputLevel`, `IsSpeaking(player)`, `GetSpeakerSource(player)`, `SetSpeakerAnchor(player, transform)`, `GetSpeakerAnchor(player)`, `SpeakerAnchorResolver`, `Mute`/`Unmute`/`IsMuted`, `Voice`, 이벤트 `SpeakerAdded(PlayerRef, AudioSource)`, `SpeakerRemoved`. 필드 `CaptureEnabled`, `MicrophoneDevice`, `TransmitMode`, `VoiceActivityThreshold`, `VoiceActivityHoldSeconds`, `InputGain`, `SelfMuted`, `SampleRate`, `SpeakerTemplate`, `JitterFrames`, `MaxFramesPerSecond`, `Spatial`, `Rolloff`, `MinDistance`, `MaxDistance`, `HearSpeakersWithoutAvatar`, `Manager` |

## 속성과 RPC 타입

| 타입 | 멤버 |
|---|---|
| `[Networked]` | `float Min`, `float Max`, `float Precision`, `int MaxLength` |
| `[Rpc]` | 생성자 `()` 또는 `(RpcSources sources, RpcTargets targets)`, `RpcChannel Channel`(기본 Reliable), `bool InvokeLocal`(기본 true) |
| `RpcSources`, `RpcTargets` (Flags) | `StateAuthority = 1`, `InputAuthority = 2`, `Proxies = 4`, `All = 7` |
| `RpcChannel` | `Reliable`, `Unreliable` |
| `RpcInfo` | `PlayerRef Source`, `Tick Tick`, `bool IsInvokeLocal` |
| `RpcStats` | `Sent`, `Received`, `Forwarded`, `Invoked`, `Denied`, `Dropped`, `Buffered` |

## 값 타입

| 타입 | 멤버 |
|---|---|
| `PlayerRef` | `int RawValue`, `static None`, `IsNone`, `IsValid`, `==`, `!=` |
| `NetworkId` | `uint Raw`, `static None`, `IsValid` |
| `Tick` | `int Raw`, `static None`, `IsValid`, `Tick + int`, `Tick - int`, `Tick - Tick`(int), 비교 연산자, `static Max(a, b)` |
| `ObjectFlags` (Flags) | `None`, `DestroyWhenInputAuthorityLeaves`, `DestroyWhenStateAuthorityLeaves` |
| `NetVector2`, `NetVector3`, `NetQuaternion` | 엔진 독립 수학 타입. Unity 타입과는 `ToUnity()`/`ToNet()`으로 변환 |

## 로비 타입 (Core)

개발용 외부망 터널에서는 `NetworkConfig.ServerUrl`에 스크립트가 출력한 HTTPS 주소를 지정하고 `ForceRelay=true`를 사용합니다. `JoinTicketInfo.UdpHost/UdpPort`에는 서버가 Playit 공인 주소를 넣습니다. 설치와 실행은 [서버 운영의 외부망 테스트](11-server-operations.md#개발용-외부망-테스트-playit-udp--cloudflare-https)를 참고하세요.

| 타입 | 멤버 |
|---|---|
| `LobbyClient` | `LoginGuestAsync(appKey, deviceId, displayName, ct)`, `SetSession(AuthSession)`, `CreateRoomAsync`, `JoinByCodeAsync(code, password, ct)`, `QuickJoinAsync`, `ListRoomsAsync`, `Session`, `IsLoggedIn`, `BaseUrl`, `RequestTimeout` |
| `CreateRoomOptions` | `Name`, `int? MaxPlayers`, `bool? IsVisible`, `bool? IsOpen`, `Password`, `Dictionary<string,string> Metadata` |
| `QuickJoinOptions` | `Dictionary<string,string> Filter`, `CreateRoomOptions CreateIfNone` |
| `RoomListQuery` | `int Offset`(0), `int Limit`(20), `Dictionary<string,string> Filter` |
| `RoomListPage` | `List<RoomSummary> Rooms`, `Total`, `Offset`, `Limit` |
| `RoomSummary` | `RoomId`, `Code`, `Name`, `PlayerCount`, `MaxPlayers`, `IsOpen`, `IsVisible`, `HasPassword`, `Metadata` |
| `JoinTicketInfo` | `RoomSummary Room`, `JoinTicket`, `ExpiresInSeconds`, `UdpHost`, `UdpPort` |
| `AuthSession` | `AccessToken`, `AccountId`, `DisplayName`, `DateTime ExpiresAtUtc` |
| `LobbyException` | `int StatusCode`(0 = 네트워크 오류), `string ErrorCode` |
| `DeviceIdentity` (static) | `NewDeviceId()`: 128비트 랜덤 hex 32자 |
| `IHttpTransport` | `Task<HttpResponseData> SendAsync(HttpRequestData, ct)`. 구현: `HttpClientTransport`, `UnityWebRequestHttpTransport` |

## 룸과 세션 (Core)

| 타입 | 주요 멤버 |
|---|---|
| `RoomView` | `RoomId`, `Code`, `Name`, `MaxPlayers`, `IsOpen`, `IsVisible`, `HasPassword`, `Metadata`, `Host`, `LocalPlayer`, `IsHost`, `Epoch`, `Members`, `PlayerCount`, `TryGetMember(player, out member)` |
| `MemberInfo` | `Player`, `AccountId`, `DisplayName`, `LinkType Link` |
| `IRoomConnection` | `Control`(IRoomControl), `Links`(IPeerLinks), `Room`, `LocalPlayer`, `IsHost` |
| `IRoomControl` | `Room`, `Epoch`, `LastDisconnectCode`, `SetRoomProperties`, `Kick`, 이벤트 `Joined`, `MemberJoined`, `MemberLeft`, `PropertiesChanged`, `HostMigrated`, `Closed` |
| `IPeerLinks` | `Settings`(LinkSettings), `HostLink`, `Links`, `TryGetLink(player, out link)`, `SimulatedDrops`, 이벤트 `LinkChanged` |
| `RoomConnection` | Server 모드의 `IRoomConnection`. `Control`(ControlConnection), `Links`(PeerLinkManager), `Transport` |
| `SteamRoomConnection` | Steam 모드의 `IRoomConnection`. `LobbyId`, `Invite(steamId)`, `OpenInviteDialog()`, `SetLobbyType(type)`, `TryGetSteamId`, `TryGetPlayer`, `IsClosed` |
| `SteamLobbyClient` | `CreateRoomAsync`, `JoinLobbyAsync(lobbyId, password)`, `JoinByCodeAsync`, `QuickJoinAsync`, `ListRoomsAsync`, `ListFriendRoomsAsync`, `Abandon(ticket)`. 결과는 `SteamRoomTicket` |
| `ISteamPlatform` | P2PNet이 쓰는 Steam 기능(계정, 친구, 로비, P2P 메시지). 구현: `FacepunchSteamPlatform`(`P2PNet.Steam` 어셈블리) |
| `TextChat` | `IRoomConnection` 위의 Core 텍스트 채팅: `Send(text)`, `Send(text, target)`, `Mute`/`Unmute`/`IsMuted`, `DroppedCount`, 이벤트 `MessageReceived`, `MessageDropped`, static `Sanitize(text, maxBytes)`. 설정 `TextChatSettings` |
| `VoiceChat` | Core 음성 채팅: `SendFrame(ReadOnlySpan<short>)`, `Codec`, `RegisterCodec`, `Mute`/`Unmute`, `IsSpeaking`, `TryGetStream`, `Speakers`, 카운터, 이벤트 `SpeakerAdded(PlayerRef, VoiceStream)`, `SpeakerRemoved`, `FrameDropped`. 설정 `VoiceChatSettings` |
| `VoiceStream` | 말하는 사람별 지터 버퍼: `Read(Span<float>, outputRate)`, `IsPlaying`, `BufferedFrames`, `LateFrames`, `Underruns` |
| `IVoiceCodec` | `Id`, `SampleRate`, `FrameSamples`, `MaxEncodedBytes`, `CreateEncoder()`, `CreateDecoder()`. 내장: `ImaAdpcmCodec(sampleRate, frameMs)` |
| `ControlConnection` | `State`, `ServerRttMs`, `LastDisconnectCode`, 이벤트 `MemberJoined`, `MemberLeft`, `PropertiesChanged`, `HostMigrated`, `ServerError`, `Disconnected` |
| `PeerLinkManager` | `HostLink`, `Links`, `TryGetLink(player, out link)`, 이벤트 `LinkChanged` |
| `IPeerLink` | `Remote`, `LinkType Type`, `IsConnected`, `RttMs` |
| `NetworkSession` | `Settings`, `Stats`, `Prediction`, `Rpcs`, `TimeSync`, `Interpolation`, `AuthorityRequestFilter`, `SceneReadyTimeoutSeconds`, `IsMigrating`, 이벤트 `HostMigrationStarted`, `HostMigrationCompleted`, `ClientJoined`, `ClientRejoined` |

`NetworkSession`과 룸 연결은 `NetworkManager`가 만들고 관리합니다. 게임 코드는 통계를 읽거나 `AuthorityRequestFilter` 같은 고급 설정에만 쓰세요. Unity 없이 Core만 쓰는 방법(봇, 헤드리스 도구)은 [개발자 가이드: 코드 구조](../dev/02-codebase.md#core만-쓰기)에 있습니다.

## 열거형

| 열거형 | 값 |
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

## 예외

| 예외 | 언제 |
|---|---|
| `LobbyException` | REST 단계 실패(로그인, 룸 요청). `ErrorCode`, `StatusCode` |
| `NetworkConnectException` | UDP 단계 실패(연결, 링크, 핸드셰이크, 시간 초과). `DisconnectCode Code` |
| `ProtocolException` | `BitReader`가 잘못된 데이터를 읽음(데이터 부족, 상한 초과) |
| `InvalidOperationException` | 호스트 전용 API를 클라이언트에서 호출, 세션 중 다시 시작, 세션 없이 호출 |

## BitWriter / BitReader

상태, 입력, RPC 인자를 비트 단위로 쓰고 읽습니다. LSB-first이고 스레드 안전하지 않습니다. `ReadXxx`는 `WriteXxx`와 같은 인자로 짝을 맞춰 씁니다.

| 쓰기 | 크기 / 설명 |
|---|---|
| `WriteBool(bool)` | 1비트 |
| `WriteByte(byte)` | 8비트 |
| `WriteUInt16`, `WriteInt16`, `WriteUInt32`, `WriteInt32`, `WriteUInt64`, `WriteInt64` | 고정 크기 |
| `WriteFloat(float)`, `WriteDouble(double)` | 32/64비트 |
| `WriteVarUInt(ulong)`, `WriteVarInt(long)` | 가변 길이(작은 값일수록 작음), 부호 있는 값은 zigzag |
| `WriteRangedInt(int value, int min, int max)` | 범위에 필요한 비트만 씀(범위 밖은 잘림) |
| `WriteBits(ulong value, int bits)` | 임의 비트 수(최대 64) |
| `WriteQuantizedFloat(float value, float min, float max, float precision)` | 양자화 float |
| `WriteVector2`, `WriteVector3` | float 2/3개 (`NetVector*` 또는 Unity 타입) |
| `WriteQuantizedVector3(value, min, max, precision)` | 축마다 양자화 |
| `WriteQuaternion(value, int bitsPerComponent = 10)` | smallest-three (기본 32비트) |
| `WriteString(string, int maxBytes = 256)` | UTF-8, 길이 접두사. null 가능 |
| `WriteBytes(ReadOnlySpan<byte>)` | 원본 바이트 |
| `WriteBytesWithLength(ReadOnlySpan<byte>, int maxLength)` | 길이 접두사 + 바이트 |
| `WritePlayerRef(PlayerRef)` | varuint |
| `AlignToByte()` | 다음 바이트 경계로 |

읽기는 같은 이름의 `ReadXxx`입니다. Unity 타입은 `ReadUnityVector3()`, `ReadUnityVector2()`, `ReadQuantizedUnityVector3(min, max, precision)`, `ReadUnityQuaternion()`처럼 `Unity`가 붙습니다. 그 밖에:

- `ReadVarUIntBounded(int max)`, `ReadVarUInt32()`: 범위 검사가 있는 읽기
- `ReadBytesWithLength(int maxLength)`, `ReadBytes(Span<byte>)`, `SkipBytes(int)`
- `RemainingBits`, `RemainingBytes`

잘못된 데이터를 읽으면 `ProtocolException`을 던집니다. 받은 데이터는 믿지 말고 `maxBytes`/`maxLength`를 작게 주세요.

할당을 줄이려면 `BitWriter.Rent()`로 빌리고 `BitWriter.Return(writer)`로 돌려줍니다.

## 로그

| 멤버 | 설명 |
|---|---|
| `P2PLog.MinLevel` | 최소 로그 수준(기본 `Info`). NetworkManager는 설정의 `LogLevel`로 맞춤 |
| `P2PLog.Sink` | `Action<P2PLogLevel, string>`. NetworkManager는 Unity 콘솔로 보냄 |
| `P2PLog.Debug/Info/Warning/Error(string)` | 로그 남기기 |
