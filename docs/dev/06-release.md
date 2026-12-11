# 6. Release

[한국어](../ko/dev/06-release.md)

## Versions

| Target | Location | Current | Rule |
|---|---|---|---|
| Unity package | `version` in `unity/Packages/com.bonobo.p2pnet/package.json` | 0.3.0 | Raised according to public API changes |
| dotnet assemblies | `Version` in `Directory.Build.props` | 0.3.0 | Kept equal to the package version |
| Protocol | `Version` in `Runtime/Protocol/ProtocolInfo.cs` | 1 | 1 until the first release. Afterwards raised for every incompatible wire change |
| Server image | Tag at build time | - | Showing the protocol version in the tag makes operations easier |

The server and client connect only when their protocol versions match (`ProtocolMismatch`). For a staged rollout, such as upgrading the server first and then shipping clients, split the work into changes that do not raise the version during the compatibility period.

## Source generator DLL

The generator DLL is a build output, but **it is committed to the repository**, because Unity users receive only the package, without a dotnet build.

```bash
dotnet build dotnet/P2PNet.SourceGen -c Release   # → unity/Packages/com.bonobo.p2pnet/Runtime/Unity/Plugins/SourceGen/P2PNet.SourceGen.dll
```

- If you changed the generator source, include this DLL in the same commit. `scripts/unity-test.sh` builds it before running, so running the tests brings it up to date.
- Do not touch `P2PNet.SourceGen.dll.meta`. The `RoslynAnalyzer` label and the disabled-on-every-platform setting are what make Unity use it only as an analyzer.

## Binary (DLL) package

Used when you do not want P2PNet source in the game project. Instead of the source package, a package containing only compiled DLLs and PDBs is placed in the game project's `Packages/com.bonobo.p2pnet` (an embedded package).

```bash
scripts/pack-unity-dll.sh                                   # → unity/Build/com.bonobo.p2pnet
scripts/pack-unity-dll.sh --install /path/to/GameProject    # build and install
scripts/pack-unity-dll.sh --skip-compile --install A B      # install the just-built Library output into several projects
```

- It compiles the `unity/` development project with Unity 6000.3.28f1 in batchmode with `-releaseCodeOptimization` and collects, from `Library/ScriptAssemblies`, the `P2PNet.Protocol/Core/Unity` (Runtime) and `P2PNet.Editor` (Editor-only) DLLs, the PDBs and the generator DLL (`Analyzers/`, RoslynAnalyzer label). Because Unity itself compiles them, the references match the `LiteNetLib` assembly that is compiled from source in the game project. The log is `unity-logs/pack-compile.log`.
- The PDBs contain only file paths and line numbers, no source. Stack traces show this repository's file:line, so on a machine that has the repository you can find the original through that path and debug. DLLs can be decompiled, so hiding the source completely requires separate obfuscation. Building the release with IL2CPP leaves no IL in the player.
- The meta GUIDs of the DLLs and PDBs are fixed in the script. **Do not change them.** Component references in scenes and prefabs are `{fileID: first 4 bytes of MD4("s\0\0\0"+namespace+class), guid: DLL GUID}`, so changing a GUID turns every reference into Missing.
- `--install` also does what is needed the first time a project moves from the source package to the binary package. It removes `file:` dependencies in the manifest that point outside the package folder, rewrites P2PNet `.cs` script references in scenes/prefabs/assets to DLL class references, and removes P2PNet asmdef references from asmdefs (the DLLs are auto-referenced, and for `overrideReferences` asmdefs they are added to `precompiledReferences`). If the project is already binary, only the package folder is replaced. After installing, re-resolve the Package Manager in the editor (`Client.Resolve()` or an editor restart).
- Using `#if UNITY_EDITOR`/platform defines in runtime assemblies puts code compiled for the editor into the player. This is forbidden (the Unity layer rules in `AGENTS.md`).
- The Steam adapter (`Runtime/Steam`, Facepunch.Steamworks) goes into the package as **source**, with its asmdef and metas (`copy_steam_source`). Facepunch has a differently named assembly per platform (`Facepunch.Steamworks.Win64/Win32/Posix`), so one compiled DLL cannot match every desktop target; the game project compiles the adapter against the Facepunch DLL of its build target. The asmdef's references to the P2PNet asmdefs are removed in the copy because the P2PNet DLLs are auto-referenced.
  - The asmdef's `defineConstraints` (`P2PNET_FACEPUNCH`) keep it out of projects without Facepunch.Steamworks. `P2PNet.Editor.dll` contains `FacepunchDefine`, which adds and removes the symbol.
  - The `unity/` development project does not need Facepunch.Steamworks to build the package.
- Tests and the sample (`Samples~`) are not included in the binary package.

## Sample

- The sample's source is `Samples~/PartyDemo`. It is a `~` folder, so it is not compiled inside the package.
- It is registered in `samples` in `package.json` and imported from the Package Manager.
- If you changed the sample, import it again in the test host project and check that it compiles.

## Server image

```bash
docker build -t p2pnet-server:<version> .
```

- The build context is the repository root. When the server references more files (a new project reference and so on), update the COPY list in the `Dockerfile` and `.dockerignore` together. `.dockerignore` excludes the Unity runtime/test/sample folders and keeps only `Runtime/Protocol`.
- The repository's development environment has no Docker, so `docker build` is not run here. The image build and running the container were confirmed in the deployment of a real game project. When you build a new image, check `/healthz`, login, room creation and UDP join.

## Public repository

Development happens in a private repository, and CI copies it to the public repository [Bonobo0/P2PNet](https://github.com/Bonobo0/P2PNet). Do not commit directly to the public repository; the next sync overwrites it.

- `.github/workflows/publish-public.yml`: on every push to `main` of the private repository (manual runs also only from `main`), it puts all tracked files on `main` of the public repository as a single commit. The private repository's commit history and commit messages are not carried over. The public commit message is `Update to <version> (<date>)`. The commit and tag author is the repository owner account with its GitHub noreply address (`<id>+<owner>@users.noreply.github.com`).
- `.publicignore`: paths not sent to the public repository, one per line, relative to the repository root.
- Pushing a version tag (`v*`) to the private repository creates a tag of the same name in the public repository. The tag name must equal the version in `package.json` (`v0.3.0` ↔ `0.3.0`); otherwise it fails. A tag run does not change public `main`.
- `.github/workflows/release.yml`: runs only in the public repository. It creates a GitHub release from the pushed tag. The release notes are the body of the release with the same tag in the private repository if there is one, and the tag name otherwise. To include notes, do not push just the tag; create the tag and release together in the private repository with `gh release create <tag> --notes-file <file>`.

One-time setup:

1. Create a key pair: `ssh-keygen -t ed25519 -N "" -C p2pnet-publish -f p2pnet-publish`
2. Register `p2pnet-publish.pub` under Settings > Deploy keys of the public repository with **Allow write access**.
3. Put the contents of `p2pnet-publish` (the private key) in a secret named `PUBLIC_REPO_DEPLOY_KEY` under Settings > Secrets and variables > Actions of the private repository.
4. If the public repository is not named `<owner>/P2PNet`, set the Actions variable `PUBLIC_REPO` of the private repository to `owner/name`.

Without the secret the workflow ends with an error. Running `publish-public` manually (Run workflow) from the Actions tab publishes the current `main` again.

## Pre-release checks

- [ ] `dotnet build P2PNet.sln` succeeds without warnings
- [ ] `dotnet test P2PNet.sln` all pass
- [ ] `scripts/unity-test.sh All --with-server` all pass. Run PlayMode twice in a row to check stability
- [ ] The generator Release DLL is up to date and committed
- [ ] Import the sample again in the test host project and Play
- [ ] Launch two player builds and check room creation/join/movement/leave/host leave (migration)
- [ ] Steam mode: with two Steam accounts and two PCs, check room creation/join by code/join by invite/movement/host leave
- [ ] Documentation updated: the user guide for changed behaviour, `architecture.md` (including the implementation status table), `protocol.md` for wire changes, `AGENTS.md` for new rules, and the Korean translations of each
- [ ] Version numbers (`package.json`, `Directory.Build.props`, and `ProtocolInfo.Version` if needed)

## Areas not yet verified

Things to mention in release notes, or to check yourself before using that environment.

- Steam mode: the invite overlay (it did not appear with the test App ID). Invites themselves, joining across several accounts, sending and receiving game data over SDR, and host changes were confirmed in four-player play in a real game project, with the 0.2.x Steamworks.NET adapter.
- Steam mode since 0.3: the Facepunch.Steamworks adapter has been type-checked against Facepunch.Steamworks but not run against real Steam. Room passwords and friends-only/private rooms are tested only with the fake Steam.
- Voice chat: microphone capture and audible playback in a real editor or player. The chat components' Unity tests have not been run in Unity yet.

Hole punching in real NAT environments, instance slots, the Docker image build, operation behind a real reverse proxy, scene changes that load Build Settings scenes, and Windows, macOS and Linux player builds and IL2CPP builds in server mode and Steam mode were confirmed in a real game project. There are no plans to support mobile (iOS/Android). The full list of remaining work is in [Remaining work in the README](../../README.md#remaining-work).
