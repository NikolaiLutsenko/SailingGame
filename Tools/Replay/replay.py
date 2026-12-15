"""Battle replays (MECHANICS.md M11.11) for Claude: what a battle looked like at a second, and answers to the replay's chat.

  python Tools/Replay/replay.py list
  python Tools/Replay/replay.py at <id|last> <t> [--span 4]    state, the sides' reasons over t +- span, thoughts, the log
  python Tools/Replay/replay.py held <id|last>                 every "could fire, did not" moment with its reasons
  python Tools/Replay/replay.py questions                      questions without an answer
  python Tools/Replay/replay.py answer <n> "<text>"            shown in the game's chat at once

--dir: the game's Logs folder (default Builds/Game/Logs of this copy; the editor's is SailingGame/Logs).
Follow the questions while the game runs: tail -n 0 -F <Logs>/replays/chat/questions.jsonl
"""
import argparse
import json
import re
import sys
from collections import Counter
from pathlib import Path

ROOT = Path(__file__).resolve().parents[2]
SIDES = ("port", "stbd")
AMMO = ("round", "chain", "grape")


def lines(path):
    with open(path, encoding="utf-8") as f:
        for text in f:
            try:
                yield json.loads(text)
            except ValueError:
                pass  # the last line of a game closed midway


def replay_path(logs, battle):
    if battle == "last":
        found = sorted((logs / "replays").glob("replay_*.jsonl"))
        if not found:
            sys.exit("no replays in " + str(logs / "replays"))
        return found[-1]
    return logs / "replays" / f"replay_{battle}.jsonl"


def side_text(g):
    s = (f"{SIDES[g['b']]:4} {AMMO[g['k']]:5} loaded {g['ld']}/{g['gn']} ({g['pr'] * 100:.0f}%, {g['rl']:.1f} s left), converged {(1 - g['bl']) * 100:.0f}%, "
         f"enemy {g.get('d', 0):.0f} m of {g['rc']:.0f}, " + (f"{g['br']} guns bear" if g.get("br") else f"{g.get('ms', 0):.0f} deg off the sector"))
    if "x" in g:
        s += f" | {g['x']}"
    if g.get("nu"):
        s += (f" | chance {g['ch']:.2f} settled {g['se']:.2f} full {g['fu']:.2f} need {g['nd']:.2f}; waits for converged {(1 - g['wb']) * 100:.0f}%; "
              f"bear share {g['bs']:.2f}; sinA {g['sn']:.2f}; aim {g['ad']:.0f} m, reach {g['ar']:.0f}; loss ok {g['lo']:.2f}{'; LAST CHANCE' if g.get('lc') else ''}")
    return s


def kind(why):
    """The reason without its numbers."""
    return re.sub(r"\s+", " ", re.sub(r"\(.*?\)|[-+]?\d+([.,]\d+)?( m|%|°(/s)?)?( of)?", "", why.split(":")[0])).strip()


def could(g):
    return g["gn"] > 0 and g["ld"] > 0 and g.get("br", 0) > 0 and 0 < g.get("d", 0) <= g["rc"]


def at(logs, battle, t, span):
    path = replay_path(logs, battle)
    data = list(lines(path))
    head, names = data[0], {s["i"]: f"{s['name']}{' (player)' if s['role'] == 0 else ''}" for s in data[0]["ships"]}
    print(f"{head['id']} v{head['version']} {head['label']}")
    for i, name in names.items():
        poses = [p for p in data if p["e"] == "p" and p["s"] == i and p["t"] <= t + 0.05]
        if poses:
            p = poses[-1]
            print(f"\n{name} at {p['t']}: heading {p['ey']:.0f} (model yaw), {p.get('v', 0):.1f} m/s, helm {p.get('h', 0):+.2f}, rudder {p.get('rd', 0):+.2f}, sails {p.get('st')}/3, "
                  f"hp {p.get('hp', 0):.0f}, crew {p.get('cr')}, water {p.get('fl', 0):.2f}, rig {p.get('rg', 0):.2f}"
                  + (f"; mode {p['mo']}, wants heading {p['wt']:.0f}, volley turn {('-', 'port', 'stbd')[p['vt']]}" if "mo" in p else ""))
        for b in (0, 1):
            last = None
            for g in data:
                if g["e"] != "g" or g["s"] != i or g["b"] != b or abs(g["t"] - t) > span:
                    continue
                key = (could(g), g["ld"] > 0, kind(g.get("x", "")))
                near = abs(g["t"] - t) < 0.11
                if key != last or near:
                    print(f"  {'>' if near else ' '} {g['t']:7.2f} {'COULD' if could(g) else '     '} {side_text(g)}")
                last = key
    print("\nevents:")
    for e in data:
        if e["e"] in ("k", "f", "r", "end") and abs(e["t"] - t) <= max(span, 6):
            what = {"k": "thinks", "f": "FIRES", "r": "result", "end": "END"}[e["e"]]
            who = names.get(e.get("s"), "") if e["e"] in ("k", "f") else ""
            rest = e.get("x") or {k: v for k, v in e.items() if k not in ("e", "t", "s")}
            print(f"  {e['t']:7.2f} {who} {what}: {rest}")
    log = logs / "battles" / f"battle_{head['id']}.jsonl"
    if log.exists():
        print("\nlog:")
        for e in lines(log):
            if e["e"] in ("log", "decision", "order") and abs(e["t"] - t) <= span and (e["e"] != "log" or "[AI]" in e["text"]):
                rest = e.get("text") or {k: e[k] for k in ("ship", "move", "noMove", "how", "go", "lean", "worth", "risk", "chance", "order", "value") if k in e}
                print(f"  {e['t']:7.2f} {rest}")


def held(logs, battle):
    data = list(lines(replay_path(logs, battle)))
    bots = [s["i"] for s in data[0]["ships"] if s["role"] != 0]
    end = next((e["t"] for e in data if e["e"] == "end"), float("inf"))
    total = Counter()
    for i in bots:
        for b in (0, 1):
            run = []

            def finish():
                if run and run[-1]["t"] - run[0]["t"] >= 2:
                    why = Counter(kind(g.get("x", "")) for g in run)
                    total.update(why)
                    print(f"{run[0]['t']:7.1f}-{run[-1]['t']:7.1f} ship {i} {SIDES[b]}: " + ", ".join(f"{k} {n * 0.2:.1f} s" for k, n in why.most_common(4)))
                run.clear()

            for g in data:
                if g["e"] != "g" or g["s"] != i or g["b"] != b or g["t"] > end:
                    continue
                if could(g):
                    run.append(g)
                else:
                    finish()
            finish()
    print("in all: " + ", ".join(f"{k} {n * 0.2:.0f} s" for k, n in total.most_common()))


def main():
    sys.stdout.reconfigure(encoding="utf-8")
    ap = argparse.ArgumentParser(description=__doc__, formatter_class=argparse.RawDescriptionHelpFormatter)
    ap.add_argument("--dir", type=Path, default=ROOT / "SailingGame/Builds/Game/Logs")
    sub = ap.add_subparsers(dest="command", required=True)
    sub.add_parser("list")
    p = sub.add_parser("at")
    p.add_argument("battle")
    p.add_argument("t", type=float)
    p.add_argument("--span", type=float, default=4)
    sub.add_parser("held").add_argument("battle")
    sub.add_parser("questions")
    p = sub.add_parser("answer")
    p.add_argument("n", type=int)
    p.add_argument("text")
    a = ap.parse_args()
    chat = a.dir / "replays" / "chat"
    asked = list(lines(chat / "questions.jsonl")) if (chat / "questions.jsonl").exists() else []
    if a.command == "list":
        for f in sorted((a.dir / "replays").glob("*.info.json")):
            i = json.loads(f.read_text(encoding="utf-8"))
            print(i["id"], f"{i['duration']:.0f} s", i["outcome"] or "unfinished", i["label"])
    elif a.command == "at":
        at(a.dir, a.battle, a.t, a.span)
    elif a.command == "held":
        held(a.dir, a.battle)
    elif a.command == "questions":
        done = {x["n"] for x in lines(chat / "answers.jsonl")} if (chat / "answers.jsonl").exists() else set()
        for q in asked:
            if q["n"] not in done:
                print(q["n"], q["replay"], f"{q['t']:.1f}", q["text"])
    elif a.command == "answer":
        if not any(q["n"] == a.n for q in asked):
            sys.exit(f"no question {a.n}")
        with open(chat / "answers.jsonl", "a", encoding="utf-8", newline="\n") as f:
            f.write(json.dumps({"n": a.n, "text": a.text}, ensure_ascii=False) + "\n")


main()
