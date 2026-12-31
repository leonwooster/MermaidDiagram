<#
.SYNOPSIS
    Associates .md (and optionally .markdown) files with Mermaid Diagram App for the current user.

.DESCRIPTION
    Per-user registration (HKCU only, no admin rights needed) so that double-clicking a .md file
    in Explorer opens it in MermaidDiagramApp.exe. The script:

      * Creates the ProgId HKCU\Software\Classes\MermaidDiagram.Markdown
        (friendly name, icon, shell\open\command = "<exe>" "%1").
      * Sets HKCU\Software\Classes\.md (Default) = MermaidDiagram.Markdown, saving the previous
        value so unregister-md-association.ps1 can restore it.
      * Adds the ProgId to .md\OpenWithProgids and registers the app under
        HKCU\Software\Classes\Applications\MermaidDiagramApp.exe (SupportedTypes) and
        HKCU\Software\RegisteredApplications (Capabilities), so it shows up in
        "Open with" and Settings > Default apps.
      * Notifies Explorer of the change (SHChangeNotify).

    Windows 10/11 protect the user's chosen default app with a hash (the "UserChoice" key), so
    no script can silently change it. If another app is already the default for .md, the script
    explains the one-time "Open with > Choose another app > Always" step.

    Run unregister-md-association.ps1 to undo.

.PARAMETER ExePath
    Full path to MermaidDiagramApp.exe. If omitted, the script looks next to itself, in the
    parent folder, in the repository build output, and in common install locations.

.PARAMETER IncludeMarkdownExtension
    Also associate the .markdown extension.

.PARAMETER OpenDefaultAppsSettings
    Open Settings > Default apps afterwards if another app is currently the .md default.

.EXAMPLE
    powershell -ExecutionPolicy Bypass -File .\register-md-association.ps1
.EXAMPLE
    powershell -ExecutionPolicy Bypass -File .\register-md-association.ps1 -ExePath "D:\Tools\MermaidDiagram\MermaidDiagramApp.exe" -IncludeMarkdownExtension
.EXAMPLE
    powershell -ExecutionPolicy Bypass -File .\register-md-association.ps1 -WhatIf
#>
[CmdletBinding(SupportsShouldProcess = $true)]
param(
    [string]$ExePath,
    [switch]$IncludeMarkdownExtension,
    [switch]$OpenDefaultAppsSettings
)

$ErrorActionPreference = 'Stop'

$ExeName      = 'MermaidDiagramApp.exe'
$AppName      = 'Mermaid Diagram App'
$ProgId       = 'MermaidDiagram.Markdown'
$ClassesKey   = 'Software\Classes'
$AppKey       = 'Software\MermaidDiagramApp'
$StateKey     = "$AppKey\FileAssociation"
$CapsKey      = "$AppKey\Capabilities"
$AppsKey      = "$ClassesKey\Applications\$ExeName"

$extensions = @('.md')
if ($IncludeMarkdownExtension) { $extensions += '.markdown' }

# ---------------------------------------------------------------------------
# Helpers
# ---------------------------------------------------------------------------

function Get-RegistryValue {
    param([string]$SubKey, [string]$Name = '')
    $key = [Microsoft.Win32.Registry]::CurrentUser.OpenSubKey($SubKey)
    if ($null -eq $key) { return $null }
    try { return $key.GetValue($Name, $null, [Microsoft.Win32.RegistryValueOptions]::DoNotExpandEnvironmentNames) }
    finally { $key.Dispose() }
}

function Test-RegistryKey {
    param([string]$SubKey)
    $key = [Microsoft.Win32.Registry]::CurrentUser.OpenSubKey($SubKey)
    if ($null -eq $key) { return $false }
    $key.Dispose()
    return $true
}

function Set-RegistryValue {
    [CmdletBinding(SupportsShouldProcess = $true)]
    param(
        [string]$SubKey,
        [string]$Name = '',
        [object]$Value,
        [Microsoft.Win32.RegistryValueKind]$Kind = [Microsoft.Win32.RegistryValueKind]::String
    )
    $label = if ($Name) { $Name } else { '(Default)' }
    if ($PSCmdlet.ShouldProcess("HKCU\$SubKey", "Set $label = '$Value'")) {
        $key = [Microsoft.Win32.Registry]::CurrentUser.CreateSubKey($SubKey)
        try { $key.SetValue($Name, $Value, $Kind) } finally { $key.Dispose() }
    }
}

function Find-AppExecutable {
    $candidates = New-Object System.Collections.Generic.List[string]
    if ($PSScriptRoot) {
        # Portable folder (scripts copied next to the exe) or the repo's scripts\ folder.
        $candidates.Add((Join-Path $PSScriptRoot $ExeName))
        $candidates.Add((Join-Path (Split-Path -Parent $PSScriptRoot) $ExeName))

        # Repository build output (newest build wins).
        $binDir = Join-Path (Split-Path -Parent $PSScriptRoot) 'MermaidDiagramApp\bin'
        if (Test-Path -LiteralPath $binDir) {
            Get-ChildItem -LiteralPath $binDir -Filter $ExeName -Recurse -File -ErrorAction SilentlyContinue |
                Sort-Object LastWriteTime -Descending |
                ForEach-Object { $candidates.Add($_.FullName) }
        }
    }

    # Common portable / installer locations.
    $candidates.Add('D:\Tools\MermaidDiagram\' + $ExeName)
    if ($env:LOCALAPPDATA)  { $candidates.Add((Join-Path $env:LOCALAPPDATA "Programs\MermaidDiagramApp\$ExeName")) }
    if ($env:ProgramFiles)  { $candidates.Add((Join-Path $env:ProgramFiles "MermaidDiagramApp\$ExeName")) }

    foreach ($candidate in $candidates) {
        if ($candidate -and (Test-Path -LiteralPath $candidate -PathType Leaf)) {
            return (Resolve-Path -LiteralPath $candidate).ProviderPath
        }
    }
    return $null
}

function Invoke-AssocChangedNotify {
    if (-not ('MermaidDiagram.ShellNotify' -as [type])) {
        Add-Type -Namespace MermaidDiagram -Name ShellNotify -MemberDefinition @'
[System.Runtime.InteropServices.DllImport("shell32.dll")]
public static extern void SHChangeNotify(int wEventId, uint uFlags, System.IntPtr dwItem1, System.IntPtr dwItem2);
'@
    }
    # SHCNE_ASSOCCHANGED = 0x08000000, SHCNF_IDLIST = 0
    [MermaidDiagram.ShellNotify]::SHChangeNotify(0x08000000, 0, [IntPtr]::Zero, [IntPtr]::Zero)
}

function Get-UserChoiceProgId {
    param([string]$Extension)
    $base = "Software\Microsoft\Windows\CurrentVersion\Explorer\FileExts\$Extension"
    # Newer Windows 11 builds use UserChoiceLatest; older builds use UserChoice.
    foreach ($sub in @('UserChoiceLatest', 'UserChoiceLatest\ProgId', 'UserChoice')) {
        $value = Get-RegistryValue -SubKey "$base\$sub" -Name 'ProgId'
        if ($value) { return [string]$value }
    }
    return $null
}

function Test-IsOurProgId {
    param([string]$Value)
    return ($Value -eq $ProgId) -or ($Value -like "Applications\$ExeName")
}

# ---------------------------------------------------------------------------
# Resolve the executable
# ---------------------------------------------------------------------------

if ([string]::IsNullOrWhiteSpace($ExePath)) {
    $ExePath = Find-AppExecutable
    if (-not $ExePath) {
        Write-Error "Could not find $ExeName. Pass it explicitly, e.g. -ExePath 'D:\Tools\MermaidDiagram\$ExeName'."
        exit 1
    }
}
elseif (-not (Test-Path -LiteralPath $ExePath -PathType Leaf)) {
    Write-Error "ExePath '$ExePath' does not exist."
    exit 1
}
else {
    $ExePath = (Resolve-Path -LiteralPath $ExePath).ProviderPath
}

$openCommand = "`"$ExePath`" `"%1`""
$iconValue   = "`"$ExePath`",0"

Write-Host "Registering $($extensions -join ', ') for '$AppName' (current user)..." -ForegroundColor Cyan
Write-Host "  Executable: $ExePath"
if ($WhatIfPreference) { Write-Host "  (dry run: -WhatIf, nothing will be changed)" -ForegroundColor Yellow }

# ---------------------------------------------------------------------------
# ProgId
# ---------------------------------------------------------------------------

$progIdKey = "$ClassesKey\$ProgId"
Set-RegistryValue -SubKey $progIdKey -Value 'Markdown Document'
Set-RegistryValue -SubKey $progIdKey -Name 'FriendlyTypeName' -Value 'Markdown Document'
Set-RegistryValue -SubKey "$progIdKey\DefaultIcon" -Value $iconValue
Set-RegistryValue -SubKey "$progIdKey\shell" -Value 'open'
Set-RegistryValue -SubKey "$progIdKey\shell\open" -Name 'FriendlyAppName' -Value $AppName
Set-RegistryValue -SubKey "$progIdKey\shell\open\command" -Value $openCommand

# ---------------------------------------------------------------------------
# Extensions (.md / .markdown)
# ---------------------------------------------------------------------------

foreach ($ext in $extensions) {
    $extKey = "$ClassesKey\$ext"

    if (-not (Test-RegistryKey -SubKey $extKey)) {
        Set-RegistryValue -SubKey $StateKey -Name "CreatedExtensionKey$ext" -Value 1 -Kind DWord
    }

    $previous = Get-RegistryValue -SubKey $extKey
    if ($previous -and -not (Test-IsOurProgId $previous)) {
        # Only remember the first foreign default so re-running doesn't overwrite it.
        if ($null -eq (Get-RegistryValue -SubKey $StateKey -Name "PreviousDefault$ext")) {
            Set-RegistryValue -SubKey $StateKey -Name "PreviousDefault$ext" -Value ([string]$previous)
            Write-Host "  Saved previous $ext default: $previous"
        }
    }

    Set-RegistryValue -SubKey $extKey -Value $ProgId
    Set-RegistryValue -SubKey "$extKey\OpenWithProgids" -Name $ProgId -Value ([byte[]]@()) -Kind None
    Set-RegistryValue -SubKey $StateKey -Name "Registered$ext" -Value 1 -Kind DWord
}

# ---------------------------------------------------------------------------
# "Open with" list and Settings > Default apps
# ---------------------------------------------------------------------------

Set-RegistryValue -SubKey $AppsKey -Name 'FriendlyAppName' -Value $AppName
Set-RegistryValue -SubKey "$AppsKey\DefaultIcon" -Value $iconValue
Set-RegistryValue -SubKey "$AppsKey\shell\open\command" -Value $openCommand
foreach ($ext in $extensions) {
    Set-RegistryValue -SubKey "$AppsKey\SupportedTypes" -Name $ext -Value ''
}

Set-RegistryValue -SubKey $CapsKey -Name 'ApplicationName' -Value $AppName
Set-RegistryValue -SubKey $CapsKey -Name 'ApplicationDescription' -Value 'View and edit Markdown and Mermaid diagrams with live preview.'
Set-RegistryValue -SubKey $CapsKey -Name 'ApplicationIcon' -Value $iconValue
foreach ($ext in $extensions) {
    Set-RegistryValue -SubKey "$CapsKey\FileAssociations" -Name $ext -Value $ProgId
}
Set-RegistryValue -SubKey 'Software\RegisteredApplications' -Name 'MermaidDiagramApp' -Value $CapsKey
Set-RegistryValue -SubKey $StateKey -Name 'ExePath' -Value $ExePath

if ($PSCmdlet.ShouldProcess('Explorer', 'Refresh file associations (SHChangeNotify)')) {
    Invoke-AssocChangedNotify
}

Write-Host "  Registered ProgId '$ProgId' and 'Open with' entries." -ForegroundColor Green

# ---------------------------------------------------------------------------
# UserChoice (hash-protected default chosen by the user)
# ---------------------------------------------------------------------------

$needsUserAction = $false
foreach ($ext in $extensions) {
    $choice = Get-UserChoiceProgId -Extension $ext
    if ($choice -and -not (Test-IsOurProgId $choice)) {
        $needsUserAction = $true
        Write-Host ""
        Write-Host "NOTE: '$choice' is currently your chosen default app for $ext files." -ForegroundColor Yellow
        Write-Host "  Windows 10/11 protect this choice with a hash, so a script cannot change it."
    }
}

Write-Host ""
if ($needsUserAction) {
    Write-Host "One-time step to make $AppName the default:" -ForegroundColor Cyan
    Write-Host "  1. Right-click any .md file in Explorer > Open with > Choose another app."
    Write-Host "  2. Select '$AppName' (click 'More apps' if needed)."
    Write-Host "  3. Tick 'Always use this app to open .md files' (or click 'Always') and OK."
    Write-Host "  Or: Settings > Apps > Default apps > $AppName and pick it for .md."
    if ($OpenDefaultAppsSettings -and $PSCmdlet.ShouldProcess('ms-settings:defaultapps', 'Open Settings')) {
        Start-Process 'ms-settings:defaultapps'
    }
    elseif (-not $OpenDefaultAppsSettings) {
        Write-Host "  (Re-run with -OpenDefaultAppsSettings to open Default apps settings automatically.)"
    }
}
else {
    Write-Host "Done. Double-click any .md file to open it in $AppName." -ForegroundColor Green
    Write-Host "If Windows still asks which app to use, choose '$AppName' and 'Always'."
}
Write-Host "To undo: powershell -ExecutionPolicy Bypass -File .\unregister-md-association.ps1"
