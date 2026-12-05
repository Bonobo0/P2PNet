import argparse
import importlib.util
from pathlib import Path
import socket
import sys
import tempfile
import unittest
from unittest.mock import patch

spec = importlib.util.spec_from_file_location("external_test", Path(__file__).parents[1] / "external_test.py")
external = importlib.util.module_from_spec(spec)
spec.loader.exec_module(external)


def tunnel(identifier="udp-1", **changes):
    value = {"id": identifier, "port_type": "udp", "port_count": 1,
             "disabled_reason": None, "display_address": "example.gl.ply.gg:40001",
             "agent_config": {"fields": [{"name": "local_ip", "value": "127.0.0.1"},
                                          {"name": "local_port", "value": "19051"}]}}
    value.update(changes)
    return value


class TunnelTests(unittest.TestCase):
    def test_selects_udp_for_requested_local_port(self):
        udp = tunnel()
        data = {"tunnels": [tunnel("tcp", port_type="tcp"),
                            tunnel("disabled", disabled_reason="disabled"), udp]}
        self.assertEqual(udp, external.select_tunnel(data, 19051))
        with self.assertRaises(external.SetupError):
            external.select_tunnel(data, 9050)

    def test_multiple_tunnels_require_explicit_id(self):
        data = {"tunnels": [tunnel("one"), tunnel("two")]}
        with self.assertRaises(external.SetupError):
            external.select_tunnel(data, 19051)
        self.assertEqual("two", external.select_tunnel(data, 19051, "two")["id"])

    def test_rejects_proxy_protocol_and_multiple_ports(self):
        for candidate in [tunnel(port_count=2), tunnel(agent_config={"fields": [
                {"name": "local_port", "value": "19051"},
                {"name": "proxy_protocol", "value": "proxy-protocol-v2"}]})]:
            with self.assertRaises(external.SetupError):
                external.select_tunnel({"tunnels": [candidate]}, 19051)

    def test_rejects_non_loopback_origin(self):
        candidate = tunnel(agent_config={"fields": [
            {"name": "local_ip", "value": "10.0.0.1"}, {"name": "local_port", "value": "19051"}]})
        with self.assertRaises(external.SetupError):
            external.select_tunnel({"tunnels": [candidate]}, 19051)

    def test_endpoint_validation(self):
        self.assertEqual(("example.gl.ply.gg", 40001), external.endpoint("example.gl.ply.gg:40001"))
        for address in ["example:0", "example:65536", "https://example:80", "example:no-port"]:
            with self.assertRaises(external.SetupError):
                external.endpoint(address)


class LifecycleTests(unittest.TestCase):
    def test_occupied_port_is_rejected_without_stopping_owner(self):
        for kind in (socket.SOCK_STREAM, socket.SOCK_DGRAM):
            with socket.socket(socket.AF_INET, kind) as owner:
                owner.bind(("127.0.0.1", 0))
                with self.assertRaises(external.SetupError):
                    external.require_free_port(owner.getsockname()[1], kind)
                self.assertGreater(owner.fileno(), 0)

    def test_owned_process_stops_and_reused_pid_is_ignored(self):
        with tempfile.TemporaryDirectory() as folder:
            work = Path(folder)
            with patch.object(external, "WORK", work), patch.object(external, "STATE", work / "state.json"):
                state = {}
                entry = external.launch(state, "test", [sys.executable, "-c", "import time; time.sleep(30)"])
                try:
                    self.assertTrue(external.alive(entry))
                    stale = dict(entry, stamp="another process")
                    external.stop_process(stale)
                    self.assertTrue(external.alive(entry))
                    external.stop_process(entry)
                    self.assertFalse(external.alive(entry))
                finally:
                    external.stop_process(entry)

    def test_proxy_start_failure_cleans_server_but_keeps_agent(self):
        state = {"playit": {"pid": 1, "stamp": "existing agent"}}
        launched = []

        def launch(current, name, *args):
            entry = {"pid": len(launched) + 10, "name": name}
            launched.append(entry)
            current[name] = entry
            return entry

        def wait_for(entry, *args, **kwargs):
            if entry["name"] == "cloudflared":
                raise external.SetupError("proxy failed")
            return True

        with tempfile.TemporaryDirectory() as folder, \
                patch.object(external, "WORK", Path(folder)), \
                patch.object(external, "alive", return_value=False), \
                patch.object(external.shutil, "which", return_value="tool"), \
                patch.object(external, "run_data", return_value={"tunnels": [tunnel()]}), \
                patch.object(external, "require_free_port"), \
                patch.object(external.subprocess, "run"), \
                patch.object(external, "start_agent"), \
                patch.object(external, "launch", side_effect=launch), \
                patch.object(external, "wait_for", side_effect=wait_for), \
                patch.object(external, "save_state"), \
                patch.object(external, "stop_process") as stop:
            args = argparse.Namespace(udp_port=19051, http_port=18081, tunnel_id=None)
            with self.assertRaises(external.SetupError):
                external.start_server(state, args)
            self.assertEqual(["cloudflared", "server"], [call.args[0]["name"] for call in stop.call_args_list])
            self.assertEqual({"playit"}, set(state))


if __name__ == "__main__":
    unittest.main()
