# 9. 호스트 마이그레이션

[English](../../guide/09-host-migration.md)

호스트가 나가도 룸은 끝나지 않습니다. 서버가 남은 멤버 중 한 명을 새 호스트로 정하고, 새 호스트가 마지막으로 받은 상태에서 게임을 이어갑니다.

## 언제 일어나나

| 상황 | 감지 시간 |
|---|---|
| 호스트가 `Shutdown()`을 부름 | 즉시(LeaveRoom 메시지) |
| 호스트 프로세스가 죽거나 네트워크가 끊김 | 서버의 UDP 연결 타임아웃(`Udp:DisconnectTimeoutMs`, 기본 5초) |

룸에 호스트 혼자 있었다면 룸이 닫힙니다.

## 새 호스트 고르기

아래는 Server 모드의 규칙입니다. Steam 모드에서는 Steam 로비 소유권이 넘어가는 방식으로 정해집니다([13장](13-steam.md#호스트-마이그레이션)). 그 뒤의 진행 과정과 게임 코드가 할 일은 같습니다.

서버가 다음 순서로 고릅니다.

1. 이전 호스트와의 링크: Direct(펀칭이 되는 NAT일 가능성이 높음) → Relay → 없음(아직 참가 중이라 게임 상태가 없는 멤버)
2. 서버와의 RTT가 낮은 멤버
3. 먼저 참가한 멤버

## 진행 과정

1. 서버가 이전 호스트를 멤버에서 빼고(`OnPlayerLeft`), 새 호스트를 알리고, 룸의 epoch를 1 올립니다. 이전 epoch의 게임 패킷은 모두 버려집니다.
2. **새 호스트**:
   - 마지막으로 완성된 스냅샷의 Tick에서, 그 뒤로 흐른 시간만큼 Tick을 앞으로 잡고 이어갑니다. 이전 호스트의 TickRate/SendRate를 그대로 씁니다.
   - 모든 오브젝트의 예측을 끄고, 호스트 권한 오브젝트를 넘겨받아 시뮬레이션합니다. 프록시라 kinematic이던 Rigidbody는 원래 설정으로 돌아가 물리로 움직입니다.
   - 이전 호스트가 Input Authority였고 `DestroyWhenInputAuthorityLeaves`인 오브젝트(이전 호스트의 캐릭터)를 제거합니다.
3. **다른 클라이언트**: 이전 호스트 기준의 스냅샷과 예측 기록을 버리고, 새 호스트와 링크를 다시 만듭니다(Direct 우선, Relay 폴백). 새 호스트의 전체 스냅샷이 올 때까지 오브젝트는 화면에 그대로 남습니다.
4. 모든 피어에서 모든 behaviour가 `AuthorityChanged()`를 받고, `OnHostMigrated(runner, becameHost)`가 호출됩니다.

loopback에서 호스트가 크래시했을 때(서버 타임아웃 2초로 설정) 새 호스트 승격까지 약 1.5초, 정상 이탈은 즉시였습니다.

## 무엇이 남고 무엇이 사라지나

| 남는 것 | 사라지는 것 |
|---|---|
| 룸 코드, 룸 설정, 멤버의 `PlayerRef` | 네트워크로 복제되지 않는 호스트 전용 상태(호스트의 게임 스크립트 필드, 호스트만 가진 타이머 등) |
| 스폰된 오브젝트와 `[Networked]` 상태(새 호스트가 마지막으로 받은 스냅샷 기준) | 새 호스트가 받지 못한 마지막 몇 Tick의 변화 |
| 클라이언트가 State Authority인 오브젝트 | 전달 중이던 RPC |
| 현재 네트워크 씬과 씬 오브젝트 연결 | 이전 호스트의 캐릭터(`DestroyWhenInputAuthorityLeaves`일 때) |

- `OnSessionStarted`와 `OnPlayerJoined`는 다시 호출되지 않습니다. 새 호스트에게 "참가" 처리(캐릭터 스폰 등)가 다시 일어나지 않게 하기 위해서입니다.
- 이전 호스트가 다시 들어오면 새 `PlayerRef`를 가진 일반 멤버가 됩니다.

## 게임 코드가 할 일

1. **게임 상태는 네트워크 상태에 두세요.** 라운드 번호, 남은 시간, 점수는 씬에 배치한 게임 상태 오브젝트의 `[Networked]` 필드에 두면 새 호스트가 그대로 이어받습니다. 남은 시간은 "종료 Tick"으로 저장하면 새 호스트도 같은 기준으로 계산합니다.

```csharp
// 씬에 배치: NetworkObject + GameState
public sealed partial class GameState : NetworkBehaviour
{
    [Networked] private int _round;
    [Networked] private Tick _roundEndsAt;

    public float SecondsLeft => Runner == null ? 0f : Mathf.Max(0, _roundEndsAt - Runner.Tick) * Runner.DeltaTime;

    public override void FixedUpdateNetwork()   // 호스트(현재 호스트)에서만 호출됨
    {
        if (Runner.Tick >= _roundEndsAt)
        {
            Round += 1;
            RoundEndsAt = Runner.Tick + 90 * (int)Mathf.Round(1f / Runner.DeltaTime);   // 90초
        }
    }
}
```

2. **호스트 역할은 매번 확인하세요.** "나는 호스트다"를 캐시하지 말고 `runner.IsHost`나 `HasStateAuthority`로 확인합니다.
3. **`OnHostMigrated(runner, true)`에서 호스트 전용 준비를 다시 합니다.** 호스트만 쓰는 캐시를 다시 만들고, 캐릭터가 없는 플레이어가 있으면 다시 스폰합니다.

```csharp
public override void OnHostMigrated(NetworkManager runner, bool becameHost)
{
    if (!becameHost) return;
    foreach (var player in runner.Players)
    {
        bool hasAvatar = false;
        foreach (var obj in runner.SpawnedObjects)
            if (obj != null && obj.InputAuthority == player) hasAvatar = true;
        if (!hasAvatar) SpawnAvatar(runner, player);
    }
}
```

4. **UI에 알립니다.** "호스트가 바뀌었습니다" 같은 안내는 `OnHostMigrated`에서 띄웁니다. `runner.Room.Host`로 새 호스트를 알 수 있습니다.

## 실패

- 클라이언트가 `MigrationTimeoutSeconds`(기본 10초) 안에 새 호스트와 다시 세션을 맞추지 못하면 세션이 끝나고 `OnShutdown(runner, ShutdownReason.MigrationFailed)`가 호출됩니다. 룸에서도 나갑니다.
- 새 호스트와 Direct도 Relay도 안 되는 경우는 드뭅니다. Relay는 서버를 거치므로 서버와 연결만 되면 됩니다.

## 테스트하기

- 호스트 쪽에서 Leave(`Shutdown`)를 누릅니다: 즉시 마이그레이션.
- 호스트 빌드를 강제 종료합니다: 서버 타임아웃 뒤 마이그레이션.
- CLI 피어로 호스트를 만들고 `/crash`를 입력합니다: 알리지 않고 소켓을 닫습니다.
- 서버 로그에 `host migrated [Player:1] -> [Player:2] (epoch 2)`가 남습니다.
