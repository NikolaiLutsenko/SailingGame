"""Waterline and trim from sheet 2's 1802 profile (the only view with the keel under the water).
Keel bottom: lowest fully-black row per column (x 2100-9000); WL: the drawn waterline outside the hull."""
import numpy as np, json
from PIL import Image
Image.MAX_IMAGE_PIXELS = None
M = 0.004572
b = ~np.array(Image.open("E:/SailingGame/ShipProjects/HMS_Ajax/Plans/HMS AJAX 02.tif"))
K = []
for x in range(2100, 9300, 100):
    col = b[5200:5340, x - 2:x + 3].all(1); ys = np.nonzero(col)[0]
    if len(ys): K.append((x, 5200 + ys.max()))
K = np.array(K, float)
p = np.polyfit(K[:, 0], K[:, 1], 1)
for _ in range(3):
    m = abs(K[:, 1] - np.polyval(p, K[:, 0])) < 5; p = np.polyfit(K[m, 0], K[m, 1], 1)
W = []
for x in list(range(700, 1300, 50)) + list(range(10800, 11800, 50)):
    col = b[4230:4280, x - 20:x + 20].mean(1)
    if col.max() > 0.3: W.append((x, 4230 + col.argmax()))
W = np.array(W, float); q = np.polyfit(W[:, 0], W[:, 1], 1)
print("keel", p, "n", m.sum(), "rms", np.std(K[m, 1] - np.polyval(p, K[m, 0])))
print("WL", q, "rms", np.std(W[:, 1] - np.polyval(q, W[:, 0])))
print("keel-WL angle deg", np.degrees(np.arctan(p[0] - q[0])))
out = {"keel_fit_s2_1802": list(p), "wl_fit_s2_1802": list(q)}
for x in [1775, 2050, 4000, 6000, 8000, 9550, 10690]:
    d = (np.polyval(p, x) - np.polyval(q, x)) * M
    out[str(x)] = round(d, 3); print(x, "draught", round(d, 3))
json.dump(out, open("E:/SailingGame/ShipProjects/HMS_Ajax/Renders/measure/waterline_fit.json", "w"), indent=1)
