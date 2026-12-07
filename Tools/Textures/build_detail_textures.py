"""
Builds the ship detail texture arrays from CC0 PBR sets (Poly Haven, https://polyhaven.com, CC0).

  python Tools/Textures/build_detail_textures.py

Downloads each set once (2K jpg: colour, OpenGL normal, ARM = AO/rough/metal) into ArtSource/PolyHaven/<asset>/
(outside Assets, not imported by Unity), then packs every set into one slice of two strips the Unity importer
turns into a Texture2DArray (ShipSurfaceBuilder sets them up):

  DetailPack.png   R = brightness relative to the set's average (128 = average, 255 = 2x) — modulates the ship's own
                   colour, so the detail is colour-free and fits any paint; G = roughness; B = ambient occlusion;
                   A = height (displacement stretched to 0..255): the shader bumps the surface with it (screen-space
                   derivatives, no tangents needed)

Slice order is the DETAIL_SLICES table in ShipSurfaceBuilder.cs: keep them in step.
"""
import json
import os
import urllib.request

from PIL import Image, ImageStat

ROOT = os.path.abspath(os.path.join(os.path.dirname(__file__), "..", ".."))
CACHE = os.path.join(ROOT, "ArtSource", "PolyHaven")
OUT = os.path.join(ROOT, "SailingGame", "Assets", "_Project", "Art", "Textures", "Detail")
SIZE = 1024
UA = {"User-Agent": "SailingGameTools/1.0"}

# (Poly Haven asset, what it is for, rotate 90 degrees so the planks / grain run along U)
SETS = [
    ("black_painted_planks", "painted hull planking", True),
    ("old_wood_floor", "deck planking", False),
    ("rough_wood", "spars and plain wood (grain, no seams)", False),
    ("rusty_painted_metal", "iron: guns, fittings", False),
    ("metal_plate_02", "copper sheathing plates", False),
    ("rough_linen", "sail canvas", False),
    ("hessian_380", "rope, hammocks, gaskets", False),
]


def fetch(asset):
    folder = os.path.join(CACHE, asset)
    os.makedirs(folder, exist_ok=True)
    files = json.load(urllib.request.urlopen(urllib.request.Request(f"https://api.polyhaven.com/files/{asset}", headers=UA)))
    paths = {}
    for key in ("Diffuse", "Displacement", "arm"):
        url = files[key]["2k"]["jpg"]["url"]
        path = os.path.join(folder, os.path.basename(url))
        if not os.path.exists(path):
            print(f"  download {url}", flush=True)
            with urllib.request.urlopen(urllib.request.Request(url, headers=UA)) as r, open(path, "wb") as f:
                f.write(r.read())
        paths[key] = path
    return paths


def main():
    os.makedirs(OUT, exist_ok=True)
    n = len(SETS)
    pack = Image.new("RGBA", (SIZE * n, SIZE))
    for i, (asset, use, rotate) in enumerate(SETS):
        print(f"[{i}] {asset}: {use}", flush=True)
        p = fetch(asset)
        load = lambda path, mode: Image.open(path).convert(mode).resize((SIZE, SIZE), Image.LANCZOS)
        diff, disp, arm = load(p["Diffuse"], "RGB"), load(p["Displacement"], "L"), load(p["arm"], "RGB")
        if rotate:
            diff, disp, arm = (im.transpose(Image.ROTATE_90) for im in (diff, disp, arm))
        lo, hi = disp.getextrema()
        height = disp.point(lambda v: round((v - lo) * 255 / max(hi - lo, 1)))
        lum = diff.convert("L")
        mean = max(ImageStat.Stat(lum).mean[0], 1.0)
        rel = lum.point(lambda v: max(0, min(255, round(v / mean * 128))))
        ao, rough, _metal = arm.split()
        pack.paste(Image.merge("RGBA", (rel, rough, ao, height)), (i * SIZE, 0))
    pack.save(os.path.join(OUT, "DetailPack.png"))
    print(f"written {OUT} ({n} slices of {SIZE})", flush=True)


if __name__ == "__main__":
    main()
