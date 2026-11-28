# Remote control and monitoring for a running Scanpult (local only).
#   .\tools\scanpult.ps1 state
#   .\tools\scanpult.ps1 cmd duplex|simplex|platen|book-finish|cancel|show|quit
#   .\tools\scanpult.ps1 cmd rename -Id 3 -Name "Rechnung Stadtwerke"
#   .\tools\scanpult.ps1 events [-Tail 30] [-Follow]
param(
    [Parameter(Mandatory, Position = 0)][ValidateSet('state', 'cmd', 'events')][string]$Action,
    [Parameter(Position = 1)][string]$Command,
    [int]$Id,
    [string]$Name,
    [int]$Tail = 30,
    [switch]$Follow
)
$data = Join-Path $env:LOCALAPPDATA 'Scanpult'
$port = 47811
if (Test-Path "$data\settings.json") { $port = (Get-Content "$data\settings.json" -Raw | ConvertFrom-Json).ControlPort }
$headers = @{ 'X-Scanpult-Token' = (Get-Content "$data\control-token" -Raw -ErrorAction SilentlyContinue)?.Trim() }
$base = "http://localhost:$port"

switch ($Action) {
    'state' { Invoke-RestMethod "$base/state" -Headers $headers -TimeoutSec 8 | ConvertTo-Json -Depth 6 }
    'cmd' {
        $q = @()
        if ($Id) { $q += "id=$Id" }
        if ($Name) { $q += 'name=' + [uri]::EscapeDataString($Name) }
        $url = "$base/cmd/$Command" + ($(if ($q) { '?' + ($q -join '&') } else { '' }))
        Invoke-RestMethod -Method Post $url -Headers $headers -TimeoutSec 8 | ConvertTo-Json -Depth 4
    }
    'events' {
        if ($Follow) { Get-Content "$data\events.jsonl" -Tail $Tail -Wait -Encoding utf8 }
        else { Get-Content "$data\events.jsonl" -Tail $Tail -Encoding utf8 }
    }
}
