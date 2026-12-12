"""Find hammock-netting band (cross-hatch) bottom/top per column on Table03 side view: rail = netting base."""
import sys
import numpy as np
sys.path.insert(0, "E:/SailingGame/ShipProjects/HMS_Victory/Data")
from measure_track import load
a = load("Table03")
def band(y, lo=2380, hi=3250):
    col = a[y - 15:y + 16, lo:hi].mean(axis=0)  # ink fraction across 31 rows
    # hatch: in a 40 px window, mean ink 0.12..0.6 and many transitions
    k = 40; res = []
    for i in range(0, hi - lo - k):
        w = col[i:i + k]
        res.append((w.mean(), np.abs(np.diff((w > 0.3).astype(int))).sum()))
    good = [i for i, (m, t) in enumerate(res) if 0.12 < m < 0.6 and t >= 4]
    if not good: return None
    # longest contiguous run of good windows
    runs = []; s = good[0]; p = good[0]
    for g in good[1:]:
        if g - p > 3: runs.append((s, p)); s = g
        p = g
    runs.append((s, p))
    s, p = max(runs, key=lambda r: r[1] - r[0])
    return lo + s + 5, lo + p + k - 5
if __name__ == "__main__":
    for y in range(int(sys.argv[1]), int(sys.argv[2]), int(sys.argv[3])):
        print(y, band(y))
