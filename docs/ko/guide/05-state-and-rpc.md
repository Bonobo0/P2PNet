# 5. 상태와 RPC

[English](../../guide/05-state-and-rpc.md)

## NetworkBehaviour

게임 로직은 `NetworkBehaviour`를 상속해서 씁니다. `NetworkObject`가 같은 GameObject나 부모에 있어야 합니다.

| 멤버 | 호출 시점 / 뜻 |
|---|---|
| `Spawned()` | 네트워크에 등록된 직후. 클라이언트는 첫 권위 상태가 이미 적용되어 있음 |
| `FixedUpdateNetwork()` | 이 피어가 오브젝트를 시뮬레이션하는 Tick마다 ([6장](06-input-and-prediction.md)) |
| `Render()` | 프레임마다 LateUpdate에서, 보간을 적용한 뒤. 화면 표현용 |
| `AuthorityChanged()` | 권한이 바뀌었거나 호스트 마이그레이션으로 역할이 바뀜 |
| `Despawned(runner)` | 제거 직전(Destroy 전). 세션 종료 때도 호출 |
| `WriteState(writer)` / `ReadState(reader)` | 복제 상태 쓰기/읽기. 기본은 `[Networked]` 필드 |
| `ComparePrediction` | false면 예측 판정에서 이 behaviour 상태를 비교하지 않음 (표현용 상태) |
| `Object`, `Runner`, `Id`, `IsSpawned` | 소속 오브젝트와 매니저 |
| `HasStateAuthority`, `HasInputAuthority`, `IsProxy` | 이 피어의 역할 |
| `GetInput<T>(out T)` | 현재 Tick의 Input Authority 입력 |

- 비활성(disabled) behaviour와 비활성 GameObject의 behaviour는 `FixedUpdateNetwork`, `Render`, 보간을 받지 않습니다. 상태 직렬화는 계속합니다.
- `Awake`, `Start`, `Update` 같은 Unity 메시지도 그대로 동작합니다. 다만 네트워크 상태는 `FixedUpdateNetwork`에서만 바꾸세요.
- 이 콜백들에서 난 예외는 잡아서 로그만 남깁니다. 네트워크 루프는 멈추지 않습니다.

## `[Networked]` 필드

필드에 `[Networked]`를 붙이면 Source Generator가 직렬화 코드와 프로퍼티를 만듭니다.

```csharp
using P2PNet;
using UnityEngine;

public sealed partial class Player : NetworkBehaviour            // partial 필수 (바깥 타입도)
{
    [Networked] private int _score;                               // → public int Score { get; set; }
    [Networked] private PlayerRef _carrier;                       // → Carrier
    [Networked(Min = -50, Max = 50, Precision = 0.01f)]
    private Vector3 _spawnPoint;                                  // 축마다 1cm 단위로 양자화
    [Networked(MaxLength = 24)] private string _title;            // UTF-8 24바이트까지
    [field: Networked] public Team Team { get; set; }             // 자동 프로퍼티에도 붙일 수 있음

    public override void FixedUpdateNetwork()
    {
        if (HasStateAuthority && ReachedGoal()) Score += 1;
    }

    private bool ReachedGoal() => transform.position.z > 20f;
}

public enum Team : byte { Red, Blue }
```

### 생성되는 것

- `SerializeNetworked`/`DeserializeNetworked` override: 필드를 **선언 순서대로** 쓰고 읽습니다. 이 순서가 상태 레이아웃입니다. 상속한 behaviour는 base 클래스 필드를 먼저 씁니다.
- 프로퍼티: `_score`, `m_score`, `score` → `Score`. 이미 대문자로 시작하는 필드(`Score`)는 프로퍼티를 만들지 않습니다. 같은 이름의 멤버가 있거나 클래스 이름과 같으면(예: `class Stamina`의 `_stamina`) P2PN008 경고를 내고 프로퍼티만 생략합니다(직렬화는 함).
- 생성 파일은 IDE에서 `<타입 전체 이름>.P2PNet.g.cs`로 볼 수 있습니다.
- 변경 추적(dirty flag)은 하지 않습니다. 호스트는 캡처할 때마다 오브젝트 상태 바이트를 비교해서 바뀐 오브젝트만 보냅니다.

### 지원 타입

`[Networked]` 필드와 RPC 인자에 쓸 수 있는 타입입니다.

| 타입 | 인코딩 |
|---|---|
| `bool` | 1비트 |
| `byte`, `sbyte` | 8비트 |
| `short`, `int`, `long` | zigzag varint (작은 값일수록 작음) |
| `ushort`, `uint`, `ulong`, `char` | varuint |
| `float` | 32비트, 또는 `Min/Max/Precision` 양자화 |
| `double` | 64비트 |
| `string` | UTF-8, 길이 접두사. 기본 256바이트, `MaxLength`로 조정. null도 전달됨 |
| `enum` | 밑 타입 부호에 따라 varint/varuint |
| `Tick`, `NetworkId`, `PlayerRef` | varuint |
| `Vector3`, `NetVector3` | float 3개, 또는 `Min/Max/Precision` 양자화 |
| `Vector2`, `NetVector2` | float 2개 |
| `Quaternion`, `NetQuaternion` | smallest-three 32비트 |
| `Color` / `Color32` | float 4개 / 바이트 4개 |
| `Vector2Int`, `Vector3Int` | varint 2개 / 3개 |
| `INetworkStruct`를 구현한 struct | 직접 쓴 `Write`/`Read` |

배열과 리스트는 지원하지 않습니다. 여러 값을 묶으려면 `INetworkStruct`를 씁니다.

```csharp
public struct Loadout : INetworkStruct
{
    public byte Weapon;
    public byte Skin;

    public void Write(BitWriter writer)
    {
        writer.WriteByte(Weapon);
        writer.WriteByte(Skin);
    }

    public void Read(BitReader reader)
    {
        Weapon = reader.ReadByte();
        Skin = reader.ReadByte();
    }
}

// behaviour 안에서
[Networked] private Loadout _loadout;   // → Loadout 프로퍼티
```

### 옵션

| 옵션 | 적용 타입 | 뜻 |
|---|---|---|
| `Precision` | `float`, `Vector3`, `NetVector3` | 양자화 단위(예: 0.01 = 1cm). 0이면 양자화하지 않음 |
| `Min`, `Max` | 위와 같음 | 양자화 범위. 범위를 벗어난 값은 잘림. `Precision > 0`이 필요하고 `Max > Min` |
| `MaxLength` | `string` | 최대 UTF-8 바이트 수. 0이면 256 |

- `(Max - Min) / Precision`은 2³²을 넘을 수 없습니다.
- 양자화한 값은 받는 쪽에서 원래 값과 조금 다릅니다. 예측하는 값이라면 [6장](06-input-and-prediction.md#정밀도와-양자화)을 보세요.

### 누가 값을 바꾸나

- 값은 State Authority(보통 호스트)와 그 오브젝트를 예측하는 클라이언트가 `FixedUpdateNetwork`(또는 `onBeforeSpawned`, `Spawned`)에서 바꿉니다.
- 프록시에서 바꾼 값은 다음 스냅샷에 덮어써집니다. 예측 오브젝트에서 `FixedUpdateNetwork` 밖에서 바꾼 값은 보정 때 사라질 수 있습니다.
- 필드 추가, 삭제, 순서 변경, 타입 변경은 **상태 레이아웃 변경**입니다. 다른 빌드끼리는 같이 플레이할 수 없습니다.

### 크기 제한

- 오브젝트 하나의 전체 상태(모든 behaviour 합)는 900바이트 이하입니다. 넘으면 `WriteState` 오류가 로그로 남고 그 behaviour 상태가 비워집니다.
- 스냅샷 하나는 최대 32개 파트(약 30KB)입니다. 파티 게임의 일반적인 오브젝트 수에서는 닿지 않는 크기입니다.

## 직접 직렬화하기

`WriteState`/`ReadState`를 override하면 원하는 형식으로 상태를 쓸 수 있습니다. `[Networked]` 필드도 같이 쓴다면 base를 먼저 부릅니다.

```csharp
public sealed class Elevator : NetworkBehaviour, IInterpolatedBehaviour
{
    private float _height;   // 0..20m

    public override void FixedUpdateNetwork() =>
        _height = Mathf.PingPong(Runner.Tick.Raw * Runner.DeltaTime, 20f);

    public override void WriteState(BitWriter writer)
    {
        base.WriteState(writer);
        writer.WriteQuantizedFloat(_height, 0f, 20f, 0.01f);
    }

    public override void ReadState(BitReader reader)
    {
        base.ReadState(reader);
        _height = reader.ReadQuantizedFloat(0f, 20f, 0.01f);
        Apply(_height);
    }

    // 프록시: 두 권위 상태 사이를 보간해서 보여줍니다. 네트워크 상태 필드는 바꾸지 않습니다.
    public void Interpolate(BitReader from, BitReader to, float alpha)
    {
        float a = from.ReadQuantizedFloat(0f, 20f, 0.01f);
        float b = to.ReadQuantizedFloat(0f, 20f, 0.01f);
        transform.localPosition = new Vector3(0f, Mathf.Lerp(a, b, alpha), 0f);
    }

    public override void Render()
    {
        if (Object.IsSimulated) Apply(_height);
    }

    private void Apply(float height) => transform.localPosition = new Vector3(0f, height, 0f);
}
```

규칙:

- **같은 상태는 항상 같은 바이트로 써야 합니다.** 호스트가 바뀐 오브젝트를 찾을 때와 클라이언트가 예측을 판정할 때 바이트를 비교합니다.
- `ReadState`는 세 경우에 호출됩니다: 프록시가 스냅샷을 받을 때, 예측 보정으로 되돌릴 때, 권한이 바뀔 때.
- reader는 호출 안에서만 유효합니다. 보관하지 마세요.
- 읽는 쪽이 쓰는 쪽과 다르게 읽어도(덜 읽거나 더 읽어도) 다른 behaviour에는 영향이 없습니다. behaviour마다 길이가 붙어 있습니다. 대신 이 behaviour의 오류가 오브젝트당 한 번 로그로 남습니다.
- `IInterpolatedBehaviour`는 클라이언트에서 시뮬레이션하지 않는 오브젝트(프록시)에만 매 프레임 호출됩니다.

`BitWriter`/`BitReader`의 메서드는 [API 레퍼런스](api-reference.md#bitwriter--bitreader)에 있습니다.

## RPC

RPC는 1회성 이벤트를 보냅니다. **선언한 메서드가 받는 쪽 핸들러**이고, 호출은 생성된 `Rpc<이름>(...)`으로 합니다.

```csharp
public sealed partial class Player : NetworkBehaviour
{
    // 자기 캐릭터(Input Authority)만 보낼 수 있고, 모두가 실행합니다.
    [Rpc(RpcSources.InputAuthority, RpcTargets.All, Channel = RpcChannel.Unreliable)]
    private void Emote(byte kind, RpcInfo info)
    {
        ShowEmote(kind, info.Source);
    }

    // 클라이언트가 호스트에게 요청하고, 호스트가 검증해서 상태를 바꿉니다.
    [Rpc(RpcSources.InputAuthority, RpcTargets.StateAuthority)]
    private void RequestColor(byte color, RpcInfo info)
    {
        if (color < 8) ColorIndex = color;   // 호스트에서 인자를 검증하세요.
    }

    [Networked] private byte _colorIndex;

    // UI 버튼이나 입력 처리 코드에서 부릅니다.
    public void OnEmoteButton()
    {
        if (HasInputAuthority) RpcEmote(1);   // 생성된 호출 메서드
    }

    private void ShowEmote(byte kind, PlayerRef from) { /* 화면 효과 */ }
}
```

### 역할: Sources와 Targets

역할은 **그 오브젝트 기준**입니다. 한 플레이어가 여러 역할을 가질 수 있습니다.

| 값 | 뜻 |
|---|---|
| `StateAuthority` | 오브젝트의 State Authority. 호스트 권한 오브젝트면 현재 호스트 |
| `InputAuthority` | 오브젝트의 Input Authority |
| `Proxies` | 둘 다 아닌 플레이어 |
| `All` | 셋 모두 |

- `Sources`: 호출할 수 있는 역할. 호출한 피어의 역할이 없으면 보내지 않고 경고(`is not allowed to call it`)를 남깁니다.
- `Targets`: 실행할 역할.
- `[Rpc]`만 쓰면 `Sources = All`, `Targets = All`입니다.

### 속성

| 속성 | 기본값 | 뜻 |
|---|---|---|
| `Channel` | `Reliable` | `Reliable`(순서 보장) 또는 `Unreliable`(손실 가능, 잦은 효과용) |
| `InvokeLocal` | true | 호출한 피어가 Targets에 포함되면 네트워크를 거치지 않고 바로 실행 |

### 전달 규칙

- 모든 RPC는 **호스트를 거칩니다.** 클라이언트는 호스트에게 보내고, 호스트가 대상 클라이언트에게 전달합니다.
- 호스트는 클라이언트가 보낸 권한 주장을 믿지 않습니다. **자기 쪽 선언**으로 발신자 역할을 다시 확인하고, `RpcInfo.Source`도 호스트가 채웁니다.
- 호스트는 발신자에게 되돌려 보내지 않습니다. `InvokeLocal = false`면 호출한 피어는 대상이어도 실행하지 않습니다.
- 클라이언트는 호스트가 보낸 RPC만 실행합니다. 대상 오브젝트가 아직 스폰되지 않았으면(스냅샷보다 RPC가 먼저 도착) 최대 2초, 128개까지 보관했다가 스폰된 뒤 실행합니다. 그래서 호스트는 `Spawn` 직후에 RPC를 불러도 됩니다.
- 예측 보정(재시뮬레이션) 중의 호출은 무시합니다. 순방향 Tick에서 이미 보냈기 때문입니다.
- 스폰되지 않은 오브젝트에서 호출하면 경고를 남기고 무시합니다.
- **늦게 참가한 플레이어와 마이그레이션 중인 피어는 지난 RPC를 받지 못합니다.** 남아야 하는 결과는 `[Networked]` 상태로 두세요.

### `RpcInfo`

핸들러의 **마지막 인자**로 받을 수 있습니다(호출 메서드에는 나오지 않음).

| 필드 | 뜻 |
|---|---|
| `Source` | 호출한 플레이어 |
| `Tick` | 호출한 쪽의 Tick |
| `IsInvokeLocal` | 네트워크를 거치지 않고 호출한 피어에서 실행됨 |

### 제한

- 인자는 합쳐서 900바이트 이하입니다. 문자열 인자는 기본 256바이트까지입니다(RPC 인자에는 `MaxLength` 옵션이 없음).
- 핸들러는 `void`, 인스턴스 메서드, 제네릭 아님, `ref`/`out`/`in`/`params` 인자 없음이어야 합니다.
- 핸들러 이름은 `Rpc`로 시작할 수 없고, 오버로드할 수 없습니다.
- RPC 수나 빈도 제한은 없습니다. 매 프레임 보내는 데이터는 상태로 보내세요.
- RPC ID는 `"네임스페이스.타입.메서드"`의 해시입니다. 타입이나 메서드 이름을 바꾸면 다른 빌드와 호환되지 않습니다.
- 통계: `runner.Session.Rpcs`(`Sent`, `Received`, `Forwarded`, `Invoked`, `Denied`, `Dropped`, `Buffered`).

### 자주 쓰는 형태

| 용도 | 선언 |
|---|---|
| 클라이언트 요청 → 호스트가 처리 | `[Rpc(RpcSources.InputAuthority, RpcTargets.StateAuthority)]` |
| 호스트 알림 → 모두 | `[Rpc(RpcSources.StateAuthority, RpcTargets.All)]` |
| 자기 캐릭터의 1회성 효과 → 모두 | `[Rpc(RpcSources.InputAuthority, RpcTargets.All, Channel = RpcChannel.Unreliable)]` |
| 호스트 → 조종하는 플레이어에게만 | `[Rpc(RpcSources.StateAuthority, RpcTargets.InputAuthority)]` |
| 누구나 → 모두 (채팅 등) | `[Rpc(RpcSources.All, RpcTargets.All)]` — 아무나 부를 수 있으니 호스트에서 인자를 검증하세요 |

## 상태와 RPC 중 무엇을 쓸까

| 상황 | 쓸 것 |
|---|---|
| 지금 값이 중요함(점수, 체력, 색, 소유자) | `[Networked]` 상태 |
| 늦게 들어온 사람도 알아야 함 | 상태 |
| 매 Tick 바뀜(위치, 속도) | 상태(`NetworkTransform` 등) |
| 한 번 보여주면 끝(이모트, 소리, 알림) | RPC (손실돼도 되면 `Unreliable`) |
| 클라이언트가 호스트에게 부탁함(아이템 사용, 준비 완료) | RPC → 호스트가 상태를 바꿈 |
| 애니메이션 트리거, 파티클 재생 | `NetworkAnimator`, `NetworkParticleSystem` ([7장](07-components.md)): 상태 안의 카운터로 보내서 손실과 늦은 참가에 강함 |

## Source Generator 진단

컴파일할 때 생성기가 내는 오류와 경고입니다.

| ID | 심각도 | 메시지 요약 | 고치는 법 |
|---|---|---|---|
| P2PN001 | 오류 | `'X' must be declared partial` | 클래스와 바깥 타입에 `partial`을 붙입니다. |
| P2PN002 | 오류 | `does not derive from P2PNet.NetworkBehaviour` | `[Networked]`/`[Rpc]`는 `NetworkBehaviour` 파생 클래스에서만 씁니다. |
| P2PN003 | 오류 | `cannot be sent over the network` | 지원 타입을 쓰거나 `INetworkStruct` struct로 감쌉니다. 배열은 지원하지 않습니다. |
| P2PN004 | 오류 | `[Networked] options ... are invalid` | `Min/Max/Precision`은 float/Vector3에만, `Precision > 0`, `Max > Min`, `MaxLength`는 string에만 씁니다. |
| P2PN005 | 오류 | `must be an instance field` | static, readonly, const 필드와 setter 없는 프로퍼티에는 쓸 수 없습니다. |
| P2PN006 | 오류 | `RPC 'X' is invalid: ...` | void, 인스턴스, 비제네릭, `ref/out/in/params` 없음, `RpcInfo`는 마지막 인자. |
| P2PN007 | 오류 | `RPC 'X': ...` | 이름이 `Rpc`로 시작함, 오버로드, 이미 `RpcX` 멤버가 있음. 이름을 바꿉니다. |
| P2PN008 | 경고 | `no property is generated` | 같은 이름의 멤버가 있거나 클래스 이름과 같아서 프로퍼티만 생략했습니다. 필드를 직접 쓰거나 이름을 바꿉니다. |

생성기가 동작하지 않는 것처럼 보이면(`RpcXxx`가 없다는 오류 등) [12장](12-troubleshooting.md#컴파일과-코드-생성)을 보세요.
