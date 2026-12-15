# Shared helpers: every training or evaluation run gets a record in runs/<name>.json with the git
# commit, whether the working tree had uncommitted changes, the config file and its hash, the seed,
# the exact command and the software versions. runs/ is tracked in git.

function Get-ProjectRoot { (Resolve-Path "$PSScriptRoot\..").Path }

function Get-GitState {
    $root = Get-ProjectRoot
    $commit = (& git -C $root rev-parse HEAD 2>$null)
    if (-not $commit) { throw "Not a git repository (or no commit yet): $root" }
    $dirty = [bool](& git -C $root status --porcelain --untracked-files=no 2>$null)
    [pscustomobject]@{ Commit = $commit.Trim(); Short = $commit.Trim().Substring(0, 8); Dirty = $dirty }
}

function Assert-CleanTree([switch]$AllowDirty) {
    $g = Get-GitState
    if ($g.Dirty -and -not $AllowDirty) {
        throw "Uncommitted changes to tracked files. Commit them first so this run can be reproduced from commit $($g.Short), or pass -AllowDirty (the run record will say dirty=true)."
    }
    return $g
}

function Get-Versions {
    $root = Get-ProjectRoot
    $unity = (Select-String -Path "$root\ProjectSettings\ProjectVersion.txt" -Pattern 'm_EditorVersion: (.*)').Matches[0].Groups[1].Value
    $pkg = (Get-Content "$root\Packages\manifest.json" -Raw | ConvertFrom-Json).dependencies.'com.unity.ml-agents'
    $py = (& "$root\venv\Scripts\python.exe" -c "import mlagents.trainers as t, torch; print(t.__version__ + '|' + torch.__version__)" 2>$null)
    $parts = "$py".Split('|')
    [ordered]@{ unity = $unity; mlagents_unity_package = $pkg; mlagents_python = $parts[0]; torch = $parts[1] }
}

function Write-RunRecord([string]$Name, [hashtable]$Record) {
    $dir = Join-Path (Get-ProjectRoot) 'runs'
    New-Item -ItemType Directory -Force $dir | Out-Null
    $path = Join-Path $dir "$Name.json"
    $Record | ConvertTo-Json -Depth 5 | Set-Content -Path $path -Encoding utf8
    return $path
}

function Get-FileSha256([string]$Path) { (Get-FileHash -Algorithm SHA256 -Path $Path).Hash.ToLowerInvariant() }
