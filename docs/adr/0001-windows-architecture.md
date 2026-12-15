# ADR 0001: Windows port architecture at P0

Status: provisional. Baseline: Cockpit 374 (`b7de6156607a02d729eb5ed51b0ae618b1afab5c`).

## Gateway

Keep upstream UI and Cockpit protocol. Do not recompile `cockpit-ws` unchanged: it uses PAM, Unix process/session conventions and GLib facilities coupled to Linux. A Windows-native gateway is needed. ASP.NET Core is a candidate because it supports Windows Service hosting, TLS and Windows authentication, but selection waits for a real authentication and protocol spike. No gateway is shipped at P0.

## Bridge

Upstream Python framing and routing are reference behavior. The full Python bridge imports `systemd_ctypes`, POSIX user/group modules and Linux filesystem APIs during startup. The P0 bridge therefore isolates a minimal protocol path in `src/windows/bridge.py` and uses Win32 `GlobalMemoryStatusEx` for real physical memory data. It requires Python 3 on Windows for development. Reuse of upstream router/channels remains an investigation item.

## Authentication and privilege

The future gateway must authenticate Windows identities using supported OS mechanisms before creating a per-user bridge process. A network listener or arbitrary command channel is out of scope until token handling, authorization, origin/CSRF and WebSocket checks are designed and tested. The service must not launch a terminal or bridge as LocalSystem on behalf of a user. Read-only host information is the only P0 operation.

## Packaging

P0 is a source-based development package. Self-contained executable, Windows Service, MSI, certificate management and firewall configuration are deferred until the gateway and security model are validated. No signing or installer claim is made.

## Consequences

The prototype demonstrates native Windows host data over the Cockpit byte stream without Linux runtime components. It does not yet start an authenticated browser session. The P1 gateway decision must compare native `cockpit-ws` reuse and ASP.NET Core using measured maintenance and security cost.
