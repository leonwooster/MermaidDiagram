<#
.SYNOPSIS
    Publishes Mermaid Diagram App as a self-contained, unpackaged (portable) Windows exe.

.DESCRIPTION
    Produces a fully self-contained build (no .NET runtime or Windows App SDK install
    required on the target machine) into the given output folder. The app runs as a plain
    MermaidDiagramApp.exe and stores its settings/logs in a "Data" folder next to the exe.

.PARAMETER OutputDir
    Destination folder for the portable build. Default: D:\Tools\MermaidDiagram

.PARAMETER Runtime
    .NET RID to publish for. Default: win-x64

.EXAMPLE
    powershell -ExecutionPolicy Bypass -File .\build-portable.ps1
.EXAMPLE
    powershell -ExecutionPolicy Bypass -File .\build-portable.ps1 -OutputDir "D:\Tools\MermaidDiagram"
#>
[CmdletBinding()]
param(
    [string]$OutputDir = 'D:\Tools\MermaidDiagram',
    [string]$Runtime   = 'win-x64'
)

$ErrorActionPreference = 'Stop'

# Resolve the project relative to this script (installer/ is a sibling of MermaidDiagramApp/).
$repoRoot = Split-Path -Parent $PSScriptRoot
$project  = Join-Path $repoRoot 'MermaidDiagramApp\MermaidDiagramApp.csproj'

if (-not (Test-Path $project)) {
    Write-Error "Could not find project at '$project'."
    exit 1
}

$platform = switch ($Runtime) {
    'win-x64'   { 'x64' }
    'win-x86'   { 'x86' }
    'win-arm64' { 'ARM64' }
    default     { 'x64' }
}

Write-Host "Publishing portable build..." -ForegroundColor Cyan
Write-Host "  Project: $project"
Write-Host "  Runtime: $Runtime ($platform)"
Write-Host "  Output:  $OutputDir"
Write-Host ""

# Clean the output directory to ensure fresh timestamps on all files.
if (Test-Path $OutputDir) {
    Write-Host "  Cleaning previous output..." -ForegroundColor Yellow
    Remove-Item "$OutputDir\*" -Recurse -Force -ErrorAction SilentlyContinue
}

dotnet publish $project `
    -c Release `
    -r $Runtime `
    --self-contained true `
    -p:Platform=$platform `
    -p:WindowsPackageType=None `
    -p:WindowsAppSDKSelfContained=true `
    -p:PublishTrimmed=false `
    -p:PublishReadyToRun=false `
    -p:PublishSingleFile=false `
    -p:GenerateAppInstallerFile=false `
    -o $OutputDir

if ($LASTEXITCODE -ne 0) {
    Write-Error "dotnet publish failed with exit code $LASTEXITCODE."
    exit $LASTEXITCODE
}

# Copy the install/uninstall scripts next to the exe so the portable folder is self-contained.
Copy-Item -Path (Join-Path $PSScriptRoot 'Install-MermaidDiagram.ps1')   -Destination $OutputDir -Force
Copy-Item -Path (Join-Path $PSScriptRoot 'Uninstall-MermaidDiagram.ps1') -Destination $OutputDir -Force

# Copy the .md file-association scripts too (they auto-detect the exe next to themselves).
$scriptsDir = Join-Path $repoRoot 'scripts'
Copy-Item -Path (Join-Path $scriptsDir 'register-md-association.ps1')   -Destination $OutputDir -Force
Copy-Item -Path (Join-Path $scriptsDir 'unregister-md-association.ps1') -Destination $OutputDir -Force

Write-Host ""
Write-Host "Portable build complete: $OutputDir\MermaidDiagramApp.exe" -ForegroundColor Green
Write-Host "To create shortcuts, run (from $OutputDir):" -ForegroundColor Cyan
Write-Host "  powershell -ExecutionPolicy Bypass -File .\Install-MermaidDiagram.ps1" -ForegroundColor Cyan
Write-Host "To open .md files with the app on double-click, run:" -ForegroundColor Cyan
Write-Host "  powershell -ExecutionPolicy Bypass -File .\register-md-association.ps1" -ForegroundColor Cyan
