# Downloads the web viewer files of a release tag, which .github/workflows/web-viewer.yml builds when
# the tag is pushed, checks them, and writes their paths to the pipeline.
#
#   ./scripts/get_web_viewer.ps1 -Tag v4.5.0 -Commit <sha of the tag> -Destination publish/web-viewer
#
# Only a run of that workflow for exactly this tag and commit counts. While it runs, this waits.

param(
    [Parameter(Mandatory = $true)][string]$Tag,
    [Parameter(Mandatory = $true)][string]$Commit,
    [Parameter(Mandatory = $true)][string]$Destination,
    [string]$Repository = "ramanacr/pdf-viewer",
    [int]$TimeoutMinutes = 40
)

$ErrorActionPreference = "Stop"
if ($Tag -notmatch '^v(\d+\.\d+\.\d+)$') { throw "$Tag is not an app release tag (v1.2.3)." }
$version = $Matches[1]
$deadline = (Get-Date).AddMinutes($TimeoutMinutes)

while ($true) {
    $json = gh run list --repo $Repository --workflow web-viewer.yml --branch $Tag --commit $Commit --limit 20 --json databaseId,status,conclusion,event
    if ($LASTEXITCODE -ne 0) { throw "The runs of web-viewer.yml could not be read." }
    $runs = @($json | ConvertFrom-Json | Where-Object { $_.event -in @("push", "workflow_dispatch") })
    $done = $runs | Where-Object { $_.status -eq "completed" -and $_.conclusion -eq "success" } | Select-Object -First 1
    if ($done) { break }
    if (-not ($runs | Where-Object { $_.status -ne "completed" })) {
        throw "No successful run of web-viewer.yml for $Tag ($Commit). Start it: gh workflow run web-viewer.yml --repo $Repository --ref $Tag"
    }
    if ((Get-Date) -gt $deadline) { throw "The web viewer build of $Tag did not finish in $TimeoutMinutes minutes." }
    Write-Host ">> Waiting for the web viewer build of $Tag..."
    Start-Sleep -Seconds 30
}

if (Test-Path $Destination) { Remove-Item -Recurse -Force $Destination }
New-Item -ItemType Directory -Path $Destination -Force | Out-Null
gh run download $done.databaseId --repo $Repository --name web-viewer --dir $Destination | Out-Null
if ($LASTEXITCODE -ne 0) { throw "The web viewer files of run $($done.databaseId) could not be downloaded." }

$sums = Join-Path $Destination "pdfviewer-web-$version.sha256"
if (-not (Test-Path $sums)) { throw "The download has no $(Split-Path $sums -Leaf)." }
$files = @("pdfviewer-web-$version.zip", "pdfviewer-fonts-$version.zip")
foreach ($name in $files) {
    $path = Join-Path $Destination $name
    if (-not (Test-Path $path)) { throw "The download has no $name." }
    $line = Get-Content $sums | Where-Object { $_ -match "^([0-9a-f]{64})\s+\*?$([regex]::Escape($name))$" } | Select-Object -First 1
    if (-not $line -or $line.Substring(0, 64) -ne (Get-FileHash $path -Algorithm SHA256).Hash) { throw "$name does not match its SHA-256." }
}
($files | ForEach-Object { Join-Path $Destination $_ }) + $sums
