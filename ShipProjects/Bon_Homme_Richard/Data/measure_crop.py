"""Bon Homme Richard: crop a plan sheet with px ticks in a margin (for measuring by eye) - issue #105.
python measure_crop.py <sheet 1-4 | preview png name> x0 y0 x1 y1 [scale] [tick] [out-name] [lines: 0/1]
Labels = FULL px of that sheet. Writes Renders/measure/<out-name>.png"""
import sys, os
from PIL import Image, ImageDraw
HERE = os.path.dirname(os.path.abspath(__file__)); ROOT = os.path.dirname(HERE)
s = sys.argv[1]; x0, y0, x1, y1 = map(int, sys.argv[2:6])
sc = float(sys.argv[6]) if len(sys.argv) > 6 else 1.0
g = int(sys.argv[7]) if len(sys.argv) > 7 else 50
name = sys.argv[8] if len(sys.argv) > 8 else f"crop_{s}_{x0}_{y0}"
lines = len(sys.argv) > 9 and sys.argv[9] == "1"
src = os.path.join(ROOT, "Plans", f"{s}.tif") if s in "1234" else os.path.join(ROOT, "Plans", "Previews", s)
im = Image.open(src).convert("RGB").crop((x0, y0, x1, y1))
im = im.resize((int(im.size[0] * sc), int(im.size[1] * sc)), Image.LANCZOS)
M = 40
out = Image.new("RGB", (im.size[0] + 2 * M, im.size[1] + 2 * M), "white"); out.paste(im, (M, M))
d = ImageDraw.Draw(out)
for X in range((x0 // g + 1) * g, x1, g):
    u = M + (X - x0) * sc; big = X % (g * 2) == 0; L = 12 if big else 6
    for v0 in (M - L, out.size[1] - M): d.line([(u, v0), (u, v0 + L)], fill=(220, 0, 0), width=1)
    if lines: d.line([(u, M), (u, out.size[1] - M)], fill=(255, 190, 190))
    if big: d.text((u - 12, 2), str(X), fill=(200, 0, 0)); d.text((u - 12, out.size[1] - 14), str(X), fill=(200, 0, 0))
for Y in range((y0 // g + 1) * g, y1, g):
    v = M + (Y - y0) * sc; big = Y % (g * 2) == 0; L = 12 if big else 6
    for u0 in (M - L, out.size[0] - M): d.line([(u0, v), (u0 + L, v)], fill=(0, 0, 220), width=1)
    if lines: d.line([(M, v), (out.size[0] - M, v)], fill=(190, 190, 255))
    if big: d.text((1, v - 6), str(Y), fill=(0, 0, 200)); d.text((out.size[0] - M + 2, v - 6), str(Y), fill=(0, 0, 200))
p = os.path.join(ROOT, "Renders", "measure", name + ".png"); out.save(p); print(p, out.size)
