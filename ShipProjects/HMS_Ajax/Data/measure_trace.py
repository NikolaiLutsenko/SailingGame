"""Line follower for 1-bit plan scans: from a seed (x, y) walks left and right along a near-horizontal line,
at each step taking the row (within +-tol px of the previous one) with the most black over a short window.
Stops where the line fades (density < minfill) for `gap` steps in a row."""
import numpy as np
from PIL import Image
Image.MAX_IMAGE_PIXELS = None
_cache = {}
def sheet(n):
    if n not in _cache:
        _cache[n] = ~np.array(Image.open(f"E:/SailingGame/ShipProjects/HMS_Ajax/Plans/HMS AJAX 0{n}.tif"))
    return _cache[n]
def follow(n, seed, x_lim, step=20, win=30, tol=4, minfill=0.6, gap=12, edge="top"):
    b = sheet(n); pts = []
    for direction in (-1, 1):
        x, y = seed; miss = 0; seg = []
        while (x_lim[0] <= x <= x_lim[1]):
            ys = np.arange(int(y) - tol, int(y) + tol + 1)
            fill = np.array([b[r, x - win // 2:x + win // 2].mean() for r in ys])
            if fill.max() >= minfill:
                good = ys[fill >= max(minfill, fill.max() - 0.15)]
                yy = good.min() if edge == "top" else good.max()
                seg.append((x, int(yy))); y = yy; miss = 0
            else:
                miss += 1
                if miss > gap: break
            x += direction * step
        pts += seg if direction == 1 else seg[::-1]
    pts = sorted(set(pts))
    return pts
if __name__ == "__main__":
    import sys
    n, x, y, x0, x1 = map(int, sys.argv[1:6])
    p = follow(n, (x, y), (x0, x1))
    print(len(p), p[0], p[-1]); print(p[::10])
