<#
.SYNOPSIS
    Removes the per-user .md / .markdown association created by register-md-association.ps1.

.DESCRIPTION
    Removes only what register-md-association.ps1 added under HKCU:
      * the MermaidDiagram.Markdown ProgId,
      * our entry in .md\OpenWithProgids (and .markdown),
      * the Applications\MermaidDiagramApp.exe "Open with" values,
      * the Capabilities / RegisteredApplications entry,
    and restores the previous .md default ProgId if one was saved. Values belonging to other
    apps are left untouched.

    If you had chosen Mermaid Diagram App as the default via "Open with > Always", Windows will
    simply ask again which app to use the next time you open a .md file.

.EXAMPLE
    powershell -ExecutionPolicy Bypass -File .\unregister-md-association.ps1
.EXAMPLE
    powershell -ExecutionPolicy Bypass -File .\unregister-md-association.ps1 -WhatIf
#>
[CmdletBinding(SupportsShouldProcess = $true)]
param()

$ErrorActionPreference = 'Stop'

$ExeName    = 'MermaidDiagramApp.exe'
$ProgId     = 'MermaidDiagram.Markdown'
$ClassesKey = 'Software\Classes'
$AppKey     = 'Software\MermaidDiagramApp'
$StateKey   = "$AppKey\FileAssociation"
$CapsKey    = "$AppKey\Capabilities"
$AppsKey    = "$ClassesKey\Applications\$ExeName"
$extensions = @('.md', '.markdown')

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

function Test-RegistryValue {
    param([string]$SubKey, [string]$Name = '')
    $key = [Microsoft.Win32.Registry]::CurrentUser.OpenSubKey($SubKey)
    if ($null -eq $key) { return $false }
    try { return ($key.GetValueNames() -contains $Name) }
    finally { $key.Dispose() }
}

function Set-RegistryValue {
    [CmdletBinding(SupportsShouldProcess = $true)]
    param([string]$SubKey, [string]$Name = '', [string]$Value)
    $label = if ($Name) { $Name } else { '(Default)' }
    if ($PSCmdlet.ShouldProcess("HKCU\$SubKey", "Set $label = '$Value'")) {
        $key = [Microsoft.Win32.Registry]::CurrentUser.CreateSubKey($SubKey)
        try { $key.SetValue($Name, $Value) } finally { $key.Dispose() }
    }
}

function Remove-RegistryValue {
    [CmdletBinding(SupportsShouldProcess = $true)]
    param([string]$SubKey, [string]$Name = '')
    if (-not (Test-RegistryValue -SubKey $SubKey -Name $Name)) { return }
    $label = if ($Name) { $Name } else { '(Default)' }
    if ($PSCmdlet.ShouldProcess("HKCU\$SubKey", "Remove value $label")) {
        $key = [Microsoft.Win32.Registry]::CurrentUser.OpenSubKey($SubKey, $true)
        try { $key.DeleteValue($Name, $false) } finally { $key.Dispose() }
    }
}

function Remove-RegistryKeyTree {
    [CmdletBinding(SupportsShouldProcess = $true)]
    param([string]$SubKey)
    $key = [Microsoft.Win32.Registry]::CurrentUser.OpenSubKey($SubKey)
    if ($null -eq $key) { return }
    $key.Dispose()
    if ($PSCmdlet.ShouldProcess("HKCU\$SubKey", 'Remove key')) {
        [Microsoft.Win32.Registry]::CurrentUser.DeleteSubKeyTree($SubKey, $false)
    }
}

# Deletes $SubKey and then its parents up to (not including) $StopAt, as long as each is empty.
function Remove-EmptyRegistryKeys {
    [CmdletBinding(SupportsShouldProcess = $true)]
    param([string]$SubKey, [string]$StopAt)
    $current = $SubKey
    while ($current -and $current -ne $StopAt -and $current.Length -gt $StopAt.Length) {
        $key = [Microsoft.Win32.Registry]::CurrentUser.OpenSubKey($current)
        if ($null -eq $key) {
            $current = Split-Path -Parent $current
            continue
        }
        $isEmpty = ($key.SubKeyCount -eq 0) -and ($key.ValueCount -eq 0)
        $key.Dispose()
        if (-not $isEmpty) { break }
        if ($PSCmdlet.ShouldProcess("HKCU\$current", 'Remove empty key')) {
            [Microsoft.Win32.Registry]::CurrentUser.DeleteSubKey($current, $false)
        }
        $current = Split-Path -Parent $current
    }
}

function Invoke-AssocChangedNotify {
    if (-not ('MermaidDiagram.ShellNotify' -as [type])) {
        Add-Type -Namespace MermaidDiagram -Name ShellNotify -MemberDefinition @'
[System.Runtime.InteropServices.DllImport("shell32.dll")]
public static extern void SHChangeNotify(int wEventId, uint uFlags, System.IntPtr dwItem1, System.IntPtr dwItem2);
'@
    }
    [MermaidDiagram.ShellNotify]::SHChangeNotify(0x08000000, 0, [IntPtr]::Zero, [IntPtr]::Zero)
}

Write-Host "Removing Mermaid Diagram App file associations (current user)..." -ForegroundColor Cyan
if ($WhatIfPreference) { Write-Host "  (dry run: -WhatIf, nothing will be changed)" -ForegroundColor Yellow }

# ---------------------------------------------------------------------------
# Extensions: restore previous default, remove our OpenWithProgids entry
# ---------------------------------------------------------------------------

foreach ($ext in $extensions) {
    $extKey = "$ClassesKey\$ext"

    Remove-RegistryValue -SubKey "$extKey\OpenWithProgids" -Name $ProgId
    Remove-EmptyRegistryKeys -SubKey "$extKey\OpenWithProgids" -StopAt $extKey

    $current = Get-RegistryValue -SubKey $extKey
    if ($current -eq $ProgId) {
        $previous = Get-RegistryValue -SubKey $StateKey -Name "PreviousDefault$ext"
        if ($previous) {
            Set-RegistryValue -SubKey $extKey -Value ([string]$previous)
            Write-Host "  Restored previous $ext default: $previous" -ForegroundColor Green
        }
        else {
            Remove-RegistryValue -SubKey $extKey
            Write-Host "  Removed $ext default (there was no previous default to restore)."
        }
    }
    elseif ($current) {
        Write-Host "  $ext default is '$current' (not ours) - left unchanged."
    }

    # Only delete the extension key if we created it and nothing else has been added since.
    if (Get-RegistryValue -SubKey $StateKey -Name "CreatedExtensionKey$ext") {
        Remove-EmptyRegistryKeys -SubKey $extKey -StopAt $ClassesKey
    }
}

# ---------------------------------------------------------------------------
# ProgId, "Open with" registration and capabilities
# ---------------------------------------------------------------------------

Remove-RegistryKeyTree -SubKey "$ClassesKey\$ProgId"

foreach ($ext in $extensions) {
    Remove-RegistryValue -SubKey "$AppsKey\SupportedTypes" -Name $ext
}
Remove-EmptyRegistryKeys -SubKey "$AppsKey\SupportedTypes" -StopAt $AppsKey
Remove-RegistryValue -SubKey "$AppsKey\shell\open\command"
Remove-EmptyRegistryKeys -SubKey "$AppsKey\shell\open\command" -StopAt $AppsKey
Remove-RegistryValue -SubKey "$AppsKey\DefaultIcon"
Remove-EmptyRegistryKeys -SubKey "$AppsKey\DefaultIcon" -StopAt $AppsKey
Remove-RegistryValue -SubKey $AppsKey -Name 'FriendlyAppName'
Remove-EmptyRegistryKeys -SubKey $AppsKey -StopAt "$ClassesKey\Applications"

Remove-RegistryValue -SubKey 'Software\RegisteredApplications' -Name 'MermaidDiagramApp'
Remove-RegistryKeyTree -SubKey $CapsKey
Remove-RegistryKeyTree -SubKey $StateKey
Remove-EmptyRegistryKeys -SubKey $AppKey -StopAt 'Software'

if ($PSCmdlet.ShouldProcess('Explorer', 'Refresh file associations (SHChangeNotify)')) {
    Invoke-AssocChangedNotify
}

Write-Host ""
Write-Host "Done. Mermaid Diagram App is no longer registered for .md files." -ForegroundColor Green
Write-Host "If it was your chosen default, Windows will ask which app to use next time."
