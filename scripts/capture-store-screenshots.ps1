<#
.SYNOPSIS
    Captures the Microsoft Store screenshots of Mermaid Diagram (v2.1, spec §6.5) at exactly 1920x1080 client size.

.DESCRIPTION
    Windows only, PowerShell 7. Launches the installed/sideloaded app (or -ExePath) on the deterministic sample
    workspace in store\screenshots\scenes, resizes the window so its CLIENT area is exactly 1920x1080
    (SetWindowPos + DwmGetWindowAttribute frame bounds), then for each shot in store\screenshots\README.md prompts the
    operator to set up the scene (or waits -DelaySeconds), captures the window with PrintWindow(PW_RENDERFULLCONTENT)
    into a System.Drawing.Bitmap, verifies the size and writes store\screenshots\NN-<id>.png.
    It never uploads anything; you upload the PNGs in Partner Center yourself.

.EXAMPLE
    pwsh scripts\capture-store-screenshots.ps1
    pwsh scripts\capture-store-screenshots.ps1 -ExePath .\MermaidDiagramApp\bin\x64\Release\net8.0-windows10.0.19041.0\win-x64\MermaidDiagramApp.exe -DelaySeconds 10
#>
[CmdletBinding()]
param(
    [string]$ExePath,                 # default: the packaged app via its execution alias (mermaid-diagram.exe)
    [string]$WorkspacePath,           # default: <repo>\store\screenshots\scenes
    [string]$OutputDir,               # default: <repo>\store\screenshots
    [int]$DelaySeconds = 0,           # 0 = wait for Enter before each shot
    [string[]]$Only                   # capture only these shot ids (e.g. 02-visual-diff-overlay)
)

$ErrorActionPreference = 'Stop'
Set-StrictMode -Version Latest

if (-not $IsWindows) { throw 'capture-store-screenshots.ps1 runs on Windows only.' }

$repoRoot = Split-Path -Parent $PSScriptRoot
if (-not $WorkspacePath) { $WorkspacePath = Join-Path $repoRoot 'store\screenshots\scenes' }
if (-not $OutputDir) { $OutputDir = Join-Path $repoRoot 'store\screenshots' }
$Width = 1920
$Height = 1080

$shots = @(
    @{ Id = '01-editor-live-preview';  Theme = 'Light'; Steps = 'Open architecture.md. Editor left, live preview right. Light theme.' },
    @{ Id = '02-visual-diff-overlay';  Theme = 'Dark';  Steps = 'Open payments.mmd, Ctrl+Shift+G, compare the first commit with the working copy, choose Overlay. Dark theme.' },
    @{ Id = '03-side-by-side-changes'; Theme = 'Light'; Steps = 'Same diff in Side-by-Side; open the Insights Dock (Ctrl+Shift+Q) on the Changes tab.' },
    @{ Id = '04-linter-problems';      Theme = 'Light'; Steps = 'Open architecture.md, press Shift+F7: Problems tab, preview hotspots and the health chip.' },
    @{ Id = '05-workspace-links';      Theme = 'Dark';  Steps = 'Press Alt+F7: Links tab with the broken link; Files view shows the broken-link badge.' },
    @{ Id = '06-walkthrough-pptx';     Theme = 'Light'; Steps = 'File > Export > Walkthrough as PowerPoint; show the dialog (and the opened deck thumbnail if available).' },
    @{ Id = '07-wiki-round-trip';      Theme = 'Light'; Steps = 'Publish drawer > Round-trip > Pull & compare against the example.atlassian.net profile (no real tokens).' },
    @{ Id = '08-markdown-math';        Theme = 'Light'; Steps = 'Open checkout.md: Markdown with a mermaid diagram and math.' }
)
if ($Only) { $shots = $shots | Where-Object { $Only -contains $_.Id } }

Add-Type -AssemblyName System.Drawing
Add-Type -TypeDefinition @'
using System;
using System.Runtime.InteropServices;
public static class MddCapture
{
    [StructLayout(LayoutKind.Sequential)] public struct RECT { public int Left, Top, Right, Bottom; }
    [DllImport("user32.dll")] public static extern bool SetWindowPos(IntPtr hWnd, IntPtr after, int x, int y, int cx, int cy, uint flags);
    [DllImport("user32.dll")] public static extern bool GetWindowRect(IntPtr hWnd, out RECT rect);
    [DllImport("user32.dll")] public static extern bool GetClientRect(IntPtr hWnd, out RECT rect);
    [DllImport("user32.dll")] public static extern bool PrintWindow(IntPtr hWnd, IntPtr hdc, uint flags);
    [DllImport("user32.dll")] public static extern bool SetForegroundWindow(IntPtr hWnd);
    [DllImport("dwmapi.dll")] public static extern int DwmGetWindowAttribute(IntPtr hWnd, int attr, out RECT rect, int size);
    public const int DWMWA_EXTENDED_FRAME_BOUNDS = 9;
    public const uint PW_RENDERFULLCONTENT = 2;
    public const uint SWP_NOZORDER = 0x0004;
}
'@

function Start-App {
    if ($ExePath) { return Start-Process -FilePath $ExePath -ArgumentList @($WorkspacePath) -PassThru }
    return Start-Process -FilePath 'mermaid-diagram.exe' -ArgumentList @($WorkspacePath) -PassThru
}

function Set-ClientSize([IntPtr]$hwnd) {
    $window = New-Object MddCapture+RECT
    $client = New-Object MddCapture+RECT
    [void][MddCapture]::GetWindowRect($hwnd, [ref]$window)
    [void][MddCapture]::GetClientRect($hwnd, [ref]$client)
    $extraW = ($window.Right - $window.Left) - ($client.Right - $client.Left)
    $extraH = ($window.Bottom - $window.Top) - ($client.Bottom - $client.Top)
    [void][MddCapture]::SetWindowPos($hwnd, [IntPtr]::Zero, 20, 20, $Width + $extraW, $Height + $extraH, [MddCapture]::SWP_NOZORDER)
    Start-Sleep -Milliseconds 500
}

function Get-FrameBounds([IntPtr]$hwnd) {
    $frame = New-Object MddCapture+RECT
    $hr = [MddCapture]::DwmGetWindowAttribute($hwnd, [MddCapture]::DWMWA_EXTENDED_FRAME_BOUNDS, [ref]$frame, [System.Runtime.InteropServices.Marshal]::SizeOf($frame))
    if ($hr -ne 0) { [void][MddCapture]::GetWindowRect($hwnd, [ref]$frame) }
    return $frame
}

function Save-Shot([IntPtr]$hwnd, [string]$path) {
    $window = New-Object MddCapture+RECT
    [void][MddCapture]::GetWindowRect($hwnd, [ref]$window)
    $w = $window.Right - $window.Left
    $h = $window.Bottom - $window.Top
    $full = New-Object System.Drawing.Bitmap $w, $h
    $g = [System.Drawing.Graphics]::FromImage($full)
    $hdc = $g.GetHdc()
    [void][MddCapture]::PrintWindow($hwnd, $hdc, [MddCapture]::PW_RENDERFULLCONTENT)
    $g.ReleaseHdc($hdc); $g.Dispose()

    # Crop the invisible resize borders (DWM extended frame) so the title bar stays visible, then take the client-size area.
    $frame = Get-FrameBounds $hwnd
    $offsetX = $frame.Left - $window.Left
    $frameW = $frame.Right - $frame.Left
    $frameH = $frame.Bottom - $frame.Top
    $cropX = $offsetX + [Math]::Max(0, [int](($frameW - $Width) / 2))
    $cropY = $frame.Top - $window.Top + [Math]::Max(0, $frameH - $Height)
    $rect = New-Object System.Drawing.Rectangle $cropX, $cropY, $Width, $Height
    $shot = $full.Clone($rect, $full.PixelFormat)
    $full.Dispose()
    if ($shot.Width -ne $Width -or $shot.Height -ne $Height) { throw "Captured $($shot.Width)x$($shot.Height), expected ${Width}x${Height}" }
    $shot.Save($path, [System.Drawing.Imaging.ImageFormat]::Png)
    $shot.Dispose()
    if ((Get-Item $path).Length -gt 50MB) { throw "$path is larger than 50 MB" }
}

New-Item -ItemType Directory -Force -Path $OutputDir | Out-Null
$process = Start-App
Write-Host 'Waiting for the main window...'
for ($i = 0; $i -lt 60 -and $process.MainWindowHandle -eq [IntPtr]::Zero; $i++) { Start-Sleep -Milliseconds 500; $process.Refresh() }
$hwnd = $process.MainWindowHandle
if ($hwnd -eq [IntPtr]::Zero) { throw 'The app window did not appear.' }
Set-ClientSize $hwnd

$written = @()
foreach ($shot in $shots) {
    Write-Host ''
    Write-Host "[$($shot.Id)] theme: $($shot.Theme)"
    Write-Host "  $($shot.Steps)"
    if ($DelaySeconds -gt 0) { Start-Sleep -Seconds $DelaySeconds } else { Read-Host '  Set up the scene, then press Enter to capture' | Out-Null }
    [void][MddCapture]::SetForegroundWindow($hwnd)
    Set-ClientSize $hwnd
    $path = Join-Path $OutputDir "$($shot.Id).png"
    Save-Shot $hwnd $path
    $written += $path
    Write-Host "  saved $path"
}

Write-Host ''
Write-Host 'Checklist before uploading in Partner Center:'
Write-Host '  [ ] No personal data, real tokens or real URLs (use example.atlassian.net)'
Write-Host '  [ ] Display scaling 100 %, title bar visible, every PNG is 1920x1080 and under 50 MB'
Write-Host '  [ ] Captions from store/STORE_LISTING.md (Screenshot captions) pasted next to each image'
Write-Host "Captured $($written.Count) screenshot(s)."
