"""Print black-pixel runs along tif x (height) for given tif y columns of a Victory plan TIF (averaged over +-w rows)."""
import sys
import numpy as np
from PIL import Image
Image.MAX_IMAGE_PIXELS = None
name = sys.argv[1]; x0, x1 = int(sys.argv[2]), int(sys.argv[3]); ys = [int(v) for v in sys.argv[4].split(",")]
w = int(sys.argv[5]) if len(sys.argv) > 5 else 2
a = np.array(Image.open(f"E:/SailingGame/ShipProjects/HMS_Victory/Plans/{name}.tif"))  # True = white
for y in ys:
    col = (~a[y - w:y + w + 1, x0:x1]).mean(axis=0) > 0.5
    runs = []; i = 0
    while i < len(col):
        if col[i]:
            j = i
            while j < len(col) and col[j]: j += 1
            runs.append((x0 + i, j - i)); i = j
        else: i += 1
    print(y, " ".join(f"{s}:{l}" for s, l in runs))
