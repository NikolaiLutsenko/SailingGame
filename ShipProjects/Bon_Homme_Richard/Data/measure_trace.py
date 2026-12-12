"""Bon Homme Richard: follow a drawn (nearly horizontal) line on sheet 1 from a seed both ways (issue #105).
trace(Y_seed, X_seed) -> [(X, Yc)] every px; the line is followed through gaps up to `gap` px on its local slope."""
import numpy as np
from measure_lib import sheet
def _centre(col, y, win):
    ys = [yy for yy in range(int(round(y)) - win, int(round(y)) + win + 1) if col[yy]]
    if not ys: return None
    # take the dark run nearest to y
    runs = []; s = ys[0]; p = ys[0]
    for yy in ys[1:]:
        if yy != p + 1: runs.append((s, p)); s = yy
        p = yy
    runs.append((s, p))
    r = min(runs, key=lambda r: abs((r[0] + r[1]) / 2 - y))
    if r[1] - r[0] > 6: return None              # a blob (port, text), not a line
    return (r[0] + r[1]) / 2
def trace(Y, X, x_min=1300, x_max=3700, win=2, gap=60, n=1, maxslope=0.6):
    a = sheet(n); out = {X: float(Y)}
    for d in (1, -1):
        y = float(Y); slope = 0.0; miss = 0; hist = [(X, y)]; x = X
        while x_min < x < x_max:
            x += d
            pred = y + slope * d
            c = _centre(a[:, x], pred, win)
            if c is None:
                miss += 1
                if miss > gap: break
                y = pred; continue
            miss = 0; y = c; out[x] = c; hist.append((x, c))
            if len(hist) > 40:
                (xa, ya), (xb, yb) = hist[-40], hist[-1]
                slope = max(-maxslope, min(maxslope, (yb - ya) / (xb - xa) * d)) if xb != xa else 0
    xs = sorted(out); return [(x, out[x]) for x in xs]
