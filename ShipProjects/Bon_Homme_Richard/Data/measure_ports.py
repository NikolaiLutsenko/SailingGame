"""Bon Homme Richard: gun-port boxes on sheet 1 (issue #105). Upper (12-pdr) row: each drawn port is a frame
(outer top .. sill) with an inner bar ~0.7 m above the sill (the opening below it holds the gun muzzle).
Returns per port: x0, x1 (full px), frame top Y, inner bar Y, sill Y."""
from measure_lib import *
UPPER_X0 = [1651, 1783, 1915, 2047, 2179, 2311, 2443, 2575, 2708, 2839, 2973, 3107, 3231, 3365]
def port_rows(x0, w=42, y0=2130, y1=2300):
    a = sheet(1); xc = x0 + w // 2
    best = None
    for dx in (-6, -3, 0, 3, 6):          # avoid shrouds/chain plates crossing the centre
        r = vprofile(1, xc + dx, y0, y1, 1)
        thick = [s for s, e in r if e - s + 1 >= 8]
        if not thick: continue
        top = thick[0]; after = [(s, e) for s, e in r if s > top + 8]
        sill = None
        for i, (s, e) in enumerate(after):
            if s > top + 45:
                nxt = after[i + 1][0] if i + 1 < len(after) else 10 ** 6
                if nxt - e > 8: sill = e; break
        bar = min((s for s, e in after if abs(s - (top + 31)) <= 6), default=None, key=lambda s: abs(s - (top + 31)))
        if sill and bar and (best is None or abs((sill - top) - 66) < abs((best[2] - best[0]) - 66)):
            best = (top, bar, sill)
    return best
if __name__ == "__main__":
    for x0 in UPPER_X0:
        b = port_rows(x0)
        if b:
            t, bar, s = b; X = x0 + 21
            KB = 2645 + 0.0028 * (X - 2300)
            print(x0, b, "h", s - t, "bar-sill", s - bar, "z top/bar/sill", [round((KB - v) * M_PX, 2) for v in b], "kx", round(kx(X), 1))
        else: print(x0, None)
