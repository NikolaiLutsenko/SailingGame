"""Crop an image region with a pixel ruler for reading coordinates by eye. measure_crop.py img x0 y0 x1 y1 out [step] [scale]"""
import sys
from PIL import Image, ImageDraw
img, x0, y0, x1, y1, out = sys.argv[1], *map(int, sys.argv[2:6]), sys.argv[6]
step = int(sys.argv[7]) if len(sys.argv) > 7 else 50
sc = float(sys.argv[8]) if len(sys.argv) > 8 else 1.0
Image.MAX_IMAGE_PIXELS = None
im = Image.open(img).convert("RGB").crop((x0, y0, x1, y1))
if sc != 1.0: im = im.resize((round(im.width * sc), round(im.height * sc)), Image.LANCZOS)
d = ImageDraw.Draw(im)
for y in range((y0 // step + 1) * step, y1, step):
    yy = (y - y0) * sc; d.line([(0, yy), (10, yy)], fill=(255, 0, 0)); d.text((12, yy - 5), str(y), fill=(255, 0, 0))
for x in range((x0 // step + 1) * step, x1, step):
    xx = (x - x0) * sc; d.line([(xx, 0), (xx, 10)], fill=(0, 0, 255)); d.text((xx - 10, 12), str(x), fill=(0, 0, 255))
im.save(out)
