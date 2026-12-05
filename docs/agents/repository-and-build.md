---
title: Repository layout, assemblies, build and test commands
doc_id: agents.repository
audience: ai-agent
layer: cross-cutting
summary: Where every project and subsystem lives, which assembly references which, where Protocol/Core source of truth is, and the exact build, run, and test commands.
keywords: [repository layout, directory structure, solution, csproj, asmdef, assemblies, build, dotnet test, unity-test.sh, file map, source of truth]
source_paths:
  - P2PNet.sln
  - Directory.Build.props
  - Directory.Packages.props
  - dotnet/P2PNet.Protocol/P2PNet.Protocol.csproj
  - dotnet/P2PNet.Core/P2PNet.Core.csproj
  - scripts/unity-test.sh
  - scripts/unity_test.py
related: [agents.conventions, agents.dev.testing, agents.overview]
canonical_human_docs: [AGENTS.md, docs/dev/01-setup.md, docs/dev/02-codebase.md]
---

# Repository layout, assemblies, build and test commands

## Top-level directory structure

```
P2PNet.sln                         dotnet solution (8 projects)
Directory.Build.props              shared MSBuild props, Version, P2PNetUnityPackageDir (Unity package path)
Directory.Packages.props           central NuGet versions (all pinned; csproj files carry no versions)
Dockerfile, docker-compose.yml     server image (build context = repo root); .env.example = sample config
.dockerignore                      excludes Unity runtime/tests/samples, keeps only Runtime/Protocol
server/src/P2PNet.Server/          ASP.NET Core minimal API + LiteNetLib UDP service (net10.0)
server/tests/P2PNet.Server.Tests/  server unit/integration tests (xUnit, WebApplicationFactory)
dotnet/P2PNet.Protocol/            csproj only; links Protocol sources from the Unity package
dotnet/P2PNet.Core/                csproj only; links Core sources from the Unity package
dotnet/P2PNet.Core.Tests/          Protocol/Core tests + in-process server integration tests (net10.0)
dotnet/P2PNet.Cli/                 headless client, executable name p2pnet-cli (net10.0)
dotnet/P2PNet.SourceGen/           [Networked]/[Rpc] Roslyn source generator (netstandard2.0)
dotnet/P2PNet.SourceGen.Tests/     generator tests (compile against stubs, run, diagnostics)
unity/                             Unity 6.3 project used only as batchmode fallback for tests
unity/Packages/com.bonobo.p2pnet/  the shipped UPM package (source of truth for Protocol and Core)
  Runtime/Protocol                 asmdef P2PNet.Protocol (noEngineReferences)
  Runtime/Core                     asmdef P2PNet.Core (noEngineReferences, references LiteNetLib)
  Runtime/Unity                    asmdef P2PNet.Unity
  Runtime/Unity/Components         NetworkTransform, NetworkRigidbody, NetworkAnimator, NetworkParticleSystem
  Runtime/Unity/Lobby              UnityWebRequestHttpTransport
  Runtime/Unity/Plugins/SourceGen  generator DLL (produced by Release build, committed)
  Editor/                          asmdef P2PNet.Editor (prefab table baker, menus)
  Tests/EditMode, Tests/PlayMode   Unity tests
  Tests/Shared                     test MonoBehaviours (asmdef P2PNet.Tests.Shared, runtime assembly)
  Samples~/PartyDemo               sample, imported via Package Manager (not compiled inside the package)
scripts/unity-test.sh              Unity test runner wrapper for scripts/unity_test.py
scripts/pack-unity-dll.sh          binary (DLL) package build + install into game projects (scripts/pack_unity_dll.py)
scripts/external-test.sh           dev external-network test (Playit UDP + Cloudflare HTTPS tunnel)
docs/                              architecture.md, protocol.md, guide/, dev/, agents/ (this folder), ko/ (Korean translations)
```

## Source of truth for Protocol and Core code

The C# files for Protocol and Core live **only** in `unity/Packages/com.bonobo.p2pnet/Runtime/{Protocol,Core}`. `dotnet/P2PNet.Protocol` and `dotnet/P2PNet.Core` set `EnableDefaultCompileItems=false` and link those files with `<Compile Include>`.

- Create new Protocol/Core files inside the Unity package; the dotnet build picks them up automatically.
- Every such file must compile under both Unity (Mono/IL2CPP) and .NET 10, so it is restricted to C# 9 / .NET Standard 2.1.
- Editing a Protocol/Core file from the dotnet solution edits the same file Unity compiles.
- `Runtime/Unity` code is not part of the dotnet solution; edit it in a Unity project's IDE.

## Assembly dependency graph

```mermaid
flowchart BT
  LNL["LiteNetLib 2.1.4"]
  Protocol["P2PNet.Protocol"]
  Core["P2PNet.Core"]
  Unity["P2PNet.Unity"]
  Editor["P2PNet.Editor"]
  Game["Game asmdef / Assembly-CSharp"]
  Server["P2PNet.Server"]
  Cli["P2PNet.Cli"]
  SG["P2PNet.SourceGen (analyzer)"]
  Core --> Protocol
  Core --> LNL
  Unity --> Core
  Unity --> LNL
  Editor --> Unity
  Game --> Unity
  Server --> Protocol
  Server --> LNL
  Cli --> Core
  SG -. applies to assemblies referencing P2PNet.Unity .-> Game
```

- The server references only Protocol. Core is never shipped in the server image.
- `P2PNet.Core.Tests` references both Core and Server to run an in-process server.
- The generator DLL sits inside the `P2PNet.Unity` asmdef folder, so Unity applies it only to `P2PNet.Unity` and assemblies that reference it. It does not run on Protocol or Core.

### InternalsVisibleTo (managed in `Runtime/*/AssemblyInfo.cs`, never in csproj)

| Assembly | Exposes internals to |
|---|---|
| P2PNet.Protocol | P2PNet.Core, P2PNet.Unity, P2PNet.Server, P2PNet.Server.Tests, P2PNet.Core.Tests, P2PNet.Cli, P2PNet.Tests.EditMode, P2PNet.Tests.PlayMode |
| P2PNet.Core | P2PNet.Unity, P2PNet.Core.Tests, P2PNet.Cli, P2PNet.Tests.EditMode, P2PNet.Tests.PlayMode |
| P2PNet.Unity | P2PNet.Editor, P2PNet.Tests.EditMode, P2PNet.Tests.PlayMode |

## File map by subsystem

### Protocol files (`PKG/Runtime/Protocol`)

| File | Contents |
|---|---|
| `ProtocolInfo.cs`, `NetChannels.cs` | `ProtocolInfo.Version` (=1), channel numbers (Control=0, Game=1, Count=2) |
| `Enums.cs` | `Delivery`, `LinkType`, `ConnectKind`, `LeaveReason`, `DisconnectCode`, `ServerErrorCode` |
| `PlayerRef.cs`, `NetworkId.cs`, `Tick.cs` | identifiers, `ObjectFlags`, `ObjectMeta` |
| `Messages/MessageType.cs` | `MessageType` ranges, `MessageHeader` (type + epoch), `ProtocolLimits` |
| `Messages/ControlMessages.cs` | control messages, `ControlCodec`, `RoomMetadata`, `RelayHeader` |
| `Messages/ConnectData.cs` | LiteNetLib connect payload, `DisconnectData` |
| `Messages/SessionMessages.cs` | `HelloMessage`, `SessionInfoMessage`, `SceneMessages`, `SnapshotHeader`, `ClientInputHeader` |
| `Messages/SnapshotMessages.cs`, `InputMessages.cs`, `RpcMessages.cs` | `SnapshotCodec`, `ClientInputCodec`, `ClientObjectStateCodec`, `AuthorityRequestMessage`, `RpcHeader`, `RpcIds` |
| `Serialization/` | `BitWriter`, `BitReader`, `Quantization`, `ProtocolException` |
| `Math/` | `NetVector2`, `NetVector3`, `NetQuaternion` |

### Core files (`PKG/Runtime/Core`)

| File | Contents |
|---|---|
| `Lobby/LobbyClient.cs`, `LobbyModels.cs`, `HttpTransport.cs` | REST client, DTOs, `IHttpTransport`, `HttpClientTransport` |
| `Json/Json.cs` | reflection-free JSON parser (IL2CPP safe) |
| `IRoomConnection.cs` | mode-independent interfaces `IRoomConnection`, `IRoomControl`, `IPeerLinks` used by `NetworkSession` |
| `Steam/` | Steam mode: `ISteamPlatform`, `SteamLobbyData`, `SteamRoomState`, `SteamLobbyClient`, `SteamRoomConnection` (no Steamworks reference); adapter is `PKG/Runtime/Steam` (asmdef `P2PNet.Steam`) |
| `RoomConnection.cs` | server mode: bundles transport + control connection + links |
| `Room/ControlConnection.cs`, `RoomView.cs` | server control connection, local copy of room state |
| `Transport/P2PTransport.cs` | the single LiteNetLib `NetManager`, `TransportSettings` |
| `Links/PeerLinkManager.cs`, `.Negotiation.cs`, `PeerLinks.cs`, `LinkConditioner.cs` | link table + `LinkSettings`, punch→relay negotiation, `DirectLink`/`RelayLink`, network condition simulation |
| `Session/NetworkSession.cs` | session state machine, `Update` loop, Tick, receive dispatch, handshake, `SessionStats` |
| `Session/NetworkSession.Prediction.cs`, `Simulation.cs` | input, prediction, reconciliation, authority transfer, `ISimulation`, `INetworkInput`, `PredictionStats` |
| `Session/NetworkSession.Replication.cs` | Spawn/Despawn/SetAuthority, cleanup on leave |
| `Session/NetworkSession.Rpc.cs` | RPC routing |
| `Session/NetworkSession.Scene.cs` | scene transitions |
| `Session/NetworkSession.Migration.cs` | host migration, `SessionStopReason` |
| `Session/Clocks.cs`, `SessionSettings.cs` | `FixedStepClock`, `ClientTimeSync`, `InterpolationClock`, `SessionSettings`, `ITimeSource` |
| `Replication/` | `NetworkObjectRegistry`, `HostReplication`, `ClientReplication`, `INetworkObjectHandler`, `IObjectSpawner`, `IPredictionComparer` |
| `Rpc/RpcTypes.cs` | `RpcSources`, `RpcTargets`, `RpcChannel`, `RpcInfo`, `[Networked]`, `[Rpc]`, `INetworkStruct`, `IRpcHandler`, `RpcStats` |
| `Diagnostics/P2PLog.cs` | logging |

### Unity files (`PKG/Runtime/Unity`)

| File | Contents |
|---|---|
| `NetworkManager.cs` | lobby API, session lifecycle, callback dispatch, device ID, physics mode |
| `NetworkManager.Objects.cs` | spawn/despawn, Tick simulation (`ISimulation`), client object creation (`IObjectSpawner`), RPC handler, render |
| `NetworkManager.Scene.cs` | network scene loading, scene object binding |
| `NetworkObject.cs`, `NetworkBehaviour.cs` | per-behaviour state packing, prediction comparison, lifecycle callbacks, `IInterpolatedBehaviour`, `INetworkTickHooks` |
| `NetworkCallbacks.cs` | `INetworkCallbacks`, `NetworkCallbacks`, `ShutdownReason`, `NetworkInputSink`, `NetworkConnectException` |
| `NetworkConfig.cs` | config ScriptableObject, conversion to Core settings, `HttpBackend` |
| `NetworkPrefabTable.cs` | `NetworkPrefabTable`, `NetworkPrefabRegistry`, `NetworkPrefabId` |
| `NetworkSceneManager.cs` | `INetworkSceneManager`, `DefaultNetworkSceneManager` |
| `InstanceSlot.cs` | per-instance slot number for concurrent desktop builds |
| `NetConversions.cs` | Unity ↔ Net type conversion, BitWriter/BitReader extensions for Unity types |
| `Components/` | built-in sync components |

### Server files (`server/src/P2PNet.Server`)

| Path | Contents |
|---|---|
| `Program.cs`, `ServerComposition.cs` | service registration (`AddP2PNetServer`), middleware pipeline and endpoint mapping (`UseP2PNetServer`) |
| `Auth/` | `IAuthProvider`, `GuestAuthProvider`, `DisplayNames`, `AppKeyValidator`, `TokenService`, `SigningKeyProvider`, `AuthEndpoints`, `AuthOptions` |
| `Rooms/` | `RoomManager`, `Room`, `RoomMember`, `RoomEndpoints`, `RoomJanitor`, `RoomOptions`, `RoomSecurity` (codes, password hashing) |
| `Http/` | `ApiError`, `RateLimiting`, `ProxySupport` |
| `Udp/UdpServer.cs` | UDP background service, `UdpServerStats` |
| `Udp/UdpServer.Membership.cs` | ticket redemption, control messages, `HostSelector` |
| `Udp/UdpServer.Links.cs` | NAT introduction coordination (`PunchTicket`) |
| `Udp/UdpServer.Relay.cs` | relay router |
| `Udp/ControlSession.cs`, `TokenBucket.cs`, `UdpOptions.cs` | per-peer state, rate limiter, options |

### Source generator files (`dotnet/P2PNet.SourceGen`)

| File | Contents |
|---|---|
| `NetworkBehaviourGenerator.cs` | `Analyze`, `AnalyzeField`, `AnalyzeRpc`, code emission, property naming, `RpcIdOf` |
| `Codecs.cs` | per-type read/write snippets (`Codec.For`), `[Networked]` option validation |
| `Diagnostics.cs` | P2PN001–P2PN008 descriptors |

## Required tools

| Tool | Version | Purpose |
|---|---|---|
| .NET SDK | 10.0 (verified 10.0.401) | server, libraries, CLI, generator, dotnet tests |
| Unity | 6000.3.28f1 | Unity package development and tests |
| Python | 3 | `scripts/unity_test.py`, `scripts/external_test.py` |
| Unity CLI `unity` | verified 1.0.0-beta.8, in `~/.unity/bin` | drive a running editor (optional) |
| Docker | optional | server image |

The Unity editor executable path has no default: set `UNITY_PATH` (e.g. `/Applications/Unity/Hub/Editor/<version>/Unity.app/Contents/MacOS/Unity`) for batchmode tests and the DLL package build.

## Build commands

```bash
dotnet build P2PNet.sln
dotnet build dotnet/P2PNet.SourceGen -c Release   # also copies the generator DLL into PKG/Runtime/Unity/Plugins/SourceGen/
```

Debug builds of the generator do not copy the DLL.

## Run commands

```bash
dotnet run --project server/src/P2PNet.Server               # REST :8080, UDP :9050, Development env
dotnet run --project server/src/P2PNet.Server -- --urls http://127.0.0.1:18080 --Udp:Port=19050
dotnet run --project dotnet/P2PNet.Cli -- --help
dotnet run --project dotnet/P2PNet.Cli -- create --profile alice
dotnet run --project dotnet/P2PNet.Cli -- join K663VS --profile bob --bot
curl http://localhost:8080/healthz                          # {"status":"ok","protocol":1}
```

## Test commands

```bash
dotnet test P2PNet.sln
dotnet test dotnet/P2PNet.Core.Tests --filter "FullyQualifiedName~MembershipTests"
dotnet test server/tests/P2PNet.Server.Tests --filter "FullyQualifiedName~ProxyTests"
scripts/unity-test.sh EditMode
scripts/unity-test.sh PlayMode --with-server
scripts/unity-test.sh All --with-server --filter Presentation
python3 -m unittest discover -s scripts/tests -v           # external-test runner tests
```

Unity runner exit codes: 0 pass, 1 test failures, 2 compile errors. Full runner behavior: [testing.md](testing.md#unity-test-runner-scriptsunity-testsh).

## Unity test host project

Tests run in a Unity project that references the package. The maintainer's host is `/path/to/multi-test` (outside the repo, not committed). Its `Packages/manifest.json` needs:

```json
{
  "scopedRegistries": [
    { "name": "OpenUPM", "url": "https://package.openupm.com", "scopes": ["com.revenantx.litenetlib"] }
  ],
  "testables": ["com.bonobo.p2pnet"],
  "dependencies": {
    "com.bonobo.p2pnet": "file:/ABSOLUTE/PATH/unity/Packages/com.bonobo.p2pnet",
    "com.revenantx.litenetlib": "2.1.4",
    "com.unity.test-framework": "1.8.0",
    "com.unity.inputsystem": "1.20.0",
    "com.unity.pipeline": "0.8.0-exp.1"
  }
}
```

- `testables` exposes package test assemblies to the Test Runner.
- `com.unity.pipeline` lets the Unity CLI send commands to the running editor.
- The host project has Enter Play Mode Options with domain and scene reload both disabled. The package must work in this mode.
- Manual test scene: `Assets/P2PNetTest/Scenes/P2PNetTest.unity` (NetworkManager + PartyDemoGame/LobbyUI, 8 scene-object boxes, an FX pad, `Prefabs/TestPlayer.prefab`).
- Samples: re-import after editing `Samples~` (`Sample.FindByPackage("com.bonobo.p2pnet", "")` with `OverridePreviousImports`). The host's copy is at `Assets/Samples/P2PNet/0.1.0/Party Demo`.
