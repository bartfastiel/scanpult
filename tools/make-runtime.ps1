# Builds the portable runtime for Scanpult: embedded Python with the OCR packages, Tesseract, language models.
#   .\tools\make-runtime.ps1 [-Out dist\runtime]
# Sources: python.org (embeddable Python), PyPI (packages), the local Tesseract install, %LOCALAPPDATA%\Scanpult\tessdata.
param([string]$Out = (Join-Path $PSScriptRoot '..\dist\runtime'))
$ErrorActionPreference = 'Stop'
$pyVersion = '3.13.5'
$Out = [IO.Path]::GetFullPath($Out)
if (Test-Path $Out) { Remove-Item $Out -Recurse -Force }
New-Item -ItemType Directory -Force "$Out\python", "$Out\tesseract", "$Out\tessdata" | Out-Null

# 1) embeddable Python (own download folder)
$dl = Join-Path ([IO.Path]::GetTempPath()) "scanpult-runtime-dl"
New-Item -ItemType Directory -Force $dl | Out-Null
$zip = Join-Path $dl "python-$pyVersion-embed-amd64.zip"
if (-not (Test-Path $zip)) { Invoke-WebRequest "https://www.python.org/ftp/python/$pyVersion/python-$pyVersion-embed-amd64.zip" -OutFile $zip -UseBasicParsing }
Expand-Archive $zip "$Out\python" -Force
$pth = Get-ChildItem "$Out\python" -Filter 'python*._pth' | Select-Object -First 1
@((Get-Content $pth.FullName | Where-Object { $_ -notmatch '^#?\s*import site' }) + 'Lib\site-packages' + 'import site') | Set-Content $pth.FullName -Encoding ascii

# 2) packages (binary wheels for this Python version)
python -m pip install --disable-pip-version-check --no-warn-script-location --only-binary=:all: --python-version 3.13 --platform win_amd64 `
    --target "$Out\python\Lib\site-packages" ocrmypdf
# OCRmyPDF brings everything else the pipeline uses: pikepdf, pdfminer.six, Pillow, img2pdf.
if ($LASTEXITCODE -ne 0) { throw 'pip install failed' }

# 3) Tesseract (Apache 2.0) without its own small tessdata, plus the tessdata_best models used by Scanpult
Copy-Item 'C:\Program Files\Tesseract-OCR\*' "$Out\tesseract" -Recurse -Exclude 'tessdata', 'unins*'
Copy-Item "$env:LOCALAPPDATA\Scanpult\tessdata\*" "$Out\tessdata" -Recurse

# 4) smoke test: the bundled Python finds ocrmypdf and the bundled Tesseract
$env:PATH = "$Out\tesseract;$env:PATH"
& "$Out\python\python.exe" -c "import ocrmypdf, img2pdf, pikepdf, pdfminer, PIL; print('python ok', ocrmypdf.__version__)"
& "$Out\tesseract\tesseract.exe" --version 2>&1 | Select-Object -First 1
$size = (Get-ChildItem $Out -Recurse -File | Measure-Object Length -Sum).Sum / 1MB
'runtime: {0:N0} MB -> {1}' -f $size, $Out
