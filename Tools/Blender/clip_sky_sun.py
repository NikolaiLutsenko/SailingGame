"""
Makes a copy of the sky HDRI without the sun's disc, for the skybox and the ambient light (the scene's Sun light is
the sun). Left in, the disc (up to ~75 000 bright) gives 2.5x the light of the whole sky; Unity smears it into the
ambient light, a second soft sun lighting everything from all sides: sails and hull look flat.

Run (no UI):
  blender -b --factory-startup -P Tools/Blender/clip_sky_sun.py -- [--max 12]

Pixels brighter than --max (luminance) are scaled down to it, colour kept. Writes <name>_NoSun.hdr next to the original.
"""
import os
import sys

import bpy
import numpy as np

ROOT = os.path.abspath(os.path.join(os.path.dirname(__file__), "..", ".."))
args = sys.argv[sys.argv.index("--") + 1:] if "--" in sys.argv else []
MAX = float(args[args.index("--max") + 1]) if "--max" in args else 12.0
SRC = os.path.join(ROOT, "SailingGame", "Assets", "_Project", "Art", "Sky", "Kloofendal48d_PartlyCloudy_PureSky_4k.hdr")
DST = SRC.replace(".hdr", "_NoSun.hdr")

img = bpy.data.images.load(SRC)
w, h = img.size
px = np.empty(w * h * 4, np.float32)
img.pixels.foreach_get(px)
px = px.reshape(-1, 4)
lum = px[:, :3] @ np.array([0.2126, 0.7152, 0.0722], np.float32)
scale = np.where(lum > MAX, MAX / np.maximum(lum, 1e-6), 1.0).astype(np.float32)
px[:, :3] *= scale[:, None]
print(f"[ClipSky] {int((lum > MAX).sum())} pixels clipped to {MAX} (max was {lum.max():.0f})", flush=True)

out = bpy.data.images.new("NoSun", w, h, alpha=False, float_buffer=True)
out.pixels.foreach_set(px.ravel())
out.filepath_raw = DST
out.file_format = 'HDR'
out.save()
print(f"[ClipSky] written {DST}", flush=True)
