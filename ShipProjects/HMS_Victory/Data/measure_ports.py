"""Detect gun-port openings (black filled squares) on Table03 side view; prints bbox in TIF px.
Ink density on an 8 px grid > 0.6, cells dilated by one, connected blobs; port = blob 90..220 px each side.
The bbox is then refined on full-res ink: rows/cols of the bbox whose ink fraction > 0.5."""
import sys, json
from collections import deque
import numpy as np
sys.path.insert(0, "E:/SailingGame/ShipProjects/HMS_Victory/Data")
from measure_track import load
def blobs(a, X0, X1, Y0, Y1, ds=8, thr=0.85, dil=False):
    sub = a[Y0:Y1, X0:X1]
    H, W = sub.shape
    g = sub[:H // ds * ds, :W // ds * ds].reshape(H // ds, ds, W // ds, ds).mean(axis=(1, 3)) > thr
    d = g.copy()
    if dil: d[1:] |= g[:-1]; d[:-1] |= g[1:]; d[:, 1:] |= g[:, :-1]; d[:, :-1] |= g[:, 1:]
    seen = np.zeros_like(d, bool); out = []
    for (i, j) in zip(*np.nonzero(d)):
        if seen[i, j]: continue
        q = deque([(i, j)]); seen[i, j] = True; pts = []
        while q:
            u, v = q.popleft(); pts.append((u, v))
            for du, dv in ((1, 0), (-1, 0), (0, 1), (0, -1)):
                uu, vv = u + du, v + dv
                if 0 <= uu < d.shape[0] and 0 <= vv < d.shape[1] and d[uu, vv] and not seen[uu, vv]:
                    seen[uu, vv] = True; q.append((uu, vv))
        p = np.array(pts)
        out.append({"y0": int(p[:, 0].min() * ds + Y0), "y1": int((p[:, 0].max() + 1) * ds + Y0),
                    "x0": int(p[:, 1].min() * ds + X0), "x1": int((p[:, 1].max() + 1) * ds + X0), "cells": len(pts)})
    return out
def refine(a, b):
    y0, y1, x0, x1 = b["y0"] - 8, b["y1"] + 8, b["x0"] - 8, b["x1"] + 8
    m = a[y0:y1, x0:x1]
    rows = np.where(m.mean(axis=1) > 0.5)[0]; cols = np.where(m.mean(axis=0) > 0.5)[0]
    if len(rows) and len(cols):
        b.update(y0=int(y0 + rows.min()), y1=int(y0 + rows.max() + 1), x0=int(x0 + cols.min()), x1=int(x0 + cols.max() + 1))
    return b
if __name__ == "__main__":
    a = load("Table03")
    ports = []
    for b in blobs(a, 1300, 3100, 1500, 10400):
        h, w = b["y1"] - b["y0"], b["x1"] - b["x0"]
        if 70 <= h <= 230 and 70 <= w <= 230:
            ports.append(refine(a, b))
    ports.sort(key=lambda p: (p["y0"]))
    for p in ports: print(p, "h", p["y1"] - p["y0"], "w", p["x1"] - p["x0"])
    json.dump(ports, open("C:/Users/lucen/AppData/Local/Temp/claude/s/398459137385/scratchpad/ports.json", "w"))
    print(len(ports))
