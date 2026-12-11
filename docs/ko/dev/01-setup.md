# 1. 개발 환경

[English](../../dev/01-setup.md)

P2PNet 저장소를 빌드하고 테스트하는 방법입니다. 코드 규칙은 [AGENTS.md](../../../AGENTS.ko.md)에 있습니다.

## 필요한 도구

| 도구 | 버전 | 용도 |
|---|---|---|
| .NET SDK | 10.0 (검증: 10.0.401) | 서버, Protocol/Core 라이브러리, CLI, Source Generator, dotnet 테스트 |
| Unity | 6000.3.28f1 | Unity 패키지 개발과 테스트 |
| Python | 3 | `scripts/unity_test.py` (Unity 테스트 실행기) |
| Unity CLI (`unity`) | 1.0.0-beta.8에서 확인 | 실행 중인 에디터에서 테스트 실행(선택). `~/.unity/bin`에 설치 |
| Docker | 선택 | 서버 이미지 빌드 |

- Unity CLI가 없거나 실행 중인 에디터가 없으면, Unity 테스트는 저장소의 `unity/` 프로젝트로 batchmode를 실행합니다. 에디터 실행 파일 경로는 환경 변수 `UNITY_PATH`로 지정해야 합니다(예: `/Applications/Unity/Hub/Editor/<version>/Unity.app/Contents/MacOS/Unity`). 기본값은 없습니다.
- 설치된 Unity CLI 버전은 `--caller`, `--skill`, `--result-only` 플래그를 지원하지 않습니다. `--format json`을 쓰세요.

## 빌드

```bash
dotnet build P2PNet.sln
```

솔루션의 프로젝트:

| 프로젝트 | 대상 | 내용 |
|---|---|---|
| `server/src/P2PNet.Server` | net10.0 | 로비 REST + UDP 서버 |
| `server/tests/P2PNet.Server.Tests` | net10.0 | 서버 테스트(xUnit, WebApplicationFactory) |
| `dotnet/P2PNet.Protocol` | netstandard2.1, C# 9 | 공유 프로토콜. 소스는 Unity 패키지에서 링크 |
| `dotnet/P2PNet.Core` | netstandard2.1, C# 9 | 엔진 독립 클라이언트. 소스는 Unity 패키지에서 링크 |
| `dotnet/P2PNet.Core.Tests` | net10.0 | Protocol/Core 테스트 + 인프로세스 서버 통합 테스트 |
| `dotnet/P2PNet.Cli` | net10.0 | 헤드리스 클라이언트 `p2pnet-cli` |
| `dotnet/P2PNet.SourceGen` | netstandard2.0 | `[Networked]`/`[Rpc]` Roslyn Source Generator |
| `dotnet/P2PNet.SourceGen.Tests` | net10.0 | 생성기 테스트 |

- NuGet 패키지 버전은 `Directory.Packages.props`에서 중앙 관리합니다. csproj에는 버전을 쓰지 않습니다.
- `Directory.Build.props`의 `P2PNetUnityPackageDir`이 Unity 패키지 경로입니다.
- `dotnet build dotnet/P2PNet.SourceGen -c Release`는 생성기 DLL을 Unity 패키지의 `Runtime/Unity/Plugins/SourceGen/`에 복사합니다. Debug 빌드는 복사하지 않습니다.

## dotnet 테스트

```bash
dotnet test P2PNet.sln                                                     # 전체
dotnet test dotnet/P2PNet.Core.Tests --filter "FullyQualifiedName~MembershipTests"   # 일부
dotnet test server/tests/P2PNet.Server.Tests --filter "FullyQualifiedName~ProxyTests"
```

Core 테스트는 서버를 프로세스 안에 띄우고(REST는 TestServer, UDP는 실제 loopback 소켓) 실제 LiteNetLib 소켓으로 통신합니다. 따로 서버를 띄울 필요가 없습니다.

## 서버와 CLI 실행

```bash
dotnet run --project server/src/P2PNet.Server                 # REST :8080, UDP :9050 (Development)
dotnet run --project dotnet/P2PNet.Cli -- --help
```

CLI 두 개로 룸을 만들고 참가해 보기:

```bash
# 터미널 1
dotnet run --project dotnet/P2PNet.Cli -- create --profile alice
#   share code: K663VS
# 터미널 2
dotnet run --project dotnet/P2PNet.Cli -- join K663VS --profile bob --bot
```

`--profile`마다 다른 게스트 계정을 씁니다(`~/.p2pnet-cli/<profile>.device`). 같은 프로필로 두 개를 띄우면 같은 계정이라 먼저 들어간 쪽이 `Replaced`로 끊깁니다.

## Unity 테스트 호스트 프로젝트

패키지는 저장소의 `unity/Packages/com.bonobo.p2pnet`에 있습니다. 테스트는 이 패키지를 참조하는 Unity 프로젝트에서 돌립니다.

- 저장소의 `unity/` 프로젝트: batchmode 폴백용입니다.
- 별도 테스트 호스트 프로젝트(권장): 에디터를 띄워 두고 개발하는 프로젝트입니다. `Packages/manifest.json`을 다음처럼 설정합니다.

```json
{
  "scopedRegistries": [
    { "name": "OpenUPM", "url": "https://package.openupm.com", "scopes": ["com.revenantx.litenetlib"] }
  ],
  "testables": ["com.bonobo.p2pnet"],
  "dependencies": {
    "com.bonobo.p2pnet": "file:/절대경로/P2PNet/unity/Packages/com.bonobo.p2pnet",
    "com.revenantx.litenetlib": "2.1.4",
    "com.unity.test-framework": "1.8.0",
    "com.unity.inputsystem": "1.20.0",
    "com.unity.pipeline": "0.8.0-exp.1"
  }
}
```

- `testables`가 있어야 패키지의 테스트 어셈블리가 Test Runner에 나옵니다.
- Steam 어댑터(`P2PNet.Steam`)는 프로젝트에 Facepunch.Steamworks가 있을 때만 컴파일됩니다. [Facepunch.Steamworks 릴리스](https://github.com/Facepunch/Facepunch.Steamworks/releases)의 `Unity` 폴더를 `Assets/Plugins/Facepunch`에 복사하면 `Editor/FacepunchDefine.cs`가 `P2PNET_FACEPUNCH`를 넣습니다. 없어도 나머지는 컴파일되고, 가짜 Steam을 쓰는 테스트도 돕니다. 실제 Steam 테스트(`SteamworksLiveTests`)만 Ignore가 됩니다. 저장소의 `unity/` 프로젝트에서는 그 폴더를 git이 무시합니다.
- 실제 Steam 테스트를 하려면 프로젝트 루트에 `480`이 든 `steam_appid.txt`를 만들고(Facepunch는 만들지 않음) Steam 클라이언트에 로그인해 둡니다.
- `com.unity.pipeline`은 Unity CLI가 실행 중인 에디터에 명령을 보낼 때 필요합니다.
- **Enter Play Mode Options에서 도메인/씬 리로드를 끈 상태**로도 테스트하세요. 패키지는 이 설정을 지원해야 합니다(스크립트 재컴파일 뒤 런타임 필드가 되살아나는 문제가 이 설정에서만 드러났습니다).
- 샘플을 테스트 호스트에서 쓰려면 Package Manager에서 Party Demo를 Import합니다. `Samples~`를 고친 뒤에는 다시 Import해야 반영됩니다.

## Unity 테스트 실행

```bash
export PATH="$HOME/.unity/bin:$PATH"
scripts/unity-test.sh EditMode
scripts/unity-test.sh PlayMode --with-server
scripts/unity-test.sh All --with-server --filter Presentation
```

자세한 동작은 [3장 테스트](03-testing.md#unity-테스트-실행기)에 있습니다.

## 편집기

- 저장소에 `.vscode/` 설정이 있습니다.
- Unity 패키지의 C# 파일(Protocol/Core)은 dotnet 솔루션에서도 편집됩니다. 한쪽에서 고치면 양쪽에 반영됩니다(같은 파일).
- Unity 쪽 코드(`Runtime/Unity`)는 dotnet 솔루션에 없습니다. Unity 프로젝트에서 IDE를 열어 편집합니다.
