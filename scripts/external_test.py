#!/usr/bin/env python3
"""Playit UDP + Cloudflare HTTPS로 별도 개발 서버를 공개합니다(macOS/Linux)."""
import argparse
import fcntl
import json
import os
from pathlib import Path
import re
import shutil
import signal
import socket
import subprocess
import sys
import time
import urllib.request

ROOT = Path(__file__).resolve().parent.parent
WORK = ROOT / ".external-test"
SECRET = WORK / "playit-secret.txt"
STATE = WORK / "state.json"
HTTP_PORT = 18081
UDP_PORT = 19051
CHILDREN = {}


class SetupError(Exception):
    pass


def read_state():
    return json.loads(STATE.read_text()) if STATE.exists() else {}


def save_state(state):
    temporary = STATE.with_suffix(".tmp")
    temporary.write_text(json.dumps(state, indent=2) + "\n")
    temporary.replace(STATE)


def process_stamp(pid):
    result = subprocess.run(["ps", "-p", str(pid), "-o", "lstart=", "-o", "stat="],
                            capture_output=True, text=True)
    parts = result.stdout.strip().rsplit(None, 1)
    return parts[0] if result.returncode == 0 and len(parts) == 2 and "Z" not in parts[1] else ""


def alive(entry):
    # PID가 다른 프로세스에 재사용돼도 종료하지 않습니다.
    return bool(entry and entry.get("stamp") and
                process_stamp(entry["pid"]) == entry["stamp"])


def launch(state, name, command, env=None):
    if alive(state.get(name)):
        raise SetupError(f"{name}이 이미 실행 중입니다. 먼저 stop을 실행하세요.")
    log = WORK / (name + ".log")
    with log.open("w") as output:
        proc = subprocess.Popen(command, cwd=ROOT, env=env, stdin=subprocess.DEVNULL,
                                stdout=output, stderr=subprocess.STDOUT, start_new_session=True)
    CHILDREN[proc.pid] = proc
    entry = {"pid": proc.pid, "stamp": process_stamp(proc.pid), "log": str(log)}
    state[name] = entry
    save_state(state)
    return entry


def stop_process(entry):
    if not alive(entry):
        return
    os.killpg(entry["pid"], signal.SIGTERM)
    deadline = time.monotonic() + 5
    while alive(entry) and time.monotonic() < deadline:
        time.sleep(0.1)
    if alive(entry):
        os.killpg(entry["pid"], signal.SIGKILL)
    child = CHILDREN.pop(entry["pid"], None)
    if child:
        child.wait(timeout=5)


def wait_for(entry, predicate, timeout=45):
    deadline = time.monotonic() + timeout
    while time.monotonic() < deadline:
        if not alive(entry):
            raise SetupError(f"프로세스가 종료됐습니다. 로그: {entry['log']}")
        result = predicate()
        if result:
            return result
        time.sleep(0.5)
    raise SetupError(f"시작 시간이 초과됐습니다. 로그: {entry['log']}")


def health(url):
    try:
        with urllib.request.urlopen(url + "/healthz", timeout=3) as response:
            data = json.load(response)
            return response.status == 200 and data.get("status") == "ok" and data.get("protocol") == 1
    except (OSError, ValueError):
        return False


def playit_binary():
    override = os.environ.get("P2PNET_PLAYIT")
    candidates = [override, shutil.which("playit"), shutil.which("playit-cli"),
                  str(WORK / "tools/playit-agent/target/release/playit-cli")]
    for candidate in candidates:
        if candidate and Path(candidate).is_file() and os.access(candidate, os.X_OK):
            return candidate
    raise SetupError("Playit 실행 파일이 없습니다. 서버 운영 가이드의 설치 절차를 따르세요.")


def claim_url():
    log = WORK / "playit.log"
    if SECRET.exists() or not log.exists():
        return None
    match = re.search(r"https://playit\.gg/claim/[0-9a-f]+", log.read_text(errors="replace"))
    return match.group(0) if match else None


def start_agent(state, local_port=UDP_PORT):
    if not alive(state.get("playit")):
        entry = launch(state, "playit", [playit_binary(), "--secret_path", str(SECRET),
                                        "--stdout", "start"])
        if not SECRET.exists():
            url = wait_for(entry, claim_url, timeout=20)
            print(f"Playit 계정 연결: {url}")
    elif claim_url():
        print(f"Playit 계정 연결: {claim_url()}")
    print(f"UDP 터널의 Local Address를 127.0.0.1:{local_port}로 설정하세요.")


def run_data():
    if not SECRET.exists():
        raise SetupError("먼저 agent를 실행하고 출력된 Playit 링크에서 계정을 연결하세요.")
    SECRET.chmod(0o600)
    request = urllib.request.Request("https://api.playit.gg/v1/agents/rundata", data=b"{}",
                                     headers={"Content-Type": "application/json",
                                              "Authorization": "Agent-Key " + SECRET.read_text().strip()})
    with urllib.request.urlopen(request, timeout=15) as response:
        result = json.load(response)
    if result.get("status") != "success":
        raise SetupError("Playit 터널 정보를 읽지 못했습니다. 계정의 에이전트 상태를 확인하세요.")
    return result["data"]


def select_tunnel(data, local_port, tunnel_id=None):
    candidates = []
    for tunnel in data.get("tunnels", []):
        config = {field["name"]: field["value"] for field in tunnel["agent_config"]["fields"]}
        if tunnel_id and tunnel["id"] != tunnel_id:
            continue
        if tunnel.get("disabled_reason") or tunnel["port_type"] not in ("udp", "both"):
            continue
        if tunnel.get("port_count") != 1 or config.get("proxy_protocol", "") not in ("", "none"):
            continue
        if config.get("local_ip", "127.0.0.1") != "127.0.0.1":
            continue
        if config.get("local_port") != str(local_port):
            continue
        candidates.append(tunnel)
    if len(candidates) != 1:
        raise SetupError(f"127.0.0.1:{local_port}로 전달하는 활성 UDP 터널을 하나 설정하세요. "
                         "여러 개라면 --tunnel-id로 선택하세요. PROXY protocol은 꺼야 합니다.")
    return candidates[0]


def endpoint(address):
    host, separator, port = address.rpartition(":")
    if not separator or not re.fullmatch(r"[A-Za-z0-9.-]+", host):
        raise SetupError(f"지원하지 않는 UDP 주소: {address}")
    if not port.isdigit() or not 1 <= int(port) <= 65535:
        raise SetupError(f"잘못된 UDP 포트: {address}")
    return host, int(port)


def require_free_port(port, kind):
    with socket.socket(socket.AF_INET, kind) as probe:
        try:
            probe.bind(("127.0.0.1", port))
        except OSError as error:
            raise SetupError(f"로컬 포트 {port}를 다른 프로세스가 사용 중입니다.") from error


def public_url():
    log = WORK / "cloudflared.log"
    match = re.search(r"https://[a-z0-9-]+\.trycloudflare\.com", log.read_text(errors="replace"))
    return match.group(0) if match else None


def start_server(state, args):
    if alive(state.get("server")) or alive(state.get("cloudflared")):
        raise SetupError("테스트 서버/터널이 실행 중입니다. status를 보거나 먼저 stop을 실행하세요.")
    cloudflared = shutil.which("cloudflared")
    if not cloudflared or not shutil.which("dotnet"):
        raise SetupError("cloudflared와 .NET SDK 10이 필요합니다.")
    tunnel = select_tunnel(run_data(), args.udp_port, args.tunnel_id)
    host, port = endpoint(tunnel["display_address"])
    require_free_port(args.http_port, socket.SOCK_STREAM)
    require_free_port(args.udp_port, socket.SOCK_DGRAM)
    subprocess.run(["dotnet", "build", str(ROOT / "server/src/P2PNet.Server"),
                    "--nologo", "-v", "q"], cwd=ROOT, check=True)
    start_agent(state, args.udp_port)
    local_url = f"http://127.0.0.1:{args.http_port}"
    env = dict(os.environ, ASPNETCORE_ENVIRONMENT="Development", DOTNET_ENVIRONMENT="Development")
    command = ["dotnet", str(ROOT / "server/src/P2PNet.Server/bin/Debug/net10.0/P2PNet.Server.dll"),
               "--contentRoot", str(ROOT / "server/src/P2PNet.Server"), "--urls", local_url,
               f"--Udp:Port={args.udp_port}", f"--Udp:PublicHost={host}", f"--Udp:PublicPort={port}",
               "--Proxy:TrustForwardedHeaders=true", "--Proxy:ForwardLimit=1"]
    # 설정 파일의 KnownProxies/KnownNetworks는 유지하고 loopback만 추가로 믿습니다.
    try:
        server = launch(state, "server", command, env)
        wait_for(server, lambda: health(local_url))
        # 빈 전용 설정 파일을 지정하면 사용자 홈의 기존 named tunnel 설정과 충돌하지 않습니다.
        config = WORK / "cloudflared.yml"
        config.write_text("{}\n")
        proxy = launch(state, "cloudflared", [cloudflared, "tunnel", "--config", str(config),
                                              "--no-autoupdate", "--url", local_url])
        url = wait_for(proxy, public_url)
        wait_for(proxy, lambda: health(url), timeout=60)
        state["endpoint"] = {"server_url": url, "udp_host": host, "udp_port": port,
                             "local_url": local_url, "local_udp_port": args.udp_port,
                             "tunnel_id": tunnel["id"], "force_relay": True}
        save_state(state)
    except BaseException:
        for name in ("cloudflared", "server"):
            stop_process(state.pop(name, None))
        state.pop("endpoint", None)
        save_state(state)
        raise
    print_status(state)


def print_status(state):
    for name in ("playit", "server", "cloudflared"):
        print(f"{name}: {'running' if alive(state.get(name)) else 'stopped'}")
    if claim_url():
        print(f"Playit 계정 연결: {claim_url()}")
    if state.get("endpoint"):
        target = state["endpoint"]
        print(f"ServerUrl: {target['server_url']}")
        print(f"UDP: {target['udp_host']}:{target['udp_port']}")
        print("Unity: AppKey=dev-app-key, ForceRelay=true")
        print(f"상태 확인: {target['server_url']}/healthz")
    print(f"로그/상태: {WORK}")


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("command", choices=["agent", "start", "status", "stop"])
    parser.add_argument("--http-port", type=int, default=HTTP_PORT)
    parser.add_argument("--udp-port", type=int, default=UDP_PORT)
    parser.add_argument("--tunnel-id")
    args = parser.parse_args()
    if not 1 <= args.http_port <= 65535 or not 1 <= args.udp_port <= 65535:
        parser.error("포트는 1~65535 범위여야 합니다.")
    os.umask(0o077)
    WORK.mkdir(mode=0o700, exist_ok=True)
    with (WORK / "lock").open("a") as lock:
        fcntl.flock(lock, fcntl.LOCK_EX)
        state = read_state()
        if args.command == "agent":
            start_agent(state, args.udp_port)
        elif args.command == "start":
            start_server(state, args)
        elif args.command == "status":
            print_status(state)
        else:
            for name in ("cloudflared", "server", "playit"):
                stop_process(state.pop(name, None))
            state.pop("endpoint", None)
            save_state(state)
            print("테스트 서버와 터널을 종료했습니다.")


if __name__ == "__main__":
    try:
        main()
    except (SetupError, OSError, ValueError, subprocess.CalledProcessError) as error:
        print(f"[external-test] {error}", file=sys.stderr)
        sys.exit(1)
