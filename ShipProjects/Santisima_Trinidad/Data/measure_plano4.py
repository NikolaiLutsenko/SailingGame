"""Plano 4 (st4, spars, E 1:75 at 400 dpi -> 0.01905 m per quarter-scale px): spar ends along their axis."""
import sys, os, json
sys.path.insert(0, os.path.dirname(__file__))
from measure_common import *
QM = 4 * M_PER_ORIG   # 0.01905
g = np.asarray(Image.open(os.path.join(OUT, "st4_q.png")).convert("L")) < 140
def extent_v(ax, y0, y1, hw=5, gap=8):
    col = g[:, ax - hw:ax + hw + 1].any(1)
    ys = np.flatnonzero(col[y0:y1]) + y0
    if len(ys) == 0: return 0, 0
    runs = np.split(ys, np.flatnonzero(np.diff(ys) > gap) + 1)
    r = max(runs, key=len)
    return int(r[0]), int(r[-1])
def extent_h(ay, x0, x1, hw=5, gap=8):
    row = g[ay - hw:ay + hw + 1, :].any(0)
    xs = np.flatnonzero(row[x0:x1]) + x0
    runs = np.split(xs, np.flatnonzero(np.diff(xs) > gap) + 1)
    r = max(runs, key=len)
    return int(r[0]), int(r[-1])
def best_axis_v(xg, y0, y1):
    # the column with the longest dark run near xg
    best = None
    for ax in range(xg - 15, xg + 16):
        a, b = extent_v(ax, y0, y1, hw=1, gap=6)
        if best is None or b - a > best[1] - best[0]: best = (a, b, ax)
    return best
YARDS = {   # name: (axis x guess, y range)
    "Mizzen juanete (verga de juanete)": (2071, 520, 1260), "Mizzen sobremesana": (2154, 420, 1340),
    "Mizzen verga de mesana": (2286, 340, 1430), "Mizzen seca (crossjack)": (2443, 260, 1500),
    "Fore sobrejuanete": (2690, 580, 1220), "Fore juanete": (2777, 400, 1360), "Fore velacho (topsail)": (2905, 150, 1600),
    "Fore trinquete (course)": (3059, 50, 1740),
    "Main sobrejuanete": (2710, 2400, 3130), "Main juanete mayor": (2790, 2200, 3330), "Main gavia (topsail)": (2910, 1980, 3580),
    "Main mayor (course)": (3080, 1780, 3740),
    "Sobrecebadera (sprit topsail)": (2294, 1760, 2680), "Cebadera (spritsail)": (2456, 1600, 2840),
    "Pico (gaff)": (1915, 1450, 2230), "Botavara (boom)": (1970, 1300, 2230),
    "Baupres (bowsprit)": (2135, 1650, 2900), "Botalon del foque (jibboom)": (2070, 1430, 2900),
}
res = {}
for n, (xg, y0, y1) in YARDS.items():
    a, b, ax = best_axis_v(xg, y0, y1)
    res[n] = {"axis_q": ax, "ends_q": [a, b], "len_m": round((b - a) * QM, 2)}
    print(f"{n:34s} axis {ax} {a}-{b}  {res[n]['len_m']} m")
json.dump(res, open(os.path.join(OUT, "p4_spars.json"), "w"), indent=1)

print("--- dimension lines (thin line beside each spar, ticks at its ends) ---")
def dim_line_v(xg, y0, y1, dx0=8, dx1=110):
    best = None
    for X in range(xg + dx0, xg + dx1):
        col = g[y0:y1, X]
        ys = np.flatnonzero(col)
        if len(ys) < 50: continue
        runs = np.split(ys, np.flatnonzero(np.diff(ys) > 3) + 1)
        r = max(runs, key=len)
        if best is None or len(r) > best[2]: best = (int(r[0]) + y0, int(r[-1]) + y0, len(r), X)
    return best
dims = {}
for n, (xg, y0, y1) in YARDS.items():
    a, b, L, X = dim_line_v(xg, y0, y1)
    dims[n] = {"dim_x_q": X, "ends_q": [a, b], "len_m": round((b - a) * QM, 2)}
    print(f"{n:34s} dimline x {X} {a}-{b}  {dims[n]['len_m']} m")
json.dump(dims, open(os.path.join(OUT, "p4_dims.json"), "w"), indent=1)
