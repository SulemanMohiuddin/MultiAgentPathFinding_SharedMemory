"""Copies the parts of a finished training run that belong in git into an experiment folder.

results/<run-id>/ holds checkpoints and TensorBoard event files and is too large for git. This keeps:
    <dest>/<run-id>/<Behavior>.onnx      final model of each behaviour (Robot, Master)
    <dest>/<run-id>/configuration.yaml   the exact trainer configuration ML-Agents used
    <dest>/<run-id>/run_record.json      runs/<run-id>.json from train.ps1 (commit, seed, versions)
    <dest>/<run-id>/scalars.csv          every TensorBoard scalar: behavior, tag, step, wall_time, value
    <dest>/<run-id>/summary.json         final value of the main curves

    venv\\Scripts\\python.exe mapf_tools\\collect_run.py MapfC1_Base_s1 --dest experiments\\C1\\training
"""
import argparse, csv, glob, json, os, shutil

from tensorboard.backend.event_processing.event_accumulator import EventAccumulator

ROOT = os.path.dirname(os.path.dirname(os.path.abspath(__file__)))
MAIN = ["Environment/Cumulative Reward", "Environment/Group Cumulative Reward", "Environment/Episode Length",
        "MAPF/Success", "MAPF/Deadlock", "MAPF/Makespan (s)"]


def main():
    ap = argparse.ArgumentParser()
    ap.add_argument("run_id")
    ap.add_argument("--dest", required=True, help="experiment folder, e.g. experiments/C1/training")
    ap.add_argument("--results", default=os.path.join(ROOT, "results"))
    a = ap.parse_args()

    src = os.path.join(a.results, a.run_id)
    if not os.path.isdir(src):
        raise SystemExit(f"Run not found: {src}")
    out = os.path.join(a.dest, a.run_id)
    os.makedirs(out, exist_ok=True)

    copied = []
    for onnx in glob.glob(os.path.join(src, "*.onnx")):
        shutil.copy2(onnx, out); copied.append(os.path.basename(onnx))
    cfg = os.path.join(src, "configuration.yaml")
    if os.path.exists(cfg):
        shutil.copy2(cfg, out); copied.append("configuration.yaml")
    rec = os.path.join(ROOT, "runs", a.run_id + ".json")
    if os.path.exists(rec):
        shutil.copy2(rec, os.path.join(out, "run_record.json")); copied.append("run_record.json")
    else:
        print(f"warning: no run record {rec} (was the run started with mapf_tools/train.ps1?)")

    rows, summary = [], {}
    for behaviour_dir in sorted(glob.glob(os.path.join(src, "*"))):
        if not glob.glob(os.path.join(behaviour_dir, "events.out.tfevents*")):
            continue
        behaviour = os.path.basename(behaviour_dir)
        acc = EventAccumulator(behaviour_dir, size_guidance={"scalars": 0})
        acc.Reload()
        for tag in acc.Tags().get("scalars", []):
            events = acc.Scalars(tag)
            for e in events:
                rows.append((behaviour, tag, e.step, f"{e.wall_time:.3f}", f"{e.value:.6g}"))
            if tag in MAIN and events:
                summary.setdefault(behaviour, {})[tag] = {"step": events[-1].step, "value": events[-1].value}
    with open(os.path.join(out, "scalars.csv"), "w", newline="", encoding="utf-8") as f:
        w = csv.writer(f)
        w.writerow(["behavior", "tag", "step", "wall_time", "value"])
        w.writerows(rows)
    with open(os.path.join(out, "summary.json"), "w", encoding="utf-8") as f:
        json.dump(summary, f, indent=2)
    print(f"{out}: {', '.join(copied)}, scalars.csv ({len(rows)} points), summary.json")


if __name__ == "__main__":
    main()
