# Windows handoff · 2026-12-22

**Microsoft Store** — Submission 1 is in certification for x64 package `1.0.0.0` with Cockpit `0.1.2`. The [isolated service test](https://github.com/bmericc/cockpit-for-windows/actions/runs/49999178186) at `5448ba534` passed. The `runFullTrust` and `packagedServices` justifications and the [public privacy policy URL](https://github.com/bmericc/cockpit-for-windows/blob/main/docs/privacy.md) are on file. Next, check the [Partner Center status](https://partner.microsoft.com/en-us/dashboard/products/9PJCMG62K809/overview) for the certification decision. Publishing is on hold until the owner selects Publish now. See the [Store submission record](progress.md#2026-12-17--microsoft-store-msix-draft).

## [v0.1.5 published](https://github.com/bmericc/cockpit-for-windows/releases/tag/v0.1.5) at 12f988dc6

The downloaded MSI passed SHA-256 and version checks. On a clean Windows 11 v0.1.5 installation, sign in via Hello with a Microsoft-linked local account. Cancel first-use elevation, retry, then verify the S4U task and MCP identity after desktop logout. Live elevation and remote reproduction remain unverified.

The superseded v0.1.8 release and tag were removed. Use build.ps1 without arguments for local tests. Development builds stay private and keep the baseline MSI version. See [build instructions](windows-installer.md#build-and-distribute).

## Hosted upgrade checks

The original development installer run timed out without a step log. Its unchanged rerun and [split phase check](https://github.com/bmericc/cockpit-for-windows/actions/runs/50888983632) passed. See [development checks](windows-development.md) for timeouts. The next distinct case is a same-version development install over an existing development build.

## Current Windows installations

Both hosts upgraded in place from v0.1.4 to public v0.1.5 (`12f988dc6`). Both services and both existing MCP connections passed live checks. No new task was enabled. The Windows language default and optional update task are in source from `862509880` onward. The next live checks are first launch in a fresh browser profile and an authorized task run across a newer stable release on a disposable host.

**Next check** — On each host, sign in with Hello, refresh the page, confirm **Session → Application password** appears only in the Session menu, then sign out and verify the return to login. If a 401 recurs, correlate the gateway time with `Cockpit.Windows.Ws` Application events. The previous cause is still unknown.

## Earlier Windows test builds and release history

**Windows 10 local test** — Unpublished MSI 0.1.7 at 59bb8d5b6 is installed. The Application event source is registered and tested. S4U now allows 3000 ms and three live MCP calls passed. The original 401 cause is unconfirmed. Check the local Session-only application password link and logout in the browser. Correlate any new 401 with Cockpit.Windows.Ws warnings.

**Windows 11 Hello history** — Local MSI 0.1.6 from `codex/windows-hello` at base `f053b73a2` opens the signed-in Shell at `https://localhost:9090/system`. The maintainer completed a live PIN sign-in and opened Terminal. The in-app PowerShell, Hello worker and desktop shell had the same Windows owner SID, and the worker did not start a console host. The automatic service is running as LocalService. The fixture verified logout. The next manual check is browser cancellation and password fallback. See [Windows Hello testing](windows-development.md#windows-hello).

**GitHub release** — [v0.1.4](https://github.com/bmericc/cockpit-for-windows/releases/tag/v0.1.4) published at 108c0db2d. The downloaded MSI reports 0.1.4 and matches the published SHA-256. At publication the Windows 10 test host still ran local 0.1.7. A direct upgrade from the public 0.1.3 MSI remains unverified. The hosted upgrade baseline remains 0.1.0.

**App passwords** — `codex/windows-hello` adds the Session page and S4U worker for cockpit-ws/MCP clients. The Windows component fixture verified password issuance, revocation and the Hello pipe owner's SID. Local MSI 0.1.7 is installed, and the approved persistent S4U startup task is running at limited run level. The disposable account's task registration returned access denied; the revised offline test explicitly grants its batch logon right and adds it to Users. The second elevated test launch was canceled at Windows consent. Run `tests/windows/check_app_password_offline.ps1` elevated on the test host, then verify the Session menu from an authenticated browser.

**UI follow-up** — The installed MSI 0.1.3 now contains revision `b08574459`, including the integrated application password settings page, text-only credential values with copy buttons, and original-tab Hello flow. The installed executable hash matches the build, the HTTPS version resource reports 0.1.3, the service and S4U task are running, and the new menu manifest and web assets are present. The next live test is PIN completion in the original tab and the authenticated settings page.

**MCP diagnostics** — The test PC runs a local 0.1.3 build from `9f8e57482` plus S4U handshake diagnostics. The refreshed MSI preserved app-password configuration and restored the running S4U task. Four live MCP `whoami` calls passed after installation. If the WebSocket returns 401 again, match the Gateway timestamp to the `Cockpit.Windows.Ws` Application event and check its stage, reason, timing, and HRESULT. The event source is registered on this test PC. MSI provisioning does not yet register it.

## CI and distribution

**MSIX CI** — Pushes to `main` run the MSIX service smoke test. The [first main run](https://github.com/bmericc/cockpit-for-windows/actions/runs/50240940980) passed at `d47f5a08b`.

**Code signing** — SignPath Foundation declined the application on 2026-12-16 because the project had insufficient public visibility and adoption. It invited a new application once the project gains broader recognition. Before reapplying, gather links to independent coverage and evidence of sustained community activity. If evaluating paid SignPath, confirm publisher eligibility and current pricing. v0.1.2 remains unsigned. See the [application record](progress.md#2026-12-16--signpath-foundation-application).

[v0.1.2](https://github.com/bmericc/cockpit-for-windows/releases/tag/v0.1.2) published at 05cc9c8a9. [Installer run](https://github.com/bmericc/cockpit-for-windows/actions/runs/49818478114) passed. The downloaded x64 MSI matched the SHA-256 file and reported ProductVersion 0.1.2. Next, verify the v0.1.1 to v0.1.2 upgrade on a disposable test host.

**Dependabot** — `.github/dependabot.yml` tracks NuGet (`src/windows/ws`) and GitHub Actions monthly, grouped. Confirm the first Dependabot run after merge. `.gitguardian.yaml` excludes `tests/windows/**` from GitGuardian; old incidents need closing in its dashboard.

**After f66c78c8b** — Both test hosts run the v0.1.1 MSI with newer web assets. Overview reads the installed service product version and the first eight SHA-256 digits of the installed windows.js. This file fingerprint can vary with line endings. Check the version under Overview after refreshing an existing tab. The Windows script updates only the cached localhost system menu before Shell starts. Keep the upstream bundle unchanged.

**[v0.1.1 released](https://github.com/bmericc/cockpit-for-windows/releases/tag/v0.1.1)** at 7e4ac1873. Downloaded MSI checksum verified. [Hosted preflight](https://github.com/bmericc/cockpit-for-windows/actions/runs/49785100148) passed at 515ff0f54. Check a second device on a trusted subnet after opting into LAN access. Verify the certificate before signing in.

**Windows 10 check** - After fd4d28b02, deployed the six web assets including packet fallback to the Windows 10 test VM. Its previous web root is under the SSH user's cockpit-test-fd4d28b02/backup directory. Three formatted CIM classes are missing. Two native samples returned CPU, memory, disk rates and packet rates. Authenticated Chrome verified Overview refreshes, Storage and Networking. After 3843b8041 direct sampling lowered native query time to 2.24 seconds. The v0.1.1 MSI predates the web updates. The user reported a false-positive response from the antivirus vendor. Windows 11 was repaired with the verified original MSI after removing the orphaned Cockpit service entry. No antivirus exclusion added.

**Next task** — The [v0.1.0 installer run](https://github.com/bmericc/cockpit-for-windows/actions/runs/49779524159) passed install, restart and removal at 2e68aba7a. See [installer notes](windows-installer.md). Test service sign-in, user identity and PowerShell in a clean VM. The original Launcher is a separate interactive deployment. Verify authenticated PowerShell spawning after removing the startup desktop permission changes. Check two metric refreshes, Services, Logs and Terminal in the browser. Earlier user observations of statistics and Services preceded this fix.

Windows 11 Pro build 26300, SDK 10.0.405. See [progress](progress.md) for deployment and test evidence.

## Repository baseline
The tag `windows-before-cleanup-20261216` pins `3266a3112` including upstream Linux sources, tooling and submodule revisions. Historical upstream paths refer to that tree. The Windows build uses checked-in assets. Keep the existing Launcher deployment until a new runtime test is requested.

## Windows test machine

Use the working deployment in `%USERPROFILE%\OneDrive\Desktop\CockpitLauncher` under the test account. Launch `CockpitLauncher.exe` there and use **Gateway'i Başlat** if the gateway is stopped. Follow the [deployment checks](windows-development.md#launcher-test) before browser testing. Pulling and building the repository alone does not update this folder.

## Pick up the work

The feature commit is `7a96fbd63` on `main`. From the repository root in PowerShell, check for local work first. On a clean checkout of main, run `git pull --ff-only origin main`. Preserve any local edits if the checkout has diverged.

```powershell
git log -3 --oneline
dotnet build src/windows/ws
python -m unittest discover -s tests/windows -v
```

Run all 15 tests (seven Windows-only). Compare Logs with Get-WinEvent -LogName System -MaxEvents 50. Verify Terminal with Get-Date, a variable across commands, and Disconnect. Direct tests do not exercise the authenticated WebSocket.

## Browser acceptance

1. Confirm the test instance serves the new build. Log in and open Overview. Compare the host, OS, CPU, BIOS and uptime with the test machine.
2. Wait for at least two successful refreshes. Check CPU, RAM, disk read/write and network in/out against Task Manager. Record missing counters or permission errors, including the account type and locale.
3. Open Services. Compare names and states with `Get-Service`, filter a service and refresh. Cancel any confirmation dialog. Leave running services unchanged. Start/stop behavior needs a separate disposable service test.
4. If native tests pass but the page fails, check the loaded `windows.js`, Shell routing, WebSocket channel close status and UTF-8 output. Report sanitized errors only.
5. Update [progress](progress.md) and this note with the Windows version, tested commit, checks, failures and next step.

## Evidence and boundaries

- On macOS, .NET SDK 10.0.100 built the gateway with zero warnings or errors. Seven tests passed and four skipped. Headless Chrome with fixtures checked rendering, filtering and cancellation.
- The active path is `system/windows.js` → `cockpit.spawn` → authenticated `stream` → Windows PowerShell. The Python bridge runs separately. The test machine already has the Launcher executable. Its source was outside the feature commit.
- The interactive gateway listens on all interfaces. The MSI service defaults to loopback and supports optional private IPv4 LAN access from v0.1.1. Use an isolated test environment. See [gateway coverage](ws-compatibility.md) for session and transport limitations.
Launcher deployment ff6892b1a verified on 9090. Chrome followed HTTP to the trusted localhost HTTPS login page. Authenticated checks remain pending.
Login assets updated on Windows 11. At the next full deployment, verify the classic logo on a pre-22000 host. The host-based rewrite is built but not installed in the current Launcher binary.
The Launcher now runs the rebuilt gateway with Windows edition detection, nested /user reply and CockpitLang catalog selection. Check Turkish Shell reload after sign-in. Verify the Turkish navigation and read-only SSH keys dialog after Gateway restart. Login and Shell HTML are cached at startup.
Dashboard fallback deployed over the existing Launcher. Check the authenticated LAN browser after a hard refresh for Turkish labels and live data. Run node tests/windows/check_dashboard_locale.js for offline regression coverage.
