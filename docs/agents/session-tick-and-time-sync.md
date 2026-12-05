---
title: NetworkSession lifecycle, Tick loop, handshake, and time synchronization
doc_id: agents.client.session
audience: ai-agent
layer: core
summary: NetworkSession state machine and Update loop, host and client per-Tick steps, Hello/SessionInfo handshake, initial predicted Tick formula, client clock sync via input margin, resync rules, interpolation clock, SessionSettings, session events, stats, and how to run Core headless without Unity.
keywords: [NetworkSession, SessionState, Update loop, Tick, FixedStepClock, ClientTimeSync, InterpolationClock, handshake, Hello, SessionInfo, input margin, time scale, resync, stall, render tick, jitter, SessionSettings, ITimeSource, ManualTimeSource, SessionStats, headless bot, Core only, Paused, pause, game pause]
source_paths:
  - unity/Packages/com.bonobo.p2pnet/Runtime/Core/Session/NetworkSession.cs
  - unity/Packages/com.bonobo.p2pnet/Runtime/Core/Session/Clocks.cs
  - unity/Packages/com.bonobo.p2pnet/Runtime/Core/Session/SessionSettings.cs
  - unity/Packages/com.bonobo.p2pnet/Runtime/Core/Session/Simulation.cs
related: [agents.client.replication, agents.client.prediction, agents.client.links, agents.unity.manager]
canonical_human_docs: [docs/architecture.md#4-ticks-and-time-synchronization, docs/dev/02-codebase.md#the-flow-of-one-tick]
---

# NetworkSession lifecycle, Tick loop, handshake, and time synchronization

## NetworkSession responsibilities

`NetworkSession` (partial class across `NetworkSession.cs`, `.Prediction.cs`, `.Replication.cs`, `.Rpc.cs`, `.Scene.cs`, `.Migration.cs`) is the Tick-based game session on top of a `RoomConnection`. It owns: Tick advancement, receive dispatch, handshake, snapshots, input, prediction, RPC routing, scene loading coordination, and migration.

```csharp
var session = new NetworkSession(connection, new SessionSettings { TickRate = 30 }, time: null /* StopwatchTimeSource */);
session.Simulation = game;         // ISimulation
session.Objects.Spawner = game;    // IObjectSpawner
session.RpcHandler = game;         // IRpcHandler (optional)
```

## Session states (`SessionState`)

`WaitingForRoom` (control connection not ready) → `Linking` (no host link yet) → `Handshaking` (Hello sent, waiting for SessionInfo) → `Running` → `Stopped`.

- Host goes to `Running` immediately after becoming a member.
- After a host migration, non-host clients return to `Linking`.
- `StateChanged` event fires on each transition; `Started` fires once when first `Running`.
- `StopReason` (`SessionStopReason`): `None`, `Disconnected` (server control connection lost — includes leave, kick, timeout), `MigrationFailed`, `Disposed`. `Stopped` event carries it.

## Update loop

`session.Update()` must be called repeatedly from one thread (Unity: `NetworkManager.Update`; CLI: a loop with `Thread.Sleep(1)`). Each call: `Connection.Poll()` (LiteNetLib events, control messages, received game packets) → advance Ticks per the clock (max `MaxTicksPerUpdate` = 8 per call) → send.

**Pause** (`NetworkSession.Paused`, `NetworkManager.Paused`): while true, `Update` still polls the connection and checks timeouts (scene ready, handshake), then returns before the clock: no Ticks, no simulation or physics, no input or snapshot sends, no interpolation progress. Elapsed time is not accumulated, so resuming continues from the same Tick without catching up. The flag is local and not replicated: every peer must set it together (recommended: host writes room metadata, every peer applies it each frame; metadata reaches peers while Ticks are stopped and survives host migration). During host migration a paused peer treats the elapsed time since the last snapshot as zero when choosing the Tick to continue from. Starts false for every session.

`session.Dispose()` does **not** dispose the `RoomConnection`; dispose both.

## Host Tick step (`StepHost`)

1. `Tick += 1` (fixed-step accumulator `FixedStepClock`).
2. Local input: `ISimulation.WriteInput(tick, writer)` (Unity: `OnInput` callbacks).
3. Consume client inputs for this Tick from per-player `InputRing`s; missing input → repeat previous input.
4. `ISimulation.Simulate(tick)`.
5. `TickSimulated` event.
6. On send Ticks (`SendIntervalTicks`): `SendSnapshots` — capture all objects, per-client delta vs ack, split parts, send Unreliable ([replication-and-snapshots.md](replication-and-snapshots.md)).

## Client Tick step (`StepClient`)

1. Receive (`Connection.Poll`): reassemble snapshots → `ApplyWorld` → reconcile predicted objects.
2. `Tick += 1` with clock scaled by `ClientTimeSync`.
3. Capture input → `Simulate` → record predicted state.
4. `SendInput` (last 3 Ticks, Unreliable) and `ClientObjectState` for owned objects.
5. End of frame: `Interpolation.Advance`, expire buffered RPCs.

## Handshake (Hello / SessionInfo)

- Client sends `Hello{flags}` once the host link is established (and again whenever the link changes). Flag bit0 `Rejoin` after migration.
- Host replies `SessionInfo{tickRate, sendRate, hostTick, sceneLoadId, sceneName}` and sends a full snapshot. Duplicate Hellos are handled idempotently.
- Client adopts the host's `TickRate`/`SendRate` (host values always win).
- Initial predicted Tick = `hostTick + ⌈(Hello RTT / 2) × tickRate⌉ + margin + 1`.
- Host raises `ClientJoined(player)` (first Hello) or `ClientRejoined(player)` (Hello with Rejoin after migration).

## Client clock synchronization (`ClientTimeSync`)

The client runs ahead of the host so its inputs arrive in time.

- Every snapshot carries this client's **input margin** = (latest input Tick the host received from this client − host Tick).
- The client adjusts its time scale within ±`MaxTimeScaleAdjust` (5%) to keep the smoothed margin near `InputMarginTicks` (2). No explicit RTT estimate is needed; latency changes are tracked automatically.
- If the error ≥ `ResyncThresholdTicks` (10): immediate resync.
  - Too far behind → jump Tick forward. The host fills skipped Ticks with the previous input.
  - Too far ahead → **stall** (stop advancing) instead of rewinding, because rewinding would overlap input Ticks already sent.
  - After a resync, feedback is ignored for RTT × 1.5 (old feedback still in flight).
- Stats: `TimeSync.TimeScale`, `SmoothedMargin`, `LastMargin`, resync count.

## Interpolation clock (`InterpolationClock`)

- Proxies render at `RenderTick` = estimated host Tick − interpolation delay.
- Offset estimate (host Tick ↔ local time) from snapshot arrival times with an asymmetric filter: early samples weight 0.5, late samples 0.02.
- Jitter = EMA of lateness; delay = `InterpolationSendIntervals` (2.0) × send interval + 2 × jitter.
- Render Tick follows the target at ±10% speed; snaps if off by >5 Ticks.
- Never extrapolates past the latest received Tick.
- Exposed: `RenderTick`, `LatestTick`, `DelayTicks`, `JitterTicks`.

## SessionSettings (Core)

| Field | Default | Range / notes |
|---|---|---|
| `TickRate` | 30 | 1–120; host value wins |
| `SendRate` | 30 | 1–TickRate; non-divisor → nearest Tick interval; host value wins |
| `InputMarginTicks` | 2 | 0–30; per peer |
| `MaxTicksPerUpdate` | 8 | catch-up cap per Update |
| `ResyncThresholdTicks` | 10 | |
| `MaxTimeScaleAdjust` | 0.05 | ±5% |
| `InterpolationSendIntervals` | 2.0 | |
| `MaxResimulationTicks` | 32 | |
| `MigrationTimeoutSeconds` | 10 | |
| `DeltaTime` | 1/TickRate | derived |
| `SendIntervalTicks` | round(TickRate/SendRate) | derived |

`Validate()` throws `ArgumentException` for out-of-range values. To add a value that must follow the host, it must be carried in `SessionInfoMessage` (wire change).

## Time source injection (`ITimeSource`)

`StopwatchTimeSource` (default) or `ManualTimeSource { Now; Advance(seconds) }` for tests. Clock convergence under delay and jitter is tested with a fake clock (`Session/ClockTests.cs`).

## Session events and properties

| Member | Meaning |
|---|---|
| `Started`, `StateChanged`, `Stopped` | lifecycle |
| `TickSimulated(Tick)` | after each simulated Tick |
| `ClientJoined(PlayerRef)` / `ClientRejoined(PlayerRef)` | host-side handshake |
| `SnapshotReceived(SnapshotHeader)` | client-side |
| `HostMigrationStarted(newHost, oldHost)`, `HostMigrationCompleted(becameHost)` | migration |
| `SceneLoadRequested(scene, loadId)`, `SceneReady(scene, loadId)` | scenes |
| `Tick`, `PredictedTick`, `IsResimulation`, `LatestSnapshotTick`, `State`, `Settings` | |
| `Paused` (get/set) | stop Ticks on this peer; not replicated |
| `Stats` (`SessionStats`) | snapshots/inputs sent/received, bytes, packets dropped for stale epoch, malformed packets |
| `GetInputMargin(player)` | host-side margin per client |

## Running Core headless (bots, tools)

```csharp
using P2PNet;

var lobby = new LobbyClient("http://localhost:8080", new HttpClientTransport());
await lobby.LoginGuestAsync("dev-app-key", DeviceIdentity.NewDeviceId(), "bot");
var ticket = await lobby.JoinByCodeAsync("K663VS");

var connection = new RoomConnection(links: new LinkSettings { SimulatedLatencyMs = 50 });
var session = new NetworkSession(connection, new SessionSettings { TickRate = 30 });
session.Simulation = myGame;          // ISimulation: WriteInput(tick, writer), Simulate(tick)
session.Objects.Spawner = myGame;     // IObjectSpawner: creates INetworkObjectHandler for new snapshot objects
session.RpcHandler = myGame;          // IRpcHandler if RPCs are used
connection.Join(ticket);

while (!done) { session.Update(); Thread.Sleep(1); }
session.Dispose();
connection.Dispose();
```

- To interoperate with Unity games, object state must follow the Unity per-behaviour length-prefixed layout ([protocol-messages.md](protocol-messages.md#unity-object-state-layout-state-bytes)). Examples: `CoreBot`'s `BotMover`, `BotGenerated`, `BotBody` in `PKG/Tests/PlayMode/CoreBot.cs`.
- For RPCs compute IDs with `RpcIds.Compute("Namespace.Type", "Method")` and encode args like the generator.
- Reference implementation: `dotnet/P2PNet.Cli` (`RoomShell`, `ToyWorld`, `SyncMonitor`, `ChatRelay`).
