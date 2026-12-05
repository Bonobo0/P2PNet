# 7. 내장 컴포넌트

[English](../../guide/07-components.md)

패키지에 들어 있는 네 가지 `NetworkBehaviour`입니다. 모두 `NetworkObject`가 있는 오브젝트에 붙여서 씁니다.

| 컴포넌트 | 동기화하는 것 | 필요한 컴포넌트 |
|---|---|---|
| `NetworkTransform` | 로컬 위치, 회전, (선택) 스케일 | 없음 |
| `NetworkRigidbody` | 속도, 각속도, sleep | `Rigidbody`, 같은 오브젝트의 `NetworkTransform` |
| `NetworkAnimator` | Animator 파라미터, 트리거, 레이어 상태 | `Animator` |
| `NetworkParticleSystem` | Play/Stop/Emit 이벤트와 random seed | `ParticleSystem` |

- 컴포넌트는 오브젝트당 하나씩만 붙일 수 있습니다(`DisallowMultipleComponent`).
- 컴포넌트 순서도 상태 레이아웃의 일부입니다. 모든 피어가 같은 프리팹을 써야 합니다.

## NetworkTransform

### 설정

| 항목 | 기본값 | 뜻 |
|---|---|---|
| Sync Position | true | 로컬 위치 동기화 |
| Sync Rotation | true | 로컬 회전 동기화(smallest-three 32비트) |
| Sync Scale | false | 로컬 스케일 동기화(float 3개) |
| Position Range | 512 | 위치 범위 ±값(로컬 좌표). 벗어나면 잘립니다 |
| Position Precision | 0.01 | 위치 정밀도(m) |
| Smooth Rendering | true | 시뮬레이션하는 오브젝트를 Tick 사이에서 부드럽게 그림 |
| Snap To Network Precision | true | Tick마다 위치/회전을 네트워크 정밀도로 맞춤(예측 정확도) |

- 기본 설정의 크기: 위치는 축마다 17비트(±512를 0.01 단위로), 회전 32비트, 순간이동 카운터 8비트.
- 범위와 정밀도를 게임에 맞게 줄이면 상태가 작아집니다. 예: 맵이 ±64m이고 2cm면 충분하면 `Position Range = 64`, `Position Precision = 0.02`.
- **로컬 좌표**를 동기화합니다. 부모-자식 관계 자체는 동기화하지 않으므로, 네트워크 오브젝트를 다른 오브젝트의 자식으로 옮기는 코드는 모든 피어에서 같게 실행해야 합니다.
- 코드로 템플릿을 만들 때는 `Configure(position, rotation, scale, positionRange, positionPrecision)`로 설정합니다.

### 동작

시뮬레이션하는 피어(State Authority, 예측 중인 클라이언트):

1. `FixedUpdateNetwork`와 물리가 Transform을 움직입니다.
2. Tick이 끝나면(`AfterTick`) Transform을 캡처해서 상태로 쓰고, 네트워크 정밀도로 맞춥니다.
3. 프레임마다(`Render`) 이전 Tick과 현재 Tick 사이를 `LocalAlpha`로 보간해서 그립니다.
4. 다음 Tick 전(`BeforeTick`)에 Transform을 시뮬레이션 값으로 되돌립니다.

프록시(보간하는 클라이언트): 두 스냅샷 사이를 Lerp/Slerp해서 보여줍니다.

### 주의할 점

- **Transform은 `FixedUpdateNetwork` 안에서만 바꾸세요.** `Update`나 코루틴에서 바꾼 위치는 다음 Tick 전에 되돌려집니다. 렌더 보간 때문에 Transform의 현재 값이 시뮬레이션 값과 다르기 때문입니다.
- 코드로 옮길 때(리스폰, 워프)는 `Teleport(localPosition, localRotation)`을 씁니다. 렌더 보간 없이 바로 옮기고, 프록시도 두 위치 사이를 보간하지 않고 바로 옮깁니다. State Authority나 예측 중인 피어에서 부르세요.
- 시뮬레이션 값은 `SimulatedPosition`, `SimulatedRotation`으로 읽습니다. 렌더 프레임 중의 `transform.position`은 보간된 화면 값입니다.
- 호스트에서 `Spawn(prefab, position, rotation)`으로 준 위치는 `Spawned()`에서 캡처되어 첫 스냅샷에 실립니다.

```csharp
public override void FixedUpdateNetwork()
{
    if (transform.position.y < -10f)
        GetComponent<NetworkTransform>().Teleport(new Vector3(0f, 2f, 0f), Quaternion.identity);   // 떨어지면 리스폰
}
```

## NetworkRigidbody

같은 오브젝트의 `NetworkTransform`이 위치/회전을 맡고, `NetworkRigidbody`는 속도와 각속도(±64, 0.01 단위)와 sleep 상태를 보냅니다.

| 항목 | 기본값 | 뜻 |
|---|---|---|
| Velocity Range | 64 | 속도/각속도 범위 ±값 |
| Velocity Precision | 0.01 | 정밀도 |

동작:

- **시뮬레이션하는 피어**: Rigidbody 원래 설정대로 물리가 움직입니다. Tick 전에 속도를 시뮬레이션 상태로 되돌리고(보정 뒤 재시뮬레이션이 권위 속도에서 시작하도록), Tick 뒤에 캡처합니다.
- **프록시**: kinematic으로 고정합니다. 로컬 중력이나 충돌이 움직이지 못하고, `NetworkTransform` 보간을 따릅니다. 권한이 바뀌거나 이 피어가 새 호스트가 되면 원래 설정으로 돌아갑니다.
- `Rigidbody.interpolation`은 끕니다. 렌더 보간은 `NetworkTransform`이 합니다.

프로퍼티: `Body`(Rigidbody), `SimulatedVelocity`, `IsDriven`(이 피어에서 물리로 움직이는지).

힘을 주는 코드는 `FixedUpdateNetwork`에 둡니다.

```csharp
[RequireComponent(typeof(NetworkRigidbody))]
public sealed class Ball : NetworkBehaviour
{
    public override void FixedUpdateNetwork()
    {
        if (!HasStateAuthority) return;
        var body = GetComponent<NetworkRigidbody>().Body;
        if (body.position.y < 0.5f) body.AddForce(Vector3.up * 3f, ForceMode.Impulse);
    }
}
```

한계:

- 클라이언트가 예측하는 물체가 프록시(kinematic)와 부딪히면 호스트와 결과가 달라서 보정이 생깁니다.
- 2D 물리(`Rigidbody2D`)는 지원하지 않습니다.

## 물리 시뮬레이션

설정의 `SimulatePhysics`(기본 true)가 켜져 있으면:

- 세션이 시작될 때 `Physics.simulationMode`를 `Script`로 바꾸고, 끝나면 원래 값으로 돌려놓습니다.
- Tick마다 `FixedUpdateNetwork` 다음에 `Physics.Simulate(DeltaTime)`를 한 번 부릅니다. 그 직전에 `Physics.SyncTransforms()`를 불러서, Tick 시작 때 되돌린 Transform이 Rigidbody 자세에 반영되게 합니다.
- 예측 보정의 재시뮬레이션 Tick에서도 부릅니다. `Physics.Simulate`는 씬 전체를 진행하므로 [6장](06-input-and-prediction.md#물리와-예측)의 주의사항을 보세요.

물리를 직접 관리하거나 물리를 쓰지 않는 게임이면 `SimulatePhysics`를 끕니다. 그때는 `NetworkRigidbody`가 움직이지 않습니다.

캐릭터 패턴(샘플 `PartyPlayer`): kinematic Rigidbody를 입력으로 `MovePosition`하면 부딪힌 동적 물체(상자)를 밉니다. 캐릭터 자신은 결정적으로 움직여서 예측이 안정적입니다.

```csharp
public override void FixedUpdateNetwork()
{
    if (!GetInput(out PlayerInput input)) return;
    var body = GetComponent<Rigidbody>();   // isKinematic = true, useGravity = false
    var move = new Vector3(input.MoveX, 0f, input.MoveZ) / 127f;
    body.MovePosition(transform.position + move * (6f * Runner.DeltaTime));
}
```

## NetworkAnimator

권한 쪽은 평소처럼 Animator를 쓰고, 트리거만 `NetworkAnimator.SetTrigger`로 겁니다.

```csharp
var animator = GetComponent<Animator>();
var net = GetComponent<NetworkAnimator>();

// FixedUpdateNetwork(State Authority 또는 예측 중)에서
animator.SetFloat("Speed", speed);
animator.SetBool("Grounded", grounded);
if (jumpPressed) net.SetTrigger("Jump");      // animator.SetTrigger 대신
```

동기화하는 것:

| 대상 | 방법 |
|---|---|
| float / int / bool 파라미터 | 매 상태에 현재 값(float 32비트, int varint, bool 1비트) |
| 트리거 | 트리거마다 8비트 카운터. 프록시는 카운터가 바뀌면 한 번 겁니다 |
| 레이어 상태 | 레이어마다 현재(전이 중이면 다음) 상태 해시 32비트 |

- 파라미터 목록은 AnimatorController에서 읽습니다. **모든 피어가 같은 컨트롤러**를 써야 합니다.
- 애니메이션 커브가 제어하는 파라미터는 보내지 않습니다.
- 늦게 참가한 피어: 첫 상태에서 레이어 상태로 바로 이동하고, 이미 지난 트리거는 걸지 않습니다.
- 프록시에서 파라미터로 따라가지 못한 경우(전이 조건이 로컬 값에 달린 경우 등): 전이 중이 아닌데 상태 해시가 3번 연속 다르면 그 상태로 `Play`합니다.
- 재시뮬레이션 중의 `SetTrigger`는 카운터만 올리고 Animator에는 걸지 않습니다. 트리거가 한 번만 걸립니다.
- 프록시에서 부른 `SetTrigger`는 그 화면에만 적용됩니다.
- 컨트롤러에 없는 트리거 이름은 로컬에서만 겁니다.
- `ComparePrediction = false`라서 예측 판정에서 빠집니다.
- `Animator` 프로퍼티로 대상 Animator를 얻을 수 있습니다.

## NetworkParticleSystem

권한 쪽에서 `Play`, `Stop`, `Emit`을 부르면 모든 피어에서 같은 seed로 재생됩니다.

```csharp
var fx = GetComponent<NetworkParticleSystem>();
fx.Play();      // 루프 효과 시작 (새 seed)
fx.Emit(30);    // 입자 30개 한 번에
fx.Stop();      // 방출 중지 (살아 있는 입자는 남음)
```

- 이벤트는 메시지가 아니라 **상태 안의 카운터**로 보냅니다. 스냅샷이 손실되거나 순서가 바뀌어도 한 번씩 실행됩니다.
- `Play`는 (NetworkId, 재생 횟수)로 seed를 정하고, 입자를 비운 뒤 그 seed로 재생합니다. 호스트와 예측 클라이언트가 같은 seed를 냅니다. 현재 seed는 `Seed` 프로퍼티입니다.
- `Emit(count)`: 0~65535개.
- `Stop`: 방출만 멈춥니다(`StopEmitting`).
- 늦게 참가한 피어: 재생 중인 **루프** 효과만 복원합니다. 지난 1회성 Emit은 재생하지 않습니다.
- 재시뮬레이션 중에는 효과를 내지 않고 카운터만 맞춥니다.
- 프록시에서 부르면 그 화면에만 적용됩니다.
- ParticleSystem의 **Play On Awake는 끄세요.** 켜 두면 스폰될 때 각 피어가 제각각 재생합니다.
- `ComparePrediction = false`입니다.

## 컴포넌트 조합

| 오브젝트 | 조합 |
|---|---|
| 걷는 캐릭터 | `NetworkObject` + `NetworkTransform`(회전 필요 없으면 끔) + kinematic `Rigidbody` + 게임 스크립트 + (선택) `NetworkAnimator` |
| 밀리는 상자, 공 | `NetworkObject` + `NetworkTransform` + `Rigidbody` + `NetworkRigidbody` |
| 연출 오브젝트(패드, 함정) | `NetworkObject` + `Animator` + `NetworkAnimator` + `ParticleSystem` + `NetworkParticleSystem` + 게임 스크립트 |
| 움직이지 않는 게임 상태 | `NetworkObject` + `[Networked]` 필드를 가진 스크립트 (씬에 배치) |

예: 플레이어가 올라서면 반응하는 패드(씬에 배치, 호스트 권한). 호스트만 `FixedUpdateNetwork`를 받으므로 연출 판단도 호스트가 하고, 클라이언트는 받은 상태로 같은 연출을 봅니다.

```csharp
[RequireComponent(typeof(NetworkAnimator), typeof(NetworkParticleSystem))]
public sealed class FxPad : NetworkBehaviour
{
    private static readonly int Occupied = Animator.StringToHash("Occupied");
    private static readonly int Players = Animator.StringToHash("Players");

    [SerializeField] private float _radius = 2.5f;

    public override void FixedUpdateNetwork()
    {
        var net = GetComponent<NetworkAnimator>();
        var fx = GetComponent<NetworkParticleSystem>();
        var animator = net.Animator;

        int count = 0;
        foreach (var obj in Runner.SpawnedObjects)
            if (obj != null && obj.InputAuthority.IsValid && Vector3.Distance(obj.transform.position, transform.position) < _radius)
                count++;

        int previous = animator.GetInteger(Players);
        if (count == previous) return;
        animator.SetInteger(Players, count);
        animator.SetBool(Occupied, count > 0);
        if (previous == 0) fx.Play();      // Play는 입자를 비우므로 Emit보다 먼저
        if (count > previous)
        {
            net.SetTrigger("Pulse");
            fx.Emit(40);
        }
        if (count == 0) fx.Stop();
    }
}
```
