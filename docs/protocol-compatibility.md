# Standalone Python bridge protocol compatibility (P0)

This table applies only to `src/windows/bridge.py`. The Windows dashboard uses the separate [WebSocket gateway](ws-compatibility.md).

Baseline: upstream Cockpit tag `374`, commit `b7de6156607a02d729eb5ed51b0ae618b1afab5c`. This is a deliberately narrow bridge proof of concept, not a compatible Cockpit backend.

| Protocol behavior | P0 status | Evidence / remaining work |
| --- | --- | --- |
| Stdio byte length framing, UTF-8 channel names | Implemented with 1 MiB frame limit | `tests/windows/test_bridge.py`; malformed and fragmented input tests |
| Initial `init`, version 1 | Implemented | Both ends send `init`; incompatible versions rejected |
| `open`, `ready`, data, `done`, `close` | Implemented for `windows-host-info1` only | Contract test and native Windows subprocess test; one-shot JSON host information |
| Unsupported payloads | Explicit `close` with `not-supported` | Contract test |
| `ping` / `pong` | Basic handling | Needs upstream session test |
| Channel flow control, acks, options, kill, authorize | Not implemented | Must be specified before a general channel is exposed |
| `dbus-json3`, `metrics1`, `stream`, filesystem | Not implemented | Upstream shell and pages still require adapters |
| Gateway WebSocket, browser authentication | Not implemented | Required before browser or remote use |

The payload name `windows-host-info1` is private to this prototype. No frontend sends it yet. The bridge is launched only by a local trusted parent process; it does not authenticate its stdio peer. Never expose it through a gateway without authenticated per-user process creation and operation authorization.
