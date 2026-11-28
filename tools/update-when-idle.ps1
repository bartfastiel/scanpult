# Installs the current build as soon as Scanpult is idle (no scan, no open glass document, no OCR running).
#   .\tools\update-when-idle.ps1 [-TimeoutMinutes 60]
param([int]$TimeoutMinutes = 60)
$data = Join-Path $env:LOCALAPPDATA 'Scanpult'
$h = @{ 'X-Scanpult-Token' = (Get-Content "$data\control-token" -Raw).Trim() }
$deadline = (Get-Date).AddMinutes($TimeoutMinutes)
while ((Get-Date) -lt $deadline) {
    try {
        $s = Invoke-RestMethod http://localhost:47811/state -Headers $h -TimeoutSec 5
        $busy = $s.IsScanning -or $s.BookActive -or @($s.documents | Where-Object { $_.Status -in 'Scanning', 'Ocr' }).Count -gt 0
        if (-not $busy) { "idle at $(Get-Date -Format T), updating"; break }
    }
    catch { "not running, installing"; break }
    Start-Sleep 5
}
if ((Get-Date) -ge $deadline) { 'still busy, gave up'; exit 1 }
& (Join-Path $PSScriptRoot '..\publish.ps1') -Install 2>&1 | Select-Object -Last 4
