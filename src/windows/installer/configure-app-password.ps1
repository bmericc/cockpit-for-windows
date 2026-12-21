# SPDX-License-Identifier: LGPL-2.1-or-later
#Requires -Version 5.1
#Requires -RunAsAdministrator
param(
    [Parameter(Mandatory)][string]$User,
    [switch]$Remove
)

$ErrorActionPreference = 'Stop'
$account = if ($User -match '^S-1-5-21-[\d-]+$') {
    Get-LocalUser -SID $User
} else {
    Get-LocalUser -Name ($User -replace '^[^\\]+\\', '')
}
$sid = $account.SID
$qualified = $sid.Translate([Security.Principal.NTAccount]).Value
$install = Join-Path $env:ProgramFiles Cockpit
$gateway = Join-Path $install 'Cockpit.Windows.Ws.exe'
$root = Join-Path $install AppPasswords
$directory = Join-Path $root $sid.Value
$task = "Cockpit App Password $($sid.Value)"
$admins = [Security.Principal.SecurityIdentifier]::new('S-1-5-32-544')
$system = [Security.Principal.SecurityIdentifier]::new('S-1-5-18')
$service = [Security.Principal.SecurityIdentifier]::new('S-1-5-19')
$authenticated = [Security.Principal.SecurityIdentifier]::new('S-1-5-11')

function Protect-Directory([string]$Path, [hashtable]$Permissions) {
    if (!(Test-Path -LiteralPath $Path)) {
        New-Item -ItemType Directory -Path $Path | Out-Null
    }
    $item = Get-Item -LiteralPath $Path
    if (!$item.PSIsContainer -or $item.Attributes -band [IO.FileAttributes]::ReparsePoint) {
        throw "Unexpected configuration directory: $Path"
    }
    $acl = [Security.AccessControl.DirectorySecurity]::new()
    $acl.SetOwner($admins)
    $acl.SetAccessRuleProtection($true, $false)
    foreach ($entry in $Permissions.GetEnumerator()) {
        $acl.AddAccessRule([Security.AccessControl.FileSystemAccessRule]::new(
            $entry.Key, $entry.Value, 'ContainerInherit,ObjectInherit', 'None', 'Allow'))
    }
    Set-Acl -LiteralPath $Path -AclObject $acl
}

if ($Remove) {
    if (Get-ScheduledTask -TaskName $task -ErrorAction SilentlyContinue) {
        Stop-ScheduledTask -TaskName $task
        Unregister-ScheduledTask -TaskName $task -Confirm:$false
    }
    if (Test-Path -LiteralPath $directory) {
        $resolvedRoot = (Resolve-Path -LiteralPath $root).ProviderPath
        $item = Get-Item -LiteralPath $directory
        if ($resolvedRoot -ne $root -or $item.FullName -ne $directory -or
            (Get-Item -LiteralPath $root).Attributes -band [IO.FileAttributes]::ReparsePoint -or
            $item.Attributes -band [IO.FileAttributes]::ReparsePoint) {
            throw 'Unexpected app password configuration path.'
        }
        Remove-Item -LiteralPath $directory -Recurse -Force
    }
    return
}

if (!(Test-Path -LiteralPath $gateway -PathType Leaf)) {
    throw 'Install Cockpit for Windows before configuring app passwords.'
}
Protect-Directory $root @{ $admins = 'FullControl'; $system = 'FullControl'; $authenticated = 'ReadAndExecute'; $service = 'ReadAndExecute' }
Protect-Directory $directory @{ $admins = 'FullControl'; $system = 'FullControl'; $sid = 'ReadAndExecute'; $service = 'ReadAndExecute' }
$credential = Join-Path $directory Credential
Protect-Directory $credential @{ $admins = 'FullControl'; $system = 'FullControl'; $service = 'Modify' }
$keyPath = Join-Path $directory 'pipe.key'
if (!(Test-Path -LiteralPath $keyPath)) {
    $key = New-Object byte[] 32
    $rng = [Security.Cryptography.RandomNumberGenerator]::Create()
    try { $rng.GetBytes($key) } finally { $rng.Dispose() }
    [IO.File]::WriteAllText($keyPath, [BitConverter]::ToString($key).Replace('-', ''))
}

$principal = New-ScheduledTaskPrincipal -UserId $qualified -LogonType S4U -RunLevel Limited
$action = New-ScheduledTaskAction -Execute $gateway -Argument "--app-password-worker $($sid.Value)" -WorkingDirectory $install
$settings = New-ScheduledTaskSettingsSet -ExecutionTimeLimit ([TimeSpan]::Zero) -RestartCount 3 `
    -RestartInterval (New-TimeSpan -Minutes 1) -AllowStartIfOnBatteries -DontStopIfGoingOnBatteries
$trigger = New-ScheduledTaskTrigger -AtStartup
Register-ScheduledTask -TaskName $task -Principal $principal -Action $action -Trigger $trigger -Settings $settings -Force | Out-Null
Start-ScheduledTask -TaskName $task
# Publish a new account only after Task Scheduler accepts the worker.
[IO.File]::WriteAllText((Join-Path $directory 'account.txt'), $qualified)
