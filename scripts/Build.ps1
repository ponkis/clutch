# Run from any folder. Both variants are unpackaged, per-user WinUI apps.
[CmdletBinding()]
param(
    [switch]$Standalone,
    [switch]$Test,
    [switch]$Zip
)
$ErrorActionPreference = 'Stop'
$root = Split-Path -Parent $PSScriptRoot
Push-Location -LiteralPath $root
try {
    if ($Test) {
        cargo fmt --check
        if ($LASTEXITCODE) { throw 'Check Rust formatting.' }
        cargo clippy --locked --all-targets -- -D warnings
        if ($LASTEXITCODE) { throw 'Clippy failed.' }
        cargo test --locked
        if ($LASTEXITCODE) { throw 'Host tests failed.' }
    }
    cargo build --release --locked
    if ($LASTEXITCODE) { throw 'Rust build failed.' }

    $project = 'desktop/Clutch.csproj'
    $target = if ($Standalone) { 'Clutch-standalone-win-x64' } else { 'Clutch-win-x64' }
    $selfContained = if ($Standalone) { 'true' } else { 'false' }
    $destination = Join-Path $root "out/$target"
    dotnet restore $project --locked-mode "-p:SelfContained=$selfContained"
    if ($LASTEXITCODE) { throw 'Could not restore the WinUI packages.' }
    dotnet publish $project -c Release --no-restore --self-contained $selfContained -o $destination
    if ($LASTEXITCODE) { throw 'WinUI publish failed. Close any open copy of Clutch and try again.' }

    foreach ($name in 'Clutch.exe','clutch-host.exe','Clutch.pri','App.xbf','MainWindow.xbf','Assets/Clutch.ico','Assets/Clutch.svg') {
        if (!(Test-Path -LiteralPath (Join-Path $destination $name) -PathType Leaf)) {
            throw "Publish is missing $name"
        }
    }
    Copy-Item -LiteralPath 'LICENSE','README.md' -Destination $destination
    & (Join-Path $PSScriptRoot 'Notices.ps1') -Destination $destination
    if ($Zip) {
        Compress-Archive -LiteralPath $destination -DestinationPath "$destination.zip" -Force
    }
    Write-Output "Ready at $destination\Clutch.exe"
}
finally {
    Pop-Location
}
