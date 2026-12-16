# Windows development checks

Use an isolated Windows test machine with the .NET 10 SDK, Windows PowerShell, Python 3 and a disposable account. Run from the repository root.

**Network scope** — Interactive Kestrel uses `ListenAnyIP(9090)` and `UseHttps()`. Opening localhost in a browser does not restrict the listener. Keep inbound access restricted. The [MSI service](windows-installer.md) defaults to loopback with its own certificate. Test optional LAN mode and upgrades only on disposable systems. The hosted smoke test uses the published v0.1.0 MSI as its baseline.

```powershell
dotnet --version
dotnet dev-certs https --check
dotnet build src/windows/ws
python -m unittest discover -s tests/windows -v
Get-NetTCPConnection -LocalPort 9090 -State Listen -ErrorAction SilentlyContinue
```

## Launcher test

The Windows test account has a working deployment on its OneDrive Desktop. The Launcher starts `Cockpit.Windows.Ws.exe` from its own directory. If port 9090 is occupied, identify the running instance first. Avoid starting another gateway with `dotnet run`.

From the repository root, compare the dashboard script with the deployed copy. A missing file or different hash means the deployment needs review before testing this revision.

```powershell
$deployment = Join-Path $env:USERPROFILE 'OneDrive\Desktop\CockpitLauncher'
$script = 'wwwroot\cockpit\system\windows.js'
Get-FileHash -Path (Join-Path 'src\windows\ws' $script), (Join-Path $deployment $script)
```

Preserve the working deployment before updating any files. Check the gateway binary and other page assets as well. Open the existing Launcher and click **Gateway'i Başlat** if the gateway is stopped.

```powershell
Start-Process -FilePath (Join-Path $deployment 'CockpitLauncher.exe') -WorkingDirectory $deployment
```

Open `https://localhost:9090/` and follow the [browser checklist](handoff.md). The web project copies wwwroot into build output. Rebuild after changing assets. Service hosting support is present, and interactive launch requires no service installation.

## Test coverage

- `test_dashboard.py` checks page wiring and runs the inventory, metrics and service-list queries on Windows. These queries are read-only.
- `test_bridge.py` covers the separate P0 stdio bridge, including a Windows-only native host-info test.
- `gateway_contract_check.py` is a separate manual client test. Its module header documents the external client dependency and login prompt. Keep credentials out of arguments and logs.
- On macOS or Linux run `python3 -m unittest discover -s tests/windows -v` and `node --check src/windows/ws/wwwroot/cockpit/system/windows.js`. Native tests skip outside Windows. A cross-build cannot validate Windows logon or process execution.

See [gateway coverage](ws-compatibility.md) and [ADR 0003](adr/0003-cockpit-ws-contract.md) for protocol details.

## Local HTTPS checks

Use HTTPS directly for sign-in and API clients. With the Launcher running, run:

```powershell
dotnet dev-certs https --check --trust
py -3 tests/windows/check_https_redirect.py
curl.exe -sS -L -o NUL -w "%{http_code} %{url_effective}" http://localhost:9090/
```

For development only, the account running the gateway can use `dotnet dev-certs https --trust` with user consent. This trust does not extend to another computer. Never distribute a private key with the project.

## Shell language regression

Run `py -3 tests/windows/check_locale.py` against a trusted local Gateway. This checks base1 catalog selection without logging in. In a signed-in browser select Türkçe, reload, and confirm Shell controls render, including “Oturumu kapat”. Check that cockpit.user() resolves with the account object and that no destructuring error occurs. Switch back to English to check cache isolation.
