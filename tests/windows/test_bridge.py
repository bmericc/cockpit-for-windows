# SPDX-License-Identifier: GPL-3.0-or-later
"""Portable contract tests for the P0 Windows stdio bridge."""

import importlib.util
import io
import json
import os
from pathlib import Path
import subprocess
import sys
import unittest

SOURCE = Path(__file__).resolve().parents[2] / "src/windows/bridge.py"
spec = importlib.util.spec_from_file_location("windows_bridge", SOURCE)
bridge = importlib.util.module_from_spec(spec)
spec.loader.exec_module(bridge)


def framed(channel, data):
    output = io.BytesIO()
    bridge.write_frame(output, channel, data)
    return output.getvalue()


class BridgeTests(unittest.TestCase):
    def test_utf8_byte_length_and_fragmented_reads(self):
        class Fragmented(io.BytesIO):
            def read(self, size=-1):
                return super().read(min(size, 3))

        value = {"hostname": "İstanbul"}
        frame = framed("a1", value)
        self.assertEqual(int(frame.split(b"\n", 1)[0]), len(frame.split(b"\n", 1)[1]))
        self.assertEqual(bridge.read_frame(Fragmented(frame)), ("a1", json.dumps(value, ensure_ascii=False, separators=(",", ":")).encode()))

    def test_handshake_host_info_and_unsupported_channel(self):
        incoming = b"".join([
            framed("", {"command": "init", "version": 1}),
            framed("", {"command": "open", "channel": "a1", "payload": bridge.PAYLOAD}),
            framed("", {"command": "open", "channel": "a2", "payload": "dbus-json3"}),
        ])
        out = io.BytesIO()
        bridge.serve(io.BytesIO(incoming), out, lambda: {"hostname": "İstanbul", "cpu_count": 4})
        stream = io.BytesIO(out.getvalue())
        frames = []
        while (frame := bridge.read_frame(stream)) is not None:
            frames.append((frame[0], json.loads(frame[1])))
        self.assertEqual([item[1]["command"] for item in frames if item[0] == ""],
                         ["init", "ready", "done", "close", "close"])
        self.assertEqual(frames[2], ("a1", {"hostname": "İstanbul", "cpu_count": 4}))
        self.assertEqual(frames[-1][1]["problem"], "not-supported")

    def test_rejects_noncanonical_and_truncated_frames(self):
        for data in (b"0\n\na", b"02\n\na", b"x\n\na", b"4\n\na", b"1000000\n"):
            with self.subTest(data=data), self.assertRaises(bridge.ProtocolError):
                bridge.read_frame(io.BytesIO(data))

    def test_rejects_channel_before_init(self):
        with self.assertRaises(bridge.ProtocolError):
            bridge.serve(io.BytesIO(framed("a1", b"hi")), io.BytesIO(), lambda: {})

    def test_rejects_wrong_version(self):
        with self.assertRaises(bridge.ProtocolError):
            bridge.serve(io.BytesIO(framed("", {"command": "init", "version": 2})), io.BytesIO(), lambda: {})

    def test_host_info_requires_windows(self):
        if bridge.os.name != "nt":
            with self.assertRaises(RuntimeError):
                bridge.host_info()
        else:
            info = bridge.host_info()
            self.assertEqual(info["os"]["name"], "Windows")
            self.assertTrue(info["hostname"])
            self.assertGreater(info["cpu_count"], 0)
            self.assertGreater(info["memory_total_bytes"], 0)

    @unittest.skipUnless(os.name == "nt", "requires Windows")
    def test_real_windows_bridge_process(self):
        request = b"".join([
            framed("", {"command": "init", "version": 1}),
            framed("", {"command": "open", "channel": "host1", "payload": bridge.PAYLOAD}),
        ])
        result = subprocess.run([sys.executable, str(SOURCE)], input=request,
                                stdout=subprocess.PIPE, stderr=subprocess.PIPE,
                                timeout=10, check=True)
        stream = io.BytesIO(result.stdout)
        frames = []
        while (frame := bridge.read_frame(stream)) is not None:
            frames.append(frame)
        data = json.loads(next(payload for channel, payload in frames if channel == "host1"))
        self.assertEqual(data["os"]["name"], "Windows")
        self.assertTrue(data["hostname"])
        self.assertGreater(data["cpu_count"], 0)
        self.assertGreater(data["memory_total_bytes"], 0)


if __name__ == "__main__":
    unittest.main()
