"""Gold leaf texture, procedural (Flux could not draw gilding: paint cracks, flat yellow or spikes).

    python Tools/Textures/make_gold_texture.py [--size 2048] [--seed 7]

Writes Art/Ships/Shared/textures/Gilt_GoldLeaf_baseColor.png / _normal.png, tileable (all noise is periodic: made in
the Fourier domain, leaves laid on a wrapping grid). What it has, as real gilding has:
- square leaves (~8 cm on a 0.6 m tile) in staggered rows, each a little different in tone and warmth;
- the overlaps at the leaf edges: a thin brighter ridge with a darker line next to it;
- fine crinkles of the thin foil (a creased noise), bright on one side;
- a darker brown patina in blotches, rubbed brighter on the high points, a few specks of red bole showing through.
MECHANICS.md -> M14.1 (gold is a metal: this is its albedo; metallic 1 is set by the material).
"""
import argparse, os
import numpy as np
from PIL import Image

ROOT = os.path.dirname(os.path.dirname(os.path.dirname(os.path.abspath(__file__))))
ap = argparse.ArgumentParser(); ap.add_argument("--size", type=int, default=2048); ap.add_argument("--seed", type=int, default=7)
a = ap.parse_args(); N = a.size; rng = np.random.default_rng(a.seed)


def field(scale, aniso=1.0):
    """Periodic gaussian noise, features ~N/scale px; aniso stretches along X. Normalised to 0..1."""
    w = rng.standard_normal((N, N))
    fy = np.fft.fftfreq(N)[:, None] * N; fx = np.fft.fftfreq(N)[None, :] * N
    r = np.sqrt((fx / aniso) ** 2 + fy ** 2)
    F = np.fft.fft2(w) * np.exp(-(r / scale) ** 2)
    f = np.real(np.fft.ifft2(F)); f -= f.min(); return f / f.max()


# ---- leaves: staggered rows of squares on a wrapping grid
cells = 8                                   # leaves per tile edge
L = N / cells
yy, xx = np.mgrid[0:N, 0:N].astype(np.float32)
row = np.floor(yy / L).astype(int)
shift = (rng.random(cells) * L)[row % cells]
xs = (xx + shift) % N
col = np.floor(xs / L).astype(int)
tone = rng.normal(1.0, 0.022, (cells, cells))[row % cells, col % cells]
warm = rng.normal(0.0, 0.012, (cells, cells))[row % cells, col % cells]
fx_ = (xs % L) / L; fy_ = (yy % L) / L
# overlap: each leaf laps over its neighbour on the left / top -> bright ridge, then a fine dark line
edge_d = np.minimum(fx_, fy_) * L          # px from the lapping edge
ridge = np.exp(-((edge_d - 2.5) / 1.5) ** 2)
line = np.exp(-((edge_d - 0.5) / 0.8) ** 2)

# ---- foil crinkles: creases of a mid-frequency noise, two directions
c1 = field(cells * 9, 1.6); c2 = field(cells * 14, 0.7)
crease = (1 - np.abs(2 * c1 - 1)) ** 14 * 0.6 + (1 - np.abs(2 * c2 - 1)) ** 18 * 0.4
fine = field(N / 6)
height = 0.55 * crease + 0.25 * ridge - 0.3 * line + 0.08 * fine

# ---- patina and wear
pat = field(5) * 0.8 + field(16) * 0.2       # big soft blotches
pat = np.clip((pat - 0.45) / 0.35, 0, 1)
rub = np.clip(crease * 1.4, 0, 1)            # high points rubbed bright
bole = (field(N / 10) > 0.93) & (field(12) > 0.6)

gold = np.array([0.86, 0.64, 0.27])          # sRGB-ish warm gold (albedo of a metal)
col_ = gold[None, None, :] * tone[..., None]
col_ = col_ + np.stack([warm, warm * 0.3, -warm], -1)
col_ = col_ * (1 + 0.22 * (height[..., None] - 0.1))           # crinkles catch the light
col_ = col_ * (1 - 0.09 * pat[..., None] * (1 - 0.5 * rub[..., None]))  # tarnish in the hollows of the blotches
col_ = col_ * (1 - 0.2 * line[..., None])
col_ = np.where(bole[..., None], np.array([0.45, 0.16, 0.1]), col_)
out = os.path.join(ROOT, "SailingGame/Assets/_Project/Art/Ships/Shared/textures")
os.makedirs(out, exist_ok=True)
Image.fromarray((np.clip(col_, 0, 1) * 255).astype(np.uint8)).save(os.path.join(out, "Gilt_GoldLeaf_baseColor.png"), optimize=True)

h = height
dx = (np.roll(h, -1, 1) - np.roll(h, 1, 1)) * 6; dy = (np.roll(h, -1, 0) - np.roll(h, 1, 0)) * 6
n = np.dstack([-dx, dy, np.ones_like(h)]); n /= np.linalg.norm(n, axis=2, keepdims=True)
Image.fromarray(((n + 1) * 127.5).clip(0, 255).astype(np.uint8)).save(os.path.join(out, "Gilt_GoldLeaf_normal.png"), optimize=True)
print("gold leaf", N, "->", out)
