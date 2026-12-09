"""A contact sheet of the pennant designs as the game lays them out (taper, swallow tail, the emblem squeezed onto the
hoist), grouped by nation.

    python Tools/Textures/pennant_sheet.py Tools/Textures/pennants.json out.png [--nations Spain,France]
"""
import json, os, argparse
import numpy as np
from PIL import Image, ImageDraw, ImageFont

ROOT = os.path.dirname(os.path.dirname(os.path.dirname(os.path.abspath(__file__))))
ap = argparse.ArgumentParser()
ap.add_argument("spec"); ap.add_argument("out"); ap.add_argument("--nations", default="")
a = ap.parse_args()
S = json.load(open(a.spec, encoding="utf-8"))
OUT = os.path.join(ROOT, S["out_dir"])
nations = [n for n in a.nations.split(",") if n]

# ShipPennants / Pennant.shader defaults: 16 m long, 1 m at the hoist, 40% at the tip, 22% fork, emblem 27% -> 1.3 widths
W, H, L, TIP, FORK, DH, HS = 1600, 110, 16.0, 0.4, 0.22, 0.27, 1.3
h = HS / L
xs = (np.arange(W) + 0.5) / W
u = np.where(xs < h, xs / h * DH, DH + (xs - h) / (1 - h) * (1 - DH))
half = (1 + (TIP - 1) * xs) * 0.5
into = np.clip((xs - (1 - FORK)) / FORK, 0, 1)
off = 0.5 - (np.arange(H) + 0.5) / H                       # +0.5 at the top
OFF, HALF = np.meshgrid(off, half, indexing="ij")
V = 0.5 + OFF / (2 * HALF)
keep = (np.abs(OFF) <= HALF) & (np.abs(V - 0.5) >= into[None, :] * 0.5)

try: font = ImageFont.truetype("arial.ttf", 22)
except OSError: font = ImageFont.load_default()
items = [(k, e) for k, e in S["designs"].items() if not nations or e.get("nation", "Other") in nations]
sheet = Image.new("RGB", (W + 60, len(items) * (H + 46) + 20), (40, 52, 64))
dr = ImageDraw.Draw(sheet)
for i, (key, e) in enumerate(items):
    path = os.path.join(OUT, e.get("nation", "Other"), f"Pennant_{key}.png")
    if not os.path.exists(path): continue
    tex = np.asarray(Image.open(path).convert("RGB"))
    th, tw = tex.shape[:2]
    ty = np.clip(((1 - V) * (th - 1)).astype(int), 0, th - 1)
    tx = np.broadcast_to(np.clip((u * (tw - 1)).astype(int), 0, tw - 1), ty.shape)
    rgba = np.zeros((H, W, 4), np.uint8)
    rgba[..., :3] = tex[ty, tx]; rgba[..., 3] = keep * 255
    y0 = 10 + i * (H + 46)
    dr.text((30, y0), f"{key}  —  {e['name']}", fill=(235, 235, 235), font=font)
    im = Image.fromarray(rgba, "RGBA"); sheet.paste(im, (30, y0 + 30), im)
sheet.save(a.out)
print(a.out, len(items), "designs")
