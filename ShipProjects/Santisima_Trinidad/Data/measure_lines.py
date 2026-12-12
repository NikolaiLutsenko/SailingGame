"""Trace near-horizontal pen lines on a deskewed side view (x4 keel px image) into tracks. Usage: measure_lines.py img out_prefix y0 y1"""
import sys, json, os
import numpy as np
from PIL import Image, ImageDraw, ImageFont
img = sys.argv[1]; pre = sys.argv[2]; Y0 = int(sys.argv[3]); Y1 = int(sys.argv[4])
X0 = int(sys.argv[5]) if len(sys.argv) > 5 else 0; X1 = int(sys.argv[6]) if len(sys.argv) > 6 else None
a = np.asarray(Image.open(img).convert("L")) < 140
H, W = a.shape; X1 = X1 or W
# horizontal-ness: dark over a window of 13 px horizontally
k = 6
cs = np.cumsum(np.pad(a, ((0, 0), (k + 1, k)), constant_values=0).astype(np.int32), axis=1)
horiz = (cs[:, 2 * k + 1:] - cs[:, :-2 * k - 1]) >= 2 * k   # >= 12 of 13 dark
step = 4
tracks = []   # each: list of (x, y)
active = []
for x in range(X0, X1, step):
    col = horiz[Y0:Y1, x]
    ys = []
    y = 0
    while y < len(col):
        if col[y]:
            y2 = y
            while y2 < len(col) and col[y2]: y2 += 1
            if y2 - y <= 10: ys.append(Y0 + (y + y2 - 1) / 2)
            y = y2
        else: y += 1
    used = set()
    new_active = []
    for t in active:
        lx, ly = t[-1]
        slope = 0
        if len(t) > 4: slope = (t[-1][1] - t[-5][1]) / max(1, t[-1][0] - t[-5][0])
        pred = ly + slope * (x - lx)
        best = None
        for i, yy in enumerate(ys):
            if i in used: continue
            if abs(yy - pred) <= 3 and (best is None or abs(yy - pred) < abs(ys[best] - pred)): best = i
        if best is not None:
            used.add(best); t.append((x, ys[best])); new_active.append(t)
        elif x - lx <= 120: new_active.append(t)
        else: tracks.append(t)
    for i, yy in enumerate(ys):
        if i not in used: new_active.append([(x, yy)])
    active = new_active
tracks += active
tracks = [t for t in tracks if t[-1][0] - t[0][0] >= 160]
tracks.sort(key=lambda t: (np.mean([p[1] for p in t])))
json.dump([[list(p) for p in t] for t in tracks], open(pre + ".json", "w"))
im = Image.open(img).convert("RGB"); d = ImageDraw.Draw(im)
cols = [(255,0,0),(0,160,0),(0,0,255),(200,0,200),(0,150,150),(200,120,0)]
for i, t in enumerate(tracks):
    c = cols[i % len(cols)]
    d.line([tuple(p) for p in t], fill=c, width=3)
    d.text((t[0][0] + 5, t[0][1] - 12), str(i), fill=c)
    d.text((t[-1][0] - 20, t[-1][1] - 12), str(i), fill=c)
im.save(pre + ".png")
print(len(tracks), "tracks")
for i, t in enumerate(tracks): print(i, int(t[0][0]), int(t[-1][0]), round(t[0][1]), round(t[-1][1]), len(t))
