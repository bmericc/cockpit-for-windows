# Windows service installer

The preview targets Windows x64. Use a disposable test machine first. The MSI is unsigned. Review the publisher and compare the SHA-256 checksum with the artifact from the same build. Rebuilding locally generates a separate MSI with a different hash.

1. Keep port 9090 free. Exit the development Launcher and its Gateway before installation. Do not run both on the same port.
2. Run the MSI with administrator approval. Windows Installer places the application under `C:\Program Files\Cockpit`, registers **Cockpit** as an automatic service under `NT AUTHORITY\LocalService`, and starts it. The default installation creates no firewall exception.
3. Open [Cockpit](https://localhost:9090/) from the installed machine. Use `Get-Service Cockpit` to inspect the service. It runs independently of desktop sign-in.
4. Install a newer version to upgrade, or remove **Cockpit for Windows** through Installed apps. Windows Installer stops and removes the service on uninstall. A service restart closes browser sessions.

## Trust and scope

From v0.1.1, select **Allow local network access** during installation or upgrade to enable LAN access. For unattended setup use `msiexec.exe /i Cockpit-0.1.1-win-x64.msi COCKPITLAN=1 /qn` from an elevated prompt.

Use this option only where you trust all connected networks. The service binds to private IPv4 addresses on active Ethernet and Wi-Fi adapters, including eligible virtual adapters and networks marked Public. Each LAN listener accepts only private addresses on its own subnet. The installer adds an inbound TCP 9090 rule for the installed executable and local subnet. Uninstall removes that rule and leaves unrelated rules intact.

Use the host's private IPv4 address from a second computer on the same subnet. Restart Cockpit after address changes. LAN certificates include the machine name and eligible addresses. Verify replacements before signing in.

In local mode the service listens on loopback only. At startup it creates a self-signed localhost server certificate in the LocalService personal store if none is available with more than 30 days remaining. The private key stays on the machine. Restart before expiration to trigger renewal. Uninstall leaves this certificate in the service account's store for reinstall. No trust roots are changed. The interactive development certificate is separate.

Browsers can warn about the service certificate. Verify the certificate through a trusted administrative channel before entering credentials. This preview does not automate client trust or sign the installer. Validate an authenticated session and user-context PowerShell commands in a disposable VM before wider use.

## Build and distribute

The version comes from an existing Git tag matching `vMAJOR.MINOR.PATCH` (MSI limits 255.255.65535). Never move a published tag. Create a new patch tag for fixes.

* Commit release notes under `docs/releases/vMAJOR.MINOR.PATCH.md` before pushing the matching tag. With these notes, the workflow automatically creates the GitHub Release and attaches both tested files.
* A tag push builds and tests the MSI and uploads it and its checksum to [Actions](https://github.com/bmericc/cockpit-for-windows/actions/workflows/windows-installer.yml).
* Publishing a GitHub Release builds the associated tag and attaches the tested files. This requires a release that permits attachments after publication. Existing assets are not overwritten.
* Manual dispatch accepts an existing tag. The selected tag is checked out before building.

For a local build at the tagged revision, use PowerShell 7 on Windows with the SDK in [global.json](../src/windows/installer/global.json). From the repository root run:

```powershell
./src/windows/installer/build.ps1
```

The script uses an isolated publish directory and a dedicated locked dependency graph for the single-file runtime. It restores WiX 5.0.2 into the build directory. Outputs are in `artifacts/`. The [smoke test](../src/windows/installer/smoke.ps1) runs only on disposable GitHub-hosted runners. It checks installation, service identity, HTTPS login form, certificate reuse across restart, redirects and removal. It does not submit credentials.

## Microsoft Store MSIX

The Store build uses the reserved Partner Center identity and targets x64 Windows 10 version 2004 or later. It requires the `packagedServices` capability to install `Cockpit` as an automatic service under `LocalService`. The Start menu entry opens `https://localhost:9090/` in the default browser. The Store gateway binds to loopback. Use a clean Windows VM for testing because the MSI uses the same service name and port.

```powershell
./src/windows/installer/build-msix.ps1 -Version 0.1.2 -PackageVersion 1.0.0.0
```

Use the unsigned `.msix` and its SHA-256 file from `artifacts/`. Partner Center signs the package after Store approval. Run `smoke-msix.ps1` as an administrator on a disposable Windows VM with the Windows SDK SignTool. It signs a copy with a temporary local certificate, checks the packaged service and authenticated Shell response, and removes the test package and signing certificate. The Store artifact retains its original bytes. [Microsoft Store upload formats](https://learn.microsoft.com/en-us/windows/apps/publish/publish-your-app/upload-app-packages)
