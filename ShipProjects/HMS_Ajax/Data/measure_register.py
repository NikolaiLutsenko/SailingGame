"""Registration checks between views (sheet 2 profiles 1765/1802, sheet 3 backbone) by local correlation."""
import numpy as np
from PIL import Image
Image.MAX_IMAGE_PIXELS = None
def load(n): return (~np.array(Image.open(f"E:/SailingGame/ShipProjects/HMS_Ajax/Plans/HMS AJAX 0{n}.tif"))).astype(np.float32)
def best(A, B, box, guess, rad=60, step=2):
    x0, y0, x1, y1 = box
    t = A[y0:y1, x0:x1]; t = t - t.mean()
    bestv, bxy = -1e9, None
    for dy in range(-rad, rad + 1, step):
        for dx in range(-rad, rad + 1, step):
            X, Y = x0 + guess[0] + dx, y0 + guess[1] + dy
            s = B[Y:Y + (y1 - y0), X:X + (x1 - x0)]
            v = float((t * (s - s.mean())).sum())
            if v > bestv: bestv, bxy = v, (guess[0] + dx, guess[1] + dy)
    return bxy
if __name__ == "__main__":
    S2 = load(2)
    # 1765 profile -> 1802 profile; boxes on the upper works (rail, ports), left/mid/right
    for box in [(1500, 900, 2300, 1500), (3000, 1100, 3800, 1500), (5000, 1100, 5800, 1500), (7000, 1100, 7800, 1500),
                (8800, 1100, 9600, 1500), (10000, 900, 10600, 1500)]:
        print("1765->1802", box, best(S2, S2, box, (0, 2240), rad=80, step=2))
