# 11. 서버 운영

[English](../../guide/11-server-operations.md)

서버는 ASP.NET Core 프로세스 하나입니다. REST(로비)와 UDP(제어, NAT 중개, Relay)를 같이 돌리고, 모든 상태를 메모리에 둡니다.

## 실행 방법

### 개발 (로컬)

```bash
dotnet run --project server/src/P2PNet.Server    # REST http://0.0.0.0:8080, UDP 9050
```

- 환경은 `Development`입니다(`Properties/launchSettings.json`).
- 앱 키 `dev-app-key`가 등록되어 있고(`appsettings.Development.json`), JWT 서명 키는 실행할 때마다 임시로 만듭니다. 재시작하면 기존 토큰이 무효가 됩니다(클라이언트가 자동으로 다시 로그인).
- 명령줄로 설정을 덮어쓸 수 있습니다: `dotnet run --project server/src/P2PNet.Server -- --urls http://127.0.0.1:18080 --Udp:Port=19050`

### Docker

```bash
cp .env.example .env         # 값 채우기 (아래 체크리스트)
docker compose up --build -d
curl http://localhost:8080/healthz
docker compose logs -f
```

- 빌드 컨텍스트는 저장소 루트입니다. `Dockerfile`은 서버와 공유 프로토콜 소스만 복사합니다.
- 이미지: 빌드 `mcr.microsoft.com/dotnet/sdk:10.0`, 실행 `mcr.microsoft.com/dotnet/aspnet:10.0`, 비루트 사용자, 환경 `Production`.
- 노출 포트: `8080/tcp`, `9050/udp`. compose는 `restart: unless-stopped`입니다.
- 이미지에 `HEALTHCHECK`는 없습니다. 외부 모니터링에서 `GET /healthz`를 확인하세요.

### 직접 배포

```bash
dotnet publish server/src/P2PNet.Server -c Release -o out
ASPNETCORE_ENVIRONMENT=Production Auth__JwtSigningKey=... Auth__AppKeys__0=... dotnet out/P2PNet.Server.dll
```

`dotnet out/P2PNet.Server.dll`을 저장소 루트에서 실행하면 `appsettings.Development.json`을 읽지 않습니다. 필요한 값은 환경 변수로 넣으세요.

## 포트와 네트워크

| 포트 | 용도 | 노출 |
|---|---|---|
| 8080/tcp | 로비 REST | 인터넷에 열 때는 앞에 TLS 리버스 프록시를 둡니다 |
| 9050/udp | 제어 연결, NAT 홀펀칭 중개, Relay | 프록시 없이 직접 엽니다 |

- 클라이언트는 참가 티켓과 함께 UDP 주소(`udp.host`, `udp.port`)를 받습니다. 기본값은 REST 요청의 `Host` 헤더와 실제 UDP 포트입니다.
- NAT, 로드밸런서, 컨테이너 포트 매핑 뒤에서는 `Udp__PublicHost`(와 필요하면 `Udp__PublicPort`)를 **반드시** 외부 주소로 지정하세요. 틀리면 클라이언트가 UDP 연결을 못 하고 참가가 시간 초과로 끝납니다.
- 홀펀칭은 클라이언트의 UDP 소켓이 서버와 연결한 같은 포트로 호스트에 연결하는 방식입니다. 서버 쪽에서 따로 열 포트는 없습니다.

## 서버 설정

설정은 `appsettings.json` → `appsettings.{환경}.json` → 환경 변수 → 명령줄 순서로 덮어씁니다. 환경 변수 이름은 섹션을 `__`로 잇고, 배열은 `__0`, `__1`처럼 씁니다(예: `Auth__AppKeys__0`).

### Auth

| 키 | 기본값 | 뜻 |
|---|---|---|
| `Auth:AppKeys` | `[]` (Development: `dev-app-key`) | 게스트 로그인을 허용할 앱 키 목록. 클라이언트 `NetworkConfig.AppKey`와 같아야 합니다. 앱 식별자라 비밀값이 아닙니다 |
| `Auth:JwtSigningKey` | 없음 | JWT HS256 서명 키. UTF-8 32바이트 이상. **Development가 아니면 필수** |
| `Auth:Issuer` | `p2pnet` | JWT issuer |
| `Auth:Audience` | `p2pnet-clients` | JWT audience |
| `Auth:TokenLifetimeMinutes` | 60 | 액세스 토큰 수명(분) |

- 앱 키 목록이 비어 있으면 시작은 하지만 경고를 남기고 모든 게스트 로그인을 거부합니다.
- 서명 키를 바꾸면 발급된 토큰이 모두 무효가 됩니다. 클라이언트는 401을 받고 다시 로그인하므로 게임에는 영향이 없습니다.

### Rooms

| 키 | 기본값 | 뜻 |
|---|---|---|
| `Rooms:TicketLifetimeSeconds` | 30 | 참가 티켓 유효 시간. 이 안에 UDP로 티켓을 제출해야 합니다 |
| `Rooms:UnclaimedRoomTimeoutSeconds` | 60 | 만든 뒤 아무도 UDP로 들어오지 않은 룸을 지우기까지의 시간 |
| `Rooms:CleanupIntervalSeconds` | 5 | 만료 티켓과 빈 룸 정리 주기 |
| `Rooms:MaxRooms` | 10000 | 서버 전체 룸 수 상한 |
| `Rooms:MaxUnclaimedRoomsPerAccount` | 3 | 한 계정이 만든 "아직 아무도 들어오지 않은 룸" 상한 |
| `Rooms:MaxRoomsPerAccount` | 3 | 한 계정이 동시에 차지할 수 있는 룸 상한(멤버인 룸 + 유효한 참가 예약 + 아직 아무도 들어오지 않은 생성 룸). 생성과 참가 모두에 적용 |
| `Rooms:PasswordIterations` | 20000 | 룸 비밀번호 PBKDF2-SHA256 반복 횟수 |
| `Rooms:MaxPasswordFailures` | 5 | 룸 비밀번호를 연속으로 이만큼 틀리면(모든 계정 합산) 룸을 잠금 |
| `Rooms:PasswordLockoutSeconds` | 10 | 첫 잠금 시간. 다시 잠길 때마다 두 배. 맞는 비밀번호가 들어오면 처음으로 |
| `Rooms:PasswordLockoutMaxSeconds` | 300 | 잠금 시간 상한 |

잠긴 동안 `/v1/rooms/join`은 비밀번호를 검사하지 않고 `429 {"error":"rate_limited"}`와 `Retry-After`를 돌려줍니다. 이미 멤버인 계정의 재참가는 잠금 대상이 아닙니다.

### Udp

| 키 | 기본값 | 뜻 |
|---|---|---|
| `Udp:Port` | 9050 | UDP 포트. 0이면 OS가 고름(테스트용) |
| `Udp:PublicHost` | 없음 | 클라이언트에게 알려줄 UDP 호스트. 비우면 REST 요청의 `Host` 헤더 |
| `Udp:PublicPort` | 0 | 클라이언트에게 알려줄 UDP 포트. 0이면 실제 바인딩 포트 |
| `Udp:DisconnectTimeoutMs` | 5000 | 응답 없는 연결을 끊는 시간. 호스트 크래시 감지 시간이기도 합니다 |
| `Udp:PollIntervalMs` | 5 | UDP 이벤트 처리 주기 |
| `Udp:ControlMessagesPerSecond` | 30 | 피어당 제어 메시지 처리 한도(버스트 2배). 넘는 메시지는 버림 |
| `Udp:RelayBytesPerSecondPerPeer` | 262144 (256KB/s) | Relay 피어당 바이트 한도. 0이면 무제한 |
| `Udp:RelayPacketsPerSecondPerPeer` | 600 | Relay 피어당 패킷 한도. 0이면 무제한 |
| `Udp:RelayBytesPerSecondPerRoom` | 524288 (512KB/s) | Relay 룸당 바이트 한도. 0이면 무제한 |

Relay 기본 한도는 8인 룸, 30Hz에서 호스트가 모든 스냅샷을 Relay로 보내도(약 210KB/s) 들어가도록 잡았습니다.

### RateLimits

| 키 | 기본값 | 적용 |
|---|---|---|
| `RateLimits:Auth:PermitLimit` / `WindowSeconds` | 10 / 10 | 로그인(`/v1/auth/*`), **IP별** |
| `RateLimits:Player:PermitLimit` / `WindowSeconds` | 30 / 10 | `/v1/me`, `/v1/rooms*`, **계정별** |
| `RateLimits:RoomJoin:PermitLimit` / `WindowSeconds` | 20 / 60 | `/v1/rooms/join`, **IP별** (계정별 제한과 함께 적용) |

넘으면 `429 {"error":"rate_limited"}`와 `Retry-After` 헤더(초)를 돌려줍니다. 리버스 프록시 뒤에서 IP별 제한이 실제 클라이언트 IP로 걸리려면 `Proxy` 설정이 필요합니다.

### Proxy

| 키 | 기본값 | 뜻 |
|---|---|---|
| `Proxy:TrustForwardedHeaders` | false | 믿을 프록시에서 온 `X-Forwarded-For/Proto/Host`를 적용 |
| `Proxy:KnownProxies` | `[]` | 믿을 프록시 IP. 켜면 loopback은 기본으로 믿음 |
| `Proxy:KnownNetworks` | `[]` | 믿을 네트워크 CIDR (예: `172.16.0.0/12`) |
| `Proxy:ForwardLimit` | 1 | `X-Forwarded-For`를 뒤에서부터 몇 단계까지 처리할지 |

### 그 밖의 설정

| 키 | 기본값 | 뜻 |
|---|---|---|
| `Urls` | `http://0.0.0.0:8080` | REST 바인딩 주소 |
| `Logging:LogLevel:Default` | `Information` | 로그 수준 (`Microsoft.AspNetCore`는 `Warning`) |
| `ASPNETCORE_ENVIRONMENT` | Docker: `Production` | 환경 이름 |

## 시작할 때 실패하는 경우

| 오류 메시지 | 원인 |
|---|---|
| `Auth:JwtSigningKey is required outside Development` | Production(또는 Development가 아닌 환경)에서 서명 키가 없음 |
| `Auth:JwtSigningKey must be at least 32 bytes` | 서명 키가 너무 짧음(모든 환경) |
| `Proxy:KnownProxies has an invalid IP address` / `KnownNetworks has an invalid CIDR` | 프록시 설정 형식 오류(`TrustForwardedHeaders`가 켜졌을 때) |
| `UDP bind failed on port 9050` | 포트를 다른 프로세스가 쓰고 있음 |

## 운영 체크리스트

- [ ] `Auth__JwtSigningKey`: 32바이트 이상 랜덤 값(`openssl rand -base64 48`). 저장소와 이미지에 넣지 말고 비밀 저장소나 `.env`로 주입합니다. `.env`는 커밋하지 않습니다.
- [ ] `Auth__AppKeys__0`: 게임 빌드의 `NetworkConfig.AppKey`와 같은 값. 게임 버전별로 키를 나누면 오래된 빌드를 끊을 수 있습니다.
- [ ] `Udp__PublicHost`: 클라이언트가 닿는 외부 도메인/IP.
- [ ] UDP 9050을 방화벽과 보안 그룹에서 엽니다.
- [ ] REST는 TLS 리버스 프록시 뒤에 두고, 클라이언트 `ServerUrl`을 `https://`로 바꿉니다. 프록시 뒤라면 `Proxy__*`를 켭니다.
- [ ] 서버 인스턴스는 **하나**만 돌립니다. 룸 상태를 메모리에만 두므로 여러 인스턴스 사이에 공유되지 않습니다. 재시작하면 모든 룸이 사라집니다.
- [ ] 로그를 수집합니다(`docker compose logs` 또는 stdout 수집).

## 리버스 프록시

REST(8080)만 프록시를 거치고, UDP(9050)는 직접 엽니다.

```bash
# .env
Proxy__TrustForwardedHeaders=true
Proxy__KnownNetworks__0=172.16.0.0/12      # 프록시가 있는 네트워크 (예: 같은 Docker 네트워크)
# Proxy__KnownProxies__0=10.0.0.5          # 프록시 IP 하나만 믿을 때
Udp__PublicHost=play.example.com
```

- 켜면 믿을 프록시에서 온 요청의 `X-Forwarded-For`(클라이언트 IP), `X-Forwarded-Proto`, `X-Forwarded-Host`를 적용합니다. 인증과 rate limit보다 먼저 처리합니다.
- 목록에 없는 주소에서 온 헤더는 무시합니다. 모든 주소를 믿는 설정은 없습니다. 헤더를 위조해서 rate limit을 피할 수 있기 때문입니다.
- 프록시는 `X-Forwarded-For`를 덧붙이거나(nginx `$proxy_add_x_forwarded_for`) 클라이언트 주소로 덮어써야 합니다.
- 프록시를 여러 단계 거치면 `Proxy__ForwardLimit`을 늘립니다.
- `Udp__PublicHost`를 비우면 참가 티켓의 UDP 호스트로 `X-Forwarded-Host`를 씁니다. 운영에서는 명시하는 편이 안전합니다.

nginx 예:

```nginx
server {
    listen 443 ssl;
    server_name play.example.com;
    # ssl_certificate ...;

    location / {
        proxy_pass http://127.0.0.1:8080;
        proxy_set_header Host $host;
        proxy_set_header X-Forwarded-For $proxy_add_x_forwarded_for;
        proxy_set_header X-Forwarded-Proto $scheme;
        proxy_set_header X-Forwarded-Host $host;
    }
}
```

이 설정은 예시입니다. 실제 리버스 프록시 뒤에서의 동작은 실제 게임 프로젝트의 배포에서 확인했습니다.

## 개발용 외부망 테스트 (Playit UDP + Cloudflare HTTPS)

공유기 포트 포워딩 없이 로컬 서버에 외부 게임 클라이언트를 붙이는 테스트 경로입니다. [Playit](https://playit.gg/download/macos)는 macOS 바이너리를 제공하지 않으므로 공식 소스를 빌드합니다. [Cloudflare Quick Tunnel](https://developers.cloudflare.com/tunnel/get-started/quick-tunnels/)은 계정/도메인 없이 임시 HTTPS 주소를 발급합니다.

### 설치 (macOS)

저장소 루트에서 실행합니다. .NET SDK 10과 Python 3도 필요합니다.

```bash
brew install rust cloudflared
mkdir -p .external-test/tools
git clone --depth 1 --branch v0.17.1 https://github.com/playit-cloud/playit-agent.git .external-test/tools/playit-agent
cd .external-test/tools/playit-agent
cargo build --release --locked -p playit-cli
cd ../../..
```

이미 설치된 Playit 실행 파일은 `PATH`의 `playit`/`playit-cli` 또는 `P2PNET_PLAYIT=/절대경로/playit`으로 지정할 수 있습니다. 여기서는 지원되는 0.17.1 CLI의 `--secret_path`, `--stdout`, `start`를 사용합니다.

### 계정 연결과 실행

```bash
scripts/external-test.sh agent
```

1. 출력된 `https://playit.gg/claim/...`에서 에이전트를 계정에 연결합니다.
2. Playit 대시보드에서 **UDP 1포트** 터널을 만들고, Local Address를 **127.0.0.1:19051**로 지정합니다. PROXY protocol은 꺼 둡니다(LiteNetLib이 해당 헤더를 처리하지 않음).
3. `scripts/external-test.sh start`를 실행합니다. 로컬 목적지가 맞는 활성 UDP 터널의 공인 주소를 자동으로 읽어 서버를 시작합니다.

```bash
scripts/external-test.sh start
scripts/external-test.sh status
scripts/external-test.sh stop
```

- 서버는 Development 환경, REST `127.0.0.1:18081`, UDP `19051`로 별도 실행합니다. 기존 8080/9050 서버를 종료하거나 `appsettings.json`을 수정하지 않습니다. 서버 프로젝트의 Development 앱 키(기본 `dev-app-key`)를 사용합니다.
- REST는 출력된 `ServerUrl=https://...trycloudflare.com`을 사용합니다. `GET <ServerUrl>/healthz`가 200인지 확인한 뒤 실행 완료로 출력합니다. 터널을 다시 만들면 HTTPS 주소가 바뀝니다.
- 서버의 `Udp:PublicHost/PublicPort`를 Playit 공인 주소로 지정하므로, REST 도메인을 UDP 주소로 잘못 사용하는 일이 없습니다. 프록시 헤더 신뢰를 켜고 loopback의 Cloudflare 프로세스에서 요청을 받습니다.
- Unity 클라이언트의 `NetworkConfig.ServerUrl`을 출력된 HTTPS 주소로 바꾸고 `AppKey=dev-app-key`, **`ForceRelay=true`**로 설정합니다. 테스트 기기에 Tailscale이나 Playit 설치는 필요 없습니다.
- Party Demo 빌드에서는 로비의 **Server** 입력 칸에 같은 HTTPS REST 주소를 넣고 **Refresh**를 누릅니다. Playit의 `...ply.gg:<UDP 포트>`는 이 칸에 넣지 않습니다. UDP 주소는 REST 참가 응답에서 자동으로 받습니다. 이미 빌드한 게임도 Server 입력 칸으로 REST 주소를 바꿀 수 있습니다. 잘못된 주소로 요청 중이라면 요청 제한 시간(기본 15초)이 끝난 뒤 다시 시도하거나 게임을 재실행합니다.
- `ForceRelay`는 호스트와 게스트 모두 켜세요. 이 구성은 프록시를 통해 룸 참가와 Relay 게임 통신을 확인합니다. 직접 P2P 홀펀칭을 테스트하려면 공인 서버에서 UDP를 직접 노출해야 합니다.
- 포트를 바꾸려면 `agent/start --udp-port <포트>`와 Playit의 Local Address를 함께 바꿉니다. REST는 `start --http-port <포트>`로 바꿉니다. 일치하는 UDP 터널이 여러 개면 `start --tunnel-id <ID>`로 고릅니다.
- 상태, 로그, 계정 연결 키, 빌드 도구는 `.external-test/`에 저장됩니다. Git과 Docker 컨텍스트에서 제외하며, 스크립트가 만든 프로세스만 `stop`으로 종료합니다. 키를 공유하지 마세요. Mac이 잠자거나 에이전트/서버/HTTPS 터널이 종료되면 접속도 끊깁니다.

CLI 두 개로 실제 연결 확인:

```bash
dotnet run --project dotnet/P2PNet.Cli -- --server <ServerUrl> --profile external-host --force-relay create
# 다른 터미널/외부 기기에서 위 명령이 출력한 룸 코드로 참가
dotnet run --project dotnet/P2PNet.Cli -- --server <ServerUrl> --profile external-guest --force-relay --bot join <CODE>
```

두 피어의 `[room] joined`, `/links`의 `Relay`, `/objects`의 복제 상태를 확인하세요. 같은 Mac에서 공인 주소를 통해 접속하는 검증과 별도 LTE/외부 Wi-Fi 기기에서 접속하는 검증은 구분해야 합니다.

## REST API

요청과 응답의 JSON 형식은 [와이어 프로토콜 7장](../protocol.md#7-rest-api)에 있습니다. 필드 이름은 camelCase입니다.

| 메서드 | 경로 | 인증 | 제한 | 설명 |
|---|---|---|---|---|
| GET | `/healthz` | - | - | `{"status":"ok","protocol":1}` |
| POST | `/v1/auth/{provider}` | - | IP별 | 로그인. 기본 provider는 `guest` |
| GET | `/v1/me` | JWT | 계정별 | 토큰의 계정 정보 |
| POST | `/v1/rooms` | JWT | 계정별 | 룸 생성 → 201, 룸 정보 + 참가 티켓 |
| GET | `/v1/rooms?offset=&limit=&meta=k:v` | JWT | 계정별 | 공개 룸 목록(`meta`는 반복 가능) |
| POST | `/v1/rooms/join` | JWT | 계정별 | 코드로 참가 → 참가 티켓 |
| POST | `/v1/rooms/quick-join` | JWT | 계정별 | 빠른 참가 → 참가 티켓 |

- 오류 본문은 `{"error": "code", "message": "..."}`입니다. 코드 목록은 [3장](03-lobby-and-rooms.md#오류-처리)에 있습니다.
- 인증 실패(토큰 없음, 만료)는 401입니다.

## 룸 규칙과 한도

| 항목 | 값 |
|---|---|
| 룸 코드 | 6자, `ABCDEFGHJKLMNPQRSTUVWXYZ23456789`. 입력은 대소문자 무시, 공백과 `-` 제거 |
| 인원 | 2~8명(기본 8) |
| 룸 이름, 표시 이름 | 제어 문자 제거, 32자 |
| 비밀번호 | 64자 이하, PBKDF2-SHA256으로 저장 |
| 메타데이터 | 16개, 키 64바이트, 값 256바이트, 합계 1024바이트 |
| 참가 예약 | 티켓 발급부터 30초 동안 자리를 차지(목록의 `playerCount`에 포함) |
| 강퇴 | 그 계정은 룸이 살아 있는 동안 다시 참가 불가 |
| 같은 계정 재접속 | 이전 연결을 `Replaced`로 끊고 새 멤버로 받음(새 `PlayerRef`) |
| 빈 룸 | 마지막 멤버가 나가면 즉시 삭제. 아무도 안 들어온 룸은 60초 뒤 삭제 |

## 로그

기본 `Information` 수준에서 남는 메시지입니다. 요청별 로그는 남기지 않습니다.

| 메시지 | 뜻 |
|---|---|
| `UDP listening on port 9050` | 시작 완료 |
| `Room r_... (CODE) created by guest_...` | 룸 생성 |
| `Room r_...: [Player:1] Name joined as host` | UDP 참가(첫 멤버는 호스트) |
| `Room r_...: [Player:2] disconnected (Timeout)` | 연결 끊김 |
| `Room r_...: [Player:2] left` | 정상 이탈 |
| `Room r_...: [Player:2] kicked by host` | 강퇴 |
| `Room r_...: [Player:1] replaced by a new connection of the same account` | 같은 계정 재접속 |
| `Room r_...: host migrated [Player:1] -> [Player:2] (epoch 2)` | 호스트 교체 |
| `Room r_... (CODE) removed: empty` / `never claimed` | 룸 삭제 |
| `relay rate limit exceeded by [Player:n] (reliable traffic dropped)` (경고) | Relay 한도 초과. 한도를 늘리거나 트래픽을 줄이세요 |
| `Auth:AppKeys is empty; guest authentication will reject every request.` (경고) | 앱 키 미설정 |

로그인과 REST 참가는 로그에 남지 않습니다.

## 용량과 한계

- 서버는 게임 로직을 돌리지 않으므로 CPU 사용은 대부분 Relay 전달입니다. Direct 링크가 되는 룸은 제어 메시지만 오갑니다.
- Relay로 연결된 8인 룸은 호스트 업로드 기준 약 210KB/s를 서버로 보냅니다(30Hz, 클라이언트당 약 1KB 스냅샷). 서버 대역폭은 Relay 룸 수 × 룸 트래픽으로 계산하세요.
- 상태가 메모리에만 있어서 수평 확장(여러 인스턴스)은 지원하지 않습니다.
- UDP 페이로드는 암호화하지 않습니다. 참가 권한은 1회용 티켓과 펀칭 token으로 보호하지만, 게임 데이터 내용은 보호하지 않습니다.

## 외부 인증 연동

기본은 게스트 로그인입니다. Steam, 플랫폼 계정, 자체 계정 서버 같은 외부 인증을 쓰려면 `IAuthProvider`를 구현해서 등록합니다. 등록한 provider는 `POST /v1/auth/{Name}`으로 노출되고, 검증에 성공하면 서버가 P2PNet JWT를 발급합니다.

### 서버

```csharp
using P2PNet.Server.Auth;

// 외부 토큰을 검증하는 서비스는 직접 구현합니다.
public interface IExternalTokenVerifier
{
    Task<(string UserId, string Name)?> VerifyAsync(string token, CancellationToken cancellationToken);
}

public sealed class ExternalAuthProvider(AppKeyValidator appKeys, IExternalTokenVerifier verifier) : IAuthProvider
{
    public string Name => "external";   // POST /v1/auth/external

    public async Task<AuthResult> AuthenticateAsync(AuthRequest request, CancellationToken cancellationToken)
    {
        if (!appKeys.IsValid(request.AppKey)) return AuthResult.Rejected("unknown appKey");
        if (string.IsNullOrEmpty(request.Token)) return AuthResult.Invalid("token is required");
        var user = await verifier.VerifyAsync(request.Token, cancellationToken);
        if (user is null) return AuthResult.Rejected("invalid token");
        string name = DisplayNames.Sanitize(request.DisplayName) ?? DisplayNames.Sanitize(user.Value.Name) ?? "Player";
        return AuthResult.Success(new AuthIdentity("ext_" + user.Value.UserId, name, Name));
    }
}
```

`Program.cs`에서 `builder.AddP2PNetServer()` 다음에 등록합니다.

```csharp
builder.Services.AddSingleton<IExternalTokenVerifier, MyTokenVerifier>();
builder.Services.AddSingleton<IAuthProvider, ExternalAuthProvider>();
```

- `AccountId`는 provider 안에서 안정적이어야 하고(같은 사용자는 항상 같은 값), 128바이트 이하여야 합니다. provider마다 접두사를 붙여 겹치지 않게 하세요.
- `AuthResult.Invalid`는 400 `invalid_request`, `Rejected`는 401 `invalid_credentials`가 됩니다.
- 게스트 로그인을 막으려면 `ServerComposition.AddP2PNetServer`에서 `GuestAuthProvider` 등록을 빼야 합니다.

### 클라이언트 (Unity)

```csharp
[Serializable]
private sealed class AuthResponse { public string accessToken; public int expiresIn; public string accountId; public string displayName; }

private async Task HostWithExternalLogin(NetworkManager runner, string externalToken)
{
    // 1) 외부 토큰으로 P2PNet 토큰 받기
    string body = JsonUtility.ToJson(new ExternalAuthRequest { appKey = runner.Config.AppKey, token = externalToken });
    string json = await PostJson(runner.Config.ServerUrl + "/v1/auth/external", body);   // UnityWebRequest 등으로 직접 구현
    var auth = JsonUtility.FromJson<AuthResponse>(json);
    runner.Lobby.SetSession(new AuthSession
    {
        AccessToken = auth.accessToken,
        AccountId = auth.accountId,
        DisplayName = auth.displayName,
        ExpiresAtUtc = DateTime.UtcNow.AddSeconds(auth.expiresIn),
    });

    // 2) 룸 요청은 Lobby로, 세션 시작은 StartAsync로 (NetworkManager 룸 API는 게스트 로그인을 다시 함)
    var ticket = await runner.Lobby.CreateRoomAsync(new CreateRoomOptions { Name = "My room" });
    await runner.StartAsync(ticket);
}

[Serializable]
private sealed class ExternalAuthRequest { public string appKey; public string token; public string displayName; }
```

`SetSession`으로 넣은 토큰은 자동 갱신되지 않습니다. `ExpiresAtUtc` 전에 다시 받아서 넣으세요.

## 버전 호환

- 서버와 클라이언트의 프로토콜 버전(`ProtocolInfo.Version`, 현재 1)이 다르면 UDP 연결이 `ProtocolMismatch`로 거부됩니다. `/healthz`의 `protocol` 값으로 확인할 수 있습니다.
- 클라이언트끼리는 **같은 빌드**여야 합니다. 프리팹 ID, 상태 레이아웃, RPC ID, 씬 구성이 모두 빌드에 묶여 있습니다. 게임을 업데이트할 때는 앱 키를 바꿔서 이전 빌드와 섞이지 않게 하는 방법을 권장합니다.
