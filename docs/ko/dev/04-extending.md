# 4. 기능 확장

[English](../../dev/04-extending.md)

자주 하는 변경의 절차입니다. 설계를 바꾸면 같은 변경에서 [architecture.md](../architecture.md)와 해당 사용자 가이드를 갱신하고, 와이어 포맷을 바꾸면 [protocol.md](../protocol.md)를 갱신합니다.

## 제어 메시지 추가 (클라이언트 ↔ 서버)

1. **타입 번호**: `Runtime/Protocol/Messages/MessageType.cs`에 값을 추가합니다. 대역을 지킵니다: 서버→클라이언트 1~19, 클라이언트→서버 20~39.
2. **메시지 클래스**: `ControlMessages.cs`에 `IControlMessage`(`MessageType Type { get; }`, `Write(BitWriter)`)와 `static Read(BitReader)`를 구현합니다. 문자열과 목록에는 상한을 둡니다(`ProtocolLimits`).
3. **디코더**: `ControlCodec.ReadBody`의 switch에 case를 추가합니다.
4. **클라이언트**:
   - 받기: `Runtime/Core/Room/ControlConnection.cs`의 `Handle` switch에서 처리하고 필요하면 이벤트를 냅니다.
   - 보내기: `ControlConnection.Send(message)`(채널 0, ReliableOrdered).
5. **서버**:
   - 받기: `Udp/UdpServer.Membership.cs`의 `HandleControl` switch. 룸 lock 안에서 처리하고, 권한(호스트 전용 등)을 확인하고, 거부할 때는 `SendError(session, ServerErrorCode.X, ...)`를 씁니다.
   - 보내기: `SendControl(peer, message, room.Epoch)` 또는 `BroadcastLocked(room, message, except)`.
6. **테스트**: `Core.Tests/Protocol/ControlMessageTests.cs`에 왕복(인코딩→디코딩) 테스트, `Core.Tests/Room/MembershipTests.cs`에 실제 소켓 통합 테스트.
7. **문서**: `protocol.md` 4장에 본문 형식을 추가합니다.

## 게임 메시지 추가 (호스트 ↔ 클라이언트)

1. `MessageType`에 60 이상 값을 추가합니다.
2. 본문 struct를 `Runtime/Protocol/Messages/`(`SessionMessages.cs` 등)에 만듭니다.
3. 보내기: `new MessageHeader(type, Connection.Control.Epoch).Write(writer)` + 본문 → `Connection.Links.Send(target, writer.AsSpan(), delivery)`. 패킷 하나는 `ProtocolLimits.MaxGamePacketBytes`(1000) 이하여야 합니다(Relay 헤더와 MTU 여유).
4. 받기: `NetworkSession.OnReceived`의 switch에 case를 추가하고, **보낸 쪽의 역할을 확인**합니다(`when IsHost && _clients.ContainsKey(from)`, `when !IsHost && from == Connection.Room.Host` 같은 guard). epoch 검사는 switch 앞에서 이미 합니다.
5. 테스트: `Core.Tests/Session/`에 세션 테스트.
6. 문서: `protocol.md` 6장.

게임별 데이터라면 프로토콜을 바꾸지 않고 `MessageType.Custom`(100)을 쓸 수 있습니다. CLI의 `ChatRelay.cs`가 예시입니다(`Links.Send`/`Broadcast`, `Links.Received`에서 epoch와 발신자 확인, 호스트가 발신자를 채워 전달).

## REST 엔드포인트 추가

1. 기능 폴더에 `MapXxxEndpoints(this IEndpointRouteBuilder app)` 확장 메서드를 만듭니다(`Rooms/RoomEndpoints.cs` 참고).
2. 인증이 필요한 경로: `.RequireAuthorization().RequireRateLimiting(RateLimiting.PlayerPolicy)`. 익명 경로(로그인류): `RateLimiting.AuthPolicy`.
3. 호출자 계정은 `user.AccountId()`, `user.DisplayName()`으로 읽습니다.
4. 오류는 `ApiError.BadRequest(...)`, `NotFound(code, message)`, `Forbidden`, `Conflict`로 돌려줍니다. 본문은 `{"error","message"}`입니다.
5. `ServerComposition.UseP2PNetServer`에서 `MapRoomEndpoints()` 다음에 매핑하고, 서비스는 `AddP2PNetServer`에 등록합니다.
6. 클라이언트가 써야 하면 `LobbyClient`에 메서드를 추가합니다(C# 9, 자체 JSON 도우미 사용). `Core.Tests/Lobby/LobbyClientTests.cs`에 테스트를 추가합니다.
7. 테스트: `server/tests`에 `TestServerFactory`로 엔드포인트 테스트.
8. 문서: `protocol.md` 7장, 사용자 가이드 [11장 REST API](../guide/11-server-operations.md#rest-api).

## 서버 설정 추가

1. Options 클래스(`public const string SectionName = "..."`, 기본값이 있는 프로퍼티)를 만들거나 기존 클래스에 추가합니다.
2. `AddP2PNetServer`에서 `services.Configure<T>(builder.Configuration.GetSection(T.SectionName))`로 등록하고, 쓰는 곳에서 `IOptions<T>`를 주입받습니다.
3. 보안에 영향을 주는 값이 잘못되면 **시작 시점에 예외로 실패**시킵니다(서명 키, 프록시 주소처럼). 조용히 무시하면 안전하지 않은 상태로 돌기 때문입니다.
4. 문서: 사용자 가이드 [11장 서버 설정](../guide/11-server-operations.md#서버-설정), 필요하면 `.env.example`.

## 인증 provider 추가

`IAuthProvider`를 구현해서 DI에 등록하면 `POST /v1/auth/{Name}`으로 노출됩니다. 예시와 클라이언트 연동은 사용자 가이드 [11장 외부 인증 연동](../guide/11-server-operations.md#외부-인증-연동)에 있습니다. 테스트는 `AuthTests`처럼 `TestServerFactory.WithWebHostBuilder`로 provider를 등록하고 엔드포인트를 호출합니다.

## `[Networked]` 타입 인코딩 추가

1. `dotnet/P2PNet.SourceGen/Codecs.cs`의 `Codec.For`에 case를 추가합니다. `SpecialType`이나 표시 이름으로 매칭하고, 쓰기/읽기 코드 조각을 만듭니다. 양자화를 지원하면 `quantizable`을 넓힙니다. 지원 타입 안내 메시지(P2PN003)도 고칩니다.
2. Unity 타입이면 `Runtime/Unity/NetConversions.cs`에 읽기/쓰기 도우미를 추가하고, 생성기 테스트의 `GeneratorHarness.Stubs`에 같은 시그니처의 스텁을 추가합니다.
3. `GeneratorTests.GameSource`의 `Player`에 필드를 추가하고 `NetworkedFields_RoundTrip...`에서 값을 넣고 비교합니다. 잘못된 옵션이 있으면 P2PN003/P2PN004 테스트도 추가합니다.
4. Unity가 아닌 피어(`CoreBot` 등)가 그 타입을 읽는다면 같은 인코딩으로 맞춥니다.
5. `dotnet build dotnet/P2PNet.SourceGen -c Release`로 패키지의 DLL을 갱신하고 **DLL도 커밋**합니다. `.meta`(RoslynAnalyzer 라벨, 모든 플랫폼 비활성)는 건드리지 않습니다.
6. 문서: `architecture.md` 7.5 표, 사용자 가이드 [5장 지원 타입](../guide/05-state-and-rpc.md#지원-타입).

생성기 제약: netstandard2.0, Microsoft.CodeAnalysis.CSharp **4.3.0** 고정(Unity가 로드할 수 있는 버전). 더 새 Roslyn API(`ForAttributeWithMetadataName` 등)는 쓰지 않습니다. 생성 코드는 C# 9로 컴파일되어야 합니다.

## 진단 추가

1. `Diagnostics.cs`에 다음 번호(P2PN009 …)로 `DiagnosticDescriptor`를 추가합니다. 카테고리는 `P2PNet`입니다.
2. `Analyze`/`AnalyzeField`/`AnalyzeRpc`에서 실제 위치(`Location`)와 함께 보고합니다.
3. `DiagnosticTests`에 `[Fact]`를 추가합니다.
4. 문서: `architecture.md` 7.5 진단 목록, 사용자 가이드 [5장 진단](../guide/05-state-and-rpc.md#source-generator-진단).
5. 한 번 쓴 진단 ID는 의미를 바꾸거나 재사용하지 않습니다.

## 내장 컴포넌트 추가

`Runtime/Unity/Components/`에 `NetworkBehaviour`를 상속해서 만듭니다.

- 속성: `[DisallowMultipleComponent]`, `[AddComponentMenu("P2PNet/...")]`, 필요하면 `[RequireComponent(...)]`.
- 클래스 주석에 **상태 레이아웃**을 적습니다(모든 피어가 같은 설정이어야 하는 필드 포함).
- `WriteState`/`ReadState`는 결정적이어야 합니다. 같은 상태 → 같은 바이트.
- 런타임 상태와 캐시 필드에는 `[System.NonSerialized]`를 붙입니다. 에디터가 재컴파일 때 private 필드를 되살려서, 도메인 리로드를 끈 플레이 모드에 빈 배열/빈 문자열이 넘어가는 문제를 막습니다.
- 역할에 따라 동작을 나눕니다:
  - 시뮬레이션하는 피어(`Object.IsSimulated`): 상태를 만들고 씀.
  - 프록시(`IsSpawned && !Object.IsSimulated`): 받은 상태를 적용. 부드럽게 보여야 하면 `IInterpolatedBehaviour`.
  - 스폰되지 않은 상태(테스트에서 직접 `WriteState`/`ReadState`): 권한 쪽처럼 기록하고 받으면 프록시처럼 적용하면 단위 테스트하기 쉽습니다(`NetworkAnimator` 참고).
- Tick 경로에서 Transform을 직접 바꾸면 `INetworkTickHooks`를 씁니다. `NetworkManager.Simulate`가 `BeforeTick` 뒤에 `Physics.SyncTransforms()`를 부르는 이유는 [architecture.md 7.1](../architecture.md#71-프레임-루프)에 있습니다.
- 표현용 상태면 `ComparePrediction => false`, 1회성 효과는 `Runner.IsForward`일 때만.
- 테스트:
  - EditMode: 상태 왕복(`TransformComponentTests` 참고).
  - PlayMode 단위: 네트워크 없이 상태 바이트를 직접 넘김(`PresentationComponentTests`).
  - PlayMode 네트워크: `CreatePeer`로 Unity↔Unity(`NetworkManagerPlayModeTests.Presentation.cs`).
- 문서: `architecture.md` 7.4.x, 사용자 가이드 [7장](../guide/07-components.md), [API 레퍼런스](../guide/api-reference.md).

## NetworkConfig 항목 추가

1. `NetworkConfig.cs`에 필드를 추가합니다(`[Header]`, `[Tooltip]`, `[Range]`/`[Min]`).
2. Core 설정(`SessionSettings`, `LinkSettings`, `TransportSettings`)에 대응 필드가 있으면 `CreateSessionSettings`/`CreateLinkSettings`/`CreateTransportSettings`에서 넘기고, Core 쪽 `Validate`에 범위 검사를 추가합니다.
3. 호스트 값을 따라야 하는 세션 값이면 `SessionInfoMessage`에 실어야 합니다(프로토콜 변경).
4. 문서: 사용자 가이드 [10장](../guide/10-configuration.md).

## 프로토콜 변경 규칙

- 와이어 포맷(패킷, 제어 메시지, REST 본문)을 바꾸면 `protocol.md`를 같이 고칩니다.
- `ProtocolInfo.Version`은 첫 릴리스까지 1로 둡니다. 릴리스 뒤에는 호환되지 않는 변경마다 올립니다. 서버와 클라이언트 버전이 다르면 연결이 `ProtocolMismatch`로 거부됩니다.
- Unity 오브젝트 상태 레이아웃(behaviour 순서, 필드 순서)은 게임 빌드 단위의 호환성이라 프로토콜 버전과 별개입니다.
