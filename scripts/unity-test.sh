#!/usr/bin/env bash
# Unity 테스트 실행기. 실행 중인 에디터(Unity CLI pipeline)를 먼저 쓰고, 없으면 batchmode로 폴백합니다.
# 사용법: scripts/unity-test.sh [EditMode|PlayMode|All] [--project PATH] [--filter NAME] [--batchmode]
exec python3 "$(cd "$(dirname "${BASH_SOURCE[0]}")" && pwd)/unity_test.py" "$@"
