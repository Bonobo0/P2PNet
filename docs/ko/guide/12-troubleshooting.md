# 12. 문제 해결

[English](../../guide/12-troubleshooting.md)

증상별로 원인과 해결 방법을 정리했습니다. 먼저 [디버깅 도구](#디버깅-도구)로 로그를 켜 두면 원인을 찾기 쉽습니다.

## 서버에 연결되지 않음

| 증상 | 원인 | 해결 |
|---|---|---|
| `network_error` + `Insecure connection not allowed` | `http://` 주소를 UnityWebRequest로 요청함. 릴리스 빌드에서 loopback이 아닌 `http://` 주소는 `Auto`/`HttpClient`여도 UnityWebRequest를 씁니다 | 운영은 `https://`를 쓰세요. 개발 서버는 에디터나 Development Build에서 `HttpBackend`를 `Auto`(기본) 또는 `HttpClient`로 두거나, Player Settings에서 HTTP를 허용합니다 |
| `network_error` (그 밖) | 서버가 꺼져 있음, `ServerUrl`이 틀림, 방화벽 | 기기에서 `ServerUrl` + `/healthz`에 접속해 봅니다. 휴대폰이나 다른 PC에서는 `127.0.0.1`이 그 기기 자신이므로 서버 PC의 LAN IP를 넣으세요 |
| `invalid_credentials` (`unknown appKey`) | 클라이언트 `AppKey`가 서버 `Auth:AppKeys`에 없음 | 값을 맞춥니다. Production 서버에는 `dev-app-key`가 없습니다 |
| `rate_limited` (429) | 같은 IP에서 로그인 10초에 10회, 같은 계정이 룸 요청 10초에 30회, 같은 IP에서 룸 참가 60초에 20회를 넘음, 또는 룸 비밀번호를 연속 5회 틀려 룸이 잠김 | 잠시 뒤 다시 시도합니다(`Retry-After`). 개발 서버라면 `RateLimits:*`를 늘립니다 |
| 서버가 시작하지 않음 | 서명 키 누락, 짧은 키, 프록시 설정 오류, 포트 사용 중 | [11장](11-server-operations.md#시작할-때-실패하는-경우) |

## 룸 참가 실패

| 증상 | 원인 | 해결 |
|---|---|---|
| 초대나 친구 목록으로 들어오다 `wrong_password` | 비밀번호 룸인데 비밀번호 없이 참가함(`SteamAutoJoinInvites`는 비밀번호 없이 참가) | `SteamAutoJoinInvites`를 끄고 `SteamJoinRequested`에서 `JoinSteamLobbyAsync(lobbyId, password)`를 부릅니다 |
| `friends_only` / `invite_only` | `FriendsOnly`/`Private` 룸인데 호스트나 멤버와 Steam 친구가 아님 | 룸 안의 누군가와 친구가 되거나, 호스트가 `SetSteamLobbyType`으로 종류를 바꿉니다 |
| Steam 모드에서 0.2.x와 0.3 플레이어가 같이 못 함 | Facepunch.Steamworks 어댑터로 바뀌면서 게임 데이터 형식이 바뀜 | 같은 P2PNet 버전의 빌드를 씁니다 |
| 같은 PC의 두 번째 인스턴스가 참가하면 방이 닫힘(`RoomClosed`), 또는 호스트가 `Replaced`로 끊김 | 두 인스턴스가 같은 기기 ID(같은 계정)를 씀 | 현재 버전은 인스턴스마다 다른 ID를 자동으로 씁니다. 오래된 빌드라면 다시 빌드하세요. 직접 관리한다면 `runner.DeviceId`를 인스턴스마다 다르게 넣습니다 |
| `timed out while joining the room (state: WaitingForRoom)` | 서버 UDP 포트에 닿지 못함 | UDP 9050이 열려 있는지, 참가 응답의 `udp.host`/`udp.port`가 외부에서 닿는 주소인지 확인합니다. 서버의 `Udp__PublicHost`를 지정하세요 |
| `timed out ... (state: Linking)` 또는 `(state: Handshaking)` | 호스트와 게임 링크를 만들지 못했거나 호스트가 응답하지 않음 | 호스트가 멈춰 있지 않은지(백그라운드에서 멈춤 → `RunInBackground`), `ForceRelay`로 Relay 경로가 되는지 확인합니다 |
| `InvalidTicket` | REST 참가 후 30초 안에 UDP로 들어오지 못함, 또는 같은 계정이 다른 곳에서 새 티켓을 받음 | 다시 참가합니다 |
| `ProtocolMismatch` | 클라이언트와 서버 버전이 다름 | 같은 버전으로 맞춥니다 |
| `room_full`인데 인원이 남아 보임 | 참가 예약(티켓 발급 후 30초)도 자리를 차지함 | 잠시 뒤 다시 시도합니다 |
| `too_many_rooms` | 아무도 들어오지 않은 룸을 한 계정이 3개 넘게 만듦(생성만 하고 연결 실패를 반복한 경우 등) | 60초 뒤 자동 정리됩니다. 연결 실패 원인을 먼저 해결하세요 |
| `too_many_rooms` (참가/생성) | 한 계정이 이미 룸 3개(`Rooms:MaxRoomsPerAccount`)에 들어가 있거나 예약 중 | 쓰지 않는 룸에서 나가세요. 끊긴 연결은 UDP 타임아웃 뒤 정리됩니다 |
| `room_not_found` | 코드가 틀렸거나 룸이 이미 닫힘(마지막 멤버가 나감) | 코드를 확인합니다 |

## Steam 모드

| 증상 | 원인 | 해결 |
|---|---|---|
| `steam_unavailable`, 메시지에 "needs a Steam platform" | Facepunch.Steamworks DLL이 없거나 어댑터(`P2PNet.Steam`)가 컴파일되지 않음 | Facepunch.Steamworks의 `Unity` 폴더를 `Assets/Plugins`에 복사합니다. Scripting Define Symbols(Standalone)에 `P2PNET_FACEPUNCH`가 있는지, 콘솔에 `P2PNet.Steam` 컴파일 오류가 없는지 봅니다 |
| `steam_unavailable`, "Steam is not running" / 콘솔에 `Steam could not be initialized` | Steam 클라이언트가 꺼져 있음, 로그인 안 함, App ID 없음 | Steam을 켜고 로그인합니다. `NetworkConfig.SteamAppId`를 정하거나 프로젝트 루트(빌드는 실행 파일 옆)에 `steam_appid.txt`를 둡니다 |
| 코드로 참가하면 `room_not_found` | 로비 종류가 `FriendsOnly`/`Private`, `AppKey`가 다름, 프로토콜 버전이 다름, 룸이 닫힘/가득 참 | 코드 참가는 `Public`/`Invisible` 로비만 됩니다. 두 빌드의 `AppKey`와 P2PNet 버전을 맞춥니다 |
| 같은 PC의 두 인스턴스가 서로 참가하지 못함 | Steam 계정이 같음 | 계정 두 개와 PC 두 대로 테스트합니다 |
| 초대 창이 안 뜸 | 에디터, 또는 오버레이가 꺼져 있음 | 빌드에서 확인합니다. Steam 설정에서 게임 중 오버레이를 켭니다 |
| 초대를 수락해도 참가하지 않음 | 씬에 `Mode = Steam`인 `NetworkManager`가 없음, `SteamAutoJoinInvites`가 꺼짐 | `NetworkManager`를 로비 씬에도 둡니다. 꺼 두었다면 `SteamJoinRequested`에서 `JoinSteamLobbyAsync`를 부릅니다 |
| 호스트가 꺼진 뒤 한참 멈췄다가 이어짐 | Steam이 끊긴 호스트를 로비에서 빼야 소유권이 넘어옴 | 정상입니다. `SteamHostTimeoutSeconds`를 넘기면 세션이 끝납니다 |

자세한 내용은 [13장 Steam 모드](13-steam.md)에 있습니다.

## 연결 품질

| 증상 | 원인 | 해결 |
|---|---|---|
| 항상 `Relay`로 연결됨 | NAT가 홀펀칭을 막음(대칭 NAT, 일부 모바일 망), `ForceRelay`가 켜짐, 기기 사이 UDP 차단 | `runner.Connection.Links.HostLink.Type`으로 확인합니다. Relay로도 게임은 동작하지만 지연이 서버 왕복만큼 늘어납니다 |
| 서버 로그에 `relay rate limit exceeded` | Relay 트래픽이 `Udp:Relay*` 한도를 넘음 | 오브젝트 상태를 줄이거나(양자화, SendRate) 서버 한도를 늘립니다 |
| 주기적으로 끊김 | 백그라운드 앱이 멈춤, 네트워크 전환 | `RunInBackground`를 켜 둡니다. 모바일에서 앱이 백그라운드로 가면 OS가 소켓을 멈출 수 있습니다 |

## 오브젝트와 동기화

| 증상 / 로그 | 원인 | 해결 |
|---|---|---|
| `unknown prefab id 0x...` | 클라이언트가 그 프리팹을 모름 | 모든 피어가 같은 빌드인지, 프리팹 테이블이 구워졌는지(**P2PNet → Rebake Prefab Tables**), 코드 등록 ID가 같은지 확인합니다 |
| `... is not a registered network prefab` (Spawn 예외) | 호스트가 그 프리팹을 모름 | 루트에 `NetworkObject`가 있는지, 테이블이 설정에 연결되었는지 확인합니다. 씬 인스턴스가 아니라 프리팹 에셋을 넘기세요 |
| 클라이언트에서 오브젝트가 원점에 있음 | `NetworkTransform`이 없음. `Spawn`의 위치 인자는 호스트에만 적용됨 | `NetworkTransform`을 붙입니다 |
| Update에서 옮긴 위치가 되돌아감 | `NetworkTransform`이 Tick 전에 시뮬레이션 값으로 되돌림 | `FixedUpdateNetwork`에서 옮기거나 `Teleport`를 씁니다 |
| 클라이언트에서 물체가 떨어지거나 떨림 | 프록시에서 로컬 물리가 움직임 | `NetworkRigidbody`를 붙입니다(프록시를 kinematic으로 고정) |
| `WriteState failed ... state is N bytes (max 900)` | 오브젝트 상태가 900바이트를 넘음 | 필드를 줄이거나 양자화하고, 큰 데이터는 여러 오브젝트로 나눕니다 |
| `ReadState failed ... Unexpected end of data` | 피어 사이 상태 레이아웃이 다름 | 같은 빌드인지, 컴포넌트 순서가 같은지, `WriteState`가 조건에 따라 다른 바이트 수를 쓰지 않는지 확인합니다 |
| `... was destroyed locally, but only the host can despawn` | 클라이언트가 네트워크 오브젝트를 `Destroy`함 | 호스트에게 RPC로 요청하고 호스트가 `Despawn`합니다 |
| 씬 오브젝트가 엉뚱한 오브젝트와 연결되거나 두 번 보임 | 피어 사이 씬 구성이 다름 | 같은 빌드를 쓰고, 로드 직후 씬 오브젝트 순서를 바꾸는 코드를 없앱니다 |
| 에디터와 빌드가 섞인 세션에서 클라이언트가 씬 오브젝트마다 `ReadState failed ... Unexpected end of data`를 한 번씩 남김 | 이전 버전 패키지: 씬 오브젝트 번호가 `GetRootGameObjects` 순서를 따랐는데, 이 순서가 에디터와 빌드에서 다름 | 패키지를 업데이트하고 플레이어를 다시 빌드합니다 |
| `RPC ... ignored: ... is not a spawned network object` | 스폰 전(또는 씬 오브젝트가 연결되기 전)에 RPC를 부름 | `Spawned()` 이후에 부릅니다 |
| `rpc ... is not allowed to call it (sources ...)` | 호출한 피어의 역할이 `Sources`에 없음 | `[Rpc(...)]`의 `Sources`를 확인합니다. 예: 호스트는 남의 캐릭터의 `InputAuthority`가 아닙니다 |
| `... has no RPC XXXXXXXX (peers built from different code?)` | 피어 코드가 다름(RPC 이름/타입 변경) | 같은 빌드로 맞춥니다 |
| 늦게 들어온 플레이어가 이전 이벤트를 모름 | RPC는 다시 보내지 않음 | 남아야 하는 값은 `[Networked]` 상태로 둡니다 |
| 씬을 바꾸면 캐릭터가 사라짐 | 스폰한 오브젝트는 씬과 함께 사라짐 | 프리팹에서 Persist Across Scenes를 켜거나 `OnSceneReady`에서 다시 스폰합니다 |

## 입력과 움직임

| 증상 | 원인 | 해결 |
|---|---|---|
| 입력이 전혀 반영되지 않음 | 콜백이 등록되지 않음, 오브젝트에 Input Authority가 없음 | `OnInput`을 가진 컴포넌트를 NetworkManager GameObject에 붙이거나 `AddCallbacks`로 등록합니다. `Spawn`에 `inputAuthority`를 넘겼는지 확인합니다 |
| 자기 캐릭터가 튀거나 뒤로 당겨짐 | 예측 결과가 호스트와 다름 | `runner.Session.Prediction.Mispredictions`가 계속 느는지 확인합니다. `Time.deltaTime` 대신 `Runner.DeltaTime`, `FixedUpdateNetwork` 밖 상태 변경, 양자화하지 않은 상태, 랜덤을 점검합니다([6장](06-input-and-prediction.md#예측되는-코드의-규칙)) |
| 점프가 두 번 되거나 가끔 안 됨 | "눌린 순간"을 입력에 담음, 짧은 탭을 놓침 | [버튼 처리](06-input-and-prediction.md#버튼-처리) 패턴을 씁니다 |
| 효과음이 여러 번 남 | 재시뮬레이션 중에 효과를 냄 | `if (Runner.IsForward)`로 감쌉니다 |
| 대각선 이동만 끊김 | 이전 버전 패키지의 버그(kinematic `MovePosition`이 한 Tick 걸러 취소됨) | 패키지를 업데이트합니다 |
| 남의 캐릭터가 뚝뚝 끊김 | 스냅샷 손실이 많거나 `SendRate`가 낮음 | `SendRate`를 확인하고, `Debug` 설정의 네트워크 시뮬레이션을 끕니다 |
| 호스트 창을 내리면 모두 멈춤 | 호스트가 백그라운드에서 멈춤 | `RunInBackground`를 켭니다(기본 켜짐) |

## 컴파일과 코드 생성

| 증상 | 원인 | 해결 |
|---|---|---|
| `RpcXxx`나 생성 프로퍼티가 없다는 오류 | 클래스가 `partial`이 아님(P2PN001), 또는 그 어셈블리에 생성기가 적용되지 않음 | `partial`을 붙입니다. asmdef를 쓰면 `P2PNet.Unity` 참조가 있어야 생성기가 적용됩니다 |
| `PlayerRef`, `BitWriter`, `LobbyException` 같은 타입을 못 찾음 | asmdef 참조 누락 | `P2PNet.Protocol`, `P2PNet.Core`, `P2PNet.Unity`를 모두 참조합니다 |
| `LiteNetLib` 관련 오류, 패키지 해석 실패 | OpenUPM 레지스트리가 없음 | `manifest.json`에 `scopedRegistries`를 추가합니다([1장](01-getting-started.md#2-패키지-설치)) |
| P2PN001~P2PN008 | 생성기 진단 | [5장 진단 목록](05-state-and-rpc.md#source-generator-진단) |
| 생성기가 아예 돌지 않음 | 생성기 DLL의 import 설정이 바뀜 | 패키지의 `Runtime/Unity/Plugins/SourceGen/P2PNet.SourceGen.dll`은 `RoslynAnalyzer` 라벨이 있어야 합니다. 패키지를 다시 받거나 Reimport합니다 |

## 에디터

| 증상 | 원인 | 해결 |
|---|---|---|
| 스크립트를 고친 뒤 플레이하면 로그인이 `deviceId must be 16-128 characters`로 실패하거나 씬 오브젝트가 동작하지 않음 | 이전 버전 패키지에서, 도메인 리로드를 끈 설정(Enter Play Mode Options)과 재컴파일이 겹쳐 런타임 필드가 빈 값으로 복원됨 | 패키지를 업데이트합니다 |
| 에디터와 빌드가 같은 계정으로 보임 | 에디터가 `DeviceId`를 코드로 같은 값을 넣음 | 기본값을 쓰면 에디터는 프로젝트 경로별 키를 씁니다 |
| 플레이 모드를 끝낸 뒤에도 물리가 멈춤 | 세션이 끝나지 않은 채 종료됨 | `Physics.simulationMode`는 세션 정리와 NetworkManager 파괴 때 되돌립니다. 이상하면 Project Settings에서 확인합니다 |

## 디버깅 도구

### 로그

- 설정의 `LogLevel`을 `Debug`로 두면 링크 협상, 세션 상태, 무시한 패킷까지 `[P2PNet]` 접두사로 콘솔에 나옵니다.
- 빌드의 로그 위치:
  - macOS: `~/Library/Logs/<회사 이름>/<제품 이름>/Player.log`
  - Windows: `%USERPROFILE%\AppData\LocalLow\<회사 이름>\<제품 이름>\Player.log`
- 서버 로그는 룸 생성, 참가, 이탈, 호스트 교체를 남깁니다([11장](11-server-operations.md#로그)).

### 런타임 정보

| 값 | 내용 |
|---|---|
| `runner.State` | `WaitingForRoom`, `Linking`, `Handshaking`, `Running`, `Stopped` |
| `runner.Connection.Links.HostLink` | 클라이언트의 호스트 링크 종류와 RTT(`Type`, `RttMs`) |
| `runner.ServerConnection.Control.ServerRttMs` | 서버와의 RTT (Server 모드. Steam 모드에서는 `ServerConnection`이 null) |
| `runner.Room.Members[p].Link` | 멤버별 호스트 링크 종류 |
| `runner.Session.Stats` | 스냅샷/입력 송수신 수, 바이트, 버린 패킷 수 |
| `runner.Session.Prediction` | 오예측, 재시뮬레이션, snap, 늦은 입력 |
| `runner.Session.Rpcs` | RPC 전송/전달/실행/거부/버림 |
| `runner.Session.TimeSync` | 클라이언트 시계 속도(`TimeScale`), 입력 여유 |
| `runner.Session.Interpolation` | 보간 기준 Tick(`RenderTick`)과 지연 |

샘플 로비 UI는 룸 코드, 역할, Tick, 오브젝트 수, 링크 종류와 RTT를 보여줍니다. 자기 UI에도 비슷한 디버그 표시를 두면 좋습니다.

### 네트워크 조건 재현

설정의 `SimulatedLatencyMs`, `SimulatedJitterMs`, `SimulatedLossPercent`로 지연, 지터, 손실을 넣을 수 있습니다([10장](10-configuration.md#debug)). `ForceRelay`로 Relay 경로만 테스트할 수 있습니다.

### CLI 피어

저장소의 CLI로 로비와 연결을 확인할 수 있습니다.

```bash
dotnet run --project dotnet/P2PNet.Cli -- list                     # 공개 룸 목록
dotnet run --project dotnet/P2PNet.Cli -- join K663VS --bot        # 룸에 참가
dotnet run --project dotnet/P2PNet.Cli -- --server https://p2pnet.example.com --app-key my-key login
```

룸 안에서 `/members`, `/links`, `/leave`, `/crash`(알리지 않고 끊기) 같은 명령을 쓸 수 있습니다. CLI는 Unity 게임의 오브젝트 상태를 해석하지 못하므로 로비, 링크, 마이그레이션 확인용입니다. 자세한 사용법은 [개발자 가이드: 디버깅](../dev/05-debugging.md#cli-피어)에 있습니다.
