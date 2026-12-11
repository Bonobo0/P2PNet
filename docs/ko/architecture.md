# P2PNet 아키텍처

[English](../architecture.md)

P2PNet은 파티 게임(룸당 최대 8명)을 위한 host-authoritative P2P 네트워킹 스택입니다. 룸을 만든 플레이어의 게임 인스턴스가 **호스트**가 되어 시뮬레이션 권한을 갖습니다. 나머지 **클라이언트**는 호스트에만 연결하는 star 토폴로지입니다. 중앙 서버는 게임을 시뮬레이션하지 않고 네 가지만 담당합니다.

- 인증
- 로비(룸 생성, 검색, 참가)
- NAT 홀펀칭 중개
- 펀칭에 실패한 연결의 Relay

와이어 포맷의 세부 사항은 [protocol.md](protocol.md)에 있습니다.

위 구성은 기본 운영 모드(**Server 모드**)입니다. **Steam 모드**에서는 중앙 서버 대신 Steam 로비와 Steam Datagram Relay가 같은 역할을 합니다(9장). 세션 계층(4~6장)은 두 모드가 같은 코드를 씁니다.

## 1. 구성 요소

```mermaid
flowchart LR
  subgraph Server["P2PNet.Server (단일 프로세스 / 컨테이너)"]
    REST["HTTP :8080<br/>Auth · Lobby"]
    UDP["UDP :9050 (LiteNetLib)<br/>Control · NAT Punch · Relay"]
    RM["RoomManager<br/>(in-memory, 룸별 lock)"]
    REST --> RM
    UDP --> RM
  end
  H["Host (Unity)"] <-->|제어 연결| UDP
  A["Client A"] <-->|제어 연결| UDP
  B["Client B"] <-->|제어 연결| UDP
  A <-.->|Direct P2P 게임 링크| H
  B <-->|Relay 게임 링크| UDP
```

| 계층 | 위치 | 역할 |
|---|---|---|
| Server | `server/src/P2PNet.Server` | REST API, UDP 제어 채널, 홀펀칭 중개, Relay, rate limit |
| Protocol | `Runtime/Protocol` (asmdef `P2PNet.Protocol`) | 비트 스트림, 양자화, 메시지 정의. 서버와 클라이언트가 공유 |
| Core | `Runtime/Core` (asmdef `P2PNet.Core`) | 엔진 독립 클라이언트: 전송, 로비, 링크 협상, Tick, 스냅샷, 예측, 마이그레이션 |
| Unity | `Runtime/Unity` (asmdef `P2PNet.Unity`) | `NetworkManager`, `NetworkObject`, `NetworkBehaviour`, 동기화 컴포넌트 |
| SourceGen | `dotnet/P2PNet.SourceGen` | `[Networked]` 필드와 `[Rpc]` 메서드 코드 생성 |

Core는 `UnityEngine`에 의존하지 않습니다. 연결, 룸, Tick, 스냅샷, 예측, 마이그레이션 로직은 모두 `dotnet test`와 `p2pnet-cli`로 실제 서버와 붙여서 검증합니다. Unity 계층은 Core에 세 가지를 붙이는 얇은 어댑터입니다.

- MonoBehaviour 생명주기
- `Physics.Simulate`
- Unity 타입 변환

## 2. 서버

### 2.1 HTTP API (:8080)

| 메서드 | 경로 | 인증 | 설명 |
|---|---|---|---|
| GET | `/healthz` | - | 상태 확인 |
| POST | `/v1/auth/{provider}` | - | 토큰 발급. 기본 provider는 `guest`(`{appKey, deviceId, displayName}`) |
| GET | `/v1/me` | JWT | 토큰의 계정 정보 |
| POST | `/v1/rooms` | JWT | 룸 생성 → 룸 정보 + joinTicket |
| GET | `/v1/rooms` | JWT | 공개 룸 목록 (열려 있고, 보이고, 정원이 남은 룸. 페이징) |
| POST | `/v1/rooms/join` | JWT | 룸 코드(+비밀번호)로 참가 → joinTicket |
| POST | `/v1/rooms/quick-join` | JWT | 조건에 맞는 공개 룸에 참가. 없으면 생성 옵션 |

모든 응답은 JSON(camelCase)입니다. 오류는 `{ "error": "<code>", "message": "..." }` 형식에 알맞은 HTTP 상태 코드를 붙여 보냅니다.

### 2.2 인증

- `IAuthProvider`는 `{provider}` 이름으로 선택됩니다. provider가 요청을 검증하면 `AuthIdentity(accountId, displayName, provider)`를 반환합니다.
- `TokenService`는 identity로 짧은 수명(기본 1시간)의 HS256 JWT를 발급합니다. 클레임은 `sub`, `name`, `idp`입니다. 모든 보호 엔드포인트는 JwtBearer로 이 토큰을 검증합니다.
- `GuestAuthProvider`의 동작:
  - `appKey`가 설정된 App Key 목록에 있는지 상수 시간 비교로 확인합니다.
  - accountId는 `guest_` + HMAC-SHA256(서명 키, `appKey:deviceId`)으로 만듭니다. 같은 기기는 같은 계정을 받고, 토큰에서 deviceId를 역산할 수는 없습니다.
- 외부 인증(Steam, Firebase, 자체 서버 등)은 `IAuthProvider` 구현을 추가해서 등록합니다. 외부 토큰은 provider가 검증하고, 이후에는 P2PNet JWT를 씁니다.
- 서명 키(`Auth:JwtSigningKey`, 32바이트 이상)가 없을 때:
  - Production에서는 기동을 실패시킵니다.
  - Development에서는 프로세스마다 임시 키를 만들고 경고를 남깁니다.

### 2.3 룸과 참가 티켓

- 룸 식별자는 두 가지입니다.
  - `roomId`: 내부 식별자
  - `code`: 공유용 6자리. `ABCDEFGHJKLMNPQRSTUVWXYZ23456789` 알파벳에서 `RandomNumberGenerator`로 뽑습니다.
- 속성: `name`, `maxPlayers`(2~8), `isOpen`, `isVisible`, 선택적 비밀번호(PBKDF2-SHA256 해시), `metadata`(문자열 맵, 1KB 이하).
- REST로 참가를 요청하면 **joinTicket**이 발급됩니다. 32바이트 랜덤 값이고, 30초 동안만 유효하며, 한 번만 쓸 수 있습니다. 티켓은 (계정, 룸)에 묶입니다.
- 실제 멤버십은 UDP 제어 연결이 티켓을 제출할 때 확정됩니다. 이 시점에 서버가 `PlayerRef`(룸 안에서 1부터 증가, 재사용 안 함)를 할당합니다.
- 첫 멤버는 호스트가 됩니다.
- 룸이 정리되는 경우:
  - 멤버가 모두 나가면 룸을 제거합니다.
  - 룸을 만든 뒤 제한 시간 안에 UDP 참가가 없어도 정리합니다.
- 룸 상태는 HTTP 스레드와 UDP 폴링 스레드가 동시에 접근하므로 룸별 lock으로 보호합니다.

### 2.4 UDP 서비스 (:9050)

LiteNetLib `NetManager` 하나를 `BackgroundService`가 폴링합니다(`NatPunchEnabled = true`). 채널 두 개를 씁니다.

| 채널 | 용도 |
|---|---|
| 0 | 제어 메시지 (서버 ↔ 클라이언트) |
| 1 | Relay 게임 데이터 |

제어 메시지와 게임 데이터의 채널을 나눠서, 게임 트래픽이 reliable 제어 메시지를 막지(head-of-line blocking) 않게 합니다.

- **연결 요청**: `ConnectData(Kind=Control, Token=joinTicket)`. 프로토콜 버전, 티켓, 정원, `isOpen` 조건을 모두 통과해야 수락합니다. 거부하면 `DisconnectCode`를 보냅니다.
- **제어 메시지**: RoomState, MemberJoined/Left, RoomPropertiesChanged, ServerError를 보냅니다. 호스트만 SetRoomProperties와 KickPlayer를 보낼 수 있습니다.
  - 강퇴된 계정은 룸이 살아 있는 동안 다시 참가할 수 없습니다(REST `banned`, UDP `Kicked`).
  - 같은 계정이 새 티켓으로 다시 연결하면 이전 연결을 `Replaced`로 끊고 이탈 처리한 뒤, 새 `PlayerRef`로 받습니다. 이전 연결이 혼자 있던 호스트였어도 룸은 지우지 않습니다. 새 연결이 호스트가 되고 epoch가 오릅니다. 다른 멤버가 있으면 평소처럼 호스트가 넘어가고, 새 연결은 일반 멤버로 들어옵니다.
  - 제어 메시지는 피어당 초당 30개(버스트 60)까지 처리하고 나머지는 버립니다.
  - 첫 호스트의 epoch는 1입니다. 호스트가 나가면 서버가 새 호스트를 고르고 epoch를 올린 뒤 `HostMigration`을 보냅니다(선정 규칙은 6장).
- **ConnectCoordinator**:
  - 새 멤버가 들어오면 펀칭 token(랜덤, 10초 만료)을 발급합니다. 호스트에게 `ExpectPeer`, 새 멤버에게 `ConnectToHost`를 보냅니다.
  - `INatPunchListener.OnNatIntroductionRequest`가 같은 token의 요청 두 개(호스트와 클라이언트)를 모으면 `NatIntroduce`를 호출합니다.
- **RelayRouter**:
  - `RelayData` 패킷의 목적지를 검증합니다. 같은 룸이고 호스트 ↔ 클라이언트 방향일 때만 전달합니다. 출발지 `PlayerRef`로 헤더를 바꿔 쓴 뒤 같은 delivery로 전달합니다.
  - 피어별 token bucket(bytes/s, packets/s)과 룸별 bytes/s 상한을 적용합니다. 초과분은 버리고 카운트합니다.
  - 기본 한도(`Udp:Relay*`): 피어당 256KB/s·600패킷/s, 룸당 512KB/s. 8인 룸 30Hz에서 호스트가 스냅샷을 모두 Relay로 보내도(약 210KB/s) 들어가도록 잡았습니다.
  - reliable 패킷은 hop-by-hop으로 처리합니다(발신자 → 서버, 서버 → 수신자 구간마다 따로 재전송). 그래서 한도를 넘어 버려진 reliable 패킷은 복구되지 않습니다. 한도 초과는 정상 트래픽이 아니라고 보고 경고 로그를 남깁니다.
- **호스트 이탈 감지**: 호스트의 제어 연결이 끊기거나 LeaveRoom이 오면 호스트 마이그레이션을 시작합니다(6장).

### 2.5 보안 모델

| 위협 | 대응 |
|---|---|
| 룸 무단 참가 | REST 인증 + 비밀번호 검증 후에만 joinTicket 발급. 티켓은 1회용이고 30초 만료 |
| 호스트에 무단 직접 연결 | 호스트는 서버가 `ExpectPeer`로 알려준 token의 연결만 수락. token은 1회용이고 10초 만료 |
| Relay 남용 | 같은 룸의 호스트 ↔ 클라이언트 방향만 허용. 피어별·룸별 대역폭 제한 |
| API 남용 | IP별(인증 엔드포인트), 계정별(룸 엔드포인트) rate limit |
| 잘못된 패킷 | 모든 읽기에 길이·개수 상한 검사. 실패하면 패킷을 버림 |

제약:
- UDP 페이로드는 암호화하지 않습니다.
- REST는 앞단 리버스 프록시에서 TLS를 적용해야 합니다.
- 리버스 프록시 뒤에서는 `Proxy` 섹션을 켜야 IP rate limit이 실제 클라이언트 IP 기준이 됩니다(아래 2.6).
- 서버 상태는 메모리에만 있으므로 재시작하면 룸이 사라집니다.

### 2.6 리버스 프록시 (`Http/ProxySupport.cs`)

- REST만 프록시를 거칩니다. UDP(9050)는 프록시 없이 직접 노출합니다(홀펀칭과 Relay가 실제 주소를 봐야 함).
- 설정 `Proxy`(기본 꺼짐):

| 키 | 기본값 | 의미 |
|---|---|---|
| `TrustForwardedHeaders` | `false` | 믿을 프록시에서 온 `X-Forwarded-For/Proto/Host`를 적용 |
| `KnownProxies` | `[]` | 믿을 프록시 IP 목록. loopback은 켜면 기본으로 믿음(ASP.NET 기본값) |
| `KnownNetworks` | `[]` | 믿을 네트워크 CIDR 목록(예: Docker 브리지 `172.16.0.0/12`) |
| `ForwardLimit` | `1` | `X-Forwarded-For`를 뒤에서부터 몇 단계까지 처리할지. 프록시를 여러 개 거치면 늘림 |

- 켜면 `UseForwardedHeaders`가 파이프라인 맨 앞(인증, rate limiter보다 먼저)에서 `RemoteIpAddress`, scheme, `Host`를 바꿉니다.
  - IP별 rate limit(인증 엔드포인트)이 실제 클라이언트 IP 기준으로 걸립니다.
  - `Udp:PublicHost`를 비워 두면 참가 티켓의 UDP 호스트는 `X-Forwarded-Host`(클라이언트가 접속한 도메인)가 됩니다. 운영에서는 `Udp:PublicHost`를 명시하는 것이 안전합니다.
- 목록에 없는 주소에서 온 헤더는 무시합니다. "모든 주소를 믿음"은 지원하지 않습니다. 헤더를 위조해 rate limit을 피할 수 있기 때문입니다.
- 잘못된 IP/CIDR은 기동할 때 예외로 실패합니다(조용히 무시하면 rate limit이 프록시 IP 기준으로 돌아감).
- 검증: `ProxyTests`(믿는 프록시/믿지 않는 주소/CIDR/꺼짐/잘못된 설정/Forwarded-Host → UDP 호스트). 실제 Kestrel 프로세스에서도 헤더별 rate limit 분리(클라이언트 A 200·200·429, B 200)와 UDP 호스트 치환을 확인했습니다.

개발용 외부망 테스트는 `scripts/external-test.sh`로 Cloudflare Quick Tunnel(REST HTTPS)과 Playit UDP 터널을 조합할 수 있습니다. 별도 개발 서버(REST loopback 18081, UDP 19051)가 Playit의 공인 UDP 호스트/포트를 참가 티켓에 명시합니다. UDP 프록시는 서버가 보는 클라이언트 주소를 바꾸므로 `ForceRelay`로 제어 연결과 게임 데이터 전달을 검증합니다. 이 경로는 직접 P2P 홀펀칭 성공 여부를 검증하지 않습니다. 운영의 직접 UDP 노출 구조는 그대로입니다.

## 3. 클라이언트 Core

```mermaid
flowchart TB
  subgraph Core["P2PNet.Core"]
    Lobby["LobbyClient<br/>(IHttpTransport)"]
    Transport["P2PTransport<br/>NetManager 1개 + NatPunchModule"]
    Control["ControlConnection<br/>룸 상태 모델"]
    Links["PeerLinkManager<br/>DirectLink / RelayLink"]
    Nego["ConnectionNegotiator"]
    Session["NetworkSession<br/>Tick · 스냅샷 · 입력 · 예측 · RPC · 씬 · 마이그레이션"]
  end
  Lobby -->|joinTicket| Control
  Control --> Transport
  Links --> Transport
  Nego --> Links
  Control --> Nego
  Session --> Links
```

- **P2PTransport**: 서버 제어 연결과 피어 직접 연결에 LiteNetLib `NetManager`를 **하나**만 씁니다. 홀펀칭은 게임 연결과 같은 소켓(같은 외부 포트 매핑)에서 해야 하기 때문입니다. 이벤트는 호출하는 쪽의 `Poll()`에서 처리합니다(Unity는 `Update`, CLI는 루프).
- **LobbyClient**: REST 호출을 담당합니다. HTTP 구현은 `IHttpTransport`로 추상화합니다. Core/테스트는 `HttpClient`, Unity는 `UnityWebRequest`를 씁니다. JSON은 Core 내장 파서로 처리합니다(IL2CPP 안전).
- **ControlConnection**: joinTicket으로 서버에 연결하고, 제어 메시지를 받아 룸 상태 모델(멤버, 호스트, 속성)을 유지합니다.
- **PeerLinkManager**: 원격 플레이어별로 `IPeerLink`를 하나씩 둡니다. `Send(player, bytes, delivery)`는 링크 종류와 관계없이 같은 API입니다. 호스트는 모든 클라이언트에 대한 링크를, 클라이언트는 호스트에 대한 링크 하나를 갖습니다.
- **ConnectionNegotiator**: 7장의 Direct 우선 연결 흐름을 실행합니다.
- **NetworkSession**: Tick 기반 게임 세션입니다(4장, 5장). `RoomConnection`을 직접 알지 않고 `IRoomConnection`(`IRoomControl` 제어면 + `IPeerLinks` 게임 링크)에만 의존합니다. Server 모드의 `RoomConnection`과 Steam 모드의 `SteamRoomConnection`이 이 인터페이스를 구현합니다(9장).

### 3.1 연결 흐름

```mermaid
sequenceDiagram
  participant C as Client
  participant S as Server
  participant H as Host
  C->>S: POST /v1/rooms/join {code, password}
  S-->>C: joinTicket, udpEndpoint
  C->>S: UDP Connect(Control, joinTicket)
  S-->>C: RoomState (LocalPlayer, Host, Members)
  S->>H: MemberJoined + ExpectPeer{peer, token}
  S->>C: ConnectToHost{host, token}
  par 500ms 간격 재시도
    C->>S: NatIntroduceRequest(token)
    H->>S: NatIntroduceRequest(token)
  end
  S->>C: NatIntroduce(host 내부/외부 주소)
  S->>H: NatIntroduce(client 내부/외부 주소)
  alt 제한 시간(기본 3초) 안에 펀칭 성공
    C->>H: Connect(Peer, token) → 호스트가 token 확인 후 수락
  else 타임아웃 또는 ForceRelay
    C->>S: RelayData(target=Host, Hello)
  end
  C->>S: LinkReport{Direct*/Relay, RTT}
  C->>H: Hello
  H-->>C: SessionInfo + Full snapshot
```

- 펀칭은 내부 주소(같은 LAN)와 외부 주소를 둘 다 시도합니다. 먼저 성공한 쪽의 `NatAddressType`으로 `DirectInternal`과 `DirectExternal`을 구분합니다.
- 서버는 NAT introduce 요청이 온 외부 주소를 멤버의 제어 연결 주소와 비교해서, 그 요청이 호스트 것인지 클라이언트 것인지 확인합니다. 홀펀칭과 제어 연결이 같은 소켓을 쓰므로 주소가 같습니다. 그래서 token만 훔쳐서는 소개를 받을 수 없습니다. token 하나당 NatIntroduce는 최대 12번까지만 보냅니다.
- 호스트는 `ExpectPeer`로 받은 token, player, epoch가 모두 맞는 직접 연결만 수락하고, 나머지는 `InvalidToken`으로 거부합니다.
- 협상하는 동안(최대 `PunchTimeoutMs`) 클라이언트는 호스트 링크가 없습니다. 게임 세션은 링크가 확정된 뒤에 `Hello`를 보내면서 시작합니다.
- 직접 연결이 나중에 끊기면 양쪽 모두 자동으로 Relay 링크로 바꿉니다.
- 테스트 훅: `LinkSettings.SuppressPunchForTesting`을 켜면 introduce 요청을 보내지 않습니다. 대칭 NAT처럼 펀칭이 실패하는 상황을 흉내 낼 때 씁니다.
- Relay로 폴백하는 경우에도 제어 연결은 그대로 쓰고, 채널 1에 `RelayData`를 실어 보냅니다.
- 디버그 옵션: `ForceRelay`(펀칭 생략), `ForceDirect`(폴백 없이 실패).

## 4. Tick과 시간 동기화

- 기본값은 시뮬레이션 30Hz, 전송 30Hz이고 설정으로 바꿀 수 있습니다. `Tick`은 호스트 기준의 단조 증가 정수입니다.
- **호스트**: 고정 스텝 accumulator로 Tick을 진행합니다. 한 Tick의 처리 순서는 다음과 같습니다.
  1. 입력을 소비합니다.
  2. `FixedUpdateNetwork`를 실행합니다.
  3. 물리를 한 스텝 진행합니다(Unity는 `Physics.Simulate(dt)`).
  4. 전송 주기가 되면 스냅샷을 보냅니다.
- **클라이언트**는 호스트보다 앞선 Tick을 예측하며 진행합니다.
  - 호스트는 스냅샷마다 이 클라이언트의 **입력 도착 여유**를 알려줍니다. 여유는 (마지막으로 받은 입력 Tick − 현재 호스트 Tick)입니다.
  - 클라이언트는 이 값이 목표 margin(기본 2 Tick)에 머물도록 time scale을 ±5% 범위에서 조정합니다. RTT를 따로 추정하지 않아도 지연 변화를 따라갑니다.
  - 목표와의 차이가 임계값(기본 10 Tick)을 넘으면 즉시 재동기화합니다.
- **보간 타임라인**: 프록시 오브젝트는 (추정 호스트 Tick − 보간 지연)을 렌더링합니다. 보간 지연은 전송 간격 2개 + 관측 jitter입니다.
- 테스트는 `ITimeSource`로 시계를 주입하고, 지연과 jitter를 넣은 가짜 시계로 수렴을 검증합니다.
- **핸드셰이크**: 클라이언트는 호스트 링크가 확정되면 `Hello`를 보냅니다. 호스트는 `SessionInfo{tickRate, sendRate, hostTick}`로 답합니다. 클라이언트는 호스트의 rate를 따릅니다.
  - 초기 예측 Tick = hostTick + ⌈(Hello 왕복 시간 / 2) × tickRate⌉ + margin + 1.
  - 링크가 바뀌면 Hello를 다시 보냅니다. 호스트는 중복 Hello를 멱등하게 처리합니다.
- **재동기화 방향**: 너무 뒤처지면 Tick을 앞으로 건너뜁니다. 건너뛴 Tick의 입력은 호스트가 직전 입력으로 채웁니다. 너무 앞서면 Tick을 되감지 않고 그만큼 진행을 멈춥니다(stall). 되감으면 이미 보낸 입력 Tick과 겹치기 때문입니다. 재동기화 직후에는 보정 전 상태를 반영한 피드백이 아직 오고 있으므로, RTT × 1.5 동안 피드백을 무시합니다.
- **보간 오프셋 추정**: 스냅샷 도착 시각으로 "호스트 Tick ↔ 로컬 시간" 오프셋을 추정합니다. 비대칭 필터를 써서, 빨리 도착한 샘플은 빠르게(0.5), 늦은 샘플은 느리게(0.02) 반영합니다. 지터는 늦게 도착한 정도의 EMA로 구하고, 보간 지연에는 그 두 배를 넣습니다. 렌더 Tick은 ±10% 속도로 목표를 따라가고, 5 Tick 넘게 벌어지면 바로 맞춥니다. 받은 적 없는 미래 Tick으로는 외삽하지 않습니다.
- **네트워크 조건 시뮬레이션**: `LinkSettings.SimulatedLatencyMs/JitterMs/LossPercent`는 게임 데이터 수신 경로에 적용됩니다. 지터와 손실은 Unreliable에만 적용하고, reliable은 순서를 유지한 채 지연만 줍니다. LiteNetLib 내장 시뮬레이션은 DEBUG 빌드에서만 동작해서 NuGet 릴리스 DLL에서는 쓸 수 없습니다.

## 5. 오브젝트, 스냅샷, 예측

### 5.1 권한 모델

| 권한 | 의미 | 기본값 |
|---|---|---|
| State Authority | 오브젝트 상태를 시뮬레이션하고 확정하는 쪽 | 호스트 |
| Input Authority | 오브젝트에 입력을 주는 플레이어 | 없음(또는 스폰할 때 지정) |

- 플레이어 캐릭터: State Authority는 호스트, Input Authority는 해당 클라이언트입니다. 클라이언트는 자기 입력으로 예측합니다.
- **State Authority 이양**: 클라이언트가 `AuthorityRequest`를 보내면 호스트가 승인합니다. 클라이언트가 State Authority를 가진 오브젝트는 그 클라이언트가 시뮬레이션합니다. 상태는 `ClientObjectState`로 호스트에 보내고, 호스트가 다른 클라이언트에게 스냅샷으로 전달합니다.
- `NetworkId`는 호스트가 할당합니다. 스냅샷에 `nextNetworkId`가 들어 있어서 새 호스트도 ID 할당을 충돌 없이 이어갑니다.

### 5.2 스냅샷 (상태 기반 복제)

Spawn/Despawn을 별도 reliable 메시지로 보내지 않고 **스냅샷 안에 넣습니다.** 그래서 unreliable 스냅샷과 reliable 이벤트 사이의 순서 문제가 없고, late join도 "베이스라인 없음" 경우 하나로 처리됩니다.

- 호스트는 오브젝트별로 직렬화한 상태를 최근 64 Tick 동안 보관합니다.
- 클라이언트별 베이스라인은 그 클라이언트가 마지막으로 ack한 스냅샷 Tick입니다. ack는 `ClientInput`에 실려 옵니다.
- 스냅샷에 들어가는 내용:
  - 헤더: Tick, 베이스라인 Tick, 입력 도착 여유, 마지막 처리 입력 Tick, `nextNetworkId`
  - **변경되거나 새로 생긴 오브젝트**: 새 오브젝트는 prefabId와 권한 정보를 함께 보냅니다.
  - **베이스라인 대비 사라진 오브젝트 ID**
- 스냅샷 하나가 `MaxGamePacketBytes`(1000)를 넘으면 여러 파트로 나눕니다. 클라이언트는 모든 파트가 도착한 Tick만 ack합니다.
- 클라이언트는 받은 스냅샷을 Tick별로 보관합니다. 베이스라인 + 변경분으로 전체 상태를 복원합니다.
- **구현** (`Runtime/Core/Replication`):
  - `HostReplication`은 전송 Tick마다 모든 오브젝트의 `INetworkObjectHandler.WriteState`를 캡처합니다. 상태가 이전 캡처와 같으면 같은 `byte[]`를 재사용해서, 비교는 대부분 참조 비교로 끝나고 메모리도 아낍니다. 최근 64 Tick을 보관하고, 클라이언트가 ack한 Tick이 그 안에 있으면 델타를 만들고 없으면 전체 상태를 만듭니다.
  - 델타는 **오브젝트 단위**입니다. 오브젝트 상태가 바뀌면 그 오브젝트의 전체 상태 바이트를 보냅니다. 필드 단위 dirty 추적은 하지 않고, Source Generator가 varint와 양자화로 상태 바이트를 작게 유지하는 방식으로 보완합니다(7.5).
  - `ClientReplication`은 파트를 Tick별로 모읍니다(대기 중 최대 8 Tick). 모든 파트가 모이면 복원하고, 그보다 오래된 미완성 Tick은 버립니다. 베이스라인이 없으면 버리는데, ack가 멈추므로 호스트가 곧 전체 상태를 보냅니다.
  - `NetworkObjectRegistry.ApplyWorld`는 복원 상태와 현재 오브젝트를 비교해서 `IObjectSpawner.Spawn/Despawn`, 메타 변경(`MetaChanged`), `ReadState`를 호출합니다. 상태 바이트 참조가 바뀐 오브젝트에만 `ReadState`를 부릅니다. 로컬 플레이어가 State Authority인 오브젝트에는 적용하지 않습니다. 보간 버퍼(오브젝트당 32 샘플)에는 모든 스냅샷을 쌓습니다.
  - 오브젝트 상태 하나는 900바이트 이하여야 합니다. 스냅샷이 32 파트(약 30KB)를 넘으면 예외가 납니다. 8인 파티 게임의 일반적인 오브젝트 수에서는 문제가 되지 않는 크기입니다.
- **스폰 API** (호스트): `Spawn(prefabId, handler, inputAuthority, flags, stateAuthority)`, `Despawn(id)`, `SetAuthority(id, input, state)`.
  - 멤버가 떠나면 호스트가 `DestroyWhen*Leaves` 플래그에 따라 그 멤버의 오브젝트를 제거하거나, 권한을 회수해서 호스트 권한으로 바꿉니다.
- 측정값(loopback, 움직이는 오브젝트 20개, 오브젝트 상태 약 9바이트): 약 7.7KB/s. 바뀌지 않은 월드의 델타 스냅샷은 10바이트입니다. 30% 손실에서도 완성된 모든 Tick의 복원 상태가 호스트 캡처와 바이트 단위로 일치합니다(ReplicationTests).

### 5.3 입력과 예측

- 입력은 사용자가 정의한 struct(`INetworkInput`)입니다. 클라이언트는 매 Tick 입력을 샘플링하고, **최근 3 Tick 분량을 중복해서** unreliable로 보냅니다.
- 호스트는 플레이어별 입력 버퍼를 Tick 순서로 소비합니다. 해당 Tick 입력이 없으면 직전 입력을 반복합니다.
- 오브젝트마다 모드가 있습니다.
  - `Interpolated`: 스냅샷을 보간해서 표시합니다.
  - `Predicted`: 재시뮬레이션에 참여합니다.
- **Reconciliation**: 스냅샷 T를 받으면 다음 순서로 처리합니다.
  1. Predicted 오브젝트를 T 상태로 되돌립니다.
  2. 저장된 로컬 입력으로 T+1부터 현재 Tick까지 `FixedUpdateNetwork`를 다시 실행합니다. 이때 `IsResimulation = true`입니다.
  3. 재시뮬레이션할 최대 Tick 수는 제한합니다(기본 32).
  4. Unity 계층에서 프록시 Rigidbody는 항상 kinematic이라 재시뮬레이션 물리 스텝에 끌려가지 않습니다(7.4.1).
- 효과와 사운드처럼 한 번만 일어나야 하는 이벤트는 `IsForward`일 때만 실행합니다.
- **구현** (`NetworkSession.Prediction.cs`, `Simulation.cs`):
  - 게임은 `ISimulation{WriteInput(tick, writer), Simulate(tick)}`를 구현합니다. `Simulate` 안에서 `TryGetInput<T>(player|entry)`로 입력을 읽습니다.
    - 호스트: 모든 플레이어 입력을 읽을 수 있습니다. 해당 Tick 입력이 없으면 직전 입력이 나옵니다.
    - 클라이언트: 자기 입력만 읽을 수 있습니다.
  - 입력 하나는 128바이트 이하입니다. 링 버퍼 64 Tick에 보관합니다.
  - 호스트는 클라이언트 입력 Tick T를 자기 Tick T에 씁니다. 이미 지나간 Tick의 입력은 버리고 `LateInputs`로 셉니다.
  - **오예측 판정**: 스냅샷 S의 권위 상태 바이트와, 클라이언트가 Tick S에 기록한 예측 상태 바이트를 비교합니다. 그래서 상태 직렬화(양자화 포함)가 결정적이어야 판정이 정확합니다.
    - 다르면 모든 Predicted 오브젝트를 S로 되돌리고, S+1..현재 Tick을 다시 시뮬레이션합니다. 이 동안 `Tick`은 재시뮬레이션 Tick을 가리키고 `IsResimulation = true`입니다.
    - 되돌릴 구간이 `MaxResimulationTicks`를 넘으면 권위 상태로 맞추기만 하고 넘어갑니다(`Snaps`).
  - `NetworkObjectEntry.Predicted` 오브젝트에는 스냅샷 상태를 바로 적용하지 않습니다. 새로 생긴 오브젝트와, 로컬 권한을 방금 잃은 오브젝트는 예외입니다.
  - **State Authority 이양**: 클라이언트가 `RequestStateAuthority(id)`를 보내면 호스트가 `AuthorityRequestFilter`로 판단합니다. 기본 규칙은 "호스트 권한 오브젝트이고, 요청자가 그 오브젝트의 Input Authority일 때"만 승인입니다. Input Authority가 없는 오브젝트는 게임이 필터로 명시적으로 허용해야 가져갈 수 있습니다. `ReleaseStateAuthority`로 돌려줍니다.
    - 소유자는 매 Tick `ClientObjectState`를 보냅니다. 호스트는 이것을 적용한 뒤 다음 캡처에서 다른 클라이언트에게 전달합니다.
    - 권한이 바뀌면 호스트는 해당 오브젝트의 `LatestStateTick`을 현재 Tick으로 올립니다. 그래서 이전 소유자가 보낸 늦은 상태가 새 상태를 덮어쓰지 못합니다.
- 측정값(150ms RTT, 20ms 지터, 5% 손실, 6초 동안 1초마다 방향 전환): 오예측 1~4회, 재시뮬레이션 5~21 Tick, snap 0회. 멈춘 뒤 예측 상태와 호스트 상태가 정확히 일치합니다(PredictionTests).

### 5.4 RPC

- 선언: `[Rpc(RpcSources, RpcTargets, Channel = ..., InvokeLocal = ...)] void Jump(int power, RpcInfo info)`. 선언한 메서드는 **실행 쪽 핸들러**이고, 호출은 Source Generator가 만든 `RpcJump(power)`로 합니다. `RpcInfo`(발신자, 발신 Tick, 로컬 실행 여부)는 마지막 인자로 받을 수 있습니다.
- 역할은 오브젝트 기준입니다: `StateAuthority`(호스트 권한 오브젝트는 현재 호스트), `InputAuthority`, `Proxies`(둘 다 아닌 플레이어), `All`. 한 플레이어가 여러 역할을 가질 수 있습니다.
- 모든 RPC는 **호스트를 거칩니다** (`NetworkSession.Rpc.cs`).
  - 호출: 로컬 역할이 Sources에 없으면 보내지 않습니다. 클라이언트는 호스트에게, 호스트는 대상 클라이언트에게 직접 보냅니다. 호출한 피어가 대상이고 `InvokeLocal`(기본 true)이면 네트워크를 거치지 않고 바로 실행합니다.
  - 호스트 수신: **자기 쪽 선언**(생성 코드의 `TryGetRpcMeta`)으로 발신자 역할을 검사합니다. 클라이언트가 보낸 선언이나 발신자 값은 믿지 않습니다. 통과하면 발신자를 채워서 대상 클라이언트(발신자 제외)에게 전달하고, 호스트가 대상이면 실행합니다.
  - 클라이언트 수신: 호스트가 보낸 RPC만 실행합니다. 대상 오브젝트가 아직 없으면(reliable RPC가 unreliable 스냅샷보다 먼저 도착) 최대 2초, 128개까지 보관했다가 스냅샷 적용 뒤에 실행합니다. 그래서 호스트가 `Spawn` 직후 RPC를 불러도 됩니다.
  - 재시뮬레이션 중의 호출은 무시합니다. 순방향 Tick에서 이미 보냈기 때문입니다.
  - 핸들러 예외는 잡아서 로그만 남깁니다.
- 기본은 ReliableOrdered이고, `Channel = RpcChannel.Unreliable`을 고를 수 있습니다. 인자는 900바이트까지입니다.
- RPC ID는 FNV-1a 32("선언 타입 전체 이름.메서드 이름")입니다(`RpcIds.Compute`). 생성기와 Core가 같은 규칙을 씁니다. 오버로드는 허용하지 않습니다.
- 한계: RPC는 1회성 이벤트라 늦게 들어온 참가자나 마이그레이션 중인 피어는 받지 못합니다. 남아야 하는 결과는 `[Networked]` 상태로 두세요.

### 5.5 씬 전환 (`NetworkSession.Scene.cs`, `NetworkManager.Scene.cs`)

1. 호스트가 `LoadScene(scene)`을 호출하면 loadId를 올리고 모든 클라이언트에 `SceneLoad{loadId, scene}`를 보냅니다. 호스트 자신도 `SceneLoadRequested`를 받습니다.
2. 각 피어는 `INetworkSceneManager`(기본: `SceneManager.LoadSceneAsync(Single)`)로 로드하고 `ReportSceneLoaded(loadId)`를 부릅니다. 클라이언트는 `SceneReady{loadId}`를 보냅니다.
3. 호스트는 자신과 당시 세션의 모든 클라이언트가 준비되면(나간 클라이언트는 제외, 기본 30초 제한) `SceneReady`(Unity: `OnSceneReady`)를 냅니다. 새 씬에서 캐릭터를 스폰하기 좋은 시점입니다.

- **Tick과 스냅샷은 전환 중에도 멈추지 않습니다.** 멈추면 클라이언트 시계 동기화가 깨지기 때문입니다. 대신 Unity 계층이 전환 중 오브젝트를 이렇게 다룹니다.
  - 스폰한 오브젝트는 기본적으로 씬과 함께 사라집니다. 호스트에서 사라지면 despawn되고, 클라이언트에서 먼저 사라진 것은 경고 없이 상태만 보관했다가 despawn을 받습니다. `NetworkObject.PersistAcrossScenes`면 DontDestroyOnLoad로 남습니다.
  - 로드 중에 새로 받은 오브젝트는 DontDestroyOnLoad로 보존했다가 로드가 끝나면 새 씬으로 옮깁니다.
- **씬 오브젝트**(씬에 배치된 NetworkObject): 로드 뒤 에디터 계층 순서(루트 순서 → 계층 순서)로 번호를 붙이고, 프리팹 ID `0x40000000 | (loadId & 0x3FFF) << 16 | index`로 연결합니다. 호스트는 스폰하고, 클라이언트는 새로 만들지 않고 자기 씬의 같은 오브젝트에 연결합니다. 씬 로드보다 스냅샷이 먼저 오면 상태를 보관했다가 로드 뒤에 연결합니다. 호스트가 등록한 스냅샷을 받은 뒤에도 연결되지 않은 로컬 씬 오브젝트(호스트에서 이미 제거된 것)는 지웁니다. 모든 피어가 같은 빌드여야 합니다.
  - 플레이어 빌드의 `GetRootGameObjects`는 씬 파일 저장 순서를 돌려주므로 에디터 계층 순서와 다를 수 있습니다. 그래서 에디터가 씬을 처리할 때(`IProcessSceneWithReport`: 빌드, 플레이 모드 로드) 계층 순서를 `NetworkObject.SceneOrder`(직렬화 필드)에 기록하고, 런타임은 이 값으로 정렬합니다. 순서가 없는 오브젝트(로드 뒤 런타임에 만든 것)는 씬 오브젝트에서 뺍니다. 씬 전체에 순서가 없으면(에디터에서 씬 리로드를 끈 플레이 모드) 순회 순서를 쓰는데, 에디터에서는 그것이 곧 계층 순서입니다.
- 세션 시작: 호스트는 현재 활성 씬을 loadId 1로 정하고 그 씬의 씬 오브젝트를 스폰합니다. 늦게 들어온 참가자는 `SessionInfo`의 현재 씬을 받아서, 이미 그 씬이면 다시 로드하지 않고 연결만 하고, 아니면 로드합니다.
- 씬 정보는 모든 피어가 들고 있어서 호스트 마이그레이션 뒤 새 호스트가 이어받습니다(진행 중이던 대기는 완료로 처리).
- 한계: 호스트가 씬 오브젝트를 모두 제거한 씬에 늦게 참가하면 "등록된 씬 오브젝트가 있는 스냅샷"이 오지 않아 로컬 씬 오브젝트가 남습니다. 로드 중 로딩 화면 같은 연출은 `INetworkSceneManager`를 직접 구현해서 넣습니다.

## 6. 호스트 마이그레이션

```mermaid
sequenceDiagram
  participant S as Server
  participant N as New host
  participant B as Client B
  Note over S: 호스트 제어 연결 끊김 또는 LeaveRoom
  S->>S: 새 호스트 선정, epoch++
  S->>N: HostMigration{newHost, oldHost} (epoch n+1)
  S->>B: HostMigration{newHost, oldHost} (epoch n+1)
  N->>N: 마지막 완성 스냅샷에서 호스트로 승격
  S->>N: ExpectPeer{B, token}
  S->>B: ConnectToHost{N, token}
  B->>N: 3.1과 같은 협상 (Direct 우선, Relay 폴백)
  N-->>B: SessionInfo + Full snapshot (epoch n+1)
```

- 서버 제어 연결은 마이그레이션 중에도 유지됩니다. 그래서 `PlayerRef`와 룸 코드가 바뀌지 않습니다.
- **새 호스트 선정 순서**:
  1. 이전 호스트와의 링크: Direct(펀칭이 되는 NAT일 가능성이 높음) → Relay → 없음. 링크가 없는 멤버는 아직 참가 중이라 게임 상태가 없습니다.
  2. 서버와의 RTT가 낮은 멤버
  3. 먼저 참가한 멤버
- **구현** (`NetworkSession.Migration.cs`):
  - 새 호스트는 게임 시간이 끊기지 않게 Tick을 (마지막 스냅샷 Tick + 그 뒤로 흐른 시간)으로 잡습니다. 이전 호스트의 TickRate/SendRate를 그대로 씁니다.
  - 새 호스트는 모든 오브젝트의 `Predicted`를 끕니다. 이전 호스트가 Input Authority였던 오브젝트는 `CleanupObjectsOf(oldHost)`로 정리합니다. `NextNetworkId`는 (지금 있는 최대 ID + 1) 이상으로 맞춥니다.
  - 나머지 클라이언트는 이전 호스트 기준 스냅샷 기록과 예측 기록을 버리고 `Linking` 상태로 돌아갑니다. 오브젝트는 새 호스트의 전체 스냅샷이 올 때까지 화면에 그대로 남습니다.
  - 클라이언트는 새 호스트에 링크를 맺은 뒤 `Hello(Rejoin)`을 보냅니다. 새 호스트는 이것을 `ClientJoined`가 아니라 `ClientRejoined`로 알립니다. 그래서 게임이 "참가" 처리(예: 아바타 스폰)를 다시 하지 않습니다.
  - 이벤트: `HostMigrationStarted(new, old)`, `HostMigrationCompleted(becameHost)`, `Stopped(MigrationFailed)`. `Started`는 처음 세션에 들어갈 때 한 번만 발생합니다.
- 측정값(loopback, 서버 DisconnectTimeout 2초): 호스트 크래시부터 새 호스트 승격까지 약 1.5초, 정상 이탈은 즉시입니다. 마이그레이션 뒤 공(호스트 권한)은 계속 진행하고, 이전 호스트의 아바타는 제거됩니다. 다른 클라이언트의 아바타 예측은 새 호스트 권위 상태와 다시 정확히 일치합니다(HostMigrationTests).
- **epoch**: 모든 게임 메시지 헤더에 들어 있습니다. 수신 측은 현재 epoch와 다른 메시지를 버립니다.
- **승격**: 새 호스트는 마지막으로 완성된 스냅샷 Tick부터 이어갑니다.
  - 이전 호스트가 State Authority를 갖던 오브젝트는 새 호스트가 넘겨받습니다.
  - Input Authority가 이전 호스트였고 `DestroyWhenInputAuthorityLeaves`가 켜진 오브젝트는 제거합니다.
  - 클라이언트가 State Authority를 가진 오브젝트는 그대로 둡니다.
- 제한 시간(기본 10초) 안에 새 호스트와 링크를 만들지 못한 클라이언트는 `OnShutdown(MigrationFailed)`로 세션을 끝냅니다.
- 한계: 네트워크로 복제되지 않는 호스트 전용 상태는 사라집니다. 게임 코드가 `OnHostMigrated` 콜백에서 다시 만들어야 합니다.
- **Unity 계층**: GameObject는 그대로 두고 역할만 바꿉니다.
  - 새 호스트: Core가 예측을 끄고 호스트 권한 오브젝트를 넘겨받으면, 다음 Tick부터 그 오브젝트들이 `FixedUpdateNetwork`와 물리 대상이 됩니다. 프록시라 kinematic이던 NetworkRigidbody는 원래 설정으로 돌아가 물리로 움직이고, NetworkTransform은 마지막 권위 상태에서 이어갑니다(렌더 보간 위치가 아님).
  - 모든 피어: 예측 여부를 다시 계산하고 모든 behaviour의 `AuthorityChanged()`를 부른 뒤 `OnHostMigrated(runner, becameHost)`를 냅니다. 이전 호스트가 Input Authority였던 오브젝트는 플래그에 따라 제거되고, 이전 호스트는 `OnPlayerLeft`로 알립니다.
  - 현재 네트워크 씬과 씬 오브젝트 연결은 그대로 유지됩니다.
  - 검증(PlayMode): Core 호스트가 떠나면 Direct 링크를 가진 Unity 클라이언트가 새 호스트가 되고, 이어받은 물체가 중력으로 떨어지기 시작하며, Relay로 붙어 있던 다른 클라이언트가 새 호스트의 스냅샷을 받고 입력이 반영됩니다.

## 7. Unity 계층

| 컴포넌트 | 역할 |
|---|---|
| `NetworkManager` | 세션 진입점. 로비 API, `Spawn`/`Despawn`, 콜백, 룸 제어. Core `ISimulation`/`IObjectSpawner` 구현 |
| `NetworkConfig` | ScriptableObject: 서버 URL, App Key, HTTP 백엔드, Tick/Send rate, 타임아웃, 링크/디버그 옵션, 프리팹 테이블 |
| `NetworkPrefabTable` | 에디터가 굽는 프리팹 목록과 ID. 런타임 조회는 `NetworkPrefabRegistry` |
| `NetworkObject` | Core `INetworkObjectHandler` 구현. 권한 조회, `PredictionMode`, behaviour 상태 묶기 |
| `NetworkBehaviour` | `Spawned`, `Despawned`, `FixedUpdateNetwork`, `Render`, `GetInput<T>`, `WriteState`/`ReadState`, 권한 프로퍼티 |
| `INetworkCallbacks` / `NetworkCallbacks` | `OnSessionStarted`, `OnPlayerJoined/Left`, `OnInput`, `OnHostMigrated`, `OnShutdown`, `OnConnectFailed` |
| `NetworkTransform` | 로컬 위치(양자화)·회전(32비트)·스케일 동기화, 시뮬레이션 오브젝트 렌더 보간, 프록시 보간, `Teleport` |
| `NetworkRigidbody` | 3D Rigidbody 속도(`linearVelocity`), 각속도, sleep. 프록시는 kinematic |
| `NetworkAnimator` | float/int/bool 파라미터, 트리거 카운터, 레이어 상태 해시(늦은 참가·보정) |
| `NetworkParticleSystem` | Play/Stop/Emit 카운터와 seed, 루프 파티클 late join 복원 |

### 7.1 프레임 루프

`NetworkManager`는 `DefaultExecutionOrder(-1000)`이라 다른 스크립트보다 먼저 돕니다.

1. `Update`: `NetworkSession.Update()`를 호출합니다. 네트워크 이벤트 처리, Tick 진행, 전송이 모두 여기서 일어납니다. Tick마다 Core가 두 콜백을 부릅니다.
   - `ISimulation.WriteInput`: 모든 콜백의 `OnInput(runner, sink)`을 부르고 `sink`의 마지막 값을 이번 Tick 입력으로 씁니다.
   - `ISimulation.Simulate`: 시뮬레이션할 오브젝트를 NetworkId 순으로 모아 `BeforeTick`(INetworkTickHooks) → `Physics.SyncTransforms()` → `FixedUpdateNetwork` → `Physics.Simulate(DeltaTime)` 한 번 → `AfterTick` 순으로 부릅니다. SyncTransforms는 BeforeTick이 되돌린 Transform을 Rigidbody 자세에 먼저 반영하기 위한 것입니다. 없으면 Simulate 시작 때 동기화되면서 FixedUpdateNetwork의 kinematic `MovePosition`이 취소되고, 정밀도 격자에 맞지 않는 이동(대각선 등)이 한 Tick 걸러 멈춥니다. 대상은 호스트면 State Authority 오브젝트, 클라이언트 순방향 Tick이면 자기 권한 오브젝트와 예측 오브젝트, 재시뮬레이션이면 되돌린 예측 오브젝트만입니다.
2. `LateUpdate`: 클라이언트는 시뮬레이션하지 않는 오브젝트(프록시)를 `Interpolation.RenderTick` 기준으로 보간하고(`IInterpolatedBehaviour`), 모든 오브젝트의 `Render`를 부릅니다.

- 세션 정리(소켓 Dispose)는 LiteNetLib 이벤트 처리 도중에 하지 않습니다. `Stopped` 이벤트나 콜백 안의 `Shutdown()`은 표시만 해 두고, `session.Update()`가 끝난 뒤 처리합니다.
- 사용자 콜백과 behaviour의 예외는 잡아서 로그만 남깁니다. 한 오브젝트의 예외가 스냅샷 전송이나 다른 오브젝트를 멈추지 않게 하기 위해서입니다.
- 물리: 세션이 시작되면 `Physics.simulationMode`를 `Script`로 바꾸고, 세션이 끝나면 원래 값으로 되돌립니다(`NetworkConfig.SimulatePhysics`).
- `Application.runInBackground`를 켭니다(`NetworkConfig.RunInBackground`). 포커스를 잃어도 Tick과 타임아웃이 멈추지 않게 하기 위해서입니다.

### 7.2 오브젝트 상태 레이아웃

오브젝트 상태는 `NetworkObject` 아래(자식 포함) `NetworkBehaviour`들의 상태를 **계층 순서대로** 이어 붙인 것입니다. behaviour마다 varint 길이를 앞에 붙입니다.

```
object state = [len₀][behaviour₀ state] [len₁][behaviour₁ state] ...
```

- 길이가 있어서 보간할 때 behaviour별로 두 상태(from/to)를 따로 읽을 수 있습니다(`BitReader.ReadSlice`, 복사 없음). behaviour 하나가 덜 읽거나 더 읽어도 다른 behaviour에 영향이 없습니다.
- behaviour 목록은 처음 쓸 때(`Attach`/`WriteState`/`ReadState`) 모읍니다. 런타임에 컴포넌트를 붙여 만든 템플릿도 쓸 수 있습니다. 스폰한 뒤에는 목록을 바꾸면 안 됩니다. 중첩 `NetworkObject`는 지원하지 않습니다.
- `NetworkBehaviour.WriteState/ReadState`의 기본 구현은 `SerializeNetworked/DeserializeNetworked`(Source Generator가 `[Networked]` 필드로 생성, 7.5)를 부릅니다. 직접 상태를 쓰려면 override합니다.
- 잘못된 상태(길이 초과, 데이터 부족, behaviour 예외)는 오브젝트당 한 번만 로그를 남기고 무시합니다. Core의 스냅샷 적용 루프까지 예외가 올라가면 나머지 오브젝트 적용이 중간에 끊기기 때문입니다.
- 예측이 정확하려면 호스트와 클라이언트가 같은 상태에서 같은 계산을 해야 합니다. 양자화해서 보내는 값은 Tick마다 네트워크 정밀도로 맞춰 두세요(NetworkTransform/NetworkRigidbody의 `SnapToNetworkPrecision`, 7.4.1). 그러면 되돌린 뒤에도 권위 상태와 예측이 바이트 단위로 같아집니다.

### 7.3 스폰과 프리팹 ID

- 호스트 `Spawn(prefab, position, rotation, inputAuthority, flags, onBeforeSpawned)`: 프리팹을 Instantiate하고, `onBeforeSpawned`로 초기 상태를 채운 뒤 Core에 등록합니다. 등록 시 `Objects.Spawned` 이벤트로 `Attach` → `Spawned()`가 호출됩니다. 위치/회전 인자는 로컬 인스턴스에만 적용되므로, 클라이언트와 맞추려면 상태 behaviour(NetworkTransform 등)가 필요합니다.
- 클라이언트: 스냅샷에 새 오브젝트가 나오면 `IObjectSpawner.Spawn`에서 같은 프리팹을 Instantiate합니다. 첫 권위 상태를 적용한 뒤 `Spawned()`가 호출됩니다. 모르는 프리팹 ID는 오류 로그를 남기고 상태만 보관합니다(`BufferedObjectHandler`).
- 제거는 호스트/클라이언트 모두 `Objects.Despawned` 이벤트에서 처리합니다: `Despawned()` → `Destroy`.
- 게임 코드가 스폰된 오브젝트를 `Destroy`하면 호스트는 네트워크에서도 제거합니다. 클라이언트는 경고를 남기고 상태만 보관합니다(클라이언트는 제거 권한이 없음).
- `PredictionMode`: `Auto`(로컬 Input Authority면 예측), `Interpolated`, `Predicted`. 권한이 바뀌거나 마이그레이션이 끝나면 다시 계산합니다.
- 프리팹 ID
  - 에디터가 구운 ID: 프리팹 GUID의 FNV-1a 32비트 해시에 최상위 비트를 켠 값입니다(`NetworkPrefabId.FromGuid`). 모든 피어가 같은 빌드를 쓰므로 일치합니다. 해시가 겹치면 베이커가 오류를 냅니다.
  - 코드로 등록한 ID: `Prefabs.Register(template, id)`에서 id는 1..0x3FFFFFFF(`NetworkPrefabId.MaxRuntimeId`)입니다. 0x40000000 비트는 씬 오브젝트 ID가 씁니다. 비활성 템플릿 GameObject도 됩니다(스폰된 인스턴스는 활성화).
  - 베이커(`P2PNet/Rebake Prefab Tables`)는 루트에 `NetworkObject`가 있는 프리팹을 모읍니다. 프리팹이 추가/삭제/이동되면 `AutoCollect` 테이블을 자동으로 다시 굽습니다. `P2PNet/Create Config Assets`는 `Assets/P2PNet/Resources/NetworkConfig.asset`(자동 로드)과 테이블을 만듭니다.

### 7.4 세션 수명과 콜백

- `CreateRoomAsync` / `JoinRoomAsync` / `QuickJoinAsync`: 필요하면 게스트 로그인 → 로비 REST → `RoomConnection.Join` → 세션 `Started`까지 기다립니다. 실패하면 `LobbyException` 또는 `NetworkConnectException`(서버 `DisconnectCode` 포함)을 던지고 `OnConnectFailed`를 부릅니다. 시간 제한은 `ConnectTimeoutSeconds`입니다. `Shutdown()`으로 취소할 수 있습니다.
- `OnPlayerJoined`는 **룸 멤버십** 기준입니다. 세션이 시작될 때 이미 있던 멤버(자신 포함)와 그 뒤에 들어온 멤버마다 한 번 호출되고, 호스트 마이그레이션으로는 다시 호출되지 않습니다. 모든 피어가 받습니다. 캐릭터 스폰은 보통 `if (runner.IsHost)`로 여기서 합니다.
- `OnShutdown(reason)`: 시작된 세션이 끝났을 때 호출됩니다. reason은 `Requested`/`Disconnected`/`Kicked`/`ServerShutdown`/`MigrationFailed`/`Replaced`(같은 계정의 다른 연결이 들어옴)입니다. 이때 스폰된 오브젝트는 이미 정리되어 있습니다.
- 로비 HTTP 백엔드: `HttpBackend.Auto`는 https면 UnityWebRequest, http(개발 서버)면 HttpClient를 씁니다. Unity 6의 기본 Player Setting은 UnityWebRequest로 평문 HTTP를 막기 때문입니다. 릴리스 빌드(`Application.isEditor`와 `Debug.isDebugBuild`가 모두 false)에서 loopback이 아닌 http 주소는 `Auto`/`HttpClient`여도 오류를 로그로 남기고 UnityWebRequest를 씁니다. 기기 ID와 토큰을 평문으로 보내지 않고 Unity의 HTTP 차단 설정을 따르게 하려는 것입니다. 판정은 `NetworkConfig.IsDevelopmentBuild`(테스트에서 바꿀 수 있는 static 훅)로 합니다.
- 게스트 기기 ID는 PlayerPrefs에 저장한 랜덤 값입니다. 에디터에서는 `Application.dataPath` 해시를 키에 붙여서, 복제한 프로젝트(Multiplayer Play Mode 등)가 서로 다른 계정을 쓰게 합니다.
  - 데스크톱 빌드를 같은 기기에서 동시에 여러 개 띄우면 PlayerPrefs를 같이 씁니다. 그대로면 모두 같은 계정이 되고, 한 인스턴스가 다른 인스턴스의 룸에 들어갈 때 서버가 재접속으로 보고 호스트를 끊습니다.
  - 그래서 `InstanceSlot`이 loopback TCP 포트(앱 식별자로 정한 시작 포트부터 16개)를 listen해서 인스턴스 번호를 잡습니다. 슬롯 0은 기존 키(`P2PNet.DeviceId`), 슬롯 n은 `P2PNet.DeviceId.n`을 씁니다.
  - 포트는 프로세스가 끝나면(비정상 종료 포함) OS가 풀어 줍니다. 잠금 파일은 Mono/IL2CPP에서 프로세스 간 잠금이 보장되지 않아서 쓰지 않았습니다.
  - 검증: macOS Mono 빌드 두 개를 동시에 띄워 방 생성/참가, 정상 종료와 `kill -9` 뒤 슬롯 재사용. 실제 게임 프로젝트의 Windows, macOS, Linux 플레이어 빌드와 IL2CPP 빌드에서도 동작을 확인했습니다.
- 알려진 한계: 호스트는 클라이언트 권한 오브젝트(ClientObjectState)를 보간하지 않고 최신 값을 그대로 보여줍니다. `Shutdown`은 LeaveRoom을 보낸 직후 소켓을 닫아서, 서버에는 대개 "disconnected"로 기록됩니다(처리 결과는 같음).

### 7.4.1 NetworkTransform / NetworkRigidbody

- **시뮬레이션 상태와 화면 표시를 분리합니다.** NetworkTransform은 마지막 두 Tick의 시뮬레이션 값(이전/현재)을 따로 들고 있습니다.
  - `AfterTick`: FixedUpdateNetwork와 물리가 움직인 Transform을 캡처하고 네트워크 정밀도로 맞춥니다(`SnapToNetworkPrecision`). 호스트와 예측 클라이언트가 같은 양자화 값에서 출발해야 예측 바이트 비교가 맞기 때문입니다.
  - `Render`(시뮬레이션하는 오브젝트): 이전/현재 Tick 사이를 `LocalAlpha`로 보간해서 Transform에 씁니다. 그래서 30Hz Tick이어도 화면은 부드럽습니다.
  - `BeforeTick`: 렌더 보간이 바꾼 Transform을 시뮬레이션 값으로 되돌립니다. 그래서 **FixedUpdateNetwork 밖에서 Transform을 바꾸면 되돌려집니다.** 코드로 옮길 때는 `Teleport`를 씁니다(teleportKey가 바뀌어서 프록시도 보간하지 않고 바로 옮김).
  - 프록시: `IInterpolatedBehaviour`로 두 스냅샷 사이를 Lerp/Slerp합니다.
  - 상태: `u8 teleportKey`, 위치(±512, 0.01 기본), 회전 smallest-three 32비트, 스케일(선택). 모든 피어가 같은 프리팹 설정을 써야 합니다.
- **NetworkRigidbody**: 같은 오브젝트의 NetworkTransform이 위치/회전을 맡고, 여기서는 속도·각속도(±64, 0.01)와 sleep을 보냅니다.
  - 시뮬레이션하는 피어: 원래 Rigidbody 설정대로 물리가 움직입니다. `BeforeTick`에서 속도를 시뮬레이션 상태로 되돌립니다(예측 보정 뒤 재시뮬레이션이 권위 속도에서 시작하도록).
  - 프록시: kinematic으로 고정해서 로컬 물리(중력 등)가 움직이지 못하게 하고, NetworkTransform 보간을 따릅니다. 권한이 바뀌면 원래 설정으로 돌아갑니다. `Rigidbody.interpolation`은 끕니다.
  - 한계: 클라이언트에서 예측하는 물체가 프록시(kinematic)와 부딪히면 호스트와 결과가 달라 보정이 생깁니다. PhysX는 피어 사이에 결정적이지 않으므로, 예측 물리는 보정을 전제로 씁니다.
- 검증: 호스트 Tick 물리로 떨어지는 상자의 위치/속도가 Core 클라이언트에서 자유 낙하 식과 맞고, Core 호스트가 움직이는 물체는 Unity 클라이언트에서 kinematic으로 호스트 값을 따릅니다(PlayMode).

### 7.4.2 NetworkAnimator / NetworkParticleSystem (표현용 상태)

- 1회성 효과도 **이벤트 메시지가 아니라 상태 안의 카운터**로 보냅니다. 스냅샷 기반이라 손실과 순서에 강하고, 늦게 참가한 피어는 첫 상태를 "기준값"으로만 받습니다(이미 지난 효과는 다시 재생하지 않음).
- 권한 쪽(State Authority, 예측 중인 피어)이 `SetTrigger`/`Play`/`Stop`/`Emit`을 부르면 카운터가 오르고 로컬에서 바로 실행됩니다. 재시뮬레이션 중에는 카운터만 올리고 효과는 내지 않습니다. 프록시는 받은 카운터가 바뀌었을 때 한 번 실행합니다. 프록시에서 부르면 화면에만 적용됩니다.
- NetworkAnimator: float/int/bool 파라미터(커브 제어 파라미터 제외)는 매 상태에 싣고, 트리거는 트리거별 u8 카운터, 레이어마다 현재(전이 중이면 다음) 상태 해시를 싣습니다. 첫 상태에서 그 상태로 바로 이동하고, 이후에는 전이 중이 아닌데 3번 연속 다르면 `Play`로 맞춥니다. 모든 피어가 같은 AnimatorController를 써야 합니다(파라미터 순서).
- NetworkParticleSystem: `u8 play, u8 stop, u8 emit, u16 emitCount, bool playing, u32 seed`. seed는 (NetworkId, playCounter)로 정해서 호스트와 예측 클라이언트가 같은 값을 냅니다. 재생 전에 `randomSeed`를 맞춰 모든 피어가 같은 모양을 봅니다.
- 이 두 컴포넌트는 `ComparePrediction = false`입니다. NetworkObject가 `IPredictionComparer`를 구현해서, 예측 판정 때 이런 behaviour의 상태는 비교하지 않습니다. 프레임 단위로 바뀌는 Animator 상태 때문에 불필요한 되돌리기가 생기지 않게 하기 위해서입니다.
- 검증(PlayMode):
  - 단위(`PresentationComponentTests`): 상태 바이트를 직접 넘겨 파라미터, 트리거 1회, 늦은 참가 레이어 상태, 같은 seed, Emit 중복 방지를 확인합니다.
  - 네트워크(`NetworkManagerPlayModeTests.Presentation.cs`): 한 프로세스에 Unity NetworkManager 3개(호스트, 클라이언트, 늦게 참가한 클라이언트)를 두고 테스트 서버와 실제 UDP(loopback 직접 연결)로 붙입니다. Physics.Simulate가 전역이라 모두 `SimulatePhysics = false`로 돕니다.
    - 호스트가 Speed/Grounded/Combo를 바꾸고 `SetTrigger("Jump")`, `Play()`, `Emit(5)`를 부르면 클라이언트 Animator가 Jumping으로 가고 파라미터가 같아지며, 같은 seed로 입자 5개가 나옵니다. 이후 스냅샷에서 트리거와 Emit이 다시 실행되지 않고, 두 번째 `Emit(3)`은 개수까지 전달됩니다.
    - 늦게 참가한 클라이언트는 트리거 없이 Jumping 상태로 바로 가고, 재생 중인 루프 파티클은 같은 seed로 재생하되 지난 Emit은 재생하지 않습니다(입자 0개).
    - 파라미터 변경과 `Stop()`은 두 클라이언트 모두에 전달됩니다(StopEmitting이라 살아 있는 입자는 유지).

### 7.5 Source Generator (`dotnet/P2PNet.SourceGen`)

```csharp
public partial class Player : NetworkBehaviour
{
    [Networked] private int _score;                                              // → public int Score { get; set; }
    [Networked(Min = -50, Max = 50, Precision = 0.01f)] private Vector3 _position;  // 1cm 양자화
    [field: Networked] public PlayerRef Owner { get; set; }                       // 자동 프로퍼티도 가능

    [Rpc(RpcSources.InputAuthority, RpcTargets.StateAuthority)]
    private void RequestJump(int power, RpcInfo info) { ... }                    // 호출: RpcRequestJump(3)
}
```

- `IIncrementalGenerator`, netstandard2.0, Microsoft.CodeAnalysis 4.3.0(Unity 요구사항)입니다. 생성 코드는 C# 9로 컴파일됩니다.
- `[Networked]` 필드마다 `SerializeNetworked`/`DeserializeNetworked` override에 **선언 순서대로** 읽기/쓰기 코드를 만듭니다. 이 순서가 behaviour 상태 레이아웃입니다. 상속한 behaviour는 base 필드를 먼저 씁니다. `_score`/`m_score`/`score` 필드는 `Score` 프로퍼티도 만듭니다(C# 9에는 partial property가 없음). 이름이 겹치면 P2PN008 경고를 내고 프로퍼티만 생략합니다.
- 변경 추적(dirty)은 하지 않습니다. 복제는 오브젝트 상태 바이트 비교로 델타를 만들기 때문입니다(5.2).
- 지원 타입과 인코딩 (RPC 인자도 같음):

| 타입 | 인코딩 |
|---|---|
| bool | 1비트 |
| byte, sbyte | 8비트 |
| short, int, long | zigzag varint |
| ushort, uint, ulong, char | varuint |
| float, double | 32/64비트. float는 `Min/Max/Precision`으로 양자화 |
| string | UTF-8, 길이+1 varuint 접두사, 기본 256바이트(`MaxLength`) |
| enum | 밑 타입 부호에 따라 varint/varuint |
| Tick, NetworkId | varuint |
| PlayerRef | varuint |
| NetVector3/Vector3 | float 3개, 또는 `Min/Max/Precision` 양자화 |
| NetVector2/Vector2 | float 2개 |
| NetQuaternion/Quaternion | smallest-three 32비트 |
| Color / Color32 | float 4개 / 바이트 4개 |
| Vector2Int, Vector3Int | varint 2/3개 |
| `INetworkStruct` struct | 사용자 `Write`/`Read` |

- 진단: P2PN001 partial 아님(바깥 타입 포함), P2PN002 NetworkBehaviour 아님, P2PN003 지원하지 않는 타입, P2PN004 잘못된 옵션, P2PN005 static/readonly/const 필드, P2PN006 잘못된 RPC 시그니처(static, 반환값, 제네릭, ref/out/in/params, RpcInfo 위치), P2PN007 RPC 이름(`Rpc`로 시작, 오버로드, `RpcXxx` 충돌), P2PN008 프로퍼티 이름 충돌(기존 멤버나 타입 이름과 같음, 경고).
- 배포: `dotnet build dotnet/P2PNet.SourceGen -c Release`가 DLL을 `Runtime/Unity/Plugins/SourceGen/`에 복사합니다. `.meta`는 `RoslynAnalyzer` 라벨과 모든 플랫폼 비활성으로 고정되어 있습니다. DLL이 P2PNet.Unity asmdef 폴더 안에 있으므로 P2PNet.Unity를 참조하는 어셈블리(asmdef, Assembly-CSharp)에만 적용됩니다. `scripts/unity-test.sh`는 실행 전에 Release 빌드를 해서 DLL을 최신으로 맞춥니다.

### 7.6 기타

- Domain Reload가 꺼진 에디터 설정을 지원합니다. static 상태는 `SubsystemRegistration`에서 초기화합니다.
- 샘플 `Samples~/PartyDemo`: 빈 씬에 `PartyDemoBootstrap` 하나만 붙이면 카메라/바닥/NetworkManager/플레이어 템플릿을 코드로 만들고 IMGUI 로비(룸 생성, 코드 참가, 빠른 참가, 공개 룸 목록)를 띄웁니다.

## 8. 구현 현황

| 영역 | 상태 |
|---|---|
| 스캐폴딩, 빌드, Unity 테스트 파이프라인 | 완료 |
| Protocol 직렬화, 제어 메시지 | 완료 |
| 인증 (게스트 JWT, IAuthProvider) | 완료 |
| 로비 REST, LobbyClient, CLI | 완료 |
| 리버스 프록시 (X-Forwarded-For/Proto/Host, 믿을 프록시/CIDR) | 완료 (통합 테스트 + 실제 Kestrel 프로세스 확인. 실제 리버스 프록시 뒤의 동작은 실제 게임 프로젝트의 배포에서 확인) |
| UDP 제어 채널, 룸 멤버십 | 완료 |
| Relay (PeerLinkManager, RelayLink) | 완료 |
| 홀펀칭, Direct 우선 연결 | 완료 (loopback 자동 테스트 + 실제 게임 프로젝트로 실제 NAT 환경 확인) |
| Tick, 핸드셰이크, 시간 동기화, 보간 타임라인 | 완료 |
| 오브젝트 복제, 델타 스냅샷, 보간 버퍼 | 완료 |
| 입력, 예측, Reconciliation, State Authority 이양 | 완료 |
| RPC (호스트 경유 라우팅, 권한 검사, 스폰 전 보관) | 완료 |
| Source Generator ([Networked], [Rpc], 진단) | 완료 (Unity 에디터에서 asmdef/Assembly-CSharp 적용 확인) |
| 호스트 마이그레이션 (서버 + Core + Unity) | 완료 |
| Unity NetworkManager, NetworkObject, NetworkBehaviour, 프리팹 테이블, 샘플 | 완료 (Unity↔Core 봇 PlayMode 통합 테스트) |
| NetworkTransform, NetworkRigidbody | 완료 |
| NetworkAnimator, NetworkParticleSystem | 완료 (PlayMode 단위 테스트 + Unity 호스트/클라이언트 3피어 네트워크 테스트) |
| 씬 전환 (SceneLoad/SceneReady, 씬 오브젝트, 늦은 참가) | 완료 (자동 테스트는 런타임 씬 로더로 검증, 실제 Build Settings 씬 로드는 실제 게임 프로젝트에서 확인) |
| 텍스트·음성 채팅 (TextChat, VoiceChat, Unity 컴포넌트) | 완료 (인프로세스 룸 위의 dotnet 테스트, 가짜 Steam PlayMode 테스트. 마이크 입력과 스피커 재생은 실제 에디터에서 돌려 보지 않음) |
| Steam 룸 비밀번호, 친구 전용·비공개 룸 | 완료 (가짜 Steam 테스트. 실제 Steam 계정으로는 아직 확인하지 않음) |
| Steam 모드 (Steam 로비, Steam Datagram Relay, 호스트 승계, 초대) | 완료. 0.3부터 어댑터는 Facepunch.Steamworks이고, 아래 실제 Steam 확인은 이전 Steamworks.NET 어댑터로 한 것입니다. 자동 테스트는 인메모리 가짜 Steam으로 합니다. 실제 Steam은 macOS 에디터에서 계정 하나로 초기화, 로비 생성, 룸 정보 게시, 속성 변경, 검색, 호스트 세션, 이탈까지 확인했습니다. 여러 계정 사이의 참가, SDR 송수신, 실제 호스트 교체는 실제 게임 프로젝트의 4인 플레이로 확인했습니다. Windows, macOS, Linux 플레이어 빌드와 IL2CPP 빌드에서 동작했고 초대도 동작했습니다. 초대 오버레이(테스트용 App ID에서는 뜨지 않음)는 미확인 |
| Docker 패키징 (Dockerfile, compose, .env.example) | 완료. 같은 빌드 컨텍스트로 restore/publish와 Production 기동(서명 키 필수, REST, UDP Relay, 마이그레이션)은 확인했습니다. `docker build`와 컨테이너 실행은 실제 게임 프로젝트의 배포에서 확인했습니다(저장소 개발 환경에는 Docker가 없음). |

## 9. Steam 모드

`NetworkConfig.Mode = Steam`이면 P2PNet 서버를 쓰지 않습니다. 서버가 하던 일을 다음처럼 나눕니다.

| 서버 모드에서 서버가 하던 일 | Steam 모드 |
|---|---|
| 인증 | Steam 계정(SteamID64). Steam이 발신자를 보증합니다 |
| 룸 생성/목록/코드 참가/빠른 참가 | Steam 로비와 로비 데이터 검색 (`SteamLobbyClient`) |
| 멤버십, `PlayerRef` 할당, 호스트와 epoch 결정 | 호스트(로비 소유자)가 로비 데이터에 게시하는 룸 상태 (`SteamRoomConnection`) |
| NAT 통과, Relay | Steam Datagram Relay (ISteamNetworkingSockets의 릴레이 소켓) |
| 룸 비밀번호 | 호스트가 멤버 데이터의 참가 증명을 확인(9.6) |
| 호스트 이탈 감지와 새 호스트 선정 | Steam 로비 소유권 이전 |

### 9.1 구성

```mermaid
flowchart TB
  subgraph Core["P2PNet.Core (Steamworks 참조 없음)"]
    Session["NetworkSession"]
    IRC["IRoomConnection<br/>IRoomControl + IPeerLinks"]
    RC["RoomConnection<br/>(Server 모드)"]
    SRC["SteamRoomConnection<br/>(Steam 모드)"]
    SLC["SteamLobbyClient"]
    ISP["ISteamPlatform"]
  end
  subgraph Steam["P2PNet.Steam (Facepunch.Steamworks가 있을 때만 컴파일)"]
    SWP["FacepunchSteamPlatform"]
  end
  Session --> IRC
  RC -.구현.-> IRC
  SRC -.구현.-> IRC
  SRC --> ISP
  SLC --> ISP
  SWP -.구현.-> ISP
```

- **`ISteamPlatform`** (`Runtime/Core/Steam`): P2PNet이 쓰는 Steam 기능(계정, 로비, P2P 메시지)의 인터페이스입니다. Core는 Steamworks를 참조하지 않아서 Steam 모드 로직 전체를 `dotnet test`로 검증합니다. 콜백과 이벤트는 `Poll()` 안에서만 발생합니다.
- **`FacepunchSteamPlatform`** (`Runtime/Steam`, asmdef `P2PNet.Steam`): Facepunch.Steamworks 구현입니다. asmdef의 `defineConstraints`가 `P2PNET_FACEPUNCH`를 요구하고, 에디터 스크립트 `Editor/FacepunchDefine.cs`가 프로젝트에 `Facepunch.Steamworks.*` DLL이 있으면 Standalone 대상에 이 심볼을 넣고 없으면 뺍니다. 로드되면 `NetworkManager.SteamPlatformFactory`에 자신을 등록합니다. 게임이 이미 Steam을 초기화했으면(`SteamClient.Init`) 그대로 쓰고 종료할 때 내리지 않고, 아니면 `FacepunchSteamPlatform.AppId`, `NetworkConfig.SteamAppId`, `steam_appid.txt` 순서로 찾은 앱 ID로 초기화합니다. Facepunch의 이벤트와 비동기 결과는 큐에 모았다가 `Poll()` 안에서 넘깁니다. Facepunch는 플랫폼마다 어셈블리 이름이 달라서(Win64, Win32, Posix) 바이너리 패키지는 이 폴더를 소스로 넣습니다.
- **`SteamLobbyClient`**: `LobbyClient`에 해당합니다. 결과는 `SteamRoomTicket`(로비 ID와 입장 nonce)이고, 오류는 서버 모드와 같은 `LobbyException` 코드로 냅니다.
- **`SteamRoomConnection`**: `RoomConnection`에 해당합니다. 제어면(`IRoomControl`)과 게임 링크(`IPeerLinks`)를 모두 구현합니다.
- Unity: `NetworkManager.Steam.cs`. 룸 API는 모드에 따라 `LobbyClient` 또는 `SteamLobbyClient`로 갈라지고, 그 뒤(`ConnectAsync`, 세션 수명, 콜백)는 공통입니다.

### 9.2 스레드 규칙

Steam API는 메인 스레드에서만 부릅니다. `SteamLobbyClient`의 요청은 여러 단계(로비 생성 → 로비 데이터 쓰기)를 잇는데, 일반 `await`는 이어지는 코드를 SynchronizationContext로 보내고 `ConfigureAwait(false)`는 Unity 메인 스레드에서 완료되면 스레드 풀로 보냅니다. 그래서 완료한 스레드에서 바로 이어 실행하는 자체 awaiter(`InlineAwaitable`)를 씁니다. 요청의 모든 단계는 `ISteamPlatform.Poll()`이나 `SteamLobbyClient.Update()` 안에서 실행됩니다. 다른 스레드에서 온 취소는 표시만 해 두고 `Update()`가 처리합니다(`RequestSteps_RunOnThePollingThread_EvenWithASynchronizationContext`).

### 9.3 룸 상태와 멤버십

로비 데이터 형식은 [protocol.md 8장](protocol.md#8-steam-모드-로비-데이터)에 있습니다.

- 호스트는 로비 소유자입니다. 로비 데이터는 Steam이 소유자만 쓰게 막으므로, 호스트만 룸 상태를 게시할 수 있습니다.
- 룸 상태(`SteamRoomState`: epoch, revision, 호스트, 다음 `PlayerRef`, 멤버 표)는 로비 데이터 값 **하나**에 담습니다. 다른 피어가 항상 일관된 한 시점의 상태를 보게 하기 위해서입니다.
- 참가 절차:
  1. 클라이언트가 Steam 로비에 들어가고, 멤버 데이터에 입장 표시(`프로토콜 버전.nonce`)를 씁니다.
  2. 호스트가 그 멤버를 표에 넣고(`PlayerRef` 할당) 상태를 게시합니다.
  3. 클라이언트는 표에서 자기 SteamID와 nonce를 찾으면 참가가 확정됩니다(`Joined`).
- nonce는 입장마다 새로 만듭니다. 같은 계정이 나갔다 다시 들어오면 호스트가 nonce가 바뀐 것을 보고 이전 항목을 지우고 새 `PlayerRef`를 줍니다. `PlayerRef`는 재사용하지 않습니다.
- 호스트는 입장 표시가 없는 멤버, 프로토콜 버전이 다른 멤버, 강퇴 목록에 있는 계정은 받지 않습니다.
- **처리 방식**: Steam 콜백마다 상태를 조금씩 고치지 않고, "지금 로비가 어떤 상태인가"를 보고 맞춥니다(`Evaluate`). 콜백은 다시 맞춰 볼 계기일 뿐이고, 1초마다(`ReconcileIntervalSeconds`) 한 번 더 맞춥니다. 콜백을 놓치거나 순서가 바뀌어도 같은 결과에 도달합니다.
- 다른 피어는 게시된 상태가 적용된 것보다 새로울 때만 적용합니다: epoch가 크거나, 같은 호스트의 더 큰 revision. 같은 epoch에 호스트가 다르면 실제 로비 소유자가 쓴 쪽을 따릅니다. 형식이 틀린 값은 무시합니다.
- 이벤트 순서는 서버 모드와 같습니다: 멤버 이탈 → 호스트 교체 → 멤버 참가. 호스트는 새 멤버의 링크를 만든 뒤에 `MemberJoined`를 냅니다.

### 9.4 게임 링크

- 피어마다 가상 포트 `SteamChannel`의 릴레이 소켓에서 받습니다. 상대에게 처음 보낼 때 릴레이 연결을 열므로(`ConnectRelay`) 세션에는 협상 단계가 없고, 연결 전에 보낸 신뢰성 메시지는 큐에 넣습니다. 양쪽이 동시에 연결하면 SteamID가 작은 쪽이 연 연결을 남깁니다. 메시지마다 1바이트 플래그를 붙입니다(protocol.md 8.4). 클라이언트는 참가가 확정되면 호스트 링크를, 호스트는 멤버를 받을 때 그 멤버의 링크를 만듭니다. 세션은 항상 클라이언트의 `Hello`로 시작됩니다.
- 세션 요청은 호스트면 표에 있는 멤버, 클라이언트면 현재 호스트의 것만 받아들입니다. 받은 메시지도 같은 기준으로 거릅니다. 발신자는 Steam이 SteamID로 보증합니다.
- 메시지 크기는 `MaxGamePacketBytes + 16` 이하만 받습니다. `Delivery`는 reliable(ReliableOrdered로 전달)과 unreliable 두 가지로 매핑합니다.
- `LinkType.Steam`은 로컬 표시용입니다. 서버 제어 메시지에는 실리지 않습니다(서버는 `Relay`보다 큰 값을 거부).
- 호스트가 멤버에게서 첫 게임 데이터를 받으면 그 멤버를 `linked`로 표시해 게시합니다. "게임 상태를 가진 피어"라는 뜻이고 호스트 승계 후보를 고를 때 씁니다.
- Steam 세션이 실패하면(`SessionFailed`) 클라이언트는 호스트 링크 객체를 새로 만듭니다. 세션이 링크가 바뀐 것을 보고 `Hello`를 다시 보내고, 그 전송이 Steam 세션을 다시 맺습니다. `SteamHostTimeoutSeconds` 안에 호스트의 데이터가 다시 오거나 호스트가 바뀌지 않으면 연결을 끝냅니다.
- `LinkSettings.Simulated*`(지연/지터/손실)는 Steam 링크의 수신 경로에도 적용됩니다.

### 9.5 호스트 승계

- **정상 이탈**: 떠나는 호스트가 `linked` 멤버 중 지연이 가장 작은 멤버에게 `SetLobbyOwner`로 소유권을 넘기고 나갑니다.
- **크래시**: Steam이 끊긴 호스트를 로비에서 빼면서 남은 멤버 중 하나에게 소유권을 줍니다. 누구에게 줄지는 Steam이 정합니다.
- 소유권을 받은 피어는 최신 상태를 기준으로 epoch를 올리고, 로비에 없는 멤버와 이전 호스트를 뺀 표를 게시합니다(`Claim`). 나머지 피어는 그 상태를 보고 `HostMigrated`를 냅니다. 이후는 6장과 같습니다.
- 소유권을 받은 피어가 아직 `linked`가 아니면(참가 중이라 게임 상태가 없음) `linked` 멤버에게 소유권을 다시 넘깁니다. 그런 멤버가 없을 때만 자신이 호스트가 됩니다.
- 소유권 이전과 로비 이탈은 따로 도착하는 콜백입니다. 새 호스트가 이어받는 시점에 이전 호스트가 아직 로비 멤버 목록에 남아 있을 수 있어서, 이전 호스트의 입장 nonce를 기억해 두고 그 기록으로는 다시 받지 않습니다.

### 9.6 강퇴와 룸 속성

- 강퇴: 호스트가 강퇴 목록(로비 데이터, 최근 64명)에 올리고 표에서 뺍니다. 강퇴된 클라이언트는 `Closed(Kicked)`로 끝나고 스스로 Steam 로비를 떠납니다. 로비 클라이언트는 참가 전에 강퇴 목록을 확인하고(`banned`), 호스트도 목록에 있는 계정을 받지 않습니다.
- Steam 로비에는 멤버를 강제로 내보내는 API가 없습니다. 변조한 클라이언트는 로비 자리를 차지할 수 있지만 `PlayerRef`를 받지 못하고 호스트가 세션을 받아들이지 않습니다.
- 룸 속성(`isOpen`, `isVisible`, 메타데이터)은 로비 데이터에 있습니다. `isOpen`은 `SetLobbyJoinable`에도 반영합니다. 호스트가 아닌 피어는 로비 데이터가 바뀌면 다시 읽어 `PropertiesChanged`를 냅니다.
- 룸 비밀번호, 친구 전용·비공개 룸: 호스트가 관문입니다(protocol.md 8.5). 비밀번호 룸은 로비 데이터에 솔트만 둡니다. 참가하는 피어는 비밀번호에서 PBKDF2로 키를 만들고, 로비·자기 SteamID·이번 입장 nonce에 묶인 HMAC 증명을 멤버 데이터에 씁니다. 호스트는 가진 키로 확인하고, 비밀번호로 들어온 멤버는 모두 키를 갖고 있어서 호스트가 바뀌어도 확인이 이어집니다. 비밀번호가 계속 틀리면 서버와 같은 방식(두 배씩 늘어나는 잠금)으로 룸이 잠깁니다. 친구 전용·비공개 룸에서는 호스트가 자기 Steam 친구와, 현재 멤버가 친구로 올린 사람을 들여보냅니다. 거부는 `p2p.deny` 로비 데이터에 남기고, 참가하던 피어는 자기 항목을 보면 로비에서 나와 `wrong_password`, `rate_limited`, `friends_only`, `invite_only`로 실패합니다. `SetLobbyType`으로 플레이 중에 종류를 바꿀 수 있고, 이미 들어온 멤버는 그대로 둡니다.
- 친구의 룸: `ListFriendRoomsAsync`는 이 게임을 하고 있는 친구에 대해 Steam이 알려 주는 로비를 읽습니다(친구 전용 로비와 목록에 숨긴 공개 룸 포함, 비공개 룸 제외).

### 9.7 검증

- dotnet(`P2PNet.Core.Tests/Steam`, 인메모리 `FakeSteamNetwork`): 로비 데이터 인코딩, 로비 클라이언트(생성, 코드/ID 참가, 목록, 빠른 참가, 오류, 취소, 시간 제한, 스레드), 룸 연결(멤버십, 링크, 이탈/크래시, 재참가, 강퇴, 속성, 승계, 변조된 상태), 세션(복제, 예측, 정상 이탈/크래시 마이그레이션, 강퇴, 늦은 참가, 네트워크 조건).
- Unity PlayMode(`SteamModePlayModeTests`, 가짜 Steam): `NetworkManager` 두세 개로 생성/코드 참가/아바타 복제, 호스트 이탈 뒤 승계, 초대 수락 자동 참가, 목록에서 참가, 강퇴, Steam 미실행과 취소.
- 입장 확인(`SteamAdmissionTests`): 비밀번호 증명(고정 값), 틀린 비밀번호와 잠금, 보증을 포함한 친구 전용·비공개 룸, 참가하는 쪽의 거부 처리, `SetLobbyType`, 호스트 승계 뒤 확인, 친구의 룸.
- 실제 Steam(`SteamworksLiveTests`): Facepunch.Steamworks 어댑터가 컴파일되고 Steam 클라이언트가 켜져 있을 때만 돌고, 아니면 Ignore입니다. 계정 하나로 할 수 있는 것만 봅니다. Facepunch 어댑터는 Facepunch.Steamworks에 대해 타입 검사까지 했고 실제 Steam에서는 아직 돌려 보지 않았습니다.

## 10. 텍스트·음성 채팅

`TextChat`과 `VoiceChat`(`Runtime/Core/Chat`)은 `NetworkSession` 없이 어떤 `IRoomConnection`(서버 모드, Steam 모드) 위에서도 동작하는 선택 확장입니다. 자기 메시지 타입(TextChat 70, Voice 71, protocol.md 6.2)을 `Connection.Links`로 직접 주고받습니다. `NetworkSession`은 epoch 확인 뒤 이 타입을 무시하므로 채팅은 세션 전, 중, 후에 다 동작하고 쓰지 않는 피어에는 영향이 없습니다. Unity에서는 `NetworkTextChat`과 `NetworkVoiceChat`(`Runtime/Unity/Chat`)이 감싸고, `Update`에서 `NetworkManager.Instance.Connection`에 붙습니다.

### 10.1 라우팅

- Rpc처럼 스타 구조입니다. 클라이언트는 호스트에게만 보냅니다. 호스트는 origin을 실제로 보낸 플레이어로 바꿔 자기에게 전달하고 나머지 멤버에게 보냅니다(귓속말은 대상에게만). 클라이언트는 현재 `Control.Epoch`이고 `Room.Host`가 보낸 패킷만 받습니다.
- 제한은 호스트가 걸어서 변조한 클라이언트가 다른 사람을 도배할 수 없습니다. 텍스트는 보낸 사람별 토큰 버킷(`TextChatSettings`), 음성은 보낸 사람별 초당 프레임 상한(`VoiceChatSettings.MaxFramesPerSecond`)입니다. 텍스트는 양쪽에서 정리합니다(`TextChat.Sanitize`).
- 플레이어별 상태(속도 버킷, 음성 스트림)는 `MemberLeft`에서 지웁니다. `HostMigrated`에서는 경로가 바뀌어 시퀀스가 새로 시작하므로 음성 스트림을 초기화합니다.
- 음소거는 로컬입니다. 음소거한 플레이어의 메시지는 받을 때 버리고, 컴포넌트는 룸이 바뀌어도 음소거를 유지합니다.

### 10.2 음성 파이프라인

```
마이크(AudioClip 링) → 다운믹스 → VoiceResampler → 프레임(FrameSamples) → [음성 감지 / 푸시 투 토크]
  → IVoiceEncoder → Voice(71) → 호스트 → 멤버
  → 말하는 사람별: IVoiceDecoder → VoiceStream(지터 버퍼 + 리샘플러) → VoiceAudioOutput.OnAudioFilterRead
```

- 코덱: 1바이트 id를 가진 `IVoiceCodec`입니다. 기본 `ImaAdpcmCodec`(id 1)은 IMA ADPCM으로 샘플당 4비트, 16 kHz × 20 ms 프레임이 164바이트(약 66 kbit/s)입니다. 네이티브 코드가 없고, 프레임마다 따로 디코딩되므로 잃어버린 프레임이 뒤 프레임을 망치지 않습니다. 앱은 128 이상의 id로 자기 코덱(예: Opus)을 `RegisterCodec`으로 등록할 수 있습니다.
- `VoiceStream`(말하는 사람마다 하나, 스레드 안전): 프레임을 `sequence` 자리에 넣습니다. `JitterFrames`(3)개가 쌓이면 재생을 시작하고, 모자라면 멈추고 다시 쌓습니다. `MaxConcealedFrames`까지의 빈틈은 `DecodeMissing`(마지막 샘플에서 줄어드는 소리)으로 채우고, 이미 재생한 것보다 오래된 프레임은 버리고, 넘치면 가장 오래된 프레임을 버립니다. 읽는 쪽이 출력 샘플레이트로 리샘플합니다.
- 재생: 말하는 사람마다 `SpeakerTemplate` 설정을 복사한 자식 `AudioSource`를 두고(3D 사운드와 믹서 그룹이 그대로 됨) 1로 채운 클립을 반복 재생합니다. `VoiceAudioOutput.OnAudioFilterRead`가 오디오 스레드에서 스트림 샘플을 곱합니다. 곱하는 방식이라 소스의 거리 감쇠와 좌우 위치가 그대로 남습니다.
- 3D 위치: `LateUpdate`에서 말하는 사람의 `AudioSource`를 기준 위치로 옮깁니다. 순서는 `SetSpeakerAnchor`, `SpeakerAnchorResolver`, 그 플레이어가 Input Authority를 가진 첫 `NetworkObject`입니다(없으면 0.5초마다 다시 찾음). 기준 위치가 없으면 2D로 재생합니다(`HearSpeakersWithoutAvatar`가 꺼져 있으면 음소거). 기본값은 `Linear` 감쇠 2~30 m, 도플러 끔입니다.
- 입력: WebGL에는 `Microphone`이 없습니다. 컴포넌트가 로그를 한 번 남기고 듣기만 합니다.

### 10.3 검증

- dotnet(`P2PNet.Core.Tests/Chat`, 인프로세스 룸): 텍스트 전달, 귓속말 경로, origin 덮어쓰기, 속도 제한, 정리, 음소거, 멤버 이탈. 코덱 품질(SNR), 독립 프레임, 잘못된 입력, 스트림 순서/부족/늦은 프레임/재시작/넘침, 리샘플러, 음성 전달과 제한.
- Unity: EditMode 컴포넌트 설정(`ChatComponentTests`), 가짜 Steam 위의 `NetworkManager` 두 개 사이 텍스트와 음성(`ChatPlayModeTests`, 말하는 사람 아바타를 따라가는 3D 음성 포함). Unity 어셈블리로 컴파일까지 확인했고 이번 변경에서 실행하지는 못했습니다. 마이크 입력과 실제 소리 재생은 에디터에서 직접 확인해야 합니다.
