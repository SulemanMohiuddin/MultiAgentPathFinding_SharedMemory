"""
MAPF v2 evaluation analysis. Every number in the paper should come from this script.

Reads every EvalLogs/*.csv (one row per episode, written by Unity), groups episodes by
condition and team size, and reports for each metric:
  * the mean over training seeds (the unit of replication is the training seed, i.e. the
    robot/master model; episodes within one seed are not independent replicates),
  * a 95% bootstrap confidence interval over seeds (10,000 resamples),
  * the interquartile mean (IQM) over seeds (rliable style),
  * Welch's t-test of each condition against a baseline condition, on per-seed means,
    with Holm correction across all comparisons.
With a single seed per condition the script falls back to episode-level statistics and
marks the row "1 seed (episode-level, not a replicate)".

Usage (from the project folder):
  python mapf_tools/analyze_eval.py --baseline C2_hungarian [--logs EvalLogs] [--out Docs/mapf_results]
"""
import argparse
import csv
import glob
import math
import os
import random
from collections import defaultdict

METRICS = [
    ("success", "Success rate", True),
    ("goals_share", "Goals reached share", True),
    ("makespan_s", "Makespan (s)", False),
    ("soc_ratio", "Sum of costs / free-flow", False),
    ("coll_robot_per_robot_min", "Robot-robot collisions per robot-min", False),
    ("coll_wall_per_robot_min", "Wall collisions per robot-min", False),
    ("deadlock", "Deadlock rate", False),
    ("throughput_per_min", "Throughput (goals/min)", True),
    ("assign_ratio", "Assignment cost / optimal", False),
    ("master_agree", "Master agrees with Hungarian", True),
    ("comm_floats_per_read", "Comm load (floats per read)", False),
]


def fnum(x):
    try:
        return float(x)
    except (TypeError, ValueError):
        return None


def derive(row):
    n = max(1.0, fnum(row["num_robots"]) or 1.0)
    minutes = max(1e-3, (fnum(row["duration_s"]) or 0) / 60.0)
    out = {k: fnum(row.get(k)) for k in ("success", "makespan_s", "deadlock", "throughput_per_min",
                                         "master_agree", "comm_floats_per_read")}
    gt = fnum(row["goals_total"]) or 0
    out["goals_share"] = (fnum(row["goals_reached"]) or 0) / gt if gt else None
    soc, ff = fnum(row.get("sum_of_costs_s")), fnum(row.get("free_flow_soc_s"))
    out["soc_ratio"] = soc / ff if soc is not None and ff else None
    out["coll_robot_per_robot_min"] = (fnum(row["coll_robot"]) or 0) / (n * minutes)
    out["coll_wall_per_robot_min"] = (fnum(row["coll_wall"]) or 0) / (n * minutes)
    ac, ao = fnum(row.get("assign_cost")), fnum(row.get("assign_cost_opt"))
    out["assign_ratio"] = ac / ao if ac is not None and ao else None
    return out


def mean(v):
    return sum(v) / len(v) if v else float("nan")


def sd(v):
    if len(v) < 2:
        return float("nan")
    m = mean(v)
    return math.sqrt(sum((x - m) ** 2 for x in v) / (len(v) - 1))


def iqm(v):
    s = sorted(v)
    k = len(s) // 4
    core = s[k:len(s) - k] if len(s) >= 4 else s
    return mean(core)


def bootstrap_ci(v, reps=10000, seed=0):
    if len(v) < 2:
        return (float("nan"), float("nan"))
    rng = random.Random(seed)
    ms = sorted(mean([rng.choice(v) for _ in v]) for _ in range(reps))
    return ms[int(0.025 * reps)], ms[int(0.975 * reps) - 1]


# ---- Student t CDF via the regularized incomplete beta function (no scipy needed) ----
def _betacf(a, b, x):
    qab, qap, qam = a + b, a + 1.0, a - 1.0
    c, d = 1.0, 1.0 - qab * x / qap
    d = 1.0 / (d if abs(d) > 1e-300 else 1e-300)
    h = d
    for m in range(1, 300):
        m2 = 2 * m
        aa = m * (b - m) * x / ((qam + m2) * (a + m2))
        d = 1.0 + aa * d; d = 1.0 / (d if abs(d) > 1e-300 else 1e-300)
        c = 1.0 + aa / c if abs(c) > 1e-300 else 1e300
        h *= d * c
        aa = -(a + m) * (qab + m) * x / ((a + m2) * (qap + m2))
        d = 1.0 + aa * d; d = 1.0 / (d if abs(d) > 1e-300 else 1e-300)
        c = 1.0 + aa / c if abs(c) > 1e-300 else 1e300
        de = d * c
        h *= de
        if abs(de - 1.0) < 3e-12:
            break
    return h


def betainc(a, b, x):
    if x <= 0:
        return 0.0
    if x >= 1:
        return 1.0
    lbeta = math.lgamma(a + b) - math.lgamma(a) - math.lgamma(b) + a * math.log(x) + b * math.log(1 - x)
    if x < (a + 1) / (a + b + 2):
        return math.exp(lbeta) * _betacf(a, b, x) / a
    return 1.0 - math.exp(lbeta) * _betacf(b, a, 1 - x) / b


def welch(a, b):
    """Two-sided Welch t-test. Returns (t, df, p)."""
    if len(a) < 2 or len(b) < 2:
        return float("nan"), float("nan"), float("nan")
    va, vb = sd(a) ** 2 / len(a), sd(b) ** 2 / len(b)
    if va + vb == 0:
        return float("nan"), float("nan"), (1.0 if mean(a) == mean(b) else 0.0)
    t = (mean(a) - mean(b)) / math.sqrt(va + vb)
    df = (va + vb) ** 2 / ((va ** 2) / (len(a) - 1) + (vb ** 2) / (len(b) - 1))
    p = betainc(df / 2, 0.5, df / (df + t * t))
    return t, df, p


def holm(pvals):
    idx = sorted(range(len(pvals)), key=lambda i: pvals[i])
    adj, running = [None] * len(pvals), 0.0
    for rank, i in enumerate(idx):
        running = max(running, min(1.0, (len(pvals) - rank) * pvals[i]))
        adj[i] = running
    return adj


def fmt(x, d=3):
    return "–" if x is None or (isinstance(x, float) and math.isnan(x)) else f"{x:.{d}f}"


def main():
    ap = argparse.ArgumentParser()
    ap.add_argument("--logs", default="EvalLogs")
    ap.add_argument("--baseline", default=None, help="condition name to test the others against")
    ap.add_argument("--out", default=os.path.join("Docs", "mapf_results"))
    args = ap.parse_args()

    rows = []
    for f in sorted(glob.glob(os.path.join(args.logs, "*.csv"))):
        with open(f, newline="", encoding="utf-8") as fh:
            for r in csv.DictReader(fh):
                r["_file"] = os.path.basename(f)
                rows.append(r)
    if not rows:
        print("No CSV files in", args.logs)
        return

    # (condition, num_robots) -> seed tag -> list of derived episode dicts
    groups = defaultdict(lambda: defaultdict(list))
    for r in rows:
        seed_tag = (r.get("robot_model") or "") + "|" + (r.get("master_model") or "")
        if seed_tag == "|":
            seed_tag = "no-model:" + r["_file"]
        groups[(r["condition"].strip(), r["num_robots"])][seed_tag].append(derive(r))

    os.makedirs(args.out, exist_ok=True)
    summary, lines = [], ["# MAPF v2 evaluation results", "",
                          f"Generated from {len(rows)} episodes in `{args.logs}`.", ""]
    per_seed_means = {}
    for (cond, n), seeds in sorted(groups.items()):
        for key, label, _ in METRICS:
            seed_means = []
            episodes = []
            for eps in seeds.values():
                vals = [e[key] for e in eps if e.get(key) is not None]
                if vals:
                    seed_means.append(mean(vals))
                    episodes.extend(vals)
            if not seed_means:
                continue
            per_seed_means[(cond, n, key)] = (seed_means, episodes)
            if len(seed_means) >= 2:
                lo, hi = bootstrap_ci(seed_means)
                m, note = mean(seed_means), f"{len(seed_means)} seeds"
                spread = sd(seed_means)
                q = iqm(seed_means)
            else:
                lo, hi = bootstrap_ci(episodes)
                m, note = mean(episodes), "1 seed (episode-level, not a replicate)"
                spread, q = sd(episodes), iqm(episodes)
            summary.append(dict(condition=cond, num_robots=n, metric=key, mean=m, sd=spread, iqm=q,
                                ci_lo=lo, ci_hi=hi, seeds=len(seed_means), episodes=len(episodes), note=note))

    # tests against the baseline
    tests = []
    if args.baseline:
        for (cond, n, key), (sm, ep) in per_seed_means.items():
            if cond == args.baseline or (args.baseline, n, key) not in per_seed_means:
                continue
            bsm, bep = per_seed_means[(args.baseline, n, key)]
            a, b, unit = (sm, bsm, "seeds") if len(sm) >= 2 and len(bsm) >= 2 else (ep, bep, "episodes")
            t, df, p = welch(a, b)
            if not math.isnan(p):
                tests.append(dict(condition=cond, num_robots=n, metric=key, diff=mean(a) - mean(b),
                                  t=t, df=df, p=p, unit=unit))
        for t_, adj in zip(tests, holm([t["p"] for t in tests])):
            t_["p_holm"] = adj

    # write
    with open(os.path.join(args.out, "summary.csv"), "w", newline="", encoding="utf-8") as fh:
        w = csv.DictWriter(fh, fieldnames=list(summary[0].keys()))
        w.writeheader(); w.writerows(summary)
    if tests:
        with open(os.path.join(args.out, "tests.csv"), "w", newline="", encoding="utf-8") as fh:
            w = csv.DictWriter(fh, fieldnames=list(tests[0].keys()))
            w.writeheader(); w.writerows(tests)

    labels = {k: l for k, l, _ in METRICS}
    for n in sorted({s["num_robots"] for s in summary}, key=lambda x: int(x)):
        lines += [f"## {n} robots", "", "| Condition | Metric | Mean | 95% CI | IQM | Seeds | Episodes |",
                  "|---|---|---|---|---|---|---|"]
        for s in summary:
            if s["num_robots"] != n:
                continue
            lines.append(f"| {s['condition']} | {labels[s['metric']]} | {fmt(s['mean'])} | "
                         f"{fmt(s['ci_lo'])}–{fmt(s['ci_hi'])} | {fmt(s['iqm'])} | {s['seeds']} | {s['episodes']} |")
        lines.append("")
    if tests:
        lines += [f"## Tests against `{args.baseline}` (Welch, Holm-corrected)", "",
                  "| Condition | Robots | Metric | Difference | t | p | p (Holm) | Unit |", "|---|---|---|---|---|---|---|---|"]
        for t in sorted(tests, key=lambda t: (t["num_robots"], t["condition"], t["metric"])):
            lines.append(f"| {t['condition']} | {t['num_robots']} | {labels[t['metric']]} | {fmt(t['diff'])} | "
                         f"{fmt(t['t'], 2)} | {fmt(t['p'], 4)} | {fmt(t['p_holm'], 4)} | {t['unit']} |")
    with open(os.path.join(args.out, "results.md"), "w", encoding="utf-8") as fh:
        fh.write("\n".join(lines) + "\n")
    print("\n".join(lines))
    print("\nWrote", os.path.join(args.out, "results.md"))


if __name__ == "__main__":
    main()
