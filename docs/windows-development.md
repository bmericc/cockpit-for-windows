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

`src/windows/ws` is an experimental `cockpit-ws` replacement slice. As of ADR
0003 it implements the real `cockpit-ws` HTTP Basic login + cookie + WebSocket
`stream`/`spawn` contract (not Negotiate), to match the user's own
`cockpit-mcp-gateway` client. It requires the supported .NET 10 SDK on
Windows. From the repository root in PowerShell:

```powershell
dotnet build src/windows/ws/Cockpit.Windows.Ws.csproj
dotnet run --no-build --project src/windows/ws/Cockpit.Windows.Ws.csproj
```

It listens only on `https://127.0.0.1:9090` (loopback) with a locally
generated, non-trusted self-signed certificate. Login:

```powershell
curl.exe --noproxy '*' -k -i -u "<windows-user>:<password>" https://127.0.0.1:9090/cockpit/login
```

A bad password returns 401; five failures from the same client in five
minutes return 429. A good login returns `Set-Cookie: cockpit=<token>`.

The WebSocket route is `/cockpit/socket`, subprotocol `cockpit1`, cookie
auth, exact-origin check. Opening a channel with
`{"command":"open","channel":"1","payload":"stream","spawn":["cmd.exe","/c","whoami"]}`
runs that command as the authenticated Windows account and reports
`ready`/data/`done`/`close{exit-status,message}`, matching
`cockpit_client.py`'s `spawn()`. `superuser:"require"` always closes with
`problem:"terminated"` (no elevation model yet). The gateway no longer serves
the P0 slice's `windows-host-info1` channel or `/probe`: any `open` payload
other than `stream` now gets `close{problem:"not-supported"}`. The stdio
bridge (`src/windows/bridge.py`) and its `tests/windows` suite still exist and
run standalone (see the P0 section above); they are not reachable through
`/cockpit/socket` anymore.

No remote access, service hosting, static Cockpit packages, or privilege
elevation is included. Do not bind this listener to a network interface
without a separate, explicit review (TLS trust, firewall rule).

To exercise it directly from `cockpit-mcp-gateway`'s own client on the Mac
over SSH port-forwarding (so credentials never leave the tunnel):

```sh
ssh -L 19090:127.0.0.1:9090 <windows-test-host>
```

then point a `cockpit_client.CockpitSession("https://127.0.0.1:19090", user, password, verify_tls=False)`
at it and call `.spawn(["cmd.exe", "/c", "whoami"])`.
