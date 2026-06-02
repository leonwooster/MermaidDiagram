<#
.SYNOPSIS
    Portable installer for Mermaid Diagram App.

.DESCRIPTION
    Registers the already-extracted portable app by creating Desktop and Start Menu
    shortcuts that point at MermaidDiagramApp.exe in this folder. The app itself stays
    fully portable (it keeps its data in the local "Data" folder), so "installing" only
    creates shortcuts - nothing is copied into Program Files and no admin rights are needed.

    Run this script from the folder that contains MermaidDiagramApp.exe.

.PARAMETER InstallDir
    The folder containing MermaidDiagramApp.exe. Defaults to the script's own folder.

.EXAMPLE
    powershell -ExecutionPolicy Bypass -File .\Install-MermaidDiagram.ps1
#>
[CmdletBinding()]
param(
    [string]$InstallDir
)

$ErrorActionPreference = 'Stop'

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

$AppName  = 'Mermaid Diagram App'
$ExeName  = 'MermaidDiagramApp.exe'
$ExePath  = Join-Path $InstallDir $ExeName

if (-not (Test-Path $ExePath)) {
    Write-Error "Could not find $ExeName in '$InstallDir'. Run this script from the app folder."
    exit 1
}

function New-Shortcut {
    param(
        [Parameter(Mandatory)] [string]$LinkPath,
        [Parameter(Mandatory)] [string]$TargetPath,
        [string]$WorkingDirectory
    )
    $shell = New-Object -ComObject WScript.Shell
    $shortcut = $shell.CreateShortcut($LinkPath)
    $shortcut.TargetPath       = $TargetPath
    $shortcut.WorkingDirectory = $WorkingDirectory
    $shortcut.IconLocation     = "$TargetPath,0"
    $shortcut.Description       = $AppName
    $shortcut.Save()
    [System.Runtime.InteropServices.Marshal]::ReleaseComObject($shell) | Out-Null
}

Write-Host "Installing '$AppName' shortcuts..." -ForegroundColor Cyan
Write-Host "  Target: $ExePath"

# Desktop shortcut
$desktop = [Environment]::GetFolderPath('Desktop')
$desktopLink = Join-Path $desktop "$AppName.lnk"
New-Shortcut -LinkPath $desktopLink -TargetPath $ExePath -WorkingDirectory $InstallDir
Write-Host "  Created desktop shortcut: $desktopLink" -ForegroundColor Green

# Start Menu shortcut (per-user Programs folder)
$startMenuPrograms = [Environment]::GetFolderPath('Programs')
$startMenuFolder = Join-Path $startMenuPrograms $AppName
New-Item -ItemType Directory -Path $startMenuFolder -Force | Out-Null
$startMenuLink = Join-Path $startMenuFolder "$AppName.lnk"
New-Shortcut -LinkPath $startMenuLink -TargetPath $ExePath -WorkingDirectory $InstallDir
Write-Host "  Created Start Menu shortcut: $startMenuLink" -ForegroundColor Green

# Register an uninstall entry so it appears in "Apps & features" (per-user)
$uninstallKey = "HKCU:\Software\Microsoft\Windows\CurrentVersion\Uninstall\MermaidDiagramApp"
$uninstallScript = Join-Path $InstallDir 'Uninstall-MermaidDiagram.ps1'
New-Item -Path $uninstallKey -Force | Out-Null
Set-ItemProperty -Path $uninstallKey -Name 'DisplayName'     -Value $AppName
Set-ItemProperty -Path $uninstallKey -Name 'DisplayIcon'     -Value $ExePath
Set-ItemProperty -Path $uninstallKey -Name 'InstallLocation' -Value $InstallDir
Set-ItemProperty -Path $uninstallKey -Name 'Publisher'       -Value 'Mermaid Diagram App'
Set-ItemProperty -Path $uninstallKey -Name 'NoModify'        -Value 1 -Type DWord
Set-ItemProperty -Path $uninstallKey -Name 'NoRepair'        -Value 1 -Type DWord
Set-ItemProperty -Path $uninstallKey -Name 'UninstallString' `
    -Value "powershell.exe -ExecutionPolicy Bypass -File `"$uninstallScript`""
Write-Host "  Registered uninstall entry (Apps and features)." -ForegroundColor Green

Write-Host ""
Write-Host "Done. Launch '$AppName' from the Desktop or Start Menu." -ForegroundColor Cyan
