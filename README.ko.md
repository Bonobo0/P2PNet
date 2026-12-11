# P2PNet

*Self-hosted P2P multiplayer for Unity party games, built to be AI coding agent-friendly.*

[English](README.md)

Unity 6 파티 게임(룸당 최대 8명)용 host-authoritative P2P 멀티플레이어 스택입니다.

- **서버 (C#, Docker)**: 게스트 로그인(JWT), 룸 생성/코드 참가/빠른 참가/공개 룸 목록, NAT 홀펀칭 중개, UDP Relay, 호스트 마이그레이션 조정.
- **Unity 패키지 `com.bonobo.p2pnet`**: Tick 기반 `[Networked]`/`[Rpc]` API.
  - `NetworkManager`: 로비, 세션, 스폰, 씬 전환.
  - `NetworkObject` / `NetworkBehaviour`: `[Networked]`, `[Rpc]` Source Generator.
  - `NetworkTransform`, `NetworkRigidbody`, `NetworkAnimator`, `NetworkParticleSystem`.
  - `NetworkTextChat`, `NetworkVoiceChat`: 룸 텍스트 채팅(귓속말, 속도 제한)과 음성 채팅(푸시 투 토크, 음성 감지, 말하는 사람 아바타 위치에서 나고 거리에 따라 작아지는 3D 음성).
- **연결**: 가능하면 호스트와 직접 연결(홀펀칭)하고, 안 되면 서버 Relay로 자동 폴백합니다.
- **게임 루프**: Tick 기반(기본 30Hz)입니다. 스냅샷 보간과 클라이언트 예측/보정을 오브젝트마다 고를 수 있고, 호스트가 나가면 다른 플레이어가 호스트를 이어받습니다.

## 차별점

- **한 저장소에 다 들어 있습니다.** 로그인, 로비, NAT 홀펀칭, Relay, 호스트 마이그레이션, 클라이언트 예측까지 서버와 Unity 패키지 소스가 모두 공개돼 있고, 서버를 직접 호스팅해서 전부 통제할 수 있습니다. 외부 로비/Relay 서비스나 동시 접속자 과금이 없습니다.
- **서버는 게임을 시뮬레이션하지 않습니다.** 로비, 홀펀칭 중개, Relay만 합니다. 직접 연결이 되면 게임 트래픽이 서버를 거치지 않아서 운영 비용이 작습니다.
- **호스트 마이그레이션이 자동입니다.** 호스트가 나가도 룸, 룸 코드, `PlayerRef`, `[Networked]` 상태가 유지되고 다른 플레이어가 이어받습니다.
- **Steam 모드가 트랜스포트 교체에서 끝나지 않습니다.** 설정 하나로 서버 없이 Steam 로비와 Steam Datagram Relay로 바꿀 수 있고, 로비 생성/목록/코드 참가/빠른 참가, 초대, 강퇴, 호스트 승계까지 서버 모드와 같은 API로 동작합니다. 게임 코드는 그대로입니다.
- **Core가 UnityEngine에 의존하지 않습니다.** 연결, Tick, 스냅샷, 예측, 마이그레이션 로직을 `dotnet test`와 헤드리스 CLI 봇으로 Unity 없이 검증합니다. Steam 로직도 인메모리 가짜 Steam으로 테스트합니다.
- **속성 기반 API에 읽을 수 있는 생성 코드.** `[Networked]`, `[Rpc]`, `FixedUpdateNetwork`로 게임 로직을 쓰고, IL 위빙 대신 Roslyn Source Generator가 일반 C# 소스를 만들어서 디버깅할 수 있습니다.
- **AI 코딩 에이전트가 다루기 쉽습니다.** 저장소 규칙을 적은 [AGENTS.md](AGENTS.ko.md)와 기능 책임별로 나눈 영어 [에이전트용 문서](docs/agents/README.md)가 있습니다. 대부분의 로직을 Unity 에디터 없이 `dotnet test`와 헤드리스 CLI로 검증할 수 있어서 에이전트가 변경을 스스로 확인할 수 있습니다.
- **범위를 좁혔습니다.** 룸당 2~8명 파티 게임 전용입니다. 대규모 룸, 전용 게임 서버, 호스트 치트 방지는 목표가 아닙니다.

## 문서

전체 목록은 [docs/README.md](docs/ko/README.md)에 있습니다.

| 문서 | 대상 |
|---|---|
| [사용자 가이드](docs/ko/guide/01-getting-started.md) | 게임에 P2PNet을 붙이는 Unity 개발자. 시작하기부터 오브젝트, RPC, 예측, 씬, 마이그레이션, 설정까지 |
| [서버 운영](docs/ko/guide/11-server-operations.md) | 서버를 배포하고 운영하는 사람 |
| [문제 해결](docs/ko/guide/12-troubleshooting.md) | 증상별 원인과 해결 |
| [개발자 가이드](docs/ko/dev/01-setup.md) | P2PNet 자체를 고치는 개발자. 빌드, 코드 구조, 테스트, 확장 절차 |
| [아키텍처](docs/ko/architecture.md), [와이어 프로토콜](docs/ko/protocol.md) | 설계와 패킷 형식 |
| [AGENTS.md](AGENTS.ko.md) | 코드 규칙 |
| [AI 에이전트 문서](docs/agents/README.md) | AI 코딩 에이전트/RAG용 영어 문서. 기능 책임별로 분리 |

## 서버 실행

### 로컬 (개발)

```bash
dotnet run --project server/src/P2PNet.Server     # REST http://localhost:8080, UDP 9050
```

Development 환경에서는 앱 키 `dev-app-key`를 쓰고, JWT 서명 키는 프로세스마다 임시로 만듭니다.

### Docker

```bash
cp .env.example .env        # Auth__JwtSigningKey, Auth__AppKeys__0, Udp__PublicHost 채우기
docker compose up --build -d
curl http://localhost:8080/healthz
```

| 포트 | 용도 |
|---|---|
| 8080/tcp | 로비 REST. 인터넷에 열 때는 앞에 TLS 리버스 프록시를 두세요. |
| 9050/udp | 제어 연결, Relay, NAT 중개. 프록시 없이 그대로 열어야 합니다. |

환경변수는 appsettings 섹션을 `__`로 이은 이름입니다(`Auth__JwtSigningKey`, `Udp__PublicHost`, `RateLimits__Auth__PermitLimit` ...).

- `Auth__JwtSigningKey`: 필수. 32바이트 이상이어야 하고, 없으면 Production에서 서버가 시작하지 않습니다. 예: `openssl rand -base64 48`
- `Auth__AppKeys__N`: 게스트 로그인을 허용할 앱 키. 클라이언트 `NetworkConfig.AppKey`와 같아야 합니다. 앱 식별자라 비밀값은 아닙니다.
- `Udp__PublicHost` / `Udp__PublicPort`: 클라이언트에게 알려줄 외부 UDP 주소. 로드밸런서나 NAT 뒤에서는 반드시 지정합니다.
- 서버 상태는 메모리에만 있습니다(재시작하면 룸이 사라짐). 인스턴스 하나에서 돌리는 것을 전제로 합니다.

### 리버스 프록시 뒤에서 돌리기

포트 포워딩 없이 외부 기기에서 실제 게임 접속을 테스트하려면 [Playit UDP + Cloudflare HTTPS 테스트 구성](docs/ko/guide/11-server-operations.md#개발용-외부망-테스트-playit-udp--cloudflare-https)을 사용하세요. `scripts/external-test.sh`로 별도 개발 서버와 터널을 실행·종료할 수 있습니다.

REST(8080)만 프록시(nginx, Caddy, 로드밸런서)를 거치고, UDP(9050)는 직접 엽니다. 프록시 뒤에서는 `Proxy` 설정을 켜야 IP별 rate limit이 실제 클라이언트 IP로 걸립니다.

```bash
# .env
Proxy__TrustForwardedHeaders=true
Proxy__KnownNetworks__0=172.16.0.0/12
Udp__PublicHost=play.example.com
```

- `KnownNetworks`는 프록시가 있는 네트워크 CIDR입니다(예: 같은 Docker 네트워크). 프록시 IP 하나만 믿으려면 `Proxy__KnownProxies__0=10.0.0.5`를 씁니다.
- `Udp__PublicHost`를 비워 두면 참가 티켓의 UDP 주소로 `X-Forwarded-Host`를 씁니다.
- 켜면 믿을 프록시에서 온 `X-Forwarded-For`, `X-Forwarded-Proto`, `X-Forwarded-Host`를 적용합니다. loopback은 기본으로 믿습니다.
- 목록에 없는 주소가 보낸 헤더는 무시합니다(헤더 위조로 rate limit을 피할 수 없음). 모든 주소를 믿는 설정은 없습니다.
- 프록시를 여러 단계 거치면 `Proxy__ForwardLimit`을 늘립니다(기본 1).
- IP/CIDR 형식이 틀리면 서버가 시작하지 않습니다.
- 프록시는 `X-Forwarded-For`를 덧붙이거나(`$proxy_add_x_forwarded_for`) 클라이언트 주소로 덮어써야 합니다. 클라이언트가 보낸 값을 그대로 넘기면 안 됩니다.

## Unity 패키지 설치

`Packages/manifest.json`에 LiteNetLib(OpenUPM)과 패키지를 추가합니다.

```json
{
  "scopedRegistries": [
    { "name": "OpenUPM", "url": "https://package.openupm.com", "scopes": ["com.revenantx.litenetlib"] }
  ],
  "dependencies": {
    "com.revenantx.litenetlib": "2.1.4",
    "com.bonobo.p2pnet": "https://github.com/Bonobo0/P2PNet.git?path=/unity/Packages/com.bonobo.p2pnet"
  }
}
```

로컬에서 개발할 때는 `"file:/절대경로/unity/Packages/com.bonobo.p2pnet"`로 참조해도 됩니다.

1. 메뉴 **P2PNet → Create Config Assets**를 실행합니다. `Assets/P2PNet/Resources/NetworkConfig.asset`(자동 로드)과 프리팹 테이블이 만들어집니다. Config에 서버 주소와 앱 키를 넣습니다.
2. 루트에 `NetworkObject`가 있는 프리팹은 프리팹 테이블에 자동으로 등록됩니다(메뉴 **P2PNet → Rebake Prefab Tables**).
3. 샘플: Package Manager → P2PNet → Samples → **Party Demo**를 Import합니다. 빈 씬에 `PartyDemoBootstrap` 하나만 붙이고 Play하면 IMGUI 로비가 뜹니다. 서버는 `dotnet run`으로 띄워 두세요.
4. 한 PC에서 테스트할 때는 같은 빌드를 여러 개 띄워도 됩니다. 두 번째 인스턴스부터 다른 게스트 계정을 자동으로 씁니다. 에디터와 빌드도 서로 다른 계정입니다.

### 최소 예제

```csharp
using P2PNet;
using UnityEngine;

// NetworkManager와 같은 GameObject에 붙이면 콜백이 자동 등록됩니다.
public class Game : NetworkCallbacks
{
    public NetworkObject PlayerPrefab;

    public async void Host() => await GetComponent<NetworkManager>().CreateRoomAsync();          // 룸 코드: runner.Room.Code
    public async void Join(string code) => await GetComponent<NetworkManager>().JoinRoomAsync(code);

    public override void OnPlayerJoined(NetworkManager runner, PlayerRef player)
    {
        if (runner.IsHost) runner.Spawn(PlayerPrefab, Vector3.up, Quaternion.identity, player, ObjectFlags.DestroyWhenInputAuthorityLeaves);
    }

    // 새 Input System만 켠 프로젝트라면 Keyboard.current로 읽으세요(샘플 PartyDemoGame 참고).
    public override void OnInput(NetworkManager runner, NetworkInputSink input) =>
        input.Set(new MoveInput { X = (sbyte)(Input.GetAxisRaw("Horizontal") * 127) });
}

public struct MoveInput : INetworkInput
{
    public sbyte X;
    public void Write(BitWriter w) => w.WriteByte((byte)X);
    public void Read(BitReader r) => X = (sbyte)r.ReadByte();
}

// 프리팹: NetworkObject + NetworkTransform + Player
public partial class Player : NetworkBehaviour
{
    [Networked] private int _score;                     // → Score 프로퍼티와 직렬화 코드가 생성됩니다

    public override void FixedUpdateNetwork()           // 호스트(권위)와 자기 캐릭터(예측)에서 Tick마다 실행
    {
        if (GetInput(out MoveInput input)) transform.position += Vector3.right * (input.X / 127f) * 5f * Runner.DeltaTime;
    }

    [Rpc(RpcSources.InputAuthority, RpcTargets.All)]
    private void Cheer(RpcInfo info) { /* 모든 피어에서 실행 */ }   // 호출: RpcCheer()
}
```

## Steam 모드

P2PNet 서버 없이 Steam 로비(룸 생성, 초대, 참가)와 Steam Datagram Relay(게임 데이터)로 돌릴 수 있습니다. `NetworkConfig.Mode`를 `Steam`으로 바꾸고 Facepunch.Steamworks DLL을 프로젝트에 복사하면 됩니다. 룸 비밀번호를 포함해 룸 API와 게임 코드는 그대로이고, Steam 모드에는 친구 전용·비공개 룸과 친구의 룸 목록이 더 있습니다. 적용 절차와 한계는 [Steam 모드 가이드](docs/ko/guide/13-steam.md)에 있습니다.

## 개발

```bash
dotnet build P2PNet.sln
dotnet test P2PNet.sln                       # 서버, Core(실제 소켓 통합 테스트), Source Generator
scripts/unity-test.sh All --with-server      # 실행 중인 Unity 에디터에서 EditMode + PlayMode (테스트 서버 자동 기동)
dotnet run --project dotnet/P2PNet.Cli -- --help   # 헤드리스 클라이언트(데모, 봇)
```

## 알려진 한계

- 홀펀칭은 실제 NAT 환경에서 직접 연결되는 것을 확인했습니다. 홀펀칭이 안 되는 NAT(대칭 NAT 등)에서는 Relay로 폴백합니다.
- 모바일(iOS/Android)은 지원 계획이 없습니다. WebGL은 지원하지 않습니다(브라우저는 UDP 소켓을 열 수 없음).
- PhysX는 피어 사이에서 결정적이지 않습니다. 예측한 물리는 호스트 상태로 보정되는 것을 전제로 합니다.

## 남은 과제

검증이 남은 것:

- [ ] 출시용 Steam App ID에서 초대 오버레이 확인(테스트용 App ID에서는 오버레이가 뜨지 않음)
- [ ] 실제 Steam에서 Facepunch.Steamworks 어댑터, 실제 계정으로 Steam 비밀번호·친구 전용·비공개 룸 확인
- [ ] 실제 에디터와 빌드에서 음성 채팅 마이크 입력과 재생 확인

운영에 필요한 것:

- [ ] CI 구성(`dotnet test`, Unity EditMode/PlayMode 테스트 자동 실행)
- [ ] 서버 다중 인스턴스 지원(지금은 인스턴스 1개, 수평 확장 불가)
- [ ] 룸 상태 영속화 또는 재시작 복구(지금은 메모리에만 있어서 재시작하면 모든 룸이 사라짐)
- [ ] UDP 게임 트래픽 암호화

기능:

- [ ] Steam 모드에서 친구 전용/비공개 로비를 룸 코드로 참가
- [ ] 에디터 디버그 창(연결 상태, 예측 오류, RPC 통계)
- [ ] 음성 채팅의 에코 제거와 잡음 제거

## 라이선스

[Apache License 2.0](LICENSE)입니다. 저작권 표시는 [NOTICE](NOTICE)에 있습니다. Unity 패키지 폴더에도 같은 두 파일의 사본(`LICENSE.md`, `NOTICE.md`)이 들어 있습니다.
