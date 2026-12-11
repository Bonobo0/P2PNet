# 1. Development environment

[한국어](../ko/dev/01-setup.md)

How to build and test the P2PNet repository. The code rules are in [AGENTS.md](../../AGENTS.md).

## Required tools

| Tool | Version | Purpose |
|---|---|---|
| .NET SDK | 10.0 (verified: 10.0.401) | Server, Protocol/Core libraries, CLI, source generator, dotnet tests |
| Unity | 6000.3.28f1 | Unity package development and tests |
| Python | 3 | `scripts/unity_test.py` (Unity test runner) |
| Unity CLI (`unity`) | Confirmed with 1.0.0-beta.8 | Running tests in a running editor (optional). Installed in `~/.unity/bin` |
| Docker | Optional | Building the server image |

- Without the Unity CLI or a running editor, Unity tests run batchmode on the repository's `unity/` project. The path of the editor executable must be given in the environment variable `UNITY_PATH` (for example `/Applications/Unity/Hub/Editor/<version>/Unity.app/Contents/MacOS/Unity`). There is no default.
- The installed Unity CLI version does not support the `--caller`, `--skill` and `--result-only` flags. Use `--format json`.

## Build

```bash
dotnet build P2PNet.sln
```

Projects in the solution:

| Project | Target | Contents |
|---|---|---|
| `server/src/P2PNet.Server` | net10.0 | Lobby REST + UDP server |
| `server/tests/P2PNet.Server.Tests` | net10.0 | Server tests (xUnit, WebApplicationFactory) |
| `dotnet/P2PNet.Protocol` | netstandard2.1, C# 9 | Shared protocol. Sources are linked from the Unity package |
| `dotnet/P2PNet.Core` | netstandard2.1, C# 9 | Engine-independent client. Sources are linked from the Unity package |
| `dotnet/P2PNet.Core.Tests` | net10.0 | Protocol/Core tests + in-process server integration tests |
| `dotnet/P2PNet.Cli` | net10.0 | Headless client `p2pnet-cli` |
| `dotnet/P2PNet.SourceGen` | netstandard2.0 | `[Networked]`/`[Rpc]` Roslyn source generator |
| `dotnet/P2PNet.SourceGen.Tests` | net10.0 | Generator tests |

- NuGet package versions are managed centrally in `Directory.Packages.props`. Do not write versions in a csproj.
- `P2PNetUnityPackageDir` in `Directory.Build.props` is the Unity package path.
- `dotnet build dotnet/P2PNet.SourceGen -c Release` copies the generator DLL to `Runtime/Unity/Plugins/SourceGen/` in the Unity package. A Debug build does not copy it.

## dotnet tests

```bash
dotnet test P2PNet.sln                                                     # everything
dotnet test dotnet/P2PNet.Core.Tests --filter "FullyQualifiedName~MembershipTests"   # a subset
dotnet test server/tests/P2PNet.Server.Tests --filter "FullyQualifiedName~ProxyTests"
```

The Core tests start the server in-process (REST through TestServer, UDP on a real loopback socket) and communicate over real LiteNetLib sockets. You do not need to start a server separately.

## Running the server and the CLI

```bash
dotnet run --project server/src/P2PNet.Server                 # REST :8080, UDP :9050 (Development)
dotnet run --project dotnet/P2PNet.Cli -- --help
```

Creating and joining a room with two CLIs:

```bash
# terminal 1
dotnet run --project dotnet/P2PNet.Cli -- create --profile alice
#   share code: K663VS
# terminal 2
dotnet run --project dotnet/P2PNet.Cli -- join K663VS --profile bob --bot
```

Each `--profile` uses a different guest account (`~/.p2pnet-cli/<profile>.device`). Starting two with the same profile uses the same account, so the one that entered first is disconnected with `Replaced`.

## Unity test host project

The package is in `unity/Packages/com.bonobo.p2pnet` in the repository. Tests run in a Unity project that references this package.

- The repository's `unity/` project: for the batchmode fallback.
- A separate test host project (recommended): a project you keep open in the editor while developing. Set up `Packages/manifest.json` like this.

```json
{
  "scopedRegistries": [
    { "name": "OpenUPM", "url": "https://package.openupm.com", "scopes": ["com.revenantx.litenetlib"] }
  ],
  "testables": ["com.bonobo.p2pnet"],
  "dependencies": {
    "com.bonobo.p2pnet": "file:/absolute/path/P2PNet/unity/Packages/com.bonobo.p2pnet",
    "com.revenantx.litenetlib": "2.1.4",
    "com.unity.test-framework": "1.8.0",
    "com.unity.inputsystem": "1.20.0",
    "com.unity.pipeline": "0.8.0-exp.1"
  }
}
```

- `testables` is required for the package's test assemblies to appear in the Test Runner.
- The Steam adapter (`P2PNet.Steam`) compiles only when Facepunch.Steamworks is in the project. Copy the `Unity` folder of a [Facepunch.Steamworks release](https://github.com/Facepunch/Facepunch.Steamworks/releases) into `Assets/Plugins/Facepunch`; `Editor/FacepunchDefine.cs` then adds `P2PNET_FACEPUNCH`. Without it everything else still compiles and the tests that use the fake Steam still run; only the real Steam tests (`SteamworksLiveTests`) become Ignored. In the repository's `unity/` project that folder is ignored by git.
- For the real Steam tests, create `steam_appid.txt` containing `480` in the project root (Facepunch does not create it) and run the Steam client logged in.
- `com.unity.pipeline` is needed for the Unity CLI to send commands to a running editor.
- Also test **with domain/scene reload turned off in Enter Play Mode Options**. The package must support this setting (the problem of runtime fields being restored after a script recompile only showed up with it).
- To use the sample in the test host, import Party Demo from the Package Manager. After editing `Samples~` you must import again for the change to appear.

## Running Unity tests

```bash
export PATH="$HOME/.unity/bin:$PATH"
scripts/unity-test.sh EditMode
scripts/unity-test.sh PlayMode --with-server
scripts/unity-test.sh All --with-server --filter Presentation
```

Details are in [chapter 3, Testing](03-testing.md#unity-test-runner).

## Editors

- The repository has `.vscode/` settings.
- The C# files of the Unity package (Protocol/Core) can also be edited from the dotnet solution. A change on one side shows up on both (they are the same files).
- Unity-side code (`Runtime/Unity`) is not in the dotnet solution. Open the IDE from the Unity project to edit it.
