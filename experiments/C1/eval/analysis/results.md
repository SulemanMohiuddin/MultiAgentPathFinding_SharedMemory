# MAPF v2 evaluation results

Generated from 3600 episodes in `experiments/C1/eval`.

## 2 robots

| Condition | Metric | Mean | 95% CI | IQM | Seeds | Episodes |
|---|---|---|---|---|---|---|
| C1_greedy | Success rate | 0.896 | 0.889–0.903 | 0.897 | 5 | 1200 |
| C1_greedy | Goals reached share | 0.948 | 0.945–0.951 | 0.949 | 5 | 1200 |
| C1_greedy | Makespan (s) | 12.873 | 12.179–13.396 | 13.067 | 5 | 1200 |
| C1_greedy | Sum of costs / free-flow | 1.317 | 1.270–1.355 | 1.327 | 5 | 1200 |
| C1_greedy | Robot-robot collisions per robot-min | 0.143 | 0.096–0.199 | 0.132 | 5 | 1200 |
| C1_greedy | Wall collisions per robot-min | 1.723 | 1.575–1.871 | 1.739 | 5 | 1200 |
| C1_greedy | Deadlock rate | 0.014 | 0.003–0.031 | 0.008 | 5 | 1200 |
| C1_greedy | Throughput (goals/min) | 20.105 | 19.944–20.271 | 20.093 | 5 | 1200 |
| C1_greedy | Assignment cost / optimal | 1.031 | 1.031–1.031 | 1.031 | 5 | 1200 |
| C1_greedy | Comm load (floats per read) | 0.000 | 0.000–0.000 | 0.000 | 5 | 1200 |
| C1_hungarian | Success rate | 0.968 | 0.962–0.972 | 0.968 | 5 | 1200 |
| C1_hungarian | Goals reached share | 0.984 | 0.981–0.986 | 0.984 | 5 | 1200 |
| C1_hungarian | Makespan (s) | 8.639 | 8.419–8.859 | 8.637 | 5 | 1200 |
| C1_hungarian | Sum of costs / free-flow | 1.088 | 1.076–1.100 | 1.088 | 5 | 1200 |
| C1_hungarian | Robot-robot collisions per robot-min | 0.037 | 0.020–0.054 | 0.038 | 5 | 1200 |
| C1_hungarian | Wall collisions per robot-min | 1.408 | 1.244–1.549 | 1.443 | 5 | 1200 |
| C1_hungarian | Deadlock rate | 0.005 | 0.002–0.009 | 0.004 | 5 | 1200 |
| C1_hungarian | Throughput (goals/min) | 22.436 | 22.281–22.686 | 22.341 | 5 | 1200 |
| C1_hungarian | Assignment cost / optimal | 1.000 | 1.000–1.000 | 1.000 | 5 | 1200 |
| C1_hungarian | Comm load (floats per read) | 0.000 | 0.000–0.000 | 0.000 | 5 | 1200 |
| C1_random | Success rate | 0.942 | 0.938–0.948 | 0.939 | 5 | 1200 |
| C1_random | Goals reached share | 0.971 | 0.969–0.974 | 0.969 | 5 | 1200 |
| C1_random | Makespan (s) | 10.809 | 10.605–11.005 | 10.854 | 5 | 1200 |
| C1_random | Sum of costs / free-flow | 1.185 | 1.172–1.198 | 1.186 | 5 | 1200 |
| C1_random | Robot-robot collisions per robot-min | 0.118 | 0.084–0.151 | 0.121 | 5 | 1200 |
| C1_random | Wall collisions per robot-min | 1.533 | 1.312–1.714 | 1.600 | 5 | 1200 |
| C1_random | Deadlock rate | 0.010 | 0.003–0.020 | 0.007 | 5 | 1200 |
| C1_random | Throughput (goals/min) | 19.183 | 19.097–19.278 | 19.168 | 5 | 1200 |
| C1_random | Assignment cost / optimal | 1.191 | 1.191–1.191 | 1.191 | 5 | 1200 |
| C1_random | Comm load (floats per read) | 0.000 | 0.000–0.000 | 0.000 | 5 | 1200 |

## Tests against `C1_random` (Welch, Holm-corrected)

| Condition | Robots | Metric | Difference | t | p | p (Holm) | Unit |
|---|---|---|---|---|---|---|---|
| C1_greedy | 2 | Assignment cost / optimal | -0.160 | -1315665009889970.00 | 0.0000 | 0.0000 | seeds |
| C1_greedy | 2 | Robot-robot collisions per robot-min | 0.025 | 0.70 | 0.5081 | 1.0000 | seeds |
| C1_greedy | 2 | Wall collisions per robot-min | 0.191 | 1.31 | 0.2307 | 1.0000 | seeds |
| C1_greedy | 2 | Comm load (floats per read) | 0.000 | – | 1.0000 | 1.0000 | seeds |
| C1_greedy | 2 | Deadlock rate | 0.004 | 0.44 | 0.6754 | 1.0000 | seeds |
| C1_greedy | 2 | Goals reached share | -0.023 | -8.98 | 0.0000 | 0.0004 | seeds |
| C1_greedy | 2 | Makespan (s) | 2.064 | 5.40 | 0.0031 | 0.0314 | seeds |
| C1_greedy | 2 | Sum of costs / free-flow | 0.132 | 5.18 | 0.0042 | 0.0376 | seeds |
| C1_greedy | 2 | Success rate | -0.046 | -8.98 | 0.0000 | 0.0004 | seeds |
| C1_greedy | 2 | Throughput (goals/min) | 0.922 | 8.53 | 0.0001 | 0.0018 | seeds |
| C1_hungarian | 2 | Assignment cost / optimal | -0.191 | -2219309823173987.50 | 0.0000 | 0.0000 | seeds |
| C1_hungarian | 2 | Robot-robot collisions per robot-min | -0.081 | -3.70 | 0.0104 | 0.0834 | seeds |
| C1_hungarian | 2 | Wall collisions per robot-min | -0.125 | -0.86 | 0.4182 | 1.0000 | seeds |
| C1_hungarian | 2 | Comm load (floats per read) | 0.000 | – | 1.0000 | 1.0000 | seeds |
| C1_hungarian | 2 | Deadlock rate | -0.005 | -0.92 | 0.3975 | 1.0000 | seeds |
| C1_hungarian | 2 | Goals reached share | 0.013 | 5.81 | 0.0004 | 0.0049 | seeds |
| C1_hungarian | 2 | Makespan (s) | -2.170 | -12.26 | 0.0000 | 0.0000 | seeds |
| C1_hungarian | 2 | Sum of costs / free-flow | -0.097 | -9.65 | 0.0000 | 0.0002 | seeds |
| C1_hungarian | 2 | Success rate | 0.026 | 5.81 | 0.0004 | 0.0049 | seeds |
| C1_hungarian | 2 | Throughput (goals/min) | 3.253 | 24.78 | 0.0000 | 0.0000 | seeds |
