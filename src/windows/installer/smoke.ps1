# SPDX-License-Identifier: LGPL-2.1-or-later
#Requires -Version 7.0
#Requires -RunAsAdministrator
param(
    [Parameter(Mandatory)][string]$Msi,
    [ValidateSet('All', 'Clean', 'Upgrade', 'Baseline', 'Apply', 'VerifyLan')][string]$Phase = 'All'
)
$ErrorActionPreference = 'Stop'
if ($env:GITHUB_ACTIONS -ne 'true' -or $env:RUNNER_ENVIRONMENT -ne 'github-hosted') {
    throw 'This install/uninstall test is reserved for disposable GitHub-hosted runners.'
}
$msiPath = (Resolve-Path -LiteralPath $Msi).Path
$dir = Join-Path $env:ProgramFiles 'Cockpit'
if ($Phase -notin 'Apply','VerifyLan' -and ((Test-Path $dir) -or
    (Get-Service Cockpit -ErrorAction SilentlyContinue) -or
    (Get-NetTCPConnection -State Listen -LocalPort 9090 -ErrorAction SilentlyContinue))) {
    throw 'Expected an unused installation directory, service name and port.'
}
function Invoke-CockpitMsi([string] $mode, [string] $package = $msiPath, [string] $options = '') {
    Write-Host "MSI /$mode $(Split-Path $package -Leaf) $options"
    $log = Join-Path $env:RUNNER_TEMP "cockpit-$(New-Guid).log"
    $process = Start-Process -FilePath msiexec.exe -WindowStyle Hidden -PassThru `
        -ArgumentList "/$mode `"$package`" /qn /norestart /l*v! `"$log`" $options"
    $done = $process.WaitForExit(120000)
    if (!$done -or $process.ExitCode -ne 0) {
        if (!$done) { $process.Kill($true) }
        Get-Content $log -Tail 300 -ErrorAction SilentlyContinue | Select-String '^Action (start|ended)|Return value 3|Error [0-9]+' | Select-Object -Last 12
        if (!$done) { throw [TimeoutException]::new("MSI /$mode exceeded two minutes") }
    }
    if ($process.ExitCode -ne 0) { throw "msiexec /$mode returned $($process.ExitCode)" }
}
function Test-CockpitService([switch]$Lan) {
    Write-Host "Checking service (LAN=$Lan)"
    $service = Get-CimInstance Win32_Service -Filter "Name='Cockpit'" -OperationTimeoutSec 15
    if ($service.StartMode -ne 'Auto' -or $service.StartName -ne 'NT AUTHORITY\LocalService' -or
        $service.PathName.Trim('"') -ne "$dir\Cockpit.Windows.Ws.exe") { throw 'Unexpected service configuration' }
    $page = Invoke-WebRequest https://localhost:9090/ -NoProxy -SkipCertificateCheck -TimeoutSec 5 -OperationTimeoutSeconds 10 `
        -MaximumRetryCount 10 -RetryIntervalSec 2
    if ($page.StatusCode -ne 200 -or $page.Content -notmatch 'id="login-form"') { throw 'Login unavailable' }
    $listeners = Get-NetTCPConnection -LocalPort 9090 -State Listen
    foreach ($listener in $listeners) {
        if ($listener.OwningProcess -ne $service.ProcessId -or
            (!$Lan -and $listener.LocalAddress -notin '127.0.0.1','::1') -or
            $listener.LocalAddress -in '0.0.0.0','::') {
            throw 'Unexpected listener on port 9090'
        }
    }
    $tcp = [Net.Sockets.TcpClient]::new()
    $tcp.ReceiveTimeout = 10000
    try {
        $null = $tcp.ConnectAsync('localhost', 9090).WaitAsync([TimeSpan]::FromSeconds(10)).GetAwaiter().GetResult()
        $tls = [Net.Security.SslStream]::new($tcp.GetStream(), $false, { $true })
        $tls.AuthenticateAsClient('localhost')
        if ($Lan) {
            $ips = @($listeners.LocalAddress | Where-Object { $_ -notin '127.0.0.1','::1' })
            if (!$ips.Count) { throw 'No private IPv4 listener' }
            $cert = [Security.Cryptography.X509Certificates.X509Certificate2]::new($tls.RemoteCertificate)
            if (!$cert.MatchesHostname($env:COMPUTERNAME)) { throw 'Machine SAN missing' }
            foreach ($ip in $ips) {
                if ($ip -notmatch '^(10\.|192\.168\.|172\.(1[6-9]|2\d|3[01])\.)' -or !$cert.MatchesHostname($ip)) {
                    throw 'Unexpected address or missing SAN'
                }
                $url = "https://${ip}:9090/"
                $response = Invoke-WebRequest "http://${ip}:9090/" -NoProxy -SkipCertificateCheck -TimeoutSec 10 -OperationTimeoutSeconds 10
                if ($response.BaseResponse.RequestMessage.RequestUri.AbsoluteUri -ne $url -or
                    $response.Content -notmatch 'id="login-form"') { throw 'LAN redirect or login failed' }
            }
        }
        return $tls.RemoteCertificate.GetCertHashString()
    } finally {
        if ($tls) { $tls.Dispose() }
        $tcp.Dispose()
    }
}
$ruleName = 'Cockpit for Windows (local subnet)'
$fingerprint = Join-Path $env:RUNNER_TEMP 'cockpit-clean-cert.txt'
if ($Phase -in 'All','Clean') {
    Invoke-CockpitMsi i
    try {
        $first = Test-CockpitService
        $login = Invoke-WebRequest https://localhost:9090/ -NoProxy -SkipCertificateCheck -TimeoutSec 10
        $language = [cultureinfo]::InstalledUICulture.Name.ToLowerInvariant()
        $supported = (Get-Content "$dir\wwwroot\cockpit\shell\manifest.json" -Raw | ConvertFrom-Json).locales.PSObject.Properties.Name
        if ($language -in $supported -and ($login.Headers['Set-Cookie'] -join ';') -notmatch "CockpitLang=$language;") {
            throw 'Missing Windows default language'
        }
        $manual = Invoke-WebRequest https://localhost:9090/ -NoProxy -SkipCertificateCheck -TimeoutSec 10 -Headers @{Cookie='CockpitLang=tr-tr'}
        if (($manual.Headers['Set-Cookie'] -join ';') -match 'CockpitLang=') { throw 'Language preference overwritten' }
        $updater = Join-Path $dir 'update-cockpit.ps1'
        & $updater -EnableFor $env:USERNAME
        try {
            if ((& $updater -Status).State -ne 'Ready') { throw 'Update task not ready' }
        } finally {
            & $updater -Disable
        }
        if (Get-NetFirewallRule -DisplayName $ruleName -ErrorAction SilentlyContinue) { throw 'LAN enabled by default' }
        Write-Host 'Restarting Cockpit'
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
    if ($Phase -eq 'Clean') {
        Set-Content -LiteralPath $fingerprint -Value $first -Encoding ascii
        return
    }
} else {
    $first = (Get-Content -LiteralPath $fingerprint -Raw).Trim()
    if (!$first) { throw 'Missing clean install certificate fingerprint' }
}

# The previous release is fetched only for this isolated upgrade check.
$old = Join-Path $env:RUNNER_TEMP 'Cockpit-0.1.0-win-x64.msi'
if ($Phase -eq 'All') {
    Write-Host 'Downloading the published upgrade baseline'
    curl.exe --fail --silent --show-error --location --max-time 90 --retry 2 --output $old `
        'https://github.com/bmericc/cockpit-for-windows/releases/download/v0.1.0/Cockpit-0.1.0-win-x64.msi'
    if ($LASTEXITCODE) { throw 'Baseline download failed' }
}
if ((Get-FileHash $old).Hash -ne 'cbea1ca4dde887b65f773133d996ad218ce9a04691331946e01a4b1a47368cc2') {
    throw 'Unexpected v0.1.0 installer checksum'
}
if ($Phase -notin 'Apply','VerifyLan') {
    Invoke-CockpitMsi i $old
}
if ($Phase -ne 'VerifyLan') {
    try {
        Test-CockpitService | Out-Null
        if ($Phase -eq 'Baseline') { return }
        Invoke-CockpitMsi i $msiPath 'COCKPITLAN=1'
        if ($Phase -eq 'Apply') { return }
    } catch [TimeoutException] {
        # Do not queue another installer behind a timed-out transaction.
        throw
    } catch {
        Invoke-CockpitMsi x $old
        throw
    }
}
try {
    $lanCert = Test-CockpitService -Lan
    if ($lanCert -eq $first) { throw 'LAN certificate was not issued' }
    Write-Host 'Checking LAN firewall scope'
    $rule = Get-NetFirewallRule -DisplayName $ruleName -ErrorAction Stop
    $ports = $rule | Get-NetFirewallPortFilter
    $app = $rule | Get-NetFirewallApplicationFilter
    $scope = $rule | Get-NetFirewallAddressFilter
    if ($rule.Enabled -ne 'True' -or $rule.Direction -ne 'Inbound' -or $rule.Action -ne 'Allow' -or
        $ports.Protocol -ne 'TCP' -or $ports.LocalPort -ne '9090' -or
        $app.Program -ne "$dir\Cockpit.Windows.Ws.exe" -or
        ($scope.RemoteAddress -join ',') -ne 'LocalSubnet') { throw 'Incorrect firewall scope' }
} finally {
    Invoke-CockpitMsi x
}
if ((Get-NetFirewallRule -DisplayName $ruleName -ErrorAction SilentlyContinue) -or
    (Get-ItemPropertyValue 'HKLM:\SOFTWARE\CockpitForWindows' -Name AllowLan -ErrorAction SilentlyContinue) -or
    (Get-Service Cockpit -ErrorAction SilentlyContinue)) { throw 'LAN uninstall incomplete' }
