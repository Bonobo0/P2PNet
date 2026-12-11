# 1. 시작하기

[English](../../guide/01-getting-started.md)

이 장에서는 로컬에서 서버를 띄우고, 새 Unity 프로젝트에 패키지를 설치하고, 두 플레이어가 같은 룸에서 캐릭터를 움직이는 씬을 만듭니다.

## 요구 사항

| 항목 | 버전 / 조건 |
|---|---|
| Unity | 6000.0 이상 (개발은 6000.3.28f1, 6000.6.0f1에서도 검증) |
| 서버 실행 | .NET SDK 10 또는 Docker |
| 패키지 의존성 | LiteNetLib 2.1.4 (OpenUPM), 내장 모듈 Animation, Audio, Particle System, Physics, UnityWebRequest. Steam 모드를 쓰면 Facepunch.Steamworks DLL(선택, 프로젝트에 직접 복사) |
| 플랫폼 | UDP 소켓을 열 수 있는 플랫폼 |

- 검증한 플랫폼은 macOS 에디터와 Windows, macOS, Linux 플레이어 빌드(Mono, IL2CPP)입니다. 모바일은 지원 계획이 없습니다.
- WebGL은 브라우저가 UDP 소켓을 열 수 없어서 쓸 수 없습니다.
- 이 장은 P2PNet 서버를 쓰는 기본 모드(Server 모드) 기준입니다. 서버 없이 Steam 로비와 Steam Datagram Relay로 돌리는 방법은 [13장 Steam 모드](13-steam.md)에 있습니다. 게임 코드는 두 모드가 같습니다.

## 1. 서버 띄우기

저장소 루트에서 실행합니다.

```bash
dotnet run --project server/src/P2PNet.Server
```

- REST는 `http://localhost:8080`, UDP는 `9050` 포트를 씁니다.
- Development 환경이라 앱 키 `dev-app-key`를 받아 주고, JWT 서명 키는 실행할 때마다 임시로 만듭니다.
- 확인: `curl http://localhost:8080/healthz` → `{"status":"ok","protocol":1}`

Docker로 띄우는 방법과 운영 설정은 [11장 서버 운영](11-server-operations.md)에 있습니다.

## 2. 패키지 설치

`Packages/manifest.json`에 OpenUPM 레지스트리(LiteNetLib용)와 패키지를 추가합니다.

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

- 저장소를 로컬에 받아 두었다면 `"com.bonobo.p2pnet": "file:/절대경로/unity/Packages/com.bonobo.p2pnet"`로 참조해도 됩니다.
- 게임 프로젝트에 소스를 두지 않으려면 바이너리(DLL) 패키지를 씁니다: 저장소에서 `scripts/pack-unity-dll.sh --install <게임 프로젝트>`. 이때 P2PNet DLL은 모든 어셈블리에 자동 참조되므로 asmdef에 P2PNet 참조를 넣지 않습니다(`overrideReferences`를 켠 asmdef는 `precompiledReferences`에 `P2PNet.Protocol.dll`, `P2PNet.Core.dll`, `P2PNet.Unity.dll`. `P2PNet.Steam.dll`은 넣지 않습니다). 자세한 내용은 [개발자 문서의 릴리스](../dev/06-release.md#바이너리dll-패키지)를 보세요.
- 어셈블리: `P2PNet.Protocol`, `P2PNet.Core`, `P2PNet.Unity`(모두 autoReferenced). `Assembly-CSharp`에서는 따로 할 일이 없습니다. 자기 asmdef를 쓰면 세 어셈블리를 모두 참조에 넣으세요. `PlayerRef`, `BitWriter`는 Protocol에, `CreateRoomOptions`, `LobbyException`은 Core에 있습니다.
- `[Networked]`/`[Rpc]` 코드 생성기는 `P2PNet.Unity`를 참조하는 어셈블리(asmdef와 Assembly-CSharp)에 자동으로 적용됩니다.

## 3. 설정 에셋 만들기

메뉴 **P2PNet → Create Config Assets**를 실행합니다.

- `Assets/P2PNet/Resources/NetworkConfig.asset`: NetworkManager가 자동으로 읽는 설정입니다. 기본값은 `ServerUrl = http://127.0.0.1:8080`, `AppKey = dev-app-key`라서 로컬 서버에는 그대로 붙습니다.
- `Assets/P2PNet/NetworkPrefabTable.asset`: 네트워크 프리팹 목록입니다. 설정의 `PrefabTable`에 연결됩니다.
- 모든 항목은 [10장 설정 레퍼런스](10-configuration.md)에 있습니다.

## 4. 첫 씬 만들기

만들 것:

- `NetworkManager` GameObject: 세션을 돌립니다. 여기에 게임 규칙 스크립트(`MyGame`)도 붙입니다.
- `Player` 프리팹: 참가한 플레이어마다 호스트가 하나씩 스폰합니다. 자기 캐릭터는 입력을 받아 예측으로 움직이고, 남의 캐릭터는 보간으로 보입니다.

### 입력

입력은 Tick마다 보내는 작은 struct입니다. 128바이트 이하여야 합니다.

```csharp
using P2PNet;
using UnityEngine;

public struct MoveInput : INetworkInput
{
    public sbyte X, Z;   // -127..127

    public Vector2 Move => new Vector2(X, Z) / 127f;

    public void Write(BitWriter writer)
    {
        writer.WriteByte((byte)X);
        writer.WriteByte((byte)Z);
    }

    public void Read(BitReader reader)
    {
        X = (sbyte)reader.ReadByte();
        Z = (sbyte)reader.ReadByte();
    }
}
```

### 플레이어

```csharp
using P2PNet;
using UnityEngine;

[RequireComponent(typeof(NetworkTransform))]
public sealed partial class Player : NetworkBehaviour   // [Networked]/[Rpc]를 쓰려면 partial이어야 합니다.
{
    public const float Speed = 6f;

    [Networked] private byte _colorIndex;                // → ColorIndex 프로퍼티와 직렬화 코드가 생성됩니다.

    public override void Spawned()
    {
        if (HasStateAuthority) ColorIndex = (byte)(Object.InputAuthority.RawValue % 8);
    }

    // 호스트(권위)와 자기 캐릭터를 예측하는 클라이언트에서 Tick마다 실행됩니다.
    public override void FixedUpdateNetwork()
    {
        if (!GetInput(out MoveInput input)) return;
        var move = input.Move;
        transform.position += new Vector3(move.x, 0f, move.y) * (Speed * Runner.DeltaTime);
    }

    public override void Render()
    {
        GetComponent<Renderer>().material.color = Color.HSVToRGB(ColorIndex / 8f, 0.7f, 0.95f);
    }
}
```

프리팹 만들기:

1. Hierarchy에서 **3D Object → Capsule**을 만듭니다.
2. `NetworkObject`, `NetworkTransform`, `Player`를 붙입니다. `NetworkObject`는 프리팹 루트에 있어야 합니다.
3. Project 창으로 끌어서 프리팹으로 저장하고, 씬에서는 지웁니다.
4. 프리팹 테이블에 자동으로 등록됩니다. `NetworkPrefabTable.asset`을 선택해서 목록에 있는지 확인하세요. 없으면 **P2PNet → Rebake Prefab Tables**를 실행합니다.

### 게임 규칙과 간단한 UI

```csharp
using System;
using P2PNet;
using UnityEngine;
using UnityEngine.InputSystem;   // 기존 Input Manager만 쓰면 Input.GetAxisRaw로 바꾸세요.

// NetworkManager와 같은 GameObject에 붙이면 콜백이 자동으로 등록됩니다.
public sealed class MyGame : NetworkCallbacks
{
    [SerializeField] private NetworkObject _playerPrefab;

    private NetworkManager _runner;
    private string _code = "";
    private string _status = "";

    private void Awake() => _runner = GetComponent<NetworkManager>();

    // 호스트: 참가한 플레이어(자신 포함)마다 캐릭터를 스폰합니다. 모든 피어가 받는 콜백입니다.
    public override void OnPlayerJoined(NetworkManager runner, PlayerRef player)
    {
        if (!runner.IsHost) return;
        var position = new Vector3(player.RawValue * 2f, 1f, 0f);
        runner.Spawn(_playerPrefab, position, Quaternion.identity, player, ObjectFlags.DestroyWhenInputAuthorityLeaves);
    }

    // 로컬 플레이어의 이번 Tick 입력.
    public override void OnInput(NetworkManager runner, NetworkInputSink input)
    {
        var move = Vector2.zero;
        var keyboard = Keyboard.current;
        if (keyboard != null)
        {
            if (keyboard.aKey.isPressed) move.x -= 1f;
            if (keyboard.dKey.isPressed) move.x += 1f;
            if (keyboard.sKey.isPressed) move.y -= 1f;
            if (keyboard.wKey.isPressed) move.y += 1f;
        }
        move = Vector2.ClampMagnitude(move, 1f);
        input.Set(new MoveInput { X = (sbyte)Mathf.RoundToInt(move.x * 127f), Z = (sbyte)Mathf.RoundToInt(move.y * 127f) });
    }

    public override void OnShutdown(NetworkManager runner, ShutdownReason reason) => _status = "session ended: " + reason;

    private async void Run(Func<System.Threading.Tasks.Task> start)
    {
        _status = "connecting...";
        try
        {
            await start();
            _status = "in room " + _runner.Room.Code;
        }
        catch (Exception ex)
        {
            _status = ex.Message;   // LobbyException / NetworkConnectException (3장)
        }
    }

    private void OnGUI()
    {
        GUILayout.BeginArea(new Rect(10, 10, 260, 200), GUI.skin.box);
        if (!_runner.IsRunning && !_runner.IsStarting)
        {
            if (GUILayout.Button("Create room")) Run(() => _runner.CreateRoomAsync());
            _code = GUILayout.TextField(_code, 8).ToUpperInvariant();
            if (GUILayout.Button("Join") && _code.Length > 0) Run(() => _runner.JoinRoomAsync(_code));
        }
        else if (_runner.IsRunning)
        {
            GUILayout.Label("Room code: " + _runner.Room.Code);
            GUILayout.Label((_runner.IsHost ? "Host" : "Client") + ", players " + _runner.Room.PlayerCount);
            if (GUILayout.Button("Leave")) _runner.Shutdown();
        }
        GUILayout.Label(_status);
        GUILayout.EndArea();
    }
}
```

씬 구성:

1. 빈 GameObject `NetworkManager`를 만들고 `NetworkManager`와 `MyGame`을 붙입니다.
2. `MyGame`의 `Player Prefab`에 1단계에서 만든 프리팹을 넣습니다.
3. 바닥(Plane)과 카메라를 적당히 배치합니다.

- NetworkManager의 `Config`를 비워 두면 `Resources/NetworkConfig`를 읽습니다.
- 세션 동안 `Physics.simulationMode`가 `Script`로 바뀌고, 물리는 Tick마다 한 번 돕니다. 끝나면 원래 값으로 돌아옵니다([7장](07-components.md#물리-시뮬레이션)).

## 5. 두 플레이어로 테스트하기

같은 PC에서 두 번째 플레이어를 띄우는 방법은 여러 가지입니다. 어느 방법이든 두 플레이어는 서로 다른 게스트 계정을 씁니다.

| 방법 | 절차 | 비고 |
|---|---|---|
| 빌드 + 에디터 | 빌드를 실행해 룸을 만들고, 에디터에서 코드로 참가 | 에디터는 프로젝트 경로별로 기기 ID를 따로 저장합니다. |
| 같은 빌드 두 개 | 빌드를 두 번 실행 (macOS: `open -n Build/Game.app`) | 두 번째 인스턴스부터 인스턴스별 기기 ID를 자동으로 씁니다. |
| 복제 프로젝트 | Multiplayer Play Mode, ParrelSync 같은 복제 에디터 | 프로젝트 경로가 달라서 계정이 다릅니다. |
| CLI 피어 | `dotnet run --project dotnet/P2PNet.Cli -- join <CODE> --bot` | 로비와 연결 확인용입니다. 게임 오브젝트 상태는 해석하지 못합니다. |

확인할 것:

- 룸을 만든 쪽에 룸 코드가 뜨고, 참가한 쪽의 캐릭터가 양쪽에 보입니다.
- 각자 자기 캐릭터를 WASD로 움직일 수 있고, 상대 화면에도 움직임이 보입니다.
- 참가한 쪽이 Leave를 누르면 그 캐릭터가 사라집니다(`DestroyWhenInputAuthorityLeaves`).
- 호스트가 Leave를 누르면 남은 플레이어가 새 호스트가 되고 게임이 이어집니다([9장](09-host-migration.md)).

## 6. 샘플: Party Demo

Package Manager → P2PNet → Samples → **Party Demo**를 Import합니다.

- 빈 씬에 GameObject 하나를 만들고 `PartyDemoBootstrap`만 붙인 뒤 Play합니다. 카메라, 조명, 바닥, NetworkManager, 플레이어와 상자 템플릿을 코드로 만들고 IMGUI 로비를 띄웁니다.
- 로비: 룸 만들기, 비공개 룸, 빠른 참가, 코드로 참가, 공개 룸 목록.
- 조작: WASD/방향키/왼쪽 스틱으로 이동, E/게임패드 South로 이모트 RPC. 캐릭터로 상자를 밀 수 있습니다.

| 파일 | 내용 |
|---|---|
| `PartyDemoBootstrap.cs` | 씬 구성, 템플릿 생성, 프리팹 ID 1(플레이어)/2(상자)를 코드로 등록 |
| `PartyDemoGame.cs` | 게임 규칙: 참가자마다 캐릭터 스폰, 상자 스폰, 입력, 마이그레이션 뒤 캐릭터 복구 |
| `PartyPlayer.cs` | kinematic Rigidbody 이동, `[Networked]` 색, `[Rpc]` 이모트 |
| `PartyInput.cs` | 2바이트 입력 struct |
| `PartyDemoLobbyUI.cs` | IMGUI 로비, 세션 종료 이유 표시 |

## 다음 단계

- [2장 핵심 개념](02-concepts.md)에서 권한, 예측, 프레임 루프를 먼저 이해하세요. 나머지 장은 이 개념을 전제로 합니다.
- 캐릭터를 더 만들려면 [5장 상태와 RPC](05-state-and-rpc.md), [6장 입력과 예측](06-input-and-prediction.md), [7장 내장 컴포넌트](07-components.md)를 보세요.
