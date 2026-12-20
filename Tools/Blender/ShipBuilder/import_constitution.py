"""USS Constitution (#284): a found model -> the node layout VictoryRigBuilder reads.

blender -b --factory-startup -P import_constitution.py -- <source.glb> <our HMSVictory.gltf> <out dir>
The source.glb is made of the found one by prepare_constitution.py (0.84 of its size, cut by materials, every piece numbered).

The steps are ship_import.py's; here are this model's own numbers, in the SOURCE frame (metres, bow -Y, keel at z 0).
"""
import sys, os
import numpy as np
import bpy
sys.path.insert(0, os.path.dirname(os.path.abspath(__file__)))
from mathutils import Vector
from mathutils.bvhtree import BVHTree
from ship_import import Part, Ship, rope, verts_of

SRC, OURS, OUT = sys.argv[sys.argv.index("--") + 1:][:3]
MATS = {n: n for n in ("SideBlack", "SideWhite", "SideSheathing", "SparBlack", "SparWhite", "SparWood", "SparWoodDark", "RopeBlack", "FittingsBlack",
                       "FittingsGrey", "FittingsWhite", "FittingsWood", "FittingsWoodDark", "FittingsYellow", "InsideRed", "Carving", "Deck", "FittingsGun")}
MATS.update({"hartford_workingwood2": "SideBottom", "Glass": "SternGlass", "Wood_Floor2_extractedTex4541": "FittingsBoat", "decking_extractedTex6790": "FittingsBoatDeck",
             "wd11Va_extractedTex8946": "FittingsBoatRail", "[Wood_Cherry_Original]1_extractedTex8233": "FittingsBoatCherry"})
YARDS, LADDERS = 1910, 1930


def painted_planks(name, rgb, aged, seam, w=2048, h=1024):
    """The model's paints are one flat colour each, and the white side shone like plastic: old paint on strakes instead. 12 x 4 m:
    strakes .25 m, butts every 6 m, each plank of its own shade, the paint worn to grey, runs of dirt from the seams. rgb, aged: sRGB."""
    n = 16
    rnd = np.random.default_rng(284)

    def noise(cx, cy):          # smooth, and whole over the edges of the picture
        g = rnd.random((cy, cx))
        x, y = np.arange(w) * cx / w, np.arange(h) * cy / h
        i, j = x.astype(int), y.astype(int)
        u, v = (x - i), (y - j)
        u, v = (u * u * (3 - 2 * u))[None], (v * v * (3 - 2 * v))[:, None]
        a, b = g[j][:, i] * (1 - u) + g[j][:, (i + 1) % cx] * u, g[(j + 1) % cy][:, i] * (1 - u) + g[(j + 1) % cy][:, (i + 1) % cx] * u
        return a * (1 - v) + b * v
    row, depth = np.divmod(np.arange(h), h // n)
    depth = depth / (h // n)          # 0 at a strake's lower edge, 1 at the upper
    start = rnd.random(n) * .5
    along = (np.arange(w)[None] / w + start[row][:, None]) % 1
    plank = (along * 2).astype(int)
    shade = rnd.normal(0, 1, (n, 2))[row[:, None], plank]
    grain = noise(48, 512) * .6 + noise(128, 1024) * .4
    blot = noise(10, 6) * .5 + noise(31, 17) * .3 + noise(90, 50) * .2
    runs = noise(420, 3) * noise(90, 5)
    wear = np.clip((blot - .5) * 2.2 + (grain - .5) * .9 + .28 + runs * .5 * (.4 + .6 * depth[:, None]), 0, 1)[..., None]
    c = np.array(rgb) * (1 - wear) + np.array(aged) * wear
    c = c * (1 + .035 * shade + .07 * (grain - .5))[..., None]
    edge = np.minimum(depth, 1 - depth)[:, None] * 250          # mm from the seam
    butt = np.abs((along * 2 + .5) % 1 - .5) * 6000
    line = np.maximum(np.exp(-(edge / 5) ** 2), np.exp(-(butt / 5) ** 2)) * (.75 + .5 * (noise(60, 32) - .5))
    soft = np.exp(-(edge / 28) ** 2) * .25 * seam
    c = c * (1 - np.clip(line * seam + soft, 0, .9))[..., None]
    for im in [x.image for x in s.mat(name).node_tree.nodes if x.type == "TEX_IMAGE"]:
        new = bpy.data.images.new(name + "_planks", w, h)
        new.pixels.foreach_set(np.concatenate([np.clip(c, 0, 1), np.ones((h, w, 1))], 2).astype(np.float32).ravel())
        new.filepath_raw, new.file_format = bpy.path.abspath(im.filepath), "PNG"
        new.save()
        im.reload()


def strakes():
    """The planks follow the sheer: the picture's rows run along the lower edge of the white band."""
    band = [p for p in s.parts if p.src == 210 and p.b.y - p.a.y > 40]      # (with the carved work in the model: one mesh, one white)
    assert len(band) == 2
    for p in band:
        p.mat = s.mat("SideWhite")
        p.faces = [list(f) for f in p.faces]
    white = [v for p in band for v in verts_of(p)]
    low = {}
    for v in white:
        k = round(v.y)
        low[k] = min(low.get(k, 99), v.z)
    sheer = np.polyfit(list(low), list(low.values()), 2)
    print("[sheer] the band's lower edge", {y: round(float(np.polyval(sheer, y)), 2) for y in (min(low), 10, max(low))}, "off by", round(max(abs(np.polyval(sheer, y) - z) for y, z in low.items()), 2))
    for p in s.parts:
        if p.mat in (s.mat("SideWhite"), s.mat("SideBlack")):
            p.faces = [[(v, Vector((v.y / 12, (v.z - float(np.polyval(sheer, v.y))) / 4))) for v, _ in f] for f in p.faces]
LONG, SHORT = {17}, set(range(1, 11)) | set(range(22, 56)) | set(range(115, 134))      # the gun deck's barrels; the spar deck's guns and their carriages
s = Ship(SRC, OURS, OUT, "USSConstitution", "UC_", cx=22.37, oy=12.5, wl=7.0, mat_names=MATS,
         sails={103, 150, *range(159, 166), *range(176, 188)}, shrouds=set(), nets=set(), guns=LONG | SHORT, standing={193}, running=set(),
         spars={YARDS, 188, 189, 190, 191, 192, 202, 203, 204, 205})
for p in s.parts:
    if p.src == 191 and p.n == 44 and p.b.x - p.a.x > 3:
        p.src = YARDS
    elif p.src == 193 and p.n >= 200:
        p.src = LADDERS                 # shrouds with their ratlines, real ropes
    elif p.src == 193:                  # the other ropes are ribbons: round ones instead
        vs = verts_of(p)
        a = max(vs, key=lambda v: (v - p.c).length)
        b = max(vs, key=lambda v: (v - a).length)
        if (a - b).length > .5:
            p.faces, p.n = [f for _, f in rope(a, b, .035, p.mat)], 8


def bottom():
    """The bottom is sheets of long thin triangles with slits at the edges: an even skin over their outline instead, and a ledge on top,
    because the black side begins narrower than the bottom ends (from above one saw the sea through the slit)."""
    old = [p for p in s.parts if p.src in (152, 153, 156, 157, 158)]
    vs, fs = [], []
    for p in old:
        for f in p.faces:
            fs.append(range(len(vs), len(vs) + len(f)))
            vs += [v for v, _ in f]
        s.parts.remove(p)
    tree = BVHTree.FromPolygons(vs, fs)

    def half(y, z):
        h = [tree.ray_cast(Vector((s.cx + d * 20, y, z)), Vector((-d, 0, 0)))[0] for d in (1, -1)]
        h = [abs(q.x - s.cx) for q in h if q]
        return sum(h) / len(h) if h else None
    rows, ny = [], 37
    for z in (.04, .35, .9, 1.5, 2.1, 2.7, 3.3, 3.9, 4.5, 5.1, 5.7, 6.3, 7.06):
        ys = [y / 20 for y in range(-340, 860) if half(y / 20, z) is not None]
        row = []
        for i in range(ny):
            y = ys[0] + (ys[-1] + .35 - ys[0]) * i / (ny - 1)      # (into the sternpost)
            row.append((y, max(.17, half(min(max(y, ys[0] + .05), ys[-1] - .05), z) or .17) if 0 < i < ny - 1 else .17, z))
        rows.append(row)

    def part(mat, src, faces):
        p = Part()
        p.faces, p.mat, p.src, p.n, p.done = faces, s.mat(mat), src, len(faces), False
        q = verts_of(p)
        p.a, p.b = (Vector([m(v[i] for v in q) for i in range(3)]) for m in (min, max))
        p.c = (p.a + p.b) / 2
        s.parts.append(p)
    skin = {"SideBottom": [], "SideSheathing": []}
    for r, (lo, hi) in enumerate(zip(rows, rows[1:])):
        for i in range(ny - 1):
            for d in (1, -1):
                q = [(Vector((s.cx + d * h, y, z)), Vector((y / 5, z / 5))) for y, h, z in (lo[i], lo[i + 1], hi[i + 1], hi[i])]
                skin["SideSheathing" if r == len(rows) - 2 else "SideBottom"].append(q if d > 0 else q[::-1])
    part("SideBottom", 152, skin["SideBottom"])
    part("SideSheathing", 153, skin["SideSheathing"])
    top = rows[-1]
    part("SideBlack", 151, [[(Vector((s.cx + d * h, y, z - .01)), Vector((y / 5, d * h / 5))) for (y, h, z), d in ((a, -1), (a, 1), (b, 1), (b, -1))] for a, b in zip(top, top[1:])])


painted_planks("SideWhite", (.70, .665, .575), (.50, .455, .37), .62)
painted_planks("SideBlack", (.125, .122, .122), (.20, .185, .165), .5)
for n in ("SparWhite", "FittingsWhite"):
    painted_planks(n, (.70, .665, .575), (.50, .455, .37), 0, 512, 256)
bottom()
strakes()
for p in s.parts:          # the keel is long thin strips: not cut as the bottom is
    if p.src == 154:
        p.mat = s.mat("SideSheathing")
s.deck()


def guns_of(srcs, n):
    """The places of a deck, as if all its guns were to port (the model lacks three of the starboard ones)."""
    r = []
    for p in s.parts:
        if p.src in srcs and p.n == n:
            x = p.b.x if p.c.x > s.cx else 2 * s.cx - p.a.x
            y, z = p.c.y, p.c.z
            if not any(abs(y - q[0]) < .8 for q in r):
                r.append((y, x, z, 0))
    return r


# 24-pounders below, 32-pounder carronades above (our Victory's short light gun stands for them)
s.guns([("Upper", 1.218, .19, guns_of(LONG, 102), lambda y: None), ("Quarter", .84, .17, guns_of(SHORT, 158), lambda y: "deck")])

new = {w + "Mizzen_Royal": w + "Mizzen_Topgallant" for w in ("Yard_", "Sail_")}      # (our Victory has no mizzen royal: her topgallant's canvas)
for a, b in new.items():
    s.ours[a] = s.ours[b]
s.masts({"Fore": dict(y=(-8.3, -7.5), lower=(189, 28, -8.3, -7.5, 15, 20), top=(21.8, 25.9), cross=(36.0, 39.05), pole=192),
         "Main": dict(y=(17.9, 18.8), lower=(189, 28, 17.9, 18.8, 15, 20), top=(22.1, 26.6), cross=(37.1, 41.0), pole=192),
         "Mizzen": dict(y=(31.4, 32.1), lower=(189, 28, 31.4, 32.1, 14, 19), top=(19.9, 24.5), cross=(33.7, 36.7), pole=192)},
        [("Yard_Fore_Course", (YARDS,), 19, 20), ("Yard_Fore_Topsail", (YARDS,), 26.5, 27.2), ("Yard_Fore_Topgallant", (YARDS,), 38.8, 39.4),
         ("Yard_Fore_Royal", (YARDS,), 44.5, 45.2), ("Yard_Main_Course", (YARDS,), 20.01, 20.5), ("Yard_Main_Topsail", (YARDS,), 28.3, 29.2),
         ("Yard_Main_Topgallant", (YARDS,), 40.5, 41.2), ("Yard_Main_Royal", (YARDS,), 51, 52), ("Yard_Mizzen_Crossjack", (YARDS,), 17, 18),
         ("Yard_Mizzen_Topsail", (YARDS,), 25, 25.6), ("Yard_Mizzen_Topgallant", (YARDS,), 36.2, 36.8), ("Yard_Mizzen_Royal", (YARDS,), 42.3, 43)],
        boom_srcs=set(), deck_y=15)
for a in new:
    del s.ours[a]
s.spanker({191}, s.part({191}, 28, 42, 43, 12, 14), s.part({191}, 28, 38, 40, 22, 24), (12.5, 13.3), (22, 24))
s.unknot(LADDERS, 9100)
s.shrouds(deck_top=18, tubes={9100})
s.bowsprit([s.part({190}, 28, -19, -17, 12, 14)], [s.part({191}, 16, -32, -30, 17, 18.5), s.part({191}, 22, -40, -38, 20, 21.5)],
           s.part({YARDS}, 44, -24, -22, 14, 15), heel_y=-15.3)
s.tops(rim_n=116)
s.stays(bow_y=-15, rail_z=13)
s.running(quarter=(4.2, 42.0, 12.6))
s.fore_and_aft([("ForeStaysail", 161, "Fore", False), ("Jib", 159, "Fore", False), ("FlyingJib", 162, "Fore", False),
                ("MainTopmastStaysail", 164, "Main", True), ("MainTopgallantStaysail", 163, "Main", True)], cloth=True)
for p in s.parts:          # the rudder is a part of the sheets around it
    if p.src == 100 and p.n == 46 and p.a.y > 40 and p.b.z < 9:
        p.src = 1000


def on_stay(name, a, b, t0, t1, clew):
    """The model's jibs hang beside their stays and its staysails on none: the corners go to the stays themselves (source frame)."""
    a, b = Vector((0, *a)), Vector((0, *b))
    c = [q + Vector((0, s.off.y, s.off.z)) for q in (a.lerp(b, t0), a.lerp(b, t1), Vector((0, *clew)))]
    next(x for x in s.rig["sails"] if x["name"] == name)["p"] = [round(x, 4) for v in c for x in v]


on_stay("FlyingJib", (-46.6, 23.2), (-8.9, 52.3), .04, .8, (-24.5, 25.5))
on_stay("Jib", (-41.1, 21.3), (-8.9, 48.6), .04, .85, (-19.5, 21.8))
on_stay("ForeStaysail", (-31.4, 15.8), (-8.9, 38.8), .04, .85, (-14.5, 16.0))
on_stay("MainTopgallantStaysail", (-8.5, 26.9), (17.1, 49.1), .1, .87, (14.0, 32.0))
on_stay("MainTopmastStaysail", (-8.0, 17.5), (17.2, 37.0), .1, .9, (14.8, 20.0))
s.rudder({1000}, irons=set(), head_z=8.1)
posts = s.wheel(28.9, lambda p: False)
s.drop_air(16)
s.lining(along=[(-13, 39, 7.8, 9.8)], across=[(3.4, 39.3, 8.6, 10.0)],
         under=[(2.6, -13, -8, 8.3), (4.4, -8, 0, 8.1), (5.2, 0, 26, 7.9), (4.2, 26, 34, 7.9), (3.2, 34, 39, 8.2)])
s.hull({95, 96, 97, 98, 99, 100, 102, 151, 152, 153, 154, 155, 156, 157, 158}, first="SideBlack", bottom=("SideBottom",))
s.node("HullDetails", s.take(lambda p: p.src in (16, 74, 94, 196, 197, 198, 199, 206, 207, 208, 209, 210)))
s.node("DeckDressing", s.take(lambda p: p.src in s.SPARS | s.ROPES))
s.node("DeckFittings", posts + s.take(lambda p: True))
s.finish()
