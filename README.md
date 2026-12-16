# Cockpit for Windows

This experimental Windows port serves the Cockpit login and Shell through a .NET gateway. Overview, Services, Logs and Terminal use Windows PowerShell under the signed-in account.

## Windows installer

The x64 MSI installs a self-contained gateway in `C:\Program Files\Cockpit` as the automatic **Cockpit** Windows service. No desktop launcher or .NET SDK is needed on the target. See [installation, TLS and versioning](docs/windows-installer.md) before installing this preview.

## Development

Use an isolated Windows test machine with the .NET 10 SDK, Windows PowerShell and Python 3.

```powershell
dotnet build src/windows/ws
py -3 -m unittest discover -s tests/windows -v
```

See [development and Launcher checks](docs/windows-development.md) before starting the interactive gateway. It listens on all interfaces on port 9090. The installed service listens on loopback only. The development Launcher is external to this repository.

## Source and attribution

The web assets are checked in under [wwwroot](src/windows/ws/wwwroot). The Windows build requires no Linux build or Node submodules. Edit the Windows pages under [system](src/windows/ws/wwwroot/cockpit/system) without overwriting them with upstream bundles.

The [pre-cleanup snapshot](https://github.com/bmericc/cockpit-for-windows/tree/windows-before-cleanup-20261216) retains the original source tree, frontend build tooling and submodule revisions. Use that snapshot for upstream source references in historical notes. See [AUTHORS](AUTHORS), [licenses](LICENSES), [gateway coverage](docs/ws-compatibility.md) and [current handoff](docs/handoff.md).
