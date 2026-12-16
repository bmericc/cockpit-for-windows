# `cockpit-ws` Windows gateway coverage

Baseline: Cockpit tag `374` at `b7de6156607a02d729eb5ed51b0ae618b1afab5c`.
Superseded auth/bind decisions: ADR 0002 -> ADR 0003.

| Upstream gateway responsibility | Windows experiment |
| --- | --- |
| Bind/listen | Kestrel HTTP/1.1 on loopback as a service with optional same-subnet private IPv4 listeners, all interfaces when interactive, port 9090. Only TLS reaches the application. Plain GET/HEAD receive 308 to HTTPS on localhost or the destination IP. Authorization, Upgrade and other methods receive 400 over HTTP. |
| Authentication | HTTP Basic against local Windows accounts via `LogonUser`; per-(IP,user) failure throttle |
| Login | `GET /cockpit/login` -> `Set-Cookie: cockpit=<token>`, 401 on bad credentials, 429 after repeated failures |
| WebSocket `/cockpit/socket` | Subprotocol `cockpit1`; server sends `init` first; exact-origin check against the request's own scheme+host |
| `stream` channel | Spawns `spawn` argv as the authenticated Windows account via managed process launch for matching identity or native Windows logon and process creation for a different identity, reports `ready`/data/`done`/`close{exit-status,message}` or `close{problem}` |
| `superuser: "require"` | Always refused with `problem:"terminated"`; no elevation model |
| Shell channels | `session-control` stays open without idle logout. Internal `dbus-json3` supplies limited bootstrap replies. Other unsupported payloads close with `not-supported` |
| HTTP packages | Static `base1`, `shell` and `system` assets, generated manifests and `/@host/...` rewrites to local packages. No remote host selection |
| Windows pages | Overview, Storage, Networking, Services and Logs use authenticated PowerShell streams. Logs reads up to 50 System events with Get-WinEvent and limits messages to 2048 characters plus an ellipsis. No native `metrics1` channel |
| Python bridge | Standalone P0 stdio experiment. Neither `/probe` nor `windows-host-info1` is wired into the gateway |
| Hosting | Interactive or Windows Service integration through `UseWindowsService()`. Service installation and certificate access need separate validation |

## Open limitations

The in-memory session retains the account password. Expiration is checked on token lookup after eight hours. An open socket has no equivalent expiry check. Input and output queues are unbounded. Listener scope, certificate trust and rotation, session revocation and resource limits need review before deployment.

See the [Windows handoff](handoff.md) for current verification status.

The Windows Terminal page uses a persistent PowerShell process over a binary stream with line input. No PTY, full-screen programs or password prompts. Gateway startup no longer modifies desktop permissions. Cross-user and service-hosted spawning require separate validation.
Login uses a local Windows icon. The gateway selects the classic window below Windows build 22000 and the square window otherwise.
The login page displays the host Windows edition before authentication, falling back to Windows if the branding API is unavailable.

The internal /user GetAll reply contains one output tuple with a property dictionary. Shell and base1 select packaged translations using CockpitLang with regional and base-language fallback. Login, menu and Windows pages include Turkish labels for CockpitLang=tr-tr. Native messages and event content retain their source language. The SSH keys dialog lists public key file names and SHA256 fingerprints from the signed-in Windows profile plus ssh-agent status. No private key management or agent control.

Dashboard metrics use Win32_Processor.LoadPercentage when the formatted CPU total is unavailable. Missing CPU, disk and network samples leave chart gaps and do not block memory or uptime updates.

Storage lists logical volumes and physical drives. Networking lists adapter totals and IP configuration. Both are read-only. Overview falls back to direct PhysicalDisk or LogicalDisk counters and timed .NET interface byte deltas over a shared one-second sampling interval. When byte totals stay at zero but packet totals are available, the network fallback displays packets per second and the interface page shows packet totals. These are not estimates of byte throughput.
