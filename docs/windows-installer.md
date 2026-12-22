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

Use PowerShell 7 on Windows with the SDK in [global.json](../src/windows/installer/global.json). For local tests and branch builds, fetch the release tags and history and run:

```powershell
./src/windows/installer/build.ps1
```

Development builds use the nearest release tag as the numeric MSI baseline. The filename, installer dialog and dashboard add `-dev.<UTC timestamp>.g<commit>`. Only development installers permit same-version upgrades. For example, any number of 0.1.5 development builds can be followed by the official 0.1.6 installer. Switching back to the same baseline release may require removing the development build first.

For an official build, check out the published tag and pass it explicitly, for example `./src/windows/installer/build.ps1 -Tag v0.1.5`. The script checks that the tag points to HEAD. Never allocate a patch tag for a test build.

The script uses an isolated publish directory and a dedicated locked dependency graph for the single-file runtime. It restores WiX 5.0.2 into the build directory. Outputs are in `artifacts/`. The [smoke test](../src/windows/installer/smoke.ps1) runs only on disposable GitHub-hosted runners. It checks installation, service identity, HTTPS login form, certificate reuse across restart, redirects and removal. It does not submit credentials.

## Remote release updates (after v0.1.5)

Install a build containing `update-cockpit.ps1` using the normal MSI upgrade first. The update task is opt-in. An administrator can grant one local account permission to start it from an elevated PowerShell window on the host. Replace `local-user` with the account that runs the cockpit-ws commands.

```powershell
$updater = "$env:ProgramFiles\Cockpit\update-cockpit.ps1"
& $updater -EnableFor 'local-user'
```

From a PowerShell session over cockpit-ws, run the installed script with no arguments to compare versions. Use `-Start` to request the update, then reconnect after the service restarts and use `-Status` to check the last task result. Verify the installed version again. A successful start only confirms that Windows accepted the request.

```powershell
$updater = "$env:ProgramFiles\Cockpit\update-cockpit.ps1"
& $updater
& $updater -Start
```

The on-demand SYSTEM task selects only a newer stable x64 MSI from this repository's latest GitHub release. It checks the repository asset URL and GitHub SHA-256 digest, preserves LAN mode and requests no reboot. This trusts the GitHub publication channel. The digest does not establish a publisher signature. The task accepts no caller-supplied package or command. Run the script with `-Disable` as administrator before uninstalling or changing the authorized account.

## Microsoft Store MSIX

The Store build uses the reserved Partner Center identity and targets x64 Windows 10 version 2004 or later. It requires the `packagedServices` capability to install `Cockpit` as an automatic service under `LocalService`. The Start menu entry opens `https://localhost:9090/` in the default browser. The Store gateway binds to loopback. Use a clean Windows VM for testing because the MSI uses the same service name and port.

```powershell
./src/windows/installer/build-msix.ps1 -Version 0.1.2 -PackageVersion 1.0.0.0
```

Use the unsigned `.msix` and its SHA-256 file from `artifacts/`. Partner Center signs the package after Store approval. Run `smoke-msix.ps1` as an administrator on a disposable Windows VM with the Windows SDK SignTool. It signs a copy with a temporary local certificate, checks the packaged service and authenticated Shell response, and removes the test package and signing certificate. The Store artifact retains its original bytes. [Microsoft Store upload formats](https://learn.microsoft.com/en-us/windows/apps/publish/publish-your-app/upload-app-packages)

## Windows Hello sign-in

On Windows 10 build 19041+ or Windows 11, select **Sign in with Windows Hello** at `https://localhost:9090/` or the private IPv4 address of the same machine on port 9090 when LAN access is enabled. A different computer visiting that IP gets password login only. Allow the browser to open Cockpit when prompted. You can also open **Cockpit for Windows** in the Start menu and choose Windows Hello or your Windows password. The Windows Security prompt handles the PIN. The installed launcher does not open a separate console window. Terminal inside Cockpit runs under the Windows account that opened the app. The service continues to offer password login over HTTPS for browser URLs and existing integrations.

With the MSI installed, starting Hello from the browser opens the signed-in UI in the original tab at `/system` on the same origin. The service serves the web UI and forwards the Cockpit WebSocket over a local named pipe to the verified desktop process.

## App passwords for cockpit-ws clients

An administrator can provision a limited S4U worker for a local Windows account by running the installed configuration script in an elevated PowerShell:

```powershell
& "$env:ProgramFiles\Cockpit\configure-app-password.ps1" -User 'local-user'
```

Sign in on the machine as that account using localhost or its own private IP over HTTPS and select **Session → Application password**. The page opens within the Cockpit Shell. On an MSI installation, a local Hello user can select **Create application password** to run the setup above for their own SID. Approve the Windows elevation prompt once. Canceling leaves creation available for retry. Password-only sessions still require prior setup. Copy the password and Windows account using the separate copy buttons, and enter them in the cockpit-ws or MCP client's HTTPS Basic authentication settings. Replacing or revoking the password invalidates existing client sessions. The browser login keeps using Windows Hello or the Windows password.

The worker starts at boot and uses the configured account's Windows permissions even when its desktop session is closed. S4U does not store the Windows password and cannot access network shares or EFS-encrypted files. To disable the worker and remove its app password configuration, run the same script with `-Remove` for that account. Remove configured workers before uninstalling Cockpit.

If a Cockpit client receives HTTP 401 during the WebSocket upgrade, check the Windows Application log for `Cockpit.Windows.Ws`. The S4U service and worker each allow three seconds for the named pipe handshake. On a machine where the Application source is missing, an administrator can register it with `New-EventLog -LogName Application -Source Cockpit.Windows.Ws` before starting the service. The S4U handshake warning reports the failed pipe stage, the reason, the elapsed time and the timeout budget in milliseconds, and an HRESULT when available. The log contains no credentials, cookies, pipe names, or proof data.
