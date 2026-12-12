"""Deck tops from the longitudinal section (Table03, right view): top edge of each hatched deck band.
Section x -> side-view x: minus SECT_OFF (registered on belfry roof and poop skylight lights, both views)."""
import sys
import numpy as np
sys.path.insert(0, "E:/SailingGame/ShipProjects/HMS_Victory/Data")
from measure_track import load
SECT_OFF = 4532
a = load("Table03")
def hatch_top(y, lo, hi, dense=0.22, k=30):
    col = a[y - 3:y + 4, lo:hi].mean(axis=0)
    best = None
    for x in range(hi - lo - k, k, -1):
        below = col[x - k:x].mean(); above = col[x + 8:x + 8 + k].mean() if x + 8 + k <= hi - lo else 0
        if below > dense and above < dense * 0.6:
            # refine: topmost ink pixel near x
            seg = col[x - 10:x + 10]
            idx = np.where(seg > 0.4)[0]
            return lo + x - 10 + (idx.max() if len(idx) else 10)
    return None
if __name__ == "__main__":
    lo, hi = int(sys.argv[1]), int(sys.argv[2])
    for y in range(int(sys.argv[3]), int(sys.argv[4]), int(sys.argv[5])):
        print(y, hatch_top(y, lo, hi))
def follow(y0, x0, y1, step=100, win=22):
    out = []; x = x0; ys = range(y0, y1, step) if y1 > y0 else range(y0, y1, -step)
    for y in ys:
        t = hatch_top(y, int(x - win - 40), int(x + win + 45))
        if t is not None and abs(t - x) <= win: x = t; out.append((y, t))
    return out
