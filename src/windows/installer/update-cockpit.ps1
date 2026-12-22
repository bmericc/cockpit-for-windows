# SPDX-License-Identifier: LGPL-2.1-or-later
#Requires -Version 5.1
[CmdletBinding(DefaultParameterSetName='Check')]
param(
    [Parameter(Mandatory,ParameterSetName='Enable')][string]$EnableFor,
    [Parameter(Mandatory,ParameterSetName='Disable')][switch]$Disable,
    [Parameter(Mandatory,ParameterSetName='Install')][switch]$Install,
    [Parameter(Mandatory,ParameterSetName='Start')][switch]$Start,
    [Parameter(Mandatory,ParameterSetName='Status')][switch]$Status
)
$ErrorActionPreference = 'Stop'
$taskName = 'Cockpit Windows Release Update'
$root = Join-Path ([Environment]::GetFolderPath('ProgramFiles')) 'Cockpit'
$repository = 'bmericc/cockpit-for-windows'

function Get-CockpitRelease($Release) {
    if ($Release.draft -or $Release.prerelease -or
        $Release.tag_name -cnotmatch '^v(0|[1-9]\d{0,2})\.(0|[1-9]\d{0,2})\.(0|[1-9]\d{0,4})$') {
        throw 'Expected a stable release.'
    }
    $version = [version]$Release.tag_name.Substring(1)
    if ($version.Major -gt 255 -or $version.Minor -gt 255 -or $version.Build -gt 65535) {
        throw 'Unsupported MSI version.'
    }
    $name = "Cockpit-$version-win-x64.msi"
    $url = "https://github.com/$repository/releases/download/v$version/$name"
    $assets = @($Release.assets | Where-Object { $_.name -ceq $name })
    if ($assets.Count -ne 1 -or $assets[0].browser_download_url -cne $url -or
        $assets[0].digest -cnotmatch '^sha256:[a-f0-9]{64}$') {
        throw 'Missing or unexpected GitHub release asset or digest.'
    }
    [pscustomobject]@{ Version=$version; Url=$url; Hash=$assets[0].digest.Substring(7); Name=$name }
}

if ($Start) {
    Start-ScheduledTask -TaskName $taskName -TaskPath '\'
    return
}
if ($Status) {
    $task = Get-ScheduledTask -TaskName $taskName -TaskPath '\'
    $info = $task | Get-ScheduledTaskInfo
    [pscustomobject]@{ State=$task.State.ToString(); LastRun=$info.LastRunTime; Result=$info.LastTaskResult }
    return
}
if ($PSCmdlet.ParameterSetName -ne 'Check') {
    $identity = [Security.Principal.WindowsIdentity]::GetCurrent()
    if (![Security.Principal.WindowsPrincipal]::new($identity).IsInRole([Security.Principal.WindowsBuiltInRole]::Administrator)) {
        throw 'Administrator approval is required to configure or install updates.'
    }
    if ($PSCommandPath -ne (Join-Path $root 'update-cockpit.ps1') -or
        ((Get-Item -LiteralPath $root).Attributes -band [IO.FileAttributes]::ReparsePoint)) {
        throw 'Use the installed copy under Program Files.'
    }
}
if ($Disable) {
    Unregister-ScheduledTask -TaskName $taskName -TaskPath '\' -Confirm:$false
    return
}
if ($EnableFor) {
    $sid = (Get-LocalUser -Name $EnableFor).SID.Value
    if ($sid -notmatch '^S-1-5-21-\d+-\d+-\d+-\d+$') { throw 'Expected one local user.' }
    # No triggers or caller-supplied arguments. Grant read/run only to the chosen SID.
    $scheduler = New-Object -ComObject Schedule.Service
    $scheduler.Connect()
    $definition = $scheduler.NewTask(0)
    $definition.Settings.ExecutionTimeLimit = 'PT15M'
    $definition.Settings.MultipleInstances = 2
    $definition.Settings.DisallowStartIfOnBatteries = $false
    $definition.Settings.StopIfGoingOnBatteries = $false
    $action = $definition.Actions.Create(0)
    $action.Path = "$env:SystemRoot\System32\WindowsPowerShell\v1.0\powershell.exe"
    $action.Arguments = '-NoProfile -NonInteractive -ExecutionPolicy Bypass -File "' + $PSCommandPath + '" -Install'
    $acl = "D:P(A;;FA;;;SY)(A;;FA;;;BA)(A;;GRGX;;;$sid)"
    $scheduler.GetFolder('\').RegisterTaskDefinition($taskName, $definition, 2, 'SYSTEM', $null, 5, $acl) | Out-Null
    return
}

$exe = Join-Path $root 'Cockpit.Windows.Ws.exe'
$installed = (Get-Item -LiteralPath $exe).VersionInfo
$current = [version]::new($installed.FileMajorPart,$installed.FileMinorPart,$installed.FileBuildPart)
$release = Invoke-RestMethod "https://api.github.com/repos/$repository/releases/latest" -UseBasicParsing -TimeoutSec 30 -MaximumRedirection 0
$asset = Get-CockpitRelease $release
[pscustomobject]@{ Installed=$current.ToString(); Latest=$asset.Version.ToString(); Available=$asset.Version -gt $current }
if (!$Install -or $asset.Version -le $current) { return }

# Keep the verified package outside user-writable locations and the MSI removal tree.
$staging = Join-Path ([Environment]::GetFolderPath('ProgramFiles')) ("CockpitUpdate-" + [guid]::NewGuid())
New-Item -ItemType Directory -Path $staging | Out-Null
$package = Join-Path $staging $asset.Name
try {
    Invoke-WebRequest $asset.Url -UseBasicParsing -TimeoutSec 180 -OutFile $package
    if ((Get-FileHash -LiteralPath $package -Algorithm SHA256).Hash -ne $asset.Hash) { throw 'MSI digest mismatch.' }
    $lan = [int]((Get-ItemProperty 'HKLM:\SOFTWARE\CockpitForWindows' -Name AllowLan -ErrorAction SilentlyContinue).AllowLan -eq 1)
    $arguments = '/i "' + $package + '" /qn /norestart COCKPITLAN=' + $lan
    $process = Start-Process "$env:SystemRoot\System32\msiexec.exe" -ArgumentList $arguments -WindowStyle Hidden -Wait -PassThru
    if ($process.ExitCode -ne 0) { throw "MSI returned $($process.ExitCode)." }
    $updated = (Get-Item -LiteralPath $exe).VersionInfo
    if ([version]::new($updated.FileMajorPart,$updated.FileMinorPart,$updated.FileBuildPart) -ne $asset.Version -or
        (Get-Service Cockpit).Status -ne 'Running') { throw 'Update verification failed.' }
} finally {
    if (Test-Path -LiteralPath $package) { Remove-Item -LiteralPath $package }
    Remove-Item -LiteralPath $staging
}
