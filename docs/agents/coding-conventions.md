---
title: Coding conventions by layer
doc_id: agents.conventions
audience: ai-agent
layer: cross-cutting
summary: Mandatory coding rules for Protocol/Core (C# 9, netstandard2.1, no UnityEngine), Unity layer, source generator, and server, plus shared rules on dependencies, tests, and documentation updates.
keywords: [coding rules, conventions, C# 9, netstandard2.1, LangVersion, IL2CPP, noEngineReferences, allocation, threading, NonSerialized, domain reload, Korean comments, documentation rules, UNITY_EDITOR, conditional compilation, EditorRuntimeHooks]
source_paths:
  - AGENTS.md
  - Directory.Packages.props
  - unity/Packages/com.bonobo.p2pnet/Runtime/Protocol/AssemblyInfo.cs
  - unity/Packages/com.bonobo.p2pnet/Runtime/Core/AssemblyInfo.cs
  - unity/Packages/com.bonobo.p2pnet/Editor/EditorRuntimeHooks.cs
related: [agents.repository, agents.dev.recipes, agents.dev.testing]
canonical_human_docs: [AGENTS.md]
---

# Coding conventions by layer

These rules come from `AGENTS.md` (canonical). Violating them usually breaks a build target that is not exercised by `dotnet build` alone (Unity Mono/IL2CPP), so follow them even when the dotnet build passes.

## Protocol and Core rules (`PKG/Runtime/Protocol`, `PKG/Runtime/Core`)

### Language level for Protocol and Core
- C# 9, .NET Standard 2.1. `LangVersion 9.0` is pinned in the csproj.
- Forbidden: file-scoped namespaces, `record struct`, raw string literals, `required` members, primary constructors.
- Use block namespaces: `namespace P2PNet { ... }`.
- `Nullable` is disabled.

### Engine independence
- Never reference `UnityEngine` (asmdef `noEngineReferences`). Use `NetVector2`, `NetVector3`, `NetQuaternion`; convert in the Unity layer (`NetConversions.cs`, `ToUnity()`/`ToNet()`).

### Serialization restrictions (IL2CPP)
- No `System.Text.Json`, no reflection-based serialization (IL2CPP stripping). Use Core's own JSON parser `Json/Json.cs`.

### Untrusted input handling
- Read received data only with `BitReader`. Bound every length and count (`ReadVarUIntBounded`, `maxBytes`, `maxLength`, `ProtocolLimits`).
- Malformed input throws `ProtocolException`; the receiver drops the packet and continues.

### Allocation on the Tick path
- Use `BitWriter.Rent()` / `BitWriter.Return(writer)` for writers.
- Avoid LINQ and closures on Tick paths.

### Threading in Core
- LiteNetLib events are handled on the caller's thread via `PollEvents()` (wrapped by `Poll()` / `session.Update()`). Core assumes single-threaded use and is not thread-safe.

### InternalsVisibleTo placement
- Declare in `Runtime/*/AssemblyInfo.cs`. Never in csproj.

## Unity layer rules (`PKG/Runtime/Unity`)

- Structure and frame loop: [unity-network-manager.md](unity-network-manager.md). Object state uses a per-behaviour length-prefixed layout ([protocol-messages.md](protocol-messages.md#unity-object-state-layout-state-bytes)).
- Behaviours that use `[Networked]` or `[Rpc]` must be `partial` (including enclosing types). Built-in components in the package may also use the generator, because the DLL is inside the `P2PNet.Unity` folder.
- Wrap every call into user code (callbacks, behaviour methods) in try/catch and only log. Exceptions must never propagate into Core's Tick or snapshot loops.
- Never dispose sockets while LiteNetLib events are being processed (inside `session.Update()`). Mark for cleanup and perform it after `Update` returns.
- A MonoBehaviour's file name must equal its class name. Test MonoBehaviours go in `Tests/Shared`; in an Editor-only assembly `AddComponent` fails.
- In edit mode `isActiveAndEnabled` is false; check `enabled && gameObject.activeInHierarchy` instead.
- UnityWebRequest blocks plain HTTP by default. `HttpBackend.Auto` uses HttpClient for `http://` URLs, except non-loopback `http://` in release builds (neither `Application.isEditor` nor `Debug.isDebugBuild`), which logs an error and uses UnityWebRequest. Do not add paths that bypass this check.
- Use `Rigidbody.linearVelocity` (Unity 6 name), not `velocity`.
- After changing Transforms directly on the Tick path (BeforeTick, snapping, prediction rollback), call `Physics.SyncTransforms()` before `FixedUpdateNetwork` (done in `NetworkManager.Objects.cs` `Simulate`). Removing it makes kinematic `MovePosition` cancel every other Tick (regression test `UnityHost_KinematicMovePosition_AdvancesEveryTick`).
- Support projects with Domain Reload disabled. Reset static state in `[RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]`.
- Guest device IDs (`NetworkManager.DeviceId`) must differ between concurrently running instances; the server disconnects the previous connection of the same account with `Replaced`. Desktop builds use `InstanceSlot` (loopback TCP port listen) to choose a per-instance key. The editor uses a project-path hash and no slot (a socket surviving a domain reload could change the editor's ID).
- Mark runtime state and cache fields on MonoBehaviours (strings, arrays, init flags) with `[NonSerialized]`. The editor serializes private fields across script recompiles and restores null strings as `""` and null arrays as empty arrays; with domain/scene reload disabled those values leak into play mode (seen as empty `DeviceId`, empty `NetworkObject` behaviour list).
- PlayMode tests with multiple Unity peers: create extra managers with `NetworkManagerPlayModeTests.CreatePeer` (example `.Presentation.cs`). `Physics.Simulate` and `Physics.simulationMode` are global, so tests that do not need physics disable `SimulatePhysics` on all peers. Tear down extra peers before the host (host leaving first triggers migration).
- No `#if UNITY_EDITOR` or platform defines (`UNITY_STANDALONE`, ...) in runtime assemblies (Protocol/Core/Unity). The binary package ships one compiled DLL for the editor and every player. Use `Application.isEditor` / `Application.platform`, and reach editor APIs through static hooks that `Editor/EditorRuntimeHooks.cs` (`[InitializeOnLoad]`) fills (e.g. `DefaultNetworkSceneManager.EditorPathLoader`).
- Sample input uses the Input System package with `ENABLE_INPUT_SYSTEM` / `ENABLE_LEGACY_INPUT_MANAGER` branches. The test host enables only the new Input System.

## Source generator rules (`dotnet/P2PNet.SourceGen`)

- Target netstandard2.0 with Microsoft.CodeAnalysis.CSharp pinned to **4.3.0** (the version Unity can load). Do not use newer Roslyn APIs such as `ForAttributeWithMetadataName`.
- Generated code must compile as C# 9.
- After changing the generator, run `dotnet build dotnet/P2PNet.SourceGen -c Release` to refresh `PKG/Runtime/Unity/Plugins/SourceGen/P2PNet.SourceGen.dll`, and commit the DLL. `scripts/unity-test.sh` does this build automatically. Never edit the DLL's `.meta` (RoslynAnalyzer label, all platforms disabled).
- If you change Unity-side APIs used by generated code (`NetworkBehaviour.SerializeNetworked/DeserializeNetworked/SendRpc/TryGetRpcMeta/InvokeRpc`, `NetConversions`), update the stubs in `dotnet/P2PNet.SourceGen.Tests/GeneratorHarness.cs`.
- When adding a type encoding, also update the encoding table in `docs/architecture.md` §7.5 and any non-Unity peer encoding (Core bots such as `CoreBot`). `RpcIds.Compute` (Protocol) and the generator's `RpcIdOf` must always produce identical IDs.
- Diagnostic IDs (P2PN001…) never change meaning once used. Every new diagnostic gets a test in `DiagnosticTests`.

## Server rules (`server/src`)

- net10.0, nullable enabled, implicit usings, minimal APIs.
- Configuration comes from `appsettings*.json` and environment variables (`Auth__JwtSigningKey` form). Never put secrets in code or the repo. In Production, missing required secrets must fail startup.
- Compare passwords and tokens with `CryptographicOperations.FixedTimeEquals`. Generate random values with `RandomNumberGenerator`.
- Protect room state with the per-room lock (`room.Sync`). The UDP polling thread and HTTP request threads access the same room concurrently. Methods named `...Locked` must be called with the lock held.
- Reverse proxy support is the `Proxy` section (`Http/ProxySupport.cs`, off by default). When on, only `X-Forwarded-For/Proto/Host` from `KnownProxies`/`KnownNetworks` and loopback are applied. `UseP2PNetProxySupport()` must run before authentication and the rate limiter. Never add a "trust everyone" option (for example clearing `KnownIPNetworks`); header spoofing would bypass IP rate limits.
- In server tests that need a client IP, set `RemoteIpAddress` like `ProxyTests`' `RemoteAddressFilter` (an `IStartupFilter`).
- Security-relevant misconfiguration must throw at startup, not be silently ignored.

## Shared rules for all layers

### Dependency versions
- Pin package versions in `Directory.Packages.props`; never put versions in csproj files. Unity-side LiteNetLib is pinned to `2.1.4` (OpenUPM).

### Language of comments and identifiers
- Identifiers are English. Code comments are Korean.
- Documentation is English. The Korean translations (`README.ko.md`, `AGENTS.ko.md`, `docs/ko/`) mirror the English files one to one; update the Korean counterpart in the same change. `docs/agents/` has no Korean translation and must be kept in sync with the human-facing docs.

### Tests for new behavior
- Add tests for new behavior. Verify network behavior with the in-process server and real LiteNetLib loopback sockets whenever possible.
- Inject network conditions with `LinkSettings.Simulated*`. LiteNetLib's built-in simulation (`TransportSettings.Simulate*`) does not work in the NuGet release DLL.
- When Unity-side code changes, run both dotnet tests and Unity tests. Protocol/Core must compile and behave identically on Mono/IL2CPP and .NET 10.

### Protocol versioning
- Wire format changes require updating `docs/protocol.md`. `ProtocolInfo.Version` stays 1 until the first release; after that, bump it for every incompatible change.

### Documentation update rules
- Design change → update `docs/architecture.md` in the same change.
- User-visible behavior change (API, settings, errors, server config) → update the relevant `docs/guide/` chapter and `docs/guide/api-reference.md`.
- Extension procedures or test infrastructure change → update `docs/dev/`.
- Any of the above → update the matching file in `docs/agents/`.

### Docker build context
- If the server starts referencing more files (new project references), update the `Dockerfile` COPY list and `.dockerignore` together.
