"""Port outlines on the sheet 2 1765 profile: around each lid/port centre (from make_params.py) finds the outer
rectangle: the top-most and bottom-most rows, and left/right columns, that are >= 75 % black across the box."""
import numpy as np
from measure_trace import sheet
def rect(cx, cy, hw, hh, n=2):
    b = sheet(n)
    rows = [y for y in range(cy - hh - 40, cy + hh + 40) if b[y, cx - hw + 15:cx + hw - 15].mean() >= 0.75]
    cols = [x for x in range(cx - hw - 40, cx + hw + 40) if b[cy - hh + 15:cy + hh - 15, x].mean() >= 0.75]
    return (min(cols) if cols else None, min(rows) if rows else None, max(cols) if cols else None, max(rows) if rows else None)
LOWER = [(2135, 1478), (2776, 1530), (3374, 1548), (3957, 1569), (4549, 1592), (5151, 1600), (5776, 1611),
         (6366, 1611), (6946, 1600), (7541, 1597), (8116, 1577), (8710, 1569), (9455, 1540)]
QUARTER = [(5090, 1125), (4635, 1125), (3825, 1125), (3175, 1125)]
UPPER = [(9480, 1140), (8750, 1140)]
if __name__ == "__main__":
    for c in LOWER: print("L", c, rect(c[0], c[1], 80, 85))
    for c in QUARTER + UPPER: print("Q/U", c, rect(c[0], c[1], 40, 35))
