"""Bon Homme Richard: compare the stitched sheet_a.png (BMP tiles) with 1.tif region by region (issue #105).
Both brought to the 1.png preview scale (1.tif x 1800/3851); for a grid of windows the best (dx, dy) of sheet_a
against the TIF is printed. A constant offset = same geometry; a jump across a row = a stitching error in one of them."""
import os, numpy as np
from PIL import Image
HERE = os.path.dirname(os.path.abspath(__file__)); ROOT = os.path.dirname(HERE)
P = os.path.join(ROOT, "Plans", "Previews")
A = np.asarray(Image.open(os.path.join(P, "1.png")).convert("L")) < 150
B = np.asarray(Image.open(os.path.join(P, "sheet_a.png")).convert("L")) < 150
print("1.png", A.shape, "sheet_a", B.shape)
def best(x0, y0, w, h, R=40):
    a = A[y0:y0 + h, x0:x0 + w]
    if a.sum() < 200: return None
    bs = (-1, 0, 0)
    for dy in range(-R, R + 1):
        for dx in range(-R, R + 1):
            ya, xa = y0 + dy, x0 + dx
            if ya < 0 or xa < 0 or ya + h > B.shape[0] or xa + w > B.shape[1]: continue
            b = B[ya:ya + h, xa:xa + w]; u = (a | b).sum()
            s = (a & b).sum() / u if u else 0
            if s > bs[0]: bs = (s, dx, dy)
    return bs
for y0 in range(40, 1200, 100):
    row = []
    for x0 in range(400, 1750, 150):
        r = best(x0, y0, 120, 90)
        row.append("   ----   " if r is None or r[0] < 0.25 else f"{r[1]:+3d},{r[2]:+3d}({r[0]:.2f})")
    print(f"y{y0:4d} (tif {round(y0*3851/1800)}):", " ".join(row))
