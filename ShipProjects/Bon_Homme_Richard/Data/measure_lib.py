"""Bon Homme Richard shape measurement helpers (issue #105). Sheet 1 full TIF px <-> model coords."""
import os, numpy as np
from PIL import Image
HERE = os.path.dirname(os.path.abspath(__file__)); ROOT = os.path.dirname(HERE)
M_PX = 0.0225; SK = 0.04118; K = M_PX / SK
X0, Y0 = 1110, 1000          # make_outlines.py crop origin
KB_Y = 2645                  # keel bottom, sheet 1 full px (make_outlines.py FRONT last point)
POST_X = 3375                # stern post at the keel, sheet 1 full px
def kx(X): return (X - X0) * K                 # full px -> keel px (build_params x_px)
def z_of(Y): return (KB_Y - Y) * M_PX          # full px row -> m above keel bottom (as drawn)
def Y_of(z): return KB_Y - z / M_PX
def X_of(kxp): return kxp / K + X0
def xm_post(X): return (POST_X - X) * M_PX     # m forward of the stern post
_cache = {}
def sheet(n):
    if n not in _cache: _cache[n] = np.asarray(Image.open(os.path.join(ROOT, "Plans", f"{n}.tif")).convert("L")) < 128
    return _cache[n]
def runs(v, off=0):
    """dark runs in a 1-D bool array -> [(start, end)] (inclusive) + off"""
    r = []; s = None
    for i, b in enumerate(v):
        if b and s is None: s = i
        if not b and s is not None: r.append((s + off, i - 1 + off)); s = None
    if s is not None: r.append((s + off, len(v) - 1 + off))
    return r
def vprofile(n, X, y0, y1, w=1):
    a = sheet(n); col = a[y0:y1, X - w // 2: X + w // 2 + 1].mean(1) > 0.5
    return runs(col, y0)
def hprofile(n, Y, x0, x1, h=1):
    a = sheet(n); row = a[Y - h // 2: Y + h // 2 + 1, x0:x1].mean(0) > 0.5
    return runs(row, x0)
