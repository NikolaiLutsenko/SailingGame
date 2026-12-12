"""Mosaic of small zoomed tiles with a y-ruler (every 10 px, labels every 50) for reading spar ends on st4_q."""
import sys, json
from PIL import Image, ImageDraw
Image.MAX_IMAGE_PIXELS = None
img, out = sys.argv[1], sys.argv[2]
tiles = json.loads(sys.argv[3])   # [[name, x0, y0, x1, y1], ...]
im = Image.open(img).convert("RGB")
Z = 2; H = max(t[4] - t[2] for t in tiles)
W = sum(t[3] - t[1] + 40 for t in tiles)
o = Image.new("RGB", (W * Z, H * Z + 40), "white"); d = ImageDraw.Draw(o); x = 0
for name, x0, y0, x1, y1 in tiles:
    sub = im.crop((x0, y0, x1, y1)).resize(((x1 - x0) * Z, (y1 - y0) * Z))
    o.paste(sub, (x + 40, 0))
    for y in range((y0 // 10 + 1) * 10, y1, 10):
        yy = (y - y0) * Z
        d.line([(x + 28, yy), (x + 40, yy)], fill=(255, 0, 0))
        if y % 50 == 0: d.text((x, yy - 5), str(y), fill=(255, 0, 0))
    d.text((x + 2, H * Z + 8), name, fill=(0, 0, 0))
    x += (x1 - x0 + 40) * Z
o.save(out)
