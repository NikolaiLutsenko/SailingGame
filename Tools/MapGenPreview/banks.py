"""Draws the archipelagos of BankPreview.cs (--banks): python banks.py <file.json> ...  Two pictures each: the depths, and three ships' ways."""
import json, sys
from concurrent.futures import ProcessPoolExecutor
from pathlib import Path
import numpy as np
from PIL import Image, ImageDraw, ImageFont

# depth m -> colour: steps at the depths that let another class of ships through
BANDS = [(0, 2, (247, 226, 160), "0–2 м: лише шлюпки"), (2, 4.6, (186, 228, 188), "2–4,6 м: шлюпки й дрібні судна"),
         (4.6, 5.8, (110, 200, 196), "4,6–5,8 м: Pandora (4,1)"), (5.8, 8.1, (52, 152, 190), "5,8–8,1 м: Leopard (5,3)"),
         (8.1, 20, (32, 92, 158), "8,1–20 м: усі кораблі"), (20, 999, (16, 44, 92), "понад 20 м: відкрите море")]
WAYS = [(255, 236, 92), (255, 140, 40), (232, 40, 60)]
KINDS = {"Coral": "коралова банка", "Wooded": "лісиста, середня банка", "Volcanic": "вулканічна, глибокі береги"}


def font(size, bold=False):
    return ImageFont.truetype("C:/Windows/Fonts/" + ("segoeuib.ttf" if bold else "segoeui.ttf"), size)


def paint(h, cell):
    d = np.maximum(-h, 0)
    rgb = np.zeros(h.shape + (3,), np.float32)
    for lo, hi, c, _ in BANDS:
        m = (d >= lo) & (d < hi)
        t = ((d - lo) / (min(hi, 60) - lo))[..., None]
        rgb = np.where(m[..., None], np.array(c, np.float32) * (1.05 - 0.13 * np.clip(t, 0, 1)), rgb)
    gy, gx = np.gradient(h, cell)
    sea = np.clip(1 + 2.2 * (gy - gx), 0.9, 1.1)[..., None]
    rgb *= sea
    up = np.clip(h / 500, 0, 1)[..., None]
    ground = (1 - up) * np.array([142, 158, 98]) + up * np.array([128, 104, 78])
    ground = np.where(h[..., None] < 6, np.array([222, 204, 150]), ground)
    ground = ground * np.clip(1 + 0.9 * (gy - gx), 0.55, 1.35)[..., None]
    land = h > 0
    rgb = np.where(land[..., None], ground, rgb)
    shore = np.zeros_like(land)
    shore[1:] |= land[1:] != land[:-1]
    shore[:, 1:] |= land[:, 1:] != land[:, :-1]
    rgb[shore] = (52, 44, 36)
    return Image.fromarray(np.clip(rgb, 0, 255).astype(np.uint8)[::-1])


def label(g, xy, text, f, fill, anchor="mm"):
    g.text(xy, text, font=f, fill=fill, anchor=anchor, stroke_width=3, stroke_fill=(20, 26, 36))


def furnish(im, j, ways):
    g = ImageDraw.Draw(im)
    n, cell = j["res"], j["cell"]
    k = n / 3000
    f = font(int(34 * k)); b = font(int(40 * k), True); big = font(int(58 * k), True)
    if ways:
        for t, c in reversed(list(zip(j["tests"], WAYS))):
            if t["way"]:
                p = [(x, n - y) for x, y in t["way"]]
                w = int((9 + 6 * WAYS.index(c)) * k)
                g.line(p, fill=(20, 26, 36), width=w + int(5 * k), joint="curve")
                g.line(p, fill=c, width=w, joint="curve")
    for i in j["islands"]:
        if i["r"] * cell > 1300:
            label(g, (i["x"], n - i["y"]), i["name"], f, (250, 246, 232))
    for p in j["ports"]:
        r = (11 + 5 * p["size"]) * k
        x, y = p["x"], n - p["y"]
        g.ellipse((x - r, y - r, x + r, y + r), fill=(205, 40, 40), outline="white", width=int(4 * k))
        label(g, (x + r + 8 * k, y - 6 * k), p["name"], b, "white", "lm")
    rows = len(BANDS) + (len(j["tests"]) + 1 if ways else 0)
    w, line = int(900 * k), int(52 * k)
    x, y = int(30 * k), int(30 * k)
    g.rectangle((x, y, x + w, y + line * (rows + 2.6)), fill=(250, 247, 238), outline=(52, 44, 36), width=3)
    ink = (34, 32, 30)
    g.text((x + 24 * k, y + 14 * k), j["name"] or "Архіпелаг", font=big, fill=ink)
    g.text((x + 24 * k, y + 84 * k), f"сід {j['seed']}, {KINDS[j['kind']]}", font=f, fill=ink)
    y += int(line * 2.6)
    for *_, c, t in BANDS:
        g.rectangle((x + 24 * k, y + 5 * k, x + 104 * k, y + line - 5 * k), fill=c, outline=ink)
        g.text((x + 124 * k, y), t, font=f, fill=ink); y += line
    if ways:
        g.text((x + 24 * k, y), "Найкоротший шлях, та сама пара точок:", font=f, fill=ink); y += line
        for t, c in zip(j["tests"], WAYS):
            g.line((x + 24 * k, y + line / 2, x + 104 * k, y + line / 2), fill=c, width=int(14 * k))
            g.text((x + 124 * k, y), t["name"] + (f": {t['km']:.0f} км" if t["way"] else ": не пройде"), font=f, fill=ink); y += line
    s = 10000 / cell
    x, y = n - s - 60 * k, n - 70 * k
    g.rectangle((x - 20 * k, y - 60 * k, n - 30 * k, n - 30 * k), fill=(250, 247, 238), outline=ink)
    g.line((x, y, x + s, y), fill=ink, width=int(8 * k)); g.text((x + s / 2, y - 32 * k), "10 км", font=f, fill=ink, anchor="mm")
    a = j["wind"]
    cx, cy, r = n - 160 * k, 170 * k, 95 * k
    g.ellipse((cx - r * 1.3, cy - r * 1.3, cx + r * 1.3, cy + r * 1.3), fill=(250, 247, 238), outline=ink, width=3)
    tip = (cx - np.cos(a) * r * .8, cy + np.sin(a) * r * .8); tail = (cx + np.cos(a) * r * .8, cy - np.sin(a) * r * .8)
    g.line((*tail, *tip), fill=ink, width=int(9 * k))
    for q in (.5, -.5):
        g.line((*tip, tip[0] + np.cos(a + q) * r * .5, tip[1] - np.sin(a + q) * r * .5), fill=ink, width=int(9 * k))
    g.text((cx, cy + r * 1.55), "вітер", font=f, fill="white", anchor="mm", stroke_width=3, stroke_fill=(20, 26, 36))
    return im


def world(path, j):
    """A whole world of --plans, all at one scale: 5 px to a km."""
    a = np.fromfile(path.with_suffix(".raw"), np.uint8).reshape(j["res"], j["res"])[::-1]
    im = Image.fromarray(np.array([(16, 44, 92), (84, 176, 204), (150, 160, 96), (120, 112, 88), (232, 190, 110)], np.uint8)[a])
    g = ImageDraw.Draw(im)
    n = j["res"]
    flags = [(150, 150, 150), (214, 48, 49), (250, 200, 40), (240, 128, 30), (150, 70, 190), (40, 170, 80), (240, 240, 240)]
    for x, y, who, great in j.get("gates", []):
        r = 17 if great else 10
        g.polygon([(x, n - y - r), (x + r, n - y), (x, n - y + r), (x - r, n - y)], fill=flags[int(who)], outline="black", width=3)
    for x, y, who in j["ports"]:
        g.ellipse((x - 7, n - y - 7, x + 7, n - y + 7), fill=flags[int(who)], outline="black", width=2)
    for q in j["groups"]:
        label(g, (q["x"], n - q["y"] - 24), f"{q['name']} ({q['count']})", font(30, True), "white")
    text = f"{'зараз, ' if j['km'] == 0 else ''}{j['size'] / 1000:.0f} × {j['size'] / 1000:.0f} км: {j['islands']} островів, {len(j['ports'])} портів, {len(j['groups'])} архіпелагів"
    g.rectangle((0, 0, 60 + g.textlength(text, font=font(44, True)), 76), fill=(250, 247, 238))
    g.text((24, 8), text, font=font(44, True), fill=(34, 32, 30))
    s = 50000 / j["size"] * n
    g.rectangle((n - s - 60, n - 90, n - 20, n - 20), fill=(250, 247, 238))
    g.line((n - s - 40, n - 34, n - 40, n - 34), fill=(34, 32, 30), width=6)
    g.text((n - s / 2 - 40, n - 62), "50 км", font=font(30), fill=(34, 32, 30), anchor="mm")
    im.save(path.with_suffix(".png"))
    return path.stem


def draw(path):
    path = Path(path)
    j = json.loads(path.read_text(encoding="utf-8"))
    if j.get("plan"):
        return world(path, j)
    h = np.fromfile(path.with_suffix(".raw"), np.float32).reshape(j["res"], j["res"])
    im = paint(h, j["cell"])
    furnish(im.copy(), j, False).save(path.with_suffix(".png"))
    furnish(im, j, True).save(path.with_name(path.stem + "_ways.png"))
    third = j["res"] // 3 * 3 // 3
    small = h[: third * 3, : third * 3].reshape(third, 3, third, 3)
    low, land = small.max((1, 3)), small.mean((1, 3)) > 0
    sheet = Image.new("RGB", (third * 3 + 40, third + 90), (250, 247, 238))
    g = ImageDraw.Draw(sheet)
    for q, t in enumerate(j["tests"]):
        c = np.where(land[..., None], (120, 128, 84), np.where((low <= -t["need"])[..., None], np.where((low <= -20)[..., None], (16, 44, 92), (64, 150, 200)), (240, 206, 140)))
        x = q * (third + 20)
        sheet.paste(Image.fromarray(c.astype(np.uint8)[::-1]), (x, 90))
        g.text((x + 16, 14), f"{t['name']}: прохідно {j['open'][q]:.0%} води між островами", font=font(40, True), fill=(34, 32, 30))
    sheet.save(path.with_name(path.stem + "_ships.png"))
    sea = h < 0
    bank = sea & (h > -20)
    return f"{path.stem}: water < 20 m {bank.sum() / sea.sum():.0%}; of it " + ", ".join(f"{lo}-{hi}: {((-h >= lo) & (-h < hi) & bank).sum() / bank.sum():.0%}" for lo, hi, *_ in BANDS[:5])


if __name__ == "__main__":
    with ProcessPoolExecutor(3) as pool:
        for line in pool.map(draw, sys.argv[1:]):
            print(line)
