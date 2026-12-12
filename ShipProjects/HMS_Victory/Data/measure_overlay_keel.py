"""Overlay kit keel part 14 (Table02, bow left) on the Table03 side view (bow up) to register keel px <-> Table03 y.
y3 = X2 + OY ; x3 = (KB2 - Y2) + KB3. Keel px (build_params, Table02 preview) = X2 / 6.546."""
import sys
import numpy as np
from PIL import Image
sys.path.insert(0, "E:/SailingGame/ShipProjects/HMS_Victory/Data")
from measure_track import load
OY = int(sys.argv[1]); KB2, KB3 = 8010, 203
y0, y1, out = int(sys.argv[2]), int(sys.argv[3]), sys.argv[4]
a = load("Table03"); b = load("Table02")
X0, X1 = 0, 3300
img = np.full((y1 - y0, X1 - X0, 3), 255, np.uint8)
img[a[y0:y1, X0:X1]] = (90, 90, 90)
# Table02 region rows Y2 = KB2 - (x3 - KB3) for x3 in [X0,X1): Y2 from KB2+KB3-X0 down
for x3 in range(X0, X1):
    Y2 = KB2 - (x3 - KB3)
    if not (0 <= Y2 < b.shape[0]): continue
    X2a, X2b = y0 - OY, y1 - OY
    lo, hi = max(0, X2a), min(b.shape[1], X2b)
    if lo >= hi: continue
    col = b[Y2, lo:hi]
    rows = np.nonzero(col)[0] + lo + OY - y0
    img[rows, x3 - X0] = (255, 0, 0)
im = Image.fromarray(img).rotate(90, expand=True)
s = 1800 / max(im.size); im = im.resize((int(im.width * s), int(im.height * s)), Image.LANCZOS); im.save(out)
