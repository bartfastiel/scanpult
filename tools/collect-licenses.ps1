# Collects the full license texts of everything Scanpult ships into licenses\ and regenerates the overview
# THIRD-PARTY-NOTICES.md (repo) and THIRD-PARTY-NOTICES.txt (shipped, opened from the app).
#   .\tools\collect-licenses.ps1          # collect (needs gh for packages without a license file), write overview
#   .\tools\collect-licenses.ps1 -Check   # only verify that every shipped package and DLL is covered (publish.ps1)
# Sources: the NuGet packages themselves, else the project's repository (GitHub license API); Tesseract and its
# libraries from the table below.
param([switch]$Check)
$ErrorActionPreference = 'Stop'
$repo = Split-Path $PSScriptRoot -Parent
$licDir = Join-Path $repo 'licenses'
$assetsFile = Join-Path $repo 'src\Scanpult\obj\project.assets.json'
$runtimeDir = Join-Path $repo 'dist\runtime\tesseract'
if (-not (Test-Path $assetsFile)) { throw "restore first: $assetsFile missing" }

# --- Tesseract and the libraries in its Windows build: DLL prefix -> component, license, license text URL
$native = @(
    @{ Dll = 'tesseract.exe|libtesseract'; Name = 'Tesseract OCR'; License = 'Apache-2.0'; Url = 'https://raw.githubusercontent.com/tesseract-ocr/tesseract/main/LICENSE'; Source = 'https://github.com/tesseract-ocr/tesseract' }
    @{ Dll = 'libleptonica'; Name = 'Leptonica'; License = 'BSD-2-Clause'; Url = 'https://raw.githubusercontent.com/DanBloomberg/leptonica/master/leptonica-license.txt'; Source = 'https://github.com/DanBloomberg/leptonica' }
    @{ Dll = 'libarchive'; Name = 'libarchive'; License = 'BSD-2-Clause'; Url = 'https://raw.githubusercontent.com/libarchive/libarchive/master/COPYING'; Source = 'https://github.com/libarchive/libarchive' }
    @{ Dll = 'libb2'; Name = 'libb2 (BLAKE2)'; License = 'CC0-1.0'; Url = 'https://raw.githubusercontent.com/BLAKE2/libb2/master/COPYING'; Source = 'https://github.com/BLAKE2/libb2' }
    @{ Dll = 'libbrotli'; Name = 'Brotli'; License = 'MIT'; Url = 'https://raw.githubusercontent.com/google/brotli/master/LICENSE'; Source = 'https://github.com/google/brotli' }
    @{ Dll = 'libbz2'; Name = 'bzip2'; License = 'bzip2-1.0.6'; Url = 'https://gitlab.com/bzip2/bzip2/-/raw/master/COPYING'; Source = 'https://gitlab.com/bzip2/bzip2' }
    @{ Dll = 'libcrypto'; Name = 'OpenSSL'; License = 'Apache-2.0'; Url = 'https://raw.githubusercontent.com/openssl/openssl/master/LICENSE.txt'; Source = 'https://github.com/openssl/openssl' }
    @{ Dll = 'libcurl'; Name = 'curl'; License = 'curl'; Url = 'https://raw.githubusercontent.com/curl/curl/master/COPYING'; Source = 'https://github.com/curl/curl' }
    @{ Dll = 'libdeflate'; Name = 'libdeflate'; License = 'MIT'; Url = 'https://raw.githubusercontent.com/ebiggers/libdeflate/master/COPYING'; Source = 'https://github.com/ebiggers/libdeflate' }
    @{ Dll = 'libexpat'; Name = 'Expat'; License = 'MIT'; Url = 'https://raw.githubusercontent.com/libexpat/libexpat/master/expat/COPYING'; Source = 'https://github.com/libexpat/libexpat' }
    @{ Dll = 'libgcc_s|libstdc\+\+'; Name = 'GCC runtime libraries'; License = 'GPL-3.0 WITH GCC-exception-3.1'; Url = 'https://raw.githubusercontent.com/gcc-mirror/gcc/master/COPYING.RUNTIME'; Source = 'https://gcc.gnu.org' }
    @{ Dll = 'libgif'; Name = 'GIFLIB'; License = 'MIT'; Url = 'https://sourceforge.net/p/giflib/code/ci/master/tree/COPYING?format=raw'; Source = 'https://sourceforge.net/projects/giflib/' }
    @{ Dll = 'libiconv'; Name = 'GNU libiconv'; License = 'LGPL-2.1-or-later'; Url = 'https://www.gnu.org/licenses/old-licenses/lgpl-2.1.txt'; Source = 'https://www.gnu.org/software/libiconv/' }
    @{ Dll = 'libidn2'; Name = 'GNU Libidn2'; License = 'LGPL-3.0-or-later OR GPL-2.0-or-later'; Url = 'https://www.gnu.org/licenses/lgpl-3.0.txt'; Source = 'https://www.gnu.org/software/libidn/' }
    @{ Dll = 'libintl'; Name = 'GNU gettext runtime (libintl)'; License = 'LGPL-2.1-or-later'; Url = 'https://www.gnu.org/licenses/old-licenses/lgpl-2.1.txt'; Source = 'https://www.gnu.org/software/gettext/' }
    @{ Dll = 'libjbig'; Name = 'JBIG-KIT'; License = 'GPL-2.0-or-later'; Url = 'https://www.gnu.org/licenses/old-licenses/gpl-2.0.txt'; Source = 'https://www.cl.cam.ac.uk/~mgk25/jbigkit/' }
    @{ Dll = 'libjpeg'; Name = 'libjpeg-turbo'; License = 'IJG AND BSD-3-Clause AND Zlib'; Url = 'https://raw.githubusercontent.com/libjpeg-turbo/libjpeg-turbo/main/LICENSE.md'; Source = 'https://github.com/libjpeg-turbo/libjpeg-turbo' }
    @{ Dll = 'libLerc'; Name = 'LERC'; License = 'Apache-2.0'; Url = 'https://raw.githubusercontent.com/Esri/lerc/master/LICENSE'; Source = 'https://github.com/Esri/lerc' }
    @{ Dll = 'liblz4'; Name = 'LZ4'; License = 'BSD-2-Clause'; Url = 'https://raw.githubusercontent.com/lz4/lz4/dev/lib/LICENSE'; Source = 'https://github.com/lz4/lz4' }
    @{ Dll = 'liblzma'; Name = 'XZ Utils (liblzma)'; License = '0BSD'; Url = 'https://raw.githubusercontent.com/tukaani-project/xz/master/COPYING'; Source = 'https://github.com/tukaani-project/xz' }
    @{ Dll = 'libopenjp2'; Name = 'OpenJPEG'; License = 'BSD-2-Clause'; Url = 'https://raw.githubusercontent.com/uclouvain/openjpeg/master/LICENSE'; Source = 'https://github.com/uclouvain/openjpeg' }
    @{ Dll = 'libpng'; Name = 'libpng'; License = 'libpng-2.0'; Url = 'https://raw.githubusercontent.com/pnggroup/libpng/libpng16/LICENSE'; Source = 'https://github.com/pnggroup/libpng' }
    @{ Dll = 'libpsl'; Name = 'libpsl'; License = 'MIT'; Url = 'https://raw.githubusercontent.com/rockdaboot/libpsl/master/LICENSE'; Source = 'https://github.com/rockdaboot/libpsl' }
    @{ Dll = 'libsharpyuv|libwebp'; Name = 'libwebp'; License = 'BSD-3-Clause'; Url = 'https://raw.githubusercontent.com/webmproject/libwebp/main/COPYING'; Source = 'https://github.com/webmproject/libwebp' }
    @{ Dll = 'libssh2'; Name = 'libssh2'; License = 'BSD-3-Clause'; Url = 'https://raw.githubusercontent.com/libssh2/libssh2/master/COPYING'; Source = 'https://github.com/libssh2/libssh2' }
    @{ Dll = 'libtiff'; Name = 'LibTIFF'; License = 'libtiff'; Url = 'https://gitlab.com/libtiff/libtiff/-/raw/master/LICENSE.md'; Source = 'https://gitlab.com/libtiff/libtiff' }
    @{ Dll = 'libunistring'; Name = 'GNU libunistring'; License = 'LGPL-3.0-or-later OR GPL-2.0-or-later'; Url = 'https://www.gnu.org/licenses/lgpl-3.0.txt'; Source = 'https://www.gnu.org/software/libunistring/' }
    @{ Dll = 'libwinpthread'; Name = 'mingw-w64 winpthreads'; License = 'MIT AND BSD-3-Clause'; Url = 'https://raw.githubusercontent.com/mingw-w64/mingw-w64/master/mingw-w64-libraries/winpthreads/COPYING'; Source = 'https://github.com/mingw-w64/mingw-w64' }
    @{ Dll = 'libzstd'; Name = 'Zstandard'; License = 'BSD-3-Clause'; Url = 'https://raw.githubusercontent.com/facebook/zstd/dev/LICENSE'; Source = 'https://github.com/facebook/zstd' }
    @{ Dll = 'zlib1'; Name = 'zlib'; License = 'Zlib'; Url = 'https://raw.githubusercontent.com/madler/zlib/master/LICENSE'; Source = 'https://github.com/madler/zlib' }
    @{ Dll = '-'; Name = 'tessdata_best (deu, eng, osd)'; License = 'Apache-2.0'; Url = 'https://raw.githubusercontent.com/tesseract-ocr/tessdata_best/main/LICENSE'; Source = 'https://github.com/tesseract-ocr/tessdata_best' }
)
# GPL/LGPL texts referenced by more than one entry (the GCC exception and LGPL-3 build on these)
$extraTexts = @{
    'GPL-3.0' = 'https://www.gnu.org/licenses/gpl-3.0.txt'
    'GPL-2.0' = 'https://www.gnu.org/licenses/old-licenses/gpl-2.0.txt'
    'LGPL-2.1' = 'https://www.gnu.org/licenses/old-licenses/lgpl-2.1.txt'
}

function Get-Slug([string]$s) { ($s -replace '[^A-Za-z0-9.+-]+', '-').Trim('-') }

# --- shipped NuGet packages (runtime assets for win-x64; build-only tools excluded)
$assets = Get-Content $assetsFile -Raw | ConvertFrom-Json
$pkgRoot = $assets.packageFolders.PSObject.Properties.Name | Select-Object -First 1
$target = ($assets.targets.PSObject.Properties | Where-Object Name -match 'win-x64' | Select-Object -First 1).Value
$packages = foreach ($lib in $target.PSObject.Properties) {
    $v = $lib.Value
    if ($v.type -ne 'package') { continue }
    $runtimeFiles = @($v.runtime, $v.native, $v.runtimeTargets) | Where-Object { $_ } | ForEach-Object { $_.PSObject.Properties.Name } | Where-Object { $_ -notmatch '_\._$' }
    if (-not $runtimeFiles) { continue }
    $name, $ver = $lib.Name -split '/'
    $dir = Join-Path $pkgRoot "$($name.ToLower())/$($ver.ToLower())"
    [xml]$x = Get-Content (Get-ChildItem $dir -Filter *.nuspec | Select-Object -First 1).FullName
    $m = $x.package.metadata
    $license = if ($m.license -and $m.license.type -eq 'expression') { $m.license.'#text' } elseif ($m.license) { 'see license text' } else { 'see license text' }
    $repoUrl = if ($m.repository -and $m.repository.url) { $m.repository.url } else { $m.projectUrl }
    [pscustomobject]@{ Name = $name; Version = $ver; Dir = $dir; License = $license; LicenseFile = if ($m.license.type -eq 'file') { $m.license.'#text' } else { $null }; Copyright = $m.copyright; Authors = $m.authors; Repo = $repoUrl }
}
# self-contained build: the .NET runtime packs ship too (same version as the build uses)
foreach ($pack in 'Microsoft.NETCore.App.Runtime.win-x64', 'Microsoft.WindowsDesktop.App.Runtime.win-x64') {
    $packDir = Get-ChildItem (Join-Path $pkgRoot $pack.ToLower()) -Directory | Sort-Object { [version]($_.Name -replace '-.*$', '') } | Select-Object -Last 1
    # file name without "win-x64" (WinUI's resource indexer would read it as a qualifier)
    $packages = @($packages) + [pscustomobject]@{ Name = $pack -replace '\.win-x64$', ''; Version = $packDir.Name; Dir = $packDir.FullName; License = 'MIT'; LicenseFile = $null; Copyright = '.NET Foundation and Contributors'; Authors = 'Microsoft'; Repo = 'https://github.com/dotnet/runtime' }
}
# license names for packages whose nuspec names no license or only a file (checked by hand against the texts)
$known = @{
    'Makaretu.Dns' = 'MIT'; 'SimpleBase' = 'Apache-2.0'; 'GrpcDotNetNamedPipes' = 'Apache-2.0'; 'NAPS2.PdfSharp' = 'MIT'
    'Microsoft.Web.WebView2' = 'BSD-3-Clause'
    'Microsoft.WindowsAppSDK.Foundation' = 'Microsoft Software License Terms (redistributable)'
    'Microsoft.WindowsAppSDK.InteractiveExperiences' = 'Microsoft Software License Terms (redistributable)'
    'Microsoft.WindowsAppSDK.WinUI' = 'Microsoft Software License Terms (redistributable)'
}
foreach ($n in 'NAPS2.Sdk', 'NAPS2.Escl', 'NAPS2.Images', 'NAPS2.Images.Gdi', 'NAPS2.Internals') { $known[$n] = 'LGPL-2.1-or-later' }
foreach ($p in $packages) { if ($p.License -eq 'see license text' -and $known[$p.Name]) { $p.License = $known[$p.Name] } }
$unnamed = @($packages | Where-Object License -eq 'see license text' | ForEach-Object Name)
if ($unnamed) { throw "license name unknown, add to `$known: $($unnamed -join ', ')" }

if ($Check) {
    $missing = @($packages | Where-Object { -not (Test-Path (Join-Path $licDir "packages\$($_.Name).txt")) } | ForEach-Object Name)
    if (Test-Path $runtimeDir) {
        foreach ($f in Get-ChildItem $runtimeDir -File | Where-Object Extension -in '.dll', '.exe') {
            $entry = $native | Where-Object { $f.Name -match "^($($_.Dll))" } | Select-Object -First 1
            if (-not $entry) { $missing += "runtime\tesseract\$($f.Name) (no entry)" }
            elseif (-not (Test-Path (Join-Path $licDir "tesseract\$(Get-Slug $entry.Name).txt"))) { $missing += $entry.Name }
        }
    }
    if ($missing) { throw "license texts missing (run tools\collect-licenses.ps1): $($missing -join ', ')" }
    'licenses complete: {0} packages, {1} native components' -f $packages.Count, $native.Count
    return
}

function Get-Url([string]$url) {
    $r = Invoke-WebRequest $url -UseBasicParsing -TimeoutSec 30 -Headers @{ 'User-Agent' = 'scanpult-license-collector' }
    $t = if ($r.Content -is [byte[]]) { [Text.Encoding]::UTF8.GetString($r.Content) } else { $r.Content }
    if ($t.Length -lt 200 -or $t -match '(?i)<html') { throw "no license text at $url" }
    $t
}

Remove-Item (Join-Path $licDir 'packages'), (Join-Path $licDir 'tesseract') -Recurse -Force -ErrorAction SilentlyContinue
New-Item -ItemType Directory -Force (Join-Path $licDir 'packages'), (Join-Path $licDir 'tesseract') | Out-Null

foreach ($p in $packages) {
    $parts = @()
    $file = if ($p.LicenseFile) { Join-Path $p.Dir $p.LicenseFile } else { Get-ChildItem $p.Dir -File -Recurse | Where-Object Name -match '(?i)^licen[cs]e' | Select-Object -First 1 -ExpandProperty FullName }
    if ($file -and (Test-Path $file)) { $parts += Get-Content $file -Raw }
    elseif ($p.Repo -match 'github\.com/([^/]+)/([^/.]+)') {
        $b64 = gh api "repos/$($Matches[1])/$($Matches[2])/license" --jq .content
        if ($LASTEXITCODE -ne 0 -or -not $b64) { throw "no license for $($p.Name) in $($p.Repo)" }
        $parts += [Text.Encoding]::UTF8.GetString([Convert]::FromBase64String(($b64 -join '')))
    }
    else { throw "no license source for $($p.Name) $($p.Version) ($($p.Repo))" }
    # NAPS2 ships only the short LGPL notice: add the full license text
    if ($p.License -like 'LGPL-2.1*') { $parts += "--- GNU Lesser General Public License, version 2.1 ---`n" + (Get-Url $extraTexts['LGPL-2.1']) }
    foreach ($n in Get-ChildItem $p.Dir -File -Recurse | Where-Object Name -match '(?i)^(notice|third-party-notices)') { $parts += "--- $($n.Name) ---`n" + (Get-Content $n.FullName -Raw) }
    $head = "$($p.Name) $($p.Version)`nLicense: $($p.License)`n" + $(if ($p.Copyright) { "Copyright: $($p.Copyright)`n" }) + $(if ($p.Repo) { "Source: $($p.Repo)`n" }) + ('=' * 78) + "`n`n"
    Set-Content (Join-Path $licDir "packages\$($p.Name).txt") ($head + ($parts -join "`n`n")) -Encoding utf8
    "package: $($p.Name)"
}
foreach ($e in $native) {
    $text = Get-Url $e.Url
    $head = "$($e.Name)`nLicense: $($e.License)`nSource: $($e.Source)`n" + ('=' * 78) + "`n`n"
    Set-Content (Join-Path $licDir "tesseract\$(Get-Slug $e.Name).txt") ($head + $text) -Encoding utf8
    "native: $($e.Name)"
}
foreach ($k in 'GPL-2.0', 'GPL-3.0') { Set-Content (Join-Path $licDir "tesseract\$k.txt") (Get-Url $extraTexts[$k]) -Encoding utf8 }

# --- overview
$rows = @($packages | Sort-Object Name | ForEach-Object { [pscustomobject]@{ Name = "$($_.Name) $($_.Version)"; License = $_.License; Source = $_.Repo; File = "licenses/packages/$($_.Name).txt" } })
$rows += @($native | ForEach-Object { [pscustomobject]@{ Name = $_.Name; License = $_.License; Source = $_.Source; File = "licenses/tesseract/$(Get-Slug $_.Name).txt" } })
$intro = @"
Scanpult is MIT licensed (LICENSE). It is built on the work of many open-source projects. Thank you to everyone
behind them. Their full license texts are in the folder "licenses".

"@
$outro = @"

Notes
- The LGPL libraries (NAPS2) are used unmodified as separate, replaceable DLLs.
- Tesseract runs as its own program (runtime\tesseract). Its Windows build includes GNU libraries under the LGPL
  and JBIG-KIT under the GPL-2.0; Scanpult only calls tesseract.exe and does not link to them. Their source code
  is available from the projects listed above.
- Ideas and protocol knowledge: sane-airscan (eSCL device quirks) and the eSCL/AirScan protocol as documented by the
  Mopria Alliance and the open-source community.
- The test pages in the repository (testpages/) are synthetic; their PDF embeds subsets of the Windows fonts Arial,
  Times New Roman and Consolas.
"@
$md = "# Third-party components`n`n" + $intro + "`n| Component | License | Source |`n|---|---|---|`n" +
    (($rows | ForEach-Object { "| [$($_.Name)]($($_.File)) | $($_.License) | $($_.Source) |" }) -join "`n") + "`n" + $outro
Set-Content (Join-Path $repo 'THIRD-PARTY-NOTICES.md') $md -Encoding utf8
$w = ($rows | ForEach-Object { $_.Name.Length } | Measure-Object -Maximum).Maximum + 2
$txt = "Scanpult - third-party components`n" + ('=' * 33) + "`n`n" + $intro + "`n" +
    (($rows | ForEach-Object { $_.Name.PadRight($w) + $_.License + "`n" + ''.PadRight($w) + $_.Source }) -join "`n") + "`n" + $outro
Set-Content (Join-Path $repo 'THIRD-PARTY-NOTICES.txt') $txt -Encoding utf8
'{0} packages, {1} native components -> {2}' -f $packages.Count, $native.Count, $licDir
