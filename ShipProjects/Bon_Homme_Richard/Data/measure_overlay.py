"""Bon Homme Richard: draw the traced lines over sheet 1 (Renders/measure/overlay_lines.png) to check them (#105)."""
import os
from PIL import Image, ImageDraw
from measure_lib import ROOT
from measure_lines import LINES, get
im = Image.open(os.path.join(ROOT, "Plans", "1.tif")).convert("RGB")
d = ImageDraw.Draw(im)
cols = [(255,0,0),(0,160,0),(0,0,255),(255,0,255),(0,170,170),(255,128,0),(128,0,255),(200,0,0),(0,100,0),(0,0,150),(150,0,150),(0,120,120),(255,0,128)]
for i, n in enumerate(LINES):
    p = get(n); c = cols[i % len(cols)]
    d.line(p, fill=c, width=3)
    d.text((p[0][0] - 60, p[0][1] - 6), n, fill=c)
x0, y0, x1, y1 = 1300, 1900, 3700, 2450
im.crop((x0, y0, x1, y1)).save(os.path.join(ROOT, "Renders", "measure", "overlay_lines.png"))
for k, (a, b) in enumerate(((1300, 2100), (2050, 2900), (2850, 3700))):
    im.crop((a, 1900, b, 2450)).save(os.path.join(ROOT, "Renders", "measure", f"overlay_lines_{k}.png"))
print("ok")
