$ProgressPreference = 'SilentlyContinue'
$base = 'https://cdn.jsdelivr.net/npm/katex@0.16.9/dist/fonts/'
$dstDir = Join-Path $PSScriptRoot 'MermaidDiagramApp\Assets\katex-fonts'
New-Item -ItemType Directory -Force -Path $dstDir | Out-Null

$cssPath = Join-Path $PSScriptRoot 'MermaidDiagramApp\Assets\katex.min.css'
$css = Get-Content $cssPath -Raw
$matchList = [regex]::Matches($css, 'fonts/([A-Za-z0-9_\-]+\.(?:woff2|woff|ttf))')
$names = $matchList | ForEach-Object { $_.Groups[1].Value } | Sort-Object -Unique

$failed = @()
foreach ($name in $names) {
    $out = Join-Path $dstDir $name
    curl.exe -sSL --ssl-no-revoke -o $out "$base$name"
    if (-not (Test-Path $out) -or (Get-Item $out).Length -eq 0) {
        $failed += $name
    }
}

$all = Get-ChildItem $dstDir
Write-Output "Downloaded $($all.Count) font files."
$empty = $all | Where-Object { $_.Length -eq 0 }
if ($empty) { Write-Output "EMPTY FILES:"; $empty | ForEach-Object { Write-Output $_.Name } }
if ($failed.Count -gt 0) { Write-Output "FAILED:"; $failed | ForEach-Object { Write-Output $_ } }
Write-Output "Total bytes: $(($all | Measure-Object -Property Length -Sum).Sum)"
