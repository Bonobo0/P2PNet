#!/usr/bin/env bash
# P2PNet 바이너리(DLL) 패키지를 만들고 게임 프로젝트에 설치합니다.
# 사용법: scripts/pack-unity-dll.sh [--skip-compile] [--install PROJECT ...]
exec python3 "$(cd "$(dirname "${BASH_SOURCE[0]}")" && pwd)/pack_unity_dll.py" "$@"
