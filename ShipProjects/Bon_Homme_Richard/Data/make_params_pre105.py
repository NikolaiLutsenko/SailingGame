"""Bon Homme Richard: build_params.json from params_plan.json (heights as measured on the kit plans) - MECHANICS.md M13.8.

python ShipProjects/Bon_Homme_Richard/Data/make_params.py

2026-12-12 (user: "very tall, clumsy, very high sides"): the kit's upper works are lowered by zmap.py (forecastle and
quarterdeck 11.5 -> 10.8 m, waist rail 13.7 -> 12.25 m above the keel bottom), the ship floats at her historical
19 ft draught (5.45 -> 5.8 m), the sheer follows the plan (rail exactly as drawn, the parabola no longer added on top of it; ports and deck 0.35 m
at the ends of the port run), and the side gets a
period paint scheme (black wales, ochre band along the 12-pdr ports, red frieze under the rail, ivory boot-top).
Every absolute keel height of params_plan.json goes through zmap; relative ones (above_deck, below_rail, *_dz) do not."""
import json, os, sys, copy
HERE = os.path.dirname(os.path.abspath(__file__))
sys.path.insert(0, HERE)
from zmap import zmap

P = json.load(open(os.path.join(HERE, "params_plan.json"), encoding="utf-8"))
Q = copy.deepcopy(P)
GUN_DECK = P["top"]["deck"][0][1] - P["top"]["well"]["lift"]          # 12-pdr deck, 8.85 m: below the map's knee

# sheer: build_ship adds SHEER * ((px - MID) / HALF)^2 to the rail, deck and port lines (MID/HALF = the port run).
# The rail is measured off the plan with its sheer in it, so the parabola is taken off first (as HMS Ajax's
# make_params.py): the model's rail = the plan's rail (lowered by zmap). 0.35 m = the plan's port row (sheet 1: the
# end ports stand 0.29 m (bow) and 0.40 m (stern) over the lowest ones, which are at px ~730-880, about the middle).
SHEER = 0.35
_lo = min(r["from_px"] for r in P["ports"]); _hi = max(r["to_px"] for r in P["ports"])
MID, HALF = (_lo + _hi) / 2, (_hi - _lo) / 2
def sheer(px): return SHEER * ((px - MID) / HALF) ** 2
T = Q["top"]
T["bow_z"] = zmap(P["top"]["bow_z"]); T["taffrail_z"] = zmap(P["top"]["taffrail_z"])
T["rail"] = [[x, round(zmap(z) - sheer(x), 3)] for x, z in P["top"]["rail"]]
T["deck"] = [[x, round(zmap(z), 3)] for x, z in P["top"]["deck"]]   # flat + the parabola = the plan's port-row sheer
T["well"]["lift"] = round(T["deck"][0][1] - GUN_DECK, 3)
T["_comment"] = ("rail = top of the planked side from sheet 1, deck = forecastle, gangways and quarterdeck, both lowered by "
                 "zmap.py (deck 11.5 -> 10.8, waist rail 13.7 -> 12.25 m); well = the open waist over the 12-pdr gun deck "
                 "(8.85 m, as drawn)")
Q["deck_below_rail"] = round(zmap(13.7) - zmap(11.5), 3)
for r in Q["ports"]:
    r["z"] = round(zmap(r["z"]), 3)
    if "above_deck" in r: r["above_deck"] = {"Forecastle": 0.9, "Quarter": 0.8}[r["row"]]   # 9-pdr ports: sill 0.5-0.6 m over the deck, >= 0.2 m under the rail
SN = Q["stern"]
SN["counter"] = [[round(zmap(z), 3), x] for z, x in P["stern"]["counter"]]
SN["transom_from_z"] = [round(zmap(z), 3) for z in P["stern"]["transom_from_z"]]
HD = Q["hull_details"]
HD["head"]["platform_z"] = round(zmap(P["hull_details"]["head"]["platform_z"]), 3)
qg = HD["stern"]["quarter"]
for k in ("from_z", "to_z"): qg[k] = round(zmap(qg[k]), 3)
qg["tiers"] = [[round(zmap(a), 3), round(zmap(b), 3)] for a, b in qg["tiers"]]
tr = HD["stern"]["transom"]
tr["from_z"] = round(zmap(tr["from_z"]), 3)
tr["tiers"] = [[round(zmap(t[0]), 3), round(zmap(t[1]), 3)] + t[2:] for t in tr["tiers"]]
tr["cartouche"]["z"] = [round(zmap(z), 3) for z in tr["cartouche"]["z"]]
# fine stern (stern_fine.py, MECHANICS.md M13.8) from sheet 2 'vista da poppa' (130) and detail 158, heights from the
# side view (sheet 1: quarter-gallery lights 10.3-12.0 m, sill 10.05, cornice 12.35, counter down to 8.0, taffrail 14.6;
# the stern view's own vertical scale is ~0.0187 m/px against 0.0225 across) - plan heights, lowered by zmap like the rest.
# Across: x = (tif x - 356) * 0.0225 m, times 0.69: the model's transom is 3.18 m half-wide at the lights (the plan's
# flat transom ~4.6 m), so the layout keeps its proportions to the transom. Paint: rails and mouldings ivory (note 12), the cartouche gilt (note 22), blue
# fields (notes 143: 'blu nelle zone tratteggiate'), the counter walnut (135); a metal name board (134).
Z = lambda z: round(zmap(z), 3)
tr["from_z"] = 8.45
tr["open_rail"] = 0.4                                      # the open taffrail between the lantern posts (plan 0.65 m)
HD["stern"]["fine"] = {
    "_comment": "one light 3x3 each side (x 3.1-4.3 m) between turned colonnettes (75), the gilt cartouche of "
                "C-scrolls on a blue field between them, a scroll-ended name board (134) under the sill, the walnut "
                "counter with the rudder chains; balustraded taffrail, two lanterns on posts (28); quarter galleries: "
                "two lights 3x3 each, rounded bottom as drawn (no drop).",
    "frame_material": "TrimIvory", "bar_material": "HullBlack", "carving_material": "Gilt",
    "lights": {"z": [Z(10.4), Z(12.0)], "spans_x": [[-2.9, -2.17], [2.17, 2.9]], "piers_x": [-3.0, -2.06, 2.06, 3.0],
               "pier": 0.2, "panes": [3, 3], "pier_kind": "column"},
    "counter": {"z": [8.45, 9.12], "mat": "HullBlack", "seam": 0.22},
    "frieze": {"z": [9.12, 9.95], "field": "HullBlack", "scrolls": False},
    "cartouche": {"x": [1.38, 1.94], "z": [Z(10.3), Z(11.95)], "field": "RoyalBlue"},
    "name_board": {"z": 9.5, "w": 3.6, "h": 0.42, "text": "Bon Homme Richard", "field": "PortBlack"},
    "taffrail": {"kind": "balusters", "pitch": 0.3, "cap": [0.18, 0.14], "mat": "TrimIvory"},
    "carving": "bhr1779",
    "lanterns": [{"x": -1.75, "post": 0.6, "r": 0.3, "h": 0.85}, {"x": 1.75, "post": 0.6, "r": 0.3, "h": 0.85}],
    "quarter": {"lights": [[0.14, 0.53], [0.6, 0.97]], "panes": [3, 3]},
    "chains": {"from_z": 8.7, "to_z": 6.1, "sag": 0.5, "aft": 0.6},
    "gudgeons": [5.2, 3.6, 1.9]}
# pintle straps on the rudder (sheet 1: 5.2, 3.6 and 1.9 m above the keel; the pivot is 3 m over the water)
Q["rudder"] = {"straps": [round(5.8 + 3.0 - z, 2) for z in (5.2, 3.6, 1.9)], "strap_len": 0.9}
for m in Q["masts"].values():
    if isinstance(m, dict) and "heel_z" in m: m["heel_z"] = round(zmap(m["heel_z"]), 3)

# afloat at 19 ft (Wikipedia "draught 19 ft"): 5.45 -> 5.8 m; the lower (18-pdr) port sills 1.65 m over the water
Q["waterline_z"] = 5.8
# the plan's sheer (0.25 -> 0.35 m: the port row; the rail no longer gets it twice)
Q["sheer"] = SHEER
# paint (heights at midships, the bands follow the sheer). Gilkerson / NavSource: black sides; Boudriot: black and red;
# kit notes + model photo: dark walnut with a light band along the 12-pdr ports. Reference/ and NOTES.md.
Q["paint"] = {
    "_comment": "Dark walnut sides (HullBlack, BHR_Walnut) with black-painted wales (PortBlack): main wale under "
                "the 18-pdr ports, a middle wale under the 12-pdr band, the channel wale under the frieze; a pale ochre band "
                "along the 12-pdr ports (kit photo); a narrow red frieze under the rail (Boudriot: black and red); ivory bottom "
                "showing 0.3 m above the water as a boot-top. Heights in m above the keel bottom at midships.",
    "default": "HullBlack", "bottom": "HullWhite", "bottom_above_wl": 0.3,
    "bands": [[6.45, 7.2, "PortBlack"],           # main wales (two strakes), painted black
              [8.3, 8.62, "PortBlack"],           # middle wale under the 12-pdr band
              [9.32, 10.4, "HullOchre"],          # ochre band along the 12-pdr ports (9.51-10.21)
              [10.4, 10.52, "BottomWood"],        # moulding over it
              [11.2, 11.45, "PortBlack"],         # channel wale (the channels sit 0.8 m under the rail)
              [11.55, 11.95, "PortLidRed"]],      # narrow red frieze under the rail
    # (the shell's common rows end 0.15 m under the lowest rail base, 11.98 m: no band edge of "bands" may lie above it,
    # or the rows fold and the solidified shell explodes)
    "upper_bands": [[11.95, 12.3, "PortLidRed"], [12.3, 13.5, "BottomWood"]],   # raised forecastle / quarterdeck bulwarks: dark
}
json.dump(Q, open(os.path.join(HERE, "build_params.json"), "w", encoding="utf-8"), indent=1, ensure_ascii=False)
print("[params] deck", T["deck"][0][1], "rail mid", zmap(13.7), "lift", T["well"]["lift"], "WL", Q["waterline_z"],
      "ports", [(r["row"], r["z"]) for r in Q["ports"]])
