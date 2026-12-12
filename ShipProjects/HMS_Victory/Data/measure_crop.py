"""Crop a region of a Victory plan TIF with a labelled coordinate grid (TIF px) for reading measurements.
usage: python measure_crop.py Table03 x0 y0 x1 y1 out.png [grid=200] [maxw=1600] [rot=0]
Coordinates are full-resolution TIF px. rot=90 rotates the crop counter-clockwise (bow-up sheets -> bow left)."""
import sys
from PIL import Image, ImageDraw, ImageFont
Image.MAX_IMAGE_PIXELS = None
def main():
    a = sys.argv[1:]
    name, x0, y0, x1, y1, out = a[0], *map(int, a[1:5]), a[5]
    grid = int(a[6]) if len(a) > 6 else 200
    maxw = int(a[7]) if len(a) > 7 else 1600
    rot = int(a[8]) if len(a) > 8 else 0
    im = Image.open(f"E:/SailingGame/ShipProjects/HMS_Victory/Plans/{name}.tif").crop((x0, y0, x1, y1)).convert("RGB")
    d = ImageDraw.Draw(im)
    try: f = ImageFont.truetype("arial.ttf", max(12, (x1 - x0) // 90))
    except Exception: f = ImageFont.load_default()
    for gx in range((x0 // grid + 1) * grid, x1, grid):
        d.line([(gx - x0, 0), (gx - x0, y1 - y0)], fill=(255, 0, 0) if gx % (grid * 5) == 0 else (255, 160, 160), width=max(1, (x1-x0)//1500))
        if gx % (grid * 4) == 0:
            for yy in range(0, y1 - y0, max(grid * 6, 1)):
                d.text((gx - x0 + 3, yy + 3), str(gx), fill=(200, 0, 0), font=f)
    for gy in range((y0 // grid + 1) * grid, y1, grid):
        d.line([(0, gy - y0), (x1 - x0, gy - y0)], fill=(0, 0, 255) if gy % (grid * 5) == 0 else (160, 160, 255), width=max(1, (x1-x0)//1500))
        if gy % (grid * 4) == 0:
            for xx in range(0, x1 - x0, max(grid * 6, 1)):
                d.text((xx + 3, gy - y0 + 3), str(gy), fill=(0, 0, 200), font=f)
    if rot: im = im.rotate(rot, expand=True)
    s = min(1.0, maxw / im.width, maxw / im.height)
    if s < 1: im = im.resize((int(im.width * s), int(im.height * s)), Image.LANCZOS)
    im.save(out)
main()
