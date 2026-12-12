"""Bon Homme Richard: local offsets of one BMP tile against 1.tif (issue #105 stitching check).
python measure_tile_local.py a_10 2229 1047  -> for 3x4 windows inside the tile, best (dx, dy) around the placement."""
import os, sys, numpy as np
from PIL import Image
HERE = os.path.dirname(os.path.abspath(__file__)); ROOT = os.path.dirname(HERE)
name, X, Y = sys.argv[1], int(sys.argv[2]), int(sys.argv[3]); tif = sys.argv[4] if len(sys.argv) > 4 else "1"
T = np.asarray(Image.open(os.path.join(ROOT, "Plans", tif + ".tif")).convert("L")) < 128
t = np.asarray(Image.open(os.path.join(ROOT, "Plans", name + ".bmp")).convert("L")) < 128
h, w = t.shape; R = 30
for wy in range(0, h - 150, max(1, (h - 150) // 4)):
    row = []
    for wx in range(0, w - 150, (w - 150) // 3):
        a = t[wy:wy + 150, wx:wx + 150]
        if a.sum() < 300: row.append("   ---    "); continue
        bs = (-1, 0, 0)
        for dy in range(-R, R + 1):
            for dx in range(-R, R + 1):
                ya, xa = Y + wy + dy, X + wx + dx
                if ya < 0 or xa < 0 or ya + 150 > T.shape[0] or xa + 150 > T.shape[1]: continue
                b = T[ya:ya + 150, xa:xa + 150]; u = (a | b).sum(); s = (a & b).sum() / u
                if s > bs[0]: bs = (s, dx, dy)
        row.append(f"{bs[1]:+3d},{bs[2]:+3d}({bs[0]:.2f})")
    print(f"tile y{wy:4d} (tif {Y+wy}):", " ".join(row))
