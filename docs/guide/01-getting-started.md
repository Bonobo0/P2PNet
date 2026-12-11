# 1. Getting started

[한국어](../ko/guide/01-getting-started.md)

In this chapter you start the server locally, install the package in a new Unity project, and build a scene where two players move characters in the same room.

## Requirements

| Item | Version / condition |
|---|---|
| Unity | 6000.0 or later (developed on 6000.3.28f1, also verified on 6000.6.0f1) |
| Running the server | .NET SDK 10 or Docker |
| Package dependencies | LiteNetLib 2.1.4 (OpenUPM), built-in modules Animation, Audio, Particle System, Physics, UnityWebRequest. Facepunch.Steamworks DLLs (optional, copied into the project) if you use Steam mode |
| Platform | Any platform that can open UDP sockets |

- The verified platforms are the macOS editor and Windows, macOS and Linux player builds (Mono, IL2CPP). There are no plans to support mobile.
- WebGL cannot be used because browsers cannot open UDP sockets.
- This chapter covers the default mode that uses the P2PNet server (Server mode). Running on Steam lobbies and Steam Datagram Relay without a server is covered in [chapter 13, Steam mode](13-steam.md). Game code is the same in both modes.

## 1. Start the server

Run this from the repository root.

```bash
dotnet run --project server/src/P2PNet.Server
```

- REST uses `http://localhost:8080` and UDP uses port `9050`.
- Because this is the Development environment, it accepts the app key `dev-app-key` and generates a temporary JWT signing key on every run.
- Check: `curl http://localhost:8080/healthz` → `{"status":"ok","protocol":1}`

Running it in Docker and the operational settings are in [chapter 11, Server operations](11-server-operations.md).

## 2. Install the package

Add the OpenUPM registry (for LiteNetLib) and the package to `Packages/manifest.json`.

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

- If you have the repository checked out locally, you can reference it as `"com.bonobo.p2pnet": "file:/absolute/path/unity/Packages/com.bonobo.p2pnet"`.
- To keep the source out of the game project, use the binary (DLL) package: run `scripts/pack-unity-dll.sh --install <game project>` in the repository. The P2PNet DLLs are then auto-referenced by every assembly, so do not add P2PNet references to your asmdefs (an asmdef with `overrideReferences` on lists `P2PNet.Protocol.dll`, `P2PNet.Core.dll` and `P2PNet.Unity.dll` in `precompiledReferences`; do not list `P2PNet.Steam.dll`). See [Release in the developer documentation](../dev/06-release.md#binary-dll-package) for details.
- Assemblies: `P2PNet.Protocol`, `P2PNet.Core`, `P2PNet.Unity` (all autoReferenced). Nothing needs to be done for `Assembly-CSharp`. If you use your own asmdef, reference all three assemblies. `PlayerRef` and `BitWriter` are in Protocol; `CreateRoomOptions` and `LobbyException` are in Core.
- The `[Networked]`/`[Rpc]` code generator is applied automatically to assemblies that reference `P2PNet.Unity` (asmdefs and Assembly-CSharp).

## 3. Create the config assets

Run the menu **P2PNet → Create Config Assets**.

- `Assets/P2PNet/Resources/NetworkConfig.asset`: the configuration NetworkManager loads automatically. The defaults are `ServerUrl = http://127.0.0.1:8080` and `AppKey = dev-app-key`, so it connects to a local server as is.
- `Assets/P2PNet/NetworkPrefabTable.asset`: the list of network prefabs. It is linked to `PrefabTable` in the config.
- Every field is described in [chapter 10, Configuration reference](10-configuration.md).

## 4. Build the first scene

What you will build:

- A `NetworkManager` GameObject: it runs the session. The game rules script (`MyGame`) goes on it too.
- A `Player` prefab: the host spawns one for each player who joins. Your own character takes input and moves with prediction; other players' characters are shown with interpolation.

### Input

Input is a small struct sent every tick. It must be 128 bytes or less.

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

### Player

```csharp
using P2PNet;
using UnityEngine;

[RequireComponent(typeof(NetworkTransform))]
public sealed partial class Player : NetworkBehaviour   // must be partial to use [Networked]/[Rpc].
{
    public const float Speed = 6f;

    [Networked] private byte _colorIndex;                // → a ColorIndex property and serialization code are generated.

    public override void Spawned()
    {
        if (HasStateAuthority) ColorIndex = (byte)(Object.InputAuthority.RawValue % 8);
    }

    // Runs every tick on the host (authority) and on the client predicting its own character.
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

Creating the prefab:

1. Create **3D Object → Capsule** in the Hierarchy.
2. Add `NetworkObject`, `NetworkTransform` and `Player`. `NetworkObject` must be on the prefab root.
3. Drag it into the Project window to save it as a prefab, and delete it from the scene.
4. It is registered in the prefab table automatically. Select `NetworkPrefabTable.asset` and check that it is in the list. If it is not, run **P2PNet → Rebake Prefab Tables**.

### Game rules and a simple UI

```csharp
using System;
using P2PNet;
using UnityEngine;
using UnityEngine.InputSystem;   // if you only use the legacy Input Manager, switch to Input.GetAxisRaw.

// When placed on the same GameObject as NetworkManager, callbacks are registered automatically.
public sealed class MyGame : NetworkCallbacks
{
    [SerializeField] private NetworkObject _playerPrefab;

    private NetworkManager _runner;
    private string _code = "";
    private string _status = "";

    private void Awake() => _runner = GetComponent<NetworkManager>();

    // Host: spawn a character for each player who joins (including itself). Every peer receives this callback.
    public override void OnPlayerJoined(NetworkManager runner, PlayerRef player)
    {
        if (!runner.IsHost) return;
        var position = new Vector3(player.RawValue * 2f, 1f, 0f);
        runner.Spawn(_playerPrefab, position, Quaternion.identity, player, ObjectFlags.DestroyWhenInputAuthorityLeaves);
    }

    // The local player's input for this tick.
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
            _status = ex.Message;   // LobbyException / NetworkConnectException (chapter 3)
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

Scene setup:

1. Create an empty GameObject `NetworkManager` and add `NetworkManager` and `MyGame`.
2. Assign the prefab you created above to `Player Prefab` on `MyGame`.
3. Place a floor (Plane) and a camera.

- If NetworkManager's `Config` is left empty, it loads `Resources/NetworkConfig`.
- During a session `Physics.simulationMode` is switched to `Script` and physics runs once per tick. It returns to the original value when the session ends ([chapter 7](07-components.md#physics-simulation)).

## 5. Test with two players

There are several ways to run a second player on the same PC. In all of them the two players use different guest accounts.

| Method | Steps | Notes |
|---|---|---|
| Build + editor | Run the build and create a room, then join by code in the editor | The editor stores a separate device ID per project path. |
| Two copies of the same build | Run the build twice (macOS: `open -n Build/Game.app`) | From the second instance on, a per-instance device ID is used automatically. |
| Cloned project | A cloned editor such as Multiplayer Play Mode or ParrelSync | The project path differs, so the account differs. |
| CLI peer | `dotnet run --project dotnet/P2PNet.Cli -- join <CODE> --bot` | For checking the lobby and connectivity. It cannot interpret game object state. |

What to check:

- The room code appears on the side that created the room, and the joining side's character is visible on both.
- Each player can move their own character with WASD, and the movement is visible on the other screen.
- When the joining side presses Leave, its character disappears (`DestroyWhenInputAuthorityLeaves`).
- When the host presses Leave, the remaining player becomes the new host and the game continues ([chapter 9](09-host-migration.md)).

## 6. Sample: Party Demo

Package Manager → P2PNet → Samples → import **Party Demo**.

- Create one GameObject in an empty scene, add only `PartyDemoBootstrap`, and press Play. It creates the camera, lighting, floor, NetworkManager, and player and box templates in code, and shows an IMGUI lobby.
- Lobby: create room, private room, quick join, join by code, public room list.
- Controls: WASD / arrow keys / left stick to move, E / gamepad South for the emote RPC. Characters can push the boxes.

| File | Contents |
|---|---|
| `PartyDemoBootstrap.cs` | Scene setup, template creation, registering prefab IDs 1 (player) and 2 (box) in code |
| `PartyDemoGame.cs` | Game rules: spawning a character per participant, spawning boxes, input, restoring characters after migration |
| `PartyPlayer.cs` | Kinematic Rigidbody movement, `[Networked]` color, `[Rpc]` emote |
| `PartyInput.cs` | 2-byte input struct |
| `PartyDemoLobbyUI.cs` | IMGUI lobby, showing the session shutdown reason |

## Next steps

- Read [chapter 2, Core concepts](02-concepts.md) first to understand authority, prediction and the frame loop. The other chapters assume these concepts.
- To build out your character, see [chapter 5, State and RPCs](05-state-and-rpc.md), [chapter 6, Input and prediction](06-input-and-prediction.md) and [chapter 7, Built-in components](07-components.md).
