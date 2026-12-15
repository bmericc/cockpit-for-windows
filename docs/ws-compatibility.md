# `cockpit-ws` Windows gateway coverage

Baseline: Cockpit 374 at `b7de6156607a02d729eb5ed51b0ae618b1afab5c`.

| Upstream gateway responsibility | Windows experiment |
| --- | --- |
| Bind/listen | Kestrel loopback port 9090 only; no socket activation |
| Authentication | Windows Negotiate; same-process-user SID restriction |
| WebSocket `/cockpit/socket` | Byte message forwarding to a fixed stdio bridge; 1 MiB frame limit |
| Origin | Exact loopback origin required for WebSocket |
| Bridge process | Fixed Python and bridge paths; no shell; child killed on disconnect |
| Login, cookies, CSRF | No login or cookie flow; only a read-only diagnostic page is exposed |
| Browser diagnostic page | Authenticated `/probe` requests one real host-info channel; full shell integration remains pending |
| Static Cockpit packages | Not implemented |
| Multiple users / privilege broker | Not implemented |
| TLS, service hosting, remote access | Not implemented |

This is a gateway feasibility slice. Successful compilation or a health request does not establish full `cockpit-ws` compatibility.
