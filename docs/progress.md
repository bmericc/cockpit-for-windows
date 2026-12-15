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
