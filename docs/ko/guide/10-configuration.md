# 10. 설정 레퍼런스

[English](../../guide/10-configuration.md)

## 설정 찾는 순서

`NetworkManager`는 `Awake`에서 다음 순서로 설정(`NetworkConfig`)을 찾습니다.

1. 인스펙터의 `Config` 필드에 넣은 에셋
2. `Resources/NetworkConfig` (메뉴 **P2PNet → Create Config Assets**가 만드는 위치)
3. 없으면 기본값으로 만든 임시 설정

- 에셋은 **Create → P2PNet → Network Config**로도 만들 수 있습니다.
- 빌드별로 다른 서버를 쓰려면 에셋을 여러 개 만들고 `Config` 필드로 고르거나, 세션 전에 코드로 바꿉니다(아래 [런타임에 바꾸기](#런타임에-바꾸기)).

## Mode

| 항목 | 기본값 | 뜻 |
|---|---|---|
| `Mode` | `Server` | `Server`: P2PNet 서버(REST 로비, 홀펀칭/Relay). `Steam`: Steam 로비와 Steam Datagram Relay, 서버 불필요 |

Steam 모드 전용 항목(`SteamAppId`, `SteamLobbyDistance`, `SteamAutoJoinInvites`, `SteamChannel`, `SteamHostTimeoutSeconds`)과 Steam 모드에서 쓰지 않는 항목은 [13장](13-steam.md#설정-항목)에 있습니다.

## Server

| 항목 | 기본값 | 뜻 |
|---|---|---|
| `ServerUrl` | `http://127.0.0.1:8080` | 서버 REST 주소. 운영에서는 `https://...` |
| `AppKey` | `dev-app-key` | 서버 `Auth:AppKeys`에 등록된 앱 키. 비밀값이 아니라 앱 식별자입니다. Steam 모드에서는 룸 검색 네임스페이스로 씁니다 |
| `HttpBackend` | `Auto` | 로비 REST에 쓸 HTTP 구현 |
| `RequestTimeoutSeconds` | 15 | REST 요청 하나의 시간 제한 |
| `ConnectTimeoutSeconds` | 20 | 룸 참가(UDP 연결, 링크, 핸드셰이크) 전체 시간 제한 |

`HttpBackend`:

| 값 | 동작 |
|---|---|
| `Auto` | `https://`면 UnityWebRequest, `http://`면 HttpClient(릴리스 빌드의 loopback이 아닌 주소는 제외, 아래 참고) |
| `UnityWebRequest` | 항상 UnityWebRequest. `http://`는 Player Settings의 **Allow downloads over HTTP**를 켜야 동작합니다 |
| `HttpClient` | .NET HttpClient(릴리스 빌드의 loopback이 아닌 `http://` 주소는 제외, 아래 참고) |

Unity 6의 기본 설정은 UnityWebRequest로 평문 HTTP를 막습니다. 그래서 개발 서버(`http://`)에서는 `Auto`가 HttpClient를 고릅니다.

단, 에디터도 Development Build도 아닌 릴리스 빌드에서 `ServerUrl`이 loopback(`127.0.0.1`, `localhost`, `::1`)이 아닌 `http://` 주소면 `Auto`와 `HttpClient`는 HttpClient를 쓰지 않습니다. 게스트 기기 ID와 토큰이 평문으로 나가기 때문입니다. 이때는 오류 로그(`plain http:// to a non-loopback host`)를 남기고 UnityWebRequest를 써서 Player Settings의 **Allow downloads over HTTP**를 따릅니다(기본값은 차단). 운영 빌드는 `https://`를 쓰세요.

## Player

| 항목 | 기본값 | 뜻 |
|---|---|---|
| `DefaultDisplayName` | 빈 값 | 표시 이름 기본값. 비우면 서버가 `Guest-xxxx`를 붙입니다. `runner.DisplayName`이 우선합니다 |

## Session

| 항목 | 기본값 | 범위 | 뜻 |
|---|---|---|---|
| `TickRate` | 30 | 1~120 | 시뮬레이션 Tick rate(Hz). **호스트 값**이 적용됩니다 |
| `SendRate` | 30 | 1~TickRate | 스냅샷 전송 rate(Hz). **호스트 값**이 적용됩니다. TickRate의 약수가 아니면 가장 가까운 Tick 간격으로 보냅니다 |
| `InputMarginTicks` | 2 | 0~30 | 클라이언트 입력이 호스트에 도착할 때 확보할 여유 Tick. 지터가 크면 늘립니다 |
| `MaxResimulationTicks` | 32 | 1~60 | 예측 보정에서 다시 실행할 최대 Tick 수. 넘으면 되돌리기 없이 맞춤 |
| `MigrationTimeoutSeconds` | 10 | 1 이상 | 호스트 교체 뒤 새 호스트와 다시 맞출 때까지 기다리는 시간 |

- 클라이언트는 호스트의 `TickRate`/`SendRate`를 따릅니다. 호스트가 바뀌면 새 호스트는 이전 호스트의 값을 이어서 씁니다.
- 나머지 항목은 각 피어 자신의 값입니다.

## Links

| 항목 | 기본값 | 뜻 |
|---|---|---|
| `ForceRelay` | false | 홀펀칭을 하지 않고 항상 서버 Relay를 씁니다. Relay 경로를 테스트할 때 씁니다 |
| `PunchTimeoutMs` | 3000 | 홀펀칭을 기다리는 시간. 넘으면 Relay로 폴백 |
| `DisconnectTimeoutMs` | 5000 | UDP 연결(서버, 직접 링크)을 끊김으로 판단하는 시간 |
| `LocalPort` | 0 | 로컬 UDP 포트. 0이면 OS가 고릅니다. 방화벽 규칙 때문에 고정해야 할 때만 씁니다 |

## Simulation

| 항목 | 기본값 | 뜻 |
|---|---|---|
| `SimulatePhysics` | true | 세션 동안 `Physics.simulationMode`를 `Script`로 바꾸고 Tick마다 `Physics.Simulate`를 부릅니다([7장](07-components.md#물리-시뮬레이션)) |
| `RunInBackground` | true | 창이 포커스를 잃어도 네트워크 루프가 멈추지 않도록 `Application.runInBackground`를 켭니다 |

`RunInBackground`를 끄면 백그라운드로 간 호스트가 멈춰서 다른 플레이어의 게임도 멈춥니다. 켜 두세요.

## Prefabs

| 항목 | 기본값 | 뜻 |
|---|---|---|
| `PrefabTable` | 없음 | 세션 시작 때 `runner.Prefabs`에 추가할 프리팹 테이블([4장](04-network-objects.md#프리팹-등록)) |

## Debug

| 항목 | 기본값 | 뜻 |
|---|---|---|
| `SimulatedLatencyMs` | 0 | 게임 데이터 수신 지연(ms). 양쪽에 주면 RTT는 약 2배 |
| `SimulatedJitterMs` | 0 | 추가 지터(0~ms). Unreliable 패킷에만 적용 |
| `SimulatedLossPercent` | 0 | 손실률(%, 0~50). Unreliable 패킷에만 적용 |
| `LogLevel` | `Info` | P2PNet 로그 수준(`Debug`, `Info`, `Warning`, `Error`). 로그는 `[P2PNet]` 접두사로 Unity 콘솔에 나옵니다 |

- 네트워크 조건 시뮬레이션은 Direct/Relay 게임 데이터에만 적용합니다. 서버 제어 연결에는 적용하지 않습니다.
- Reliable 메시지는 지연만 적용하고, 순서를 지키며, 버리지 않습니다.
- 개발 중에 `SimulatedLatencyMs = 75`, `SimulatedJitterMs = 10`, `SimulatedLossPercent = 2` 정도로 두고 플레이해 보면 실제 인터넷 환경의 예측 보정과 보간을 미리 볼 수 있습니다. **배포 빌드에서는 0으로 두세요.**

## NetworkManager 인스펙터

| 항목 | 기본값 | 뜻 |
|---|---|---|
| Config | 없음 | 쓸 설정 에셋. 비우면 Resources에서 찾음 |
| Dont Destroy On Load | true | 씬을 바꿔도 NetworkManager를 유지합니다(루트 오브젝트일 때만) |

`NetworkManager.Instance`는 처음 만들어진 NetworkManager를 가리킵니다. 한 씬에 여러 개를 둘 수 있지만(테스트용), 게임에서는 하나만 쓰세요.

## 런타임에 바꾸기

```csharp
// 세션을 시작하기 전에만 바꿀 수 있습니다. 에셋 자체를 고치지 않도록 복사본을 씁니다.
var config = Instantiate(runner.Config);
config.ServerUrl = "https://p2pnet.example.com";
config.SimulatedLatencyMs = 100;
runner.Config = config;
```

- 세션이 시작 중이거나 돌고 있을 때 `Config`를 바꾸면 `InvalidOperationException`입니다.
- `ServerUrl`이나 `HttpBackend`가 바뀌면 다음 로비 요청 때 HTTP 클라이언트를 새로 만들고 다시 로그인합니다.
- 설정 외에 코드로 정하는 값: `runner.DeviceId`, `runner.DisplayName`, `runner.SceneManager`, `runner.Prefabs`, `runner.SteamPlatform`.
- `Mode`도 세션 전에 바꿀 수 있습니다. 한 빌드에서 Server 모드와 Steam 모드를 번갈아 쓸 수 있습니다.
