---
title: Release and versioning
doc_id: agents.dev.release
audience: ai-agent
layer: dev
summary: Version numbers and where they live (package.json, Directory.Build.props, ProtocolInfo.Version, image tag), compatibility rules, generator DLL commit policy, samples, Docker image build, the pre-release checklist, and areas not yet verified.
keywords: [release, version, package.json, Directory.Build.props, ProtocolInfo.Version, ProtocolMismatch, rolling deploy, source generator DLL, meta file, samples, Samples~, docker build, image tag, release checklist, unverified, IL2CPP, NAT, binary package, DLL package, pack-unity-dll, PDB, no source]
source_paths:
  - unity/Packages/com.bonobo.p2pnet/package.json
  - Directory.Build.props
  - unity/Packages/com.bonobo.p2pnet/Runtime/Protocol/ProtocolInfo.cs
  - Dockerfile
  - .dockerignore
  - scripts/pack_unity_dll.py
related: [agents.sourcegen, agents.server.ops, agents.dev.testing]
canonical_human_docs: [docs/dev/06-release.md]
---

# Release and versioning

## Version numbers

| Target | Location | Current | Rule |
|---|---|---|---|
| Unity package | `PKG/package.json` `version` | 0.3.0 | bump by public API changes |
| dotnet assemblies | `Directory.Build.props` `Version` | 0.3.0 | keep equal to package version |
| Protocol | `PKG/Runtime/Protocol/ProtocolInfo.cs` `Version` | 1 | stays 1 until first release; then bump per incompatible wire change |
| Server image | tag at build time | — | include protocol version in the tag for operability |

- Server and client must share the protocol version or connect fails with `ProtocolMismatch`.
- Rolling deploy (server first, then clients) requires splitting changes so the protocol version doesn't bump in the compatibility window.
- Game build compatibility (prefab IDs, state layouts, RPC IDs, scenes) is separate from the protocol version; rotating the app key per game version prevents mixing builds.

## Source generator DLL policy

```bash
dotnet build dotnet/P2PNet.SourceGen -c Release   # → PKG/Runtime/Unity/Plugins/SourceGen/P2PNet.SourceGen.dll
```

- The DLL is a build artifact but **committed** (Unity users get only the package).
- Commit it in the same change as generator source edits. `scripts/unity-test.sh` builds it before tests.
- Never edit `P2PNet.SourceGen.dll.meta` (RoslynAnalyzer label, all platforms disabled → analyzer-only).

## Binary (DLL) package

For game projects that must not contain P2PNet source. Build a package with compiled DLLs and PDBs only and embed it as `Packages/com.bonobo.p2pnet`.

```bash
scripts/pack-unity-dll.sh                                   # -> unity/Build/com.bonobo.p2pnet
scripts/pack-unity-dll.sh --install /path/to/GameProject
scripts/pack-unity-dll.sh --skip-compile --install A B
```

- Compiles the `unity/` dev project with Unity 6000.3.28f1 in batchmode with `-releaseCodeOptimization`, then copies `Library/ScriptAssemblies` `P2PNet.Protocol/Core/Unity` (Runtime, all platforms), `P2PNet.Editor` (Editor only), their PDBs, and the generator DLL (`Analyzers/`, RoslynAnalyzer label, applies to every assembly). Unity-compiled DLLs reference the game's source-compiled `LiteNetLib` assembly exactly. Log: `unity-logs/pack-compile.log`.
- PDBs carry paths and line numbers, not source. Stack traces point into this repository, so on a machine with the repo, agents read and fix the original source there, then rebuild and reinstall. DLLs can be decompiled; full protection needs obfuscation. Ship players with IL2CPP so no IL is in the build.
- DLL/PDB meta GUIDs are fixed in the script. **Never change them**: component references in scenes/prefabs are `{fileID: first 4 bytes of MD4("s\0\0\0"+namespace+class) as int32 LE, guid: DLL GUID}`.
- `--install` also migrates a project from the source package: removes a manifest `file:` dependency that points outside `Packages/com.bonobo.p2pnet`, rewrites P2PNet `.cs` script references in scenes/prefabs/assets to DLL class references, and removes P2PNet asmdef references (DLLs are auto-referenced; `overrideReferences` asmdefs get `precompiledReferences`). Afterwards re-resolve packages in the editor (`Client.Resolve()` or restart).
- Runtime assemblies must not use `#if UNITY_EDITOR` or platform defines (the DLL is compiled once).
- Tests and `Samples~` are not included.

## Samples

- Source in `PKG/Samples~/PartyDemo` (`~` folder: not compiled inside the package). Registered in `package.json` `samples`; imported via Package Manager.
- Files: `PartyDemoBootstrap.cs` (scene setup, templates, code-registered prefab IDs 1 player / 2 box), `PartyDemoGame.cs` (spawning, input, post-migration avatar recovery), `PartyPlayer.cs` (kinematic Rigidbody movement, `[Networked]` color, `[Rpc]` emote), `PartyInput.cs` (2-byte input), `PartyDemoLobbyUI.cs` (IMGUI lobby, shutdown reason, server URL field).
- After edits, re-import in the test host project and confirm compilation and Play.

## Server image

```bash
docker build -t p2pnet-server:<version> .
```

- Build context = repo root. When the server references more files, update `Dockerfile` COPY list and `.dockerignore` (which keeps only `Runtime/Protocol` from the Unity package).
- `docker build` and running the container were verified in a real game project deployment. After building a new image, check `/healthz`, login, room creation, UDP join.

## Pre-release checklist

- `dotnet build P2PNet.sln` with no warnings.
- `dotnet test P2PNet.sln` all green.
- `scripts/unity-test.sh All --with-server` all green; run PlayMode twice in a row for stability.
- Generator Release DLL current and committed.
- Re-import sample in the test host and Play.
- Two player builds: create/join/move/leave/host leave (migration).
- Docs updated: guide chapters for changed behavior, `docs/architecture.md` (including implementation status table), `docs/protocol.md` for wire changes, `AGENTS.md` for new rules, `docs/agents/` mirror.
- Versions: `package.json`, `Directory.Build.props`, `ProtocolInfo.Version` if needed.

## Not yet verified (state in release notes)

- Steam invite overlay (did not appear with the test App ID; invites themselves work).
- 0.3: the Facepunch.Steamworks adapter on real Steam (the real-Steam checks were done with the 0.2.x Steamworks.NET adapter), Steam room passwords and friends-only/private admission on real Steam, microphone capture and audible playback of voice chat, the Unity tests of the chat components.
- WebGL is unsupported (browsers cannot open UDP sockets). Mobile (iOS/Android) is not planned.

Verified in a real game project: hole punching on real NATs, instance slots, Docker image build, operation behind a real reverse proxy, loading real Build Settings scenes, server and Steam modes on Windows/macOS/Linux player builds and IL2CPP. Remaining work is tracked in the root `README.md` ("Remaining work").
