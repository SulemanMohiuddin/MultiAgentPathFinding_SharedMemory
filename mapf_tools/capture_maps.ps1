# Captures top-down images of the base maps from the simulation itself (the built player), with
# 2 robots and their goals as placed by evaluation seed 1, after 1.5 s of simulated time.
# Rebuild the player first (Tools > MAPF v2 > Build Player) if the simulation changed.
#   .\mapf_tools\capture_maps.ps1                      # all base maps -> experiments\C1\maps\mapN.png
param(
    [string]$OutDir = "experiments\C1\maps",
    [int[]]$Maps = @(1, 2, 3, 4, 5, 6),
    [int]$Size = 768,
    [int]$Seed = 1,
    [string]$Exe = "$PSScriptRoot\..\Builds\MAPFv2\MAPFv2.exe"
)
$ErrorActionPreference = 'Stop'
if (-not (Test-Path $Exe)) { throw "Build not found: $Exe (Tools > MAPF v2 > Build Player)" }
$root = (Resolve-Path "$PSScriptRoot\..").Path
$out = if ([IO.Path]::IsPathRooted($OutDir)) { $OutDir } else { Join-Path $root $OutDir }
New-Item -ItemType Directory -Force $out | Out-Null
foreach ($m in $Maps) {
    $png = Join-Path $out "map$m.png"
    $log = Join-Path (Split-Path $Exe) "capture_map$m.log"
    $a = @('-batchmode', '-logFile', ('"' + $log + '"'), '-mapf_eval', '-condition', 'capture',
        '-map_type', 5, '-legacy_map', $m, '-num_robots', 2, '-comm_mode', 0, '-eval_episodes', 1,
        '-eval_seed', $Seed, '-eval_time_scale', 1, '-capture_map', ('"' + $png + '"'),
        '-capture_size', $Size, '-capture_after', 1.5)
    $p = Start-Process -FilePath $Exe -ArgumentList $a -PassThru -Wait -NoNewWindow
    if (Test-Path $png) { Write-Host "map$m -> $png" } else { Write-Warning "map${m}: no image (see $log)" }
}
Remove-Item (Join-Path (Split-Path $Exe) 'EvalLogs\capture_*.csv') -ErrorAction SilentlyContinue
