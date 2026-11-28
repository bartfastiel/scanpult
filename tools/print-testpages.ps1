# Prints the synthetic test pages (testpages\page_*.png) as one job: duplex long edge, monochrome, A4.
# Sheet 1 = pages 1+2, sheet 2 = page 3 (upside down) with an empty back. Job-only settings; queue defaults stay.
#   .\tools\print-testpages.ps1 [-Printer <name>] [-Simplex]
param(
    [string[]]$Pages = @(1..3 | ForEach-Object { Join-Path $PSScriptRoot "..\testpages\page_$_.png" }),
    [string]$Printer = (Get-CimInstance Win32_Printer | Where-Object Default | Select-Object -First 1).Name,
    [switch]$Simplex
)
Add-Type -AssemblyName System.Drawing
$doc = New-Object System.Drawing.Printing.PrintDocument
$doc.DocumentName = 'Scanpult OCR-Test'
$doc.PrinterSettings.PrinterName = $Printer
if (-not $doc.PrinterSettings.IsValid) { throw "printer not found: $Printer" }
$doc.PrinterSettings.Duplex = if ($Simplex) { 'Simplex' } else { 'Vertical' }
$doc.DefaultPageSettings.Color = $false
$a4 = $doc.PrinterSettings.PaperSizes | Where-Object { $_.Kind -eq 'A4' } | Select-Object -First 1
if ($a4) { $doc.DefaultPageSettings.PaperSize = $a4 }
$doc.OriginAtMargins = $false
"CanDuplex=$($doc.PrinterSettings.CanDuplex) Duplex=$($doc.PrinterSettings.Duplex) Color=$($doc.DefaultPageSettings.Color) Paper=$($doc.DefaultPageSettings.PaperSize.PaperName)"
$script:i = 0
$doc.add_PrintPage({
    param($s, $e)
    $img = [System.Drawing.Image]::FromFile($Pages[$script:i])
    try {
        # full A4 page in 1/100 inch, ignoring hard margins (content has 25 mm margins anyway)
        $hm = $e.PageSettings.HardMarginX; $vm = $e.PageSettings.HardMarginY
        $e.Graphics.DrawImage($img, [single](-$hm), [single](-$vm), [single]826.8, [single]1169.3)
    } finally { $img.Dispose() }
    $script:i++
    $e.HasMorePages = $script:i -lt $Pages.Count
})
$doc.Print()
"sent $($Pages.Count) pages"
