#!/usr/bin/env python3
# SPDX-License-Identifier: GPL-3.0-or-later
"""P0 Windows stdio bridge prototype. It does not expose a network listener."""

import ctypes
import json
import os
import platform
import socket
import sys
from ctypes import wintypes

MAX_FRAME = 1024 * 1024
MAX_CHANNELS = 16
PAYLOAD = "windows-host-info1"


class ProtocolError(Exception):
    pass


def read_frame(stream):
    size_line = stream.readline(11)
    if not size_line:
        return None
    if (not size_line.endswith(b"\n") or len(size_line) > 8
            or size_line[:1] == b"0" or not size_line[:-1].isdigit()):
        raise ProtocolError("invalid frame length")
    length = int(size_line[:-1])
    if length < 2 or length > MAX_FRAME:
        raise ProtocolError("frame size out of range")
    chunks = []
    remaining = length
    while remaining:
        chunk = stream.read(remaining)
        if not chunk:
            raise ProtocolError("truncated frame")
        chunks.append(chunk)
        remaining -= len(chunk)
    frame = b"".join(chunks)
    channel, separator, payload = frame.partition(b"\n")
    if not separator:
        raise ProtocolError("missing channel separator")
    try:
        name = channel.decode("utf-8")
    except UnicodeDecodeError as exc:
        raise ProtocolError("invalid channel encoding") from exc
    if "\x00" in name:
        raise ProtocolError("invalid channel name")
    return name, payload


def write_frame(stream, channel, payload):
    if isinstance(payload, dict):
        payload = json.dumps(payload, ensure_ascii=False, separators=(",", ":")).encode("utf-8")
    body = channel.encode("utf-8") + b"\n" + payload
    if len(body) > MAX_FRAME:
        raise ProtocolError("outbound frame too large")
    stream.write(str(len(body)).encode("ascii") + b"\n" + body)
    stream.flush()


def control(stream, command, **fields):
    write_frame(stream, "", {"command": command, **fields})


class MemoryStatus(ctypes.Structure):
    _fields_ = [
        ("length", wintypes.DWORD),
        ("memory_load", wintypes.DWORD),
        ("total_physical", ctypes.c_ulonglong),
        ("available_physical", ctypes.c_ulonglong),
        ("total_page_file", ctypes.c_ulonglong),
        ("available_page_file", ctypes.c_ulonglong),
        ("total_virtual", ctypes.c_ulonglong),
        ("available_virtual", ctypes.c_ulonglong),
        ("available_extended_virtual", ctypes.c_ulonglong),
    ]


def host_info():
    if os.name != "nt":
        raise RuntimeError("Windows host information requires Windows")
    memory = MemoryStatus()
    memory.length = ctypes.sizeof(MemoryStatus)
    kernel32 = ctypes.WinDLL("kernel32", use_last_error=True)
    kernel32.GlobalMemoryStatusEx.argtypes = [ctypes.POINTER(MemoryStatus)]
    kernel32.GlobalMemoryStatusEx.restype = wintypes.BOOL
    if not kernel32.GlobalMemoryStatusEx(ctypes.byref(memory)):
        raise ctypes.WinError(ctypes.get_last_error())
    version = platform.win32_ver()
    return {
        "hostname": socket.gethostname(),
        "os": {"name": "Windows", "release": version[0], "version": version[1]},
        "cpu_count": os.cpu_count(),
        "memory_total_bytes": memory.total_physical,
        "memory_available_bytes": memory.available_physical,
    }


def serve(inbound, outbound, provider=host_info):
    # The parent gateway must authenticate and authorize before launching this process.
    control(outbound, "init", version=1, capabilities=[PAYLOAD])
    first = read_frame(inbound)
    if first is None or first[0] != "":
        raise ProtocolError("expected init")
    try:
        hello = json.loads(first[1])
    except (UnicodeDecodeError, json.JSONDecodeError) as exc:
        raise ProtocolError("invalid init") from exc
    if not isinstance(hello, dict) or hello.get("command") != "init" or hello.get("version") != 1:
        raise ProtocolError("incompatible init")

    channels = set()
    while (frame := read_frame(inbound)) is not None:
        channel, payload = frame
        if channel:
            if channel in channels:
                control(outbound, "close", channel=channel, problem="not-supported")
                channels.discard(channel)
            continue
        try:
            message = json.loads(payload)
        except (UnicodeDecodeError, json.JSONDecodeError) as exc:
            raise ProtocolError("invalid control JSON") from exc
        if not isinstance(message, dict):
            raise ProtocolError("control must be an object")
        command = message.get("command")
        name = message.get("channel")
        if command == "open":
            if not isinstance(name, str) or not name or len(name.encode("utf-8")) > 128:
                raise ProtocolError("invalid channel")
            if name in channels or len(channels) >= MAX_CHANNELS:
                control(outbound, "close", channel=name, problem="too-large")
                continue
            if message.get("payload") != PAYLOAD or message.get("superuser") or message.get("host") not in (None, "localhost"):
                control(outbound, "close", channel=name, problem="not-supported")
                continue
            channels.add(name)
            try:
                info = provider()
                control(outbound, "ready", channel=name)
                write_frame(outbound, name, info)
                control(outbound, "done", channel=name)
                control(outbound, "close", channel=name)
            except (OSError, RuntimeError):
                control(outbound, "close", channel=name, problem="internal-error")
            finally:
                channels.discard(name)
        elif command == "close" and isinstance(name, str):
            channels.discard(name)
        elif command == "ping":
            control(outbound, "pong")
        elif command == "init":
            if message.get("version") != 1:
                raise ProtocolError("incompatible init")
        elif isinstance(name, str) and name:
            control(outbound, "close", channel=name, problem="not-supported")
        else:
            raise ProtocolError("unsupported transport command")


if __name__ == "__main__":
    if os.name == "nt":
        import msvcrt
        msvcrt.setmode(sys.stdin.fileno(), os.O_BINARY)
        msvcrt.setmode(sys.stdout.fileno(), os.O_BINARY)
    try:
        serve(sys.stdin.buffer, sys.stdout.buffer)
    except ProtocolError as error:
        print(f"protocol error: {error}", file=sys.stderr)
        sys.exit(2)
