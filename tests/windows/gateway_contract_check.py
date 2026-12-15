#!/usr/bin/env python3
# SPDX-License-Identifier: LGPL-2.1-or-later
"""Manual acceptance check for src/windows/ws against the real cockpit-ws
client contract (ADR 0003), using the same CockpitSession implementation
that ~/Web/cockpit-mcp-gateway's public-gateway/cockpit_client.py provides.

Never pass a real password on the command line or hardcode one here. Run
with the gateway already started on the target Windows host:

    dotnet run --no-build --project src/windows/ws/Cockpit.Windows.Ws.csproj

then, from this machine (directly on loopback, or through an SSH tunnel,
e.g. `ssh -L 19090:127.0.0.1:9090 <windows-test-host>`):

    COCKPIT_GATEWAY_URL=https://127.0.0.1:19090 \
    COCKPIT_GATEWAY_USER=<disposable-test-account> \
    python3 tests/windows/gateway_contract_check.py

The password is read interactively (getpass) unless COCKPIT_GATEWAY_PASSWORD
is set in the environment for a non-interactive run.

Requires the cockpit_client module from cockpit-mcp-gateway on PYTHONPATH,
e.g.:
    PYTHONPATH=~/Web/cockpit-mcp-gateway/public-gateway python3 \
        tests/windows/gateway_contract_check.py
"""
import asyncio
import getpass
import os
import sys


async def main() -> int:
    try:
        import cockpit_client
    except ImportError:
        print("cockpit_client not importable; set PYTHONPATH to "
              "~/Web/cockpit-mcp-gateway/public-gateway", file=sys.stderr)
        return 2

    url = os.environ.get("COCKPIT_GATEWAY_URL", "https://127.0.0.1:9090")
    user = os.environ.get("COCKPIT_GATEWAY_USER")
    if not user:
        print("Set COCKPIT_GATEWAY_USER to a disposable local test account.", file=sys.stderr)
        return 2
    password = os.environ.get("COCKPIT_GATEWAY_PASSWORD") or getpass.getpass(f"Password for {user}: ")

    failures = 0

    async def check(label: str, coro):
        nonlocal failures
        try:
            result = await coro
            print(f"[ok] {label}: {result}")
            return result
        except Exception as e:  # noqa: BLE001 - this is a diagnostic script
            failures += 1
            print(f"[FAIL] {label}: {type(e).__name__}: {e}")
            return None

    # 1. Bad password must be rejected, not silently accepted.
    async def bad_login():
        try:
            await cockpit_client.check_login(url, user, password + "-wrong-" + os.urandom(4).hex())
        except cockpit_client.CockpitAuthError:
            return "rejected as expected"
        raise AssertionError("bad password was NOT rejected")
    await check("login rejects a bad password", bad_login())

    # 2. Good login + a real command.
    session = cockpit_client.CockpitSession(url, user, password, verify_tls=False)
    try:
        await session.connect()
    except Exception as e:
        print(f"[FAIL] login+socket with the real password: {type(e).__name__}: {e}")
        return 1

    await check("whoami exit status is 0", _expect_exit_status(session, ["cmd.exe", "/c", "whoami"], 0))
    await check("a missing executable reports problem not-found",
                _expect_problem(session, ["this-executable-does-not-exist.exe"], "not-found"))
    await check("superuser: require is refused",
                _expect_superuser_refused(session))

    await session.close()
    print(f"\n{'All checks passed.' if failures == 0 else f'{failures} check(s) failed.'}")
    return 1 if failures else 0


async def _expect_exit_status(session, argv, expected):
    result = await session.spawn(argv)
    if result.exit_status != expected:
        raise AssertionError(f"expected exit status {expected}, got {result.exit_status} "
                              f"(stdout={result.stdout!r} stderr={result.stderr!r})")
    return f"stdout={result.stdout.strip()!r}"


async def _expect_problem(session, argv, expected_hint_substring):
    result = await session.spawn(argv)
    if expected_hint_substring not in (result.stderr or ""):
        raise AssertionError(f"expected {expected_hint_substring!r} in stderr, got {result.stderr!r}")
    return "problem surfaced as expected"


async def _expect_superuser_refused(session):
    result = await session.spawn(["cmd.exe", "/c", "whoami"], superuser=True)
    if "administrator privileges" not in (result.stderr or "") and result.exit_status == 0:
        raise AssertionError(f"expected a refusal, got exit_status={result.exit_status} stderr={result.stderr!r}")
    return "refused as expected"


if __name__ == "__main__":
    sys.exit(asyncio.run(main()))
