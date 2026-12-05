# P2PNet 와이어 프로토콜

[English](../protocol.md)

현재 버전은 `ProtocolInfo.Version = 1`입니다. 와이어 포맷을 바꾸면 버전을 올리고 이 문서를 같이 갱신합니다.

1~7장은 Server 모드, 8장은 Steam 모드의 로비 데이터 형식입니다. 게임 메시지(6장)는 두 모드가 같습니다.

## 1. 기본 인코딩

모든 패킷은 `BitWriter`/`BitReader`로 읽고 씁니다. 비트는 **LSB-first** 순서로 채웁니다. 각 바이트의 하위 비트부터 쓰고, 다 차면 다음 바이트로 넘어갑니다.

| 표기 | 인코딩 |
|---|---|
| `bool` | 1비트 |
| `u8`, `u16`, `u32`, `u64` | 고정 비트 수. 정렬하지 않음 |
| `varuint` | 7비트 그룹마다 continuation 비트(0x80)가 붙음. 그룹 하나를 8비트로 기록. 최대 10그룹 |
| `varint` | zigzag(`(v << 1) ^ (v >> 63)`) 후 `varuint` |
| `ranged(min,max)` | `value - min`을 `bits(max - min)` 비트로 기록 |
| `string(max)` | `varuint` 헤더 뒤에 UTF-8 바이트. 헤더 0 = null, n+1 = 길이 n. 잘못된 UTF-8은 거부 |
| `qfloat(min,max,p)` | `round((v - min) / p)`를 `bits(ceil((max - min) / p))` 비트로 기록. 범위 밖 값은 clamp, NaN은 min |
| `quat(b)` | smallest-three. 가장 큰 성분 인덱스 2비트 + 나머지 세 성분(부호는 가장 큰 성분이 양수가 되게 맞춤)을 [-1/√2, 1/√2] 범위에서 b비트씩 양자화. 기본 b = 10, 총 32비트. 단계 수가 2^b − 2라서 0을 정확히 표현함 |
| `PlayerRef` | `varuint` (0 = None, 1..65535) |
| `align` | 다음 바이트 경계까지 0으로 채움 |

고정 예시(`WireFormat_IsStable` 테스트): `bits(5, 3)`, `varuint(300)`, `string("ab")` → `65 15 18 08 13 03`

## 2. 패킷 헤더

모든 제어 메시지와 게임 메시지는 헤더로 시작합니다.

```
u8       MessageType
varuint  Epoch        // 호스트 epoch. 마이그레이션마다 +1. 게임 메시지는 현재 epoch가 아니면 버림
...      본문
```

| 대역 | 방향 | 타입 |
|---|---|---|
| 1-19 | 서버 → 클라이언트 | RoomState(1), MemberJoined(2), MemberLeft(3), RoomPropertiesChanged(4), ExpectPeer(5), ConnectToHost(6), PeerLinkState(7), HostMigration(8), ServerError(9) |
| 20-39 | 클라이언트 → 서버 | SetRoomProperties(20), KickPlayer(21), LeaveRoom(22), LinkReport(23) |
| 40 | 양방향 | RelayData(40) |
| 60- | 호스트 ↔ 클라이언트 | Hello(60), SessionInfo(61), Snapshot(62), ClientInput(63), ClientObjectState(64), Rpc(65), SceneLoad(66), SceneReady(67), AuthorityRequest(68) |

## 3. 연결 데이터 (LiteNetLib connect request)

```
varuint  ProtocolVersion
u8       ConnectKind      // 1 = Control(서버), 2 = Peer(호스트)
string   Token (128)      // Control: joinTicket, Peer: 펀칭 token
varuint  Epoch            // Peer: 연결하려는 호스트 epoch
PlayerRef Player          // Peer: 연결하는 플레이어
```

연결을 거부하거나 끊을 때는 `DisconnectInfo.AdditionalData`의 첫 바이트에 `DisconnectCode`를 넣습니다.

| 코드 | 이름 |
|---|---|
| 1 | InvalidRequest |
| 2 | ProtocolMismatch |
| 3 | InvalidTicket |
| 4 | RoomFull |
| 5 | RoomClosed |
| 6 | Kicked |
| 7 | Replaced (같은 계정의 새 연결이 이 연결을 대신함) |
| 8 | ServerShutdown |
| 9 | InvalidToken |
| 10 | LeftRoom |

## 4. 제어 메시지 본문 (LiteNetLib 채널 0, ReliableOrdered)

| 메시지 | 본문 |
|---|---|
| MemberInfo (구조체) | `PlayerRef player, string accountId(128), string displayName(64), u8 link` |
| RoomState | `string roomId(64), string code(16), string name(64), u8 maxPlayers, bool isOpen, bool isVisible, bool hasPassword, metadata, PlayerRef host, PlayerRef localPlayer, varuint count, MemberInfo[count]` (count ≤ 64) |
| MemberJoined | `MemberInfo` |
| MemberLeft | `PlayerRef player, u8 reason` (0 Left, 1 Disconnected, 2 Kicked) |
| SetRoomProperties / RoomPropertiesChanged | `bool hasOpen, [bool isOpen], bool hasVisible, [bool isVisible], bool hasMetadata, [metadata]` |
| ExpectPeer | `PlayerRef peer, string token(128)` |
| ConnectToHost | `PlayerRef host, string token(128)` |
| LinkReport | `PlayerRef remote, u8 link, varuint rttMs(≤60000)` |
| PeerLinkState | `PlayerRef peer, u8 link` |
| HostMigration | `PlayerRef newHost, PlayerRef oldHost` (새 epoch는 헤더에 있음) |
| ServerError | `u8 code, u8 requestType, string message(256)` |
| KickPlayer | `PlayerRef target` |
| LeaveRoom | 본문 없음 |

- `metadata` 인코딩: `varuint count(≤16)`, 이어서 `(string key(64), string value(256)) × count`. 키는 비어 있으면 안 되고, 키와 값의 UTF-8 바이트 합이 1024 이하여야 합니다.
- `link`: 0 None, 1 DirectInternal, 2 DirectExternal, 3 Relay.

## 5. Relay (LiteNetLib 채널 1)

```
Header(RelayData, epoch)
PlayerRef peer        // 클라이언트→서버: 목적지, 서버→클라이언트: 출발지
u8        delivery    // 0 Unreliable, 1 ReliableUnordered, 2 Sequenced, 3 ReliableOrdered, 4 ReliableSequenced
align
bytes     payload     // 게임 패킷 원본(자체 헤더 포함), 바이트 정렬
```

서버는 payload를 해석하지 않습니다. 헤더의 peer만 출발지로 바꿔 쓰고, 같은 delivery로 전달합니다.

- 페이로드 최대 크기는 `MaxGamePacketBytes`(1000)에 헤더 여유 16바이트를 더한 값입니다. 넘으면 버립니다.
- 제어 연결에서 Relay와 제어 메시지를 나눌 때는 LiteNetLib 채널 번호가 아니라 **첫 바이트(MessageType)**를 봅니다. LiteNetLib의 Unreliable 패킷은 채널 번호를 싣지 않고 항상 0으로 도착하기 때문입니다. 보낼 때는 Relay를 채널 1, 제어 메시지를 채널 0으로 보내서 reliable 스트림을 분리합니다.
- `Custom`(100)은 애플리케이션 정의 메시지입니다. 예: CLI 채팅 `u8 kind(1) + PlayerRef origin + string text(256)`. 호스트는 origin을 실제 발신자로 바꿔서 전달합니다.

## 6. 게임 메시지

게임 메시지는 Direct 링크(LiteNetLib 채널 1)로 보내거나 Relay payload에 실어 보냅니다. 패킷 하나는 `ProtocolLimits.MaxGamePacketBytes`(1000바이트)를 넘지 않습니다. 수신 측은 헤더의 epoch가 현재 epoch와 다르면 버립니다.

`Tick`은 `varuint`로 씁니다. 0은 None입니다.

| 메시지 | 방향 / delivery | 본문 |
|---|---|---|
| Hello(60) | C→H, ReliableOrdered | `u8 flags` (bit0 = Rejoin: 마이그레이션 전부터 세션에 있던 클라이언트). 링크가 확정되거나 바뀔 때마다 보냄 |
| SessionInfo(61) | H→C, ReliableOrdered | `u8 tickRate, u8 sendRate, Tick hostTick, varuint sceneLoadId (0 = 없음), string sceneName(256)` |
| SceneLoad(66) | H→C, ReliableOrdered | `varuint loadId (≠0), string scene(256, 비어 있으면 안 됨)` |
| SceneReady(67) | C→H, ReliableOrdered | `varuint loadId` (현재 loadId가 아니면 무시) |
| Snapshot(62) | H→C, Unreliable | SnapshotHeader + 오브젝트 데이터(Task 9) |
| ClientInput(63) | C→H, Unreliable, 매 Tick | ClientInputHeader + 입력(Task 10) |

SnapshotHeader:
```
Tick     tick
Tick     baseline            // 0 = 전체 상태
bool     hasMargin
[varint  inputMargin]        // 이 클라이언트가 보낸 최신 입력 Tick − 호스트 Tick
Tick     lastProcessedInput
varuint  nextNetworkId
ranged(0,31) partIndex
ranged(1,32) partCount
```

ClientInputHeader:
```
Tick clientTick      // 방금 예측 시뮬레이션한 Tick
Tick ackSnapshot     // 완전히 받은 최신 스냅샷 Tick
```

스냅샷 파트 = `MessageHeader + SnapshotHeader + align + 본문`. 본문:
```
varuint entryCount (≤1024)
align
entry × entryCount          // 각 entry는 바이트 정렬
  varuint networkId (≠0)
  bool hasMeta, bool hasState
  [ObjectMeta: varuint prefabId, PlayerRef stateAuthority(0=현재 호스트), PlayerRef inputAuthority, u8 flags]
  [varuint stateLength(≤900), align, bytes]
  align
varuint removedCount (≤4096)
varuint networkId × removedCount
```

- 베이스라인이 있으면 **바뀐 오브젝트만** entry로 싣습니다. 메타가 바뀌면 `hasMeta`, 상태 바이트가 바뀌면 `hasState`를 켭니다. 베이스라인에는 있지만 지금은 없는 오브젝트는 removed에 넣습니다. 베이스라인이 없으면 모든 오브젝트를 meta와 state와 함께 보냅니다.
- 새 오브젝트(베이스라인에 없던 ID)의 entry에는 meta와 state가 둘 다 있어야 합니다. 하나라도 없으면 거부합니다.
- `ObjectFlags`: 1 = DestroyWhenInputAuthorityLeaves, 2 = DestroyWhenStateAuthorityLeaves.
- 파트는 최대 32개이고, 파트 하나가 1000바이트를 넘지 않게 나눕니다. removed 목록은 entry를 다 실은 뒤에 넣습니다.

ClientInput 본문 (ClientInputHeader 뒤):
```
align
u8 count (≤4)                       // 보통 최근 3 Tick
(u8 back, u8 length(≤128), bytes) × count      // 입력 Tick = clientTick − back
```

ClientObjectState(64) (C→H, Unreliable, 매 Tick): 클라이언트가 State Authority인 오브젝트의 상태.
```
Tick tick
align
u8 count (≤64)
(varuint networkId, varuint length(≤900), align, bytes) × count
```
호스트는 `meta.StateAuthority == 보낸 플레이어`이고 이전보다 새 Tick인 상태만 적용합니다.

AuthorityRequest(68) (C→H, ReliableOrdered): `varuint networkId, bool take` (true = 요청, false = 반납). 결과는 별도 응답 없이 다음 스냅샷의 ObjectMeta로 알립니다.

Rpc(65) (C→H 또는 H→C, 선언에 따라 ReliableOrdered/Unreliable):
```
varuint  networkId (≠0)
u8       behaviourIndex        // NetworkObject 안에서 behaviour 순서(계층 순)
u32      rpcId                 // FNV-1a 32("선언 타입 전체 이름.메서드 이름"), RpcIds.Compute
PlayerRef source               // C→H: 0 (호스트가 실제 발신자로 채움), H→C: 발신자
Tick     tick                  // 발신자의 Tick
align
bytes    args (≤900, 나머지 전부)   // 인자를 선언 순서대로. 인코딩은 [Networked]와 같음(architecture.md 7.5)
```
- 클라이언트는 호스트에게만 보냅니다. 호스트는 자기 선언으로 권한을 검사하고, 대상에게 전달할 때 source를 채웁니다. 발신자에게는 되돌려 보내지 않습니다.
- 클라이언트는 호스트가 보낸 Rpc만 받습니다.

### 6.1 Unity 오브젝트 상태 (Snapshot/ClientObjectState의 state bytes)

Core는 state bytes를 해석하지 않습니다. Unity `NetworkObject`는 자식을 포함한 `NetworkBehaviour`를 계층 순서대로 이어 씁니다.
```
(varuint length(≤900), bytes) × behaviourCount     // behaviourCount는 프리팹 구조로 정해짐(전송하지 않음)
```
Unity가 아닌 피어(Core 봇, 테스트)가 Unity 프리팹과 같은 오브젝트를 다루려면 이 레이아웃을 그대로 따라야 합니다(예: PlayMode 테스트의 `CoreBot.BotMover`).

## 7. REST API

JSON(camelCase)을 씁니다. 인증이 필요한 엔드포인트에는 `Authorization: Bearer <accessToken>` 헤더를 붙입니다. 오류 응답 형식은 `{"error": "<code>", "message": "..."}`입니다.

### 인증
`POST /v1/auth/guest`

```json
요청 { "appKey": "dev-app-key", "deviceId": "<16-128자, 랜덤 권장>", "displayName": "Alice" }
응답 { "accessToken": "...", "tokenType": "Bearer", "expiresIn": 3600, "accountId": "guest_...", "displayName": "Alice" }
```

| 상태 | error | 원인 |
|---|---|---|
| 400 | `invalid_request` | 필드 누락 또는 형식 오류 |
| 401 | `invalid_credentials` | 잘못된 App Key |
| 404 | `unknown_provider` | 등록되지 않은 provider |
| 429 | `rate_limited` | 요청 과다. `Retry-After` 헤더 포함 |

`GET /v1/me` → `{ "accountId", "displayName", "provider" }`

### 룸
`POST /v1/rooms` (201)

```json
요청 { "name": "파티", "maxPlayers": 8, "isVisible": true, "isOpen": true, "password": "선택", "metadata": { "mode": "race" } }
응답 { "room": RoomInfo, "joinTicket": "...", "expiresIn": 30, "udp": { "host": "…", "port": 9050 } }
```

- `RoomInfo` 필드: `roomId`, `code`, `name`, `playerCount`, `maxPlayers`, `isOpen`, `isVisible`, `hasPassword`, `metadata`, `createdAt`.
- `playerCount`에는 확정 멤버와 아직 유효한 참가 예약이 함께 포함됩니다.

| 엔드포인트 | 요청 | 응답 |
|---|---|---|
| `GET /v1/rooms?offset=0&limit=20&meta=mode:race` | 쿼리. `meta`는 여러 번 쓸 수 있고 모두 일치해야 함 | `{ "rooms": [RoomInfo], "total", "offset", "limit" }` |
| `POST /v1/rooms/join` | `{ "code": "ABC234", "password": "…" }` | 생성 응답과 같은 형식 |
| `POST /v1/rooms/quick-join` | `{ "filter": { "mode": "race" }, "createIfNone": { …생성 요청… } }` | 생성 응답과 같은 형식 |

- `GET /v1/rooms` 결과에는 보이고(`isVisible`), 열려 있고(`isOpen`), 정원이 남은 룸만 나옵니다. 사람이 많은 순으로 정렬합니다.
- 코드는 대소문자를 구분하지 않고, 공백과 `-`는 무시합니다.
- 빠른 참가는 비밀번호 없는 공개 룸 중 사람이 가장 많은 룸을 고릅니다. 맞는 룸이 없어서 새로 만들 때는 filter를 메타데이터로 넣습니다.

| 상태 | error | 원인 |
|---|---|---|
| 400 | `invalid_request` | 필드 누락 또는 형식 오류 |
| 403 | `wrong_password` | 비밀번호 불일치 |
| 403 | `banned` | 이 룸에서 강퇴된 계정 |
| 404 | `room_not_found` | 없는 룸 코드 |
| 404 | `no_room_available` | 빠른 참가에 맞는 룸 없음 |
| 409 | `room_full` | 정원 초과 |
| 409 | `room_closed` | 닫힌 룸 |
| 429 | `too_many_rooms` | 서버 룸 수 한도 초과, 아직 아무도 참가하지 않은 룸이 계정당 3개 초과, 또는 한 계정이 차지한 룸(멤버/예약/미참가 생성 룸)이 3개 초과. 생성, 코드 참가, 빠른 참가에서 모두 반환 |
| 429 | `rate_limited` | 요청 과다(IP별 참가 제한 포함), 또는 비밀번호를 너무 많이 틀려 룸이 잠김. `Retry-After` 헤더 포함 |

- joinTicket은 30초 동안 유효하고 한 번만 쓸 수 있습니다. 같은 계정이 다시 요청하면 이전 티켓은 무효가 됩니다.
- 이미 멤버인 계정은 룸이 닫혀 있거나 가득 차 있어도 재참가 티켓을 받을 수 있습니다.

## 8. Steam 모드 로비 데이터

Steam 모드(`NetworkConfig.Mode = Steam`)에서는 2~5장(연결 데이터, 제어 메시지, Relay)과 7장(REST)을 쓰지 않습니다. 룸 정보는 Steam 로비 데이터에 있고, 게임 메시지(6장)는 그대로 ISteamNetworkingMessages로 보냅니다. 코드는 `Runtime/Core/Steam/SteamLobbyData.cs`와 `SteamRoomState.cs`입니다.

### 8.1 로비 데이터 (소유자만 쓸 수 있음)

| 키 | 값 |
|---|---|
| `p2p.app` | `NetworkConfig.AppKey`. 검색 네임스페이스 |
| `p2p.v` | `ProtocolInfo.Version` (10진수) |
| `p2p.code` | 룸 코드 6자리. 알파벳은 서버 모드와 같음(`ABCDEFGHJKLMNPQRSTUVWXYZ23456789`) |
| `p2p.name` | 룸 이름(제어 문자 제거, 32자 이하) |
| `p2p.open` | 참가 허용 `1`/`0` |
| `p2p.vis` | 목록/빠른 참가 노출 `1`/`0` |
| `p2p.state` | 룸 상태(8.2) |
| `p2p.ban` | 강퇴된 SteamID64 목록. 10진수, 쉼표 구분, 최근 64개 |
| `p2p.m.<키>` | 룸 메타데이터 항목 하나. 값은 그대로 |

- 메타데이터 키 인코딩: UTF-8 바이트 중 소문자, 숫자, `_`, `-`는 그대로 쓰고 나머지는 `%hh`(소문자 hex)로 씁니다. 대문자도 이스케이프해서, Steam이 키의 대소문자를 구분하지 않아도 서로 다른 키가 겹치지 않습니다. 예: `Mode` → `p2p.m.%4dode`.
- 읽을 때 메타데이터는 프로토콜 제한(16개, 키 64바이트, 값 256바이트, 합계 1024바이트)을 넘는 항목을 버립니다.
- 목록 검색 조건: `p2p.app`, `p2p.v`, `p2p.vis = 1`, `p2p.open = 1`, 필터의 각 `p2p.m.<키>`가 값과 같음. 코드 참가는 `p2p.app`과 `p2p.code`로 찾습니다.

### 8.2 룸 상태 (`p2p.state`)

```
epoch;revision;hostId;nextPlayer;member,member,...
member = playerRef:steamId:linked:nonce
```

- 모든 수는 부호 없는 10진수입니다. `linked`는 `0`/`1`, `nonce`는 소문자 hex 1~16자입니다.
- `epoch`는 호스트가 바뀔 때마다 1씩 오릅니다(첫 호스트 1). `revision`은 같은 epoch 안에서 게시할 때마다 오릅니다.
- `nextPlayer`는 다음에 줄 `PlayerRef`입니다. 표의 어떤 `playerRef`보다 커야 합니다.
- 거부 조건(하나라도 해당하면 값 전체를 무시): 필드 수가 다름, epoch 0, 호스트 0 또는 호스트가 표에 없음, `playerRef`가 1..65535 밖, SteamID 0, `playerRef`나 SteamID 중복, 멤버 64명 초과, 전체 4096자 초과.
- 예: `3;12;76561198000000001;3;1:76561198000000001:1:0a1b2c3d,2:76561198000000002:0:ffffffff` (`RoomState_RoundTrips_AndFormatIsStable`).

### 8.3 멤버 데이터 (그 멤버만 쓸 수 있음)

| 키 | 값 |
|---|---|
| `p2p.j` | `<ProtocolInfo.Version>.<nonce>`. 입장할 때마다 새 nonce(hex 8자)를 씁니다 |

호스트는 이 값이 있고 버전이 같은 멤버만 표에 넣습니다.

### 8.4 게임 메시지 전송

- ISteamNetworkingMessages 채널 `NetworkConfig.SteamChannel`(기본 17)을 씁니다. 페이로드는 6장의 게임 패킷 그대로입니다(Relay 헤더 없음).
- reliable delivery(`ReliableOrdered`, `ReliableUnordered`, `ReliableSequenced`)는 Steam reliable로, 나머지는 unreliable로 보냅니다. 받는 쪽은 `ReliableOrdered` 또는 `Unreliable`로 봅니다.
- 받는 쪽은 길이가 0이거나 `MaxGamePacketBytes + 16`을 넘는 메시지, 표에 없는 발신자, (클라이언트에서) 현재 호스트가 아닌 발신자의 메시지를 버립니다.

