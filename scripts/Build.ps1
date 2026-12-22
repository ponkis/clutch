# Run from any folder. Builds Rust binaries, runs optional tests, and publishes WinUI app.
[CmdletBinding()]
param(
    [switch]$Standalone,
    [switch]$Test,
    [switch]$Zip,
    [string]$Version,
    [string]$OutputDir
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
        cargo clippy --manifest-path shell/Cargo.toml --all-targets -- -D warnings
        if ($LASTEXITCODE) { throw 'Shell extension clippy failed.' }
        dotnet run --project tests/Clutch.Tests/Clutch.Tests.csproj -c Release
        if ($LASTEXITCODE) { throw 'Desktop unit tests failed.' }
    }
    cargo build --release --locked
    if ($LASTEXITCODE) { throw 'Rust build failed.' }
    cargo build --manifest-path shell/Cargo.toml --release
    if ($LASTEXITCODE) { throw 'Shell extension build failed.' }

    $project = 'desktop/Clutch.csproj'
    $target = if ($Standalone) { 'Clutch-standalone-win-x64' } else { 'Clutch-win-x64' }
    $selfContained = if ($Standalone) { 'true' } else { 'false' }
    $destination = if ([string]::IsNullOrWhiteSpace($OutputDir)) {
        Join-Path $root "out/$target"
    } else {
        $OutputDir
    }

    dotnet restore $project --locked-mode "-p:SelfContained=$selfContained"
    if ($LASTEXITCODE) { throw 'Could not restore the WinUI packages.' }

    $publishArgs = @(
        'publish', $project,
        '-c', 'Release',
        '--no-restore',
        '--self-contained', $selfContained,
        '-o', $destination
    )
    if (-not [string]::IsNullOrWhiteSpace($Version)) {
        $cleanVersion = $Version.Trim().TrimStart('v')
        $publishArgs += "-p:Version=$cleanVersion"
        $publishArgs += '-p:ContinuousIntegrationBuild=true'
    }

    & dotnet @publishArgs
    if ($LASTEXITCODE) { throw 'WinUI publish failed. Close any open copy of Clutch and try again.' }

    $requiredFiles = @(
        'Clutch.exe',
        'clutch-host.exe',
        'clutch_shell.dll',
        'AppxManifest.xml',
        'Clutch.pri',
        'App.xbf',
        'MainWindow.xbf',
        'Assets/Clutch.ico',
        'Assets/Clutch.svg',
        'Assets/ClutchLogo.png',
        'Languages/en.json',
        'Languages/es.json',
        'Languages/fr.json',
        'Languages/pt-BR.json',
        'Languages/zh-Hans.json'
    )
    foreach ($name in $requiredFiles) {
        if (!(Test-Path -LiteralPath (Join-Path $destination $name) -PathType Leaf)) {
            throw "Publish is missing $name"
        }
    }

    $docFiles = @('LICENSE', 'README.md')
    if (Test-Path -LiteralPath 'NOTICE.md' -PathType Leaf) {
        $docFiles += 'NOTICE.md'
    }
    Copy-Item -LiteralPath $docFiles -Destination $destination
    & (Join-Path $PSScriptRoot 'Notices.ps1') -Destination $destination
    if ($Zip) {
        Compress-Archive -LiteralPath $destination -DestinationPath "$destination.zip" -Force
    }
    Write-Output "Ready at $destination\Clutch.exe"
}
finally {
    Pop-Location
}
