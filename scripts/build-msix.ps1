<#
.SYNOPSIS
    Builds the Microsoft Store (MSIX) package of Mermaid Diagram: per-platform .msix, one .msixbundle and the
    .msixupload file for Partner Center (spec v1.9 §6.5). Optionally signs a sideload copy and runs WACK.

.DESCRIPTION
    Uses the single-project MSIX path of MermaidDiagramApp.csproj (EnableMsixTooling). The legacy
    MermaidDiagramPackager\ .wapproj is NOT used. Steps (fail fast):
      1. Preflight: Windows, MSBuild (vswhere), makeappx.exe / signtool.exe (Microsoft.Windows.SDK.BuildTools NuGet
         package or an installed Windows SDK), version consistency (csproj / manifest / .iss), Store asset sizes,
         no uncommitted Package.appxmanifest edits.
      2. Identity patch (temporary): -IdentityName/-Publisher/-PublisherDisplayName from Partner Center are written
         into Package.appxmanifest for the duration of the build and the committed file is restored in `finally`.
      3. msbuild per platform (StoreUpload mode, unsigned, framework-dependent Windows App SDK, no trimming).
      4. makeappx bundle -> .msixbundle; .msixupload = zip of the bundle + .appxsym symbol files.
      5. -Sideload: signs a COPY of the bundle with -CertificatePath for local install tests (never upload it).
      6. -RunWack: Windows App Certification Kit (appcert.exe, run elevated) -> wack-report.xml; fails on FAIL.
      7. Summary: paths, sizes, SHA-256, identity used.

.EXAMPLE
    # Dev build with the committed (sideload) identity
    .\scripts\build-msix.ps1

.EXAMPLE
    # Store build with the Partner Center identity (Product management > Product identity)
    .\scripts\build-msix.ps1 -IdentityName 12345Contoso.MermaidDiagram -Publisher "CN=XXXXXXXX-XXXX-XXXX-XXXX-XXXXXXXXXXXX" -PublisherDisplayName "Contoso"

.EXAMPLE
    # Sideload test build signed with a local dev certificate, then WACK (elevated prompt)
    .\scripts\build-msix.ps1 -Platforms x64 -Sideload -CertificatePath .\dev-cert.pfx -CertificatePassword (Read-Host -AsSecureString) -RunWack
#>
[CmdletBinding()]
param(
    [ValidateSet('Release', 'Debug')] [string]$Configuration = 'Release',
    [ValidateSet('x64', 'ARM64', 'x86')] [string[]]$Platforms = @('x64', 'ARM64'),
    [string]$IdentityName,            # from Partner Center; omit for a dev (sideload) build
    [string]$Publisher,               # e.g. CN=XXXXXXXX-XXXX-XXXX-XXXX-XXXXXXXXXXXX
    [string]$PublisherDisplayName,
    [string]$OutputDir,               # default: <repo>\artifacts\msix
    [switch]$Sideload,                # sign a copy with -CertificatePath for local install tests (never for the Store)
    [string]$CertificatePath,
    [securestring]$CertificatePassword,
    [switch]$RunWack,                 # runs appcert.exe (admin) and writes wack-report.xml
    [switch]$SelfContained            # R8 fallback: bundle the Windows App Runtime instead of the Store framework dependency
)

$ErrorActionPreference = 'Stop'
Set-StrictMode -Version Latest

$repoRoot = Split-Path -Parent $PSScriptRoot
$projectDir = Join-Path $repoRoot 'MermaidDiagramApp'
$project = Join-Path $projectDir 'MermaidDiagramApp.csproj'
$manifestPath = Join-Path $projectDir 'Package.appxmanifest'
$issPath = Join-Path $repoRoot 'installer\MermaidDiagramApp.iss'
if (-not $OutputDir) { $OutputDir = Join-Path $repoRoot 'artifacts\msix' }
$objDir = Join-Path $OutputDir 'obj'
$manifestBackup = Join-Path $objDir 'Package.appxmanifest.bak'

function Write-Step([string]$text) { Write-Host "==> $text" -ForegroundColor Cyan }

# ------------------------------------------------------------------ 1. Preflight

function Assert-Windows {
    if ($env:OS -ne 'Windows_NT') { throw 'build-msix.ps1 runs on Windows only (MSBuild + Windows SDK packaging tools).' }
}

function Find-MSBuild {
    $vswhere = Join-Path ${env:ProgramFiles(x86)} 'Microsoft Visual Studio\Installer\vswhere.exe'
    if (Test-Path $vswhere) {
        $found = & $vswhere -latest -prerelease -requires Microsoft.Component.MSBuild -find 'MSBuild\**\Bin\MSBuild.exe' | Select-Object -First 1
        if ($found -and (Test-Path $found)) { return $found }
    }
    $onPath = Get-Command msbuild.exe -ErrorAction SilentlyContinue
    if ($onPath) { return $onPath.Source }
    throw 'MSBuild not found. Install Visual Studio 2022 (or Build Tools) with the ".NET desktop development" and "Windows application development" workloads.'
}

function Get-HostToolArch {
    if ($env:PROCESSOR_ARCHITECTURE -eq 'ARM64') { return 'arm64' }
    return 'x64'
}

# Finds makeappx.exe / signtool.exe: 1) the Microsoft.Windows.SDK.BuildTools NuGet package the app already references
# (%NUGET_PACKAGES% or %USERPROFILE%\.nuget\packages\microsoft.windows.sdk.buildtools\<ver>\bin\<sdk>\<arch>\),
# preferring the csproj's version, then the newest; 2) an installed Windows 10/11 SDK (Windows Kits\10\bin\<sdk>\<arch>\);
# 3) PATH.
function Find-SdkTool([string]$exe) {
    $arch = Get-HostToolArch
    $archs = @($arch, 'x64', 'x86') | Select-Object -Unique
    $candidates = New-Object System.Collections.Generic.List[string]

    $nugetRoots = @()
    if ($env:NUGET_PACKAGES) { $nugetRoots += $env:NUGET_PACKAGES }
    $nugetRoots += (Join-Path $env:USERPROFILE '.nuget\packages')
    $preferred = $null
    $csprojText = Get-Content -Raw $project
    if ($csprojText -match '<PackageReference Include="Microsoft\.Windows\.SDK\.BuildTools" Version="([^"]+)"') { $preferred = $Matches[1] }

    foreach ($root in $nugetRoots) {
        $pkg = Join-Path $root 'microsoft.windows.sdk.buildtools'
        if (-not (Test-Path $pkg)) { continue }
        $versions = Get-ChildItem $pkg -Directory | Sort-Object { try { [version]($_.Name -replace '-.*$', '') } catch { [version]'0.0' } } -Descending
        if ($preferred) { $versions = @($versions | Where-Object Name -eq $preferred) + @($versions | Where-Object Name -ne $preferred) }
        foreach ($v in $versions) {
            $binRoot = Join-Path $v.FullName 'bin'
            if (-not (Test-Path $binRoot)) { continue }
            foreach ($sdk in (Get-ChildItem $binRoot -Directory | Sort-Object Name -Descending)) {
                foreach ($a in $archs) { $candidates.Add((Join-Path $sdk.FullName "$a\$exe")) }
            }
        }
    }

    $kits = Join-Path ${env:ProgramFiles(x86)} 'Windows Kits\10\bin'
    if (Test-Path $kits) {
        foreach ($sdk in (Get-ChildItem $kits -Directory | Where-Object Name -like '10.*' | Sort-Object { [version]$_.Name } -Descending)) {
            foreach ($a in $archs) { $candidates.Add((Join-Path $sdk.FullName "$a\$exe")) }
        }
        foreach ($a in $archs) { $candidates.Add((Join-Path $kits "$a\$exe")) }
    }

    foreach ($c in $candidates) { if (Test-Path $c) { return $c } }
    $onPath = Get-Command $exe -ErrorAction SilentlyContinue
    if ($onPath) { return $onPath.Source }
    throw "$exe not found. Run 'dotnet restore MermaidDiagramApp\MermaidDiagramApp.csproj' (restores Microsoft.Windows.SDK.BuildTools) or install the Windows SDK."
}

function Get-Versions {
    [xml]$csproj = Get-Content -Raw $project
    $projectVersion = ($csproj.Project.PropertyGroup | ForEach-Object { $_.Version } | Where-Object { $_ } | Select-Object -First 1)
    [xml]$manifest = Get-Content -Raw $manifestPath
    $manifestVersion = $manifest.Package.Identity.Version
    $issVersion = $null
    if ((Get-Content -Raw $issPath) -match '(?m)^#define\s+MyAppVersion\s+"([^"]+)"') { $issVersion = $Matches[1] }
    [pscustomobject]@{ Project = "$projectVersion"; Manifest = "$manifestVersion"; Installer = "$issVersion" }
}

# Same rule as VersionConsistencyTests: csproj <Version> == .iss MyAppVersion == manifest Identity Version (Major.Minor.Build, revision 0).
function Assert-VersionConsistency {
    $v = Get-Versions
    if (-not $v.Project -or -not $v.Manifest -or -not $v.Installer) { throw "Version not found (csproj '$($v.Project)', manifest '$($v.Manifest)', .iss '$($v.Installer)')." }
    $m = [version]$v.Manifest
    if ($v.Project -ne $v.Installer -or "$($m.Major).$($m.Minor).$($m.Build)" -ne $v.Project -or $m.Revision -ne 0) {
        throw "Version mismatch: csproj $($v.Project), Package.appxmanifest $($v.Manifest), installer $($v.Installer). Bump every sync point (docs\MICROSOFT-STORE-SUBMISSION.md, Updating)."
    }
    return $v
}

function Get-PngSize([string]$path) {
    $bytes = [System.IO.File]::ReadAllBytes($path)
    if ($bytes.Length -lt 24 -or $bytes[0] -ne 0x89 -or $bytes[1] -ne 0x50 -or $bytes[12] -ne 0x49 -or $bytes[13] -ne 0x48) { return $null }
    $w = ([int]$bytes[16] -shl 24) -bor ([int]$bytes[17] -shl 16) -bor ([int]$bytes[18] -shl 8) -bor [int]$bytes[19]
    $h = ([int]$bytes[20] -shl 24) -bor ([int]$bytes[21] -shl 16) -bor ([int]$bytes[22] -shl 8) -bor [int]$bytes[23]
    return @($w, $h)
}

# PowerShell fallback of `node scripts/generate-store-assets.mjs --check` (same table, spec §6.4).
function Test-StoreAssetSizes {
    $assets = Join-Path $projectDir 'Assets'
    $expected = [ordered]@{}
    foreach ($s in 100, 125, 150, 200, 400) {
        $r = { param($n) [int][math]::Round($n * $s / 100, [MidpointRounding]::AwayFromZero) }
        $expected["StoreLogo.scale-$s.png"] = @((& $r 50), (& $r 50))
        $expected["Square44x44Logo.scale-$s.png"] = @((& $r 44), (& $r 44))
        $expected["SmallTile.scale-$s.png"] = @((& $r 71), (& $r 71))
        $expected["Square150x150Logo.scale-$s.png"] = @((& $r 150), (& $r 150))
        $expected["Wide310x150Logo.scale-$s.png"] = @((& $r 310), (& $r 150))
        $expected["LargeTile.scale-$s.png"] = @((& $r 310), (& $r 310))
        $expected["SplashScreen.scale-$s.png"] = @((& $r 620), (& $r 300))
    }
    foreach ($t in 16, 24, 32, 48, 256) {
        foreach ($suffix in '', '_altform-unplated', '_altform-lightunplated') { $expected["Square44x44Logo.targetsize-$t$suffix.png"] = @($t, $t) }
    }
    foreach ($name in 'MermaidFile', 'MarkdownFile', 'DrawioFile') {
        foreach ($t in 16, 32, 48, 256) { $expected["FileIcons\$name.targetsize-$t.png"] = @($t, $t) }
    }
    $problems = @()
    foreach ($entry in $expected.GetEnumerator()) {
        $file = Join-Path $assets $entry.Key
        if (-not (Test-Path $file)) { $problems += "missing: Assets\$($entry.Key)"; continue }
        $size = Get-PngSize $file
        if (-not $size -or $size[0] -ne $entry.Value[0] -or $size[1] -ne $entry.Value[1]) { $problems += "wrong size: Assets\$($entry.Key)" }
    }
    foreach ($obsolete in 'StoreLogo.png', 'LockScreenLogo.scale-200.png') {
        if (Test-Path (Join-Path $assets $obsolete)) { $problems += "obsolete file present: Assets\$obsolete (duplicate PRI candidate)" }
    }
    if ($problems) { throw "Store assets are not valid:`n  $($problems -join "`n  ")`nRun: node scripts\generate-store-assets.mjs" }
}

function Assert-StoreAssets {
    $node = Get-Command node -ErrorAction SilentlyContinue
    if ($node) {
        & $node.Source (Join-Path $PSScriptRoot 'generate-store-assets.mjs') --check
        if ($LASTEXITCODE -ne 0) { throw 'Store assets check failed (node scripts\generate-store-assets.mjs --check).' }
    }
    else {
        Test-StoreAssetSizes
        Write-Host 'Store assets OK (PowerShell PNG header check)'
    }
}

# v2.0 (spec §7.6): the package layout must carry every bundled plugin: bundled-plugins\*\plugin.json count = 3
# (drawio-interop, plantuml-interop, cloud-icons). The csproj <Content Include="bundled-plugins\**"> copies them.
$ExpectedBundledPluginCount = 3
function Assert-BundledPlugins([string]$msixPath) {
    Add-Type -AssemblyName System.IO.Compression.FileSystem
    $zip = [System.IO.Compression.ZipFile]::OpenRead($msixPath)
    try {
        $manifests = @($zip.Entries | Where-Object { $_.FullName -match '^bundled-plugins[/\\][^/\\]+[/\\]plugin\.json$' })
    }
    finally { $zip.Dispose() }
    if ($manifests.Count -ne $ExpectedBundledPluginCount) {
        throw "Expected $ExpectedBundledPluginCount bundled-plugins\*\plugin.json in $msixPath, found $($manifests.Count): $(($manifests | ForEach-Object { $_.FullName }) -join ', ')"
    }
    Write-Host "  bundled plugins: $($manifests.Count) (bundled-plugins\*\plugin.json)"
}

function Assert-ManifestCommitted {
    $git = Get-Command git -ErrorAction SilentlyContinue
    if (-not $git) { Write-Warning 'git not found: skipping the uncommitted Package.appxmanifest check.'; return }
    & $git.Source -C $repoRoot rev-parse --is-inside-work-tree *> $null
    if ($LASTEXITCODE -ne 0) { Write-Warning 'Not a git checkout: skipping the uncommitted Package.appxmanifest check.'; return }
    & $git.Source -C $repoRoot diff --quiet -- MermaidDiagramApp/Package.appxmanifest
    if ($LASTEXITCODE -ne 0) {
        throw 'Package.appxmanifest has uncommitted changes. Commit or revert them first: the Store identity is patched temporarily and the committed file is restored afterwards.'
    }
}

# ------------------------------------------------------------------ 2. Identity patch (temporary)

function Set-ManifestIdentity {
    param([string]$Name, [string]$Pub, [string]$PubDisplayName)
    New-Item -ItemType Directory -Force -Path $objDir | Out-Null
    Copy-Item -LiteralPath $manifestPath -Destination $manifestBackup -Force

    $xml = New-Object System.Xml.XmlDocument
    $xml.PreserveWhitespace = $true
    $xml.Load($manifestPath)
    $ns = New-Object System.Xml.XmlNamespaceManager($xml.NameTable)
    $ns.AddNamespace('m', 'http://schemas.microsoft.com/appx/manifest/foundation/windows10')
    $identity = $xml.SelectSingleNode('/m:Package/m:Identity', $ns)
    if ($Name) { $identity.SetAttribute('Name', $Name) }
    if ($Pub) { $identity.SetAttribute('Publisher', $Pub) }
    if ($PubDisplayName) { $xml.SelectSingleNode('/m:Package/m:Properties/m:PublisherDisplayName', $ns).InnerText = $PubDisplayName }
    $settings = New-Object System.Xml.XmlWriterSettings
    $settings.Encoding = New-Object System.Text.UTF8Encoding($false)
    $writer = [System.Xml.XmlWriter]::Create($manifestPath, $settings)
    try { $xml.Save($writer) } finally { $writer.Dispose() }
}

function Restore-Manifest {
    if (Test-Path $manifestBackup) {
        Copy-Item -LiteralPath $manifestBackup -Destination $manifestPath -Force
        Remove-Item -LiteralPath $manifestBackup -Force
        Write-Host 'Package.appxmanifest restored to the committed identity.'
    }
}

# ------------------------------------------------------------------ main

Assert-Windows
if ($Sideload -and -not $CertificatePath) { throw '-Sideload requires -CertificatePath (a .pfx used only for local install tests).' }
if (($IdentityName -or $Publisher) -and -not ($IdentityName -and $Publisher)) { throw '-IdentityName and -Publisher must be given together (Partner Center > Product identity).' }

Write-Step 'Preflight'
$msbuild = Find-MSBuild
$makeappx = Find-SdkTool 'makeappx.exe'
$signtool = if ($Sideload) { Find-SdkTool 'signtool.exe' } else { $null }
$versions = Assert-VersionConsistency
Assert-StoreAssets
Assert-ManifestCommitted
Write-Host "MSBuild:  $msbuild"
Write-Host "MakeAppx: $makeappx"
if ($signtool) { Write-Host "SignTool: $signtool" }
Write-Host "Version:  $($versions.Manifest)"

New-Item -ItemType Directory -Force -Path $OutputDir, $objDir | Out-Null
$staging = Join-Path $objDir 'bundle-staging'
if (Test-Path $staging) { Remove-Item -Recurse -Force $staging }
New-Item -ItemType Directory -Force -Path $staging | Out-Null

$patched = $false
try {
    if ($IdentityName -or $PublisherDisplayName) {
        Write-Step 'Applying the Partner Center identity (temporary)'
        $patched = $true   # set first: Restore-Manifest only acts when the backup exists
        Set-ManifestIdentity -Name $IdentityName -Pub $Publisher -PubDisplayName $PublisherDisplayName
    }
    [xml]$effective = Get-Content -Raw $manifestPath
    $identityUsed = "$($effective.Package.Identity.Name) / $($effective.Package.Identity.Publisher) / $($effective.Package.Properties.PublisherDisplayName)"

    # -------------------------------------------------------------- 3. Build per platform
    $symbols = @()
    foreach ($p in $Platforms) {
        Write-Step "Building $p ($Configuration)"
        $platformDir = Join-Path $OutputDir $p
        if (Test-Path $platformDir) { Remove-Item -Recurse -Force $platformDir }
        $selfContained = if ($SelfContained) { 'true' } else { 'false' }
        & $msbuild $project /restore /t:Build /m /nologo /v:minimal `
            /p:Configuration=$Configuration /p:Platform=$p `
            /p:GenerateAppxPackageOnBuild=true /p:UapAppxPackageBuildMode=StoreUpload /p:AppxBundle=Never `
            "/p:AppxPackageDir=$platformDir\" /p:GenerateAppInstallerFile=false /p:AppxPackageSigningEnabled=false `
            /p:WindowsAppSDKSelfContained=$selfContained /p:PublishTrimmed=false /p:AppxSymbolPackageEnabled=true
        if ($LASTEXITCODE -ne 0) { throw "msbuild failed for $p (exit code $LASTEXITCODE)." }

        $msix = Get-ChildItem $platformDir -Recurse -Filter '*.msix' |
            Where-Object { $_.Name -like "*_$p.msix" -and $_.FullName -notmatch '\\Dependencies\\' } | Select-Object -First 1
        if (-not $msix) { throw "No .msix produced for $p under $platformDir." }
        Assert-BundledPlugins $msix.FullName
        Copy-Item $msix.FullName -Destination $staging
        $symbols += Get-ChildItem $platformDir -Recurse -Include '*.appxsym', '*.msixsym' | Where-Object { $_.FullName -notmatch '\\Dependencies\\' }
        Write-Host "  $($msix.FullName)"
    }

    # -------------------------------------------------------------- 4. Bundle + upload file
    Write-Step 'Bundling'
    $platTag = ($Platforms | ForEach-Object { $_.ToLowerInvariant() }) -join '_'
    $baseName = "MermaidDiagramApp_$($versions.Manifest)_$platTag"
    $bundle = Join-Path $OutputDir "$baseName.msixbundle"
    & $makeappx bundle /d $staging /p $bundle /bv $versions.Manifest /o
    if ($LASTEXITCODE -ne 0) { throw "makeappx bundle failed (exit code $LASTEXITCODE)." }

    $upload = Join-Path $OutputDir "$baseName.msixupload"
    $zip = Join-Path $objDir "$baseName.zip"
    if (Test-Path $zip) { Remove-Item -Force $zip }
    if (Test-Path $upload) { Remove-Item -Force $upload }
    $uploadItems = @($bundle) + @($symbols | ForEach-Object { $_.FullName })
    Compress-Archive -Path $uploadItems -DestinationPath $zip -CompressionLevel Optimal
    Move-Item $zip $upload

    # -------------------------------------------------------------- 5. Sideload copy (optional)
    $sideloadBundle = $null
    if ($Sideload) {
        Write-Step 'Signing a sideload copy'
        $sideloadBundle = Join-Path $OutputDir "$baseName.sideload.msixbundle"
        Copy-Item $bundle $sideloadBundle -Force
        $signArgs = @('sign', '/fd', 'SHA256', '/f', $CertificatePath)
        if ($CertificatePassword) {
            $plain = [System.Net.NetworkCredential]::new('', $CertificatePassword).Password
            $signArgs += @('/p', $plain)
        }
        & $signtool @signArgs $sideloadBundle
        $signExit = $LASTEXITCODE
        $plain = $null; $signArgs = $null
        if ($signExit -ne 0) { throw "signtool failed (exit code $signExit)." }
        Write-Host "Install for testing:  Add-AppxPackage -Path `"$sideloadBundle`""
    }

    # -------------------------------------------------------------- 6. WACK (optional)
    if ($RunWack) {
        Write-Step 'Windows App Certification Kit'
        $appcert = Join-Path ${env:ProgramFiles(x86)} 'Windows Kits\10\App Certification Kit\appcert.exe'
        if (-not (Test-Path $appcert)) { throw "appcert.exe not found at $appcert (install the Windows SDK 'App Certification Kit' feature)." }
        $target = if ($sideloadBundle) { $sideloadBundle } else { $bundle }
        $report = Join-Path $OutputDir 'wack-report.xml'
        if (Test-Path $report) { Remove-Item -Force $report }
        & $appcert reset
        & $appcert test -appxpackagepath $target -reportoutputpath $report
        if (-not (Test-Path $report)) { throw 'WACK did not write a report (run this script from an elevated PowerShell).' }
        [xml]$wack = Get-Content -Raw $report
        $overall = $wack.REPORT.OVERALL_RESULT
        Write-Host "WACK OVERALL_RESULT: $overall  ($report)"
        if ($overall -eq 'FAIL') { throw 'WACK reported FAIL. See wack-report.xml and docs\MICROSOFT-STORE-SUBMISSION.md (WACK checklist).' }
    }

    # -------------------------------------------------------------- 7. Summary
    Write-Step 'Summary'
    foreach ($f in @($bundle, $upload, $sideloadBundle) | Where-Object { $_ }) {
        $item = Get-Item $f
        Write-Host ("  {0}  {1:N1} MB" -f $item.FullName, ($item.Length / 1MB))
    }
    Write-Host "  SHA-256 ($([IO.Path]::GetFileName($upload))): $((Get-FileHash -Algorithm SHA256 $upload).Hash)"
    Write-Host "  Identity: $identityUsed"
    Write-Host '  Upload the .msixupload in Partner Center. It is intentionally unsigned: the Store signs it. Never upload the sideload copy.'
}
finally {
    if ($patched) { Restore-Manifest }
}
