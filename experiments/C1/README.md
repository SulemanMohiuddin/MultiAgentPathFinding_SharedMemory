# C1: no communication, on the six base maps

C1 is the baseline condition:
- Two robots share one policy, trained with MA-POCA on the six maps of the original study.
- The robots do not communicate. Each acts only on what it senses itself: its own goal, its range
  sensor and the path guidance.
- After training, each model is evaluated with three goal-assignment rules: random, greedy and
  Hungarian.

The full method is in [Docs/MAPFv2-method.md](../../Docs/MAPFv2-method.md). Section numbers below (§)
refer to it.

**Status: done.** 5 seeds trained (5 × 10⁶ steps each) and evaluated on 3,600 episodes.

| Assignment rule | Success | Makespan | Robot hits / robot-min |
|---|---|---|---|
| Random (C1) | 0.942 [0.938, 0.948] | 10.8 s | 0.12 |
| Greedy | 0.896 [0.889, 0.903] | 12.9 s | 0.14 |
| **Hungarian** | **0.968** [0.962, 0.972] | **8.6 s** | **0.04** |

Mean over 5 training seeds, with 95% bootstrap confidence intervals. Details are in
[Results](#3-results).

**Contents**
1. [Setup](#1-setup): what is held fixed, the maps, the robot, observations and rewards
2. [Training](#2-training): configuration, how to run, the five runs, learning curves
3. [Results](#3-results): evaluation protocol, results, by model, by map, failures, caveats
4. [Files and reproduction](#4-files-and-reproduction)

---

## 1. Setup

| Setting | Value |
|---|---|
| Robots per arena | 2, for the whole run (no curriculum to 4 robots in C1) |
| Policy | one shared policy (behaviour `Robot`, parameter sharing), MA-POCA, MLP 2 × 256, no LSTM |
| Communication | none (`comm_mode 0`): the neighbour buffer is empty |
| Maps | the six base maps below; every training episode picks one at random (`legacy_map 0`) |
| Goals | one per robot (one-shot), assigned at random during training (`assigner 0`) |
| Episode | at most 60 s; ends early on success, or after 12 s without any robot making progress (deadlock) |
| Training budget | 5 × 10⁶ steps per seed, 5 seeds (1–5), same budget for every seed |
| Training seed | sets the network's starting weights **and** the simulation's episodes (map order, spawns, goals) (§1) |
| Evaluation seed | seed 0: every model and every assignment rule faces the same 240 test episodes |
| Config | [config/MAPFv2_C1_BaseMaps.yaml](../../config/MAPFv2_C1_BaseMaps.yaml) |

**What C1 tests.** The same six maps are used for training and evaluation. What is new at evaluation
is the start and goal positions, which come from the evaluation seed. So C1 measures how well the
original study **replicates**, not how well the policy copes with new maps. Generalisation is tested
on held-out generated maps in the later conditions.

### 1.1 Maps

These images are top-down renders from the simulation, captured by the built player itself.
- What they show:
  - grey: walls;
  - red and blue spheres: the 2 robots;
  - discs: each robot's goal, in the robot's colour;
  - orange (Map1): the moving block.
- When: robots and goals as placed by evaluation seed 1, 1.5 s into the episode.
- Scale: the original study's maps scaled ×1.35, so the robots fit the corridors in the same
  proportion as before (§1.2). Each is about 17 m × 17 m.
- To re-capture after the simulation changes (rebuild the player first):
  `.\mapf_tools\capture_maps.ps1`

| | | |
|:---:|:---:|:---:|
| <img src="maps/map1.png" width="260"><br>**Map1**: empty room, one moving block patrolling top to bottom at robot speed | <img src="maps/map2.png" width="260"><br>**Map2**: thin-wall maze | <img src="maps/map3.png" width="260"><br>**Map3**: blocky maze with single-lane corridors |
| <img src="maps/map4.png" width="260"><br>**Map4**: scattered blocks | <img src="maps/map5.png" width="260"><br>**Map5**: zig-zag corridor | <img src="maps/map6.png" width="260"><br>**Map6**: grid of rooms with doorways |

The pictures of the same maps from the original study are kept in `maps/original/` for comparison.

### 1.2 Robot and actions (§2)

- A disc 0.7 m across.
- Forward speed 2 m/s, reverse 1 m/s, turning 180°/s.
- One decision every 0.1 s (5 physics steps of 0.02 s); the action is repeated in between.
- Two discrete action branches:
  - move ∈ {stay, forward, reverse};
  - turn ∈ {none, left, right}.
- A robot within 0.45 m of its goal has arrived. It then parks: it stops taking decisions and is
  not penalised if another robot hits it.

### 1.3 Observations (§3)

| Input | Contents |
|---|---|
| Vector, 12 floats | has goal; goal position and straight-line distance; shortest-path distance; direction to a look-ahead point up to 3 m along the shortest path; own velocity and turn rate; time elapsed; delay-fault flag (always 0 in C1) |
| Range sensor | 13 rays at 30° spacing over the full circle, 6 m long; each reports wall / robot / moving block and the distance |
| Neighbours | empty in C1 (in later conditions: up to 8 nearby robots' positions, velocities and planned waypoints) |

### 1.4 Rewards (§5)

Each robot's own reward:

| Event | Reward |
|---|---|
| Reaches its goal | +1, once |
| Progress along its shortest path | +0.02 per 1.5 m gained (negative if it moves away) |
| Time | −0.001 per decision, until it parks |
| Hits the other robot | −0.3 per contact |
| Hits a wall | −0.1 per contact |
| Hits the moving block (Map1) | −0.3 per contact |

Group reward, shared by both robots (MA-POCA):
- +0.5 each time a robot reaches its goal;
- +0.5 more when both have arrived.

The maximum is therefore 1.5 per episode.

---

## 2. Training

### 2.1 Trainer configuration

| Parameter | Value |
|---|---|
| Trainer | MA-POCA (`poca`) |
| Network | 2 layers × 256 units, inputs not normalised |
| Learning rate | 3 × 10⁻⁴, decaying linearly to 0 |
| Batch / buffer | 1,024 / 20,480 |
| Epochs per update | 3 |
| ε (clip) / β (entropy) / λ (GAE) / γ (discount) | 0.2 / 5 × 10⁻³ / 0.95 / 0.99 |
| Time horizon | 128 |
| Steps | 5 × 10⁶ per seed |
| Checkpoints | every 5 × 10⁵ steps, the last 10 kept |
| Summaries | every 20,000 steps |
| Parallelism | the headless player, 4 copies (`--num-envs 4`), 8 arenas each: 32 arenas, 64 robots |

### 2.2 How to run

**1. Train one seed** (repeat for seeds 1–5). Commit first: the script refuses to start with
uncommitted changes. It writes a run record (commit, config hash, seed, command, software versions)
to `runs/`.

```powershell
.\mapf_tools\train.ps1 -Config config\MAPFv2_C1_BaseMaps.yaml -RunId MapfC1_Base_s1 -Seed 1 -Build -NumEnvs 4
```

- To continue an interrupted run, use `-Resume` instead of starting again.
- `-Force` starts again from scratch over an existing run.

**2. Keep the run** in this folder, then commit it:

```powershell
venv\Scripts\python.exe mapf_tools\collect_run.py MapfC1_Base_s1 --dest experiments\C1\training
```

### 2.3 The five runs

| Seed | Commit | Started | Wall-clock | Files |
|---|---|---|---|---|
| 1 | `465df99` | 16 Dec 2026, 01:17 | 3 h 51 min (in two parts: 1 h 20 min, then 2 h 31 min; see below) | [training/MapfC1_Base_s1](training/MapfC1_Base_s1) |
| 2 | `8705381` | 16 Dec 2026, 13:04 | 3 h 43 min | [training/MapfC1_Base_s2](training/MapfC1_Base_s2) |
| 3 | `0bc6cc4` | 16 Dec 2026, 17:28 | 4 h 01 min | [training/MapfC1_Base_s3](training/MapfC1_Base_s3) |
| 4 | `fde83bf` | 16 Dec 2026, 22:11 | 4 h 15 min | [training/MapfC1_Base_s4](training/MapfC1_Base_s4) |
| 5 | `8737735` | 17 Dec 2026, 13:13 | 3 h 56 min | [training/MapfC1_Base_s5](training/MapfC1_Base_s5) |

- **Same code for all five.** The commits differ, but none of the changes between them touch the
  simulation (`Assets/`), the config or the training script. Only the run-collection script and the
  READMEs changed. Every run has the same config hash (`95b2a06a92b4…`).
- **Speed:** about 350 steps per second, roughly 4 hours per seed.
- **Seed 1 was interrupted once:**
  - The PC was powered off at 1.96M steps (02:37, 16 Dec).
  - Training resumed from the 1.5M checkpoint at 10:01 and finished at 5M steps (12:33).
  - In its `scalars.csv`, segment 0 is the first start and segment 1 the resume. Segment 0's steps
    after 1.5M were trained again in segment 1, so ignore them.
  - Both run records are in [run_records](training/MapfC1_Base_s1/run_records). The first has no end
    time because of the power-off.

### 2.4 Training results

These are the trainer's running averages during training: on randomly chosen maps, with the policy
still sampling its actions. They show that learning worked. The [evaluation](#3-results) numbers
are the ones to report.

**Each seed at the end of training** (the last 10 summaries, i.e. the last 200k steps):

| Seed | Success | Goals reached | Deadlock | Makespan | Robot hits / robot-min | Wall hits / robot-min | Group reward (max 1.5) | Individual reward |
|---|---|---|---|---|---|---|---|---|
| 1 | 0.940 | 0.970 | 0.011 | 11.4 s | 0.18 | 1.97 | 1.440 | 0.98 |
| 2 | 0.949 | 0.973 | 0.029 | 10.5 s | 0.14 | 1.78 | 1.449 | 1.00 |
| 3 | 0.952 | 0.976 | 0.005 | 11.0 s | 0.15 | 1.60 | 1.452 | 0.99 |
| 4 | 0.944 | 0.972 | 0.006 | 11.5 s | 0.26 | 1.86 | 1.444 | 0.97 |
| 5 | 0.940 | 0.969 | 0.014 | 11.2 s | 0.18 | 1.50 | 1.439 | 0.98 |
| **Mean ± sd** | **0.945 ± 0.006** | **0.972 ± 0.003** | **0.013 ± 0.010** | **11.1 ± 0.4 s** | **0.18 ± 0.05** | **1.74 ± 0.19** | **1.445 ± 0.006** | **0.98 ± 0.01** |

The five models ended within 1.2 points of each other on success (0.940–0.952).

**Learning curves: success rate by seed**

| Steps | Seed 1 | Seed 2 | Seed 3 | Seed 4 | Seed 5 |
|---|---|---|---|---|---|
| 0.1M | 0.00 | 0.00 | 0.00 | 0.00 | 0.00 |
| 0.5M | 0.78 | 0.89 | 0.93 | 0.77 | 0.89 |
| 1.0M | 0.95 | 0.95 | 0.93 | 0.92 | 0.91 |
| 2.0M | 0.97 | 0.94 | 0.97 | 0.93 | 0.93 |
| 3.0M | 0.96 | 0.94 | 0.95 | 0.95 | 0.93 |
| 4.0M | 0.97 | 0.98 | 0.96 | 0.94 | 0.95 |
| 5.0M | 0.95 | 0.95 | 0.95 | 0.91 | 0.91 |

**Learning curves: makespan by seed**

| Steps | Seed 1 | Seed 2 | Seed 3 | Seed 4 | Seed 5 |
|---|---|---|---|---|---|
| 0.5M | 32.1 s | 23.8 s | 24.2 s | 32.8 s | 22.7 s |
| 1.0M | 13.3 s | 13.1 s | 13.2 s | 14.7 s | 16.2 s |
| 2.0M | 11.6 s | 12.5 s | 10.7 s | 12.5 s | 12.4 s |
| 3.0M | 10.5 s | 12.0 s | 11.9 s | 11.3 s | 11.4 s |
| 4.0M | 9.6 s | 9.6 s | 11.0 s | 11.4 s | 11.2 s |
| 5.0M | 12.5 s | 11.1 s | 11.3 s | 13.8 s | 12.5 s |

**Learning curves: group reward (max 1.5) / individual reward by seed**

| Steps | Seed 1 | Seed 2 | Seed 3 | Seed 4 | Seed 5 |
|---|---|---|---|---|---|
| 0.5M | 1.29 / 0.57 | 1.38 / 0.72 | 1.43 / 0.56 | 1.26 / 0.45 | 1.41 / 0.79 |
| 1.0M | 1.45 / 0.97 | 1.45 / 0.81 | 1.43 / 0.92 | 1.42 / 0.84 | 1.41 / 0.82 |
| 2.0M | 1.47 / 0.97 | 1.44 / 0.93 | 1.47 / 0.97 | 1.43 / 0.91 | 1.43 / 0.94 |
| 3.0M | 1.46 / 0.96 | 1.44 / 0.94 | 1.45 / 0.94 | 1.45 / 0.98 | 1.43 / 0.92 |
| 4.0M | 1.47 / 1.00 | 1.48 / 1.02 | 1.46 / 1.00 | 1.44 / 0.99 | 1.45 / 0.97 |
| 5.0M | 1.46 / 0.99 | 1.45 / 0.98 | 1.45 / 0.94 | 1.41 / 0.96 | 1.40 / 0.93 |

What the curves show:
- No episode succeeded in the first ~100k steps; the reward was negative.
- Every seed learned most of the task between 0.2M and 1M steps.
- After that, success stayed at 0.91–0.98 while the robots got faster: makespan fell from 13–16 s at
  1M steps to 10–12 s.
- Single summaries move by a few points, because each covers only a few hundred episodes. Seeds 4
  and 5 end at 0.91, but their last-200k averages (0.94) match the other seeds.
- All curves are in each run's `scalars.csv` (every TensorBoard scalar, every 20k steps).

---

## 3. Results

### 3.1 Evaluation protocol

- **Models:** the 5 final models (`Robot.onnx`), frozen.
- **Assignment rules**, each used once per model:
  - random (`assigner 0`): how the models were trained;
  - greedy (`assigner 1`): repeatedly gives the closest remaining robot–goal pair;
  - Hungarian (`assigner 2`): the assignment with the shortest total path.
  - Path length for greedy and Hungarian is counted in up/down/left/right steps on the planning grid.
- **Episodes:** 240 per model and rule, 40 per map, all on evaluation seed 0. Every model and rule
  faces exactly the same start and goal positions.
- **Total:** 5 models × 3 rules × 240 = **3,600 episodes**, run at commit `904b199`.
- **Reproducible:** re-running an evaluation gives identical results. Checked: two repeat runs of
  model 1 with Hungarian matched the stored run on all 240 episodes.
- **Statistics:** the unit of replication is the training seed.
  - mean over the 5 models;
  - 95% bootstrap confidence interval (10,000 resamples) and interquartile mean;
  - Welch's t-test against random assignment, with Holm correction across all comparisons.

How to run it:

```powershell
# import the five models and rebuild the player (no editor window)
& "D:\2022.3.45f1\Editor\Unity.exe" -batchmode -quit -projectPath . -executeMethod MapfV2.EditorTools.MapfBuilder.ImportModelsAndBuild -logFile import_build.log

# 5 models x 3 assignment rules, 240 episodes each
$names = @{0='C1_random'; 1='C1_greedy'; 2='C1_hungarian'}
foreach ($seed in 1..5) { foreach ($a in 0,1,2) { .\mapf_tools\run_eval.ps1 -Condition $names[$a] -Assigner $a -CommMode 0 -RobotModel "MapfC1_Base_s$($seed)_Robot" -NumRobots 2 -Episodes 240 -EvalSeeds 0 -MapType 5 -LegacyMap 0 -LogDir experiments\C1\eval } }

# statistics
venv\Scripts\python.exe mapf_tools\analyze_eval.py --logs experiments\C1\eval --baseline C1_random --out experiments\C1\eval\analysis
```

The import can also be done in Unity: *Tools > MAPF v2 > Import Trained Models from results*, save the
scene, then *Build Player*.

### 3.2 Main results

| Assignment | Success | Goals reached | Makespan | Sum of costs / free-flow | Throughput (goals/min) | Robot hits / robot-min | Wall hits / robot-min | Deadlock |
|---|---|---|---|---|---|---|---|---|
| Random (C1) | 0.942 [0.938, 0.948] | 0.971 | 10.8 s [10.6, 11.0] | 1.19 | 19.2 | 0.12 | 1.53 | 0.010 |
| Greedy | 0.896 [0.889, 0.903] | 0.948 | 12.9 s [12.2, 13.4] | 1.32 | 20.1 | 0.14 | 1.72 | 0.014 |
| **Hungarian** | **0.968** [0.962, 0.972] | **0.984** | **8.6 s** [8.4, 8.9] | **1.09** | **22.4** | **0.04** | 1.41 | 0.005 |

- Sum of costs / free-flow: total arrival time divided by the time the robots would need alone at
  full speed (1.0 = no delay at all).
- Full tables, with interquartile means and every test: [eval/analysis/results.md](eval/analysis/results.md).

**Tests against random assignment** (Welch over the 5 seeds, Holm-corrected):

| | Success | Makespan | Sum of costs / free-flow | Throughput | Robot hits / robot-min |
|---|---|---|---|---|---|
| Hungarian − random | +0.026 (p = 0.005) | −2.2 s (p < 0.001) | −0.10 (p < 0.001) | +3.3 (p < 0.001) | −0.08 (p = 0.08, n.s.) |
| Greedy − random | −0.046 (p < 0.001) | +2.1 s (p = 0.03) | +0.13 (p = 0.04) | +0.9 (p = 0.002) | +0.03 (n.s.) |

- Wall hits and deadlock rates do not differ significantly between the rules.
- The "assignment cost / optimal" test in the full table has no variance across seeds: the
  assignment depends only on the episode, not on the trained model. Ignore its p-value.

### 3.3 By model

Success / makespan of each trained model:

| Model | Random | Greedy | Hungarian |
|---|---|---|---|
| Seed 1 | 0.938 / 11.1 s | 0.904 / 12.8 s | 0.971 / 8.5 s |
| Seed 2 | 0.938 / 10.4 s | 0.904 / 11.5 s | 0.975 / 8.3 s |
| Seed 3 | 0.942 / 10.8 s | 0.892 / 13.3 s | 0.958 / 9.0 s |
| Seed 4 | 0.954 / 10.7 s | 0.896 / 13.1 s | 0.971 / 8.5 s |
| Seed 5 | 0.938 / 11.1 s | 0.883 / 13.6 s | 0.963 / 8.9 s |

The ranking Hungarian > random > greedy holds for every one of the five models.

### 3.4 By map

Success / makespan (mean over the 5 models, 200 episodes per cell):

| Map | Random | Greedy | Hungarian |
|---|---|---|---|
| Map1 (empty room, moving block) | 1.00 / 5.6 s | 1.00 / 5.5 s | 1.00 / 4.9 s |
| Map2 (thin maze) | 0.87 / 15.2 s | 0.77 / 19.1 s | 0.93 / 11.2 s |
| Map3 (blocky maze) | 0.87 / 17.6 s | 0.77 / 22.2 s | 0.92 / 13.8 s |
| Map4 (scattered blocks) | 1.00 / 5.8 s | 0.98 / 7.0 s | 1.00 / 5.4 s |
| Map5 (zig-zag) | 0.97 / 10.4 s | 0.95 / 11.6 s | 0.99 / 8.5 s |
| Map6 (rooms) | 0.95 / 10.3 s | 0.92 / 11.8 s | 0.98 / 8.0 s |

- The open maps (Map1, Map4) are nearly solved by every rule.
- The mazes (Map2, Map3) are where most failures happen and where the assignment rule matters most.

### 3.5 How episodes fail

| Assignment | Failed episodes (of 1,200) | Ended by deadlock (12 s without progress) | Ran out of time (60 s) |
|---|---|---|---|
| Random | 70 | 12 | 58 |
| Greedy | 125 | 17 | 108 |
| Hungarian | 39 | 6 | 33 |

Most failures are time-outs, not deadlocks: the robots keep moving but one of them does not reach its
goal within 60 s.

### 3.6 Compared with the scripted path-follower

A scripted robot follows its shortest path and never coordinates with the other robot. It was run
as a pipeline check before training (2 robots, 16 episodes per map, evaluation seed 1).

| Map | Scripted success | Scripted makespan | Learned, random assignment | Learned, Hungarian |
|---|---|---|---|---|
| Map1 | 1.00 | 5.8 s | 1.00 / 5.6 s | 1.00 / 4.9 s |
| Map2 | 0.81 | 11.3 s | 0.87 / 15.2 s | 0.93 / 11.2 s |
| Map3 | 0.50 | 20.0 s | 0.87 / 17.6 s | 0.92 / 13.8 s |
| Map4 | 1.00 | 6.8 s | 1.00 / 5.8 s | 1.00 / 5.4 s |
| Map5 | 0.94 | 10.6 s | 0.97 / 10.4 s | 0.99 / 8.5 s |
| Map6 | 0.88 | 11.6 s | 0.95 / 10.3 s | 0.98 / 8.0 s |

- The learned policy succeeds more often on every map, most of all on Map3 (0.87 against 0.50), where
  scripted robots block each other in single-lane corridors (44% of their Map3 episodes deadlocked).
- Treat this as a rough comparison: the scripted check used a different evaluation seed and only 16
  episodes per map.

### 3.7 Caveats

**Why greedy is worse than random.**
- Assignment cost is the path length on a 4-connected grid (up/down/left/right steps). On that
  measure, crossing and non-crossing assignments often cost the same.
- Random assignment matched the minimum cost in 71% of episodes, not the 50% expected with 2 robots.
  That points to a tie in roughly 40% of episodes.
- Greedy matched the minimum cost in 83% of episodes but still did worse. Its nearest-pair-first rule
  tends to break ties towards paths that cross, and it had about 3× Hungarian's robot–robot contacts
  per episode (0.11 vs 0.03).
- So Hungarian's lead over greedy partly reflects how ties are broken, not only total distance.
- Decision (18 Dec 2026): the cost stays on the 4-connected grid for all conditions, so every
  condition is assigned the same way and stays comparable with these C1 numbers. Report the tie
  effect as a limitation of the greedy and Hungarian baselines.

**Training vs evaluation.** Random assignment is how the models were trained. Its evaluation success
(0.942) matches the training average (0.945), so the training numbers were not inflated.

**Replication, not generalisation.** The evaluation maps are the training maps; only the starts and
goals are new. See [Setup](#1-setup).

---

## 4. Files and reproduction

```
experiments/C1/
├── README.md                    this file
├── maps/                        mapN.png: top-down renders from the simulation
│   └── original/                the same maps as pictured in the original study
├── training/
│   └── MapfC1_Base_s<seed>/     one folder per training seed
│       ├── Robot.onnx           final shared policy (the model that was evaluated)
│       ├── checkpoints/         the models saved every 500k steps (Robot-<step>.onnx)
│       ├── configuration.yaml   the exact trainer configuration ML-Agents used
│       ├── run_records/         commit, config hash, seed, command, software versions, start/end
│       ├── console/             the trainer's console output
│       ├── scalars.csv          every training curve (behavior, segment, tag, step, wall_time, value)
│       └── summary.json         final value of the main curves
└── eval/
    ├── C1_<rule>_seed0_*.csv    one file per evaluation run, one row per episode (44 columns, §8)
    └── analysis/                results.md, summary.csv and tests.csv from analyze_eval.py
```

- One record per evaluation run is in [runs/](../../runs) (`eval_C1_*.json`): commit, model, rule,
  settings and software versions.
- PyTorch checkpoints (`.pt`) and TensorBoard event files stay in `results/`, which is not in git.
- The five models used for evaluation are also in `Assets/MAPFv2/Models/` (`MapfC1_Base_s<seed>_Robot.onnx`).

**Software:** Unity 2022.3.45f1, ML-Agents Unity package 2.0.1, mlagents 0.30.0 (Python 3.9), PyTorch
2.5.1 (CPU).

**Hardware:** Intel Core i5-10400F (6 cores, 12 threads), 16 GB RAM, Windows 11. Training ran on the
CPU; the RTX 4070 was not used.
