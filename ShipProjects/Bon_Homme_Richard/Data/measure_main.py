"""Bon Homme Richard: shapes measured on the kit plans -> Data/shape_measured.json (issue #105, 2026-12-12).

python ShipProjects/Bon_Homme_Richard/Data/measure_main.py

Sources: Plans/1.tif (sheet 1, side view with rig), 2.tif (sheet 2: longitudinal section, section A-A, top views of
the tops), 3.tif (sheet 3: 'schema alberatura' = kit spar lengths in cm). Full TIF px, 0.0225 m/px (NOTES.md).
Conventions (as build_params.json): x_px = keel px = (X_full - 1110) * 0.0225 / 0.04118 (bow left);
z = m above the keel bottom, measured from the drawn keel-bottom line at the same X (the scan is turned 0.16 deg:
keel bottom and waterline both fall 0.0028 px/px aft; KB(X) = 2645 + 0.0028 (X - 2300));
x_m = m forward of the stern post at the keel (full X 3375). Heights are AS DRAWN (no zmap.py).
Helpers: measure_lib.py, measure_trace.py, measure_lines.py, measure_ports.py; checks: measure_tiles.py,
measure_tile_local.py, measure_stitch_compare.py, measure_circles.py; crops: measure_crop.py."""
import json, os
from PIL import Image, ImageDraw
from measure_lib import ROOT, HERE, M_PX, K, kx, sheet, vprofile
from measure_lines import LINES, get
from measure_ports import UPPER_X0, port_rows
KB = lambda X: 2645 + 0.0028 * (X - 2300)
def z(X, Y): return round((KB(X) - Y) * M_PX, 3)
def xp(X): return round(kx(X), 1)
def xm(X): return round((3375 - X) * M_PX, 2)
def V(v, src, conf="high", **kw): d = {"v": v, "src": src, "conf": conf}; d.update(kw); return d
KIT = 0.0808                                  # m per kit mm (build_params kit_scale)
def kit(cm): return round(cm * 10 * KIT, 2)
S1 = "sheet 1 (1.tif) side view"
DRAW = []                                     # (kind, data, colour) for the overlay

def sample(pts, n=14):
    if len(pts) <= n: idx = range(len(pts))
    else: idx = [round(i * (len(pts) - 1) / (n - 1)) for i in range(n)]
    return [pts[i] for i in idx]
def line(name, n=14):
    p = get(name); s = sample(p, n); DRAW.append(("line", p, name))
    return [[xp(X), z(X, Y)] for X, Y in s], [[xm(X), z(X, Y)] for X, Y in s]

out = {"ship": "BonHommeRichard", "date": "2026-12-12", "issue": 105,
       "scale": {"m_per_px_side": 0.04118, "m_per_px_full_tif": M_PX, "kit_m_per_mm": KIT,
                 "x_px": "keel px = (X_full - 1110) * 0.54638 (build_params x_px / masts.x_px / ports.from_px)",
                 "z": "m above the drawn keel bottom at the same X (scan turned 0.16 deg corrected), as drawn - no zmap",
                 "x_m": "m forward of the stern post at the keel (full X 3375)",
                 "sheets": {"1": "1.tif: side view with rig + top plans of the tops (upper left) - primary source",
                            "2": "2.tif: longitudinal section (top), sections A-A / B-B, bow/stern views, deck plan",
                            "3": "3.tif: bulkheads B01-B12, keel pieces, 'schema alberatura' (spar lengths in kit cm)",
                            "4": "4.tif: assembly (perspective, not measurable)",
                            "sheet_a..d.png": "stitched from the BMP tiles a_*.bmp..: NOT used for numbers, see stitching"}},
       "stitching": V(None, "measure_tiles.py / measure_tile_local.py / measure_stitch_compare.py / measure_circles.py",
                      notes=["1.tif = the BMP tiles a_01..a_18 placed rigidly (inside a tile the offset is constant within 2 px); "
                             "seams: vertical at X 740, 1480, 2230, 2976, 3720, horizontal at Y 1036-1047 (white gap) and ~2080 "
                             "(row 3 starts at Y 2079-2083); horizontal lines run on across the vertical seams within 1 px.",
                             "Drawn circles (gun muzzles, callout rings) are round (h/w 0.98-1.02): no vertical stretch in 1.tif.",
                             "sheet_a.png differs from 1.tif by tile: up to 10 preview px (= ~21 TIF px, 0.47 m) vertically "
                             "between tile rows (rig above Y 1037 i.e. z > 36 m; and rows 2/3 on the bow side), and the tile columns "
                             "of its top row sit at different heights (dy +2..+11 preview px) - sheet_a is the less consistent "
                             "stitch, heights here are from 1.tif. NOTES.md 'keel->rail 14.2 m on both' still holds (hull rows).",
                             "Kit spar schema (sheet 3) vs sheet 1: yards agree (main topsail 740 px both), but the topmasts on "
                             "sheet 1 are 1.1-1.6 m and the topgallants 0.6-1.0 m longer than the schema sticks (also those not "
                             "crossing a seam) - the kit drawing itself, not the scan."])}

# ---------------- waterline
wl = get("waterline"); DRAW.append(("line", wl, "waterline"))
zs = [z(X, Y) for X, Y in wl]
out["waterline"] = {"z_fwd": V(z(*wl[0]), S1 + ": straight drawn line (fits 97% along 1450 px), label 72 'Linea di galleggiamento'"),
                    "z_aft": V(z(*wl[-1]), S1 + ": same line"),
                    "x_fwd_px": V(xp(wl[0][0]), S1 + ": WL meets the stem (make_outlines FRONT)", "med"),
                    "x_aft_px": V(xp(wl[-1][0]), S1 + ": WL meets the stern post (line A of the rudder band)", "med"),
                    "z_mean": V(round(sum(zs) / len(zs), 2), "level: no trim drawn (keel drawn level too)"),
                    "length_m": V(round((wl[-1][0] - wl[0][0]) * M_PX, 2), "LWL as drawn"),
                    "model": "build_params waterline_z 5.8 (19 ft, Wikipedia; deliberately deeper than the kit's 5.41)"}

# ---------------- sheer lines
sh = {}; shm = {}
NAMES = {"rail_open": "top line of the side = light rail ('Listello tiglio 3x3') on stanchions over the waist; in the waist "
                      "the band between it and rail_cap is open (far-side red bulwark seen through, 'Verniciare in rosso opaco')",
         "rail_cap": "thick double line = top of the planked side in the waist (section A-A: bulwark top 1.62 m over the deck; "
                     "entry port 1.69 m), runs on fore and aft as a moulding",
         "fc_bulwark": "forecastle bulwark top (forward of the forecastle break kx ~560)",
         "qd_bulwark": "quarterdeck bulwark top (aft of the break kx ~966), stanchions above it"}
for n in ("rail_open", "rail_cap", "fc_bulwark", "qd_bulwark"):
    a, b = line(n); sh[n] = V(a, S1 + ": traced line (measure_lines.py) - " + NAMES[n], "high" if n != "fc_bulwark" else "med")
    shm[n] = b
sh["rail"] = V(sh["rail_open"]["v"], "= rail_open (top of the side as drawn incl. the open waist rail); the planked waist "
               "side ends at rail_cap", "high")
out["sheer"] = sh
# wales / strakes drawn as pairs of lines ('86: listelli 2x2 vernic. marrone scuro')
wales = []
for nm, t, bb, src in (("upper_wale (over the 12-pdr ports)", "upper_wale_t", "upper_wale_b", "pair of lines 0.2 m apart over the 12-pdr port frames"),
                       ("middle_wale (under the 12-pdr ports)", "middle_wale_t", "middle_wale_b", "pair under the 12-pdr sills"),
                       ("main_wale", "main_wale_t", "main_wale_b", "pair 0.2 m apart, 0.85 m over the WL amidships")):
    ta, tm = line(t); ba, bm = line(bb)
    wales.append({"name": nm, "top": ta, "bottom": ba, "top_m": tm, "bottom_m": bm, "src": S1 + ": traced, " + src,
                  "conf": "med", "note": "which strakes the kit paints dark (86: 2x2 mm strips, dark brown) is not "
                  "marked line by line; these are the paired lines that run the whole length"})
out["sheer"]["wales"] = wales

# ---------------- ports
up = []
for x0 in UPPER_X0:
    t, bar, s = port_rows(x0); X = x0 + 21
    up.append({"x_px": xp(X), "x_m": xm(X), "frame_top": z(X, t), "opening_top": z(X, bar), "sill": z(X, s)})
    DRAW.append(("box", (x0, t, x0 + 42, s), "port")); DRAW.append(("hl", (x0, bar, x0 + 42), "bar"))
out["sheer"]["port_sills"] = {"Upper": V([[p["x_px"], p["sill"]] for p in up], S1 + ": bottom bar of each drawn port (measure_ports.py)")}
lower = [(3039, 3081, 2290, 2328), (3173, 3215, 2275, 2320), (3298, 3338, 2262, 2310)]
for a_, b_, t_, s_ in lower: DRAW.append(("box", (a_, t_, b_, s_), "lid"))
fc = [(1775, 1803, 2037, 2063), (1970, 2000, 2040, 2066)]
qd = [(3033, 3075, 2064, 2124, 2092), (3361, 3402, 2047, 2110, 2079)]
for a_, b_, t_, s_ in fc: DRAW.append(("box", (a_, t_, b_, s_), "fc"))
for a_, b_, t_, s_, _ in qd: DRAW.append(("box", (a_, t_, b_, s_), "qd"))
out["sheer"]["port_sills"]["Lower"] = V([[xp((a_ + b_) / 2), z((a_ + b_) / 2, s_)] for a_, b_, t_, s_ in lower], S1 + ": closed lids (hinges drawn), bottom edge", "med")
out["sheer"]["port_sills"]["Forecastle"] = V([[xp((a_ + b_) / 2), z((a_ + b_) / 2, s_)] for a_, b_, t_, s_ in fc], S1 + ": small square ports with a round muzzle between the fore deadeyes", "med")
out["sheer"]["port_sills"]["Quarter"] = V([[xp((a_ + b_) / 2), z((a_ + b_) / 2, s_)] for a_, b_, t_, s_, _ in qd], S1 + ": frames like the 12-pdr ports, under the quarterdeck", "med")
mid = min(up, key=lambda p: p["sill"])
out["ports"] = {
    "Upper": {"size_w": V(round(31 * M_PX, 2), S1 + ": inner opening 31 px (frame 42 px = 0.95 m)", "med"),
              "size_h": V(round(sum(p["sill"] and (p["opening_top"] - p["sill"]) for p in up) / len(up), 2), S1 + ": inner bar -> sill (frame top -> sill 1.43 m)", "med"),
              "x_list_px": V([p["x_px"] for p in up], S1 + ": 14 frames, pitch 132 px = 2.97 m"),
              "per_port": up,
              "note": "each port is drawn as a frame 0.95 x 1.43 m with a ring bolt in the upper half and the muzzle in the lower "
                      "0.70 x 0.70 m opening; build_params Upper z 9.86 = centre +-0.35 -> 9.51-10.21 m, the drawn opening is "
                      "8.8-9.5 m amidships (frame 8.8-10.25)."},
    "Lower": {"size_w": V(round(42 * M_PX, 2), S1 + ": lid width", "med"), "size_h": V(round(42 * M_PX, 2), S1 + ": lid 2270-2328 ~ 40-50 px", "low"),
              "x_list_px": V([xp((a_ + b_) / 2) for a_, b_, t_, s_ in lower], S1 + ": 3 closed lids aft"),
              "lid_top_bottom": [[z((a_ + b_) / 2, t_), z((a_ + b_) / 2, s_)] for a_, b_, t_, s_ in lower]},
    "Forecastle": {"size_w": V(round(28 * M_PX, 2), S1, "med"), "size_h": V(round(26 * M_PX, 2), S1, "med"),
                   "x_list_px": V([xp((a_ + b_) / 2) for a_, b_, t_, s_ in fc], S1),
                   "top_sill": [[z((a_ + b_) / 2, t_), z((a_ + b_) / 2, s_)] for a_, b_, t_, s_ in fc]},
    "Quarter": {"size_w": V(round(31 * M_PX, 2), S1 + ": inner opening like Upper", "low"), "size_h": V(round(31 * M_PX, 2), S1, "low"),
                "x_list_px": V([xp((a_ + b_) / 2) for a_, b_, t_, s_, _ in qd], S1),
                "frame_top_bar_sill": [[z((a_ + b_) / 2, t_), z((a_ + b_) / 2, br), z((a_ + b_) / 2, s_)] for a_, b_, t_, s_, br in qd]}}

# ---------------- decks (sheet 2 longitudinal section, calibrated on sheet 1)
# sheet-2 section Y -> z: the waist deck at the entry port (sheet 1 X 2530: entry steps end 2172 -> z 10.64) is
# section Y 458.6 (section X 2355; frames 7/8 of the section = stations B07/B08 of sheet 1 +170 px)
def zs2(Y): return round(10.64 + (458.6 - Y) * M_PX, 2)
def s2x(Xs2): return xp(Xs2 + 172)
out["sheer"]["upper_deck"] = V([[s2x(2000), zs2(466)], [s2x(2200), zs2(465)], [s2x(2450), zs2(461)], [s2x(2620), zs2(454)]],
    "sheet 2 longitudinal section: deck line under the boat / capstan (section px), z calibrated on sheet 1 entry steps", "med")
out["sheer"]["forecastle_deck"] = V([[s2x(1600), zs2(411)], [s2x(1850), zs2(413)]], "sheet 2 section: forecastle deck (bitts, grating on it)", "med")
out["sheer"]["quarter_deck"] = V([[s2x(2750), zs2(346)], [s2x(2850), zs2(346)], [s2x(3000), zs2(343)]], "sheet 2 section: quarterdeck (capstan 'argano' below it on the upper deck)", "med")
out["sheer"]["gun_deck"] = V(None, "not on plans (kit has no deck under the 12-pdr ports; dummy gun blocks '80' in section A-A)",
                             est=V(round(mid["sill"] - 0.6, 2), "est: 12-pdr sill amidships - 0.6 m (sill height of the period)", "low"))
out["sheer"]["lower_deck"] = V(None, "not on plans", est=V(round(z(3194, 2320) - 0.6, 2), "est: 18-pdr lid bottom - 0.6 m", "low"))
out["deck_camber_m"] = V(None, "not on plans: section A-A (sheet 2) draws the deck flat",
                         est=V(0.24, "est: 1/50 of the 12 m beam (period practice)", "low"))
out["deck_heights_amidships"] = {"upper": V(zs2(461), "sheet 2 section + sheet 1 entry steps; section A-A: bulwark top 1.62 m over it", "med"),
                                 "gun": out["sheer"]["gun_deck"], "lower": out["sheer"]["lower_deck"],
                                 "forecastle": V(zs2(412), "sheet 2 section, 1.2 m over the upper deck", "med"),
                                 "quarter": V(zs2(345), "sheet 2 section, 2.4 m over the upper deck; its rail (section Y 290-303) "
                                              "comes out 0.3 m under sheet 1's qd_bulwark, so +0.3 is possible", "med")}

# ---------------- masts (sheet 1; lengths also from the sheet-3 schema)
MX = {"Fore": 1728, "Main": 2559, "Mizzen": 3147}
F = {  # Y of: top platform (upper face), lower cap (top), crosstrees (upper face), topmast cap (top), tg masthead, truck
    "Fore": dict(top=1302, cap=1183, xt=635, tcap=548, tgh=230, truck=146, top_x=(1633, 1815), cap_x=(1665, 1745), xt_x=(1630, 1730), tcap_x=(1650, 1720)),
    "Main": dict(top=1238, cap=1098, xt=480, tcap=386, tgh=100, truck=2, top_x=(2455, 2640), cap_x=(2500, 2585), xt_x=(2460, 2560), tcap_x=(2475, 2545)),
    "Mizzen": dict(top=1367, cap=1268, xt=None, tcap=None, tgh=630, truck=487, top_x=(3040, 3212), cap_x=(3075, 3125), xt_x=None, tcap_x=None)}
YARD_Y = {"Fore": [("Course", 1428, 27.7, 6), ("Topsail", 743, 20, 5), ("Topgallant", 404, 13.7, 4)],
          "Main": [("Course", 1365, 28.5, 6), ("Topsail", 602, 20.6, 5), ("Topgallant", 244, 14, 4)],
          "Mizzen": [("Crossjack", 1478, 18.2, 5), ("Topsail", 1120, 14.2, 5), ("Topgallant", 822, 9.6, 4)]}
SCHEMA = {"Fore": (29.7, 10, 20, 8, 13, 5), "Main": (31.9, 10, 22.2, 8, 13, 5), "Mizzen": (27.3, 8, 22.2, 6, None, None)}
SHR = {"Fore": (8, 4, 2, 2, (1715, 2125, 2155)), "Main": (8, 4, 2, 2, (2560, 2945, 2153)), "Mizzen": (6, 3, None, 1, (3125, 3330, 2062))}
masts = {}
for m, X in MX.items():
    f = F[m]; zt = lambda Y: z(X, Y)
    lo, ld, tp, td, tg, tgd = SCHEMA[m]
    e = {"x_px": V(xp(X), S1 + ": lower-mast centre between its edges at the wooldings (Y 1660-1760)"),
         "x_m": xm(X),
         "rake_deg": V(0.0, S1 + ": mast edges keep the same X from the channels to the top (e.g. fore 1711/1745 at Y 1550-1950); "
                       "upper masts stand forward of the lower by the doubling, not raked"),
         "heel_z": V(round(zt(f["cap"]) - kit(lo), 2), "lower cap (sheet 1) - kit lower-mast length (sheet 3)", "low"),
         "lower": {"len": V(kit(lo), f"sheet 3 schema: {lo} cm"), "dia": V(round(ld * KIT, 2), f"sheet 3 schema: ø{ld} mm")},
         "top": {"len": V(kit(tp), f"sheet 3 schema: {tp} cm"),
                 "len_drawn": V(round((f["top"] - (f["tcap"] or f["truck"])) * M_PX, 2), S1 + ": top platform -> topmast cap/truck", "med")},
         "tgallant": ({"len": V(kit(tg), f"sheet 3 schema: {tg} cm"), "pole": V(round((f["tgh"] - f["truck"]) * M_PX, 2), S1 + ": topgallant masthead (stays) -> truck", "med")}
                      if tg else {"len": V(None, "single topmast (sheet 3: 'albero di contromezzana' 22.2 cm), pole included"),
                                  "pole": V(round((f["tgh"] - f["truck"]) * M_PX, 2), S1 + ": topmast head (stays) -> truck", "med")}),
         "top_platform_z": V(zt(f["top"]), S1 + ": upper face of the top"),
         "cap_z": V(zt(f["cap"]), S1 + ": top of the lower cap = lower masthead"),
         "doubling_lower": V(round((f["top"] - f["cap"]) * M_PX, 2), S1 + ": top platform -> cap top"),
         "cap": V([round((f["cap_x"][1] - f["cap_x"][0]) * M_PX, 2), None, round(20 * M_PX, 2)],
                  S1 + ": [length fore-aft, width not drawn, height]", "med"),
         "top_platform": {"length": V(round((f["top_x"][1] - f["top_x"][0]) * M_PX, 2), S1 + ": fore-aft in the side view"),
                          "width": V(round((f["top_x"][1] - f["top_x"][0]) * M_PX * {"Main": 1.14, "Fore": 1.35, "Mizzen": 1.46}[m], 2),
                                     "sheet 1 upper left 'vista in pianta della coffa': width/length ratio x side length", "low"),
                          "front": V("round", "sheet 1 plan views of the tops: D-shaped, round forward")},
         "truck_z": V(zt(f["truck"]), S1 + (": main truck is at the sheet's top edge (may be cut)" if m == "Main" else ""), "high" if m != "Main" else "med"),
         "tgallant_head_z": V(zt(f["tgh"]), S1 + ": where the stays meet the mast", "med"),
         "yards": [{"name": n, "z": V(zt(Y), S1 + ": yard row"), "len": V(kit(cm), f"sheet 3 schema: {cm} cm"),
                    "dia": V(round(d * KIT, 2), f"sheet 3 schema: ø{d} mm")} for n, Y, cm, d in YARD_Y[m]],
         "shrouds": {"lower": V(SHR[m][0], S1 + ": lower deadeyes on the channel (near side)", "med"),
                     "top": V(SHR[m][1], S1 + ": deadeyes on the top", "med"),
                     "tgallant": V(SHR[m][2], S1 + ": from the crosstrees ends", "low")},
         "backstays": V(SHR[m][3], S1 + ": closer-spaced deadeyes aft of the shrouds on the channel", "med"),
         "channel": {"x0_px": V(xp(SHR[m][4][0]), S1 + ": first lower deadeye - 15 px", "med"),
                     "x1_px": V(xp(SHR[m][4][1]), S1 + ": last backstay deadeye + 15 px", "med"),
                     "z": V(z((SHR[m][4][0] + SHR[m][4][1]) / 2, SHR[m][4][2]), S1 + ": line under the lower deadeyes", "med"),
                     "out": V(None, "not measured (top view sheet 2)")}}
    if f["xt"]:
        e["trestletrees_z"] = V(zt(f["xt"]), S1 + ": crosstrees/trestletrees upper face", "med")
        e["topmast_cap_z"] = V(zt(f["tcap"]), S1 + ": top of the topmast cap", "med")
        e["doubling_top"] = V(round((f["xt"] - f["tcap"]) * M_PX, 2), S1 + ": crosstrees -> topmast cap", "med")
        e["crosstrees"] = {"length": V(round((f["xt_x"][1] - f["xt_x"][0]) * M_PX, 2), S1 + ": fore-aft", "med"),
                           "width": V(None, "sheet 1 plan sketches 2/3 (crocette) not measured")}
    else:
        e["trestletrees_z"] = V(None, "mizzen topmast has no crosstrees on the plan"); e["doubling_top"] = V(None, "no topgallant mast")
    masts[m] = e
    DRAW.append(("mast", (X, f), m))
    for n, Y, cm, d in YARD_Y[m]: DRAW.append(("yard", (X, Y, kit(cm) / M_PX), n))
out["masts"] = masts

# ---------------- bowsprit, mizzen, rudder, head
out["bowsprit"] = {"steeve_deg": V(21.6, S1 + ": straight line fitted over X 500-1400 (93% dark, 21.8 deg) - 0.16 deg scan turn", "med"),
                   "heel": V([xp(1480), z(1480, 2027)], S1 + ": that line where it passes the stem head (upper edge)", "low"),
                   "len": V(kit(22.7), "sheet 3 schema: 22.7 cm ø10"), "jibboom": V(kit(17.5), "sheet 3 schema: 17.5 cm ø8"),
                   "flying_jibboom": V(None, "not on the schema (kit: bowsprit + one jibboom)"),
                   "spritsail_yard": V(kit(20.2), "sheet 3 schema: 20.2 cm ø5"),
                   "spritsail_yard_z": V(z(960, 1962), S1 + ": yard over 'vela di civada' (73)", "med")}
DRAW.append(("seg", (500, 1637, 1480, 2027), "bowsprit line"))
ant = (2738, 1913, 3542, 1197)
out["mizzen_rig"] = {"lateen": V(True, S1 + ": 'Antenna' (30), sheet 3 schema 30 cm ø6; sail 91 'vela di mezzana' under it"),
                     "lateen_len": V(kit(30), "sheet 3 schema: 30 cm"),
                     "lateen_angle_deg": V(41.5, S1 + ": line fit over X 2900-3400"),
                     "lateen_cross_mast_z": V(z(3147, 1577), S1 + ": where the antenna crosses the mizzen", "med"),
                     "lateen_ends": V([[xp(ant[0]), z(ant[0], ant[1])], [xp(ant[2]), z(ant[2], ant[3])]], S1 + ": upper end ring; lower end from the schema length", "med"),
                     "boom_z": V(None, "not on plans: no boom (lateen sail, foot loose)"), "boom_len": V(None, "not on plans"),
                     "gaff_z": V(None, "no gaff: lateen yard (see lateen_*)"), "gaff_len": V(None, "no gaff"), "gaff_angle_deg": V(None, "no gaff")}
DRAW.append(("seg", ant, "antenna"))
fore_e = [(3400, 2620), (3423, 2550), (3449, 2470), (3472, 2400), (3494, 2330)]
aft_e = [(3482, 2620), (3494, 2550), (3507, 2470), (3519, 2400), (3517, 2330)]
prof = fore_e[::-1] + [(3400, 2632), (3482, 2632)] + aft_e
rud = [(3517, 2330)] + aft_e[::-1] + [(3482, 2632), (3400, 2632)] + fore_e
DRAW.append(("poly", rud, "rudder"))
out["rudder"] = {"profile": V([[xp(X), z(X, Y)] for X, Y in rud], S1 + ": aft edge top->bottom, sole, fore edge (= stern post aft edge) bottom->top; "
                              "the blade narrows from 1.85 m at the sole to 0.5 m at the counter", "med"),
                 "head_z": V(z(3505, 2305), S1 + ": where the rudder goes in under the counter (stock above not drawn)", "med"),
                 "post_rake_deg": V(18.1, S1 + ": stern post edges 0.33 px/px (fore edge 3379@2620 -> 3474@2330)", "high"),
                 "post_width_m": V(round(21 * M_PX, 2), S1 + ": stern post band 21 px", "med")}
head_top = [(1214, 2075), (1306, 2089), (1369, 2107), (1426, 2118), (1472, 2114)]
head_low = [(1239, 2204), (1306, 2232), (1376, 2246), (1440, 2257), (1468, 2261)]
DRAW.append(("poly", head_top, "head rail top")); DRAW.append(("poly", head_low, "head rail low"))
out["head"] = {"rails": V([[[xp(X), z(X, Y)] for X, Y in head_top], [[xp(X), z(X, Y)] for X, Y in head_low]],
                          S1 + ": upper and lower (main) head rail, picked by eye at 1.4x; a middle rail and timbers between", "low"),
               "platform_z": V(None, "not drawn", est=V(z(1350, 2235), "est: at the main (lower) head rail", "low")),
               "figure": V("woman standing, bronze ('Polena in bronzo Donna in piedi', sheet 2 item 100)", "sheet 1 + sheet 2"),
               "figure_z": V([z(1180, 2205), z(1180, 2050)], S1 + ": feet .. head of the figure", "med"),
               "cathead": {"x_px": V(xp(1517), S1 + ": square end (sheaves) seen end-on"), "z": V(z(1517, 2035), S1, "med"),
                           "angle_deg": V(None, "seen end-on in the side view; angle not measured")},
               "anchor_droop_deg": V(6, S1 + ": shank hangs nearly vertical along the bow (1583,2045)->(1607,2255), 4.7 m", "low")}
DRAW.append(("box", (1505, 2021, 1530, 2050), "cathead"))

out["notes"] = [
  "Усі висоти — як на кресленні набору (без zmap.py), від намальованого низу кіля в тій самій точці; скан повернутий на 0.16°, поправлено.",
  "Аркуш 1 (1.tif) — головне джерело; sheet_a.png для чисел не брати: між рядами плиток він розходиться з 1.tif до ~0.45 м (рангоут вище 36 м).",
  "Шкафут: суцільний борт закінчується на rail_cap (~12.3 м), вище до rail_open (~13.7 м) — легкий поручень на стійках (видно червоний фальшборт протилежного борту).",
  "Палуби з поздовжнього розрізу аркуша 2: верхня ~10.6–10.8, бак ~11.7, шканці ~13.2 (+0.3 можливо) — шканці на 2.4 м вище верхньої палуби; гарматна й нижня палуби на кресленні не намальовані.",
  "Седловатість несиметрична: пороги 12-фунтових портів на носі +0.35 м, на кормі +0.86 м від найнижчих (kx ~600–740); планшир (rail_cap) на кормі +1.3 м, на носі +0.5 м.",
  "Щогли на кресленні вертикальні (нахил 0°). Стеньги на аркуші 1 на 1.1–1.6 м довші за палички зі схеми набору (аркуш 3); довжини тут — зі схеми, висоти — з аркуша 1.",
  "Бізань — латинська рея (antenna 30 см = 24.2 м) під 41.5°, без гіка й гафеля.",
  "Корму (транець, галереї, вікна) не міряно — її переробляє інший агент.",
]
json.dump(out, open(os.path.join(HERE, "shape_measured.json"), "w", encoding="utf-8"), indent=1, ensure_ascii=False)

# ---------------- overlay
im = Image.open(os.path.join(ROOT, "Plans", "1.tif")).convert("RGB"); d = ImageDraw.Draw(im)
C = {"line": (220, 0, 0), "box": (0, 150, 0), "hl": (0, 0, 255), "mast": (255, 0, 255), "yard": (0, 120, 255), "seg": (255, 120, 0), "poly": (0, 170, 170)}
for kind, data, nm in DRAW:
    c = C[kind]
    if kind == "line": d.line(data, fill=c, width=3); d.text((data[0][0] - 70, data[0][1] - 5), nm, fill=c)
    elif kind == "box": d.rectangle(data, outline=c, width=2)
    elif kind == "hl": d.line([(data[0], data[1]), (data[2], data[1])], fill=c, width=2)
    elif kind == "seg": d.line([(data[0], data[1]), (data[2], data[3])], fill=c, width=3); d.text((data[0], data[1] - 14), nm, fill=c)
    elif kind == "poly": d.line(data, fill=c, width=3)
    elif kind == "yard":
        X, Y, L = data; d.line([(X - L / 2, Y), (X + L / 2, Y)], fill=c, width=3); d.text((X + L / 2 + 4, Y - 6), nm, fill=c)
    elif kind == "mast":
        X, f = data; d.line([(X, f["truck"]), (X, 2300)], fill=c, width=1)
        for k in ("top", "cap", "xt", "tcap", "tgh", "truck"):
            if f.get(k) is not None: d.line([(X - 60, f[k]), (X + 60, f[k])], fill=c, width=3); d.text((X + 64, f[k] - 6), k, fill=c)
im.resize((im.size[0] // 2, im.size[1] // 2), Image.LANCZOS).save(os.path.join(ROOT, "Renders", "measure", "overlay_sheet1.png"))
im.crop((1100, 1900, 3750, 2660)).save(os.path.join(ROOT, "Renders", "measure", "overlay_hull.png"))
print("written", os.path.join(HERE, "shape_measured.json"))
