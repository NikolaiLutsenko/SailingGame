"""Register a rig sheet (Plano 5/6) to the keel-px frame of Plano 1 by its gun ports.
Usage: measure_register.py st5.tiff angle  -> Renders/measure/<sheet>_half.png (deskewed, 0.5 scale, mirrored) and ports list."""
import sys, os, json
sys.path.insert(0, os.path.dirname(__file__))
from measure_common import *
name = sys.argv[1]; ang = float(sys.argv[2]); sc = 0.5
im = load(name).rotate(ang, resample=Image.BILINEAR, fillcolor=255)
im = im.resize((round(im.width * sc), round(im.height * sc)), Image.LANCZOS).transpose(Image.FLIP_LEFT_RIGHT)
base = os.path.splitext(name)[0]
im.save(os.path.join(OUT, base + "_half.png"))
g = np.asarray(im)
comps = components(g > 140, 15, 80, 15, 80)
ports = [c[:4] for c in comps if c[4] / ((c[2] - c[0]) * (c[3] - c[1])) > 0.8 and 0.6 < (c[2]-c[0])/(c[3]-c[1]) < 1.8]
json.dump(ports, open(os.path.join(OUT, base + "_ports.json"), "w"))
rows = {}
for c in sorted(ports, key=lambda c: c[3]):
    for k in rows:
        if abs(k - c[3]) < 12: rows[k].append(c); break
    else: rows[c[3]] = [c]
for k in sorted(rows):
    r = rows[k]
    if len(r) >= 6:
        print(k, len(r), [(round((c[0]+c[2])/2), c[2]-c[0], c[3]-c[1]) for c in sorted(r)])
