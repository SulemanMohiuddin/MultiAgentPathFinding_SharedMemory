# Experiment plan: master-agent coordination vs. the comparison papers

**Claim to test:** a learned central master that receives every car's road reports and assigns routes beats (a) cars that route themselves without sharing, (b) cars that share only with nearby cars (peer / V2V-style communication), and (c) a fixed shortest-path router. It should win on trip success, travel time and recovery from road closures, without making driving less safe.

This plan is based on the 12 papers in `refined_Unity_Hierarchical_MAPF_literature_2025_2026.xlsx`. What I could and couldn't verify is listed in section 6.

---

## 1. What each paper gives us

| Paper | How to use it | Map / setup it uses | Metrics to copy | Their headline numbers (verified where marked ✔) |
|---|---|---|---|---|
| **MA-GRL** (Mahmoud et al., Sci. Rep. 2026) ✔ full text read | **Main routing competitor.** Decentralized GAT + MAPPO routing, no explicit messages | SUMO **Monaco MoST** (604 nodes, 1,214 edges), **Luxembourg LuST** (2,891 / 5,847), **Bologna** (1,067 / 2,134). 100 controlled cars + background traffic, 3,600 s episodes, 1 s decisions | Avg travel time (ATT), ATT std, route oscillation (% of steps a car changes route), recovery time (steps to return to 95% performance), degradation % at closure | ✔ ATT: MA-GRL 81.4 s, GA 91.6, Indep. DQN 95.3, Dijkstra 121.5, Random 105.0. ✔ 10% closure: MA-GRL −8.3% / recovers in 45 steps, GA −18.7% / 180 steps, Dijkstra −24.2% / never. ✔ Oscillation: 4.2% vs 18.4% (Indep. DQN). Code: github.com/mmahmoudai/MA-GRL-… |
| **MA-DyRoLT** (Liang et al., Sci. Rep. 2026) ✔ full text read | **Main MAPF competitor.** MAPPO with learned sparse peer-to-peer communication | 2-D grids 20×20 → 120×130, random static obstacles (density 0 and 0.3 on 50×50), random-walking pedestrians, 5-cell vision, 200 steps/episode | Success rate, movement time, runtime (decision time) | ✔ Success at 120×130 / 150 agents: MA-DyRoLT 0.998, **DRA (A\* replanning + central conflict coordinator) 0.994**, PRIMAL 0.389, GNN-MAPF 0.365. Code: github.com/wangshichao3/MA-DyRoLT |
| **ASC-MAPPO** (Liu, Sci. Rep. 2026) abstract only (early access) | **Vehicle-level safety competitor.** Peer attention messages within 50 m | CARLA: highway merge, **4-way intersection**, curved rural road; **4 cooperative cars**, 3 obstacle densities; latency up to 12 cars | Avoidance success, mean fleet arrival time, cooperative efficiency, latency | 99.2% avoidance success; fleet arrival time −18.2% vs MAPPO (high-density intersection), −11.6% average; cooperative efficiency 0.93 |
| **KTT-MAPPO** (Xiao et al., Neurocomputing 2026) ✘ not readable (ScienceDirect CAPTCHA) | **Closest architecture** (leader–follower). Needs the PDF | From spreadsheet: constrained vehicle dynamics, LiDAR | Path success, redundant steps, comm overhead | Spreadsheet: +12% success, −35.8% redundant steps. Not verified |
| **SMART** (Huang et al., TR-C 2026) ✔ arXiv 2509.15737 read | Non-RL planning comparator (priority search + Hybrid A\* + SQP) | 50×50 m and 100×100 m maps: obstacle-free, random-obstacle, indoor; 10–90 car-like vehicles; 60 random instances per setting | Success rate, solution (planning) time, task completion time = last car's arrival (makespan) | 50 m random-obstacle, 25 cars: SMART 90%, PP 51.7%, SCC 5%. 100 m, 50 cars: 95% (8.2 s planning). Collapses past ~60 cars |
| **PIPF-TD3** (Pan et al., Appl. Sci. 2026) ✔ read | Single-car control metrics only, not a MAPF competitor | CARLA Town04: 300 m highway section, signalized left turn | Completion, lateral (cross-track) error mean and p95, min clearance, RMS longitudinal and lateral acceleration (comfort) | 100% completion; cross-track error 0.12 m; RMS acceleration 1.12 / 0.75 m/s² |
| **CA-MAPPO** (Lin et al., PMLR 2025) abstract only | Robustness to noisy observations | Highway on-ramp merge, mixed traffic | Success, average speed under noise | >70% success, >19 m/s |
| **DA-MAPF** (Huo et al., 2026) ✘ not readable | Decentralized DRL-MAPF comparator | Sim + Sony Toio robots | Success, deadlocks | Spreadsheet: >15% success over DRL baselines. Not verified |
| **ILC-Q HRL**, **LLM-assisted HRL** ✘ not readable; **RouteRL** ✘; **CARLA review** ✔ | Background/related work only | CARLA Town03; CARLA/SUMO/nuPlan; SUMO | Use for related-work and metric justification | — |

**Takeaways for the design**
1. **MA-GRL is the paper to beat head-on.** It is the only one that studies road closures and rerouting on real road networks, and it publishes an exact closure protocol, metric definitions, baselines and code. Copy its protocol (E2 below) so your numbers sit next to theirs in the same format.
2. **MA-DyRoLT's own results support your thesis.** Their baseline with a *central coordinator* (DRA) almost matches them (0.992–1.0), while the fully decentralized learners collapse to 0.25–0.41 on large maps. Cite this as evidence that central coordination scales.
3. **None of the papers uses your exact setting:** a learned central route coordinator, physics-based (Rigidbody) cars, and closures discovered by the cars themselves. So most comparisons are **"same protocol and metrics, your map"**, plus one optional **"same map"** run (E9).

---

## 2. Methods compared (all in your Unity city, same car driving policy)

The fair way to test "master is better" is to change **only how routes are chosen and who shares road reports**, and keep the trained car driving policy identical across all methods.

| ID | Method | Who picks the route | What road knowledge it has | Equivalent in the papers |
|---|---|---|---|---|
| **M-RL** | **Proposed:** learned master | Master (trained policy) chooses among k candidate routes | All cars' reports, shared through the master | — |
| **M-H** | Master, rule-based | Master always picks the quickest candidate (your stage 1 rule) | All cars' reports | "Replace RL master with A\*" ablation |
| **D-SP** | Static shortest path | Each car, once, free-flow Dijkstra | None (never reroutes) | MA-GRL "Dijkstra" |
| **D-IND** | Independent rerouting | Each car reroutes itself | Only what that car has seen itself | MA-GRL "Independent DQN" (no coordination) |
| **D-V2V** | Peer sharing | Each car reroutes itself | Reports from cars within radius R (e.g. 50 m, matching ASC-MAPPO) | MA-DyRoLT / ASC-MAPPO style communication |
| **D-GREEDY** | Greedy | Each car, quickest by current speeds, no penalty for many cars choosing the same road | Same as M-H | MA-GRL "Greedy" |
| **RND** | Random | Random candidate | — | MA-GRL "Random" (lower bound) |

D-IND / D-V2V / D-GREEDY / RND can start as **rule-based** route choosers. If time allows, train a learned decentralized router (each car has its own routing head) so that a learned baseline faces your learned master. Reviewers will ask for one.

**Car-level ablation:** RL cars vs the existing rule-based `Autopilot` (already used by NPCs), both with M-RL routing. This isolates what the learned driving policy adds.

---

## 3. Experiments

All experiments run in the 10-environment scene with **evaluation mode** on: fixed random seeds, scripted closures, no learning. Each condition gets ≥100 episodes (10 envs × ≥10 episodes) for each of 5 training seeds.

### E1: Main comparison, normal traffic + random closures *(core table of the paper)*
- Map: your 4×4 grid (16 intersections, 24 roads, 48 lanes), 3 agent cars + 8 NPCs per city, closures as now.
- Methods: all of section 2.
- Metrics: trip success %, ATT (mean / median / p95), ATT std, makespan, path stretch (distance driven ÷ shortest open path), on-time %, collisions per 1,000 vehicle-km, deadlock/stuck rate, route oscillation % (MA-GRL definition), master→car messages per second.
- Report like MA-GRL Table 5: mean ± sd over 5 seeds, % vs best baseline, two-sided t-tests with Bonferroni correction, Cohen's d.

### E2: MA-GRL closure-and-recovery protocol *(direct format match)*
Same timeline as MA-GRL, so the plots and numbers line up:
1. 0–1,800 s: normal traffic, no random closures.
2. t = 1,800 s: close **10% of lanes** at once (5 of 48). Repeat with 5% and 20%.
3. t = 2,400 s: reopen them.
4. Run to 3,600 s.

Metrics: **degradation %** at closure (drop in network throughput / average speed), **recovery time** (steps until 95% of pre-closure throughput), **time to first valid reroute**, fraction of affected cars rerouted, stranded cars.
Use the *same closure sets and times* for every method, including some sets where **no alternative route exists** (as the spreadsheet recommends).
Compare against MA-GRL's figures (8.3% / 45 steps; GA 18.7% / 180; Dijkstra 24.2% / none), clearly labelled as a different simulator and map.

### E3: Fleet-size scaling *(MA-DyRoLT / SMART style)*
- Agent cars per city: 3, 6, 12, 24 (plus NPC density low / high).
- Plot success, ATT and decision latency against the number of cars for M-RL, M-H, D-V2V and D-IND, like MA-DyRoLT Table 1 and SMART's success-vs-vehicles curves.
- Expected story: decentralized methods degrade as conflicts and duplicated rerouting grow; the master keeps cars apart (`sharedEdgeCost`).

### E4: Four-way-intersection safety suite *(ASC-MAPPO match)*
- New small scene: a single 4-way signalized intersection, **4 agent cars**, three obstacle densities (low / medium / high: parked cars, barriers), then up to 12 cars for latency.
- Metrics, using ASC-MAPPO's names: avoidance success %, mean fleet arrival time, cooperative efficiency, decision latency per step.
- This answers the reviewer question "does central routing cost safety at the vehicle level?"

### E5: Driving-quality metrics *(PIPF-TD3 / ILC-Q style)*
Logged during E1, no extra runs needed: lateral (cross-track) error mean and p95 against the lane centre, minimum clearance to other cars and obstacles, RMS longitudinal and lateral acceleration, jerk, speeding % (your speed-limit feature), red-light violations.

### E6: Robustness *(CA-MAPPO style + communication failures)*
- Observation noise: Gaussian noise on car observations at σ = 0, 0.05, 0.1, 0.2 (as a fraction of each feature's range).
- Communication faults specific to your design: master messages dropped 0 / 10 / 30%, delayed 0 / 1 / 3 s, and a **master outage** (master offline for 60 s, cars keep their last route).
- Metrics: success, collisions, ATT, and how much each degrades. Being honest about the single point of failure strengthens the paper, and MA-GRL raises this exact criticism of centralization.

### E7: Generalization to unseen maps *(MA-GRL transfer style)*
- Train on the 4×4 grid; test zero-shot on 5×5, 6×6 and an irregular grid (missing roads, different block sizes, different speed limits).
- The master's observations are per-candidate-route features, not map coordinates, so it should transfer. Report retention = ATT(trained on map) / ATT(zero-shot), as in MA-GRL.

### E8: Ablations *(from the spreadsheet's Fair Baselines sheet)*
| Ablation | Tests |
|---|---|
| Freeze routes after first assignment (no replanning) | Value of dynamic replanning |
| Master ignores car reports (knows only free-flow costs) | Value of the reporting channel |
| RL master → rule master (M-RL vs M-H) | Value of *learning* at the master |
| RL cars → Autopilot | Value of learned driving |
| Remove shared-edge cost / coordination | Route oscillation and bunching |
| No deadline / urgency observation | Value of time-aware routing |

### E9 (optional, strongest external evidence): same map as MA-GRL
MA-GRL's code and the SUMO MoST scenario are public. The master's routing logic (candidate routes + costs from reports) can be reimplemented in Python/TraCI and run on **Monaco MoST with MA-GRL's exact protocol**. That puts your method in *their* table on *their* map. The learned master may transfer directly, because its inputs are per-route features. This is a few days of work, but it is the only way to make a truly like-for-like numeric claim against a published paper.

---

## 4. Instrumentation still to build in the simulator

None of these exist yet:
1. **Evaluation mode:** fixed seeds, learning off, a set number of episodes, scripted closure schedules (E2), closures read from a file.
2. **CSV logger:** one row per trip (start/end time, free-flow time, distance, reroutes, result, collisions, min clearance, RMS acceleration, cross-track error) and one per second (throughput, average speed, active closures, messages sent).
3. **Routing-mode switch:** M-RL / M-H / D-SP / D-IND / D-V2V / D-GREEDY / RND, chosen per run.
4. **Scene parameters:** cars per city, NPC density, grid size / irregular map, intersection-only scene (E4).
5. **Noise and communication-fault parameters** (E6).
6. A small Python script that turns the CSVs into the paper's tables and plots with the statistics in E1.

---

## 5. Blocking issue: the cars must learn to drive first

Your current CityCars run (3.9M steps) completes only **about 5% of trips**: most trips fail by running more than 30 s past the deadline. Every comparison above uses the same car policy, so with 95% failures the routing methods can't be told apart, and the numbers would not be publishable. Before any experiment:
- Get the car policy to **≥90% trip success on open roads** (for example, curriculum on the deadline and trip length, stronger progress reward).
- Then train the master (stage 2) with 5 seeds.
- Freeze both models and run E1–E8 in evaluation mode.

---

## 6. Verification status of the sources

| Paper | Status |
|---|---|
| MA-GRL | ✔ Full text and tables read. Caveat: their *Greedy* baseline (143.6 s) is worse than *Random* (105.0 s), which is unusual; don't lean on that row |
| MA-DyRoLT | ✔ Full text and tables read |
| ASC-MAPPO | ✔ Exists; only the abstract is on the page (early access, PDF not read) |
| SMART | ✔ Read via arXiv 2509.15737 (v1, may differ from the journal version). arXiv lists **Xiaopeng Li** as an author where the spreadsheet says **Jinxin Liu**: check the journal byline |
| PIPF-TD3, CARLA review | ✔ Read on MDPI |
| CA-MAPPO | ✔ Exists (PMLR 260:1320–1335); only the abstract was readable |
| KTT-MAPPO, DA-MAPF, ILC-Q HRL, LLM-assisted HRL, RouteRL | ✘ ScienceDirect blocked automated access (CAPTCHA). Download the PDFs so the details can be checked. DA-MAPF's link (PII S1474-0346…) may belong to *Advanced Engineering Informatics* rather than *EAAI*: check the journal name and DOI |
