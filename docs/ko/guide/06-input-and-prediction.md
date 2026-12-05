# 6. 입력과 예측

[English](../../guide/06-input-and-prediction.md)

## 입력 정의하기

입력은 `INetworkInput`을 구현한 struct입니다. Tick마다 보내므로 작게 만드세요(최대 128바이트).

```csharp
public struct PlayerInput : INetworkInput
{
    public sbyte MoveX, MoveZ;   // -127..127로 양자화한 방향
    public bool Jump;            // 누르고 있는 동안 true
    public bool Fire;

    public void Write(BitWriter writer)
    {
        writer.WriteByte((byte)MoveX);
        writer.WriteByte((byte)MoveZ);
        writer.WriteBool(Jump);
        writer.WriteBool(Fire);
    }

    public void Read(BitReader reader)
    {
        MoveX = (sbyte)reader.ReadByte();
        MoveZ = (sbyte)reader.ReadByte();
        Jump = reader.ReadBool();
        Fire = reader.ReadBool();
    }
}
```

- 클라이언트는 최근 3 Tick 입력을 묶어서 unreliable로 보냅니다. 패킷 하나를 잃어도 다음 패킷으로 채워집니다.
- 호스트는 해당 Tick 입력이 없으면 **직전 입력을 반복**합니다. 그래서 "눌린 순간" 같은 1회성 정보를 입력 자체에 담으면 두 번 처리될 수 있습니다(아래 [버튼 처리](#버튼-처리)).

## 입력 보내기: `OnInput`

```csharp
public sealed class MyGame : NetworkCallbacks
{
    private bool _jumpLatch;

    private void Update()
    {
        // Tick보다 짧은 탭도 놓치지 않도록 프레임마다 모아 둡니다.
        var keyboard = UnityEngine.InputSystem.Keyboard.current;
        if (keyboard != null && keyboard.spaceKey.wasPressedThisFrame) _jumpLatch = true;
    }

    public override void OnInput(NetworkManager runner, NetworkInputSink input)
    {
        var keyboard = UnityEngine.InputSystem.Keyboard.current;
        if (keyboard == null) return;
        var move = Vector2.zero;
        if (keyboard.aKey.isPressed) move.x -= 1f;
        if (keyboard.dKey.isPressed) move.x += 1f;
        if (keyboard.sKey.isPressed) move.y -= 1f;
        if (keyboard.wKey.isPressed) move.y += 1f;
        move = Vector2.ClampMagnitude(move, 1f);

        input.Set(new PlayerInput
        {
            MoveX = (sbyte)Mathf.RoundToInt(move.x * 127f),
            MoveZ = (sbyte)Mathf.RoundToInt(move.y * 127f),
            Jump = keyboard.spaceKey.isPressed || _jumpLatch,
            Fire = keyboard.fKey.isPressed,
        });
        _jumpLatch = false;
    }
}
```

- `OnInput`은 **순방향 Tick마다** 호출됩니다. 호스트와 클라이언트 모두 자기 로컬 플레이어의 입력을 넣습니다.
- 마지막 `Set` 값이 이번 Tick 입력입니다. `Set`을 부르지 않으면 이번 Tick 입력이 없습니다.
- 예측 보정(재시뮬레이션) 때는 호출되지 않습니다. 저장해 둔 입력을 다시 씁니다.
- `NetworkManager.Update` 안에서 호출되므로, 같은 프레임의 다른 스크립트 `Update`보다 먼저 실행됩니다. 위 예의 `_jumpLatch`는 그래서 다음 프레임의 Tick에서 전달됩니다.
- `input.Tick`: 이 입력이 쓰일 Tick입니다.
- 입력이 128바이트를 넘으면 `Set`이 `InvalidOperationException`을 던집니다.

## 입력 읽기: `GetInput`

```csharp
public override void FixedUpdateNetwork()
{
    if (!GetInput(out PlayerInput input)) return;   // 이 오브젝트의 Input Authority 입력
    ...
}
```

- `GetInput`은 오브젝트의 **Input Authority** 플레이어가 **현재 Tick**에 보낸 입력을 돌려줍니다.
- 호스트는 모든 플레이어의 입력을 읽을 수 있습니다. 클라이언트는 자기 입력만 읽을 수 있습니다.
- Input Authority가 없거나 아직 입력이 도착하지 않았으면 false입니다.
- 오브젝트와 상관없이 플레이어 입력을 읽으려면 `runner.TryGetInput(player, out PlayerInput input)`을 씁니다.

## `FixedUpdateNetwork`가 호출되는 곳

| 피어 | 호출되는 오브젝트 |
|---|---|
| 호스트 | State Authority를 가진 오브젝트(호스트 권한 오브젝트 전부와 호스트 자신의 오브젝트) |
| 클라이언트, 순방향 Tick | 예측 오브젝트(`IsPredicted`)와 자기가 State Authority인 오브젝트 |
| 클라이언트, 재시뮬레이션 | 되돌린 예측 오브젝트만 |
| 누구든 | 보간 중인 오브젝트(프록시)는 받지 않음 |

같은 Tick 안에서는 NetworkId 순서로 호출됩니다.

## 예측과 보정

클라이언트는 자기 캐릭터를 입력 즉시 움직이고(예측), 나중에 호스트 결과로 확인합니다.

1. 클라이언트는 Tick T를 예측으로 실행하고, 그 결과 상태를 기록합니다.
2. 호스트가 Tick S의 권위 상태를 보냅니다.
3. 클라이언트는 S에 기록한 예측 상태와 권위 상태를 **바이트 단위로** 비교합니다.
4. 같으면 아무것도 하지 않습니다.
5. 다르면 모든 예측 오브젝트를 S 상태로 되돌리고(`ReadState`), S+1부터 현재 Tick까지 `FixedUpdateNetwork`를 다시 실행합니다. 이 동안 `runner.IsResimulation`이 true이고 `runner.Tick`은 재실행 중인 Tick입니다.
6. 되돌릴 구간이 `MaxResimulationTicks`(기본 32)를 넘으면 다시 실행하지 않고 권위 상태로 맞추기만 합니다(`Snaps`).

### 예측되는 코드의 규칙

- **같은 상태 + 같은 입력 → 같은 결과.** `FixedUpdateNetwork` 안에서는 다음만 쓰세요.
  - 네트워크 상태(`[Networked]`, `NetworkTransform` 등)와 `GetInput`
  - `Runner.DeltaTime`, `Runner.Tick` (`Time.deltaTime`, `Time.time` 대신)
  - 결정적인 계산. 랜덤이 필요하면 Tick과 NetworkId로 seed를 정합니다(`new System.Random(Runner.Tick.Raw * 31 + (int)Id.Raw)`).
- **1회성 효과는 순방향에서만.** 소리, 파티클, 카메라 흔들림 같은 효과는 재시뮬레이션 때 다시 나오면 안 됩니다.

```csharp
if (pressed && Runner.IsForward) PlayJumpSound();
```

  애니메이션 트리거와 파티클은 `NetworkAnimator`/`NetworkParticleSystem`을 쓰면 이 처리를 대신해 줍니다.
- **네트워크 상태를 `FixedUpdateNetwork` 밖에서 바꾸지 마세요.** 보정할 때 사라지거나 예측과 권위 상태가 계속 어긋납니다.
- **표현용 상태는 비교에서 빼세요.** 프레임마다 조금씩 달라지는 값(애니메이션 진행도 등)이 있는 behaviour는 `ComparePrediction`을 false로 override합니다. 불필요한 되돌리기가 줄어듭니다.

### 정밀도와 양자화

권위 상태는 양자화된 값으로 전달되고, 예측 상태도 같은 방식으로 직렬화해서 비교합니다. 예측에서 양자화하지 않은 값으로 계속 계산하면, 권위 상태에서 되돌린 뒤의 결과가 예측과 달라집니다.

- `NetworkTransform`/`NetworkRigidbody`는 Tick마다 위치와 속도를 네트워크 정밀도로 맞춥니다(기본 켜짐).
- 직접 양자화하는 float 상태가 있다면 `FixedUpdateNetwork` 끝에서 같은 정밀도로 맞춰 두세요.

```csharp
[Networked(Min = 0, Max = 100, Precision = 0.01f)] private float _stamina;

public override void FixedUpdateNetwork()
{
    Stamina = Mathf.Clamp(Stamina - 5f * Runner.DeltaTime, 0f, 100f);
    Stamina = Mathf.Round(Stamina / 0.01f) * 0.01f;   // 네트워크 정밀도로 맞춤
}
```

- 정수로 표현할 수 있는 값(쿨다운 Tick 수, 점수)은 정수 상태로 두는 것이 가장 간단합니다.

### 버튼 처리

"눌린 순간"은 입력에 담지 말고, 이전 Tick의 버튼 상태를 네트워크 상태에 저장해서 판정하세요. 입력 손실로 입력이 반복되거나 재시뮬레이션되어도 한 번만 처리됩니다.

```csharp
[Networked] private bool _jumpHeld;

public override void FixedUpdateNetwork()
{
    if (!GetInput(out PlayerInput input)) return;
    bool pressed = input.Jump && !_jumpHeld;
    _jumpHeld = input.Jump;
    if (pressed) StartJump();
}
```

### 보정 상태 확인

`runner.Session.Prediction`(클라이언트)에서 볼 수 있습니다.

| 값 | 뜻 |
|---|---|
| `Mispredictions` | 예측이 권위 상태와 달랐던 횟수 |
| `ResimulatedTicks` | 다시 실행한 Tick 수 |
| `Snaps` | 너무 멀어서 되돌리기 없이 맞춘 횟수 |
| `LateInputs` (호스트) | 너무 늦게 도착해서 버린 입력 수 |

가만히 서 있는데도 `Mispredictions`가 계속 늘면, 결정적이지 않은 코드나 양자화하지 않은 상태가 있다는 뜻입니다.

## 렌더링

- `FixedUpdateNetwork`는 Tick(기본 30Hz)마다, `Render`는 프레임마다 호출됩니다.
- 시뮬레이션하는 오브젝트를 Tick 사이에서 부드럽게 그리려면 이전/현재 Tick 값을 `runner.LocalAlpha`(0..1)로 보간합니다. `NetworkTransform`이 Transform에 대해 이 일을 합니다.
- 프록시는 `IInterpolatedBehaviour.Interpolate`로 두 스냅샷 사이를 보간합니다. 기준 시점은 `runner.Session.Interpolation.RenderTick`입니다(최신 스냅샷보다 전송 간격 2개 + 지터만큼 과거).

## 물리와 예측

- 세션 동안 `NetworkManager`가 Tick마다 `Physics.Simulate(DeltaTime)`를 **한 번** 부릅니다. 예측 보정의 재시뮬레이션 Tick에서도 부릅니다.
- `Physics.Simulate`는 씬 전체를 진행합니다. 네트워크 오브젝트가 아닌 동적 Rigidbody도 재시뮬레이션 때 추가로 움직이므로, 클라이언트에서는 장식용 물리도 결과가 달라질 수 있습니다.
- 프록시 Rigidbody는 kinematic으로 고정되어 재시뮬레이션에 끌려가지 않습니다([7장](07-components.md#networkrigidbody)).
- PhysX는 피어 사이에서 결정적이지 않습니다. 예측하는 물리는 권위 상태로 보정되는 것을 전제로 쓰세요.
- 캐릭터는 kinematic Rigidbody를 `MovePosition`으로 움직이면 상자를 밀면서도 예측이 안정적입니다(샘플 `PartyPlayer`).

## 관련 설정

| 설정 | 기본값 | 효과 |
|---|---|---|
| `TickRate` | 30 | 시뮬레이션 빈도. 높이면 반응이 좋아지지만 CPU와 대역폭이 늘어납니다. |
| `SendRate` | 30 | 스냅샷 빈도(TickRate 이하). 낮추면 대역폭이 줄고 보간 지연이 늘어납니다. |
| `InputMarginTicks` | 2 | 입력이 호스트에 도착할 여유. 지터가 크면 늘립니다. |
| `MaxResimulationTicks` | 32 | 되돌리기 최대 길이. RTT × TickRate보다 커야 합니다. |

`TickRate`와 `SendRate`는 호스트 값을 따릅니다. 나머지는 각 피어의 값입니다. 전체 목록은 [10장](10-configuration.md)에 있습니다.
