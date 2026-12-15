# MAPF v2: method specification

This is the method the paper must describe, and the paper must not describe anything else. Every
number here is taken from the code at the commit named in each run record (`runs/*.json`). If the
code changes, update this file in the same commit. Section numbers can be cited from the paper's
reproducibility appendix.

Software: Unity 2022.3.45f1, ML-Agents Unity package 2.0.1, `mlagents` 0.30.0 (Python), PyTorch
2.5.1 (CPU). Physics step 0.02 s.

## 1. Environment

**Arena.** A grid map of W × H cells with cell size *c*. Walls are 1 m high boxes. The robot policy
never sees the grid; the grid is used for map generation, spawning, the shortest-path guidance
signal (§3.1), intent waypoints (§4) and metrics.

| Map family | Cell size *c* | Size | Source |
|---|---|---|---|
| Warehouse, Maze, Rooms, Random obstacles | 1.5 m | `grid_size` × `grid_size` (training: 12) | procedural, from a map seed |
| Mixed | 1.5 m | as above | one of the four families above, chosen by the map seed |
| Base maps 1–6 | 0.175 m (planning only) | 98 × 95 | the six maps of the original study (§1.2) |

**Seeds.** There are three kinds of seed.

1. **Training seed** *S* (`train.ps1 -Seed S`, passed on as `mlagents-learn --seed S`). It controls:
   - the network's starting weights and the trainer's own random choices;
   - every random choice the simulation makes during training: map seeds, base-map choice, spawn
     points, goals, moving obstacles and robot faults.

   How it reaches each arena and robot:
   - ML-Agents gives environment copy *k* the seed *S* + *k*.
   - Each arena seeds its generator with a fixed mix of (*S* + *k*, arena index), and each robot's
     fault generator with (*S* + *k*, arena index, robot index).
   - Every arena therefore sees a different but repeatable sequence of episodes.

   What this guarantees and what it doesn't:
   - Two runs with the same seed and the same number of copies face the same sequence of episodes
     from the same starting network. This was checked: 8 of 8 arenas started identically.
   - Their training curves still differ slightly, because the timing of parallel copies is not
     deterministic.
   - Training CSV rows record the seed in `sim_seed`. The command-line option `-sim_seed N`
     overrides it.

   Training seeds are the unit of replication (§8).
2. **Evaluation seed** (`eval_seed`).
   - Episode *i* starts from `Random(eval_seed · 7 919 993 + i · 104 729 + 17)`, which sets spawn
     points and goals.
   - The robots' fault generators are reseeded every episode from (`eval_seed`, *i*, robot index).
   - Every model and condition therefore faces exactly the same starts and faults (paired
     comparisons).
   - Evaluation seeds add test episodes; they are not independent replicates.
3. **Map seed.**
   - Procedural training maps use map seeds from [0, 999 999]. Evaluation uses map seeds
     1 000 000 + *i* for episode *i* (held-out maps, `map_split = 1`).
   - The six base maps are fixed layouts (recorded as map seed −1 … −6). With `legacy_map 0`, training
     draws the map from the training-seeded generator, and evaluation cycles through Map1 → Map6.

### 1.1 Robot-width margin (configuration space)
Robots are discs of radius *r* = 0.35 m. For planning, each wall cell is inflated by
*k* = ⌈(*r* − *c*/2)/*c*⌉ cells (0 on the 1.5 m grids, 2 on the 0.175 m grids). Only the largest
4-connected free region is kept. The robot's planning cell is the cell under its centre. If that
cell lies inside the margin (the robot is touching a wall), the nearest free cell is used.

### 1.2 Base maps (the original study's six maps)
`Tools > MAPF v2 > Import Old Maps` writes `Resources/MapfLegacyMaps/Map1–6.txt`. The maps are named
in the order of the original results, and the mapping was made from pictures of each map, because
the old prefab names do not follow that order:

| Base map | Layout | Source prefab |
|---|---|---|
| Map1 | empty room with one moving block | `Prefabs/env 1` |
| Map2 | thin-wall maze | `Maps/Map2` |
| Map3 | blocky maze | `Maps/Map5` |
| Map4 | scattered blocks | `Maps/Map3` |
| Map5 | zig-zag corridor | `Maps/Map6` |
| Map6 | grid of rooms | `Maps/Map4` |

How the maps are converted:
- The importer keeps every BoxCollider tagged `walls` or named `wall*`.
- Each map is scaled by 0.70 / 0.52 = 1.35, the ratio of the new robot diameter (0.70 m) to the old
  agent diameter (0.52 m). This keeps the same corridor-to-robot ratio.
- The original wall boxes are drawn as they were. For planning, each box is rasterised at 0.175 m:
  a cell is a wall when at least 4 of 16 sample points fall inside a box. Re-rasterising the saved
  boxes reproduces the saved grid exactly.
- Map1's moving block (`MovingObs1`) patrols between its two original end points at the same size,
  after the same scaling.
  - Its speed keeps the old ratio to the robots: the old robots and the old block both moved at
    4 units/s, so both now move at 2 m/s.
  - It is a moving obstacle (−0.3 on contact). Robots and goals are never placed on its track.
- `map_type 5` with `legacy_map N` always uses Map *N*. With `legacy_map 0`, every training episode
  draws one of the six maps at random, and evaluation cycles through them in order, so each map gets
  the same number of episodes.
- The map is the same every time; only spawn points and goals change.

### 1.3 Spawning and goals
Spawn points and goals are free cells at least 1.2 m apart, so no two robots or goals overlap at
reset. Robots face a random direction. *N* robots are active and the rest are disabled. One-shot
episodes have *N* goals. Lifelong episodes have *N* + `extra_tasks` open tasks, and a new task
appears each time one is completed.

### 1.4 Moving obstacles and faults (stress tests only; off in training)
`dyn_obstacles` kinematic boxes patrol between two free cells at least 4.5 m apart at
`dyn_obstacle_speed`. `action_noise` is the probability that a decision is replaced by a uniformly
random action. `delay_prob` is the probability that a robot freezes for `delay_decisions` decisions.

## 2. Robot

Kinematic-style disc with a rigidbody: 10 kg, no gravity, rotation frozen except yaw. The velocity
is set directly each physics step. Forward speed is 2 m/s, reverse is 1 m/s, yaw rate is 180°/s.
A decision is taken every 5 physics steps (0.1 s), and the action is repeated in between.
A robot is within 0.45 m of its goal counts as arrived. In one-shot mode it then parks: it becomes
kinematic, takes no more decisions, and is not penalised if hit.

### 2.1 Action space
Two discrete branches, no masking:
- move ∈ {stay, forward, reverse};
- turn ∈ {none, left, right}.

### 2.2 Policy and training
- One policy shared by all robots (parameter sharing).
- Trained with MA-POCA (ML-Agents `poca`): a centralised critic with attention over the agents in
  the group; decentralised actors.
- MLP with 2 layers of 256 units. Vector inputs are not normalised. No recurrence (no LSTM) and no
  frame stacking.
- Hyperparameters:

| Parameter | Value |
|---|---|
| Learning rate | 3e-4, decaying linearly |
| Batch | 1024 |
| Buffer | 20 480 |
| Epochs | 3 |
| ε | 0.2 |
| β | 5e-3 |
| λ | 0.95 |
| γ | 0.99 |
| Time horizon | 128 |
| Budget | 5 × 10⁶ steps per run |

- Curriculum: 2 robots, then 4 robots after 30% of the budget, the same for every condition.
- During robot training goals are assigned at random (`assigner = 0`). The robot policy is
  therefore not tuned to any assignment method; every assigner is evaluated with the same frozen
  robots.
- C1 on the base maps (`config/MAPFv2_C1_BaseMaps.yaml`) uses the same settings with 2 robots, no
  communication, and all six base maps in rotation (`legacy_map 0`), with one shared policy.

## 3. Robot observations

### 3.1 Vector (12 floats)
All vectors are in the robot's own frame (x right, z forward). *L* = W·*c* is the arena width.

| # | Feature | Normalisation |
|---|---|---|
| 1 | has goal (0/1) | – |
| 2–3 | goal position relative to the robot | ÷ *L* |
| 4 | straight-line distance to goal | ÷ *L* |
| 5 | shortest-path distance to goal on the grid (cells) | ÷ (W + H); 1 if unreachable |
| 6–7 | unit direction to the look-ahead point: the farthest point up to 3 m along the shortest path that can be reached in a straight line without entering the wall margin | – |
| 8–9 | own velocity | ÷ 2 m/s |
| 10 | yaw rate | ÷ 180°/s |
| 11 | elapsed fraction of the episode | – |
| 12 | currently frozen by a delay fault (0/1) | – |

Features 1–7 are 0 when the robot has no goal or is parked. Features 5–7 are 0 when guidance is
switched off (`guidance = 0`, an ablation).

### 3.2 Range sensor
13 sphere-cast rays (radius 0.15 m, length 6 m) at 30° spacing over the full circle. Each ray
reports the hit tag (wall / robot / moving obstacle) and the normalised hit distance.

### 3.3 Neighbours (shared memory, §4)
Up to 8 robots within `comm_range` (default 8 m), nearest first. Each has 15 floats, read by an
attention (buffer) sensor:

| Floats | Feature | Normalisation | Available in |
|---|---|---|---|
| 1–2 | relative position | ÷ comm range | Positions, Intent |
| 3–4 | relative velocity | ÷ 2 m/s | Positions, Intent |
| 5 | distance | ÷ comm range | Positions, Intent |
| 6 | has goal | – | Positions, Intent |
| 7–14 | 4 intended waypoints, relative position each | ÷ comm range | Intent only (0 otherwise) |
| 15 | confidence = 1 − min(time stationary / 3 s, 1) | – | Intent only |

With `comm_mode = None` the buffer stays empty.

## 4. Shared intent memory

One slot per robot. Each slot holds: active flag, has-goal flag, goal cell, task id, position,
velocity, 4 intent waypoints, confidence and write time. A robot writes its own slot before each of
its decisions and reads the other slots within range (§3.3).

The intent waypoints are points on the robot's current shortest path to its goal, every ~1.5 m
ahead (every cell on the 1.5 m grids). With `intent_horizon` *h* < 4, waypoints after the *h*-th
repeat the *h*-th. Communication cost is counted as the floats read per read (CSV
`comm_floats_per_read`): 6 per neighbour with Positions, 6 + 2*h* + 1 with Intent.

## 5. Rewards (robots)

Per robot, every decision or physics step as marked:

| Term | Value |
|---|---|
| Reaching its goal | +1 (once per goal) |
| Progress along the shortest path | +0.02 per 1.5 m of shortest-path distance gained (negative if it moves away) |
| Time | −0.001 per decision (−0.6 for a full 60 s episode) |
| Collision with a robot | −0.3 per contact begin |
| Collision with a wall | −0.1 per contact begin |
| Collision with a moving obstacle | −0.3 per contact begin |
| While parked | no collision penalties |

Group reward (shared by the POCA group):
- +1/*N* each time any robot reaches a goal;
- +0.5 when every robot has finished (one-shot success).

Upper bounds, useful for checking the plotted returns:
- Individual return per one-shot episode ≤ 1 + 0.02·*d*₀/1.5, where *d*₀ is the starting
  shortest-path distance in metres (on a 12 × 12 grid of 1.5 m cells, *d*₀ ≤ 36 m, so the return
  is ≤ 1.48).
- Group return ≤ 1.5 per episode.

Any figure that shows more than these bounds is wrong.

## 6. Episodes

An episode ends on whichever comes first:
1. Success: every robot has parked (one-shot).
2. Deadlock: no robot has reduced its shortest-path distance for `deadlock_seconds` (12 s).
3. Time-out: `episode_seconds` (60 s).

On success the group episode ends normally. On deadlock or time-out it is marked interrupted, so
the critic bootstraps.

## 7. Task assignment (lifelong and one-shot)

| Assigner | Rule |
|---|---|
| Random | uniform random matching |
| Greedy | repeatedly the cheapest remaining robot–task pair |
| Hungarian | optimal matching of shortest-path costs (rectangular, O(n³)) |
| Congestion-aware | Hungarian on path cost + 4.5 m per crowding unit; crowding = other robots within 3.75 m of the task + other assigned open tasks within 3 m |
| Learned master | PPO policy below |

**Learned master.**
- Asked once per waiting robot.
- Observation (60 floats):
  - 4 global values: active robots / 16, open tasks / 8, elapsed fraction, waiting robots / N;
  - for each of up to 8 candidate tasks, 7 floats: present, own path cost, relative x and z,
    best rival waiting robot's path cost, best other robot's path cost, crowding.
- Action: one discrete choice among 8, with empty slots masked.
- Reward:
  - min(1, free-flow time / actual time) per completed task;
  - −0.5 per unfinished robot at the end of a one-shot episode.
- PPO, MLP with 2 layers of 128 units, batch 256, buffer 4096, γ = 0.95, time horizon 32,
  3 × 10⁵ steps. Trained in lifelong mode with 4 robots and frozen robot policies.
- Every rule-based assigner is reported alongside it, together with the master's agreement rate
  with Hungarian.

## 8. Metrics (one CSV row per episode)

| Metric | Definition |
|---|---|
| success | every robot parked before the time-out |
| makespan | time at which the last robot arrived |
| sum of costs | Σ arrival times; free-flow SoC = Σ shortest path / 2 m/s, and SoC / free-flow is reported |
| collisions | contact begins, split into robot–robot pairs, wall and obstacle |
| path length | metres travelled |
| wait time | time spent with speed < 0.1 m/s while holding a goal |
| deadlock flag | as in §6 |
| throughput | goals per minute (lifelong) |
| fairness | standard deviation of the robots' arrival times |
| assignment cost | cost of the chosen assignment and its ratio to the optimum |
| master decisions | number of master decisions |
| master agreement | agreement with Hungarian |
| assignment time | ms per assignment |
| communication floats | floats read per read |
| wall-clock | ms per step |

Each row also records:
- run identity: condition, git commit, evaluation seed, robot model, master model, arena, episode;
- map: split, map type, map seed, grid size;
- settings: number of robots, task mode, assigner, communication mode, moving obstacles and
  their speed, action noise, delay probability;
- goals reached and goals total, number of steps, episode duration.

**Analysis** (`mapf_tools/analyze_eval.py`). The unit of replication is a training seed (one robot
model, or one robot + master pair).
- Results report the mean with a 95% bootstrap CI over seeds, plus the interquartile mean (IQM).
- Comparisons against the baseline use Welch's t-test with a Holm correction.
- At least 5 training seeds per condition; 100 held-out evaluation episodes per seed.

## 9. Conditions

| Id | Robots communicate | Assignment |
|---|---|---|
| C1 | none | random / greedy / Hungarian |
| C2 | positions + velocities | same |
| C3 | positions + velocities + intent | same |
| C4 | as C3 | congestion-aware Hungarian |
| C5 | as C3 | learned master |

All conditions share:
- the robot training budget, the curriculum and the reward;
- the held-out evaluation maps.

## 10. Phase 0 checks (scripted path-follower, no learning)

These numbers check the pipeline and give a non-learned reference. They are not results for the
paper's method. Setup: 16 episodes per map, evaluation seed 1, 2 robots, no communication.

| Base map | Success | Deadlock | Wall contacts / ep | Robot contacts / ep | Moving-block contacts / ep | Makespan |
|---|---|---|---|---|---|---|
| Map1 | 1.00 | 0.00 | 0.0 | 0.06 | 0.12 | 5.8 s |
| Map2 | 0.81 | 0.19 | 0.6 | 0.31 | – | 11.3 s |
| Map3 | 0.50 | 0.44 | 2.2 | 0.94 | – | 20.0 s |
| Map4 | 1.00 | 0.00 | 0.2 | 0.06 | – | 6.8 s |
| Map5 | 0.94 | 0.06 | 0.4 | 0.31 | – | 10.6 s |
| Map6 | 0.88 | 0.12 | 0.7 | 0.44 | – | 11.6 s |

The scripted follower has no coordination, so on the blocky maze (Map3) it fails mostly when two
robots meet head-on in a single-lane corridor. That gap is the one the learned policies have to close.
