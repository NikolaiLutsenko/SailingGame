"""Bon Homme Richard: yard ends on sheet 1 (issue #105). For each yard (row Y found by eye, mast X) the dark band
Y-dy..Y+dy is OR-ed and followed both ways from the mast through gaps <= gap px; prints ends, length, centre."""
from measure_lib import *
import numpy as np
YARDS = {"Fore": (1728, [("Course", 1424), ("Topsail", 742), ("Topgallant", 404)]),
         "Main": (2559, [("Course", 1365), ("Topsail", 602), ("Topgallant", 244)]),
         "Mizzen": (3147, [("Crossjack", 1478), ("Topsail", 1120), ("Topgallant", 822)])}
def ends(X, Y, dy=4, gap=10, lim=700):
    a = sheet(1); band = a[Y - dy:Y + dy + 1].any(0)
    out = []
    for d in (-1, 1):
        x = X; miss = 0; last = X
        while abs(x - X) < lim:
            x += d
            if band[x]: last = x; miss = 0
            else:
                miss += 1
                if miss > gap: break
        out.append(last)
    return out
if __name__ == "__main__":
    for m, (X, ys) in YARDS.items():
        for n, Y in ys:
            for dy in (2, 4):
                l, r = ends(X, Y, dy)
                print(m, n, Y, "dy", dy, "ends", l, r, "len m", round((r - l) * M_PX, 2), "centre", (l + r) // 2, "z", round(z_of(Y), 2))
