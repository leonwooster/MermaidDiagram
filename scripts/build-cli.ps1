<#
.SYNOPSIS
    Builds mermaid-diagram-cli (v2.1, spec §6.4): framework-dependent publishes per runtime, zips with SHA-256 sums,
    and a .NET tool package. Cross-platform (PowerShell 7). Never signs or uploads anything.

.EXAMPLE
    pwsh scripts/build-cli.ps1
    pwsh scripts/build-cli.ps1 -Runtimes linux-x64 -SkipPack
#>
[CmdletBinding()]
param(
    [ValidateSet('Release', 'Debug')] [string]$Configuration = 'Release',
    [string[]]$Runtimes = @('win-x64', 'win-arm64', 'linux-x64', 'osx-arm64'),
    [string]$OutputDir,            # default: <repo>/artifacts/cli
    [switch]$SkipPack,
    [switch]$SkipZip
)

$ErrorActionPreference = 'Stop'
Set-StrictMode -Version Latest

$repoRoot = Split-Path -Parent $PSScriptRoot
$project = Join-Path $repoRoot 'MermaidDiagramCli' 'MermaidDiagramCli.csproj'
if (-not $OutputDir) { $OutputDir = Join-Path $repoRoot 'artifacts' 'cli' }
New-Item -ItemType Directory -Force -Path $OutputDir | Out-Null

[xml]$csproj = Get-Content -Raw $project
$version = ($csproj.Project.PropertyGroup | Where-Object { $_.Version } | Select-Object -First 1).Version
Write-Host "mermaid-diagram-cli $version ($Configuration)"

# Directory.Build.props maps an empty/AnyCPU platform to x64; the CLI itself is AnyCPU IL (PlatformTarget), so
# -p:Platform=AnyCPU only keeps the intermediate folders predictable (spec U7).
$common = @('-c', $Configuration, '-p:Platform=AnyCPU', '-p:UseSharedCompilation=false', '--nologo')

$sums = [System.Collections.Generic.List[string]]::new()
foreach ($rid in $Runtimes) {
    $publishDir = Join-Path $OutputDir $rid
    if (Test-Path $publishDir) { Remove-Item -Recurse -Force $publishDir }
    Write-Host "Publishing $rid -> $publishDir"
    & dotnet publish $project @common -r $rid --self-contained false -o $publishDir
    if ($LASTEXITCODE -ne 0) { throw "dotnet publish failed for $rid" }

    if (-not $SkipZip) {
        $zip = Join-Path $OutputDir "mermaid-diagram-cli-$version-$rid.zip"
        if (Test-Path $zip) { Remove-Item -Force $zip }
        Compress-Archive -Path (Join-Path $publishDir '*') -DestinationPath $zip
        $hash = (Get-FileHash -Algorithm SHA256 $zip).Hash.ToLowerInvariant()
        $sums.Add("$hash  $(Split-Path -Leaf $zip)")
    }
}

if (-not $SkipPack) {
    $nupkgDir = Join-Path $OutputDir 'nupkg'
    Write-Host "Packing .NET tool -> $nupkgDir"
    & dotnet pack $project @common -o $nupkgDir
    if ($LASTEXITCODE -ne 0) { throw 'dotnet pack failed' }
    foreach ($pkg in Get-ChildItem -Path $nupkgDir -Filter '*.nupkg') {
        $sums.Add("$((Get-FileHash -Algorithm SHA256 $pkg.FullName).Hash.ToLowerInvariant())  nupkg/$($pkg.Name)")
    }
}

if ($sums.Count -gt 0) {
    $sumsFile = Join-Path $OutputDir 'SHA256SUMS.txt'
    Set-Content -Path $sumsFile -Value $sums -Encoding utf8NoBOM
    Write-Host "Checksums: $sumsFile"
}

Write-Host 'Done. Install the tool with:'
Write-Host "  dotnet tool install --global MermaidDiagram.Cli --add-source `"$(Join-Path $OutputDir 'nupkg')`""
