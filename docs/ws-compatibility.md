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

Dashboard metrics use direct processor counters with Win32_Processor.LoadPercentage as a fallback. Missing CPU, disk and network samples leave chart gaps and do not block memory or uptime updates.

Storage lists logical volumes and physical drives. Networking lists adapter totals and IP configuration. Both are read-only. Overview uses direct PhysicalDisk or LogicalDisk counters and timed .NET interface byte deltas over a shared one-second sampling interval. When byte totals stay at zero but packet totals are available, the network fallback displays packets per second and the interface page shows packet totals. These are not estimates of byte throughput.

## Local Windows Hello session

On Windows 10 build 19041+ and Windows 11 the local password page opens the desktop launcher through the installed `cockpit-windows-hello:` protocol. In the MSI browser flow, the launcher verifies the interactive user through Windows Hello and opens a named pipe accessible to that user and LocalService. The tab and launcher share a random key for this attempt. The service and launcher authenticate each pipe connection with a fresh challenge. The service accepts the one-time sign-in only over HTTPS when the TCP peer matches the listener address and the browser Origin matches the validated Host (localhost or the local IP on port 9090), sets the Cockpit cookie and relays the `cockpit1` WebSocket to the launcher. Terminal uses the existing same-process spawn path in the launcher. The PIN stays in Windows. Standalone HTTPS service clients continue to use HTTP Basic.

The Start menu and MSIX Hello flows still open an ephemeral IPv4 loopback port with a random `*.localhost` hostname and exchange a one-time ticket for the Cockpit cookie.

The Windows 10 desktop launcher uses the Windows WebAuthn platform authenticator with user verification required. The first successful prompt creates a non-discoverable credential. The current user's HKCU\Software\CockpitForWindows\WindowsHelloCredential value holds the credential identifier for subsequent prompts. Windows 11 continues to use UserConsentVerifierInterop.

After local browser Hello or browser password authentication, the login page checks for a cockpit1 init frame on /cockpit/socket before loading the unmodified Shell. It retries a failed connection once without resending login credentials. The Shell opens its own connection. Permanent filtering of WebSocket upgrades still prevents use of the Shell.

Explicit Shell logout invalidates the gateway session before the page reloads. The Hello worker signals logout on the authenticated pipe and terminates. A normal WebSocket disconnect preserves the session for reload. Application passwords appear only in the local Session menu, on localhost and the local private IP. The S4U pipe handshake allows 3000 ms on each side. Local Hello still uses a 750 ms client timeout. Management requires a same-machine origin. For an unconfigured local Hello session with the MSI setup script, status returns setupRequired. The desktop runs setup with administrator approval before the gateway can issue a password.

On first HTML access without a CockpitLang preference, the service selects the closest supported Windows installation UI language. Interactive builds use the current UI culture. The fallback is en-us. An existing browser choice takes precedence. The optional [release updater](windows-installer.md#remote-release-updates-after-v015) uses normal cockpit-ws command execution and a separately authorized Windows task. Reconnect after the service restarts.
