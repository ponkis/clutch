# Collect the license files from the exact locally restored package versions.
[CmdletBinding()]
param([Parameter(Mandatory)][string]$Destination)
$ErrorActionPreference = 'Stop'
$files = [System.Collections.Generic.Dictionary[string,string]]::new()
function Read-ClutchNotices([string]$Label, [string]$Folder) {
    $texts = Get-ChildItem -LiteralPath $Folder -File |
        Where-Object Name -Match '^(LICENSE|NOTICE|COPYING|UNLICENSE|THIRD.PARTY.NOTICES)([-_.]|$)'
    foreach ($item in $texts) {
        $hash = (Get-FileHash -LiteralPath $item.FullName -Algorithm SHA256).Hash
        $heading = "$Label ($($item.Name))"
        if ($files.ContainsKey($hash)) {
            $files[$hash] = $heading + [Environment]::NewLine + $files[$hash]
        } else {
            $files[$hash] = "$heading" + [Environment]::NewLine + [Environment]::NewLine + [System.IO.File]::ReadAllText($item.FullName)
        }
    }
}

$metadata = cargo metadata --format-version 1 --locked --offline --filter-platform x86_64-pc-windows-msvc
if ($LASTEXITCODE) { throw 'Could not read Cargo metadata.' }
$entries = foreach ($package in ($metadata | ConvertFrom-Json).packages) {
    if ($package.source) {
        $label = "$($package.name) $($package.version) - $($package.license)"
        $label
        Read-ClutchNotices $label (Split-Path -Parent $package.manifest_path)
    }
}
$assets = Get-Content -LiteralPath desktop/obj/project.assets.json -Raw | ConvertFrom-Json
$entries += foreach ($lib in $assets.libraries.PSObject.Properties) {
    if ($lib.Value.type -ne 'package') { continue }
    "https://www.nuget.org/packages/$($lib.Name)"
    foreach ($folder in $assets.packageFolders.PSObject.Properties.Name) {
        $location = Join-Path $folder $lib.Value.path
        if (Test-Path -LiteralPath $location) {
            Read-ClutchNotices $lib.Name $location
            break
        }
    }
}
@('Clutch third-party components', '', $entries, '', $files.Values) |
    ForEach-Object { $_ } | Set-Content -LiteralPath (Join-Path $Destination 'THIRD-PARTY-NOTICES.txt') -Encoding UTF8
