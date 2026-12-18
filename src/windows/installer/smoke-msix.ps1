# SPDX-License-Identifier: LGPL-2.1-or-later
#Requires -Version 7.0
#Requires -RunAsAdministrator
param(
    [Parameter(Mandatory)][string]$Msix,
    [Parameter(Mandatory)][string]$SignTool,
    [Parameter(Mandatory)][switch]$DisposableVm
)
$ErrorActionPreference = 'Stop'
$package = (Resolve-Path -LiteralPath $Msix).Path
$packageName = '663BahriMeriCANLI.CockpitforWindows'
$publisher = 'CN=EBD2BC16-827A-4107-8DCB-5EAC82B783BD'
if (!$DisposableVm -or (Get-Service Cockpit -ErrorAction SilentlyContinue) -or
    (Get-NetTCPConnection -LocalPort 9090 -State Listen -ErrorAction SilentlyContinue) -or
    (Get-AppxPackage -AllUsers -Name $packageName)) {
    throw 'Run on a disposable Windows VM without the Cockpit service, package or a listener on port 9090.'
}

function Test-CockpitService([string]$InstallLocation) {
    $service = Get-CimInstance Win32_Service -Filter "Name='Cockpit'"
    $account = $service.StartName -replace ' ', ''
    $binary = Join-Path $InstallLocation 'Cockpit.Windows.Ws.exe'
    $processPath = (Get-Process -Id $service.ProcessId -ErrorAction SilentlyContinue).Path
    if ($service.State -ne 'Running' -or $service.StartMode -ne 'Auto' -or
        $account -notin 'NTAUTHORITY\LocalService', 'LocalService' -or $processPath -ne $binary) {
        throw "Unexpected service configuration. State=$($service.State), StartMode=$($service.StartMode), StartName=$account, ImagePath=$($service.PathName), ProcessPath=$processPath, ExpectedPath=$binary"
    }

    $page = Invoke-WebRequest 'https://localhost:9090/' -NoProxy -SkipCertificateCheck -TimeoutSec 5 `
        -MaximumRetryCount 8 -RetryIntervalSec 2
    if ($page.StatusCode -ne 200 -or $page.Content -notmatch 'id="login-form"') {
        throw 'HTTPS login form is unavailable.'
    }
    $listeners = @(Get-NetTCPConnection -LocalPort 9090 -State Listen)
    if (!$listeners.Count -or ($listeners | Where-Object {
        $_.LocalAddress -notin '127.0.0.1', '::1' -or $_.OwningProcess -ne $service.ProcessId
    })) { throw 'Unexpected listener on port 9090.' }

    $blocked = Invoke-WebRequest 'https://localhost:9090/cockpit/login' -NoProxy -SkipCertificateCheck `
        -SkipHttpErrorCheck -TimeoutSec 5
    if ($blocked.StatusCode -ne 401) { throw 'Anonymous gateway login did not return HTTP 401.' }
    Write-Host 'LocalService, automatic startup, loopback HTTPS login and anonymous denial verified.'
}

function Test-CockpitLogin {
    $user = "Cockpit$([guid]::NewGuid().ToString('N').Substring(0, 8))"
    $secret = ConvertTo-SecureString "A1!$([guid]::NewGuid())" -AsPlainText -Force
    $localUser = New-LocalUser -Name $user -Password $secret
    try {
        $credential = [pscredential]::new($user, $secret)
        $login = Invoke-WebRequest 'https://localhost:9090/cockpit/login' -NoProxy -SkipCertificateCheck `
            -Authentication Basic -Credential $credential -SessionVariable cockpitSession -TimeoutSec 5
        $shell = Invoke-WebRequest 'https://localhost:9090/system' -NoProxy -SkipCertificateCheck `
            -WebSession $cockpitSession -TimeoutSec 5
        if (($login.Content | ConvertFrom-Json).user -ne $user -or
            $shell.Content -notmatch '<base href="/cockpit/shell/">') {
            throw 'The local test account could not load the authenticated Shell.'
        }
        Write-Host 'Authenticated Windows login and Cockpit Shell response verified.'
    } finally {
        Remove-LocalUser -SID $localUser.SID
    }
}

$work = (New-Item -ItemType Directory -Path (Join-Path ([IO.Path]::GetTempPath()) "cockpit-msix-$([guid]::NewGuid())")).FullName
$testPackage = Join-Path $work 'Cockpit-test.msix'
try {
    Copy-Item -LiteralPath $package -Destination $testPackage
    $certificate = New-SelfSignedCertificate -Type CodeSigningCert -Subject $publisher `
        -CertStoreLocation 'Cert:\CurrentUser\My' -NotAfter (Get-Date).AddDays(1)
    Export-Certificate -Cert $certificate -FilePath "$work/test-signing.cer" | Out-Null
    Import-Certificate -FilePath "$work/test-signing.cer" -CertStoreLocation 'Cert:\LocalMachine\TrustedPeople' | Out-Null
    & $SignTool sign /fd SHA256 /sha1 $certificate.Thumbprint $testPackage
    if ($LASTEXITCODE) { throw 'Could not sign the disposable test copy.' }
    Add-AppxPackage -Path $testPackage
    $installed = Get-AppxPackage -Name $packageName
    if (!$installed -or $installed.Architecture -ne 'X64') { throw 'The x64 package did not register.' }
    if ((Get-Service Cockpit).Status -ne 'Running') { Start-Service Cockpit }
    Test-CockpitService $installed.InstallLocation
    Restart-Service Cockpit
    Test-CockpitService $installed.InstallLocation
    Test-CockpitLogin
} finally {
    try {
        $installed = Get-AppxPackage -Name $packageName
        if ($installed) { Remove-AppxPackage -Package $installed.PackageFullName }
    } finally {
        if ($certificate) {
            Remove-Item -LiteralPath "Cert:\LocalMachine\TrustedPeople\$($certificate.Thumbprint)", $certificate.PSPath `
                -ErrorAction SilentlyContinue
        }
        Remove-Item -LiteralPath "$work/test-signing.cer", $testPackage -ErrorAction SilentlyContinue
        Remove-Item -LiteralPath $work -ErrorAction SilentlyContinue
    }
}
if ((Get-Service Cockpit -ErrorAction SilentlyContinue) -or (Get-AppxPackage -Name $packageName) -or
    (Get-NetTCPConnection -LocalPort 9090 -State Listen -ErrorAction SilentlyContinue)) {
    throw 'Removal left behind the service, package or listener.'
}
Write-Host 'MSIX installation, service restart and removal passed.'
