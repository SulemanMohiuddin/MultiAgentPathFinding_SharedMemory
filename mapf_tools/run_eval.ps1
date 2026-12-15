# MAPF v2 evaluation runner: runs the standalone build headless on the fixed held-out maps.
# Writes one CSV per run (one row per episode), copies it to EvalLogs\ (tracked in git) and
# records the run in runs\eval_*.json (commit, models, settings, versions).
#
# Example (Phase 1 ablation, 4 robots, one trained robot model per seed):
#   .\mapf_tools\run_eval.ps1 -Condition C2_hungarian -Assigner 2 -CommMode 0 -RobotModel MapfR_NoComm_s1_Robot -NumRobots 4
#
# Assigner: 0 random (C1), 1 greedy, 2 hungarian (C2), 3 congestion-aware, 4 learned master (C3/C4)
# CommMode: 0 none, 1 positions, 2 positions + intent  (must match the robot model)
param(
    [Parameter(Mandatory = $true)][string]$Condition,
    [Parameter(Mandatory = $true)][int]$Assigner,
    [Parameter(Mandatory = $true)][int]$CommMode,
    [Parameter(Mandatory = $true)][string]$RobotModel,
    [string]$MasterModel = "",
    [int]$NumRobots = 4,
    [int]$Episodes = 200,
    [int[]]$EvalSeeds = @(0),
    [int]$TaskMode = 0,
    [int]$MapSplit = 1,
    [int]$DynObstacles = 0,
    [double]$ActionNoise = 0,
    [double]$DelayProb = 0,
    [int]$MapType = 4,          # 4 mixed procedural maps, 5 base maps of the original study
    [int]$LegacyMap = 0,        # with MapType 5: 1-6 one base map, 0 cycle through all of them
    [string]$LogDir = "EvalLogs", # where the CSVs are kept (relative to the project), e.g. experiments\C1\eval
    [string]$Exe = "$PSScriptRoot\..\Builds\MAPFv2\MAPFv2.exe",
    [switch]$AllowDirty
)
$ErrorActionPreference = 'Stop'
. "$PSScriptRoot\RunTag.ps1"
if (-not (Test-Path $Exe)) { throw "Build not found: $Exe (Tools > MAPF v2 > Build Player)" }
$git = Assert-CleanTree -AllowDirty:$AllowDirty
$buildLogs = Join-Path (Split-Path $Exe) 'EvalLogs'
$projectLogs = if ([IO.Path]::IsPathRooted($LogDir)) { $LogDir } else { Join-Path (Get-ProjectRoot) $LogDir }
$logRel = $LogDir.Replace('\', '/').TrimEnd('/')
New-Item -ItemType Directory -Force $projectLogs | Out-Null
foreach ($s in $EvalSeeds) {
    $a = @('-batchmode', '-nographics', '-mapf_eval',
        '-condition', ('"' + $Condition + '"'), '-assigner', $Assigner, '-comm_mode', $CommMode,
        '-robot_model', ('"' + $RobotModel + '"'), '-num_robots', $NumRobots, '-eval_episodes', $Episodes,
        '-eval_seed', $s, '-task_mode', $TaskMode, '-map_split', $MapSplit, '-git_commit', $git.Commit,
        '-dyn_obstacles', $DynObstacles, '-map_type', $MapType, '-legacy_map', $LegacyMap,
        '-action_noise', $ActionNoise.ToString([Globalization.CultureInfo]::InvariantCulture),
        '-delay_prob', $DelayProb.ToString([Globalization.CultureInfo]::InvariantCulture),
        '-logFile', ('"' + (Join-Path (Split-Path $Exe) "eval_$($Condition)_$s.log") + '"'))
    if ($MasterModel) { $a += @('-master_model', ('"' + $MasterModel + '"')) }
    Write-Host "Evaluating $Condition (eval seed $s, $NumRobots robots, $Episodes episodes)..."
    $before = @(Get-ChildItem $buildLogs -Filter *.csv -ErrorAction SilentlyContinue | ForEach-Object FullName)
    $started = (Get-Date).ToString('s')
    $p = Start-Process -FilePath $Exe -ArgumentList $a -PassThru -Wait -NoNewWindow
    Write-Host "  exit code $($p.ExitCode)"
    $new = @(Get-ChildItem $buildLogs -Filter *.csv -ErrorAction SilentlyContinue | Where-Object { $before -notcontains $_.FullName })
    $copied = @()
    foreach ($f in $new) { Copy-Item $f.FullName $projectLogs; $copied += "$logRel/$($f.Name)" }
    $rec = [ordered]@{
        kind = 'eval'; condition = $Condition; eval_seed = $s; episodes = $Episodes; num_robots = $NumRobots
        assigner = $Assigner; comm_mode = $CommMode; task_mode = $TaskMode; map_split = $MapSplit
        map_type = $MapType; legacy_map = $LegacyMap
        dyn_obstacles = $DynObstacles; action_noise = $ActionNoise; delay_prob = $DelayProb
        robot_model = $RobotModel; master_model = $MasterModel
        git_commit = $git.Commit; git_dirty = $git.Dirty; versions = (Get-Versions)
        started = $started; finished = (Get-Date).ToString('s'); exit_code = $p.ExitCode; csv = $copied
    }
    $recPath = Write-RunRecord "eval_$($Condition)_seed$($s)_$((Get-Date).ToString('yyyyMMdd-HHmmss'))" $rec
    Write-Host "  CSV: $($copied -join ', ')  record: $recPath"
}
