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
| 60- | 호스트 ↔ 클라이언트 | Hello(60), SessionInfo(61), Snapshot(62), ClientInput(63), ClientObjectState(64), Rpc(65), SceneLoad(66), SceneReady(67), AuthorityRequest(68); 확장 TextChat(70), Voice(71) |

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
| 11 | Rejected (Steam 모드 전용: 호스트가 참가를 거부함. 비밀번호가 틀렸거나 친구 전용·비공개 룸. 네트워크로 보내지 않고, 피어가 `p2p.deny`에서 자기 거부를 보면 스스로 닫음) |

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

### 6.2 확장 메시지 (TextChat, Voice)

`NetworkSession`이 아니라 선택 기능인 `TextChat`, `VoiceChat` 클래스(Core, `Runtime/Core/Chat`)가 보내고 받습니다. 같은 헤더와 epoch 확인을 쓰므로 이 기능을 쓰지 않는 피어는 그냥 무시합니다. Rpc와 마찬가지로 클라이언트는 호스트에게만 보내고, 호스트는 origin을 실제로 보낸 플레이어로 덮어쓰며, 클라이언트는 호스트가 보낸 것만 받습니다.

TextChat(70) (C→H, H→C, ReliableOrdered):
```
PlayerRef origin       // C→H: 무시(호스트가 실제 보낸 플레이어를 씀), H→C: 보낸 플레이어
PlayerRef target       // 0 = 전체, 그 외는 그 플레이어에게만 가는 귓속말
string    text (≤256)  // 제어 문자는 공백으로 바꾸고 앞뒤 공백을 자름
```
- 호스트는 보낸 사람마다 토큰 버킷(`TextChatSettings.BurstMessages` 5, `MessagesPerSecond` 1)으로 속도를 제한하고 넘는 것은 버립니다. 귓속말은 대상에게만 갑니다(호스트가 전달하므로 호스트는 읽을 수 있습니다). 대상이 멤버가 아니면 버립니다.

Voice(71) (C→H, H→C, Unreliable):
```
PlayerRef origin
u8        codecId           // 1 = IMA ADPCM (ImaAdpcmCodec), 128-255 = 앱 정의 코덱
varuint   sampleRate        // Hz
u16       sequence          // 보낸 사람별, 65536에서 0으로 돌아감
varuint   length (1..900)
bytes     payload           // 인코딩한 프레임 하나
```
- 호스트는 보낸 사람마다 초당 `VoiceChatSettings.MaxFramesPerSecond`(60)개까지만 받고 나머지 멤버 모두에게 전달합니다.
- 받는 쪽은 말하는 사람별 지터 버퍼(`VoiceStream`)에서 `sequence` 순서로 정리하고, 빠진 프레임은 `MaxConcealedFrames`(3)개까지 메우고, 이미 재생한 것보다 오래된 프레임은 버립니다.
- IMA ADPCM 프레임: `i16 predictor(리틀 엔디언), u8 stepIndex(0..88), u8 0` 다음에 샘플당 4비트(앞 샘플이 하위 니블). 헤더에 디코더 상태가 있어 프레임마다 따로 디코딩됩니다. 16 kHz × 20 ms = 320샘플 = 164바이트.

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

Steam 모드(`NetworkConfig.Mode = Steam`)에서는 2~5장(연결 데이터, 제어 메시지, Relay)과 7장(REST)을 쓰지 않습니다. 룸 정보는 Steam 로비 데이터에 있고, 게임 메시지(6장)는 그대로 Steam 릴레이 소켓으로 보냅니다(8.4). 코드는 `Runtime/Core/Steam/SteamLobbyData.cs`와 `SteamRoomState.cs`입니다.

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
| `p2p.type` | Steam 로비 종류: `0` Private, `1` FriendsOnly, `2` Public, `3` Invisible. 없으면 Public |
| `p2p.pw` | 비밀번호 솔트(소문자 hex 32자 = 16바이트). 비밀번호 룸에만 있습니다. 비밀번호 자체나 해시는 로비 데이터에 넣지 않습니다 |
| `p2p.deny` | 호스트가 거부한 입장(8.5). `steamId:nonce:reason`, 쉼표 구분, 최근 32개, 최신이 마지막 |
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
| `p2p.jp` | 비밀번호 룸 전용: 이번 입장의 입장 증명(8.5). `p2p.j`보다 먼저 쓰고, 테이블에 들어가면 지웁니다 |
| `p2p.f` | 친구 전용·비공개 룸 전용: 대기 중인 로비 멤버 가운데 이 멤버의 Steam 친구인 SteamID64(8.5). 10진수, 쉼표 구분, 최대 16개 |

호스트는 이 값이 있고 버전이 같은 멤버만 표에 넣습니다.

### 8.4 게임 메시지 전송

- 게임 데이터는 Steam Datagram Relay 소켓(Facepunch.Steamworks를 통한 `ISteamNetworkingSockets` 릴레이 소켓)으로 보냅니다. 피어마다 가상 포트 `NetworkConfig.SteamChannel`(기본 17)에서 받고, 처음 보낼 때 `ConnectRelay(steamId, SteamChannel)`로 상대에게 연결합니다. 양쪽이 동시에 연결하면 SteamID가 작은 쪽이 자기가 건 연결을 남기고 들어온 연결을 닫습니다.
- Steam 메시지는 모두 `u8 flags`(비트 0 = 신뢰성 전송, 나머지 비트 0) 뒤에 6장의 게임 패킷을 그대로 싣습니다(Relay 헤더 없음).
- 신뢰성 전송(`ReliableOrdered`, `ReliableUnordered`, `ReliableSequenced`)은 Steam reliable로, 나머지는 unreliable로 보냅니다. 받는 쪽에는 `ReliableOrdered` 또는 `Unreliable`로 보입니다. 연결이 맺어지기 전에 보낸 신뢰성 메시지는 큐에 넣고(최대 256개), 비신뢰성 메시지는 버립니다.
- 받는 쪽은 길이 0이거나 `MaxGamePacketBytes + 16`을 넘는 메시지, 테이블에 없는 보낸 사람의 메시지, (클라이언트에서) 현재 호스트가 아닌 보낸 사람의 메시지를 버립니다. 15초 안에 받아들이지 않은 들어온 연결은 닫습니다.
- 이 형식은 0.2.x의 Steamworks.NET 어댑터(ISteamNetworkingMessages)와 호환되지 않습니다. 한 룸의 플레이어는 모두 같은 버전의 빌드를 써야 합니다.

### 8.5 입장 확인 (비밀번호, 친구 전용, 비공개)

Steam 로비 자체는 로비 ID를 아는 사람이면 누구나 들어올 수 있습니다(친구 전용·비공개 로비는 검색에서만 빠짐). 그래서 호스트가 새 멤버를 `p2p.state`에 넣기 전에 확인합니다. 테이블에 없는 피어는 게임 메시지를 받지 못하므로 이 확인이 유일한 관문입니다. 코드는 `SteamRoomConnection.Admission.cs`입니다.

- 비밀번호 키: `key = PBKDF2-HMAC-SHA256(UTF-8 비밀번호, p2p.pw의 솔트, 20000회, 32바이트)`. 룸을 만든 사람과 맞는 비밀번호로 들어온 사람은 모두 키를 갖고 있어서, 호스트가 바뀐 뒤에도 새 호스트가 계속 확인합니다.
- 입장 증명(`p2p.jp`): `HMAC-SHA256(key, "p2pnet-join\n" + lobbyId + "\n" + memberSteamId + "\n" + nonce)`의 앞 16바이트를 소문자 hex 32자로. `nonce`는 이번 입장의 `p2p.j`에 있는 값이라 예전 증명을 다시 쓸 수 없습니다. 예시 값은 `SteamAdmissionTests`에 고정돼 있습니다.
- 친구 전용(`p2p.type = 1`)·비공개(`0`) 룸: 새 멤버가 호스트의 Steam 친구이거나, 현재 멤버 누군가가 `p2p.f`에 그 사람을 올렸으면(멤버의 친구) 들여보냅니다. Steam 규칙과 같습니다. 친구 전용 로비는 멤버의 친구가 보고 들어올 수 있고, 비공개 로비는 초대로 들어오는데 초대도 멤버가 보냅니다.
- 증명이나 친구 확인이 없으면 호스트는 `SteamSettings.AdmissionWaitSeconds`(기본 5초) 동안 기다린 뒤 거부합니다. 틀린 증명은 바로 거부하고 실패로 셉니다. 계정과 상관없이 연속 `MaxPasswordFailures`(5)번 실패하면 룸이 `PasswordLockoutSeconds`(10초) 동안 잠기고, 잠길 때마다 두 배로 늘어 `PasswordLockoutMaxSeconds`(300초)까지 갑니다. 서버의 `Rooms:*` 잠금과 같습니다.
- 거부: 호스트가 `p2p.deny`에 `steamId:nonce:reason`을 덧붙입니다. `reason`은 `w`(비밀번호가 틀리거나 없음), `l`(잠김), `f`(친구 아님, 친구 전용 룸), `i`(초대받지 않음, 비공개 룸)입니다. 참가하던 피어는 자기 `steamId:nonce`를 보면 로비에서 나오고 `wrong_password`(403), `rate_limited`(429), `friends_only`(403), `invite_only`(403)로 실패합니다. 직접 연결이 거부된 피어는 `DisconnectCode.Rejected`로 닫힙니다.
- 예: `76561198000000002:0a1b2c3d:w,76561198000000003:ffffffff:f`.
- 로비 멤버는 누구나 `p2p.pw`와 다른 멤버의 `p2p.jp`를 읽을 수 있어서, 약한 비밀번호는 증명으로부터 오프라인으로 맞혀 볼 수 있습니다. PBKDF2가 한 번 시도를 느리게 만들지만, 중요하면 흔한 단어가 아닌 비밀번호를 쓰세요.
