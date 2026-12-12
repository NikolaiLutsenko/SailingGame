"""Find gun ports (enclosed white rectangles) on the x4 deskewed Plano 1 side view."""
import json, sys, os
sys.path.insert(0, os.path.dirname(__file__))
from measure_common import *
from PIL import ImageDraw
img = sys.argv[1]; out = sys.argv[2]
g = np.asarray(Image.open(img).convert("L"))
comps = components(g > 140, 40, 110, 35, 100)
ports = [list(c[:4]) for c in comps if c[4] / ((c[2] - c[0]) * (c[3] - c[1])) > 0.85]
json.dump(ports, open(out + ".json", "w"))
im = Image.open(img).convert("RGB"); d = ImageDraw.Draw(im)
for p in ports: d.rectangle(p, outline=(255, 0, 0), width=3)
im.save(out + ".png")
print(len(ports))
