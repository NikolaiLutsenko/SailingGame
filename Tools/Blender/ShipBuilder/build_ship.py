"""Build a game ship model from plan data (run inside Blender).

blender -b --factory-startup -P build_ship.py -- <build_params.json> <out.blend> <out.glb> <renders_dir>

Coordinates: bow toward -Y, up +Z, origin = midship at the waterline (glTF export: bow -> Unity +Z).
Hierarchy: <Name> (empty) -> Hull, Rudder, Mast_Fore/Main/Mizzen (+ tops, yards, furled sails, shrouds),
Bowsprit, Cannon_<L|R>_<Row>_<nn>.
"""
import bpy
import random, bmesh, json, sys, os, math, time
import numpy as np
from mathutils import Vector, Matrix, Euler

T0 = time.time()
argv = sys.argv[sys.argv.index("--") + 1:]
PARAMS, OUT_BLEND, OUT_GLB, RENDERS = argv[:4]
P = json.load(open(PARAMS, encoding="utf-8"))
DATA = os.path.dirname(os.path.abspath(PARAMS))
RAW = json.load(open(os.path.join(DATA, P["outlines"]), encoding="utf-8"))
TEX = "E:/SailingGame/SailingGame/Assets/_Project/Art/Ships/AleksandrFrigate/textures/M_Ship01B_{}_{}.png"

SB, SK, KB = P["scale_bulkhead"], P["scale_keel"], P["keel_bottom_px"]
WL = P["waterline_z"]

def smoothstep(a, b, x):
    t = min(1.0, max(0.0, (x - a) / (b - a)))
    return t * t * (3 - 2 * t)

# ---------------------------------------------------------------- plan data -> functions
def load_profile(name):
    rows = RAW[name]["rows"]
    ys = sorted(int(k) for k in rows)
    bottom = ys[-1]
    ys = ys[::-1]
    z = np.array([(bottom - y) * SB for y in ys])
    hb = np.array([(rows[str(y)][1] - rows[str(y)][0]) / 2 * SB for y in ys])
    # drop narrow rows on top (tips of neighbouring parts on the sheet touching this one)
    keep = len(hb)
    while keep > len(hb) // 2 and hb[keep - 1] < 0.6 * hb.max():
        keep -= 1
    z, hb = z[:keep], hb[:keep]
    k = 9
    hb = np.convolve(np.pad(hb, (k // 2, k // 2), mode="edge"), np.ones(k) / k, mode="valid")
    return z, hb

PROF = {}
for n in P["stations"]:
    if n in RAW:
        PROF[n] = load_profile(n)
for n, (a, b) in P.get("interpolate", {}).items():
    za, ha = PROF[a]; zb, hb_ = PROF[b]
    z = np.linspace(0, (za[-1] + zb[-1]) / 2, 300)
    PROF[n] = (z, (np.interp(z, za, ha) + np.interp(z, zb, hb_)) / 2)

TOP_TRIM = P.get("profile_top_trim", 0.0)
def bh(name, z):
    zs, hs = PROF[name]
    ztop = zs[-1] - TOP_TRIM
    if z <= ztop:
        return float(np.interp(z, zs, hs))
    # above the bulkhead: keep narrowing (tumblehome) a little, fading out
    h_t = float(np.interp(ztop, zs, hs)); h_b = float(np.interp(ztop - 1.5, zs, hs))
    slope = min(0.2, max(0.0, 0.6 * (h_b - h_t) / 1.5))
    return h_t - slope * (z - ztop)

def btop(name):
    return float(PROF[name][0][-1])

STATIONS = sorted(P["stations"].items(), key=lambda kv: kv[1])

KROWS = {int(k): v for k, v in RAW["KEEL"]["rows"].items()}
KCOLS = {int(k): v for k, v in RAW["KEEL"]["cols"].items()}
KR_MIN, KR_MAX = min(KROWS), max(KROWS)

def keel_front_px(y):
    y = int(round(min(KR_MAX, max(KR_MIN, y))))
    while y not in KROWS:
        y += 1
    return KROWS[y][0]

ST = P["stem"]
HEAD_X, HEAD_Y = ST["head_px"]
FY = ST["forefoot_until_px_y"]
Z_HEAD = (KB - HEAD_Y) * SK

_SPROF = ST.get("profile")     # optional [[z, keel px], ...]: the planked stem traced off the plans (HMS Ajax)
def stem_px(z):
    y = KB - z / SK
    if _SPROF:
        if z <= _SPROF[-1][0]:
            return float(np.interp(z, [q[0] for q in _SPROF], [q[1] for q in _SPROF]))
        return _SPROF[-1][1] - (KB - _SPROF[-1][0] / SK - y) * ST.get("above_head_rake", 0.12)
    if y >= FY:
        return float(keel_front_px(y))
    x_f = keel_front_px(FY)
    if y >= HEAD_Y:
        t = (FY - y) / (FY - HEAD_Y)
        return x_f + t * (HEAD_X - x_f)
    return HEAD_X - (HEAD_Y - y) * ST.get("above_head_rake", 0.12)

SN = P["stern"]
def stern_px(z):
    pts = SN["counter"]
    if z <= pts[0][0]:
        return float(SN["post_px_x"])
    zs = [p[0] for p in pts]; xs = [p[1] for p in pts]
    return float(np.interp(z, zs, xs))

def hb_stem(z):
    return 0.2 + ST["beakhead_flat"] * bh(STATIONS[0][0], z) * smoothstep(Z_HEAD - 1.2, Z_HEAD, z)

def hb_stern(z):
    a, b = SN["transom_from_z"]
    return 0.25 + SN["transom_width"] * bh(STATIONS[-1][0], z) * smoothstep(a, b, z)

def pchip(xs, ys, x):
    xs = np.asarray(xs, float); ys = np.asarray(ys, float)
    n = len(xs)
    if x <= xs[0]: return float(ys[0])
    if x >= xs[-1]: return float(ys[-1])
    h = np.diff(xs); d = np.diff(ys) / h
    m = np.zeros(n)
    for i in range(1, n - 1):
        if d[i - 1] * d[i] > 0:
            w1, w2 = 2 * h[i] + h[i - 1], h[i] + 2 * h[i - 1]
            m[i] = (w1 + w2) / (w1 / d[i - 1] + w2 / d[i])
    m[0] = d[0]; m[-1] = d[-1]
    i = int(np.searchsorted(xs, x) - 1)
    t = (x - xs[i]) / h[i]
    h00 = 2 * t**3 - 3 * t**2 + 1; h10 = t**3 - 2 * t**2 + t
    h01 = -2 * t**3 + 3 * t**2; h11 = t**3 - t**2
    return float(h00 * ys[i] + h10 * h[i] * m[i] + h01 * ys[i + 1] + h11 * h[i] * m[i + 1])

PLANK = P["planking"]
def hull_hb(px, z):
    """Half-breadth (m) at keel-pixel x and height z (m above keel bottom)."""
    x0, x1 = stem_px(z), stern_px(z)
    xs = [x0]; ys = [hb_stem(z)]
    for name, sx in STATIONS:
        if x0 + 4 < sx < x1 - 4:
            xs.append(sx); ys.append(bh(name, z) + PLANK)
    xs.append(x1); ys.append(hb_stern(z))
    return max(0.05, pchip(xs, ys, px))

# the channels (and the shrouds' lower deadeyes) this far under the rail: 0.8 m, or lower on a frigate whose
# channels sit on the channel wale under the quarterdeck ports (HMS Ajax)
CH_BELOW = P.get("channels_below_rail", 0.8)
# sheer / top line
def port_points(row):
    """(keel px, keel z with the sheer) of each port of a row: evenly spaced from_px..to_px at z + sheer, or the
    row's own list "at": [[px, z], ...] measured off the plans (HMS Ajax), z absolute."""
    if "at" in row:
        return [(float(a), float(b)) for a, b in row["at"]]
    n = row["count"]
    return [(px, row["z"] + sheer(px)) for px in
            (row["from_px"] + (row["to_px"] - row["from_px"]) * (k / (n - 1) if n > 1 else 0.5) for k in range(n))]
PORT_SPAN = (min(r["from_px"] for r in P["ports"]), max(r["to_px"] for r in P["ports"]))
def sheer(px):
    mid = (PORT_SPAN[0] + PORT_SPAN[1]) / 2; half = (PORT_SPAN[1] - PORT_SPAN[0]) / 2
    return P["sheer"] * ((px - mid) / half) ** 2

# ---- the ship's own measured shapes (issue #105, MECHANICS.md M13): optional "shape" in build_params, written by the
# ship's make_params.py from Data/shape_measured.json. Each part is optional; without "shape" everything is as before.
SH = P.get("shape") or {}
class Curve:
    """Piecewise monotone cubic (PCHIP) through measured points [[keel px, z], ...]; flat beyond the ends."""
    def __init__(self, pts):
        pts = sorted((float(a), float(b)) for a, b in pts)
        xs, ys = [pts[0][0]], [pts[0][1]]
        for a, b in pts[1:]:
            if a - xs[-1] > 1e-6: xs.append(a); ys.append(b)
        self.xs = np.array(xs); self.ys = np.array(ys); n = len(xs)
        self.m = np.zeros(n)
        if n > 1:
            h = np.diff(self.xs); d = np.diff(self.ys) / h
            for i in range(1, n - 1):
                if d[i - 1] * d[i] > 0:
                    w1, w2 = 2 * h[i] + h[i - 1], h[i] + 2 * h[i - 1]
                    self.m[i] = (w1 + w2) / (w1 / d[i - 1] + w2 / d[i])
            self.m[0] = d[0]; self.m[-1] = d[-1]
    def __call__(self, x):
        xs = self.xs
        if len(xs) == 1 or x <= xs[0]: return float(self.ys[0])
        if x >= xs[-1]: return float(self.ys[-1])
        i = int(np.searchsorted(xs, x) - 1); h = xs[i + 1] - xs[i]; t = (x - xs[i]) / h
        return float((2 * t**3 - 3 * t**2 + 1) * self.ys[i] + (t**3 - 2 * t**2 + t) * h * self.m[i] +
                     (-2 * t**3 + 3 * t**2) * self.ys[i + 1] + (t**3 - t**2) * h * self.m[i + 1])
SHAPE_USED = list(SH.get("_measured", []))       # what this ship takes from its plans / what is still a formula (log)
SHAPE_FORMULA = list(SH.get("_formula", []))
if SH.get("absolute_lines"):
    # rail, decks and ports are measured lines (absolute heights): no parabola on top of them (counted twice before)
    def sheer(px): return 0.0

TP = P["top"]
qd = TP["quarterdeck_step_px"]
if "rail" in TP:
    # Explicit lines from a sheer plan (Santisima Trinidad): the rail (top of the side) and the deck under it,
    # [[keel px, m above the keel bottom], ...]; the open waist (well) is given whole: from/to px and its drop
    _top_pts = sorted(tuple(p) for p in TP["rail"])
    _top_pts.append((stern_px(TP["taffrail_z"]), TP["taffrail_z"])); _top_pts = sorted(_top_pts)
    _deck_pts = sorted(tuple(p) for p in TP["deck"])
    WELL_CFG = TP.get("well")
    LIFT = WELL_CFG["lift"] if WELL_CFG else 0.0
    WELL = (WELL_CFG["from_px"], WELL_CFG["to_px"]) if WELL_CFG else None
    GANGWAY = WELL_CFG.get("gangway", 0.0) if WELL_CFG else 0.0
    def top_base(px):
        return float(np.interp(px, [p[0] for p in _top_pts], [p[1] for p in _top_pts]))
    if SH.get("absolute_lines"):                 # measured lines: smooth (PCHIP) through the points, not polylines
        _top_c, _deck_c = Curve(_top_pts), Curve(_deck_pts)
        def top_base(px): return _top_c(px)
    def top_z(px):
        return top_base(px) + sheer(px)
    def deck_top(px):
        """Keel height of the top deck (forecastle, gangways, quarterdeck, poop...)."""
        if SH.get("absolute_lines"): return _deck_c(px) - SH.get("camber", 0.0)   # (measured on the centre line)
        return float(np.interp(px, [p[0] for p in _deck_pts], [p[1] for p in _deck_pts])) + sheer(px)
    def dbr(px):
        return top_z(px) - deck_top(px)
    def well_hw(px):
        side = hull_hb(px, deck_top(px)) - 0.36
        return min(WELL_CFG.get("half_width", 99.0), side - GANGWAY)
else:
    _top_pts = [(stem_px(TP["bow_z"]), TP["bow_z"])]
    for name, sx in STATIONS:
        _top_pts.append((sx, btop(name)))
    _top_pts.append((qd - 3, np.interp(qd - 3, [s for _, s in STATIONS], [btop(n) for n, _ in STATIONS])))
    fwd = [t for t in _top_pts if t[0] < qd]; aft = sorted(t for t in _top_pts if t[0] > qd)
    waist_z = max(z for x, z in fwd if x > qd - 200)
    # stations between the break and the first one that is really higher (waist-height bulkheads of the kit
    # that stand under the quarterdeck) are raised to the quarterdeck level
    qd_z = next((z for x, z in aft if z > waist_z + 0.5), None)
    if qd_z is not None:
        x_hi = next(x for x, z in aft if z > waist_z + 0.5)
        aft = [(x, max(z, qd_z)) if x < x_hi else (x, z) for x, z in aft]
    # raised forecastle: the whole side forward of the break goes up to the quarterdeck; the old waist deck stays as
    # the floor of an open well amidships (WELL, keel px) under gangways along the sides
    WELL_CFG = TP.get("well")
    LIFT = 0.0
    if WELL_CFG and qd_z is not None:
        LIFT = min(z for x, z in aft if x < qd + 200) - waist_z
        RAIL_DROP = P["deck_below_rail"] - WELL_CFG.get("low_bulwark", P["deck_below_rail"])   # lower rail forward
        fwd = [(x, z + LIFT - RAIL_DROP) for x, z in fwd]
        waist_z += LIFT - RAIL_DROP
    WELL = (WELL_CFG["from_px"], qd) if WELL_CFG else None
    GANGWAY = WELL_CFG.get("gangway", 0.0) if WELL_CFG else 0.0
    def well_hw(px):
        """Half-width of the open well: parallel sides (`half_width`, wide enough for the boats), the gangways take
        the rest of the beam but never less than `gangway`."""
        z = top_z(px) - (WELL_CFG.get("low_bulwark", P["deck_below_rail"]) if px < TP["quarterdeck_step_px"] else P["deck_below_rail"])
        side = hull_hb(px, z) - 0.36
        return min(WELL_CFG.get("half_width", 99.0), side - GANGWAY)
    _top_pts = sorted(fwd + [(qd - 3, waist_z), (qd + 3, min(z for x, z in aft if x < qd + 200))] + aft)
    _top_pts.append((stern_px(TP["taffrail_z"]), TP["taffrail_z"]))
    _top_pts = sorted(_top_pts)
    def top_base(px):
        return float(np.interp(px, [p[0] for p in _top_pts], [p[1] for p in _top_pts]))
    def top_z(px):
        return top_base(px) + sheer(px)
    def dbr(px):
        """Deck below the rail: low bulwark forward of the quarterdeck break when the waist is an open well."""
        if WELL_CFG and px < TP["quarterdeck_step_px"]: return WELL_CFG.get("low_bulwark", P["deck_below_rail"])
        return P["deck_below_rail"]
    def deck_top(px):
        """Keel height of the top deck (forecastle, gangways, quarterdeck...)."""
        return top_z(px) - dbr(px)

def in_well(px, margin=0.0):
    return WELL is not None and WELL[0] - margin < px < WELL[1] + margin
# the well's floor: LIFT under the top deck, or the ship's own measured deck line ("shape.well_floor", centre line)
_WF = Curve(SH["well_floor"]) if SH.get("well_floor") else None
def lift_at(px):
    if _WF is None: return LIFT
    return deck_top(px) - (_WF(px) - SH.get("camber", 0.0))
CAMBER = SH.get("camber", 0.0)      # round-up of the decks (m at the centre line over the side)
def camber_at(px, x, z):
    if not CAMBER: return 0.0
    hw = max(0.5, hull_hb(px, z) - 0.36)
    return CAMBER * max(0.0, 1.0 - (x / hw) ** 2)
def deck_kz(px, x=0.0):
    """Keel height of the deck you stand on at (px, x): the floor of the well inside it, else the top deck."""
    z = deck_top(px)
    if in_well(px) and abs(x) < well_hw(px):
        z -= lift_at(px)
    if CAMBER: z += camber_at(px, x, z)
    return z

X_MID_PX = (stem_px(10) + stern_px(10)) / 2
# designed waterline drawn with drag ("shape.waterline": fwd/aft [keel px, z]): the hull is built on a level keel as
# before, WL = the waterline's height amidships (the origin), and the finished ship is turned by DRAG (stern down) so
# that line lies level in the game (the buoyancy floats the model's own level plane through the origin)
_WLL = SH.get("waterline")
if _WLL:
    (_xf, _zf), (_xa, _za) = _WLL["fwd"], _WLL["aft"]
    def wl_at(px): return _zf + (_za - _zf) * (px - _xf) / (_xa - _xf)
    WL = wl_at(X_MID_PX)
    DRAG = math.atan2(_za - _zf, (_xa - _xf) * SK) if _WLL.get("trim", True) else 0.0
else:
    def wl_at(px): return WL
    DRAG = 0.0
X_BOW, X_STERN = stem_px(WL), stern_px(WL)
# ---- sections that close in under the water (optional "shape.section_taper", user 2026-12-12: "not a loaf" - one
# breadth from the guns down to the water). Below a taper line z0 = waterline + "from" the half-breadth is
# hb * (1 - a * s^p - b * smoothstep(0, s1, s)), s = (z0 - z) / z0 (0 at the line, 1 at the keel bottom): p ~2 keeps
# a round bilge, p ~1.3 gives rising floors / a V; b narrows the side quickly just under the line and keeps that
# factor further down (the tuck under a counter: the side at the water well inside the side at the guns); with "cap"
# no part under the line stands out wider than the side at the line (a full bilge no longer bulges past the
# waterline). a, p, b, s1, from: [[u, value], ...] along the waterline (smooth PCHIP), u 0 = stem, 1 = post. Applied to
# every user of hull_hb (shell, decks, ports, details) before the trim and before shape.underwater_scale. Without it
# the hull is as before.
_STP = SH.get("section_taper")
if _STP:
    _hull_hb_raw = hull_hb
    def _stp_curve(k, dflt):
        pts = _STP.get(k)
        if pts is None: return lambda u: dflt
        return Curve(pts)
    _st_a, _st_p, _st_from = _stp_curve("a", 0.0), _stp_curve("p", 2.0), _stp_curve("from", 0.0)
    _st_b, _st_s1 = _stp_curve("b", 0.0), _stp_curve("s1", 0.25)
    _st_cap = _STP.get("cap", False)
    def hull_hb(px, z):
        h = _hull_hb_raw(px, z)
        u = min(1.0, max(0.0, (px - X_BOW) / (X_STERN - X_BOW)))
        a = max(0.0, _st_a(u)); b = max(0.0, _st_b(u)); z0 = wl_at(px) + _st_from(u)
        if (a <= 0.0 and b <= 0.0) or z >= z0 or z0 <= 0.1: return h
        if _st_cap: h = min(h, _hull_hb_raw(px, z0))
        s = min(1.0, (z0 - z) / z0)
        return max(0.05, h * (1.0 - a * s ** _st_p(u) - b * smoothstep(0.0, max(0.02, _st_s1(u)), s)))
    print(f"[shape] section taper: a {_STP.get('a')}, p {_STP.get('p')}, b {_STP.get('b')}, s1 {_STP.get('s1')}, "
          f"from {_STP.get('from')}, cap {_st_cap}")
def yb(px):   # keel pixel -> blender Y (bow -Y)
    return (px - X_MID_PX) * SK
def zb(z):    # keel height -> blender Z
    return z - WL

print(f"[data] stem@WL {X_BOW:.0f}px stern@WL {X_STERN:.0f}px  length@WL {(X_STERN - X_BOW) * SK:.1f} m  "
      f"beam {2 * max(hull_hb(px, z_) for px in range(int(X_BOW), int(X_STERN), 20) for z_ in (WL, WL + 3)):.2f} m  ({time.time() - T0:.1f}s)")

# ---------------------------------------------------------------- scene + materials
bpy.ops.wm.read_factory_settings(use_empty=True)
scene = bpy.context.scene
coll = scene.collection

_img_cache = {}
# A ship's own texture set (MECHANICS.md -> M14): texture_dir (under Art/Ships) holds <stem>_baseColor/_normal.png;
# texture_overrides maps a shared texture name ("Plank_03", ..., "deck") to the stem that replaces it on this ship
OWN_TEX_DIR = (os.path.normpath(os.path.join(os.path.dirname(os.path.dirname(TEX)), "..", P["texture_dir"])).replace("\\", "/")
               if P.get("texture_dir") else None)
TEX_OVR = P.get("texture_overrides", {})
SHARED_TEX_DIR = os.path.normpath(os.path.join(os.path.dirname(os.path.dirname(TEX)), "..", "Shared", "textures")).replace("\\", "/")
def img(name, kind):
    if name.startswith("Shared/"):    # the set shared by all procedural ships (Art/Ships/Shared/textures)
        p = f"{SHARED_TEX_DIR}/{name[7:]}_{kind}.png"
    else:
        p = f"{OWN_TEX_DIR}/{TEX_OVR[name]}_{kind}.png" if name in TEX_OVR else TEX.format(name, kind)
    if p not in _img_cache:
        im = bpy.data.images.load(p)
        if kind == "normal":
            im.colorspace_settings.name = "Non-Color"
        _img_cache[p] = im
    return _img_cache[p]

MATS = {}
def material(name, tex=None, tint=(1, 1, 1), rough=0.85, metal=0.0, color=None):
    m = bpy.data.materials.new(name)
    m.use_nodes = True
    nt = m.node_tree
    bsdf = nt.nodes.get("Principled BSDF")
    bsdf.inputs["Roughness"].default_value = rough
    bsdf.inputs["Metallic"].default_value = metal
    if tex:
        it = nt.nodes.new("ShaderNodeTexImage"); it.image = img(tex, "baseColor")
        mix = nt.nodes.new("ShaderNodeMix"); mix.data_type = "RGBA"; mix.blend_type = "MULTIPLY"
        mix.inputs["Factor"].default_value = 1.0
        mix.inputs[7].default_value = (*tint, 1)
        nt.links.new(it.outputs["Color"], mix.inputs[6])
        nt.links.new(mix.outputs[2], bsdf.inputs["Base Color"])
        nm = nt.nodes.new("ShaderNodeTexImage"); nm.image = img(tex, "normal")
        nmap = nt.nodes.new("ShaderNodeNormalMap")
        nt.links.new(nm.outputs["Color"], nmap.inputs["Color"])
        nt.links.new(nmap.outputs["Normal"], bsdf.inputs["Normal"])
    else:
        bsdf.inputs["Base Color"].default_value = (*(color or tint), 1)
    MATS[name] = m
    return m

material("HullBlack", "Plank_02", (1.0, 1.0, 1.0))
material("HullOchre", "Plank_04", (1.0, 0.95, 0.85))
material("HullRed", "Plank_03", (1.0, 1.0, 1.0))                # Santisima Trinidad: red bands between black wales
BAND = P.get("band_material", "HullOchre")
# Painted trim of the fittings and the stern (frames, rails, balusters...): Victory's ochre planks; a ship can give its
# own trim material, painted wood without planks (vertical work must not look like the deck)
OCH = P.get("trim_material", "HullOchre")
if OCH != "HullOchre":
    material(OCH, "WoodPlain_01", tuple(P.get("trim_tint", (1.0, 0.8, 0.4))))
material("Copper", "MetalRusty", (0.92, 0.52, 0.36), rough=0.45, metal=0.65)
material("Deck", None, (1, 1, 1))
_deck_tex = "E:/SailingGame/SailingGame/Assets/_Project/Art/Ships/HMSVictory/textures/VictoryDeck_{}.png"
if "deck" in TEX_OVR: _deck_tex = OWN_TEX_DIR + "/" + TEX_OVR["deck"] + "_{}.png"
def _deck_material():
    m = MATS["Deck"]; nt = m.node_tree; bsdf = nt.nodes.get("Principled BSDF")
    it = nt.nodes.new("ShaderNodeTexImage"); it.image = bpy.data.images.load(_deck_tex.format("baseColor"))
    nt.links.new(it.outputs["Color"], bsdf.inputs["Base Color"])
    nm = nt.nodes.new("ShaderNodeTexImage"); nm.image = bpy.data.images.load(_deck_tex.format("normal"))
    nm.image.colorspace_settings.name = "Non-Color"
    nmap = nt.nodes.new("ShaderNodeNormalMap")
    nt.links.new(nm.outputs["Color"], nmap.inputs["Color"]); nt.links.new(nmap.outputs["Normal"], bsdf.inputs["Normal"])
_deck_material()
material("PortBlack", color=(0.015, 0.012, 0.01), rough=0.9)
material("PortLidRed", "Plank_03", (1.0, 1.0, 1.0))
material("SternGlass", color=(0.07, 0.1, 0.1), rough=0.1, metal=0.4)
material("MastWood", "WoodPlain_01", (0.8, 0.72, 0.6))
material("MastOchre", "WoodPlain_01", tuple(P.get("mast_tint", (1.0, 0.72, 0.28))))     # Victory: masts painted yellow ochre
material("YardWood", "Plank_02", (1.0, 1.0, 1.0))
material("Sail", "Sail.002", (1.0, 0.97, 0.9), rough=0.95)
material("Rope", "Rope_01", (0.7, 0.65, 0.6))
# optional rig look (issue #290, the ready-made ships' rigging): thinner ropes, standing rigging tarred dark, clewlines
# with blocks, lower deadeyes with lanyards and chain plates. Absent -> as before
RS = P.get("rig_style") or {}
def rsr(key, default):
    return RS.get("r", {}).get(key, default)
TARRED = "RopeTarred" if RS else "Rope"
if RS: material("RopeTarred", "Rope_01", tuple(RS.get("tarred_tint", (0.2, 0.17, 0.14))))
material("Gasket", "Rope_01", (0.75, 0.7, 0.62))
material("LanternGlass", color=(0.95, 0.75, 0.35), rough=0.15, metal=0.0)
material("SpritYard", "Plank_02", (1.0, 1.0, 1.0))
material("Iron", "Cannon", (0.55, 0.55, 0.55), rough=0.5, metal=0.6)
material("Carriage", "CannonSides", (1, 1, 1))

SMOOTH_ANGLE = P.get("smooth_angle", 0)
def new_obj(name, bm, mat_names, parent=None, loc=(0, 0, 0), rot=(0, 0, 0)):
    me = bpy.data.meshes.new(name)
    bm.normal_update()
    bm.to_mesh(me); bm.free()
    for mn in mat_names:
        me.materials.append(MATS[mn])
    ob = bpy.data.objects.new(name, me)
    coll.objects.link(ob)
    ob.location = loc; ob.rotation_euler = rot
    if parent: ob.parent = parent
    if SMOOTH_ANGLE:
        for poly in me.polygons:
            poly.use_smooth = True
        me.set_sharp_from_angle(angle=math.radians(SMOOTH_ANGLE))
    else:
        for poly in me.polygons:
            poly.use_smooth = False
    return ob

def world_matrix(loc, rot, parent_mat=Matrix()):
    return parent_mat @ (Matrix.Translation(Vector(loc)) @ Euler(rot).to_matrix().to_4x4())

def add_box(bm, uv, c, ax, ay, az, sx, sy, sz, mi, uvs=1.0):
    """Box centered at c with local axes ax/ay/az (unit Vectors) and full sizes."""
    c = Vector(c)
    right_handed = ax.cross(ay).dot(az) > 0   # mirrored axes flip the winding
    corners = {}
    for i in (-1, 1):
        for j in (-1, 1):
            for k in (-1, 1):
                corners[(i, j, k)] = bm.verts.new(c + ax * (i * sx / 2) + ay * (j * sy / 2) + az * (k * sz / 2))
    quads = [((-1,-1,-1),(-1,1,-1),(-1,1,1),(-1,-1,1)), ((1,-1,-1),(1,-1,1),(1,1,1),(1,1,-1)),
             ((-1,-1,-1),(-1,-1,1),(1,-1,1),(1,-1,-1)), ((-1,1,-1),(1,1,-1),(1,1,1),(-1,1,1)),
             ((-1,-1,-1),(1,-1,-1),(1,1,-1),(-1,1,-1)), ((-1,-1,1),(-1,1,1),(1,1,1),(1,-1,1))]
    faces = []
    for q in quads:
        f = bm.faces.new([corners[k] for k in (reversed(q) if right_handed else q)]); f.material_index = mi; faces.append(f)   # outward
        for l in f.loops:
            co = l.vert.co
            l[uv].uv = ((co.y + co.x) / uvs, co.z / uvs)
    return faces

def hammock_roll(i, h, M):
    """A stowed hammock as it stands in the netting: an upright roll of canvas, squeezed flat between its neighbours
    (0.34 x 0.26 m), bulging a little in the middle, lashed twice; i varies its height, lean and turn. Returns
    (canvas, lashings) bmeshes placed by M (base at the origin)."""
    r_ = [0.15, 0.174, 0.176, 0.168, 0.14, 0.07]                          # a rounded top, not a point
    body = spar_bm(h, r_, segs=8, start=0, uvscale=0.8)                   # (8 sides: ~400 of them on a first rate)
    lean = Matrix.Rotation(0.08 * math.sin(i * 1.7), 4, "Y") @ Matrix.Rotation(0.06 * math.cos(i * 2.3), 4, "X")
    S = Matrix.Diagonal((1.0, 0.78, 1.0, 1.0)) @ Matrix.Rotation(0.4 * math.sin(i * 0.9), 4, "Z")
    body.transform(M @ lean @ S)
    lash = bmesh.new(); lash.loops.layers.uv.new()
    for t_ in (0.3, 0.7):
        rr = 0.172 + 0.006
        ring_ = spar_bm(0.03, [rr, rr], segs=8, start=h * t_ - 0.015, cap=False)
        me_ = bpy.data.meshes.new("tmp"); ring_.to_mesh(me_); ring_.free(); lash.from_mesh(me_); bpy.data.meshes.remove(me_)
    lash.transform(M @ lean @ S)
    return body, lash

def spar_bm(length, radii, segs=10, along="Z", start=0.0, uvscale=2.0, cap=True):
    """Tapered round spar: radii sampled uniformly along its length."""
    bm = bmesh.new(); uv = bm.loops.layers.uv.new()
    rings = []
    n = len(radii)
    for i, r in enumerate(radii):
        t = start + length * i / (n - 1)
        ring = []
        for s in range(segs):
            a = 2 * math.pi * s / segs
            p, q = r * math.cos(a), r * math.sin(a)
            ring.append(bm.verts.new((p, q, t) if along == "Z" else (t, p, q)))
        rings.append(ring)
    for i in range(n - 1):
        for s in range(segs):
            s2 = (s + 1) % segs
            f = bm.faces.new([rings[i][s], rings[i][s2], rings[i + 1][s2], rings[i + 1][s]])
            for l, (uu, vv) in zip(f.loops, [(s, i), (s + 1, i), (s + 1, i + 1), (s, i + 1)]):
                l[uv].uv = (uu / segs, (start + length * vv / (n - 1)) / uvscale)
    if cap:
        bm.faces.new(list(reversed(rings[0])))
        bm.faces.new(rings[-1])
    return bm

# ---------------------------------------------------------------- hull shell
t1 = time.time()
NT = 200
# Height levels are shared by every station (so the paint bands stay straight) and follow the sheer
# above the waterline; only the levels above Z_COMMON stretch up to each station's rail.
OCHRE_BANDS = []
for r in P["ports"][:3]:
    OCHRE_BANDS.append((r["z"] - r["size"][1] / 2 - 0.12, r["z"] + r["size"][1] / 2 + 0.12))
# A ship's own paint scheme (Santisima Trinidad): bands [z0, z1, material] over a default colour, its own bottom
PAINT = P.get("paint")
SHELL_MATS = ["HullBlack", BAND, "Copper", "Deck", "PortBlack", "PortLidRed", "SternGlass", "MastWood"]
if PAINT:
    material("HullWhite", "Plank_05", (1.0, 1.0, 1.0))                 # white-painted strakes
    material("BottomWood", "Plank_01", (1.05, 1.0, 0.92))              # the unpainted (tallowed) bottom
    SHELL_MATS += ["HullWhite", "BottomWood"]
    OCHRE_BANDS = [(a, b) for a, b, _ in PAINT["bands"]]
# Measured paint lines ("shape.bands": [{"top": pts, "bottom": pts, "mat", "upper"}]) and the waterline with its drag:
# each line gets a base level (its height amidships) and the shell's rows are warped to follow it along the ship -
# between two lines the warp is interpolated, above the top one it stays, under the waterline it fades out toward
# the keel. Without them the rows follow the parabola sheer as before.
WARP = []                                    # [(base level, Curve)] sorted by base
if SH.get("bands") or _WLL:
    PAINT = dict(PAINT or {}); _lo, _up = [], []
    for b_ in SH.get("bands", []):
        ct_, cb_ = Curve(b_["top"]), Curve(b_["bottom"])
        zt_, zb0_ = ct_(X_MID_PX), cb_(X_MID_PX)
        WARP += [(zb0_, cb_), (zt_, ct_)]
        (_up if b_.get("upper") else _lo).append((zb0_, zt_, b_["mat"]))
    if SH.get("bands"):
        PAINT["bands"] = _lo; PAINT["upper_bands"] = _up
        OCHRE_BANDS = [(a, b) for a, b, _ in PAINT["bands"]]
    if _WLL: WARP.append((WL, Curve([[_xf, _zf], [_xa, _za]])))
    _wb = {}
    for zb0_, c_ in WARP: _wb.setdefault(round(zb0_, 4), c_)
    WARP = sorted(_wb.items())
    print("[shape] shell rows follow " + ", ".join(f"{z_:.2f}" for z_, _ in WARP) + " (base levels, m)")
def warp_offsets(xm):
    return [c_(xm) - z_ for z_, c_ in WARP]
def warp_z(zbase, xm, offs=None):
    """Keel height of the shell row with base level zbase at keel px xm."""
    if not WARP: return zbase + sheer(xm) * sheer_w(zbase)
    offs = offs if offs is not None else warp_offsets(xm)
    bs = [z_ for z_, _ in WARP]
    if zbase <= bs[0]: return zbase + offs[0] * smoothstep(bs[0] - 2.5, bs[0], zbase)
    if zbase >= bs[-1]: return zbase + offs[-1]
    i = int(np.searchsorted(bs, zbase)) - 1
    t = (zbase - bs[i]) / (bs[i + 1] - bs[i])
    return zbase + offs[i] + (offs[i + 1] - offs[i]) * t
def warp_base(z, xm):
    """Inverse of warp_z: the base level whose row lies at keel height z (bisection, rows are monotonic)."""
    offs = warp_offsets(xm); lo, hi = -5.0, 40.0
    for _ in range(50):
        mid = (lo + hi) / 2
        if warp_z(mid, xm, offs) < z: lo = mid
        else: hi = mid
    return (lo + hi) / 2
def ring_top_base(xm):
    return warp_base(top_z(xm), xm) if WARP else top_base(xm)
Z_COMMON = min(ring_top_base(px) for px in range(int(X_BOW), int(X_STERN), 5)) - 0.15
levels = list(np.linspace(0, Z_COMMON, 48) ** 1.0)
levels += [WL + 0.3] + [e for band in OCHRE_BANDS for e in band]
_BOOT = [WL + (PAINT or {}).get("bottom_above_wl", 0.3)] if WARP else []     # the boot-top along the drawn waterline
levels += _BOOT
levels = sorted(levels)
clean = []
for z in levels:
    if not clean or z - clean[-1] > (0.035 if PAINT else 0.08):
        clean.append(z)
    else:
        clean[-1] = z if z in [WL + 0.3] + [e for band in OCHRE_BANDS for e in band] + _BOOT else clean[-1]
LEVELS = clean
N_UP = 6
# optional paint bands above the common levels, on the bulwarks only (HMS Ajax: the blue frieze, the black cap rail):
# their edges become rows of the shell where the side reaches them, the rest of the rows split the widest gaps
UPPER_BANDS = PAINT.get("upper_bands", []) if PAINT else []
UB_EDGES = sorted({e for a, b, _ in UPPER_BANDS for e in (a, b)})
NV = len(LEVELS) + N_UP + len(UB_EDGES)
def upper_levels(tb):
    if not UB_EDGES:
        return [Z_COMMON + (tb - Z_COMMON) * (k + 1) / N_UP for k in range(N_UP)]
    lv = [Z_COMMON] + [e for e in UB_EDGES if Z_COMMON + 0.05 < e < tb - 0.05] + [tb]
    while len(lv) < N_UP + len(UB_EDGES) + 1:
        i = max(range(len(lv) - 1), key=lambda j: lv[j + 1] - lv[j])
        lv.insert(i + 1, (lv[i] + lv[i + 1]) / 2)
    return lv[1:]
def sheer_w(zbase):
    return smoothstep(WL + 0.3, WL + 1.2, zbase)
bm = bmesh.new(); uv = bm.loops.layers.uv.new()
rings = []
BASE = {}
for i in range(NT):
    t = 0.5 - 0.5 * math.cos(math.pi * i / (NT - 1))
    xm = stem_px(WL) + t * (stern_px(WL) - stem_px(WL))
    tb = ring_top_base(xm)
    bases = LEVELS + upper_levels(tb)
    left, right = [], []
    offs_ = warp_offsets(xm) if WARP else None; zprev = -1.0
    for zbase in bases:
        z = warp_z(zbase, xm, offs_)
        if WARP: z = max(z, zprev + 0.004); zprev = z     # (rows never cross)
        px = stem_px(z) + t * (stern_px(z) - stem_px(z))
        h = hull_hb(px, z)
        y = yb(px)
        vr = bm.verts.new((-h, y, zb(z))); vl = bm.verts.new((h, y, zb(z)))   # starboard = -X
        BASE[vr] = BASE[vl] = zbase
        right.append(vr); left.append(vl)
    rings.append(list(reversed(left)) + right)   # port top -> bottom -> starboard top
L = len(rings[0])
for i in range(NT - 1):
    for k in range(L - 1):
        bm.faces.new([rings[i][k], rings[i][k + 1], rings[i + 1][k + 1], rings[i + 1][k]])
for ring, rev in ((rings[0], False), (rings[-1], True)):   # stem face / transom
    for j in range(NV - 1):
        a, b = ring[NV - 1 - j], ring[NV - 2 - j]          # port side going down
        c, d = ring[NV + j + 1], ring[NV + j]               # starboard going down mirrored
        q = [a, b, c, d] if not rev else [d, c, b, a]
        bm.faces.new(q)
bmesh.ops.recalc_face_normals(bm, faces=bm.faces)
# outward check: a port-side face near midship should point +X
mid_face = max(bm.faces, key=lambda f: f.calc_center_median().x)
if mid_face.normal.x < 0:
    for f in bm.faces: f.normal_flip()
def paint_base(zbase):
    if PAINT:
        if zbase < WL + PAINT.get("bottom_above_wl", 0.3): return SHELL_MATS.index(PAINT.get("bottom", "Copper"))
        for a, b, m in PAINT["bands"] + UPPER_BANDS:
            if a - 1e-4 <= zbase <= b + 1e-4: return SHELL_MATS.index(m)
        return SHELL_MATS.index(PAINT.get("default", BAND))
    if zbase < WL + 0.3: return 2                 # copper
    for a, b in OCHRE_BANDS:
        if a - 1e-4 <= zbase <= b + 1e-4: return 1
    return 0
for f in bm.faces:
    f.material_index = paint_base(sum(BASE[v] for v in f.verts) / len(f.verts))
    for l in f.loops:
        co = l.vert.co
        # the planks in the textures run along V: V along the ship (and across the ends), so the strakes lie fore and aft
        l[uv].uv = (co.z / 2.4, co.y / 2.4) if abs(f.normal.y) < 0.7 else (co.z / 2.4, co.x / 2.4)
shell = new_obj("HullShell", bm, SHELL_MATS)
mod = shell.modifiers.new("Solidify", "SOLIDIFY")
mod.thickness = 0.35; mod.offset = -1.0; mod.use_even_offset = True
dg = bpy.context.evaluated_depsgraph_get()
shell_eval = shell.evaluated_get(dg).to_mesh()
hbm = bmesh.new(); hbm.from_mesh(shell_eval)
shell.evaluated_get(dg).to_mesh_clear()
if P.get("bulwark_red", False):
    for f in hbm.faces:
        c = f.calc_center_median(); n_ = f.normal
        pxf = c.y / SK + X_MID_PX
        low = deck_top(pxf) - (lift_at(pxf) if in_well(pxf) else 0.0)            # in the well: red down to its floor
        if c.z + WL > low - 0.05 and n_.x * c.x < 0 and abs(n_.x) > 0.3:
            f.material_index = 5        # PortLidRed (red planks)
bpy.data.objects.remove(shell)
huv = hbm.loops.layers.uv.active or hbm.loops.layers.uv.new()
# material slots for the joined hull: 0 black 1 ochre 2 copper 3 deck 4 portblack 5 lid 6 glass
HULL_MATS = SHELL_MATS
print(f"[hull] shell {len(hbm.faces)} faces ({time.time() - t1:.1f}s)")

# ---------------------------------------------------------------- decks
DBR = P["deck_below_rail"]
# deck edges reach this far short of the shell's outer face: the side is 0.35 m thick (solidify), so 0.33 tucks every
# deck edge 2 cm into the inner side - with 0.36 a 1 cm slit was left along each deck edge, and the hull's inside
# below the deck is culled, so the water showed through it (2026-12-12, MECHANICS.md M13.10)
DECK_INSET = P.get("deck_inset", 0.33)
def deck_strip(x_from, x_to, n=120, inset=DECK_INSET):
    prev = None
    for i in range(n):
        px = x_from + (x_to - x_from) * i / (n - 1)
        z = deck_top(px)
        h = max(0.1, hull_hb(px, z) - inset)
        if CAMBER:                                     # round-up: the deck rises to the centre line (shape.camber)
            row_ = [hbm.verts.new((x_, yb(px), zb(z + camber_at(px, x_, z)))) for x_ in np.linspace(-h, h, 9)]
            if prev:
                for k_ in range(8):
                    f = hbm.faces.new([prev[k_ + 1], row_[k_ + 1], row_[k_], prev[k_]]); f.material_index = 3
                    for l in f.loops:
                        co = l.vert.co; l[huv].uv = (co.y / 4.0, co.x / 4.0)
            prev = row_
            continue
        a = hbm.verts.new((-h, yb(px), zb(z))); b = hbm.verts.new((h, yb(px), zb(z)))
        if prev:
            f = hbm.faces.new([prev[1], b, a, prev[0]])   # winding -> normal up
            f.material_index = 3
            for l in f.loops:
                co = l.vert.co; l[huv].uv = (co.y / 4.0, co.x / 4.0)
        prev = (a, b)
def hull_face(vs, mi, want):
    """New face on the hull mesh, flipped so its normal points along `want`; planar UVs."""
    f = hbm.faces.new(vs); f.normal_update()
    if f.normal.dot(want) < 0: f.normal_flip()
    f.material_index = mi
    for l in f.loops:
        co = l.vert.co
        # planks along V, as on the shell (y + x stood them on end: chevrons in the port boxes)
        l[huv].uv = ((co.y / 4.0, co.x / 4.0) if abs(f.normal.z) > 0.7 else
                     (co.z / 2.4, co.y / 2.4) if abs(f.normal.x) >= abs(f.normal.y) else (co.z / 2.4, co.x / 2.4))
    return f
def well_deck():
    """Gangways along the sides at the top-deck level, the waist floor LIFT lower, bulkheads at both ends."""
    a, b = WELL; n = 50; GT = 0.08               # gangway thickness: its underside clears the upper gun ports
    rows = []
    for i in range(n):
        px = a + (b - a) * i / (n - 1)
        zt = deck_top(px); zf = zt - lift_at(px)
        ho = max(0.2, hull_hb(px, zt) - DECK_INSET); hi = well_hw(px)
        hf = max(0.2, hull_hb(px, zf) - DECK_INSET)
        rows.append((yb(px), zb(zt), zb(zf), ho, hi, hf))
    V = lambda x, y, z: hbm.verts.new((x, y, z))
    UPV, DN = Vector((0, 0, 1)), Vector((0, 0, -1))
    for (y0, t0, f0, ho0, hi0, hf0), (y1, t1, f1, ho1, hi1, hf1) in zip(rows, rows[1:]):
        if CAMBER:                                                                                # cambered floor
            px0_, px1_ = y0 / SK + X_MID_PX, y1 / SK + X_MID_PX
            xs0_, xs1_ = np.linspace(-hf0, hf0, 9), np.linspace(-hf1, hf1, 9)
            for k_ in range(8):
                hull_face([V(xs0_[k_], y0, f0 + camber_at(px0_, xs0_[k_], f0 + WL)), V(xs0_[k_ + 1], y0, f0 + camber_at(px0_, xs0_[k_ + 1], f0 + WL)),
                           V(xs1_[k_ + 1], y1, f1 + camber_at(px1_, xs1_[k_ + 1], f1 + WL)), V(xs1_[k_], y1, f1 + camber_at(px1_, xs1_[k_], f1 + WL))], 3, UPV)
        else:
            hull_face([V(-hf0, y0, f0), V(hf0, y0, f0), V(hf1, y1, f1), V(-hf1, y1, f1)], 3, UPV)        # floor
        for s in (-1, 1):
            hull_face([V(s * hi0, y0, t0), V(s * ho0, y0, t0), V(s * ho1, y1, t1), V(s * hi1, y1, t1)], 3, UPV)
            hull_face([V(s * hi0, y0, t0 - GT), V(s * (ho0 + 0.3), y0, t0 - GT), V(s * (ho1 + 0.3), y1, t1 - GT),
                       V(s * hi1, y1, t1 - GT)], 0, DN)                                            # underside
            hull_face([V(s * hi0, y0, t0), V(s * hi0, y0, t0 - GT), V(s * hi1, y1, t1 - GT), V(s * hi1, y1, t1)],
                      0, Vector((-s, 0, 0)))                                                       # inner edge
    for (y, t, f_, ho, hi, hf), want, pxe in ((rows[0], Vector((0, 1, 0)), a), (rows[-1], Vector((0, -1, 0)), b)):
        if not CAMBER:
            hull_face([V(-hf, y, f_), V(hf, y, f_), V(hf, y, t), V(-hf, y, t)], 5, want)          # bulkhead: red paint
            continue
        # with camber the forecastle / quarterdeck end rises to the centre line over the flat gangways: the bulkhead's
        # top follows that end row of deck_strip point for point, else a slot up to the camber high opened under the
        # deck end (and over the gangways' ends) - seen through to the water (2026-12-12)
        zk = deck_top(pxe); h_ = max(0.1, hull_hb(pxe, zk) - DECK_INSET); w_ = max(hf, h_)
        xs_ = [-w_] + list(np.linspace(-h_, h_, 9)) + [w_]
        tops = [t + camber_at(pxe, x_, zk) for x_ in xs_]
        hull_face([V(-w_, y, f_), V(w_, y, f_), V(w_, y, t), V(-w_, y, t)], 5, want)              # bulkhead: red paint
        for k_ in range(len(xs_) - 1):                  # over it the deck end's edge, dark like the gangways' edges
            if xs_[k_ + 1] - xs_[k_] < 1e-4 or max(tops[k_], tops[k_ + 1]) - t < 1e-4: continue
            q_ = [V(xs_[k_ + 1], y, tops[k_ + 1])] if tops[k_ + 1] - t > 1e-4 else []
            q_ += [V(xs_[k_], y, tops[k_])] if tops[k_] - t > 1e-4 else []
            hull_face([V(xs_[k_], y, t), V(xs_[k_ + 1], y, t)] + q_, 0, want)
if WELL:
    deck_strip(stem_px(top_z(HEAD_X)) + 3, WELL[0])
    deck_strip(WELL[1], stern_px(top_z(stern_px(15))) - 3)
    well_deck()
    gw_ = [hull_hb(px_, deck_top(px_)) - 0.36 - well_hw(px_) for px_ in range(WELL[0], WELL[1], 10)]
    print(f"[well] px {WELL[0]}-{WELL[1]}  lift {lift_at((WELL[0] + WELL[1]) / 2):.2f} m  half-width {min(well_hw(px_) for px_ in range(WELL[0], WELL[1], 10)):.2f}  gangways {min(gw_):.2f}-{max(gw_):.2f} m")
else:
    deck_strip(stem_px(top_z(HEAD_X)) + 3, stern_px(top_z(stern_px(15))) - 3)

# ---------------------------------------------------------------- head knee (from keel outline)
pts_top, pts_bot = [], []
for col in range(min(KCOLS) + 1, 200, 3):
    if col in KCOLS:
        t_, b_ = KCOLS[col]
        if stem_px((KB - b_) * SK) > col - 6:
            pts_top.append((col, t_)); pts_bot.append((col, b_))
outline = pts_top + list(reversed(pts_bot))
vs_a = [hbm.verts.new((-0.25, yb(c), zb((KB - y) * SK))) for c, y in outline]
vs_b = [hbm.verts.new((0.25, yb(c), zb((KB - y) * SK))) for c, y in outline]
fa = hbm.faces.new(vs_a); fb = hbm.faces.new(list(reversed(vs_b)))
fa.material_index = fb.material_index = 0
for i in range(len(outline)):
    j = (i + 1) % len(outline)
    f = hbm.faces.new([vs_a[i], vs_b[i], vs_b[j], vs_a[j]]); f.material_index = 0
knee_faces = [fa, fb] + [f for v in vs_a for f in v.link_faces if f not in (fa, fb)]
bmesh.ops.recalc_face_normals(hbm, faces=list(set(knee_faces)))
for f in (fa, fb):
    for l in f.loops: l[huv].uv = (l.vert.co.y / 3, l.vert.co.z / 3)

# ---------------------------------------------------------------- gun ports, lids, cannons
def surface_frame(px, z, side):
    h = hull_hb(px, z)
    d = 2.0
    hy = (hull_hb(px + d, z) - hull_hb(px - d, z)) / (2 * d * SK)
    hz = (hull_hb(px, z + 0.15) - hull_hb(px, z - 0.15)) / 0.3
    n = Vector((side, -hy, -hz)).normalized()
    t = Vector((0, 1, 0)); t = (t - n * t.dot(n)).normalized()
    up = n.cross(t) if n.cross(t).z > 0 else t.cross(n)
    return Vector((side * h, yb(px), zb(z))), n, t, up

cannons = []; PORT_CUTS = []
for row in P["ports"]:
    w, hgt = row["size"]
    for k, (px, z) in enumerate(port_points(row)):
        if "above_deck" in row: z = deck_kz(px) + row["above_deck"]   # ports cut to suit the guns on a rising deck
        if z + hgt / 2 + row.get("top_margin", 0.2) > top_z(px):     # (frieze ports cut close under the cap rail)
            continue
        ep_ = P.get("hull_details", {}).get("entry_steps")
        if ep_ and row["row"] == ep_.get("replaces_row") and abs(px - ep_["px"]) < 25:
            continue                                  # the entry port takes this gun port's place
        open_ = 0.2 < zb(z) - zb(deck_kz(px)) < 1.5
        for side, sname in ((1, "L"), (-1, "R")):
            p, nrm, tan, up = surface_frame(px, z, side)
            # seen from the open deck: cut right through; on the closed gun decks: a black recess with a back wall
            PORT_CUTS.append((p, nrm, tan, up, w, hgt, not open_))
            if row["row"] in P.get("port_lid_rows", ["Lower", "Middle"]):
                # lid hinged at the top edge, raised: black paint outside, red inside
                ang = math.radians(row.get("lid_angle", 100))
                hinge = p + nrm * 0.06 + up * (hgt / 2)
                dirv = (up * -math.cos(ang) + nrm * math.sin(ang)).normalized()
                thick = dirv.cross(tan).normalized()
                if thick.dot(nrm) < 0: thick = -thick                  # +thick = the painted outside
                c_ = hinge + dirv * (hgt / 2)
                add_box(hbm, huv, c_ + thick * 0.035, thick, tan, dirv, 0.07, w * 1.05, hgt * 1.05, 0)
                add_box(hbm, huv, c_ - thick * 0.035, thick, tan, dirv, 0.07, w * 1.0, hgt * 1.0, 5)
            cannons.append((sname, row["row"], k + 1, p, nrm, tan, up))

PRB = bmesh.new(); PRUV = PRB.loops.layers.uv.new()   # port linings: own object, kept out of the hidden-face cull
# open ports: bisect the planking and bulwark round the opening, drop what is inside, line the sides red
def port_uv(f):
    """Port box planks along V as on the shell (U up; (y + x, z) stood them on end and made chevrons)."""
    n_ = f.normal
    for l in f.loops:
        co = l.vert.co
        l[PRUV].uv = ((co.x / 1.5, co.y / 1.5) if abs(n_.z) > 0.7 else
                      (co.z / 1.5, co.y / 1.5) if abs(n_.x) >= abs(n_.y) else (co.z / 1.5, co.x / 1.5))
for p, nrm, tan, up, w, hgt, closed in PORT_CUTS:
    def near(f):
        d_ = f.calc_center_median() - p
        return f.material_index != 3 and -0.9 < d_.dot(nrm) < 0.4 and abs(d_.dot(tan)) < w + 0.6 and abs(d_.dot(up)) < hgt + 0.6
    for co_, no_ in ((p + tan * (w / 2), tan), (p - tan * (w / 2), tan), (p + up * (hgt / 2), up), (p - up * (hgt / 2), up)):
        fs = [f for f in hbm.faces if near(f)]
        geom = list({v for f in fs for v in f.verts}) + list({e for f in fs for e in f.edges}) + fs
        bmesh.ops.bisect_plane(hbm, geom=geom, plane_co=co_, plane_no=no_)
    dead = []
    for f in hbm.faces:
        if not near(f): continue
        d_ = f.calc_center_median() - p
        if abs(d_.dot(tan)) < w / 2 - 0.002 and abs(d_.dot(up)) < hgt / 2 - 0.002: dead.append(f)
    bmesh.ops.delete(hbm, geom=dead, context="FACES")
    # lining: four boards round the opening, from just outside the planking to the side's inner face (the side is
    # 0.35 m thick: at 0.75 m every open port stood a red box 0.4 m into the deck - the user, 2026-12-18)
    o_, i_ = p + nrm * 0.04, p - nrm * (0.6 if closed else 0.37)
    cs = [(-1, -1), (1, -1), (1, 1), (-1, 1)]
    ring = lambda c: [c + tan * (a * w / 2) + up * (b * hgt / 2) for a, b in cs]
    ro, ri = ring(o_), ring(i_)
    for k in range(4):
        vs = [PRB.verts.new(v) for v in (ro[k], ro[(k + 1) % 4], ri[(k + 1) % 4], ri[k])]
        f = PRB.faces.new(vs); f.material_index = 4 if closed else 5; f.normal_update()
        if f.normal.dot(p - f.calc_center_median()) < 0: f.normal_flip()
        port_uv(f)
    if closed:                                            # back of the recess: the dark of the gun deck
        f = PRB.faces.new([PRB.verts.new(v) for v in ri]); f.material_index = 4; f.normal_update()
        if f.normal.dot(nrm) < 0: f.normal_flip()
        port_uv(f)
PORT_LINING = PRB
print(f"[ports] {sum(1 for c in PORT_CUTS if not c[-1])} ports cut open, {sum(1 for c in PORT_CUTS if c[-1])} recessed")

# ---------------------------------------------------------------- stern windows
z_rows = [] if P.get("hull_details", {}).get("stern", {}).get("transom") else [10.9, 13.0, 15.0]
for zr in z_rows:
    if zr + 0.8 > TP["taffrail_z"]: continue
    hbz = hb_stern(zr) * 0.8
    nwin = max(3, int(2 * hbz / 1.6))
    for i in range(nwin):
        xw = -hbz + (2 * hbz) * (i + 0.5) / nwin
        y = yb(stern_px(zr)) + 0.02
        c = Vector((xw, y, zb(zr)))
        add_box(hbm, huv, c, Vector((1, 0, 0)), Vector((0, 1, 0)), Vector((0, 0, 1)), 1.1, 0.25, 1.3, 1)   # ochre frame
        add_box(hbm, huv, c + Vector((0, 0.06, 0)), Vector((1, 0, 0)), Vector((0, 1, 0)), Vector((0, 0, 1)), 0.85, 0.25, 1.05, 6)

root = bpy.data.objects.new(P["name"], None)
coll.objects.link(root)
hull = new_obj("Hull", hbm, HULL_MATS, parent=root)
new_obj("PortLining", PORT_LINING, HULL_MATS, parent=root)

# ---------------------------------------------------------------- rudder (pivot: top of the hinge)
rb = bmesh.new(); ruv = rb.loops.layers.uv.new()
RUD = P.get("rudder", {})
z_top_r = RUD.get("pivot_z", WL + 3.0)     # measured: where the rudder head enters the counter (shape, Ajax)
post_y = yb(SN["post_px_x"])
rverts = [(0, 0), (0, -z_top_r), (2.6, -z_top_r), (1.5, 0)]   # (aft, down) from pivot
if RUD.get("outline"): rverts = [tuple(v) for v in RUD["outline"]]   # (Ajax: a narrow head above the water)
if RUD.get("profile"):   # the drawn outline [[keel px, z], ...] (shape.rudder) -> (aft, down) from the pivot
    rverts = [((px_ - SN["post_px_x"]) * SK - 0.15, z_ - z_top_r) for px_, z_ in RUD["profile"]]
fa = [rb.verts.new((-0.22, a, d)) for a, d in rverts]
fb = [rb.verts.new((0.22, a, d)) for a, d in rverts]
rb.faces.new(fa); rb.faces.new(list(reversed(fb)))
for i in range(len(rverts)):              # (was range(4): an outline of more corners lost its other sides)
    j = (i + 1) % len(rverts)
    rb.faces.new([fa[i], fb[i], fb[j], fa[j]])
bmesh.ops.recalc_face_normals(rb, faces=rb.faces)
for f in rb.faces:
    for l in f.loops: l[ruv].uv = (l.vert.co.y / 3, l.vert.co.z / 3)
for d_ in RUD.get("straps", []):   # pintle straps (iron) on both faces, from the fore edge aft
    for sx_ in (-1, 1):
        add_box(rb, ruv, (sx_ * 0.235, RUD.get("strap_len", 0.8) / 2 - 0.1, -d_), Vector((1, 0, 0)), Vector((0, 1, 0)), Vector((0, 0, 1)),
                0.03, RUD.get("strap_len", 0.8), 0.1, 1, 2.0)
new_obj("Rudder", rb, ["HullBlack", "Iron"] if RUD.get("straps") else ["HullBlack"], parent=root, loc=(0, post_y + 0.15, zb(z_top_r)))

# ---------------------------------------------------------------- cannons
def cannon_bm(L, r0, r1, drop=None):
    """drop: height of the barrel axis above the deck it stands on (None = default carriage)."""
    bm = spar_bm(L, [r0, r0 * 0.92, r1 * 1.05, r1], segs=10, along="X", start=-0.4)
    cuv = bm.loops.layers.uv.active
    for f in bm.faces: f.material_index = 0
    zb_, zt_ = (-0.695, -0.145) if drop is None else (-drop, -r0 * 0.5)
    add_box(bm, cuv, (-0.1, 0, (zb_ + zt_) / 2), Vector((1, 0, 0)), Vector((0, 1, 0)), Vector((0, 0, 1)), 1.4, 1.0, zt_ - zb_, 1)
    for sx in (-0.55, 0.45):   # trucks (wheels)
        add_box(bm, cuv, (sx, 0, zb_ + 0.15), Vector((1, 0, 0)), Vector((0, 1, 0)), Vector((0, 0, 1)), 0.32, 1.12, 0.3, 1)
    return bm
CANNONS = []; GUNS_OPEN = []; GUN_ISSUES = []
GUN = {"Lower": (3.0, 0.3, 0.2), "Middle": (2.9, 0.28, 0.19), "Upper": (2.7, 0.25, 0.17), "Quarter": (2.0, 0.21, 0.15)}
GUN.update({k: tuple(v) for k, v in P.get("guns", {}).items()})   # barrel length, breech and muzzle radius per row
# Open guns use the Aleksandr frigate's carriage. Enclosed guns use only our turned barrel and bore.
# Each variant shares one mesh, scaled to the row's barrel length.
GUN_LIB = os.path.join(os.path.dirname(os.path.abspath(__file__)), "assets", "AleksandrCannon.blend")
with bpy.data.libraries.load(GUN_LIB, link=False) as (lib_src, lib_dst):
    lib_dst.objects = ["AleksandrCannon"]
GUN_FULL = lib_dst.objects[0]
GUN_LITE = bpy.data.meshes.new("AleksandrCannonLite")
GUN_LITE.materials.append(next(m for m in GUN_FULL.data.materials if m and "CannonMetal" in m.name))
# Victory's guns: black iron barrels, hemp-coloured tackle (tint multiplied over the frigate's textures)
GUN_TINT = {"CannonMetal": (0.28, 0.27, 0.27), "CannonRope": (0.62, 0.52, 0.38), "CannonRope_Holder": (0.62, 0.52, 0.38)}
for gm in {m for m in GUN_FULL.data.materials if m}:
    tint = next((t for k, t in GUN_TINT.items() if gm.name.split(".")[0].endswith(k)), None)
    if not tint or not gm.use_nodes: continue
    nt = gm.node_tree; bsdf = next((n for n in nt.nodes if n.type == "BSDF_PRINCIPLED"), None)
    if not bsdf: continue
    if not bsdf.inputs["Base Color"].links:
        bsdf.inputs["Base Color"].default_value = (*tint, 1); continue
    src_ = bsdf.inputs["Base Color"].links[0].from_socket
    mix = nt.nodes.new("ShaderNodeMix"); mix.data_type = "RGBA"; mix.blend_type = "MULTIPLY"
    mix.inputs["Factor"].default_value = 1.0; mix.inputs[7].default_value = (*tint, 1)
    nt.links.new(src_, mix.inputs[6]); nt.links.new(mix.outputs[2], bsdf.inputs["Base Color"])
GUN_LEN, GUN_DROP = GUN_FULL["barrel_length"], GUN_FULL["drop"]
# the frigate's breeching rope and its ring bolts are set for a gun run in: with ours run out they would poke through
# the side, so they go (side tackles to our own ring bolts are added with the deck dressing)
_gb = bmesh.new(); _gb.from_mesh(GUN_FULL.data)
_rope = {i for i, m in enumerate(GUN_FULL.data.materials) if m and "CannonRope" in m.name}
bmesh.ops.delete(_gb, geom=[f for f in _gb.faces if f.material_index in _rope], context="FACES")
_gb.to_mesh(GUN_FULL.data); _gb.free()
# Our own turned barrel instead of the frigate's: its low-poly barrel flared into a trumpet at the muzzle with a knife
# edge (feedback 2026-12-08: "the metal is a pixel thick, you could cut yourself"). Lathe profile in the library's
# units (bore axis = local X from the breech, barrel_length 2.38): cascabel, base and reinforce rings, the chase,
# a muzzle swell with a 12 cm thick face and a dark bore (GunBore) half a metre deep. UVs on the iron part of the
# CannonMetal texture (its left 2/3 is plain cast iron).
BARREL_PROFILE = [(-0.25, 0.0), (-0.23, 0.06), (-0.16, 0.05), (-0.1, 0.09), (-0.03, 0.2), (0.0, 0.252),
                  (0.07, 0.252), (0.08, 0.234), (0.9, 0.214), (0.91, 0.226), (0.95, 0.226), (0.96, 0.206),
                  (1.3, 0.196), (1.31, 0.208), (1.34, 0.208), (1.35, 0.188), (2.15, 0.165), (2.3, 0.205),
                  (2.38, 0.212), (2.385, 0.2), (2.385, 0.092), (2.0, 0.092), (2.0, 0.0)]
BORE_FROM = 20                                  # band index where the bore (GunBore) starts (band 19 = the iron muzzle face)
material("GunBore", color=(0.015, 0.014, 0.013), rough=0.9)

def closed_barrel_limit(port_depth, axis_dot_normal, barrel_scale, radial_scale):
    # Recess back is 0.60 m behind the port, plus 0.10 m of clearance. A 26° cone covers
    # 12.5° traverse, 19° elevation and the muzzle's brief rise at the shot. Recoil slides inward.
    tilt = math.radians(26)
    angle = math.acos(max(0.0, min(1.0, axis_dot_normal)))
    forward = math.cos(max(0.0, angle - tilt))
    radial = math.sin(min(math.pi / 2, angle + tilt))
    return (port_depth - 0.70 - 0.252 * radial_scale * radial) / (barrel_scale * forward)

def turned_barrel(me, cut=None):
    bm_ = bmesh.new(); bm_.from_mesh(me)
    uvl = bm_.loops.layers.uv.active or bm_.loops.layers.uv.new()
    mi_ = next(i for i, m in enumerate(me.materials) if m and "CannonMetal" in m.name)
    bmesh.ops.delete(bm_, geom=[f_ for f_ in bm_.faces if f_.material_index == mi_], context="FACES")
    if "GunBore" not in [m.name for m in me.materials if m]: me.materials.append(MATS["GunBore"])
    bi_ = [m.name for m in me.materials].index("GunBore")
    profile = BARREL_PROFILE.copy()
    start = 0
    if cut is not None and cut > profile[0][0]:
        start = next(i for i, (x_, _) in enumerate(profile) if x_ > cut) - 1
        x0, r0_ = profile[start]; x1, r1_ = profile[start + 1]
        profile[start] = (cut, r0_ + (r1_ - r0_) * (cut - x0) / (x1 - x0))
    SEG = 12; rings = [None] * start
    for x_, r_ in profile[start:]:
        if r_ == 0.0: rings.append([bm_.verts.new((x_, 0, 0))]); continue
        rings.append([bm_.verts.new((x_, r_ * math.cos(2 * math.pi * k / SEG), r_ * math.sin(2 * math.pi * k / SEG))) for k in range(SEG)])
    vacc = [0.0]
    for (x0, r0_), (x1, r1_) in zip(BARREL_PROFILE, BARREL_PROFILE[1:]): vacc.append(vacc[-1] + math.hypot(x1 - x0, r1_ - r0_))
    if cut is not None and cut > BARREL_PROFILE[0][0]:
        vacc[start] += math.dist(profile[start], BARREL_PROFILE[start])
        cap = bm_.faces.new(list(reversed(rings[start])))
        cap.material_index = mi_
        for l_ in cap.loops:
            l_[uvl].uv = (0.33 + l_.vert.co.y, vacc[start] / 3.0 + l_.vert.co.z)
    for i in range(start, len(rings) - 1):
        A, B = rings[i], rings[i + 1]; mat_ = bi_ if i >= BORE_FROM else mi_
        for k in range(SEG):
            k2 = (k + 1) % SEG
            vs_ = ([A[0], B[k2], B[k]] if len(A) == 1 else [A[k], A[k2], B[0]] if len(B) == 1 else [A[k], A[k2], B[k2], B[k]])
            f_ = bm_.faces.new(vs_); f_.material_index = mat_
            # smooth round, flat on the shoulders of the rings and the muzzle face (hard edges there)
            f_.smooth = abs(profile[i][0] - profile[i + 1][0]) > 1e-4
            for l_ in f_.loops:
                kk = next((j for j in range(SEG) if (len(A) > 1 and l_.vert is A[j]) or (len(B) > 1 and l_.vert is B[j])), k)
                if kk == 0 and k == SEG - 1: kk = SEG
                ii = i if (l_.vert in A) else i + 1
                l_[uvl].uv = (0.02 + 0.62 * kk / SEG, vacc[ii] / 3.0)
    bmesh.ops.recalc_face_normals(bm_, faces=[f_ for f_ in bm_.faces if f_.material_index in (mi_, bi_)])
    bm_.to_mesh(me); bm_.free()
turned_barrel(GUN_FULL.data)
ROW_H = {r["row"]: r["size"][1] for r in P["ports"]}
full_guns = 0
closed_cut = 0.9   # retain the forward reinforce ring even if all the ports would allow a shorter gun
for sname, rname, k, p, nrm, tan, up in cannons:
    L, r0, r1 = GUN[rname]
    sc = L / GUN_LEN
    nh = Vector((nrm.x, nrm.y, 0)).normalized()     # horizontal: tumblehome must not sink the gun
    side = 1 if sname == "L" else -1
    yaw = 0.0 if side > 0 else math.pi
    ax_ = Vector((math.cos(yaw), math.sin(yaw), 0))
    gpx = p.y / SK + X_MID_PX
    deck_here = zb(deck_kz(gpx))
    if CAMBER:                                      # (the deck under the gun, not on the centre line)
        dz_ = deck_kz(gpx) - camber_at(gpx, 0.0, deck_kz(gpx))
        deck_here += camber_at(gpx, abs(p.x) - 1.2, dz_) - camber_at(gpx, 0.0, dz_)
    open_deck = 0.2 < p.z - deck_here < 1.5         # the open deck right below: trucks stand on it
    # A gun on a gangway over the well stands on the upper deck. Keep its authored port height.
    on_gangway = in_well(gpx) and rname == WELL_CFG.get("gangway_gun_row")
    gun_mesh = GUN_FULL.data if open_deck or on_gangway else GUN_LITE
    if open_deck or on_gangway: full_guns += 1
    if open_deck:                                   # trucks on the deck, the bore kept inside the port opening
        lim = ROW_H[rname] / 2 - 0.12
        want = deck_here + GUN_DROP * sc * P.get("gun_height_scale", {}).get(rname, 1.0)
    # bore on the port's centre line, muzzle run out well clear of the port (the port box stands 0.25 proud)
    # the bore goes through the port's centre (at the bow the side is raked, so not along the port normal)
    breech = p + ax_ * (0.85 / max(0.3, ax_.dot(nh))) - ax_ * L
    breech.z = p.z if not open_deck else max(p.z - lim, min(p.z + lim, want))
    # (gun_height_scale: a lower carriage where the drawn ports sit low over their deck - HMS Ajax's battery)
    sz = sc * P.get("gun_height_scale", {}).get(rname, 1.0)
    if gun_mesh == GUN_LITE:
        closed_cut = min(closed_cut, closed_barrel_limit((p - breech).dot(nrm), ax_.dot(nrm), sc, max(sc, sz)))
    name = f"Cannon_{sname}_{rname}_{k:02d}"
    ob = bpy.data.objects.new(name, gun_mesh)
    coll.objects.link(ob)
    ob.parent = root
    ob.location = breech; ob.rotation_euler = (0, 0, yaw); ob.scale = (sc, sc, sz)
    CANNONS.append((name, "Port" if side > 0 else "Starboard", breech, breech + ax_ * L, r1))
    if open_deck: GUNS_OPEN.append((breech.copy(), ax_, L, p.copy(), deck_here))
    # sanity: the bore passes through the port opening, the muzzle is outboard, an open-deck gun stands on its deck
    rw = next(r_["size"][0] for r_ in P["ports"] if r_["row"] == rname)
    t_hit = (p - breech).dot(nrm) / ax_.dot(nrm)
    hit = breech + ax_ * t_hit - p
    muzzle = breech + ax_ * L
    bad = []
    if abs(hit.dot(tan)) > rw / 2 - r0 or abs(hit.dot(up)) > ROW_H[rname] / 2 - r0 * 0.8: bad.append(f"bore off the port ({hit.dot(tan):.2f}, {hit.dot(up):.2f})")
    if abs(muzzle.x) < hull_hb(muzzle.y / SK + X_MID_PX, muzzle.z + WL) + 0.1: bad.append("muzzle inside the hull")
    if open_deck and abs(breech.z - want) > 0.05: bad.append(f"trucks {breech.z - want:+.2f} m off the deck")
    if open_deck and in_well(gpx) and breech.z + r0 > zb(deck_top(gpx)) - 0.08: bad.append("breech under the gangway")
    if bad: GUN_ISSUES.append(f"{name}: " + "; ".join(bad))

turned_barrel(GUN_LITE, cut=closed_cut)
print(f"[guns] {len(CANNONS)} guns, {full_guns} on open decks, {len(GUN_ISSUES)} issues; closed barrels start at {closed_cut:.3f}")
for g_ in GUN_ISSUES: print("  [gun]", g_)

# ---------------------------------------------------------------- masts, yards, furled sails, shrouds
M = P["masts"]
KIT = P.get("kit_scale", 0.078)  # spar sizes in kit mm -> m (Victory: 1:78); 1.0 = given in metres

def taper(dmax, dmin, n=5):
    return [(dmax + (dmin - dmax) * i / (n - 1)) * KIT / 2 for i in range(n)]

YARDS = []
def yard_obj(name, spec, parent, loc, mast=None):
    L = spec[0] * KIT; r0 = spec[1] * KIT / 2; r1 = spec[2] * KIT / 2
    radii = [r1, (r0 + r1) / 2, r0 * 0.95, r0, r0 * 0.95, (r0 + r1) / 2, r1]
    bm = spar_bm(L, radii, segs=8, along="X", start=-L / 2)
    yuv = bm.loops.layers.uv.active
    sag = min(0.95, 0.35 + 0.03 * L)
    for s in (-1, 1):
        pts = [Vector((s * (0.4 + (L / 2 - 0.9) * t), 0.25, -sag + 0.25 * (1 - math.sin(math.pi * t)) - 0.25))
               for t in (i / 8 for i in range(9))]
        path_into(bm, pts, 0.03, mi=1)                                   # footrope
        for i in (3, 6):
            rope_into(bm, Vector((pts[i].x, 0.05, -r0)), pts[i], 0.025, mi=1)   # stirrups
        add_box(bm, yuv, (s * (L / 2 - 0.35), 0, -r1 - 0.15), Vector((1, 0, 0)), Vector((0, 1, 0)), Vector((0, 0, 1)),
                0.2, 0.16, 0.3, 0, 2.0)                                  # yard-arm block
    y = new_obj(name, bm, ["YardWood", "Rope"], parent=parent, loc=loc)
    YARDS.append((y, L, mast))
    # furled sail on top of the yard: canvas bunched between gaskets
    sl = L * 0.82; sr = max(0.18, 0.55 * (L / 32))
    new_obj(name.replace("Yard_", "Sail_"), furl_bm(sl, sr), ["Sail", "Gasket"], parent=y, loc=(0, 0.2, r0 * 0.2 + sr * 0.55))
    return y

def furl_bm(sl, sr, gap=1.1, segs=12):
    """Furled canvas along X: fat in the middle, bulging between gaskets, slightly flattened; gaskets = material 1."""
    bm = bmesh.new(); uv = bm.loops.layers.uv.new()
    n = max(8, int(sl / 0.22))
    rings = []
    for i in range(n + 1):
        t = i / n; x = -sl / 2 + sl * t
        r = sr * (0.45 + 0.55 * math.sin(math.pi * t) ** 0.6) * (0.9 + 0.12 * abs(math.sin(math.pi * x / gap)))
        ring = []
        for k in range(segs):
            a = 2 * math.pi * k / segs
            wob = 1 + 0.06 * math.sin(3 * a + 1.7 * x)          # folds
            ring.append(bm.verts.new((x, r * wob * math.cos(a), 0.8 * r * wob * math.sin(a))))
        rings.append(ring)
    for i in range(n):
        for k in range(segs):
            k2 = (k + 1) % segs
            f = bm.faces.new([rings[i][k], rings[i][k2], rings[i + 1][k2], rings[i + 1][k]])
            for l, (uu, vv) in zip(f.loops, [(k, i), (k + 1, i), (k + 1, i + 1), (k, i + 1)]):
                l[uv].uv = (uu / segs, vv * sl / n / 2)
    bm.faces.new(list(reversed(rings[0]))); bm.faces.new(rings[-1])
    for f in bm.faces: f.material_index = 0
    xg = -sl / 2 + gap * 0.5
    while xg < sl / 2 - 0.3:
        t = (xg + sl / 2) / sl
        r = sr * (0.45 + 0.55 * math.sin(math.pi * t) ** 0.6) * 0.95 + 0.03
        pts = [Vector((xg, r * math.cos(2 * math.pi * k / 10), 0.8 * r * math.sin(2 * math.pi * k / 10))) for k in range(11)]
        path_into(bm, pts, 0.03, mi=1)
        xg += gap
    return bm

def rope_bm(a, b, r=0.05):
    a, b = Vector(a), Vector(b)
    d = b - a; L = d.length
    bm = spar_bm(L, [r, r], segs=4, along="Z", cap=False)
    rot = d.to_track_quat("Z", "Y").to_matrix().to_4x4()
    bm.transform(Matrix.Translation(a) @ rot)
    return bm

ROPE_LAY = 0.25     # m of rope per texture tile along it (the strands of Rope_01 show their lay)
def rope_into(bm_, a, b, r=0.03, segs=3, mi=0, v0=None):
    """Thin closed-side rope segment added straight into bm_ (faces oriented outward). Smooth shaded (a round rope,
    not a three-sided prism) and UV-mapped: U round it, V along it from v0 (metres; None = from 0 at a)."""
    a, b = Vector(a), Vector(b); t = (b - a).normalized()
    u = t.cross(Vector((0, 0, 1)))
    if u.length < 1e-3: u = t.cross(Vector((1, 0, 0)))
    u.normalize(); w = t.cross(u)
    offs = [(u * math.cos(2 * math.pi * s / segs) + w * math.sin(2 * math.pi * s / segs)) * r for s in range(segs)]
    ra = [bm_.verts.new(a + o) for o in offs]; rb_ = [bm_.verts.new(b + o) for o in offs]
    uvl = bm_.loops.layers.uv.active or bm_.loops.layers.uv.new()
    va = (v0 or 0.0) / ROPE_LAY; vb = va + (b - a).length / ROPE_LAY
    for s in range(segs):
        s2 = (s + 1) % segs
        f = bm_.faces.new([ra[s], ra[s2], rb_[s2], rb_[s]]); f.normal_update()
        flip = f.normal.dot(offs[s] + offs[s2]) < 0
        if flip: f.normal_flip()
        f.material_index = mi; f.smooth = True
        uu = {ra[s]: (s / segs, va), ra[s2]: ((s + 1) / segs, va), rb_[s2]: ((s + 1) / segs, vb), rb_[s]: (s / segs, vb)}
        for l_ in f.loops: l_[uvl].uv = uu[l_.vert]

def path_into(bm_, pts, r=0.03, mi=0):
    v_ = 0.0
    for i in range(len(pts) - 1):
        rope_into(bm_, pts[i], pts[i + 1], r, mi=mi, v0=v_)
        v_ += (Vector(pts[i + 1]) - Vector(pts[i])).length

def flemish_into(bm_, c, R=0.32, r=0.026, mi=0, turns=None):
    """A rope flaked down in a flat spiral (Flemish coil), lying on the deck at c."""
    c = Vector(c); turns = turns or max(3, int(R / (2.1 * r)))
    n = turns * 14; pts = []
    for i in range(n + 1):
        t = i / n; a = 2 * math.pi * turns * t + c.x * 7
        rr = R - (R - 0.05) * t
        pts.append(c + Vector((rr * math.cos(a), rr * math.sin(a), r * 0.8)))
    path_into(bm_, pts, r, mi=mi)
    path_into(bm_, [pts[0], pts[0] + Vector((0.25, 0.12, 0)), pts[0] + Vector((0.45, 0.05, 0))], r, mi=mi)   # loose end

def bm_merge(dst, src):
    me = bpy.data.meshes.new("tmp"); src.to_mesh(me); src.free(); dst.from_mesh(me); bpy.data.meshes.remove(me)

def deadeye_bm(c, mi, r=0.2):
    """Round deadeye: a thick wooden disc with rounded rim, face across the ship (axis X), centred at c."""
    bm = spar_bm(0.14, [r * 0.8, r, r, r * 0.8], segs=8, along="X", start=-0.07)
    for f in bm.faces: f.material_index = mi
    bm.transform(Matrix.Translation(Vector(c)))
    return bm

RAT = P.get("ratlines")
masts = {}
# optional per-mast measurements (metres; MECHANICS.md M13): "doubling" [lower, top], "cap" / "topmast_cap" [fore-aft,
# athwart, height], "top_platform" [athwart, fore-aft], "crosstrees" [athwart, fore-aft], "shrouds" [lower, top,
# topgallant], "channel" [x0 px, x1 px, z of its top, out from the side]; null or absent -> the old proportions
def mopt(m, key, i=None, default=None):
    v = m.get(key)
    if v is None: return default
    if i is None: return v
    return v[i] if i < len(v) and v[i] is not None else default
def chan_z(mname):
    """Keel height of the top of a mast's channel (its deadeyes stand on it)."""
    c = mopt(M[mname], "channel", 2)
    return c if c is not None else top_z(M[mname]["x_px"]) - CH_BELOW - 0.03
def shroud_px(mname, n):
    """Keel px of the lower shrouds' chain plates: spread over the measured channel, or 22 px apart as before."""
    m = M[mname]; c = m.get("channel")
    if c and c[0] is not None and c[1] is not None:
        a, b = sorted(c[:2]); a += 0.3 / SK; b -= 0.3 / SK
        return [a + (b - a) * i / max(1, n - 1) for i in range(n)]
    return [m["x_px"] - 40 + i * 22 for i in range(n)]
for mname in ("Fore", "Main", "Mizzen"):
    m = M[mname]
    px = m["x_px"]
    deck_z = deck_kz(px) if SH.get("absolute_lines") else deck_top(px)   # (camber: the centre line)
    rake = math.radians(m["rake"])
    L1 = m["lower"][0] * KIT; L2 = m["top"][0] * KIT; L3 = m["tgallant"][0] * KIT
    heel = m["heel_z"]
    # lower mast: origin at the deck, mesh starts below at the heel
    base = Vector((0, yb(px), zb(deck_z)))
    rot = (-rake, 0, 0)
    below = deck_z - heel
    lower = new_obj(f"Mast_{mname}", spar_bm(L1, taper(m["lower"][1], m["lower"][2], n=max(5, int(L1 / 1.0))), segs=12, start=-below),
                    ["MastOchre"], parent=root, loc=base, rot=rot)
    head1 = L1 - below
    dbl1 = mopt(m, "doubling", 0, 0.13 * L1)
    hoops = bmesh.new(); hoops.loops.layers.uv.new()
    rs_l = taper(m["lower"][1], m["lower"][2], n=max(5, int(L1 / 1.0))); zs_l = [-below + L1 * i / (len(rs_l) - 1) for i in range(len(rs_l))]
    zz = 1.6
    while zz < head1 - dbl1 - 0.8:
        r_ = float(np.interp(zz, zs_l, rs_l)) + 0.035
        bm_merge(hoops, spar_bm(0.16, [r_, r_], segs=12, start=zz - 0.08))
        zz += 1.5
    HOOPS = hoops
    new_obj(f"Hoops_{mname}", HOOPS, ["YardWood"], parent=lower)
    # top platform
    yard_course = m["yards"][0][0] * KIT
    tb = bmesh.new(); tuv = tb.loops.layers.uv.new()
    TW, TL = mopt(m, "top_platform", 0, 0.21 * yard_course), mopt(m, "top_platform", 1, 0.15 * yard_course)
    add_box(tb, tuv, (0, 0.4, 0), Vector((1, 0, 0)), Vector((0, 1, 0)), Vector((0, 0, 1)), TW, TL, 0.3, 0, 2)
    ya = 0.4 + TL / 2 - 0.1                                           # aft edge: rail on stanchions
    nst = 7
    for i in range(nst):
        x_ = -TW / 2 + 0.1 + (TW - 0.2) * i / (nst - 1)
        add_box(tb, tuv, (x_, ya, 0.6), Vector((1, 0, 0)), Vector((0, 1, 0)), Vector((0, 0, 1)), 0.07, 0.07, 0.9, 0, 2)
    add_box(tb, tuv, (0, ya, 1.05), Vector((1, 0, 0)), Vector((0, 1, 0)), Vector((0, 0, 1)), TW - 0.1, 0.1, 0.08, 0, 2)
    add_box(tb, tuv, (0, ya, 0.55), Vector((1, 0, 0)), Vector((0, 1, 0)), Vector((0, 0, 1)), TW - 0.1, 0.05, 0.05, 0, 2)
    for sd in (-1, 1):                                                # topmast deadeyes on the rim
        for i in range(4):
            y_ = 0.4 - TL / 2 + 0.3 + (TL - 0.9) * i / 3
            add_box(tb, tuv, (sd * (TW / 2 - 0.08), y_, 0.32), Vector((1, 0, 0)), Vector((0, 1, 0)), Vector((0, 0, 1)), 0.1, 0.26, 0.26, 0, 2)
    new_obj(f"Top_{mname}", tb, ["YardWood"], parent=lower, loc=(0, 0, head1 - dbl1))
    if mname == "Main":                                               # flagship's top lantern
        lb = bmesh.new(); luv = lb.loops.layers.uv.new()
        add_box(lb, luv, (0, ya + 0.2, 1.25), Vector((1, 0, 0)), Vector((0, 1, 0)), Vector((0, 0, 1)), 0.5, 0.5, 0.08, 0, 2)
        add_box(lb, luv, (0, ya + 0.2, 1.6), Vector((1, 0, 0)), Vector((0, 1, 0)), Vector((0, 0, 1)), 0.42, 0.42, 0.62, 1, 2)
        roof = spar_bm(0.4, [0.32, 0.05], segs=8, start=0)
        roof.transform(Matrix.Translation((0, ya + 0.2, 1.91)))
        bm_merge(lb, roof)
        new_obj("TopLantern_Main", lb, ["YardWood", "LanternGlass"], parent=lower, loc=(0, 0, head1 - dbl1))
    # cap
    cb = bmesh.new(); cuv = cb.loops.layers.uv.new()
    cl_, cw_, ch_ = mopt(m, "cap", 0, 2.0), mopt(m, "cap", 1, 1.1), mopt(m, "cap", 2, 0.5)
    # (a measured cap: its top is the lower mast's head, the measured cap-top height)
    add_box(cb, cuv, (0, -0.35 - (cl_ - 2.0) * 0.2, -ch_ / 2 if m.get("cap") else 0), Vector((1, 0, 0)), Vector((0, 1, 0)), Vector((0, 0, 1)), cw_, cl_, ch_, 0, 2)
    new_obj(f"Cap_{mname}", cb, ["YardWood"], parent=lower, loc=(0, 0, head1))
    # topmast (in front of the lower mast head) and topgallant
    topm = new_obj(f"Mast_{mname}_Top", spar_bm(L2, taper(m["top"][1], m["top"][2], n=max(5, int(L2 / 1.2))), segs=10),
                   ["MastOchre"], parent=lower, loc=(0, -0.75, head1 - dbl1))
    dbl2 = mopt(m, "doubling", 1, 0.12 * L2)
    xb = bmesh.new(); xuv = xb.loops.layers.uv.new()
    add_box(xb, xuv, (0, 0, 0), Vector((1, 0, 0)), Vector((0, 1, 0)), Vector((0, 0, 1)), mopt(m, "crosstrees", 0, 0.11 * yard_course), 0.25, 0.25, 0, 2)
    add_box(xb, xuv, (0, 0, 0), Vector((1, 0, 0)), Vector((0, 1, 0)), Vector((0, 0, 1)), 0.25, mopt(m, "crosstrees", 1, 0.08 * yard_course), 0.25, 0, 2)
    new_obj(f"Crosstrees_{mname}", xb, ["YardWood"], parent=topm, loc=(0, 0, L2 - dbl2))
    if m.get("topmast_cap"):                  # the topmast's own cap (measured), the topgallant mast through it
        tcl_, tcw_, tch_ = mopt(m, "topmast_cap", 0, 1.2), mopt(m, "topmast_cap", 1, 0.7), mopt(m, "topmast_cap", 2, 0.3)
        tcb = bmesh.new(); tcuv = tcb.loops.layers.uv.new()
        add_box(tcb, tcuv, (0, -0.25, -tch_ / 2), Vector((1, 0, 0)), Vector((0, 1, 0)), Vector((0, 0, 1)), tcw_, tcl_, tch_, 0, 2)
        new_obj(f"Cap_{mname}_Top", tcb, ["YardWood"], parent=topm, loc=(0, 0, L2))
    tg = new_obj(f"Mast_{mname}_TopGallant", spar_bm(L3, taper(m["tgallant"][1], m["tgallant"][2], n=max(5, int(L3 / 1.5))), segs=8),
                 ["MastOchre"], parent=topm, loc=(0, -0.45, L2 - dbl2))
    # yards
    ys = m["yards"]
    # optional "yard_z": the height of each yard (m above the keel bottom, read off the rigged profile; null = the
    # default place below). A mast may have only two yards (no topgallant yard). Without these, as before.
    YZ = m.get("yard_z") or []
    def yard_at(i, base_z, y_off, default):
        """Local height on the yard's spar (origin base_z up the lower mast's axis, y_off fore-aft from that axis)."""
        if i >= len(YZ) or YZ[i] is None: return default
        return (YZ[i] - deck_z + y_off * math.sin(rake)) / math.cos(rake) - base_z
    yard_objs = []
    yard_objs.append(yard_obj(f"Yard_{mname}_{ys[0][3]}", ys[0], lower,
                              (0, -0.9, yard_at(0, 0, -0.9, head1 - dbl1 - 1.3)), mname))
    yard_objs.append(yard_obj(f"Yard_{mname}_{ys[1][3]}", ys[1], topm,
                              (0, -0.6, yard_at(1, head1 - dbl1, -1.35, L2 - dbl2 - 1.6)), mname))
    if len(ys) > 2:
        yard_objs.append(yard_obj(f"Yard_{mname}_{ys[2][3]}", ys[2], tg,
                                  (0, -0.4, yard_at(2, head1 - dbl1 + L2 - dbl2, -1.6, 0.45 * L3)), mname))
    if len(ys) > 3:
        yard_objs.append(yard_obj(f"Yard_{mname}_{ys[3][3]}", ys[3], tg,
                                  (0, -0.3, yard_at(3, head1 - dbl1 + L2 - dbl2, -1.5, 0.78 * L3)), mname))
    # shrouds: chainplates at the rail, outboard of the hull, to the top
    Wm = world_matrix(base, rot, Matrix())
    Winv = Wm.inverted()
    rb_all = bmesh.new()
    rail_z = top_z(px)
    top_local = Vector((0, 0, head1 - dbl1))
    NSH = [int(mopt(m, "shrouds", 0, 7)), int(mopt(m, "shrouds", 1, 4)), int(mopt(m, "shrouds", 2, 3))]
    for side in (-1, 1):
        shr = []
        for spx in shroud_px(mname, NSH[0]):
            h = hull_hb(spx, rail_z - 0.5) + 0.6
            a = Winv @ Vector((side * h, yb(spx), zb(chan_z(mname) + 0.03)))
            b = top_local + Vector((side * 0.06 * yard_course, 0, 0))
            shr.append((a, b))
            dpt = a + (b - a).normalized() * 1.0
            if RS:      # lower deadeye on the channel, lanyards up to the upper one, chain plate down the side
                d_ = (b - a).normalized(); a0 = a + d_ * 0.25
                tmp = rope_bm(dpt + d_ * 0.12, b, rsr("shroud", 0.045))
                me = bpy.data.meshes.new("tmp"); tmp.to_mesh(me); tmp.free(); rb_all.from_mesh(me); bpy.data.meshes.remove(me)
                bm_merge(rb_all, deadeye_bm(a0, 1, 0.17))
                for k_ in (-1, 0, 1):
                    o_ = Vector((0, k_ * 0.09, 0))
                    rope_into(rb_all, a0 + o_, dpt + o_, rsr("lanyard", 0.012), mi=2)
                rope_into(rb_all, a0 - d_ * 0.12, a0 - Vector((0, 0, 1.5)) - Vector((side * 0.05, 0, 0)), 0.025, segs=4, mi=3)
            else:
                tmp = rope_bm(a, b, 0.07)
                me = bpy.data.meshes.new("tmp"); tmp.to_mesh(me); tmp.free(); rb_all.from_mesh(me); bpy.data.meshes.remove(me)
            ruvl = rb_all.loops.layers.uv.active
            bm_merge(rb_all, deadeye_bm(dpt, 1, 0.17 if RS else 0.2))              # upper deadeye
        if RAT:   # ratlines: horizontal rungs between neighbouring shrouds
            zlo = max(a.z for a, _ in shr) + RAT["start"]; zhi = min(b.z for _, b in shr) - RAT["stop"]
            zz = zlo
            while zz < zhi:
                pts = [a + (b - a) * ((zz - a.z) / (b.z - a.z)) for a, b in shr]
                for i in range(len(pts) - 1):
                    rope_into(rb_all, pts[i], pts[i + 1], rsr("ratline", RAT["r"]))
                zz += RAT["step"]
        hd_top = head1 - dbl1 + L2 - dbl2
        TWh = TW / 2 - 0.08 if m.get("top_platform") else 0.1 * yard_course    # (the topmast deadeyes on the rim)
        for i in range(NSH[1]):   # futtock shrouds under the top
            fi = 3 * i / max(1, NSH[1] - 1)
            a = top_local + Vector((side * TWh, -0.3 + 0.45 * fi, 0))
            rope_into(rb_all, a, Vector((side * 0.35, -0.3 + 0.3 * fi, head1 - dbl1 - 2.6)), rsr("futtock", 0.04))
        for i in range(NSH[2]):   # topgallant shrouds from the crosstrees
            gi = 2 * i / max(1, NSH[2] - 1) if NSH[2] != 3 else i
            a = Vector((side * (mopt(m, "crosstrees", 0, 0.11 * yard_course) / 2), -0.75 - 0.3 + 0.3 * gi, hd_top))
            rope_into(rb_all, a, Vector((0, -1.2, hd_top + 0.88 * L3)), rsr("tg_shroud", 0.035))
        bs_pts = [(px + 112, Vector((side * 0.15, -0.75, hd_top - 0.2))), (px + 128, Vector((side * 0.15, -0.75, hd_top - 0.2))),
                  (px + 146, Vector((side * 0.1, -1.2, hd_top + 0.85 * L3)))]
        for spx, top_ in bs_pts:   # backstays down to the channels aft of the shrouds
            rz = top_z(spx)
            low = Winv @ Vector((side * (hull_hb(spx, rz - 0.5) + 0.6), yb(spx),
                                 zb(chan_z(mname) + 0.03 if m.get("channel") else rz - CH_BELOW)))
            rope_into(rb_all, low, top_, rsr("backstay", 0.055), segs=4)
            dpt = low + (top_ - low).normalized() * 1.0
            bm_merge(rb_all, deadeye_bm(dpt, 1, 0.15 if RS else 0.18))
        # topmast shrouds from the top edge to the topmast head
        for i in range(NSH[1]):
            a = top_local + Vector((side * TWh, -0.2 + 1.5 * i / max(1, NSH[1] - 1), 0))
            b = Vector((0, -0.75, head1 - dbl1 + L2 - dbl2))
            tmp = rope_bm(a, b, rsr("top_shroud", 0.05))
            me = bpy.data.meshes.new("tmp"); tmp.to_mesh(me); tmp.free(); rb_all.from_mesh(me); bpy.data.meshes.remove(me)
    ruv2 = rb_all.loops.layers.uv.active or rb_all.loops.layers.uv.new()
    new_obj(f"Shrouds_{mname}", rb_all, [TARRED, "YardWood", "Rope", "Iron"] if RS else ["Rope", "YardWood"], parent=lower)
    masts[mname] = (lower, topm, tg, base, rot, head1, dbl1, L2, dbl2, L3)

# mizzen boom and gaff
mz = M["Mizzen"]; lower = masts["Mizzen"][0]; head1 = masts["Mizzen"][5]
LAT = mz.get("lateen")
spanker_bundle = None
if LAT:
    # lateen mizzen (shape: the yard's ends [keel px, z] off the rigged profile, HMS Ajax 1765): no boom, no gaff; the
    # yard crosses the mast on its fore side (a little to port, clear of it) and the fore-and-aft sail is set aft of
    # the mast under it. "Spar_" in the name keeps the game's sail-rope leads off it (SailRopeLeadsBuilder)
    _mb, _mr = masts["Mizzen"][3], masts["Mizzen"][4]
    _Wl = world_matrix(_mb, _mr, Matrix()).inverted()
    pf = Vector((0.0, yb(LAT["fwd"][0]), zb(LAT["fwd"][1]))); pa = Vector((0.0, yb(LAT["aft"][0]), zb(LAT["aft"][1])))
    xoff = taper(mz["lower"][1], mz["lower"][2])[2] + LAT.get("dia", 0.3) / 2 + 0.05
    pf.x = pa.x = xoff
    llen = (pa - pf).length
    lat_bm = spar_bm(llen, [LAT.get("dia", 0.3) / 2 * k for k in (0.45, 0.8, 1.0, 0.85, 0.6, 0.4)], segs=8, along="X", start=0.0)
    Ml = Matrix.Translation(pf) @ (pa - pf).to_track_quat("X", "Z").to_matrix().to_4x4()
    lat_bm.transform(_Wl @ Ml)
    lateen = new_obj("Spar_Mizzen_Lateen", lat_bm, ["YardWood"], parent=lower)
    # where it crosses the mast (fraction along the yard from its fore end)
    _mpx = M["Mizzen"]["x_px"]
    t_c = min(0.8, max(0.1, (_mpx - LAT["fwd"][0]) / (LAT["aft"][0] - LAT["fwd"][0])))
    if mz.get("spanker_bundle", True):
        sb2 = spar_bm(llen * (1 - t_c) * 0.85, [0.15, 0.35, 0.4, 0.3, 0.12], segs=8, along="X", start=llen * (t_c + 0.04))
        sb2.transform(_Wl @ Ml @ Matrix.Translation((0, 0, -0.35)))
        spanker_bundle = new_obj("Sail_Mizzen_Spanker", sb2, ["Sail"], parent=lower)
    blen = (stern_px(TP["taffrail_z"]) - _mpx) * SK - 1.2       # the clew sheeted aft, where a boom's end would be
else:
    # optional measured "boom_z" / "gaff_z" (m above the keel bottom, off the rigged profile) and "gaff_angle" (deg
    # above the horizontal); a measured boom keeps its full length (it overhangs the taffrail as drawn). Without them,
    # as before: boom 3.6 m up the mast, gaff 5.5 m under the cap at 40 deg, boom cut 1.2 m short of the taffrail
    _mzd = masts["Mizzen"][3].z + WL; _mzc = math.cos(math.radians(mz["rake"]))
    blen = min(mz["boom"][0] * KIT, (stern_px(TP["taffrail_z"]) - M["Mizzen"]["x_px"]) * SK - 1.2)
    if mz.get("boom_z") is not None: blen = mz["boom"][0] * KIT
    _bz = (mz["boom_z"] - _mzd) / _mzc if mz.get("boom_z") is not None else 3.6
    _gz = (mz["gaff_z"] - _mzd) / _mzc if mz.get("gaff_z") is not None else head1 - 5.5
    boom = new_obj("Boom_Mizzen", spar_bm(blen, taper(mz["boom"][1] * 0.8, mz["boom"][2] * 0.8), segs=10, along="X"),
                   ["MastWood"], parent=lower, loc=(0, 0.5, _bz), rot=(0, 0, math.radians(90)))
    glen = mz["gaff"][0] * KIT
    gaff = new_obj("Gaff_Mizzen", spar_bm(glen, taper(mz["gaff"][1], mz["gaff"][2]), segs=8, along="X"),
                   ["YardWood"], parent=lower, loc=(0, 0.5, _gz), rot=(0, math.radians(-mz.get("gaff_angle", 40)), math.radians(90)))
    if mz.get("spanker_bundle", True):
        sb2 = spar_bm(glen * 0.85, [0.15, 0.35, 0.4, 0.3, 0.12], segs=8, along="X", start=0.6)
        spanker_bundle = new_obj("Sail_Mizzen_Spanker", sb2, ["Sail"], parent=gaff, loc=(0, 0, -0.35))

# bowsprit
bs = M["Bowsprit"]
steeve = math.radians(bs["steeve"])
bpx = HEAD_X + 70
bz = deck_top(bpx) + 0.6
bl = bs["length"][0] * KIT * 1.35
if bs.get("heel"):                     # measured heel [keel px, z] and length heel to cap (shape)
    bpx, bz = bs["heel"]; bl = bs["length"][0] * KIT
bow = new_obj("Bowsprit", spar_bm(bl, taper(bs["length"][1], bs["length"][2]), segs=10),
              ["MastOchre"], parent=root, loc=(0, yb(bpx), zb(bz)), rot=(math.pi / 2 - steeve, 0, 0))
jl = bs["jib"][0] * KIT
jib = new_obj("Bowsprit_Jibboom", spar_bm(jl, taper(bs["jib"][1], bs["jib"][2]), segs=8),
              ["MastOchre"], parent=bow, loc=(0, 0.45, bl * 0.7))
if bs.get("flying"):                   # (null: no flying jibboom on the plans - HMS Ajax 1765)
    fl = bs["flying"][0] * KIT
    new_obj("Bowsprit_FlyingJibboom", spar_bm(fl, taper(bs["flying"][1], bs["flying"][2]), segs=6),
            ["MastOchre"], parent=jib, loc=(0, 0.3, jl * 0.6))
_spy = bs.get("sprit_yard")            # [length m, metres up the bowsprit from its heel] (shape)
_sy = yard_obj("Yard_Bowsprit_Spritsail", [_spy[0] / KIT, 5, 3] if _spy else [175, 5, 3], bow,
               (0, -0.6, _spy[1] if _spy else bl * 0.8))
_sy.data.materials[0] = MATS["SpritYard"]

# stays (forward from each mast head), parented to the mast they hold
bpy.context.view_layer.update()
def wpos(ob, local):
    return ob.matrix_world @ Vector(local)
stays = [("Fore", wpos(masts["Fore"][0], (0, 0, masts["Fore"][5] - masts["Fore"][6])), wpos(bow, (0, 0, bl * 0.85))),
         ("Main", wpos(masts["Main"][0], (0, 0, masts["Main"][5] - masts["Main"][6])), Vector((0, yb(HEAD_X + 40), zb(top_z(HEAD_X + 40) + 0.3)))),
         ("Mizzen", wpos(masts["Mizzen"][0], (0, 0, masts["Mizzen"][5] - masts["Mizzen"][6])), wpos(masts["Main"][0], (0, 0, 4.0))),
         ("Fore", wpos(masts["Fore"][1], (0, 0, masts["Fore"][7] - masts["Fore"][8])), wpos(jib, (0, 0, jl * 0.9))),
         ("Main", wpos(masts["Main"][1], (0, 0, masts["Main"][7] - masts["Main"][8])), wpos(masts["Fore"][0], (0, 0, masts["Fore"][5]))),
         ("Mizzen", wpos(masts["Mizzen"][1], (0, 0, masts["Mizzen"][7] - masts["Mizzen"][8])), wpos(masts["Main"][0], (0, 0, masts["Main"][5]))),
         ("Fore", wpos(masts["Fore"][2], (0, 0, masts["Fore"][9] * 0.95)), wpos(jib, (0, 0, jl * 0.98)))]
stay_bm = {k: bmesh.new() for k in ("Fore", "Main", "Mizzen")}
for mname, a, b in stays:
    tmp = rope_bm(a, b, rsr("stay", 0.09))
    me = bpy.data.meshes.new("tmp"); tmp.to_mesh(me); tmp.free(); stay_bm[mname].from_mesh(me); bpy.data.meshes.remove(me)
for mname, sbm in stay_bm.items():
    sbm.transform(masts[mname][0].matrix_world.inverted())
    if not sbm.loops.layers.uv.active: sbm.loops.layers.uv.new()
    new_obj(f"Stays_{mname}", sbm, [TARRED], parent=masts[mname][0])

# ---------------------------------------------------------------- rig data for the game (written next to the glb)
def v3(v): return [round(v.x, 4), round(v.y, 4), round(v.z, 4)]
RIG = {"masts": [], "sails": [], "ropes": [], "cannons": []}
for mname in ("Fore", "Main", "Mizzen"):
    lower_, base_ = masts[mname][0], masts[mname][3]
    deck_z = zb(deck_top(M[mname]["x_px"]))
    RIG["masts"].append({"name": mname, "node": lower_.name, "base": v3(base_), "break_z": round(deck_z + 2.4, 3),
                         "top": v3(wpos(masts[mname][2], (0, 0, masts[mname][9])))})
RIG["deck_z"] = round(zb(deck_top(M["Main"]["x_px"])), 3)
def stay_sail(name, idx, head_t=0.88, tack_t=0.04, mast=None, drop=0.0):
    mn, a, b = stays[idx]                      # a = up the mast (head end), b = the lower end (tack)
    tack = b.lerp(a, tack_t); head = b.lerp(a, head_t)
    fwd = Vector((0, -1, 0))                   # bow = -Y
    tf, hf = tack.dot(fwd), head.dot(fwd)
    clew = Vector((0, -(tf + (hf - tf) * 0.7), tack.z + 0.15 * (head.z - tack.z) + 0.5))
    if drop:                                   # a flat stay: the clew this far under it, or the sail is a sliver
        clew.z = tack.z + 0.7 * (head.z - tack.z) - drop
    RIG["sails"].append({"name": name, "kind": "Staysail", "mast": mast or mn, "p": v3(tack) + v3(head) + v3(clew)})
# (short of the stay's head: the square sails of the mast behind belly out to there)
stay_sail("ForeStaysail", 0, head_t=0.754, mast="Fore", drop=5.4)
stay_sail("Jib", 3, mast="Fore")
stay_sail("FlyingJib", 6, mast="Fore")
stay_sail("MainTopmastStaysail", 4, head_t=0.82, mast="Main")
stay_sail("MizzenStaysail", 2, head_t=0.544, mast="Mizzen")
spanker = {"name": "Spanker", "kind": "Gaff", "mast": "Mizzen"}
if spanker_bundle is not None:
    spanker["furled"] = spanker_bundle.name
if LAT:      # tack low on the mast, throat where the yard crosses it, peak near the yard's after end, clew sheeted aft
    _ml = masts["Mizzen"][0]
    _lat_pt = lambda t: pf.lerp(pa, t)
    spanker["p"] = (v3(wpos(_ml, (0, 0.9, 3.95))) + v3(_lat_pt(t_c + 0.02) + Vector((-xoff, 0.3, -0.3))) +
                    v3(_lat_pt(0.95) + Vector((-xoff, 0, -0.25))) + v3(wpos(_ml, (0, 0.5 + blen * 0.93, 3.9))))
else:
    spanker["p"] = (v3(wpos(boom, (0.4, 0, 0.35))) + v3(wpos(gaff, (0.3, 0, -0.25))) +
                    v3(wpos(gaff, (glen * 0.95, 0, -0.2))) + v3(wpos(boom, (blen * 0.93, 0, 0.3))))
RIG["sails"].append(spanker)

# running rigging: lifts and braces of each yard in their own object (they follow the yard when it is braced round);
# bobstays static
RR = bmesh.new(); RR.loops.layers.uv.new()
bpy.context.view_layer.update()
def mast_point(mname, zw, side):
    lower_, base_, rot_ = masts[mname][0], masts[mname][3], masts[mname][4]
    lz = (zw - base_.z) / math.cos(rot_[0])
    return wpos(lower_, (side * 0.4, 0 if lz < masts[mname][5] else -0.75, lz))
for yobj, L, mname in YARDS:
    if mname is None: continue
    YR = bmesh.new(); YR.loops.layers.uv.new(); ends = []; mast_b = None
    for s in (-1, 1):
        arm = wpos(yobj, (s * (L / 2 - 0.35), 0, -0.1))
        lift_top = yobj.parent.matrix_world @ (yobj.location + Vector((s * 0.35, 0.2, max(1.2, 0.17 * L))))
        rope_into(YR, arm, lift_top, rsr("running", 0.035)); ends += v3(arm) + v3(lift_top)
        if RS:          # blocks at the yardarm, a clewline from the yard's quarter down to the deck by the mast
            for c_ in (arm + Vector((0, 0, -0.12)), wpos(yobj, (s * L * 0.3, 0, -0.2))):
                bk = bmesh.new(); bk.loops.layers.uv.new()
                bmesh.ops.create_uvsphere(bk, u_segments=6, v_segments=4, radius=1.0)
                bk.transform(Matrix.Translation(c_) @ Matrix.Diagonal((0.06, 0.05, 0.1, 1.0)))
                for f_ in bk.faces: f_.material_index = 1
                bm_merge(YR, bk)
            if RS.get("clewlines", True):
                q_ = wpos(yobj, (s * L * 0.3, 0, -0.3))
                mp_ = M[mname]["x_px"] + 25; rz_ = top_z(mp_)        # belayed on the rail abreast of the mast
                foot = Vector((s * (hull_hb(mp_, rz_ - 0.3) - 0.35), yb(mp_), zb(rz_ - 0.1)))
                if q_.z - foot.z > 2.0:
                    rope_into(YR, q_, foot, rsr("clewline", 0.016)); ends += v3(q_) + v3(foot)
        if mname == "Fore":
            tgt = mast_point("Main", max(arm.z - 3.0, masts["Main"][3].z + 2.5), s)
        elif mname == "Main" and "Course" in yobj.name:
            pxr = M["Mizzen"]["x_px"] + 150
            tgt = Vector((s * (hull_hb(pxr, top_z(pxr) - 0.2) - 0.1), yb(pxr), zb(top_z(pxr) + 0.1)))
        elif mname == "Main":
            # never above the mizzen topgallant masthead (the shorter mizzen: the royal and topgallant braces
            # ran on past her top into thin air, user's screenshot 2026-12-09)
            mzm = masts["Mizzen"]
            mz_top = mzm[3].z + (mzm[5] - mzm[6] + mzm[7] - mzm[8] + 0.85 * mzm[9]) * math.cos(mzm[4][0])
            tgt = mast_point("Mizzen", min(max(arm.z - 2.5, mzm[3].z + 2.5), mz_top), s)
        else:
            tgt = mast_point("Main", arm.z - 1.5, s)
        mast_b = "Main" if mname in ("Fore", "Mizzen") else ("Mizzen" if "Course" not in yobj.name else None)
        rope_into(YR, arm, tgt, rsr("running", 0.035)); ends += v3(arm) + v3(tgt)
    new_obj(f"Running_{yobj.name}", YR, ["Rope", "YardWood"] if RS else ["Rope"], parent=root)
    RIG["ropes"].append({"object": f"Running_{yobj.name}", "yard": yobj.name, "mast": mname, "mast_b": mast_b or "", "ends": ends})
stem_pt = Vector((0, yb(stem_px(WL + 1.2)) + 0.4, zb(WL + 1.2)))
for t in (0.35, 0.6):
    rope_into(RR, wpos(bow, (0, 0, bl * t)), stem_pt, rsr("bobstay", 0.06), segs=4)
new_obj("RunningRigging", RR, ["Rope"], parent=root)

# ---------------------------------------------------------------- deck fittings (sheet 4 top view)
# small loose things on deck (rope coils, shot, rammers): their own object, no bevel pass
DRESS = bmesh.new(); DRESS_UV = DRESS.loops.layers.uv.new()
DRESS_MATS = ["Rope", "Iron", "DarkWood", "Hammocks"]
DRI = {n: i for i, n in enumerate(DRESS_MATS)}
def dress_merge(tmp, mat):
    for f in tmp.faces: f.material_index = DRI[mat]
    bm_merge(DRESS, tmp)
def _block_bm(c, d):
    """A rope block (sheave case): small rounded box along d."""
    d = Vector(d).normalized(); up = Vector((0, 0, 1)); side = up.cross(d).normalized(); up = d.cross(side)   # right-handed
    tmp = bmesh.new(); tmp.loops.layers.uv.new()
    bmesh.ops.create_uvsphere(tmp, u_segments=8, v_segments=5, radius=1.0)
    Mx = Matrix((d * 0.11, side * 0.06, up * 0.08)).transposed().to_4x4(); Mx.translation = Vector(c)
    tmp.transform(Mx)
    return tmp
def dress_cyl(c, r, h, mat, axis="Z", segs=8):
    tmp = spar_bm(h, [r, r], segs=segs, along="Z", start=-h / 2)
    rot = Matrix() if axis == "Z" else Matrix.Rotation(math.pi / 2, 4, "Y" if axis == "X" else "X")
    tmp.transform(Matrix.Translation(Vector(c)) @ rot); dress_merge(tmp, mat)

DI = P.get("deck_items"); COMP_AT = []
if DI:
    # stowed hammocks: grubby canvas in two shades (never white)
    # (tints are linear: 0.3 is about half as bright to the eye)
    material("Hammocks", "Sail.002", (0.34, 0.29, 0.21), rough=0.95)
    material("Hammocks2", "Sail.002", (0.25, 0.23, 0.19), rough=0.95)
    material("DarkWood", "WoodBrown", (1.0, 0.92, 0.85))
    material("CaskWood", "BarrelWood_02", (1.0, 1.0, 1.0))
    material("CaskHoop", "BarrelMetal_01", (1.0, 1.0, 1.0), rough=0.5, metal=0.4)
    material("BoatWhite", "WoodPlain_01", (1.0, 0.97, 0.88))
    # each ship its own boats: paint outside / inside, sheer, how full the stern is (deck_items.boat_style)
    BS = {"outside": "BoatWhite", "inside": "MastWood", "band": "HullBlack", "sheer": 0.18, "stern_full": 0.35}
    BS.update(DI.get("boat_style", {}))
    if BS["outside"] == "BoatRed": material("BoatRed", "Plank_03", (0.95, 0.9, 0.88))
    FIT_MATS = ["DarkWood", "HullBlack", "Deck", "Iron", OCH, "Hammocks", "MastWood", "BoatWhite", "CaskWood", "CaskHoop", "Rope", "Hammocks2"]
    for mn_ in (BS["outside"], BS["inside"], BS["band"]):
        if mn_ not in FIT_MATS: FIT_MATS.append(mn_)
    FI = {n: i for i, n in enumerate(FIT_MATS)}
    mpts = DI["map_masts_disp"]
    def d2px(yd):
        xs = [a for a, _ in mpts]; ys = [b for _, b in mpts]
        if yd < xs[0]: return ys[0] + (yd - xs[0]) * (ys[1] - ys[0]) / (xs[1] - xs[0])
        if yd > xs[-1]: return ys[-1] + (yd - xs[-1]) * (ys[-1] - ys[-2]) / (xs[-1] - xs[-2])
        return float(np.interp(yd, xs, ys))
    MD = DI["m_per_disp"]; CX = DI["centre_x_disp"]
    def dx(xd): return (xd - CX) * MD
    def deck_at(px, x=0.0): return zb(deck_kz(px, x))
    X, Y, Z = Vector((1, 0, 0)), Vector((0, 1, 0)), Vector((0, 0, 1))
    fb = bmesh.new(); fuv = fb.loops.layers.uv.new()
    def box(c, sx, sy, sz, mat):
        add_box(fb, fuv, c, X, Y, Z, sx, sy, sz, FI[mat], 2.0)
    def merge(tmp, mat):
        for f in tmp.faces: f.material_index = FI[mat]
        me = bpy.data.meshes.new("tmp"); tmp.to_mesh(me); tmp.free(); fb.from_mesh(me); bpy.data.meshes.remove(me)
    def cyl(c, r, h, mat, axis="Z", segs=10):
        tmp = spar_bm(h, [r, r], segs=segs, along="Z", start=-h / 2)
        rot = Matrix() if axis == "Z" else Matrix.Rotation(math.pi / 2, 4, "Y" if axis == "X" else "X")
        tmp.transform(Matrix.Translation(Vector(c)) @ rot)
        merge(tmp, mat)
    # hatch gratings: coaming, dark opening, battens; companionways: an open hatch with a stair to the deck below
    HOLES = []
    def coaming(cx, cy, W, L, z, CW=0.14):
        for sx_ in (-1, 1):
            box((cx + sx_ * (W / 2 - CW / 2), cy, z + 0.18), CW, L, 0.36, "MastWood")
            box((cx, cy + sx_ * (L / 2 - CW / 2), z + 0.18), W - 2 * CW, CW, 0.36, "MastWood")
            box((cx + sx_ * (W / 2 + 0.005), cy, z + 0.3), 0.01, L + 0.02, 0.05, "HullBlack")
            box((cx, cy + sx_ * (L / 2 + 0.005), z + 0.3), W + 0.02, 0.01, 0.05, "HullBlack")
        return W - 2 * CW, L - 2 * CW
    for y0, y1, x0, x1 in DI["gratings"]:
        pa, pb = d2px(y0), d2px(y1); pc = (pa + pb) / 2
        L = abs(yb(pb) - yb(pa)); W = (x1 - x0) * MD; cx = dx((x0 + x1) / 2); cy = yb(pc)
        z = deck_at(pc)
        IW, IL = coaming(cx, cy, W, L, z)
        box((cx, cy, z + 0.012), IW, IL, 0.02, "HullBlack")    # the dark hold seen through the holes
        # lattice: fine squares (~9 cm), two crossing layers, light wood
        gy0, gy1 = cy - IL / 2, cy + IL / 2
        GL = gy1 - gy0; step = 0.095
        n = max(3, int(GL / step))
        for k in range(1, n):
            box((cx, gy0 + GL * k / n, z + 0.31), IW, 0.03, 0.04, "Deck")
        m = max(3, int(IW / step))
        for k in range(1, m):
            box((cx - IW / 2 + IW * k / m, (gy0 + gy1) / 2, z + 0.34), 0.03, GL, 0.04, "Deck")
        if GL > 1.6:                                             # a carling across the middle
            box((cx, (gy0 + gy1) / 2, z + 0.3), IW, 0.07, 0.08, "MastWood")
    DEP = P.get("deck_spacing", 2.2)                             # down to the deck below
    CB = bmesh.new(); CBUV = CB.loops.layers.uv.new()            # below-deck parts: kept out of the hidden-face cull
    def merge_c(tmp, mat):
        for f in tmp.faces: f.material_index = FI[mat]
        me = bpy.data.meshes.new("tmp"); tmp.to_mesh(me); tmp.free(); CB.from_mesh(me); bpy.data.meshes.remove(me)
    for y0, y1, x0, x1 in DI.get("companions", []):
        pa, pb = d2px(y0), d2px(y1); pc = (pa + pb) / 2
        L = abs(yb(pb) - yb(pa)); W = (x1 - x0) * MD; cx = dx((x0 + x1) / 2); cy = yb(pc)
        z = deck_at(pc)
        IW, IL = coaming(cx, cy, W, L, z)
        xa, xb_, ya, yb_ = cx - IW / 2, cx + IW / 2, cy - IL / 2, cy + IL / 2
        HOLES.append((xa, xb_, ya, yb_, z)); COMP_AT.append(Vector((cx, cy, z))); print("[companion] at", round(cx, 2), round(cy, 2), round(z, 2))
        # the well: planked sides seen from inside, the lower deck's planking at the bottom
        wb = bmesh.new(); wuv = wb.loops.layers.uv.new()
        zt, zb_ = z + 0.02, z - DEP
        tv = [wb.verts.new(v) for v in ((xa, ya, zt), (xb_, ya, zt), (xb_, yb_, zt), (xa, yb_, zt))]
        bv = [wb.verts.new((v.co.x, v.co.y, zb_)) for v in tv]
        ctr = Vector((cx, cy, z - DEP / 2))
        for k in range(4):
            f = wb.faces.new([tv[k], tv[(k + 1) % 4], bv[(k + 1) % 4], bv[k]]); f.normal_update()
            if f.normal.dot(ctr - f.calc_center_median()) < 0: f.normal_flip()
        for f in wb.faces:
            for l in f.loops: l[wuv].uv = ((l.vert.co.x + l.vert.co.y) / 2, l.vert.co.z / 2)
        merge_c(wb, "DarkWood")
        fl = bmesh.new(); fuv_ = fl.loops.layers.uv.new()
        fv = [fl.verts.new((x_, y_, zb_)) for x_, y_ in ((xa, ya), (xb_, ya), (xb_, yb_), (xa, yb_))]
        f = fl.faces.new(fv); f.normal_update()
        if f.normal.z < 0: f.normal_flip()
        for l in f.loops: l[fuv_].uv = (l.vert.co.y / 4, l.vert.co.x / 4)
        merge_c(fl, "Deck")
        # the stair: from the aft coaming down toward the bow, treads on two strings, a handrail each side
        run = IL - 0.25; top = Vector((cx, yb_ - 0.02, z)); bot = Vector((cx, yb_ - 0.02 - run, zb_))
        dv = (bot - top); slen = dv.length; dvn = dv.normalized()
        nst = max(6, int(DEP / 0.24))
        for k in range(1, nst + 1):
            t = k / (nst + 1); c_ = top + dv * t
            add_box(CB, CBUV, (c_.x, c_.y, c_.z - 0.02), X, Y, Z, IW * 0.82, 0.24, 0.045, FI["Deck"], 2.0)
        nrm_ = X.cross(dvn)
        if nrm_.z < 0: nrm_ = -nrm_
        for sx_ in (-1, 1):
            xs_ = cx + sx_ * (IW * 0.41 + 0.03)
            c_ = (top + bot) / 2; c_.x = xs_
            add_box(CB, CBUV, c_, X, dvn, nrm_, 0.06, slen, 0.26, FI["DarkWood"], 2.0)
            rail = [Vector((xs_, top.y, z + 0.9)), Vector((xs_, bot.y, zb_ + 0.9))]
            path_into(CB, rail, 0.03, mi=FI["DarkWood"])
            for t in (0.35, 0.7, 1.0):
                pp = top + dv * t; pp.x = xs_
                tmp = spar_bm(0.9, [0.022, 0.022], segs=6, along="Z", start=0)
                tmp.transform(Matrix.Translation((xs_, pp.y, pp.z))); merge_c(tmp, "DarkWood")
        # stanchions and rope rail round the opening on deck (the aft end left open: that is the way down)
        for sx_ in (-1, 1):
            for yy in (ya + 0.05, yb_ - 0.05):
                cyl((cx + sx_ * (IW / 2 - 0.05), yy, z + 0.75), 0.025, 0.8, "Iron", segs=6)
            path_into(DRESS, [Vector((cx + sx_ * (IW / 2 - 0.05), ya + 0.05, z + 1.12)),
                              Vector((cx + sx_ * (IW / 2 - 0.05), cy, z + 1.05)),
                              Vector((cx + sx_ * (IW / 2 - 0.05), yb_ - 0.05, z + 1.12))], 0.018, mi=DRI["Rope"])
        path_into(DRESS, [Vector((cx - IW / 2 + 0.05, ya + 0.05, z + 1.12)), Vector((cx, ya + 0.05, z + 1.05)),
                          Vector((cx + IW / 2 - 0.05, ya + 0.05, z + 1.12))], 0.018, mi=DRI["Rope"])
    # bitts / fife rails: cross-piece on two posts
    for yd, x0, x1 in DI["bitts"]:
        pc = d2px(yd); z = deck_at(pc); W = (x1 - x0) * MD; cx = dx((x0 + x1) / 2)
        box((cx, yb(pc), z + 1.0), W, 0.35, 0.3, "DarkWood")
        for sx in (-1, 1):
            box((cx + sx * (W / 2 - 0.4), yb(pc), z + 0.55), 0.35, 0.35, 1.1, "DarkWood")
    # capstan: barrel with whelps (ribs), drumhead, 12 bars at waist height pushed into it, a swifter rope round
    # the bar ends (what the crew pushes to heave the anchor up)
    for yd in DI["capstan"]:
        pc = d2px(yd); z = deck_at(pc); cy = yb(pc)
        cyl((0, cy, z + 0.55), 0.5, 1.1, "MastWood", segs=16)
        for a in range(8):                                  # whelps: ribs on the barrel the cable wraps round
            ang = a * 2 * math.pi / 8
            wh = bmesh.new(); wuv = wh.loops.layers.uv.new()
            add_box(wh, wuv, (0.56, 0, 0), Vector((1, 0, 0)), Vector((0, 1, 0)), Vector((0, 0, 1)), 0.14, 0.12, 1.0, 0)
            wh.transform(Matrix.Translation((0, cy, z + 0.55)) @ Matrix.Rotation(ang, 4, "Z"))
            merge(wh, "DarkWood")
        cyl((0, cy, z + 1.2), 0.8, 0.35, "DarkWood", segs=20)   # drumhead with the bar holes
        cyl((0, cy, z + 1.42), 0.6, 0.1, "MastWood", segs=20)
        BAR_N, BAR_IN, BAR_LEN, BAR_Z = 12, 0.55, 2.6, z + 1.17
        ends = []
        for a in range(BAR_N):
            ang = (a + 0.5) * 2 * math.pi / BAR_N
            bar = spar_bm(BAR_LEN, [0.07, 0.065, 0.05], segs=6, along="X", start=BAR_IN)
            bar.transform(Matrix.Translation((0, cy, BAR_Z)) @ Matrix.Rotation(ang, 4, "Z"))
            merge(bar, "MastWood")
            r = BAR_IN + BAR_LEN - 0.12
            ends.append(Vector((r * math.cos(ang), cy + r * math.sin(ang), BAR_Z)))
        for i in range(BAR_N):                              # swifter: a rope joining the bar ends
            p0, p1 = ends[i], ends[(i + 1) % BAR_N]
            d = p1 - p0
            rope = spar_bm(d.length, [0.022, 0.022], segs=5, along="Z")
            rope.transform(Matrix.Translation(p0) @ d.to_track_quat("Z", "Y").to_matrix().to_4x4())
            merge(rope, "Rope")
    # double steering wheel
    HELM = None
    for yd in DI["wheel"]:
        pc = d2px(yd); z = deck_at(pc)
        if DI.get("wheel_object"):
            # its own object "HelmWheel" (the game turns it with the helm): pivot on the axle, axle along the ship
            # (Blender Y = local Z in Unity); spoked rims with handles, hub and the tiller-rope barrel between the two
            # wheels. The standards that carry the axle stay in DeckFittings.
            R = DI.get("wheel_radius", 0.8); hz = z + R + 0.55; HS = 0.42      # axle height, half spacing of the wheels
            for sy in (-1, 1):                                                  # standards fore and aft of the wheels
                box((0, yb(pc) + sy * (HS + 0.16), (z + hz + 0.1) / 2), 0.22, 0.14, hz - z + 0.1, "DarkWood")
                box((0, yb(pc) + sy * (HS + 0.16), z + 0.08), 0.6, 0.3, 0.16, "DarkWood")
            HELM = bmesh.new(); HUV = HELM.loops.layers.uv.new(); HMI = {"DarkWood": 0, "Iron": 1, "MastWood": 2}
            def hmerge(tmp, mat):
                for f in tmp.faces: f.material_index = HMI[mat]
                bm_merge(HELM, tmp)
            def ycyl(y0, r, h, mat, segs=12):
                t_ = spar_bm(h, [r, r], segs=segs, along="Z", start=-h / 2)
                t_.transform(Matrix.Translation((0, y0, 0)) @ Matrix.Rotation(math.pi / 2, 4, "X")); hmerge(t_, mat)
            ycyl(0, 0.035, 2 * HS + 0.5, "Iron", 8)                            # spindle
            drum = spar_bm(2 * HS - 0.2, [0.17, 0.2, 0.21, 0.2, 0.17], segs=14, along="Z", start=-(HS - 0.1))
            drum.transform(Matrix.Rotation(math.pi / 2, 4, "X")); hmerge(drum, "MastWood")
            for sy in (-1, 1):
                yw = sy * HS
                ycyl(yw, 0.13, 0.16, "DarkWood", 14)                            # hub
                ycyl(yw, 0.145, 0.03, "Iron", 14)
                NS, SEG = 10, 40                                                # rim: a ring with a rectangular section
                ring_ = []
                for k in range(SEG):
                    a = 2 * math.pi * k / SEG; c_, s_ = math.cos(a), math.sin(a)
                    ring_.append([HELM.verts.new((c_ * rr, yw + dy, s_ * rr)) for rr, dy in
                                  ((R - 0.05, -0.04), (R + 0.05, -0.04), (R + 0.05, 0.04), (R - 0.05, 0.04))])
                for k in range(SEG):
                    A, B = ring_[k], ring_[(k + 1) % SEG]
                    for j in range(4):
                        f = HELM.faces.new([A[j], A[(j + 1) % 4], B[(j + 1) % 4], B[j]]); f.material_index = 0
                        f.normal_update()
                        mid = (A[j].co + A[(j + 1) % 4].co) / 2; ctr = Vector((0, yw, 0))
                        rad = Vector((mid.x, 0, mid.z)).normalized()
                        want = rad * (1 if j == 1 else -1 if j == 3 else 0) + Vector((0, -1 if j == 0 else 1 if j == 2 else 0, 0))
                        if f.normal.dot(want) < 0: f.normal_flip()
                        for l_ in f.loops: l_[HUV].uv = (k / SEG * 6, j * 0.25)
                for k in range(NS):                                             # spokes, turned handles beyond the rim
                    a = 2 * math.pi * (k + 0.5) / NS
                    sp = spar_bm(R + 0.24 - 0.12, [0.03, 0.028, 0.026, 0.024, 0.03, 0.036, 0.02], segs=6, along="X", start=0.12)
                    sp.transform(Matrix.Translation((0, yw, 0)) @ Matrix.Rotation(-a, 4, "Y")); hmerge(sp, "DarkWood")
            for f in HELM.faces: f.smooth = True
            continue
        box((0, yb(pc), z + 0.6), 0.5, 0.5, 1.2, "DarkWood")
        for sy in (-0.45, 0.45):
            cyl((0, yb(pc) + sy, z + 1.35), 0.95, 0.1, "DarkWood", axis="Y", segs=16)
        box((0, yb(pc), z + 1.35), 0.15, 1.1, 0.15, "Iron")
    # galley chimney
    for yd, xd in DI["chimney"]:
        pc = d2px(yd); z = deck_at(pc)
        cyl((dx(xd), yb(pc), z + 0.1), 0.34, 0.2, "DarkWood", segs=16)            # coaming
        cyl((dx(xd), yb(pc), z + 0.7), 0.19, 1.2, "Iron", segs=12)
        cyl((dx(xd), yb(pc), z + 1.2), 0.21, 0.05, "Iron", segs=12)
        cyl((dx(xd), yb(pc) - 0.15, z + 1.42), 0.19, 0.4, "Iron", axis="Y", segs=12)   # cowl turned from the wind
        cyl((dx(xd), yb(pc) - 0.36, z + 1.42), 0.22, 0.04, "Iron", axis="Y", segs=12)
    # forecastle carronades on slides
    for yd, xd in DI["carronades"]:
        pc = d2px(yd); z = deck_at(pc); sx = 1 if dx(xd) > 0 else -1
        box((dx(xd), yb(pc), z + 0.35), 1.8, 0.7, 0.35, "DarkWood")
        cyl((dx(xd) + sx * 0.3, yb(pc), z + 0.75), 0.24, 1.5, "Iron", axis="X")
    # skid beams over the waist
    sk = DI["skids"]
    skid_top = -1e9
    if WELL:   # beams across the well, flush with the gangways; the boats rest on them
        # between the waist guns (they run in under the gangways), plus one near each end of the well
        gp = [px_ for r_ in P["ports"] if r_["row"] == WELL_CFG.get("gun_row", "Upper") for px_, _ in port_points(r_)]
        gp = [g_ for g_ in gp if WELL[0] < g_ < WELL[1]]
        cand = [(g1 + g2) / 2 for g1, g2 in zip(gp, gp[1:])] + [WELL[0] + 18, WELL[1] - 24]
        beams_px = sorted(c_ for c_ in cand if min(abs(c_ - g_) for g_ in gp) > 15)
        print(f"[well] beams at px {[round(c_) for c_ in beams_px]}")
        for pc in beams_px:
            zt = deck_at(pc, 99.0)                                   # the gangway level
            hw = well_hw(pc) + 0.5
            box((0, yb(pc), zt - 0.17), 2 * hw, 0.32, 0.34, "DarkWood")
            skid_top = max(skid_top, zt)
    for yd in ([] if WELL else sk["y"]):
        pc = d2px(yd); z = deck_at(pc) + sk["height"]
        W = (sk["x"][1] - sk["x"][0]) * MD
        box((dx(sum(sk["x"]) / 2), yb(pc), z), W, 0.3, 0.3, "DarkWood")
        for xd in sk["x"]:
            box((dx(xd), yb(pc), z - sk["height"] / 2), 0.25, 0.25, sk["height"], "DarkWood")
        skid_top = max(skid_top, z + 0.15)
    # boats on the skids: open hull, bottom boards and thwarts visible from above
    BOAT_FACES = set()
    def boat(y0, y1, xd, W, D):
        """Closed boat hull: outer skin, inner skin, gunwale and transom; faces oriented explicitly."""
        pa, pb = d2px(y0), d2px(y1)
        zg = skid_top + D * 0.85            # gunwale amidships
        cx = dx(xd)
        n = 18; m = 9; outer, inner, axis = [], [], []
        for i in range(n):
            t = i / (n - 1)
            yy = yb(pa) + (yb(pb) - yb(pa)) * t
            if t < 0.55:
                hw = W / 2 * max(0.04, math.sin(math.pi * t / 1.1) ** 0.6)
            else:
                hw = W / 2 * (1 - BS["stern_full"] * ((t - 0.55) / 0.45) ** 2)   # full quarters, transom stern
            sh = BS["sheer"] * ((2 * t - 1) ** 2)                     # sheer: ends rise
            dd = D * (0.55 + 0.45 * math.sin(math.pi * min(1, t * 1.15)) ** 0.5)
            ring_o, ring_i = [], []
            for k in range(m):
                a = math.pi * k / (m - 1)                              # 0 = port gunwale .. pi = starboard
                xx = math.cos(a); zz = -math.sin(a) ** 1.4
                ring_o.append(fb.verts.new((cx + hw * xx, yy, zg + sh + dd * zz)))
                hi = max(0.02, hw - 0.07); di = max(0.05, dd - 0.07)
                ring_i.append(fb.verts.new((cx + hi * xx, yy, zg + sh + di * zz)))
            if i == n - 1:   # transom board: inner face set forward by the board thickness
                for v in ring_i: v.co.y -= 0.09 * (1 if yb(pb) > yb(pa) else -1)
            outer.append(ring_o); inner.append(ring_i)
            axis.append(Vector((cx, yy, zg + sh - dd * 0.4)))
        faces = []
        def face(vs, want_out, ref, mat=OCH):
            f = fb.faces.new(vs); f.normal_update()
            d = f.calc_center_median() - ref
            if (f.normal.dot(d) > 0) != want_out: f.normal_flip()
            f.material_index = FI[mat]; faces.append(f)
        for i in range(n - 1):
            for k in range(m - 1):
                face([outer[i][k], outer[i][k + 1], outer[i + 1][k + 1], outer[i + 1][k]], True, axis[i], BS["band"] if k in (0, m - 2) else BS["outside"])
                face([inner[i][k], inner[i][k + 1], inner[i + 1][k + 1], inner[i + 1][k]], False, axis[i], BS["inside"])
            for k in (0, m - 1):   # gunwales: normal up
                f = fb.faces.new([outer[i][k], inner[i][k], inner[i + 1][k], outer[i + 1][k]]); f.normal_update()
                if f.normal.z < 0: f.normal_flip()
                f.material_index = FI["DarkWood"]
        mid = axis[n // 2]
        for e in (0, n - 1):   # stem and transom: outward along the boat axis
            for k in range(m - 1):
                face([outer[e][k], outer[e][k + 1], inner[e][k + 1], inner[e][k]], True, mid)
        face(list(outer[n - 1]), True, mid, BS["band"])         # transom outside
        face(list(inner[n - 1]), False, mid, BS["inside"])      # transom inside
        f = fb.faces.new([outer[n - 1][0], outer[n - 1][m - 1], inner[n - 1][m - 1], inner[n - 1][0]]); f.normal_update()
        if f.normal.z < 0: f.normal_flip()
        f.material_index = FI["DarkWood"]
        # strakes run along the boat: V = along its length, U = round the girth (set here, before the stern boat is
        # turned across the stern; the planar pass at the end leaves these faces alone)
        # U from the strake (ring index k) the vertex is on: every plank follows the boat's own lines, no loops at the ends
        strake = {}
        for ring_ in outer + inner:
            for k_, v_ in enumerate(ring_): strake[v_] = k_
        for f_ in faces:
            for l_ in f_.loops:
                co_ = l_.vert.co
                l_[fuv].uv = (strake.get(l_.vert, 0) * 0.16, co_.y / 1.6)
            BOAT_FACES.add(f_)
        L = abs(yb(pb) - yb(pa))
        def inner_hw(i, z):
            """Half-width of the inner skin of ring i at height z (None: the ring's bottom is above z)."""
            top = inner[i][0].co.z; dep = top - inner[i][m // 2].co.z
            s = (top - z) / dep if dep > 1e-4 else 2
            if s < 0: s = 0
            if s >= 1: return None
            return abs(inner[i][0].co.x - cx) * math.cos(math.asin(s ** (1 / 1.4)))
        # bottom boards: a flat floor that follows the inner skin, so its ends do not poke through the bow and stern
        zf = zg - D * 0.62 + 0.025
        prev = None
        for i in range(n):
            hwf = inner_hw(i, zf)
            cur = None if hwf is None or hwf < 0.06 else (inner[i][0].co.y, hwf - 0.02)
            if prev and cur:
                vs = [fb.verts.new((cx - prev[1], prev[0], zf)), fb.verts.new((cx + prev[1], prev[0], zf)),
                      fb.verts.new((cx + cur[1], cur[0], zf)), fb.verts.new((cx - cur[1], cur[0], zf))]
                f = fb.faces.new(vs); f.normal_update()
                if f.normal.z < 0: f.normal_flip()
                f.material_index = FI["Deck"]
                for l in f.loops: l[fuv].uv = (l.vert.co.x / 1.5, l.vert.co.y / 1.5)
            prev = cur
        for i in range(3, n - 2, 3):
            zt = inner[i][0].co.z - 0.3
            # the narrowest inner width under the thwart's top and over its fore-and-aft breadth
            ws = []
            for j in (i - 1, i, i + 1):
                for z_ in (zt + 0.035, zt - 0.035):
                    w_ = inner_hw(j, z_)
                    if w_ is not None: ws.append((j, w_))
            w0 = min(w_ for j, w_ in ws if j == i)
            gap = abs(inner[i + 1][0].co.y - inner[i][0].co.y)
            for j, w_ in ws:                        # interpolate the neighbours' width at the thwart's edge (0.11 m)
                if j != i: w0 = min(w0, w0 + (w_ - w0) * min(1, 0.11 / gap))
            box((cx, inner[i][0].co.y, zt), (w0 - 0.01) * 2, 0.22, 0.07, "DarkWood")   # thwarts
        box((cx, (yb(pa) + yb(pb)) / 2, zg - D * 0.55), 0.12, L * 0.6, 0.12, "DarkWood")   # oars
    for y0, y1, xd, W, D in DI["boats"]:
        boat(y0, y1, xd, W, D)
    # stern boat on davits: built like the others, then turned across the stern and hung behind the taffrail
    global STERN_BOAT
    STERN_BOAT = None
    sb = DI.get("stern_boat")
    if sb:
        fb.verts.ensure_lookup_table(); v0 = len(fb.verts)
        y0, y1, W, D = sb["y"][0], sb["y"][1], sb["width"], sb["depth"]
        boat(y0, y1, CX, W, D)
        fb.verts.ensure_lookup_table()
        L = abs(yb(d2px(y1)) - yb(d2px(y0)))
        c0 = Vector((0, (yb(d2px(y0)) + yb(d2px(y1))) / 2, skid_top + D * 0.85))
        ty = yb(stern_px(TP["taffrail_z"])) + sb["aft"]
        c1 = Vector((0, ty, zb(TP["taffrail_z"]) + sb["dz"]))
        Mx = Matrix.Translation(c1) @ Matrix.Rotation(math.pi / 2, 4, "Z") @ Matrix.Translation(-c0)
        for v in fb.verts[v0:]: v.co = Mx @ v.co
        STERN_BOAT = (c1, L, W)
    # hammock nettings along the rails
    hm = DI["hammocks"]
    hm_mat = hm.get("material", "Hammocks")
    for side in (-1, 1):
        prev = None
        n = 140
        for i in range(n):
            px = hm["from_px"] + (hm["to_px"] - hm["from_px"]) * i / (n - 1)
            zt_ = top_z(px)
            ho = hull_hb(px, zt_ - 0.05) + hm.get("overhang", -0.02)
            hi = ho - hm["width"]
            zr0 = zt_ - hm.get("sink", 0.0)
            ring = [fb.verts.new((side * hi, yb(px), zb(zr0))), fb.verts.new((side * hi, yb(px), zb(zt_ + hm["height"]))),
                    fb.verts.new((side * ho, yb(px), zb(zt_ + hm["height"]))), fb.verts.new((side * ho, yb(px), zb(zr0)))]
            if prev:
                for k in range(4):
                    k2 = (k + 1) % 4
                    f = fb.faces.new([prev[k], ring[k], ring[k2], prev[k2]])
                    f.material_index = FI[hm_mat]; tube.append(f)
            else:
                tube = [fb.faces.new(ring)]; tube[0].material_index = FI[hm_mat]
            prev = ring
        f = fb.faces.new(list(reversed(prev))); f.material_index = FI[hm_mat]; tube.append(f)
        bmesh.ops.recalc_face_normals(fb, faces=tube)
    # hammock cranes: iron stanchions on the cap rail with rope rails (the netting)
    hc = DI.get("hammock_cranes")
    if hc:
        for side in (-1, 1):
            rails = {h: [] for h in hc["rails"]}
            px = hc["from_px"]
            while px <= hc["to_px"]:
                zt_ = top_z(px) + hm["height"]
                xi = side * (hull_hb(px, top_z(px) - 0.05) - 0.12)
                box((xi, yb(px), zb(zt_ + hc["height"] / 2)), 0.06, 0.06, hc["height"], "Iron")
                for h in hc["rails"]:
                    rails[h].append(Vector((xi, yb(px), zb(zt_ + h))))
                px += hc["step_m"] / SK
            for h, pts in rails.items():
                path_into(fb, pts, 0.03, mi=FI["HullBlack"])
            if hc.get("filled"):   # the nettings stuffed with rolled hammocks
                px = hc["from_px"]; i_ = 0
                while px <= hc["to_px"]:
                    zt_ = top_z(px) + hm["height"]
                    xi = side * (hull_hb(px, top_z(px) - 0.05) - 0.12)
                    hh = hc["height"] * (0.85 + 0.12 * math.sin(i_ * 2.1) * math.cos(i_ * 0.7))
                    body, lash = hammock_roll(i_, hh, Matrix.Translation((xi, yb(px), zb(zt_ + 0.02))))
                    merge(body, "Hammocks2" if (i_ * 7) % 5 in (1, 3) else "Hammocks"); merge(lash, "Rope")
                    px += 0.27 / SK; i_ += 1
    # casks
    for px_, x_, n_ in DI.get("casks", []):
        for k in range(n_):
            c = Vector((x_ + (k % 2) * 0.75, yb(px_) + (k // 2) * 0.75, deck_at(px_, x_)))
            prof = [0.29 + 0.07 * math.sin(math.pi * i / 8) for i in range(9)]          # bulged staves
            tmp = spar_bm(0.95, prof, segs=16, start=0)
            tmp.transform(Matrix.Translation(c))
            merge(tmp, "CaskWood")
            for zz in (0.1, 0.25, 0.7, 0.85):
                r_ = 0.29 + 0.07 * math.sin(math.pi * zz / 0.95) + 0.012
                tmp = spar_bm(0.05, [r_, r_], segs=16, start=zz - 0.025)
                tmp.transform(Matrix.Translation(c)); merge(tmp, "CaskHoop")
            tmp = spar_bm(0.02, [0.27, 0.27], segs=16, start=0.93)                       # head (lid)
            tmp.transform(Matrix.Translation(c)); merge(tmp, "CaskWood")
    # ---- a lived-in deck: what the gun crews keep at hand, rope flaked down, shot in racks
    def ball(c, r=0.085):
        tmp = bmesh.new(); tmp.loops.layers.uv.new()
        bmesh.ops.create_uvsphere(tmp, u_segments=8, v_segments=5, radius=r)
        tmp.transform(Matrix.Translation(Vector(c))); dress_merge(tmp, "Iron")
    for breech, ax_, L, pport, dz in GUNS_OPEN:
        along = Vector((0, 1, 0))
        inb = -ax_                                                   # inboard
        # train tackle and breeching flaked down behind the gun
        flemish_into(DRESS, breech + inb * 0.9 + along * 0.55 + Vector((0, 0, dz - breech.z)), 0.3, mi=DRI["Rope"])
        flemish_into(DRESS, breech + inb * 0.9 - along * 0.55 + Vector((0, 0, dz - breech.z)), 0.26, mi=DRI["Rope"])
        # side tackles: from the carriage to ring bolts in the side, a double block at each end
        for sgn in (-1, 1):
            a_ = breech + ax_ * 0.55 + along * (0.38 * sgn); a_.z = dz + 0.45
            b_ = pport - ax_ * 0.55 + along * (0.95 * sgn); b_.z = dz + 0.55
            ba = a_ + (b_ - a_) * 0.18; bb = a_ + (b_ - a_) * 0.82
            for c_ in (ba, bb):
                dress_merge(_block_bm(c_, b_ - a_), "DarkWood")
            for off in (-0.035, 0.035):
                o_ = Vector((0, 0, off))
                path_into(DRESS, [ba + o_, bb + o_], 0.014, mi=DRI["Rope"])
            path_into(DRESS, [a_, ba], 0.02, mi=DRI["Rope"]); path_into(DRESS, [bb, b_], 0.02, mi=DRI["Rope"])
            ring = b_ + ax_ * 0.02
            dress_cyl(ring, 0.06, 0.02, "Iron", axis="X", segs=8)
        # rammer and sponge on the deck alongside
        a = pport - ax_ * 0.7 + along * 0.8; a.z = dz + 0.05     # the outer end, just inside the side
        dress_cyl(a - ax_ * 1.3, 0.03, 2.6, "DarkWood", axis="X", segs=6)
        dress_cyl(a - ax_ * 2.5, 0.08, 0.3, "Hammocks", axis="X", segs=8)
        # shot rack between this port and the next, against the side
        for sgn in (1, -1):
            if sgn < 0 and pport.y > 0: continue                     # one rack per gap
            rc = pport - ax_ * 0.55 + along * (1.6 * sgn); rc.z = dz
            box((rc.x, rc.y, rc.z + 0.08), 0.24, 1.3, 0.16, "DarkWood")
            # the garland holds 7, but how many are in it varies (some taken to the guns, gaps here and there)
            rr_ = random.Random(int(abs(rc.y) * 1000) + int(abs(rc.x) * 7) + P.get("props", {}).get("seed", 0))
            n_ = rr_.choice((0, 2, 3, 4, 5, 6, 7, 7))
            slots = sorted(rr_.sample(range(7), n_))
            for k in slots:
                ball((rc.x, rc.y - 0.54 + 0.18 * k, rc.z + 0.24))
    # chain pumps by the mainmast: case, cistern, crank with handles
    mpx = M["Main"]["x_px"]
    for sx_ in (-1, 1):
        pc_ = mpx + 26; z = deck_at(pc_, sx_ * 1.4); c = Vector((sx_ * 1.4, yb(pc_), z))
        cyl(c + Vector((0, 0, 0.45)), 0.28, 0.9, "DarkWood", segs=12)
        box((c.x, c.y, c.z + 0.95), 0.7, 0.9, 0.2, "DarkWood")
        for sy_ in (-1, 1):
            box((c.x, c.y + sy_ * 0.42, c.z + 1.25), 0.16, 0.12, 0.6, "DarkWood")
        cyl(c + Vector((0, 0, 1.45)), 0.05, 1.3, "Iron", axis="Y", segs=6)
        for sy_ in (-1, 1):
            box((c.x + 0.25, c.y + sy_ * 0.7, c.z + 1.3), 0.5, 0.05, 0.05, "Iron")
    # scuttlebutt: the drinking-water cask with a lid, forward of the mainmast
    pc_ = mpx - 40; z = deck_at(pc_)
    c = Vector((0.0, yb(pc_), z))
    prof = [0.36 + 0.06 * math.sin(math.pi * i / 6) for i in range(7)]
    tmp = spar_bm(1.0, prof, segs=16, start=0); tmp.transform(Matrix.Translation(c)); merge(tmp, "CaskWood")
    for zz in (0.12, 0.88):
        tmp = spar_bm(0.06, [0.4, 0.4], segs=16, start=zz - 0.03); tmp.transform(Matrix.Translation(c)); merge(tmp, "CaskHoop")
    cyl(c + Vector((0, 0, 1.02)), 0.4, 0.05, "DarkWood", segs=16)
    # spare spars stowed on the skids, beside the boats
    sk = DI["skids"]
    ya_, yb2 = yb(d2px(sk["y"][0])) - 1.0, yb(d2px(sk["y"][-1])) + 1.0
    if WELL:   # one spar each side, between the outer boats and the well's rails
        # the well's real half-width over the skids: `half_width` 99 means "no limit, the beam less the gangway" (BHR),
        # so the raw number put the spars ~99 m out over the sea (#156)
        _px = np.linspace(d2px(sk["y"][0]), d2px(sk["y"][-1]), 9)
        _hw = min(WELL_CFG.get("half_width", 99.0), min(well_hw(p_) for p_ in _px))
        xs_ = [(s_ * (_hw - 0.22), 0.14) for s_ in (-1, 1)] if "half_width" in WELL_CFG else []
        print(f"[spares] spars on the skids at x = ±{_hw - 0.22:.2f} m (well half-width {_hw:.2f})")
    else:
        xs_ = [(dx(xd), r_) for xd, r_ in ((sk["x"][0] + 12, 0.16), (sk["x"][0] + 22, 0.12), (sk["x"][1] - 12, 0.16), (sk["x"][1] - 22, 0.12))]
    for x_, r_ in xs_:
        cyl((x_, (ya_ + yb2) / 2, skid_top + r_), r_, abs(yb2 - ya_), "MastWood", axis="Y", segs=8)
    for f in fb.faces:
        if f in BOAT_FACES or FIT_MATS[f.material_index] == "Rope": continue      # (ropes carry their own UVs)
        for l in f.loops:
            co = l.vert.co
            l[fuv].uv = ((co.y + co.x) / 2.0, co.z / 2.0) if abs(f.normal.z) < 0.7 else (co.x / 2.0, co.y / 2.0)
    new_obj("DeckFittings", fb, FIT_MATS, parent=root)
    if HELM is not None:
        pc = d2px(DI["wheel"][0]); hz_ = deck_at(pc) + DI.get("wheel_radius", 0.8) + 0.55
        new_obj("HelmWheel", HELM, ["DarkWood", "Iron", "MastWood"], parent=root, loc=(0, yb(pc), hz_))
        RIG["helm_wheel"] = {"node": "HelmWheel", "axis": "z", "pos": v3(Vector((0, yb(pc), hz_)))}
        print(f"[helm] HelmWheel at y {yb(pc):.2f} z {hz_:.2f} (axle along Blender Y = Unity local Z)")
    if CB.faces: new_obj("Companions", CB, FIT_MATS, parent=root)
    if HOLES:                                                   # open the deck where the companion ladders go down
        hb_ = bmesh.new(); hb_.from_mesh(hull.data)
        for x0_, x1_, y0_, y1_, zh in HOLES:
            for co_, no_ in (((x0_, 0, 0), (1, 0, 0)), ((x1_, 0, 0), (1, 0, 0)), ((0, y0_, 0), (0, 1, 0)), ((0, y1_, 0), (0, 1, 0))):
                deck_f = [f for f in hb_.faces if f.material_index == 3 and abs(f.calc_center_median().z - zh) < 0.4]
                geom = list({v for f in deck_f for v in f.verts}) + list({e for f in deck_f for e in f.edges}) + deck_f
                bmesh.ops.bisect_plane(hb_, geom=geom, plane_co=co_, plane_no=no_)
            dead = [f for f in hb_.faces if f.material_index == 3 and abs(f.calc_center_median().z - zh) < 0.4
                    and x0_ < f.calc_center_median().x < x1_ and y0_ < f.calc_center_median().y < y1_]
            bmesh.ops.delete(hb_, geom=dead, context="FACES")
            print("[companion] hole %.2fx%.2f m, %d deck faces removed" % (x1_ - x0_, y1_ - y0_, len(dead)))
        hb_.to_mesh(hull.data); hb_.free()

# ---------------------------------------------------------------- hull details (head, stern galleries, channels...)
HD = P.get("hull_details")
if HD:
    for mn, args in (("DarkWood", ("WoodDark", (0.9, 0.85, 0.8))),):
        if mn not in MATS: material(mn, *args)
    # gold leaf: a metal (full metallic, warm gold albedo), not yellow paint
    # (Tools/Textures/make_gold_texture.py: leaves, crinkles, patina)
    material("Gilt", "Shared/Gilt_GoldLeaf", (1.0, 1.0, 1.0), rough=0.32, metal=1.0)
    material("FigureHeadGilt", "Shared/Gilt_GoldLeaf", (1.03, 1.02, 1.0), rough=0.3, metal=1.0)
    material("RoyalBlue", color=(0.05, 0.09, 0.32), rough=0.5)
    material("RoyalRed", color=(0.45, 0.04, 0.03), rough=0.5)
    DET_MATS = ["HullBlack", OCH, "DarkWood", "Iron", "SternGlass", "Gilt", "Deck", "FigureHeadGilt", "RoyalBlue", "RoyalRed", "Rope", "PortBlack"]
    if WELL and WELL_CFG.get("rail") == "hammocks": DET_MATS += ["Hammocks", "Hammocks2"]
    FIG = HD["head"].get("figure", "arms")             # figurehead: royal arms, a standing woman, ... or "model" (figure_model)
    FIG_MAT = HD["head"].get("figure_material", "FigureHeadGilt")
    if FIG_MAT == "Bronze" and "Bronze" not in MATS:   # (Bon Homme Richard: 'polena in bronzo' on the kit plans)
        material("Bronze", "Shared/Gilt_GoldLeaf", (0.36, 0.29, 0.2), rough=0.5, metal=1.0)
    if FIG_MAT not in DET_MATS: DET_MATS.append(FIG_MAT)
    DM = {n: i for i, n in enumerate(DET_MATS)}
    X, Y, Z = Vector((1, 0, 0)), Vector((0, 1, 0)), Vector((0, 0, 1))
    db = bmesh.new(); duv = db.loops.layers.uv.new()
    def dbox(c, sx, sy, sz, mat, ax=X, ay=Y, az=Z):
        add_box(db, duv, c, ax, ay, az, sx, sy, sz, DM[mat], 2.0)
    def dmerge(tmp, mat=None, recalc=False):
        if recalc:
            tmp.normal_update()   # stale normals after a mirrored transform mislead recalc
            bmesh.ops.recalc_face_normals(tmp, faces=tmp.faces)
        if mat is not None:
            for f in tmp.faces: f.material_index = DM[mat]
        if not tmp.loops.layers.uv.active: tmp.loops.layers.uv.new()
        me = bpy.data.meshes.new("tmp"); tmp.to_mesh(me); tmp.free(); db.from_mesh(me); bpy.data.meshes.remove(me)
    def frame_box(bm_, c, d, side_hint, sx, sy, sz, mi):
        """Box with its X axis along d (length sx)."""
        d = Vector(d).normalized()
        ay = Z.cross(d)
        if ay.length < 1e-3: ay = Y.cross(d)
        ay.normalize(); az = d.cross(ay).normalized()
        uvl = bm_.loops.layers.uv.active or bm_.loops.layers.uv.new()
        add_box(bm_, uvl, c, d, ay, az, sx, sy, sz, mi, 2.0)
    def tube_path(pts, r, segs=6):
        bm_ = bmesh.new(); uvl = bm_.loops.layers.uv.new()
        pts = [Vector(p) for p in pts]
        rings_ = []
        for i, p in enumerate(pts):
            t = (pts[min(i + 1, len(pts) - 1)] - pts[max(i - 1, 0)]).normalized()
            a = t.cross(Z)
            if a.length < 1e-3: a = t.cross(X)
            a.normalize(); b = t.cross(a).normalized()
            rings_.append([bm_.verts.new(p + (a * math.cos(2 * math.pi * s / segs) + b * math.sin(2 * math.pi * s / segs)) * r)
                           for s in range(segs)])
        for i in range(len(rings_) - 1):
            for s in range(segs):
                s2 = (s + 1) % segs
                f = bm_.faces.new([rings_[i][s], rings_[i][s2], rings_[i + 1][s2], rings_[i + 1][s]])
                for l, (uu, vv) in zip(f.loops, [(s, i), (s + 1, i), (s + 1, i + 1), (s, i + 1)]):
                    l[uvl].uv = (uu / segs, vv / 4)
        bm_.faces.new(list(reversed(rings_[0]))); bm_.faces.new(rings_[-1])
        bmesh.ops.recalc_face_normals(bm_, faces=bm_.faces)
        return bm_
    def bezier(p0, p1, p2, n=12):
        p0, p1, p2 = Vector(p0), Vector(p1), Vector(p2)
        return [(1 - t) ** 2 * p0 + 2 * (1 - t) * t * p1 + t * t * p2 for t in (i / (n - 1) for i in range(n))]
    def blob(c, sx, sy, sz, mat, u=10, v=7):
        tmp = bmesh.new(); tmp.loops.layers.uv.new()
        bmesh.ops.create_uvsphere(tmp, u_segments=u, v_segments=v, radius=1.0)
        tmp.transform(Matrix.Translation(Vector(c)) @ Matrix.Diagonal((sx, sy, sz, 1)))
        dmerge(tmp, mat, recalc=True)
    def deck_at(px, x=0.0): return zb(deck_kz(px, x))

    # ---- head: figurehead, head rails, head grating
    knee_top = sorted(pts_top)               # (col, row) along the top of the head knee
    fig_col, fig_row = knee_top[0]
    fig = Vector((0, yb(fig_col), zb((KB - fig_row) * SK)))
    zh = HD["head"]["platform_z"]
    bh_px = stem_px(zh)
    print(f"[head] knee tip col {fig_col} z {(KB - fig_row) * SK:.2f}  Z_HEAD {Z_HEAD:.2f}  stem@head {bh_px:.0f}px  "
          f"bulkhead hb {hb_stem(zh):.2f}  bow top {TP['bow_z']}")
    # figurehead: shield (royal arms) with two supporters, leaning forward on the stem head
    fz = HD["head"]["figure_up"]
    # royal arms: quartered shield with a gilt rim, crown, two cupids with wings, a scroll; trailboards along the knee
    def ell(c, axes, radii, mat, u=12, v=8):
        tmp = bmesh.new(); tmp.loops.layers.uv.new()
        bmesh.ops.create_uvsphere(tmp, u_segments=u, v_segments=v, radius=1.0)
        Mx = Matrix((axes[0] * radii[0], axes[1] * radii[1], axes[2] * radii[2])).transposed().to_4x4()
        Mx.translation = Vector(c); tmp.transform(Mx)
        dmerge(tmp, mat, recalc=True)
    if FIG == "woman":
        # a standing woman leaning out over the cutwater: lofted robe and body, head with hair, arms, a sash
        lean = math.radians(HD["head"].get("figure_lean", 28)); Hf = HD["head"].get("figure_height", 2.3)
        U_ = Vector((0, -math.sin(lean), math.cos(lean)))     # up the figure (leans forward, bow = -Y)
        N_ = Vector((0, -math.cos(lean), -math.sin(lean)))    # facing forward
        B0 = fig + Vector((0, 0.3, fz * 0.5))
        # (t up the figure, half-width across, half-depth, forward offset of the ring centre)
        PROF_ = [(0.0, 0.13, 0.12, 0.02), (0.04, 0.2, 0.17, 0.03), (0.16, 0.25, 0.2, 0.04), (0.32, 0.24, 0.19, 0.03),
                 (0.46, 0.21, 0.16, 0.02), (0.54, 0.2, 0.15, 0.0), (0.62, 0.14, 0.11, 0.0), (0.7, 0.18, 0.13, 0.02),
                 (0.78, 0.22, 0.11, 0.0), (0.83, 0.12, 0.08, 0.0), (0.86, 0.055, 0.055, 0.01)]
        tmp = bmesh.new(); tmp.loops.layers.uv.new(); SEGF = 16; rings_ = []
        for t_, rx, rn, dn in PROF_:
            c_ = B0 + U_ * (t_ * Hf) + N_ * dn
            rings_.append([tmp.verts.new(c_ + X * (rx * math.cos(2 * math.pi * k / SEGF)) + N_ * (rn * math.sin(2 * math.pi * k / SEGF)))
                           for k in range(SEGF)])
        for i in range(len(rings_) - 1):
            for k in range(SEGF):
                k2 = (k + 1) % SEGF
                tmp.faces.new([rings_[i][k], rings_[i][k2], rings_[i + 1][k2], rings_[i + 1][k]])
        tmp.faces.new(list(reversed(rings_[0]))); tmp.faces.new(rings_[-1])
        for f in tmp.faces: f.smooth = True
        dmerge(tmp, FIG_MAT, recalc=True)
        P_ = lambda t_, x_, n_: B0 + U_ * (t_ * Hf) + X * x_ + N_ * n_
        for sx_ in (-1, 1):
            ell(P_(0.71, sx_ * 0.085, 0.1), (X, U_, N_), (0.075, 0.07, 0.065), FIG_MAT, 10, 6)          # breasts
            arm = [P_(0.79, sx_ * 0.21, 0.0), P_(0.7, sx_ * 0.27, 0.04), P_(0.62, sx_ * 0.24, 0.12), P_(0.56, sx_ * 0.12, 0.2)]
            dmerge(tube_path(arm, 0.045, 6), FIG_MAT)
            ell(arm[-1] + N_ * 0.02, (X, U_, N_), (0.05, 0.06, 0.04), FIG_MAT, 8, 5)                      # hands
        ell(P_(0.905, 0, 0.03), (X, U_, N_), (0.09, 0.12, 0.105), FIG_MAT, 12, 8)                          # head
        ell(P_(0.925, 0, -0.03), (X, U_, N_), (0.1, 0.1, 0.1), FIG_MAT, 10, 6)                             # hair
        ell(P_(0.935, 0, -0.12), (X, U_, N_), (0.06, 0.06, 0.06), FIG_MAT, 8, 5)                           # bun
        sash = [P_(0.79, -0.2, 0.06), P_(0.68, -0.05, 0.15), P_(0.55, 0.12, 0.19), P_(0.42, 0.23, 0.15), P_(0.3, 0.25, 0.1)]
        dmerge(tube_path(sash, 0.04, 6), FIG_MAT)
        for xf in (-0.13, -0.05, 0.05, 0.13):                                                             # folds of the robe
            dmerge(tube_path([P_(0.5, xf, 0.155), P_(0.3, xf * 1.25, 0.19), P_(0.05, xf * 1.1, 0.19)], 0.025, 5), FIG_MAT)
    elif FIG == "warrior":
        # HMS Ajax: the hero in a crested helmet and a kilted cuirass, a great oval shield on his right (starboard)
        # arm, the sword raised in the left; leaning out over the cutwater
        lean = math.radians(HD["head"].get("figure_lean", 25)); Hf = HD["head"].get("figure_height", 2.1)
        U_ = Vector((0, -math.sin(lean), math.cos(lean)))
        N_ = Vector((0, -math.cos(lean), -math.sin(lean)))
        B0 = fig + Vector((0, 0.3, fz * 0.5))
        P_ = lambda t_, x_, n_: B0 + U_ * (t_ * Hf) + X * x_ + N_ * n_
        # (t up the figure, half-width across, half-depth, forward offset): legs, kilt, cuirass, shoulders, neck
        PROF_ = [(0.0, 0.14, 0.12, 0.02), (0.06, 0.17, 0.14, 0.03), (0.2, 0.2, 0.15, 0.04), (0.27, 0.25, 0.18, 0.05),
                 (0.38, 0.24, 0.17, 0.04), (0.43, 0.19, 0.14, 0.02), (0.47, 0.2, 0.15, 0.02), (0.58, 0.23, 0.17, 0.03),
                 (0.67, 0.28, 0.17, 0.03), (0.73, 0.3, 0.15, 0.01), (0.77, 0.2, 0.11, 0.0), (0.79, 0.075, 0.075, 0.01),
                 (0.82, 0.07, 0.07, 0.01)]
        tmp = bmesh.new(); tmp.loops.layers.uv.new(); SEGF = 16; rings_ = []
        for t_, rx, rn, dn in PROF_:
            c_ = B0 + U_ * (t_ * Hf) + N_ * dn
            rings_.append([tmp.verts.new(c_ + X * (rx * math.cos(2 * math.pi * k / SEGF)) + N_ * (rn * math.sin(2 * math.pi * k / SEGF)))
                           for k in range(SEGF)])
        for i in range(len(rings_) - 1):
            for k in range(SEGF):
                k2 = (k + 1) % SEGF
                tmp.faces.new([rings_[i][k], rings_[i][k2], rings_[i + 1][k2], rings_[i + 1][k]])
        tmp.faces.new(list(reversed(rings_[0]))); tmp.faces.new(rings_[-1])
        for f in tmp.faces: f.smooth = True
        dmerge(tmp, FIG_MAT, recalc=True)
        belt = [P_(0.45, 0.2 * math.cos(2 * math.pi * k / 16), 0.02 + 0.15 * math.sin(2 * math.pi * k / 16)) for k in range(17)]
        dmerge(tube_path(belt, 0.03, 5), FIG_MAT)
        for xf in (-0.16, -0.08, 0.0, 0.08, 0.16):                                                         # kilt strips
            dmerge(tube_path([P_(0.42, xf * 0.9, 0.17), P_(0.32, xf * 1.2, 0.21), P_(0.22, xf * 1.25, 0.2)], 0.022, 5), FIG_MAT)
        for sx_ in (-1, 1):
            ell(P_(0.735, sx_ * 0.27, 0.02), (X, U_, N_), (0.1, 0.07, 0.11), FIG_MAT, 10, 6)              # pauldrons
            ell(P_(0.64, sx_ * 0.1, 0.17), (X, U_, N_), (0.09, 0.07, 0.04), FIG_MAT, 8, 5)                # cuirass chest
        ell(P_(0.88, 0, 0.03), (X, U_, N_), (0.095, 0.12, 0.105), FIG_MAT, 12, 8)                          # head
        ell(P_(0.905, 0, 0.0), (X, U_, N_), (0.115, 0.1, 0.13), FIG_MAT, 12, 8)                            # helmet bowl
        ell(P_(0.86, 0, 0.12), (X, U_, N_), (0.1, 0.03, 0.05), FIG_MAT, 8, 5)                              # brow / visor
        crest = [P_(0.93, 0, 0.12), P_(0.985, 0, 0.04), P_(0.99, 0, -0.08), P_(0.95, 0, -0.2), P_(0.88, 0, -0.27)]
        dmerge(tube_path(crest, 0.05, 6), FIG_MAT)                                                        # horsehair crest
        for t_c, n_c in ((0.97, 0.06), (0.985, -0.03), (0.965, -0.13), (0.92, -0.22)):
            ell(P_(t_c, 0, n_c), (X, U_, N_), (0.03, 0.06, 0.07), FIG_MAT, 8, 5)
        # the great oval shield on the right (starboard, -X) arm, its face out to the side and a little forward
        SN_ = (X * -0.85 + N_ * 0.53).normalized(); SU_ = U_; SX_ = SN_.cross(SU_).normalized()
        Sc = P_(0.55, -0.36, 0.1)
        ell(Sc, (SX_, SU_, SN_), (0.36, 0.5, 0.06), FIG_MAT, 16, 8)
        rim = [Sc + SN_ * 0.03 + SX_ * (0.37 * math.cos(2 * math.pi * k / 24)) + SU_ * (0.51 * math.sin(2 * math.pi * k / 24)) for k in range(25)]
        dmerge(tube_path(rim, 0.035, 6), FIG_MAT)
        ell(Sc + SN_ * 0.06, (SX_, SU_, SN_), (0.11, 0.11, 0.06), FIG_MAT, 10, 6)                          # boss
        dmerge(tube_path([P_(0.74, -0.27, 0.0), P_(0.64, -0.3, 0.06), P_(0.56, -0.3, 0.1)], 0.05, 6), FIG_MAT)  # shield arm
        # the left arm raised with the sword
        arm = [P_(0.75, 0.27, 0.0), P_(0.85, 0.34, 0.06), P_(0.97, 0.32, 0.14)]
        dmerge(tube_path(arm, 0.05, 6), FIG_MAT)
        hand = arm[-1] + U_ * 0.04
        ell(hand, (X, U_, N_), (0.05, 0.06, 0.05), FIG_MAT, 8, 5)
        blade_d = (U_ * 0.8 + N_ * 0.6).normalized()
        dbox(hand + blade_d * 0.08, 0.22, 0.04, 0.04, FIG_MAT)                                            # guard
        dmerge(tube_path([hand + blade_d * 0.1, hand + blade_d * 0.65, hand + blade_d * 0.78], 0.025, 4), FIG_MAT)
        # cloak flowing back from the shoulders
        for sx_ in (-1, 1):
            dmerge(tube_path([P_(0.74, sx_ * 0.2, -0.12), P_(0.55, sx_ * 0.24, -0.22), P_(0.32, sx_ * 0.2, -0.28),
                              P_(0.15, sx_ * 0.12, -0.25)], 0.05, 6), FIG_MAT)
    elif FIG == "model":
        pass                                                         # a finished mesh, put on after the trim (below)
    else:
        lean = math.radians(15)
        U_ = Vector((0, math.sin(lean), math.cos(lean)))          # up the shield (leans aft)
        N_ = Vector((0, -math.cos(lean), math.sin(lean)))         # facing forward
        S_ = fig + Vector((0, 0.3, fz + 0.15))
        ell(S_, (X, U_, N_), (0.55, 0.7, 0.14), "FigureHeadGilt")
        for qx, qy, mat in ((-1, 1, "RoyalRed"), (1, 1, "RoyalBlue"), (-1, -1, "RoyalBlue"), (1, -1, "RoyalRed")):
            ell(S_ + N_ * 0.11 + X * (0.24 * qx) + U_ * (0.3 * qy), (X, U_, N_), (0.2, 0.26, 0.04), mat, 10, 6)
        rim = [S_ + N_ * 0.07 + X * (0.57 * math.cos(2 * math.pi * k / 24)) + U_ * (0.72 * math.sin(2 * math.pi * k / 24)) for k in range(25)]
        dmerge(tube_path(rim, 0.05, 6), "FigureHeadGilt")
        C2 = S_ + U_ * 0.92 + N_ * 0.02                              # crown
        ell(C2, (X, U_, N_), (0.3, 0.1, 0.24), "FigureHeadGilt", 12, 6)
        for ax_h in (X, N_):
            arc = [C2 + (ax_h * math.cos(math.pi * k / 10) * 0.28 + U_ * math.sin(math.pi * k / 10) * 0.32) for k in range(11)]
            dmerge(tube_path(arc, 0.035, 5), "FigureHeadGilt")
        ell(C2 + U_ * 0.38, (X, U_, N_), (0.08, 0.08, 0.08), "FigureHeadGilt", 8, 5)
        dbox(C2 + U_ * 0.52, 0.04, 0.04, 0.2, "FigureHeadGilt"); dbox(C2 + U_ * 0.54, 0.14, 0.04, 0.04, "FigureHeadGilt")
        for s in (-1, 1):                                            # cupids holding the shield
            B_ = S_ + X * (s * 0.88) - U_ * 0.05 + N_ * 0.02
            ell(B_, (X, U_, N_), (0.18, 0.3, 0.17), "FigureHeadGilt", 10, 6)
            ell(B_ + U_ * 0.42, (X, U_, N_), (0.15, 0.16, 0.15), "FigureHeadGilt", 10, 6)
            Wd = (X * s * 0.6 + U_ * 0.8).normalized()
            ell(B_ + X * (s * 0.2) + U_ * 0.25 - N_ * 0.12, (Wd, Wd.cross(N_).normalized(), N_), (0.32, 0.14, 0.04), "FigureHeadGilt", 10, 6)
            dmerge(tube_path([B_ + U_ * 0.18 + X * (-s * 0.1), B_ + U_ * 0.3 + X * (-s * 0.35) + N_ * 0.05], 0.05, 5), "FigureHeadGilt")
            dmerge(tube_path([B_ - U_ * 0.25, B_ - U_ * 0.55 + X * (s * 0.08) + N_ * 0.08], 0.06, 5), "FigureHeadGilt")
        Bs = S_ - U_ * 0.92 + N_ * 0.05                              # scroll with curled ends
        scroll = []
        for k in range(25):
            t = -1 + 2 * k / 24
            scroll.append(Bs + X * (0.8 * t) + U_ * (0.06 * math.sin(math.pi * t * 2)))
        dmerge(tube_path(scroll, 0.07, 6), "FigureHeadGilt")
        for s in (-1, 1):
            cur = [Bs + X * (s * (0.8 + 0.14 * math.sin(a))) + U_ * (0.14 - 0.14 * math.cos(a)) * 1.0 for a in
                   (math.pi * k / 8 for k in range(13))]
            dmerge(tube_path(cur, 0.05, 5), "FigureHeadGilt")
    blob(fig + Vector((0, 0.75, fz - 0.75)), 0.32, 0.6, 0.35, OCH)      # bracket on the stem head
    for s in (-1, 1):                                            # trailboards: carved gilt mouldings along the knee
        for dz_ in (0.35, 0.85):
            top_by_col = {}
            for c, r in knee_top: top_by_col[c] = min(r, top_by_col.get(c, r))
            cols = sorted(top_by_col)[::4]
            tb_ = [Vector((s * 0.27, yb(c), zb((KB - top_by_col[c]) * SK) - dz_)) for c in cols if (KB - top_by_col[c]) * SK - dz_ > WL + 1.0]
            tb_ = [q for i, q in enumerate(tb_) if i == 0 or q.z >= tb_[i - 1].z - 0.05]
            if len(tb_) > 2: dmerge(tube_path(tb_, 0.06, 5), "Gilt")
    # head grating platform between the bulkhead and the figure
    # one smoothly tapered slab (curved sides), a grating of battens on it
    y_bh = yb(bh_px); w_bh = hb_stem(zh) * HD["head"].get("platform_width", 0.9)
    ny = 16; y_end = fig.y + 0.8
    def hw_at(t): return 0.35 + (w_bh - 0.35) * (1 - t) ** 0.7
    tmp = bmesh.new(); tmp.loops.layers.uv.new()
    rows = []
    for i in range(ny + 1):
        t = i / ny; yy = y_bh + (y_end - y_bh) * t; w = hw_at(t)
        rows.append([tmp.verts.new((x_, yy, zb(zh) + dz_)) for x_, dz_ in ((-w, 0.08), (w, 0.08), (w, -0.08), (-w, -0.08))])
    for i in range(ny):
        for k in range(4):
            k2 = (k + 1) % 4
            tmp.faces.new([rows[i][k], rows[i][k2], rows[i + 1][k2], rows[i + 1][k]])
    tmp.faces.new(rows[0]); tmp.faces.new(list(reversed(rows[-1])))
    dmerge(tmp, "Deck", recalc=True)
    L_h = abs(y_end - y_bh)
    for i in range(1, int(L_h / 0.3)):                      # transverse battens
        t = i * 0.3 / L_h
        dbox((0, y_bh + (y_end - y_bh) * t, zb(zh) + 0.11), 2 * hw_at(t) - 0.1, 0.07, 0.06, "DarkWood")
    for x_ in [-1.2, -0.8, -0.4, 0, 0.4, 0.8, 1.2]:          # longitudinal battens where the slab is wide enough
        t_max = 1.0
        while t_max > 0 and hw_at(t_max) < abs(x_) + 0.1: t_max -= 0.02
        if t_max <= 0.05: continue
        y2 = y_bh + (y_end - y_bh) * t_max
        dbox((x_, (y_bh + y2) / 2, zb(zh) + 0.13), 0.07, abs(y2 - y_bh), 0.05, "DarkWood")
    # head rails: three per side from the bulkhead sweeping down and forward to the figure; or each rail's own line
    # off the profile ("rails_curves": [[keel px, z of its lower edge], ...] aft -> forward, shape): on the bow's side
    # while the hull is there, then closing in to the figure's back
    RCV = HD["head"].get("rails_curves")
    for s in (-1, 1):
        for k, cv in enumerate(RCV or []):
            cv = sorted(cv, key=lambda q: -q[0]); r_ = 0.09 if k else 0.12
            px_end = cv[-1][0]; pts_ = []
            for i_ in range(25):
                pxq = cv[0][0] + (px_end - cv[0][0]) * i_ / 24
                zq = Curve(cv)(pxq) + r_
                x_hull = hull_hb(pxq, zq) - 0.08 if pxq > stem_px(zq) + 1 else 0.0
                # past the stem: from the bow's side in to the figure (0.35 off the centre line)
                px_st = stem_px(zq)
                if pxq <= px_st + 1:
                    t_ = (px_st - pxq) / max(1.0, px_st - px_end)
                    x_s = max(0.35, hull_hb(px_st + 1, zq) - 0.08)
                    x_hull = x_s + (0.35 - x_s) * smoothstep(0.0, 1.0, t_)
                pts_.append((s * max(0.3, x_hull), yb(pxq), zb(zq)))
            dmerge(tube_path(pts_, r_, 6), OCH)
        for k, dz in enumerate([] if RCV else HD["head"]["rails_dz"]):
            z0 = zh + dz
            p0 = (s * (hb_stem(z0) - 0.1), yb(stem_px(z0)) + 0.05, zb(z0))
            hs_ = hb_stem(z0)
            RF = HD["head"].get("rails_from_px")      # round bow (HMS Ajax): the rails start on the bow's side
            if RF:
                z0 += HD["head"].get("rails_rise", 0.0)
                hs_ = hull_hb(RF, z0); p0 = (s * (hs_ - 0.1), yb(RF), zb(z0))
            p2 = (s * 0.35, fig.y + 0.7 + 0.15 * k, fig.z + fz - 0.5 - 0.25 * k)
            if "rails_end_z" in HD["head"]:          # where each rail meets the figure, keel z (HMS Ajax)
                p2 = (p2[0], p2[1], zb(HD["head"]["rails_end_z"][k]))
            sag_ = HD["head"].get("rails_sag", 0.9)
            p1 = (s * (hs_ * 0.55 + 0.3), (p0[1] + p2[1]) / 2 + 0.4, min(p0[2], p2[2]) - sag_ + 0.2 * k)
            dmerge(tube_path(bezier(p0, p1, p2, 14), 0.09 if k else 0.12, 6), OCH)
        # timber head (upright) at the bulkhead corner
        dbox((s * (hb_stem(zh) - 0.15), y_bh - 0.1, zb(zh + 0.9)), 0.25, 0.25, 1.8, OCH)

    # ---- beakhead bulkhead: a row of arches (ochre pilasters and arches on black panels) from the head platform
    # up past the forecastle deck, like the reference model
    BA = HD["head"].get("bulkhead_arches")
    if BA:
        z0 = zh + 0.2; z1 = deck_top(bh_px) + BA.get("above_deck", 0.9)
        zs_ = [z0 + (z1 - z0) * i / 8 for i in range(9)]
        yfr = min(yb(stem_px(z_)) for z_ in zs_) - 0.03
        rake_ = max(yb(stem_px(z_)) for z_ in zs_) - yfr
        w = min(hb_stem(z_) for z_ in zs_) - BA.get("inset", 0.3)
        n = max(3, round(2 * w / BA.get("bay", 1.3)))
        bw = 2 * w / n; r = bw / 2 - 0.1
        print(f"[bulkhead] arches {n} x {bw:.2f} m, z {z0:.2f}-{z1:.2f}, face rake {rake_:.2f} m")
        zm, H_ = zb((z0 + z1) / 2), z1 - z0
        for i in range(n):
            xc = -w + bw * (i + 0.5)
            dbox((xc, yfr + 0.03, zm), bw - 0.1, 0.04, H_, "PortBlack")                       # dark panel
            zc_ = zb(z1) - r - 0.1
            arc = [Vector((xc - r * math.cos(math.pi * j / 10), yfr - 0.02, zc_ + r * math.sin(math.pi * j / 10))) for j in range(11)]
            dmerge(tube_path(arc, 0.07, 6), OCH)
        for i in range(n + 1):
            dbox((-w + bw * i, yfr - 0.02, zm), 0.2, 0.1, H_, OCH)                    # pilasters
        dbox((0, yfr - 0.03, zb(z1) + 0.06), 2 * w + 0.2, 0.12, 0.14, OCH)           # cornice
        dbox((0, yfr - 0.03, zb(z0) + 0.05), 2 * w + 0.2, 0.12, 0.1, OCH)            # sill

    # ---- catheads + anchors
    ch = HD["cathead"]
    pc = stem_px(TP["bow_z"]) + ch["aft_px"]
    zc = top_z(pc) - ch["below_rail"]
    if ch.get("tip"):                  # measured end block [keel px, z] off the profile (shape): back along the timber
        _a = math.radians(ch["angle"]); _d = Vector((math.cos(_a), -math.sin(_a), 0.12)).normalized()
        pc = ch["tip"][0] - _d.y * ch["length"] / SK; zc = ch["tip"][1] - _d.z * ch["length"]
    for s in (-1, 1):
        a = ch["angle"]
        d = Vector((s * math.cos(math.radians(a)), -math.sin(math.radians(a)), 0.12)).normalized()
        start = Vector((s * (hull_hb(pc, zc) - 0.6), yb(pc), zb(zc)))
        tip = start + d * ch["length"]
        frame_box(db, start + d * (ch["length"] / 2), d, s, ch["length"], 0.45, 0.45, DM["DarkWood"])
        frame_box(db, tip + d * 0.05, d, s, 0.2, 0.55, 0.55, DM["DarkWood"])        # end block
        blob(tip + d * 0.17, 0.16, 0.16, 0.16, "Gilt")                               # carved lion face
        # anchor hanging from the cathead, shank lying aft along the side
        an = HD["anchor"]
        S = an["shank"]; ang = math.radians(an["droop"])
        sdir = Vector((0, math.cos(ang), -math.sin(ang)))
        ring = tip + Vector((0, 0.1, -0.5))
        # keep it clear of the hull (tumblehome)
        clear = 0.0
        for i in range(9):
            q = ring + sdir * (S * i / 8)
            pxq = q.y / SK + X_MID_PX; zq = q.z + WL
            clear = max(clear, hull_hb(pxq, zq) + 0.55)
        ring.x = s * max(abs(ring.x), clear)
        # Admiralty-pattern anchor, modelled in a local frame: shank along -Z from the ring (0) to the crown (-S),
        # arms curving up in the Y-Z plane, wooden stock along X (across the arms)
        merge_tmp = []
        def sweep(pts, radii, segs=8):
            bm_ = bmesh.new(); bm_.loops.layers.uv.new()
            pts = [Vector(p) for p in pts]; rings_ = []
            for i, p in enumerate(pts):
                t = (pts[min(i + 1, len(pts) - 1)] - pts[max(i - 1, 0)]).normalized()
                a = t.cross(X)
                if a.length < 1e-3: a = t.cross(Y)
                a.normalize(); b = t.cross(a).normalized()
                rings_.append([bm_.verts.new(p + (a * math.cos(2 * math.pi * k / segs) + b * math.sin(2 * math.pi * k / segs)) * radii[i])
                               for k in range(segs)])
            for i in range(len(rings_) - 1):
                for k in range(segs):
                    k2 = (k + 1) % segs
                    bm_.faces.new([rings_[i][k], rings_[i][k2], rings_[i + 1][k2], rings_[i + 1][k]])
            bm_.faces.new(list(reversed(rings_[0]))); bm_.faces.new(rings_[-1])
            return bm_
        def ellipsoid(c, axes, radii, u=10, v=6):
            bm_ = bmesh.new(); bm_.loops.layers.uv.new()
            bmesh.ops.create_uvsphere(bm_, u_segments=u, v_segments=v, radius=1.0)
            Mx = Matrix((axes[0] * radii[0], axes[1] * radii[1], axes[2] * radii[2])).transposed().to_4x4()
            Mx.translation = Vector(c)
            bm_.transform(Mx)
            return bm_
        # shank: thick at the crown, slimmer under the stock
        merge_tmp.append((sweep([(0, 0, -S), (0, 0, -0.75 * S), (0, 0, -0.4 * S), (0, 0, -0.05)],
                                [0.17, 0.14, 0.12, 0.11], 8), "Iron"))
        merge_tmp.append((ellipsoid((0, 0, -S), (X, Y, Z), (0.2, 0.24, 0.2)), "Iron"))          # crown
        # ring at the top
        ring_pts = [Vector((0, 0.26 * math.sin(2 * math.pi * k / 16), 0.32 + 0.26 * math.cos(2 * math.pi * k / 16))) for k in range(17)]
        merge_tmp.append((sweep(ring_pts, [0.045] * 17, 6), "Iron"))
        # arms: circular arcs from the crown, palms (flukes) and bills
        Ra = an["arm"] * 1.05
        C = Vector((0, 0, -S + Ra))
        for sgn in (-1, 1):
            th = [math.radians(-90 + sgn * 0) + sgn * math.radians(64) * k / 10 for k in range(11)]
            pts = [C + Vector((0, Ra * math.cos(t_), Ra * math.sin(t_))) for t_ in th]
            radii = [0.16 - 0.08 * k / 10 for k in range(11)]
            merge_tmp.append((sweep(pts, radii, 8), "Iron"))
            tip_ = pts[-1]; tng = (pts[-1] - pts[-2]).normalized()
            nrm = tng.cross(X).normalized()
            pcf = pts[7] + tng * 0.05
            merge_tmp.append((ellipsoid(pcf, (tng, X, nrm), (0.5 * an["arm"] / 1.9 + 0.12, 0.42, 0.06)), "Iron"))   # palm
            merge_tmp.append((sweep([tip_, tip_ + tng * 0.3], [0.08, 0.012], 6), "Iron"))                    # bill
        # wooden stock across the arms with iron bands
        Ls = an["stock"]
        stk = spar_bm(Ls, [0.11, 0.16, 0.19, 0.16, 0.11], segs=4, along="X", start=-Ls / 2)
        stk.transform(Matrix.Translation((0, 0, -0.5)) @ Matrix.Rotation(math.pi / 4, 4, "X"))
        merge_tmp.append((stk, "DarkWood"))
        for xb_ in (-0.45, 0.45, -1.2, 1.2):
            r_ = 0.2 if abs(xb_) < 1 else 0.18
            band = spar_bm(0.08, [r_, r_], segs=4, along="X", start=xb_ - 0.04)
            band.transform(Matrix.Translation((0, 0, -0.5)) @ Matrix.Rotation(math.pi / 4, 4, "X"))
            merge_tmp.append((band, "Iron"))
        for sx_ in (-1, 1):   # balls on the stock ends
            merge_tmp.append((ellipsoid((sx_ * Ls / 2, 0, -0.5), (X, Y, Z), (0.13, 0.13, 0.13), 8, 5), "Iron"))
        ax_o = Vector((s, 0, 0)); az_ = -sdir; ay_ = az_.cross(ax_o)
        Mf = Matrix((ax_o, ay_, az_)).transposed().to_4x4(); Mf.translation = ring
        for part, mat in merge_tmp:
            part.transform(Mf)
            dmerge(part, mat, recalc=True)
        # cat fall: rope from the cathead sheave to the ring
        dmerge(tube_path([tip + Vector((0, 0, -0.2)), ring + az_ * 0.3], 0.05, 5), "DarkWood")

    # ---- channels (platforms carrying the lower shrouds) + chain plates
    for mname in ("Fore", "Main", "Mizzen"):
        mpx = M[mname]["x_px"]
        rail_z = top_z(mpx)
        zc_ = chan_z(mname) - 0.09
        cm_ = M[mname].get("channel") or [None, None, None, None]
        cx0_, cx1_ = (sorted(cm_[:2]) if cm_[0] is not None and cm_[1] is not None else (mpx - 52, mpx + 156))
        nsh_ = int(mopt(M[mname], "shrouds", 0, 7))
        for s in (-1, 1):
            prev = None
            for i in range(15):
                spx = cx0_ + i * (cx1_ - cx0_) / 14
                ho = (hull_hb(spx, zc_) + cm_[3]) if cm_[3] is not None else hull_hb(spx, rail_z - 0.5) + 0.85
                hi = hull_hb(spx, zc_) - 0.15
                c = Vector((s * (hi + ho) / 2, yb(spx), zb(zc_)))
                dbox(c, ho - hi, (cx1_ - cx0_) / 14 * SK + 0.02, 0.18, "HullBlack")
            for spx in shroud_px(mname, nsh_):
                hx = hull_hb(spx, rail_z - 0.5) + 0.6
                top = Vector((s * hx, yb(spx), zb(zc_) + 0.25))
                bot_z = zc_ - 2.2
                bot = Vector((s * (hull_hb(spx, bot_z) + 0.05), yb(spx), zb(bot_z)))
                dmerge(tube_path([top, bot], 0.04, 4), "Iron")
                dmerge(deadeye_bm(top + Vector((0, 0, 0.05)), DM["DarkWood"]))          # lower deadeye
    print(f"[channels] rail z fore {top_z(M['Fore']['x_px']):.2f} main {top_z(M['Main']['x_px']):.2f} "
          f"mizzen {top_z(M['Mizzen']['x_px']):.2f}")

    # ---- open rails on stanchions over the bulwarks and the waist (shape.open_rails: each [[keel px, z of its top],
    # ...] off the profile; HMS Ajax: the hammock rails of the quarterdeck and forecastle, the waist rail)
    for orl in SH.get("open_rails", []):
        cvo = Curve(orl); a_, b_ = min(p_[0] for p_ in orl), max(p_[0] for p_ in orl)
        n_ = max(2, int((b_ - a_) * SK / 0.6))
        for s in (-1, 1):
            pts_ = []
            for i_ in range(n_ + 1):
                pxq = a_ + (b_ - a_) * i_ / n_
                pts_.append(Vector((s * (hull_hb(pxq, top_z(pxq)) - 0.17), yb(pxq), zb(cvo(pxq) - 0.05))))
            for p0, p1 in zip(pts_, pts_[1:]):
                d_ = p1 - p0
                frame_box(db, (p0 + p1) / 2, d_, s, d_.length + 0.01, 0.13, 0.1, DM["HullBlack"])
            k_ = 0.0; L_ = (b_ - a_) * SK
            while k_ <= L_ + 1e-6:
                pxq = a_ + k_ / SK; zt = cvo(pxq) - 0.1; zr = top_z(pxq)
                if zt - zr > 0.08:
                    dbox((s * (hull_hb(pxq, zr) - 0.17), yb(pxq), zb((zt + zr) / 2)), 0.07, 0.07, zt - zr, "DarkWood")
                k_ += 1.2
    if SH.get("open_rails"): print(f"[shape] open rails: {len(SH['open_rails'])} per side")

    # ---- entry steps amidships
    es = HD["entry_steps"]
    for s in (-1, 1):
        zz = WL + 1.0
        z_end = top_z(es["px"]) - 0.4
        if "entry_port" in HD: z_end = HD["entry_port"]["z"] + sheer(es["px"]) - 0.5   # up to the entry port's sill
        while zz < z_end:
            p, nrm, tan, up = surface_frame(es["px"], zz, s)
            add_box(db, duv, p + nrm * 0.06, nrm, tan, up, 0.14, 0.6, 0.12, DM[OCH], 2.0)
            zz += 0.45

    # ---- stern: curved transom with galleries, rounded quarter galleries, lanterns
    sg = HD["stern"]
    def y_tr(z): return yb(stern_px(min(z, TP["taffrail_z"])))
    def spt(fn, outward, u, z, off):
        p = fn(u, z)
        if off == 0: return p
        e = 1e-3
        n = (fn(u + e, z) - fn(u - e, z)).cross(fn(u, z + e) - fn(u, z - e)).normalized()
        if n.dot(outward) < 0: n = -n
        return p + n * off
    def loft_sheet(cols, mat):
        """cols: rings = outer points bottom->top + inner points top->bottom (paired), lofted along u."""
        tmp = bmesh.new(); tmp.loops.layers.uv.new()
        R = [[tmp.verts.new(p) for p in ring] for ring in cols]
        L = len(R[0]); h = L // 2
        for i in range(len(R) - 1):
            for k in range(L):
                k2 = (k + 1) % L
                tmp.faces.new([R[i][k], R[i][k2], R[i + 1][k2], R[i + 1][k]])
        for ring in (R[0], R[-1]):
            for k in range(h - 1):
                tmp.faces.new([ring[k], ring[k + 1], ring[L - 2 - k], ring[L - 1 - k]])
        dmerge(tmp, mat, recalc=True)
    def slab(fn, outward, us, z0, z1, off, thick, mat):
        loft_sheet([[spt(fn, outward, u, z0, off), spt(fn, outward, u, z1, off),
                     spt(fn, outward, u, z1, off + thick), spt(fn, outward, u, z0, off + thick)] for u in us], mat)
    def post(fn, outward, u, z0, z1, off, w, d, mat):
        zc = (z0 + z1) / 2
        p0 = fn(u, zc)
        tng = (fn(u + 1e-3, zc) - fn(u - 1e-3, zc)).normalized()
        nrm = (spt(fn, outward, u, zc, 1.0) - p0).normalized()
        upv = nrm.cross(tng).normalized()
        if upv.z < 0: upv = -upv
        add_box(db, duv, p0 + nrm * (off + d / 2), tng, nrm, upv, w, d, z1 - z0, DM[mat], 2.0)
    def urange(a, b, n): return [a + (b - a) * i / (n - 1) for i in range(n)]

    tr = sg["transom"]
    zA, zT, BU, CR = tr["from_z"], TP["taffrail_z"], tr["bulge"], tr["crest"]
    def hbw(z): return hb_stern(min(max(z, zA), zT)) - 0.05
    def ztop_t(u): return zT + CR * math.cos(math.pi / 2 * u) ** 2
    # fine stern with an open taffrail: the transom stops open_rail below the crest (tapering to 0 at the sides)
    def ztop_wall(u): return ztop_t(u) - tr.get("open_rail", 0.0) * (1 - smoothstep(0.75, 0.97, abs(u)))
    FINE = sg.get("fine")
    def tr_fn(u, z): return Vector((u * hbw(z), y_tr(z) + BU * (1 - u * u), zb(z)))
    OUT_T = Vector((0, 1, 0))
    nz = 24
    cols = []
    for u in urange(-1, 1, 27):
        zs = urange(zA, ztop_wall(u), nz)
        outer_ = [tr_fn(u, z) for z in zs]
        inner_ = [Vector((p.x, y_tr(z) - 0.4, p.z)) for p, z in zip(outer_, zs)]
        cols.append(outer_ + inner_[::-1])
    loft_sheet(cols, "HullBlack")
    def arc_len(fn, u0, u1, z):
        pts = [fn(u0 + (u1 - u0) * i / 40, z) for i in range(41)]
        return sum((pts[i + 1] - pts[i]).length for i in range(40))
    PIER = sg.get("pier_material", "HullBlack")      # between the windows: black (Victory) or gilt pilasters
    # window frames, tier mouldings, balcony rails and lattice: ochre (Victory) or gold leaf (the Trinidad's model: dark field, gilt carving)
    TRIM = sg.get("trim_material", OCH)
    def windows(fn, OUT, u0, u1, zw0, zw1, pitch, nU=25):
        """Row of sash windows: glass band, black piers, ochre frames, muntins, sill and head."""
        US_ = urange(u0, u1, nU)
        slab(fn, OUT, US_, zw0, zw1, -0.05, 0.08, "SternGlass")
        al = arc_len(fn, u0, u1, (zw0 + zw1) / 2); k = (u1 - u0) / al
        n = max(2, round(al / pitch)); pil = 0.34
        for i in range(n + 1):
            ub = u0 + (u1 - u0) * i / n
            # the pier follows the (curved, raked) surface: a straight box set on the tangent at mid-height stuck out
            # in a sharp wedge at the bottom of every tier of the quarter galleries
            ua_, ub_ = max(u0, ub - pil / 2 * k), min(u1, ub + pil / 2 * k)
            slab(fn, OUT, urange(ua_, ub_, 3), zw0, zw1, 0.0, 0.07, PIER)
            for sgn in (-1, 1):
                uf = ub + sgn * (pil / 2 + 0.04) * k
                if u0 - 1e-6 <= uf <= u1 + 1e-6:
                    slab(fn, OUT, [uf - 0.04 * k, uf + 0.04 * k], zw0, zw1, 0.0, 0.09, TRIM)        # frames on the surface
            if i < n:
                um_ = u0 + (u1 - u0) * (i + 0.5) / n
                slab(fn, OUT, [um_ - 0.02 * k, um_ + 0.02 * k], zw0, zw1, 0.0, 0.05, TRIM)
        for zz in (zw0, zw1):
            slab(fn, OUT, US_, zz - 0.06, zz + 0.05, 0.0, 0.1, TRIM)
        zm = (zw0 + zw1) / 2
        slab(fn, OUT, US_, zm - 0.025, zm + 0.025, 0.0, 0.05, TRIM)
    def balustrade(fn, OUT, u0, u1, z0, h, walk, nU=25):
        US_ = urange(u0, u1, nU)
        slab(fn, OUT, US_, z0 - 0.1, z0 + 0.06, -0.1, walk + 0.12, TRIM)          # walkway edge
        slab(fn, OUT, US_, z0 + 0.06, z0 + h, -0.05, 0.06, "HullBlack")                 # dark back
        al = arc_len(fn, u0, u1, z0 + h / 2)
        if tr.get("lattice"):   # crossed laths in bays (the Trinidad's galleries on the model photos)
            nbay = max(3, int(al / 0.62)); za_, zb2 = z0 + 0.14, z0 + h - 0.14
            for i in range(nbay):
                ua, ub_ = u0 + (u1 - u0) * i / nbay, u0 + (u1 - u0) * (i + 1) / nbay
                for p1, p2 in (((ua, za_), (ub_, zb2)), ((ua, zb2), (ub_, za_))):
                    a_ = spt(fn, OUT, p1[0], p1[1], walk - 0.12); b_ = spt(fn, OUT, p2[0], p2[1], walk - 0.12)
                    dmerge(tube_path([a_, b_], 0.035, 4), TRIM)
                post(fn, OUT, ua, z0 + 0.06, z0 + h - 0.1, walk - 0.14, 0.1, 0.1, TRIM)
        else:
          for u in urange(u0, u1, max(3, int(al / 0.2))):
            post(fn, OUT, u, z0 + 0.06, z0 + h - 0.1, walk - 0.14, 0.09, 0.09, TRIM)
        slab(fn, OUT, US_, z0 + h - 0.12, z0 + h, walk - 0.2, 0.18, TRIM)          # hand rail
        slab(fn, OUT, US_, z0 + 0.06, z0 + 0.16, walk - 0.18, 0.14, TRIM)          # foot rail
    if not FINE:   # plain stern: window bands, cartouche, edging, blob carving
        US = urange(-0.95, 0.95, 25)
        for tier_ in tr["tiers"]:
            z0, z1, open_ = tier_[:3]
            # optional 4th item: the spans [[u0, u1], ...] that have windows (Bon Homme Richard: one each side, a carved
            # cartouche between); default the whole width
            spans_ = tier_[3] if len(tier_) > 3 else [[-0.95, 0.95]]
            bh_ = 0.95 if open_ else 0.0
            if open_:
                balustrade(tr_fn, OUT_T, -0.95, 0.95, z0, bh_, tr["walk"])
            for u0_, u1_ in spans_:
                windows(tr_fn, OUT_T, u0_, u1_, z0 + bh_ + 0.15, z1 - 0.15, tr["window_pitch"], max(5, int(25 * (u1_ - u0_) / 1.9)))
            slab(tr_fn, OUT_T, US, z1 - 0.04, z1 + 0.03, 0.0, 0.06, "Gilt")
        CT = tr.get("cartouche")
        if CT:
            # carved cartouche in the middle of the window tier: a field (blue on the kit plans), a gilt frame with a
            # scalloped top, C-scrolls either side curling outward, leaf blobs
            cz0, cz1, cu = CT["z"][0], CT["z"][1], CT.get("u", 0.5)
            if CT.get("field"): slab(tr_fn, OUT_T, urange(-cu, cu, 13), cz0, cz1, 0.0, 0.03, CT["field"])
            zm_ = (cz0 + cz1) / 2; hz_ = (cz1 - cz0) / 2
            def tp(u, z, off=0.07): return spt(tr_fn, OUT_T, u, z, off)
            frame_ = [tp(cu * 0.55 * math.cos(a_), zm_ + hz_ * 0.7 * math.sin(a_) + 0.12 * hz_ * math.cos(3 * a_) * (math.sin(a_) > 0))
                      for a_ in (2 * math.pi * k / 40 for k in range(41))]
            dmerge(tube_path(frame_, 0.05, 6), "Gilt")
            for s_ in (-1, 1):
                curl = [tp(s_ * (cu * 0.55 + 0.05 + 0.32 * (1 - k / 14) * (0.6 + 0.4 * math.cos(k * 0.55))),
                           zm_ - hz_ * 0.55 + (k / 14) * hz_ * 1.1 + 0.18 * math.sin(k * 0.55) * (1 - k / 20)) for k in range(15)]
                dmerge(tube_path(curl, 0.045, 6), "Gilt")
                blob(tp(s_ * cu * 0.62, zm_ - hz_ * 0.6, 0.1), 0.16, 0.06, 0.1, "Gilt")
                blob(tp(s_ * cu * 0.35, zm_ + hz_ * 0.85, 0.1), 0.2, 0.06, 0.08, "Gilt")
            blob(tp(0, zm_ + hz_ * 0.9, 0.1), 0.16, 0.07, 0.14, "Gilt")
            blob(tp(0, zm_, 0.08), 0.22, 0.05, 0.2, "Gilt")
        # name band at the bottom: black with ochre/gilt mouldings
        slab(tr_fn, OUT_T, urange(-1, 1, 27), zA - 0.02, zA + 0.16, 0.0, 0.14, TRIM)
        slab(tr_fn, OUT_T, US, tr["tiers"][0][0] - 0.1, tr["tiers"][0][0] + 0.0, 0.0, 0.08, "Gilt")
        # gilt edging along the arched top and down the sides, royal arms in the middle
        edge = [tr_fn(u, ztop_t(u)) + Vector((0, 0.05, 0.02)) for u in urange(-1, 1, 25)]
        dmerge(tube_path(edge, 0.1, 6), "Gilt")
        edge2 = [tr_fn(u, ztop_t(u) - 0.35) + Vector((0, 0.06, 0)) for u in urange(-0.9, 0.9, 21)]
        dmerge(tube_path(edge2, 0.05, 5), "Gilt")
        for s in (-1, 1):
            side_edge = [tr_fn(s * 0.985, z) + Vector((0, 0.08, 0)) for z in urange(zA, zT, 14)]
            dmerge(tube_path(side_edge, 0.13, 6), "Gilt")
        if tr.get("arch_scrolls"):
            # carved gilt scrollwork along the arched crest, and a second (outer) arch down to the counter
            for u in urange(-0.85, 0.85, int(tr["arch_scrolls"])):
                p_ = tr_fn(u, ztop_t(u) - 0.2) + Vector((0, 0.1, 0))
                blob(p_, 0.42, 0.12, 0.2, "Gilt")
            for s_ in (-1, 1):
                outer_edge = [tr_fn(s_ * 1.0, z) + Vector((s_ * 0.12, 0.12, 0)) for z in urange(zA - 0.4, zT, 16)]
                dmerge(tube_path(outer_edge, 0.18, 6), "Gilt")
        if tr.get("name_plaque"):
            # the name board under the lowest windows: black, gilt border
            w_, h_ = tr["name_plaque"]
            zc_ = zA + 0.45
            slab(tr_fn, OUT_T, urange(-w_, w_, 9), zc_ - h_ / 2, zc_ + h_ / 2, 0.02, 0.06, "HullBlack")
            for zz in (zc_ - h_ / 2, zc_ + h_ / 2):
                slab(tr_fn, OUT_T, urange(-w_, w_, 9), zz - 0.03, zz + 0.03, 0.02, 0.09, "Gilt")
        UC = tr.get("upper_counter")
        if UC:
            # HMS Ajax 1765: the carved upper counter over the windows - the king's cipher in a wreath in the middle,
            # two reclining figures either side of it, oval lights in laurel wreaths, two more figures at the corners
            uz0, uz1 = UC["z"]; uzm = (uz0 + uz1) / 2; uhz = (uz1 - uz0) / 2
            def up_(u, z, off=0.08): return spt(tr_fn, OUT_T, u, z, off)
            CM = UC.get("material", "Gilt")
            for u in UC.get("wreaths_u", []):
                ring_ = [up_(u + 0.07 * math.cos(a_), uzm + 0.1 + uhz * 0.45 * math.sin(a_)) for a_ in (2 * math.pi * k / 20 for k in range(21))]
                dmerge(tube_path(ring_, 0.07, 6), CM)
                for k in range(10):                                            # laurel leaves round the ring
                    a_ = 2 * math.pi * (k + 0.5) / 10
                    blob(up_(u + 0.085 * math.cos(a_), uzm + 0.1 + uhz * 0.55 * math.sin(a_), 0.1), 0.09, 0.05, 0.06, CM)
                slab(tr_fn, OUT_T, [u - 0.04, u + 0.04], uzm + 0.1 - uhz * 0.3, uzm + 0.1 + uhz * 0.3, 0.02, 0.04, "SternGlass")
            cr_ = [up_(0.07 * math.cos(a_), uzm + 0.05 + uhz * 0.6 * math.sin(a_)) for a_ in (2 * math.pi * k / 24 for k in range(25))]
            dmerge(tube_path(cr_, 0.06, 6), CM)                               # the cipher's wreath
            for du_ in (-0.025, 0.025):                                       # G R
                blob(up_(du_, uzm + 0.05, 0.1), 0.16, 0.06, 0.3, CM)
            def figure_(u_c, s_, scale=1.0):
                """A reclining figure on the counter: body along the arch, head toward the middle, one arm raised."""
                hd_ = up_(u_c - s_ * 0.11 * scale, uzm + 0.15 * scale, 0.14)
                blob(up_(u_c, uzm - 0.12 * scale, 0.12), 0.55 * scale, 0.16, 0.2 * scale, CM)               # body, legs
                blob(up_(u_c - s_ * 0.07 * scale, uzm + 0.0, 0.14), 0.26 * scale, 0.15, 0.24 * scale, CM)   # torso
                blob(hd_, 0.13 * scale, 0.12, 0.14 * scale, CM)                                            # head
                dmerge(tube_path([up_(u_c - s_ * 0.06 * scale, uzm + 0.1 * scale, 0.15),
                                  up_(u_c - s_ * 0.13 * scale, uzm + 0.35 * scale, 0.15),
                                  up_(u_c - s_ * 0.17 * scale, uzm + 0.5 * scale, 0.14)], 0.05, 5), CM)
            for s_ in (-1, 1):
                figure_(s_ * 0.24, s_)
                figure_(s_ * 0.72, s_, 0.9)
        pc_ = tr_fn(0, zT + CR * 0.4)
        blob(pc_ + Vector((0, 0.12, 0)), 0.8, 0.16, 0.5, "Gilt")
        for s in (-1, 1):
            blob(pc_ + Vector((s * 1.05, 0.1, -0.05)), 0.32, 0.14, 0.42, "Gilt")
            blob(pc_ + Vector((s * 2.3, 0.08, -0.25)), 0.75, 0.1, 0.22, "Gilt")       # flags / scrollwork

    # quarter galleries: rounded blisters that grow out of the hull side and wrap round the transom corner
    qg = sg["quarter"]
    QL, QO, FIN, DOME = qg["length"], qg["out"], qg["finial"], qg["dome"]
    qz0, qz1 = qg["from_z"], qg["to_z"]
    def q_fn_for(side):
        def fn(u, z):
            yF = y_tr(z) - QL; yB = y_tr(z) + qg["wrap"]
            y = yF + (yB - yF) * u
            pxq = y / SK + X_MID_PX
            base = hull_hb(pxq, min(z, top_z(pxq) - 0.05)) - 0.03
            if z < qz0: g = 1 - (1 - (z - (qz0 - FIN)) / FIN) ** 2
            elif z > qz1: g = math.sqrt(max(0.0, 1 - ((z - qz1) / DOME) ** 2))
            else: g = 1.0
            f = max(0.0, math.sin(math.pi * min(u, 1.0) * 0.8)) ** 0.6
            return Vector((side * (base + QO * f * max(0.0, g)), y, zb(z)))
        return fn
    for s in (-1, 1):
        fn = q_fn_for(s); OUT_Q = Vector((s, 0.3, 0))
        zs = urange(qz0 - FIN, qz1 + DOME, 30)
        cols = []
        for u in urange(0, 1, 18):
            outer_ = [fn(u, z) for z in zs]
            inner_ = [Vector((p.x - s * 0.5, p.y, p.z)) for p in outer_]
            cols.append(outer_ + inner_[::-1])
        loft_sheet(cols, "HullBlack")
        if not FINE:
            for z0, z1 in qg["tiers"]:
                windows(fn, OUT_Q, 0.12, 0.99, z0 + 0.3, z1 - 0.2, qg["window_pitch"], 14)
                slab(fn, OUT_Q, urange(0.04, 1.0, 16), z0 - 0.02, z0 + 0.14, 0.0, 0.14, TRIM)
                slab(fn, OUT_Q, urange(0.06, 1.0, 16), z1 - 0.06, z1, 0.0, 0.08, "Gilt")
            # finial drop and dome knob
            pf = fn(0.62, qz0 - FIN)
            blob(pf + Vector((s * 0.1, 0, -0.15)), 0.22, 0.22, 0.35, "Gilt")
            pt_ = fn(0.62, qz1 + DOME * 0.97)
            blob(pt_ + Vector((-s * 0.1, 0, 0.15)), 0.18, 0.18, 0.3, "Gilt")
    # stern lanterns on the taffrail crest: gilt cage, glass, domed top
    if not FINE:
        for xl in sg["lanterns_x"]:
            u = xl / hbw(zT)
            top = tr_fn(u, ztop_t(u))
            base = Vector((xl, top.y - 0.25, top.z + 0.05))
            dbox(base + Vector((0, 0, 0.25)), 0.16, 0.16, 0.5, "Gilt")
            z_ = base.z + 0.5; H_ = 1.25
            lan = spar_bm(H_, [0.34, 0.46, 0.46, 0.36], segs=8, start=0)
            lan.transform(Matrix.Translation((base.x, base.y, z_)))
            dmerge(lan, "SternGlass")
            for zz, r_ in ((z_, 0.4), (z_ + H_, 0.42)):
                ring_ = spar_bm(0.12, [r_, r_], segs=8, start=-0.06)
                ring_.transform(Matrix.Translation((base.x, base.y, zz)))
                dmerge(ring_, "Gilt")
            for a in range(8):
                ang = 2 * math.pi * (a + 0.5) / 8
                dbox((base.x + 0.47 * math.cos(ang), base.y + 0.47 * math.sin(ang), z_ + H_ / 2), 0.06, 0.06, H_, "Gilt")
            capm = spar_bm(0.7, [0.46, 0.4, 0.24, 0.05], segs=8, start=0)
            capm.transform(Matrix.Translation((base.x, base.y, z_ + H_ + 0.05)))
            dmerge(capm, "Gilt")
            blob((base.x, base.y, z_ + H_ + 0.85), 0.12, 0.12, 0.16, "Gilt")
    if FINE:   # the plans' stern views in detail (stern_fine.py, MECHANICS.md M13.8)
        _sf = os.path.join(os.path.dirname(os.path.abspath(__file__)), "stern_fine.py")
        exec(compile(open(_sf, encoding="utf-8").read(), _sf, "exec"), dict(globals()))   # (its names stay its own)

    # ---- breastworks + ladders at the ends of the waist: the quarterdeck break, and with an open well also the
    # forecastle's after edge; rail, balusters and fire buckets face the waist, ladders run down to its floor
    qd_px = TP["quarterdeck_step_px"]
    ENDS = [(qd_px + 4, deck_at(qd_px + 8), deck_at(qd_px - 30), -1, HD["ladders_x"])]
    if HD.get("breastwork", {}).get("none"): ENDS = []      # flush deck, no break (BHR after the painting, 2026-12-12)
    if WELL:
        ENDS.append((WELL[0] - 4, deck_at(WELL[0] - 8), deck_at(WELL[0] + 30), 1, HD.get("well_ladders_x", HD["ladders_x"])))
    for epx_, zq, zw, dirw, lxs in ENDS:
        hbq = well_hw(epx_ + 4 * dirw) if WELL else hull_hb(epx_, deck_top(epx_)) - 0.5
        yq = yb(epx_)
        lxs = [math.copysign(min(abs(l_), hbq - 0.75), l_) for l_ in lxs]        # ladders stay inside the well
        # top rail in pieces: an opening (0.6 m each side) where a ladder comes up
        cuts = sorted((lx - 0.6, lx + 0.6) for lx in lxs) if (zq - zw) >= 0.5 else []
        x_ = -hbq
        for c0, c1 in cuts + [(hbq, hbq)]:
            if c0 - x_ > 0.05:
                dbox(((x_ + c0) / 2, yq, zq + 1.0), c0 - x_, 0.15, 0.12, "DarkWood")
                for xe_ in (x_, c0): dbox((xe_, yq, zq + 0.5), 0.12, 0.12, 1.0, "DarkWood")   # end posts
            x_ = c1
        BW = HD.get("breastwork", {})
        turned = BW.get("turned", False)
        nb = int(2 * hbq / (0.22 if turned else 0.4))
        for i in range(nb + 1):
            xb_ = -hbq + 2 * hbq * i / nb
            if any(abs(xb_ - lx) < 0.7 for lx in lxs): continue
            if turned:   # turned balusters (the Spanish 'balaustrada' of Plano 3)
                bal = spar_bm(0.9, [0.045, 0.07, 0.04, 0.06, 0.035], segs=8, start=0)
                bal.transform(Matrix.Translation((xb_, yq, zq + 0.05))); dmerge(bal, BW.get("material", OCH))
            else:
                dbox((xb_, yq, zq + 0.5), 0.09, 0.09, 1.0, "DarkWood")
        for i in range(14 if BW.get("buckets", True) else 0):     # fire buckets hung along the breastwork
            xb_ = -hbq + 0.6 + (2 * hbq - 1.2) * i / 13
            if any(abs(xb_ - lx) < 0.8 for lx in lxs): continue
            yk = yq + dirw * 0.14
            bk = spar_bm(0.32, [0.11, 0.13], segs=10, start=0); bk.transform(Matrix.Translation((xb_, yk, zq + 0.45)))
            dmerge(bk, "HullBlack")
            path_into(DRESS, [Vector((xb_ - 0.1, yk, zq + 0.77)), Vector((xb_, yk - dirw * 0.04, zq + 0.95)),
                              Vector((xb_ + 0.1, yk, zq + 0.77))], 0.012, mi=DRI["Rope"])
        rise = zq - zw
        run = rise / math.tan(math.radians(55))
        print(f"[break] {epx_}px rise {rise:.2f} m")
        if rise < 0.5: continue
        for lx in lxs:
            a = Vector((lx, yq + dirw * run, zw)); b = Vector((lx, yq, zq))
            d = b - a
            for sx_ in (-0.45, 0.45):
                frame_box(db, (a + b) / 2 + Vector((sx_, 0, 0)), d, 1, d.length + 0.1, 0.08, 0.3, DM["DarkWood"])
            nst = max(3, int(rise / 0.28))
            for i in range(1, nst + 1):
                p_ = a + d * (i / (nst + 1))
                dbox(p_, 0.9, 0.25, 0.05, "DarkWood")
            for sx_ in (-0.5, 0.5):                                 # handrails curling over at the top, like the real ones
                rail = [a + Vector((sx_, 0, 0.75)) + d * t for t in (0.0, 0.35, 0.7, 1.0)]
                rail += [b + Vector((sx_, -dirw * 0.25, 0.95)), b + Vector((sx_, -dirw * 0.5, 0.75)), b + Vector((sx_, -dirw * 0.5, 0.0))]
                dmerge(tube_path(rail, 0.035, 6), "HullBlack")
                dmerge(tube_path([a + Vector((sx_, 0, 0)), a + Vector((sx_, 0, 0.75))], 0.03, 6), "HullBlack")

    # ---- rails along the gangways' inner edges, the long sides of the well: stanchions with two rails
    if WELL and WELL_CFG.get("rail") == "hammocks":
        # stowed hammocks in nettings along the gangways' inner edges (the model photos): iron cranes, rope rails,
        # a row of grey-white rolls between them
        for s_ in (-1, 1):
            n_ = max(2, int(abs(yb(WELL[1]) - yb(WELL[0])) / 1.1))
            rails_ = {0.35: [], 0.8: []}
            for i in range(n_ + 1):
                px_ = WELL[0] + (WELL[1] - WELL[0]) * i / n_
                zt_ = zb(deck_top(px_)); xe = s_ * (well_hw(px_) + 0.1)
                dbox((xe, yb(px_), zt_ + 0.45), 0.06, 0.06, 0.9, "Iron")
                for h_ in rails_: rails_[h_].append(Vector((xe, yb(px_), zt_ + h_)))
            for h_, pts_ in rails_.items(): dmerge(tube_path(pts_, 0.025, 5), "HullBlack")
            dbox((s_ * (well_hw(WELL[0]) + 0.1), yb((WELL[0] + WELL[1]) / 2), zb(deck_top((WELL[0] + WELL[1]) / 2)) + 0.06),
                 0.42, abs(yb(WELL[1]) - yb(WELL[0])), 0.12, "DarkWood")                       # the trough
            L_ = abs(yb(WELL[1]) - yb(WELL[0])); k_ = int(L_ / 0.27)
            for i in range(k_):
                px_ = WELL[0] + (WELL[1] - WELL[0]) * (i + 0.5) / k_
                zt_ = zb(deck_top(px_)); xe = s_ * (well_hw(px_) + 0.1)
                hh = 0.66 + 0.08 * math.sin(i * 2.3) * math.cos(i * 0.6)
                body, lash = hammock_roll(i + 50 * (s_ > 0), hh, Matrix.Translation((xe, yb(px_), zt_ + 0.12)))
                dmerge(body, "Hammocks2" if (i * 7) % 5 in (1, 3) else "Hammocks"); dmerge(lash, "Rope")
    elif WELL:
        for s_ in (-1, 1):
            n_ = max(2, int(abs(yb(WELL[1]) - yb(WELL[0])) / 1.2))
            top_r, mid_r = [], []
            for i in range(n_ + 1):
                px_ = WELL[0] + (WELL[1] - WELL[0]) * i / n_
                zt_ = zb(deck_top(px_)); xe = s_ * (well_hw(px_) + 0.06)
                dbox((xe, yb(px_), zt_ + 0.5), 0.09, 0.09, 1.0, "DarkWood")
                top_r.append(Vector((xe, yb(px_), zt_ + 1.0))); mid_r.append(Vector((xe, yb(px_), zt_ + 0.55)))
            dmerge(tube_path(top_r, 0.05, 6), "DarkWood")
            dmerge(tube_path(mid_r, 0.035, 6), "DarkWood")

    # ---- small deck furniture: pin rails with belaying pins and rope coils, belfry, binnacle, skylight
    EX = HD.get("extras", {})
    def coil(c, r=0.32):
        flemish_into(DRESS, c, r, mi=DRI["Rope"])
    for mname in EX.get("pin_rails", []):
        mpx = M[mname]["x_px"]
        for s in (-1, 1):
            n_ = 10
            for i in range(n_):
                spx = mpx - 45 + 140 * i / (n_ - 1)
                zd = deck_top(spx)
                xi = hull_hb(spx, zd + 1.0) - 0.35 - 0.14
                dbox((s * xi, yb(spx), zb(zd + 1.0)), 0.22, 140 / (n_ - 1) * SK + 0.02, 0.1, "DarkWood")
                for j in range(2):
                    dbox((s * xi, yb(spx) + (j - 0.5) * 0.25, zb(zd + 1.12)), 0.05, 0.05, 0.32, "DarkWood")
                if i % 3 == 1:
                    coil((s * (xi - 0.45), yb(spx), zb(zd + 0.03)))
    for px_, x_ in EX.get("coils", []):
        coil((x_, yb(px_), deck_at(px_, x_) + 0.03), 0.4)
    if "belfry_px" in EX:
        pb_ = EX["belfry_px"]; z = deck_at(pb_)
        for s in (-1, 1):
            dbox((s * 0.6, yb(pb_), z + 0.9), 0.18, 0.18, 1.8, "DarkWood")
        dbox((0, yb(pb_), z + 1.85), 1.6, 0.5, 0.12, "DarkWood")
        for s in (-1, 1):                                    # little pitched roof
            nrm_ = Vector((0, s * 0.5, 0.866))
            add_box(db, duv, Vector((0, yb(pb_) + s * 0.22, z + 2.05)), X, Vector((0, 0.866, -0.5 * s)), nrm_,
                    1.7, 0.5, 0.05, DM["DarkWood"], 2.0)
        blob((0, yb(pb_), z + 2.25), 0.08, 0.08, 0.1, "Gilt")
        bell = spar_bm(0.55, [0.3, 0.26, 0.18, 0.1], segs=10, start=0)
        bell.transform(Matrix.Translation((0, yb(pb_), z + 1.2)))
        dmerge(bell, "Gilt")
    if "binnacle_px" in EX:
        pb_ = EX["binnacle_px"]; z = deck_at(pb_)
        dbox((0, yb(pb_), z + 0.55), 0.9, 0.6, 1.1, "DarkWood")
        blob((0, yb(pb_), z + 1.15), 0.3, 0.25, 0.2, "Gilt")
    if "skylight" in EX:
        pb_, L_, W_ = EX["skylight"]; z = deck_at(pb_)
        dbox((0, yb(pb_), z + 0.3), W_, L_ * SK, 0.6, "DarkWood")
        for s in (-1, 1):
            nrm_ = Vector((s * 0.6, 0, 0.8)).normalized()
            ax_ = Vector((0, 1, 0)); az_ = ax_.cross(nrm_) if s > 0 else nrm_.cross(ax_)
            add_box(db, duv, Vector((s * W_ / 4, yb(pb_), z + 0.75)), ax_, nrm_, Vector((s * 0.8, 0, -0.6)).normalized() * -1,
                    L_ * SK - 0.2, 0.06, W_ / 2 / 0.8, DM["SternGlass"], 2.0)
        dbox((0, yb(pb_), z + 0.98), 0.12, L_ * SK, 0.08, "DarkWood")

    # ---- stern davits: iron arms out over the taffrail, falls down to the boat
    if STERN_BOAT:
        c1, Lb, Wb = STERN_BOAT
        zt = zb(TP["taffrail_z"]); yt = yb(stern_px(TP["taffrail_z"]))
        for s in (-1, 1):
            xa = s * Lb * 0.32
            arm = [Vector((xa, yt - 0.6, zt - 0.2)), Vector((xa, yt + 0.2, zt + 0.5)),
                   Vector((xa, c1.y - 0.4, zt + 1.3)), Vector((xa, c1.y + 0.1, zt + 1.25))]
            dmerge(tube_path(arm, 0.09, 6), "Iron")
            dbox(arm[-1] + Vector((0, 0, -0.2)), 0.16, 0.12, 0.3, "DarkWood")          # fall block
            dmerge(tube_path([arm[-1] + Vector((0, 0, -0.35)), Vector((xa, c1.y, c1.z + 0.05))], 0.025, 4), "DarkWood")
            dmerge(tube_path([Vector((xa, c1.y, c1.z + 0.05)), Vector((xa * 0.3, c1.y, c1.z - 0.45))], 0.04, 4), "DarkWood")
        dmerge(tube_path([Vector((-Lb * 0.32, c1.y + 0.1, zt + 1.25)), Vector((Lb * 0.32, c1.y + 0.1, zt + 1.25))], 0.05, 5), "Iron")

    # ---- fife rails around the masts on the upper deck: posts, rail with belaying pins
    for mname, fr in EX.get("fife_rails", {}).items():
        mpx = M[mname]["x_px"]; z = deck_at(mpx); ym = yb(mpx)
        hw, hl = fr[0] / 2, fr[1] / 2
        for cx_ in (-hw, hw):
            for cy_ in (-hl, hl):
                dbox((cx_, ym + cy_, z + 0.5), 0.2, 0.2, 1.0, "DarkWood")
        for cy_ in (-hl, hl):
            dbox((0, ym + cy_, z + 0.95), 2 * hw + 0.2, 0.22, 0.12, "DarkWood")
            for i in range(7):
                dbox((-hw + 0.25 + (2 * hw - 0.5) * i / 6, ym + cy_, z + 1.1), 0.05, 0.05, 0.3, "DarkWood")
        for cx_ in (-hw, hw):
            dbox((cx_, ym, z + 0.95), 0.22, 2 * hl + 0.2, 0.12, "DarkWood")
        coil((hw + 0.5, ym, z + 0.03)); coil((-hw - 0.5, ym, z + 0.03))

    # ---- forecastle ladders: where the rail steps up at the forecastle break, two ladders from the waist
    if EX.get("forecastle_ladders") and not WELL:
        mpx = M["Main"]["x_px"]; zw = deck_at(mpx); brk = None
        for pxs in range(int(mpx), int(M["Fore"]["x_px"]), -2):
            if deck_at(pxs) > zw + 1.2: brk = pxs; break
        if brk:
            zf = deck_at(brk - 6); yf = yb(brk)
            rise = zf - deck_at(brk + 20)
            run = rise / math.tan(math.radians(55))
            for lx in HD["ladders_x"]:
                a = Vector((lx, yf + run, zf - rise)); b = Vector((lx, yf, zf))
                d = b - a
                for sx_ in (-0.45, 0.45):
                    frame_box(db, (a + b) / 2 + Vector((sx_, 0, 0)), d, 1, d.length + 0.1, 0.08, 0.3, DM["DarkWood"])
                for i in range(1, max(3, int(rise / 0.28)) + 1):
                    dbox(a + d * (i / (max(3, int(rise / 0.28)) + 1)), 0.9, 0.25, 0.05, "DarkWood")
            print(f"[forecastle] break {brk}px rise {rise:.2f} m")
        else:
            print("[forecastle] no break found, no ladders")

    # ---- entry port on the middle deck: gilt hood on two pillars over the steps
    if "entry_port" in HD:
        ep = HD["entry_port"]; epx = HD["entry_steps"]["px"]
        for s in (-1, 1):
            p, nrm, tan, up = surface_frame(epx, ep["z"] + sheer(epx), s)
            for t_ in (-1, 1):
                add_box(db, duv, p + nrm * 0.25 + tan * (t_ * 0.75) + up * 0.6, nrm, tan, up, 0.18, 0.18, 1.9, DM["Gilt"], 2.0)
            add_box(db, duv, p + nrm * 0.4 + up * 1.65, nrm, tan, up, 0.7, 1.9, 0.14, DM["Gilt"], 2.0)
            add_box(db, duv, p + nrm * 0.02 + up * 0.2, nrm, tan, up, 0.05, 1.0, 1.4, DM["PortBlack"], 2.0)   # the doorway
            add_box(db, duv, p + nrm * 0.35 + up * 1.85, nrm, tan, up, 0.45, 1.5, 0.3, DM["HullBlack"], 2.0)
            add_box(db, duv, p + nrm * 0.05 + up * 0.6, nrm, tan, up, 0.1, 1.2, 1.7, DM["PortLidRed"] if "PortLidRed" in DM else DM["HullBlack"], 2.0)

    for f in db.faces:
        if DET_MATS[f.material_index] == "Rope": continue                           # (ropes carry their own UVs)
        for l in f.loops:
            co = l.vert.co
            # planks run along V: on the sides V goes along the ship (or across it on faces turned fore/aft), U up,
            # as on the hull shell; (y + x, z) stood them on end and made chevrons on curved parts (quarter galleries)
            n_ = f.normal
            l[duv].uv = ((co.x / 2.4, co.y / 2.4) if abs(n_.z) >= 0.7 else
                         (co.z / 2.4, co.y / 2.4) if abs(n_.x) >= abs(n_.y) else (co.z / 2.4, co.x / 2.4))
    # ---- fenders: vertical black battens up the side amidships (the model photos), only where no gun port is
    FD = HD.get("fenders")
    if FD:
        PORT_PX = [(r_["z"], r_["size"], px_) for r_ in P["ports"] for px_, _ in port_points(r_)]
        z0f, z1f = FD["z"]
        def clear(px_):
            if any(abs(px_ - p_) < (sz_[0] / 2 + 0.25) / SK and z0f - 0.3 < zr_ < z1f + 0.3 for zr_, sz_, p_ in PORT_PX):
                return False
            return all(abs(px_ - a_) > 14 for a_ in FD.get("avoid_px", []))
        picked = []
        for px_ in range(FD["from_px"], FD["to_px"]):
            if clear(px_) and all(abs(px_ - q_) > FD.get("spacing_px", 30) for q_ in picked):
                picked.append(px_)
            if len(picked) >= FD["count"]: break
        for px_ in picked:
            for s_ in (-1, 1):
                zs_ = [z0f + (z1f - z0f) * i / 10 for i in range(11)]
                pts_ = [Vector((s_ * (hull_hb(px_, z_) + 0.08), yb(px_), zb(z_))) for z_ in zs_]
                for a_, b_ in zip(pts_, pts_[1:]):
                    d_ = b_ - a_
                    frame_box(db, (a_ + b_) / 2, d_, 1, d_.length + 0.02, 0.24, 0.16, DM["HullBlack"])
        print(f"[fenders] at px {picked}")
    # gold: box-projected UVs (the blobs, scrolls and lantern parts are built without any), 0.8 m per tile
    duv_ = db.loops.layers.uv.active
    for f in db.faces:
        if DET_MATS[f.material_index] not in ("Gilt", "FigureHeadGilt"): continue
        nx, ny, nz = (abs(c_) for c_ in f.normal)
        for l in f.loops:
            co = l.vert.co
            l[duv_].uv = ((co.y, co.z) if nx >= max(ny, nz) else (co.x, co.z) if ny >= nz else (co.x, co.y))
            l[duv_].uv = (l[duv_].uv[0] / 0.8, l[duv_].uv[1] / 0.8)
    new_obj("HullDetails", db, DET_MATS, parent=root)
for f in DRESS.faces:
    if DRESS_MATS[f.material_index] == "Rope": continue                             # (ropes carry their own UVs)
    for l in f.loops:
        co = l.vert.co; l[DRESS_UV].uv = ((co.y + co.x) / 1.5, co.z / 1.5) if abs(f.normal.z) < 0.7 else (co.x / 1.5, co.y / 1.5)
if len(DRESS.faces):                              # (nothing to dress without deck_items: no object, no materials)
    new_obj("DeckDressing", DRESS, DRESS_MATS, parent=root)
# deck props scattered over the open decks (deck_props.py, params "props")
_pp = os.path.join(os.path.dirname(os.path.abspath(__file__)), "deck_props.py")
exec(compile(open(_pp, encoding="utf-8").read(), _pp, "exec"), globals())

# ---------------------------------------------------------------- cull faces nobody can see
# The game never shows the inside of the hull below the top deck: a face goes if all of its corners
# (nudged along its normal) lie in that closed volume - inner skin of the planking, the lower batteries'
# carriages, mast heels, the inner halves of the port boxes, etc.
CULL = P.get("cull_interior", False)
if CULL:
    t_c = time.time()
    WALL = 0.35 + 0.03
    _hb_cache = {}
    def hb_c(px, z):
        k = (round(px * 2), round(z * 10))
        if k not in _hb_cache: _hb_cache[k] = hull_hb(px, z)
        return _hb_cache[k]
    _top_cache = {}
    def deck_c(px):
        k = round(px * 2)
        if k not in _top_cache: _top_cache[k] = deck_top(px) - (lift_at(px) if in_well(px) else 0.0)
        return _top_cache[k]
    def hidden_pt(p):
        zk = p.z + WL
        if zk < 0.15: return False
        px = p.y / SK + X_MID_PX
        if zk > deck_c(px) - 0.04: return False
        if not (stem_px(zk) + 4 < px < stern_px(zk) - 4): return False
        return abs(p.x) < hb_c(px, zk) - WALL
    removed = 0; dropped_objs = []
    for ob in list(coll.objects):
        if ob.type != "MESH" or ob.name.startswith(("Shrouds", "Stays", "RunningRigging", "Running_", "Sail_", "Yard_", "Cannon_", "Companion", "PortLining")): continue
        mw = ob.matrix_world; nm = mw.to_3x3().inverted().transposed()
        bm_ = bmesh.new(); bm_.from_mesh(ob.data)
        kill = []
        # the black port recesses (walls and back) are seen from outside through the port: never cull them
        keep_mi = {i for i, m in enumerate(ob.data.materials) if m and m.name.split(".")[0] == "PortBlack"}
        for f in bm_.faces:
            if f.material_index in keep_mi: continue
            n_ = (nm @ f.normal).normalized() * 0.03
            if all(hidden_pt(mw @ v.co + n_) for v in f.verts):
                kill.append(f)
        if kill:
            bmesh.ops.delete(bm_, geom=kill, context="FACES")
            bmesh.ops.delete(bm_, geom=[v for v in bm_.verts if not v.link_faces], context="VERTS")
            removed += len(kill)
            smooth = [p_.use_smooth for p_ in ob.data.polygons]
            bm_.to_mesh(ob.data)
            if SMOOTH_ANGLE:
                for p_ in ob.data.polygons: p_.use_smooth = True
                ob.data.set_sharp_from_angle(angle=math.radians(SMOOTH_ANGLE))
            if not ob.data.polygons: dropped_objs.append(ob.name)
        bm_.free()
    print(f"[cull] removed {removed:,} hidden faces; empty meshes: {len(dropped_objs)} ({time.time() - t_c:.1f}s)")

# ---------------------------------------------------------------- soften corners: bevel small parts
BEV = P.get("bevel")
if BEV:
    t_b = time.time(); n0 = n1 = 0
    for ob in list(coll.objects):
        if ob.type != "MESH" or not ob.name.startswith(tuple(BEV["objects"])): continue
        n0 += sum(len(p_.vertices) - 2 for p_ in ob.data.polygons)
        # faces marked "nobevel" (the fine stern's carving, already shaped: stern_fine.py) are split off, kept as they
        # are and joined back after the bevel
        keep_ob = None
        if "nobevel" in ob.data.attributes:
            bm_ = bmesh.new(); bm_.from_mesh(ob.data); lay_ = bm_.faces.layers.int.get("nobevel")
            bmesh.ops.delete(bm_, geom=[f for f in bm_.faces if not f[lay_]], context="FACES")
            keep_ob = bpy.data.objects.new(ob.name + "_keep", bpy.data.meshes.new(ob.name + "_keep"))
            bm_.to_mesh(keep_ob.data); bm_.free()
            for m_ in ob.data.materials: keep_ob.data.materials.append(m_)
            coll.objects.link(keep_ob); keep_ob.matrix_world = ob.matrix_world
            bm_ = bmesh.new(); bm_.from_mesh(ob.data); lay_ = bm_.faces.layers.int.get("nobevel")
            bmesh.ops.delete(bm_, geom=[f for f in bm_.faces if f[lay_]], context="FACES")
            bm_.to_mesh(ob.data); bm_.free()
        md = ob.modifiers.new("Bevel", "BEVEL")
        md.width = BEV["width"]; md.segments = BEV["segments"]
        md.limit_method = "ANGLE"; md.angle_limit = math.radians(BEV.get("angle", 40))
        md.harden_normals = True
        dg = bpy.context.evaluated_depsgraph_get()
        me_new = bpy.data.meshes.new_from_object(ob.evaluated_get(dg))
        ob.modifiers.clear(); old = ob.data; ob.data = me_new; bpy.data.meshes.remove(old)
        if keep_ob:
            with bpy.context.temp_override(active_object=ob, selected_editable_objects=[ob, keep_ob]):
                bpy.ops.object.join()
            if "nobevel" in ob.data.attributes: ob.data.attributes.remove(ob.data.attributes["nobevel"])
        n1 += sum(len(p_.vertices) - 2 for p_ in ob.data.polygons)
    print(f"[bevel] triangles {n0:,} -> {n1:,} ({time.time() - t_b:.1f}s)")

# ---------------------------------------------------------------- trim: the drawn waterline level (shape.waterline)
RT = Matrix.Identity(4)
if DRAG:
    RT = Matrix.Rotation(-DRAG, 4, "X")           # stern (+Y) down by the drag
    for ob in list(coll.objects):
        if ob is root or (ob.parent is not None and ob.parent is not root): continue
        ob.matrix_basis = RT @ ob.matrix_basis
    bpy.context.view_layer.update()
    def _rt(vals):                                 # flat [x, y, z, x, y, z, ...] in ship space -> trimmed
        out = []
        for i in range(0, len(vals), 3):
            out += v3(RT @ Vector(vals[i:i + 3]))
        return out
    for m_ in RIG["masts"]:
        y_ = m_["base"][1]; m_["break_z"] = round((RT @ Vector((0, y_, m_["break_z"]))).z, 3)
        m_["base"] = _rt(m_["base"]); m_["top"] = _rt(m_["top"])
    RIG["deck_z"] = round((RT @ Vector((0, yb(M["Main"]["x_px"]), RIG["deck_z"]))).z, 3)
    for s_ in RIG["sails"]: s_["p"] = _rt(s_["p"])
    for r_ in RIG["ropes"]: r_["ends"] = _rt(r_["ends"])
    CANNONS = [(nm_, sd_, RT @ a_, RT @ b_, r_) for nm_, sd_, a_, b_, r_ in CANNONS]
    _low = min((ob.matrix_world @ v.co).z for ob in coll.objects if ob.type == "MESH" for v in ob.data.vertices)
    print(f"[trim] drag {math.degrees(DRAG):.2f} deg (stern down): WL amidships {WL:.3f} m above the keel, fwd "
          f"{wl_at(X_BOW):.2f} aft {wl_at(X_STERN):.2f}; lowest point {-_low:.3f} m under the WL (Unity profile draft)")
if SH:
    print(f"[shape] {P['name']}: measured {len(SHAPE_USED)} items, formula {len(SHAPE_FORMULA)}: " + "; ".join(SHAPE_FORMULA))
    print("[shape] measured: " + "; ".join(SHAPE_USED))

# ---- shallower underwater body (optional "shape.underwater_scale" k, BHR after the user's references 2026-12-12): every
# vertex under the waterline (ship frame z < 0) comes up to z * k - the waterline shape and everything above it stay,
# the hull, keel, post and rudder below it get k times as deep (the rudder turns on its vertical axis at its head)
_UWS = SH.get("underwater_scale")
if _UWS:
    _n_uw = 0
    for ob in coll.objects:
        if ob.type != "MESH": continue
        mw = ob.matrix_world; mi = mw.inverted()
        if not any((mw @ v.co).z < 0 for v in ob.data.vertices): continue
        if ob.data.users > 1: print(f"[underwater] {ob.name}: shared mesh, left as it is"); continue
        for v in ob.data.vertices:
            w_ = mw @ v.co
            if w_.z < 0: w_.z *= _UWS; v.co = mi @ w_
        ob.data.update(); _n_uw += 1
    _low = min((ob.matrix_world @ v.co).z for ob in coll.objects if ob.type == "MESH" for v in ob.data.vertices)
    print(f"[underwater] x {_UWS}: {_n_uw} objects; lowest point now {-_low:.3f} m under the WL (Unity profile draft)")

# ---------------------------------------------------------------- a finished figurehead (head.figure "model", #111)
# figure_model: {"mesh": .glb beside the params, "textures": stem in texture_dir (<stem>_baseColor / _normal.png; a
# <stem>_mask.png, R metallic G smoothness, is picked up by Unity's ShipSurfaceBuilder), "loc": ship space (after the trim),
# "lean_deg": forward about X}. Its own object "Figurehead"; the material's name must hold "FigureHead" (Unity finds the bow by it)
FM = (HD or {}).get("head", {}).get("figure_model") if (HD or {}).get("head", {}).get("figure") == "model" else None
if FM:
    _had = set(bpy.data.objects)
    bpy.ops.import_scene.gltf(filepath=os.path.join(DATA, FM["mesh"]))
    _new = [o for o in bpy.data.objects if o not in _had]
    fig_ob = next(o for o in _new if o.type == "MESH")
    bpy.context.view_layer.update()
    _mw = fig_ob.matrix_world.copy(); fig_ob.parent = None
    fig_ob.data.transform(_mw)
    for o in _new:
        if o is not fig_ob: bpy.data.objects.remove(o)
    for c_ in list(fig_ob.users_collection): c_.objects.unlink(fig_ob)
    coll.objects.link(fig_ob); fig_ob.name = fig_ob.data.name = "Figurehead"
    fm_ = material("FigureHeadPainted", rough=0.5)
    nt_ = fm_.node_tree; bs_ = nt_.nodes.get("Principled BSDF")
    tb_ = nt_.nodes.new("ShaderNodeTexImage"); tb_.image = bpy.data.images.load(f"{OWN_TEX_DIR}/{FM['textures']}_baseColor.png")
    tn_ = nt_.nodes.new("ShaderNodeTexImage"); tn_.image = bpy.data.images.load(f"{OWN_TEX_DIR}/{FM['textures']}_normal.png")
    tn_.image.colorspace_settings.name = "Non-Color"
    nn_ = nt_.nodes.new("ShaderNodeNormalMap")
    nt_.links.new(tb_.outputs["Color"], bs_.inputs["Base Color"])
    nt_.links.new(tn_.outputs["Color"], nn_.inputs["Color"]); nt_.links.new(nn_.outputs["Normal"], bs_.inputs["Normal"])
    fig_ob.data.materials.clear(); fig_ob.data.materials.append(fm_)
    fig_ob.parent = root
    fig_ob.rotation_mode = "XYZ"; fig_ob.location = FM["loc"]; fig_ob.rotation_euler = (-math.radians(FM["lean_deg"]), 0, 0)
    bpy.context.view_layer.update()
    print(f"[figurehead] {FM['mesh']}: {sum(len(p_.vertices) - 2 for p_ in fig_ob.data.polygons):,} triangles at {FM['loc']}")

# ---------------------------------------------------------------- stats
tri_total = 0
for ob in coll.objects:
    if ob.type == "MESH":
        tri_total += sum(len(p.vertices) - 2 for p in ob.data.polygons)
print(f"[stats] objects {len(coll.objects)}  triangles {tri_total:,}  ({time.time() - T0:.1f}s)")

# ---------------------------------------------------------------- save + export
os.makedirs(os.path.dirname(OUT_BLEND), exist_ok=True)
bpy.ops.wm.save_as_mainfile(filepath=OUT_BLEND)
if OUT_GLB != "-":
    os.makedirs(os.path.dirname(OUT_GLB), exist_ok=True)
    def export_shared(path, **kw):
        """.gltf + .bin; images point at the texture set they were loaded from (no copies in the ship folder)."""
        bpy.ops.export_scene.gltf(filepath=path, export_format="GLTF_SEPARATE", export_texture_dir="_tex_tmp",
                                  export_yup=True, export_apply=True, **kw)
        folder = os.path.dirname(path)
        tex_dirs = [os.path.dirname(TEX.format("x", "y")), os.path.dirname(_deck_tex), SHARED_TEX_DIR] + ([OWN_TEX_DIR] if OWN_TEX_DIR else [])
        with open(path, encoding="utf-8") as f_: g_ = json.load(f_)
        for im_ in g_.get("images", []):
            fn = os.path.basename(im_["uri"])
            for tex_dir in tex_dirs:
                if os.path.exists(os.path.join(tex_dir, fn)):
                    im_["uri"] = os.path.relpath(os.path.join(tex_dir, fn), folder).replace("\\", "/"); break
        with open(path, "w", encoding="utf-8") as f_: json.dump(g_, f_)
        import shutil; shutil.rmtree(os.path.join(folder, "_tex_tmp"), ignore_errors=True)
        size = os.path.getsize(path) + os.path.getsize(os.path.splitext(path)[0] + ".bin")
        print(f"[export] {path} {size / 1e6:.1f} MB (+ shared textures)")
    OUT_GLB = os.path.splitext(OUT_GLB)[0] + ".gltf"
    export_shared(OUT_GLB)
    # the rig's reference gun: Cannon_L_Lower_01, or the first gun when the ship has no lower battery (BHR, 2026-12-12)
    ref = bpy.data.objects.get("Cannon_L_Lower_01") or bpy.data.objects[CANNONS[0][0]]
    RIG["ref"] = {"node": ref.name, "pos": v3(ref.matrix_world.translation)}
    RIG["rudder"] = "Rudder"
    for nm_, sd_, a_, b_, r_ in CANNONS:
        RIG["cannons"].append({"node": nm_, "side": sd_, "breech": v3(a_), "muzzle": v3(b_), "radius": round(r_, 3)})
    with open(os.path.splitext(OUT_GLB)[0] + ".rig.json", "w") as f_:
        json.dump(RIG, f_, indent=1)
    # ---- LODs: decimated copies (quadric edge collapse) of the heavy static parts, baked to ship space;
    # the game hangs each under its original (named <orig>_LOD1 / _LOD2), so it hides with it
    # DeckDressing and DeckProps (small things on deck) get a LOD1 copy and no LOD2 one: beyond LOD1 they are not drawn
    # (MECHANICS.md -> M15)
    LODS = P.get("lods", {"ratios": [0.3, 0.08], "prefixes": ["Hull", "HullDetails", "DeckFittings", "Shrouds_", "DeckDressing"]})
    if P.get("props") and "DeckProps" not in LODS["prefixes"]: LODS["prefixes"] = LODS["prefixes"] + ["DeckProps"]
    # the turning wheel (wheel_object): its copies hang under it in the game and turn with it (MECHANICS.md M3.14)
    if "HelmWheel" in bpy.data.objects and "HelmWheel" not in LODS["prefixes"]: LODS["prefixes"] = LODS["prefixes"] + ["HelmWheel"]
    if "Figurehead" in bpy.data.objects: LODS["prefixes"] = LODS["prefixes"] + ["Figurehead"]
    LOD_LAST = {"DeckProps": 1, "DeckDressing": 1}
    made = []
    src_objs = [o for o in bpy.data.objects if o.type == "MESH" and
                any(o.name == p_ or (p_.endswith("_") and o.name.startswith(p_)) for p_ in LODS["prefixes"])]
    lod_stats = []
    for li, ratio in enumerate(LODS["ratios"], start=1):
        for o in src_objs:
            if li > LOD_LAST.get(o.name, 99): continue
            me = o.data.copy()
            me.transform(o.matrix_world)
            if "lod_drop" in me.attributes:   # stern_fine.py's fine.lod: carving left out of the LOD copies (M13.8)
                bm_ = bmesh.new(); bm_.from_mesh(me); lay_ = bm_.faces.layers.int.get("lod_drop")
                gone_ = [f for f in bm_.faces if 0 < f[lay_] <= li]
                print(f"[lod] {o.name}_LOD{li}: {sum(len(f.verts) - 2 for f in gone_):,} tris of fine carving left out")
                bmesh.ops.delete(bm_, geom=gone_, context="FACES")
                bm_.to_mesh(me); bm_.free(); me.attributes.remove(me.attributes["lod_drop"])
            ob = bpy.data.objects.new(f"{o.name}_LOD{li}", me)
            bpy.context.scene.collection.objects.link(ob)
            md = ob.modifiers.new("dec", "DECIMATE"); md.decimate_type = "COLLAPSE"; md.ratio = ratio
            md.use_collapse_triangulate = True
            made.append(ob)
    bpy.context.view_layer.update()
    dg = bpy.context.evaluated_depsgraph_get()
    for li in range(1, len(LODS["ratios"]) + 1):
        tri = sum(len(ob.evaluated_get(dg).data.loop_triangles) if ob.evaluated_get(dg).data.loop_triangles else 0
                  for ob in made if ob.name.endswith(f"_LOD{li}"))
        lod_stats.append(tri)
    bpy.ops.object.select_all(action="DESELECT")
    for ob in made: ob.select_set(True)
    lod_path = os.path.splitext(OUT_GLB)[0] + "_LOD.gltf"
    export_shared(lod_path, use_selection=True)
    src_tri = sum(len(o.data.loop_triangles) for o in src_objs if o.data.calc_loop_triangles() is None)
    print(f"[lod] {len(src_objs)} objects, {src_tri:,} tris -> " + " / ".join(f"{t:,}" for t in lod_stats) +
          f"  {lod_path}")
    for ob in made: bpy.data.objects.remove(ob)

# ---------------------------------------------------------------- renders
if RENDERS != "-":
    os.makedirs(RENDERS, exist_ok=True)
    for m in bpy.data.materials:   # render like Unity (single-sided), so flipped faces show up as holes
        m.use_backface_culling = True
    for eng in ("BLENDER_EEVEE", "BLENDER_EEVEE_NEXT"):
        try:
            scene.render.engine = eng; break
        except Exception:
            pass
    scene.render.resolution_x, scene.render.resolution_y = 1280, 720
    try: scene.eevee.taa_render_samples = 32
    except Exception: pass
    world = bpy.data.worlds.new("Sky"); scene.world = world
    world.use_nodes = True
    world.node_tree.nodes["Background"].inputs["Color"].default_value = (0.55, 0.68, 0.85, 1)
    world.node_tree.nodes["Background"].inputs["Strength"].default_value = 0.8
    sun = bpy.data.objects.new("Sun", bpy.data.lights.new("Sun", "SUN"))
    sun.data.energy = 4.0; sun.rotation_euler = (math.radians(50), 0, math.radians(35)); coll.objects.link(sun)
    sea = bpy.data.meshes.new("Sea"); sea.from_pydata([(-400, -400, 0), (400, -400, 0), (400, 400, 0), (-400, 400, 0)], [], [(0, 1, 2, 3)])
    seao = bpy.data.objects.new("Sea", sea); coll.objects.link(seao)
    sm = bpy.data.materials.new("SeaMat"); sm.use_nodes = True
    sb_ = sm.node_tree.nodes["Principled BSDF"]
    sb_.inputs["Base Color"].default_value = (0.03, 0.12, 0.16, 1); sb_.inputs["Roughness"].default_value = 0.25
    sea.materials.append(sm)
    cam = bpy.data.objects.new("Cam", bpy.data.cameras.new("Cam")); coll.objects.link(cam); scene.camera = cam
    cam.data.lens = 35; cam.data.clip_end = 2000
    views = {"01_side": ((-125, 0, 18), (0, 0, 18), True),
             "02_bow_3q": ((-75, -85, 30), (0, -5, 15), True),
             "03_stern_3q": ((70, 85, 32), (0, 5, 14), True),
             "04_game_view": ((-55, 70, 95), (0, 0, 5), True),
             "05_top": ((0, 0.01, 150), (0, 0, 0), True),
             "06_hull_close": ((-38, -32, 4), (0, -8, 3), True),
             "07_hull_shape": ((-60, -55, -2), (0, 0, -2), False),
             "08_deck": ((-22, 30, 30), (0, -4, 6), True)}
    yh, ys_ = yb(HEAD_X), yb(stern_px(12))
    views["09_bow_close"] = ((-20, yh - 16, 12), (0, yh + 4, 6), True)
    views["10_stern_close"] = ((-17, ys_ + 20, 12), (0, ys_ - 2, 7), True)
    views["12_stern_low"] = ((-24, ys_ + 26, 3), (0, ys_ - 8, 7), True)
    views["19_quarter_gallery"] = ((-17, ys_ - 4, 6), (-6, ys_ + 0.5, 6.5), True)
    views["20_stern_boat"] = ((-7, ys_ + 13, 3.5), (0, ys_ + 3, 9.5), True)
    views["21_gilt"] = ((-5, ys_ + 9, 13), (0, ys_ + 1, 10.5), True)
    views["22_quarter_aft"] = ((-16, ys_ + 13, 9), (-5, ys_ - 2, 9), True)
    yboat = yb(d2px(max(b_[1] for b_ in DI["boats"]))) if DI else 0     # boats' transoms
    views["13_boats"] = ((4.5, yboat + 6.5, 11.5), (0, yboat - 1.5, 8.2), True)
    views["11_waist"] = ((-14, 6, 16), (0, -2, 7.5), True)
    views["16_ports_side"] = ((-13, -6, 5.5), (-5.5, -11, 5.0), True)
    if COMP_AT:
        c_ = COMP_AT[-1]
        views["17_companion"] = ((c_.x + 0.8, c_.y - 2.2, c_.z + 4.6), (c_.x, c_.y + 0.2, c_.z - 1.4), True)
    views["18_ports_inside"] = ((0.5, -21, 7.6), (-5.5, -25, 6.2), True)
    views["14_guns_close"] = ((2.5, -12, 13.5), (-3.6, -18.5, 7.4), True)
    views["15_gratings"] = ((3, 10, 13), (0, -1, 7.3), True)
    for vname, (loc, tgt, sea_on) in views.items():
        seao.hide_render = not sea_on
        cam.location = loc
        cam.rotation_euler = (Vector(tgt) - Vector(loc)).to_track_quat("-Z", "Y").to_euler()
        scene.render.filepath = os.path.join(RENDERS, vname + ".png")
        bpy.ops.render.render(write_still=True)
        print(f"[render] {vname} ({time.time() - T0:.1f}s)")
print(f"[done] {time.time() - T0:.1f}s")
