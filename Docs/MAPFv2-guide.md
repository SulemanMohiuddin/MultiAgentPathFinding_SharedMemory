# MAPF v2 — rebuilt simulation (after the review)

Backup of the project before this work: `C:\Users\SMP2K2\FYP-Backups\FYP_AI_Pathfinding_backup_2026-12-15.zip`
(Assets, Packages, ProjectSettings, config, Docs, results). The old maze scene (`Assets/Main agent`,
`Assets/Scripts`, `Assets/Maps`) and the city project (`Assets/CityTraffic`) are untouched.

New code lives in `Assets/MAPFv2`, configs in `config/MAPFv2_*.yaml`, tools in `mapf_tools/`.
Scene: `Assets/MAPFv2/Scenes/MAPFv2.unity` (8 parallel arenas). Rebuild it any time with
**Tools > MAPF v2 > Build Scene**.

## What each review point became

| Review / roadmap item | In MAPF v2 |
|---|---|
| Headline numbers had no episode-level data | Every episode writes one CSV row (`EvalLogs/`); `mapf_tools/analyze_eval.py` makes every table from those files |
| No no-communication baseline was trained | `comm_mode` 0 / 1 / 2 (none / positions / positions + intent) is a config value; each is a separate robot training run |
| Master did not learn (continuous action, episodes never ended, no reward stat) | `MasterAgent`: discrete action = candidate task index, invalid slots masked, episode ends with the arena episode, reward per completed task, `Master/Agree with Hungarian` logged |
| Need a non-learned assignment baseline | `assigner` 0 random, 1 greedy nearest-first, 2 Hungarian, 3 congestion-aware Hungarian, 4 learned master — all with the same frozen robots |
| No parameter sharing (two behaviours) | One behaviour `Robot` for every robot |
| POCA group reward was always 0 | Group reward per goal reached (1/N) and +0.5 when every robot arrives |
| Shared memory was only a scripted goal slot | `SharedMemory` slot per robot: goal (written by assigner), position, velocity, next H waypoints (intent), confidence; read by neighbours within range through an attention buffer |
| Two agents only | 1–16 robots per arena, agent-count-agnostic network (BufferSensor attention over up to 8 neighbours); curriculum 2 → 4 |
| One seed, unequal budgets | Same `max_steps` for every condition; run each with `--seed 1..5` |
| No held-out maps | Procedural maps (warehouse, maze, rooms, random obstacles). Training seeds < 1,000,000; evaluation uses fixed held-out seeds ≥ 1,000,000 |
| No CIs / tests | Bootstrap 95% CI over training seeds, IQM, Welch tests with Holm correction |
| Robustness | `dyn_obstacles`, `dyn_obstacle_speed`, `action_noise`, `delay_prob` knobs |
| LSTM / transformer / deadlock-priority claims | Not built. The robot network uses no LSTM (`memory: null`) and attention only over neighbour slots. Do not claim them. |

Not built yet (later phases): C5 oracle grid planner, LaCAM/PIBT + ORCA pipeline, learned-message
and SRMT-style baselines, learned (policy-produced) intent, sensor noise on rays, POGEMA port.

## Episode metrics (CSV columns)
success, goals_reached / goals_total, robot–robot and robot–wall and robot–obstacle collisions,
steps, makespan, sum of costs, free-flow sum of costs, path length, wait time, deadlock flag,
throughput (goals/min), fairness (std of goals per robot), assignment cost vs optimal (Hungarian),
master agreement with Hungarian, assignment compute time, communication load (floats read), wall time per step.
Every row also records condition, eval seed, models, map type, map seed, split and all knobs.

## Phase 1 protocol (2 and 4 robots, 5 seeds)

**Stage 1 — robot policies** (goals assigned at random during training, so the robots are not tuned to any assigner):

```
.\venv\Scripts\mlagents-learn.exe config\MAPFv2_Robots_NoComm.yaml --run-id=MapfR_NoComm_s1 --seed=1
.\venv\Scripts\mlagents-learn.exe config\MAPFv2_Robots_Intent.yaml --run-id=MapfR_Intent_s1 --seed=1
```
Repeat for seeds 2–5 (optional: `MAPFv2_Robots_Positions.yaml` for the memory ablation).
Press Play in Unity after starting the command, or use the build with `--env=Builds\MAPFv2\MAPFv2.exe --num-envs=4 --no-graphics` for speed.

**Stage 2 — learned master** (C3 and C4):
1. Tools > MAPF v2 > Import Trained Models from results.
2. Select *MAPF Settings*, set **Robot Model Name** to e.g. `MapfR_NoComm_s1_Robot`, save the scene.
3. `.\venv\Scripts\mlagents-learn.exe config\MAPFv2_Master_NoComm.yaml --run-id=MapfM_NoComm_s1 --seed=1`
   (and `MAPFv2_Master_Intent.yaml` with an Intent robot model for C4).
4. Clear Robot Model Name again before training robots.

With the build instead of the editor: import the models, rebuild the player, then add
`--env=Builds\MAPFv2\MAPFv2.exe --num-envs=4 --no-graphics --env-args -robot_model MapfR_NoComm_s1_Robot`.

**Evaluation** (Tools > MAPF v2 > Import Trained Models, then Tools > MAPF v2 > Build Player):

| Condition | Assigner | Robots | Example |
|---|---|---|---|
| C1 floor | 0 random | NoComm | `-Condition C1_random -Assigner 0 -CommMode 0` |
| C2 rule | 2 Hungarian (also 1 greedy) | NoComm | `-Condition C2_hungarian -Assigner 2 -CommMode 0` |
| C3 learned master | 4 | NoComm + master | `-Condition C3_master -Assigner 4 -CommMode 0 -MasterModel MapfM_NoComm_s1_Master` |
| C4 intent memory | 2 and 4 | Intent | `-Condition C4_intent_hungarian -Assigner 2 -CommMode 2` |

```
.\mapf_tools\run_eval.ps1 -Condition C2_hungarian -Assigner 2 -CommMode 0 -RobotModel MapfR_NoComm_s1_Robot -NumRobots 4
python mapf_tools\analyze_eval.py --logs Builds\MAPFv2\EvalLogs --baseline C2_hungarian
```
Run each condition once per trained seed (each seed's model) on the same held-out maps (200 episodes).
Go / no-go gate (roadmap week 6): if C3 does not beat C2 significantly, drop the learned-assignment claim and
centre the paper on C4 vs C2.

## Evaluate in the editor (no build)
Select *MAPF Settings*, tick **Eval Mode**, set Condition, Eval Episodes and the model names, press Play
without a trainer. The run stops itself and the CSV is in `EvalLogs/`. Untick Eval Mode afterwards
(training ignores it anyway when a trainer is connected).

## Reproducibility (Phase 0)

- The project is a git repository. Commit before every training or evaluation run.
- `mapf_tools/train.ps1` and `mapf_tools/run_eval.ps1` refuse to start with uncommitted changes
  (override with `-AllowDirty`). Each run writes `runs/<name>.json` with the commit, config and its
  SHA-256, seed, exact command and software versions. Evaluation CSVs carry a `git_commit` column
  and are copied to `EvalLogs/`. Commit `runs/` and `EvalLogs/` after each batch.
- `results/` (checkpoints, TensorBoard) is not in git: archive it separately, e.g. on Zenodo.
- The method the paper describes is `Docs/MAPFv2-method.md`. Keep it in step with the code.

```powershell
.\mapf_tools\train.ps1 -Config config\MAPFv2_Robots_NoComm.yaml -RunId MapfR_NoComm_s1 -Seed 1 -Build -NumEnvs 4
```

### Base maps (C1)
`Tools > MAPF v2 > Import Old Maps as Fixed Layouts` writes the original study's six maps as
`Resources/MapfLegacyMaps/Map1–6.txt` (Map1 is the empty room with the moving block; see the method
spec §1.2 for the full list). Select one with `map_type 5` and `legacy_map N`, or use
`legacy_map 0` to rotate through all six. `config/MAPFv2_C1_BaseMaps.yaml` trains C1 with 2 robots
and one shared policy on all six maps:

```powershell
.\mapf_tools\train.ps1 -Config config\MAPFv2_C1_BaseMaps.yaml -RunId MapfC1_Base_s1 -Seed 1 -Build -NumEnvs 4
```
