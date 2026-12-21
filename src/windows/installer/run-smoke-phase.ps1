# SPDX-License-Identifier: LGPL-2.1-or-later
#Requires -Version 7.0
param([Parameter(Mandatory)][ValidateSet('Baseline','Apply','VerifyLan')][string]$Phase)
$ErrorActionPreference = 'Stop'
if ($env:GITHUB_ACTIONS -ne 'true' -or $env:RUNNER_ENVIRONMENT -ne 'github-hosted') {
    throw 'Only run on a disposable GitHub-hosted runner.'
}
# A blocked native call can prevent PowerShell from handling step cancellation.
# Read both streams concurrently so a full pipe cannot stall the child.
$msi = Get-Item artifacts/*.msi
$start = [Diagnostics.ProcessStartInfo]::new("$PSHOME/pwsh.exe")
$start.UseShellExecute = $false
$start.CreateNoWindow = $true
$start.RedirectStandardOutput = $true
$start.RedirectStandardError = $true
foreach ($arg in @('-NoProfile','-NonInteractive','-File',"$PSScriptRoot/smoke.ps1",'-Msi',$msi.FullName,'-Phase',$Phase)) {
    $start.ArgumentList.Add($arg)
}
$child = [Diagnostics.Process]::Start($start)
try {
    $stdout = $child.StandardOutput.ReadToEndAsync()
    $stderr = $child.StandardError.ReadToEndAsync()
    $finished = $child.WaitForExit(240000)
    if (!$finished) {
        $child.Kill($true)
    }
    foreach ($stream in @($stdout, $stderr)) {
        if ($stream.Wait(5000)) { Write-Host $stream.Result }
        else { Write-Warning "Output stream did not close for $Phase" }
    }
    if (!$finished) { throw "Smoke phase $Phase exceeded four minutes." }
    if ($child.ExitCode) { throw "Smoke phase $Phase failed with exit code $($child.ExitCode)." }
} finally {
    $child.Dispose()
}
