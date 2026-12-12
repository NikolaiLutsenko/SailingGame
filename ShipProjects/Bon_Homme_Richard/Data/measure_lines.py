"""Bon Homme Richard: the hull's drawn lines on sheet 1 (issue #105) - traced, clipped, sampled.
LINES: name -> (seed X, seed Y, x_from, x_to) in full TIF px. Output: {name: [(X, Y)]} every px."""
from measure_trace import trace
LINES = {
    "rail_open":     (2420, 2037, 1470, 3615),   # top line of the side: light rail on stanchions in the waist
    "rail_cap":      (2420, 2098, 1500, 3600),   # thick double line: top of the planked side in the waist
    "rail_cap_low":  (2420, 2106, 1500, 3600),
    "fc_bulwark":    (1700, 2020, 1470, 2160),   # forecastle bulwark top
    "qd_bulwark":    (3200, 2003, 2860, 3615),   # quarterdeck bulwark top
    "line_2129":     (2420, 2129, 1710, 3470),
    "upper_wale_t":  (2420, 2168, 1560, 3590),
    "upper_wale_b":  (2420, 2177, 1560, 3590),
    "middle_wale_t": (2420, 2266, 1500, 3560),
    "middle_wale_b": (2420, 2275, 1500, 3560),
    "main_wale_t":   (2420, 2358, 1500, 3480),
    "main_wale_b":   (2420, 2367, 1500, 3480),
    "waterline":     (2420, 2403, 1493, 3458),
}
def get(name):
    X, Y, a, b = LINES[name]
    t = trace(Y, X, x_min=a - 1, x_max=b + 1, win=1, gap=45)
    return [(x, y) for x, y in t if a <= x <= b]
