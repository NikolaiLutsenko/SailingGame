#!/usr/bin/env python3
"""Arena report (MECHANICS.md M20.6): reads every worker's arena_index.jsonl and status.json of a run and writes
report.html (progress + tables) and report.json (the same numbers, for reading by a script or by Claude).

    python arena_report.py <run folder> [--no-refresh]
"""
import glob, html, json, math, os, statistics, sys, time
from collections import defaultdict

AXES = [("aggression", "Агресивність"), ("risk", "Ризик"), ("range", "Дистанція"), ("fireDiscipline", "Вогонь"),
        ("rigTarget", "Ціль: рангоут"), ("crewTarget", "Жорстокість"), ("manoeuvre", "Маневр"),
        ("seamanship", "Морська вправність"), ("cunning", "Хитрість"), ("nerve", "Витримка"), ("repairDelay", "Ремонт потім"),
        ("predation", "Хижість"), ("stubbornness", "Упертість"), ("unpredictability", "Непередбачуваність"),
        ("learning", "Пам'ять"), ("temper", "Запальність"), ("mind", "Розум")]
TRICKS = [("cripple", "Добити каліку"), ("feint", "Фальшивий відступ"),
          ("tacticalRepair", "Тактичний ремонт"), ("crossBow", "Перетнути курс"), ("mastHunt", "Полювання на щоглу"),
          ("weatherGauge", "Навітряна позиція"), ("hitRepairer", "Бити того, хто ремонтується"), ("chase", "Переслідування")]
AMMO = ["Ядра", "Книпелі", "Картеч"]
OUTCOME_UA = {"A won": "перемога A", "B won": "перемога B", "A escaped": "A втік", "B escaped": "B втік",
              "time out": "час вийшов", "broke off": "розійшлись (тиша, ніхто не тікав)", "aborted": "перервано"}
END_UA = {"sunk": "потонув", "struck": "здався", "unmanned": "без команди", "exploded": "вибух погреба",
          "fighting": "у строю", "?": "?"}
LEVELS = ["Easy", "Normal", "Hard"]


def load(run):
    battles, status = [], []
    for path in sorted(glob.glob(os.path.join(run, "w*", "arena_index.jsonl"))):
        with open(path, encoding="utf-8") as f:
            for line in f:
                line = line.strip()
                if not line.endswith("}"):
                    continue          # a line cut short by a kill
                try:
                    battles.append(json.loads(line))
                except json.JSONDecodeError:
                    pass
    for path in sorted(glob.glob(os.path.join(run, "w*", "status.json"))):
        try:
            with open(path, encoding="utf-8") as f:
                s = json.load(f)
            s["age"] = time.time() - os.path.getmtime(path)
            status.append(s)
        except (OSError, json.JSONDecodeError):
            pass
    cfg = {}
    try:
        with open(os.path.join(run, "run.json"), encoding="utf-8-sig") as f:
            cfg = json.load(f)
    except (OSError, json.JSONDecodeError):
        pass
    return battles, status, cfg


def pct(a, b):
    return 100.0 * a / b if b else 0.0


def mean(xs):
    xs = list(xs)
    return sum(xs) / len(xs) if xs else 0.0


def med(xs):
    xs = list(xs)
    return statistics.median(xs) if xs else 0.0


def quant(xs, q):
    xs = sorted(xs)
    return xs[min(len(xs) - 1, int(q * len(xs)))] if xs else 0.0


def corr(xs, ys):
    n = len(xs)
    if n < 3:
        return 0.0
    mx, my = sum(xs) / n, sum(ys) / n
    sx = math.sqrt(sum((x - mx) ** 2 for x in xs)); sy = math.sqrt(sum((y - my) ** 2 for y in ys))
    return sum((x - mx) * (y - my) for x, y in zip(xs, ys)) / (sx * sy) if sx > 0 and sy > 0 else 0.0


def wilson(w, n):
    """Half-width of the 95% interval of a share, in points."""
    if n == 0:
        return 0.0
    p = w / n
    return 100.0 * 1.96 * math.sqrt(max(p * (1 - p), 1e-9) / n)


def sides(b):
    """(side, other side, won) for both ships of a battle."""
    return [(b["a"], b["b"]), (b["b"], b["a"])]


def analyse(battles, status, cfg):
    R = {"battles": len(battles)}
    fought = [b for b in battles if b["outcome"] != "aborted"]
    decided = [b for b in fought if b["winner"] in ("A", "B")]

    # ---- progress
    # a run with one pool for all copies (cfg "pool", M20.6): the copies have no share of their own
    target = cfg.get("battles", 0) if cfg.get("pool") else (sum(s.get("target", 0) for s in status) or cfg.get("battlesPerWorker", 0) * cfg.get("workers", 0))
    live = [s for s in status if s["age"] < 30 and s.get("state") not in ("stopped",)]
    R["progress"] = {
        "done": len(battles), "target": target,
        "workers": len(status), "workersLive": len(live),
        "battlesPerHour": sum(s.get("battlesPerHour", 0) for s in live),
        "speed": sum(s.get("speed", 0) for s in live),
        "etaSec": max([s.get("etaSec", -1) for s in live] or [-1]),
        "gameHours": sum(b["dur"] for b in battles) / 3600.0,
        "errors": sum(s.get("errors", 0) for s in status),
        "version": sorted({b.get("v") for b in battles}),
    }
    R["workers"] = [{k: s.get(k) for k in ("worker", "state", "done", "target", "speed", "battlesPerHour", "etaSec", "errors", "last", "updated")}
                    | {"age": round(s["age"])} for s in status]

    # ---- outcomes
    out = defaultdict(int)
    for b in battles:
        out[b["outcome"]] += 1
    ends = defaultdict(int)
    for b in decided:
        loser = b["b"] if b["winner"] == "A" else b["a"]
        ends[loser["end"]] += 1
    durs = [b["dur"] for b in fought]
    R["outcomes"] = {"by": dict(out), "loserEnd": dict(ends),
                     "dur": {"median": med(durs), "p10": quant(durs, 0.1), "p90": quant(durs, 0.9), "max": max(durs or [0])},
                     "sideAWin": pct(sum(1 for b in decided if b["winner"] == "A"), len(decided))}

    # ---- ship against ship, level against level
    def matrix(key):
        # (row, col) -> sides, row's wins, row's losses, sum of durations. A battle with the same row and column (Hard
        # against Hard) is here twice, once from each side: the battle count below halves it. Neither won (escape, time
        # out) is its own share: the row's wins and losses alone do not add up to 100% (2026-12-11, the user asked where
        # the other 72% of Hard against Hard went)
        m = defaultdict(lambda: [0, 0, 0, 0.0])
        for b in fought:
            for s, o in sides(b):
                c = m[(s[key], o[key])]
                c[0] += 1; c[1] += 1 if s["won"] else 0; c[2] += 1 if o["won"] else 0; c[3] += b["dur"]
        names = sorted({k[0] for k in m})
        return {"names": names, "cells": {f"{r}|{c}": {"n": v[0] if r != c else v[0] // 2, "win": pct(v[1], v[0]), "loss": pct(v[2], v[0]),
                                                      "draw": pct(v[0] - v[1] - v[2], v[0]), "dur": v[3] / max(v[0], 1)} for (r, c), v in m.items()}}
    R["ships"] = matrix("class")
    R["levels"] = matrix("level")
    R["levels"]["names"] = [l for l in LEVELS if l in R["levels"]["names"]] + [l for l in R["levels"]["names"] if l not in LEVELS]

    per_class = defaultdict(lambda: defaultdict(float))
    for b in fought:
        for s, o in sides(b):
            c = per_class[s["class"]]
            c["n"] += 1; c["won"] += s["won"]; c["hp"] += s.get("hp", 0); c["crew"] += s.get("crew", 0)
            c["hpDealt"] += sum(s["hpDealt"]) / max(o.get("hpMax", 1), 1); c["crewDealt"] += sum(s["crewKilled"]) / max(o.get("crewMax", 1), 1)
            c["volleys"] += sum(s["volleys"]); c["dur"] += b["dur"]; c["speed"] += s["avgSpeed"]; c["maxSpeed"] = max(c["maxSpeed"], s["maxSpeed"])
            c["shoals"] += s["shoals"]; c["shore"] += s["shoreHits"]; c["rams"] += s["rams"]
    R["classes"] = {k: {"n": v["n"], "win": pct(v["won"], v["n"]), "hpLeft": v["hp"] / v["n"], "crewLeft": v["crew"] / v["n"],
                        "hullDealt": v["hpDealt"] / v["n"], "crewDealt": v["crewDealt"] / v["n"],
                        "volleysPerMin": 60 * v["volleys"] / max(v["dur"], 1), "avgSpeed": v["speed"] / v["n"], "maxSpeed": v["maxSpeed"],
                        "shoalsPerBattle": v["shoals"] / v["n"], "shorePerBattle": v["shore"] / v["n"], "ramsPerBattle": v["rams"] / v["n"]}
                    for k, v in per_class.items()}

    # ---- shot
    am = [defaultdict(float) for _ in range(3)]
    for b in fought:
        for s, o in sides(b):
            for k in range(3):
                a = am[k]
                a["volleys"] += s["volleys"][k]; a["guns"] += s["gunsFired"][k]; a["hits"] += s.get("balls", s["hits"])[k]
                a["crew"] += s["crewKilled"][k] / max(o.get("crewMax", 1), 1); a["hp"] += s["hpDealt"][k] / max(o.get("hpMax", 1), 1)
                a["dist"] += s["volleyDist"][k] * s["volleys"][k]
                if s["volleys"][k] > 0:
                    a["users"] += 1; a["userWins"] += s["won"]
    tv = sum(a["volleys"] for a in am) or 1
    R["ammo"] = [{"name": AMMO[k], "volleys": a["volleys"], "share": pct(a["volleys"], tv), "dist": a["dist"] / max(a["volleys"], 1),
                  "hitsPerGun": a["hits"] / max(a["guns"], 1), "crewPerVolley": 100 * a["crew"] / max(a["volleys"], 1),
                  "hullPerVolley": 100 * a["hp"] / max(a["volleys"], 1),
                  "toDefeat": 100 * (a["crew"] / 0.88 + a["hp"] / 0.99) / max(a["volleys"], 1),
                  "userWin": pct(a["userWins"], a["users"]), "users": a["users"]} for k, a in enumerate(am)]

    # ---- what a ship did or met, and how often such a ship won
    def flag(name, test):
        yes = [s for b in decided for s, o in sides(b) if test(s, o, b)]
        no = [s for b in decided for s, o in sides(b) if not test(s, o, b)]
        wy, wn = sum(s["won"] for s in yes), sum(s["won"] for s in no)
        return {"name": name, "n": len(yes), "win": pct(wy, len(yes)), "err": wilson(wy, len(yes)), "nNo": len(no), "winNo": pct(wn, len(no))}
    R["flags"] = [
        flag("Таранив (≥ 1 таран)", lambda s, o, b: s["rams"] > 0),
        flag("Його таранили", lambda s, o, b: s["rammed"] > 0),
        flag("Будь-яке зіткнення", lambda s, o, b: s["collisions"] > 0),
        flag("Врізався в берег", lambda s, o, b: s["shoreHits"] > 0),
        flag("Був на мілині", lambda s, o, b: s["shoals"] > 0),
        flag("Мав вітер (навітряний > 60% часу)", lambda s, o, b: s["windward"] > 0.6),
        flag("Стріляв книпелями", lambda s, o, b: s["volleys"][1] > 0),
        flag("Стріляв картеччю", lambda s, o, b: s["volleys"][2] > 0),
        flag("Поворот через вітер (≥ 1)", lambda s, o, b: s["tacks"] > 0),
        flag("Розворот на ≥ 150° (≥ 1)", lambda s, o, b: s["abouts"] > 0),
        flag("Пропустив ворога вперед, прибравши вітрила (≥ 1 раз)", lambda s, o, b: s.get("letPass", 0) > 0),
        flag("Поздовжні влучання в корму ворога (≥ 10 ядер)", lambda s, o, b: s.get("rakedStern", 0) >= 10),
        flag("Поздовжні влучання в ніс ворога (≥ 10 ядер)", lambda s, o, b: s.get("rakedBow", 0) >= 10),
        flag("Ухилявся (режим Evade > 5 с)", lambda s, o, b: s["modes"].get("Evade", 0) > 5),
        flag("Пожежа на борту", lambda s, o, b: s["firesMax"] > 0),
        flag("Ближній бій (найменша дистанція < 100 м)", lambda s, o, b: 0 < s["minDist"] < 100),
        flag("Тримав дистанцію (середня > 400 м)", lambda s, o, b: s["avgDist"] > 400),
        flag("Відступав (режим Retreat > 20 с)", lambda s, o, b: s["modes"].get("Retreat", 0) > 20),
        flag("Вищий рівень, ніж у ворога", lambda s, o, b: LEVELS.index(s["level"]) > LEVELS.index(o["level"]) if s["level"] in LEVELS and o["level"] in LEVELS else False),
        flag("Більший корабель (корпус міцніший)", lambda s, o, b: s.get("hpMax", 0) > o.get("hpMax", 0)),
    ]
    # ---- broadsides by the situation they were fired in
    SIT = [("any", "Ядра: усі залпи"), ("beam", "Ядра: у борт (30…150° від носа цілі)"), ("sternRake", "Ядра: з корми цілі (поздовжній)"),
           ("bowRake", "Ядра: з носа цілі (поздовжній)"), ("fromRakeMode", "Ядра: стрілець у режимі Rake (став буквою Т)"),
           ("vsDismasted", "Ядра: ціль уже без щогли"), ("rakeDismasted", "Ядра: поздовжній по цілі без щогли"),
           ("vsTurning", "Ядра: ціль повертає (> 3°/с) у мить залпу"), ("vsEvading", "Ядра: ціль ухиляється (режим Evade)"),
           ("grapeAny", "Картеч: усі залпи"), ("grapeHullWhole", "Картеч: корпус цілі ≥ 70%"), ("grapeHullOpen", "Картеч: корпус цілі < 70% (борт уже розбитий)"),
           ("chainRigWhole", "Книпелі: усі щогли цілі стоять"), ("chainDismasted", "Книпелі: ціль уже без щогли")]
    R["situations"] = []
    for key, name in SIT:
        t = [0.0] * 5
        hpm = crm = 0.0
        for b in battles:
            for s, o in sides(b):
                v = s.get("sit", {}).get(key)
                if v:
                    for i in range(5): t[i] += v[i]
                    hpm += v[0] * o.get("hpMax", 1); crm += v[0] * o.get("crewMax", 1)
        if t[0] > 0:
            R["situations"].append({"key": key, "name": name, "volleys": t[0], "ballsPerGun": t[2] / max(t[1], 1),
                                    "hullPerVolley": 100 * t[3] / max(hpm, 1), "crewPerVolley": 100 * t[4] / max(crm, 1)})
    R["perBattle"] = {
        "rams": mean(b["a"]["rams"] + b["b"]["rams"] for b in fought),
        "collisions": mean(b["a"]["collisions"] for b in fought),
        "shoreHits": mean(b["a"]["shoreHits"] + b["b"]["shoreHits"] for b in fought),
        "shoals": mean(b["a"]["shoals"] + b["b"]["shoals"] for b in fought),
        "shoalSec": mean(b["a"]["shoalSec"] + b["b"]["shoalSec"] for b in fought),
        "magazines": mean(int(b["a"]["magazine"]) + int(b["b"]["magazine"]) for b in fought),
        "collHpShare": mean((b["a"]["collHpLost"] / max(b["a"].get("hpMax", 1), 1) + b["b"]["collHpLost"] / max(b["b"].get("hpMax", 1), 1)) for b in fought),
        "shoreHpShare": mean(((b["a"]["shoreHp"] + b["a"]["shoalHp"]) / max(b["a"].get("hpMax", 1), 1) + (b["b"]["shoreHp"] + b["b"]["shoalHp"]) / max(b["b"].get("hpMax", 1), 1)) for b in fought),
    }

    # ---- manoeuvres, modes: winners against losers
    wl = {"win": defaultdict(float), "lose": defaultdict(float)}
    cnt = {"win": 0, "lose": 0}
    modes = {"win": defaultdict(float), "lose": defaultdict(float)}
    for b in decided:
        for s, o in sides(b):
            k = "win" if s["won"] else "lose"
            cnt[k] += 1
            mins = max(b["dur"], 1) / 60.0
            for f in ("tacks", "wears", "turns", "abouts", "sailcuts", "probes"):
                wl[k][f] += s[f] / mins
            for f in ("avgSail", "avgSpeed", "avgDist", "minDist", "windward", "heelMax", "bowBuriedMax"):
                wl[k][f] += s[f]
            tot = sum(s["modes"].values()) or 1
            for m, sec in s["modes"].items():
                modes[k][m] += sec / tot
    R["winLose"] = {k: {f: v / max(cnt[k], 1) for f, v in d.items()} for k, d in wl.items()}
    R["modes"] = {k: {m: 100 * v / max(cnt[k], 1) for m, v in d.items()} for k, d in modes.items()}

    # ---- the captain's character and the result
    rows = []
    allsides = [s for b in decided for s, o in sides(b) if "captain" in s]
    for key, title in AXES:
        xs = [s["captain"]["axes"].get(key, 0.5) for s in allsides]
        ys = [1.0 if s["won"] else 0.0 for s in allsides]
        lo = [y for x, y in zip(xs, ys) if x < 1 / 3]; mid = [y for x, y in zip(xs, ys) if 1 / 3 <= x < 2 / 3]; hi = [y for x, y in zip(xs, ys) if x >= 2 / 3]
        rows.append({"key": key, "title": title, "corr": corr(xs, ys), "low": 100 * mean(lo), "mid": 100 * mean(mid), "high": 100 * mean(hi),
                     "nLow": len(lo), "nHigh": len(hi), "err": wilson(sum(hi), len(hi))})
    R["axes"] = sorted(rows, key=lambda r: -abs(r["corr"]))
    rows = []
    for key, title in TRICKS:
        xs = [s["captain"].get("tricks", {}).get(key, 0.0) for s in allsides]
        ys = [1.0 if s["won"] else 0.0 for s in allsides]
        dr = [y for x, y in zip(xs, ys) if x >= 0.5]; un = [y for x, y in zip(xs, ys) if x < 0.5]
        rows.append({"key": key, "title": title, "drilled": 100 * mean(dr), "nDrilled": len(dr), "undrilled": 100 * mean(un), "nUndrilled": len(un)})
    R["tricks"] = rows
    hb = defaultdict(lambda: [0, 0])
    for s in allsides:
        for h in s["captain"].get("habits", []) or []:
            hb[h][0] += 1; hb[h][1] += s["won"]
    R["habits"] = [{"habit": h, "n": v[0], "win": pct(v[1], v[0])} for h, v in sorted(hb.items(), key=lambda kv: -kv[1][0])]

    # ---- moves: how each went (the 20 s exchange, M12) and how often the side that made it won
    mv = defaultdict(lambda: [0.0, 0.0, 0, 0])   # times, sum of scores, sides that made it, of them won
    for b in fought:
        for s, o in sides(b):
            for m, (n, sm) in s["moves"].items():
                v = mv[m]; v[0] += n; v[1] += sm; v[2] += 1; v[3] += s["won"]
    R["moves"] = sorted([{"move": m, "n": v[0], "score": 100 * v[1] / max(v[0], 1), "sides": v[2], "win": pct(v[3], v[2])}
                         for m, v in mv.items()], key=lambda r: -r["n"])

    # ---- conditions
    def bucket(name, key, edges):
        rows = []
        for lo, hi in zip(edges, edges[1:]):
            bs = [b for b in fought if lo <= key(b) < hi]
            rows.append({"range": f"{lo:g}–{hi:g}", "n": len(bs), "dur": med(b["dur"] for b in bs),
                         "undecided": pct(sum(1 for b in bs if b["winner"] == ""), len(bs)),
                         "shoals": mean(b["a"]["shoals"] + b["b"]["shoals"] for b in bs),
                         "volleys": mean(sum(b["a"]["volleys"]) + sum(b["b"]["volleys"]) for b in bs)})
        return {"name": name, "rows": rows}
    R["conditions"] = [bucket("Вітер, м/с", lambda b: b.get("wind", 0), [0, 4, 7, 10, 13, 30]),
                       bucket("Стартова дистанція, м", lambda b: b.get("startDist", 0), [300, 425, 550, 675, 801])]
    th = defaultdict(lambda: [0, 0.0, 0, 0])
    for b in fought:
        v = th[b.get("mapTheme", "?")]
        v[0] += 1; v[1] += b["dur"]; v[2] += b["a"]["shoreHits"] + b["b"]["shoreHits"]; v[3] += b["a"]["shoals"] + b["b"]["shoals"]
    R["themes"] = [{"theme": t, "n": v[0], "dur": v[1] / v[0], "shore": v[2] / v[0], "shoals": v[3] / v[0]} for t, v in sorted(th.items())]

    # ---- battles worth a look
    def brief(b):
        return {"id": b["id"], "worker": b["worker"], "a": f'{b["a"]["class"]} ({b["a"]["level"]})', "b": f'{b["b"]["class"]} ({b["b"]["level"]})',
                "outcome": b["outcome"], "dur": b["dur"]}
    R["shortest"] = [brief(b) for b in sorted(decided, key=lambda b: b["dur"])[:12]]
    R["longest"] = [brief(b) for b in sorted(fought, key=lambda b: -b["dur"])[:8]]
    upset = [b for b in decided if (b["a"] if b["winner"] == "A" else b["b"]).get("hpMax", 0) < 0.6 * (b["b"] if b["winner"] == "A" else b["a"]).get("hpMax", 1)]
    R["upsets"] = [brief(b) for b in upset[:15]]
    R["upsetCount"] = len(upset)
    return R


# ------------------------------------------------------------------ html

def e(x):
    return html.escape(str(x))


def table(head, rows, cls=""):
    h = "".join(f"<th>{e(c)}</th>" for c in head)
    body = "".join("<tr>" + "".join(f"<td>{c}</td>" for c in r) + "</tr>" for r in rows)
    return f'<table class="{cls}"><thead><tr>{h}</tr></thead><tbody>{body}</tbody></table>'


def f1(x):
    return f"{x:.1f}"


def winbar(p, n=None):
    """A win share as a number with a bar (50% marked)."""
    tip = f' title="{n} боїв"' if n is not None else ""
    return f'<span class="bar"{tip}><i style="width:{max(0, min(100, p)):.0f}%"></i><b></b></span> {p:.0f}%'


def hms(sec):
    if sec is None or sec < 0:
        return "—"
    sec = int(sec)
    return f"{sec // 3600} год {sec % 3600 // 60:02d} хв" if sec >= 3600 else f"{sec // 60} хв {sec % 60:02d} с"


def render(R, run, refresh):
    P = R["progress"]
    done, target = P["done"], P["target"]
    share = pct(done, target) if target else 0
    o = []
    o.append(f"""<!DOCTYPE html><html lang="uk"><head><meta charset="utf-8"><title>Арена — {e(os.path.basename(run))}</title>
{'<meta http-equiv="refresh" content="20">' if refresh else ''}
<style>
:root{{--bg:#11151b;--panel:#1a2029;--line:#2b3442;--text:#dfe5ec;--dim:#8a97a8;--gold:#e9c46a;--good:#5fb58c;--bad:#d9705f}}
@media (prefers-color-scheme: light){{:root{{--bg:#f4f5f7;--panel:#fff;--line:#d9dee5;--text:#1c232c;--dim:#5d6b7c;--gold:#9a6b00;--good:#23805a;--bad:#b3402f}}}}
body{{background:var(--bg);color:var(--text);font:14px/1.45 system-ui,Segoe UI,sans-serif;margin:0;padding:24px 28px 60px}}
h1{{font-size:22px;margin:0 0 4px}} h2{{font-size:16px;margin:30px 0 8px;color:var(--gold)}} p.note{{color:var(--dim);margin:4px 0 10px;max-width:980px}}
.tiles{{display:flex;flex-wrap:wrap;gap:12px;margin:14px 0}} .tile{{background:var(--panel);border:1px solid var(--line);border-radius:8px;padding:10px 16px;min-width:130px}}
.tile b{{display:block;font-size:22px;font-variant-numeric:tabular-nums}} .tile span{{color:var(--dim);font-size:12px}}
.prog{{height:22px;background:var(--panel);border:1px solid var(--line);border-radius:11px;overflow:hidden;max-width:980px}}
.prog i{{display:block;height:100%;background:var(--gold)}}
.wrap{{overflow-x:auto}} table{{border-collapse:collapse;background:var(--panel);margin:6px 0 4px}} th,td{{border:1px solid var(--line);padding:4px 10px;text-align:right;font-variant-numeric:tabular-nums;white-space:nowrap}}
th{{color:var(--dim);font-weight:600;font-size:12px}} td:first-child,th:first-child{{text-align:left}} td.l{{text-align:left}}
.bar{{display:inline-block;position:relative;width:70px;height:9px;background:var(--line);border-radius:2px;vertical-align:middle;margin-right:4px}}
.bar i{{position:absolute;left:0;top:0;bottom:0;background:var(--good);border-radius:2px}} .bar b{{position:absolute;left:50%;top:-2px;bottom:-2px;width:1px;background:var(--text);opacity:.6}}
.pos{{color:var(--good)}} .neg{{color:var(--bad)}} .dim{{color:var(--dim)}} code{{font-size:12px}}
</style></head><body>
<h1>Арена ботів — прогін «{e(os.path.basename(run))}»</h1>
<p class="note">Оновлено {time.strftime('%Y-%m-%d %H:%M:%S')}{' · сторінка сама перечитується раз на 20 с' if refresh else ''} · версія механік {e(', '.join(str(v) for v in P['version']))}
 · «A» — корабель на місці гравця, «B» — ворог; обидва боти.</p>
<div class="prog"><i style="width:{share:.1f}%"></i></div>
<div class="tiles">
<div class="tile"><b>{done}{' / ' + str(target) if target else ''}</b><span>боїв зіграно{f' ({share:.0f}%)' if target else ''}</span></div>
<div class="tile"><b>{hms(P['etaSec']) if P['workersLive'] else '—'}</b><span>лишилось (за теперішнім темпом)</span></div>
<div class="tile"><b>{P['battlesPerHour']:.0f}</b><span>боїв за годину</span></div>
<div class="tile"><b>×{P['speed']:.0f}</b><span>швидше за реальний час (усі копії)</span></div>
<div class="tile"><b>{P['workersLive']} / {P['workers']}</b><span>копій працює</span></div>
<div class="tile"><b>{P['gameHours']:.1f} год</b><span>ігрового часу зіграно</span></div>
<div class="tile"><b>{P['errors']}</b><span>помилок у логах</span></div>
</div>""")
    if R["battles"] == 0:
        o.append("<p>Ще жодного завершеного бою.</p></body></html>")
        return "".join(o)

    o.append("<h2>Копії гри</h2><div class='wrap'>" + table(
        ["Копія", "Стан", "Боїв", "×", "Боїв/год", "Лишилось", "Помилок", "Останній бій", "Оновлено"],
        [[w["worker"], e(w["state"]) + ("" if w["age"] < 30 else " <span class='dim'>(не працює)</span>"), (f'{w["done"]} / {w["target"]}' if w["target"] else str(w["done"])), f1(w["speed"] or 0),
          f'{w["battlesPerHour"] or 0:.0f}', hms(w["etaSec"]), w["errors"], f'<span class="l">{e(w["last"])}</span>', e(w["updated"])] for w in R["workers"]]) + "</div>")

    O = R["outcomes"]
    n = R["battles"]
    o.append("<h2>Чим закінчуються бої</h2><div class='wrap'>" + table(
        ["Результат", "Боїв", "Частка"], [[OUTCOME_UA.get(k, k), v, f"{pct(v, n):.1f}%"] for k, v in sorted(O["by"].items(), key=lambda kv: -kv[1])]))
    o.append(table(["Що сталося з переможеним", "Боїв", "Частка"],
                   [[END_UA.get(k, k), v, f"{pct(v, sum(O['loserEnd'].values())):.1f}%"] for k, v in sorted(O["loserEnd"].items(), key=lambda kv: -kv[1])]) + "</div>")
    d = O["dur"]
    o.append(f"<p class='note'>Тривалість бою (ігровий час): медіана {d['median']:.0f} с, 10% коротші за {d['p10']:.0f} с, 10% довші за {d['p90']:.0f} с, найдовший {d['max']:.0f} с. "
             f"Сторона A виграє {O['sideAWin']:.1f}% вирішених боїв (має бути близько 50%: сторони рівноправні).</p>")

    for title, M, note in (("Корабель проти корабля", R["ships"], "Рядок — чий відсоток перемог, стовпчик — проти кого. Під смугою: перемог / поразок / без переможця (хтось утік або вийшов час), далі кількість боїв і середня тривалість. На діагоналі (однакові з обох боків) перемог і поразок порівну."),
                           ("Рівень проти рівня", R["levels"], "Те саме для рівня бота (руки й голова, M6.5).")):
        names = M["names"]
        rows = []
        for r in names:
            row = [e(r)]
            for c in names:
                cell = M["cells"].get(f"{r}|{c}")
                row.append("—" if not cell else f'{winbar(cell["win"], cell["n"])}<br>{cell["win"]:.0f} / {cell.get("loss", 0):.0f} / {cell.get("draw", 0):.0f}%'
                                                 f'<br><span class="dim">{cell["n"]} боїв · {cell["dur"]:.0f} с</span>')
            rows.append(row)
        o.append(f"<h2>{title}</h2><p class='note'>{note}</p><div class='wrap'>" + table([""] + names, rows) + "</div>")

    C = R["classes"]
    o.append("<h2>Кораблі</h2><div class='wrap'>" + table(
        ["Корабель", "Боїв", "Перемог", "Корпусу лишилось", "Екіпажу лишилось", "Зняв корпусу ворогу", "Зняв екіпажу", "Залпів/хв", "Сер. хід, м/с", "Найб. хід", "Мілин/бій", "Ударів об берег/бій", "Таранів/бій"],
        [[e(k), f'{v["n"]:.0f}', winbar(v["win"]), f'{100 * v["hpLeft"]:.0f}%', f'{100 * v["crewLeft"]:.0f}%', f'{100 * v["hullDealt"]:.0f}%', f'{100 * v["crewDealt"]:.0f}%',
          f'{v["volleysPerMin"]:.2f}', f1(v["avgSpeed"]), f1(v["maxSpeed"]), f'{v["shoalsPerBattle"]:.2f}', f'{v["shorePerBattle"]:.2f}', f'{v["ramsPerBattle"]:.2f}']
         for k, v in sorted(C.items())]) + "</div>")

    o.append("<h2>Снаряди</h2><p class='note'>«До поразки» — як у статистиці боїв (M12): частка екіпажу / 0.88 + частка корпусу / 0.99 за один залп, у відсотках.</p><div class='wrap'>" + table(
        ["Снаряд", "Залпів", "Частка", "Сер. дистанція, м", "Влучань на гармату", "Екіпажу за залп", "Корпусу за залп", "До поразки за залп", "Хто ним стріляв — перемог"],
        [[a["name"], f'{a["volleys"]:.0f}', f'{a["share"]:.1f}%', f'{a["dist"]:.0f}', f'{a["hitsPerGun"]:.2f}', f'{a["crewPerVolley"]:.2f}%', f'{a["hullPerVolley"]:.2f}%',
          f'{a["toDefeat"]:.2f}%', winbar(a["userWin"], int(a["users"]))] for a in R["ammo"]]) + "</div>")

    if R.get("situations"):
        o.append("<h2>Залп за ситуацією</h2><p class='note'>У якому становищі зроблено залп і що він дав: влучило ядер (картечин) на гармату, частка корпусу й екіпажу цілі за залп.</p><div class='wrap'>" + table(
            ["Ситуація", "Залпів", "Влучило на гармату", "Корпусу за залп", "Екіпажу за залп"],
            [[x["name"], f'{x["volleys"]:.0f}', f'{x["ballsPerGun"]:.2f}', f'{x["hullPerVolley"]:.2f}%', f'{x["crewPerVolley"]:.2f}%'] for x in R["situations"]]) + "</div>")

    o.append("<h2>Що робив корабель — і як часто такий перемагав</h2><p class='note'>Серед вирішених боїв. «±» — похибка відсотка (95%); різниця менша за неї нічого не означає.</p><div class='wrap'>" + table(
        ["Ознака", "Кораблів з нею", "Перемог з нею", "±", "Перемог без неї", "Різниця"],
        [[e(f["name"]), f["n"], winbar(f["win"]), f'{f["err"]:.0f}', f'{f["winNo"]:.0f}%',
          f'<span class="{"pos" if f["win"] - f["winNo"] > f["err"] else "neg" if f["winNo"] - f["win"] > f["err"] else "dim"}">{f["win"] - f["winNo"]:+.0f}</span>'] for f in R["flags"]]) + "</div>")
    B = R["perBattle"]
    o.append(f"<p class='note'>На один бій у середньому: таранів {B['rams']:.2f}, зіткнень {B['collisions']:.2f} (знімають {100 * B['collHpShare']:.1f}% корпусу на двох), "
             f"ударів об берег {B['shoreHits']:.2f}, заходів на мілину {B['shoals']:.2f} ({B['shoalSec']:.0f} с; берег і мілина разом — {100 * B['shoreHpShare']:.1f}% корпусу на двох), "
             f"вибухів погреба {B['magazines']:.3f}.</p>")

    W, L = R["winLose"]["win"], R["winLose"]["lose"]
    lab = [("tacks", "Поворотів через вітер за хв"), ("wears", "Поворотів кормою через вітер за хв"), ("turns", "Інших поворотів ≥ 40° за хв"), ("abouts", "Розворотів ≥ 150° за хв"),
           ("sailcuts", "Прибирань вітрил за хв"), ("avgSail", "Середні вітрила (0…1)"), ("avgSpeed", "Середній хід, м/с"), ("avgDist", "Середня дистанція, м"),
           ("minDist", "Найменша дистанція, м"), ("windward", "Частка часу на вітрі"), ("heelMax", "Найбільший крен, °"), ("bowBuriedMax", "Ніс у хвилі, м (найбільше)"),
           ("probes", "Рішень монеткою за хв")]
    o.append("<h2>Маневри й хід: переможці проти переможених</h2><div class='wrap'>" + table(
        ["", "Переможці", "Переможені"], [[t, f'{W.get(k, 0):.2f}', f'{L.get(k, 0):.2f}'] for k, t in lab]) + "</div>")
    ms = sorted(set(R["modes"]["win"]) | set(R["modes"]["lose"]), key=lambda m: -R["modes"]["win"].get(m, 0))
    o.append("<h2>Режими бота: частка часу бою</h2><div class='wrap'>" + table(
        ["Режим", "Переможці", "Переможені"], [[e(m), f'{R["modes"]["win"].get(m, 0):.1f}%', f'{R["modes"]["lose"].get(m, 0):.1f}%'] for m in ms]) + "</div>")

    o.append("<h2>Характер капітана і перемога</h2><p class='note'>Для кожної осі: відсоток перемог капітанів з низьким (&lt; 0.33), середнім і високим (≥ 0.67) значенням. "
             "Зв'язок — кореляція осі з перемогою; відсортовано за силою. Вісь, що сильно тягне до перемоги, — кандидат на дисбаланс.</p><div class='wrap'>" + table(
        ["Вісь", "Зв'язок", "Низька", "Середня", "Висока", "± (висока)", "Капітанів низька / висока"],
        [[e(a["title"]), f'<span class="{"pos" if a["corr"] > 0.05 else "neg" if a["corr"] < -0.05 else "dim"}">{a["corr"]:+.3f}</span>', f'{a["low"]:.0f}%', f'{a["mid"]:.0f}%',
          f'{a["high"]:.0f}%', f'{a["err"]:.0f}', f'{a["nLow"]} / {a["nHigh"]}'] for a in R["axes"]]) + "</div>")
    o.append("<div class='wrap'>" + table(["Вміння (трюк)", "Відпрацьоване (≥ 0.5) — перемог", "Капітанів", "Невідпрацьоване — перемог", "Капітанів"],
                                          [[e(t["title"]), f'{t["drilled"]:.0f}%', t["nDrilled"], f'{t["undrilled"]:.0f}%', t["nUndrilled"]] for t in R["tricks"]]))
    if R["habits"]:
        o.append(table(["Звичка", "Капітанів", "Перемог"], [[e(h["habit"]), h["n"], f'{h["win"]:.0f}%'] for h in R["habits"]]))
    o.append("</div>")

    o.append("<h2>Ходи й рішення</h2><p class='note'>Оцінка — обмін шкодою за 20 с після ходу (M12): плюс — хід окупився. «Перемог» — як часто перемагав корабель, що зробив цей хід хоч раз.</p><div class='wrap'>" + table(
        ["Хід", "Разів", "Середня оцінка", "Кораблів", "Перемог"],
        [[e(m["move"]), f'{m["n"]:.0f}', f'<span class="{"pos" if m["score"] > 0.5 else "neg" if m["score"] < -0.5 else "dim"}">{m["score"]:+.2f}%</span>', m["sides"], f'{m["win"]:.0f}%'] for m in R["moves"]]) + "</div>")

    for c in R["conditions"]:
        o.append(f"<h2>{e(c['name'])}</h2><div class='wrap'>" + table(
            ["Діапазон", "Боїв", "Медіана тривалості, с", "Без переможця", "Мілин за бій", "Залпів за бій"],
            [[r["range"], r["n"], f'{r["dur"]:.0f}', f'{r["undecided"]:.0f}%', f'{r["shoals"]:.2f}', f'{r["volleys"]:.1f}'] for r in c["rows"]]) + "</div>")
    o.append("<h2>Мапи</h2><div class='wrap'>" + table(["Тема мапи", "Боїв", "Сер. тривалість, с", "Ударів об берег за бій", "Мілин за бій"],
                                                         [[e(t["theme"]), t["n"], f'{t["dur"]:.0f}', f'{t["shore"]:.2f}', f'{t["shoals"]:.2f}'] for t in R["themes"]]) + "</div>")

    def blist(title, rows, note=""):
        o.append(f"<h2>{title}</h2><p class='note'>{note}</p><div class='wrap'>" + table(
            ["Запис", "Копія", "A", "B", "Результат", "Тривалість, с"],
            [[f'<code>battle_{e(b["id"])}</code>', b["worker"], e(b["a"]), e(b["b"]), OUTCOME_UA.get(b["outcome"], b["outcome"]), f'{b["dur"]:.0f}'] for b in rows]) + "</div>")
    blist("Найкоротші бої", R["shortest"], "Підозрілі на дисбаланс: когось знищено дуже швидко. Повний запис — <code>w&lt;копія&gt;/battles/battle_&lt;id&gt;.jsonl.gz</code>.")
    blist("Найдовші бої", R["longest"])
    blist(f"Малий переміг великого ({R['upsetCount']})", R["upsets"], "Переможець має менш як 60% корпусу переможеного.")
    o.append("</body></html>")
    return "".join(o)


def main():
    if len(sys.argv) < 2:
        print(__doc__); sys.exit(1)
    run = os.path.abspath(sys.argv[1])
    battles, status, cfg = load(run)
    R = analyse(battles, status, cfg) if battles else {"battles": 0, "progress": {
        "done": 0, "target": sum(s.get("target", 0) for s in status), "workers": len(status), "workersLive": sum(1 for s in status if s["age"] < 30),
        "battlesPerHour": 0, "speed": 0, "etaSec": -1, "gameHours": 0, "errors": sum(s.get("errors", 0) for s in status), "version": []}}
    with open(os.path.join(run, "report.json"), "w", encoding="utf-8") as f:
        json.dump(R, f, ensure_ascii=False, indent=1)
    tmp = os.path.join(run, "report.html.tmp")
    with open(tmp, "w", encoding="utf-8") as f:
        f.write(render(R, run, "--no-refresh" not in sys.argv))
    os.replace(tmp, os.path.join(run, "report.html"))
    p = R["progress"]
    print(f"{p['done']} battles" + (f" of {p['target']}" if p["target"] else "") + f", {p['workersLive']}/{p['workers']} workers running, "
          f"{p['battlesPerHour']:.0f} battles/h -> {os.path.join(run, 'report.html')}")


if __name__ == "__main__":
    main()
