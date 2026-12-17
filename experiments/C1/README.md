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
| Seeds | the training seed sets the network's starting weights **and** the simulation's episodes (map order, spawns, goals); evaluation seeds 0–4 give every model the same test episodes (method spec §1, Seeds) |
| Config | [config/MAPFv2_C1_BaseMaps.yaml](../../config/MAPFv2_C1_BaseMaps.yaml) |

The same six maps are used for training and evaluation, so C1 measures how well the original study
**replicates**, not how well the policy copes with new maps. Generalisation is tested separately, on
held-out procedural maps.

## Maps

These images are top-down renders from the simulation, captured by the built player itself.
- What they show:
  - grey: walls;
  - red and blue spheres: the 2 robots;
  - discs: each robot's goal, in the robot's colour;
  - orange (Map1): the moving block.
- When: robots and goals as placed by evaluation seed 1, 1.5 s into the episode.
- Scale: the maps are the original study's maps scaled ×1.35, so the robots fit the corridors in the
  same proportion as before (method spec §1.2). Each is about 17 m × 17 m.
- To re-capture after the simulation changes (rebuild the player first):
  `.\mapf_tools\capture_maps.ps1`

| | | |
|:---:|:---:|:---:|
| <img src="maps/map1.png" width="260"><br>**Map1**: empty room, one moving block patrolling top to bottom at robot speed | <img src="maps/map2.png" width="260"><br>**Map2**: thin-wall maze | <img src="maps/map3.png" width="260"><br>**Map3**: blocky maze with single-lane corridors |
| <img src="maps/map4.png" width="260"><br>**Map4**: scattered blocks | <img src="maps/map5.png" width="260"><br>**Map5**: zig-zag corridor | <img src="maps/map6.png" width="260"><br>**Map6**: grid of rooms with doorways |

The pictures of the same maps from the original study are kept in `maps/original/` for comparison.

## Folder layout

```
experiments/C1/
├── README.md        this file
├── maps/            mapN.png: top-down renders from the simulation
│   └── original/    the same maps as pictured in the original study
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

### Training

These numbers come from **training**, not from the evaluation protocol.
- They are the trainer's running averages over the last 20k steps, on randomly chosen maps, with the
  policy still sampling its actions.
- The held-out evaluation (step 3 above) has not been run yet. Its numbers are the ones to report.

| Seed | Status | Commit | Steps | Success | Goals reached | Deadlock | Makespan | Robot hits / robot-min | Wall hits / robot-min | Group reward (max 1.5) |
|---|---|---|---|---|---|---|---|---|---|---|
| 1 | trained ([files](training/MapfC1_Base_s1)) | `465df99` | 5.0M | 0.95 | 0.97 | 0.00 | 12.5 s | 0.18 | 1.97 | 1.46 |
| 2 | trained ([files](training/MapfC1_Base_s2)) | `8705381` | 5.0M | 0.95 | 0.97 | 0.02 | 11.1 s | 0.14 | 1.78 | 1.45 |
| 3 | trained ([files](training/MapfC1_Base_s3)) | `0bc6cc4` | 5.0M | 0.95 | 0.98 | 0.00 | 11.3 s | 0.15 | 1.60 | 1.45 |
| 4 | trained ([files](training/MapfC1_Base_s4)) | `fde83bf` | 5.0M | 0.91 | 0.95 | 0.00 | 13.8 s | 0.26 | 1.86 | 1.41 |
| 5 | trained ([files](training/MapfC1_Base_s5)) | `8737735` | 5.0M | 0.91 | 0.95 | 0.02 | 12.5 s | 0.18 | 1.50 | 1.40 |

**All 5 seeds, averaged over each seed's last 10 summaries (last 200k steps)**, mean ± standard deviation
across seeds. This average is steadier than a single final summary:

| Success | Goals reached | Deadlock | Makespan | Robot hits / robot-min | Wall hits / robot-min | Group reward (max 1.5) | Individual reward |
|---|---|---|---|---|---|---|---|
| 0.945 ± 0.006 | 0.972 ± 0.003 | 0.013 ± 0.010 | 11.1 ± 0.4 s | 0.18 ± 0.05 | 1.74 ± 0.19 | 1.445 ± 0.006 | 0.98 ± 0.01 |

The five brains ended within 1.2 points of each other on success (0.940–0.952).

The hit rates are averages over the last 10 summaries (200k steps); the other columns are the final
summary at 5M steps.

**Seed 1 learning curve** (training averages):

| Steps | Success | Group reward | Individual reward | Makespan |
|---|---|---|---|---|
| 0.5M | 0.78 | 1.29 | 0.57 | 32.1 s |
| 1.0M | 0.95 | 1.45 | 0.97 | 13.3 s |
| 2.0M | 0.97 | 1.47 | 0.97 | 11.6 s |
| 3.0M | 0.96 | 1.46 | 0.96 | 10.5 s |
| 4.0M | 0.97 | 1.47 | 1.00 | 9.6 s |
| 5.0M | 0.95 | 1.46 | 0.99 | 12.5 s |

**Seed 2 learning curve** (training averages, no interruptions):

| Steps | Success | Group reward | Individual reward | Makespan |
|---|---|---|---|---|
| 0.5M | 0.89 | 1.38 | 0.72 | 23.8 s |
| 1.0M | 0.95 | 1.45 | 0.81 | 13.1 s |
| 2.0M | 0.94 | 1.44 | 0.93 | 12.5 s |
| 3.0M | 0.94 | 1.44 | 0.94 | 12.0 s |
| 4.0M | 0.98 | 1.48 | 1.02 | 9.6 s |
| 5.0M | 0.95 | 1.45 | 0.98 | 11.1 s |

**Seed 3 learning curve** (training averages, no interruptions):

| Steps | Success | Group reward | Individual reward | Makespan |
|---|---|---|---|---|
| 0.5M | 0.93 | 1.43 | 0.56 | 24.2 s |
| 1.0M | 0.93 | 1.43 | 0.92 | 13.2 s |
| 2.0M | 0.97 | 1.47 | 0.97 | 10.7 s |
| 3.0M | 0.95 | 1.45 | 0.94 | 11.9 s |
| 4.0M | 0.96 | 1.46 | 1.00 | 11.0 s |
| 5.0M | 0.95 | 1.45 | 0.94 | 11.3 s |

**Seed 4 learning curve** (training averages, no interruptions):

| Steps | Success | Group reward | Individual reward | Makespan |
|---|---|---|---|---|
| 0.5M | 0.77 | 1.26 | 0.45 | 32.8 s |
| 1.0M | 0.92 | 1.42 | 0.84 | 14.7 s |
| 2.0M | 0.93 | 1.43 | 0.91 | 12.5 s |
| 3.0M | 0.95 | 1.45 | 0.98 | 11.3 s |
| 4.0M | 0.94 | 1.44 | 0.99 | 11.4 s |
| 5.0M | 0.91 | 1.41 | 0.96 | 13.8 s |

Seed 4's last summary (0.91 success) is lower than its usual level: averaged over its last 10 summaries
it is 0.94 success, 11.5 s makespan and 1.44 group reward, in line with the other seeds. A single
20k-step summary covers only a few hundred episodes, so it moves by a few points between summaries.

**Seed 5 learning curve** (training averages, no interruptions):

| Steps | Success | Group reward | Individual reward | Makespan |
|---|---|---|---|---|
| 0.5M | 0.90 | 1.41 | 0.79 | 22.7 s |
| 1.0M | 0.91 | 1.41 | 0.82 | 16.2 s |
| 2.0M | 0.93 | 1.43 | 0.94 | 12.4 s |
| 3.0M | 0.93 | 1.43 | 0.92 | 11.4 s |
| 4.0M | 0.95 | 1.45 | 0.97 | 11.2 s |
| 5.0M | 0.91 | 1.40 | 0.93 | 12.5 s |

All five seeds learned most of the task in the first 1M steps. After that, the robots kept getting faster
(makespan 13 s → 10–12 s) without losing success.

**Seed 1 was interrupted once.**
- The PC was powered off at 1.96M steps (02:37, 16 Dec 2026).
- Training resumed from the 1.5M checkpoint at 10:01 and finished at 5M steps (12:33).
- In `scalars.csv`:
  - segment 0 is the first start;
  - segment 1 is the resume;
  - segment 0's steps after 1.5M were trained again in segment 1 and should be ignored.
- Both run records are in [run_records](training/MapfC1_Base_s1/run_records). The first one has
  no end time, because of the power-off.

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
