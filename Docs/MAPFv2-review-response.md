# MAPF v2: what was built and how it answers the review

Date: 15 December 2026. Inputs: *Review: MAPF using RL and shared memory* and *Roadmap: making the MAPF
shared-memory work Q1-ready*. The voice note was not transcribed (no audio tool on this PC).

Status key: **Done** = built and tested · **Partly** = built in a reduced form · **Not done** = still open.

## 0. Housekeeping

| What | Status | Where |
|---|---|---|
| Backup of the whole project before any change | Done | `C:\Users\SMP2K2\FYP-Backups\FYP_AI_Pathfinding_backup_2026-12-15.zip` (240 MB, integrity checked) |
| New simulation kept separate; old maze and city projects untouched | Done | `Assets/MAPFv2/` |
| Tested: compile, scene build, 16-episode evaluation, short real training run, standalone build, evaluation script | Done | — |

## 1. Data check findings in the review

| # | Review finding | What was done | Status |
|---|---|---|---|
| 1 | The 500-episode headline result had no data; no no-communication run existed | Every episode writes one CSV row (`EvalLogger.cs`). `mapf_tools/analyze_eval.py` produces every table and test from those rows. No-communication is a setting (`comm_mode: 0`) with its own training config (`MAPFv2_Robots_NoComm.yaml`) | Done (results still have to be produced by training) |
| 2 | Reported rewards impossible under the stated reward function | A new reward function is written in code with every constant named (see section 4). The paper must quote rewards from TensorBoard / CSV only | Done in code; paper text not edited |
| 3 | Table labelled Map 5 contained Map 3 data | Every CSV row records condition, eval seed, robot and master model, map type, map seed and split, so no result can lose its label | Done for new runs; the old results folders were not relabelled |
| 4 | The master did not learn: continuous action, episodes never ended, entropy did not fall | `MasterAgent.cs`: discrete action = index of a candidate task, invalid choices masked, the episode ends with the arena episode, reward per completed task, and the statistic *Master/Agree with Hungarian* to show whether it learns | Done |
| 5a | Paper claimed LSTM, configs had none | No LSTM in the new configs (`memory` unset). The paper must not claim one | Done (decision: no LSTM) |
| 5b | No parameter sharing (two behaviours) | One behaviour, `Robot`, shared by every robot | Done |
| 5c | Transformer and deadlock/priority mechanism claimed but absent | Not built. The only attention is ML-Agents' buffer-sensor attention over neighbour slots. A deadlock flag is measured, not resolved | Done (claims must be removed from the paper) |
| 5d | POCA was used without a group reward (always 0) | Group reward: +1/N per goal reached, +0.5 when every robot arrives. Seen non-zero in the test run | Done |
| 5e | Shared memory was a scripted goal slot, not real communication | `SharedMemory.cs`: one slot per robot with goal (written by the assigner), position, velocity, next 1–4 planned waypoints (intent) and confidence. Robots read neighbours' slots within 8 m. Three levels: none / positions / positions + intent | Partly: the intent is hand-coded from the shortest path; intent produced by the policy is not built |
| 6 | One seed, unequal training lengths, no held-out maps, no confidence intervals | Same `max_steps` (5M) for every robot condition; protocol uses seeds 1–5; training maps (seeds below 1,000,000) and test maps (1,000,000 and up) never overlap; bootstrap CIs, IQM, Welch tests with Holm correction | Done (runs still to do) |
| — | Integrity flags: "TRANPOCATIONS", fabricated/garbled references, template text, editing notes, off-topic sections | Paper text — not touched | Not done (needs the manuscript rewrite) |

## 2. The review's "What it would take" list

| Requirement | What was done | Status |
|---|---|---|
| ≥5 seeds, equal budgets, held-out maps, episode-level logs | Built in (see above) | Done |
| Ablation (i): no communication | `comm_mode 0` robots + random goals (condition C1) | Done |
| Ablation (ii): learned master writing to shared memory | `assigner 4` + `MAPFv2_Master_*.yaml` (C3) | Done |
| Ablation (iii): Hungarian / greedy with the same path agents | `assigner 2` Hungarian, `assigner 1` greedy, `assigner 3` congestion-aware (C2) | Done |
| Ablation (iv): learned communication (SRMT-style / message passing) | Positions-only and intent memory exist; learned messages / recurrent memory do not | Not done |
| Fix the master (discrete, termination, evidence of learning) | See finding 4 | Done |
| Scale to 64+ agents | 1–16 robots per arena now; network size does not depend on team size | Partly |
| Standard benchmark (POGEMA) and search baselines (LaCAM, PIBT, CBS…) | — | Not done |
| One clear new claim | Set up for the roadmap's claim: intent memory in continuous physics with moving obstacles | Partly (needs results) |
| Rebuild the reference list | — | Not done |

## 3. Roadmap phases

| Roadmap item | Status | Notes |
|---|---|---|
| **Phase 0** Git repository with run tagging | Not done | Run tagging is by run-id and CSV columns for now |
| Upgrade ML-Agents | Not done | Kept ML-Agents 2.0.1 / mlagents 0.30 (working) |
| Headless training with several environments | Done | `Builds/MAPFv2/MAPFv2.exe`, 8 arenas per instance, `--num-envs` |
| Code matches paper (LSTM, sharing, claims) | Done in code | Paper must follow |
| Master fixed, POCA group reward | Done | |
| Evaluation harness separate from training, fixed seeds and maps, per-episode CSV | Done | Editor (Eval Mode) or build (`mapf_tools/run_eval.ps1`) |
| **Phase 1** C1 random, C2 rule-based, C3 learned master, C4 master + intent | Done | Commands in `Docs/MAPFv2-guide.md` |
| C5 oracle planner (ceiling) | Not done | |
| 2 and 4 robots, 5 seeds | Ready | Curriculum 2 → 4 robots in the robot configs |
| **Phase 2** Procedural maps with fixed train/test split | Done | Warehouse, maze, rooms, random obstacles |
| 4–64 robots | Partly | Up to 16 |
| One shared policy with attention over nearby robots' slots | Done | Up to 8 neighbours |
| Intent memory, H = 3–8 waypoints, hand-coded vs learned | Partly | H = 1–4, hand-coded only |
| Lifelong mode, throughput metric | Done | `task_mode: 1` |
| Moving obstacles at several speeds and densities | Done | `dyn_obstacles` (0–6), `dyn_obstacle_speed` |
| Curriculum from few to many robots | Done | 2 → 4 |
| **Phase 3** Hungarian, greedy, congestion-aware assignment | Done | |
| Classical pipeline: grid planner (LaCAM/PIBT) + controller + ORCA | Not done | |
| Learned-message and SRMT-style baselines | Not done | |
| Actuation noise, random delays | Done | `action_noise`, `delay_prob`, `delay_decisions` |
| Sensor noise on rays | Not done | |
| Zero-shot to unseen maps and larger teams | Done | Held-out maps; `num_robots` can be set higher at evaluation |
| Metrics: success, throughput, makespan, sum of costs, path length, collisions by type, deadlock, fairness, compute time, communication load | Done | All in the CSV |
| Statistics: ≥5 seeds, ≥200 episodes, bootstrap CI / IQM, Welch with Holm | Done | Mann–Whitney not included |
| **Phase 4** POGEMA port, physical / Isaac demo | Not done | |
| **Phase 5** Writing, release with DOI, similarity and reference check | Not done | |

## 4. Reward function as implemented (quote these, not the old ones)

Robot (individual): +1.0 on reaching its goal; +0.02 per grid cell of shortest-path progress (−0.02 per cell
moving away); −0.001 per decision; −0.3 per contact with another robot or a moving obstacle; −0.1 per
contact with a wall (no penalty while parked at the goal).
Team (POCA group reward): +1/N per goal reached; +0.5 when every robot has arrived (one-shot).
Master: for each task it assigned and that was completed, free-flow time ÷ actual time (0 to 1);
one-shot episodes add −0.5 per robot that did not arrive.

## 5. Files

| File | Purpose |
|---|---|
| `Assets/MAPFv2/Scripts/MapfSettings.cs` | All settings; from inspector, YAML or command line |
| `Assets/MAPFv2/Scripts/GridMap.cs` | Map generators, shortest-path distances |
| `Assets/MAPFv2/Scripts/Arena.cs` | Episodes, tasks, assignment, metrics |
| `Assets/MAPFv2/Scripts/RobotAgent.cs` | Shared robot policy, rewards, sensors |
| `Assets/MAPFv2/Scripts/MasterAgent.cs` | Learned master |
| `Assets/MAPFv2/Scripts/SharedMemory.cs` | Shared-memory slots |
| `Assets/MAPFv2/Scripts/Assigners.cs` | Random, greedy, Hungarian |
| `Assets/MAPFv2/Scripts/EvalLogger.cs` | Per-episode CSV |
| `Assets/MAPFv2/Scripts/DynamicObstacle.cs` | Moving obstacles |
| `Assets/MAPFv2/Editor/MapfBuilder.cs` | Tools > MAPF v2 menu: build scene, import models, build player |
| `config/MAPFv2_Robots_{NoComm,Positions,Intent}.yaml` | Robot training |
| `config/MAPFv2_Master_{NoComm,Intent}.yaml` | Master training |
| `mapf_tools/run_eval.ps1` | Headless evaluation runs |
| `mapf_tools/analyze_eval.py` | Tables, CIs and tests from the CSVs |
| `Docs/MAPFv2-guide.md` | How to train and evaluate |
