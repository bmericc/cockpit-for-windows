# Windows development checks

Use an isolated Windows test machine with the .NET 10 SDK, Windows PowerShell, Python 3 and a disposable account. Run from the repository root.

**Network scope** — Interactive Kestrel uses `ListenAnyIP(9090)` and `UseHttps()`. Opening localhost in a browser does not restrict the listener. Keep inbound access restricted. The [MSI service](windows-installer.md) defaults to loopback with its own certificate. Test optional LAN mode and upgrades only on disposable systems. The hosted smoke test uses the published v0.1.0 MSI as its baseline. The installer workflow runs baseline installation, LAN upgrade and LAN verification with removal in separate steps. Each runs in a child process with a four-minute deadline and a five-minute workflow step limit. Check the last reported phase and MSI action before retrying. If the runner stops reporting entirely, compare a rerun of the same revision before attributing the timeout to a package.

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

## Windows Hello

On Windows 10 build 19041+ and Windows 11 with a PIN configured, select **Sign in with Windows Hello** at `https://localhost:9090/` and complete the Windows Security prompt. In the MSI browser flow, verify that the Shell opens at `https://localhost:9090/system`. To test the standalone flow, open **Cockpit for Windows** from Start or run a development gateway with `--windows-hello` in a regular desktop session. That flow opens the Shell at a temporary `cockpit-*.localhost` address. Open Terminal and run `whoami /user`. Compare the SID with the SID from a regular PowerShell window in the same Windows session. Sign out and confirm that the Hello session can no longer run commands. Cancel a new Hello prompt to verify the password option remains available.

For an MSI test, verify that clicking the browser link opens Windows Security without launching a separate Windows Terminal window. Check again after the Shell has loaded. The interactive test can run alongside a working Cockpit service. Leave the existing service and its certificate in place.

## App passwords

On an isolated Windows host with the MSI installed, run `pwsh -File tests/windows/check_app_password_offline.ps1` from an elevated terminal. It creates a disposable local user that never signs in to the desktop, provisions its S4U worker, grants it start and stop rights on a disposable service, and drives the installed gateway over HTTPS and the `cockpit1` WebSocket. It checks the Windows SID, batch token and session ID, starts and stops the test service, and verifies revocation. It removes the task, service and user on exit. The separate browser check is to open **Session → Application password** from a signed-in localhost Shell.

Run `node tests/windows/check_session_menu.cjs` to check the menu observer against a late-mounted dropdown. In the signed-in Overview, check that System information shows the installed Cockpit version from `/static/windows-version.json`.

Run `node tests/windows/check_hello_login.cjs` to exercise browser-side retries after custom protocol activation, including a resumed attempt. In a live browser, confirm the original login tab reaches `https://localhost:9090/system` after PIN entry.

Run `node tests/windows/check_app_password_ui.cjs` to exercise the display-only credential values, copy action, and clearing of secrets when the Shell hides the settings page.

Run `node tests/windows/check_app_password_locale.cjs` to check the settings page and Session entry in every supported Cockpit language, including right-to-left layout metadata. To diagnose client sign-in failures on a build with app-password logging, look for Cockpit warnings in the Windows Application log. Reasons are recorded without credentials or cookies.

### Windows 10 sign-in checks

On Windows 10, test both first-time Windows Hello setup and a second sign-in using the same local account. Test cancellation and password fallback. With LAN enabled, visit the local private IPv4 URL on the host and verify that Hello stays on that origin. From a second machine, verify password-only login and rejection of Hello redemption even with the target Origin header. Verify that an elevated launcher cannot start Hello. Run `node tests/windows/check_hello_login.cjs` and `node tests/windows/check_password_login.cjs` for simulated browser flows. Neither test verifies the Windows Security dialog or a live antivirus decision.

### Live MCP and logout checks on both Windows versions

Use the [v0.1.4 results](progress.md#2026-12-21--windows-10-and-11-release-verification) as a baseline. Record the installed revision, test window and time zone. Confirm the Application log source exists before interpreting a lack of warnings.

1. Run five independent `whoami` calls per host through the gateway. Verify Cockpit transport, exit code 0 and the expected identity. Record only the counts.
2. Compare the gateway results with Application events from `Cockpit.Windows.Ws` in the same window. Distinguish login rejection from an S4U failure during WebSocket upgrade.
3. Sign out in the browser and check the redirect directly. Separately inspect Cockpit processes and established connections. Distinguish the desktop Hello worker from the automatic service and scheduled S4U worker, which should remain running. A listening port alone is not an active session.
