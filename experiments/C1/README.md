# C1: no communication, on the six base maps

C1 is the baseline condition:
- Every robot acts only on what it senses itself (its own goal, its range sensor and the path
  guidance), with no communication between robots.
- Two robots share one policy, trained with MA-POCA on the six maps of the original study.
- The full method is in [Docs/MAPFv2-method.md](../../Docs/MAPFv2-method.md). Section numbers below
  (§) refer to it.

| Setting | Value |
|---|---|
| Robots per arena | 2 |
| Policy | one shared policy (behaviour `Robot`, parameter sharing), MA-POCA, MLP 2 × 256, no LSTM |
| Communication | none (`comm_mode 0`): the neighbour buffer is empty |
| Maps | the six base maps below; every training episode picks one at random (`legacy_map 0`) |
| Goals | one per robot, assigned at random during training (`assigner 0`) |
| Episode | one-shot, at most 60 s, ends early on success or after 12 s without progress |
| Training budget | 5 × 10⁶ steps per seed, 5 seeds (1–5) |
| Config | [config/MAPFv2_C1_BaseMaps.yaml](../../config/MAPFv2_C1_BaseMaps.yaml) |

The same six maps are used for training and evaluation, so C1 measures how well the original study
**replicates**, not how well the policy copes with new maps. Generalisation is tested separately, on
held-out procedural maps.

## Maps

- **Original** is the map as it appeared in the original study.
- **Recreated** is the map in the new simulation, scaled ×1.35 so the robots fit the corridors in
  the same proportion (§1.2).
  - Red: walls.
  - Grey band: the robot-width margin the planner keeps from walls.
  - Orange: Map1's moving block and its track.
- To redraw the recreated maps:
  `venv\Scripts\python.exe mapf_tools\render_maps.py experiments\C1\maps`

| Map | Original | Recreated | Layout |
|---|---|---|---|
| **Map1** | <img src="maps/map1_original.png" width="200"> | <img src="maps/map1_recreated.png" width="200"> | Empty room with one moving block that patrols top to bottom at robot speed (2 m/s) |
| **Map2** | <img src="maps/map2_original.png" width="200"> | <img src="maps/map2_recreated.png" width="200"> | Thin-wall maze |
| **Map3** | <img src="maps/map3_original.png" width="200"> | <img src="maps/map3_recreated.png" width="200"> | Blocky maze with single-lane corridors |
| **Map4** | <img src="maps/map4_original.png" width="200"> | <img src="maps/map4_recreated.png" width="200"> | Scattered blocks |
| **Map5** | <img src="maps/map5_original.png" width="200"> | <img src="maps/map5_recreated.png" width="200"> | Zig-zag corridor |
| **Map6** | <img src="maps/map6_original.png" width="200"> | <img src="maps/map6_recreated.png" width="200"> | Grid of rooms with doorways |

Every recreated map is 98 × 95 planning cells of 0.175 m (about 17 m × 17 m).

## Folder layout

```
experiments/C1/
├── README.md        this file
├── maps/            original and recreated map images
├── training/        one folder per training run (filled by collect_run.py)
│   └── MapfC1_Base_s<seed>/
│       ├── Robot.onnx           final shared policy
│       ├── configuration.yaml   exact trainer configuration
│       ├── run_record.json      commit, seed, command, software versions
│       ├── scalars.csv          all training curves (reward, success, episode length, losses ...)
│       └── summary.json         final value of the main curves
└── eval/            one CSV per evaluation run, one row per episode (written by run_eval.ps1)
```

Checkpoints and TensorBoard event files stay in `results/`, which is not in git.

## How to run

**1. Train one seed** (repeat for seeds 1–5). Commit first: the script refuses to start with
uncommitted changes.

```powershell
.\mapf_tools\train.ps1 -Config config\MAPFv2_C1_BaseMaps.yaml -RunId MapfC1_Base_s1 -Seed 1 -Build -NumEnvs 4
```

**2. Keep the run** in this folder, then commit it:

```powershell
venv\Scripts\python.exe mapf_tools\collect_run.py MapfC1_Base_s1 --dest experiments\C1\training
```

**3. Evaluate.**
- In Unity, run *Tools > MAPF v2 > Import Trained Models from results*, then
  *Build Player*. The model is then called `MapfC1_Base_s1_Robot`.
- Then evaluate each assignment rule. Each run is 120 episodes (20 per map), on evaluation seeds
  0–4 (5 seeds × 120 episodes = 600 episodes per rule):

```powershell
foreach ($a in 0, 1, 2) { .\mapf_tools\run_eval.ps1 -Condition "C1_assign$a" -Assigner $a -CommMode 0 -RobotModel MapfC1_Base_s1_Robot -NumRobots 2 -MapType 5 -LegacyMap 0 -Episodes 120 -EvalSeeds 0,1,2,3,4 -LogDir experiments\C1\eval }
```

Assigner 0 is random, 1 is greedy and 2 is Hungarian (optimal).

**4. Summarise**, with confidence intervals over the training seeds:

```powershell
venv\Scripts\python.exe mapf_tools\analyze_eval.py --logs experiments\C1\eval --out experiments\C1 --baseline C1_assign0
```

## Results

*Pending. Nothing has been trained yet.*

| Seed | Status | Commit | Success | Collisions / robot-min | Makespan |
|---|---|---|---|---|---|
| 1 | not started | | | | |
| 2 | not started | | | | |
| 3 | not started | | | | |
| 4 | not started | | | | |
| 5 | not started | | | | |

### Reference: scripted path-follower (no learning)

The table below is from a pipeline check, not from C1.
- Setup: 2 robots, 16 episodes per map, evaluation seed 1.
- The scripted robots follow the shortest path and never coordinate.
- C1's learned policy should at least match them on success, and do better on the narrow maps
  (Map2, Map3), where they block each other.

| Map | Success | Deadlock | Wall contacts / ep | Robot contacts / ep | Makespan |
|---|---|---|---|---|---|
| Map1 | 1.00 | 0.00 | 0.0 | 0.06 | 5.8 s |
| Map2 | 0.81 | 0.19 | 0.6 | 0.31 | 11.3 s |
| Map3 | 0.50 | 0.44 | 2.2 | 0.94 | 20.0 s |
| Map4 | 1.00 | 0.00 | 0.2 | 0.06 | 6.8 s |
| Map5 | 0.94 | 0.06 | 0.4 | 0.31 | 10.6 s |
| Map6 | 0.88 | 0.12 | 0.7 | 0.44 | 11.6 s |
