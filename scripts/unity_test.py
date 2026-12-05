#!/usr/bin/env python3
"""
P2PNet Unity 테스트 실행기.

기본 동작: Unity CLI(`unity`)와 com.unity.pipeline 패키지로 이미 실행 중인 에디터에 붙어서
  1) AssetDatabase.Refresh 로 패키지 변경분을 반영하고
  2) 컴파일이 끝날 때까지 기다린 뒤 컴파일 에러를 확인하고
  3) P2PNet 테스트 어셈블리를 실행해 결과를 출력합니다.

실행 중인 에디터를 찾지 못하면 저장소의 unity/ 프로젝트로 batchmode 실행에 폴백합니다.

사용법:
  scripts/unity_test.py [EditMode|PlayMode|All] [--project PATH] [--filter NAME] [--batchmode] [--timeout SEC] [--with-server]

--with-server: PlayMode 통합 테스트용 P2PNet 서버를 고정 포트(REST 127.0.0.1:18080, UDP 19050)로 띄우고
  테스트가 끝나면 종료합니다. 이미 그 포트에서 서버가 돌고 있으면 그대로 씁니다.
  서버가 없으면 서버가 필요한 PlayMode 테스트는 Ignore로 표시됩니다.

에디터 선택 순서:
  --project 인자 > 환경변수 P2PNET_UNITY_PROJECT > manifest.json 에 com.bonobo.p2pnet 이 들어 있는 실행 중 에디터
"""
import argparse
import json
import os
import shutil
import signal
import subprocess
import sys
import time
import urllib.request
import xml.etree.ElementTree as ET

ROOT = os.path.dirname(os.path.dirname(os.path.abspath(__file__)))
REPO_UNITY_PROJECT = os.path.join(ROOT, "unity")
PACKAGE_NAME = "com.bonobo.p2pnet"
UNITY_EDITOR = os.environ.get("UNITY_PATH")
ASSEMBLIES = {"EditMode": "P2PNet.Tests.EditMode", "PlayMode": "P2PNet.Tests.PlayMode"}
CLI_MODE = {"EditMode": "editor", "PlayMode": "playmode"}

# PlayMode 통합 테스트(Tests/PlayMode/TestServer.cs)와 맞춰야 하는 값
TEST_SERVER_URL = "http://127.0.0.1:18080"
TEST_SERVER_UDP_PORT = 19050
SERVER_PROJECT = os.path.join(ROOT, "server", "src", "P2PNet.Server")


SOURCEGEN_PROJECT = os.path.join(ROOT, "dotnet", "P2PNet.SourceGen")


def build_source_generator():
    """Release 빌드가 Unity 패키지의 Plugins/SourceGen DLL을 갱신합니다(바뀐 게 없으면 증분 빌드라 빠름)."""
    if not shutil.which("dotnet"):
        print("[unity-test] dotnet not found; skipping source generator build")
        return
    build = subprocess.run(["dotnet", "build", SOURCEGEN_PROJECT, "-c", "Release", "--nologo", "-v", "q"],
                           capture_output=True, text=True)
    if build.returncode != 0:
        raise CliError("source generator build failed:\n" + (build.stdout + build.stderr)[-2000:])


class TestServer:
    """PlayMode 테스트용 서버 프로세스. with 블록이 끝나면 종료합니다."""

    def __init__(self):
        self.proc = None
        self.log_path = os.path.join(ROOT, "unity-logs", "test-server.log")

    @staticmethod
    def healthy():
        try:
            with urllib.request.urlopen(TEST_SERVER_URL + "/healthz", timeout=2) as r:
                return r.status == 200
        except Exception:
            return False

    def __enter__(self):
        if self.healthy():
            print(f"[unity-test] test server already running at {TEST_SERVER_URL}")
            return self
        os.makedirs(os.path.dirname(self.log_path), exist_ok=True)
        print(f"[unity-test] building test server ...")
        build = subprocess.run(["dotnet", "build", SERVER_PROJECT, "-c", "Debug", "--nologo", "-v", "q"],
                               capture_output=True, text=True)
        if build.returncode != 0:
            raise CliError("server build failed:\n" + (build.stdout + build.stderr)[-2000:])
        env = dict(os.environ, ASPNETCORE_ENVIRONMENT="Development")
        cmd = ["dotnet", "run", "--project", SERVER_PROJECT, "--no-build", "--no-launch-profile", "--",
               "--urls", TEST_SERVER_URL,
               f"--Udp:Port={TEST_SERVER_UDP_PORT}", "--Udp:PublicHost=127.0.0.1",
               "--RateLimits:Auth:PermitLimit=1000", "--RateLimits:Player:PermitLimit=1000",
               "--RateLimits:RoomJoin:PermitLimit=1000"]
        self.log = open(self.log_path, "w", encoding="utf-8")
        self.proc = subprocess.Popen(cmd, stdout=self.log, stderr=subprocess.STDOUT, env=env, start_new_session=True)
        deadline = time.time() + 60
        while time.time() < deadline:
            if self.proc.poll() is not None:
                raise CliError(f"test server exited with {self.proc.returncode}; see {self.log_path}")
            if self.healthy():
                print(f"[unity-test] test server started at {TEST_SERVER_URL} (udp {TEST_SERVER_UDP_PORT}), log: {self.log_path}")
                return self
            time.sleep(0.5)
        self.__exit__(None, None, None)
        raise CliError(f"test server did not become healthy; see {self.log_path}")

    def __exit__(self, *exc):
        if self.proc is None:
            return False
        if self.proc.poll() is None:
            try:
                os.killpg(self.proc.pid, signal.SIGTERM)
                self.proc.wait(timeout=10)
            except (subprocess.TimeoutExpired, ProcessLookupError):
                try:
                    os.killpg(self.proc.pid, signal.SIGKILL)
                except ProcessLookupError:
                    pass
        self.log.close()
        print("[unity-test] test server stopped")
        self.proc = None
        return False


class CliError(Exception):
    pass


def unity_cli(args, project=None, timeout=60):
    """unity CLI 호출 후 JSON envelope를 반환합니다."""
    cmd = ["unity"] + args + ["--no-banner", "--format", "json"]
    if project:
        cmd += ["--project-path", project]
    try:
        proc = subprocess.run(cmd, capture_output=True, text=True, timeout=timeout + 15)
    except subprocess.TimeoutExpired:
        raise CliError(f"timeout: {' '.join(args)}")
    out = proc.stdout.strip()
    try:
        data = json.loads(out)
    except json.JSONDecodeError:
        raise CliError(f"unexpected CLI output for {' '.join(args)}: {(out or proc.stderr)[:500]}")
    if not data.get("success"):
        raise CliError(f"{' '.join(args)} failed: {data.get('errors')}")
    return data


def editor_command(project, name, timeout=60, **params):
    args = ["command", name, "--timeout", str(timeout)]
    for key, value in params.items():
        if isinstance(value, bool):
            value = "true" if value else "false"
        args += [f"--{key}", str(value)]
    data = unity_cli(args, project, timeout)
    return (data.get("data") or {}).get("result")


def manifest_mentions_package(project):
    try:
        with open(os.path.join(project, "Packages", "manifest.json"), encoding="utf-8") as f:
            return PACKAGE_NAME in f.read()
    except OSError:
        return False


def running_editors():
    if not shutil.which("unity"):
        return []
    try:
        data = unity_cli(["status"], timeout=20)
    except CliError:
        return []
    return (data.get("data") or {}).get("instances") or []


def pick_editor(explicit):
    editors = running_editors()
    if explicit:
        explicit = os.path.abspath(explicit)
        for e in editors:
            if os.path.abspath(e["project"]) == explicit:
                return e
        return None
    candidates = [e for e in editors if manifest_mentions_package(e["project"])]
    if len(candidates) > 1:
        print("P2PNet 패키지를 쓰는 에디터가 여러 개입니다. --project 로 지정하세요:", file=sys.stderr)
        for e in candidates:
            print(f"  {e['project']} ({e['state']})", file=sys.stderr)
        sys.exit(2)
    return candidates[0] if candidates else None


def wait_until_idle(project, timeout=300, settle_polls=2):
    """컴파일/도메인 리로드가 끝나고 연속 settle_polls 번 idle 상태일 때까지 기다립니다."""
    deadline = time.time() + timeout
    idle = 0
    last = None
    while time.time() < deadline:
        try:
            status = editor_command(project, "editor_status", timeout=15)
        except CliError:
            status = None  # 도메인 리로드 중에는 연결이 잠깐 끊깁니다.
        if status and status.get("status") == "ready" and not status.get("compiling") and not status.get("domainReloadInProgress"):
            idle += 1
            last = status
            if idle >= settle_polls:
                return status
        else:
            idle = 0
        time.sleep(1.5)
    raise CliError(f"editor did not become idle within {timeout}s (last={last})")


def print_compile_errors(project):
    try:
        console = editor_command(project, "console", level="error", tail=40)
    except CliError as e:
        print(f"  (console read failed: {e})")
        return
    for entry in (console or {}).get("entries", []):
        print(f"  {(entry.get('message') or '').strip()[:600]}")


def run_in_editor(project, platforms, name_filter, timeout):
    print(f"[unity-test] running editor: {project}")
    status = wait_until_idle(project)
    if status.get("playMode") != "stopped":
        raise CliError("editor is in play mode; stop play mode and retry")

    # 로컬 file: 패키지 변경분을 가져오도록 강제로 새로고침합니다. 스크립트가 바뀌었으면 컴파일이 시작됩니다.
    editor_command(project, "eval", code="UnityEditor.AssetDatabase.Refresh(); return true;", timeout=60)
    time.sleep(1.0)
    wait_until_idle(project, settle_polls=3)

    console_status = editor_command(project, "console_status")
    if (console_status or {}).get("groundTruth", {}).get("compilationFailed"):
        print("[unity-test] compilation failed:")
        print_compile_errors(project)
        return 2

    exit_code = 0
    for platform in platforms:
        result = run_tests_once(project, platform, name_filter, timeout)
        if platform == "PlayMode" and result.get("summary", {}).get("total", 0) == 0:
            # Domain Reload를 끈 프로젝트에서는 PlayMode 실행 직후 다시 실행하면 테스트 목록이 비어 있습니다.
            # 스크립트를 다시 로드하고 한 번 더 실행합니다.
            print("[unity-test] PlayMode found no tests; reloading scripts and retrying")
            editor_command(project, "eval", code="UnityEditor.EditorUtility.RequestScriptReload(); return true;")
            time.sleep(2.0)
            wait_until_idle(project, settle_polls=3)
            result = run_tests_once(project, platform, name_filter, timeout)
        exit_code = max(exit_code, report(platform, result.get("summary", {}), result.get("results", [])))
    return exit_code


def run_tests_once(project, platform, name_filter, timeout):
    params = dict(mode=CLI_MODE[platform], async_tests=True, timeout=timeout)
    if name_filter:
        params.update(filter=name_filter, filter_type="testName")
    else:
        params.update(filter=ASSEMBLIES[platform], filter_type="assembly")
    started = editor_command(project, "run_tests", **params)
    if not (started or {}).get("success", False):
        raise CliError(f"run_tests refused: {started}")

    deadline = time.time() + timeout + 60
    while time.time() < deadline:
        time.sleep(1.5)
        try:
            s = editor_command(project, "test_status", timeout=15)
        except CliError:
            continue  # PlayMode 진입/종료 중 도메인 리로드
        if s and s.get("status") not in ("running", "pending", None):
            return s
    editor_command(project, "cancel_tests")
    raise CliError(f"{platform} tests timed out")


def report(platform, summary, results):
    total = summary.get("total", 0)
    failed = summary.get("failed", 0)
    print(f"[unity-test] {platform}: total={total} passed={summary.get('passed', 0)} failed={failed} skipped={summary.get('skipped', 0)}")
    for r in results:
        if r.get("Status") not in ("Passed", "Skipped"):
            print(f"  [{r.get('Status')}] {r.get('FullName')}")
            if r.get("Message"):
                print(f"    {r['Message'].strip()[:800]}")
            if r.get("StackTrace"):
                print("    " + r["StackTrace"].strip().replace("\n", "\n    ")[:1500])
    if total == 0:
        print(f"  no tests found for {platform}")
        return 1
    return 1 if failed else 0


def run_batchmode(platforms, name_filter):
    if any(os.path.abspath(e["project"]) == REPO_UNITY_PROJECT for e in running_editors()):
        raise CliError("unity/ project is open in an editor but pipeline is unreachable; close it or install com.unity.pipeline")
    if not UNITY_EDITOR:
        raise CliError("UNITY_PATH is not set; set it to the Unity editor executable (e.g. /Applications/Unity/Hub/Editor/<version>/Unity.app/Contents/MacOS/Unity)")
    out_dir = os.path.join(ROOT, "unity-logs")
    os.makedirs(out_dir, exist_ok=True)
    exit_code = 0
    for platform in platforms:
        results = os.path.join(out_dir, f"results-{platform}.xml")
        log = os.path.join(out_dir, f"unity-{platform}.log")
        if os.path.exists(results):
            os.remove(results)
        cmd = [UNITY_EDITOR, "-batchmode", "-nographics", "-projectPath", REPO_UNITY_PROJECT,
               "-runTests", "-testPlatform", platform, "-testResults", results, "-logFile", log]
        if name_filter:
            cmd += ["-testFilter", name_filter]
        else:
            cmd += ["-assemblyNames", ASSEMBLIES[platform]]
        print(f"[unity-test] batchmode {platform}: {REPO_UNITY_PROJECT}")
        subprocess.run(cmd)
        if not os.path.exists(results):
            print("[unity-test] no results; compile errors:")
            with open(log, encoding="utf-8", errors="replace") as f:
                for line in f:
                    if "error CS" in line or "Scripts have compiler errors" in line:
                        print("  " + line.strip()[:600])
            exit_code = 2
            continue
        root = ET.parse(results).getroot()
        cases = [{"FullName": c.get("fullname"), "Status": c.get("result"),
                  "Message": (c.findtext("failure/message") or ""), "StackTrace": (c.findtext("failure/stack-trace") or "")}
                 for c in root.iter("test-case")]
        summary = {"total": int(root.get("total", 0)), "passed": int(root.get("passed", 0)),
                   "failed": int(root.get("failed", 0)), "skipped": int(root.get("skipped", 0))}
        exit_code = max(exit_code, report(platform, summary, cases))
    return exit_code


def main():
    parser = argparse.ArgumentParser(description="Run P2PNet Unity tests (running editor first, batchmode fallback)")
    parser.add_argument("platform", nargs="?", default="EditMode", choices=["EditMode", "PlayMode", "All"])
    parser.add_argument("--project", default=os.environ.get("P2PNET_UNITY_PROJECT"))
    parser.add_argument("--filter", help="test name filter (partial match)")
    parser.add_argument("--batchmode", action="store_true", help="force batchmode against unity/")
    parser.add_argument("--timeout", type=int, default=600)
    parser.add_argument("--with-server", action="store_true", help="start the P2PNet test server for PlayMode integration tests")
    args = parser.parse_args()

    platforms = ["EditMode", "PlayMode"] if args.platform == "All" else [args.platform]

    def run():
        editor = None if args.batchmode else pick_editor(args.project)
        if editor:
            return run_in_editor(editor["project"], platforms, args.filter, args.timeout)
        if args.project and not args.batchmode:
            print(f"[unity-test] no running editor for {args.project}", file=sys.stderr)
            return 2
        return run_batchmode(platforms, args.filter)

    try:
        build_source_generator()
        if args.with_server:
            with TestServer():
                return run()
        return run()
    except CliError as e:
        print(f"[unity-test] error: {e}", file=sys.stderr)
        return 3


if __name__ == "__main__":
    sys.exit(main())
