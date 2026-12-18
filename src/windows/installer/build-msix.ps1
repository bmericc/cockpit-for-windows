# SPDX-License-Identifier: LGPL-2.1-or-later
#Requires -Version 7.0
param(
    [Parameter(Mandatory)][version]$Version,
    [Parameter(Mandatory)][version]$PackageVersion,
    [string]$MakeAppx
)
$ErrorActionPreference = 'Stop'
if ($Version.Build -lt 0 -or $Version.Revision -ne -1 -or
    $Version.Major -gt 65535 -or $Version.Minor -gt 65535 -or $Version.Build -gt 65535) {
    throw 'Use a three-component Cockpit version with components between 0 and 65535.'
}
if ($PackageVersion.Major -lt 1 -or $PackageVersion.Major -gt 65535 -or $PackageVersion.Minor -gt 65535 -or
    $PackageVersion.Build -lt 0 -or $PackageVersion.Build -gt 65535 -or $PackageVersion.Revision -ne 0) {
    throw 'Use a four-component Store version with a positive major version and a zero fourth component.'
}
$release = $Version.ToString(3)
if (!$MakeAppx) {
    $sdk = Join-Path ${env:ProgramFiles(x86)} 'Windows Kits/10/bin'
    $MakeAppx = Get-ChildItem -LiteralPath $sdk -Directory | Where-Object Name -Match '^\d+(\.\d+){3}$' |
        Sort-Object { [version]$_.Name } -Descending | ForEach-Object { Join-Path $_.FullName 'x64/makeappx.exe' } |
        Where-Object { Test-Path -LiteralPath $_ -PathType Leaf } | Select-Object -First 1
}
if (!$MakeAppx -or !(Test-Path -LiteralPath $MakeAppx -PathType Leaf)) { throw 'Install MakeAppx from the Windows SDK or specify -MakeAppx.' }
$root = (Resolve-Path "$PSScriptRoot/../../..").Path
$out = Join-Path $root 'artifacts'
$work = Join-Path $out "msix-build-$([guid]::NewGuid())"
$payload = Join-Path $work 'payload'
$file = "Cockpit-$packageVersion-win-x64.msix"
New-Item -ItemType Directory -Path $work | Out-Null

Push-Location $PSScriptRoot
try {
    dotnet publish ../ws/Cockpit.Windows.Ws.csproj -c Release -r win-x64 --self-contained true `
        --artifacts-path "$work/dotnet" -o $payload -p:PublishSingleFile=true -p:DebugType=None `
        -p:CockpitStorePackage=true -p:EnableDefaultCompressedItems=false "-p:NuGetLockFilePath=$PSScriptRoot/packages.lock.json" `
        "-p:Version=$release" "-p:FileVersion=$release.0" "-p:InformationalVersion=$release"
    if ($LASTEXITCODE) { throw 'Gateway publish failed' }
    @{ version = $release } | ConvertTo-Json -Compress | Set-Content "$payload/wwwroot/static/windows-version.json" -Encoding utf8

    $manifest = [xml](Get-Content -Raw -LiteralPath "$PSScriptRoot/AppxManifest.xml")
    $manifest.Package.Identity.Version = $PackageVersion.ToString(4)
    $manifest.Save("$payload/AppxManifest.xml")
    Copy-Item -LiteralPath "$PSScriptRoot/StoreAssets" -Destination $payload -Recurse
    Copy-Item -LiteralPath "$root/LICENSES", "$root/AUTHORS" -Destination $payload -Recurse
    & $MakeAppx pack /d $payload /p "$work/$file"
    if ($LASTEXITCODE) { throw 'MSIX packaging failed' }

    $package = Join-Path $out $file
    Copy-Item -LiteralPath "$work/$file" -Destination $package
    $hash = (Get-FileHash -Algorithm SHA256 -LiteralPath $package).Hash.ToLowerInvariant()
    "$hash  $file" | Set-Content -LiteralPath "$package.sha256" -Encoding ascii
    Write-Host "Built $package"
} finally {
    Pop-Location
}
