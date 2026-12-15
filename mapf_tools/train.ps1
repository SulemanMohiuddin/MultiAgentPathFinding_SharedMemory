# Tagged training run: refuses to start with uncommitted changes (unless -AllowDirty), records the
# commit, config (with SHA-256), seed, command and versions in runs/<RunId>.json, then runs mlagents-learn.
#
# Editor (press Play in Unity when the trainer says it is listening):
#   .\mapf_tools\train.ps1 -Config config\MAPFv2_Robots_NoComm.yaml -RunId MapfR_NoComm_s1 -Seed 1
# Build, 4 parallel instances, no graphics:
#   .\mapf_tools\train.ps1 -Config config\MAPFv2_Robots_NoComm.yaml -RunId MapfR_NoComm_s1 -Seed 1 -Build -NumEnvs 4
# Resume an interrupted run: add -Resume
param(
    [Parameter(Mandatory = $true)][string]$Config,
    [Parameter(Mandatory = $true)][string]$RunId,
    [Parameter(Mandatory = $true)][int]$Seed,
    [switch]$Build,
    [int]$NumEnvs = 1,
    [string]$RobotModel = "",
    [switch]$Resume,
    [switch]$Force,
    [switch]$AllowDirty
)
$ErrorActionPreference = 'Stop'
. "$PSScriptRoot\RunTag.ps1"
$root = Get-ProjectRoot
$git = Assert-CleanTree -AllowDirty:$AllowDirty
$cfg = (Resolve-Path $Config).Path

$learnArgs = @($cfg, "--run-id=$RunId", "--seed=$Seed")
if ($Resume) { $learnArgs += '--resume' }
if ($Force) { $learnArgs += '--force' }
$envArgs = @('-git_commit', $git.Commit)
if ($RobotModel) { $envArgs += @('-robot_model', $RobotModel) }
if ($Build) {
    $exe = Join-Path $root 'Builds\MAPFv2\MAPFv2.exe'
    if (-not (Test-Path $exe)) { throw "Build not found: $exe (Tools > MAPF v2 > Build Player)" }
    $learnArgs += @("--env=$exe", "--num-envs=$NumEnvs", '--no-graphics', '--env-args') + $envArgs
}
elseif ($RobotModel) {
    Write-Warning "-RobotModel only applies to builds. In the editor set MAPF Settings > Robot Model Name to $RobotModel."
}

$record = [ordered]@{
    kind = 'train'; run_id = $RunId; seed = $Seed
    git_commit = $git.Commit; git_dirty = $git.Dirty
    config = (Resolve-Path -Relative $cfg); config_sha256 = (Get-FileSha256 $cfg)
    environment = $(if ($Build) { "build x$NumEnvs" } else { 'editor' }); robot_model = $RobotModel
    resumed = [bool]$Resume
    command = "mlagents-learn " + ($learnArgs -join ' ')
    versions = (Get-Versions)
    machine = $env:COMPUTERNAME
    started = (Get-Date).ToString('s'); finished = $null; exit_code = $null
}
$recName = if ($Resume) { "$RunId.resume-$((Get-Date).ToString('yyyyMMdd-HHmmss'))" } else { $RunId }
$path = Write-RunRecord $recName $record
Write-Host "Run record: $path (commit $($git.Short)$(if ($git.Dirty) { ', DIRTY' }))"

# mlagents-learn and PyTorch print warnings on stderr. With ErrorActionPreference = Stop, Windows
# PowerShell 5.1 turns those into a terminating error, so run the trainer with Continue and keep stderr
# as plain text. The console output is kept in results\_console\<RunId>_<time>.log (not inside
# results\<RunId>, which mlagents-learn requires not to exist for a new run).
$logDir = Join-Path $root 'results\_console'
New-Item -ItemType Directory -Force $logDir | Out-Null
$consoleLog = Join-Path $logDir "$($RunId)_$((Get-Date).ToString('yyyyMMdd-HHmmss')).log" # one file per start
$code = 1
try {
    $ErrorActionPreference = 'Continue'
    Set-Content -Path $consoleLog -Value $null -Encoding utf8
    & "$root\venv\Scripts\mlagents-learn.exe" @learnArgs 2>&1 | ForEach-Object {
        $line = "$_"; $line; Add-Content -Path $consoleLog -Value $line -Encoding utf8 }
    $code = $LASTEXITCODE
}
finally {
    $ErrorActionPreference = 'Stop'
    $record.finished = (Get-Date).ToString('s'); $record.exit_code = $code
    Write-RunRecord $recName $record | Out-Null
}
Write-Host "mlagents-learn exited with code $code. Console log: $consoleLog. Commit runs\$recName.json to keep the record."
