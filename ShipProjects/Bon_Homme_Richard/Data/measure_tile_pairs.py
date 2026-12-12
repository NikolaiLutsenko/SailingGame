"""Bon Homme Richard: how two vertically adjacent BMP tiles of sheet 1 overlap (issue #105 stitching check).
For tiles (upper, lower) of one column, finds the shift (dx, ov) so that the lower tile's top rows repeat the upper
tile's bottom rows (ov = overlap rows, negative = a gap: content missing between the scans cannot be detected)."""
import os, sys, numpy as np
from PIL import Image
HERE = os.path.dirname(os.path.abspath(__file__)); ROOT = os.path.dirname(HERE)
def L(n): return np.asarray(Image.open(os.path.join(ROOT, "Plans", n + ".bmp")).convert("L")) < 128
for up, lo in [("a_%02d" % i, "a_%02d" % (i + 6)) for i in range(1, 13)]:
    try: U, D = L(up), L(lo)
    except Exception: continue
    w = min(U.shape[1], D.shape[1]); best = (-1, 0, 0)
    for ov in range(4, 200):
        for dx in range(-30, 31):
            a = U[-ov:, max(0, dx):w + min(0, dx)]; b = D[:ov, max(0, -dx):w - max(0, dx)]
            if a.shape != b.shape or a.size == 0: continue
            u = (a | b).sum()
            if u < 150: continue
            s = (a & b).sum() / u
            if s > best[0]: best = (s, ov, dx)
    print(up, "->", lo, "overlap rows", best[1], "dx", best[2], "score", round(best[0], 3))
