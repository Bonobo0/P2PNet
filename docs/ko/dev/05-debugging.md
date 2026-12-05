# 5. 디버깅

[English](../../dev/05-debugging.md)

## 로그

| 어디 | 켜는 법 | 출력 |
|---|---|---|
| Unity | `NetworkConfig.LogLevel = Debug` | `[P2PNet]` 접두사로 Unity 콘솔/Player.log |
| CLI | `--verbose` | `[Debug] ...` 콘솔 |
| Core 직접 사용 | `P2PLog.MinLevel = P2PLogLevel.Debug; P2PLog.Sink = (l, m) => Console.WriteLine(m);` | Sink로 |
| 서버 | `Logging__LogLevel__Default=Debug` | stdout |

- `P2PLog.Sink`의 기본값은 null이라 아무것도 출력하지 않습니다. Sink가 던진 예외는 삼킵니다.
- Debug 수준에서 나오는 것: 무시한 게임 패킷(`invalid game message from ...`), 거부한 RPC, 제어 연결 상태, 서버의 UDP 소켓 오류.
- Info 수준: 링크 변경(`link [Player:1]: Direct(...)`), 세션 시작, 참가/재참가, 씬 로드, 마이그레이션.

## CLI 피어

`dotnet/P2PNet.Cli`는 Core로 만든 헤드리스 클라이언트입니다. 로비, 링크, 마이그레이션, 네트워크 조건을 Unity 없이 확인할 수 있습니다.

```
p2pnet-cli [options] <command> [args]

Commands:
  login                               게스트 로그인 후 계정 정보 출력
  list   [--meta k=v]... [--limit N]  공개 룸 목록 (--offset N도 가능)
  create [--room-name N] [--max N] [--private] [--closed] [--password P] [--meta k=v]...
  join   <CODE> [--password P]
  quick  [--meta k=v]... [--create] [--max N]
```

| 옵션 | 뜻 |
|---|---|
| `--server URL` | 서버 REST 주소 (기본 `http://localhost:8080`, env `P2PNET_SERVER`) |
| `--app-key KEY` | 앱 키 (기본 `dev-app-key`, env `P2PNET_APP_KEY`) |
| `--profile NAME` | 로컬 신원 프로필. 프로필마다 다른 게스트 계정(`~/.p2pnet-cli/<NAME>.device`) |
| `--name NAME` | 표시 이름 (기본 프로필 이름) |
| `--no-stay` | 룸에 들어가지 않고 티켓만 출력 |
| `--force-relay` / `--force-direct` | Relay만 / Relay 폴백 없음 |
| `--latency MS`, `--jitter MS`, `--loss PCT` | 네트워크 조건 시뮬레이션 |
| `--tick-rate HZ` | 호스트 Tick rate |
| `--show-sync` | 1초마다 Tick 동기화 상태 출력 |
| `--bot` | 자기 아바타를 자동 입력으로 움직임 |
| `--verbose` | Core 디버그 로그 |

룸 안의 명령:

| 입력 | 동작 |
|---|---|
| 그냥 텍스트 | 채팅(호스트를 거쳐 전달) |
| `/members`, `/links` | 멤버 목록, 서버 RTT와 게임 링크 |
| `/open on\|off`, `/visible on\|off`, `/meta k=v` | 룸 속성 변경(호스트) |
| `/kick <id>` | 강퇴(호스트) |
| `/sync` | Tick 동기화 상태 |
| `/objects` | 오브젝트와 트래픽 |
| `/spawn N`, `/despawn` | 움직이는 오브젝트 스폰/제거(호스트) |
| `/move -1\|0\|1` | 아바타 방향 |
| `/leave` | 정상 이탈 |
| `/crash` | 알리지 않고 소켓 닫기(서버 타임아웃으로 감지) |

종료 코드: 0 성공, 1 로비 오류(`error: code (status): message`), 2 사용법 오류. Ctrl+C는 `/leave`를 보냅니다.

CLI의 오브젝트(`ToyWorld`: prefab 1 mover, 2 avatar)는 CLI끼리만 의미가 있습니다. Unity 게임의 룸에 들어가면 멤버십, 링크, 채팅이 아닌 게임 오브젝트는 해석하지 못합니다(호스트 쪽에서는 CLI 플레이어의 아바타가 정상적으로 스폰됩니다).

자주 쓰는 조합:

```bash
# Relay 경로와 지연 확인
p2pnet-cli create --profile a --force-relay --latency 80 --jitter 15 --loss 3 --show-sync
p2pnet-cli join <CODE> --profile b --bot --show-sync

# 마이그레이션: 호스트(a)에서 /crash 또는 /leave → b가 호스트가 됨
```

## 통계

| 객체 | 위치 | 내용 |
|---|---|---|
| `SessionStats` | `session.Stats` | 스냅샷 전송/수신, 입력 전송/수신, 바이트, 이전 epoch로 버린 패킷, 잘못된 패킷 |
| `PredictionStats` | `session.Prediction` | 오예측, 재시뮬레이션 Tick, snap, 늦은/반복 입력, 클라이언트 상태 적용, 권한 요청 승인/거부 |
| `RpcStats` | `session.Rpcs` | 전송, 수신, 전달, 실행, 거부, 버림, 보관 |
| 복제 | `session.FullSnapshotsSent`, `DeltaSnapshotsSent`, `SnapshotsMissingBaseline` | 전체/델타 스냅샷 수 |
| `ClientTimeSync` | `session.TimeSync` | 시계 속도(`TimeScale`), 입력 여유(`SmoothedMargin`, `LastMargin`), 재동기화 수 |
| `InterpolationClock` | `session.Interpolation` | `RenderTick`, `LatestTick`, `DelayTicks`, `JitterTicks` |
| `PeerLinkManager` | `connection.Links` | 링크 종류, RTT, `SimulatedDrops` |
| `UdpServerStats` | `UdpServer.Stats` (서버, 테스트용) | Relay 패킷/바이트, 한도 초과로 버린 수, 제어 메시지 버림, NAT introduce 수 |

조사 요령:

- **캐릭터가 튐**: 클라이언트에서 `Prediction.Mispredictions`, `Snaps`를 봅니다. 가만히 있을 때도 늘면 결정적이지 않은 코드나 양자화하지 않은 상태가 있습니다. 호스트의 `LateInputs`가 늘면 `InputMarginTicks`가 부족합니다.
- **대역폭**: 호스트의 `Stats.BytesSent`를 시간으로 나눕니다. `DeltaSnapshotsSent` 대비 `FullSnapshotsSent`가 많으면 ack가 자주 끊기는 것입니다(손실, 베이스라인 없음).
- **RPC가 안 옴**: `Rpcs.Denied`(권한), `Dropped`(대상 없음, 다른 코드), `Buffered`(스폰 전 도착).
- **링크**: 클라이언트의 `Links.HostLink`와 로그의 `link ...: Relay(...)` → `Direct(...)` 전환을 봅니다.

## 네트워크 조건 시뮬레이션

- 게임 데이터: `LinkSettings.Simulated*`(Unity는 `NetworkConfig`의 Debug 항목, CLI는 `--latency/--jitter/--loss`). `LinkConditioner`가 수신 쪽에서 지연/지터/손실을 넣습니다. Reliable은 지연만 넣고 순서를 지킵니다.
- LiteNetLib 내장 시뮬레이션(`TransportSettings.Simulate*`)은 NuGet 릴리스 DLL에서 동작하지 않습니다.
- 펀칭 실패: `LinkSettings.SuppressPunchForTesting`(코드) 또는 `ForceRelay`.

## 실행 중인 Unity 에디터 다루기

Unity CLI(`unity`)로 실행 중인 에디터에 명령을 보낼 수 있습니다(테스트 호스트 프로젝트에 `com.unity.pipeline` 필요).

```bash
export PATH="$HOME/.unity/bin:$PATH"
U() { unity command "$@" --no-banner --format json --project-path /path/to/test-project; }   # zsh는 변수 속 옵션을 나누지 않으므로 함수로 씁니다.
U console --level warning --tail 30        # 콘솔 로그
U console_status                            # 컴파일 상태 (groundTruth.compilationFailed)
U eval --code 'return UnityEditor.EditorApplication.isPlaying;'
```

- 콘솔에는 이전 컴파일의 오래된 오류가 남아 있을 수 있습니다. 현재 컴파일 결과는 `console_status`의 `compilationFailed`로 판단하세요.
- 문서의 코드 예제를 바꿨다면, 테스트 호스트 프로젝트에 임시 폴더로 넣어 컴파일되는지 확인하고 지웁니다. 이 방법으로 생성기 버그(프로퍼티 이름이 클래스 이름과 같을 때 CS0542)를 찾았습니다.

- `eval`은 메인 스레드에서 약 5초 제한이 있습니다. 오래 걸리는 작업(플레이어 빌드 등)은 `EditorApplication.delayCall`에 넣고 결과를 파일로 남긴 뒤 폴링합니다.
- 플레이 모드 제어: `EditorApplication.EnterPlaymode()` / `ExitPlaymode()`.

## 플레이어 빌드로 확인하기

같은 빌드의 다중 인스턴스, PlayerPrefs, 빌드 설정에 따른 동작은 에디터 테스트로 드러나지 않습니다. 빌드를 여러 개 띄워 확인합니다.

- 헤드리스 실행(macOS): `Game.app/Contents/MacOS/<실행 파일> -batchmode -nographics -logFile /tmp/a.log`. 명령줄 인자는 `System.Environment.GetCommandLineArgs()`로 읽을 수 있으므로, 검증용 임시 스크립트로 자동 호스트/참가를 넣고 검증 뒤 지웁니다.
- GUI로 두 번째 인스턴스 열기(macOS): `open -n Game.app`.
- 로그: macOS `~/Library/Logs/<회사>/<제품>/Player.log` (이전 실행은 `Player-prev.log`).
- PlayerPrefs(macOS):
  - 빌드: `~/Library/Preferences/<bundle id>.plist`
  - 에디터: `~/Library/Preferences/unity.<회사>.<제품>.plist`
  - 기기 ID 키: `P2PNet.DeviceId`, 인스턴스별 `P2PNet.DeviceId.<n>`, 에디터 `P2PNet.DeviceId.<경로 해시>`
- 앱 복사본(`Game 복사본.app`)은 bundle id가 같아서 PlayerPrefs를 공유합니다.
