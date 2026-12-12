"""Repaint the bought frigate «Олександр» (AleksandrFrigate) to paint scheme A (paint_schemes.json):
pale lemon ochre sides, black wales and lower side (unchanged Plank_02), green upper strake instead of red,
red port linings / port lids (rest of Plank_03 kept red).

The hull colours are separate tiled plank textures, one per material (Sketchfab glTF split by material):
  Plank_02 black (lower side, wales, inside of bulwarks), Plank_03 red (upper strake + port linings and lids),
  Plank_04 ochre (sides between the ports), Plank_05 white (bottom).
Plank_03 is an atlas: the outside upper strake (and stern rail) uses only the band v = 0.3155 .. 0.3355
(452 triangles, none straddle its edges); the port linings / lids use other UVs. So only that band turns green.

Colours: the hex is the wanted final albedo; ShipSurface.shader applies lerp(lum, c, _Saturation) * _Brightness
(ShipSurfaceBuilder specs: Plank_04 0.85 / 0.9, Plank_03 0.7 / 0.72), so the texture colour is pre-compensated.
Grain and plank lines come from the original texture's relative luminance; a little low-frequency mottling and
vertical streaks add weathering (matte period paint, not plastic). Originals: orig/ next to this script.

Run: python repaint.py   (always from the originals, so it can be rerun)
"""
import os, shutil
import numpy as np
from PIL import Image

TEX = "E:/SailingGame/SailingGame/Assets/_Project/Art/Ships/AleksandrFrigate/textures/"
HERE = os.path.dirname(os.path.abspath(__file__))
ORIG = os.path.join(HERE, "orig")

def srgb2lin(c): c = np.asarray(c, float); return np.where(c <= 0.04045, c / 12.92, ((c + 0.055) / 1.055) ** 2.4)
def lin2srgb(c): c = np.clip(c, 0, 1); return np.where(c <= 0.0031308, c * 12.92, 1.055 * c ** (1 / 2.4) - 0.055)
LUM = np.array([0.2126, 0.7152, 0.0722])

def tex_colour(hexcol, sat, bright):
    """Linear texture colour that the shader's saturation/brightness turns into the wanted hex."""
    T = srgb2lin([int(hexcol[i:i + 2], 16) / 255 for i in (1, 3, 5)])
    L = T @ LUM
    t = (T / bright - (1 - sat) * L / bright) / sat
    return np.clip(t, 0.002, 1)

def noise(h, w, scale, seed):
    """Smooth value noise in -1..1 (bilinear upscale of a small random grid, tiles seamlessly)."""
    rng = np.random.default_rng(seed)
    gh, gw = max(2, h // scale), max(2, w // scale)
    g = rng.uniform(-1, 1, (gh, gw)).astype(np.float32)
    g = np.pad(g, ((0, 1), (0, 1)), mode="wrap")
    im = Image.fromarray(g, mode="F").resize((w + w // gw, h + h // gh), Image.BICUBIC)
    return np.asarray(im)[:h, :w]

def paint(src, hexcol, sat, bright, detail=1.0, seed=1):
    """Paint colour x original relative luminance (grain, seams) x weathering."""
    a = srgb2lin(src / 255.0)
    lum = a @ LUM
    rel = lum / max(np.median(lum), 1e-4)
    rel = 1 + (rel - 1) * detail
    h, w = lum.shape
    weather = 1 + 0.06 * noise(h, w, 256, seed) + 0.03 * noise(h, w, 48, seed + 1)
    # rain streaks: thin vertical bands, darker, stretched along v
    streak = noise(h // 64 + 2, w, 6, seed + 2)
    streak = np.asarray(Image.fromarray(streak.astype(np.float32), mode="F").resize((w, h), Image.BICUBIC))
    weather *= 1 - 0.035 * np.clip(streak, 0, 1)
    col = tex_colour(hexcol, sat, bright)
    out = col[None, None, :] * (rel * weather)[..., None]
    # slight fading toward a greyer, lighter tone where the paint is thin (bright grain)
    fade = np.clip((rel - 1.05) * 0.6, 0, 0.12)[..., None]
    out = out * (1 - fade) + (out @ LUM)[..., None] * 1.1 * fade
    return lin2srgb(out) * 255.0

def backup(name):
    os.makedirs(ORIG, exist_ok=True)
    dst = os.path.join(ORIG, name)
    if not os.path.exists(dst): shutil.copy2(TEX + name, dst)
    return np.asarray(Image.open(dst).convert("RGB")).astype(np.float32)

def save(name, arr):
    Image.fromarray(np.clip(arr + 0.5, 0, 255).astype(np.uint8), "RGB").save(TEX + name, optimize=False)
    print("written", name)

# Sides: pale lemon ochre
n = "M_Ship01B_Plank_04_baseColor.png"
src = backup(n)
save(n, paint(src, "#D2B562", 0.85, 0.9, detail=0.8, seed=11))

# Upper strake: green, only in its UV band; rest (port linings, lids) stays the original red
n = "M_Ship01B_Plank_03_baseColor.png"
src = backup(n)
H = src.shape[0]
v0, v1 = 0.3155 * H, 0.3355 * H
rows = np.arange(H)[:, None]
feather = 3.0
mask = np.clip(np.minimum(rows - v0, v1 - rows) / feather + 0.5, 0, 1)[..., None]
green = paint(src, "#3F6B4E", 0.7, 0.72, detail=1.0, seed=21)
save(n, src * (1 - mask) + green * mask)
