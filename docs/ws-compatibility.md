# `cockpit-ws` Windows gateway coverage

Baseline: Cockpit tag `374` at `b7de6156607a02d729eb5ed51b0ae618b1afab5c`.
Superseded auth/bind decisions: ADR 0002 -> ADR 0003.

| Upstream gateway responsibility | Windows experiment |
| --- | --- |
| Bind/listen | Kestrel loopback port 9090 only; HTTPS with a locally-generated self-signed cert; no socket activation |
| Authentication | HTTP Basic against local Windows accounts via `LogonUser`; per-(IP,user) failure throttle |
| Login | `GET /cockpit/login` -> `Set-Cookie: cockpit=<token>`, 401 on bad credentials, 429 after repeated failures |
| WebSocket `/cockpit/socket` | Subprotocol `cockpit1`; server sends `init` first; exact-origin check against the request's own scheme+host |
| `stream` channel | Spawns `spawn` argv as the authenticated Windows account (`ProcessStartInfo.UserName/Domain/Password`); reports `ready`/data/`done`/`close{exit-status,message}` or `close{problem}` |
| `superuser: "require"` | Always refused with `problem:"terminated"`; no elevation model |
| Other channel payloads | None; any payload other than `stream` gets `close{problem:"not-supported"}` |
| Bridge process (`cockpit-bridge` role) | Not used by the gateway at all now; `src/windows/bridge.py` and its `tests/windows` suite still exist and run standalone, but are not wired into `/cockpit/socket` (ADR 0003 divergence) |
| Static Cockpit packages, manifests, `/cockpit/@localhost/*` | Not implemented |
| Multiple simultaneous sessions per user, session renewal, CSRF | Not implemented |
| TLS certificate trust/rotation, remote (non-loopback) access | Not implemented; network bind is a separate, explicitly-approved step |

This matches the contract that `~/Web/cockpit-mcp-gateway`'s `cockpit_client.py`
actually sends (confirmed against its `tests/fake_cockpit.py`), not the full
upstream browser shell's requirements. Compiling or passing a login/spawn
round trip does not establish upstream `cockpit-ws` compatibility or
`cockpit-bridge` parity.
