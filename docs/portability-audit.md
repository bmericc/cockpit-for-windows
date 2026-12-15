# Windows portability audit: Cockpit 374

Baseline: upstream `https://github.com/cockpit-project/cockpit`, tag `374`, commit `b7de6156607a02d729eb5ed51b0ae618b1afab5c`. Imported with Git history from the neighboring upstream checkout. This audit is a source inspection, not a successful Windows build.

| Component | Evidence in source | Classification / action |
| --- | --- | --- |
| Protocol framing and routing (`src/cockpit/protocol.py`, `router.py`) | Byte stream framing, JSON control, channel routing | Reuse behavior and fixtures; isolate portable protocol logic after compatibility testing. |
| Python bridge entry (`src/cockpit/bridge.py`) | Imports `pwd`, `grp`, `systemd_ctypes`; `/etc/os-release`, `os.getuid()` | Adapt or replace startup, identity and host data. Current module cannot import on Windows unchanged. |
| Filesystem and DBus channels (`src/cockpit/channels/`) | `systemd_ctypes`, inotify, `/proc/self/fd`, Unix sockets | Replace with Windows adapters; do not claim channel compatibility. |
| Metrics (`src/cockpit/samples.py`) | `/proc/stat`, `/proc/meminfo`, `/sys/class/hwmon` | Replace with Windows counters / APIs. |
| Superuser (`src/cockpit/superuser.py`) | AF_UNIX socketpair, systemd D-Bus, POSIX privilege model | Replace with audited Windows token and broker design. |
| Web gateway (`src/ws/`) | PAM auth, GLib/Unix session/process handling, Unix socket conventions | Native recompile is unproven; evaluate replacement gateway and auth in P1. |
| Shell (`pkg/shell/`) | React/PatternFly shell, but internal DBus and `hostname1` calls | Reuse presentation/navigation after Windows capability gating and host adapters. |
| Linux pages (`pkg/systemd/`, `pkg/networkmanager/`, etc.) | systemd and Linux DBus services | Hide until individually adapted; new Windows overview first. |
| Build tooling (`build.js`, `files.js`, `package.json`) | Node/esbuild and Linux-focused packaging | Keep frontend build design; require dependency installation and test on Windows separately. |
| Tests (`test/pytest/`, `test/verify/`, `src/ws/test-*`) | Python protocol tests, GLib tests, Linux VM integration | Reuse protocol cases; add Windows contract/API/auth tests. Linux regression remains required. |

## Licensing and naming

Upstream source is mixed-license with per-file SPDX tags. The inspected Python protocol and bridge files declare `GPL-3.0-or-later`; `src/ws/cockpitwebservice.c` declares `LGPL-2.1-or-later`. The new P0 bridge and tests declare `GPL-3.0-or-later`. Preserve upstream `LICENSES/`, copyright notices, source and license obligations when distributing a binary. A full dependency and binary notice inventory is still required before release. The project must identify itself as an **unofficial Windows port of Cockpit**, unaffiliated with the Cockpit project or Red Hat, pending trademark review before public release.

## Unverified boundaries

This audit does not establish Windows compatibility of upstream `cockpit-ws`, the upstream browser shell, or an authenticated session. No service, firewall or host configuration was changed.
