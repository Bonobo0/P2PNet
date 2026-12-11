# 6. 릴리스

[English](../../dev/06-release.md)

## 버전

| 대상 | 위치 | 현재 | 규칙 |
|---|---|---|---|
| Unity 패키지 | `unity/Packages/com.bonobo.p2pnet/package.json` `version` | 0.3.0 | 공개 API 변경을 기준으로 올립니다 |
| dotnet 어셈블리 | `Directory.Build.props` `Version` | 0.3.0 | 패키지 버전과 맞춥니다 |
| 프로토콜 | `Runtime/Protocol/ProtocolInfo.cs` `Version` | 1 | 첫 릴리스까지 1. 이후 호환되지 않는 와이어 변경마다 올립니다 |
| 서버 이미지 | 빌드할 때 태그 | - | 프로토콜 버전을 태그에 드러내면 운영이 쉽습니다 |

서버와 클라이언트는 프로토콜 버전이 같아야 연결됩니다(`ProtocolMismatch`). 서버를 먼저 올리고 클라이언트를 배포하는 식의 순차 배포를 하려면 호환 기간 동안 버전을 올리지 않는 변경으로 나누세요.

## Source Generator DLL

생성기 DLL은 빌드 산출물이지만 **저장소에 커밋합니다.** Unity 사용자는 dotnet 빌드 없이 패키지만 받기 때문입니다.

```bash
dotnet build dotnet/P2PNet.SourceGen -c Release   # → unity/Packages/com.bonobo.p2pnet/Runtime/Unity/Plugins/SourceGen/P2PNet.SourceGen.dll
```

- 생성기 소스를 바꿨으면 이 DLL도 같은 커밋에 넣습니다. `scripts/unity-test.sh`가 실행 전에 빌드하므로 테스트를 돌리면 최신이 됩니다.
- `P2PNet.SourceGen.dll.meta`는 건드리지 않습니다. `RoslynAnalyzer` 라벨과 모든 플랫폼 비활성 설정이 있어야 Unity가 분석기로만 씁니다.

## 바이너리(DLL) 패키지

게임 프로젝트에 P2PNet 소스를 두지 않을 때 씁니다. 소스 패키지 대신 컴파일된 DLL과 PDB만 담은 패키지를 게임 프로젝트의 `Packages/com.bonobo.p2pnet`(임베디드 패키지)에 넣습니다.

```bash
scripts/pack-unity-dll.sh                                   # → unity/Build/com.bonobo.p2pnet
scripts/pack-unity-dll.sh --install /path/to/GameProject    # 만들고 설치
scripts/pack-unity-dll.sh --skip-compile --install A B      # 방금 만든 Library 결과로 여러 프로젝트에 설치
```

- `unity/` 개발 프로젝트를 Unity 6000.3.28f1 batchmode, `-releaseCodeOptimization`으로 컴파일하고 `Library/ScriptAssemblies`의 `P2PNet.Protocol/Core/Unity`(Runtime)와 `P2PNet.Editor`(Editor 전용) DLL, PDB, 생성기 DLL(`Analyzers/`, RoslynAnalyzer 라벨)을 모읍니다. Unity가 직접 컴파일하므로 게임 프로젝트에서 소스로 컴파일되는 `LiteNetLib` 어셈블리와 참조가 맞습니다. 로그는 `unity-logs/pack-compile.log`입니다.
- PDB에는 소스 없이 파일 경로와 줄 번호만 들어갑니다. 스택 트레이스에 이 저장소의 파일:줄이 찍히므로, 저장소가 있는 기기에서는 그 경로로 원본을 찾아 디버깅합니다. DLL은 디컴파일할 수 있으므로 소스를 완전히 숨기려면 난독화가 따로 필요합니다. 출시 빌드는 IL2CPP로 만들면 플레이어에 IL이 남지 않습니다.
- DLL과 PDB의 메타 GUID는 스크립트에 고정돼 있습니다. **바꾸지 마세요.** 씬과 프리팹의 컴포넌트 참조가 `{fileID: MD4("s\0\0\0"+namespace+class) 앞 4바이트, guid: DLL GUID}`라서, GUID가 바뀌면 모든 참조가 Missing이 됩니다.
- `--install`은 소스 패키지에서 바이너리 패키지로 처음 옮길 때 필요한 일도 합니다. 패키지 폴더 밖을 가리키는 manifest의 `file:` 의존성을 지우고, 씬/프리팹/에셋의 P2PNet `.cs` 스크립트 참조를 DLL 클래스 참조로 바꾸고, asmdef의 P2PNet asmdef 참조를 지웁니다(DLL은 자동 참조이고, `overrideReferences` asmdef에는 `precompiledReferences`로 넣음). 이미 바이너리면 패키지 폴더만 바꿉니다. 설치 뒤에는 에디터에서 Package Manager를 다시 해석합니다(`Client.Resolve()` 또는 에디터 재시작).
- 런타임 어셈블리에 `#if UNITY_EDITOR`/플랫폼 define을 쓰면 에디터 기준으로 컴파일된 코드가 플레이어에 들어갑니다. 금지입니다(`AGENTS.md` Unity 계층 규칙).
- Steam 어댑터(`Runtime/Steam`, Facepunch.Steamworks)는 asmdef, 메타와 함께 **소스**로 들어갑니다(`copy_steam_source`). Facepunch는 플랫폼마다 어셈블리 이름이 달라서(`Facepunch.Steamworks.Win64/Win32/Posix`) 한 번 컴파일한 DLL로는 모든 데스크톱 대상을 맞출 수 없습니다. 게임 프로젝트가 빌드 대상의 Facepunch DLL로 어댑터를 컴파일합니다. P2PNet DLL은 자동 참조되므로 복사본의 asmdef에서는 P2PNet asmdef 참조를 뺍니다.
  - asmdef의 `defineConstraints`(`P2PNET_FACEPUNCH`) 때문에 Facepunch.Steamworks가 없는 프로젝트에서는 컴파일되지 않습니다. 심볼을 넣고 빼는 `FacepunchDefine`은 `P2PNet.Editor.dll`에 들어 있습니다.
  - 패키지를 만들 때 `unity/` 개발 프로젝트에 Facepunch.Steamworks가 없어도 됩니다.
- 테스트와 샘플(`Samples~`)은 바이너리 패키지에 들어가지 않습니다.

## 샘플

- 샘플 원본은 `Samples~/PartyDemo`입니다. `~` 폴더라 패키지 안에서는 컴파일되지 않습니다.
- `package.json`의 `samples`에 등록되어 Package Manager에서 Import합니다.
- 샘플을 고쳤으면 테스트 호스트 프로젝트에서 다시 Import해서 컴파일되는지 확인합니다.

## 서버 이미지

```bash
docker build -t p2pnet-server:<version> .
```

- 빌드 컨텍스트는 저장소 루트입니다. 서버가 참조하는 파일이 늘면(새 프로젝트 참조 등) `Dockerfile`의 COPY 목록과 `.dockerignore`를 같이 고칩니다. `.dockerignore`는 Unity 런타임/테스트/샘플 폴더를 빼고 `Runtime/Protocol`만 남깁니다.
- 저장소 개발 환경에는 Docker가 없어서 여기서는 `docker build`를 실행하지 않습니다. 이미지 빌드와 컨테이너 실행은 실제 게임 프로젝트의 배포에서 확인했습니다. 이미지를 새로 만들면 `/healthz`, 로그인, 룸 생성, UDP 참가를 확인하세요.

## 공개 저장소

개발은 비공개 저장소에서 하고, 공개 저장소 [Bonobo0/P2PNet](https://github.com/Bonobo0/P2PNet)에는 CI가 복사합니다. 공개 저장소에 직접 커밋하지 마세요. 다음 동기화 때 덮어씁니다.

- `.github/workflows/publish-public.yml`: 비공개 저장소의 `main`에 푸시될 때마다(수동 실행도 `main`에서만) 추적 중인 파일 전체를 공개 저장소 `main`에 커밋 하나로 올립니다. 비공개 저장소의 커밋 기록과 커밋 메시지는 옮기지 않습니다. 공개 쪽 커밋 메시지는 `Update to <버전> (<날짜>)`입니다. 커밋과 태그의 작성자는 저장소 소유자 계정이고 주소는 GitHub noreply 주소(`<id>+<owner>@users.noreply.github.com`)입니다.
- `.publicignore`: 공개 저장소로 보내지 않을 경로를 저장소 루트 기준으로 한 줄에 하나씩 적습니다.
- 버전 태그(`v*`)를 비공개 저장소에 푸시하면 같은 이름의 태그를 공개 저장소에 만듭니다. 태그 이름은 `package.json`의 버전과 같아야 합니다(`v0.3.0` ↔ `0.3.0`). 다르면 실패합니다. 태그 실행은 공개 `main`을 바꾸지 않습니다.
- `.github/workflows/release.yml`: 공개 저장소에서만 실행됩니다. 올라온 태그로 GitHub 릴리스를 만듭니다. 릴리스 노트는 비공개 저장소에 같은 태그의 릴리스가 있으면 그 본문이고, 없으면 태그 이름입니다. 노트를 넣으려면 태그만 푸시하지 말고 비공개 저장소에서 `gh release create <태그> --notes-file <파일>`로 태그와 릴리스를 같이 만드세요.

처음 한 번 설정할 것:

1. 키 쌍을 만듭니다: `ssh-keygen -t ed25519 -N "" -C p2pnet-publish -f p2pnet-publish`
2. 공개 저장소 Settings > Deploy keys에 `p2pnet-publish.pub`을 **Allow write access**로 등록합니다.
3. 비공개 저장소 Settings > Secrets and variables > Actions에 `PUBLIC_REPO_DEPLOY_KEY`라는 시크릿으로 `p2pnet-publish`(개인 키) 내용을 넣습니다.
4. 공개 저장소 이름이 `<소유자>/P2PNet`이 아니면 비공개 저장소의 Actions 변수 `PUBLIC_REPO`에 `소유자/이름`을 넣습니다.

시크릿이 없으면 워크플로가 오류로 끝납니다. Actions 탭에서 `publish-public`을 수동 실행(Run workflow)하면 현재 `main`을 다시 올립니다.

## 릴리스 전 점검

- [ ] `dotnet build P2PNet.sln` 경고 없이 성공
- [ ] `dotnet test P2PNet.sln` 전부 통과
- [ ] `scripts/unity-test.sh All --with-server` 전부 통과. PlayMode는 두 번 연속 돌려 안정성을 확인
- [ ] 생성기 Release DLL이 최신이고 커밋됨
- [ ] 테스트 호스트 프로젝트에서 샘플을 다시 Import하고 Play
- [ ] 플레이어 빌드를 두 개 띄워 룸 생성/참가/이동/이탈/호스트 이탈(마이그레이션) 확인
- [ ] Steam 모드: Steam 계정 두 개와 PC 두 대로 룸 생성/코드 참가/초대 참가/이동/호스트 이탈 확인
- [ ] 문서 갱신: 바뀐 동작의 사용자 가이드, `architecture.md`(구현 현황 표 포함), 와이어 변경이면 `protocol.md`, 새 규칙이면 `AGENTS.md`, 그리고 각 문서의 한국어 번역
- [ ] 버전 번호(`package.json`, `Directory.Build.props`, 필요하면 `ProtocolInfo.Version`)

## 아직 확인하지 않은 영역

릴리스 노트에 적거나, 해당 환경을 쓰기 전에 직접 확인해야 하는 것들입니다.

- Steam 모드: 초대 오버레이(테스트용 App ID에서는 뜨지 않았습니다). 초대 자체와 여러 계정 사이의 참가, SDR 게임 데이터 송수신, 호스트 교체는 실제 게임 프로젝트의 4인 플레이로 확인했습니다. 이 확인은 0.2.x의 Steamworks.NET 어댑터로 한 것입니다.
- 0.3부터의 Steam 모드: Facepunch.Steamworks 어댑터는 Facepunch.Steamworks에 대해 타입 검사까지 했고 실제 Steam에서는 돌려 보지 않았습니다. 방 비밀번호와 친구 전용·비공개 방은 가짜 Steam으로만 테스트했습니다.
- 음성 채팅: 실제 에디터나 플레이어에서의 마이크 입력과 소리 재생. 채팅 컴포넌트의 Unity 테스트는 아직 Unity에서 돌리지 않았습니다.

실제 NAT 환경의 홀펀칭, 인스턴스 슬롯, Docker 이미지 빌드, 실제 리버스 프록시 뒤의 동작, Build Settings 씬을 로드하는 씬 전환, 서버 모드와 Steam 모드의 Windows, macOS, Linux 플레이어 빌드와 IL2CPP 빌드는 실제 게임 프로젝트에서 확인했습니다. 모바일(iOS/Android)은 지원 계획이 없습니다. 전체 남은 과제는 [README의 남은 과제](../../../README.ko.md#남은-과제)에 있습니다.
