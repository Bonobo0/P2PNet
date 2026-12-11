---
title: Testing - layers, fixtures, Unity test runner, writing tests
doc_id: agents.dev.testing
audience: ai-agent
layer: dev
summary: Which test project covers what, what to run for each kind of change, server and Core test fixtures (TestServerFactory, InProcessServer, RoomFixture, TestLoop), generator harness, Unity test assemblies and PlayMode helpers, scripts/unity-test.sh behavior and exit codes, test server ports, and PlayMode pitfalls.
keywords: [testing, dotnet test, xUnit, TestServerFactory, WebApplicationFactory, InProcessServer, RoomFixture, TestLoop, ToyGame, ToyObject, GeneratorHarness, DiagnosticTests, Unity EditMode, Unity PlayMode, unity-test.sh, unity_test.py, with-server, batchmode, CoreBot, TestGameCallbacks, CreatePeer, CreateManager, domain reload, 0 tests, exit code]
source_paths:
  - server/tests/P2PNet.Server.Tests/TestServerFactory.cs
  - dotnet/P2PNet.Core.Tests/Infrastructure/InProcessServer.cs
  - dotnet/P2PNet.Core.Tests/Infrastructure/RoomFixture.cs
  - dotnet/P2PNet.Core.Tests/Infrastructure/TestLoop.cs
  - dotnet/P2PNet.SourceGen.Tests/GeneratorHarness.cs
  - scripts/unity-test.sh
  - scripts/unity_test.py
  - unity/Packages/com.bonobo.p2pnet/Tests/PlayMode/CoreBot.cs
  - unity/Packages/com.bonobo.p2pnet/Tests/PlayMode/NetworkManagerPlayModeTests.cs
  - unity/Packages/com.bonobo.p2pnet/Tests/PlayMode/TestGameCallbacks.cs
related: [agents.client.steam, agents.repository, agents.conventions, agents.dev.recipes, agents.dev.debugging]
canonical_human_docs: [docs/dev/03-testing.md, AGENTS.md]
---

# Testing - layers, fixtures, Unity test runner, writing tests

## Test layers

| Layer | Location | Command | Covers |
|---|---|---|---|
| Server | `server/tests/P2PNet.Server.Tests` | `dotnet test` | REST, auth, rate limits, proxy, room rules (unit), host selection |
| Protocol/Core | `dotnet/P2PNet.Core.Tests` | `dotnet test` | serialization, control messages, lobby client, membership, links (Direct/Relay), replication, prediction, RPC, scenes, migration — in-process server + real sockets |
| Source generator | `dotnet/P2PNet.SourceGen.Tests` | `dotnet test` | generated code compiles and runs, diagnostics |
| Unity EditMode | `PKG/Tests/EditMode` | `scripts/unity-test.sh EditMode` | Unity serialization, generator in real Unity, prefab IDs and baker, component state, instance slot, JSON |
| Unity PlayMode | `PKG/Tests/PlayMode` | `scripts/unity-test.sh PlayMode --with-server` | NetworkManager with real server/sockets: Unity↔Core bot, Unity↔Unity, physics, scenes, migration, presentation components |
| Script runner | `scripts/tests` | `python3 -m unittest discover -s scripts/tests -v` | external-test tunnel selection, port conflicts, process ownership, cleanup |

Steam mode is tested without real Steam: `dotnet/P2PNet.Core.Tests/Steam` (helper `SteamWorld`) and Unity PlayMode `SteamModePlayModeTests` use the in-memory `FakeSteamNetwork` (`PKG/Tests/Shared/FakeSteam.cs`, linked into Core.Tests). `SteamworksLiveTests` (PlayMode) talks to real Steam and is ignored unless Facepunch.Steamworks is in the project (`P2PNET_FACEPUNCH`) and the Steam client is running. Passwords, friends-only and private rooms are covered by `SteamAdmissionTests`. See [steam-mode.md](steam-mode.md#tests-for-steam-mode).

## What to run for each change

| Changed | Run |
|---|---|
| Server only | `dotnet test`; if join/membership behavior changed, Core tests too (they use the server) |
| Protocol/Core | `dotnet test` **and** Unity tests (must work on both runtimes) |
| Unity layer | Unity EditMode + PlayMode (and dotnet tests per AGENTS.md) |
| Source generator | generator tests + Unity EditMode |
| Docs code samples | compile them in the test host project in a temp folder, then delete |

## Server test fixture (`TestServerFactory`)

`WebApplicationFactory<Program>`. Defaults: app key `TestServerFactory.AppKey` (`test-app-key`), fixed signing key, rate limits 1000, UDP port 0.

```csharp
public class MyEndpointTests(TestServerFactory factory) : IClassFixture<TestServerFactory>
{
    [Fact]
    public async Task Me_ReturnsAccount()
    {
        using var client = factory.CreateClient();
        var login = await client.PostAsJsonAsync("/v1/auth/guest",
            new { appKey = TestServerFactory.AppKey, deviceId = "my-test-device-000001", displayName = "t" });
        var token = (await login.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("accessToken").GetString();
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", token);
        Assert.Equal(HttpStatusCode.OK, (await client.GetAsync("/v1/me")).StatusCode);
    }
}
```

- Custom config: `await using var f = new TestServerFactory("Production", new Dictionary<string, string?> { ... });` (internal ctor).
- DI overrides: `factory.WithWebHostBuilder(b => b.ConfigureServices(...))`.
- Client IP: `IStartupFilter` setting `RemoteIpAddress` like `ProxyTests.RemoteAddressFilter`.
- Startup failure: `Assert.ThrowsAny<Exception>(() => factory.CreateClient())`.
- Use unique device IDs per test (same account shares rate limits and membership).
- `RoomManagerTests` construct `RoomManager` directly with `ManualTimeProvider`.

## Core test fixtures

| Helper | Purpose |
|---|---|
| `InProcessServer` | server in-process: REST via TestServer, UDP on a real loopback ephemeral port; server disconnect timeout 2 s. Share via `IClassFixture` |
| `server.LoginAsync(deviceId, displayName)` | logged-in `LobbyClient` |
| `RoomFixture` | `HostRoom(device)`, `JoinAs(device, code)`, `WaitLinked(host, client, expectedLinkType)`, `NewConnection(links)`; disposes connections |
| `TestLoop.Until(condition, description, pollers, timeout)` | pump pollers (`session.Update`, `connection.Poll`) until true; default 10 s; throws `TimeoutException(description)` |
| `TestLoop.For(duration, connections)` | pump for a fixed time |
| `ToyGame` (Prediction) | deterministic game: `MoveInput`, `Avatar`, `Ball` |
| `ToyObject`, `ToySpawner` (Replication) | replication test objects |

```csharp
public sealed class MyTests(InProcessServer server) : IClassFixture<InProcessServer>, IDisposable
{
    private readonly RoomFixture _room = new(server);
    public void Dispose() => _room.Dispose();

    [Fact]
    public async Task Guest_Joins_AndLinksDirectly()
    {
        var (host, code) = await _room.HostRoom("my-host-device-000001");
        var guest = await _room.JoinAs("my-guest-device-00001", code);
        _room.WaitLinked(host, guest, LinkType.DirectInternal);
        Assert.Equal(2, host.Room.PlayerCount);
    }
}
```

Session tests build `NetworkSession`s and pass `session.Update` as pollers (see `HostMigrationTests`, `SessionReplicationTests`).

### Network conditions in tests

- Use `LinkSettings.SimulatedLatencyMs/JitterMs/LossPercent` (game data only; reliable delayed in order, never dropped).
- Never `TransportSettings.SimulateLatency/SimulatePacketLoss` (broken in NuGet release DLL).
- Punch failure: `LinkSettings.SuppressPunchForTesting = true`; relay only: `ForceRelay = true`.
- Clocks: `ManualTimeSource` via `ITimeSource`.

## Generator test harness

`GeneratorHarness.Run(source)` → `GeneratorDiagnostics`, `Errors`, `GeneratedText`, `Load()`; reflection helpers; `TestSerialize()`/`TestDeserialize(bytes)`. `DiagnosticTests` uses `AssertDiagnostic(result, "P2PN00x", "message part")` (also asserts a location). Update `GeneratorHarness.Stubs` when Unity APIs used by generated code change.

## Unity test assemblies

| asmdef | Platforms | Notes |
|---|---|---|
| `P2PNet.Tests.EditMode` | Editor | refs `P2PNet.Editor`, LiteNetLib, Shared |
| `P2PNet.Tests.PlayMode` | all | refs LiteNetLib, Shared |
| `P2PNet.Tests.Shared` | all (runtime) | test MonoBehaviours, compiled only with `UNITY_INCLUDE_TESTS` |

Test MonoBehaviours must live in `Tests/Shared` (Editor-only assembly → `AddComponent` fails) and file name must equal class name. Existing: `TestCosmeticBehaviour`, `TestCounterBehaviour`, `TestGeneratedBehaviour`, `TestKinematicMover`, `TestMoverBehaviour`, `TestPositionBehaviour`.

## Unity test runner (`scripts/unity-test.sh`)

```
scripts/unity-test.sh [EditMode|PlayMode|All] [--project PATH] [--filter NAME] [--batchmode] [--timeout SEC] [--with-server]
```

1. Build the source generator in Release (incremental) to refresh the package DLL.
2. Pick editor: `--project` → `P2PNET_UNITY_PROJECT` → running editor (via `unity status`) whose `Packages/manifest.json` contains `com.bonobo.p2pnet`.
3. `AssetDatabase.Refresh`, wait for compilation. Compile errors → print and **exit 2**.
4. Run tests asynchronously (`run_tests`), poll `test_status`. Failures → **exit 1** with messages and stacks. Success → exit 0.
5. No running editor → batchmode on the repo's `unity/` project (`--batchmode` forces it; fails if the same project is open in an editor).

- Requires Unity CLI (`export PATH="$HOME/.unity/bin:$PATH"`) and `com.unity.pipeline` in the host project. Installed CLI 1.0.0-beta.8 lacks `--caller`, `--skill`, `--result-only`; use `--format json`.
- Domain-reload-disabled host: running PlayMode twice yields "0 tests"; the runner detects this, calls `RequestScriptReload`, and reruns.
- Stale CS errors in the editor console (from mid-write auto-compiles) can be ignored; real state is `console_status` → `groundTruth.compilationFailed`.

### --with-server

- Builds the server (Debug) and runs it at REST `127.0.0.1:18080`, UDP `19050`, `Udp:PublicHost=127.0.0.1`, rate limits 1000; log `unity-logs/test-server.log`; stopped afterwards.
- Reuses an already-running server on those ports.
- Ports are duplicated in `unity_test.py` (`TEST_SERVER_*`) and `Tests/PlayMode/CoreBot.cs` (`TestServer`) — change both together.
- Without a server, server-dependent PlayMode tests end as Ignored via `TestServer.Require()`.

## PlayMode helpers

| Helper | File | Purpose |
|---|---|---|
| `TestServer` | `CoreBot.cs` | test server address/app key, `Require()` |
| `CoreBot` | `CoreBot.cs` | Core-based bot peer (host or client) with hand-written layouts/RPCs matching test behaviours (`BotMover`, `BotGenerated`, `BotBody`) |
| `TestGameCallbacks` | `TestGameCallbacks.cs` | records join/leave/shutdown reason/scene/migration; spawns avatar per participant; fixed input |
| `NetworkManagerPlayModeTests.CreateManager()` | `NetworkManagerPlayModeTests.cs` | test manager + templates (mover 100, generated 101, body 102) |
| `CreatePeer(name, template)` | `.Presentation.cs` | extra Unity peer (Unity↔Unity) |
| `WaitFor(condition, what)`, `WaitTask(task, what)` | `NetworkManagerPlayModeTests.cs` | pump bots while yielding frames; default 20 s |
| `TestSceneManager` | `.Scenes.cs` | runtime-created scenes without Build Settings |

## PlayMode pitfalls

- Move template GameObjects to `DontDestroyOnLoad` and keep them inactive; otherwise the host treats them as scene objects.
- Each peer needs a distinct device ID (`manager.DeviceId = DeviceIdentity.NewDeviceId()`), or `Replaced` disconnects occur.
- `Physics.Simulate`/`simulationMode` are global; disable `SimulatePhysics` on all peers in multi-peer tests without physics.
- Tear down client peers before the host (host-first triggers migration that leaks into the next test).
- For regression tests, temporarily revert the fix and confirm the test fails.

## Verifying with player builds

Multi-instance behavior, PlayerPrefs, and build settings are not covered by editor tests; see [debugging-and-cli.md](debugging-and-cli.md#verifying-with-player-builds).
