# SPDX-License-Identifier: LGPL-2.1-or-later
#Requires -Version 7.0
#Requires -RunAsAdministrator
param([Parameter(Mandatory)][string]$Msi)
$ErrorActionPreference = 'Stop'
if ($env:GITHUB_ACTIONS -ne 'true' -or $env:RUNNER_ENVIRONMENT -ne 'github-hosted') {
    throw 'This install/uninstall test is reserved for disposable GitHub-hosted runners.'
}
$msiPath = (Resolve-Path -LiteralPath $Msi).Path
$dir = Join-Path $env:ProgramFiles 'Cockpit'
if ((Test-Path $dir) -or (Get-Service Cockpit -ErrorAction SilentlyContinue) -or
    (Get-NetTCPConnection -State Listen -LocalPort 9090 -ErrorAction SilentlyContinue)) {
    throw 'Expected an unused installation directory, service name and port.'
}
function Invoke-CockpitMsi([string] $mode) {
    $process = Start-Process -FilePath msiexec.exe -WindowStyle Hidden -Wait -PassThru `
        -ArgumentList "/$mode `"$msiPath`" /qn /norestart"
    if ($process.ExitCode -ne 0) { throw "msiexec /$mode returned $($process.ExitCode)" }
}
function Test-CockpitService {
    $service = Get-CimInstance Win32_Service -Filter "Name='Cockpit'"
    if ($service.StartMode -ne 'Auto' -or $service.StartName -ne 'NT AUTHORITY\LocalService' -or
        $service.PathName.Trim('"') -ne "$dir\Cockpit.Windows.Ws.exe") { throw 'Unexpected service configuration' }
    $page = Invoke-WebRequest https://localhost:9090/ -SkipCertificateCheck -TimeoutSec 5 `
        -MaximumRetryCount 10 -RetryIntervalSec 2
    if ($page.StatusCode -ne 200 -or $page.Content -notmatch 'id="login-form"') { throw 'Login unavailable' }
    $listeners = Get-NetTCPConnection -LocalPort 9090 -State Listen
    foreach ($listener in $listeners) {
        if ($listener.OwningProcess -ne $service.ProcessId -or $listener.LocalAddress -notin '127.0.0.1','::1') {
            throw 'Unexpected listener on port 9090'
        }
    }
    $tcp = [Net.Sockets.TcpClient]::new('localhost', 9090)
    try {
        $tls = [Net.Security.SslStream]::new($tcp.GetStream(), $false, { $true })
        $tls.AuthenticateAsClient('localhost')
        return $tls.RemoteCertificate.GetCertHashString()
    } finally {
        if ($tls) { $tls.Dispose() }
        $tcp.Dispose()
    }
}
Invoke-CockpitMsi i
try {
    $first = Test-CockpitService
    Restart-Service -Name Cockpit
    if ($first -ne (Test-CockpitService)) { throw 'Certificate changed on restart' }
    python tests/windows/check_https_redirect.py
    if ($LASTEXITCODE) { throw 'HTTP redirect failed' }
} finally {
    Invoke-CockpitMsi x
}
if ((Get-Service Cockpit -ErrorAction SilentlyContinue) -or (Test-Path "$dir\Cockpit.Windows.Ws.exe")) {
    throw 'Uninstall left the service or executable behind'
}
