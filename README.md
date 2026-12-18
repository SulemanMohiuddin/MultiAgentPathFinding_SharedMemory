# Multi-Agent Path Finding with Shared Memory

This is a multi-robot path-finding simulation in Unity, trained with ML-Agents.
- Robots share one MA-POCA policy.
- They can exchange positions and planned waypoints through a shared memory.
- Goals are assigned by random, greedy, Hungarian, congestion-aware or learned assigners.
- Every training and evaluation run is tied to a git commit, so each reported number can be traced
  back to the code that produced it.

## Experiments

| Condition | Communication | Status | Folder |
|---|---|---|---|
| **C1** | none | done: 5 seeds; evaluation success 0.942 random, 0.896 greedy, 0.968 Hungarian assignment | [experiments/C1](experiments/C1/README.md) |
| C2 | positions + velocities | planned | – |
| C3 | positions + velocities + planned waypoints | planned | – |
| C4 | as C3, congestion-aware assignment | planned | – |
| C5 | as C3, learned assignment (master policy) | planned | – |

C1 uses the six maps of the original study (top-down renders from the simulation, 2 robots and their goals):

<img src="experiments/C1/maps/map1.png" width="150"> <img src="experiments/C1/maps/map2.png" width="150"> <img src="experiments/C1/maps/map3.png" width="150"> <img src="experiments/C1/maps/map4.png" width="150"> <img src="experiments/C1/maps/map5.png" width="150"> <img src="experiments/C1/maps/map6.png" width="150">

## Repository layout

| Path | Contents |
|---|---|
| `Assets/MAPFv2/` | the simulation: robots, arena, maps, shared memory, assigners, editor tools |
| `config/` | trainer configurations, one per condition |
| `mapf_tools/` | scripts: tagged training (`train.ps1`), evaluation (`run_eval.ps1`), run collection, analysis, map capture (`capture_maps.ps1`) |
| `experiments/` | one folder per condition: maps, kept training runs, evaluation CSVs, results |
| `runs/` | run records, one JSON file per run: commit, config hash, seed, command, versions |
| `Docs/MAPFv2-method.md` | the exact method: observations, actions, rewards, network, metrics |
| `Docs/MAPFv2-guide.md` | how to build, train and evaluate |

The repository also contains two earlier projects, kept for reference: `Assets/CityTraffic`, and the
original maze project (`Assets/Scripts`, `Assets/Maps`).

## Requirements

| Software | Version |
|---|---|
| Unity | 2022.3.45f1 |
| ML-Agents Unity package | 2.0.1 |
| Python | 3.9 |
| `mlagents` | 0.30.0 |
| PyTorch | 2.5.1 |

Set up the Python environment:

```powershell
python -m venv venv
venv\Scripts\pip install torch==2.5.1 mlagents==0.30.0
```

Then open the project in Unity and build the simulation with *Tools > MAPF v2 > Build Player*.
