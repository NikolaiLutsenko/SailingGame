"""Find mast edge lines on a rig sheet: columns (tif y) with long continuous ink along x within [x0,x1]."""
import sys
import numpy as np
sys.path.insert(0, "E:/SailingGame/ShipProjects/HMS_Victory/Data")
from measure_track import load
def edges(a, x0, x1, yc, half=200, thr=0.8):
    seg = a[yc - half:yc + half, x0:x1]
    f = seg.mean(axis=1)
    return [(yc - half + i, round(float(v), 2)) for i, v in enumerate(f) if v > thr]
if __name__ == "__main__":
    a = load(sys.argv[1]); x0, x1 = int(sys.argv[2]), int(sys.argv[3])
    for yc in [int(v) for v in sys.argv[4].split(",")]:
        e = edges(a, x0, x1, yc, thr=float(sys.argv[5]) if len(sys.argv) > 5 else 0.8)
        print(yc, e)
