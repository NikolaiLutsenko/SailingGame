"""Tone variants of a ship texture set: another ship gets the same quality, but its own colours and its own layout.

    python Tools/Textures/tone_variant.py Tools/Textures/victory_variants.json

Spec: {"src_dir", "out_dir", "variants": {dst_stem: {"src": stem, ...ops}}}, dirs under SailingGame/Assets/_Project/Art/Ships.
Ops, applied in this order to baseColor (geometry ones to the normal map as well, so relief stays with its colour):
- "mirror": true        flip left-right (normal: X flipped)
- "roll": [fx, fy]      shift by a fraction of the size (wraps: still tiles)
- "colorize": [r,g,b]   repaint: brightness kept, colour set (0..1, the mean comes out at this colour)
- "saturation": s       1 = as is
- "mult": [r,g,b]       multiply
- "gamma": g            >1 darker mid-tones
MECHANICS.md -> M14.2.
"""
import json, os, sys
import numpy as np
from PIL import Image

ROOT = os.path.dirname(os.path.dirname(os.path.dirname(os.path.abspath(__file__))))
ART = os.path.join(ROOT, "SailingGame", "Assets", "_Project", "Art", "Ships")
S = json.load(open(sys.argv[1], encoding="utf-8"))
src_dir = os.path.join(ART, S["src_dir"]); out_dir = os.path.join(ART, S["out_dir"]); os.makedirs(out_dir, exist_ok=True)


def geo(a, e, normal=False):
    if e.get("mirror"):
        a = a[:, ::-1].copy()
        if normal: a[..., 0] = 255 - a[..., 0]
    if e.get("roll"):
        fx, fy = e["roll"]; a = np.roll(a, (int(fy * a.shape[0]), int(fx * a.shape[1])), axis=(0, 1))
    return a


for dst, e in S["variants"].items():
    c = np.asarray(Image.open(os.path.join(src_dir, e["src"] + "_baseColor.png")).convert("RGB"))
    n = np.asarray(Image.open(os.path.join(src_dir, e["src"] + "_normal.png")).convert("RGB"))
    c = geo(c, e).astype(np.float32) / 255.0; n = geo(n, e, normal=True)
    lum = (c * np.array([0.2126, 0.7152, 0.0722])).sum(-1, keepdims=True)
    if "colorize" in e:
        c = lum / max(float(lum.mean()), 1e-3) * np.array(e["colorize"], np.float32)
        lum = (c * np.array([0.2126, 0.7152, 0.0722])).sum(-1, keepdims=True)
    if "saturation" in e: c = lum + (c - lum) * e["saturation"]
    if "mult" in e: c = c * np.array(e["mult"], np.float32)
    if "gamma" in e: c = np.clip(c, 0, 1) ** e["gamma"]
    Image.fromarray((np.clip(c, 0, 1) * 255).astype(np.uint8)).save(os.path.join(out_dir, dst + "_baseColor.png"), optimize=True)
    Image.fromarray(n).save(os.path.join(out_dir, dst + "_normal.png"), optimize=True)
    print(dst, "<-", e["src"], "mean", (c.reshape(-1, 3).mean(0) * 255).round().tolist())
