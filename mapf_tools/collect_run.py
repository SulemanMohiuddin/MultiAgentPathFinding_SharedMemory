"""Copies the parts of a finished training run that belong in git into an experiment folder.

results/<run-id>/ holds checkpoints and TensorBoard event files and is too large for git. This keeps:
    <dest>/<run-id>/<Behavior>.onnx      final model of each behaviour (Robot, Master)
    <dest>/<run-id>/configuration.yaml   the exact trainer configuration ML-Agents used
    <dest>/<run-id>/run_records/         runs/<run-id>.json and any resume records from train.ps1
    <dest>/<run-id>/checkpoints/         the intermediate models (<Behavior>-<step>.onnx)
    <dest>/<run-id>/console/             trainer console logs (results/_console/<run-id>_*.log)
    <dest>/<run-id>/scalars.csv          every TensorBoard scalar: behavior, segment, tag, step, wall_time, value
                                         (segment = 0 for the first start, 1 for the first resume, ...)
    <dest>/<run-id>/summary.json         final value of the main curves (last segment)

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
    recs = sorted(glob.glob(os.path.join(ROOT, "runs", a.run_id + ".json")) +
                  glob.glob(os.path.join(ROOT, "runs", a.run_id + ".resume-*.json")))
    if recs:
        os.makedirs(os.path.join(out, "run_records"), exist_ok=True)
        for r in recs:
            shutil.copy2(r, os.path.join(out, "run_records"))
        copied.append(f"run_records ({len(recs)})")
    else:
        print(f"warning: no run record for {a.run_id} (was the run started with mapf_tools/train.ps1?)")

    ckpts = []
    for behaviour_dir in sorted(glob.glob(os.path.join(src, "*"))):
        ckpts += glob.glob(os.path.join(behaviour_dir, "*-*.onnx"))
    if ckpts:
        os.makedirs(os.path.join(out, "checkpoints"), exist_ok=True)
        for c in ckpts:
            shutil.copy2(c, os.path.join(out, "checkpoints"))
        copied.append(f"checkpoints ({len(ckpts)})")

    logs = [l for l in sorted(glob.glob(os.path.join(a.results, "_console", a.run_id + "_*.log")))
            if "Step:" in open(l, encoding="utf-8", errors="ignore").read()]  # skip starts that never trained
    if logs:
        os.makedirs(os.path.join(out, "console"), exist_ok=True)
        for l in logs:
            shutil.copy2(l, os.path.join(out, "console"))
        copied.append(f"console ({len(logs)})")

    rows, summary = [], {}
    for behaviour_dir in sorted(glob.glob(os.path.join(src, "*"))):
        files = sorted(glob.glob(os.path.join(behaviour_dir, "events.out.tfevents*")), key=lambda f: int(os.path.basename(f).split(".")[3]))
        behaviour = os.path.basename(behaviour_dir)
        for seg, ev in enumerate(files):
            acc = EventAccumulator(ev, size_guidance={"scalars": 0})
            acc.Reload()
            for tag in acc.Tags().get("scalars", []):
                events = acc.Scalars(tag)
                for e in events:
                    rows.append((behaviour, seg, tag, e.step, f"{e.wall_time:.3f}", f"{e.value:.6g}"))
                if tag in MAIN and events:
                    summary.setdefault(behaviour, {})[tag] = {"step": events[-1].step, "value": events[-1].value,
                                                               "segment": seg}
    with open(os.path.join(out, "scalars.csv"), "w", newline="", encoding="utf-8") as f:
        w = csv.writer(f)
        w.writerow(["behavior", "segment", "tag", "step", "wall_time", "value"])
        w.writerows(rows)
    with open(os.path.join(out, "summary.json"), "w", encoding="utf-8") as f:
        json.dump(summary, f, indent=2)
    print(f"{out}: {', '.join(copied)}, scalars.csv ({len(rows)} points), summary.json")


if __name__ == "__main__":
    main()
