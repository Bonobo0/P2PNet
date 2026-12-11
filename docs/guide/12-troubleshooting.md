# 12. Troubleshooting

[한국어](../ko/guide/12-troubleshooting.md)

Causes and fixes organized by symptom. Turning on logs first with the [debugging tools](#debugging-tools) makes causes easier to find.

## Cannot connect to the server

| Symptom | Cause | Fix |
|---|---|---|
| `network_error` + `Insecure connection not allowed` | An `http://` address was requested through UnityWebRequest. In release builds, non-loopback `http://` addresses use UnityWebRequest even with `Auto`/`HttpClient` | Use `https://` in production. For a development server, keep `HttpBackend` at `Auto` (default) or `HttpClient` in the editor or a Development Build, or allow HTTP in Player Settings |
| `network_error` (other) | The server is down, `ServerUrl` is wrong, a firewall | Open `ServerUrl` + `/healthz` from the device. On a phone or another PC `127.0.0.1` is that device itself, so enter the LAN IP of the server PC |
| `invalid_credentials` (`unknown appKey`) | The client's `AppKey` is not in the server's `Auth:AppKeys` | Make the values match. A Production server has no `dev-app-key` |
| `rate_limited` (429) | More than 10 logins in 10 seconds from one IP, more than 30 room requests in 10 seconds from one account, more than 20 room joins in 60 seconds from one IP, or the room is locked after 5 consecutive wrong room passwords | Try again shortly (`Retry-After`). On a development server, raise `RateLimits:*` |
| The server does not start | Missing signing key, short key, proxy configuration error, port in use | [Chapter 11](11-server-operations.md#startup-failures) |

## Room join failures

| Symptom | Cause | Fix |
|---|---|---|
| When a second instance on the same PC joins, the room closes (`RoomClosed`) or the host is disconnected with `Replaced` | Both instances use the same device ID (the same account) | The current version uses a different ID per instance automatically. Rebuild if the build is old. If you manage it yourself, set a different `runner.DeviceId` per instance |
| `timed out while joining the room (state: WaitingForRoom)` | The server's UDP port cannot be reached | Check that UDP 9050 is open and that `udp.host`/`udp.port` in the join response are reachable from outside. Set `Udp__PublicHost` on the server |
| `timed out ... (state: Linking)` or `(state: Handshaking)` | The game link to the host could not be established, or the host is not responding | Check that the host is not frozen (stopped in the background → `RunInBackground`) and whether the relay path works with `ForceRelay` |
| `InvalidTicket` | Did not enter over UDP within 30 seconds of the REST join, or the same account obtained a new ticket elsewhere | Join again |
| `ProtocolMismatch` | The client and server versions differ | Use the same version |
| `room_full` although slots appear free | Join reservations (30 seconds after a ticket is issued) also hold slots | Try again shortly |
| `too_many_rooms` | One account created more than 3 rooms nobody entered (for example by repeatedly creating and failing to connect) | They are cleaned up automatically after 60 seconds. Fix the cause of the connection failure first |
| `too_many_rooms` (join/create) | One account is already in, or has reservations for, 3 rooms (`Rooms:MaxRoomsPerAccount`) | Leave the rooms you do not use. Dropped connections are cleaned up after the UDP timeout |
| `room_not_found` | The code is wrong or the room has already closed (the last member left) | Check the code |

## Steam mode

| Symptom | Cause | Fix |
|---|---|---|
| `steam_unavailable`, message contains "needs a Steam platform" | The Facepunch.Steamworks DLLs are missing or the adapter (`P2PNet.Steam`) is not compiled | Copy the Facepunch.Steamworks `Unity` folder into `Assets/Plugins`. Check that `P2PNET_FACEPUNCH` is in Scripting Define Symbols (Standalone) and that the console shows no compile errors in `P2PNet.Steam` |
| `steam_unavailable`, "Steam is not running" / `Steam could not be initialized` in the console | The Steam client is not running, not logged in, or there is no App ID | Start Steam and log in. Set `NetworkConfig.SteamAppId`, or put `steam_appid.txt` in the project root (next to the executable for a build) |
| Joining by code gives `room_not_found` | The lobby type is `FriendsOnly`/`Private`, the `AppKey` differs, the protocol version differs, the room is closed/full | Joining by code only works for `Public`/`Invisible` lobbies. Match the `AppKey` and P2PNet version of both builds |
| Joining fails with `wrong_password` from an invite or the friends list | The room has a password and the join had none (`SteamAutoJoinInvites` joins without one) | Turn off `SteamAutoJoinInvites` and call `JoinSteamLobbyAsync(lobbyId, password)` from `SteamJoinRequested` |
| `friends_only` / `invite_only` | The room is `FriendsOnly`/`Private` and you are not a Steam friend of the host or a member | Become friends with someone in the room, or ask the host to change the type with `SetSteamLobbyType` |
| Steam mode players on 0.2.x and 0.3 cannot play together | The game data format changed with the Facepunch.Steamworks adapter | Use builds of the same P2PNet version |
| Two instances on the same PC cannot join each other | Same Steam account | Test with two accounts and two PCs |
| The invite dialog does not appear | The editor, or the overlay is disabled | Check in a build. Enable the in-game overlay in Steam settings |
| Accepting an invite does not join | No `NetworkManager` with `Mode = Steam` in the scene, or `SteamAutoJoinInvites` is off | Keep a `NetworkManager` in the lobby scene too. If it is off, call `JoinSteamLobbyAsync` from `SteamJoinRequested` |
| After the host quits, the game freezes for a while and then continues | Steam has to remove the disconnected host from the lobby before ownership is handed over | This is normal. Beyond `SteamHostTimeoutSeconds` the session ends |

Details are in [chapter 13, Steam mode](13-steam.md).

## Connection quality

| Symptom | Cause | Fix |
|---|---|---|
| Always connected through `Relay` | The NAT blocks hole punching (symmetric NAT, some mobile networks), `ForceRelay` is on, UDP is blocked between devices | Check with `runner.Connection.Links.HostLink.Type`. The game works through the relay, but latency grows by the round trip through the server |
| `relay rate limit exceeded` in the server log | Relay traffic exceeded the `Udp:Relay*` limits | Reduce object state (quantization, SendRate) or raise the server limits |
| Periodic disconnects | A background app is suspended, a network switch | Keep `RunInBackground` on. On mobile the OS may suspend sockets when the app goes to the background |

## Objects and synchronization

| Symptom / log | Cause | Fix |
|---|---|---|
| `unknown prefab id 0x...` | The client does not know that prefab | Check that every peer is the same build, the prefab table is baked (**P2PNet → Rebake Prefab Tables**), and code-registered IDs match |
| `... is not a registered network prefab` (Spawn exception) | The host does not know that prefab | Check that the root has a `NetworkObject` and the table is linked in the config. Pass the prefab asset, not a scene instance |
| An object sits at the origin on clients | No `NetworkTransform`. The position argument of `Spawn` applies only on the host | Add a `NetworkTransform` |
| A position moved in Update is reverted | `NetworkTransform` restores the simulation value before the tick | Move it in `FixedUpdateNetwork` or use `Teleport` |
| A body falls or jitters on clients | Local physics moves it on the proxy | Add a `NetworkRigidbody` (holds proxies kinematic) |
| `WriteState failed ... state is N bytes (max 900)` | The object state exceeds 900 bytes | Reduce or quantize fields, and split large data across several objects |
| `ReadState failed ... Unexpected end of data` | The state layout differs between peers | Check that it is the same build, the component order is the same, and `WriteState` does not write a different number of bytes depending on conditions |
| `... was destroyed locally, but only the host can despawn` | A client called `Destroy` on a network object | Ask the host with an RPC and let the host `Despawn` |
| A scene object binds to the wrong object or appears twice | The scene contents differ between peers | Use the same build and remove code that reorders scene objects right after load |
| In a session mixing the editor and builds, the client logs `ReadState failed ... Unexpected end of data` once per scene object | An older package version: scene object numbers followed `GetRootGameObjects` order, which differs between the editor and builds | Update the package and rebuild the player |
| `RPC ... ignored: ... is not a spawned network object` | An RPC was called before the spawn (or before the scene object was bound) | Call it after `Spawned()` |
| `rpc ... is not allowed to call it (sources ...)` | The calling peer's role is not in `Sources` | Check `Sources` in `[Rpc(...)]`. For example, the host is not the `InputAuthority` of someone else's character |
| `... has no RPC XXXXXXXX (peers built from different code?)` | Peers run different code (an RPC name/type changed) | Use the same build |
| A late joiner does not know about earlier events | RPCs are not resent | Keep values that must persist in `[Networked]` state |
| Characters disappear when the scene changes | Spawned objects disappear with the scene | Turn on Persist Across Scenes on the prefab or respawn in `OnSceneReady` |

## Input and movement

| Symptom | Cause | Fix |
|---|---|---|
| Input has no effect at all | Callbacks are not registered, or the object has no Input Authority | Put the component with `OnInput` on the NetworkManager GameObject or register it with `AddCallbacks`. Check that `inputAuthority` was passed to `Spawn` |
| Your own character jumps or is pulled back | The prediction differs from the host's result | Check whether `runner.Session.Prediction.Mispredictions` keeps rising. Look for `Time.deltaTime` instead of `Runner.DeltaTime`, state changes outside `FixedUpdateNetwork`, unquantized state and randomness ([chapter 6](06-input-and-prediction.md#rules-for-predicted-code)) |
| A jump happens twice or sometimes not at all | "The moment it was pressed" is in the input, or short taps are missed | Use the [Handling buttons](06-input-and-prediction.md#handling-buttons) pattern |
| A sound effect plays several times | The effect is played during resimulation | Wrap it in `if (Runner.IsForward)` |
| Only diagonal movement stutters | A bug in an older package version (kinematic `MovePosition` cancelled every other tick) | Update the package |
| Other players' characters stutter | Many lost snapshots or a low `SendRate` | Check `SendRate` and turn off the network simulation in the `Debug` settings |
| Everyone freezes when the host window is minimized | The host is suspended in the background | Turn on `RunInBackground` (on by default) |

## Compilation and code generation

| Symptom | Cause | Fix |
|---|---|---|
| Errors that `RpcXxx` or a generated property does not exist | The class is not `partial` (P2PN001), or the generator is not applied to that assembly | Add `partial`. With an asmdef, a reference to `P2PNet.Unity` is required for the generator to apply |
| Types such as `PlayerRef`, `BitWriter` or `LobbyException` are not found | Missing asmdef references | Reference all of `P2PNet.Protocol`, `P2PNet.Core` and `P2PNet.Unity` |
| `LiteNetLib` errors, package resolution failure | The OpenUPM registry is missing | Add `scopedRegistries` to `manifest.json` ([chapter 1](01-getting-started.md#2-install-the-package)) |
| P2PN001 to P2PN008 | Generator diagnostics | [Diagnostics list in chapter 5](05-state-and-rpc.md#source-generator-diagnostics) |
| The generator does not run at all | The import settings of the generator DLL were changed | `Runtime/Unity/Plugins/SourceGen/P2PNet.SourceGen.dll` in the package must have the `RoslynAnalyzer` label. Download the package again or reimport it |

## Editor

| Symptom | Cause | Fix |
|---|---|---|
| After editing a script, playing fails at login with `deviceId must be 16-128 characters`, or scene objects do not work | In an older package version, domain reload being off (Enter Play Mode Options) combined with a recompile restored runtime fields as empty values | Update the package |
| The editor and a build appear as the same account | Code sets the same `DeviceId` value in the editor | With the default, the editor uses a key per project path |
| Physics stays stopped after leaving play mode | Play mode ended without the session ending | `Physics.simulationMode` is restored on session cleanup and when the NetworkManager is destroyed. If something looks wrong, check Project Settings |

## Debugging tools

### Logs

- With `LogLevel` in the config set to `Debug`, link negotiation, session state and even ignored packets appear in the console with the `[P2PNet]` prefix.
- Log location of builds:
  - macOS: `~/Library/Logs/<company name>/<product name>/Player.log`
  - Windows: `%USERPROFILE%\AppData\LocalLow\<company name>\<product name>\Player.log`
- The server log records room creation, joins, leaves and host changes ([chapter 11](11-server-operations.md#logs)).

### Runtime information

| Value | Contents |
|---|---|
| `runner.State` | `WaitingForRoom`, `Linking`, `Handshaking`, `Running`, `Stopped` |
| `runner.Connection.Links.HostLink` | The client's host link type and RTT (`Type`, `RttMs`) |
| `runner.ServerConnection.Control.ServerRttMs` | RTT to the server (Server mode. In Steam mode `ServerConnection` is null) |
| `runner.Room.Members[p].Link` | Host link type per member |
| `runner.Session.Stats` | Snapshot/input send and receive counts, bytes, dropped packet counts |
| `runner.Session.Prediction` | Mispredictions, resimulation, snaps, late inputs |
| `runner.Session.Rpcs` | RPCs sent/forwarded/invoked/denied/dropped |
| `runner.Session.TimeSync` | Client clock speed (`TimeScale`), input margin |
| `runner.Session.Interpolation` | Interpolation reference tick (`RenderTick`) and delay |

The sample lobby UI shows the room code, role, tick, object count, link type and RTT. A similar debug display in your own UI is worth having.

### Reproducing network conditions

`SimulatedLatencyMs`, `SimulatedJitterMs` and `SimulatedLossPercent` in the config inject latency, jitter and loss ([chapter 10](10-configuration.md#debug)). `ForceRelay` lets you test only the relay path.

### CLI peer

The repository's CLI can be used to check the lobby and connectivity.

```bash
dotnet run --project dotnet/P2PNet.Cli -- list                     # public room list
dotnet run --project dotnet/P2PNet.Cli -- join K663VS --bot        # join a room
dotnet run --project dotnet/P2PNet.Cli -- --server https://p2pnet.example.com --app-key my-key login
```

Inside a room you can use commands such as `/members`, `/links`, `/leave` and `/crash` (disconnect without notice). The CLI cannot interpret the object state of a Unity game, so it is for checking the lobby, links and migration. Detailed usage is in [Developer guide: Debugging](../dev/05-debugging.md#cli-peer).
