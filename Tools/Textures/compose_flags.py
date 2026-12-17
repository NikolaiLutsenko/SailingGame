"""Nation flags from simple cloth layouts + the coats of arms of generate_arms.py, and a review sheet per nation.

    python Tools/Textures/compose_flags.py Tools/Textures/arms.json [--only Solvera] [--arms v1] [--sheet out_dir]

Each nation's "flags" in the spec: {key: {"field": [...layers], "arms": {"cx", "cy", "h"} | null}}. Layers (in flag
units, x along the fly 0..1, y down 0..1): stripes / vstripes (colours + weights), cross, saltire, canton (its own
layers), stars (ring), border. The flag is 4:3 (the ensign's hoist is 3/4 of its fly, M18.1), 3072 x 2304, with a
real cloth over it (cloth(): the Flux wool tile from cloth_flags.py --tile, seams, heading, applique arms, wear;
the game's cloth shader adds the light and folds).
Out: <out_dir>/<Nation>/Flag_<key>_<arms>.png; with --export also each nation's chosen flag and arms ("chosen") into the
game: <export.ensigns>/<game_nation>/Ensign_<game_nation>_01.png (MECHANICS.md -> M18.1) and <export.arms>/<game_nation>/.
"""
import json, os, math, argparse
import numpy as np
from PIL import Image, ImageDraw, ImageFont, ImageFilter

ROOT = os.path.dirname(os.path.dirname(os.path.dirname(os.path.abspath(__file__))))
ap = argparse.ArgumentParser()
ap.add_argument("spec"); ap.add_argument("--only", default=""); ap.add_argument("--arms", default="", help="arms variant; default: the nation's chosen one, else v1")
ap.add_argument("--sheet", default="")
ap.add_argument("--export", action="store_true", help="put the chosen flag and arms of each nation into the game")
a = ap.parse_args()
S = json.load(open(a.spec, encoding="utf-8"))
OUT = os.path.join(ROOT, S["out_dir"])
W, H = 3072, 2304


def col(c): return tuple(int(c[i:i + 2], 16) for i in (1, 3, 5))


def star(d, cx, cy, r, fill):
    pts = [(cx + (r if k % 2 == 0 else r * 0.382) * math.sin(k * math.pi / 5),
            cy - (r if k % 2 == 0 else r * 0.382) * math.cos(k * math.pi / 5)) for k in range(10)]
    d.polygon(pts, fill=fill)


def band(d, p0, p1, wd, fill):
    (x0, y0), (x1, y1) = p0, p1
    L = math.hypot(x1 - x0, y1 - y0); nx, ny = -(y1 - y0) / L * wd / 2, (x1 - x0) / L * wd / 2
    d.polygon([(x0 + nx, y0 + ny), (x1 + nx, y1 + ny), (x1 - nx, y1 - ny), (x0 - nx, y0 - ny)], fill=fill)


def draw(img, layers, box):
    x0, y0, x1, y1 = box; w, h = x1 - x0, y1 - y0
    d = ImageDraw.Draw(img)
    for L in layers:
        t = L["type"]
        if t in ("stripes", "vstripes"):
            ws = L.get("weights", [1] * len(L["colors"])); s = sum(ws); acc = 0
            for c, wt in zip(L["colors"], ws):
                a0, a1 = acc / s, (acc + wt) / s; acc += wt
                if t == "stripes": d.rectangle([x0, y0 + a0 * h, x1, y0 + a1 * h], fill=col(c))
                else: d.rectangle([x0 + a0 * w, y0, x0 + a1 * w, y1], fill=col(c))
        elif t == "cross":
            wd = L["width"] * h; cx = x0 + L.get("cx", 0.5) * w
            d.rectangle([cx - wd / 2, y0, cx + wd / 2, y1], fill=col(L["color"]))
            d.rectangle([x0, y0 + h / 2 - wd / 2, x1, y0 + h / 2 + wd / 2], fill=col(L["color"]))
        elif t == "saltire":
            wd = L["width"] * h
            band(d, (x0, y0), (x1, y1), wd, col(L["color"])); band(d, (x0, y1), (x1, y0), wd, col(L["color"]))
        elif t == "border":
            wd = L["width"] * h
            for r in ([x0, y0, x1, y0 + wd], [x0, y1 - wd, x1, y1], [x0, y0, x0 + wd, y1], [x1 - wd, y0, x1, y1]):
                d.rectangle(r, fill=col(L["color"]))
        elif t == "canton":
            cb = (x0, y0, x0 + L["w"] * w, y0 + L["h"] * h)
            d.rectangle(cb, fill=col(L.get("bg", "#ffffff"))); draw(img, L["layers"], cb); d = ImageDraw.Draw(img)
        elif t == "persaltire":                                   # [top and bottom, hoist and fly]
            cx, cy = x0 + w / 2, y0 + h / 2
            d.polygon([(x0, y0), (x1, y0), (cx, cy)], fill=col(L["colors"][0])); d.polygon([(x0, y1), (x1, y1), (cx, cy)], fill=col(L["colors"][0]))
            d.polygon([(x0, y0), (x0, y1), (cx, cy)], fill=col(L["colors"][1])); d.polygon([(x1, y0), (x1, y1), (cx, cy)], fill=col(L["colors"][1]))
        elif t == "disc":
            cx, cy, r = x0 + L.get("cx", 0.5) * w, y0 + L.get("cy", 0.5) * h, L["r"] * h
            d.ellipse([cx - r, cy - r, cx + r, cy + r], fill=col(L["color"]))
        elif t == "stars":
            cx, cy = x0 + w / 2, y0 + h / 2; R = L["ring"] * min(w, h); n = L["n"]
            for k in range(n):
                ang = 2 * math.pi * k / n
                star(d, cx + R * math.sin(ang), cy - R * math.cos(ang), L["size"] * min(w, h), col(L["color"]))


def _box(a, r, axis):
    a = np.moveaxis(a, axis, 0)
    p = np.concatenate([np.repeat(a[:1], r + 1, 0), a, np.repeat(a[-1:], r, 0)])
    cs = np.cumsum(p, 0, dtype=np.float64)
    return np.moveaxis(((cs[2 * r + 1:] - cs[:-2 * r - 1]) / (2 * r + 1)).astype(np.float32), 0, axis)


def blur(a, r):
    """~Gaussian of radius r: three box passes each way."""
    a = a.astype(np.float32); b = max(1, int(round(r * 0.8)))
    for _ in range(3): a = _box(_box(a, b, 0), b, 1)
    return a


_wool = None
def wool_detail():
    """High-pass of the Flux wool tile (cloth_flags.py --tile), mirror-tiled over the flag: ~0 mean, ~1 std."""
    global _wool
    if _wool is not None: return _wool
    p = os.path.join(ROOT, "Tools", "Textures", "flag_wool.png")
    if not os.path.exists(p): _wool = np.zeros((H, W), np.float32); return _wool
    t = np.asarray(Image.open(p).convert("L").resize((2560, 2560), Image.LANCZOS)).astype(np.float32)
    d = t / np.maximum(blur(t, 30), 1) - 1
    big = np.block([[d, d[:, ::-1]], [d[::-1], d[::-1, ::-1]]])
    big = np.tile(big, (H // big.shape[0] + 1, W // big.shape[1] + 1))[:H, :W]
    _wool = (big / (big.std() + 1e-6)).astype(np.float32)
    return _wool


def cloth(field, img, amask, seed=7, wear=1.0):
    """Real cloth over the flat design: wool weave, sewn breadths and colour seams, the hoist's canvas heading,
    the arms as an applique with a stitched edge, sun-fading to the fly, stains. wear: how worn (a flag's "wear" in the
    spec, 1 by default): scales the stains, mottle, grime, fading and the breadths' differing dye."""
    rng = np.random.default_rng(seed)
    c = np.asarray(img).astype(np.float32) / 255
    f = np.asarray(field).astype(np.float32) / 255
    y = np.arange(H)[:, None] / H; x = np.arange(W)[None, :] / W
    shade = np.ones((H, W), np.float32)
    # dyed wool, not paint (#205, the user: "still perfect, white, clean"): the whites a cream, every colour deeper and
    # duller, and each breadth of bunting dyed a little differently from the next
    lum0 = c.mean(2, keepdims=True)
    c = lum0 + (c - lum0) * 0.78
    c = np.power(c, 1.18) * 0.9
    c = np.minimum(c, 0.84) * np.array([1.0, 0.955, 0.86])[None, None, :] ** (lum0 * 1.6)
    nb = 9
    bi = np.minimum((y * nb).astype(int), nb - 1)
    shade *= (1 + rng.normal(0, 0.045 * wear, nb))[bi]
    # weave: the wool's own threads and slubs, coarse enough to read at a fighting distance
    shade *= 1 + 0.13 * wool_detail()
    # seams where two colours of bunting are sewn together: a dark fold line and a light lip beside it
    edge = np.abs(np.diff(f, axis=0, prepend=f[:1])).sum(2) + np.abs(np.diff(f, axis=1, prepend=f[:, :1])).sum(2)
    seam = np.clip(blur((edge > 0.15).astype(np.float32), 5) * 3, 0, 1)
    lip = np.clip(blur(np.roll((edge > 0.15).astype(np.float32), 9, axis=0), 4) * 3, 0, 1)
    shade *= 1 - 0.32 * seam + 0.08 * lip * (1 - seam)
    # the field sewn from breadths of bunting: a seam every 1/9 of the hoist across the fly, puckered along it
    by = (y * nb) % 1
    dseam = np.minimum(by, 1 - by) * H / nb
    pucker = 1 + 0.5 * np.sin(x * W * 2 * math.pi / 90 + bi * 1.7)
    shade *= 1 - 0.2 * np.exp(-(dseam / (6.0 * pucker)) ** 2)
    # stitches along every seam: a dotted row
    stitch = (np.sin(x * W * 2 * math.pi / 18) > 0.5).astype(np.float32)
    shade *= 1 - 0.08 * stitch * np.exp(-(((by - 0.035) % 1 * H / nb) / 2.0) ** 2)
    # the arms: an applique, its edge turned under and stitched — dark outline outside, light ridge inside
    if amask is not None:
        a = amask.astype(np.float32)
        out = np.clip(blur(a, 4) - a, 0, 1); inn = np.clip(a - blur(a, 3), 0, 1)
        shade *= 1 - 0.9 * out + 0.25 * inn
        c = c * (1 - 0.12 * a[..., None]) + c.mean(2, keepdims=True) * 0.12 * a[..., None]   # thread, duller than paint
    # wear: sun and salt fade the cloth, most at the fly; the whites go yellowish; stains and a mottle
    lum = c.mean(2, keepdims=True)
    fade = ((0.15 + 0.25 * x ** 1.5) * wear)[..., None]
    c = c * (1 - fade) + (lum * 0.85 + 0.15) * fade
    c *= np.array([1.0, 0.975, 0.92])[None, None, :] ** (lum * 1.5)
    mott = blur(rng.normal(0, 1, (H, W)).astype(np.float32), 60); mott /= mott.std() + 1e-6
    shade *= 1 + 0.08 * wear * mott
    mott2 = blur(rng.normal(0, 1, (H, W)).astype(np.float32), 14); mott2 /= mott2.std() + 1e-6
    shade *= 1 + 0.035 * wear * mott2
    for _ in range(12):
        cx, cy, r = rng.random(), rng.random(), 0.02 + 0.08 * rng.random()
        shade *= 1 - 0.1 * wear * np.exp(-(((x - cx) * W / H) ** 2 + (y - cy) ** 2) / (r * r))
    # grime: the lower edge and the hoist darker (spray, tar and smoke from the stern), the fly frayed
    shade *= 1 - wear * (0.12 * np.clip((y - 0.75) / 0.25, 0, 1) ** 1.5 + 0.08 * np.clip(1 - x / 0.2, 0, 1))
    # the fly's hem worn darker; the hoist: a strip of undyed canvas (the heading) with its toggle eyelets
    fray = np.clip((x - 0.97) / 0.03, 0, 1) * (0.6 + 0.4 * np.abs(np.sin(y * H * 2 * math.pi / 37)))
    shade *= 1 - 0.3 * fray
    head = x < 0.028
    canvas = np.array([0.66, 0.62, 0.52]) * (1 + 0.1 * wool_detail())[..., None]
    c = np.where(head[..., None], canvas, c)
    hx = np.abs(x - 0.028) * W
    shade *= 1 - 0.3 * np.exp(-(hx / 3) ** 2)
    for ey in (0.06, 0.5, 0.94):
        d2 = ((x - 0.014) * W) ** 2 + ((y - ey) * H) ** 2
        shade *= 1 - 0.75 * np.exp(-d2 / (12 ** 2)) + 0.2 * np.exp(-d2 / (20 ** 2))
    c = np.clip(c * shade[..., None], 0, 1)
    return Image.fromarray((c * 255).astype(np.uint8))


def compose(nation, key, spec, arms):
    img = Image.new("RGB", (W, H), (255, 255, 255))
    draw(img, spec["field"], (0, 0, W, H))
    field = img.copy(); amask = None
    if spec.get("arms") and arms:
        p = os.path.join(OUT, nation, f"Arms_{arms}.png")
        if os.path.exists(p):
            ar = Image.open(p).convert("RGBA"); bb = ar.getchannel("A").getbbox(); ar = ar.crop(bb)
            s = spec["arms"]["h"] * H / ar.height; ar = ar.resize((round(ar.width * s), round(ar.height * s)), Image.LANCZOS)
            base = img.convert("RGBA")
            at = (round(spec["arms"]["cx"] * W - ar.width / 2), round(spec["arms"]["cy"] * H - ar.height / 2))
            base.alpha_composite(ar, at)
            img = base.convert("RGB")
            m = Image.new("L", (W, H), 0); m.paste(ar.getchannel("A"), at)
            amask = np.asarray(m).astype(np.float32) / 255
    return cloth(field, img, amask, wear=spec.get("wear", 1.0))


LIKE = {"Spain": "Іспанія", "Britain": "Британія", "USA": "США", "Netherlands": "Нідерланди",
        "Russian Empire": "Російська імперія", "France": "Франція"}
only = [n for n in a.only.split(",") if n]
try: font = ImageFont.truetype("arial.ttf", 34); small = ImageFont.truetype("arial.ttf", 26)
except OSError: font = small = ImageFont.load_default()
for nation, n in S["nations"].items():
    if only and nation not in only: continue
    flags = {}
    ak = a.arms or n.get("chosen", {}).get("arms") or "v1"
    for key, spec in n.get("flags", {}).items():
        f = compose(nation, key, spec, ak)
        f.save(os.path.join(OUT, nation, f"Flag_{key}_{ak if spec.get('arms') else 'plain'}.png")); flags[key] = f
    ch = n.get("chosen", {})
    if a.export and ch.get("flag") and n.get("game_nation"):
        gn = n["game_nation"]
        ed = os.path.join(ROOT, S["export"]["ensigns"], gn); os.makedirs(ed, exist_ok=True)
        flags[ch["flag"]].save(os.path.join(ed, f"Ensign_{gn}_01.png"))
        hd = os.path.join(ROOT, S["export"]["arms"], gn); os.makedirs(hd, exist_ok=True)
        Image.open(os.path.join(OUT, nation, f"Arms_{ak}.png")).save(os.path.join(hd, f"Arms_{gn}.png"))
        print(nation, "->", gn)
    if not a.sheet: continue
    # sheet: the arms variants on a dark cloth, then the flags
    arms = [(k, os.path.join(OUT, nation, f"Arms_{k}.png")) for k in n["arms"]]
    cw, fw = 600, 600; fh = fw * 3 // 4; pad = 30
    rows = (len(flags) + 2) // 3
    sheet = Image.new("RGB", (pad + 3 * (cw + pad), 90 + cw + 70 + rows * (fh + 70)), (34, 42, 52))
    dr = ImageDraw.Draw(sheet)
    dr.text((pad, 24), f"{n['ua']}  (за мотивами: {LIKE.get(n['like'], n['like'])})", fill=(235, 225, 200), font=font)
    for i, (k, p) in enumerate(arms):
        x = pad + i * (cw + pad)
        if os.path.exists(p):
            ar = Image.open(p).convert("RGBA").resize((cw, cw), Image.LANCZOS)
            tile = Image.new("RGBA", (cw, cw), (58, 70, 84, 255)); tile.alpha_composite(ar); sheet.paste(tile.convert("RGB"), (x, 80))
        dr.text((x, 80 + cw + 10), f"Герб {k}", fill=(220, 220, 220), font=small)
    y = 80 + cw + 60
    for i, (k, f) in enumerate(flags.items()):
        x = pad + (i % 3) * (fw + pad); y = 80 + cw + 60 + (i // 3) * (fh + 70)
        sheet.paste(f.resize((fw, fh), Image.LANCZOS), (x, y))
        dr.text((x, y + fh + 10), f"Прапор {k}" + (f" (з гербом {ak})" if n["flags"][k].get("arms") else ""), fill=(220, 220, 220), font=small)
    os.makedirs(a.sheet, exist_ok=True)
    sheet.save(os.path.join(a.sheet, f"{nation}.png"))
    print(nation, "sheet")
