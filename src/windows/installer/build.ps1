# SPDX-License-Identifier: LGPL-2.1-or-later
#Requires -Version 7.0
param([string]$Tag)
$ErrorActionPreference = 'Stop'
$root = (Resolve-Path "$PSScriptRoot/../../..").Path
Push-Location $PSScriptRoot
try {
    $development = !$PSBoundParameters.ContainsKey('Tag')
    if ($development) {
        $Tag = git describe --tags --abbrev=0 --match 'v[0-9]*.[0-9]*.[0-9]*' HEAD
        if ($LASTEXITCODE) { throw 'Fetch release tags and history before building a test MSI.' }
    }
    if ($Tag -cnotmatch '^v(0|[1-9][0-9]{0,2})\.(0|[1-9][0-9]{0,2})\.(0|[1-9][0-9]{0,4})$' -or
        [int]$Matches[1] -gt 255 -or [int]$Matches[2] -gt 255 -or [int]$Matches[3] -gt 65535) {
        throw 'Expected an MSI-compatible release tag vMAJOR.MINOR.PATCH (maximum v255.255.65535).'
    }
    $version = $Tag.Substring(1)
    $label = $version
    $sameVersion = 'no'
    if ($development) {
        # MSI compares three fields. Reuse the baseline so the next patch always wins.
        $stamp = [DateTime]::UtcNow.ToString('yyyyMMddHHmmss')
        $label = "$version-dev.$stamp.g$(git rev-parse --short HEAD)"
        $sameVersion = 'yes'
    } elseif ((git rev-parse --verify "refs/tags/$Tag^{commit}") -ne (git rev-parse HEAD)) {
        throw "Release tag $Tag must point to HEAD."
    }
    $out = "$root/artifacts"
    $work = "$out/build-$([guid]::NewGuid())"
    $payload = "$work/payload"
    $file = "Cockpit-$label-win-x64.msi"
    $msi = "$out/$file"
    New-Item -ItemType Directory -Path $work | Out-Null
    # Browser and Start menu activation must not allocate a desktop console.
    dotnet publish ../ws/Cockpit.Windows.Ws.csproj -c Release -r win-x64 --self-contained true `
        --artifacts-path "$work/dotnet" -o $payload -p:PublishSingleFile=true -p:DebugType=None `
        -p:OutputType=WinExe -p:EnableDefaultCompressedItems=false "-p:NuGetLockFilePath=$PSScriptRoot/packages.lock.json" `
        "-p:Version=$label" "-p:FileVersion=$version.0" "-p:InformationalVersion=$label"
    if ($LASTEXITCODE) { throw 'Gateway publish failed' }
    @{ version = $label } | ConvertTo-Json -Compress | Set-Content "$payload/wwwroot/static/windows-version.json" -Encoding utf8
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
        -d "Version=$version" -d "SameVersion=$sameVersion" -d "Label=$label" -intermediateFolder "$work/obj" -o "$work/$file"
    if ($LASTEXITCODE) { throw 'MSI build failed' }
    Copy-Item -LiteralPath "$work/$file" -Destination $msi
    $hash = (Get-FileHash -Algorithm SHA256 -LiteralPath $msi).Hash.ToLowerInvariant()
    "$hash  $file" | Set-Content -LiteralPath "$msi.sha256" -Encoding ascii
    Write-Host "Built $msi"
} finally {
    Pop-Location
}
