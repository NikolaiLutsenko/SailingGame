"""Crop helper for shape measuring: python measure_crop.py SHEET x0 y0 x1 y1 out.png [maxw] [grid]
Draws a TIF-pixel grid (labels) so readings can be taken from the crop."""
import sys
from PIL import Image, ImageDraw
Image.MAX_IMAGE_PIXELS = None
s, x0, y0, x1, y1, out = sys.argv[1], *map(int, sys.argv[2:6]), sys.argv[6]
maxw = int(sys.argv[7]) if len(sys.argv) > 7 else 1600
grid = int(sys.argv[8]) if len(sys.argv) > 8 else 0
im = Image.open(f"E:/SailingGame/ShipProjects/HMS_Ajax/Plans/HMS AJAX 0{s}.tif").crop((x0, y0, x1, y1)).convert("RGB")
k = min(1.0, maxw / (x1 - x0))
im = im.resize((int((x1 - x0) * k), int((y1 - y0) * k)), Image.LANCZOS)
if grid:
    d = ImageDraw.Draw(im)
    for gx in range((x0 // grid + 1) * grid, x1, grid):
        X = (gx - x0) * k; d.line([(X, 0), (X, im.height)], fill=(255, 0, 0)); d.text((X + 2, 2), str(gx), fill=(255, 0, 0))
    for gy in range((y0 // grid + 1) * grid, y1, grid):
        Y = (gy - y0) * k; d.line([(0, Y), (im.width, Y)], fill=(0, 0, 255)); d.text((2, Y + 2), str(gy), fill=(0, 0, 255))
im.save(out)
