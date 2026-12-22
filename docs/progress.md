# Windows port progress

## 2026-12-15 — P0 source and protocol checkpoint

- Imported full upstream Git history into `codex/windows-port` and pinned Cockpit tag `374` at `b7de6156607a02d729eb5ed51b0ae618b1afab5c`. `upstream` fetch remote points to the Cockpit project. No push or publish.
- Recorded portability audit, provisional architecture decisions, protocol matrix and machine-readable capability manifest.
- Added a stdio-only Python bridge proof of concept with Cockpit version 1 framing and a private `windows-host-info1` channel. On Windows it obtains hostname, OS release/version, CPU count and physical memory from the running machine. No HTTP endpoint or unauthenticated remote access is provided.
- Portable tests: `python3 -m unittest discover -s tests/windows -v` (6 passed, one Windows-only process test skipped on Linux).
- Native Windows 11 test: copied only the P0 bridge and contract test into a temporary directory on `vivowindows11`, then ran `C:\Users\bahri\AppData\Local\Programs\Python\Python312\python.exe -m unittest discover -s tests\windows -v`. All 7 tests passed, including a real subprocess handshake and Win32 hostname/CPU-count/physical-memory assertions. Host reported Python 3.12.10 and Windows kernel version 10.0.26300.10253. No Windows Service or firewall setting was changed.
- Upstream shell frontend build: `node build.js shell` succeeded on Linux after its Node dependency checkout.
- Upstream Python pytest suite cannot start in the current environment: required `pytest-asyncio` plugin is missing.
- P0 acceptance gaps: no authenticated browser session, gateway, live CPU/RAM metrics, upstream frontend integration or Windows executable packaging. Server 2022/2025 remain untested.

Next: decide gateway/authentication architecture and build a secure read-only P1 vertical slice. Do not deploy a service or open a firewall during this checkpoint.

## 2026-12-15 — `cockpit-ws` Windows priority

- Audited the upstream `src/ws` build and startup. `gio-unix-2.0`, PAM, `libsystemd`, Unix sockets and process/session code prevent a simple Windows recompile. ADR 0002 records the replacement-gateway experiment and remaining direct-port option.
- Added `src/windows/ws`, a .NET 10 Kestrel gateway experiment. It binds loopback port 9090, uses Windows Negotiate, restricts authenticated requests to the gateway process SID, checks WebSocket origin, and forwards Cockpit WebSocket message bodies to the fixed Python bridge over stdio. The authenticated `/probe` page requests one real host-info channel.
- On Windows 11, the project built with .NET SDK 10.0.405: zero warnings and zero errors. Locked NuGet dependencies are recorded in `packages.lock.json`.
- Verified `127.0.0.1:9090` listening only. Unauthenticated `/health`, `/probe` and WebSocket upgrade requests returned 401. Edge from the user's desktop session returned 200 with `{"status":"ok"}` for authenticated `/health`. `curl` in an SSH session had no SSPI credentials (`SEC_E_NO_CREDENTIALS`); that is an environment limitation, not a successful authenticated curl check.
- Browser WebSocket exchange through `/probe` remains unverified until the interactive browser test completes. The temporary gateway process was stopped after the HTTP checks. The temporary .NET 10 SDK and source copy remain in the test user's Temp directory for the next validation run; the SDK's first-run setup also created its ordinary per-user development certificate and ASP.NET Data Protection key. No TLS, full Cockpit shell route, service-hosted identity delegation or remote access is implemented. This gateway is not a production server.

## 2026-12-15 — Pivot to the real `cockpit-ws` client contract (ADR 0003)

- Found the actual consumer of this port: the user's own `cockpit-mcp-gateway` project (`~/Web/cockpit-mcp-gateway`), which already manages a large fleet of Linux Cockpit hosts and is meant to add Windows targets the same way. Read its `cockpit_client.py` and `tests/fake_cockpit.py`: the real protocol is HTTP Basic `GET /cockpit/login` -> `cockpit` cookie, WebSocket `/cockpit/socket` subprotocol `cockpit1` with server-first `init`, and a `stream` channel that spawns `argv` and reports `ready`/data/`done`/`close{exit-status,message}` or `close{problem}`. This is not what the Negotiate-based P0 gateway implements.
- Rewrote `src/windows/ws/Program.cs` to this contract: HTTP Basic validated via `LogonUser`, per-(IP,user) login throttling, HTTPS on a locally generated self-signed cert (still loopback-only), and a `stream`/`spawn` channel that runs the given argv as the authenticated Windows account (same-identity fast path to avoid needless cross-user spawn, `WorkingDirectory` fixed to System32 to avoid an unreadable-Temp failure, `superuser:"require"` always refused). Dropped the Negotiate package dependency and its now-stale `packages.lock.json` (regenerate with `dotnet restore -p:RestoreLockedMode=false` on Windows, then commit the new lock file). The gateway no longer serves the prior `windows-host-info1` stdio-bridge channel or `/probe`; any `open` payload other than `stream` now gets `close{problem:"not-supported"}`. `src/windows/bridge.py` and its standalone `tests/windows` suite are untouched and still runnable on their own; wiring a bridge-backed channel back into the gateway is future work, not done in this pivot.
- Recorded this as ADR 0003 (supersedes ADR 0002's auth/bind decisions) and updated `docs/ws-compatibility.md` and `docs/windows-development.md` accordingly.
- Not yet verified on Windows: this Mac's local `dotnet` is 5.0.202 (too old for `net10.0-windows`), so the rewrite has not been built or run. A review pass caught and fixed several issues before any build attempt: a top-level-statement ordering error, a lambda discard that bound to the wrong parameter, an ephemeral-key self-signed certificate that Kestrel/SChannel would reject on first run, inverted local-account domain handling for `LogonUser`/process spawn, stdin never closed (risk of a hang on commands that read stdin to EOF), cancellation not reliably killing a blocked synchronous pipe read, loopback binding missing `::1`, and UTF-8 characters that could be split across stdout read chunks. Still open and untested: console output encoding (OEM code page vs. the client's UTF-8 expectation) with non-ASCII text, and cross-user spawn from a gateway launched inside an SSH session, which may hit window-station/desktop ACL failures that are a Windows platform constraint, not a code bug.
- Known integration gap left to the other project, not this one: `cockpit-mcp-gateway`'s `make_cockpit_runner` sends Unix-shaped argv (`["sh","-c", command]` for string commands). This gateway runs argv exactly as given, so Unix commands correctly fail `problem:"not-found"` on Windows; OS-aware argv translation belongs in `cockpit-mcp-gateway`.

A second review pass found two more compile errors (a type removed by the first edit, a `Span<byte>` passed where `byte[]` was expected) and a UPN-login domain bug (a UPN username must carry no separate `LogonUser`/process-spawn domain argument, not `"."`); all are fixed. Added `tests/windows/gateway_contract_check.py`, a harness using `cockpit-mcp-gateway`'s own `cockpit_client.CockpitSession` to check login rejection, a real `spawn` exit status, a `not-found` problem, and the `superuser` refusal — it reads the password via `getpass`/an env var, never a hardcoded value.

## 2026-12-15 — Built and smoke-tested on `vivowindows11`

- Built clean on .NET 10.0.405: 0 warnings, 0 errors. Regenerated and committed `packages.lock.json`.
- A hand-rolled self-signed certificate (`CertificateRequest.CreateSelfSigned` + export/reload) was replaced with ASP.NET Core's own `dotnet dev-certs https` certificate (`UseHttps()` with no explicit certificate) after the hand-rolled one appeared to crash the process on first handshake — see below for why that diagnosis was initially wrong.
- Real root cause of every early "crash on first request," including a from-scratch minimal Kestrel app with no gateway code at all: **not a code or TLS bug**. OpenSSH for Windows puts commands run over one SSH exec into a Job Object; a child process started with PowerShell's `Start-Process` stays in that job unless it explicitly breaks away, and Windows kills the whole job (so the "detached" gateway process too) once the launching SSH exec session ends — which always happened a few seconds before the next, separate SSH/curl call that tried to use it. Launching via WMI (`Invoke-CimMethod -ClassName Win32_Process -MethodName Create`) instead creates the process outside that job, and it survives. No TLS, certificate, or Kestrel configuration change was actually needed; the `UseHttps()`-with-dev-cert simplification is kept anyway since it is simpler and equally correct.
- With a WMI-launched gateway: `GET /cockpit/login` with no credentials returns 401. Six Basic-auth attempts for a nonexistent username returned 401 five times, then 429 on the sixth, through an SSH-forwarded tunnel — confirming login, the self-signed/dev cert TLS handshake, and the login throttle all work as designed.
- Not yet run: the `stream`/`spawn` channel, cross-user spawn, `not-found`, and `superuser` refusal, because `gateway_contract_check.py` needs a real Windows account's credentials and account creation needs the user's explicit sign-off (asked, not yet answered).

Next: once a disposable test account exists, run `gateway_contract_check.py` against it (launch the gateway via WMI, not `Start-Process`, if driving this over SSH again) to verify the spawn round trip, cross-user spawn, `not-found`, and `superuser` refusal. Do not bind to a network interface without explicit approval and a firewall review.

## 2026-12-15 — Cross-user spawn fixed; all contract checks pass

- Created a disposable local test account (`cockpit-test`, standard user, user approved) and ran `gateway_contract_check.py` against it. Cross-user spawn (`ProcessStartInfo.UserName`/`Password`) failed every time with exit `-1073741502` (`STATUS_DLL_INIT_FAILED`, `0xC0000142`) and empty output. `LoadUserProfile=true` made no difference — ruled out.
- Replaced cross-user spawn with `CreateProcessWithLogonW` directly (new `NativeSpawn` static class: manual pipes, `STARTUPINFO.lpDesktop=""`, `CreateProcessWithLogonW` P/Invoke) to get past what looked like a window-station/desktop ACL failure. This alone did not fix it and introduced a second, worse bug: the fix hung instead of failing. Root cause: anonymous pipes from `CreatePipe` are never overlapped-capable, so a `FileStream(..., isAsync: true)` on one silently falls back to a blocking `ReadFile` on a thread-pool thread that a `CancellationToken` cannot actually interrupt — combined with `CreateProcessWithLogonW`'s pipes not reliably signaling EOF on this platform, a pending read could never be unblocked at all. Fixed by creating the stdout/stderr pipes as named pipes with `FILE_FLAG_OVERLAPPED` instead, which supports true cancellable async reads, and by waiting on the native `CreateProcessWithLogonW` process handle directly (`WaitForSingleObject`/`GetExitCodeProcess`/`TerminateProcess`) instead of `Process.GetProcessById`.
- With the hang fixed, the real exit code became visible: still `STATUS_DLL_INIT_FAILED`, unchanged by `lpDesktop=""`, `lpDesktop="winsta0\\default"`, or swapping `CREATE_NO_WINDOW` for `CREATE_NEW_CONSOLE` — none of those were the actual cause.
- Actual root cause, found via `advisor` review: the gateway process itself was running in **session 0** (confirmed: `(Get-Process -Id <gateway pid>).SessionId` was `0`, while `bahri`'s interactive session is `1`) because it had been launched via WMI `Win32_Process.Create`, which always creates in session 0. `CreateProcessWithLogonW` spawning a console-subsystem child (`cmd.exe`) across that session boundary is what failed, not anything in this gateway's own flags. Confirmed by launching the same build via a one-shot `Register-ScheduledTask` job running as `bahri` with `LogonType Interactive` (session 1): all four `gateway_contract_check.py` checks passed, including `whoami` returning `vivowindows11\cockpit-test` as stdout.
- This is a real constraint for how this gateway must eventually run: `CreateProcessWithLogonW`-based cross-user spawn needs the gateway's own process to be in an interactive session, not session 0. A Windows Service (the likely real deployment shape) runs in session 0 by default, so cross-user spawn there would need either `CreateProcessAsUser` with an explicit window-station/desktop DACL grant for the new logon SID (the classic PsExec/KB165194 approach), or running the gateway itself as a per-session component rather than a session-0 service. Not decided or built; flagged for ADR 0003 follow-up.
- The `winsta0\default` and `CREATE_NEW_CONSOLE` attempts were reverted once disproven; the named-pipe and native-process-handle changes are kept, since they are what made the real error visible and are correct regardless of the session-0 finding.
- Reverted test state: the `cockpit-ws-test` scheduled task was removed and the test-launched gateway process was stopped after the checks passed. `cockpit-test` test account is kept on `vivowindows11` (user's explicit choice) for further testing.

## 2026-12-15 — Minimal browser UI: login page and a line-mode terminal

- User's explicit scope decision: a minimal browser UI (login page + one terminal page), not a port of the upstream Cockpit shell (dashboard, metrics1, dbus bridge, package manager) — that would need Linux-only subsystems this gateway has no Windows equivalent for.
- Added inbound stdin forwarding, which the gateway previously discarded entirely (fine for the one-shot `cockpit-mcp-gateway` spawn use case, but required for an interactive terminal): `ChannelContext` now carries a `ChannelWriter<byte[]>`, the socket loop forwards non-control frames to it, and a new `ForwardStdin` helper drains it into the spawned process's stdin for both the same-identity (`Process.StandardInput`) and cross-user (`NativeSpawn.Result.Stdin`, now kept open instead of closed right after spawn) code paths. A client's `done` command for a channel, previously ignored, now completes that channel's stdin.
- Added `wwwroot/index.html` (login) and `wwwroot/terminal.html` (a plain `<pre>` + input box line-mode terminal, not a PTY/xterm.js terminal), served via `UseDefaultFiles`/`UseStaticFiles`; `Cockpit.Windows.Ws.csproj` needed an explicit `CopyToOutputDirectory` content item, since `Microsoft.NET.Sdk.Web` only copies `wwwroot` on `dotnet publish`, not plain `dotnet build`, and this slice runs straight from the build output.
- User asked for the login page to look like real Cockpit's: `index.html`'s markup and CSS are copied from upstream `pkg/static/login.html`/`login.css` (confirmed self-contained, "Login page is standalone, all related CSS is here"), with this gateway's own small script in place of upstream's `login.js` (host-key verification, PAM conversation/MFA, and remote-host selection are all upstream login.js features this backend has no equivalent for, so those markup sections stay in place, hidden, for visual fidelity but are never unhidden). No distro branding assets (`logo.png`, `brand-large.png`, `anaconda-branding.css`) exist for this gateway; `#brand` uses login.css's plain-text `.text-brand` variant instead, and the upstream `RedHatText` web font is not copied (missing `fonts/RedHatText/*.woff2`; `font-display: fallback` means the browser's default sans-serif is used instead, not a visible break). Verified against a static copy with a screenshot: matches the real login page's layout.
- Verified end-to-end against the live gateway (session 1, as before): `gateway_contract_check.py` still passes all four checks, and a new raw-WebSocket test (`cockpit1` handshake, open a `stream` channel spawning bare `cmd.exe`, send `echo HELLO_FROM_TEST` as a data frame) got the real `cmd.exe` banner, prompt, and command echo back — confirming stdin forwarding works for cross-user spawn. (The first attempts at this test failed with the WebSocket closing right after the handshake; root cause was the test script itself omitting the empty-channel `"\n"` prefix cockpit's wire framing always requires, even on control messages — not a server bug. Fixed by prefixing every control-message send with `"\n"`.)
- Confirms the already-known OEM-code-page vs. UTF-8 console encoding gap (ADR 0003): the `cmd.exe` banner's Turkish copyright line (`Tüm hakları saklıdır`) comes through garbled over the WebSocket. Not fixed in this change.
- Reverted test state again: the second `cockpit-ws-test` scheduled task and its gateway process were stopped and removed after these checks passed.

## 2026-12-15 — Real upstream shell served (interface only; no page content behind it)

- User's revised scope: port the real Cockpit shell's *interface* 1:1, not the minimal hand-rolled terminal page; pages for services this gateway has no backend for (systemd, networking, users, ...) are expected to come up empty rather than being built out.
- Built the real `shell` package on a Linux machine (`tokay`, 192.168.0.125, chosen with the user): `npm install` then `node build.js shell` against the already-checked-out `~/Workspace/cockpit-for-windows` (git history already had the dependencies resolved there from an earlier session; this Mac has no working build of Cockpit's own `tools/node-modules` checkout mechanism, which rejected a plain `npm install`'s result). Found and preserved (via `git stash`, not discarded) an uncommitted, pre-ADR-0003 experiment already sitting in that checkout (Negotiate auth + Python bridge + a `windows-host-info1` probe page) before resetting it to `origin/main`; it predates this session's whole pivot and is superseded, but nothing was deleted.
- Copied the build's `dist/base1` (cockpit.js, the real client library) and `dist/shell` (the real shell UI: `shell.js`, `shell.css`, `index.html`, images, ~27 languages' translations) into `wwwroot/cockpit/base1` and `wwwroot/cockpit/shell`.
- `dist/shell/index.html` (not `shell.html`, which is upstream's own legacy-redirect stub) is the real page; it expects `../manifests-i18n.js` and `po.js` one level up, which real cockpit-ws builds dynamically from every installed package's manifest.json (`src/cockpit/packages.py:load_manifests_js`), not as a build artifact — added `GET /cockpit/manifests-i18n.js` (and `/manifests.json`), serving only the `shell` package's own manifest wrapped in the same `(function(root,data){...}(this, ...))` shape real cockpit-ws uses, and `GET /cockpit/po.js`, an empty-but-well-formed `cockpit.locale({...})` catalog (this gateway ships no translations). Serving only the `shell` manifest is deliberate, not a placeholder: with no other package's manifest to discover, shell.js's own nav has nothing from systemd/networking/users/etc. to show, matching the "empty, not built out" instruction above.
- `index.html`'s post-login redirect now goes to `cockpit/shell/index.html` instead of the hand-rolled `terminal.html` (still present, just not the default landing page anymore).
- Verified via curl against the live gateway (session 1, as before): all of `cockpit/shell/index.html`, `shell.js`, `shell.css`, `base1/cockpit.js`, `manifests-i18n.js`, `po.js`, `manifests.json` return 200 with the expected content, and `gateway_contract_check.py` still passes all four checks (this change touched only routing/static content, not the stream/spawn contract).
- Not verified: that `shell.js` actually boots cleanly in a real browser. This Mac's browser tooling cannot click through the gateway's self-signed dev-cert warning on the user's behalf (by design — no tool does that), so this needs the user's own browser, pointed at the gateway's real address, to confirm there is no further missing-channel or missing-endpoint error on first load. If shell.js calls anything beyond manifests/po/cockpit.js/the stream channel to boot (a `dbus` call for hostname, superuser detection, etc.), those are expected to fail individually and should not block the shell chrome from rendering — but that is unverified, not confirmed.
- Known cosmetic gaps, not fixed: the build's `dist/static/fonts` ships static per-weight Red Hat Text/Display/Mono `.woff2` files, not the variable-font files `wwwroot/static/login.css` (copied earlier from a different checkout) references by name, so the login page still falls back to the system font; no distro branding assets (`logo.png`, `brand-large.png`) were produced by this build either.

## 2026-12-16 — Windows Overview, metrics and Services

- The user confirmed Windows login and dashboard access before the new pages. Commit `845aae96c` contains the gateway and shell integration. Commit `7a96fbd63` adds Windows pages, fonts, the updated Windows Services dependency lock and dashboard tests.
- Overview reads inventory and performance counters via PowerShell. The next sample is scheduled five seconds after completion while visible. Charts retain 60 samples. Services supports manual refresh, filtering and confirmed start/stop requests under the signed-in identity.
- macOS validation with .NET 10.0.100 passed with zero warnings and errors. Python discovery passed seven tests and skipped four Windows-only tests. JavaScript syntax and Chrome fixture checks passed, including Turkish text, filtering and cancellation.
- Pending Windows checks include real counters, service enumeration and browser transport. No service state changes were tested. Follow the [handoff](handoff.md).

## 2026-12-16 — Windows test deployment

The user confirmed that browser tests use the existing `CockpitLauncher.exe` on the test account's OneDrive Desktop. The [Launcher test](windows-development.md#launcher-test) includes the deployment path and a script comparison. The deployed revision remains unverified.

## 2026-12-16 — Windows native verification and deployment

Local follow-up replaces the Linux Logs entry point with a filtered, read-only System event table and adds a Windows query test. V8 parsed the proposed JavaScript. Native tests, deployment and browser verification of this change are pending due to 0xc0000142.

The user also confirmed Services populated and reported a journalctl error in Logs. Check the Logs route and replace Linux journal access with a read-only Windows Event Log query under the signed-in identity.

Follow-up after reboot: the user confirmed the page opened and displayed statistics. Independent browser verification of refreshes, counter accuracy and Services remains pending because Codex process startup still failed with 0xc0000142.

Windows 11 Pro build 26300, revision `31e7384b6`, SDK 10.0.405. Locked build passed with zero warnings and errors. All 11 tests passed via `py -3 -m unittest discover -s tests/windows -v`, including native inventory, metrics and service enumeration. The existing deployment backup (474 files) and deployed publish output (479 files) matched SHA-256 checks. Single-file win-x64 publish required a separate source copy with RestoreLockedMode=false after NU1004. The repository lock stayed unchanged. Launcher reported automatic startup, but HTTPS on localhost:9090 refused connections and new shell and browser processes failed with 0xc0000142. No authenticated UI checks or service actions completed.

## 2026-12-16 — Event Log, PowerShell and desktop permissions

- Based on 31e7384b6. Windows 11 Pro 26300, SDK 10.0.405. Removed the startup Everyone grants and ACL replacement on WinSta0 and Default. Use an empty STARTUPINFO desktop string. Other apps also reported 0xc0000142. Causality is unconfirmed. Retest authenticated spawn and separately verify service hosting.
- Locked build passed without warnings. Both Windows scripts passed node --check. All 13 tests passed including direct System events and PowerShell state, UTF-8 and error recovery. No service actions. Verified 481 backup files before deployment.
Release ee67d33ee deployed and verified against 482 published files. Windows reported the Launcher start request cancelled. HTTPS and authenticated verification pending.

## 2026-12-16 — HTTPS redirect

Based on 6199b3084. The original listener accepted IPv4 and IPv6 but returned an empty HTTP response. Trusting the existing development certificate for this user resolved the localhost certificate error (verified HTTPS 200). Locked build and 13 unit tests passed. An isolated loopback build on 19090 passed the IPv4/IPv6 redirect script, including path/query preservation, untrusted Host, methods, Authorization and Upgrade. Release published for win-x64. Certificate lifecycle remains a proposal.
Deployed ff6892b1a through Launcher after checking the backup. All 482 published files matched SHA-256. IPv4 and IPv6 redirect checks passed on 9090. Curl followed one redirect to HTTPS 200 with verification enabled. Chrome displayed the localhost HTTPS login form. No authenticated actions performed.

## 2026-12-16 — Windows repository cleanup

- Verified remote tag `windows-before-cleanup-20261216` at `3266a3112`. Removed 1,348 tracked entries including Linux build, packaging, test and CI files, five submodule links and seven unused system assets. Added the Windows README. The resulting tree has 220 entries. Existing history, attribution, license texts, login, Shell and active Windows pages remain intact.
- Exported the staged index to a fresh directory. Release build passed with zero warnings/errors, framework-dependent publish succeeded and all 190 web source files matched the published copies byte for byte. All 14 tests passed including the new page dependency check.
- The unchanged Launcher deployment passed IPv4/IPv6 redirects and HTTPS 200. No new authenticated browser session or service actions. See the baseline tag for upstream build sources referenced in earlier entries.

## 2026-12-16 — Login logo

Based on e305fad13. Replaced the login heading with a local Windows SVG. Release build passed without warnings and all 14 tests passed. Backed up and updated login assets only. Chrome exposed the Windows image and login form on localhost, and the SVG returned HTTP 200. The running gateway binary is unchanged.

## 2026-12-16 — Windows edition on login

Based on b25142ce4. Release build and 14 tests passed. An isolated Gateway on localhost:19091 rendered Windows 11 Pro for both login paths, matching CIM. Copied its HTML and CSS to the backed-up Launcher web root. Chrome on 9090 showed the logo beside Windows 11 Pro. No credentials submitted.

## 2026-12-16 — User tuple and language selection

- Based on d876128d0. The bundled client unwraps reply[0] before destructuring [user]. Fixed GetAll to return the dictionary inside a tuple. An isolated build checked the serialized result with a synthetic Turkish username. No upstream JS changes.
- Release build passed without warnings. All 14 discovery tests passed. Verified 486 backup files and all 467 published files. The live Launcher passed the new base1 locale check (Turkish, English, unknown and missing cookie) and HTTPS redirects on both IP families. The live login page reports Windows 11 Pro. These HTTP checks do not cover a signed-in Shell reload.

## 2026-12-16 — Turkish Windows UI and SSH keys

- Based on fb22829af. User reported the page returned after the user tuple fix. Added Turkish labels for navigation, login, Windows pages and the SSH dialog. The SSH menu opens a read-only Windows public-key inventory instead of launching Unix scripts. No service state changes.
- Release build and 15 tests passed including a temporary public-key fixture. Node fixtures checked both service languages and the Turkish empty SSH dialog. Backed up and verified 11 deployed UI files. Authenticated browser confirmation pending.

## 2026-12-16 — Dashboard startup fallback

Based on 4151af254. The reported windowsPanel crash occurred when the translation helper was not callable. Load the shared script before page scripts and fall back to English if absent. Release build, 15 tests and node tests/windows/check_dashboard_locale.js passed. Verified eight served files after backup and deployment. Chrome showed Overview and metric cards without console errors on the direct localhost frame. Without a signed-in session, the data connection closed as expected. The reported LAN browser and its language preference still need confirmation.

## 2026-12-16 — Service installer preview

Based on 91ef0b6f5. Built a self-contained x64 MSI locally for the planned v0.1.0 tag. WiX validated the database. Read-only MSI inspection found ProductVersion 0.1.0, EXE 0.1.0.0, 202 files, ProgramFiles64Folder/Cockpit, service start type 2, LocalService and control events 163. Release build, 15 Python tests and Node dashboard locale tests passed. No installation, service changes or trust changes on the developer machine. The GitHub-hosted job covers install, restart and uninstall. A signed-in service browser session is still unverified.

The [v0.1.0 tag workflow](https://github.com/bmericc/cockpit-for-windows/actions/runs/49779524159) at 2e68aba7a passed on windows-2025. GitHub built the MSI, checked service installation, loopback binding, HTTPS login form with self-signed trust bypassed in CI, certificate reuse after restart, HTTP redirects and uninstallation, then uploaded the MSI and checksum. The local build also derived 0.1.0 from the exact tag without a version argument. No public Release was published.

## 2026-12-16 - LAN installer and GitHub releases

[Release v0.1.0](https://github.com/bmericc/cockpit-for-windows/releases/tag/v0.1.0) now includes the original tested MSI and checksum. The original tag is unchanged. Both READMEs credit upstream Cockpit and link to releases and CI.

Built the v0.1.1 candidate locally. Nine isolated checks of LanAccess.Allows passed, including a /25 boundary, IPv6, null and a public address sharing a prefix with a private interface. The initial hosted test at 81a7546ab stalled during the smoke step. 515ff0f54 adds stage logging and bounded waits. No local installation or firewall changes.

[Hosted preflight](https://github.com/bmericc/cockpit-for-windows/actions/runs/49785100148) passed at 515ff0f54, including local-only installation, restart, v0.1.0 upgrade with LAN enabled, certificate names, HTTP redirect to the IP login page, firewall scope and removal. No second device or authenticated session tested.

[Tag workflow](https://github.com/bmericc/cockpit-for-windows/actions/runs/49785613063) passed and published v0.1.1 at 7e4ac1873 as the latest GitHub Release. Downloaded the public x64 MSI (41406464 bytes) and verified SHA-256 79951389cb57ee2c6c8310a5ceede5c5fa7b70065d1ee4a670a23d7b052a701d against its published checksum.

## Windows 10 missing performance classes

After 2fd361a18, isolated optional counter queries and added a CPU fallback. All 16 Python tests passed locally including native Windows queries and simulated 0x80041010 with and without fallback data. Node locale checks passed. No authenticated Windows 10 browser test or deployment.

## Windows storage and networking after 7f778f692

Authenticated Chrome on Windows 10 Pro 19045 showed CPU and memory after the CPU fix, with missing disk and network rates. Added two read-only pages and independent fallback paths. Local Release build succeeded. Native queries listed one volume, one drive and seven non-loopback interfaces. Forced missing CIM performance classes produced nonzero disk rates. Network counters on the development host remained zero during a transfer. Deterministic fixtures verify rate math and unavailable counters. SSH public key rejected, no new deployment or remote service restart.
All 17 Python tests and Node locale checks passed locally.

## Windows 10 live checks after fd4d28b02

SSH key authentication succeeded. Backed up 195 web files, verified the update archive and six copied files, restarted only Cockpit and verified both menu entries and HTTP 200 responses. Windows 10 Pro 19045 reported Invalid class for the CPU, physical disk and network formatted counters. Direct disk counters worked. Both netstat and interface statistics returned zero byte totals despite rising packet counts. Added explicit packet units for these adapters and reset chart history when units change. Two native runs took 11.8 and 12.4 seconds for metrics and returned disk writes and nonzero incoming packets/s. Inventory found one disk, one volume and eight interfaces. Local Python suite (17 tests) and Node locale tests passed.
Authenticated Chrome confirmed two Overview samples with changing CPU, memory, disk and packet rates. Storage showed NTFS usage, one QEMU disk and three partitions. Networking listed eight adapters including two active gigabit links with packet totals.

## Faster Windows sampling after 3843b8041

Three missing CIM performance classes took 5.4, 4.7 and 7.5 seconds to fail in one Windows 10 diagnostic run. Direct counters now share a one-second window. Native metrics on that VM took 2242 and 2238 ms, down from 11789 and 12422 ms. The dashboard targets five seconds between starts, with a minimum one-second pause. All 17 Python tests and the Node locale checks passed. Windows 11 MSI repair returned 0 and both LAN and localhost returned the login form. Kaspersky reported zero detections in a file scan of the original installer and extracted EXE. No runtime terminal retest implied.
Windows 11 native checks using the updated source returned one drive and seven adapters. Two metrics calls including PowerShell startup took 3.91 and 3.53 seconds and included disk and packet traffic. These checks are independent of browser deployment.

## Windows menu and version checks after f66c78c8b

Authenticated Chrome on Windows 11 retained an old menu in an existing tab despite matching web assets. A fresh tab showed Overview, Storage (150 GiB physical disk) and Networking (seven adapters). Windows 10 also showed five-second updates and 298 services. The Windows localization script now refreshes the local menu before Shell restores its overlay. Node fixtures covered a stale menu, remote host preservation and blocked storage. All 17 Python tests passed. Overview reads the installed MSI gateway version and panel file fingerprint with inventory, outside the metrics loop.

## v0.1.2 release

[v0.1.2](https://github.com/bmericc/cockpit-for-windows/releases/tag/v0.1.2) published at 05cc9c8a9. [Installer run](https://github.com/bmericc/cockpit-for-windows/actions/runs/49818478114) passed. The downloaded x64 MSI matched the SHA-256 file and reported ProductVersion 0.1.2.
Before tagging, authenticated Chrome showed v0.1.1 and web fingerprint c6308e89 on both test hosts. Reloading the stale Windows 11 tab restored Storage and Networking. Neither host was upgraded during publication.

## Dependabot for the Windows port

Added `.github/dependabot.yml`: monthly, grouped updates for NuGet (`src/windows/ws`) and GitHub Actions only. The three open npm/lint PRs inherited from upstream were closed earlier; two stale `dependabot/npm_and_yarn/*` branches remain and need deletion with a normal git push. Config validated as YAML only; Dependabot has not run yet. First run will show on the repository Insights > Dependency graph > Dependabot page.

Added `.gitguardian.yaml` to exclude `tests/windows/**` from GitGuardian secret scanning (fake test credentials). It takes effect for new scans after merge to main. Existing incidents stay open in the GitGuardian dashboard and must be resolved there. Not verified against a live scan.

## Code signing follow-up

The maintainer confirmed submitting the SignPath Foundation application for open-source code signing. The v0.1.2 release shipped unsigned.

## 2026-12-16 — SignPath Foundation application

SignPath Foundation declined the free code-signing application, citing insufficient evidence of public visibility and adoption. Its review considers community adoption, independent coverage or discussion, institutional backing, and sustained activity. The response gave no numerical threshold and invited the project to reapply after it gains broader recognition.

SignPath suggested a paid subscription. On 2026-12-16, the Starter plan was listed at USD 500 per year before tax, billed up front. Its GlobalSign EV certificate requires a legally registered organization. [SignPath subscription details](https://docs.signpath.io/change-subscription)

## 2026-12-17 — Microsoft Store MSIX draft

Partner Center confirmed the Cockpit for Windows name reservation, the MSIX product draft, its package identity and the first submission draft. No package was uploaded or submitted for certification. Microsoft signs approved MSIX packages for Store distribution. The current MSI installs an automatic service under `LocalService`. Preserving it in MSIX requires the restricted `packagedServices` capability, which Microsoft reviews. [Store signing options](https://learn.microsoft.com/windows/apps/package-and-deploy/code-signing-options) · [App capabilities](https://learn.microsoft.com/windows/apps/package-and-deploy/app-capability-declarations)

Partner Center marked Properties and Age ratings complete. The maintainer completed the IARC step. The draft retail price was USD 0. Saved English (United States) and Turkish (Türkiye) listing text and certification testing notes. Both listings still require a desktop screenshot. The Properties draft includes privacy text describing local Windows authentication and session handling. Before certification, publish the policy at a public URL and link it in the Store listing and app. The Packages section had no upload, and certification was disabled. [MSIX app properties](https://learn.microsoft.com/en-us/windows/apps/publish/publish-your-app/enter-app-properties)

Uploaded separate English and Turkish 1600 × 900 PNG desktop screenshots captured from the live Windows 11 Overview on installed Cockpit v0.1.1, web fingerprint `c6308e89`. Redacted the signed-in account and computer name. Partner Center marked both listings and the overall Store listings section complete. Packages remained not started and the certification button was disabled.

Built the x64 Store MSIX with the reserved Partner Center identity. The `1.0.0.0` package contains Cockpit `0.1.2` and declares the automatic `Cockpit` service under `LocalService`. Start menu activation opens localhost in the default browser. The Store service listens on loopback. The local package inspection verified 196 web assets against source. The [disposable Windows runner](https://github.com/bmericc/cockpit-for-windows/actions/runs/49999178186) at `5448ba534` verified installation, the executable path under WindowsApps, automatic startup mode, the service identity, loopback HTTPS, anonymous rejection, restart, authenticated Shell response with a disposable account, and removal. The downloaded unsigned artifact was 49,989,705 bytes with SHA-256 `1494c216691488aa5030dfe898a4eebc1a23071188de24218f4ae17d829104c7`.

Uploaded that artifact to Partner Center. Validation displayed x64 Desktop, minimum Windows version `10.0.19041.0`, and an acceptance warning requiring approval of `runFullTrust` and `packagedServices`. Saved and confirmed Packages complete. The product remains in draft and certification was not submitted.

Saved both restricted-capability justifications within Partner Center's 500-character limit. Submission options show complete, with manual publishing selected after certification. Partner Center lists App Developer Agreement 8.11 as accepted on 2026-12-17. Prepared the [privacy policy](privacy.md) for a public link before submission. [Microsoft Store privacy policy requirements](https://learn.microsoft.com/en-us/windows/apps/publish/store-policies#105-personal-information)

With maintainer approval, published the [privacy policy](https://github.com/bmericc/cockpit-for-windows/blob/main/docs/privacy.md) in commit `f4522dc38`. Verified public HTTP 200 and confirmed the saved URL in Partner Center Properties. Submitted the x64 MSIX and the restricted-capability justifications. The [product overview](https://partner.microsoft.com/en-us/dashboard/products/9PJCMG62K809/overview) reported **In certification** and confirmed publishing is on hold until Publish now is selected.

## 2026-12-18 — MSIX smoke test on main

Commit `d47f5a08b` moved the push trigger to `main`. The [first main run](https://github.com/bmericc/cockpit-for-windows/actions/runs/50240940980) built the x64 MSIX, verified Windows service installation, restart, and removal on the hosted Windows runner, and uploaded the tested package and checksum.

## 2026-12-18 — Local Windows Hello

Added Windows Hello to the Windows 11 Start menu entry point and the local browser login page alongside the password choice. Both installers register the browser-to-app protocol, which launches the native prompt without transferring any credential. After verification, the launcher starts a private loopback gateway in the user's process. The browser obtains the regular Cockpit cookie with a short-lived, one-time ticket. Terminal uses that process's Windows identity.

On Windows 11 build 26300, a development build displayed the Windows Security PIN prompt. A Windows fixture passed checks for wrong host, origin, ticket and remote address, ticket replay and secure cookie attributes. A separate Windows transport test loaded the Shell, opened the `cockpit1` WebSocket, ran PowerShell through a stream and matched its SID to the interactive Windows user. The maintainer reported a successful PIN sign-in from the launcher. The browser link was checked for loopback-only visibility and both installer registrations were inspected. The live service stayed running.

The maintainer approved an in-place upgrade on the Windows 11 test PC from MSI 0.1.1 to the local 0.1.3 development build. Windows Installer returned 0. The 0.1.3 service was running on port 9090, the existing LAN opt-in was preserved, and the refreshed browser login page displayed both the password form and the Windows Hello link.

The maintainer confirmed that browser activation accepted the PIN and opened Cockpit. The installed Hello gateway's owner SID matched the desktop session. The MSI 0.1.3 console app host left a separate Windows Terminal window open. MSI publishing now selects the Windows GUI app host, as Store publishing already does. The Windows 0.1.4 x64 payload reports PE subsystem Windows GUI (2), compared with Windows CUI (3) in the installed 0.1.3 build. All 17 Windows tests passed.

Windows Installer returned 0 for the local upgrade to 0.1.4. The installed executable reports GUI subsystem (2), Cockpit is running as the automatic LocalService service, and the LAN opt-in and Hello login link are present.

The maintainer reached the Shell through the local browser link and PIN on 0.1.4. The installed gateway owned the temporary loopback listener, and its owner SID matched the desktop session. No new Windows Terminal process or gateway console host was present after sign-in. After the maintainer opened Terminal in Cockpit, Windows reported the same owner SID for its PowerShell process, the Hello gateway and the desktop shell.

The maintainer requested that MSI browser sign-in stay on port 9090. Local MSI 0.1.5 relays the Cockpit WebSocket from the HTTPS service to the verified desktop user over a Windows named pipe. The installed service passed a Windows fixture for the unchanged Shell URL, cross-origin rejection, ticket replay rejection, authenticated WebSocket, PowerShell owner SID and worker shutdown on logout. All 17 Windows tests passed. The fixture provided the verified worker without entering a PIN. The maintainer confirmed that the browser opened the native PIN prompt on 0.1.5, but reported a sign-in error after verification. In 0.1.6, the verified launcher opens the HTTPS callback after the pipe is ready, so completion does not depend on the originating browser tab continuing to execute after protocol activation.

MSI 0.1.6 installed successfully. The callback route returned HTTPS 200 with caching disabled, the installed service passed the transport fixture again, and all 17 Windows tests passed. In the live test the maintainer reached `https://localhost:9090/system` after entering the PIN and opened the Cockpit Terminal. Windows confirmed that the Terminal, the Hello worker and the desktop shell shared the same owner SID. The worker had no console host child.

## Next Windows release

The maintainer selected `v0.1.3` as the successor to `v0.1.2`. Built the updated x64 MSI from the tested Hello source. Read ProductVersion 0.1.3 from the MSI Property table and verified its SHA-256. The installed 0.1.6 development build remains the live test service. No tag or release was created.

## App password feasibility

The maintainer wants Cockpit-generated app passwords for cockpit-ws/MCP clients, including when there is no interactive Windows session. App-password sessions should support the existing MCP operations, including commands and service management, subject to the configured Windows account's permissions. The maintainer accepted local resource access and authorized a temporary S4U task. Task Scheduler returned exit code 0, and the process ran under the same Windows user SID with the Batch group, without the Interactive group, in session 0. The temporary task was unregistered. The desktop user remained signed in during the probe. The result shows that Windows can supply the user identity to a non-interactive worker. App password generation, revocation and authentication are not implemented.

## App password implementation

Added the Windows Session menu entry, app password creation and revocation, client-only HTTP Basic authentication, and a named pipe connection to the configured S4U account. The setup script installs a startup task under that account with limited Windows privileges. It stores the app password verifier separately from the worker's pipe key. The Windows component fixture passed password issuance, hash storage, origin enforcement, revocation and Hello pipe owner binding. All 17 existing Windows tests passed. Installation, the permanent task and the offline service-control test require elevation on the Windows test host. The first upgrade attempt stopped at the Windows consent step and 0.1.6 continued running.

The next approved elevated run installed MSI 0.1.7 and provisioned the desktop account's permanent S4U task. Windows confirmed Running, S4U, Limited, and the boot trigger. The installed Session menu asset returned HTTP 200, and the anonymous credential-management request returned 401. Registration of the disposable account's S4U task failed with access denied, and the test removed that account. The test was revised to grant the temporary account batch logon and Users membership. A second elevated launch was canceled at Windows consent. The live offline service-control and authenticated browser menu tests are pending.

The maintainer reported the missing Session menu entry and requested a Cockpit version row in System information. PatternFly mounts the Session dropdown under the document body; the Windows menu observer now watches that root. A Node fixture verified inserting the entry when the dropdown is opened, avoiding duplicates and inserting it again when reopened. MSI and MSIX builds now include the selected Cockpit version in a static JSON resource. Overview displays it in the System information list independently of the native inventory query, with the existing query as a fallback for portable builds. All 17 Windows tests and JavaScript syntax checks passed.

Rebuilt the local v0.1.3 candidate and verified MSI ProductVersion, the packaged version resource and SHA-256. The asset update to the installed 0.1.7 service was canceled at Windows consent. The service remains running, so these UI fixes await deployment on that host.

The next elevated UI update succeeded. Verified installed hashes for the Session script, dashboard script and localization, as well as the HTTP version resource (0.1.7). The Cockpit service and persistent S4U task remained running during the update. The authenticated browser still needs a fresh reload for visual confirmation.

Merged the Windows Hello and application password branch into main at `a886eed7f` and pushed it. The local MSIX smoke branch was already an ancestor; both additional branch references were removed, preserving their detached worktrees. GitHub's Windows installer and MSIX service smoke workflows passed. Built MSI 0.1.3 from main and installed it on the Windows test PC. The registered MSI, executable and HTTP version resource all report 0.1.3. The deployment checked that the app password configuration and ACLs were preserved, restarted the S4U task and retained the LAN opt-in. The isolated app password test still failed at `Register-ScheduledTask` for the disposable user despite granting its batch logon right. The user and test resources were cleaned up.

The maintainer requested an application password settings page within the Cockpit Shell, clearly read-only credential values and Windows Hello completion in the original browser tab. The Session entry now navigates to the registered Shell page, where generated credentials are displayed as text with individual copy buttons. The page permits only same-origin Shell framing and clears the generated secret when the Cockpit frame is hidden. Browser Hello activation now retains a per-tab attempt and polls after the external protocol activation, retrying interrupted requests. The native worker no longer opens a second browser tab. The .NET build, 17 Windows tests and both JavaScript fixtures passed. Repeat live browser PIN sign-in after updating the installed 0.1.3 package.

The integrated page initializes the Cockpit transport on entry. A third JavaScript fixture verified display-only credentials, copying and clearing on navigation. Main includes the UI and Hello fixes at `b08574459`; the refreshed MSI 0.1.3 was built and the MSIX smoke workflow passed. Local browser preview was unavailable. Windows consent canceled the same-version reinstallation before any changes to the running 0.1.3 service. Live validation remains pending.

The maintainer approved the refreshed 0.1.3 installation. Windows Installer completed; the deployed executable matches the `b08574459` build hash. The HTTPS version resource reports 0.1.3, the original-tab login script and application-password manifest are present, and the installed settings page renders credentials as text. The deployment preserved the app password configuration and access-control descriptors, the LAN opt-in, and the running S4U task. Awaiting live PIN and authenticated-page confirmation.

Added translations for every Shell locale to the application password settings page and Session entry. The page uses Cockpit’s existing language and direction metadata. A catalog fixture loaded the 26 translated Shell catalogs and English fallback and checked all page strings and RTL metadata. The maintainer also reported a 401 when testing the Windows target from the MCP gateway panel. Confirmed that the target answers over HTTPS, the configured Windows account matches and the S4U task is running. The installed Windows Application log had no matching rejection event, and the MCP connector required reauthentication. Added rejection reasons to the next build’s Windows logs without recording usernames, passwords or cookies. The reported failure is not yet reproduced with a valid credential.

Installed 0.1.3 revision `9f8e57482` locally, preserving the S4U task and app-password configuration. The Application log showed that LocalService could not create the missing `Cockpit.Windows.Ws` event source. Registered it with elevation and restarted Cockpit. A synthetic rejection returned 401 and recorded the expected reason. The maintainer repeated the MCP gateway test and reported 401, but the Application log showed only the synthetic rejection. The gateway connector still required reauthentication, so its audit log was unavailable.

The Gateway record passed its panel connection test after being updated, and the Cockpit MCP connector was reauthorized. The Gateway audit log and Windows Application log correlated one MCP `whoami` failure at the WebSocket upgrade. The credential had been accepted, and the Windows service returned 401 when the S4U named pipe handshake failed. The existing warning does not distinguish the 750 ms timeout from an I/O error, an access or owner check failure, or an invalid proof. The S4U task remained running with the same start time. The next call and five further MCP calls exited zero over Cockpit and returned the configured Windows account. No service or task state was changed during verification.

Added S4U WebSocket handshake warnings with the failed stage, reason, elapsed time, timeout budget, and HRESULT where available. The log excludes secrets, pipe names, proof bytes, and raw exception messages. An isolated Windows fixture distinguished connection and challenge-read timeouts, early pipe closure, and an invalid proof. The .NET build and all 17 Windows tests passed. Installed the diagnostic 0.1.3 MSI locally and matched the installed binary to the built payload. The service and S4U task were running with the app-password configuration preserved. Four live MCP `whoami` calls passed over Cockpit, with no new S4U WebSocket rejection in the Windows Application log.

## 2026-12-20 — GitHub release v0.1.3

The first tag build stopped before packaging because the dashboard fixture lacked the current tools manifest. Updated the fixture to verify both Terminal and Application password after refresh. Local dashboard, application password locale and Session menu checks passed. Moved the unpublished tag from 14798e34d to 6b63b827d. The [installer workflow](https://github.com/bmericc/cockpit-for-windows/actions/runs/50655848259) passed tests, MSI build, clean installation, service restart, removal and checksum verification. GitHub listed v0.1.3 as latest with the x64 MSI and matching SHA-256 file. Windows 10 remains unverified.

## 2026-12-20 — Windows 10 local sign-in test

Installed published v0.1.3 on Windows 10 Pro build 19045. The launcher explicitly required build 22000 for Hello. Windows recorded a failed password attempt followed by successful authentication. The maintainer reported a 499 block at /cockpit/socket. The security product event log contained no matching event. Local TLS validation also reported an untrusted root. No antivirus policy or trusted roots were changed.

Local build 2bee507e1 adds Windows 10 platform WebAuthn and a browser connection check with one retry and a manual retry button. The Windows 10 native API reported version 2 and a user-verifying platform authenticator available. A temporary x64 fixture checked native struct sizes, presence and verification flags, RP hash and truncated input. All 17 Python tests and the Node login, dashboard, application password and Session checks passed. Browser simulations included UTF-8 credentials, failed upgrades and retry without credential replay.

Upgraded via local 0.1.4 MSI after checking SHA-256. Installer returned 0, the installed gateway matched the published build payload by hash, automatic service and LAN setting were preserved, and localhost served the updated login page. A live authenticated Cockpit MCP command returned the expected user. Browser sign-in, first and repeat Windows Hello verification and a persistent security product block remain unverified. No GitHub release was created.

## 2026-12-20 — Same-machine IP sign-in

After 0.1.4 the Windows 10 WebAuthn MakeCredential call returned 0x80090027 with a single ES256 choice. Local 0.1.5 (f5d4819bb) offers RS256 and ES256 with platform user verification still required. The specific rejected parameter was not isolated. The page, Hello redemption and WebSocket now use the original local HTTPS authority and check the TCP peer against the listener. The latter two also require matching Origin.

The .NET build, 17 Python checks, Node login and dashboard fixtures and nine temporary peer/host/origin cases passed. Verified the MSI hash and installed with LAN access retained. Windows Installer returned zero, the automatic service was running and the executable hash matched the payload. Over the private IP, the host received the enabled Hello markup and a synthetic pending request returned 409. A second computer received disabled markup and 401 for the same request. Interactive Windows 10 Hello verification is pending.

Live follow-up on 0.1.5: the maintainer tried Hello on Windows 10. WebAuthn recorded two credential parameters and successful MakeCredential events 1021 and 1001 at 21:40:29. The previous 0x80090027 did not recur. The per-user credential identifier was present and the local Hello worker remained active alongside an established same-machine Firefox connection to port 9090 from 21:40:30. Shell rendering and a subsequent sign-in with the saved credential were not observed.

## 2026-12-20 — Windows 10 logout and application password setup

Repeat Hello succeeded on 0.1.5 (WebAuthn 1024/1004). The maintainer reported a logout error and unavailable application passwords. The gateway retained the session after the desktop worker stopped, and the target lacked account provisioning. Local 0.1.6 at 3ea8e1543 revokes browser sessions on logout and exposes the local Session menu over the private IP. Build, menu, password, Hello and locale fixtures passed. An isolated component fixture verified issuance and revocation with synthetic data, Hello pipe owner binding, ordinary disconnect and reconnect, and session invalidation before explicit socket close.

Verified MSI, executable and configuration script hashes. The upgrade returned zero. With explicit approval, provisioned the local account using the installed script with process-scoped RemoteSigned. The system policy remained Restricted. The limited S4U startup task and service were running, with no credential verifier created. An expired synthetic cookie returned 302 to / with cookie deletion. Unauthenticated account status returned 401. Live browser logout and user-driven password creation remain to check.

## 2026-12-20 — Windows 10 S4U diagnostics and Session menu

The maintainer created an application password. At the reported 401 time the event source was missing, so the original reason remains unknown. Registered Cockpit.Windows.Ws under Application on this host. Local revision 59bb8d5b6 raises the S4U client handshake from 750 to 3000 ms and the worker from 2000 to 3000 ms. Hello timing is unchanged. Removed the sidebar manifest item while retaining the Session link and direct page route.

17 Python tests, Node login, menu, locale and UI fixtures passed. An isolated pipe fixture checked connection and challenge timeouts, early close and a delayed invalid proof beyond 750 ms. Verified the 0.1.7 MSI hash and upgraded with LAN enabled. A diagnostic MCP attempt during the planned worker stop returned 401. Installer returned zero. The new executable matched the payload, both service and worker restarted, and the verifier and pipe key timestamps were unchanged. The live manifest lists only Terminal under tools and the Session script links to the settings page. A synthetic malformed request generated the expected Application warning. Three live Cockpit MCP identity calls succeeded without S4U warnings after restart. Authenticated browser menu placement remains to check.

## 2026-12-21 — GitHub release v0.1.4

The last public release was v0.1.3. Local 0.1.4 through 0.1.7 test numbers did not advance the published sequence. All 17 Python tests and six Node fixtures passed locally. Earlier hosted attempts stalled during the MSI smoke checks. Separated clean installation from upgrade, staged the checksum-pinned v0.1.0 baseline with GitHub CLI before installation and used Windows Server 2022 for MSI verification.

Both the [MSI candidate](https://github.com/bmericc/cockpit-for-windows/actions/runs/50698453761) and [MSIX smoke](https://github.com/bmericc/cockpit-for-windows/actions/runs/50698453732) passed on 108c0db2d before tagging. The [release workflow](https://github.com/bmericc/cockpit-for-windows/actions/runs/50698788346) repeated the MSI checks and published both assets. GitHub reported v0.1.4 as latest. The downloaded MSI ProductVersion was 0.1.4 and its SHA-256 matched the sidecar and GitHub digest (f019bed770e9b738494f1912dfda23b7550794e33938d31e65b6581d5d7b4184). No test machine or Store package was updated.

## 2026-12-21 — Windows 10 and 11 release verification

Both x64 Pro hosts installed the [public v0.1.4 MSI](https://github.com/bmericc/cockpit-for-windows/releases/tag/v0.1.4) from revision `108c0db2d`. Windows Installer returned 0 on both. The installed executable hashes matched each other, both product versions included the release revision, and both HTTPS version endpoints returned `0.1.4`. These were live host checks after publication, separate from the hosted installer tests.

| Check | Windows 10 Pro | Windows 11 Pro |
| --- | --- | --- |
| Installation path | Removed the higher-numbered local 0.1.7 test build, then installed 0.1.4 | Upgraded the local 0.1.3 build in place |
| Cockpit service and LAN | Automatic, running, LAN enabled | Automatic, running, LAN enabled |
| Application password worker | S4U task running, existing verifier and pipe key timestamps unchanged | S4U task running, existing client credentials worked |
| Live MCP identity calls | 5 of 5 passed | 5 of 5 passed |
| Recorded HTTP 401 or S4U rejections through 07:32 | 0 | 0 |
| Post-logout snapshot at 08:44 | 0 Hello processes, 0 established local Cockpit connections | 0 Hello processes, 0 established local Cockpit connections |

Times are local (UTC+03:00). Each MCP call ran `whoami` through Cockpit, returned the expected account and exited with code 0. The Windows Application logs were checked from service startup on Windows 10 and from 07:28 on Windows 11 through the end of the test. Both hosts had the `Cockpit.Windows.Ws` event source. The earlier intermittent 401 did not recur in this sample. Its cause remains unconfirmed.

After the maintainer reported signing out, only the service and the scheduled S4U worker remained on each host. The two older Windows 10 Hello processes were also gone. This snapshot establishes the final process and connection state. It cannot establish the precise exit time or confirm the browser redirect. Earlier live PIN checks used development builds. Repeat interactive sign-in, refresh, Session menu placement and logout on the public MSI to verify the browser flow.

## 2026-12-21 · First application password from Hello

Working tree after ca54bf219 enables first-use MSI setup from the verified Hello desktop. The gateway still checks the configured SID before issuance. The gateway build, simulated UI cancellation and retry, locale and Hello polling checks passed. PowerShell parsing and argument quoting were checked without elevation. No live task, service, authenticated browser or remote host changes.

## 2026-12-21 · v0.1.8 published

[Installer run](https://github.com/bmericc/cockpit-for-windows/actions/runs/50842772419) passed at 9a5c1e78f, including clean and upgrade smoke checks. The [public MSI](https://github.com/bmericc/cockpit-for-windows/releases/tag/v0.1.8) reports ProductVersion 0.1.8 and matches the published SHA-256 (99cbaf6be312c1221cdcf1b47a946a1b0352c9e300d8c032c1dd2cf846815d6d). Live Hello setup remains unverified.

## 2026-12-21 · Independent development MSI labels

Based on 12f988dc6, a local development build produced 0.1.5-dev.20261221173340.g12f988dc6 in the dashboard resource and filename. The MSI database reported ProductVersion 0.1.5 and Upgrade attributes 513 for WIX_UPGRADE_DETECTED, including equal versions. An untagged v0.1.6 build request was rejected. No local install. Branch builds test the label and baseline without publishing assets.

## 2026-12-21 · Public sequence restored to v0.1.5

[Release checks](https://github.com/bmericc/cockpit-for-windows/actions/runs/50859006503) passed at 12f988dc6. The downloaded MSI reports 0.1.5 and matches SHA-256 7989a70cd34c521d06090ebc41078379ac16190ee2a86ff9a364c3ac5e728a4c. After verification, the superseded v0.1.8 release and tag were removed. GitHub reports v0.1.5 as latest. Existing v0.1.8 installations still have a higher numeric version.

## 2026-12-21 · Hosted development upgrade recovery

The first attempt at 15fe41a4e stopped reporting during the combined upgrade step. GitHub reported the job timeout and the job log was unavailable. The [unchanged retry](https://github.com/bmericc/cockpit-for-windows/actions/runs/50859689857/attempts/2) passed, so the original blocking call remains unknown. The [split phases](https://github.com/bmericc/cockpit-for-windows/actions/runs/50888983632) and [final run at a127a7210](https://github.com/bmericc/cockpit-for-windows/actions/runs/50889555926) passed. The latter logged v0.1.0 installation, development upgrade with LAN enabled, LAN service and firewall checks and removal. Development upload was skipped. No local service changes or authenticated browser checks.

## 2026-12-22 · Windows 10 and 11 in-place upgrade

Both machines upgraded from 0.1.4 to the published 0.1.5 MSI after SHA-256 verification. Windows Installer exited 0 on each host. With LAN enabled, existing MCP credentials executed read-only checks over Cockpit on each machine. Both services were running, executable versions included 12f988dc6 and the static file and HTTPS endpoint reported 0.1.5. No application password rotation, interactive browser login or new scheduled task was part of this upgrade.

## 2026-12-22 · Language defaults and delegated updates

Revision 862509880 adds a Windows language default and opt-in update script for future MSI builds. Local gateway build, login fixtures, Session menu, dashboard and application password tests passed. Windows PowerShell reported 0.1.5 installed and current. A read-only check matched the GitHub release asset digest to the downloaded MSI and rejected six invalid release metadata cases. A future live upgrade initiated by a limited account remains untested.

[Hosted MSI checks](https://github.com/bmericc/cockpit-for-windows/actions/runs/51006888332) passed for first-use language selection, existing cookie preservation, task registration, ready state and removal, clean install, restart, baseline upgrade, LAN and uninstall. No development release was published.

## 2026-12-22 · v0.1.6 release and live upgrades

[Tagged workflow](https://github.com/bmericc/cockpit-for-windows/actions/runs/51033123167) passed installer and publication jobs at c272a39fe. [Release](https://github.com/bmericc/cockpit-for-windows/releases/tag/v0.1.6) MSI ProductVersion 0.1.6 matched the GitHub asset digest and SHA-256 file (0341d4e1436d9c7dcd2a80c98d87a9fa0465af718ce6329163f8a3dd4dd2295f).

Both Windows 10 and 11 upgraded in place from v0.1.5 with LAN enabled and MSI exit 0. Executable hashes matched. Services were automatic and running and the S4U workers remained active. Both login forms returned over HTTPS, HTTP redirected with 308 and every bound LAN address returned 0.1.6. Default language was tr-tr, the explicit English cookie was preserved and both base1 catalogs matched. The installed updater reported 0.1.6 current on both hosts. The optional task remained unconfigured. Windows 11 passed IPv4 and IPv6 redirect checks.

Five independent MCP identity calls per host passed over Cockpit. Both Application event sources were registered. No Cockpit warnings or errors appeared from 13:28 to 13:30 local time (UTC+03:00). Both local TLS roots were untrusted. Anonymous HTTPS diagnostics skipped certificate validation and no trust settings changed. Remote headless browser launch was blocked. Locale and login fixtures passed. Interactive Hello and a task-driven upgrade were not tested.
