# Windows development checks

Use an isolated Windows test machine with the .NET 10 SDK, Windows PowerShell, Python 3 and a disposable account. Run from the repository root.

**Network scope** — Kestrel uses `ListenAnyIP(9090)` and `UseHttps()`. Opening localhost in a browser does not restrict the listener. Keep inbound access restricted. Use an HTTPS certificate available to the process identity.

```powershell
dotnet --version
dotnet dev-certs https --check
dotnet build src/windows/ws
python -m unittest discover -s tests/windows -v
Get-NetTCPConnection -LocalPort 9090 -State Listen -ErrorAction SilentlyContinue
```

If port 9090 is occupied, identify the running build before testing. Avoid starting a second instance. With a free port and a configured certificate, run the following command.

```powershell
dotnet run --no-build --project src/windows/ws
```

Open `https://localhost:9090/` and follow the [browser checklist](handoff.md). The web project copies wwwroot into build output. Rebuild after changing assets. Service hosting support is present, and interactive launch requires no service installation.

## Test coverage

- `test_dashboard.py` checks page wiring and runs the inventory, metrics and service-list queries on Windows. These queries are read-only.
- `test_bridge.py` covers the separate P0 stdio bridge, including a Windows-only native host-info test.
- `gateway_contract_check.py` is a separate manual client test. Its module header documents the external client dependency and login prompt. Keep credentials out of arguments and logs.
- On macOS or Linux run `python3 -m unittest discover -s tests/windows -v` and `node --check src/windows/ws/wwwroot/cockpit/system/windows.js`. Native tests skip outside Windows. A cross-build cannot validate Windows logon or process execution.

See [gateway coverage](ws-compatibility.md) and [ADR 0003](adr/0003-cockpit-ws-contract.md) for protocol details.
