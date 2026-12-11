# 3. 테스트

[English](../../dev/03-testing.md)

## 테스트 계층

| 계층 | 위치 | 실행 | 다루는 것 |
|---|---|---|---|
| 서버 | `server/tests/P2PNet.Server.Tests` | `dotnet test` | REST, 인증, rate limit, 프록시, 룸 규칙(단위), 호스트 선정 |
| Protocol/Core | `dotnet/P2PNet.Core.Tests` | `dotnet test` | 직렬화, 제어 메시지, 로비 클라이언트, 멤버십, 링크(Direct/Relay), 복제, 예측, RPC, 씬, 마이그레이션. 인프로세스 서버와 실제 소켓 |
| Source Generator | `dotnet/P2PNet.SourceGen.Tests` | `dotnet test` | 생성 코드 컴파일과 실행, 진단 |
| Unity EditMode | `Tests/EditMode` | `scripts/unity-test.sh EditMode` | Unity 쪽 직렬화, 생성기 적용, 프리팹 ID와 베이커, 컴포넌트 상태, 인스턴스 슬롯 |
| Unity PlayMode | `Tests/PlayMode` | `scripts/unity-test.sh PlayMode --with-server` | NetworkManager와 실제 서버·소켓: Unity↔Core 봇, Unity↔Unity, 물리, 씬, 마이그레이션, 표현 컴포넌트 |

변경한 곳에 따라 돌릴 것:

- 서버만 고쳤으면 `dotnet test`. 참가/멤버십 동작을 바꿨으면 Core 테스트도 같이 돕니다(Core 테스트가 서버를 씀).
- Protocol/Core를 고쳤으면 `dotnet test`와 Unity 테스트 둘 다. 두 런타임에서 컴파일되고 동작해야 합니다.
- Unity 계층을 고쳤으면 Unity EditMode + PlayMode.
- 생성기를 고쳤으면 생성기 테스트와 Unity EditMode(생성 코드가 실제 Unity에서 컴파일되는지).

## 외부망 테스트 실행기

`scripts/external-test.sh`는 Unity 테스트 서버(18080/19050)와 다른 포트(18081/19051)로 개발 서버를 띄우고, Playit UDP와 Cloudflare HTTPS 터널을 연결합니다. 설치/계정 연결/CLI 검증은 [서버 운영](../guide/11-server-operations.md#개발용-외부망-테스트-playit-udp--cloudflare-https)에 있습니다.

```bash
python3 -m unittest discover -s scripts/tests -v
```

실행기 테스트는 UDP 터널 선택(로컬 주소/포트, 중복, PROXY protocol), 포트 충돌, 소유한 프로세스의 종료, HTTPS 터널 시작 실패 때 서버 정리를 검증합니다. 실서비스를 사용하는 검증은 별도로 공인 HTTPS 주소에서 로그인/룸 생성 후 두 CLI가 공인 UDP 주소를 통해 참가하고 Relay로 게임 데이터를 주고받는지 확인합니다. 직접 홀펀칭 성공 여부와 별도 외부 기기 접속 여부는 이 검증과 구분합니다.

## dotnet 테스트 인프라

### 서버: `TestServerFactory`

`WebApplicationFactory<Program>`입니다. 기본 설정: 앱 키 `test-app-key`, 고정 서명 키, rate limit 1000, UDP 포트 0(빈 포트).

```csharp
public class MyEndpointTests(TestServerFactory factory) : IClassFixture<TestServerFactory>
{
    [Fact]
    public async Task Me_ReturnsAccount()
    {
        using var client = factory.CreateClient();
        var login = await client.PostAsJsonAsync("/v1/auth/guest",
            new { appKey = TestServerFactory.AppKey, deviceId = "my-test-device-000001", displayName = "t" });
        var token = (await login.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("accessToken").GetString();
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", token);
        var me = await client.GetAsync("/v1/me");
        Assert.Equal(HttpStatusCode.OK, me.StatusCode);
    }
}
```

- 설정을 바꾸려면 `new TestServerFactory("Production", new Dictionary<string, string?> { ... })`를 `await using`으로 만듭니다(internal 생성자).
- DI를 더 바꾸려면 `factory.WithWebHostBuilder(b => b.ConfigureServices(...))`를 씁니다. 클라이언트 IP가 필요하면 `ProxyTests`의 `RemoteAddressFilter`(IStartupFilter)처럼 `RemoteIpAddress`를 정합니다.
- 시작 실패 검증: `Assert.ThrowsAny<Exception>(() => factory.CreateClient())`.
- 기기 ID는 테스트마다 다르게 쓰세요. 같은 계정은 rate limit과 룸 멤버십을 공유합니다.
- `RoomManagerTests`는 서버 없이 `RoomManager`를 직접 만들고 `ManualTimeProvider`로 시간을 조작합니다.

### Core: `InProcessServer`, `RoomFixture`, `TestLoop`

| 도우미 | 내용 |
|---|---|
| `InProcessServer` | 서버를 프로세스 안에 띄움. REST는 TestServer, UDP는 실제 loopback 빈 포트. 서버 연결 타임아웃 2초. `IClassFixture`로 공유 |
| `server.LoginAsync(deviceId, displayName)` | 로그인한 `LobbyClient` |
| `RoomFixture` | `HostRoom(device)`, `JoinAs(device, code)`, `WaitLinked(host, client, expected)`, `NewConnection(links)`. `Dispose`에서 연결 정리 |
| `TestLoop.Until(condition, description, pollers, timeout)` | 조건이 참이 될 때까지 poller(`session.Update`, `connection.Poll`)를 돌림. 기본 10초, 실패하면 `TimeoutException(description)` |
| `TestLoop.For(duration, connections)` | 정해진 시간 동안 돌림 |
| `ToyGame` (Prediction) | 결정적 예측 테스트용 게임: `MoveInput`, `Avatar`, `Ball` |
| `ToyObject`, `ToySpawner` (Replication) | 복제 테스트용 오브젝트 |

```csharp
public sealed class MyTests(InProcessServer server) : IClassFixture<InProcessServer>, IDisposable
{
    private readonly RoomFixture _room = new(server);

    public void Dispose() => _room.Dispose();

    [Fact]
    public async Task Guest_Joins_AndLinksDirectly()
    {
        var (host, code) = await _room.HostRoom("my-host-device-000001");
        var guest = await _room.JoinAs("my-guest-device-00001", code);
        _room.WaitLinked(host, guest, LinkType.DirectInternal);
        Assert.Equal(2, host.Room.PlayerCount);
    }
}
```

세션 테스트는 `NetworkSession`을 만들고 poller로 `session.Update`를 넘깁니다(`HostMigrationTests`, `SessionReplicationTests` 참고).

### 네트워크 조건

- `LinkSettings.SimulatedLatencyMs`, `SimulatedJitterMs`, `SimulatedLossPercent`를 씁니다. 게임 데이터(Direct/Relay)에만 적용하고, Reliable은 순서를 지키며 버리지 않습니다.
- `TransportSettings.SimulateLatency`/`SimulatePacketLoss`(LiteNetLib 내장)는 **NuGet 릴리스 DLL에서 동작하지 않습니다.** 쓰지 마세요.
- 펀칭 실패를 흉내 내려면 `LinkSettings.SuppressPunchForTesting = true`(대칭 NAT처럼 펀칭이 절대 성공하지 않음), Relay만 쓰려면 `ForceRelay = true`.

### Steam 모드: `FakeSteamNetwork`, `SteamWorld`

Steam 모드는 실제 Steam 없이 인메모리 가짜 Steam으로 테스트합니다. 서버도 소켓도 쓰지 않습니다.

| 도우미 | 위치 | 내용 |
|---|---|---|
| `FakeSteamNetwork`, `FakeSteamPlatform` | `Tests/Shared/FakeSteam.cs` (Core.Tests가 링크) | `ISteamPlatform`의 인메모리 구현. 사용자마다 로비 사본을 따로 두고, 콜백은 `Poll()` 안에서만 냅니다. 소유권 이전, 세션 요청/실패도 흉내 냅니다 |
| `network.Disconnect(user, lobbyDelaySeconds)` | | 크래시. 지연을 주면 Steam이 로비에서 늦게 빼는 상황 |
| `network.DropFromLobbies(user)`, `BreakSession(user, remote)` | | 로컬 Steam 연결 끊김, 일시적인 세션 실패 |
| `network.OwnerPicker`, `PingBetween`, `UnreliableLossPercent`, `FailNextCreate` | | 새 소유자 선택, 지연, 손실, 생성 실패 |
| `network.ForceLobbyData(lobby, key, value)` | | 소유자 검사를 건너뛰고 로비 데이터를 바꿈(변조된 데이터 방어 검증) |
| `platform.HoldCallbacks`, `Available`, `OverlayEnabled` | | Steam 응답 지연, Steam 꺼짐, 오버레이 없음 |
| `SteamWorld` | `Core.Tests/Steam/SteamWorld.cs` | 피어 묶음. `Host(name)`, `Join(name, host)`, `StartSession(peer)`, `Crash(peer)`, `Until(...)`, `Await(task)`, `AwaitError(task)` |
| `SteamPeer` | 같은 파일 | 이벤트 기록(`Events`, `MembersLeft`, `Migrations`, `Closed`, `Received` ...) |

- 모든 피어를 한 스레드에서 번갈아 폴링합니다. 로비 요청(Task)은 `await`하지 말고 `world.Await(task)`로 폴링하면서 기다립니다(요청은 폴링 안에서만 진행됨).
- 테스트 설정은 주기와 제한 시간을 짧게 잡습니다(`SteamWorld.Settings`: 재평가 0.05초, 호스트 제한 1.5초).
- 가짜 Steam의 동작을 실제 Steam과 다르게 가정하지 않도록, 실제 Steam에서 정해져 있지 않은 것(크래시 뒤 새 소유자)은 `OwnerPicker`로 여러 경우를 테스트합니다.

### 생성기: `GeneratorHarness`

- `GeneratorHarness.Run(source)`: 사용자 소스와 스텁(`UnityEngine` 타입, `NetworkBehaviour` 스텁, `NetConversions` 스텁)을 C# 9로 컴파일하고 생성기를 돌립니다. 결과의 `GeneratorDiagnostics`, `Errors`, `GeneratedText`, `Load()`(메모리에서 어셈블리 로드)를 씁니다.
- 반사 도우미로 생성된 프로퍼티를 읽고 쓰고, `TestSerialize()`/`TestDeserialize(bytes)`로 왕복을 확인합니다.
- `DiagnosticTests`: 진단 ID마다 `[Fact]` 하나. `AssertDiagnostic(result, "P2PN00x", "메시지 일부")`는 위치가 있는지도 확인합니다.
- Unity 쪽 API(`NetworkBehaviour`의 생성 코드용 멤버, `NetConversions`)를 바꾸면 스텁도 같이 바꿔야 합니다.

## Unity 테스트

### 어셈블리

| asmdef | 플랫폼 | 내용 |
|---|---|---|
| `P2PNet.Tests.EditMode` | Editor | `P2PNet.Editor`, LiteNetLib, Shared 참조 |
| `P2PNet.Tests.PlayMode` | 모두 | LiteNetLib, Shared 참조 |
| `P2PNet.Tests.Shared` | 모두(런타임) | 테스트용 MonoBehaviour. `UNITY_INCLUDE_TESTS`일 때만 컴파일 |

테스트용 MonoBehaviour는 반드시 `Tests/Shared`에 둡니다. Editor 전용 어셈블리의 MonoBehaviour는 `AddComponent`가 실패합니다. MonoBehaviour는 파일 이름과 클래스 이름이 같아야 합니다.

### Unity 테스트 실행기

`scripts/unity-test.sh`(`scripts/unity_test.py`):

```
scripts/unity-test.sh [EditMode|PlayMode|All] [--project PATH] [--filter NAME] [--batchmode] [--timeout SEC] [--with-server]
```

1. Source Generator Release 빌드(바뀐 게 없으면 증분 빌드라 빠름). 패키지의 생성기 DLL을 최신으로 맞춥니다.
2. 에디터 선택: `--project` → 환경 변수 `P2PNET_UNITY_PROJECT` → `manifest.json`에 `com.bonobo.p2pnet`이 있는 실행 중 에디터.
3. `AssetDatabase.Refresh` 후 컴파일이 끝날 때까지 기다립니다. 컴파일 오류가 있으면 출력하고 종료 코드 2.
4. 테스트를 비동기로 실행하고 상태를 폴링합니다. 실패가 있으면 종료 코드 1과 실패 메시지, 스택을 출력합니다.
5. 실행 중인 에디터가 없으면 `unity/` 프로젝트로 batchmode 실행. `--batchmode`로 강제할 수 있고, 같은 프로젝트가 에디터에 열려 있으면 실행되지 않습니다.

`--with-server`:

- 서버를 Debug로 빌드해서 REST `127.0.0.1:18080`, UDP `19050`, `Udp:PublicHost=127.0.0.1`, rate limit 1000으로 띄우고 끝나면 종료합니다. 로그는 `unity-logs/test-server.log`입니다.
- 그 포트에서 이미 서버가 돌고 있으면 그대로 씁니다.
- 이 포트는 `unity_test.py`의 `TEST_SERVER_*`와 `Tests/PlayMode/CoreBot.cs`의 `TestServer`에 같이 적혀 있습니다.
- 서버가 없으면 서버가 필요한 PlayMode 테스트는 `TestServer.Require()`에서 Ignore로 끝납니다.

도메인 리로드를 끈 프로젝트에서는 PlayMode를 한 번 돌린 뒤 다시 돌리면 테스트 목록이 비어 있습니다(0 tests). 실행기가 이를 감지하고 `RequestScriptReload` 후 한 번 더 돌립니다.

에디터 콘솔에 남은 오래된 CS 오류(파일을 쓰는 도중의 자동 컴파일)는 무시해도 됩니다. 현재 컴파일 상태는 실행기가 확인합니다.

### PlayMode 테스트 도우미

| 도우미 | 위치 | 내용 |
|---|---|---|
| `TestServer` | `CoreBot.cs` | 테스트 서버 주소와 앱 키, `Require()` |
| `CoreBot` | `CoreBot.cs` | Core로 만든 봇 피어. 호스트/클라이언트 모두 가능. Unity 테스트 behaviour와 같은 상태 레이아웃과 RPC를 손으로 구현 |
| `TestGameCallbacks` | `TestGameCallbacks.cs` | 콜백 기록(참가/이탈/종료 이유/씬/마이그레이션), 참가자마다 아바타 스폰, 고정 입력 |
| `NetworkManagerPlayModeTests.CreateManager()` | `NetworkManagerPlayModeTests.cs` | 테스트용 NetworkManager와 템플릿(mover 100, generated 101, body 102) |
| `CreatePeer(name, template)` | `.Presentation.cs` | Unity 피어를 하나 더 만듦(Unity↔Unity 테스트) |
| `WaitFor(condition, what)`, `WaitTask(task, what)` | `NetworkManagerPlayModeTests.cs` | 봇을 돌리며 프레임을 넘김. 기본 20초 |
| `TestSceneManager` | `.Scenes.cs` | Build Settings 없이 런타임 씬을 만드는 씬 로더 |
| `SteamModePlayModeTests.CreatePeer(name)` | `SteamModePlayModeTests.cs` | `Mode = Steam`, 가짜 Steam 사용자를 가진 NetworkManager. 서버 없이 돕니다 |
| `SteamworksLiveTests` | `SteamworksLiveTests.cs` | 실제 Steam(Facepunch.Steamworks 어댑터) 확인. Facepunch DLL이나 Steam 클라이언트가 없으면 Ignore. 계정 하나로 되는 것만 봄 |
| `ChatPlayModeTests` | `ChatPlayModeTests.cs` | 가짜 Steam 위의 Steam 모드 매니저 두 개 사이의 `NetworkTextChat`, `NetworkVoiceChat`(마이크 끔, `Voice.SendFrame`으로 프레임 전송) |

PlayMode 테스트를 쓸 때 주의할 점:

- **템플릿 GameObject는 `DontDestroyOnLoad`로 옮기고 비활성으로 둡니다.** 활성 씬에 두면 호스트가 세션을 시작할 때 씬 오브젝트로 잡혀 스폰됩니다.
- **피어마다 다른 기기 ID**를 씁니다(`manager.DeviceId = DeviceIdentity.NewDeviceId()`). 같은 계정이면 서버가 이전 연결을 끊습니다.
- **`Physics.Simulate`와 `Physics.simulationMode`는 전역입니다.** 한 프로세스에 Unity 피어가 여러 개면 물리가 중복으로 돕니다. 물리를 쓰지 않는 테스트는 모든 피어의 `SimulatePhysics`를 끕니다.
- **TearDown에서 클라이언트 피어를 호스트보다 먼저 내립니다.** 호스트가 먼저 나가면 마이그레이션이 일어나 다음 테스트에 영향을 줍니다.
- 회귀 테스트는 수정을 잠시 빼고 실패하는지 확인한 뒤 넣습니다.

### 빌드로 확인하기

자동 테스트가 못 잡는 문제(같은 빌드의 다중 인스턴스, PlayerPrefs, 실제 빌드 설정)는 플레이어 빌드로 확인합니다. 방법은 [5장 디버깅](05-debugging.md#플레이어-빌드로-확인하기)에 있습니다.
