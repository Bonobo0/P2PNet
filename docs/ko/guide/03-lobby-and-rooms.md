# 3. 로비와 룸

[English](../../guide/03-lobby-and-rooms.md)

룸 API는 모두 `NetworkManager`에 있습니다. 로그인이 필요하면 자동으로 하고, 룸에 들어가 세션이 시작될 때까지 기다린 뒤 완료되는 `Task`를 돌려줍니다.

이 장은 Server 모드 기준입니다. Steam 모드에서도 같은 API(비밀번호 포함)를 쓰지만 계정, 룸 종류, 초대, 일부 오류 코드가 다릅니다. 차이는 [13장 Steam 모드](13-steam.md)에 있습니다.

## 로그인과 게스트 계정

- 룸 API(`CreateRoomAsync`, `JoinRoomAsync`, `QuickJoinAsync`, `ListRoomsAsync`)는 로그인이 안 돼 있으면 먼저 게스트로 로그인합니다. 직접 부르려면 `await runner.LoginAsync()`를 씁니다.
- 게스트 계정은 서버가 **앱 키 + 기기 ID**로 만듭니다. 같은 앱 키와 기기 ID는 항상 같은 계정입니다.
- 토큰(기본 60분)이 만료되기 1분 전이거나 서버가 401을 돌려주면 한 번 다시 로그인합니다.

### 기기 ID (`runner.DeviceId`)

기본값은 처음 쓸 때 만든 128비트 랜덤 값(hex 32자)이고, PlayerPrefs에 저장해서 계속 씁니다.

| 실행 환경 | PlayerPrefs 키 |
|---|---|
| 빌드 (첫 번째 인스턴스) | `P2PNet.DeviceId` |
| 데스크톱 빌드를 동시에 여러 개 실행 | 두 번째부터 `P2PNet.DeviceId.1`, `.2`, … (최대 16개) |
| 에디터 | `P2PNet.DeviceId.<프로젝트 경로 해시>` |

- 같은 PC에서 여러 인스턴스를 띄워도 서로 다른 계정이 되게 하려는 규칙입니다. 한 계정은 한 룸에 한 번만 있을 수 있어서, 같은 계정으로 참가하면 서버가 이전 연결을 끊습니다.
- 인스턴스 번호는 loopback TCP 포트(앱 식별자로 정한 시작 포트부터 16개)를 listen해서 잡습니다. 앱이 끝나면(강제 종료 포함) OS가 포트를 풀어 주므로 다음 실행은 다시 첫 번째 ID를 씁니다.
- 16개를 넘게 띄우면 그 인스턴스는 저장하지 않는 임시 ID를 씁니다.
- 직접 정하려면 로그인 전에 `runner.DeviceId = "...";`(16~128자)를 넣습니다. 자기 계정 시스템의 ID를 쓰거나 테스트에서 매번 새 계정을 쓰고 싶을 때(`DeviceIdentity.NewDeviceId()`) 씁니다.
- **기기 ID는 게스트 계정의 비밀번호와 같습니다.** 화면에 보여주거나 다른 사람과 공유하지 마세요.

### 표시 이름 (`runner.DisplayName`)

- 우선순위: `runner.DisplayName` → 설정의 `DefaultDisplayName` → 서버가 붙이는 `Guest-xxxx`.
- 서버가 앞뒤 공백과 제어 문자를 지우고 32자로 자릅니다.
- 로그인한 뒤에 `DeviceId`나 `DisplayName`을 바꾸면, 다음 룸 API 호출 때 다시 로그인합니다.
- 룸 안의 이름은 `runner.GetPlayerName(player)`로 읽습니다. 참가할 때의 이름이 룸이 끝날 때까지 쓰입니다.

## 룸 만들기

```csharp
await runner.CreateRoomAsync(new CreateRoomOptions
{
    Name = "Friday party",
    MaxPlayers = 4,
    IsVisible = true,          // 목록과 빠른 참가에 나옴
    Password = null,
    Metadata = new Dictionary<string, string> { ["mode"] = "race", ["map"] = "canyon" },
});
Debug.Log("share this code: " + runner.Room.Code);
```

| 옵션 | 기본값 | 제한 |
|---|---|---|
| `Name` | `"{표시 이름}'s room"` | 제어 문자 제거, 32자 |
| `MaxPlayers` | 8 | 2~8 |
| `IsVisible` | true | 공개 목록/빠른 참가 노출 |
| `IsOpen` | true | false면 아무도 참가할 수 없음 |
| `Password` | 없음 | 64자 이하. 빈 문자열은 없음 |
| `Metadata` | 없음 | 16개 이하, 키 1~64바이트, 값 256바이트 이하, 합계 1024바이트 이하(UTF-8) |

- 룸을 만든 플레이어가 호스트가 됩니다. 완료 시점은 호스트로 세션이 시작된 뒤(`OnSessionStarted` 이후)입니다.
- 이름, 최대 인원, 비밀번호는 만든 뒤에 바꿀 수 없습니다. 공개/열림/메타데이터는 호스트가 바꿀 수 있습니다(아래 [룸 안에서](#룸-안에서)).
- 룸 코드는 6자리이고 헷갈리는 문자(0, O, 1, I)는 쓰지 않습니다.
- 서버 제한: 한 계정이 "아직 아무도 UDP로 들어오지 않은 룸"을 3개까지 만들 수 있고, 한 계정이 동시에 차지하는 룸(멤버인 룸, 참가 예약 중인 룸, 아직 아무도 들어오지 않은 생성 룸)도 3개까지입니다. 서버 전체 룸은 기본 10000개입니다. 넘으면 생성과 참가 모두 `too_many_rooms`입니다.

## 코드로 참가하기

```csharp
await runner.JoinRoomAsync("K663VS", password: null);
```

- 코드는 대소문자를 구분하지 않고, 공백과 `-`는 무시합니다.
- 완료 시점은 호스트와 링크를 만들고 핸드셰이크(Tick 동기화)가 끝난 뒤입니다.
- 비밀번호가 있는 룸은 다시 들어올 때도 비밀번호가 필요합니다.
- 강퇴된 계정은 그 룸이 살아 있는 동안 다시 들어올 수 없습니다(`banned`).

## 빠른 참가

조건에 맞는 공개 룸에 들어가고, 없으면 새로 만듭니다.

```csharp
await runner.QuickJoinAsync(new QuickJoinOptions
{
    Filter = new Dictionary<string, string> { ["mode"] = "race" },
    CreateIfNone = new CreateRoomOptions { Name = "Quick race", MaxPlayers = 6 },
});
bool iAmHost = runner.IsHost;   // 새로 만들었으면 호스트
```

- 후보: 공개(`IsVisible`)이고 열려 있고(`IsOpen`) 비밀번호가 없고 자리가 남은 룸 중, 메타데이터가 `Filter`와 **정확히 일치**하는 룸.
- 순서: 사람이 많은 룸 → 먼저 만들어진 룸.
- `CreateIfNone`이 null이고 맞는 룸이 없으면 `no_room_available` 오류입니다.
- 새로 만들 때는 `Filter` 항목을 메타데이터에 합치고, 공개/열림/비밀번호 없음으로 만듭니다. 그래서 다음 사람의 빠른 참가 대상이 됩니다.

## 공개 룸 목록

```csharp
var page = await runner.ListRoomsAsync(new RoomListQuery
{
    Filter = new Dictionary<string, string> { ["mode"] = "race" },
    Offset = 0,
    Limit = 20,   // 1~50
});
foreach (var room in page.Rooms)
    Debug.Log($"{room.Code} {room.Name} {room.PlayerCount}/{room.MaxPlayers} locked={room.HasPassword}");
```

- 목록에 나오는 룸: 공개, 열림, 자리 있음, 메타데이터 일치. 비밀번호 룸도 나옵니다(`HasPassword`).
- 정렬: 인원 많은 순 → 오래된 순. 전체 개수는 `page.Total`입니다.
- `PlayerCount`에는 아직 UDP로 들어오지 않은 참가 예약(티켓 발급 후 30초)도 포함됩니다.
- 목록은 조회 시점의 스냅샷입니다. 참가할 때 룸이 찼거나 닫혔을 수 있으니 오류를 처리하세요.

## 룸 안에서

`runner.Room`(`RoomView`)이 현재 룸 정보입니다. 서버가 보내는 제어 메시지로 계속 갱신됩니다.

| 멤버 | 내용 |
|---|---|
| `Code`, `Name`, `MaxPlayers` | 룸 정보 |
| `IsOpen`, `IsVisible`, `HasPassword`, `Metadata` | 속성 |
| `Host`, `LocalPlayer`, `IsHost` | 현재 호스트와 나 |
| `Members` | `PlayerRef` → `MemberInfo`(`DisplayName`, `AccountId`, `Link`). PlayerRef 순 |
| `PlayerCount` | 현재 멤버 수 |
| `Epoch` | 호스트가 바뀔 때마다 1씩 오르는 번호 |

- `runner.Players`: `OnPlayerJoined`를 받은 플레이어 목록입니다.
- `runner.LocalPlayer`, `runner.IsHost`, `runner.IsClient`: 이 피어의 역할입니다.
- 목록에서 고른 룸에 참가할 때는 `runner.JoinRoomAsync(room)`(`RoomSummary`)을 쓸 수 있습니다. Server 모드는 룸 코드로, Steam 모드는 로비 ID로 참가합니다.
- 호스트 전용 제어:
  - `runner.SetRoomProperties(isOpen: false)`: 게임을 시작하면 참가를 막는 식으로 씁니다. `isVisible`, `metadata`도 바꿀 수 있고, `metadata`는 **통째로** 바뀝니다. 모두에게 알려지고 로비 목록에도 바로 반영됩니다.
  - `runner.Kick(player)`: 강퇴합니다. 그 계정은 이 룸에 다시 들어올 수 없습니다.
  - 호스트가 아닌 피어가 부르면 서버가 거부하고 경고 로그(`server error NotHost`)가 남습니다.
- 룸을 떠날 때는 `runner.Shutdown()`을 부릅니다. 스폰된 네트워크 오브젝트는 모두 제거됩니다(씬에 배치된 오브젝트는 씬에 남음).
- `NetworkManager` 하나는 한 번에 세션 하나만 돌립니다. 세션 중에 다른 룸 API를 부르면 `InvalidOperationException`입니다. 먼저 `Shutdown()`하세요.

## 세션 수명과 콜백

```mermaid
sequenceDiagram
  participant G as 게임 코드
  participant M as NetworkManager
  participant S as 서버
  participant H as 호스트
  G->>M: JoinRoomAsync(code)
  M->>S: 게스트 로그인 (필요할 때)
  M->>S: POST /v1/rooms/join → 참가 티켓
  M->>S: UDP 제어 연결 (티켓 제출, 30초 안)
  S-->>M: RoomState (멤버, 호스트)
  M->>H: 링크 협상 (Direct 우선, Relay 폴백)
  M->>H: Hello
  H-->>M: SessionInfo (Tick rate, 현재 Tick, 씬)
  M-->>G: OnSessionStarted, OnPlayerJoined(기존 멤버와 자신)
  M-->>G: Task 완료
```

| 콜백 | 언제 | 누가 받나 |
|---|---|---|
| `OnSessionStarted` | 세션 Tick이 돌기 시작함 (호스트: 룸 생성 직후, 클라이언트: 핸드셰이크 후) | 모든 피어 |
| `OnPlayerJoined(player)` | 세션 시작 시 이미 있던 멤버(자신 포함)마다 한 번, 이후 들어온 멤버마다 한 번. 마이그레이션으로 다시 오지 않음 | 모든 피어 |
| `OnPlayerLeft(player)` | 멤버가 나감(이탈, 연결 끊김, 강퇴, 이전 호스트) | 모든 피어 |
| `OnInput(input)` | 순방향 Tick마다 로컬 입력 | 모든 피어 |
| `OnHostMigrated(becameHost)` | 호스트 교체가 끝남 | 모든 피어 |
| `OnSceneLoaded(scene)` / `OnSceneReady(scene)` | 씬 로드 완료 / 모두 로드 완료(호스트) | [8장](08-scenes.md) |
| `OnShutdown(reason)` | 시작된 세션이 끝남. 오브젝트는 이미 정리됨 | 그 피어 |
| `OnConnectFailed(error)` | 로그인, 룸 요청, 연결 중 하나가 실패함 | 그 피어 |

- 콜백 등록: `NetworkManager`와 같은 GameObject에 있는 `INetworkCallbacks` 컴포넌트는 `Awake`에서 자동 등록됩니다. 그 밖에는 `runner.AddCallbacks(obj)` / `RemoveCallbacks(obj)`로 등록합니다. `NetworkManager.Awake` 뒤에 `AddComponent`로 붙인 컴포넌트도 직접 등록해야 합니다.
- 모든 콜백은 메인 스레드에서 호출됩니다. 콜백 하나가 예외를 던져도 로그만 남기고 다른 콜백과 네트워크 루프는 계속 돕니다.
- 콜백 안에서 `runner.Shutdown()`을 불러도 됩니다. 이번 프레임의 네트워크 처리가 끝난 뒤 정리합니다.

### 시간 제한과 취소

- 참가 전체(UDP 연결, 링크, 핸드셰이크)는 `ConnectTimeoutSeconds`(기본 20초) 안에 끝나야 합니다. 넘으면 `NetworkConnectException("timed out while joining the room (state: ...)")`입니다.
- 참가 티켓은 30초 동안만 유효합니다.
- 룸 API에 `CancellationToken`을 넘기거나 참가 중에 `runner.Shutdown()`을 부르면 참가를 취소합니다. 이때 `Task`는 취소(`OperationCanceledException`)로 끝나고 `OnConnectFailed`는 오지 않습니다.
- `runner.IsStarting`: 참가 중인지 알려줍니다. UI 버튼을 막을 때 씁니다.

## 오류 처리

```csharp
try
{
    await runner.JoinRoomAsync(code, password);
}
catch (LobbyException ex) when (ex.ErrorCode == "wrong_password")
{
    ShowPasswordPrompt();
}
catch (LobbyException ex)
{
    ShowError($"{ex.ErrorCode}: {ex.Message}");      // REST 단계 실패
}
catch (NetworkConnectException ex)
{
    ShowError($"could not connect ({ex.Code}): {ex.Message}");   // UDP 단계 실패
}
catch (OperationCanceledException)
{
    // 사용자가 취소함
}
```

### `LobbyException.ErrorCode` (REST 단계)

| 코드 | HTTP | 뜻 |
|---|---|---|
| `room_not_found` | 404 | 코드에 맞는 룸이 없음(잘못된 코드, 이미 닫힌 룸) |
| `wrong_password` | 403 | 비밀번호가 틀림 |
| `banned` | 403 | 이 룸에서 강퇴된 계정 |
| `room_full` | 409 | 자리가 없음(참가 예약 포함) |
| `room_closed` | 409 | 호스트가 참가를 막음(`IsOpen = false`) |
| `no_room_available` | 404 | 빠른 참가에 맞는 룸이 없고 `CreateIfNone`도 없음 |
| `too_many_rooms` | 429 | 룸 생성 한도 초과, 또는 계정이 차지한 룸 수 한도 초과 |
| `rate_limited` | 429 | 요청이 너무 많음, 또는 비밀번호를 너무 많이 틀려 룸이 잠김. 잠시 뒤 다시 시도 |
| `invalid_request` | 400 | 입력 값 오류(메시지에 이유) |
| `invalid_credentials` | 401 | 앱 키가 서버에 등록되지 않음 |
| `unauthorized` | 401 | 토큰이 유효하지 않음 |
| `network_error` | 0 | 서버에 닿지 못함(주소, 방화벽, 서버 꺼짐, 시간 초과) |
| `invalid_response` | 200 | 서버 응답 형식이 예상과 다름(버전 불일치 등) |

`LobbyException.StatusCode`에 HTTP 상태(네트워크 오류면 0)가 들어 있습니다.

### `NetworkConnectException.Code` (UDP 단계)

| 코드 | 뜻 |
|---|---|
| `InvalidTicket` | 참가 티켓이 만료되었거나 이미 쓰였음 |
| `RoomFull` | UDP로 들어가는 순간 자리가 없었음 |
| `RoomClosed` | UDP로 들어가는 순간 룸이 사라졌음 |
| `ProtocolMismatch` | 클라이언트와 서버의 프로토콜 버전이 다름 |
| `Kicked` | 강퇴된 계정 |
| `None` | 연결이 끊겼거나 시간 초과(메시지 참고). UDP 포트가 막혔을 때도 여기에 해당 |

### `ShutdownReason` (세션이 시작된 뒤 끝난 이유)

| 값 | 뜻 |
|---|---|
| `Requested` | 앱이 `Shutdown()`을 부름 |
| `Disconnected` | 서버와 연결이 끊김(네트워크 오류, 타임아웃) |
| `Kicked` | 호스트가 강퇴함 |
| `ServerShutdown` | 서버가 종료됨 |
| `MigrationFailed` | 호스트 교체 뒤 새 호스트와 다시 연결하지 못함 |
| `Replaced` | 같은 계정(같은 기기 ID)의 다른 연결이 이 룸에 들어옴 |

## LobbyClient를 직접 쓰기

`runner.Lobby`는 REST 클라이언트(`LobbyClient`)입니다. 티켓을 직접 받아서 세션을 시작할 수 있습니다.

```csharp
var ticket = await runner.Lobby.JoinByCodeAsync(code);   // 로그인은 미리 해 둬야 합니다.
await runner.StartAsync(ticket);                          // 30초 안에
```

- 외부 인증을 쓸 때 이 경로가 필요합니다. 자체 로그인으로 받은 P2PNet 토큰을 `runner.Lobby.SetSession(new AuthSession { AccessToken = token, ... })`로 넣고, 룸 요청은 `runner.Lobby`로 한 뒤 `StartAsync(ticket)`를 부릅니다. `CreateRoomAsync` 같은 `NetworkManager` 룸 API는 게스트 로그인을 다시 하므로 쓰지 마세요. 서버 쪽 설정은 [11장](11-server-operations.md#외부-인증-연동)에 있습니다.
- `SetSession`으로 넣은 토큰은 자동으로 갱신되지 않습니다. 만료되면 다시 받아서 넣어야 합니다.
- HTTP 구현은 설정의 `HttpBackend`로 고릅니다([10장](10-configuration.md#server)).
