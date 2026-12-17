"""Summarise REAL-GAME trial folders written by the plugin's trial runner
(CUNAV_TRIALS) into JSON + Markdown. Synthetic results are reported elsewhere
(scripts/evaluate.py); the two are never mixed.

    python scripts/summarize_trials.py TRIAL_DIR [TRIAL_DIR ...] --out docs/playtest/real_game
"""
from __future__ import annotations

import argparse
import json
import os
import statistics


def load(d):
    rows = [json.loads(l) for l in open(os.path.join(d, "results.jsonl")) if l.strip()]
    return rows


def main():
    ap = argparse.ArgumentParser()
    ap.add_argument("dirs", nargs="+")
    ap.add_argument("--out", required=True)
    ap.add_argument("--label", action="append", default=[], help="label per dir (same order)")
    args = ap.parse_args()
    sessions = []
    for i, d in enumerate(args.dirs):
        rows = load(d)
        sess = next((r for r in rows if r["kind"] == "session"), {})
        calib = [r for r in rows if r["kind"] == "calib" and "error" not in r]
        nav = [r for r in rows if r["kind"] == "nav"]
        ran = [r for r in nav if "status" in r]
        skipped = [r for r in nav if "error" in r]
        ok = [r for r in ran if r["status"] == "Arrived"]
        safety = [r for r in rows if r["kind"] == "safety"]
        errs = [abs(r["err_x"]) for r in ok]
        sessions.append(dict(
            label=args.label[i] if i < len(args.label) else os.path.basename(d.rstrip("/")),
            scene=sess.get("scene"), generated_world=sess.get("generated_world"), body=sess.get("body"),
            calibration=[dict(name=c["name"], max_err=c["max_err"], lag=c["lag"], real_end=c["real_end"],
                              sim_end=c["sim_end"], real_apex=c["real_apex"], sim_apex=c["sim_apex"]) for c in calib],
            navigation=dict(
                attempted=len(ran), arrived=len(ok), skipped_no_test_target=len(skipped),
                success_rate=round(len(ok) / len(ran), 3) if ran else None,
                statuses={s: sum(1 for r in ran if r["status"] == s) for s in sorted({r["status"] for r in ran})},
                median_abs_err_x=round(statistics.median(errs), 3) if errs else None,
                max_abs_err_x=round(max(errs), 3) if errs else None,
                time_over_planned=round(statistics.median(r["seconds"] / max(r["planned_seconds"], 0.02) for r in ok), 3) if ok else None,
                routes_with_jumps=sum(1 for r in ok if "jump" in r.get("route_kinds", "")),
                routes_with_drops=sum(1 for r in ok if "drop" in r.get("route_kinds", "")),
                routes_with_climbs=sum(1 for r in ok if "climb" in r.get("route_kinds", "") or "grab" in r.get("route_kinds", "")),
                routes_with_crawls=sum(1 for r in ok if "crawl" in r.get("route_kinds", "")),
                failures=[dict(trial=r["trial"], status=r["status"], reason=r["reason"], route=r.get("route_kinds")) for r in ran
                          if r["status"] != "Arrived"],
            ),
            safety=[dict(test=s["test"], passed=s.get("pass"), detail={k: v for k, v in s.items() if k not in ("kind", "test", "pass")})
                    for s in safety],
        ))
    os.makedirs(args.out, exist_ok=True)
    with open(os.path.join(args.out, "real_game_trials.json"), "w") as f:
        json.dump(dict(data_source="REAL GAME (C:U 1.0.1, Wine, -batchmode -nographics, automated trial runner)",
                       sessions=sessions), f, indent=2)
    L = ["# Real-game trial results", "",
         "Data source: **the actual game** (Casualties: Unknown 1.0.1, Windows build under Wine, headless "
         "`-batchmode -nographics`), driven only through the navigator's virtual movement keys by the plugin's "
         "automated trial runner. Destinations are picked from places the planner considers reachable, so these "
         "numbers measure execution (does the character get there), not map coverage. Synthetic-simulator "
         "results are reported separately.", ""]
    for s in sessions:
        n = s["navigation"]
        L += [f"## {s['label']}", "",
              f"- scene `{s['scene']}`, generated world: {s['generated_world']}; body: run {s['body'].get('run_speed')} u/s, "
              f"jump {s['body'].get('jump_velocity')} u/s, can jump: {s['body'].get('can_jump')}",
              f"- navigation: **{n['arrived']}/{n['attempted']} arrived** ({n['statuses']}); "
              f"{n['skipped_no_test_target']} trials skipped (no test destination from that spot)",
              f"- arrival error |x|: median {n['median_abs_err_x']} blocks, max {n['max_abs_err_x']}; "
              f"time / planned (median): {n['time_over_planned']}",
              f"- arrived routes using jumps {n['routes_with_jumps']}, drops {n['routes_with_drops']}, "
              f"climbing {n['routes_with_climbs']}, crawling {n['routes_with_crawls']}"]
        for fl in n["failures"]:
            L.append(f"- failure: trial {fl['trial']} {fl['status']} ({fl['reason']}), route {fl['route']}")
        if s["calibration"]:
            L += ["", "| calibration program | max |real−sim| (blocks) | real end | sim end | real apex | sim apex |", "|---|---|---|---|---|---|"]
            for c in s["calibration"]:
                L.append(f"| {c['name']} | {c['max_err']} | {c['real_end']} | {c['sim_end']} | {c['real_apex']} | {c['sim_apex']} |")
        if s["safety"]:
            L += ["", "| safety test | passed | detail |", "|---|---|---|"]
            for t in s["safety"]:
                L.append(f"| {t['test']} | {t['passed']} | {json.dumps(t['detail'])} |")
        L.append("")
    with open(os.path.join(args.out, "README.md"), "w") as f:
        f.write("\n".join(L))
    print("\n".join(L))


if __name__ == "__main__":
    main()
