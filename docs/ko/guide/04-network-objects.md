# 4. 네트워크 오브젝트

[English](../../guide/04-network-objects.md)

## NetworkObject

`NetworkObject`는 네트워크로 복제되는 GameObject의 루트 컴포넌트입니다.

- 프리팹(또는 씬에 배치한 오브젝트)의 **루트**에 하나만 붙입니다. 중첩 `NetworkObject`는 지원하지 않습니다.
- 같은 GameObject와 자식에 있는 `NetworkBehaviour`들이 이 오브젝트의 상태를 이룹니다. **계층 순서가 상태 레이아웃**이므로 모든 피어가 같은 프리팹(같은 빌드)을 써야 합니다.
- behaviour 목록은 처음 쓸 때 모읍니다. 스폰한 뒤에는 `NetworkBehaviour`를 추가하거나 제거하지 마세요. 비활성 behaviour도 목록에는 들어갑니다(상태는 계속 직렬화하고, `FixedUpdateNetwork`/`Render`만 받지 않음).
- `NetworkBehaviour`는 256개까지 RPC를 받을 수 있습니다(그 이상은 오류 로그).

인스펙터 설정:

| 항목 | 기본값 | 뜻 |
|---|---|---|
| Prediction Mode | Auto | 클라이언트에서 예측할지 보간할지 ([아래](#predictionmode)) |
| Persist Across Scenes | false | 네트워크 씬을 바꿔도 남음(스폰한 오브젝트만) ([8장](08-scenes.md)) |

런타임 프로퍼티:

| 프로퍼티 | 뜻 |
|---|---|
| `Id` | `NetworkId`. 호스트가 1부터 할당. 스폰 전에는 `NetworkId.None` |
| `IsSpawned` | 네트워크에 등록됨 |
| `Runner` | 소유한 `NetworkManager`. 스폰 전에는 null |
| `PrefabId` | 스폰에 쓴 프리팹 ID |
| `InputAuthority`, `StateAuthority` | 권한 플레이어. `StateAuthority`가 `None`이면 현재 호스트 |
| `HasStateAuthority`, `HasInputAuthority`, `IsProxy` | 이 피어의 역할 |
| `IsPredicted` | 클라이언트가 예측 시뮬레이션함 |
| `IsSimulated` | 이 피어가 `FixedUpdateNetwork`를 돌림(State Authority 또는 예측) |
| `StateTick` | 마지막으로 받은 권위 상태의 Tick (클라이언트) |
| `Flags` | 스폰할 때 준 `ObjectFlags` |
| `IsSceneObject` | 씬에 배치된 오브젝트 |
| `Behaviours` | 이 오브젝트의 `NetworkBehaviour` 목록(계층 순) |

## 프리팹 등록

클라이언트는 스냅샷에 나온 **프리팹 ID**를 보고 같은 프리팹을 Instantiate합니다. 그래서 모든 피어가 같은 ID로 같은 프리팹을 알고 있어야 합니다. 방법은 두 가지입니다.

### 프리팹 테이블 (권장)

1. **P2PNet → Create Config Assets**로 테이블을 만들고 설정에 연결합니다.
2. 루트에 `NetworkObject`가 있는 프리팹을 프로젝트에 저장하면 자동으로 테이블에 들어갑니다. 프리팹을 추가/삭제/이동할 때마다 다시 굽습니다.
3. 세션을 시작할 때 설정의 `PrefabTable`이 `runner.Prefabs`에 추가됩니다.

- ID는 프리팹 에셋 GUID의 해시(FNV-1a 32비트, 최상위 비트 1)입니다. 같은 빌드면 모든 피어에서 같습니다. 프리팹 이름을 바꾸거나 폴더를 옮겨도 GUID가 같으면 ID도 같습니다.
- 두 프리팹의 해시가 겹치면 베이커가 오류를 내고 뒤쪽 프리팹을 뺍니다. 그 프리팹을 복제해서 새 GUID를 받으세요.
- 테이블의 `AutoCollect`를 끄면 목록을 직접 관리합니다. ID는 여전히 GUID로 계산합니다.
- 수동으로 다시 구우려면 **P2PNet → Rebake Prefab Tables**를 실행합니다.

### 코드로 등록

```csharp
runner.Prefabs.Register(playerTemplate, 1);   // id: 1..0x3FFFFFFF
```

- 비활성 템플릿 GameObject도 됩니다. 스폰된 인스턴스는 활성화됩니다. 샘플 Party Demo가 이 방식입니다.
- 모든 피어가 세션을 시작하기 전에 같은 ID로 등록해야 합니다.
- `Unregister(id)`, `Clear()`, `TryGetId(prefab, out id)`, `TryGetPrefab(id, out prefab)`도 있습니다.

모르는 프리팹 ID를 받은 클라이언트는 `unknown prefab id` 오류를 남기고 GameObject 없이 상태만 보관합니다.

## 스폰

호스트만 스폰할 수 있습니다.

```csharp
var obj = runner.Spawn(
    prefab,                                   // 등록된 프리팹의 NetworkObject
    new Vector3(0f, 1f, 0f), Quaternion.identity,
    inputAuthority: player,                   // 입력을 줄 플레이어 (없으면 생략)
    flags: ObjectFlags.DestroyWhenInputAuthorityLeaves,
    onBeforeSpawned: (r, o) => o.GetComponent<Player>().Team = team);   // 첫 스냅샷에 들어갈 초기 상태
```

- `Spawn(prefab, inputAuthority, flags, onBeforeSpawned)` 오버로드는 프리팹의 위치/회전을 씁니다.
- 위치/회전 인자는 **호스트 인스턴스에만** 적용됩니다. 클라이언트에 전달하려면 `NetworkTransform`이 있어야 합니다.
- `onBeforeSpawned`는 등록 전에 호출됩니다. 여기서 채운 `[Networked]` 값은 첫 스냅샷에 실려서 클라이언트의 `Spawned()` 시점에 이미 적용되어 있습니다.
- 호스트에서는 `Spawn`이 돌아오기 전에 `Spawned()`가 호출됩니다.
- 클라이언트에서는 다음 스냅샷이 도착하면 같은 프리팹을 Instantiate하고, 첫 권위 상태를 적용한 뒤 `Spawned()`를 부릅니다.
- 스폰된 인스턴스 이름은 `프리팹이름 #NetworkId`입니다(디버깅용).
- 오류: 세션이 없으면 `InvalidOperationException("the session is not running")`, 클라이언트면 `"only the host can spawn network objects"`, 등록되지 않은 프리팹이면 `ArgumentException`입니다.

조회:

- `runner.SpawnedObjects`: 스폰된 오브젝트(NetworkId 순).
- `runner.TryGetObject(id, out obj)`: ID로 찾기.

## 제거

```csharp
runner.Despawn(obj);   // 호스트만
```

- 모든 피어에서 `Despawned(runner)`가 호출된 뒤 GameObject가 Destroy됩니다.
- 호스트에서 스폰된 오브젝트를 `Destroy`하면 네트워크에서도 제거됩니다.
- 클라이언트에서 `Destroy`하면 경고만 남고 상태는 GameObject 없이 보관됩니다. 클라이언트는 제거 권한이 없습니다. 제거가 필요하면 호스트에게 RPC로 요청하세요.
- `Shutdown()`하면 스폰된 오브젝트는 모두 제거됩니다. 씬에 배치된 오브젝트는 씬에 남습니다.

## ObjectFlags

| 플래그 | 뜻 |
|---|---|
| `None` | 기본 |
| `DestroyWhenInputAuthorityLeaves` | Input Authority 플레이어가 룸을 떠나면 호스트가 제거합니다. 플레이어 캐릭터에 씁니다. |
| `DestroyWhenStateAuthorityLeaves` | State Authority 클라이언트가 떠나면 호스트가 제거합니다. 없으면 호스트가 권한을 넘겨받습니다. |

플래그가 없으면, 떠난 플레이어의 권한만 지워지고 오브젝트는 호스트 권한으로 남습니다.

## 권한 바꾸기

### 호스트가 정하기

```csharp
// ball: 스폰된 NetworkObject
runner.SetAuthority(ball, inputAuthority: player);                          // 입력만 넘김 (상태는 호스트)
runner.SetAuthority(ball, inputAuthority: player, stateAuthority: player);  // 상태도 클라이언트에게
runner.SetAuthority(ball, PlayerRef.None);                                  // 모두 회수
```

### 클라이언트가 요청하기

```csharp
ball.RequestStateAuthority();   // 클라이언트: 달라고 요청 (behaviour 안에서는 Object.RequestStateAuthority())
ball.ReleaseStateAuthority();   // 클라이언트: 돌려줌
```

- 기본 승인 규칙: 호스트 권한 오브젝트이고, 요청자가 그 오브젝트의 Input Authority일 때만 승인합니다. Input Authority가 없는 오브젝트(적, 보스, 문, 스위치 같은 공유 오브젝트)는 기본으로 거부됩니다.
- 거부된 클라이언트가 보내는 상태 패킷(`ClientObjectState`)은 호스트가 무시합니다.
- Input Authority가 없는 오브젝트를 클라이언트가 가져가게 하려면 호스트에서 세션이 시작된 뒤 필터로 명시적으로 허용합니다. 필터는 호스트 권한 오브젝트(또는 이미 요청자가 가진 오브젝트)에만 적용됩니다. 승인한 오브젝트의 상태는 그 클라이언트가 마음대로 쓸 수 있으므로, 필요한 오브젝트만 좁게 허용하세요.

```csharp
public override void OnSessionStarted(NetworkManager runner)
{
    if (!runner.IsHost) return;
    runner.Session.AuthorityRequestFilter = (player, entry) =>
        entry.Meta.PrefabId == BallPrefabId && entry.Meta.InputAuthority.IsNone;   // 아무도 조종하지 않는 공만 가져갈 수 있음
}
```

- 호스트에서 `RequestStateAuthority()`를 부르면 클라이언트에게 준 State Authority를 회수합니다.
- 승인/거부 수는 `runner.Session.Prediction.AuthorityRequestsApproved`/`Denied`로 볼 수 있습니다.

### 클라이언트가 State Authority를 가진 오브젝트

- 그 클라이언트가 `FixedUpdateNetwork`를 돌리고, Tick마다 상태를 호스트에 보냅니다. 호스트가 적용해서 다른 클라이언트에게 스냅샷으로 전달합니다.
- 호스트 화면에서는 이 오브젝트를 보간하지 않고 받은 최신 값으로 보여줍니다(알려진 한계).
- 호스트는 그 클라이언트의 값을 검증하지 않습니다. 치팅이 문제되는 오브젝트에는 쓰지 마세요.
- 소유한 클라이언트가 떠나면 `DestroyWhenStateAuthorityLeaves` 플래그에 따라 제거되거나 호스트가 이어받습니다.

### 권한이 바뀌면

- 모든 behaviour가 `AuthorityChanged()`를 받습니다. 호스트 마이그레이션으로 이 피어의 역할이 바뀌어도 받습니다.
- 예측 여부(`IsPredicted`)를 다시 계산합니다.
- 권한을 방금 잃은 오브젝트에는 다음 스냅샷의 권위 상태가 바로 적용됩니다.

## PredictionMode

| 값 | 클라이언트 동작 |
|---|---|
| `Auto` (기본) | 로컬 플레이어가 Input Authority면 예측, 아니면 보간 |
| `Interpolated` | 항상 보간. 입력을 주는 오브젝트여도 입력 지연(RTT만큼)이 생기지만 보정이 없음 |
| `Predicted` | 항상 예측. 남의 오브젝트도 로컬에서 시뮬레이션하고 권위 상태로 보정. 공처럼 자기 캐릭터와 자주 부딪히는 물체에 씀 |

- 호스트는 모드와 관계없이 예측하지 않습니다(자신이 권위).
- 런타임에 `obj.PredictionMode = ...`로 바꿔도 됩니다.
- `Predicted`로 남의 오브젝트를 예측할 때는 그 플레이어의 입력을 모릅니다. 클라이언트는 자기 입력만 읽을 수 있어서, `GetInput`이 false를 돌려줍니다. 입력 없이도 굴러가는 물체(공, 투사체)에 쓰세요.

## 씬 오브젝트

씬에 직접 배치한 `NetworkObject`도 네트워크 오브젝트가 됩니다. 프리팹 테이블에 없어도 됩니다.

- 호스트는 세션을 시작할 때(그리고 네트워크 씬을 로드할 때마다) 씬의 `NetworkObject`를 계층 순서대로 스폰합니다.
- 클라이언트는 새로 만들지 않고 자기 씬에 있는 같은 순서의 오브젝트에 연결합니다.
- State Authority는 호스트, Input Authority는 없음, 플래그 없음으로 시작합니다. 필요하면 `SetAuthority`로 바꿉니다.
- 세션이 끝나도 씬에 남습니다.
- 자세한 규칙은 [8장](08-scenes.md#씬-오브젝트)에 있습니다.

## 수명 주기 요약

호스트:

1. `Spawn` → Instantiate(비활성 템플릿이면 활성화) → `onBeforeSpawned`
2. 등록 → 모든 behaviour의 `Spawned()`
3. Tick마다 `FixedUpdateNetwork`, 프레임마다 `Render`
4. `Despawn`(또는 `Destroy`, 플래그에 따른 정리, `Shutdown`) → `Despawned(runner)` → Destroy

클라이언트:

1. 스냅샷에 새 오브젝트 → 같은 프리팹 Instantiate → 첫 상태 `ReadState` → `Spawned()`
2. 보간 오브젝트: 프레임마다 `Interpolate` → `Render`. 예측 오브젝트: Tick마다 `FixedUpdateNetwork`(+보정 때 재실행), 프레임마다 `Render`
3. 스냅샷에서 사라짐 → `Despawned(runner)` → Destroy
