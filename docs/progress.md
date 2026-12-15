# Windows port progress

## 2026-12-15 — P0 source and protocol checkpoint

- Imported full upstream Git history into `codex/windows-port` and pinned Cockpit tag `374` at `b7de6156607a02d729eb5ed51b0ae618b1afab5c`. `upstream` fetch remote points to the Cockpit project. No push or publish.
- Recorded portability audit, provisional architecture decisions, protocol matrix and machine-readable capability manifest.
- Added a stdio-only Python bridge proof of concept with Cockpit version 1 framing and a private `windows-host-info1` channel. On Windows it obtains hostname, OS release/version, CPU count and physical memory from the running machine. No HTTP endpoint or unauthenticated remote access is provided.
- Portable tests: `python3 -m unittest discover -s tests/windows -v` (6 passed, one Windows-only process test skipped on Linux). This verifies framing and control behavior, not Windows API execution.
- Upstream shell frontend build: `node build.js shell` succeeded on Linux after its Node dependency checkout.
- Upstream Python pytest suite cannot start in the current environment: required `pytest-asyncio` plugin is missing. Native Windows run is pending.
- P0 acceptance gaps: no authenticated browser session, gateway, live CPU/RAM metrics, upstream frontend integration or Windows executable packaging. Windows 11 validation was attempted against `bahri@192.168.0.139`, but the OpenSSH server rejected the offered project test key before any command ran. Its effective authorized-keys configuration and file ACL are being checked. Server 2022/2025 remain untested.

Next: run the bridge and contract test on Windows 11; then decide gateway/authentication architecture and build a secure read-only P1 vertical slice. Do not deploy a service or open a firewall during this checkpoint.
