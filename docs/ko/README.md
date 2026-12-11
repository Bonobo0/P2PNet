# P2PNet 문서

[English](../README.md)

P2PNet은 Unity 파티 게임(룸당 2~8명)을 위한 host-authoritative P2P 멀티플레이어 스택입니다. 서버는 로비와 연결 중개, Relay만 맡고, 게임 로직은 플레이어 중 한 명(호스트)이 돌립니다.

## 어디서부터 읽을까

| 이런 분이라면 | 먼저 읽을 문서 |
|---|---|
| 게임에 P2PNet을 붙이는 Unity 개발자 | [시작하기](guide/01-getting-started.md) → [핵심 개념](guide/02-concepts.md) → 필요한 장 |
| 서버를 배포하고 운영하는 사람 | [서버 운영](guide/11-server-operations.md) |
| 서버 없이 Steam으로 출시하려는 Unity 개발자 | [Steam 모드](guide/13-steam.md) |
| 문제가 생겼을 때 | [문제 해결](guide/12-troubleshooting.md) |
| P2PNet 자체를 고치거나 기능을 추가하는 개발자 | [개발 환경](dev/01-setup.md) → [코드 구조](dev/02-codebase.md) → [아키텍처](architecture.md) |

## 사용자 가이드 (`guide/`)

게임 개발자와 서버 운영자를 위한 사용법 문서입니다.

1. [시작하기](guide/01-getting-started.md): 서버 실행, 패키지 설치, 첫 씬 만들기, 두 플레이어로 테스트하기
2. [핵심 개념](guide/02-concepts.md): 토폴로지, 룸과 플레이어, Tick, 권한, 예측과 보간, 링크, 프레임 루프
3. [로비와 룸](guide/03-lobby-and-rooms.md): 로그인, 룸 생성/참가/빠른 참가/목록, 세션 콜백, 오류 처리
4. [네트워크 오브젝트](guide/04-network-objects.md): NetworkObject, 프리팹 등록, 스폰/제거, 권한 변경
5. [상태와 RPC](guide/05-state-and-rpc.md): NetworkBehaviour, `[Networked]`, `[Rpc]`, 직접 직렬화, 진단 코드
6. [입력과 예측](guide/06-input-and-prediction.md): 입력 정의와 전송, FixedUpdateNetwork, 예측 보정에 맞는 코드
7. [내장 컴포넌트](guide/07-components.md): NetworkTransform, NetworkRigidbody, NetworkAnimator, NetworkParticleSystem
8. [씬 전환](guide/08-scenes.md): LoadScene, 씬 오브젝트, 씬을 넘어 유지되는 오브젝트, 커스텀 씬 로더
9. [호스트 마이그레이션](guide/09-host-migration.md): 호스트가 나갔을 때 일어나는 일과 게임 코드가 할 일
10. [설정 레퍼런스](guide/10-configuration.md): NetworkConfig 전체 항목
11. [서버 운영](guide/11-server-operations.md): Docker 배포, 서버 설정 전체, 보안, 리버스 프록시, 외부 인증
12. [문제 해결](guide/12-troubleshooting.md): 증상별 원인과 해결, 디버깅 도구
13. [Steam 모드](guide/13-steam.md): 서버 없이 Steam 로비와 Steam Datagram Relay로 돌리기, 게임 프로젝트 적용 절차(Facepunch.Steamworks), 비밀번호와 친구 전용 룸, 초대, 한계
14. [텍스트·음성 채팅](guide/14-chat.md): NetworkTextChat, NetworkVoiceChat, 귓속말, 푸시 투 토크, 3D 음성, 다른 코덱
- [API 레퍼런스](guide/api-reference.md): 공개 타입과 멤버 요약

## 개발자 가이드 (`dev/`)

P2PNet 저장소에 기여하는 개발자를 위한 문서입니다. 코드 규칙은 [AGENTS.md](../../AGENTS.ko.md)에 있습니다.

1. [개발 환경](dev/01-setup.md): 필요한 도구, 빌드, 테스트, 테스트용 Unity 프로젝트 준비
2. [코드 구조](dev/02-codebase.md): 저장소 구성, 어셈블리 관계, 서브시스템별 파일 지도, 한 Tick의 흐름
3. [테스트](dev/03-testing.md): 테스트 계층, 테스트 인프라, Unity 테스트 실행기, 테스트 작성 패턴
4. [기능 확장](dev/04-extending.md): 메시지, REST 엔드포인트, 인증 provider, 생성기 타입, 컴포넌트를 추가하는 절차
5. [디버깅](dev/05-debugging.md): 로그, CLI 피어, 네트워크 조건 시뮬레이션, 통계, 빌드 검증
6. [릴리스](dev/06-release.md): 버전 정책, Source Generator DLL, 서버 이미지, 릴리스 전 점검

## 설계 문서

- [아키텍처](architecture.md): 구성 요소별 설계와 구현 결정, 측정값, 구현 현황
- [와이어 프로토콜](protocol.md): 패킷 형식과 REST API 본문

## AI 에이전트 문서 (`agents/`)

AI 코딩 에이전트와 RAG 검색용 문서입니다(영어). 기능 책임별로 나뉘어 있고, 파일마다 YAML front matter(`doc_id`, `keywords`, `source_paths`, `related`)가 있습니다. 시작점은 [agents/README.md](../agents/README.md)입니다. 동작을 바꾸면 위 문서와 함께 해당 `agents/` 문서도 고칩니다.

## 영어 원문

이 폴더는 [docs/](../README.md)의 영어 문서를 한국어로 옮긴 것입니다(`agents/` 제외). 영어 문서를 바꾸면 같은 변경에서 이 폴더의 해당 문서도 고칩니다.

## 검증 범위

문서에 적힌 동작은 저장소의 자동 테스트와 아래 환경에서 확인했습니다.

- macOS, Unity 6000.6.0f1 에디터, Mono 스크립팅 백엔드 macOS 빌드
- .NET SDK 10, 서버와 클라이언트가 같은 기기(loopback)
- 실제 게임 프로젝트: 서버 모드와 Steam 모드 모두 Windows, macOS, Linux 플레이어 빌드와 IL2CPP 빌드. Steam 모드는 4인 플레이와 초대
- 실제 NAT 환경에서의 홀펀칭(직접 연결), 인스턴스 슬롯(한 PC에서 빌드 여러 개 실행), Docker 이미지 빌드, 실제 리버스 프록시 뒤의 동작, Build Settings 씬을 로드하는 씬 전환
- 확인하지 않은 것:
  - Steam 모드의 초대 오버레이(테스트용 App ID에서는 뜨지 않음, [Steam 모드](guide/13-steam.md#알려진-한계와-검증-범위))
  - 실제 Steam에서의 Facepunch.Steamworks 어댑터(0.3), 실제 계정으로 하는 Steam 비밀번호·친구 전용·비공개 룸(가짜 Steam으로 테스트)
  - 실제 에디터에서의 음성 채팅 마이크 입력과 소리 재생(Core 클래스와 가짜 오디오로 테스트)
- 모바일(iOS/Android)은 지원 계획이 없습니다.
- 남은 과제 목록은 [README의 남은 과제](../../README.ko.md#남은-과제)에 있습니다.
