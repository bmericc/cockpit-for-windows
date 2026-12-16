# Windows handoff · 2026-12-16

**Next task** — Verify the new Overview and Services pages on Windows. The user confirmed login and the dashboard shell before the new pages landed. Native page data and service actions remain unverified.

## Windows test machine

Use the working deployment in `%USERPROFILE%\OneDrive\Desktop\CockpitLauncher` under the test account. Launch `CockpitLauncher.exe` there and use **Gateway'i Başlat** if the gateway is stopped. Follow the [deployment checks](windows-development.md#launcher-test) before browser testing. Pulling and building the repository alone does not update this folder.

## Pick up the work

The feature commit is `7a96fbd63` on `main`. From the repository root in PowerShell, check for local work first. On a clean checkout of main, run `git pull --ff-only origin main`. Preserve any local edits if the checkout has diverged.

```powershell
git log -3 --oneline
dotnet build src/windows/ws
python -m unittest discover -s tests/windows -v
```

The current suite has 11 tests. Four require Windows. The dashboard tests run read-only PowerShell queries directly. They do not exercise the authenticated WebSocket. See [development checks](windows-development.md) before launching the gateway.

## Browser acceptance

1. Confirm the test instance serves the new build. Log in and open Overview. Compare the host, OS, CPU, BIOS and uptime with the test machine.
2. Wait for at least two successful refreshes. Check CPU, RAM, disk read/write and network in/out against Task Manager. Record missing counters or permission errors, including the account type and locale.
3. Open Services. Compare names and states with `Get-Service`, filter a service and refresh. Cancel any confirmation dialog. Leave running services unchanged. Start/stop behavior needs a separate disposable service test.
4. If native tests pass but the page fails, check the loaded `windows.js`, Shell routing, WebSocket channel close status and UTF-8 output. Report sanitized errors only.
5. Update [progress](progress.md) and this note with the Windows version, tested commit, checks, failures and next step.

## Evidence and boundaries

- On macOS, .NET SDK 10.0.100 built the gateway with zero warnings or errors. Seven tests passed and four skipped. Headless Chrome with fixtures checked rendering, filtering and cancellation.
- The active path is `system/windows.js` → `cockpit.spawn` → authenticated `stream` → Windows PowerShell. The Python bridge runs separately. The test machine already has the Launcher executable. Its source was outside the feature commit.
- The gateway listens on all interfaces. Use an isolated test environment. See [gateway coverage](ws-compatibility.md) for session and transport limitations.
