# Windows P0 development check

This is an unofficial Cockpit Windows port prototype. It has no network listener, login page, Windows Service, installer or browser UI yet. Use a disposable Windows 11 test account/session with Python 3 installed.

From the repository root in PowerShell:

```powershell
python --version
python -m unittest discover -s tests/windows -v
```

The Windows-only `test_real_windows_bridge_process` sends a Cockpit version 1 `init` and opens `windows-host-info1` over the bridge's stdio. It checks actual hostname, CPU count and physical memory. All tests must pass; skipped Windows process tests mean native execution has not been validated. No administrator rights are required.

Linux portable check:

```sh
python3 -m unittest discover -s tests/windows -v
node build.js shell
```

The bridge is a trusted-child process prototype. Its parent must authenticate the user before launching it. Do not expose it through an HTTP or WebSocket proxy until the gateway authorization design and tests are complete.
