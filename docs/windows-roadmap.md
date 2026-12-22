# Windows port implementation plan: gateway to UI

## Current priorities · 2026-12-16

1. Track [Windows dashboard verification](handoff.md) and reduce polling delays on systems missing CIM performance classes. The current gateway serves the Shell and uses authenticated PowerShell streams for Overview, metrics and Services. The old probe and Negotiate flow are retired.
2. Cover permission failures and cancellation, then validate service controls with a disposable test service. Review password retention, WebSocket expiry, bounded queues, listener scope and TLS before deployment.
3. Validate System events and the line-based PowerShell console. Proposed follow-up modules include processes, additional event channels, ConPTY support, storage and network configuration beyond the read-only views, accounts, Windows Update, IIS and Hyper-V.

On Windows 10 build 19041+ and Windows 11, Windows Hello is available from Start and the local browser login page. The MSI browser flow keeps the Shell on the original HTTPS origin (localhost or the local LAN IP) and runs Terminal under the verified desktop user's Windows identity. The Windows service retains the password flow for HTTPS clients.

## Historical implementation plan

The following sections preserve the original acceptance goals. For current behavior see [gateway coverage](ws-compatibility.md).

Original proposal dated 2026-12-15. Baseline: Cockpit tag `374` (`b7de6156607a02d729eb5ed51b0ae618b1afab5c`). This plan starts from the existing P0 bridge and `src/windows/ws` experiment. Do not start the next feature stage until the preceding acceptance checks pass.

**2026-12-15 update:** ADR 0003 superseded step 2's Negotiate assumption. The
gateway now does HTTP Basic + cookie + `stream`/`spawn`, matching the user's
`cockpit-mcp-gateway` client, which is this port's actual first consumer.
Step 1's upstream-browser `/probe` exit criterion is deprioritized until a
Windows host is reachable from that fleet manager; steps 3-5 (HTTP package
routes, bridge contract, first UI page) are unaffected and still serve the
eventual upstream-shell goal.

## Target path

```text
Browser: upstream cockpit.js + shell + Windows pages
  -> loopback HTTPS / authenticated WebSocket
Windows gateway: auth, sessions, HTTP packages, protocol routing
  -> bounded stdio transport under the authenticated Windows user
Windows bridge: Cockpit channels and capability manifest
  -> typed Win32 / CIM / SCM adapters
```

The C `cockpit-ws` implementation remains the behavior reference. The experimental Windows gateway is not a claim of full `cockpit-ws` compatibility. Keep upstream files intact and record each divergence.

## 1. Prove the `cockpit-ws` WebSocket boundary

- Finish the authenticated Edge `/probe` run: browser `init`, `open windows-host-info1`, `ready`, data, `done`, `close`, then disconnect cleanup. Capture a test artifact without credentials or tokens.
- Compare the gateway's message encoding and handshake with pinned upstream `pkg/lib/cockpit/_internal/transport.js`, `src/ws/cockpitwebservice.c` and protocol fixtures. Add tests for fragmented WebSocket messages, UTF-8 byte counts, malformed control data, size and channel limits, cancellation, and backpressure.
- Prove that unauthenticated HTTP and WebSocket requests return 401, wrong Origin is rejected, a second Windows SID is rejected, and the bridge process dies on disconnect.

**Exit:** one authenticated browser request reaches the real Windows bridge; negative tests pass on Windows 11. The current probe is not yet a pass because its browser WebSocket result has not been observed.

## 2. Define authentication, session and TLS behavior

- Keep Negotiate for Windows browser sessions where it succeeds. Investigate local, domain, Windows Hello and passwordless cases; record exact supported login paths. Do not introduce an account database or store passwords.
- Replace the single-user process-SID restriction with a reviewed per-user token/process model before Windows Service hosting. Check caller SID on every channel and fail closed if token creation or impersonation fails.
- Add session expiry, logout, WebSocket reauthentication policy, origin/CSRF checks and audit events. Bind loopback by default. Add local HTTPS with an explicit certificate and trust/rotation instructions; keep access beyond the local subnet disabled.

**Exit:** unauthorized and cross-user requests fail, an authenticated browser session survives reconnect and expires, and Windows 11 security tests cover denial and cleanup. No service or remote listener is installed in this phase.

## 3. Match the minimum `cockpit-ws` HTTP contract

- Inventory the upstream shell's required requests: `/cockpit/login`, `/cockpit/socket`, `/cockpit/static/*`, package assets under `/cockpit/@localhost/`, and manifests. Implement only paths actually requested by the pinned shell; preserve MIME types, cache rules, CSP and traversal protection.
- Serve the built upstream `base1` and `shell` assets. Expose a filtered Windows manifest containing only supported pages, with a machine-readable capability list. Do not serve Linux systemd pages as working features.
- Run an upstream-browser contract test and compare responses against Cockpit 374. Maintain a route/response matrix in `docs/ws-compatibility.md`.

**Exit:** the upstream shell loads through the Windows gateway with no missing critical assets, authenticated package/manifests requests work, and unsupported pages are absent from navigation.

## 4. Bring up the bridge contract needed by the shell

- Reuse upstream Python protocol/routing modules where portable; isolate `pwd`, `grp`, systemd, D-Bus, Unix sockets and `/proc` behind Windows adapters. Keep custom payloads versioned and reject unsupported channels explicitly.
- Supply the shell's required host identity, user, manifest and session information. Evaluate each internal D-Bus call used by `pkg/shell` (`/config`, `/machines`, `/packages` and hostname lookup): implement a narrow Windows adapter or remove the dependency in a small shell patch. Do not emulate all systemd/D-Bus APIs.
- Add contract fixtures from the pinned upstream frontend, including capability negotiation and channel lifecycle. Keep queue/frame limits and correct byte framing.

**Exit:** the upstream shell reaches a stable local-host state without mock production data and without an elevated arbitrary command path.

## 5. Add the first Windows page

- Create a Windows overview package using upstream PatternFly components and shell navigation. Read hostname, OS, CPU count, total/available memory through the tested bridge path; then add real live CPU/RAM counters, disk/network inventory and a read-only service list as separate slices.
- Use locale-independent structured Windows APIs. Gate every page/action with the capability manifest; show explicit unsupported states. Keep service controls, Event Log and terminal out of this read-only milestone.
- Test Windows 11 and Server 2022/2025 when lab machines are available; include Turkish locale and standard-user denial cases. Continue Linux UI regression checks.

**Exit (read-only MVP):** authenticated browser shows the upstream shell and a Windows overview with real host and live CPU/RAM data; unsupported Linux features are hidden; logout and denial tests pass.

## Release boundary after the UI slice

Windows Service hosting, self-contained .NET packaging, installer, signed artifacts, remote TLS access and privileged operations require separate security and upgrade/rollback review. The current local HTTP probe must never be treated as a deployable service.

## Certificate lifecycle proposal

For local installs generate a unique non-exportable server key on the target machine, with localhost and both loopback IP SANs. Ask before adding user trust. Check expiry at startup and renew before expiration with explicit trust for replacements. Track exactly which certificates the installer manages for removal. For LAN access support an administrator-selected certificate matching a configured DNS name and redirect authority, with renewal through the organization's CA or ACME. Keep private keys outside the repository and release packages.

## Installer preview

The first x64 MSI uses the release tag for versioning, the LocalService identity and loopback HTTPS. See [installer notes](windows-installer.md). Validate authenticated command execution in session 0, upgrades and certificate trust before broader distribution. v0.1.1 adds opt-in LAN access for private IPv4 subnets. Code signing and service certificate lifecycle tooling remain open.

SignPath Foundation declined the free code-signing application and invited the project to reapply after gaining broader public recognition. Track adoption evidence for a future application. See the [application record](progress.md#2026-12-16--signpath-foundation-application).

The [Microsoft Store MSIX submission](progress.md#2026-12-17--microsoft-store-msix-draft) is in certification with the tested x64 package, public privacy policy URL and `runFullTrust` and `packagedServices` justifications. Publishing is on hold for manual release after review.

## Windows session follow-up · 2026-12-21

[Public v0.1.4 checks on Windows 10 and 11](progress.md#2026-12-21--windows-10-and-11-release-verification) passed for installation, MCP identity and post-logout process cleanup. Next, verify in each browser that refresh preserves the session, application passwords appear only under Session on the local IP, and logout returns to login. Continue monitoring S4U handshake warnings with the 3000 ms timeout.

Verify first-use S4U setup from the local MSI Hello session, including canceled elevation and retry on Windows 11.

Keep development MSI builds on the last release baseline. Verify repeated development installs and the next official patch upgrade on a disposable runner.

After v0.1.5, verify the opt-in updater with an authorized limited account and a separate unauthorized account. Check reconnection after service replacement, LAN retention and first-run Windows language selection.
