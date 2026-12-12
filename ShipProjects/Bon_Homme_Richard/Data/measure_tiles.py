"""Bon Homme Richard: where each BMP tile of sheet 1 (a_01..a_18) sits in 1.tif (issue #105 - stitching check).
Coarse-to-fine search of the offset with the best overlap of dark pixels; prints tile, offset, match score."""
import os, sys, numpy as np
from PIL import Image
HERE = os.path.dirname(os.path.abspath(__file__)); ROOT = os.path.dirname(HERE)
pre = sys.argv[1] if len(sys.argv) > 1 else "a"; tif = sys.argv[2] if len(sys.argv) > 2 else "1"
T = np.asarray(Image.open(os.path.join(ROOT, "Plans", tif + ".tif")).convert("L")) < 128
H, W = T.shape
def score(t, x, y):
    h, w = t.shape
    if x < -w // 2 or y < -h // 2 or x > W - w // 2 or y > H - h // 2: return -1
    xa, ya = max(0, x), max(0, y); xb, yb = min(W, x + w), min(H, y + h)
    if xb - xa < 50 or yb - ya < 50: return -1
    tt = t[ya - y:yb - y, xa - x:xb - x]; TT = T[ya:yb, xa:xb]
    u = (tt | TT).sum(); return (tt & TT).sum() / u if u else 0
res = {}
for i in range(1, 19):
    f = os.path.join(ROOT, "Plans", f"{pre}_{i:02d}.bmp")
    if not os.path.exists(f): continue
    t = np.asarray(Image.open(f).convert("L")) < 128
    s4 = t[::4, ::4]; T4 = T[::4, ::4]
    best = (-1, 0, 0)
    col = (i - 1) % 6; row = (i - 1) // 6
    for y in range(-40, H // 4, 2):
        for x in range(-40, W // 4, 2):
            h, w = s4.shape
            xa, ya = max(0, x), max(0, y); xb, yb = min(T4.shape[1], x + w), min(T4.shape[0], y + h)
            if xb - xa < 20 or yb - ya < 20: continue
            tt = s4[ya - y:yb - y, xa - x:xb - x]; TT = T4[ya:yb, xa:xb]
            u = (tt | TT).sum(); sc = (tt & TT).sum() / u if u else 0
            if sc > best[0]: best = (sc, x * 4, y * 4)
    _, bx, by = best; b2 = (-1, bx, by)
    for y in range(by - 10, by + 11):
        for x in range(bx - 10, bx + 11):
            sc = score(t, x, y)
            if sc > b2[0]: b2 = (sc, x, y)
    res[i] = b2; print(f"{pre}_{i:02d}", t.shape[::-1], "at", b2[1:], "score", round(b2[0], 3), flush=True)
