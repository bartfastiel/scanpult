# Builds Scanpult (unpackaged, self-contained) and optionally installs/updates it for the current user.
#   .\publish.ps1                 # -> dist\Scanpult-x64\Scanpult.exe
#   .\publish.ps1 -Install        # + copy to %LOCALAPPDATA%\Programs\Scanpult, Start-menu shortcut, restart if it was running
# Updating: a running Scanpult is asked to quit via its local control endpoint (never killed by name).
param(
    [ValidateSet('x64', 'arm64')][string]$Arch = 'x64',
    [switch]$Install,
    [switch]$NoStart,
    [switch]$Zip
)
#   .\publish.ps1 -Zip            # + dist\Scanpult-<version>-win-x64.zip (portable, incl. runtime from tools\make-runtime.ps1)
$ErrorActionPreference = 'Stop'
$project = Join-Path $PSScriptRoot 'src\Scanpult\Scanpult.csproj'
$output = Join-Path $PSScriptRoot "dist\Scanpult-$Arch"
$installDir = Join-Path $env:LOCALAPPDATA 'Programs\Scanpult'
$exeName = 'Scanpult.exe'

if (Test-Path $output) { Remove-Item -Recurse -Force $output }
dotnet publish $project -c Release -r "win-$Arch" -p:Platform=$Arch -p:WindowsPackageType=None `
    -p:WindowsAppSDKSelfContained=true -p:SelfContained=true -p:PublishAot=false -p:PublishTrimmed=false `
    -p:CopyOutputSymbolsToPublishDirectory=false -o $output
if ($LASTEXITCODE -ne 0) { throw "dotnet publish failed (exit $LASTEXITCODE)." }
# Portable: bundle the runtime (Tesseract, language models) when it has been built with tools\make-runtime.ps1;
# plus the setup helper and the readme.
$runtime = Join-Path $PSScriptRoot 'dist\runtime'
if (Test-Path (Join-Path $runtime 'tesseract\tesseract.exe')) {
    Copy-Item $runtime (Join-Path $output 'runtime') -Recurse
    Copy-Item (Join-Path $PSScriptRoot 'tools\Einrichten.ps1'), (Join-Path $PSScriptRoot 'tools\LIESMICH.txt') $output
}
# Licenses (LICENSE, THIRD-PARTY-NOTICES.txt, licenses\) ship as project content; fail if a full text is missing.
& (Join-Path $PSScriptRoot 'tools\collect-licenses.ps1') -Check
$files = Get-ChildItem $output -Recurse -File
'{0} files, {1:N1} MB -> {2}' -f $files.Count, (($files | Measure-Object Length -Sum).Sum / 1MB), (Join-Path $output $exeName)

if ($Zip) {
    $version = ([xml](Get-Content $project)).Project.PropertyGroup.Version | Where-Object { $_ } | Select-Object -First 1
    $zipPath = Join-Path $PSScriptRoot "dist\Scanpult-$version-win-$Arch.zip"
    if (Test-Path $zipPath) { Remove-Item $zipPath }
    Compress-Archive -Path (Join-Path $output '*') -DestinationPath $zipPath -CompressionLevel Optimal
    '{0:N0} MB -> {1}' -f ((Get-Item $zipPath).Length / 1MB), $zipPath
}

if (-not $Install) { return }

$installedExe = Join-Path $installDir $exeName
$wasRunning = $false
$running = @(Get-Process -Name 'Scanpult' -ErrorAction SilentlyContinue | Where-Object { $_.Path -eq $installedExe })
if ($running.Count) {
    $wasRunning = $true
    $settings = Join-Path $env:LOCALAPPDATA 'Scanpult\settings.json'
    $port = 47811
    if (Test-Path $settings) { $port = (Get-Content $settings -Raw | ConvertFrom-Json).ControlPort }
    $token = (Get-Content (Join-Path $env:LOCALAPPDATA 'Scanpult\control-token') -Raw).Trim()
    "asking running Scanpult (PID $($running.Id -join ', ')) to quit ..."
    try { Invoke-RestMethod -Method Post -Uri "http://localhost:$port/cmd/quit" -Headers @{ 'X-Scanpult-Token' = $token } -TimeoutSec 5 | Out-Null } catch { "quit request failed: $_" }
    foreach ($p in $running) {
        if (-not $p.WaitForExit(15000)) { throw "Scanpult (PID $($p.Id)) did not exit within 15 s. Close it manually and run again." }
    }
}

New-Item -ItemType Directory -Force -Path $installDir | Out-Null
# Replace the whole folder content so removed files do not linger.
Get-ChildItem $installDir -Force | Remove-Item -Recurse -Force
Copy-Item -Path (Join-Path $output '*') -Destination $installDir -Recurse -Force
"installed -> $installedExe"

$lnk = Join-Path ([Environment]::GetFolderPath('Programs')) 'Scanpult.lnk'
$shell = New-Object -ComObject WScript.Shell
$s = $shell.CreateShortcut($lnk)
$s.TargetPath = $installedExe
$s.WorkingDirectory = $installDir
$s.IconLocation = "$installedExe,0"
$s.Description = 'Scanpult: Scannen mit lokaler Texterkennung'
$s.Save()
"start-menu shortcut -> $lnk"

if ($wasRunning -and -not $NoStart) {
    Start-Process $installedExe
    'restarted'
}
