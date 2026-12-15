# ADR 0003: Match the real cockpit-ws HTTP/WebSocket contract, not Negotiate

Status: supersedes ADR 0002's authentication and bind decisions; experimental.

## Context

ADR 0002 picked Windows Negotiate auth and a same-process-SID restriction for
`src/windows/ws`, aimed at an interactive-desktop probe. The actual consumer of
this gateway is the user's own `cockpit-mcp-gateway` project
(`~/Web/cockpit-mcp-gateway`), whose `cockpit_client.py` implements the real
upstream `cockpit-ws` client contract:

1. `GET /cockpit/login` with HTTP Basic auth and an `X-Superuser` header ->
   `Set-Cookie: cockpit=<token>` on success, 401 on bad credentials.
2. `GET /cockpit/socket`, WebSocket subprotocol `cockpit1`, cookie auth. The
   server sends an `init` control message first; the client replies with its
   own `init`.
3. A `stream` channel opened with `{"command":"open","payload":"stream",
   "spawn":[argv],"err":"message","superuser"?:"require"}` runs a command and
   reports `ready` -> data frames -> `done` -> `close{exit-status,message}` or
   `close{problem:"not-found"|"access-denied"|"terminated"}`.

This contract is confirmed against that project's `tests/fake_cockpit.py`,
written from observed behavior of real `cockpit-ws` 362. Negotiate and a
single-user SID check cannot satisfy it: the client always does HTTP Basic,
never SSPI, and `connections.py` registers hosts by `cockpit_user` +
`cockpit_password`, which can be any local Windows account, not only the
account running the gateway.

## Decision

Replace Negotiate with HTTP Basic authenticated against local Windows
accounts via `LogonUser` (`LOGON32_LOGON_NETWORK_CLEARTEXT`). Keep the
validated plaintext password only in memory, tied to an opaque session
cookie, so a `stream` channel can spawn a process as that account via
`ProcessStartInfo.UserName`/`Domain`/`Password`. Serve HTTPS with a
locally-generated, non-persisted-elsewhere self-signed certificate (matching
upstream `cockpit-ws`'s own self-signed default and `cockpit_client.py`'s
`verify_tls=False` tolerance). Implement the `stream`/`spawn` channel
directly in the gateway; do not route it through `src/windows/bridge.py`.
Keep binding loopback-only in this slice.

## Alternatives considered

1. Keep Negotiate and ask the other project to add an SSPI code path: rejected
   because `cockpit-ws` itself is Basic/cookie-based for this client, and the
   other project talks to many existing Linux `cockpit-ws` instances the same
   way; diverging only for Windows adds a second auth code path for no gain.
2. Route `stream`/`spawn` through the stdio bridge (`src/windows/bridge.py`)
   instead of spawning directly in the gateway: rejected for this slice.
   Upstream's own split (`cockpit-ws` handles `stream`, `cockpit-bridge`
   handles most other payloads) still applies conceptually, but the bridge
   process in this repo has no notion of per-request Windows user
   impersonation yet; adding it there first would block this slice on a
   second redesign. The gateway-side spawn is the acknowledged divergence
   from upstream's process split; do not present it as `cockpit-bridge`
   parity.

## Security boundary (unchanged intent, restated for Basic auth)

Every `LogonUser` failure is throttled per `(remote IP, username)` to slow
brute force; this is not a replacement for a real lockout policy. The
self-signed certificate is regenerated locally and never distributed; clients
must tolerate it (`verify_tls=False`) the same way they already do for
upstream Linux hosts. `superuser:"require"` is always refused with
`problem:"terminated"` — there is no privilege-elevation model here, so a
caller asking for one gets the same failure shape as a user without sudo
rights would upstream, rather than being silently run unprivileged. Spawning
as a different Windows account than the gateway process reuses the
`LogonUser`-validated password with `CreateProcessWithLogonW` semantics; it is
expected to fail with access-denied-shaped errors when the gateway runs
inside a session whose window station/desktop ACLs block the target account,
which is a Windows platform constraint, not a bug to paper over here.

## Known gaps versus the real client's needs

- `cockpit-mcp-gateway`'s `make_cockpit_runner` sends Unix-shaped argv (a bare
  command list, or `["sh","-c", command]` for string commands). This gateway
  spawns argv exactly as given; a Unix-only command fails with
  `problem:"not-found"`, correctly but unhelpfully. Translating to
  `powershell.exe -NoProfile -NonInteractive -Command` (or similar) belongs in
  `cockpit-mcp-gateway`, not here — it is an OS-aware-argv follow-up for that
  project, tracked but not implemented in this repo.
- Console output encoding (`cmd.exe`'s OEM code page on non-English Windows)
  is not yet transcoded to UTF-8, which the client always expects. Untested
  with non-ASCII output as of this slice.
- No login cookie expiry/renewal UX, no CSRF, no multi-host manifest routing,
  no static package serving. This gateway answers exactly the three requests
  `cockpit_client.py` makes and nothing else.

## Follow-up

Validate on Windows 11: Basic login success/failure/throttle, `stream` spawn
as the gateway's own identity and as a second local account, `not-found` and
`superuser:"require"` problem shapes, and non-ASCII stdout. Then decide
whether `docs/ws-compatibility.md`'s route table needs a second column for
"needed by cockpit-mcp-gateway" versus "needed by the upstream browser shell",
since the two clients need different subsets of the real `cockpit-ws`
surface.
