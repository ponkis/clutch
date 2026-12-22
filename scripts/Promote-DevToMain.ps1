[CmdletBinding()]
param(
    [string]$DevBranch = "dev",
    [string]$MainBranch = "main",
    [string]$Remote = "origin",
    [switch]$Release
)

$ErrorActionPreference = "Stop"
Set-StrictMode -Version Latest

$repoRoot = Split-Path -Parent $PSScriptRoot
$projectFile = Join-Path $repoRoot "desktop\Clutch.csproj"

function Invoke-Git {
    & git @args
    if ($LASTEXITCODE -ne 0) {
        throw "git $($args -join ' ') failed."
    }
}

Push-Location $repoRoot
try {
    $status = git status --porcelain
    if ($status) {
        throw "Commit or stash your changes before promoting $DevBranch to $MainBranch."
    }

    Invoke-Git fetch $Remote
    Invoke-Git checkout $MainBranch
    Invoke-Git pull --ff-only $Remote $MainBranch

    Invoke-Git merge --no-ff $DevBranch -m "Merge $DevBranch into $MainBranch"
    Invoke-Git push $Remote $MainBranch

    if ($Release) {
        $version = (
            & dotnet msbuild $projectFile `
                -nologo `
                -getProperty:Version `
                -p:Configuration=Release
        ).Trim()

        if ($LASTEXITCODE -ne 0 -or [string]::IsNullOrWhiteSpace($version)) {
            throw "Could not resolve the MSBuild Release Version property."
        }

        $cargoToml = Get-Content -LiteralPath (Join-Path $repoRoot "Cargo.toml") -Raw
        if ($cargoToml -match '(?m)^version\s*=\s*"([^"]+)"') {
            $cargoVersion = $Matches[1]
            if ($cargoVersion -ne $version) {
                throw "Cargo.toml version ($cargoVersion) does not match Directory.Build.props version ($version)."
            }
        }

        $tag = "v$version"
        $existingTag = git tag --list $tag
        if ($existingTag) {
            throw "Tag $tag already exists. Bump VersionPrefix in Directory.Build.props and Cargo.toml before releasing."
        }

        Invoke-Git tag $tag
        Invoke-Git push $Remote $tag
        Write-Host "Created and pushed release tag $tag."
    }
} finally {
    Pop-Location
}
