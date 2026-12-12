"""HMS Ajax: writes build_params.json from plan measurements (all derivations here, so they can be redone).

python make_params.py      (needs make_outlines.py's station list; reads outlines_raw.json only for the check)

Sheet coordinates (see make_outlines.py): s2 = sheet 2, the 1765 starboard profile (stern left, bow right) and the
deck plan; its profile's base line (y 2040) is the waterline. s3 = sheet 3 (backbone, bulkheads). Keel px: 0.04118 m,
bow left; z = metres above the keel bottom.
"""
import json, os
HERE = os.path.dirname(os.path.abspath(__file__))
M_PX = 0.004572; F = M_PX / 0.04118
def kx2(x): return round((12195 - x) * F, 1)           # s2 x -> keel px
def z2(y): return round((3060 - y) * M_PX, 2)          # s2 y -> m above the keel bottom
def kx3(x): return round((12190 - x) * F, 1)
def z3(y): return round((2930 - y) * M_PX, 2)
# Measured shapes (issue #105, MECHANICS.md M13/M13.9): shape_measured.json (measure_*.py). The plans draw the hull with
# drag (keel 0.64 deg to the WL): z2 above counts from the WL without it - 0.13 m low at the stern, 0.25 m high at the
# bow. With the file, every s2 height goes into the level-keel frame of sheet 3 (z2s: at the stern) and the rail, decks,
# ports, bands, spars... come from the file (section "shape" at the end).
SM_FILE = os.path.join(HERE, "shape_measured.json")
SM = json.load(open(SM_FILE, encoding="utf-8")) if os.path.exists(SM_FILE) else None
ZS = 0.136 if SM else 0.0                              # z_frame_correction at the stern post (keel px 1157)
def z2s(y): return round(z2(y) + ZS, 2)

SHEER = 0.35                                            # parabola over the port span (wales and friezes follow it)
ports_lower = [(2135, 1478), (2776, 1530), (3374, 1548), (3957, 1569), (4549, 1592), (5151, 1600), (5776, 1611),
               (6366, 1611), (6946, 1600), (7541, 1597), (8116, 1577), (8710, 1569), (9455, 1540)]   # lid centres, s2
SPAN = (kx2(9455), kx2(2135))
MID, HALF = (SPAN[0] + SPAN[1]) / 2, (SPAN[1] - SPAN[0]) / 2
def sheer(px): return SHEER * ((px - MID) / HALF) ** 2
def base(px, z): return round(z - sheer(px), 3)       # build_ship adds sheer(px) to the rail and deck lines

# upper deck (ponte di coperta) top on the backbone, s3 (x, y)
DECK3 = [(1250, 935), (1739, 997), (1933, 1013), (2320, 1042), (2940, 1081), (4128, 1134), (5307, 1175), (5900, 1202),
         (7100, 1212), (8300, 1191), (8857, 1191), (9300, 1174), (9689, 1166), (10085, 1152), (10282, 1152), (10600, 1150)]
deck = sorted([kx3(x), base(kx3(x), z3(y))] for x, y in DECK3)
# top of the side (s2): quarterdeck and forecastle bulwarks (top of the painted frieze panels, under the open
# hammock rail), the low waist side (planksheer) between them
RAIL2 = [(1300, 930), (1600, 950), (2000, 985), (2500, 992), (3000, 998), (4000, 1022), (5000, 1036), (5880, 1042),
         (5930, 1240), (7920, 1240), (7960, 1050), (8500, 1046), (9500, 1036), (10100, 1035), (10350, 1028)]
rail = sorted([kx2(x), base(kx2(x), z2(y))] for x, y in RAIL2)

masts_s2 = {"Mizzen": (3100, 3.8), "Main": (5478, 3.0), "Fore": (9453, 1.2)}   # at the upper deck, rake (deg)
MAST_PX = {k: kx2(x) for k, (x, _) in masts_s2.items()}

# ---- rigged profile, sheet 1 (s1, "1765", left ship). Registered on the sheet 2 profile by correlating the hulls:
# s1 = s2 * 1.003 + offset, s2 (1100, 700) -> s1 (1904, 9628); its base line (y 10972) is the waterline, as on sheet 2.
# Readings: TIF y of the item (yards: the yard's axis). Main topsail/topgallant and mizzen topsail yards are drawn
# lowered (on the caps), so those yards keep the generator's set places (yard_z None).
def z1(y): return round((3060 - (700 + (y - 9628) / 1.003)) * M_PX, 2)
SPARS_S1 = {"fore_truck": 1842, "fore_tgallant": 3122, "fore_topmast_cap": 4086, "fore_crosstrees": 4508,
            "fore_topsail": 4749, "fore_cap": 6350, "fore_top": 7129, "fore_course": 7514,
            "main_truck": 843, "main_topmast_cap": 3343, "main_crosstrees": 3805, "main_cap": 5884, "main_top": 6659,
            "main_course": 7155,
            "mizzen_truck": 4022, "mizzen_hounds": 4464, "mizzen_cap": 6655, "mizzen_top": 7148, "mizzen_crossjack": 7530}
def S1(k): return z1(SPARS_S1[k])
# lower = cap - heel; topmast = topmast cap - top; topgallant (with its pole) = truck - crosstrees (mizzen: a pole
# topmast to the hounds and a short pole to the truck). Yard lengths, iron to iron on s1: fore 20.8/13.8/8.9,
# main 23.7/16.2/10.4, mizzen crossjack 17.7, topsail 11.4.

st = json.load(open(os.path.join(HERE, "stations.json")))
P = {
 "_comment": "HMS Ajax (Euromodel kit 'Fregata inglese AIAX', 1765 version; T. Sella 1974-77, model 1:72, sheets 400 dpi). "
             "Written by make_params.py - edit that, not this. Keel px 0.04118 m, bow left; heights in m above the keel bottom. "
             "See ../NOTES.md and MECHANICS.md M13.",
 "name": "HMSAjax",
 "outlines": "outlines_raw.json",
 "scale_bulkhead": M_PX,
 "scale_keel": 0.04118,
 "keel_bottom_px": 500,
 "planking": 0.15,
 "stations": st,
 "stem": {"_comment": "profile: the planked stem (inside the knee of the head), s3 backbone",
          "profile": [[0.0, 265.3], [0.32, 243.1], [0.78, 226.5], [1.42, 212.1], [2.19, 201.0], [2.97, 193.2],
                      [3.79, 187.6], [4.71, 184.9], [5.62, 183.2], [6.54, 182.1], [7.45, 181.5], [8.14, 181.0]],
          "forefoot_until_px_y": 470, "head_px": [181.0, round(500 - 8.14 / 0.04118, 1)],
          "beakhead_flat": 0.0, "above_head_rake": 0.02},
 "stern": {"post_px_x": kx3(1770),
           "counter": [[0.0, kx3(1770)], [6.13, kx3(1545)], [z2s(1600), kx2(1404)], [z2s(1500), kx2(1317)],
                       [z2s(1400), kx2(1301)], [z2s(1300), kx2(1263)], [z2s(1200), kx2(1208)], [z2s(1100), kx2(1167)],
                       [z2s(1000), kx2(1115)], [z2s(900), kx2(1105)]],
           "transom_from_z": [5.6, 6.6], "transom_width": 1.04},
 "top": {"bow_z": 9.2, "taffrail_z": z2s(900), "quarterdeck_step_px": 718,
         "_comment": "rail/deck lines minus the sheer parabola (build_ship adds it back). Well = the waist opening of the "
                     "upper deck (sheet 3 part 23: s3 x 5720-8140, 3.6 m wide), its floor the battery deck 1.88 m lower.",
         "rail": rail, "deck": deck,
         "well": {"from_px": 450, "to_px": 718, "half_width": 1.8, "gangway": 1.4, "lift": 2.3, "gun_row": "Lower"}},
 "deck_below_rail": 0.85,
 "channels_below_rail": 1.62,
 "waterline_z": 4.66,
 "sheer": SHEER,
 "band_material": "HullOchre",
 "ports": [
  {"row": "Lower", "_comment": "12-pounders of the battery deck (ponte di batteria), 13 a side; at = lid centres on the profile",
   "z": 6.5, "count": 13, "from_px": SPAN[0], "to_px": SPAN[1], "size": [0.78, 0.72],
   "at": [[kx2(x), round(z2(y) - 0.08, 2)] for x, y in reversed(ports_lower)]},
  {"row": "Quarter", "_comment": "4-pounders on the quarterdeck, ports cut in the painted bulwark",
   "z": 8.74, "count": 4, "from_px": kx2(5090), "to_px": kx2(3175), "size": [0.48, 0.42], "above_deck": 0.56,
   "at": [[kx2(x), z2(1125)] for x in (5090, 4635, 3825, 3175)]},
  {"row": "Upper", "_comment": "4-pounders on the forecastle",
   "z": 8.42, "count": 2, "from_px": kx2(9480), "to_px": kx2(8750), "size": [0.48, 0.42], "above_deck": 0.56,
   "at": [[kx2(x), z2(1140)] for x in (9480, 8750)]}],
 "port_lid_rows": ["Lower"],
 "guns": {"Lower": [2.6, 0.25, 0.17], "Quarter": [1.6, 0.16, 0.11], "Upper": [1.6, 0.16, 0.11]},
 "kit_scale": 0.078,
 "masts": {
  "_comment": "Positions/rake: sheet 2 profile. Heights of caps, tops, crosstrees, trucks and the set yards: the rigged "
              "profile on sheet 1 (see SPARS_S1 in make_params.py); yard lengths between the yard-arm irons on sheet 1. "
              "No royals and no mizzen topgallant yard on the 1765 plan. Spars written in metres in make_params.py and "
              "stored as kit mm at 1:78 (kit_scale 0.078); yard_z stays in metres above the keel bottom.",
  "Fore": {"x_px": MAST_PX["Fore"], "heel_z": 1.2, "rake": 1.2, "lower": [24.5, 0.63, 0.47], "top": [13.5, 0.41, 0.28],
           "tgallant": [11.85, 0.22, 0.09],
           "yards": [[20.8, 0.46, 0.22, "Course"], [13.8, 0.3, 0.14, "Topsail"], [8.9, 0.18, 0.09, "Topgallant"]],
           "yard_z": [S1("fore_course"), S1("fore_topsail"), S1("fore_tgallant")]},
  "Main": {"x_px": MAST_PX["Main"], "heel_z": 1.0, "rake": 3.0, "lower": [26.9, 0.68, 0.51], "top": [15.1, 0.45, 0.3],
           "tgallant": [13.2, 0.24, 0.09],
           "yards": [[23.7, 0.5, 0.24, "Course"], [16.2, 0.34, 0.16, "Topsail"], [10.4, 0.2, 0.1, "Topgallant"]],
           "yard_z": [S1("main_course"), None, None]},
  "Mizzen": {"x_px": MAST_PX["Mizzen"], "heel_z": 2.6, "rake": 3.8, "lower": [21.8, 0.48, 0.34], "top": [14.6, 0.3, 0.18],
             "tgallant": [2.0, 0.12, 0.07],
             "yards": [[17.7, 0.34, 0.16, "Crossjack"], [11.4, 0.22, 0.1, "Topsail"]],
             "yard_z": [S1("mizzen_crossjack"), None],
             "boom": [12.0, 0.26, 0.16], "gaff": [9.5, 0.22, 0.14]},
  "Bowsprit": {"length": [11.3, 0.58, 0.4], "jib": [10.5, 0.3, 0.18], "flying": [9.0, 0.2, 0.1], "steeve": 27}},
 "ratlines": {"start": 0.9, "stop": 1.3, "step": 0.5, "r": 0.022},
 "bulwark_red": True,
 "profile_top_trim": 0.0,
 "smooth_angle": 50,
 "cull_interior": True,
 "bevel": {"objects": ["DeckFittings", "HullDetails", "Rudder", "Top_", "Cap_", "Crosstrees_"], "width": 0.03,
           "segments": 1, "angle": 50},
}
# ---- deck furniture off the sheet 2 plan ("disp" = plan px: along = plan x, across = plan y, centre line y 7130);
# mapped to keel px by the three mast partners of the plan (mizzen 2960, main 5610, fore 9140)
# spars were written in metres; the generator wants kit mm at 1:78 (kit_scale 0.078, as Victory) - its few
# hard-coded spar sizes (spritsail yard) are in those units too
def _kit(v):
    if isinstance(v, list): return [_kit(x) if not isinstance(x, str) else x for x in v]
    return round(v / 0.078, 1)
for _m, _d in P["masts"].items():
    if _m.startswith("_"): continue
    for _k, _v in _d.items():
        if _k in ("lower", "top", "tgallant", "boom", "gaff", "length", "jib", "flying"): _d[_k] = _kit(_v)
        elif _k == "yards": _d[_k] = [_kit(y) for y in _v]
P["deck_items"] = {
 "_comment": "Sheet 2 'Vista in pianta' (1765 = the starboard half). Plan px of HMS AJAX 02.tif.",
 "map_masts_disp": [[2960, MAST_PX["Mizzen"]], [5610, MAST_PX["Main"]], [9140, MAST_PX["Fore"]]],
 "m_per_disp": M_PX, "centre_x_disp": 7130,
 "gratings": [[3220, 3440, 6975, 7180], [8820, 9100, 6990, 7260], [7790, 7960, 7320, 7560], [6900, 7150, 6990, 7270]],
 "companions": [[8360, 8450, 7060, 7150]],
 "bitts": [[5520, 6880, 7380], [9590, 6880, 7380]],
 "capstan": [4320],
 "wheel": [2770], "wheel_object": True, "wheel_radius": 0.72,
 "chimney": [[8600, 6950]],
 "carronades": [],
 "skids": {"y": [6250, 7600], "x": [7000, 7260], "height": 1.4},
 "boats": [[6150, 7700, 7130, 2.25, 0.95]],
 "hammocks": {"from_px": 215, "to_px": 1215, "width": 0.36, "height": 0.12, "sink": 0.04, "overhang": 0.05,
              "material": "HullBlack"},
 "boat_style": {"outside": "BoatWhite", "inside": "TrimOchre", "band": "HullBlack", "sheer": 0.3, "stern_full": 0.15},
 "casks": [[690, 1.2, 2], [470, -1.1, 2]],
}
# rudder (sheet 2 profile): a narrow head (0.55 m) rising to the counter, the blade widening below the water as
# before (the heel, and so ShipHull.zMin, unchanged); pintle straps 1.6 / 3.0 / 4.4 / 5.8 m under the pivot
P["rudder"] = {"outline": [[0, 0], [0, -7.66], [2.6, -7.66], [1.93, -3.0], [1.0, -1.9], [0.6, -1.1], [0.55, 0]],
             "straps": [1.6, 3.0, 4.4, 5.8], "strap_len": 0.9}
P["hull_details"] = {
 "_comment": "Frigate head (no beakhead bulkhead), one tier of stern windows (sheet 2 'Vista della poppa 1765'), "
             "quarter galleries with a roof and a drop, one stern lantern (part 21).",
 "head": {"platform_z": z2(1480), "figure_up": -0.6, "rails_dz": [0.3, 0.75, 1.2], "figure": "warrior",
          "figure_height": 2.5, "figure_lean": 22, "rails_from_px": 228, "rails_rise": 0.2,
          "rails_end_z": [7.3, 7.7, 8.1], "rails_sag": 0.45},
 "cathead": {"aft_px": 20, "below_rail": 0.25, "angle": 30, "length": 2.0},
 "anchor": {"shank": 3.9, "droop": 38, "stock": 3.4, "arm": 1.55},
 "entry_steps": {"px": kx2(6015), "replaces_row": "Middle"},
 "stern": {"quarter": {"from_z": z2s(1600), "to_z": z2s(1190), "length": 2.3, "out": 0.75, "finial": 0.15, "dome": 0.5,
                       "wrap": 0.3, "tiers": [[z2s(1500), z2s(1190)]], "window_pitch": 0.75},
           "lanterns_x": [0],
           "transom": {"from_z": 5.98, "bulge": 0.4, "crest": 0.45, "walk": 0.25, "open_rail": 0.3,
                       "tiers": [[z2s(1450), z2s(1200), False]], "window_pitch": 1.62,
                       "arch_scrolls": 5, "name_plaque": [0.3, 0.4],
                       "upper_counter": {"z": [z2s(1180), z2s(920)], "wreaths_u": [-0.4, 0.4]}},
           "pier_material": "HullBlack", "trim_material": "Gilt",
           # fine stern (stern_fine.py, MECHANICS.md M13.8), measured on the sheet 2 stern view 1765 (centre line
           # x 13195; x in m from it = (x - 13195) * M_PX) and the side views on sheet 4 ('viste prospettiche',
           # 'vista laterale' of the quarter gallery). Colour code of sheet 2: blank = gold (1765), dots = red,
           # black = black.
           "fine": {
            "_comment": "five lights 3x3 between fluted pilasters (y 1212-1445), sill and cornice; the name frieze "
                        "(y 1490-1580: black, gilt scrolls, oval 'AIAX' plaque); the red counter (to y 1600 and down "
                        "to the rail at 5.98 m) with the rudder chains; above the cornice a red field under an arch "
                        "(top y 1045, ends +-3.2 m at y 1190), the carved panel (blue field, our choice for relief "
                        "contrast: blank on the plan), an open taffrail on stanchions (cap rail y 800, gap ~0.3 m); "
                        "ensign staff (part 20), one lantern on a crane (part 21: glass y 600-690, ~1.4 m aft).",
            "lights": {"z": [z2s(1445), z2s(1212)], "x": [-3.55, 3.55], "n": 5, "pier": 0.3, "panes": [3, 3],
                       "pier_kind": "fluted"},
            "counter": {"z": [5.98, z2s(1600)], "mat": "RoyalRed", "seam": 0.17},
            "frieze": {"z": [z2s(1580), z2s(1490)], "field": "HullBlack",
                       "plaque": {"text": "AIAX", "w": 0.95, "h": 0.34}},
            "panel": {"arch": [z2s(1045), 3.2, z2s(1190)], "under": "RoyalRed", "field": "RoyalBlue"},
            "taffrail": {"cap": [0.18, 0.16], "posts_x": [-2.75, -1.4, 1.4, 2.75]},
            "carving": "ajax1765", "terms_x": 3.72,
            "staff": {"h": 2.5, "r": 0.075, "rake": 6},
            "lanterns": [{"x": 0, "aft": 1.4, "z": z2s(645), "r": 0.27, "h": 0.6}],
            "quarter": {"lights": [[0.14, 0.53], [0.6, 0.97]], "panes": [3, 3], "roof": "scales", "drop": "acanthus",
                        "drop_h": 0.55},
            "chains": {"from_z": 6.4, "to_z": 4.9, "sag": 0.5, "aft": 0.6},
            "gudgeons": [6.06, 4.66, 3.26, 1.86]}},
 "ladders_x": [-1.2, 1.2],
 "well_ladders_x": [-1.2, 1.2],
 "extras": {"pin_rails": ["Fore", "Main", "Mizzen"], "belfry_px": 445, "binnacle_px": 990,
            "skylight": [1060, 26, 1.3], "fife_rails": {"Fore": [1.3, 1.1], "Main": [1.5, 1.3], "Mizzen": [1.1, 0.9]},
            "forecastle_ladders": True},
 "breastwork": {"turned": True, "material": "TrimOchre", "buckets": True},
}
P.update({
 "trim_material": "TrimOchre", "trim_tint": [1.0, 0.86, 0.66],
 "mast_tint": [1.0, 0.86, 0.62],
 "paint": {
  "_comment": "1765 version (sheet 2 legend and notes): bright (varnished) sides, black wales (main wales and the "
              "channel wale), pale-blue painted bulwark friezes on the quarterdeck and forecastle (white scrollwork, "
              "gilt crowns), black cap rail; white stuff below the waterline. Heights at midships, the bands follow "
              "the sheer.",
  "default": "HullOchre", "bottom": "BottomWood", "bottom_above_wl": 0.0,
  "bands": [[4.97, 5.87, "HullBlack"], [7.24, 7.45, "HullBlack"]],
  "upper_bands": [[8.25, 9.02, "HullWhite"], [9.02, 9.6, "HullBlack"]]},
 "props": {"seed": 1767, "groups": 45, "zones": {"well": {"casks": 2, "crates": 1, "coils": 2, "canvas": 1}}},
 "texture_dir": "HMSAjax/textures",
 "texture_overrides": {"deck": "Ajax_Deck", "Plank_04": "Ajax_HullBright", "Plank_02": "Ajax_PaintBlack",
                       "Plank_05": "Ajax_FriezeBlue", "Plank_03": "Ajax_PaintRed", "Plank_01": "Ajax_Bottom",
                       "WoodPlain_01": "Ajax_Wood", "WoodBrown": "Ajax_Fittings",
                       "Sail.002": "Ajax_Canvas"},
})
# ---------------------------------------------------------------------------------------------- measured shapes
# (issue #105). Everything below comes from shape_measured.json (sheet, view and confidence of each value there); the
# generator reads "shape" and the per-mast keys; what the plans do not show stays a formula and is listed in
# shape._formula (printed by build_ship as "[shape] ...").
if SM:
    import math
    def V(o): return o["v"] if isinstance(o, dict) and "v" in o else o
    def pts(o): return [[round(p[0], 1), round(p[1], 3)] for p in V(o)]
    def cv(o):                                          # piecewise-linear lookup on measured [px, z, ...] points
        q = sorted((p[0], p[1]) for p in V(o))
        def f(x):
            if x <= q[0][0]: return q[0][1]
            if x >= q[-1][0]: return q[-1][1]
            for (a, za), (b, zb) in zip(q, q[1:]):
                if a <= x <= b: return za + (zb - za) * (x - a) / (b - a)
        return f
    SH_ = SM["sheer"]; WLm = SM["waterline"]
    DRAG = V(WLm["drag_deg"])
    measured, formula = [], []
    # rail: the quarterdeck bulwark cap, the waist planksheer, the forecastle bulwark cap (steps at the breaks)
    qd, pl, fc = cv(SH_["bulwark_cap_qd"]), cv(SH_["waist_planksheer"]), cv(SH_["bulwark_cap_fc"])
    rail_m = ([p for p in pts(SH_["bulwark_cap_qd"]) if p[0] > 702] + [[701.1, round(qd(701.1), 3)], [695.6, round(pl(695.6), 3)]] +
              [p for p in pts(SH_["waist_planksheer"]) if 476 < p[0] < 694] + [[474.6, round(pl(474.6), 3)], [470.2, round(fc(470.2), 3)]] +
              [p for p in pts(SH_["bulwark_cap_fc"]) if p[0] < 469])
    # upper deck on the centre line: quarterdeck, the waist gangways, forecastle (sheet 2 inboard section)
    deck_m = ([p for p in pts(SH_["upper_deck"]) if p[0] > 780] + pts(SH_["upper_deck_waist_gangway"]) +
              [p for p in pts(SH_["upper_deck"]) if p[0] < 430])
    P["top"]["rail"] = sorted(rail_m); P["top"]["deck"] = sorted(deck_m)
    P["top"]["_comment"] = ("rail = bulwark caps / waist planksheer, deck = upper deck on the centre line, both measured "
                            "(shape_measured.json, keel frame; no parabola added). Well = waist opening, floor = battery deck.")
    measured += ["rail (QD/FC bulwark caps, waist planksheer)", "upper deck line", "battery deck line (well floor)"]
    # paint lines: main wale, channel wale (black); the blue frieze and the black cap rail on the bulwarks. The
    # forecastle frieze is not drawn separately: its lower edge = the forecastle cap - 0.6 m (as the quarterdeck's at the break)
    W0, W1 = SH_["wales"]
    fcap = pts(SH_["bulwark_cap_fc"])
    cap_bot = pts(SH_["paint_bands"][0]["bottom"]) + [[p[0], round(p[1] - 0.07, 3)] for p in fcap]
    cap_top = pts(SH_["paint_bands"][0]["top"]) + fcap
    friz_bot = pts(SH_["paint_bands"][1]["bottom"]) + [[p[0], round(p[1] - 0.6, 3)] for p in fcap]
    formula.append("forecastle frieze lower edge = cap - 0.6 m (not drawn apart)")
    bands = [{"top": pts(W0["top"]), "bottom": pts(W0["bottom"]), "mat": "HullBlack"},
             {"top": pts(W1["top"]), "bottom": pts(W1["bottom"]), "mat": "HullBlack"},
             {"top": cap_bot, "bottom": friz_bot, "mat": "HullWhite", "upper": True},
             {"top": [[p[0], round(p[1] + 0.3, 3)] for p in cap_top], "bottom": cap_bot, "mat": "HullBlack", "upper": True}]
    measured += ["main wale", "channel wale", "QD frieze and cap rail"]
    # ports: lower = the lids' centres (opening = lid less its rim), quarterdeck = the cut openings, forecastle = sills
    lb = SM["ports"]["Lower"]["lid_boxes_px"]
    lw = V(SM["ports"]["Lower"]["size_w"]) or SM["ports"]["Lower"]["size_w"]["est"]
    lh = round(V(SM["ports"]["Lower"]["lid_h"]) - 0.1, 2)
    formula.append(f"lower port opening {lw} x {lh} m (lid less rim; the lids are drawn closed)")
    qb = SM["ports"]["Quarter"]["boxes"]
    up_s = V(SH_["port_sills"]["Upper"]); uw, uh = V(SM["ports"]["Upper"]["size_w"]), V(SM["ports"]["Upper"]["size_h"])
    P["ports"][0].update({"size": [lw, lh], "at": sorted([[round((b[0] + b[1]) / 2, 1), round((b[2] + b[3]) / 2, 3)] for b in lb])})
    P["ports"][1].update({"size": [V(SM["ports"]["Quarter"]["size_w"]), V(SM["ports"]["Quarter"]["size_h"])], "top_margin": 0.05,
                          "at": sorted([[round((b[0] + b[1]) / 2, 1), round((b[2] + b[3]) / 2, 3)] for b in qb])})
    P["ports"][2].update({"size": [uw, uh], "top_margin": 0.05, "at": sorted([[p[0], round(p[1] + uh / 2, 3)] for p in up_s])})
    for r_ in P["ports"][1:]: r_.pop("above_deck", None)
    measured += ["ports: lower 13 (lids), quarterdeck 4, forecastle 2 - places and sizes"]
    # spars (sheet 1 rigged profile + the inboard section for the heels). Rakes are measured to the WL; the hull is
    # built on a level keel and turned by the drag, so to the keel they are rake - drag.
    def mast_from(name, old):
        m = SM["masts"][name]; rk = V(m["rake_deg"]) - DRAG; c = math.cos(math.radians(rk))
        heel = V(m["heel_z"]); cap_top = V(m["cap_top_z"])
        d = dict(old); d["rake"] = round(rk, 2); d["heel_z"] = heel
        d["lower"] = [round((cap_top - heel) / c, 2)] + old["lower"][1:]
        d["top"] = [round(V(m["top"]["len"]) / c, 2)] + old["top"][1:]
        d["tgallant"] = [round(V(m["tgallant"]["len"]) / c, 2)] + old["tgallant"][1:]
        d["yards"] = [[V(y["len"])] + o[1:] for y, o in zip(m["yards"], old["yards"])]
        d["yard_z"] = [V(y["z"]) for y in m["yards"]]
        d["doubling"] = [V(m["doubling_lower"]), V(m.get("doubling_top"))]
        cp = V(m["cap"]); d["cap"] = cp
        if m.get("topmast_cap"): d["topmast_cap"] = V(m["topmast_cap"])
        tp = m["top_platform"]; d["top_platform"] = [V(tp["width"]), V(tp["length"])]
        if V(m.get("crosstrees")): d["crosstrees"] = [V(m["crosstrees"]["width"]), V(m["crosstrees"]["length"])]
        sh = m["shrouds"]; d["shrouds"] = [V(sh["lower"]), V(sh["top"]), V(sh["tgallant"])]
        ch = m["channel"]; d["channel"] = [V(ch["x0_px"]), V(ch["x1_px"]), V(ch["z"]), V(ch["out"])]
        for k_, why in (("top_platform width", tp["width"]), ("cap athwart", None), ("lower dia", m["lower"]["dia"]),
                        ("channel out", ch["out"]), ("backstays", m["backstays"])):
            formula.append(f"{name} {k_}")
        if V(m.get("doubling_top")) is None: formula.append(f"{name} topmast doubling")
        for y in m["yards"]:
            if V(y["z"]) is None: formula.append(f"{name} {y['name']} yard height (drawn lowered)")
        measured.append(f"{name}: heel, rake, lower/top/topgallant, doublings, caps, top, crosstrees, yards, shrouds "
                        f"{d['shrouds']}, channel")
        return d
    _om = json.loads(json.dumps(P["masts"]))          # (kit mm) -> back to metres for the merge
    def _m(v):
        if isinstance(v, list): return [_m(x) if not isinstance(x, str) else x for x in v]
        return round(v * 0.078, 2)
    for nm in ("Fore", "Main", "Mizzen"):
        o = _om[nm]
        o_m = {k: (_m(v) if k in ("lower", "top", "tgallant", "boom", "gaff") else ([_m(y) for y in v] if k == "yards" else v))
               for k, v in o.items()}
        d = mast_from(nm, o_m)
        for k in ("lower", "top", "tgallant"): d[k] = _kit(d[k])
        d["yards"] = [_kit(y) for y in d["yards"]]
        d.pop("boom", None); d.pop("gaff", None)
        P["masts"][nm] = d
    LY = V(SM["mizzen_rig"]["lateen_yard"])
    P["masts"]["Mizzen"]["lateen"] = {"fwd": LY["fwd_end"], "aft": LY["aft_end"], "dia": 0.36}
    formula.append("lateen yard diameter 0.36 m")
    measured.append(f"mizzen lateen yard {LY['len']} m at {LY['angle_deg']} deg (no boom, no gaff)")
    BS = SM["bowsprit"]; st_ = V(BS["steeve_deg"]); heel_ = V(BS["heel"])
    sy_px = 6.0                                         # spritsail yard axis at keel px 6.0 (sheet 1)
    sy_along = round((heel_[0] - sy_px) * 0.04118 / math.cos(math.radians(st_)), 2)
    P["masts"]["Bowsprit"] = {"heel": heel_, "steeve": st_, "length": _kit([V(BS["len"]), V(BS["dia"]), 0.4]),
                              "jib": _kit([V(BS["jibboom"]), 0.3, 0.18]), "flying": None,
                              "sprit_yard": [V(BS["spritsail_yard"]), sy_along]}
    measured.append("bowsprit heel, steeve, length, jibboom, spritsail yard; no flying jibboom")
    # rudder: the drawn outline; pivot where its head enters the counter; straps at the drawn pintles (+ one above the
    # WL, not drawn on the 1765 profile: kept from before)
    RD = SM["rudder"]; piv = V(RD["head_z"]); pint = [6.06] + V(RD["pintles_z"])
    P["rudder"] = {"profile": pts(RD["profile"]), "pivot_z": piv, "straps": [round(piv - z, 3) for z in pint],
                   "strap_len": 0.9}
    P["hull_details"]["stern"]["fine"]["gudgeons"] = pint
    formula.append("upper rudder strap 6.06 m (not on the profile)")
    measured.append("rudder outline, head, pintles")
    HDm = SM["head"]
    P["hull_details"]["head"]["platform_z"] = V(HDm["platform_z"])
    P["hull_details"]["head"]["rails_curves"] = [[[round(a, 1), round(b, 3)] for a, b in r] for r in V(HDm["rails"])]
    P["hull_details"]["cathead"]["tip"] = [V(HDm["cathead"])["x_px"], V(HDm["cathead"])["z"]]
    formula += ["cathead angle 30 deg / length 2.0 m (plan view not read)", "anchor droop (not drawn hanging)"]
    measured += ["head platform, 3 head rails, cathead end"]
    P["deck_spacing"] = V(SM["deck_heights_amidships"]["spacing_gun_upper"])
    # the drawn battery ports sit ~0.85 m (centre) over the battery deck: the shared carriage, scaled to the 12-pdr,
    # stood its bore ~0.2 m higher; 7 % lower carriages keep the bores in the ports ([guns] 0 issues)
    P["gun_height_scale"] = {"Lower": 0.93}
    formula.append("battery carriages 7 % lower (shared gun model vs the drawn port height)")
    P["shape"] = {
     "_comment": "measured shapes (shape_measured.json, issue #105): absolute lines (no parabola), drawn waterline "
                 "with drag (the model is turned by it), deck camber, paint lines. MECHANICS.md M13 / M13.9.",
     "absolute_lines": True,
     "waterline": {"fwd": [V(WLm["x_fwd_px"]), V(WLm["z_fwd"])], "aft": [V(WLm["x_aft_px"]), V(WLm["z_aft"])]},
     "camber": V(SM["deck_camber_m"]),
     "well_floor": pts(SH_["gun_deck"]),
     "bands": bands,
     # the open (hammock) rails on stanchions over the bulwark caps, and the waist rail (sheet 2 1765)
     "open_rails": [pts(SH_["open_rail_qd"]), pts(SH_["open_rail_fc"]), pts(SH_["waist_rail"])],
     "_measured": measured + ["waterline fwd/aft (drag)", "deck camber", "deck spacing gun-upper",
                              "open rails (QD, FC, waist)"],
     "_formula": formula}
# the after body tucked in under the counter (user 2026-12-12, .claude/rules/ships.md "Кожен корабель" item 7 - not a
# loaf): aft of ~55 % of the waterline the side closes in from ~1 m over the water (b: the side at the water 10-16 %
# inside the side at the guns), so the counter stands out over the water; the kit sections themselves (fore body,
# amidships, the lower body) and everything above the taper line (ports, decks, stern) are as before
P["shape"]["section_taper"] = {
    "b":    [[0.0, 0.0], [0.50, 0.0], [0.70, 0.06], [0.84, 0.14], [0.94, 0.17], [1.0, 0.17]],
    "s1":   [[0.0, 0.25], [1.0, 0.25]],
    "from": [[0.0, 0.5], [0.50, 0.5], [0.80, 1.3], [1.0, 1.5]],
    "cap": True}
P["shape"]["_formula"].append("after body tuck under the counter (section_taper b; no body plan in the kit)")
json.dump(P, open(os.path.join(HERE, "build_params.json"), "w", encoding="utf-8"), indent=1, ensure_ascii=False)
print("written; masts", MAST_PX, "port span", SPAN, "rail", rail[:3], "...")
