# AGENTS.md

[한국어](AGENTS.ko.md)

P2PNet is a P2P multiplayer stack for Unity 6 party games. It consists of:

- A C# server: lobby REST, NAT hole punching coordination, UDP relay. It runs in Docker.
- The Unity package `com.bonobo.p2pnet`: a tick-based `[Networked]`/`[Rpc]` API.

The design is in [docs/architecture.md](docs/architecture.md) and the wire format is in [docs/protocol.md](docs/protocol.md). Read the relevant document before changing code.

- User documentation: [docs/guide/](docs/guide/) (usage for game developers and server operators)
- Developer documentation: [docs/dev/](docs/dev/) (build, code structure, tests, extension procedures, debugging, release)
- AI agent documentation: [docs/agents/](docs/agents/README.md) (split by functional responsibility, for RAG)
- Document index: [docs/README.md](docs/README.md)
- Korean translations: [README.ko.md](README.ko.md), [AGENTS.ko.md](AGENTS.ko.md), [docs/ko/](docs/ko/README.md)

## Repository layout

```
P2PNet.sln                         dotnet solution (the 8 projects below)
Directory.Build.props              shared MSBuild properties, Unity package path (P2PNetUnityPackageDir)
Directory.Packages.props           central NuGet version management (every version pinned)
server/src/P2PNet.Server/          ASP.NET Core minimal API + LiteNetLib UDP service (net10.0)
server/tests/P2PNet.Server.Tests/  server unit/integration tests (xUnit, WebApplicationFactory)
dotnet/P2PNet.Protocol/            shared protocol (netstandard2.1). Sources are linked from the Unity package
dotnet/P2PNet.Core/                engine-independent client Core (netstandard2.1). Sources are linked from the Unity package
dotnet/P2PNet.Core.Tests/          Protocol/Core tests + in-process server integration tests (net10.0)
dotnet/P2PNet.Cli/                 headless client (demo, bots), executable name p2pnet-cli
dotnet/P2PNet.SourceGen/           [Networked]/[Rpc] Roslyn source generator (netstandard2.0)
dotnet/P2PNet.SourceGen.Tests/     generator tests (compile + run on stubs, diagnostics)
unity/                             Unity 6.3 development project (batchmode fallback)
unity/Packages/com.bonobo.p2pnet/  the distributed UPM package (original Protocol/Core sources)
  Runtime/Protocol                 asmdef P2PNet.Protocol (noEngineReferences)
  Runtime/Core                     asmdef P2PNet.Core (noEngineReferences, references LiteNetLib)
  Runtime/Unity                    asmdef P2PNet.Unity (NetworkManager, NetworkObject, NetworkBehaviour ...)
  Runtime/Unity/Components         NetworkTransform, NetworkRigidbody, NetworkAnimator, NetworkParticleSystem
  Runtime/Unity/Plugins/SourceGen  generator DLL (copied by the Release build, committed)
  Runtime/Core/Steam               Steam mode logic (ISteamPlatform, SteamLobbyClient, SteamRoomConnection). No Steamworks reference
  Runtime/Core/Chat                TextChat, VoiceChat, voice codec/jitter buffer/resampler (extension messages 70/71, no session needed)
  Runtime/Unity/Chat               NetworkTextChat, NetworkVoiceChat, VoiceAudioOutput
  Runtime/Steam                    asmdef P2PNet.Steam (Facepunch.Steamworks adapter FacepunchSteamPlatform. Compiled only with P2PNET_FACEPUNCH)
  Editor/FacepunchDefine.cs        adds/removes P2PNET_FACEPUNCH when Facepunch.Steamworks DLLs are present
  Editor/                          asmdef P2PNet.Editor (prefab table baker, menus)
  Tests/EditMode, Tests/PlayMode   Unity tests
  Tests/Shared                     test MonoBehaviours (asmdef P2PNet.Tests.Shared, a runtime assembly)
  Samples~/PartyDemo               sample (imported from the Package Manager. A ~ folder, so it is not compiled inside the package)
scripts/unity-test.sh              Unity test runner (scripts/unity_test.py)
scripts/pack-unity-dll.sh          binary (DLL) package build and installation into a game project (scripts/pack_unity_dll.py)
docs/                              architecture (architecture.md), protocol (protocol.md), user guide (guide/), developer guide (dev/), Korean translations (ko/)
Dockerfile, docker-compose.yml     server image (build context = repository root), .env.example = configuration example
README.md                          user-facing introduction, installation, deployment
```

**The original Protocol/Core sources live in `unity/Packages/com.bonobo.p2pnet/Runtime/{Protocol,Core}`.** The csproj files of `dotnet/P2PNet.Protocol` and `dotnet/P2PNet.Core` only link those files with `<Compile Include>`. Create new files on the Unity package side; they are then included in the dotnet build automatically.

## Build and test

```bash
dotnet build P2PNet.sln
dotnet test P2PNet.sln
dotnet run --project server/src/P2PNet.Server      # REST :8080, UDP :9050
dotnet run --project dotnet/P2PNet.Cli -- --help
scripts/unity-test.sh EditMode                      # or PlayMode, All
scripts/unity-test.sh All --with-server             # starts a server (:18080/:19050) for the PlayMode integration tests
```

### Unity tests (a running editor is preferred)

`scripts/unity-test.sh` runs the tests in an already running editor through the Unity CLI (`unity`, `~/.unity/bin`) and `com.unity.pipeline`.

1. It finds the editor with `unity status`. The target is an editor whose `Packages/manifest.json` contains `com.bonobo.p2pnet`.
2. It runs `AssetDatabase.Refresh` and waits for compilation to finish. On compile errors it prints them and exits with code 2.
3. It runs `run_tests` asynchronously and polls `test_status`. If a test fails it exits with code 1.

- With several editors, pick one with `--project <path>` or `P2PNET_UNITY_PROJECT`.
- With no running editor it runs batchmode on the `unity/` project. `--batchmode` forces this. Batchmode and the DLL package build need the environment variable `UNITY_PATH` (path of the editor executable). Batchmode does not run while the same project is open in an editor.
- Facepunch.Steamworks is not a UPM package and is not committed. To compile the Steam adapter, copy the release's `Unity` folder into `Assets/Plugins/Facepunch` of the project (ignored by git in `unity/`) and create `steam_appid.txt` (480) in the project root or set `NetworkConfig.SteamAppId`. `SteamworksLiveTests` only run when the adapter is compiled and the Steam client is running and logged in; otherwise they are Ignored.
- The current test host editor is `/path/to/multi-test`. Its manifest references the package by a `file:` path and sets up the OpenUPM scoped registry and `testables`. Enter Play Mode Options has both domain and scene reload turned off (3).
- Manual test scene: `Assets/P2PNetTest/Scenes/P2PNetTest.unity` in multi-test (Build Settings index 0). The scene contains NetworkManager + PartyDemoGame/LobbyUI, 8 scene-object boxes and an FX pad (`Assets/P2PNetTest/Scripts/FxPad.cs`: the host drives NetworkAnimator/NetworkParticleSystem by the number of players on the pad), and the host spawns players from `Prefabs/TestPlayer.prefab`. These files are outside the repository and are not committed.
- The installed CLI version (1.0.0-beta.8) does not support the `--caller`, `--skill` and `--result-only` flags. Use `--format json`.
- `--with-server` starts the server on REST `127.0.0.1:18080`, UDP `19050` (log `unity-logs/test-server.log`) and stops it afterwards. PlayMode tests that need the server end as Ignored (skipped) when it is not running. The ports are written in both `TEST_SERVER_*` in `unity_test.py` and `TestServer` in `Tests/PlayMode/CoreBot.cs`.
- The test host project has Domain Reload off, so after one PlayMode run the next run has an empty test list (0 tests). When the script detects this it calls `RequestScriptReload` and runs once more.
- Stale CS errors left in the editor console (from auto-compilation while files were being written) can be ignored. Judge the current compile state by `groundTruth.compilationFailed` in `console_status`.
- To check the sample in the editor, import it with `Sample.FindByPackage("com.bonobo.p2pnet", "")` (`OverridePreviousImports`). The test host project has a copy at `Assets/Samples/P2PNet/0.1.0/Party Demo`. After editing `Samples~` you must import again for the change to appear.

When you change Unity-side code, run both the dotnet tests and the Unity tests. Protocol/Core must compile and work on both runtimes (Mono/IL2CPP and .NET 10).

## Code rules

### Protocol / Core (Unity package Runtime/Protocol, Runtime/Core)
- Stick to **C# 9 and .NET Standard 2.1**. `LangVersion 9.0` is pinned in the csproj. Do not use file-scoped namespaces, `record struct`, raw strings, required members or primary constructors.
- `UnityEngine` must not be referenced (asmdef `noEngineReferences`). Use the project's own types such as `NetVector3` and `NetQuaternion` for engine types and convert in the Unity layer.
- Do not use `System.Text.Json` or reflection-based serialization (IL2CPP stripping problems). JSON goes through Core's own parser.
- `Nullable` is off. Use the block form `namespace P2PNet { ... }`.
- Received data is untrusted. Read with `BitReader` and check length and count limits. Invalid input is a `ProtocolException`, and the receiver drops that packet.
- Keep allocations down. Write with `BitWriter.Rent()`/`Return()`, and avoid LINQ and closures on the tick path.
- LiteNetLib events are processed with `PollEvents()` on the caller's thread. Core does not assume thread safety.
- `InternalsVisibleTo` is managed in `Runtime/*/AssemblyInfo.cs`. Do not put it in a csproj.

### Unity layer (Runtime/Unity)
- The structure and frame loop are in chapter 7 of `docs/architecture.md`. Object state uses a length-prefixed layout per behaviour (`docs/protocol.md` 6.1).
- Behaviours that use `[Networked]`/`[Rpc]` must be partial. Components inside the package (NetworkTransform and so on) can use the generator too (the DLL is in the P2PNet.Unity folder).
- When calling user code (callbacks, behaviours), catch exceptions and only log them. Exceptions must not reach Core's tick/snapshot loop.
- Do not Dispose a socket while LiteNetLib events are being processed (inside `session.Update()`). Mark the cleanup and do it after `Update` returns.
- A MonoBehaviour's file name and class name must match. Test MonoBehaviours go in `Tests/Shared`, because AddComponent fails for ones in an Editor-only assembly.
- In edit mode `isActiveAndEnabled` is false, so check `enabled && gameObject.activeInHierarchy`.
- UnityWebRequest blocks plain HTTP by default. For a development server (http), `HttpBackend.Auto` uses HttpClient. In release builds, http addresses that are not loopback are not sent through HttpClient (`NetworkConfig.CreateHttpTransport`). Do not add a path that bypasses this check.
- Use `linearVelocity` (the Unity 6 name) for Rigidbody velocity.
- After changing a Transform directly on the tick path (BeforeTick, snapping, prediction rollback), call `Physics.SyncTransforms()` before FixedUpdateNetwork (Simulate in `NetworkManager.Objects.cs`). Without this call a kinematic `MovePosition` is cancelled every other tick (`UnityHost_KinematicMovePosition_AdvancesEveryTick`).
- Projects with Domain Reload off (Enter Play Mode Options) must be supported. Initialize static state in `[RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]`.
- The guest device ID (`NetworkManager.DeviceId`) must not collide between instances running at the same time. When the same account enters the same room, the server disconnects the earlier connection with `Replaced`. Desktop builds use `InstanceSlot` (listening on a loopback TCP port) to use a different key per instance. The editor is distinguished by a hash of the project path and does not use slots (a socket left over across a domain reload could change the editor's ID).
- Put `[NonSerialized]` on a MonoBehaviour's runtime state/cache fields (strings, arrays, initialization flags and so on). The editor serializes and restores private fields too when it recompiles scripts, so a null string becomes `""` and a null array becomes an empty array. In play mode with domain/scene reload off those values carry over and break objects placed in the scene (for example `DeviceId` becoming an empty string, or a `NetworkObject`'s behaviour list becoming an empty array).
- To use several Unity peers in a PlayMode test, create more NetworkManagers with `NetworkManagerPlayModeTests.CreatePeer` (Unity↔Unity example: `.Presentation.cs`). `Physics.Simulate` and `Physics.simulationMode` are global, so tests that do not use physics turn `SimulatePhysics` off on every peer. Shut down extra peers before the host in TearDown (if the host leaves first, a migration happens).
- Do not use `#if UNITY_EDITOR` or platform defines (`UNITY_STANDALONE` and so on) in runtime assemblies (Protocol/Core/Unity), because the binary package uses one compiled DLL in the editor and in every player. Decide with `Application.isEditor`/`Application.platform`; editor APIs are connected to static hooks in the runtime by `Editor/EditorRuntimeHooks.cs` (`[InitializeOnLoad]`) (for example `DefaultNetworkSceneManager.EditorPathLoader`).
- Sample input targets the Input System package and branches on `ENABLE_INPUT_SYSTEM` / `ENABLE_LEGACY_INPUT_MANAGER`. The test host project has only the new Input System enabled.

### Operating modes and Steam mode (Runtime/Core/Steam, Runtime/Steam)
- The operating mode is `NetworkConfig.Mode` (`Server` by default, `Steam`). The design is in chapter 9 of `docs/architecture.md`, the lobby data format in chapter 8 of `docs/protocol.md`, and the integration steps for a game project in `docs/guide/13-steam.md`.
- Shared code in `NetworkSession` and `NetworkManager` uses only `IRoomConnection`/`IRoomControl`/`IPeerLinks`. Do not use server-only types (`RoomConnection`, `ControlConnection`, `PeerLinkManager`) directly in the session layer. When you add a member to an interface, implement it on both the `RoomConnection` side and `SteamRoomConnection`.
- Steam mode logic lives in Core and uses only `ISteamPlatform`. Core and `P2PNet.Unity` do not reference Steamworks. Facepunch.Steamworks calls go only in `Runtime/Steam/FacepunchSteamPlatform.cs`.
- Rules for `ISteamPlatform` implementations: raise callbacks and events only inside `Poll()` (never directly inside the requesting call). Received message buffers must be array-backed. When you change the interface, update `FacepunchSteamPlatform` and `Tests/Shared/FakeSteam.cs` together.
- Call the Steam API only from the main thread. Awaits inside `SteamLobbyClient` use `.Inline()`. A plain await or `ConfigureAwait(false)` moves the continuation to the SynchronizationContext or the thread pool.
- Values read from lobby data are untrusted. Ignore malformed data (`SteamRoomState.TryParse`) and check limits. When you change the lobby data format, update chapter 8 of `docs/protocol.md` and `RoomState_RoundTrips_AndFormatIsStable` together.
- `SteamRoomConnection` does not patch state on each Steam callback; it looks at the current lobby state and reconciles to it (`Evaluate`). Add new behaviour the same way. Keep the event order the same as server mode (member left → host changed → member joined, link → `MemberJoined`).
- `defineConstraints` (`P2PNET_FACEPUNCH`)/`autoReferenced: false` in `P2PNet.Steam.asmdef`, `Editor/FacepunchDefine.cs` and `copy_steam_source` in `pack_unity_dll.py` (the adapter ships as source, because Facepunch has one assembly name per platform) keep projects without Facepunch.Steamworks from breaking. If you change them, re-check the three cases (DLLs and symbol present, DLLs removed, neither) in an empty project.
- Room admission (passwords, friends-only, private) is in `SteamRoomConnection.Admission.cs`; the host is the only gate. When you change the proof or the `p2p.pw`/`p2p.jp`/`p2p.f`/`p2p.deny` format, update protocol.md 8.3/8.5 and the pinned values in `SteamAdmissionTests`.
- Write Steam mode tests against the fake Steam (`FakeSteamNetwork`): `P2PNet.Core.Tests/Steam` (`SteamWorld`) for dotnet and `SteamModePlayModeTests` for Unity. Checks that need real Steam go in `SteamworksLiveTests` and must end as Ignored when Steam is not available.

### Source generator (dotnet/P2PNet.SourceGen)
- Pinned to netstandard2.0 and Microsoft.CodeAnalysis.CSharp **4.3.0** (the version Unity can load). Do not use newer Roslyn APIs (`ForAttributeWithMetadataName` and so on). Generated code must compile as C# 9.
- When you change the generator, update `Runtime/Unity/Plugins/SourceGen/P2PNet.SourceGen.dll` with `dotnet build dotnet/P2PNet.SourceGen -c Release` and commit the DLL as well. `scripts/unity-test.sh` does this build automatically before running. Do not touch the `.meta` (RoslynAnalyzer label, disabled on every platform).
- When you change the Unity-side API used by generated code (`NetworkBehaviour.SerializeNetworked/DeserializeNetworked/SendRpc/TryGetRpcMeta/InvokeRpc`, `NetConversions`), change the stubs in `P2PNet.SourceGen.Tests/GeneratorHarness.cs` too.
- When you add a new type encoding, update the table in `docs/architecture.md` 7.5 and the encoding in non-Unity peers such as the Core bot. The RPC ID rule (`RpcIds.Compute`) and the generator's `RpcIdOf` must always match.
- Once a diagnostic ID (P2PN001 and up) is used, its meaning does not change. Add a test in `DiagnosticTests` for each new diagnostic.

### Server (server/src)
- net10.0, nullable enabled, implicit usings, minimal API.
- Configuration comes from `appsettings*.json` and environment variables (in the `Auth__JwtSigningKey` form). Secrets do not go in code or the repository. In Production, startup fails when a required secret is missing.
- Compare passwords and tokens with `CryptographicOperations.FixedTimeEquals`. Generate random values with `RandomNumberGenerator`.
- Room state is protected by a per-room lock. The UDP polling thread and HTTP request threads access the same room concurrently.
- Reverse proxy settings are the `Proxy` section (`Http/ProxySupport.cs`, off by default). When on, only `X-Forwarded-For/Proto/Host` from `KnownProxies`/`KnownNetworks` and loopback are applied. `UseP2PNetProxySupport()` must come before authentication and the rate limiter. Do not add a setting that trusts every address (emptying `KnownIPNetworks` and the like); forged headers could then bypass the IP rate limit.
- When a server test needs a client IP, set `RemoteIpAddress` the way `RemoteAddressFilter` (IStartupFilter) in `ProxyTests` does.
- When the server references more files (a new project reference and so on), update the Dockerfile COPY list and `.dockerignore` together. `.dockerignore` excludes the Unity runtime/test/sample folders and keeps only `Runtime/Protocol` in the context.

### Common
- Package versions are pinned in `Directory.Packages.props`. Do not write versions in a csproj. LiteNetLib on the Unity side is pinned to `2.1.4` (OpenUPM).
- Identifiers are English. Code comments are Korean.
- Documentation is English. The Korean translations (`README.ko.md`, `AGENTS.ko.md`, `docs/ko/`) mirror the English files one to one; when you change an English document, update its Korean counterpart in the same change. `docs/agents/` has no Korean translation.
- Add tests for new behaviour. Verify network behaviour with an in-process server and real LiteNetLib sockets (loopback) where possible.
- When you change the protocol wire format, update `docs/protocol.md` too. `ProtocolInfo.Version` stays at 1 until the first release and is raised for every incompatible change after it.
- Inject network conditions (latency, jitter, loss) with `LinkSettings.Simulated*`. LiteNetLib's built-in simulation does not work in the NuGet release DLL.
- When you change the design, update `docs/architecture.md` in the same change. When user-visible behaviour (API, configuration, errors, server settings) changes, also update the relevant chapter in `docs/guide/` and `api-reference.md`. When an extension procedure or the test infrastructure changes, update `docs/dev/`. In every case, also bring the matching document in `docs/agents/` in line.
