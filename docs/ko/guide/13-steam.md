# 13. Steam 모드

[English](../../guide/13-steam.md)

Steam 모드는 P2PNet 서버 없이 Steam만으로 멀티플레이를 하는 운영 모드입니다. 룸은 Steam 로비이고, 게임 데이터는 Steam Datagram Relay(SDR)로 오갑니다. 세션, 오브젝트, 예측, RPC, 씬, 호스트 마이그레이션은 서버 모드와 똑같이 동작하고 게임 코드도 같습니다.

| | Server 모드 (기본) | Steam 모드 |
|---|---|---|
| 룸 생성/목록/참가 | P2PNet 서버 REST | Steam 로비 (ISteamMatchmaking) |
| 계정 | 게스트(앱 키 + 기기 ID) | Steam 계정 |
| 게임 데이터 | UDP 직접 연결(홀펀칭), 실패하면 서버 Relay | Steam Datagram Relay (ISteamNetworkingMessages) |
| 호스트 선정 | 서버 | Steam 로비 소유자 |
| 초대 | 룸 코드 공유 | Steam 초대, 친구 목록의 "게임 참가", 룸 코드 |
| 필요한 것 | P2PNet 서버 | Steamworks.NET 패키지, 실행 중인 Steam 클라이언트 |

모드는 `NetworkConfig.Mode`로 고릅니다. 한 빌드에서 두 모드를 다 쓸 수 있고, 세션을 시작하기 전에 바꿀 수 있습니다.

## 게임 프로젝트에 적용하기

기존 P2PNet 게임 프로젝트를 Steam 모드로 돌리려면 아래를 순서대로 합니다.

### 1. Steamworks.NET 패키지 추가

`Packages/manifest.json`의 OpenUPM 레지스트리 `scopes`와 `dependencies`에 추가합니다.

```json
{
  "scopedRegistries": [
    {
      "name": "OpenUPM",
      "url": "https://package.openupm.com",
      "scopes": ["com.revenantx.litenetlib", "com.rlabrecque.steamworks.net"]
    }
  ],
  "dependencies": {
    "com.revenantx.litenetlib": "2.1.4",
    "com.rlabrecque.steamworks.net": "2025.165.0"
  }
}
```

- 패키지가 들어오면 Steamworks.NET의 에디터 스크립트가 Standalone 빌드 대상에 `STEAMWORKS_NET` 스크립팅 심볼을 넣고, 프로젝트 루트(`Assets`의 상위 폴더)에 `steam_appid.txt`(내용 `480`)를 만듭니다.
- P2PNet의 Steam 어댑터(`P2PNet.Steam` 어셈블리)는 이 패키지가 있을 때만 켜집니다. 패키지가 없는 프로젝트에서는 Steam 관련 코드가 로드되지 않고, Server 모드는 그대로 동작합니다.
- 지원 대상은 에디터와 데스크톱 플레이어(Windows, macOS, Linux)입니다.

### 2. P2PNet 패키지 갱신

- 소스 패키지(git URL, `file:` 경로): 패키지를 새 버전으로 올리면 됩니다.
- 바이너리(DLL) 패키지: P2PNet 저장소에서 `scripts/pack-unity-dll.sh --install <게임 프로젝트>`를 다시 실행합니다. `Runtime/P2PNet.Steam.dll`이 추가됩니다. 이 DLL은 `STEAMWORKS_NET` 심볼이 있을 때만 로드됩니다.
- 패키지를 바꾼 뒤 Steam 모드에서 `steam_unavailable` 오류에 "needs a Steam platform"이 나오면 어댑터가 로드되지 않은 것입니다. Player Settings의 Scripting Define Symbols(Standalone)에 `STEAMWORKS_NET`이 있는지 확인합니다.

### 3. App ID

- 자기 Steam App ID가 있으면 `steam_appid.txt`의 숫자를 바꿉니다. 없으면 `480`(Spacewar, Valve의 공용 테스트 App ID)으로 개발할 수 있습니다.
- 파일을 만들거나 바꾼 뒤에는 **에디터를 다시 시작**합니다.
- 개발용 빌드를 Steam을 거치지 않고 직접 실행할 때는 실행 파일 옆에도 `steam_appid.txt`를 둡니다. Steam으로 배포하는 빌드에는 넣지 않습니다.
- `480`은 모든 개발자가 같이 쓰는 App ID입니다. P2PNet은 `NetworkConfig.AppKey`를 검색 네임스페이스로 써서 다른 게임의 로비와 섞이지 않게 합니다. `AppKey`를 게임 고유 값으로 바꾸세요.

### 4. 설정

`NetworkConfig` 에셋에서 `Mode`를 `Steam`으로 바꾸고 `AppKey`를 정합니다. 코드로 바꿀 수도 있습니다.

```csharp
var config = Instantiate(runner.Config);
config.Mode = NetworkMode.Steam;
config.AppKey = "my-game";
runner.Config = config;        // 세션을 시작하기 전에만
```

Steam 모드에서 쓰지 않는 항목은 [아래](#설정-항목)에 있습니다.

### 5. 코드에서 바꿀 곳

룸 API(`CreateRoomAsync`, `JoinRoomAsync(code)`, `QuickJoinAsync`, `ListRoomsAsync`, `Shutdown`, `SetRoomProperties`, `Kick`)와 콜백은 그대로 씁니다. 아래만 확인합니다.

| 항목 | 내용 |
|---|---|
| `runner.Connection`의 타입 | `RoomConnection`에서 `IRoomConnection`으로 바뀌었습니다. `Connection.Room`, `Connection.Links.HostLink`, `Connection.Links.SimulatedDrops`는 그대로 됩니다. 서버 전용 정보(`Control.State`, `Control.ServerRttMs`, `Transport`)는 `runner.ServerConnection`으로 읽습니다(Steam 모드에서는 null) |
| `LinkType` | `LinkType.Steam`이 추가됐습니다. `LinkType`으로 `switch`하는 UI 코드에 경우를 추가합니다 |
| 비밀번호 | Steam 모드는 룸 비밀번호가 없습니다. `CreateRoomOptions.Password`나 `JoinRoomAsync`의 `password`를 주면 `invalid_request`입니다. 비공개 룸은 `SteamLobbyType`과 초대로 만듭니다 |
| 표시 이름, 기기 ID | Steam 닉네임과 Steam 계정을 씁니다. `runner.DisplayName`, `runner.DeviceId`, `DefaultDisplayName`은 쓰이지 않습니다 |
| 룸 목록에서 참가 | `runner.JoinRoomAsync(room)`(`RoomSummary`를 넘기는 오버로드)을 쓰면 두 모드에서 다 동작합니다 |
| 초대 UI | `runner.OpenSteamInviteDialog()` 버튼을 추가합니다([초대](#초대)) |
| 자체 Steam 초기화 | 게임이 이미 `SteamAPI.Init`을 하고 있으면(SteamManager 등) P2PNet은 그것을 그대로 쓰고 종료할 때 Steam을 내리지 않습니다. 게임 쪽 초기화가 P2PNet보다 먼저 실행되게 하세요. 초기화하지 않았으면 P2PNet이 합니다 |

### 6. 확인하기

- 한 PC에서는 Steam 계정이 하나라서 혼자서는 룸 생성, 룸 목록, 호스트 플레이까지만 확인할 수 있습니다.
- 참가, 초대, 호스트 교체를 보려면 **Steam 계정 두 개와 PC 두 대**가 필요합니다. 초대를 쓰려면 두 계정이 Steam 친구여야 합니다.
- 자기 App ID를 쓰면 두 계정 모두 그 앱을 가지고 있어야 합니다. `480`은 모든 계정이 쓸 수 있습니다.

## 룸 만들기와 참가하기

```csharp
await runner.CreateRoomAsync(new CreateRoomOptions
{
    Name = "Friday party",
    MaxPlayers = 4,
    SteamLobbyType = SteamLobbyType.Public,     // 기본값
    Metadata = new Dictionary<string, string> { ["mode"] = "race" },
});
string code = runner.Room.Code;       // 6자리 코드. 서버 모드와 같은 형식
ulong lobby = runner.SteamLobbyId;    // Steam 로비 ID

await runner.JoinRoomAsync("K663VS");             // 코드로 참가
await runner.JoinSteamLobbyAsync(lobbyId);        // 로비 ID로 참가 (초대, 친구 목록)
await runner.QuickJoinAsync(options);             // 빠른 참가
var page = await runner.ListRoomsAsync(query);    // 공개 룸 목록
```

`SteamLobbyType`:

| 값 | 목록/빠른 참가 | 코드 참가 | 친구 목록에서 참가 | 초대 |
|---|---|---|---|---|
| `Public` (기본) | `IsVisible`이 true면 나옴 | 됨 | 됨 | 됨 |
| `Invisible` | `IsVisible`이 true면 나옴 | 됨 | 안 보임 | 됨 |
| `FriendsOnly` | 안 나옴 | **안 됨** | 됨 | 됨 |
| `Private` | 안 나옴 | **안 됨** | 안 됨 | 됨 |

- 룸 코드 참가는 Steam 로비 검색으로 구현돼 있어서, 검색에 나오지 않는 `FriendsOnly`와 `Private` 로비는 코드로 찾을 수 없습니다(`room_not_found`).
- `IsVisible = false`인 `Public` 로비는 목록과 빠른 참가에는 나오지 않고 코드로는 들어올 수 있습니다. 서버 모드의 비공개 룸과 같습니다.
- `IsOpen = false`(또는 `runner.SetRoomProperties(isOpen: false)`)면 Steam 로비가 참가를 막습니다. 초대받은 사람도 들어올 수 없습니다(`room_closed`).
- `MaxPlayers`는 2~8입니다. 메타데이터 제한은 서버 모드와 같습니다(16개, 키 64바이트, 값 256바이트, 합계 1024바이트).
- 룸 목록은 Steam 검색 한 번의 결과(최대 50개)입니다. `page.Total`은 찾은 개수이고, `Offset + Limit`이 50을 넘는 부분은 나오지 않습니다. 검색 범위는 `SteamLobbyDistance`로 정하고, 코드 참가는 항상 전 세계에서 찾습니다.
- 같은 `AppKey`와 같은 프로토콜 버전의 룸만 목록에 나오고 참가할 수 있습니다.

## 초대

```csharp
runner.OpenSteamInviteDialog();           // Steam 오버레이의 친구 초대 창. 열 수 없으면 false
runner.InviteSteamFriend(steamId);        // 특정 친구에게 초대 보내기
runner.SteamJoinRequested += lobbyId => ShowJoiningScreen();   // 초대 수락을 UI에 알리고 싶을 때
```

- 친구가 초대를 수락하거나 친구 목록에서 "게임 참가"를 누르면 그 친구의 게임이 `SteamJoinRequested`를 받습니다. `SteamAutoJoinInvites`(기본 켬)면 이어서 자동으로 그 룸에 참가하고, 다른 룸에 있었다면 먼저 떠납니다(`OnShutdown(Requested)`).
- 자동 참가를 끄면 이벤트만 오고, 게임이 `runner.JoinSteamLobbyAsync(lobbyId)`를 직접 부릅니다.
- 게임이 꺼져 있을 때 초대를 수락하면 Steam이 게임을 실행하면서 `+connect_lobby <로비 ID>` 인자를 붙입니다. P2PNet은 이것도 같은 방식으로 처리합니다(빌드에서만).
- 초대 수락을 받으려면 씬에 `Mode = Steam`인 `NetworkManager`가 있어야 합니다. 세션이 없을 때도 `NetworkManager`가 Steam 콜백을 처리합니다.
- Steam 오버레이는 에디터에서 뜨지 않습니다. 초대 창은 빌드에서 확인하세요.
- 자동 참가가 실패하면 `OnConnectFailed`가 오고 경고 로그가 남습니다.

## 룸 안에서

`runner.Room`, `OnPlayerJoined`/`OnPlayerLeft`, `SetRoomProperties`, `Kick`은 서버 모드와 같습니다. 다른 점만 적습니다.

| 항목 | Steam 모드 |
|---|---|
| `Room.RoomId` | Steam 로비 ID(10진수 문자열) |
| `MemberInfo.AccountId` | SteamID64(10진수 문자열). `runner.TryGetSteamId(player, out id)`로도 얻습니다 |
| `MemberInfo.DisplayName` | Steam 닉네임. Steam이 아직 알려주지 않았으면 잠깐 비어 있을 수 있습니다 |
| `MemberInfo.Link` | 호스트와 게임 데이터를 주고받기 시작한 멤버는 `LinkType.Steam`, 그 전에는 `None` |
| `Room.HasPassword` | 항상 false |
| `runner.Connection.Links.HostLink` | `Type`은 `LinkType.Steam`, `RttMs`는 Steam이 잰 지연 |

- **강퇴**: `runner.Kick(player)`는 그 멤버를 룸에서 빼고 강퇴 목록에 올립니다. 강퇴된 쪽은 `OnShutdown(Kicked)`를 받고, 같은 계정은 그 룸에 다시 들어올 수 없습니다(`banned`). 목록은 최근 64명까지이고 호스트가 바뀌어도 유지됩니다.
- Steam 로비에는 멤버를 강제로 내보내는 기능이 없습니다. 강퇴된 클라이언트가 스스로 로비를 떠나는 방식이라, 변조한 클라이언트는 로비 자리 하나를 계속 차지할 수 있습니다. 그래도 플레이어 번호를 받지 못하고 게임 데이터를 주고받을 수 없습니다.
- 같은 Steam 계정이 나갔다가 다시 들어오면 새 `PlayerRef`를 받습니다.

## 호스트 마이그레이션

게임 코드가 할 일은 [9장](09-host-migration.md)과 같습니다. 새 호스트를 고르는 방법만 다릅니다.

| 상황 | 새 호스트 |
|---|---|
| 호스트가 `Shutdown()`으로 나감 | 호스트와 게임 데이터를 주고받던 멤버 중 호스트와의 지연이 가장 작은 멤버 |
| 호스트가 크래시하거나 연결이 끊김 | Steam이 남은 멤버 중 하나에게 로비 소유권을 넘깁니다. 그 멤버가 아직 참가 중이라 게임 상태가 없으면, 게임 상태가 있는 멤버에게 다시 넘깁니다 |

- 크래시의 경우 Steam이 끊긴 호스트를 로비에서 빼야 소유권이 넘어옵니다. 이 시간은 Steam이 정하고, 그동안 게임은 멈춰 있습니다.
- 호스트와의 연결이 `SteamHostTimeoutSeconds`(기본 30초) 동안 돌아오지 않고 소유권도 넘어오지 않으면 `OnShutdown(Disconnected)`로 끝납니다.
- 소유권이 넘어온 뒤 새 호스트와 세션을 맞추지 못하면 서버 모드처럼 `MigrationTimeoutSeconds` 뒤에 `OnShutdown(MigrationFailed)`입니다.

## 설정 항목

| 항목 | 기본값 | 뜻 |
|---|---|---|
| `Mode` | `Server` | `Steam`으로 바꾸면 Steam 모드 |
| `AppKey` | `dev-app-key` | 룸 검색 네임스페이스. 같은 값으로 만든 룸만 목록/코드 참가/빠른 참가에 나옵니다 |
| `SteamLobbyDistance` | `Default` | 룸 목록과 빠른 참가의 검색 거리(`Close`, `Default`, `Far`, `Worldwide`) |
| `SteamAutoJoinInvites` | true | 초대를 수락하면 자동으로 참가 |
| `SteamChannel` | 17 | 게임 데이터를 싣는 ISteamNetworkingMessages 채널. 게임이 같은 API를 직접 쓰면 겹치지 않는 번호로 바꿉니다. 모든 피어가 같은 값이어야 합니다 |
| `SteamHostTimeoutSeconds` | 30 (최소 5) | 호스트와의 연결이 끊긴 뒤 복구나 호스트 교체를 기다리는 시간 |

Steam 모드에서 쓰는 공통 항목: `RequestTimeoutSeconds`(Steam 요청 하나의 시간 제한), `ConnectTimeoutSeconds`, Session 전체, Simulation, Prefabs, Debug(`Simulated*`는 Steam 링크에도 적용됩니다).

Steam 모드에서 쓰지 않는 항목: `ServerUrl`, `HttpBackend`, `DefaultDisplayName`, `ForceRelay`, `PunchTimeoutMs`, `DisconnectTimeoutMs`, `LocalPort`.

## 오류

Steam 모드도 `LobbyException`과 `NetworkConnectException`을 던집니다. 코드는 서버 모드와 같은 이름을 쓰고, 아래가 추가됩니다.

| `LobbyException.ErrorCode` | 뜻 |
|---|---|
| `steam_unavailable` | Steam 클라이언트가 꺼져 있거나 로그인하지 않았음, `steam_appid.txt`가 없음, 또는 Steamworks.NET 어댑터가 프로젝트에 없음(메시지에 이유) |
| `steam_error` | Steam이 요청을 거부함 |
| `protocol_mismatch` | 룸의 P2PNet 프로토콜 버전이 다름(다른 버전의 빌드) |
| `room_not_found` | 없는 코드, 이미 사라진 로비, 검색되지 않는 로비 종류, 다른 `AppKey`의 로비 |
| `room_full`, `room_closed`, `banned`, `rate_limited`, `no_room_available`, `invalid_request` | 서버 모드와 같은 뜻 |
| `network_error` | Steam 백엔드에 닿지 못했거나 `RequestTimeoutSeconds` 안에 응답이 없음 |

- 이 모드에서는 `StatusCode`가 참고용입니다. `ErrorCode`로 분기하세요.
- Steam을 나중에 켜도 됩니다. 사용할 수 없는 동안에는 2초 간격으로 다시 초기화를 시도합니다.

## 직접 제어하기

- `runner.SteamLobby`(`SteamLobbyClient`): 로비 요청을 직접 하고 `runner.StartAsync(ticket)`(`SteamRoomTicket`)로 세션을 시작할 수 있습니다. 티켓을 받았는데 세션을 시작하지 않을 거면 `SteamLobby.Abandon(ticket)`으로 로비를 떠나야 합니다.
- `runner.SteamConnection`(`SteamRoomConnection`): 현재 룸의 Steam 연결입니다. Server 모드에서는 null입니다.
- `runner.SteamPlatform`(`ISteamPlatform`): P2PNet이 쓰는 Steam 기능의 인터페이스입니다. Steamworks.NET이 아닌 다른 Steam 래퍼를 쓰려면 이 인터페이스를 구현해서 넣습니다. `P2PNet.Core` 어셈블리에 있습니다.
- `SteamworksPlatform.Shared`: 기본 구현입니다. `P2PNet.Steam` 어셈블리에 있고 자동 참조되지 않으므로, 직접 쓰려면 asmdef에 `P2PNet.Steam` 참조를 넣습니다. 보통은 쓸 일이 없습니다.

## 알려진 한계와 검증 범위

- 지원 플랫폼은 Steamworks.NET이 지원하는 데스크톱(Windows, macOS, Linux)과 에디터입니다.
- 한 PC에서 두 인스턴스로 테스트할 수 없습니다(Steam 계정이 같음).
- Steam 메시지는 reliable과 unreliable 두 가지입니다. P2PNet이 내부에서 쓰는 전송은 이 두 가지로 충분합니다.
- 룸 비밀번호가 없습니다.
- 자동 테스트는 인메모리 가짜 Steam으로 합니다(로비, 멤버십, 강퇴, 호스트 교체, 세션).
- 실제 Steam으로는 macOS 에디터에서 계정 하나로 초기화, 로비 생성, 룸 정보 게시, 룸 속성 변경, 검색, 호스트 세션, 로비 이탈까지 확인했습니다(App ID 480).
- 실제 게임 프로젝트에서 서로 다른 계정 4개로 참가, SDR 게임 데이터 송수신, 호스트 교체(마이그레이션)까지 확인했습니다. Windows, macOS, Linux 플레이어 빌드와 IL2CPP 빌드에서 동작했습니다.
- 초대도 실제 게임 프로젝트에서 동작을 확인했습니다.
- **확인하지 않은 것**: 초대 오버레이(테스트용 App ID에서는 뜨지 않았습니다). 출시용 App ID로 직접 확인하세요.
