# 2. 코드 구조

[English](../../dev/02-codebase.md)

## 저장소 구성

```
P2PNet.sln                         dotnet 솔루션
Directory.Build.props              공통 MSBuild 속성, Unity 패키지 경로
Directory.Packages.props           NuGet 버전 중앙 관리
Dockerfile, docker-compose.yml     서버 이미지 (빌드 컨텍스트 = 저장소 루트)
.env.example                       서버 설정 예시
server/src/P2PNet.Server/          서버
server/tests/P2PNet.Server.Tests/  서버 테스트
dotnet/P2PNet.Protocol/            Protocol csproj (소스 링크만)
dotnet/P2PNet.Core/                Core csproj (소스 링크만)
dotnet/P2PNet.Core.Tests/          Protocol/Core 테스트
dotnet/P2PNet.Cli/                 헤드리스 클라이언트
dotnet/P2PNet.SourceGen/           Source Generator
dotnet/P2PNet.SourceGen.Tests/     생성기 테스트
unity/                             batchmode 폴백용 Unity 프로젝트
unity/Packages/com.bonobo.p2pnet/  UPM 패키지 (Protocol/Core 소스의 원본)
  Runtime/Protocol                 asmdef P2PNet.Protocol
  Runtime/Core                     asmdef P2PNet.Core
  Runtime/Unity                    asmdef P2PNet.Unity
  Runtime/Steam                    asmdef P2PNet.Steam (Facepunch.Steamworks 어댑터. P2PNET_FACEPUNCH가 있을 때만 컴파일)
  Runtime/Unity/Components         내장 컴포넌트
  Runtime/Unity/Lobby              UnityWebRequest HTTP 구현
  Runtime/Unity/Plugins/SourceGen  생성기 DLL (커밋 대상)
  Editor/                          asmdef P2PNet.Editor (프리팹 테이블 베이커, 메뉴)
  Tests/EditMode, Tests/PlayMode   Unity 테스트
  Tests/Shared                     테스트용 MonoBehaviour
  Samples~/PartyDemo               샘플
scripts/                           Unity 테스트 실행기
docs/                              문서
```

### 소스의 원본은 Unity 패키지에 있습니다

Protocol과 Core의 C# 파일은 `unity/Packages/com.bonobo.p2pnet/Runtime/{Protocol,Core}`에 있습니다. `dotnet/P2PNet.Protocol`과 `dotnet/P2PNet.Core`의 csproj는 `EnableDefaultCompileItems=false`로 두고 이 파일들을 `<Compile Include>`로 링크합니다.

- 새 파일은 Unity 패키지 쪽에 만듭니다. dotnet 빌드에 자동으로 포함됩니다.
- 두 런타임(Unity Mono/IL2CPP, .NET 10)에서 모두 컴파일되어야 하므로 C# 9, .NET Standard 2.1로 제한합니다.
- `InternalsVisibleTo`는 각 폴더의 `AssemblyInfo.cs`에 있습니다. Core는 `P2PNet.Unity`, `P2PNet.Core.Tests`, `P2PNet.Cli`, Unity 테스트 어셈블리에 내부를 공개합니다.

## 어셈블리 관계

```mermaid
flowchart BT
  LNL["LiteNetLib 2.1.4"]
  Protocol["P2PNet.Protocol<br/>(noEngineReferences)"]
  Core["P2PNet.Core<br/>(noEngineReferences)"]
  Unity["P2PNet.Unity"]
  Editor["P2PNet.Editor"]
  Samples["P2PNet.Samples.PartyDemo"]
  Game["게임 asmdef / Assembly-CSharp"]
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
  SG -. "P2PNet.Unity를 참조하는 어셈블리에 적용" .-> Game
```

- `P2PNet.Steam`(그림에 없음)은 `P2PNet.Unity`와 Facepunch.Steamworks를 참조합니다. 다른 어셈블리는 이것을 참조하지 않고, 어댑터가 스스로 `NetworkManager.SteamPlatformFactory`에 등록합니다. Steam 모드의 로직은 Core에 있습니다([아키텍처 9장](../architecture.md#9-steam-모드)).
- 서버는 Protocol만 참조합니다. Core(클라이언트)는 서버 이미지에 들어가지 않습니다(`Dockerfile`, `.dockerignore`).
- Core 테스트는 Core와 Server를 모두 참조해서 인프로세스 서버로 통합 테스트를 합니다.
- 생성기 DLL은 `P2PNet.Unity` asmdef 폴더 안에 있어서, `P2PNet.Unity`와 그것을 참조하는 어셈블리에만 적용됩니다. Protocol/Core에는 적용되지 않습니다.

## 서브시스템별 파일 지도

### Protocol (`Runtime/Protocol`)

| 파일 | 내용 |
|---|---|
| `ProtocolInfo.cs`, `NetChannels.cs` | 프로토콜 버전, LiteNetLib 채널 번호 |
| `Enums.cs` | `Delivery`, `LinkType`, `ConnectKind`, `LeaveReason`, `DisconnectCode`, `ServerErrorCode` |
| `PlayerRef.cs`, `NetworkId.cs`, `Tick.cs` | 식별자, `ObjectFlags`, `ObjectMeta` |
| `Messages/MessageType.cs` | 메시지 타입 대역, 패킷 헤더(타입 + epoch), `ProtocolLimits` |
| `Messages/ControlMessages.cs` | 제어 메시지, `ControlCodec`, `RoomMetadata`, `RelayHeader` |
| `Messages/ConnectData.cs` | LiteNetLib 연결 요청 데이터, 끊김 코드 |
| `Messages/SessionMessages.cs` | Hello, SessionInfo, 씬 메시지, `SnapshotHeader`, `ClientInputHeader` |
| `Messages/SnapshotMessages.cs`, `InputMessages.cs`, `RpcMessages.cs` | 스냅샷, 입력, 클라이언트 오브젝트 상태, 권한 요청, RPC 헤더와 ID |
| `Serialization/` | `BitWriter`, `BitReader`, `Quantization`, `ProtocolException` |
| `Math/` | `NetVector2/3`, `NetQuaternion` |

### Core (`Runtime/Core`)

| 파일 | 내용 |
|---|---|
| `Lobby/LobbyClient.cs`, `LobbyModels.cs`, `HttpTransport.cs` | REST 클라이언트, DTO, HTTP 추상화 |
| `Json/Json.cs` | 자체 JSON 파서(리플렉션 없음, IL2CPP 안전) |
| `IRoomConnection.cs` | 운영 모드 공통 인터페이스: `IRoomConnection`, `IRoomControl`(룸 상태와 이벤트), `IPeerLinks`(게임 링크). 세션은 이것에만 의존 |
| `RoomConnection.cs` | Server 모드: 전송 + 제어 연결 + 링크 묶음 |
| `Room/ControlConnection.cs`, `RoomView.cs` | 서버 제어 연결, 룸 상태 복사본 |
| `Transport/P2PTransport.cs` | LiteNetLib `NetManager` 하나(제어와 직접 링크가 같은 소켓을 씀) |
| `Links/PeerLinkManager.cs`, `.Negotiation.cs`, `PeerLinks.cs`, `LinkConditioner.cs` | 링크 표, 펀칭→Relay 협상, 링크 구현, 네트워크 조건 시뮬레이션 |
| `Session/NetworkSession.cs` | 세션 상태, Update 루프, Tick, 수신 분기, 핸드셰이크 |
| `Session/NetworkSession.Prediction.cs`, `Simulation.cs` | 입력, 예측, 보정, 권한 이양 |
| `Session/NetworkSession.Replication.cs` | Spawn/Despawn/SetAuthority, 이탈 정리 |
| `Session/NetworkSession.Rpc.cs` | RPC 라우팅 |
| `Session/NetworkSession.Scene.cs` | 씬 전환 |
| `Session/NetworkSession.Migration.cs` | 호스트 마이그레이션 |
| `Session/Clocks.cs`, `SessionSettings.cs` | 고정 스텝 시계, 클라이언트 시계 동기화, 보간 시계, 설정 |
| `Replication/` | 오브젝트 레지스트리, 호스트 캡처/델타/분할, 클라이언트 재조립 |
| `Rpc/RpcTypes.cs` | RPC 열거형, `[Networked]`/`[Rpc]` 속성, `INetworkStruct` |
| `Steam/ISteamPlatform.cs` | Steam 모드가 쓰는 Steam 기능(계정, 로비, P2P 메시지)의 인터페이스. Core는 Steamworks를 참조하지 않음 |
| `Steam/SteamLobbyData.cs`, `SteamRoomState.cs` | 로비 데이터 키와 인코딩, 호스트가 게시하는 룸 상태(epoch, PlayerRef 표) |
| `Steam/SteamLobbyClient.cs` | Steam 로비로 룸 생성/목록/코드 참가/빠른 참가. `InlineAwaitable`(Steam 콜백 스레드에서 이어 실행) |
| `Steam/SteamRoomConnection.cs`, `.Membership.cs`, `.Links.cs` | Steam 모드 룸 연결: 수명, 멤버 표와 호스트 승계/강퇴/속성, SDR 링크 |
| `Steam/SteamRoomConnection.Admission.cs` | 룸 입장 확인: 비밀번호 증명, 친구 전용/비공개 확인, 거부, 비밀번호 잠금 |
| `Chat/TextChat.cs` | `IRoomConnection` 위의 텍스트 채팅(메시지 70): 호스트 전달, 귓속말, 속도 제한, `Sanitize` |
| `Chat/VoiceChat.cs`, `VoiceCodec.cs`, `VoiceStream.cs`, `VoiceResampler.cs` | 음성 채팅(메시지 71): 호스트 전달과 제한, `IVoiceCodec`와 `ImaAdpcmCodec`, 말하는 사람별 지터 버퍼, 선형 리샘플러 |
| `Diagnostics/P2PLog.cs` | 로그 |

### Unity (`Runtime/Unity`)

| 파일 | 내용 |
|---|---|
| `NetworkManager.cs` | 로비 API, 세션 수명, 콜백 디스패치, 기기 ID, 물리 모드 |
| `NetworkManager.Objects.cs` | 스폰/제거, Tick 시뮬레이션(`ISimulation`), 클라이언트 오브젝트 생성(`IObjectSpawner`), RPC 핸들러, 렌더 |
| `NetworkManager.Scene.cs` | 네트워크 씬 로드, 씬 오브젝트 연결 |
| `NetworkManager.Steam.cs` | Steam 모드 진입점: `SteamPlatform`, `SteamLobby`, 로비 ID 참가, 초대, 초대 수락 자동 참가 |
| `NetworkObject.cs`, `NetworkBehaviour.cs` | behaviour별 상태 묶기, 예측 비교, 수명 콜백 |
| `NetworkCallbacks.cs` | 콜백 인터페이스, `ShutdownReason`, `NetworkInputSink` |
| `NetworkConfig.cs` | 설정 ScriptableObject와 Core 설정 변환 |
| `NetworkPrefabTable.cs` | 프리팹 테이블, 레지스트리, ID 규칙 |
| `NetworkSceneManager.cs` | 씬 로더 인터페이스와 기본 구현 |
| `InstanceSlot.cs` | 같은 기기의 동시 실행 인스턴스 번호 |
| `NetConversions.cs` | Unity 타입 변환과 BitWriter/Reader 확장 |
| `Components/` | NetworkTransform, NetworkRigidbody, NetworkAnimator, NetworkParticleSystem |
| `Chat/` | `NetworkTextChat`, `NetworkVoiceChat`(마이크 입력, 말하는 사람별 `AudioSource`), `VoiceAudioOutput`(오디오 스레드 재생) |

### Steam 어댑터 (`Runtime/Steam`)

| 파일 | 내용 |
|---|---|
| `FacepunchSteamPlatform.cs` | Facepunch.Steamworks로 구현한 `ISteamPlatform`(로비, 릴레이 소켓). 로드되면 `NetworkManager.SteamPlatformFactory`에 등록 |
| `P2PNet.Steam.asmdef` | `P2PNET_FACEPUNCH`가 있을 때만 컴파일(`defineConstraints`). 데스크톱과 에디터 전용, `autoReferenced: false` |
| `Editor/FacepunchDefine.cs` | 프로젝트에 `Facepunch.Steamworks.*` DLL이 있으면 Standalone 대상에 `P2PNET_FACEPUNCH`를 넣고, 없으면 뺌. `P2PNET_NO_AUTO_DEFINE`으로 끔 |

### Server (`server/src/P2PNet.Server`)

| 경로 | 내용 |
|---|---|
| `Program.cs`, `ServerComposition.cs` | 서비스 등록 순서, 미들웨어 파이프라인, 엔드포인트 매핑 |
| `Auth/` | `IAuthProvider`, 게스트 provider, 앱 키 검증, JWT 발급과 검증 |
| `Rooms/` | `RoomManager`(룸 규칙, 티켓, 정리), REST 엔드포인트, 룸 코드, 비밀번호 해시 |
| `Http/` | `ApiError`, rate limit, 리버스 프록시 지원 |
| `Udp/UdpServer*.cs` | UDP 서비스: 멤버십, 제어 메시지, NAT 중개(`Links`), Relay, 호스트 선정 |

### Source Generator (`dotnet/P2PNet.SourceGen`)

| 파일 | 내용 |
|---|---|
| `NetworkBehaviourGenerator.cs` | 분석(`Analyze`, `AnalyzeField`, `AnalyzeRpc`), 코드 출력, 프로퍼티 이름 규칙, RPC ID |
| `Codecs.cs` | 타입별 읽기/쓰기 코드, `[Networked]` 옵션 검증 |
| `Diagnostics.cs` | P2PN001~P2PN008 |

## 연결 흐름

```mermaid
sequenceDiagram
  participant C as 클라이언트 (NetworkManager/Core)
  participant R as 서버 REST (RoomEndpoints/RoomManager)
  participant U as 서버 UDP (UdpServer)
  participant H as 호스트
  C->>R: POST /v1/auth/guest → JWT
  C->>R: POST /v1/rooms/join → joinTicket + udp 주소 (자리 예약)
  C->>U: LiteNetLib 연결 (ConnectData: Control, ticket)
  U->>U: TryRedeemTicket → 멤버 추가 (UdpServer.Membership)
  U-->>C: RoomState
  U-->>H: MemberJoined, ExpectPeer{token}
  U-->>C: ConnectToHost{host, token}
  C->>U: NAT introduce (token)  (PeerLinkManager.Negotiation)
  H->>U: NAT introduce (token)
  U-->>C: 호스트 외부 주소
  C->>H: LiteNetLib 연결 (ConnectData: Peer, token, epoch) → DirectLink
  Note over C,H: PunchTimeoutMs 안에 안 되면 RelayLink로 폴백
  C->>H: Hello (NetworkSession)
  H-->>C: SessionInfo {tickRate, sendRate, hostTick, scene}
  Note over C: Running, OnSessionStarted
```

## 한 Tick의 흐름

### 호스트 (`NetworkSession.StepHost`)

1. `Tick += 1`
2. 로컬 입력 캡처: `ISimulation.WriteInput` → Unity: 콜백 `OnInput`
3. 클라이언트 입력 소비: Tick별 입력 버퍼에서 꺼냄(없으면 직전 입력 반복)
4. `ISimulation.Simulate(tick)` → Unity: `BeforeTick` → `Physics.SyncTransforms` → `FixedUpdateNetwork` → `Physics.Simulate` → `AfterTick` (`NetworkManager.Objects.cs`)
5. `TickSimulated` 이벤트
6. 전송 Tick이면 `SendSnapshots`: `HostReplication.Capture`(모든 오브젝트 `WriteState`) → 클라이언트별 ack 기준 델타 → 파트 분할 → Unreliable 전송

### 클라이언트 (`NetworkSession.StepClient`)

1. 수신 처리(`Connection.Poll`): 스냅샷 재조립 → `ApplyWorld`(스폰/제거/메타/프록시 상태) → 예측 오브젝트 `Reconcile`(비교, 되돌리기, 재시뮬레이션)
2. `Tick += 1` (시계는 호스트가 알려준 입력 도착 여유로 ±5% 조정)
3. 입력 캡처 → `Simulate` → 예측 상태 기록
4. `SendInput`(최근 3 Tick, Unreliable), 클라이언트 권한 오브젝트 상태 전송
5. 프레임 끝: `Interpolation.Advance`, 보관한 RPC 만료 처리. Unity `LateUpdate`에서 프록시 보간과 `Render`

## 스레드 모델

- **클라이언트(Core/Unity)**: 단일 스레드입니다. LiteNetLib 이벤트는 `Poll()`을 부른 스레드(Unity 메인 스레드)에서 처리합니다. Core는 스레드 안전을 가정하지 않습니다.
- LiteNetLib 이벤트 처리 도중(`session.Update()` 안)에는 소켓을 Dispose하지 않습니다. Unity 계층은 정리를 표시만 해 두고 `Update`가 끝난 뒤 합니다.
- **서버**: UDP 폴링 전용 스레드와 ASP.NET 요청 스레드가 같은 룸에 동시에 접근합니다. 룸 상태는 룸별 lock(`room.Sync`)으로 보호합니다. `...Locked` 이름의 메서드는 lock을 잡은 상태에서 부릅니다.

## 지켜야 할 불변 조건

- **epoch**: 모든 게임 메시지 헤더에 호스트 epoch가 들어 있습니다. 수신 측은 현재 epoch와 다른 메시지를 버립니다. 호스트가 바뀌거나 같은 계정 재접속으로 룸이 비었다가 다시 채워질 때 epoch가 오릅니다.
- **결정적 직렬화**: 같은 상태는 같은 바이트여야 합니다. 델타(바이트 비교)와 예측 판정이 이것에 의존합니다.
- **호스트 검증**: 클라이언트가 보낸 값(RPC 권한, 발신자, 권한 요청)은 호스트가 자기 쪽 정보로 다시 확인합니다.
- **레이아웃 일치**: 모든 피어의 프리팹, behaviour 순서, `[Networked]` 필드 순서, 씬 구성이 같아야 합니다.
- **수신 데이터 불신**: 읽기는 `BitReader`로 하고, 길이와 개수 상한을 검사합니다. 잘못된 입력은 `ProtocolException`으로 처리하고 패킷을 버립니다.
- **Tick 경로 할당 최소화**: `BitWriter.Rent()`/`Return()`을 쓰고, Tick 경로에서는 LINQ와 클로저를 피합니다.

## Core만 쓰기

Unity 없이 Core로 봇이나 헤드리스 도구를 만들 수 있습니다. CLI(`dotnet/P2PNet.Cli`)와 PlayMode 테스트의 `CoreBot`이 예시입니다.

```csharp
using P2PNet;

var lobby = new LobbyClient("http://localhost:8080", new HttpClientTransport());
await lobby.LoginGuestAsync("dev-app-key", DeviceIdentity.NewDeviceId(), "bot");
var ticket = await lobby.JoinByCodeAsync("K663VS");

var connection = new RoomConnection(links: new LinkSettings { SimulatedLatencyMs = 50 });
var session = new NetworkSession(connection, new SessionSettings { TickRate = 30 });
session.Simulation = myGame;          // ISimulation: WriteInput(tick, writer), Simulate(tick)
session.Objects.Spawner = myGame;     // IObjectSpawner: 스냅샷의 새 오브젝트에 INetworkObjectHandler를 만들어 줌
session.RpcHandler = myGame;          // IRpcHandler (RPC를 쓰면)
connection.Join(ticket);

while (!done)
{
    session.Update();                 // 네트워크 처리 → Tick 진행 → 전송
    Thread.Sleep(1);
}
session.Dispose();
connection.Dispose();
```

- 오브젝트 상태 형식은 Unity 게임과 맞춰야 합니다. Unity `NetworkObject`는 behaviour별 길이 접두사를 붙인 상태를 씁니다([protocol.md 6.1](../protocol.md#61-unity-오브젝트-상태-snapshotclientobjectstate의-state-bytes)). `CoreBot`의 `BotMover`, `BotGenerated`, `BotBody`가 Unity 테스트 behaviour와 같은 레이아웃을 손으로 맞춘 예입니다.
- RPC를 주고받으려면 `RpcIds.Compute("네임스페이스.타입", "메서드")`로 ID를 만들고, 생성기와 같은 인코딩으로 인자를 씁니다.
- `NetworkSession.Dispose()`는 `RoomConnection`을 Dispose하지 않습니다. 둘 다 정리하세요.
