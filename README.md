# Cockpit for Windows

<p align="center">
  <a href="https://github.com/bmericc/cockpit-for-windows/actions/workflows/windows-installer.yml"><img src="https://github.com/bmericc/cockpit-for-windows/actions/workflows/windows-installer.yml/badge.svg?event=push" alt="Windows installer and tests"></a>
  <a href="https://github.com/bmericc/cockpit-for-windows/releases/latest"><img src="https://img.shields.io/github/v/release/bmericc/cockpit-for-windows" alt="Latest release"></a>
  <a href="docs/windows-installer.md"><img src="https://img.shields.io/badge/Windows-x64%20MSI-0078D4" alt="Windows x64 MSI"></a>
  <a href="src/windows/ws/Cockpit.Windows.Ws.csproj"><img src="https://img.shields.io/badge/.NET-10-512BD4?logo=dotnet&amp;logoColor=white" alt=".NET 10"></a>
  <a href="https://cockpit-project.org/"><img src="https://img.shields.io/badge/Cockpit-upstream-0066CC" alt="Upstream Cockpit"></a>
  <a href="https://github.com/bmericc/cockpit-mcp-gateway"><img src="https://img.shields.io/badge/Cockpit%20MCP%20Gateway-Supported-0066CC" alt="Cockpit MCP Gateway supported"></a>
  <a href="LICENSES/LGPL-2.1.txt"><img src="https://img.shields.io/badge/Windows%20port-LGPL--2.1--or--later-blue" alt="Windows port LGPL-2.1-or-later"></a>
  <a href="https://github.com/sponsors/bmericc"><img src="https://img.shields.io/badge/sponsor-%E2%9D%A4-ea4aaa?logo=githubsponsors" alt="Sponsor"></a>
</p>

**English** · [Türkçe](README.tr.md)

Manage a Windows machine from your browser. Check CPU and memory usage, inspect system events, manage services and run PowerShell commands under your Windows account.

## Built on Cockpit

This independent community port builds on [Cockpit](https://cockpit-project.org/), the web console for Linux servers. Many thanks to the [Cockpit contributors](https://github.com/cockpit-project/cockpit/graphs/contributors) for the Shell, browser client, login design, translations and protocol that make this port possible.

The Windows port pairs those components with a .NET gateway, Windows authentication and PowerShell-backed pages. It is maintained separately from the [upstream project](https://github.com/cockpit-project/cockpit). For Linux installations, use [Cockpit’s official instructions](https://cockpit-project.org/running.html).

## Install on Windows x64

1. Download the MSI and matching SHA-256 file from [GitHub Releases](https://github.com/bmericc/cockpit-for-windows/releases). This preview is unsigned. Check the download with `Get-FileHash` before installing.
2. Stop any standalone development Launcher using port 9090. Run the MSI as an administrator. It installs the **Cockpit** service in `C:\Program Files\Cockpit` and starts it automatically. No .NET SDK or desktop launcher is required.
3. Open [https://localhost:9090](https://localhost:9090/). Verify the self-signed certificate before entering Windows credentials. See [installation and certificate guidance](docs/windows-installer.md).

### Network access since v0.1.1

Local access is the default. To connect from another computer on a trusted network, select **Allow local network access** during installation or upgrade. Open `https://<windows-ip>:9090/` from the same subnet. Use the Windows machine’s private IPv4 address. The name `localhost` always points to the computer running the browser.

The v0.1.0 service accepts loopback connections only. Opening a firewall port alone cannot enable remote access. Never forward port 9090 to the internet.

## What you can do

| Page | Windows integration |
| --- | --- |
| Overview | Installed service version, web UI fingerprint, host details and live CPU, memory, disk and network charts |
| Storage | Volume usage, file systems and physical disks |
| Networking | Interfaces, addresses, link speeds and traffic counters |
| Services | Filter services and request a confirmed start or stop with your account’s permissions |
| Logs | Search the 50 most recent Windows System events |
| Terminal | Run single-line PowerShell commands in a persistent session |
| SSH keys | Inspect public key fingerprints and the OpenSSH agent status |

For startup issues, check `Get-Service Cockpit` and `Get-NetTCPConnection -LocalPort 9090 -State Listen`. Remove the service through **Settings → Apps → Installed apps → Cockpit for Windows**.

## Development

Use an isolated Windows test machine with the .NET 10 SDK, Windows PowerShell and Python 3.

```powershell
dotnet build src/windows/ws
py -3 -m unittest discover -s tests/windows -v
```

See [development and Launcher checks](docs/windows-development.md) before starting the interactive gateway. It listens on all interfaces on port 9090. The development Launcher is external to this repository.

## Source and attribution

The web assets are checked in under [wwwroot](src/windows/ws/wwwroot). The Windows build requires no Linux build or Node submodules. Edit the Windows pages under [system](src/windows/ws/wwwroot/cockpit/system) without overwriting them with upstream bundles.

The [pre-cleanup snapshot](https://github.com/bmericc/cockpit-for-windows/tree/windows-before-cleanup-20261216) retains the original source tree, frontend build tooling and submodule revisions. Use that snapshot for upstream source references in historical notes. See [AUTHORS](AUTHORS), [licenses](LICENSES), [gateway coverage](docs/ws-compatibility.md) and [current handoff](docs/handoff.md).
