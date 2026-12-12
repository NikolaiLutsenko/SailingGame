"""python overlay_plans.py <render_dir> [sheer_keel.png]: sheet 1 in red over side_ortho.png -> side_overlay.png.
Default sheer_keel_lowered.png: the sheet with its upper works lowered like the model (zmap.py, make_outlines.py)."""
import sys, os
import numpy as np
from PIL import Image
d = sys.argv[1]; HERE = os.path.dirname(os.path.abspath(__file__))
plan = np.asarray(Image.open(os.path.join(HERE, "..", "Plans", "Previews", (sys.argv[2] if len(sys.argv) > 2 else "sheer_keel_lowered.png"))).convert("L")).astype(float)
r = Image.open(os.path.join(d, "side_ortho.png")).convert("RGBA")
bg = Image.new("RGBA", r.size, (255, 255, 255, 255)); bg.alpha_composite(r)
a = np.asarray(bg.convert("RGB")).astype(float) * 0.75 + 255 * 0.25
h, w = min(a.shape[0], plan.shape[0]), min(a.shape[1], plan.shape[1])
ink = (plan[:h, :w] < 140)
a[:h, :w][ink] = [230, 0, 0]
Image.fromarray(a.astype(np.uint8)).save(os.path.join(d, "side_overlay.png"))
