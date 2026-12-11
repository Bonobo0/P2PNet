# AGENTS.md

[English](AGENTS.md)

P2PNet은 Unity 6 파티 게임용 P2P 멀티플레이어 스택입니다. 구성은 다음과 같습니다.

- C# 서버: 로비 REST, NAT 홀펀칭 중개, UDP Relay. Docker로 실행합니다.
- Unity 패키지 `com.bonobo.p2pnet`: Tick 기반 `[Networked]`/`[Rpc]` API입니다.

설계는 [docs/architecture.md](docs/ko/architecture.md), 와이어 포맷은 [docs/protocol.md](docs/ko/protocol.md)에 있습니다. 코드를 바꾸기 전에 관련 문서를 먼저 읽으세요.

- 사용자 문서: [docs/guide/](docs/ko/guide/) (게임 개발자, 서버 운영자용 사용법)
- 개발자 문서: [docs/dev/](docs/ko/dev/) (빌드, 코드 구조, 테스트, 확장 절차, 디버깅, 릴리스)
- AI 에이전트 문서: [docs/agents/](docs/agents/README.md) (영어, 기능 책임별로 나눈 RAG용 문서)
- 영어 원문: [README.md](README.md), [AGENTS.md](AGENTS.md), [docs/](docs/README.md)
- 문서 목록: [docs/README.md](docs/ko/README.md)

## 저장소 구조

```
P2PNet.sln                         dotnet 솔루션 (아래 8개 프로젝트)
Directory.Build.props              공통 MSBuild 속성, Unity 패키지 경로(P2PNetUnityPackageDir)
Directory.Packages.props           중앙 NuGet 버전 관리 (모든 버전 고정)
server/src/P2PNet.Server/          ASP.NET Core minimal API + LiteNetLib UDP 서비스 (net10.0)
server/tests/P2PNet.Server.Tests/  서버 단위/통합 테스트 (xUnit, WebApplicationFactory)
dotnet/P2PNet.Protocol/            공유 프로토콜 (netstandard2.1). 소스는 Unity 패키지에서 링크
dotnet/P2PNet.Core/                엔진 독립 클라이언트 Core (netstandard2.1). 소스는 Unity 패키지에서 링크
dotnet/P2PNet.Core.Tests/          Protocol/Core 테스트 + 인프로세스 서버 통합 테스트 (net10.0)
dotnet/P2PNet.Cli/                 헤드리스 클라이언트 (데모, 봇), 실행 파일 이름 p2pnet-cli
dotnet/P2PNet.SourceGen/           [Networked]/[Rpc] Roslyn Source Generator (netstandard2.0)
dotnet/P2PNet.SourceGen.Tests/     생성기 테스트 (스텁 위에서 컴파일 + 실행, 진단)
unity/                             Unity 6.3 개발용 프로젝트 (batchmode 폴백용)
unity/Packages/com.bonobo.p2pnet/  배포되는 UPM 패키지 (Protocol/Core 소스의 원본)
  Runtime/Protocol                 asmdef P2PNet.Protocol (noEngineReferences)
  Runtime/Core                     asmdef P2PNet.Core (noEngineReferences, LiteNetLib 참조)
  Runtime/Unity                    asmdef P2PNet.Unity (NetworkManager, NetworkObject, NetworkBehaviour ...)
  Runtime/Unity/Components         NetworkTransform, NetworkRigidbody, NetworkAnimator, NetworkParticleSystem
  Runtime/Unity/Plugins/SourceGen  생성기 DLL (Release 빌드가 복사, 커밋 대상)
  Runtime/Core/Steam               Steam 모드 로직 (ISteamPlatform, SteamLobbyClient, SteamRoomConnection). Steamworks 참조 없음
  Runtime/Core/Chat                TextChat, VoiceChat, 음성 코덱/지터 버퍼/리샘플러 (확장 메시지 70/71, 세션 없이 동작)
  Runtime/Unity/Chat               NetworkTextChat, NetworkVoiceChat, VoiceAudioOutput
  Runtime/Steam                    asmdef P2PNet.Steam (Facepunch.Steamworks 어댑터 FacepunchSteamPlatform. P2PNET_FACEPUNCH가 있을 때만 컴파일)
  Editor/FacepunchDefine.cs        Facepunch.Steamworks DLL이 있으면 P2PNET_FACEPUNCH를 넣고, 없으면 뺌
  Editor/                          asmdef P2PNet.Editor (프리팹 테이블 베이커, 메뉴)
  Tests/EditMode, Tests/PlayMode   Unity 테스트
  Tests/Shared                     테스트용 MonoBehaviour (asmdef P2PNet.Tests.Shared, 런타임 어셈블리)
  Samples~/PartyDemo               샘플 (Package Manager에서 Import. ~ 폴더라 패키지 안에서는 컴파일되지 않음)
scripts/unity-test.sh              Unity 테스트 실행기 (scripts/unity_test.py)
scripts/pack-unity-dll.sh          바이너리(DLL) 패키지 빌드와 게임 프로젝트 설치 (scripts/pack_unity_dll.py)
docs/                              아키텍처(architecture.md), 프로토콜(protocol.md), 사용자 가이드(guide/), 개발자 가이드(dev/)
Dockerfile, docker-compose.yml     서버 이미지 (빌드 컨텍스트 = 저장소 루트), .env.example = 설정 예시
README.md                          사용자용 소개, 설치, 배포
```

Protocol/Core의 **원본 소스는 `unity/Packages/com.bonobo.p2pnet/Runtime/{Protocol,Core}`에 있습니다.** `dotnet/P2PNet.Protocol`과 `dotnet/P2PNet.Core`의 csproj는 이 파일들을 `<Compile Include>`로 링크하기만 합니다. 새 파일은 Unity 패키지 쪽에 만드세요. 그러면 dotnet 빌드에도 자동으로 포함됩니다.

## 빌드와 테스트

```bash
dotnet build P2PNet.sln
dotnet test P2PNet.sln
dotnet run --project server/src/P2PNet.Server      # REST :8080, UDP :9050
dotnet run --project dotnet/P2PNet.Cli -- --help
scripts/unity-test.sh EditMode                      # 또는 PlayMode, All
scripts/unity-test.sh All --with-server             # PlayMode 통합 테스트용 서버(:18080/:19050)를 띄워서 실행
```

### Unity 테스트 (실행 중인 에디터 우선)

`scripts/unity-test.sh`는 Unity CLI(`unity`, `~/.unity/bin`)와 `com.unity.pipeline`을 통해 이미 실행 중인 에디터에서 테스트를 돌립니다.

1. `unity status`로 에디터를 찾습니다. `Packages/manifest.json`에 `com.bonobo.p2pnet`이 들어 있는 에디터가 대상입니다.
2. `AssetDatabase.Refresh`를 실행하고 컴파일이 끝날 때까지 기다립니다. 컴파일 에러가 있으면 에러를 출력하고 종료 코드 2로 끝납니다.
3. `run_tests`를 비동기로 실행하고 `test_status`를 폴링합니다. 테스트가 실패하면 종료 코드 1로 끝납니다.

- 에디터가 여러 개면 `--project <path>`나 `P2PNET_UNITY_PROJECT`로 지정합니다.
- 실행 중인 에디터가 없으면 `unity/` 프로젝트로 batchmode를 실행합니다. `--batchmode`로 강제할 수도 있습니다. batchmode와 DLL 패키지 빌드는 환경 변수 `UNITY_PATH`(에디터 실행 파일 경로)가 필요합니다. batchmode는 같은 프로젝트가 에디터에 열려 있으면 실행되지 않습니다.
- Facepunch.Steamworks는 UPM 패키지가 아니고 커밋하지 않습니다. Steam 어댑터를 컴파일하려면 릴리스의 `Unity` 폴더를 프로젝트의 `Assets/Plugins/Facepunch`에 복사하고(`unity/`에서는 git이 무시), 프로젝트 루트에 `steam_appid.txt`(480)를 만들거나 `NetworkConfig.SteamAppId`를 정합니다. `SteamworksLiveTests`는 어댑터가 컴파일되고 Steam 클라이언트가 켜져 있고 로그인돼 있을 때만 돌고, 아니면 Ignore입니다.
- 현재 테스트 호스트 에디터는 `/path/to/multi-test`입니다. 이 프로젝트의 manifest는 패키지를 `file:` 경로로 참조하고, OpenUPM scoped registry와 `testables`를 설정해 두었습니다. Enter Play Mode Options는 도메인과 씬 리로드를 모두 끈 상태(3)입니다.
- 수동 테스트 씬: multi-test의 `Assets/P2PNetTest/Scenes/P2PNetTest.unity`(Build Settings 0번). NetworkManager + PartyDemoGame/LobbyUI, 씬 오브젝트 상자 8개, FX 패드(`Assets/P2PNetTest/Scripts/FxPad.cs`: 호스트가 패드 위 인원으로 NetworkAnimator/NetworkParticleSystem 구동)가 씬에 배치돼 있고, 플레이어는 `Prefabs/TestPlayer.prefab`을 호스트가 스폰합니다. 저장소 밖 파일이라 커밋 대상이 아닙니다.
- 설치된 CLI 버전(1.0.0-beta.8)은 `--caller`, `--skill`, `--result-only` 플래그를 지원하지 않습니다. `--format json`을 쓰세요.
- `--with-server`는 서버를 REST `127.0.0.1:18080`, UDP `19050`으로 띄우고(로그 `unity-logs/test-server.log`) 끝나면 종료합니다. 서버가 필요한 PlayMode 테스트는 서버가 없으면 Ignore(skipped)로 끝납니다. 포트는 `unity_test.py`의 `TEST_SERVER_*`와 `Tests/PlayMode/CoreBot.cs`의 `TestServer`에 같이 적혀 있습니다.
- 테스트 호스트 프로젝트는 Domain Reload가 꺼져 있어서, PlayMode를 한 번 실행한 뒤 다시 실행하면 테스트 목록이 비어 있습니다(0 tests). 스크립트가 이를 감지하면 `RequestScriptReload` 후 한 번 더 실행합니다.
- 에디터 콘솔에 남은 오래된 CS 오류(파일을 쓰는 도중의 자동 컴파일)는 무시해도 됩니다. 현재 컴파일 상태는 `console_status`의 `groundTruth.compilationFailed`로 판단합니다.
- 샘플을 에디터에서 확인하려면 `Sample.FindByPackage("com.bonobo.p2pnet", "")`로 Import(`OverridePreviousImports`)합니다. 테스트 호스트 프로젝트의 `Assets/Samples/P2PNet/0.1.0/Party Demo`에 복사본이 있습니다. `Samples~`를 고친 뒤에는 다시 Import해야 반영됩니다.

Unity 쪽 코드를 바꾸면 dotnet 테스트와 Unity 테스트를 둘 다 돌리세요. Protocol/Core는 두 런타임(Mono/IL2CPP, .NET 10)에서 모두 컴파일되고 동작해야 합니다.

## 코드 규칙

### Protocol / Core (Unity 패키지 Runtime/Protocol, Runtime/Core)
- **C# 9, .NET Standard 2.1**을 지킵니다. csproj에 `LangVersion 9.0`이 고정돼 있습니다. file-scoped namespace, `record struct`, raw string, required 멤버, primary constructor는 쓰지 마세요.
- `UnityEngine`을 참조하면 안 됩니다(asmdef `noEngineReferences`). 엔진 타입은 `NetVector3`, `NetQuaternion` 같은 자체 타입을 쓰고, Unity 계층에서 변환합니다.
- `System.Text.Json`과 리플렉션 기반 직렬화는 쓰지 않습니다(IL2CPP 스트리핑 문제). JSON은 Core의 자체 파서를 씁니다.
- `Nullable`은 끕니다. `namespace P2PNet { ... }` 블록 형식을 씁니다.
- 수신 데이터는 신뢰하지 않습니다. 읽기는 `BitReader`로 하고, 길이와 개수 상한을 검사합니다. 잘못된 입력은 `ProtocolException`으로 처리하고, 수신 측은 해당 패킷을 버립니다.
- 할당을 줄입니다. 쓰기는 `BitWriter.Rent()`/`Return()`을 쓰고, Tick 경로에서는 LINQ와 클로저를 피합니다.
- LiteNetLib 이벤트는 호출하는 쪽 스레드에서 `PollEvents()`로 처리합니다. Core는 스레드 안전을 가정하지 않습니다.
- `InternalsVisibleTo`는 `Runtime/*/AssemblyInfo.cs`에서 관리합니다. csproj에 넣지 마세요.

### Unity 계층 (Runtime/Unity)
- 구조와 프레임 루프는 `docs/architecture.md` 7장에 있습니다. 오브젝트 상태는 behaviour별 길이 접두사 레이아웃입니다(`docs/protocol.md` 6.1).
- `[Networked]`/`[Rpc]`를 쓰는 behaviour는 partial이어야 합니다. 패키지 안의 컴포넌트(NetworkTransform 등)도 생성기를 쓸 수 있습니다(DLL이 P2PNet.Unity 폴더에 있음).
- 사용자 코드(콜백, behaviour)를 부를 때는 예외를 잡아 로그만 남깁니다. Core의 Tick/스냅샷 루프까지 예외가 올라가면 안 됩니다.
- LiteNetLib 이벤트 처리 도중(`session.Update()` 안)에는 소켓을 Dispose하지 않습니다. 정리는 표시해 두고 `Update`가 끝난 뒤 합니다.
- MonoBehaviour는 파일 이름과 클래스 이름이 같아야 합니다. 테스트용 MonoBehaviour는 Editor 전용 어셈블리에 두면 AddComponent가 실패하므로 `Tests/Shared`에 둡니다.
- 에디트 모드에서는 `isActiveAndEnabled`가 false이므로 `enabled && gameObject.activeInHierarchy`로 확인합니다.
- UnityWebRequest는 기본 설정에서 평문 HTTP를 막습니다. 개발 서버(http)는 `HttpBackend.Auto`가 HttpClient로 처리합니다. 릴리스 빌드에서 loopback이 아닌 http 주소는 HttpClient로 보내지 않습니다(`NetworkConfig.CreateHttpTransport`). 이 검사를 우회하는 경로를 만들지 마세요.
- Rigidbody 속도는 `linearVelocity`(Unity 6 이름)를 씁니다.
- Tick 경로에서 Transform을 직접 바꾼 뒤(BeforeTick, 스냅, 예측 되돌리기) FixedUpdateNetwork 전에 `Physics.SyncTransforms()`를 부릅니다(`NetworkManager.Objects.cs`의 Simulate). 이 호출을 빼면 kinematic `MovePosition`이 한 Tick 걸러 취소됩니다(`UnityHost_KinematicMovePosition_AdvancesEveryTick`).
- Domain Reload가 꺼진 프로젝트(Enter Play Mode Options)를 지원해야 합니다. static 상태는 `[RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]`에서 초기화합니다.
- 게스트 기기 ID(`NetworkManager.DeviceId`)는 동시에 실행 중인 인스턴스끼리 겹치면 안 됩니다. 같은 계정이 같은 룸에 들어오면 서버가 이전 연결을 `Replaced`로 끊습니다. 데스크톱 빌드는 `InstanceSlot`(loopback TCP 포트 listen)으로 인스턴스마다 다른 키를 씁니다. 에디터는 프로젝트 경로 해시로 구분하므로 슬롯을 쓰지 않습니다(도메인 리로드 때 소켓이 남으면 에디터 ID가 바뀔 수 있어서).
- MonoBehaviour의 런타임 상태/캐시 필드(문자열, 배열, 초기화 플래그 등)에는 `[NonSerialized]`를 붙입니다. 에디터는 스크립트를 재컴파일할 때 private 필드도 직렬화해서 되살리므로 null 문자열이 `""`, null 배열이 빈 배열이 됩니다. 도메인/씬 리로드를 끈 플레이 모드에서는 그 값이 그대로 넘어가서, 씬에 배치한 오브젝트가 깨집니다(예: `DeviceId`가 빈 문자열, `NetworkObject`의 behaviour 목록이 빈 배열).
- PlayMode 테스트에서 Unity 피어를 여러 개 쓰려면 `NetworkManagerPlayModeTests.CreatePeer`로 NetworkManager를 더 만듭니다(Unity↔Unity 예: `.Presentation.cs`). `Physics.Simulate`와 `Physics.simulationMode`는 전역이라 물리를 쓰지 않는 테스트는 모든 피어의 `SimulatePhysics`를 끕니다. 추가 피어는 TearDown에서 호스트보다 먼저 내립니다(호스트가 먼저 나가면 마이그레이션이 일어남).
- 런타임 어셈블리(Protocol/Core/Unity)에는 `#if UNITY_EDITOR`나 플랫폼 define(`UNITY_STANDALONE` 등)을 쓰지 않습니다. 바이너리 패키지는 한 번 컴파일한 DLL을 에디터와 모든 플레이어에서 같이 쓰기 때문입니다. `Application.isEditor`/`Application.platform`으로 판정하고, 에디터 API는 `Editor/EditorRuntimeHooks.cs`(`[InitializeOnLoad]`)가 런타임의 static 훅에 연결합니다(예: `DefaultNetworkSceneManager.EditorPathLoader`).
- 샘플 입력은 Input System 패키지를 기준으로 하고, `ENABLE_INPUT_SYSTEM` / `ENABLE_LEGACY_INPUT_MANAGER`로 분기합니다. 테스트 호스트 프로젝트는 새 Input System만 켜져 있습니다.

### 운영 모드와 Steam 모드 (Runtime/Core/Steam, Runtime/Steam)
- 운영 모드는 `NetworkConfig.Mode`(`Server` 기본, `Steam`)입니다. 설계는 `docs/architecture.md` 9장, 로비 데이터 형식은 `docs/protocol.md` 8장, 게임 프로젝트 적용 절차는 `docs/guide/13-steam.md`에 있습니다.
- `NetworkSession`과 `NetworkManager`의 공통 코드는 `IRoomConnection`/`IRoomControl`/`IPeerLinks`만 씁니다. 서버 전용 타입(`RoomConnection`, `ControlConnection`, `PeerLinkManager`)을 세션 계층에서 직접 쓰지 마세요. 인터페이스에 멤버를 추가하면 `RoomConnection` 쪽과 `SteamRoomConnection` 둘 다 구현합니다.
- Steam 모드 로직은 Core에 두고 `ISteamPlatform`만 씁니다. Core와 `P2PNet.Unity`는 Steamworks를 참조하지 않습니다. Facepunch.Steamworks 호출은 `Runtime/Steam/FacepunchSteamPlatform.cs`에만 둡니다.
- `ISteamPlatform` 구현 규칙: 콜백과 이벤트는 `Poll()` 안에서만 냅니다(요청한 호출 안에서 바로 부르지 않음). 받은 메시지 버퍼는 배열 기반이어야 합니다. 인터페이스를 바꾸면 `FacepunchSteamPlatform`과 `Tests/Shared/FakeSteam.cs`를 같이 고칩니다.
- Steam API는 메인 스레드에서만 부릅니다. `SteamLobbyClient` 안의 await는 `.Inline()`을 씁니다. 일반 await나 `ConfigureAwait(false)`를 쓰면 이어지는 코드가 SynchronizationContext나 스레드 풀로 넘어갑니다.
- 로비 데이터에서 읽은 값은 신뢰하지 않습니다. 형식이 틀리면 무시하고(`SteamRoomState.TryParse`), 상한을 검사합니다. 로비 데이터 형식을 바꾸면 `docs/protocol.md` 8장과 `RoomState_RoundTrips_AndFormatIsStable`을 같이 고칩니다.
- `SteamRoomConnection`은 Steam 콜백마다 상태를 고치지 않고 현재 로비 상태를 보고 맞춥니다(`Evaluate`). 새 동작도 이 방식으로 넣습니다. 이벤트 순서는 서버 모드와 같게 유지합니다(멤버 이탈 → 호스트 교체 → 멤버 참가, 링크 → `MemberJoined`).
- `P2PNet.Steam.asmdef`의 `defineConstraints`(`P2PNET_FACEPUNCH`)/`autoReferenced: false`, `Editor/FacepunchDefine.cs`, `pack_unity_dll.py`의 `copy_steam_source`(Facepunch는 플랫폼마다 어셈블리 이름이 달라 어댑터를 소스로 넣음)는 Facepunch.Steamworks가 없는 프로젝트가 깨지지 않게 하는 장치입니다. 바꾸면 세 경우(DLL과 심볼 있음, DLL을 지움, 둘 다 없음)를 빈 프로젝트에서 다시 확인합니다.
- 룸 입장 확인(비밀번호, 친구 전용, 비공개)은 `SteamRoomConnection.Admission.cs`에 있고 호스트만이 관문입니다. 증명이나 `p2p.pw`/`p2p.jp`/`p2p.f`/`p2p.deny` 형식을 바꾸면 protocol.md 8.3/8.5와 `SteamAdmissionTests`의 고정 값을 같이 고칩니다.
- Steam 모드 테스트는 가짜 Steam(`FakeSteamNetwork`)으로 씁니다: dotnet은 `P2PNet.Core.Tests/Steam`(`SteamWorld`), Unity는 `SteamModePlayModeTests`. 실제 Steam이 필요한 확인은 `SteamworksLiveTests`에 두고, Steam이 없으면 Ignore로 끝나게 합니다.

### Source Generator (dotnet/P2PNet.SourceGen)
- netstandard2.0, Microsoft.CodeAnalysis.CSharp **4.3.0**으로 고정합니다(Unity가 로드할 수 있는 버전). 더 새 Roslyn API(`ForAttributeWithMetadataName` 등)는 쓰지 않습니다. 생성 코드는 C# 9로 컴파일되어야 합니다.
- 생성기를 바꾸면 `dotnet build dotnet/P2PNet.SourceGen -c Release`로 `Runtime/Unity/Plugins/SourceGen/P2PNet.SourceGen.dll`을 갱신하고 DLL도 함께 커밋합니다. `scripts/unity-test.sh`는 실행 전에 이 빌드를 자동으로 합니다. `.meta`(RoslynAnalyzer 라벨, 모든 플랫폼 비활성)는 손대지 마세요.
- 생성 코드가 쓰는 Unity 쪽 API(`NetworkBehaviour.SerializeNetworked/DeserializeNetworked/SendRpc/TryGetRpcMeta/InvokeRpc`, `NetConversions`)를 바꾸면 `P2PNet.SourceGen.Tests/GeneratorHarness.cs`의 스텁도 같이 바꿉니다.
- 새 타입 인코딩을 추가하면 `docs/architecture.md` 7.5 표와 Core 봇처럼 Unity가 아닌 피어의 인코딩을 같이 맞춥니다. RPC ID 규칙(`RpcIds.Compute`)과 생성기의 `RpcIdOf`는 항상 같아야 합니다.
- 진단 ID(P2PN001~)는 한 번 쓰면 의미를 바꾸지 않습니다. 새 진단에는 `DiagnosticTests`에 테스트를 추가합니다.

### 서버 (server/src)
- net10.0, nullable 켬, implicit usings, minimal API를 씁니다.
- 설정은 `appsettings*.json`과 환경변수(`Auth__JwtSigningKey` 형식)로 받습니다. 비밀값은 코드와 저장소에 넣지 않습니다. Production에서 필수 비밀값이 없으면 기동을 실패시킵니다.
- 비밀번호와 토큰 비교는 `CryptographicOperations.FixedTimeEquals`로 합니다. 랜덤 값은 `RandomNumberGenerator`로 만듭니다.
- 룸 상태는 룸별 lock으로 보호합니다. UDP 폴링 스레드와 HTTP 요청 스레드가 같은 룸에 동시에 접근합니다.
- 리버스 프록시 설정은 `Proxy` 섹션(`Http/ProxySupport.cs`, 기본 꺼짐)입니다. 켜면 `KnownProxies`/`KnownNetworks`와 loopback에서 온 `X-Forwarded-For/Proto/Host`만 적용합니다. `UseP2PNetProxySupport()`는 인증과 rate limiter보다 앞에 둬야 합니다. 모든 주소를 믿게 만드는 설정(`KnownIPNetworks` 비우기 등)은 넣지 마세요. 헤더 위조로 IP rate limit을 피할 수 있게 됩니다.
- 서버 테스트에서 클라이언트 IP가 필요하면 `ProxyTests`의 `RemoteAddressFilter`(IStartupFilter)처럼 `RemoteIpAddress`를 정합니다.
- 서버가 참조하는 파일이 늘면(새 프로젝트 참조 등) Dockerfile의 COPY 목록과 `.dockerignore`를 같이 고칩니다. `.dockerignore`는 Unity 런타임/테스트/샘플 폴더를 빼고 `Runtime/Protocol`만 컨텍스트에 남깁니다.

### 공통
- 패키지 버전은 `Directory.Packages.props`에서 고정합니다. csproj에는 버전을 쓰지 않습니다. Unity 쪽 LiteNetLib은 `2.1.4`로 고정합니다(OpenUPM).
- 식별자는 영어로 짓습니다. 코드 주석은 한국어로 씁니다.
- 문서는 영어로 씁니다. 한국어 번역(`README.ko.md`, `AGENTS.ko.md`, `docs/ko/`)은 영어 파일과 일대일로 대응합니다. 영어 문서를 바꾸면 같은 변경에서 한국어판도 고칩니다. `docs/agents/`는 한국어 번역이 없습니다.
- 새 동작에는 테스트를 추가합니다. 네트워크 동작은 가능하면 인프로세스 서버와 실제 LiteNetLib 소켓(loopback)으로 검증합니다.
- 프로토콜 와이어 포맷을 바꾸면 `docs/protocol.md`를 같이 갱신합니다. `ProtocolInfo.Version`은 첫 릴리스까지 1로 두고, 릴리스 뒤부터는 호환되지 않는 변경마다 올립니다.
- 네트워크 조건(지연, 지터, 손실)은 `LinkSettings.Simulated*`로 넣습니다. LiteNetLib 내장 시뮬레이션은 NuGet 릴리스 DLL에서 동작하지 않습니다.
- 설계를 바꾸면 `docs/architecture.md`를 같은 변경에서 갱신합니다. 사용자가 보는 동작(API, 설정, 오류, 서버 설정)이 바뀌면 `docs/guide/`의 해당 장과 `api-reference.md`도 같이 고칩니다. 확장 절차나 테스트 인프라가 바뀌면 `docs/dev/`를 고칩니다. 어느 경우든 `docs/agents/`의 해당 문서도 같이 맞춥니다.
