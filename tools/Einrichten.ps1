# Scanpult einrichten: legt eine Verknüpfung im Startmenü an (optional auch auf dem Desktop).
# Aufruf im entpackten Ordner:  Rechtsklick > "Mit PowerShell ausführen"  oder  pwsh -File .\Einrichten.ps1 [-Desktop]
param([switch]$Desktop)
$exe = Join-Path $PSScriptRoot 'Scanpult.exe'
if (-not (Test-Path $exe)) { throw "Scanpult.exe nicht gefunden neben $PSCommandPath" }
$shell = New-Object -ComObject WScript.Shell
$targets = @(Join-Path ([Environment]::GetFolderPath('Programs')) 'Scanpult.lnk')
if ($Desktop) { $targets += Join-Path ([Environment]::GetFolderPath('Desktop')) 'Scanpult.lnk' }
foreach ($lnk in $targets) {
    $s = $shell.CreateShortcut($lnk)
    $s.TargetPath = $exe
    $s.WorkingDirectory = $PSScriptRoot
    $s.IconLocation = "$exe,0"
    $s.Description = 'Scanpult: Scannen mit lokaler Texterkennung'
    $s.Save()
    "Verknüpfung: $lnk"
}
