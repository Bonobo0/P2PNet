# 5. Debugging

[한국어](../ko/dev/05-debugging.md)

## Logs

| Where | How to enable | Output |
|---|---|---|
| Unity | `NetworkConfig.LogLevel = Debug` | Unity console/Player.log with the `[P2PNet]` prefix |
| CLI | `--verbose` | `[Debug] ...` on the console |
| Using Core directly | `P2PLog.MinLevel = P2PLogLevel.Debug; P2PLog.Sink = (l, m) => Console.WriteLine(m);` | To the Sink |
| Server | `Logging__LogLevel__Default=Debug` | stdout |

- The default of `P2PLog.Sink` is null, so nothing is printed. Exceptions thrown by the Sink are swallowed.
- At the Debug level: ignored game packets (`invalid game message from ...`), rejected RPCs, control connection state, the server's UDP socket errors.
- At the Info level: link changes (`link [Player:1]: Direct(...)`), session start, joins/rejoins, scene loads, migration.

## CLI peer

`dotnet/P2PNet.Cli` is a headless client built on Core. It lets you check the lobby, links, migration and network conditions without Unity.

```
p2pnet-cli [options] <command> [args]

Commands:
  login                               log in as a guest and print the account info
  list   [--meta k=v]... [--limit N]  public room list (--offset N also works)
  create [--room-name N] [--max N] [--private] [--closed] [--password P] [--meta k=v]...
  join   <CODE> [--password P]
  quick  [--meta k=v]... [--create] [--max N]
```

| Option | Meaning |
|---|---|
| `--server URL` | Server REST address (default `http://localhost:8080`, env `P2PNET_SERVER`) |
| `--app-key KEY` | App key (default `dev-app-key`, env `P2PNET_APP_KEY`) |
| `--profile NAME` | Local identity profile. Each profile is a different guest account (`~/.p2pnet-cli/<NAME>.device`) |
| `--name NAME` | Display name (default: the profile name) |
| `--no-stay` | Print the ticket only, without entering the room |
| `--force-relay` / `--force-direct` | Relay only / no relay fallback |
| `--latency MS`, `--jitter MS`, `--loss PCT` | Network condition simulation |
| `--tick-rate HZ` | Host tick rate |
| `--show-sync` | Print the tick synchronization state every second |
| `--bot` | Move your own avatar with automatic input |
| `--verbose` | Core debug logs |

Commands inside a room:

| Input | Action |
|---|---|
| Plain text | Chat (forwarded through the host) |
| `/members`, `/links` | Member list, server RTT and game links |
| `/open on\|off`, `/visible on\|off`, `/meta k=v` | Change room properties (host) |
| `/kick <id>` | Kick (host) |
| `/sync` | Tick synchronization state |
| `/objects` | Objects and traffic |
| `/spawn N`, `/despawn` | Spawn/despawn moving objects (host) |
| `/move -1\|0\|1` | Avatar direction |
| `/leave` | Normal leave |
| `/crash` | Close the socket without notice (detected by the server timeout) |

Exit codes: 0 success, 1 lobby error (`error: code (status): message`), 2 usage error. Ctrl+C sends `/leave`.

The CLI's objects (`ToyWorld`: prefab 1 mover, 2 avatar) are meaningful only between CLIs. In a Unity game's room it cannot interpret game objects, only membership, links and chat (on the host side the CLI player's avatar spawns normally).

Common combinations:

```bash
# Check the relay path and latency
p2pnet-cli create --profile a --force-relay --latency 80 --jitter 15 --loss 3 --show-sync
p2pnet-cli join <CODE> --profile b --bot --show-sync

# Migration: /crash or /leave on the host (a) → b becomes the host
```

## Statistics

| Object | Location | Contents |
|---|---|---|
| `SessionStats` | `session.Stats` | Snapshots sent/received, inputs sent/received, bytes, packets dropped for an old epoch, invalid packets |
| `PredictionStats` | `session.Prediction` | Mispredictions, resimulated ticks, snaps, late/repeated inputs, client state applied, authority requests approved/denied |
| `RpcStats` | `session.Rpcs` | Sent, received, forwarded, invoked, denied, dropped, buffered |
| Replication | `session.FullSnapshotsSent`, `DeltaSnapshotsSent`, `SnapshotsMissingBaseline` | Full/delta snapshot counts |
| `ClientTimeSync` | `session.TimeSync` | Clock speed (`TimeScale`), input margin (`SmoothedMargin`, `LastMargin`), resync count |
| `InterpolationClock` | `session.Interpolation` | `RenderTick`, `LatestTick`, `DelayTicks`, `JitterTicks` |
| `PeerLinkManager` | `connection.Links` | Link type, RTT, `SimulatedDrops` |
| `UdpServerStats` | `UdpServer.Stats` (server, for tests) | Relay packets/bytes, drops for exceeding limits, dropped control messages, NAT introduce count |

Investigation tips:

- **A character jumps**: look at `Prediction.Mispredictions` and `Snaps` on the client. If they rise even while standing still, there is non-deterministic code or unquantized state. If `LateInputs` rises on the host, `InputMarginTicks` is too small.
- **Bandwidth**: divide the host's `Stats.BytesSent` by time. Many `FullSnapshotsSent` relative to `DeltaSnapshotsSent` means acks are often interrupted (loss, no baseline).
- **An RPC does not arrive**: `Rpcs.Denied` (permission), `Dropped` (no target, different code), `Buffered` (arrived before the spawn).
- **Links**: look at the client's `Links.HostLink` and the `link ...: Relay(...)` → `Direct(...)` transition in the log.

## Network condition simulation

- Game data: `LinkSettings.Simulated*` (the Debug fields of `NetworkConfig` in Unity, `--latency/--jitter/--loss` in the CLI). `LinkConditioner` injects latency/jitter/loss on the receiving side. Reliable messages are only delayed and stay ordered.
- LiteNetLib's built-in simulation (`TransportSettings.Simulate*`) does not work in the NuGet release DLL.
- Punch failure: `LinkSettings.SuppressPunchForTesting` (code) or `ForceRelay`.

## Working with a running Unity editor

The Unity CLI (`unity`) can send commands to a running editor (the test host project needs `com.unity.pipeline`).

```bash
export PATH="$HOME/.unity/bin:$PATH"
U() { unity command "$@" --no-banner --format json --project-path /path/to/test-project; }   # zsh does not split options held in a variable, so use a function.
U console --level warning --tail 30        # console log
U console_status                            # compile state (groundTruth.compilationFailed)
U eval --code 'return UnityEditor.EditorApplication.isPlaying;'
```

- The console may still hold stale errors from an earlier compilation. Judge the current compile result by `compilationFailed` in `console_status`.
- If you changed a code example in the documentation, put it in a temporary folder in the test host project, check that it compiles, and delete it. A generator bug (CS0542 when a property name equals the class name) was found this way.

- `eval` has a limit of about 5 seconds on the main thread. Put long-running work (a player build and the like) in `EditorApplication.delayCall`, write the result to a file and poll.
- Controlling play mode: `EditorApplication.EnterPlaymode()` / `ExitPlaymode()`.

## Checking with a player build

Several instances of the same build, PlayerPrefs and behaviour that depends on build settings do not show up in editor tests. Check by launching several builds.

- Headless run (macOS): `Game.app/Contents/MacOS/<executable> -batchmode -nographics -logFile /tmp/a.log`. Command-line arguments can be read with `System.Environment.GetCommandLineArgs()`, so add automatic host/join with a temporary verification script and delete it afterwards.
- Opening a second instance with a GUI (macOS): `open -n Game.app`.
- Logs: macOS `~/Library/Logs/<company>/<product>/Player.log` (the previous run is `Player-prev.log`).
- PlayerPrefs (macOS):
  - Build: `~/Library/Preferences/<bundle id>.plist`
  - Editor: `~/Library/Preferences/unity.<company>.<product>.plist`
  - Device ID keys: `P2PNet.DeviceId`, per instance `P2PNet.DeviceId.<n>`, editor `P2PNet.DeviceId.<path hash>`
- A copy of the app (`Game copy.app`) has the same bundle id and therefore shares PlayerPrefs.
