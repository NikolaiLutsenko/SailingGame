"""Plano 2 (st2, longitudinal section, E 1:75): deck lines. st2 deskewed 0.5 deg, scaled to x4 keel px, mirrored
(Renders/measure/st2_x4.png). Registration to Plano 1 keel px by the lower gun ports: kx = (X/4)*0.9982 - 121.38;
z = (3982 - Y)/4 * 0.04118 (3982 = keel bottom (zapata) line, 3930 = base line 0.5 m as on Plano 1)."""
import sys, os, json
sys.path.insert(0, os.path.dirname(__file__))
from measure_common import *
from PIL import ImageDraw
IMG = os.path.join(OUT, "st2_x4.png")
g = np.asarray(Image.open(IMG).convert("L")) < 140
k = int(os.environ.get("BANDK", 20))
cs = np.cumsum(np.pad(g, ((0, 0), (k + 1, k))).astype(np.int32), axis=1)
band = ((cs[:, 2 * k + 1:] - cs[:, :-2 * k - 1]) / (2 * k + 1)) > float(os.environ.get("BANDT", 0.5))
def KX(X): return (X / 4) * 0.9982 - 121.38
def Z(Y): return (3982 - Y) / 4 * M_PER_KEEL
def top_edge(X, pred, tol=10):
    col = band[int(pred - tol):int(pred + tol + 30), X]
    ys = np.flatnonzero(col)
    if len(ys) < 6: return None
    runs = np.split(ys, np.flatnonzero(np.diff(ys) > 1) + 1)
    runs = [r for r in runs if len(r) >= 6 and r[0] <= 2 * tol]
    if not runs: return None
    r = min(runs, key=lambda r: abs(r[0] - tol))
    return int(int(pred - tol) + r[0])
def trace_multi(xs, seeds):
    acc = {}
    for sx, sy in seeds:
        for x, y in trace(xs, sy, sx): acc.setdefault(x, []).append(y)
    return sorted((x, int(np.median(v))) for x, v in acc.items())
def trace(xs, y0, x_seed):
    out = {}
    for direction in (1, -1):
        pts = []; pred = y0
        rng = [x for x in xs if (x - x_seed) * direction >= 0]
        rng.sort(key=lambda x: abs(x - x_seed))
        miss = 0
        for X in rng:
            y = top_edge(X, pred)
            if y is None:
                miss += 1
                if miss > 35: break
                continue
            miss = 0
            pts.append((X, y))
            if len(pts) > 6:
                xa = np.array([p[0] for p in pts[-12:]]); ya = np.array([p[1] for p in pts[-12:]])
                c = np.polyfit(xa, ya, 1); pred = float(np.polyval(c, X + 20 * direction))
            else: pred = y
        for p in pts: out[p[0]] = p[1]
    return sorted(out.items())
DECKS = {   # name: ([(seed X, seed Y)...], X min, X max)  seeds from column scans at X = 1600..6200
    "orlop": ([(1600, 3367), (3000, 3396), (4300, 3397), (5600, 3381), (6200, 3363)], 1500, 6900),
    "lower_deck": ([(1600, 3136), (2400, 3172), (3600, 3178), (5000, 3162), (6200, 3150)], 1300, 6900),
    "middle_deck": ([(1600, 2937), (2400, 2965), (3600, 2969), (5600, 2959), (6200, 2937)], 1300, 6900),
    "upper_deck": ([(2400, 2777), (3600, 2778), (5000, 2775), (5600, 2765), (6200, 2744)], 1300, 6900),
    "top_deck": ([(1600, 2563), (2400, 2593), (3600, 2606), (4300, 2595), (5600, 2582), (6200, 2558)], 1300, 6700),
    "poop": ([(5600, 2398), (6200, 2374)], 5100, 7050),
}
res = {}
for n, (seeds, x0, x1) in DECKS.items():
    res[n] = trace_multi(list(range(x0, x1, 20)), seeds)
json.dump(res, open(os.path.join(OUT, "p2_decks_raw.json"), "w"))
im = Image.open(IMG).convert("RGB"); d = ImageDraw.Draw(im)
cols = [(255,0,0),(0,170,0),(0,0,255),(210,0,210),(0,150,150),(220,120,0)]
for i, (n, pts) in enumerate(res.items()):
    if len(pts) > 1: d.line(pts, fill=cols[i % 6], width=4)
    if pts: d.text((pts[0][0], pts[0][1] - 14), n, fill=cols[i % 6])
im.save(os.path.join(OUT, "p2_decks.png"))
im.resize((im.width // 4, im.height // 4)).crop((250, 450, 1850, 1000)).save(os.path.join(OUT, "p2_decks_small.png"))
for n, pts in res.items():
    print(n, len(pts), [(round(KX(x)), round(Z(y), 2)) for x, y in pts[::max(1, len(pts) // 14)]])
