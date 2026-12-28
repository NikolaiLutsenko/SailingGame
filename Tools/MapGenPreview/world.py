"""The career's world made by the game (#362): checks it anew and draws it.
MapGenPreview --world400 <folder> <seeds>, then python world.py <folder> <seed>... (needs scipy)"""
import json, os, sys
import numpy as np
from scipy import ndimage as nd
from PIL import ImageDraw, ImageFont, Image
import straits
from seabed import N, M, G, GREAT, MIDDLE, pool, relief

WHO = ["місцева громада", "Імперія 1", "Імперія 2", "Міста Нового Світу", "Вільні гавані", "Торгова компанія"]
FLAG = [(150, 105, 70), (222, 40, 45), (165, 80, 225), (45, 200, 85), (245, 245, 245), (255, 205, 40)]
NEED = {3: GREAT, 2: MIDDLE - 0.1, 1: 2.4}
HOW = {"Fort": "форт", "Forts": "2 форти", "Ship": "корабель", "TwoShips": "2 кораблі", "ShipAndForts": "форт+кор.", "Fleet": "армада"}
PAINT = {"Fort": (120, 255, 120), "Forts": (120, 255, 120), "Ship": (255, 235, 90), "TwoShips": (255, 235, 90), "ShipAndForts": (255, 235, 90), "Fleet": (255, 90, 90)}


def load(folder, seed):
    raw = np.fromfile(os.path.join(folder, f"world{seed}.raw"), np.uint8)
    n = N * N
    h = raw[:4 * n].view(np.float32).reshape(N, N).astype(float)
    plat, zone, mark = (raw[(4 + k) * n:(5 + k) * n].reshape(N, N) for k in range(3))
    return h, plat, zone, mark, raw[7 * n:].reshape(M, M).astype(int), json.load(open(os.path.join(folder, f"world{seed}.json"), encoding="utf-8"))


def check(h, zone, waters, w):
    """Counted anew from the floor alone, not taken from the generator's word."""
    out, g = {}, pool(h)
    free = g < -GREAT
    bank, _ = nd.label(~free, np.ones((3, 3)))
    small = np.bincount(bank.ravel()) * G * G < 5
    core = (zone[::2, ::2] == 2) & free & (bank == 0)
    out["lost %"] = round(100 * float(np.mean(waters[core] <= 1)), 2)
    # wherever the inner sea meets the ocean there must be a strait
    big, low = nd.maximum_filter(waters, 3), nd.minimum_filter(np.where(waters > 0, waters, 9999), 3)
    line = np.ones((M, M), bool)
    for s in w["straits"]:
        for t in s["gates"]:
            for q in np.linspace(0, 1, 400):
                line[tuple(np.clip(np.round(np.array(t["a"]) + (np.array(t["b"]) - t["a"]) * q).astype(int), 0, M - 1))] = False
    out["missed bounds"] = int(((waters > 0) & (low == 1) & (big == 2) & (nd.distance_transform_edt(line) * G > 5)).sum())
    # the widest way of 10 m of water from the city to the map's edge through the New World's strait alone: every other
    # strait of the inner sea is shut
    line, own = [], []
    for s in w["straits"]:
        if not s["door"]:
            for t in s["gates"]:
                q = np.linspace(0, 1, 60)[:, None]
                line.append(np.array(t["a"]) * (1 - q) + np.array(t["b"]) * q); own += [s["gateway"]] * 60
    line, own = np.concatenate(line), np.array(own)
    f = g < -10
    bound = np.argwhere((big != low) & (waters > 0) & (low <= 2))
    for y, x in bound:
        if not own[np.hypot(line[:, 0] - y, line[:, 1] - x).argmin()]:
            f[max(0, y - 1):y + 2, max(0, x - 1):x + 2] = False
    room, out["passage km"] = nd.distance_transform_edt(f) * G * 2 - G, 0.0
    y, x = (int(v) for v in w["city"])
    for v in np.arange(0.5, 8.1, 0.5):
        lab, _ = nd.label(room >= v, np.ones((3, 3)))
        rim = set(np.unique(np.concatenate([lab[0], lab[-1], lab[:, 0], lab[:, -1]]))) - {0}
        if not rim & set(np.unique(lab[max(0, y - 6):y + 7, max(0, x - 6):x + 7])):
            break
        out["passage km"] = float(v)
    landfar = nd.distance_transform_edt(h[::2, ::2] <= 0) * G
    out["no blockade"] = sum(straits.blockade(g, q, NEED[q["role"]], landfar, reach=48 if q["place"] in ("City", "Mine", "Delta") else 32) is None for q in w["ports"] if q["role"] > 1)
    room, wide = nd.distance_transform_edt(free) * G, []
    for q in (q for q in w["ports"] if q["place"] in ("City", "Mine")):
        best = 0.0
        for v in np.arange(0.5, 8.1, 0.5):
            part, _ = nd.label(room > v / 2, np.ones((3, 3)))
            heart = np.bincount(part[(waters == 2) & (part > 0)], minlength=2).argmax()
            if not heart or not (part[max(0, q["i"] - 8):q["i"] + 9, max(0, q["j"] - 8):q["j"] + 9] == heart).any():
                break
            best = float(v)
        wide.append(best)
    out["city/mine km"] = wide
    return out


def draw(folder, seed):
    h, plat, zone, mark, waters, w = load(folder, seed)
    found = check(h, zone, waters, w)
    img = Image.new("RGB", (N + 380, N), (250, 247, 236))
    img.paste(relief(h, mark, waters))
    g = ImageDraw.Draw(img)
    font, bold = ImageFont.truetype("segoeui.ttf", 22), ImageFont.truetype("segoeuib.ttf", 34)
    ink = (20, 20, 20)
    px = lambda e: (float(2 * e[1] + 1), float(2 * e[0] + 1))
    for k in w["passage"][::3]:
        x, y = px(divmod(k, M))
        g.ellipse((x - 1.5, y - 1.5, x + 1.5, y + 1.5), fill=(255, 255, 255))
    for s in w["straits"]:
        x, y = px(s["at"])
        for t in s["gates"]:
            g.line((*px(t["a"]), *px(t["b"])), fill=PAINT[s["guard"]], width=5)
        if s["gateway"]:
            g.ellipse((x - 34, y - 34, x + 34, y + 34), outline=(255, 255, 255), width=4)
        if s["door"]:
            for k in range(0, 360, 30):
                g.arc((x - 34, y - 34, x + 34, y + 34), k, k + 16, fill=(255, 255, 255), width=4)
        for e in s["forts"]:
            a, b = px(e)
            g.rectangle((a - 8, b - 8, a + 8, b + 8), fill=FLAG[s["owner"]], outline=(0, 0, 0), width=2)
        if s["hidden"]:
            g.ellipse((x - 11, y - 11, x + 11, y + 11), fill=(70, 80, 110), outline=FLAG[s["owner"]], width=3)
            g.text((x, y - 1), "?", font=font, fill=(255, 255, 255), anchor="mm")
        elif not s["forts"]:
            g.polygon([(x - 13, y - 4), (x + 13, y - 4), (x + 7, y + 7), (x - 7, y + 7)], fill=FLAG[s["owner"]], outline=(0, 0, 0), width=2)
        if s["rank"]:
            g.text((x + 14, y - 14), str(s["rank"]), font=font, fill=(255, 255, 255), stroke_width=3, stroke_fill=(0, 0, 0))
    for q in w["ports"]:
        (x, y), k = px((q["i"], q["j"])), 5 + 2 * q["role"]
        if q["place"] in ("City", "Mine"):
            g.regular_polygon((x, y, 19), 5, fill=FLAG[q["owner"]], outline=(0, 0, 0))
            g.text((x, y + 32), {"City": "місто", "Mine": "шахта"}[q["place"]], font=font, fill=(255, 255, 255), anchor="mm", stroke_width=3, stroke_fill=(0, 0, 0))
        else:
            g.ellipse((x - k, y - k, x + k, y + k), fill=FLAG[q["owner"]], outline=(0, 0, 0), width=2)
    for text, on in (("СТАРТ", plat == w["start"]), ("ВНУТРІШНЄ МОРЕ", None)):
        if on is None:
            d = nd.distance_transform_edt((waters == 2) & (plat[::2, ::2] == 0))
            y, x = 2 * np.array(np.unravel_index(d.argmax(), d.shape))
        else:
            y, x = np.argwhere(on).mean(0)
        g.text((x, y), text, font=bold, fill=(255, 240, 150), anchor="mm", stroke_width=4, stroke_fill=(10, 20, 50))
    X = N + 16
    g.text((X, 10), f"сід {seed}, 400 × 400 км", font=font, fill=ink)
    y = 60
    for k in (1, 2, 3, 4, 5, 0):
        mine = [q for q in w["ports"] if q["owner"] == k]
        forts = sum(len(s["forts"]) for s in w["straits"] if s["owner"] == k)
        g.ellipse((X, y + 5, X + 22, y + 27), fill=FLAG[k], outline=(0, 0, 0), width=2)
        g.text((X + 34, y), f"{WHO[k]}: {len(mine)}" + (f", фортів {forts}" if forts else ""), font=font, fill=ink); y += 36
    y += 14
    for kind, text in (("port", "порт: більший — глибший"), ("fort", "форт"), ("ship", "протока без фортів"), ("?", "невідомий прохід"), ("ring", "головний прохід Міст"), ("door", "друге місце блокади"), ("way", "шлях від міста в океан")):
        c = (X + 11, y + 16)
        if kind == "port": g.ellipse((c[0] - 10, c[1] - 10, c[0] + 10, c[1] + 10), fill=(210, 210, 210), outline=(0, 0, 0), width=2)
        if kind == "fort": g.rectangle((c[0] - 8, c[1] - 8, c[0] + 8, c[1] + 8), fill=(210, 210, 210), outline=(0, 0, 0), width=2)
        if kind == "ship": g.polygon([(c[0] - 13, c[1] - 4), (c[0] + 13, c[1] - 4), (c[0] + 7, c[1] + 7), (c[0] - 7, c[1] + 7)], fill=(210, 210, 210), outline=(0, 0, 0), width=2)
        if kind == "?": g.ellipse((c[0] - 11, c[1] - 11, c[0] + 11, c[1] + 11), fill=(70, 80, 110)); g.text((c[0], c[1] - 1), "?", font=font, fill=(255, 255, 255), anchor="mm")
        if kind == "ring": g.ellipse((c[0] - 13, c[1] - 13, c[0] + 13, c[1] + 13), outline=(110, 110, 110), width=3)
        if kind == "door":
            for k in range(0, 360, 60): g.arc((c[0] - 13, c[1] - 13, c[0] + 13, c[1] + 13), k, k + 34, fill=(110, 110, 110), width=3)
        if kind == "way":
            for k in range(-12, 13, 6): g.ellipse((c[0] + k - 2, c[1] - 2, c[0] + k + 2, c[1] + 2), fill=(110, 110, 110))
        g.text((X + 34, y), text, font=font, fill=ink); y += 34
    y += 14
    for text, c in (("0–2 м: риф, мілина", (240, 222, 160)), ("2–4,6 м: малі", (166, 220, 196)), ("4,6–8 м: середні", (104, 186, 204)), ("8–30 м: усі", (56, 132, 184)), ("глибоке море", (14, 36, 84))):
        g.rectangle((X, y + 5, X + 24, y + 27), fill=c, outline=(60, 60, 60)); g.text((X + 34, y), text, font=font, fill=ink); y += 34
    y += 14
    g.line((X, y + 14, X + 200, y + 14), fill=ink, width=4); g.text((X + 210, y), "50 км", font=font, fill=ink); y += 46
    c, v = np.array([N - 75, 75]), np.array(w["wind"]) * 42
    g.ellipse((N - 130, 20, N - 20, 130), fill=(250, 247, 236), outline=ink)
    g.line((*(c + v), *(c - v)), fill=ink, width=4); g.ellipse((*(c + v - 7), *(c + v + 7)), fill=ink)
    g.text((X, y), "Протоки у внутрішнє море:\nчерга, км, чим тримати", font=font, fill=ink); y += 66
    for s in sorted((s for s in w["straits"] if s["rank"]), key=lambda s: s["rank"]):
        g.ellipse((X, y + 8, X + 16, y + 24), fill=FLAG[s["owner"]], outline=(0, 0, 0))
        g.text((X + 26, y), f"{s['rank']}. {s['wide']:.1f} {HOW[s['guard']]}, шляхів {s['share']:.0%}", font=font, fill=ink); y += 30
    img.save(os.path.join(folder, f"world{seed}.png"))
    own = [[sum(q["owner"] == k and q["place"] == p for q in w["ports"]) for p in ("StartPlateau", "SecondPlateau", "Ring", "InnerPlateau", "LoneIsland")] for k in (1, 2, 3, 4, 5)]
    deep = [sum(s["owner"] == k and s["rank"] > 0 and s["best"] >= 0.8 and s["wide"] > 2 for s in w["straits"]) for k in (1, 2, 3)]
    gate = next((s for s in w["straits"] if s["gateway"]), None)
    great = [sum(q["owner"] == k and q["role"] == 3 for q in w["ports"]) for k in (1, 2, 3, 4, 5)]
    forts = [sum(len(s["forts"]) for s in w["straits"] if s["owner"] == k) for k in (1, 2, 3)]
    print(f"{seed}: doors " + ", ".join(f"{s['wide']:.1f} km {s['guard']} by {len(s['gates'])}" for s in w["straits"] if s["door"]) + f"; {found} ports start/second/ring/inner/lone " + " ".join(f"{n}{o}" for n, o in zip(("E1", "E2", "NW", "FH", "CO"), own)) + f" great {great} forts {forts} deep straits {deep} hidden {sum(s['hidden'] for s in w['straits'])} of {len(w['straits'])} gateway " + (f"{gate['wide']:.1f} km {gate['guard']} rank {gate['rank']}" if gate else "NONE"))


if __name__ == "__main__":
    for s in map(int, sys.argv[2:]):
        draw(sys.argv[1], s)
