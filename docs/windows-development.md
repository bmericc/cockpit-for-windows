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

The bridge is a trusted-child process prototype. Its parent must authenticate the user before launching it. Remote exposure remains blocked until gateway authorization and transport security are complete.

## Windows gateway experiment

`src/windows/ws` is an experimental `cockpit-ws` replacement slice. It requires the supported .NET 10 SDK and Python 3 on Windows. From the repository root in PowerShell:

```powershell
dotnet build src/windows/ws/Cockpit.Windows.Ws.csproj
$env:COCKPIT_WINDOWS_PYTHON = (Get-Command python -All | Where-Object { $_.Source -notlike '*\WindowsApps\*' } | Select-Object -First 1 -ExpandProperty Source)
$env:COCKPIT_WINDOWS_BRIDGE = (Resolve-Path src/windows/bridge.py).Path
dotnet run --no-build --project src/windows/ws/Cockpit.Windows.Ws.csproj
```

It listens only on `http://localhost:9090` for local development. A request without Windows credentials must return 401:

```powershell
curl.exe --noproxy '*' -i http://localhost:9090/health
```

From the interactive desktop session, a same-user request can use Windows credentials:

```powershell
curl.exe --noproxy '*' --negotiate -u : -i http://localhost:9090/health
```

The WebSocket route is `/cockpit/socket`. It requires authentication and an exact loopback `Origin` header. It forwards WebSocket Cockpit message bodies to the Python bridge's stdio byte stream. Only the bridge's private `windows-host-info1` channel is available. No upstream Cockpit shell, remote access, service hosting or TLS is included; do not use this development listener for remote management.

Open `http://localhost:9090/probe` in Edge from the same Windows account to exercise browser authentication, WebSocket framing and the real host-info channel. The page displays the result without exposing a command channel.
