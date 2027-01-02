<#
.SYNOPSIS
    Creates a throwaway local git repository with 3 commits of payments.mmd so the History bar and the visual diff
    have something to show in the Store screenshots. No remotes, nothing is pushed.

.EXAMPLE
    pwsh store\screenshots\scenes\make-history.ps1
    pwsh store\screenshots\scenes\make-history.ps1 -Target $env:TEMP\mdd-scenes
#>
[CmdletBinding()]
param(
    [string]$Target = (Join-Path ([System.IO.Path]::GetTempPath()) 'mdd-store-scenes')
)

$ErrorActionPreference = 'Stop'
Set-StrictMode -Version Latest

if (-not (Get-Command git -ErrorAction SilentlyContinue)) { throw 'git was not found on PATH (install Git for Windows).' }
if (Test-Path $Target) { Remove-Item -Recurse -Force $Target }
New-Item -ItemType Directory -Force -Path $Target | Out-Null
Copy-Item -Path (Join-Path $PSScriptRoot '*') -Destination $Target -Recurse -Exclude 'make-history.ps1'

function Invoke-Git { & git -C $Target -c user.name='Mermaid Diagram' -c user.email='screenshots@example.invalid' -c commit.gpgsign=false @args; if ($LASTEXITCODE -ne 0) { throw "git $args failed" } }

$payments = Join-Path $Target 'payments.mmd'
$final = Get-Content -Raw $payments

Invoke-Git init --quiet
# Commit 1: the first draft
Set-Content -Path $payments -NoNewline -Value "flowchart TD`n  %% @id checkout-flow`n  Cart[Cart total] --> Authorize[Authorize card]`n  Authorize --> Capture[Capture payment]`n  Capture --> Receipt[Send receipt]`n  Authorize --> Legacy[Legacy fraud API]`n"
Invoke-Git add -A
Invoke-Git commit --quiet -m 'Checkout flow: first draft'
# Commit 2: risk check replaces the legacy fraud API
Set-Content -Path $payments -NoNewline -Value "flowchart TD`n  %% @id checkout-flow`n  Cart[Cart total] --> Authorize[Authorize card]`n  Authorize --> Risk{Risk check}`n  Risk -->|pass| Capture[Capture payment]`n  Capture --> Receipt[Send receipt]`n"
Invoke-Git commit --quiet -am 'Add the risk check'
# Commit 3: manual review branch (the working copy)
Set-Content -Path $payments -NoNewline -Value $final
Invoke-Git commit --quiet -am 'Manual review for risky payments'

Write-Host "Created $Target with 3 commits. Open it in Mermaid Diagram (File > Open Folder) for shots 2 and 3."
