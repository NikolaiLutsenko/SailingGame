"""Black band tracer (sheet 2, 1765 profile): walks from a seed column left/right, at each column finds the solid
black run (>= 90 % black over a 7 px wide strip) nearest to the previous one, within thickness limits."""
import numpy as np
from measure_trace import sheet
def runs(col):
    r = []; y = None
    for i, v in enumerate(col):
        if v and y is None: y = i
        if not v and y is not None: r.append((y, i - 1)); y = None
    if y is not None: r.append((y, len(col) - 1))
    return r
def band(n, seed_x, seed_top, seed_bot, x_lim, step=25, tmin=8, tmax=400, jump=14, half=3):
    b = sheet(n); out = []
    for d in (-1, 1):
        x, t, bo = seed_x, seed_top, seed_bot; seg = []; miss = 0
        while x_lim[0] <= x <= x_lim[1]:
            y0, y1 = max(0, t - 80), bo + 80
            col = b[y0:y1, x - half:x + half + 1].mean(1) >= 0.9
            cand = [(y0 + a, y0 + c) for a, c in runs(col) if tmin <= c - a + 1 <= tmax]
            best = min(cand, key=lambda r: abs(r[0] - t) + abs(r[1] - bo), default=None)
            if best and abs(best[0] - t) <= jump and abs(best[1] - bo) <= jump * 3:
                seg.append((x, best[0], best[1])); t, bo = best; miss = 0
            elif best and abs(best[0] - t) <= jump:          # bottom edge hidden (lid, deadeye): keep the top
                seg.append((x, best[0], None)); t = best[0]; miss = 0
            else:
                miss += 1
                if miss > 8: break
            x += d * step
        out += seg[::-1] if d == -1 else seg
    return sorted(set(out), key=lambda p: p[0])
if __name__ == "__main__":
    import sys
    a = list(map(int, sys.argv[1:7]))
    p = band(2, a[0], a[1], a[2], (a[3], a[4]), tmin=a[5])
    print(len(p)); print(p[::8])
