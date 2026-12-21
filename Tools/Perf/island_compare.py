"""#137: pairs of island frames, before on top and after below, with each run's numbers.

    python Tools/Perf/island_compare.py extract <tag> [--seed 404]     # after a -sweepIsland run: its numbers -> bench.json
    python Tools/Perf/island_compare.py pair <before> <after> [--seed 404]   # -> compare_<before>_<after>/<view>.jpg

A run: SailingGame.exe -captureIslands -capturePerf -captureSeed 404 -captureTag <tag> -sweepIsland 100,400,1200,a400,a1500
(frames in Builds/Game/Screenshots/islands/<seed>/<tag>/bench_<view>.png, numbers in Builds/Game/Logs/perf*.log).
"""
import json, os, re, sys, argparse
ROOT = os.path.dirname(os.path.dirname(os.path.dirname(os.path.abspath(__file__))))
GAME = os.path.join(ROOT, "SailingGame", "Builds", "Game")
ap = argparse.ArgumentParser()
ap.add_argument("cmd", choices=["extract", "pair"])
ap.add_argument("tags", nargs="+")
ap.add_argument("--seed", default="404")
a = ap.parse_args()
shots = lambda tag: os.path.join(GAME, "Screenshots", "islands", a.seed, tag)

if a.cmd == "extract":
    import glob   # the game moves perf.log to perf_<time>.log when it quits
    logs = sorted(glob.glob(os.path.join(GAME, "Logs", "perf*.log")), key=os.path.getmtime, reverse=True)
    # #295: the log of this tag's run — the first one written after its last frame (was: simply the newest, so an
    # extract run late took another run's numbers)
    pngs = glob.glob(os.path.join(shots(a.tags[0]), "bench_*.png"))
    if not pngs: sys.exit(f"no bench frames for tag {a.tags[0]}")
    shot = max(os.path.getmtime(f) for f in pngs)
    logs = sorted((f for f in logs if os.path.getmtime(f) >= shot), key=os.path.getmtime)
    lines = next((t for t in (open(f, encoding="utf-8", errors="replace").read().splitlines() for f in logs)
                  if any("island bench view" in l for l in t)), [])
    # the last run: from the last "sweep start" that follows a line of another kind than the bench's own
    marks = [i for i, l in enumerate(lines) if "island bench view" in l]
    if not marks: sys.exit("no island bench in perf.log")
    start = marks[-1]
    seen = set()
    for i in reversed(marks):   # walk back over this run's views (each tag once)
        tag = re.search(r"view (\S+):", lines[i]).group(1)
        if tag in seen: break
        seen.add(tag); start = i
    out = {}
    for l in lines[start:]:
        m = re.search(r"\[sweep (\S+) (.+?)\] fps (\d+) \| frame avg ([\d.]+).*?cpu main ([\d.]+) render ([\d.]+) gpu ([\d.]+) ms \| batches (\d+) setpass \d+ tris (\d+)k.*?vram (\d+)", l)
        if not m: continue
        view, step = m.group(1), m.group(2)
        v = out.setdefault(view, {})
        v.setdefault(step, []).append(dict(fps=int(m.group(3)), frame=float(m.group(4)), main=float(m.group(5)),
                                           gpu=float(m.group(7)), batches=int(m.group(8)), tris=int(m.group(9)), vram=int(m.group(10))))
    res = {}
    for view, steps in out.items():
        full = steps.get("full", [])[1:] or steps.get("full", [])   # the first full of a view is still settling
        avg = lambda rows, k: sum(r[k] for r in rows) / len(rows)
        res[view] = {k: round(avg(full, k), 2) for k in ("fps", "frame", "main", "gpu", "batches", "tris", "vram")}
        for step, rows in steps.items():
            if step != "full": res[view][step] = round(avg(rows, "frame") - res[view]["frame"], 2)
    path = os.path.join(shots(a.tags[0]), "bench.json")
    json.dump(res, open(path, "w", encoding="utf-8"), indent=1)
    for view, r in res.items():
        print(f"{view:10s} {r['fps']:4.0f} fps  frame {r['frame']:.2f} ms  gpu {r['gpu']:.2f}  main {r['main']:.2f}  tris {r['tris']/1000:.1f}M  batches {r['batches']:.0f}  vram {r['vram']:.0f} MB"
              + "".join(f"  {k} {v:+.2f}" for k, v in r.items() if k.endswith(" off") and k.split()[0] in ("flora", "terrain", "floraShadows", "floraImpostors")))
else:
    from PIL import Image, ImageDraw, ImageFont
    before, after = a.tags
    nb, na = (json.load(open(os.path.join(shots(t), "bench.json"), encoding="utf-8")) for t in (before, after))
    out = os.path.join(GAME, "Screenshots", "islands", a.seed, f"compare_{before}_{after}")
    os.makedirs(out, exist_ok=True)
    font = ImageFont.truetype("arial.ttf", 44)
    for view in nb:
        fb, fa = (os.path.join(shots(t), f"bench_{view}.png") for t in (before, after))
        if not (os.path.exists(fb) and os.path.exists(fa) and view in na): continue
        ib, ia = Image.open(fb).convert("RGB"), Image.open(fa).convert("RGB")
        sheet = Image.new("RGB", (ib.width, ib.height + ia.height + 8), "white")
        sheet.paste(ib, (0, 0)); sheet.paste(ia, (0, ib.height + 8))
        d = ImageDraw.Draw(sheet)
        for y, name, r in ((0, "ДО", nb[view]), (ib.height + 8, "ПІСЛЯ", na[view])):
            text = (f"{name} · {view} · {r['fps']:.0f} FPS · кадр {r['frame']:.2f} мс · трикутників {r['tris']/1000:.1f} млн · "
                    f"батчів {r['batches']:.0f} · відеопам'ять {r['vram']:.0f} МБ")
            box = d.textbbox((0, 0), text, font=font)
            x0, y0 = (sheet.width - box[2]) // 2 - 20, y + ib.height - 90
            d.rectangle((x0, y0, x0 + box[2] + 40, y0 + 64), fill=(0, 0, 0))
            d.text((x0 + 20, y0 + 6), text, font=font, fill="white")
        path = os.path.join(out, f"{view}.jpg")
        sheet.save(path, quality=90)
        print(path)
