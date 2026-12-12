"""Follow a drawn line on a Victory plan TIF along the length (tif y) from a seed (y0, x0).
Library: track(arr, y0, x0, ymin, ymax, step, wmin, wmax, tol) -> [(y, x_center, width)]"""
import numpy as np
from PIL import Image
Image.MAX_IMAGE_PIXELS = None
_cache = {}
def load(name):
    if name not in _cache:
        _cache[name] = ~np.array(Image.open(f"E:/SailingGame/ShipProjects/HMS_Victory/Plans/{name}.tif"))  # True = ink
    return _cache[name]
def runs_at(a, y, x0, x1, w=1):
    col = a[y - w:y + w + 1, x0:x1].mean(axis=0) > 0.5
    out = []; i = 0
    while i < len(col):
        if col[i]:
            j = i
            while j < len(col) and col[j]: j += 1
            out.append((x0 + i, j - i)); i = j
        else: i += 1
    return out
def track(a, y0, x0, ymin, ymax, step=50, wmin=8, wmax=18, tol=20, maxgap=6, edge="c"):
    """edge: 'c' centre of run, 'lo' lower edge (smaller x), 'hi' upper edge."""
    res = {}
    for direction in (1, -1):
        hist = [(y0, x0)]; gap = 0; y = y0
        while True:
            y += direction * step
            if y < ymin or y > ymax: break
            if len(hist) >= 2:
                (ya, xa), (yb, xb) = hist[-2], hist[-1]
                pred = xb + (xb - xa) / (yb - ya) * (y - yb)
            else: pred = hist[-1][1]
            best = None
            for s, l in runs_at(a, y, int(pred - tol - wmax), int(pred + tol + wmax)):
                if wmin <= l <= wmax:
                    c = s + l / 2
                    if abs(c - pred) <= tol + gap * 3 and (best is None or abs(c - pred) < abs(best[0] - pred)):
                        best = (c, l, s)
            if best is None:
                gap += 1
                if gap > maxgap: break
                continue
            gap = 0
            hist.append((y, best[0]))
            v = best[0] if edge == "c" else (best[2] if edge == "lo" else best[2] + best[1])
            res[y] = (v, best[1])
    s, l = None, None
    for s_, l_ in runs_at(a, y0, x0 - 30, x0 + 30):
        if abs(s_ + l_ / 2 - x0) < 30: s, l = s_, l_
    if s is not None: res[y0] = (s + l / 2, l)
    return sorted((y, v[0], v[1]) for y, v in res.items())
