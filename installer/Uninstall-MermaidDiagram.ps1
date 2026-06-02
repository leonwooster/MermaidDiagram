<#
.SYNOPSIS
    Uninstaller for the portable Mermaid Diagram App.

.DESCRIPTION
    Removes the Desktop and Start Menu shortcuts and the Apps & features uninstall entry
    created by Install-MermaidDiagram.ps1. Does NOT delete the application files in this
    folder (it is portable - delete the folder manually if you want it gone). Optionally
    pass -RemoveData to also delete the local "Data" folder (settings, logs, recent files).

.PARAMETER RemoveData
    Also delete the portable "Data" folder next to the exe.

.EXAMPLE
    powershell -ExecutionPolicy Bypass -File .\Uninstall-MermaidDiagram.ps1
#>
[CmdletBinding()]
param(
    [switch]$RemoveData,
    [string]$InstallDir
)

$ErrorActionPreference = 'SilentlyContinue'

$AppName   = 'Mermaid Diagram App'

# Fall back to the script's own directory when -InstallDir is not supplied.
if ([string]::IsNullOrWhiteSpace($InstallDir)) {
    if (-not [string]::IsNullOrWhiteSpace($PSScriptRoot)) {
        $InstallDir = $PSScriptRoot
    }
    elseif ($MyInvocation.MyCommand.Path) {
        $InstallDir = Split-Path -Parent $MyInvocation.MyCommand.Path
    }
    else {
        $InstallDir = (Get-Location).Path
    }
}

Write-Host "Uninstalling '$AppName'..." -ForegroundColor Cyan

# Remove desktop shortcut
$desktopLink = Join-Path ([Environment]::GetFolderPath('Desktop')) "$AppName.lnk"
if (Test-Path $desktopLink) {
    Remove-Item $desktopLink -Force
    Write-Host "  Removed desktop shortcut." -ForegroundColor Green
}

# Remove Start Menu folder
$startMenuFolder = Join-Path ([Environment]::GetFolderPath('Programs')) $AppName
if (Test-Path $startMenuFolder) {
    Remove-Item $startMenuFolder -Recurse -Force
    Write-Host "  Removed Start Menu shortcut." -ForegroundColor Green
}

# Remove uninstall registry entry
$uninstallKey = "HKCU:\Software\Microsoft\Windows\CurrentVersion\Uninstall\MermaidDiagramApp"
if (Test-Path $uninstallKey) {
    Remove-Item $uninstallKey -Recurse -Force
    Write-Host "  Removed Apps and features entry." -ForegroundColor Green
}

# Optionally remove the portable data folder
if ($RemoveData) {
    $dataDir = Join-Path $InstallDir 'Data'
    if (Test-Path $dataDir) {
        Remove-Item $dataDir -Recurse -Force
        Write-Host "  Removed portable Data folder." -ForegroundColor Green
    }
}

Write-Host ""
Write-Host "Shortcuts removed. The app files remain in '$InstallDir'." -ForegroundColor Cyan
Write-Host "Delete that folder manually to fully remove the portable app." -ForegroundColor Cyan
