<div align="center">

# C1 · No Communication on the Six Base Maps

**Baseline condition of the MAPF v2 study: two robots, one shared MA-POCA policy, no communication**

![Status](https://img.shields.io/badge/status-complete-2ea44f)
![Seeds](https://img.shields.io/badge/training_seeds-5-blue)
![Steps](https://img.shields.io/badge/steps-5M_per_seed-blue)
![Episodes](https://img.shields.io/badge/evaluation_episodes-3%2C600-blue)
![Unity](https://img.shields.io/badge/Unity-2022.3.45f1-black)
![ML-Agents](https://img.shields.io/badge/ML--Agents-0.30.0-orange)

[Overview](#overview) · [Setup](#1-setup) · [Training](#2-training) · [Results](#3-results) · [Files](#4-files-and-reproduction)

</div>

---

## Overview

C1 is the floor that every later condition is measured against.
- **Policy.** Two robots share one policy, trained with MA-POCA on the six maps of the original study.
- **No communication.** Each robot acts only on what it senses itself: its own goal, its range sensor
  and the path guidance.
- **Assignment.** After training, each frozen policy is evaluated with three goal-assignment rules:
  random, greedy and Hungarian.

```mermaid
flowchart LR
    A["<b>6 base maps</b>"] --> B["<b>Training</b><br/>MA-POCA<br/>5 seeds × 5M steps"]
    B --> C["<b>5 frozen<br/>policies</b>"]
    C --> D["<b>Evaluation</b><br/>random · greedy · Hungarian<br/>240 episodes each"]
    D --> E["<b>Statistics</b><br/>95% bootstrap CI<br/>Welch + Holm"]
```

### Key results

| Assignment rule | Success rate | Makespan | Robot–robot hits / robot-min |
|:--|:--:|:--:|:--:|
| Random *(C1 baseline)* | 0.942 &nbsp;<sub>[0.938, 0.948]</sub> | 10.8 s | 0.12 |
| Greedy | 0.896 &nbsp;<sub>[0.889, 0.903]</sub> | 12.9 s | 0.14 |
| **Hungarian** | **0.968** &nbsp;<sub>[0.962, 0.972]</sub> | **8.6 s** | **0.04** |

<sub>Mean over 5 training seeds, 240 episodes per seed and rule. Brackets: 95% bootstrap confidence interval.</sub>

> [!IMPORTANT]
> - **Hungarian assignment is significantly better than random:** +2.6 points success, 2.2 s faster
>   (Welch, Holm-corrected, p ≤ 0.005).
> - **Greedy is significantly worse than random**, largely because of how it breaks ties
>   (see [Caveats](#37-caveats)).
> - **The five seeds agree closely:** training success 0.945 ± 0.006.

The full method is in [Docs/MAPFv2-method.md](../../Docs/MAPFv2-method.md); **§** numbers below refer to it.

---

## 1. Setup

| Setting | Value |
|:--|:--|
| **Robots** | 2 per arena, for the whole run (no curriculum to 4 robots in C1) |
| **Policy** | one shared policy (behaviour `Robot`, parameter sharing) · MA-POCA · MLP 2 × 256 · no LSTM |
| **Communication** | none (`comm_mode 0`): the neighbour buffer is empty |
| **Maps** | the six base maps; every training episode picks one at random (`legacy_map 0`) |
| **Goals** | one per robot (one-shot), assigned at random during training (`assigner 0`) |
| **Episode end** | success · 12 s without any robot making progress (deadlock) · 60 s time limit |
| **Budget** | 5 × 10⁶ steps per seed · 5 seeds (1–5) |
| **Training seed** | sets the network's initial weights **and** the simulation's episodes (map order, spawns, goals) (§1) |
| **Evaluation seed** | seed 0: every model and every rule faces the same 240 test episodes |
| **Config** | [`config/MAPFv2_C1_BaseMaps.yaml`](../../config/MAPFv2_C1_BaseMaps.yaml) |

> [!NOTE]
> **C1 tests replication, not generalisation.** Training and evaluation use the same six maps. What
> is new at evaluation is the start and goal positions, which come from the evaluation seed.
> Generalisation to unseen maps is tested on generated maps in the later conditions.

### 1.1 Maps

<table>
  <tr>
    <td align="center" width="33%"><img src="maps/map1.png" width="250"><br><b>Map1</b> · empty room<br><sub>one block patrols top to bottom at robot speed</sub></td>
    <td align="center" width="33%"><img src="maps/map2.png" width="250"><br><b>Map2</b> · thin-wall maze</td>
    <td align="center" width="33%"><img src="maps/map3.png" width="250"><br><b>Map3</b> · blocky maze<br><sub>single-lane corridors</sub></td>
  </tr>
  <tr>
    <td align="center"><img src="maps/map4.png" width="250"><br><b>Map4</b> · scattered blocks</td>
    <td align="center"><img src="maps/map5.png" width="250"><br><b>Map5</b> · zig-zag corridor</td>
    <td align="center"><img src="maps/map6.png" width="250"><br><b>Map6</b> · grid of rooms<br><sub>connected by doorways</sub></td>
  </tr>
</table>

<sub>Top-down renders captured by the built player: walls grey, robots as red and blue spheres, goals as discs in
the robot's colour, the moving block orange. Robots and goals as placed by evaluation seed 1, 1.5 s into the
episode.</sub>

- **Size:** each map is about 17 m × 17 m: the original study's maps scaled ×1.35, so the robots fit
  the corridors in the same proportion as before (§1.2).
- **Original pictures:** kept in [`maps/original/`](maps/original) for comparison.
- **Re-capture:** after changing the simulation, rebuild the player and run
  `.\mapf_tools\capture_maps.ps1`.

### 1.2 Robot and actions (§2)

| Property | Value |
|:--|:--|
| **Body** | disc, 0.7 m across |
| **Speed** | 2 m/s forward · 1 m/s reverse · 180°/s turning |
| **Decisions** | every 0.1 s (5 physics steps of 0.02 s); the action is repeated in between |
| **Actions** | two discrete branches: move ∈ {stay, forward, reverse} × turn ∈ {none, left, right} |
| **Arrival** | within 0.45 m of the goal. The robot then parks: no more decisions, no penalty if hit |

### 1.3 Observations (§3)

| Input | Contents |
|:--|:--|
| **Vector** (12 floats) | has goal · goal position and straight-line distance · shortest-path distance · direction to a look-ahead point up to 3 m along the shortest path · own velocity and turn rate · time elapsed · delay-fault flag (always 0 in C1) |
| **Range sensor** | 13 rays at 30° spacing over the full circle, 6 m long; each reports wall / robot / moving block and the distance |
| **Neighbours** | empty in C1. In later conditions: up to 8 nearby robots' positions, velocities and planned waypoints |

### 1.4 Rewards (§5)

<table>
<tr><th>Individual reward (each robot)</th><th>Group reward (shared, MA-POCA)</th></tr>
<tr valign="top"><td>

| Event | Reward |
|:--|--:|
| Reaches its goal | **+1** (once) |
| Progress along its shortest path | +0.02 per 1.5 m |
| Time, until it parks | −0.001 per decision |
| Hits the other robot | −0.3 per contact |
| Hits a wall | −0.1 per contact |
| Hits the moving block | −0.3 per contact |

</td><td>

| Event | Reward |
|:--|--:|
| A robot reaches its goal | **+0.5** |
| Both robots have arrived | **+0.5** |
| **Maximum per episode** | **1.5** |

</td></tr>
</table>

Moving away from the goal makes the progress term negative.

---

## 2. Training

### 2.1 Trainer configuration

| Parameter | Value | | Parameter | Value |
|:--|:--|:-:|:--|:--|
| Trainer | MA-POCA (`poca`) | | Time horizon | 128 |
| Network | 2 × 256, inputs not normalised | | Steps | 5 × 10⁶ per seed |
| Learning rate | 3 × 10⁻⁴, linear decay to 0 | | Checkpoints | every 500k steps, last 10 kept |
| Batch / buffer | 1,024 / 20,480 | | Summaries | every 20k steps |
| Epochs per update | 3 | | Environments | 4 headless players × 8 arenas |
| ε · β · λ · γ | 0.2 · 5 × 10⁻³ · 0.95 · 0.99 | | Robots in parallel | 32 arenas × 2 = 64 |

### 2.2 How to run

**Step 1. Train one seed**, and repeat for seeds 1–5:

```powershell
.\mapf_tools\train.ps1 -Config config\MAPFv2_C1_BaseMaps.yaml -RunId MapfC1_Base_s1 -Seed 1 -Build -NumEnvs 4
```

**Step 2. Keep the run** in this folder, then commit it:

```powershell
venv\Scripts\python.exe mapf_tools\collect_run.py MapfC1_Base_s1 --dest experiments\C1\training
```

> [!TIP]
> - Commit before training. The script refuses to start with uncommitted changes, and it writes a
>   run record (commit, config hash, seed, command, software versions) to `runs/`.
> - To continue an interrupted run, use `-Resume`.
> - To start again from scratch over an existing run, use `-Force`.

### 2.3 Training runs

| Seed | Commit | Started | Wall-clock | Files |
|:-:|:-:|:--|:--|:--|
| 1 | `465df99` | 16 Dec 2026, 01:17 | 3 h 51 min ¹ | [`MapfC1_Base_s1`](training/MapfC1_Base_s1) |
| 2 | `8705381` | 16 Dec 2026, 13:04 | 3 h 43 min | [`MapfC1_Base_s2`](training/MapfC1_Base_s2) |
| 3 | `0bc6cc4` | 16 Dec 2026, 17:28 | 4 h 01 min | [`MapfC1_Base_s3`](training/MapfC1_Base_s3) |
| 4 | `fde83bf` | 16 Dec 2026, 22:11 | 4 h 15 min | [`MapfC1_Base_s4`](training/MapfC1_Base_s4) |
| 5 | `8737735` | 17 Dec 2026, 13:13 | 3 h 56 min | [`MapfC1_Base_s5`](training/MapfC1_Base_s5) |

<sub>¹ Interrupted once: 1 h 20 min, then 2 h 31 min after a resume (see below). Throughput was about 350 steps/s.</sub>

- **Same code for all five.** The commits differ, but no change between them touches the simulation,
  the config or the training script; only the collection script and the READMEs changed.
- **Same config.** Every run has the same config hash, `95b2a06a92b4…`.

> [!WARNING]
> **Seed 1 was interrupted by a power-off at 1.96M steps** (02:37, 16 Dec). It resumed from the
> 1.5M checkpoint at 10:01 and finished at 5M steps (12:33).
> - In its `scalars.csv`, **segment 0** is the first start and **segment 1** the resume.
> - Segment 0's steps after 1.5M were trained again in segment 1, so ignore them.
> - Both run records are in [`run_records/`](training/MapfC1_Base_s1/run_records). The first has no
>   end time because of the power-off.

### 2.4 Training results

> [!NOTE]
> These are the trainer's running averages: random maps, with the policy still sampling its actions.
> They show that learning worked. **Report the [evaluation results](#3-results).**

**End of training**, averaged over the last 10 summaries (the last 200k steps):

| Seed | Success | Goals reached | Deadlock | Makespan | Robot hits / robot-min | Wall hits / robot-min | Group reward | Individual reward |
|:-:|:-:|:-:|:-:|:-:|:-:|:-:|:-:|:-:|
| 1 | 0.940 | 0.970 | 0.011 | 11.4 s | 0.18 | 1.97 | 1.440 | 0.98 |
| 2 | 0.949 | 0.973 | 0.029 | 10.5 s | 0.14 | 1.78 | 1.449 | 1.00 |
| 3 | 0.952 | 0.976 | 0.005 | 11.0 s | 0.15 | 1.60 | 1.452 | 0.99 |
| 4 | 0.944 | 0.972 | 0.006 | 11.5 s | 0.26 | 1.86 | 1.444 | 0.97 |
| 5 | 0.940 | 0.969 | 0.014 | 11.2 s | 0.18 | 1.50 | 1.439 | 0.98 |
| **Mean ± sd** | **0.945 ± 0.006** | **0.972 ± 0.003** | **0.013 ± 0.010** | **11.1 ± 0.4 s** | **0.18 ± 0.05** | **1.74 ± 0.19** | **1.445 ± 0.006** | **0.98 ± 0.01** |

<sub>The group reward's maximum is 1.5.</sub>

**Learning curves** (mean of the 5 seeds):

```mermaid
xychart-beta
    title "Training success rate (mean of 5 seeds)"
    x-axis "Training steps (millions)" ["0.1", "0.5", "1", "2", "3", "4", "5"]
    y-axis "Success rate" 0 --> 1
    line [0.00, 0.85, 0.93, 0.95, 0.95, 0.96, 0.93]
```

```mermaid
xychart-beta
    title "Training makespan in seconds (mean of 5 seeds)"
    x-axis "Training steps (millions)" ["0.5", "1", "2", "3", "4", "5"]
    y-axis "Makespan (s)" 0 --> 30
    line [27.1, 14.1, 11.9, 11.4, 10.6, 12.2]
```

<sub>The x-axis points are unevenly spaced.</sub>

- **Start:** no episode succeeded in the first ~100k steps, and the reward was negative.
- **Learning:** every seed learned most of the task between 0.2M and 1M steps.
- **Refinement:** after that, success stayed at 0.91–0.98 while the robots got faster: makespan fell
  from about 14 s at 1M steps to 10–12 s.
- **Noise:** a single summary covers only a few hundred episodes, so it moves by a few points.
  Seeds 4 and 5 end at 0.91, but their last-200k averages (0.94) match the others.

<details>
<summary><b>Per-seed learning curves</b> (success · makespan · rewards)</summary>

<br>

**Success rate**

| Steps | Seed 1 | Seed 2 | Seed 3 | Seed 4 | Seed 5 |
|:--|:-:|:-:|:-:|:-:|:-:|
| 0.1M | 0.00 | 0.00 | 0.00 | 0.00 | 0.00 |
| 0.5M | 0.78 | 0.89 | 0.93 | 0.77 | 0.89 |
| 1.0M | 0.95 | 0.95 | 0.93 | 0.92 | 0.91 |
| 2.0M | 0.97 | 0.94 | 0.97 | 0.93 | 0.93 |
| 3.0M | 0.96 | 0.94 | 0.95 | 0.95 | 0.93 |
| 4.0M | 0.97 | 0.98 | 0.96 | 0.94 | 0.95 |
| 5.0M | 0.95 | 0.95 | 0.95 | 0.91 | 0.91 |

**Makespan**

| Steps | Seed 1 | Seed 2 | Seed 3 | Seed 4 | Seed 5 |
|:--|:-:|:-:|:-:|:-:|:-:|
| 0.5M | 32.1 s | 23.8 s | 24.2 s | 32.8 s | 22.7 s |
| 1.0M | 13.3 s | 13.1 s | 13.2 s | 14.7 s | 16.2 s |
| 2.0M | 11.6 s | 12.5 s | 10.7 s | 12.5 s | 12.4 s |
| 3.0M | 10.5 s | 12.0 s | 11.9 s | 11.3 s | 11.4 s |
| 4.0M | 9.6 s | 9.6 s | 11.0 s | 11.4 s | 11.2 s |
| 5.0M | 12.5 s | 11.1 s | 11.3 s | 13.8 s | 12.5 s |

**Group reward (max 1.5) / individual reward**

| Steps | Seed 1 | Seed 2 | Seed 3 | Seed 4 | Seed 5 |
|:--|:-:|:-:|:-:|:-:|:-:|
| 0.5M | 1.29 / 0.57 | 1.38 / 0.72 | 1.43 / 0.56 | 1.26 / 0.45 | 1.41 / 0.79 |
| 1.0M | 1.45 / 0.97 | 1.45 / 0.81 | 1.43 / 0.92 | 1.42 / 0.84 | 1.41 / 0.82 |
| 2.0M | 1.47 / 0.97 | 1.44 / 0.93 | 1.47 / 0.97 | 1.43 / 0.91 | 1.43 / 0.94 |
| 3.0M | 1.46 / 0.96 | 1.44 / 0.94 | 1.45 / 0.94 | 1.45 / 0.98 | 1.43 / 0.92 |
| 4.0M | 1.47 / 1.00 | 1.48 / 1.02 | 1.46 / 1.00 | 1.44 / 0.99 | 1.45 / 0.97 |
| 5.0M | 1.46 / 0.99 | 1.45 / 0.98 | 1.45 / 0.94 | 1.41 / 0.96 | 1.40 / 0.93 |

All curves, every 20k steps, are in each run's `scalars.csv`.

</details>

---

## 3. Results

### 3.1 Evaluation protocol

| Item | Description |
|:--|:--|
| **Models** | the 5 final policies (`Robot.onnx`), frozen |
| **Random** (`assigner 0`) | the rule the models were trained with |
| **Greedy** (`assigner 1`) | repeatedly gives the closest remaining robot–goal pair |
| **Hungarian** (`assigner 2`) | the assignment with the shortest total path |
| **Path length** | counted in up/down/left/right steps on the planning grid (greedy and Hungarian) |
| **Episodes** | 240 per model and rule (40 per map), all on evaluation seed 0, so every model and rule faces the same starts and goals |
| **Total** | 5 models × 3 rules × 240 = **3,600 episodes**, at commit `904b199` |
| **Statistics** | unit of replication = training seed; mean over 5 models, 95% bootstrap CI (10,000 resamples), interquartile mean; Welch's t-test against random, Holm-corrected |

> [!NOTE]
> **The evaluation is exactly reproducible.** Two repeat runs of model 1 with Hungarian matched the
> stored run on all 240 episodes.

<details>
<summary><b>Commands to reproduce the evaluation</b></summary>

<br>

```powershell
# 1. Import the five models and rebuild the player (no editor window)
& "D:\2022.3.45f1\Editor\Unity.exe" -batchmode -quit -projectPath . -executeMethod MapfV2.EditorTools.MapfBuilder.ImportModelsAndBuild -logFile import_build.log

# 2. Evaluate: 5 models x 3 assignment rules, 240 episodes each
$names = @{0='C1_random'; 1='C1_greedy'; 2='C1_hungarian'}
foreach ($seed in 1..5) { foreach ($a in 0,1,2) { .\mapf_tools\run_eval.ps1 -Condition $names[$a] -Assigner $a -CommMode 0 -RobotModel "MapfC1_Base_s$($seed)_Robot" -NumRobots 2 -Episodes 240 -EvalSeeds 0 -MapType 5 -LegacyMap 0 -LogDir experiments\C1\eval } }

# 3. Statistics
venv\Scripts\python.exe mapf_tools\analyze_eval.py --logs experiments\C1\eval --baseline C1_random --out experiments\C1\eval\analysis
```

Step 1 can also be done in Unity: *Tools › MAPF v2 › Import Trained Models from results*, save the
scene, then *Build Player*.

</details>

### 3.2 Main results

| Assignment | Success | Goals reached | Makespan | SoC / free-flow | Throughput (goals/min) | Robot hits / robot-min | Wall hits / robot-min | Deadlock |
|:--|:-:|:-:|:-:|:-:|:-:|:-:|:-:|:-:|
| Random | 0.942 <sub>[0.938, 0.948]</sub> | 0.971 | 10.8 s <sub>[10.6, 11.0]</sub> | 1.19 | 19.2 | 0.12 | 1.53 | 0.010 |
| Greedy | 0.896 <sub>[0.889, 0.903]</sub> | 0.948 | 12.9 s <sub>[12.2, 13.4]</sub> | 1.32 | 20.1 | 0.14 | 1.72 | 0.014 |
| **Hungarian** | **0.968** <sub>[0.962, 0.972]</sub> | **0.984** | **8.6 s** <sub>[8.4, 8.9]</sub> | **1.09** | **22.4** | **0.04** | **1.41** | **0.005** |

<sub>**SoC / free-flow:** total arrival time divided by the time the robots would need alone at full
speed (1.0 = no delay). Full tables with interquartile means: [`eval/analysis/results.md`](eval/analysis/results.md).</sub>

**Significance tests against random assignment** (Welch over the 5 seeds, Holm-corrected):

| Comparison | Success | Makespan | SoC / free-flow | Throughput | Robot hits / robot-min |
|:--|:-:|:-:|:-:|:-:|:-:|
| **Hungarian − random** | **+0.026** <sub>p = 0.005</sub> | **−2.2 s** <sub>p < 0.001</sub> | **−0.10** <sub>p < 0.001</sub> | **+3.3** <sub>p < 0.001</sub> | −0.08 <sub>p = 0.08, n.s.</sub> |
| **Greedy − random** | **−0.046** <sub>p < 0.001</sub> | **+2.1 s** <sub>p = 0.03</sub> | **+0.13** <sub>p = 0.04</sub> | **+0.9** <sub>p = 0.002</sub> | +0.03 <sub>n.s.</sub> |

- **Not significant:** wall hits and deadlock rates do not differ significantly between the rules.
- **Ignore one p-value:** the "assignment cost / optimal" test in the full table has no variance
  across seeds, because the assignment depends only on the episode, not on the trained model.

```mermaid
xychart-beta
    title "Evaluation success rate by assignment rule"
    x-axis ["Random", "Greedy", "Hungarian"]
    y-axis "Success rate" 0.85 --> 1
    bar [0.942, 0.896, 0.968]
```

<sub>The y-axis starts at 0.85 to make the differences visible.</sub>

### 3.3 Results by model

| Model | Random | Greedy | Hungarian |
|:--|:-:|:-:|:-:|
| Seed 1 | 0.938 · 11.1 s | 0.904 · 12.8 s | **0.971 · 8.5 s** |
| Seed 2 | 0.938 · 10.4 s | 0.904 · 11.5 s | **0.975 · 8.3 s** |
| Seed 3 | 0.942 · 10.8 s | 0.892 · 13.3 s | **0.958 · 9.0 s** |
| Seed 4 | 0.954 · 10.7 s | 0.896 · 13.1 s | **0.971 · 8.5 s** |
| Seed 5 | 0.938 · 11.1 s | 0.883 · 13.6 s | **0.963 · 8.9 s** |

<sub>Success rate · makespan.</sub>

The ranking **Hungarian > random > greedy** holds for every one of the five models.

### 3.4 Results by map

| Map | Random | Greedy | Hungarian |
|:--|:-:|:-:|:-:|
| Map1 · empty room, moving block | 1.00 · 5.6 s | 1.00 · 5.5 s | **1.00 · 4.9 s** |
| Map2 · thin maze | 0.87 · 15.2 s | 0.77 · 19.1 s | **0.93 · 11.2 s** |
| Map3 · blocky maze | 0.87 · 17.6 s | 0.77 · 22.2 s | **0.92 · 13.8 s** |
| Map4 · scattered blocks | 1.00 · 5.8 s | 0.98 · 7.0 s | **1.00 · 5.4 s** |
| Map5 · zig-zag | 0.97 · 10.4 s | 0.95 · 11.6 s | **0.99 · 8.5 s** |
| Map6 · rooms | 0.95 · 10.3 s | 0.92 · 11.8 s | **0.98 · 8.0 s** |

<sub>Success rate · makespan; mean over the 5 models, 200 episodes per cell.</sub>

- **Open maps** (Map1, Map4) are nearly solved by every rule.
- **Mazes** (Map2, Map3) are where most failures happen and where the assignment rule matters most.

### 3.5 How episodes fail

| Assignment | Failed episodes <sub>(of 1,200)</sub> | Deadlock <sub>(12 s without progress)</sub> | Time limit <sub>(60 s)</sub> |
|:--|:-:|:-:|:-:|
| Random | 70 | 12 | 58 |
| Greedy | 125 | 17 | 108 |
| Hungarian | 39 | 6 | 33 |

Most failures are time-outs, not deadlocks: the robots keep moving, but one of them does not reach its
goal within 60 s.

### 3.6 Comparison with the scripted path-follower

The scripted robot follows its shortest path and never coordinates. It was run as a pipeline check
before training: 2 robots, 16 episodes per map, evaluation seed 1.

| Map | Scripted | Learned · random | Learned · Hungarian |
|:--|:-:|:-:|:-:|
| Map1 | 1.00 · 5.8 s | 1.00 · 5.6 s | 1.00 · 4.9 s |
| Map2 | 0.81 · 11.3 s | 0.87 · 15.2 s | **0.93 · 11.2 s** |
| Map3 | 0.50 · 20.0 s | 0.87 · 17.6 s | **0.92 · 13.8 s** |
| Map4 | 1.00 · 6.8 s | 1.00 · 5.8 s | 1.00 · 5.4 s |
| Map5 | 0.94 · 10.6 s | 0.97 · 10.4 s | **0.99 · 8.5 s** |
| Map6 | 0.88 · 11.6 s | 0.95 · 10.3 s | **0.98 · 8.0 s** |

<sub>Success rate · makespan.</sub>

The learned policy succeeds more often on every map. The biggest gap is Map3 (0.87 against 0.50),
where scripted robots block each other in single-lane corridors: 44% of their Map3 episodes
deadlocked.

> [!CAUTION]
> This is a rough comparison. The scripted check used a different evaluation seed and only 16
> episodes per map.

### 3.7 Caveats

> [!WARNING]
> **Why greedy is worse than random: tied assignment costs.**
> - Assignment cost is the path length on a 4-connected grid (up/down/left/right steps). On that
>   measure, crossing and non-crossing assignments often cost the same.
> - Random assignment matched the minimum cost in **71%** of episodes, not the 50% expected with
>   2 robots. That points to a tie in roughly 40% of episodes.
> - Greedy matched the minimum cost in **83%** of episodes but still did worse. Its nearest-pair-first
>   rule tends to break ties towards paths that cross. It had about **3×** Hungarian's robot–robot
>   contacts per episode (0.11 against 0.03).
> - So Hungarian's lead over greedy partly reflects how ties are broken, not only total distance.
>
> **Decision (18 Dec 2026):** the cost stays on the 4-connected grid for all conditions, so every
> condition is assigned the same way and stays comparable with these C1 numbers. Report the tie effect
> as a limitation of the greedy and Hungarian baselines.

- **Training vs evaluation.** Random assignment is how the models were trained. Its evaluation success
  (0.942) matches the training average (0.945), so the training numbers were not inflated.
- **Replication, not generalisation.** The evaluation maps are the training maps; only the starts and
  goals are new.

---

## 4. Files and reproduction

```
experiments/C1/
├── README.md                     this file
├── maps/
│   ├── map1.png … map6.png       top-down renders from the simulation
│   └── original/                 the same maps as pictured in the original study
├── training/
│   └── MapfC1_Base_s<seed>/      one folder per training seed (1–5)
│       ├── Robot.onnx            final shared policy: the model that was evaluated
│       ├── checkpoints/          policies saved every 500k steps (Robot-<step>.onnx)
│       ├── configuration.yaml    the exact trainer configuration ML-Agents used
│       ├── run_records/          commit, config hash, seed, command, versions, start and end
│       ├── console/              the trainer's console output
│       ├── scalars.csv           every training curve (behavior, segment, tag, step, wall_time, value)
│       └── summary.json          final value of the main curves
└── eval/
    ├── C1_<rule>_seed0_*.csv     one file per evaluation run, one row per episode (44 columns, §8)
    └── analysis/                 results.md · summary.csv · tests.csv (from analyze_eval.py)
```

| Elsewhere in the repository | Contents |
|:--|:--|
| [`runs/`](../../runs) `eval_C1_*.json` | one record per evaluation run: commit, model, rule, settings, versions |
| `Assets/MAPFv2/Models/` | the five evaluated policies, `MapfC1_Base_s<seed>_Robot.onnx` |
| `results/` *(not in git)* | PyTorch checkpoints (`.pt`) and TensorBoard event files |

### Environment

| Software | Version | | Hardware | |
|:--|:--|:-:|:--|:--|
| Unity | 2022.3.45f1 | | CPU | Intel Core i5-10400F (6 cores, 12 threads) |
| ML-Agents (Unity package) | 2.0.1 | | RAM | 16 GB |
| mlagents (Python 3.9) | 0.30.0 | | GPU | RTX 4070 (not used: training ran on the CPU) |
| PyTorch | 2.5.1 (CPU) | | OS | Windows 11 |
