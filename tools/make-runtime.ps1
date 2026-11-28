# Builds the portable runtime for Scanpult: Tesseract (only what recognition needs) and the language models.
#   .\tools\make-runtime.ps1 [-Out dist\runtime]
# Sources: the local Tesseract install, %LOCALAPPDATA%\Scanpult\tessdata (tessdata_best: deu, eng, osd).
param([string]$Out = (Join-Path $PSScriptRoot '..\dist\runtime'))
$ErrorActionPreference = 'Stop'
$tess = 'C:\Program Files\Tesseract-OCR'
$models = Join-Path $env:LOCALAPPDATA 'Scanpult\tessdata'
$Out = [IO.Path]::GetFullPath($Out)
if (Test-Path $Out) { Get-ChildItem $Out -Force | Remove-Item -Recurse -Force }
New-Item -ItemType Directory -Force "$Out\tesseract\doc", "$Out\tessdata" | Out-Null

# 1) tesseract.exe and the DLLs it loads, transitively (DLL names found in the binaries that exist in the install
#    folder); the training tools and their libraries are left out
function Get-Imports([string]$file) {
    $bytes = [IO.File]::ReadAllBytes($file)
    $text = [Text.Encoding]::ASCII.GetString($bytes)
    [regex]::Matches($text, '[A-Za-z0-9_+.-]+\.dll') | ForEach-Object Value | Sort-Object -Unique
}
$need = [Collections.Generic.HashSet[string]]::new([StringComparer]::OrdinalIgnoreCase)
$queue = [Collections.Generic.Queue[string]]::new()
$queue.Enqueue('tesseract.exe')
while ($queue.Count) {
    $f = $queue.Dequeue()
    if (-not $need.Add($f)) { continue }
    Get-Imports (Join-Path $tess $f) | Where-Object { Test-Path (Join-Path $tess $_) } | ForEach-Object { $queue.Enqueue($_) }
}
foreach ($f in $need) { Copy-Item (Join-Path $tess $f) "$Out\tesseract" }
Copy-Item "$tess\doc\LICENSE", "$tess\doc\AUTHORS", "$tess\doc\README.md" "$Out\tesseract\doc"

# 2) models (deu, eng, osd from tessdata_best), the PDF glyph font and the output configs ("pdf", "hocr", ...)
foreach ($m in 'deu', 'eng', 'osd') { Copy-Item "$models\$m.traineddata" "$Out\tessdata" }
Copy-Item "$tess\tessdata\pdf.ttf" "$Out\tessdata"
Copy-Item "$models\configs" "$Out\tessdata\configs" -Recurse

# 3) smoke test: recognize a generated image into a PDF with the bundled files only
$env:TESSDATA_PREFIX = "$Out\tessdata"
& "$Out\tesseract\tesseract.exe" --version 2>&1 | Select-Object -First 1
Add-Type -AssemblyName System.Drawing
$img = Join-Path ([IO.Path]::GetTempPath()) 'scanpult-runtime-test.png'
$bmp = New-Object System.Drawing.Bitmap 1200, 200
$g = [System.Drawing.Graphics]::FromImage($bmp)
$g.Clear([System.Drawing.Color]::White)
$g.DrawString('Scanpult Laufzeit Test 2026', (New-Object System.Drawing.Font 'Arial', 40), [System.Drawing.Brushes]::Black, 20, 50)
$g.Dispose(); $bmp.Save($img); $bmp.Dispose()
$base = [IO.Path]::ChangeExtension($img, $null).TrimEnd('.')
& "$Out\tesseract\tesseract.exe" $img $base -l deu+eng pdf 2>&1 | Out-Null
if (-not (Test-Path "$base.pdf")) { throw 'smoke test failed: no PDF' }
& "$Out\tesseract\tesseract.exe" $img stdout -l deu+eng 2>$null
Remove-Item $img, "$base.pdf"
$size = (Get-ChildItem $Out -Recurse -File | Measure-Object Length -Sum).Sum / 1MB
'runtime: {0} files, {1:N0} MB -> {2}' -f (Get-ChildItem $Out -Recurse -File).Count, $size, $Out
