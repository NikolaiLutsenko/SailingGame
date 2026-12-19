"""Santisima Trinidad: writes build_params.json = the pre-#105 params (build_params_pre105.json, hand-made 2026-12-08)
with every measured shape from shape_measured.json put in their place (issue #105, MECHANICS.md M13.6 / M13.10).

python make_params.py

Keel px of Plans/Previews/sheer_keel.png (0.04118 m/px, bow left); z = m above the keel bottom. The sources (sheet, view,
confidence) of every number are in shape_measured.json; the spars were Victory's until now, the head, catheads and anchors
too - all replaced here. What the plans do not show stays a formula and is listed in shape._formula ([shape] in the log).
"""
import json, os, math, shutil
HERE = os.path.dirname(os.path.abspath(__file__))
PRE = os.path.join(HERE, "build_params_pre105.json")
if not os.path.exists(PRE):
    shutil.copy(os.path.join(HERE, "build_params.json"), PRE)
P = json.load(open(PRE, encoding="utf-8"))
SM = json.load(open(os.path.join(HERE, "shape_measured.json"), encoding="utf-8"))
SK = 0.04118
KIT = 0.078                                   # the generator's spar unit (kit mm at 1:78, as Victory)

def V(o): return o["v"] if isinstance(o, dict) and "v" in o else o
def pts(o): return [[round(p[0], 1), round(p[1], 3)] for p in V(o)]
def cv(o):                                    # piecewise-linear lookup on measured [px, z] points (held at the ends)
    q = sorted((p[0], p[1]) for p in (V(o) if not isinstance(o, list) else o))
    def f(x):
        if x <= q[0][0]: return q[0][1]
        if x >= q[-1][0]: return q[-1][1]
        for (a, za), (b, zb) in zip(q, q[1:]):
            if a <= x <= b: return za + (zb - za) * (x - a) / (b - a)
    return f
def kit(v):
    if isinstance(v, list): return [kit(x) if not isinstance(x, str) else x for x in v]
    return round(v / KIT, 1)

SH_ = SM["sheer"]; WLm = SM["waterline"]
measured, formula = [], []
P["_comment"] = ("Santisima Trinidad (1769, as rebuilt 1795-1805 with four gun decks). Written by make_params.py from "
                 "build_params_pre105.json + shape_measured.json - edit those, not this. Keel px 0.04118 m, bow left; "
                 "heights in m above the keel bottom. See ../NOTES.md and MECHANICS.md M13.6 / M13.10.")

# ---- waterline: the line drawn on the rig profiles (sheets 5/6), 6.95 at the stem / 7.60 at the post (0.74 deg by the
# stern). Picked over the title block's calado medio 7.94 (and its trimmed variant 7.61/8.27): with it the main wale's
# lower edge (7.27 amidships) sits on the water as drawn, and the lower sills keep 1.5 m of freeboard (0.85 m with 7.94).
WF, WA = V(WLm["z_fwd"]), V(WLm["z_aft"])
xf, xa = WLm["x_fwd_px"], WLm["x_aft_px"]
P["waterline_z"] = round(WF + (WA - WF) * (905 - xf) / (xa - xf), 3)    # ~ amidships (the generator recomputes it)
measured.append("waterline fwd/aft (sheets 5/6, trim by the stern)")

# ---- top of the side (sheet 1): forecastle cap rail, waist planksheer, the two quarterdeck steps (scroll at px 940,
# step at px 1030), the poop's solid side; the open rail on stanchions over the poop (shape.open_rails)
R = SH_["rail"]
rail = []
for k in ("forecastle", "waist", "quarterdeck_fwd_step", "quarterdeck", "poop"):
    rail += pts(R[k])
P["top"]["rail"] = sorted(rail)
P["top"]["bow_z"] = rail[0][1]
# ---- top deck: the 4th deck (castillo / passamanos / alcazar) on the centre line, sheet 2, and the poop (toldilla)
# aft of the rail's step at px 1310 (its trace starts under the quarterdeck at px 1171, inside the cabins)
ud, tol = pts(SH_["upper_deck"]), pts(SH_["decks_all"]["toldilla (poop)"])
fud, ftol = cv(ud), cv(tol)
deck = [p for p in ud if p[0] <= 1305] + [[1308.0, round(fud(1308), 3)], [1312.0, round(ftol(1312), 3)]] + \
       [p for p in tol if p[0] >= 1321]
P["top"]["deck"] = sorted(deck)
P["top"]["well"]["gangway_gun_row"] = "Quarter"  # fourth battery along the open gangways above the well
P["top"]["_comment"] = ("rail = top of the side, deck = 4th deck / poop on the centre line, both measured "
                        "(shape_measured.json; no parabola added). Well = foso del combes (Plano 3), its floor = 3rd battery deck.")
measured += ["rail (forecastle, waist, quarterdeck steps at px 940 / 1030, poop)", "4th deck and poop lines",
             "3rd battery deck (well floor)", "poop open rail"]

# ---- ports (sheet 1): centres of the openings, sills on their own curves; the openings the trace missed (a closed lid
# drawn at Middle px 343, a port hidden by the main chains at Middle px 1215, a closed port drawn at Upper px 695)
PS = SH_["port_sills"]; PO = SM["ports"]
extra = {"Lower": [], "Middle": [343.0, 1215.0], "Upper": [695.0], "Quarter": []}
for row in P["ports"]:
    nm = row["row"]; w, h = V(PO[nm]["size_w"]), V(PO[nm]["size_h"]); sill = cv(PS[nm])
    xs = sorted(V(PO[nm]["x_list_px"]) + extra[nm])
    row["size"] = [w, h]; row["count"] = len(xs); row["from_px"] = round(xs[0], 1); row["to_px"] = round(xs[-1], 1)
    row["at"] = [[round(x, 1), round(sill(x) + h / 2, 3)] for x in xs]
    row["z"] = round(sill(905) + h / 2, 3)
    if nm == "Quarter": row["top_margin"] = 0.05          # (just under the cap rail in the waist)
measured.append("ports: 16 / 16 / 16 / 14 a side, places, sills and sizes")
formula.append("small bow ports (Lower px 242, Upper px 249) left out")

# ---- paint, scheme A '1805' (user's choice; _PaintResearch/paint_schemes.json): black hull, a red strake along every
# port row (port height + 0.15 m, following the sills), a 5 cm white fillet over and under each red strake. The black
# wales between need no band (default colour). Each edge = the row's sill curve carried to the hull's ends by the
# wale under it (the sills stop at the end ports).
W = SH_["wales"]["v"]
guides = {"Lower": cv(W[0]["top"]), "Middle": cv(W[1]["top"]), "Upper": cv(W[2]["top"]), "Quarter": cv(W[3]["bottom"])}
Z_COMMON_EST = 14.95       # lowest rail base 15.12 - 0.15: shell bands must stay under it (MECHANICS M13.8 trap);
                           # the Quarter strake goes on above it as a bulwark ("upper") band
SAMPLE = [229 + i * 50 for i in range(28)] + [1577]
bands = []
for row in P["ports"]:
    nm = row["row"]; h = row["size"][1]; sill = cv(PS[nm]); g = guides[nm]
    sx = [p[0] for p in V(PS[nm])]; lo_, hi_ = min(sx), max(sx)
    d_lo, d_hi = sill(lo_) - g(lo_), sill(hi_) - g(hi_)
    def edge(px, off, sill=sill, g=g, lo_=lo_, hi_=hi_, d_lo=d_lo, d_hi=d_hi):
        d = d_lo if px < lo_ else d_hi if px > hi_ else sill(px) - g(px)
        return round(g(px) + d + off, 3)
    def line(off): return [[px, edge(px, off)] for px in SAMPLE]
    bands.append({"bottom": line(-0.125), "top": line(-0.075), "mat": "HullWhite"})
    if nm != "Quarter":
        bands.append({"bottom": line(-0.075), "top": line(h + 0.075), "mat": "HullRed"})
        bands.append({"bottom": line(h + 0.075), "top": line(h + 0.125), "mat": "HullWhite"})
    else:
        # the shell's part up to the common rows, then the bulwark band (base levels = heights at the base line)
        mid = edge(905, 0.0); sh_ = Z_COMMON_EST - 0.03 - mid
        bands.append({"bottom": line(-0.075), "top": line(sh_), "mat": "HullRed"})
        bands.append({"bottom": line(sh_), "top": line(h + 0.075), "mat": "HullRed", "upper": True})
        bands.append({"bottom": line(h + 0.075), "top": line(h + 0.125), "mat": "HullWhite", "upper": True})
P["paint"] = {
    "_comment": "Scheme A '1805' (issue #105, user's choice): black #1E1D1B hull, red #9E3A26 strakes only along the 4 port "
                "rows, white #DCD4BF 5 cm fillets above and below each; black lids outside, red inside; unpainted bottom "
                "0.2 m above the drawn waterline. Lines: shape.bands (each edge its own curve).",
    "default": "HullBlack", "bottom": "BottomWood", "bottom_above_wl": 0.2, "bands": []}
P["band_material"] = "HullRed"
measured.append("paint strakes on the port sills (scheme A 1805)")

# ---- masts (sheet 2: step, heel, rake to the keel; sheets 5/6: heights of tops, caps, crosstrees, trucks and the set
# yards; sheet 4: yard lengths between the yard-arm ticks, top/crosstree plans, mast diameters). The mast lengths are
# taken between the measured heights (so caps, tops, crosstrees and trucks sit where the rigged profile has them);
# sheet 4's own lengths differ by <= 1.1 m except the main topgallant (18.25 drawn, 16.26 between crosstrees and truck).
OLD = json.loads(json.dumps(P["masts"]))
def mast(name):
    m = SM["masts"][name]; o = OLD[name]; hz = m["heights_z"]
    rake = V(m["rake_deg"]); c = math.cos(math.radians(rake))
    cap_top, top_pl, xt, tcap, truck = hz["lower_cap_top"], hz["top_platform"], hz["crosstrees"], hz["topmast_cap_top"], hz["truck"]
    L1 = V(m["lower"]["len"])
    heel = V(m["heel_z"])
    if abs(cap_top - heel - L1) > 0.5:          # fore: sheet 4 length 37.5 with sheet 2 heel 2.9 tops out 0.95 m under
        heel = round(cap_top - L1, 2)           # the rigged profile's cap: the (unseen) heel gives way
        formula.append(f"{name} heel {heel} m = cap top {cap_top} - sheet 4 length {L1} (sheet 2 step {V(m['heel_z'])})")
    else:
        L1 = round(cap_top - heel, 2)
    dia = V(m["lower"]["dia"]); r_ = o["lower"][2] / o["lower"][1]
    d = {"x_px": V(m["x_px"]), "heel_z": heel, "rake": rake,
         "lower": [round(L1 / c / KIT, 1), kit(dia), kit(dia * r_)],
         "top": [kit((tcap - top_pl) / c)] + o["top"][1:],
         "tgallant": [kit((truck - xt) / c)] + o["tgallant"][1:],
         "yards": [[kit(V(y["len"]))] + oy[1:3] + [y["name"]] for y, oy in zip(m["yards"], o["yards"])],
         "yard_z": [V(y["z"]) for y in m["yards"]],
         "doubling": [V(m["doubling_lower"]), V(m["doubling_top"])],
         "cap": V(m["cap"]), "topmast_cap": m["cap"]["topmast_cap"],
         "top_platform": [V(m["top_platform"]["width"]), V(m["top_platform"]["length"])],
         "crosstrees": [V(m["crosstrees"]["width"]), V(m["crosstrees"]["length"])],
         "shrouds": [V(m["shrouds"]["lower"]), V(m["shrouds"]["top"]), V(m["shrouds"]["tgallant"])],
         "channel": [V(m["channel"]["x0_px"]), V(m["channel"]["x1_px"]), V(m["channel"]["z"]), V(m["channel"]["out"])]}
    formula.extend([f"{name} cap athwart", f"{name} top/topgallant mast and yard diameters", f"{name} backstays"])
    measured.append(f"{name}: heel, rake, lower/top/topgallant, doublings, caps, top, crosstrees, {len(d['yards'])} yards "
                    f"(heights + lengths), shrouds {d['shrouds']}, channel")
    return d
for nm in ("Fore", "Main", "Mizzen"):
    P["masts"][nm] = mast(nm)
MR = SM["mizzen_rig"]
P["masts"]["Mizzen"].update({
    "boom": [kit(V(MR["boom_len"]))] + OLD["Mizzen"]["boom"][1:], "boom_z": V(MR["boom_z"]),
    "gaff": [kit(V(MR["gaff_len"]))] + OLD["Mizzen"]["gaff"][1:], "gaff_z": V(MR["gaff_z"]),
    "gaff_angle": V(MR["gaff_angle_deg"])})
measured.append("mizzen boom 16.55 m at 18.9, gaff 13.49 m, throat 30.5, 44 deg")
formula.append("mizzen royal yard (sheet 4 draws a 12.14 m yard, sheet 6 does not set it) left out")
BS = SM["bowsprit"]; st_ = V(BS["steeve_deg"]); heel_ = V(BS["heel"])
sy_px = -63.0                                          # spritsail yard centre on sheet 6 (px), hung under the bowsprit
sy_along = round((heel_[0] - sy_px) * SK / math.cos(math.radians(st_)), 2)
P["masts"]["Bowsprit"] = {"heel": heel_, "steeve": st_, "length": kit([V(BS["len"]), V(BS["dia"]), 0.75]),
                          "jib": kit([V(BS["jibboom"]), 0.47, 0.31]), "flying": None,
                          "sprit_yard": [V(BS["spritsail_yard"]), sy_along]}
P["masts"]["_comment"] = ("Measured (issue #105): sheet 2 steps/heels/rakes, sheets 5/6 heights of tops, caps, crosstrees, "
                          "trucks and set yards, sheet 4 yard lengths, top and crosstree plans. Spars stored as kit mm at "
                          "1:78 (the generator's unit); yard_z, boom_z, gaff_z in metres above the keel bottom.")
measured.append("bowsprit heel, steeve 28.5, length 22.3, jibboom 26.3, spritsail yard 22.0; no flying jibboom")
formula += ["sprit topsail yard 15.77 m (sheet 4/6) - the generator has no such yard",
            "jibboom heel at 0.7 of the bowsprit (generator)", "spar diameters except the lower masts and bowsprit"]

# ---- rudder (sheet 1): the drawn outline, the head entering the counter at z ~10.6
RD = SM["rudder"]["profile"]["v"]
P["rudder"] = {"profile": [[round(a, 1), round(b, 3)] for a, b in RD["aft_edge"] + list(reversed(RD["fore_edge"]))],
               "pivot_z": 10.6}
measured.append("rudder outline (sheet 1), head at the counter 10.6")
formula.append("rudder pintle straps (drawn, not read)")

# ---- head (sheet 1/3): head rails, platform, cathead end; anchors (sheet 8)
HDm = SM["head"]; HD = P["hull_details"]
HD["_comment"] = ("Head, catheads/anchors, channels, entry steps measured on sheets 1/3/8 (issue #105); stern galleries "
                  "as before (Plano 2 stpopa, 4 tiers).")
HD["head"]["platform_z"] = V(HDm["platform_z"])
HD["head"]["rails_curves"] = [[[round(a, 1), round(b, 3)] for a, b in r] for r in V(HDm["rails"])]
ca = HDm["cathead"]
HD["cathead"].update({"tip": [V(ca["x_px"]), V(ca["z"])], "angle": round(90 - V(ca["plan_angle_from_centreline_deg"]), 1),
                      "length": round(V(ca["outboard_len"]) + 0.6, 2)})
an = V(HDm["anchor"])
HD["anchor"].update({"stock": an["stock_len"], "shank": an["shank_len_est"], "arm": round(0.4 * an["shank_len_est"], 2)})
# entry: sheet 1 draws a ladder of steps up the side at px ~912 (between Middle ports 894 and 973) to the rail, no
# entry port hood (that was Victory's)
HD["entry_steps"] = {"px": 912, "replaces_row": "none"}
HD.pop("entry_port", None)
# the 1795 rebuild has a round bow (sheet 1: the forecastle side runs on to the stem, the head rails meet it): no
# beakhead bulkhead with arches (that was Victory's)
HD["head"].pop("bulkhead_arches", None)
measured += ["head rails (3 curves), head platform, cathead end, cathead plan angle and outboard length",
             "anchor stock (sheet 8)", "entry ladder px 912, no entry port"]
formula += ["anchor shank 5.9 m (ruler, low) and arm 0.4 x shank", "anchor droop 38 deg", "cathead elevation",
            "figure (a crowned lion on the plan; the generator's figure)", "beakhead bulkhead arches (Victory-style)",
            "fenders (model photos)"]
# the drawn 3rd-battery (in the well) and quarterdeck/forecastle ports sit lower over their decks than the shared gun's
# bore: 22 % lower carriages keep the bores in the ports ([guns] 0 issues)
P["gun_height_scale"] = {"Upper": 0.78, "Quarter": 0.78}
formula.append("carriages of the Upper/Quarter rows 22 % lower (shared gun model vs the drawn port heights)")

P["deck_spacing"] = round(V(SM["deck_heights_amidships"]["upper"]) - V(SM["deck_heights_amidships"]["upper_3"]), 2)
P["shape"] = {
    "_comment": "measured shapes (shape_measured.json, issue #105): absolute lines (no parabola), drawn waterline with trim "
                "(the model is turned by it), deck camber (estimate), paint lines. MECHANICS.md M13.6 / M13.10.",
    "absolute_lines": True,
    "waterline": {"fwd": [xf, WF], "aft": [xa, WA]},
    "camber": SM["deck_camber_m"]["est"],
    "well_floor": pts(SH_["decks_all"]["3rd battery (12-pdr)"]),
    "bands": bands,
    "open_rails": [pts(R["poop_open_rail"])],
    "_measured": measured + ["deck spacing 3rd-4th"],
    "_formula": formula + ["deck camber 0.3 m (period practice, not on the plans)"]}
# 2026-12-18 (#231), four men at the wheel: no props where they stand; the wheel 1440 -> 1458 (0.8 m aft, the forward pair
# stood in the mizzen fife rail); the boom 0.3 m over the measured 18.9 m (its confidence is medium): the wheel of the
# game's one size (0.80 m) turned its handles through it
P["deck_items"]["wheel"] = [1458]
P["deck_items"]["helm_clear"] = [1.8, 1.4]
P["masts"]["Mizzen"]["boom_z"] = round(V(MR["boom_z"]) + 0.3, 2)
json.dump(P, open(os.path.join(HERE, "build_params.json"), "w", encoding="utf-8"), indent=1, ensure_ascii=False)
print("written: WL", WF, WA, "| masts", {k: (P["masts"][k]["heel_z"], P["masts"][k]["lower"][0]) for k in ("Fore", "Main", "Mizzen")},
      "| ports", [r["count"] for r in P["ports"]], "| measured", len(measured), "formula", len(formula))
