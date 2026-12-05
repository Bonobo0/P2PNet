---
title: Debugging - logs, statistics, p2pnet-cli, driving the Unity editor, player builds
doc_id: agents.dev.debugging
audience: ai-agent
layer: dev
summary: How to observe and debug P2PNet - log configuration per component, what each log level shows, all statistics objects and investigation heuristics, the p2pnet-cli headless client commands/options/in-room commands, network condition simulation, controlling a running Unity editor via the Unity CLI, and verifying with multiple player builds.
keywords: [debugging, logs, P2PLog, LogLevel, Sink, statistics, SessionStats, PredictionStats, RpcStats, ClientTimeSync, InterpolationClock, UdpServerStats, p2pnet-cli, CLI commands, --bot, --force-relay, --latency, /crash, /links, Unity CLI, unity command, console_status, eval, Player.log, PlayerPrefs, player build, multiple instances]
source_paths:
  - unity/Packages/com.bonobo.p2pnet/Runtime/Core/Diagnostics/P2PLog.cs
  - dotnet/P2PNet.Cli/Program.cs
  - dotnet/P2PNet.Cli/CliArgs.cs
  - dotnet/P2PNet.Cli/RoomShell.cs
  - dotnet/P2PNet.Cli/LobbyCommands.cs
  - dotnet/P2PNet.Cli/ToyWorld.cs
  - dotnet/P2PNet.Cli/SyncMonitor.cs
related: [agents.dev.troubleshooting, agents.dev.testing, agents.client.links, agents.client.prediction]
canonical_human_docs: [docs/dev/05-debugging.md, docs/guide/12-troubleshooting.md#debugging-tools]
---

# Debugging - logs, statistics, p2pnet-cli, driving the Unity editor, player builds

## Logging configuration

| Where | Enable | Output |
|---|---|---|
| Unity | `NetworkConfig.LogLevel = Debug` | Unity console / Player.log with `[P2PNet]` prefix |
| CLI | `--verbose` | `[Debug] ...` on console |
| Core directly | `P2PLog.MinLevel = P2PLogLevel.Debug; P2PLog.Sink = (l, m) => Console.WriteLine(m);` | sink |
| Server | `Logging__LogLevel__Default=Debug` | stdout |

- `P2PLog.Sink` defaults to null (no output). Exceptions thrown by the sink are swallowed. `P2PLog.Debug/Info/Warning/Error(string)`.
- Debug level: ignored game packets (`invalid game message from ...`), denied RPCs, control connection state, server UDP socket errors.
- Info level: link changes (`link [Player:1]: Direct(...)`), session start, join/rejoin, scene loads, migration.

Player.log locations: macOS `~/Library/Logs/<Company>/<Product>/Player.log` (previous run `Player-prev.log`); Windows `%USERPROFILE%\AppData\LocalLow\<Company>\<Product>\Player.log`.

## Runtime statistics objects

| Object | Access | Contents |
|---|---|---|
| `SessionStats` | `session.Stats` / `runner.Session.Stats` | snapshots/inputs sent/received, bytes, packets dropped for old epoch, malformed packets |
| `PredictionStats` | `session.Prediction` | mispredictions, resimulated Ticks, snaps, late/repeated inputs, client states applied, authority approved/denied |
| `RpcStats` | `session.Rpcs` | Sent, Received, Forwarded, Invoked, Denied, Dropped, Buffered |
| replication counters | `session.FullSnapshotsSent`, `DeltaSnapshotsSent`, `SnapshotsMissingBaseline` | |
| `ClientTimeSync` | `session.TimeSync` | `TimeScale`, `SmoothedMargin`, `LastMargin`, resync count |
| `InterpolationClock` | `session.Interpolation` | `RenderTick`, `LatestTick`, `DelayTicks`, `JitterTicks` |
| `PeerLinkManager` | `connection.Links` | link types, RTT, `SimulatedDrops` |
| control | `runner.ServerConnection.Control.ServerRttMs` | server RTT (server mode; `ServerConnection` is null in Steam mode) |
| `UdpServerStats` | `UdpServer.Stats` (server, tests) | relay packets/bytes, relay-limit drops, control drops, NAT introduce count |
| state | `runner.State` | `WaitingForRoom`, `Linking`, `Handshaking`, `Running`, `Stopped` |

## Investigation heuristics

- **Character jitters**: client `Prediction.Mispredictions`, `Snaps`. Rising while idle → nondeterminism or unquantized state. Host `LateInputs` rising → raise `InputMarginTicks`.
- **Bandwidth**: host `Stats.BytesSent` over time. Many `FullSnapshotsSent` vs `DeltaSnapshotsSent` → acks breaking (loss, missing baselines).
- **RPC missing**: `Rpcs.Denied` (permissions), `Dropped` (no target, different code), `Buffered` (arrived before spawn).
- **Link**: client `Links.HostLink` and log transitions `Relay(...)` → `Direct(...)`.

## p2pnet-cli (headless Core client, `dotnet/P2PNet.Cli`)

```
p2pnet-cli [options] <command> [args]
  login                               guest login, print account info
  list   [--meta k=v]... [--limit N] [--offset N]
  create [--room-name N] [--max N] [--private] [--closed] [--password P] [--meta k=v]...
  join   <CODE> [--password P]
  quick  [--meta k=v]... [--create] [--max N]
```

Run with `dotnet run --project dotnet/P2PNet.Cli -- <args>`.

| Option | Meaning |
|---|---|
| `--server URL` | REST base (default `http://localhost:8080`, env `P2PNET_SERVER`) |
| `--app-key KEY` | default `dev-app-key`, env `P2PNET_APP_KEY` |
| `--profile NAME` | separate guest account per profile (`~/.p2pnet-cli/<NAME>.device`); same profile twice → `Replaced` |
| `--name NAME` | display name (default profile name) |
| `--no-stay` | print ticket only, don't join |
| `--force-relay` / `--force-direct` | relay only / no relay fallback |
| `--latency MS`, `--jitter MS`, `--loss PCT` | network simulation |
| `--tick-rate HZ` | host Tick rate |
| `--show-sync` | print Tick sync every second |
| `--bot` | auto-move own avatar |
| `--verbose` | Core debug logs |

In-room commands:

| Input | Action |
|---|---|
| text | chat (relayed via host, `MessageType.Custom`) |
| `/members`, `/links` | members; server RTT and game links |
| `/open on\|off`, `/visible on\|off`, `/meta k=v` | room properties (host) |
| `/kick <id>` | kick (host) |
| `/sync` | Tick sync status |
| `/objects` | objects and traffic |
| `/spawn N`, `/despawn` | spawn/remove moving objects (host) |
| `/move -1\|0\|1` | avatar direction |
| `/leave` | graceful leave |
| `/crash` | close socket without notice (server timeout detects) |

Exit codes: 0 success, 1 lobby error (`error: code (status): message`), 2 usage error. Ctrl+C sends `/leave`.

CLI objects (`ToyWorld`: prefab 1 mover, 2 avatar) are meaningful only between CLIs. In a Unity game room the CLI handles membership, links, chat, migration, but cannot interpret Unity object state (the Unity host does spawn the CLI player's avatar normally).

Common combinations:

```bash
p2pnet-cli create --profile a --force-relay --latency 80 --jitter 15 --loss 3 --show-sync
p2pnet-cli join <CODE> --profile b --bot --show-sync
# migration: on host a type /crash or /leave → b becomes host
```

## Network condition simulation

- Game data: `LinkSettings.Simulated*` (Unity `NetworkConfig` Debug section; CLI flags). `LinkConditioner` applies on the receive side; reliable only delayed, in order.
- LiteNetLib built-in `TransportSettings.Simulate*` does not work with the NuGet release DLL.
- Punch failure: `LinkSettings.SuppressPunchForTesting` or `ForceRelay`.

## Driving a running Unity editor (Unity CLI)

Requires `com.unity.pipeline` in the host project.

```bash
export PATH="$HOME/.unity/bin:$PATH"
U() { unity command "$@" --no-banner --format json --project-path /path/to/test-project; }   # function: zsh won't split options in variables
U console --level warning --tail 30
U console_status                                  # groundTruth.compilationFailed = current compile state
U eval --code 'return UnityEditor.EditorApplication.isPlaying;'
```

- The console may contain stale errors from earlier compiles; trust `console_status`.
- `eval` runs on the main thread with ~5 s limit. Long tasks (player builds): schedule with `EditorApplication.delayCall`, write results to a file, poll.
- Play mode: `EditorApplication.EnterPlaymode()` / `ExitPlaymode()`.
- To validate doc code samples, put them in a temp folder in the test host project, check compilation, delete. (This found the generator CS0542 bug when property name equals class name.)

## Verifying with player builds

Multi-instance behavior, PlayerPrefs, and build-setting-dependent behavior require real builds.

- Headless (macOS): `Game.app/Contents/MacOS/<exe> -batchmode -nographics -logFile /tmp/a.log`. Read args with `System.Environment.GetCommandLineArgs()` in a temporary auto-host/join script; remove after verification.
- Second GUI instance (macOS): `open -n Game.app`.
- PlayerPrefs (macOS): builds `~/Library/Preferences/<bundle id>.plist`; editor `~/Library/Preferences/unity.<Company>.<Product>.plist`. Keys `P2PNet.DeviceId`, `P2PNet.DeviceId.<n>`, editor `P2PNet.DeviceId.<path hash>`.
- App copies (`Game copy.app`) share bundle id and therefore PlayerPrefs.
