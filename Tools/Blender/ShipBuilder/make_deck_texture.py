"""Deck planking texture (base colour + normal), one tile = 4 x 4 m, planks along U (along the ship).
Pale scrubbed oak, dark pitch seams, staggered butts with treenail pairs, grain, per-plank tone; relief:
sunk seams, slightly cupped planks, raised grain. Usage: blender -b --factory-startup -P make_deck_texture.py -- <out_dir>"""
import bpy, sys, os
import numpy as np
out = sys.argv[sys.argv.index("--") + 1]
N = 2048; TILE = 4.0; PPM = N / TILE
PLANKS = 18                                  # 0.222 m wide
rng = np.random.default_rng(7)
v, u = np.mgrid[0:N, 0:N].astype(np.float32)  # v = across (rows), u = along

def fbm(shape_u, shape_v, octaves, seed):
    """Tileable value noise, stretched: (cells along, cells across)."""
    r = np.random.default_rng(seed); acc = np.zeros((N, N), np.float32); amp = 1.0; tot = 0
    for o in range(octaves):
        cu, cv = shape_u * 2 ** o, shape_v * 2 ** o
        g = r.random((cv, cu)).astype(np.float32)
        x = u / N * cu; y = v / N * cv
        x0 = np.floor(x).astype(int); y0 = np.floor(y).astype(int); fx = x - x0; fy = y - y0
        fx = fx * fx * (3 - 2 * fx); fy = fy * fy * (3 - 2 * fy)
        a = g[y0 % cv, x0 % cu]; b = g[y0 % cv, (x0 + 1) % cu]; c = g[(y0 + 1) % cv, x0 % cu]; d = g[(y0 + 1) % cv, (x0 + 1) % cu]
        acc += amp * ((a * (1 - fx) + b * fx) * (1 - fy) + (c * (1 - fx) + d * fx) * fy)
        tot += amp; amp *= 0.5
    return acc / tot

pw = N / PLANKS
plank = np.floor(v / pw).astype(int)
across = (v - plank * pw) / pw                      # 0..1 across the plank
# butts: each plank has one butt per tile, staggered in a 4-step pattern
butt_u = ((plank * 5) % 8) / 8.0 * N + rng.integers(-40, 40, PLANKS)[plank % PLANKS]
du = (u - butt_u) % N
seg = (du < N / 2).astype(int)                      # two pieces per plank row (different tone)
piece = plank * 2 + seg

tone = rng.normal(0, 1, PLANKS * 2)[piece]
grain = fbm(3, 90, 4, 1)                            # long streaks along the plank
grain2 = fbm(10, 250, 3, 2)
blotch = fbm(6, 6, 4, 3)
rings = np.sin((v + 18 * fbm(4, 30, 3, 4) * pw) / pw * 9 + rng.random(PLANKS * 2)[piece] * 20) * 0.5 + 0.5

base = np.array([0.86, 0.72, 0.55], np.float32)     # scrubbed oak (sRGB)
col = base[None, None, :] * (1 + 0.07 * tone[..., None])
col *= (0.93 + 0.1 * grain[..., None]) * (0.96 + 0.05 * grain2[..., None])
col *= (0.985 + 0.02 * rings[..., None])
col *= (0.95 + 0.06 * blotch[..., None])
col[..., 2] *= 0.95

# weathering: some planks greyed by sun and salt, large dirty patches, scuffed bands across, tar drops
grey = np.clip(rng.normal(0, 1, PLANKS * 2)[piece] * 0.5 + 0.1, 0, 1) * 0.55
lum = col.mean(-1, keepdims=True)
col = col * (1 - grey[..., None]) + (lum * np.array([0.98, 0.97, 0.95]) * 0.95) * grey[..., None]
dirt = np.clip((fbm(5, 5, 5, 11) - 0.45) * 2.2, 0, 1)
col *= (1 - 0.22 * dirt[..., None]); col[..., 2] *= (1 - 0.06 * dirt)
scuff = np.clip((fbm(40, 4, 3, 12) - 0.55) * 3, 0, 1) * np.clip((fbm(6, 6, 3, 13) - 0.4) * 3, 0, 1)
col *= (1 + 0.08 * scuff[..., None])                     # worn lighter where feet and gun trucks go
streak = fbm(1, 160, 3, 14)                              # darker grain lines
col *= (0.9 + 0.13 * streak[..., None])
tar = np.zeros((N, N), np.float32)
for _ in range(35):
    cx, cy, r = rng.random() * N, rng.random() * N, rng.uniform(3, 11)
    d = np.sqrt(np.minimum(np.abs(u - cx), N - np.abs(u - cx)) ** 2 + np.minimum(np.abs(v - cy), N - np.abs(v - cy)) ** 2)
    tar = np.maximum(tar, np.clip(1 - (d - r) / 2.5, 0, 1) * rng.uniform(0.4, 0.9))
col = col * (1 - tar[..., None]) + np.array([0.12, 0.09, 0.06]) * tar[..., None]

# seams: pitch between planks (along) and at the butts (across)
seam_w = 1.3
d_side = np.minimum(across, 1 - across) * pw         # px to the plank edge
d_butt = np.minimum(du, N - du)
d_butt = np.minimum(d_butt, np.abs(du - N / 2))      # second butt half a tile on
seam = np.clip(1 - (np.minimum(d_side, d_butt) - seam_w) / 1.5, 0, 1)
pitch = np.array([0.36, 0.24, 0.14], np.float32)
col = col * (1 - seam[..., None] * 0.85) + pitch * seam[..., None] * 0.85
# soft dirt in the seams
near = np.clip(1 - (np.minimum(d_side, d_butt) - seam_w) / 9, 0, 1)
col *= (1 - 0.16 * near[..., None])
end_grain = np.clip(1 - (d_butt - seam_w) / 40, 0, 1)    # plank ends soak up dirt
col *= (1 - 0.12 * end_grain[..., None])

# treenails: a pair across each plank, at every beam (0.66 m) and both sides of each butt
nail = np.zeros((N, N), np.float32)
beam_px = PPM * 0.6667
def add_nails(uc_px):
    for k in (0.3, 0.7):
        cy = (plank + k) * pw
        d2 = (np.minimum(np.abs(u - uc_px), N - np.abs(u - uc_px))) ** 2 + (v - cy) ** 2
        nail[:] = np.maximum(nail, np.clip(1 - (np.sqrt(d2) - 3.2) / 1.5, 0, 1))
uc = (np.floor(u / beam_px) + 0.5) * beam_px
add_nails(uc)
add_nails((butt_u + 10) % N); add_nails((butt_u - 10) % N)
col = col * (1 - nail[..., None] * 0.45) + np.array([0.45, 0.32, 0.2]) * nail[..., None] * 0.45

# height -> normal (seams sunk 1, planks cupped, grain raised)
h = -1.0 * seam - 0.25 * near + 0.15 * tar - 0.04 * scuff + 0.06 * (1 - (2 * across - 1) ** 2) + 0.05 * grain2 + 0.03 * grain - 0.3 * nail
hx = (np.roll(h, -1, 1) - np.roll(h, 1, 1)) * 0.5
hy = (np.roll(h, -1, 0) - np.roll(h, 1, 0)) * 0.5
strength = 3.0
nx = -hx * strength; ny = hy * strength; nz = np.ones_like(h)
ln = np.sqrt(nx * nx + ny * ny + nz * nz)
nrm = np.stack([nx / ln, ny / ln, nz / ln], -1) * 0.5 + 0.5

def save(arr, name, srgb):
    img = bpy.data.images.new(name, N, N, alpha=False, float_buffer=False)
    img.colorspace_settings.name = "sRGB" if srgb else "Non-Color"
    rgba = np.concatenate([arr, np.ones((N, N, 1), np.float32)], -1)
    img.pixels.foreach_set(rgba[::-1].astype(np.float32).ravel())   # Blender rows go bottom-up
    img.filepath_raw = os.path.join(out, name + ".png"); img.file_format = "PNG"; img.save()
    print("[deck]", img.filepath_raw)
save(np.clip(col, 0, 1).astype(np.float32), "VictoryDeck_baseColor", True)
save(nrm.astype(np.float32), "VictoryDeck_normal", False)
