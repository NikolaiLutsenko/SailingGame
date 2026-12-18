"""Bon Homme Richard: build_params.json from params_plan.json + shape_measured.json (issue #105, MECHANICS.md M13.8, M13.10).

python ShipProjects/Bon_Homme_Richard/Data/make_params.py

2026-12-12 (issue #105, phase 2): the hull is built at the heights drawn on the kit plans, measured in
shape_measured.json (sheet 1 = 1.tif side view, sheet 2 section, sheet 3 spar schema). The earlier compression of the
upper works (zmap.py: rail 13.7 -> 12.25 m) is gone: it read the 13.7 m line as the top of the planked side, but that
line is a light rail on stanchions over the waist (the far side's red bulwark shows through it); the planked side ends
at the planksheer, ~12.3 m. The waterline is the plan's (level, 5.44 m), the paint the user's scheme B
"1779 solid black + red". The old version of this script is make_params_pre105.py (build_params_pre105.json).
Every measured value replaces the old formula; what still comes from a formula is listed in shape._formula and printed
by build_ship.py as "[shape] ...".
"""
import json, os, copy
HERE = os.path.dirname(os.path.abspath(__file__))
P = json.load(open(os.path.join(HERE, "params_plan.json"), encoding="utf-8"))
SM = json.load(open(os.path.join(HERE, "shape_measured.json"), encoding="utf-8"))
Q = copy.deepcopy(P)
KIT = P["kit_scale"]                                   # spars are given to the generator in kit mm (0.0808 m/mm)
def V(o): return o["v"] if isinstance(o, dict) and "v" in o else o
def pts(o): return [[round(p[0], 1), round(p[1], 3)] for p in V(o)]
def cv(o):
    q = sorted((p[0], p[1]) for p in V(o))
    def f(x):
        if x <= q[0][0]: return q[0][1]
        if x >= q[-1][0]: return q[-1][1]
        for (a, za), (b, zb) in zip(q, q[1:]):
            if a <= x <= b: return za + (zb - za) * (x - a) / (b - a)
    return f
def kit(v):                                            # metres -> kit mm
    if isinstance(v, list): return [kit(x) if not isinstance(x, str) else x for x in v]
    return round(v / KIT, 1)
measured, formula = [], []
SH_ = SM["sheer"]

# ---- reference photos (user, 2026-12-12 evening): "horribly tall sides", the ship sits too high. The user's pictures
# (painting of Bonhomme Richard - long low black hull, one white strake along the port row; illustration - deep
# blue-black hull, low red-lined bulwarks; kit model - low bulwarks) override the plan's upper works and waterline.
# Measured on the painting: rail above the water 0.093 x hull length, port sills ~2 port heights over the water.
# Kept from the plan: every port's place and height (12-pdr, 18-pdr), the hull below the gun deck, the spars.
# Deviations (all "reference photo", NOTES.md): waterline 5.44 -> 6.40 (lowest 18-pdr sill 0.78 m over it, the
# 12-pdr sills >= 2.39), the waist deck 0.55 lower (0.44 m over the 12-pdr port tops), the waist planksheer 1.1 m over
# it, no open rail over the waist, forecastle and quarterdeck (and their ports) lower, bulwarks ~1.1-1.2 m over decks.
# 2026-12-15 (issue #191, the user: "back to the drawing"): the waterline is the plan's again - 5.44 m, level (sheet 1,
# 'Linea di galleggiamento'); it was raised to 6.40 and then 6.72 after the reference pictures. The low upper works
# below stay. "wl_ref" = the height the reference-photo shapes (sharp bow, section taper) were made at: they keep
# their place on the hull.
REF = {"wl_ref": 6.72, "waist_floor": -0.55, "waist_cap": -1.24, "fc_deck": -1.20, "fc_ports": -1.25, "fc_rail": -1.45,
       "qd_deck": -1.05, "qd_rail": (-1.29, -0.60), "open_rail": False, "channel_z": {"Main": 10.70, "Mizzen": 12.55},
       "hammock_cranes": [0.7, [0.35, 0.68]]}
def _shift(o, f):
    """shift a measured line [[px, z]...] (plain or {"v": ...}) by f(px)"""
    L = o["v"] if isinstance(o, dict) and "v" in o else o
    for p in L: p[1] = round(p[1] + f(p[0]), 3)
# quarterdeck bulwark: ~1.1 m over its deck along the deck (painting: a near-level rail), the taffrail rising over its
# last ~5 m (px 1250 on) to 14.27, so the stern carving keeps its height
_qd_r = lambda x: REF["qd_rail"][0] + (REF["qd_rail"][1] - REF["qd_rail"][0]) * min(1.0, max(0.0, (x - 1250) / (1368.7 - 1250))) ** 1.5
_shift(SH_["fc_bulwark"], lambda x: REF["fc_rail"])
_shift(SH_["rail_cap"], lambda x: REF["waist_cap"])
_shift(SH_["qd_bulwark"], _qd_r)
_shift(SH_["upper_deck"], lambda x: REF["waist_floor"])
_shift(SH_["quarter_deck"], lambda x: REF["qd_deck"])
_shift(SH_["port_sills"]["Forecastle"], lambda x: REF["fc_ports"])
_shift(SH_["port_sills"]["Quarter"], lambda x: REF["qd_deck"])
for _k in ("top", "bottom"): _shift(SH_["wales"][0][_k], lambda x: REF["waist_floor"])   # the upper wale goes with the deck
SM["ports"]["Forecastle"]["top_sill"] = [[round(a + REF["fc_ports"], 3) for a in r] for r in SM["ports"]["Forecastle"]["top_sill"]]
SM["ports"]["Quarter"]["frame_top_bar_sill"] = [[round(a + REF["qd_deck"], 3) for a in r] for r in SM["ports"]["Quarter"]["frame_top_bar_sill"]]
SM["bowsprit"]["heel"]["v"][1] = round(SM["bowsprit"]["heel"]["v"][1] + REF["fc_rail"], 3)   # read where it passes the stem head
SM["head"]["cathead"]["z"]["v"] = round(SM["head"]["cathead"]["z"]["v"] + REF["fc_rail"], 3)
REF_LIST = ["reference photo: waist deck -0.55, planksheer -1.24, no open rail",
            "reference photo: forecastle deck -1.20 (ports -1.25, bulwark -1.45)", "reference photo: quarterdeck -1.05 (bulwark -1.29, taffrail -0.60 = 14.27)",
            "reference photo: bowsprit heel / cathead -1.45, main/mizzen channels 10.7/12.55", "reference photo: gilt figurehead (plan: bronze)", "reference photo: paint black + one white strake along the 12-pdr ports"]

# ---- side, decks, waist. Breaks (sheet 1): forecastle ~560, quarterdeck ~960 keel px.
FC_BRK, QD_BRK = 560, 962
fc, cap, qd = cv(SH_["fc_bulwark"]), cv(SH_["rail_cap"]), cv(SH_["qd_bulwark"])
rail = ([p for p in pts(SH_["fc_bulwark"]) if p[0] < FC_BRK - 5] + [[FC_BRK, round(fc(FC_BRK), 3)], [FC_BRK + 12, round(cap(FC_BRK + 12), 3)]] +
        [p for p in pts(SH_["rail_cap"]) if FC_BRK + 15 < p[0] < QD_BRK - 15] +
        [[QD_BRK - 12, round(cap(QD_BRK - 12), 3)], [QD_BRK, round(qd(QD_BRK), 3)]] +
        [p for p in pts(SH_["qd_bulwark"]) if p[0] > QD_BRK + 5])
measured += ["rail: forecastle bulwark, waist planksheer (rail_cap), quarterdeck bulwark"]
# forecastle deck: sheet 2's section gives 11.7 m, but sheet 1's forecastle ports (sills 13.06 / 13.01 m, the primary
# source) would then stand 1.35 m over it; the deck is put 0.6 m under the sills (12.4 m), where the planksheer
# moulding (rail_cap 12.4-12.7 m) runs along the forecastle side - see NOTES.md
fsill = pts(SH_["port_sills"]["Forecastle"])
_fo = 0.6 + REF["fc_deck"] - REF["fc_ports"]          # reference photo: deck 0.55 under the (lowered) forecastle sills
fdeck = [[200.0, round(fsill[0][1] - _fo + 0.08, 3)]] + [[p[0], round(p[1] - _fo, 3)] for p in fsill] + [[FC_BRK, round(fsill[-1][1] - _fo - 0.02, 3)]]
formula.append(f"forecastle deck {fdeck[1][1]}-{fdeck[-1][1]} m = forecastle port sills - {round(_fo, 2)} (sheet 2 section: 11.7; reference photo: lowered)")
qdeck = pts(SH_["quarter_deck"]); qdeck = [[QD_BRK, qdeck[0][1]]] + qdeck + [[1375.0, round(qdeck[-1][1] + 0.12, 3)]]
waist = pts(SH_["upper_deck"])                         # the upper deck in the waist (sheet 2 section)
wfl = cv(SH_["upper_deck"])
# the generator's top deck: forecastle, the waist's "gangway" level (no gangways on the plans: zero width, only the
# beams the boat rests on, 0.45 m over the waist deck), quarterdeck; the waist floor = the measured upper deck
deck = (fdeck + [[FC_BRK + 12, round(wfl(FC_BRK + 12) + 0.45, 3)], [QD_BRK - 12, round(wfl(QD_BRK - 12) + 0.45, 3)]] + qdeck)
T = Q["top"]
T["rail"] = sorted(rail); T["deck"] = sorted(deck)
T["bow_z"] = round(fc(200), 3); T["taffrail_z"] = round(qd(1368.7), 3)
T["quarterdeck_step_px"] = QD_BRK
T["well"] = {"from_px": FC_BRK, "to_px": QD_BRK, "half_width": 5.5, "gangway": 0.0, "lift": 1.7, "gun_row": "Upper"}
T["_comment"] = ("rail = forecastle bulwark / waist planksheer / quarterdeck bulwark (shape_measured.json, sheet 1); deck = "
                 "forecastle (12.4), quarterdeck (13.2); well = the open waist, floor = upper deck 10.5-10.7 (sheet 2)")
Q["deck_below_rail"] = round(cap(760) - wfl(760), 3)
measured += ["upper deck (waist floor)", "quarterdeck", "open waist rail on stanchions"]
# open rail over the waist (sheet 1 'Listello tiglio 3x3' on stanchions; the red far-side bulwark shows through)
ro = cv(SH_["rail_open"])
open_rail = ([[FC_BRK + 12, round(ro(FC_BRK + 12), 3)]] + [p for p in pts(SH_["rail_open"]) if FC_BRK + 15 < p[0] < QD_BRK - 8] +
             [[QD_BRK - 6, round(ro(QD_BRK - 6), 3)]])

# ---- waterline: the plan's (level, 5.44 m; 19 ft historical = 5.8 m was used before #105; the reference pictures'
# 6.40 / 6.72 from 2026-12-12 to issue #191)
WLm = SM["waterline"]; WLZ = V(WLm["z_mean"])
Q["waterline_z"] = WLZ
measured.append(f"waterline {WLZ} m level (sheet 1)")

# ---- ports: absolute centres off sheet 1
ports = {r["row"]: r for r in Q["ports"]}
SPm = SM["ports"]
up = ports["Upper"]; uw, uh = V(SPm["Upper"]["size_w"]), V(SPm["Upper"]["size_h"])
up.update({"size": [uw, uh], "at": [[p["x_px"], round(p["sill"] + uh / 2, 3)] for p in SPm["Upper"]["per_port"]]})
lo = ports["Lower"]
lo.update({"size": [0.8, 0.78], "at": [[x, round((t + b) / 2, 3)] for x, (t, b) in zip(V(SPm["Lower"]["x_list_px"]), SPm["Lower"]["lid_top_bottom"])]})
formula.append("18-pdr port opening 0.80 x 0.78 m (lids drawn closed, 0.94 m)")
fcp = ports["Forecastle"]
fcp.update({"size": [V(SPm["Forecastle"]["size_w"]), V(SPm["Forecastle"]["size_h"])], "top_margin": 0.05,
            "at": [[x, round((t + s) / 2, 3)] for x, (t, s) in zip(V(SPm["Forecastle"]["x_list_px"]), SPm["Forecastle"]["top_sill"])]})
qp = ports["Quarter"]
qp.update({"size": [V(SPm["Quarter"]["size_w"]), V(SPm["Quarter"]["size_h"])], "top_margin": 0.05,
           "at": [[x, round((b + s) / 2, 3)] for x, (ft, b, s) in zip(V(SPm["Quarter"]["x_list_px"]), SPm["Quarter"]["frame_top_bar_sill"])]})
for r in (fcp, qp): r.pop("above_deck", None)
measured.append("ports: 18-pdr 3, 12-pdr 14, forecastle 2, quarter 2 - places and openings")

# ---- spars (sheet 1 heights, sheet 3 lengths/diameters); masts vertical
def mast(name, old, top_dia, tg_dia):
    m = SM["masts"][name]
    cap_z, tp_z, truck = V(m["cap_z"]), V(m["top_platform_z"]), V(m["truck_z"])
    L1 = V(m["lower"]["len"]); d1 = V(m["lower"]["dia"])
    d = {"x_px": V(m["x_px"]), "rake": V(m["rake_deg"]), "heel_z": round(cap_z - L1, 3)}
    d["lower"] = kit([L1, d1, round(d1 * 0.8, 2)])
    dbl1 = V(m["doubling_lower"])
    if V(m.get("trestletrees_z")):                     # topmast to its cap, topgallant from the crosstrees to the truck
        tmc = V(m["topmast_cap_z"]); dbl2 = V(m["doubling_top"])
        L2 = tmc - tp_z; L3 = truck - (tmc - dbl2)
    else:                                              # mizzen: one topmast to the hounds + a short pole (no crosstrees drawn)
        dbl2 = 0.4; L2 = V(m["tgallant_head_z"]) - tp_z; L3 = truck - (tp_z + L2 - dbl2)
        formula.append(f"{name} pole above the hounds as a topgallant stick (doubling 0.4 m, small crosstrees)")
    d["top"] = kit([round(L2, 2)] + top_dia); d["tgallant"] = kit([round(L3, 2)] + tg_dia)
    d["yards"] = [kit([V(y["len"]), V(y["dia"]), round(V(y["dia"]) * 0.55, 2)]) + [y["name"]] for y in m["yards"]]
    d["yard_z"] = [V(y["z"]) for y in m["yards"]]
    d["doubling"] = [dbl1, round(dbl2, 2)]
    d["cap"] = V(m["cap"])
    tp = m["top_platform"]; tl = V(tp["length"])
    d["top_platform"] = [round(tl * 1.15, 2), tl]
    formula.append(f"{name} top width = 1.15 x its length (plan sketch width low confidence); round front not modelled")
    cw = V(m.get("crosstrees", {}).get("width")) if m.get("crosstrees") else None
    cl = V(m["crosstrees"]["length"]) if m.get("crosstrees") else 0.8
    d["crosstrees"] = [cw, cl] if m.get("crosstrees") else [1.0, 0.8]
    sh = m["shrouds"]; d["shrouds"] = [V(sh["lower"]), V(sh["top"]), V(sh["tgallant"]) or 0]
    ch = m["channel"]; d["channel"] = [V(ch["x0_px"]), V(ch["x1_px"]), REF["channel_z"].get(name, V(ch["z"])), None]   # under the lowered rails
    formula.extend([f"{name} channel out, crosstrees width, backstays ({V(m['backstays'])} drawn; generator 3)"])
    measured.append(f"{name}: x, rake 0, heel (cap - lower), lower/top/topgallant to the drawn cap/top/truck, doublings, "
                    f"cap, top length, crosstrees, yards {d['yard_z']}, shrouds {d['shrouds']}, channel")
    return d
Q["masts"] = {"_comment": "shape_measured.json: heights off sheet 1 (1.tif), lengths and diameters off sheet 3 (kit mm, "
                          "kit_scale 0.0808); masts vertical; mizzen with a lateen yard (no boom, no gaff).",
              "Fore": mast("Fore", P["masts"]["Fore"], [0.65, 0.44], [0.4, 0.24]),
              "Main": mast("Main", P["masts"]["Main"], [0.65, 0.44], [0.4, 0.24]),
              "Mizzen": mast("Mizzen", P["masts"]["Mizzen"], [0.49, 0.32], [0.26, 0.16])}
MR = SM["mizzen_rig"]; le = V(MR["lateen_ends"])
Q["masts"]["Mizzen"]["lateen"] = {"fwd": le[0], "aft": le[1], "dia": 0.48}
Q["masts"]["Mizzen"]["spanker_bundle"] = False  # the game furls the spanker against the mast
measured.append(f"mizzen lateen yard {V(MR['lateen_len'])} m at {V(MR['lateen_angle_deg'])} deg (no boom, no gaff)")
BS = SM["bowsprit"]; st_ = V(BS["steeve_deg"]); heel_ = V(BS["heel"])
import math
# (the yard hangs 0.6 m under the bowsprit's axis in the generator: the point on the axis is that much higher)
sy_along = round((V(BS["spritsail_yard_z"]) + 0.6 * math.cos(math.radians(st_)) - heel_[1]) / math.sin(math.radians(st_)), 2)
Q["masts"]["Bowsprit"] = {"heel": heel_, "steeve": st_, "length": kit([V(BS["len"]), 0.81, 0.55]),
                          "jib": kit([V(BS["jibboom"]), 0.65, 0.3]), "flying": None,
                          "sprit_yard": [V(BS["spritsail_yard"]), sy_along]}
measured.append("bowsprit heel, steeve, length, jibboom, spritsail yard; no flying jibboom")

# ---- rudder, head
RD = SM["rudder"]; piv = V(RD["head_z"])
GUD = [5.2, 3.6, 1.9]
Q["rudder"] = {"profile": pts(RD["profile"]), "pivot_z": piv, "straps": [round(piv - z, 3) for z in GUD], "strap_len": 0.9}
measured.append("rudder outline and head")
HDm = SM["head"]; HD = Q["hull_details"]
# head rails: sheet 1's two rails were picked by eye (low confidence) and built as curves they floated apart from the
# knee (renders shape_v1/r3): the old head (rails_dz over the platform at 10.0 m, as drawn) is kept
HD["cathead"]["tip"] = [V(HDm["cathead"]["x_px"]), V(HDm["cathead"]["z"])]
formula += ["head rails and platform: old layout (traced rails low confidence)", "cathead angle / length (end-on in the side view)", "anchor droop"]
measured.append("cathead end")

# ---- stern: plan heights (no zmap). Fine stern (stern_fine.py) as before, its heights now as drawn: quarter-gallery
# lights 10.3-12.0, sill 10.05, cornice 12.35, counter down to 8.0, taffrail 14.9 (sheet 1); widths x 0.69 (see NOTES.md)
SN = Q["stern"]
# the stern post's aft edge = the rudder's fore edge (sheet 1: the post is 0.47 m wide, raked 18 deg; the kit outline
# stopped at its fore edge and left a gap in front of the measured rudder), then the counter as drawn
_rf = [p for p in pts(SM["rudder"]["profile"])[7:] if p[1] > 0.5]
SN["post_px_x"] = _rf[0][0]
SN["counter"] = [[0.0, _rf[0][0]]] + [[z, x] for x, z in _rf] + [[8.0, 1322], [9.34, 1352], [11.5, 1366], [13.2, 1370], [15.0, 1373]]
tr = HD["stern"]["transom"]
tr["from_z"] = 8.45
tr["open_rail"] = 0.65                                     # stern view (130): the open balustrade between the lantern posts
# the plan-based stern of 2026-12-12 (carving "bhr1779"), kept for reference; the game uses FINE_RICH below
FINE_1779 = {
    "_comment": "one light 3x3 each side between turned colonnettes (75), the gilt cartouche of C-scrolls on a blue "
                "field between them, a scroll-ended name board (134) under the sill, the black counter with the rudder "
                "chains; balustraded taffrail, two lanterns on posts (28); quarter galleries: two lights 3x3 each.",
    "frame_material": "TrimIvory", "bar_material": "HullBlack", "carving_material": "Gilt",
    "lights": {"z": [10.4, 12.0], "spans_x": [[-2.9, -2.17], [2.17, 2.9]], "piers_x": [-3.0, -2.06, 2.06, 3.0],
               "pier": 0.2, "panes": [3, 3], "pier_kind": "column"},
    "counter": {"z": [8.45, 9.12], "mat": "HullBlack", "seam": 0.22},
    "frieze": {"z": [9.12, 9.95], "field": "HullBlack", "scrolls": False},
    "cartouche": {"x": [1.38, 1.94], "z": [10.3, 11.95], "field": "RoyalBlue"},
    "name_board": {"z": 9.5, "w": 3.6, "h": 0.42, "text": "Bon Homme Richard", "field": "PortBlack"},
    "taffrail": {"kind": "balusters", "pitch": 0.3, "cap": [0.18, 0.14], "mat": "TrimIvory"},
    "carving": "bhr1779",
    "lanterns": [{"x": -1.75, "post": 0.6, "r": 0.3, "h": 0.85}, {"x": 1.75, "post": 0.6, "r": 0.3, "h": 0.85}],
    "quarter": {"lights": [[0.14, 0.53], [0.6, 0.97]], "panes": [3, 3]},
    "chains": {"from_z": 8.7, "to_z": 6.1, "sag": 0.5, "aft": 0.6},
    "gudgeons": GUD}
# Rich stern (user, 2026-12-12): the carved, gilt French stern of the period - Bon Homme Richard was the French East
# Indiaman Duc de Duras (Lorient 1766) - after the contemporary model of the Indiaman La Paix (1764, NMM L2782).
# Heights from the plans (sheet 1 side view, sheet 2 stern view 130): counter 8.45-9.12, lights 10.4-12.0 (one each
# side), cornice ~12.1, taffrail 14.865 with the 0.65 m open balustrade, the two lantern posts (28). Ornament from the
# references: a stern walk on gilt consoles with a balustrade and the name plaque (La Paix: the name on the walk's rail),
# gilt frames, terms between the lights, a blue field with an anchor medallion and swags between them (the plan's blue
# field and cartouche), a red band with a gilt rope, the arms on the black upper counter (13 stars, red/white pales),
# trophies, rosettes, corner terms, a sunburst panel in the taffrail; quarter galleries with term piers, a ribbed gilt
# dome with an urn finial, a black bell drop with gilt gadroons and a pendant. Widths: plan x 0.69 - the kit's own
# transom bulkhead B12 (sheet 3: 6.0-7.0 m over the frames) and its deck plan (sheet 2: ~5.6 m across the taffrail)
# agree with the model's transom (3.18 m half-width at the lights); the stern view 130 is drawn ~1.45x wider than
# both, so its layout is scaled, not the hull widened. Not copied from another ship: carving set "bhr1779_rich".
FINE_RICH = {
    "_comment": "rich French stern (La Paix model style): stern walk + balustrade + name plaque, gilt-framed lights "
                "between terms, blue field with an anchor medallion, red band, arms on the upper counter, trophies, "
                "corner terms, sunburst taffrail panel; quarter galleries: term piers, ribbed dome, urn, pendant drop",
    "frame_material": "Gilt", "bar_material": "HullBlack", "carving_material": "Gilt",
    "slab_dz": 0.5, "res": 0.5,
    "lights": {"z": [10.4, 12.0], "spans_x": [[-2.83, -2.25], [2.25, 2.83]], "piers_x": [-2.97, -2.1, 2.1, 2.97],
               "pier": 0.28, "panes": [3, 3], "pier_kind": "term"},
    "counter": {"z": [8.45, 9.12], "mat": "HullBlack", "seam": 0.22},
    "frieze": {"z": [9.12, 9.6], "field": "HullBlack", "scrolls": False},
    "taffrail": {"kind": "balusters", "pitch": 0.26, "cap": [0.18, 0.14], "mat": "RoyalRed", "gap_x": 0.72},
    "carving": "bhr1779_rich",
    "rich": {
        "centre": {"x": 1.96, "medal": [0.36, 0.5], "field": "RoyalBlue"},
        "band": [12.2, 12.42],
        "arms": {"z": 13.38, "r": [0.48, 0.62]},
        "trophy": {"x": 1.62},
        "rosette": [2.25, 14.1],
        "terms": {"x": [0.5, 0.18], "z": [12.5, 14.3]},
        "taff_panel": {"w": 1.3},
        "walk": {"z": 9.75, "depth": 0.8, "thick": 0.14, "rail_h": 0.75, "pitch": 0.24, "baluster_mat": "RoyalRed",
                 "plaque": {"w": 2.7, "text": "BON HOMME RICHARD", "size": 0.21, "field": "PortBlack"},
                 "consoles_x": [-2.55, -0.85, 0.85, 2.55], "console_h": 0.55}},
    "lanterns": [{"x": -1.75, "post": 0.6, "r": 0.3, "h": 0.85}, {"x": 1.75, "post": 0.6, "r": 0.3, "h": 0.85}],
    "quarter": {"lights": [[0.14, 0.53], [0.6, 0.97]], "panes": [3, 3], "pier_kind": "term", "roof": "ribbed",
                "finial": "vase", "drop": "pendant", "drop_h": 0.9, "drop_material": "RoyalRed",
                "band_zh": [9.7, 0.12], "band_carving": "festoon"},
    "chains": {"from_z": 8.7, "to_z": 6.1, "sag": 0.5, "aft": 0.6},
    "gudgeons": GUD,
    # LOD copies: 1 = left out of LOD1 and LOD2 (fine carving), 2 = left out of LOD2 (frames, balustrades, lights)
    "lod": {"counter": 2, "frieze": 2, "lights": 2, "side": 2, "panel": 2, "taffrail": 2, "carving": 1, "walk": 2,
            "walk_carving": 1, "staff": 2, "lanterns": 2, "galleries": 2, "gallery_carving": 1, "chains": 1}}
# reference photo: the quarterdeck's taffrail 14.865 -> 14.27; the upper counter (band top 12.42 .. open rail foot
# 13.62) is 0.6 m shorter - the arms, terms and rosettes come down with it, the arms a little smaller
FINE_RICH["rich"]["arms"] = {"z": 13.0, "r": [0.4, 0.5]}
FINE_RICH["rich"]["terms"]["z"] = [12.5, 13.7]
FINE_RICH["rich"]["rosette"] = [2.25, 13.5]
HD["stern"]["fine"] = FINE_RICH
formula.append("stern widths = plan x 0.69 (the stern view 130 is drawn wider than the kit's transom bulkhead B12 and deck plan)")

# ---- paint (user, 2026-12-12 evening, reference photos): the painting's black-and-white scheme - black sides (BHR_Black),
# ONE white/cream strake along the 12-pdr port row with the black ports in it (HullOchre on the new BHR_Cream, linear
# luminance ~0.33: Unity must not bleach it, MECHANICS.md M14.11), the wales tarred satin black (BottomWood = BHR_Wale),
# NO red frieze outside (the painting shows none), red only inside the bulwarks, gilt head and stern, white stuff
# bottom with a thin 0.12 m boot-top at the new waterline. Before: scheme B "1779 solid black + red" (red frieze).
# Strake on the painting: its foot ~0.36 port heights under the sills, its top ~0.6 port heights over them, the ports'
# heads stand out of it into the black - here sill - 0.28 .. sill + 0.62 (12-pdr port 0.72 m high).
def wale(i): w = SH_["wales"][i]; return w["top"], w["bottom"]
bands = []
# the main wale (wale 2, 6.24-6.47 amidships): left out while the waterline lay at it (6.40 / 6.72: its rows dragged
# the bottom's edge up along the stern); with the plan's waterline (#191) it is 0.8-1.0 m over the water - a band again
for i in range(3):
    t_, b_ = wale(i)
    bands.append({"top": pts(t_), "bottom": pts(b_), "mat": "BottomWood"})
_sill = [[p["x_px"], p["sill"]] for p in SPm["Upper"]["per_port"]]
bands.append({"top": [[x, round(z + 0.45, 3)] for x, z in _sill], "bottom": [[x, round(z - 0.45, 3)] for x, z in _sill],
              "mat": "HullOchre"})
# FLUSH pass (painting re-measured): the strake sill - 0.45 .. sill + 0.45 (port heads in the black), a thin white
# line ~1.05 m under the sills and another 0.2-0.3 m under the rail (the painting's two narrow light lines)
bands.append({"top": [[x, round(z - 1.0, 3)] for x, z in _sill], "bottom": [[x, round(z - 1.1, 3)] for x, z in _sill], "mat": "HullOchre"})
measured.append("paint lines: three wales; white strake along the 12-pdr sills (reference photo: painting)")
Q["paint"] = {"_comment": "reference painting (user 2026-12-12): black sides, one white strake along the 12-pdr ports, "
                          "tarred wales, red inside the bulwarks only, white stuff bottom + 0.12 m boot-top. Bands: shape.bands.",
              "default": "HullBlack", "bottom": "HullWhite", "bottom_above_wl": 0.12, "bands": []}
Q["texture_overrides"]["Plank_04"] = "BHR_Cream"
HD["head"]["figure_material"] = "FigureHeadGilt"                # reference photos: gilt head (plan: bronze)
# reference photo: hammock cranes over the quarterdeck bulwark 1.2 -> 0.7 m (the stanchions added to the tall look)
Q["deck_items"]["hammock_cranes"]["height"] = REF["hammock_cranes"][0]; Q["deck_items"]["hammock_cranes"]["rails"] = REF["hammock_cranes"][1]
Q["bulwark_red"] = True
Q["texture_overrides"]["Plank_02"] = "BHR_Black"

Q["sheer"] = 0.35
Q["shape"] = {
    "_comment": "measured shapes (shape_measured.json, issue #105): absolute lines (no parabola), the plan's level "
                "waterline, paint lines, the open waist rail. MECHANICS.md M13.8 / M13.10.",
    "absolute_lines": True,
    "waterline": {"fwd": [V(WLm["x_fwd_px"]), WLZ], "aft": [V(WLm["x_aft_px"]), WLZ]},
    "well_floor": waist,
    "bands": bands,
    "open_rails": [open_rail] if REF["open_rail"] else [],
    "_measured": measured,
    "_reference_photo": REF_LIST,
    "_formula": formula + REF_LIST + ["deck camber (section A-A draws the deck flat: none)", "gun deck / lower deck (not drawn)"]}

# ---- LOW profile (user, 2026-12-12 night, after the painting, a 3D hull model of BHR, a finished kit model photo and
# a period engraving: "all frigates must have a low silhouette"; .claude/rules/ships.md -> «Кожен корабель»). Before
# (evening): forecastle bulwark 12.6-12.8 and quarterdeck 13.2-13.4 (taffrail 14.27) stood 1.5-2.4 m over the waist
# rail 11.06-11.27 - tall, short, stepped. Now:
# - the top deck (forecastle, gangways, quarterdeck) DK = a smooth cubic 0.3 m over the 12-pdr port heads (never
#   under it): ~9.8 amidships; a LOW solid bulwark 0.55 m over it (black rail line ~10.39 amidships, the only solid
#   wall seen from outside, one line bow to stern) and a light open rail on stanchions 0.5 m over that (models);
# - the waist an open well between the forecastle (px 560) and the quarterdeck (962) with 1.6 m gangways along the
#   sides and the boats on beams; its floor 1.0 m under the 12-pdr port centres, so the waist 12-pdrs stand open
#   on it (the ports right under the rail, as on the painting); the quarterdeck 0.2 m over the gangways, a small
#   poop 0.35 m higher over the last ~5 m; ladders and a balustrade at the breaks (models);
# - the bow rises only 0.2 m to the stem head, the head lower and further out (3D model: gentle bow);
# - the stern: the rich design scaled down into the low stern (taffrail only 0.35 m over the poop rail);
# - WL 6.72: the open rail amidships 4.17 m = 0.09 x 46 m over the water, the black rail 3.67 m (0.079), the lowest
#   12-pdr sill 2.07 m; the 18-pdr row (sills from 7.18 m, 0.46 m over the WL; nearly unusable, they burst at
#   Flamborough Head; no lower ports in any reference) is removed: 42 -> 36 guns;
# - the underwater body x 0.72 (shape.underwater_scale): keel 6.72 -> 4.84 m under the WL (user: "not so drawn-out
#   downward"), the waterline shape and everything above it unchanged.
import numpy as _np
_HH = V(SPm["Upper"]["size_h"]) / 2
_ph = [(a_, b_ + _HH + 0.3) for a_, b_ in up["at"]]
_pf = _np.poly1d(_np.polyfit([a_ for a_, _ in _ph], [b_ for _, b_ in _ph], 3))
_need = cv([[a_, b_] for a_, b_ in _ph])
def _dk_mid(x): return max(float(_pf(x)), _need(x)) + 0.02
_d0, _d1 = _dk_mid(307.1), _dk_mid(1243.6)
DK_BASE = ([[196.7, round(_d0 + 0.2, 3)], [250.0, round(_d0 + 0.08, 3)]] + [[float(x), round(_dk_mid(x), 3)] for x in range(310, 1241, 60)] +
           [[1243.6, round(_d1, 3)], [1300.0, round(_d1 + 0.12, 3)], [1375.0, round(_d1 + 0.28, 3)]])
_dkb = cv(DK_BASE)
QD_STEP, POOP_PX, POOP_STEP, BUL, OPEN_H = 0.2, 1255.0, 0.35, 0.55, 0.5
FC_BRK, QD_BRK = 560, 962
def _deck(x):                     # the top deck: forecastle / gangways / quarterdeck (+0.2) / poop (+0.35 more)
    return round(_dkb(x) + (QD_STEP if x >= QD_BRK else 0.0) + (POOP_STEP if x >= POOP_PX else 0.0), 3)
def _rail(x):                     # the solid bulwark: 0.55 m over the gangway level, + the poop step
    return round(_dkb(x) + BUL + (POOP_STEP if x >= POOP_PX else 0.0), 3)
_dpx = [200.0] + [float(x) for x in range(240, 1361, 40) if abs(x - QD_BRK) > 14 and abs(x - POOP_PX) > 14] + \
       [QD_BRK - 8.0, QD_BRK + 0.0, POOP_PX - 8.0, POOP_PX + 0.0, 1375.0]
_rpx = [196.7] + [float(x) for x in range(240, 1361, 40) if abs(x - POOP_PX) > 14] + [POOP_PX - 8.0, POOP_PX + 0.0, 1368.7]
RAIL = [[x, _rail(x)] for x in sorted(_rpx)]
RAIL[-1][1] = round(RAIL[-2][1] + 0.35, 3)          # taffrail 0.35 m over the poop rail
T["rail"] = RAIL; T["deck"] = sorted([[x, _deck(x)] for x in _dpx])
T["bow_z"] = RAIL[0][1]; T["taffrail_z"] = RAIL[-1][1]; T["quarterdeck_step_px"] = QD_BRK
_wf = [[float(a_), round(b_ - 1.0, 3)] for a_, b_ in up["at"] if FC_BRK - 80 < a_ < QD_BRK + 80]   # waist floor
T["well"] = {"from_px": FC_BRK, "to_px": QD_BRK, "half_width": 99.0, "gangway": 1.6, "lift": 1.7, "gun_row": "Upper"}
T["_comment"] = ("LOW (references): rail = low solid bulwark 0.55 m over the top deck, open rail 0.5 m over it; deck = "
                 "forecastle / gangways / quarterdeck +0.2 / poop +0.35; well = open waist, floor 1.0 under the 12-pdr port centres")
Q["deck_below_rail"] = BUL
Q["shape"]["well_floor"] = _wf
OPEN_RAIL = [[x, round(z + OPEN_H, 3)] for x, z in RAIL[:-1] if x >= 205]
Q["shape"]["open_rails"] = [OPEN_RAIL]
HD["breastwork"].pop("none", None)
Q["deck_items"].pop("hammock_cranes", None)              # the open rail replaces the cranes
Q["gun_height_scale"] = {"Forecastle": 0.72, "Quarter": 0.72}
# the 18-pdr row (3 a side aft, sills from 7.18 m) was removed while the waterline was 6.72 (0.46 m over the water);
# with the plan's waterline the sills are 1.74 m over it: the row is back, as drawn (issue #191) - 42 guns
Q["port_lid_rows"] = ["Lower", "Upper"]
# forecastle / quarterdeck 9-pdrs: over the low bulwark (barbette): the bore 0.64 m over the deck, 0.09 over the
# bulwark; the "port" is only a shallow notch in the bulwark (top_margin -0.8 lets its head stand over the rail)
for r_, xs_ in ((fcp, (371.0, 478.1)), (qp, (1062.2, 1241.1))):
    r_.update({"size": [0.6, 0.55], "top_margin": -0.8, "at": [[x, round(_deck(x) + 0.64, 3)] for x in xs_]})
# bow: bowsprit heel and cathead with the bow rail (12.785 -> new); head lower and further out (3D model)
_dbow = RAIL[0][1] - 12.785
Q["masts"]["Bowsprit"]["heel"] = [Q["masts"]["Bowsprit"]["heel"][0], round(Q["masts"]["Bowsprit"]["heel"][1] + _dbow, 3)]
HD["cathead"]["tip"] = [HD["cathead"]["tip"][0], round(_rail(HD["cathead"]["tip"][0]) - 0.1, 3)]
HD["head"].update({"platform_z": round(RAIL[0][1] - 1.9, 2), "rails_dz": [0.3, 0.75, 1.2], "figure_up": 0.25, "figure_lean": 38})
# channels just under the low rail
for n_ in ("Fore", "Main", "Mizzen"):
    m_ = Q["masts"][n_]; m_["channel"][2] = round(_rail(m_["x_px"]) - 0.35, 2)
# paint: a thin light line 0.2-0.3 m under the solid rail (painting)
bands.append({"top": [[x, round(z - 0.2, 3)] for x, z in RAIL if x < POOP_PX - 10], "bottom": [[x, round(z - 0.3, 3)] for x, z in RAIL if x < POOP_PX - 10],
              "mat": "HullOchre"})
# stern: the rich design scaled into the low stern - every height over the counter's foot (8.45) x KS so the old
# taffrail 14.27 lands on the new one
Z0 = 8.45; KS = (RAIL[-1][1] - Z0) / (14.265 - Z0)
def zs(z): return round(Z0 + (z - Z0) * KS, 3)
R_ = FINE_RICH["rich"]
FINE_RICH["lights"]["z"] = [zs(z) for z in FINE_RICH["lights"]["z"]]
FINE_RICH["counter"]["z"] = [zs(z) for z in FINE_RICH["counter"]["z"]]
FINE_RICH["frieze"]["z"] = [zs(z) for z in FINE_RICH["frieze"]["z"]]
R_["band"] = [zs(z) for z in R_["band"]]
R_["arms"] = {"z": zs(R_["arms"]["z"]), "r": [round(v * 0.75, 2) for v in R_["arms"]["r"]]}
R_["terms"]["z"] = [zs(z) for z in R_["terms"]["z"]]
R_["rosette"] = [R_["rosette"][0], zs(R_["rosette"][1])]
W_ = R_["walk"]; W_["z"] = zs(W_["z"]); W_["rail_h"] = 0.5; W_["console_h"] = 0.38
FINE_RICH["quarter"]["band_zh"] = [zs(FINE_RICH["quarter"]["band_zh"][0]), 0.1]; FINE_RICH["quarter"]["drop_h"] = 0.6
for L_ in FINE_RICH["lanterns"]: L_.update({"post": 0.4, "r": 0.26, "h": 0.7})
tr["tiers"] = [[zs(t[0]), zs(t[1])] + t[2:] for t in tr["tiers"]]
tr["cartouche"]["z"] = [zs(z) for z in tr["cartouche"]["z"]]
tr["open_rail"] = 0.4
QG = HD["stern"]["quarter"]
QG.update({"from_z": zs(QG["from_z"]), "to_z": zs(QG["to_z"]), "tiers": [[zs(a), zs(b)] for a, b in QG["tiers"]],
           "dome": 0.5, "finial": 0.9})
Q["deck_inset"] = 0.32                                  # the waist floor edge 0.7 cm short of the side at the QD end with 0.33
# (shape.underwater_scale 0.72 - the squashed underwater body of 2026-12-12 - is gone with issue #191: the keel is
# 5.44 m under the plan's waterline, as drawn)
# a raked, flowing stem (3D model): the planked bow follows the kit's own keel/stem outline (outlines_raw KEEL rows,
# raking forward 201 -> 182 px from 6.5 to 9.35 m) and rakes on above the head, instead of the old line that ran AFT
# from the water (201) to the head (224 px) - the bluff, upright bow
Q["stem"]["profile"] = [[0.0, 404.0], [1.61, 292.0], [3.25, 241.0], [4.9, 216.0], [6.47, 201.0], [7.37, 195.0], [8.19, 188.0], [9.35, 182.0]]
Q["stem"]["above_head_rake"] = 0.12
# fair the after body (user 2026-12-12 night: "a dent around guns 4-6 from the stern"): bulkhead B08 (px 860) is traced
# 0.6-0.8 m narrower than a fair line between B07 and B10 (z 6-8.5: 4.8-4.9 m vs ~5.5) with a 0.3 m notch at 7.5-8.5 m,
# and B09 is only the B08/B10 average - the side ran in sharply aft of B07 and then went flat (a concave knee px 780-860
# and a crease at WL+1.8 m). Without them the PCHIP runs B07 -> B10 fair; at the rail (10-10.5 m) the side moves < 0.1 m
Q["stations"] = {k_: v_ for k_, v_ in Q["stations"].items() if k_ not in ("B08", "B09")}
Q["interpolate"] = {}
REF_LIST[:] = [f"reference photo: LOW rail {min(z for _, z in RAIL):.2f}-{RAIL[0][1]} (bow), open rail +{OPEN_H}, taffrail {RAIL[-1][1]}",
               f"reference photo: top deck 0.3 over the 12-pdr port heads, bulwark {BUL}, open waist (gangways 1.6), QD +{QD_STEP}, poop +{POOP_STEP}",
               "reference photo: forecastle/quarterdeck 9-pdrs over the low bulwark", "reference photo: head lower, raked stem along the kit's stem outline (3D model)",
               f"reference photo: stern heights over 8.45 x {KS:.3f}", "reference photo: gilt figurehead (plan: bronze)",
               "reference photo: paint black + one white strake along the 12-pdr ports"]
# ---- SHARP BOW (user 2026-12-12 night: "the bow should be sharper, ours is almost blunt"; refs: the 3D hull of BHR
# photo_2026-12-12_21-15-35 - fine entry, raked stem - and the finished model 21-16-58 - pointed bow from above).
# Before: a 2 m flat face at the top of the bow (stem.beakhead_flat 0.2 x B02 = 0.98 m half-width from the head up to
# the rail: the beakhead bulkhead of a two-decker, BHR has none) and a full entry - the kit's first bulkhead B02
# (3.5 m from the stem at the WL) at 0.71 of the half-beam (HMS Ajax, the benchmark, 0.55 there). Now:
# - the stem closes to a point at every height (beakhead_flat 0): the deck and rail outline converge to the stem;
#   the head rails start on the bow's side (rails_from_px, as on a round bow) instead of the bulkhead's corners;
# - the fore body's two bulkheads narrowed in the ship's own outline file (outlines_bow.json, written here from
#   outlines_raw.json): B02 x 0.72 at the WL and below -> x 0.90 at the rail (WL + 3.6), B03 x 0.93 -> x 0.975, smooth
#   in z (the bow flares a little more over the water); B04 and aft untouched. WL half-breadth / half-beam at 2.5 /
#   5 / 7.5 / 10 / 15 % of L from the stem: 0.29 0.54 0.70 0.78 0.85 -> ~0.18 0.36 0.52 0.64 0.80 (Ajax 0.15 0.40
#   0.55 0.66 0.82 - a ratio guide only, not its curves). Ports, guns, catheads, bowsprit heel unchanged.
BOW = {"B02": (0.70, 0.80), "B03": (0.92, 0.95)}
BOW_Z = (REF["wl_ref"], REF["wl_ref"] + 3.6)            # where the narrowing was made (the old waterline .. the rail)
def _ss(a, b, x):
    t = min(1.0, max(0.0, (x - a) / (b - a))); return t * t * (3 - 2 * t)
_raw = json.load(open(os.path.join(HERE, Q["outlines"]), encoding="utf-8"))
_SB = Q["scale_bulkhead"]
for _n, (_k0, _k1) in BOW.items():
    _rows = _raw[_n]["rows"]; _bot = max(int(k) for k in _rows)
    for _y, (_l, _r) in list(_rows.items()):
        _k = _k0 + (_k1 - _k0) * _ss(BOW_Z[0], BOW_Z[1], (_bot - int(_y)) * _SB)
        _c = (_l + _r) / 2
        _rows[_y] = [round(_c - (_c - _l) * _k, 2), round(_c + (_r - _c) * _k, 2)]
json.dump(_raw, open(os.path.join(HERE, "outlines_bow.json"), "w", encoding="utf-8"))
Q["outlines"] = "outlines_bow.json"
Q["stem"]["beakhead_flat"] = 0.0
HD["head"].update({"rails_from_px": 216, "rails_rise": 0.15, "platform_width": 3.0})   # grating 1.2 m wide at the stem
REF_LIST.append("reference photo: sharp bow - no beakhead face, B02 x 0.72-0.90, B03 x 0.93-0.975 (outlines_bow.json)")
# ---- not a loaf (user 2026-12-12, .claude/rules/ships.md "Кожен корабель" item 7): the kit's bulkheads are a full
# Indiaman body whose widest point is ~1 m UNDER the raised waterline (6.72; the kit's own 5.44), and the x 0.72 squash
# of the underwater body made those sections boxier still - from astern the pale bottom bulged out past the side at the
# guns, one breadth from the guns down to the water. No body plan of Duc de Duras exists; the sections under the water
# now close in toward the keel (shape.section_taper, build_ship.py): nothing under the waterline wider than the side AT
# it (cap), a round bilge amidships (p 1.9) and rising floors / a V toward the ends (p 1.3-1.5), the after third tucked
# in under the counter from 0.6 m over the water. Ratio guide: HMS Ajax's kit sections (mid-depth / WL half-breadth
# 0.36 0.60 0.78 0.43 0.23 at 10/25/50/75/90 %), a little fuller here (ex-Indiaman). The depth stays x 0.72.
# Issue #191 (plan waterline 5.44): the taper keeps its place on the hull - it starts at the old line (6.72 + "from"),
# so "from" is given over the new waterline (+ _TZ); the body between 5.44 and 6.72, now above the water, is the same
# tapered shape as before, only no longer squashed.
_TZ = round(REF["wl_ref"] - WLZ, 3)
Q["shape"]["section_taper"] = {
    "a":    [[0.0, 0.90], [0.10, 0.90], [0.25, 0.50], [0.50, 0.40], [0.70, 0.48], [0.85, 0.64], [1.0, 0.68]],
    "p":    [[0.0, 1.2], [0.10, 1.2], [0.30, 1.7], [0.50, 1.9], [0.70, 1.6], [0.88, 1.35], [1.0, 1.3]],
    "b":    [[0.0, 0.0], [0.50, 0.0], [0.70, 0.08], [0.85, 0.17], [1.0, 0.19]],
    "s1":   [[0.0, 0.25], [0.7, 0.25], [1.0, 0.30]],
    "from": [[u_, round(v_ + _TZ, 3)] for u_, v_ in [[0.0, 0.0], [0.50, 0.0], [0.75, 1.0], [0.90, 1.7], [1.0, 1.7]]],
    "cap": True}
REF_LIST.append("reference photo: sections close in under the water (section_taper: cap at the WL, round bilge "
                "amidships, rising floors at the ends, after third tucked from WL + 0.6)")
Q["shape"]["_reference_photo"] = REF_LIST
Q["shape"]["_formula"] = formula + REF_LIST + ["deck camber (section A-A draws the deck flat: none)", "gun deck / lower deck (not drawn)"]
json.dump(Q, open(os.path.join(HERE, "build_params.json"), "w", encoding="utf-8"), indent=1, ensure_ascii=False)
print("[params] rail", T["rail"][:2], "... deck", T["deck"], "\nWL", WLZ, "ports", {k: r["at"] for k, r in ports.items()})
for n in ("Fore", "Main", "Mizzen"):
    m = Q["masts"][n]; print(n, "heel", m["heel_z"], "L", [round(m[k][0] * KIT, 2) for k in ("lower", "top", "tgallant")], "yz", m["yard_z"])
