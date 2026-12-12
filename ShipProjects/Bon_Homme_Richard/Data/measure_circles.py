"""Bon Homme Richard: aspect ratio of drawn circles (callout rings, deadeyes) on a sheet - is the scan stretched? (#105)
Finds ring-shaped connected blobs (hole inside, bbox 25-90 px) and prints w, h, h/w; median per tile row."""
import os, sys, numpy as np
from PIL import Image
HERE = os.path.dirname(os.path.abspath(__file__)); ROOT = os.path.dirname(HERE)
n = sys.argv[1] if len(sys.argv) > 1 else "1"
a = np.asarray(Image.open(os.path.join(ROOT, "Plans", n + ".tif")).convert("L")) < 128
H, W = a.shape
lab = np.zeros(a.shape, np.int32); cur = 0; out = []
import sys as _s; _s.setrecursionlimit(10000)
from collections import deque
for y in range(H):
    row = a[y]
    for x in np.nonzero(row & (lab[y] == 0))[0]:
        if lab[y, x]: continue
        cur += 1; q = deque([(y, x)]); lab[y, x] = cur; ys = []; xs = []
        while q:
            cy, cx = q.popleft(); ys.append(cy); xs.append(cx)
            for dy, dx in ((1,0),(-1,0),(0,1),(0,-1)):
                ny, nx = cy+dy, cx+dx
                if 0 <= ny < H and 0 <= nx < W and a[ny, nx] and not lab[ny, nx]:
                    lab[ny, nx] = cur; q.append((ny, nx))
            if len(ys) > 6000: break
        if len(ys) > 6000 or len(ys) < 60: continue
        y0, y1, x0, x1 = min(ys), max(ys), min(xs), max(xs); w = x1-x0+1; h = y1-y0+1
        if not (24 <= w <= 90 and 24 <= h <= 90 and 0.8 < h / w < 1.25): continue
        sub = lab[y0:y1+1, x0:x1+1] == cur
        fill = sub.sum() / (w * h)
        if fill > 0.45: continue                       # rings only
        # ring test: centre empty, the blob reaches all four sides in the middle row/col
        cyy, cxx = (y0+y1)//2 - y0, (x0+x1)//2 - x0
        if sub[cyy, cxx]: continue
        r = sub[cyy]; c = sub[:, cxx]
        if not (r[:w//4].any() and r[-w//4:].any() and c[:h//4].any() and c[-h//4:].any()): continue
        out.append((x0, y0, w, h, round(h / w, 3)))
for o in out: print(o)
import statistics as st
for r0, r1 in ((0, 1037), (1040, 2080), (2080, H)):
    v = [o[4] for o in out if r0 <= o[1] < r1]
    if v: print("rows", r0, r1, "n", len(v), "median h/w", st.median(v))
v = [o[4] for o in out]; print("all n", len(v), "median h/w", st.median(v) if v else None)
