# SPDX-License-Identifier: LGPL-2.1-or-later
#Requires -Version 7.0
param([string]$Tag)
$ErrorActionPreference = 'Stop'
$root = (Resolve-Path "$PSScriptRoot/../../..").Path
Push-Location $PSScriptRoot
try {
    if (!$Tag) { $Tag = git describe --tags --exact-match --match 'v[0-9]*' HEAD }
    if ($Tag -cnotmatch '^v(0|[1-9][0-9]{0,2})\.(0|[1-9][0-9]{0,2})\.(0|[1-9][0-9]{0,4})$' -or
        [int]$Matches[1] -gt 255 -or [int]$Matches[2] -gt 255 -or [int]$Matches[3] -gt 65535) {
        throw 'Expected an MSI-compatible release tag vMAJOR.MINOR.PATCH (maximum v255.255.65535).'
    }
    $version = $Tag.Substring(1)
    $out = "$root/artifacts"
    $work = "$out/build-$([guid]::NewGuid())"
    $payload = "$work/payload"
    $file = "Cockpit-$version-win-x64.msi"
    $msi = "$out/$file"
    New-Item -ItemType Directory -Path $work | Out-Null
    # Browser and Start menu activation must not allocate a desktop console.
    dotnet publish ../ws/Cockpit.Windows.Ws.csproj -c Release -r win-x64 --self-contained true `
        --artifacts-path "$work/dotnet" -o $payload -p:PublishSingleFile=true -p:DebugType=None `
        -p:OutputType=WinExe -p:EnableDefaultCompressedItems=false "-p:NuGetLockFilePath=$PSScriptRoot/packages.lock.json" `
        "-p:Version=$version" "-p:FileVersion=$version.0" "-p:InformationalVersion=$version"
    if ($LASTEXITCODE) { throw 'Gateway publish failed' }
    @{ version = $version } | ConvertTo-Json -Compress | Set-Content "$payload/wwwroot/static/windows-version.json" -Encoding utf8
    dotnet tool install wix --version 5.0.2 --allow-roll-forward --tool-path "$work/tools"
    if ($LASTEXITCODE) { throw 'WiX restore failed' }
    Push-Location $work
    try {
        & "$work/tools/wix.exe" extension add WixToolset.Firewall.wixext/5.0.2
        if ($LASTEXITCODE) { throw 'WiX firewall extension restore failed' }
    } finally {
        Pop-Location
    }
    $firewall = "$work/.wix/extensions/WixToolset.Firewall.wixext/5.0.2/wixext5/WixToolset.Firewall.wixext.dll"
    & "$work/tools/wix.exe" build Cockpit.wxs -ext $firewall -arch x64 -d "Payload=$payload" -d "Repo=$root" `
        -d "Version=$version" -intermediateFolder "$work/obj" -o "$work/$file"
    if ($LASTEXITCODE) { throw 'MSI build failed' }
    Copy-Item -LiteralPath "$work/$file" -Destination $msi
    $hash = (Get-FileHash -Algorithm SHA256 -LiteralPath $msi).Hash.ToLowerInvariant()
    "$hash  $file" | Set-Content -LiteralPath "$msi.sha256" -Encoding ascii
    Write-Host "Built $msi"
} finally {
    Pop-Location
}
