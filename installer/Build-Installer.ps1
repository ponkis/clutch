[CmdletBinding()]
param(
    [string]$Configuration = "Release",
    [string]$RuntimeId = "win-x64",
    [string]$Version,
    [string]$PublishDir,
    [string]$ProjectFile,
    [string]$InnoScript,
    [string]$InnoCompiler
)

$ErrorActionPreference = "Stop"
Set-StrictMode -Version Latest

$scriptRoot = if ($PSScriptRoot) {
    $PSScriptRoot
} else {
    Split-Path -Parent $MyInvocation.MyCommand.Path
}

$repoRoot = Split-Path -Parent $scriptRoot

if ([string]::IsNullOrWhiteSpace($ProjectFile)) {
    $ProjectFile = Join-Path $repoRoot "desktop\Clutch.csproj"
}

if ([string]::IsNullOrWhiteSpace($InnoScript)) {
    $InnoScript = Join-Path $scriptRoot "Clutch.iss"
}

$projectPath = (Resolve-Path -LiteralPath $ProjectFile).Path

if ([string]::IsNullOrWhiteSpace($Version)) {
    $Version = (
        dotnet msbuild $projectPath `
            -nologo `
            -getProperty:Version `
            -p:Configuration=$Configuration
    ).Trim()
} else {
    $Version = $Version.Trim().TrimStart("v")
}

if ([string]::IsNullOrWhiteSpace($Version)) {
    throw "Could not resolve the MSBuild Version property."
}

$programFilesX86 = [Environment]::GetFolderPath([Environment+SpecialFolder]::ProgramFilesX86)
$programFiles = [Environment]::GetFolderPath([Environment+SpecialFolder]::ProgramFiles)
$pathCommand = Get-Command ISCC.exe -ErrorAction SilentlyContinue

$candidateCompilers = @(
    $InnoCompiler,
    $(if ($programFilesX86) { Join-Path $programFilesX86 "Inno Setup 6\ISCC.exe" }),
    $(if ($programFiles) { Join-Path $programFiles "Inno Setup 6\ISCC.exe" }),
    $(if ($pathCommand) { $pathCommand.Source })
)

$iscc = $candidateCompilers |
    Where-Object { -not [string]::IsNullOrWhiteSpace($_) } |
    Where-Object { Test-Path -LiteralPath $_ -PathType Leaf } |
    Select-Object -First 1

if (-not $iscc) {
    throw "Could not find ISCC.exe. Install Inno Setup 6 or pass -InnoCompiler."
}

if ([string]::IsNullOrWhiteSpace($PublishDir)) {
    $PublishDir = Join-Path $repoRoot "out\Clutch-standalone-$RuntimeId"
}

if (-not (Test-Path -LiteralPath $PublishDir -PathType Container)) {
    throw "Missing standalone publish folder: $PublishDir. Run ./scripts/Build.ps1 -Standalone first."
}

$resolvedPublishDir = (Resolve-Path -LiteralPath $PublishDir).Path

& $iscc $InnoScript `
    "/DMyAppVersion=$Version" `
    "/DMyPublishDir=$resolvedPublishDir"

if ($LASTEXITCODE -ne 0) {
    throw "ISCC.exe failed with exit code $LASTEXITCODE."
}

$installerDir = Join-Path $repoRoot "out\installer"
$finalSetup = Join-Path $installerDir "Clutch-$Version-$RuntimeId-setup.exe"
Move-Item `
    -LiteralPath (Join-Path $installerDir "ClutchSetup.exe") `
    -Destination $finalSetup `
    -Force

Write-Output "Installer ready at $finalSetup"
