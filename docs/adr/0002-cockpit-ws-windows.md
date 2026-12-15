# ADR 0002: Prioritize a Windows gateway compatible with cockpit-ws

Status: experimental implementation; authentication and browser compatibility require validation.

## Context

Cockpit 374 `src/ws` is a GLib/GIO C gateway. Its build explicitly requires `gio-unix-2.0`, `libsystemd`, PAM, `-lutil` and `-lcrypt` (`configure.ac`, `src/ws/Makefile-ws.am`). `src/ws/main.c` uses systemd socket activation; authentication and transport code use Unix sockets, Unix file descriptors and process/session behavior. These are structural dependencies, so a Windows build is more than a compiler switch.

## Decision for the first gateway slice

Build a native Windows gateway in `src/windows/ws` using ASP.NET Core Kestrel and Windows Negotiate authentication. Target .NET 10 LTS; .NET 8 is present on the test machine but is outside the supported-version list as of December 2026. Reuse upstream's documented WebSocket message format and existing `src/windows/bridge.py` Cockpit byte stream. Bind loopback only. Permit requests only from the same Windows SID as the interactive gateway process. Require exact same-origin WebSocket requests. Do not run as a service or expose a remote listener in this experiment.

## Alternatives considered

1. Port `cockpit-ws` C directly: preserves the most source, but replacing systemd, PAM, Unix descriptor passing, socket activation and session launch would require pervasive changes with high regression risk. Revisit only if a bounded build experiment proves viable.
2. Windows HTTP.sys: native Windows authentication and TLS integration, but URL ACL and certificate binding introduce machine-wide setup at this stage.
3. Kestrel with Negotiate: smaller initial surface, no system changes for loopback development, and documented Windows authentication support. Its compatibility with Cockpit's full browser shell remains unproven.

## Security boundary

Negotiate authenticates the HTTP and WebSocket request. The gateway compares the authenticated SID to its own process SID before launching the fixed bridge executable. This supports a single interactive user only; service-hosted per-user token creation and authorization are not solved. Loopback HTTP is for local development only. HTTPS, certificates, remote binding, proxy behavior, CSRF, quotas beyond the initial frame limit, and exhaustive protocol support are release blockers.

## Follow-up

Validate native build, unauthorized 401, authorized session and a WebSocket bridge exchange on Windows 11. Then evaluate upstream shell requests and identify required HTTP routes before any claim of Cockpit UI compatibility. Keep the gateway separate from core upstream sources so Linux behavior remains unchanged.
