# 3. Testing

[한국어](../ko/dev/03-testing.md)

## Test layers

| Layer | Location | How to run | What it covers |
|---|---|---|---|
| Server | `server/tests/P2PNet.Server.Tests` | `dotnet test` | REST, authentication, rate limiting, proxy, room rules (unit), host selection |
| Protocol/Core | `dotnet/P2PNet.Core.Tests` | `dotnet test` | Serialization, control messages, lobby client, membership, links (direct/relay), replication, prediction, RPCs, scenes, migration. In-process server and real sockets |
| Source generator | `dotnet/P2PNet.SourceGen.Tests` | `dotnet test` | Compiling and running generated code, diagnostics |
| Unity EditMode | `Tests/EditMode` | `scripts/unity-test.sh EditMode` | Unity-side serialization, applying the generator, prefab IDs and the baker, component state, instance slots |
| Unity PlayMode | `Tests/PlayMode` | `scripts/unity-test.sh PlayMode --with-server` | NetworkManager with a real server and sockets: Unity↔Core bot, Unity↔Unity, physics, scenes, migration, presentation components |

What to run depending on what you changed:

- Server only: `dotnet test`. If you changed join/membership behaviour, the Core tests run too (the Core tests use the server).
- Protocol/Core: both `dotnet test` and the Unity tests. It must compile and work on both runtimes.
- The Unity layer: Unity EditMode + PlayMode.
- The generator: the generator tests and Unity EditMode (whether generated code compiles in real Unity).

## External-network test launcher

`scripts/external-test.sh` starts a development server on ports (18081/19051) different from the Unity test server (18080/19050) and connects Playit UDP and Cloudflare HTTPS tunnels. Installation, account linking and CLI verification are in [Server operations](../guide/11-server-operations.md#development-external-network-testing-playit-udp--cloudflare-https).

```bash
python3 -m unittest discover -s scripts/tests -v
```

The launcher tests verify UDP tunnel selection (local address/port, duplicates, PROXY protocol), port conflicts, termination of owned processes, and server cleanup when the HTTPS tunnel fails to start. Verification that uses the live services is separate: log in and create a room through the public HTTPS address, then check that two CLIs join through the public UDP address and exchange game data over the relay. Whether direct hole punching succeeds and whether a separate external device can connect are distinct from this verification.

## dotnet test infrastructure

### Server: `TestServerFactory`

A `WebApplicationFactory<Program>`. Default settings: app key `test-app-key`, a fixed signing key, rate limit 1000, UDP port 0 (a free port).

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
        var me = await client.GetAsync("/v1/me");
        Assert.Equal(HttpStatusCode.OK, me.StatusCode);
    }
}
```

- To change settings, create `new TestServerFactory("Production", new Dictionary<string, string?> { ... })` with `await using` (internal constructor).
- To change DI further, use `factory.WithWebHostBuilder(b => b.ConfigureServices(...))`. When a client IP is needed, set `RemoteIpAddress` the way `RemoteAddressFilter` (IStartupFilter) in `ProxyTests` does.
- Verifying startup failure: `Assert.ThrowsAny<Exception>(() => factory.CreateClient())`.
- Use a different device ID in every test. The same account shares rate limits and room membership.
- `RoomManagerTests` creates `RoomManager` directly without a server and manipulates time with `ManualTimeProvider`.

### Core: `InProcessServer`, `RoomFixture`, `TestLoop`

| Helper | Contents |
|---|---|
| `InProcessServer` | Starts the server in-process. REST through TestServer, UDP on a real free loopback port. Server connection timeout 2 seconds. Shared as an `IClassFixture` |
| `server.LoginAsync(deviceId, displayName)` | A logged-in `LobbyClient` |
| `RoomFixture` | `HostRoom(device)`, `JoinAs(device, code)`, `WaitLinked(host, client, expected)`, `NewConnection(links)`. Cleans up connections in `Dispose` |
| `TestLoop.Until(condition, description, pollers, timeout)` | Runs the pollers (`session.Update`, `connection.Poll`) until the condition becomes true. 10 seconds by default; on failure, `TimeoutException(description)` |
| `TestLoop.For(duration, connections)` | Runs for a fixed duration |
| `ToyGame` (Prediction) | A game for deterministic prediction tests: `MoveInput`, `Avatar`, `Ball` |
| `ToyObject`, `ToySpawner` (Replication) | Objects for replication tests |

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

Session tests create a `NetworkSession` and pass `session.Update` as a poller (see `HostMigrationTests`, `SessionReplicationTests`).

### Network conditions

- Use `LinkSettings.SimulatedLatencyMs`, `SimulatedJitterMs` and `SimulatedLossPercent`. They apply only to game data (direct/relay); reliable messages stay ordered and are never dropped.
- `TransportSettings.SimulateLatency`/`SimulatePacketLoss` (built into LiteNetLib) **do not work in the NuGet release DLL.** Do not use them.
- To imitate punch failure, set `LinkSettings.SuppressPunchForTesting = true` (punching never succeeds, as with a symmetric NAT); to use only the relay, `ForceRelay = true`.

### Steam mode: `FakeSteamNetwork`, `SteamWorld`

Steam mode is tested against an in-memory fake Steam, without real Steam. Neither a server nor sockets are used.

| Helper | Location | Contents |
|---|---|---|
| `FakeSteamNetwork`, `FakeSteamPlatform` | `Tests/Shared/FakeSteam.cs` (linked by Core.Tests) | An in-memory implementation of `ISteamPlatform`. It keeps a separate copy of the lobby per user and raises callbacks only inside `Poll()`. It also imitates ownership transfer and session requests/failures |
| `network.Disconnect(user, lobbyDelaySeconds)` | | A crash. With a delay, the situation where Steam removes the user from the lobby late |
| `network.DropFromLobbies(user)`, `BreakSession(user, remote)` | | Local Steam connection loss, a transient session failure |
| `network.OwnerPicker`, `PingBetween`, `UnreliableLossPercent`, `FailNextCreate` | | New owner selection, latency, loss, creation failure |
| `network.ForceLobbyData(lobby, key, value)` | | Changes lobby data bypassing the owner check (verifies defenses against tampered data) |
| `platform.HoldCallbacks`, `Available`, `OverlayEnabled` | | Delayed Steam responses, Steam not running, no overlay |
| `SteamWorld` | `Core.Tests/Steam/SteamWorld.cs` | A group of peers. `Host(name)`, `Join(name, host)`, `StartSession(peer)`, `Crash(peer)`, `Until(...)`, `Await(task)`, `AwaitError(task)` |
| `SteamPeer` | Same file | Event records (`Events`, `MembersLeft`, `Migrations`, `Closed`, `Received` ...) |

- All peers are polled in turn on one thread. Do not `await` lobby requests (Tasks); wait for them while polling with `world.Await(task)` (requests only make progress inside polling).
- The test settings use short intervals and timeouts (`SteamWorld.Settings`: re-evaluation 0.05 seconds, host timeout 1.5 seconds).
- To avoid assuming fake-Steam behaviour that differs from real Steam, things real Steam does not specify (the new owner after a crash) are tested for several cases with `OwnerPicker`.

### Generator: `GeneratorHarness`

- `GeneratorHarness.Run(source)`: compiles the user source and stubs (`UnityEngine` types, a `NetworkBehaviour` stub, a `NetConversions` stub) as C# 9 and runs the generator. Use `GeneratorDiagnostics`, `Errors`, `GeneratedText` and `Load()` (loads the assembly from memory) on the result.
- Reflection helpers read and write generated properties, and `TestSerialize()`/`TestDeserialize(bytes)` check round trips.
- `DiagnosticTests`: one `[Fact]` per diagnostic ID. `AssertDiagnostic(result, "P2PN00x", "part of the message")` also checks that there is a location.
- When you change the Unity-side API (the members of `NetworkBehaviour` for generated code, `NetConversions`), the stubs must change too.

## Unity tests

### Assemblies

| asmdef | Platform | Contents |
|---|---|---|
| `P2PNet.Tests.EditMode` | Editor | References `P2PNet.Editor`, LiteNetLib, Shared |
| `P2PNet.Tests.PlayMode` | All | References LiteNetLib, Shared |
| `P2PNet.Tests.Shared` | All (runtime) | Test MonoBehaviours. Compiled only with `UNITY_INCLUDE_TESTS` |

Test MonoBehaviours must go in `Tests/Shared`. `AddComponent` fails for a MonoBehaviour in an Editor-only assembly. A MonoBehaviour's file name and class name must match.

### Unity test runner

`scripts/unity-test.sh` (`scripts/unity_test.py`):

```
scripts/unity-test.sh [EditMode|PlayMode|All] [--project PATH] [--filter NAME] [--batchmode] [--timeout SEC] [--with-server]
```

1. Release build of the source generator (an incremental build, so fast when nothing changed). This brings the package's generator DLL up to date.
2. Editor selection: `--project` → the environment variable `P2PNET_UNITY_PROJECT` → a running editor whose `manifest.json` contains `com.bonobo.p2pnet`.
3. `AssetDatabase.Refresh`, then wait for compilation to finish. On compile errors, print them and exit with code 2.
4. Run the tests asynchronously and poll the status. On failures, exit with code 1 and print the failure messages and stacks.
5. With no running editor, run batchmode on the `unity/` project. `--batchmode` forces this; it does not run while the same project is open in an editor.

`--with-server`:

- Builds the server in Debug and starts it on REST `127.0.0.1:18080`, UDP `19050`, `Udp:PublicHost=127.0.0.1`, rate limit 1000, and stops it afterwards. The log is `unity-logs/test-server.log`.
- If a server is already running on those ports, it is used as is.
- These ports are written in both `TEST_SERVER_*` in `unity_test.py` and `TestServer` in `Tests/PlayMode/CoreBot.cs`.
- Without a server, PlayMode tests that need it end as Ignored in `TestServer.Require()`.

In a project with domain reload off, running PlayMode once and then again gives an empty test list (0 tests). The runner detects this, calls `RequestScriptReload` and runs once more.

Stale CS errors left in the editor console (from auto-compilation while files were being written) can be ignored. The runner checks the current compile state.

### PlayMode test helpers

| Helper | Location | Contents |
|---|---|---|
| `TestServer` | `CoreBot.cs` | Test server address and app key, `Require()` |
| `CoreBot` | `CoreBot.cs` | A bot peer built on Core. Can be host or client. Implements by hand the same state layout and RPCs as the Unity test behaviours |
| `TestGameCallbacks` | `TestGameCallbacks.cs` | Callback records (joins/leaves/shutdown reason/scenes/migration), spawns an avatar per participant, fixed input |
| `NetworkManagerPlayModeTests.CreateManager()` | `NetworkManagerPlayModeTests.cs` | A NetworkManager for tests and templates (mover 100, generated 101, body 102) |
| `CreatePeer(name, template)` | `.Presentation.cs` | Creates one more Unity peer (Unity↔Unity tests) |
| `WaitFor(condition, what)`, `WaitTask(task, what)` | `NetworkManagerPlayModeTests.cs` | Advances frames while running the bots. 20 seconds by default |
| `TestSceneManager` | `.Scenes.cs` | A scene loader that creates runtime scenes without Build Settings |
| `SteamModePlayModeTests.CreatePeer(name)` | `SteamModePlayModeTests.cs` | A NetworkManager with `Mode = Steam` and a fake Steam user. Runs without a server |
| `SteamworksLiveTests` | `SteamworksLiveTests.cs` | Checks against real Steam (Facepunch.Steamworks adapter). Ignored without the Facepunch DLLs or the Steam client. Covers only what works with one account |
| `ChatPlayModeTests` | `ChatPlayModeTests.cs` | `NetworkTextChat` and `NetworkVoiceChat` between two Steam-mode managers over fake Steam (capture off, frames sent with `Voice.SendFrame`) |

Things to watch out for when writing PlayMode tests:

- **Move template GameObjects to `DontDestroyOnLoad` and keep them inactive.** If one is in the active scene, the host picks it up as a scene object and spawns it when the session starts.
- **Use a different device ID per peer** (`manager.DeviceId = DeviceIdentity.NewDeviceId()`). With the same account the server disconnects the earlier connection.
- **`Physics.Simulate` and `Physics.simulationMode` are global.** With several Unity peers in one process, physics runs more than once. Tests that do not use physics turn `SimulatePhysics` off on every peer.
- **Shut down client peers before the host in TearDown.** If the host leaves first, a migration happens and affects the next test.
- For a regression test, temporarily remove the fix, confirm the test fails, then add it.

### Checking with a build

Problems the automated tests cannot catch (several instances of the same build, PlayerPrefs, real build settings) are checked with a player build. How is described in [chapter 5, Debugging](05-debugging.md#checking-with-a-player-build).
