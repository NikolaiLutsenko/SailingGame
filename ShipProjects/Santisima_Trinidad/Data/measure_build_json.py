"""Assemble Data/shape_measured.json for Santisima Trinidad (issue #105) and draw overlay images.
Inputs made by the other measure_*.py scripts in Renders/measure/: p1_lines_raw.json (Plano 1 traced lines),
p1_ports.json (Plano 1 port openings), p2_decks_raw_k60.json / p2_decks_raw.json (Plano 2 deck tops), rig_registration.json.
Values read by eye on ruler crops (Renders/measure/c*.png, t*.png) are written below with where they come from."""
import sys, os, json, math
sys.path.insert(0, os.path.dirname(os.path.abspath(__file__)))
from measure_common import *
from measure_fit import robust_fit, sample
from PIL import ImageDraw

M = M_PER_KEEL
def V(v, src, conf="med", **kw):
    d = {"v": v, "src": src, "conf": conf}; d.update(kw); return d
def kz4(x4, y4): return x4 / 4, (KEEL_BOTTOM * 4 - y4) / 4 * M
def m_from_post(px): return round((1588 - px) * M, 2)   # stern post at keel px 1588

# ---------------- Plano 1 lines
raw = json.load(open(os.path.join(OUT, "p1_lines_raw.json")))
L = {n: [kz4(*p) for p in pts] for n, pts in raw.items()}
def pick(pts, x0, x1, n=14):
    pts = sorted((x, z) for x, z in pts if x0 <= x <= x1)
    xs = np.array([p[0] for p in pts]); zs = np.array([p[1] for p in pts])
    out = []
    for a in np.linspace(xs.min(), xs.max(), n):
        m = abs(xs - a) <= 6
        out.append([round(float(a)), round(float(np.median(zs[m])) if m.any() else float(np.interp(a, xs, zs)), 2)])
    return out
SRC1 = "sheet 1 (Plano 1, stcuader, lines E 1:75), sheer view deskewed 1.66 deg; pen line traced (measure_plano1.py)"
sheer = {"rail": {
    "forecastle": V(pick(L["rail_forecastle"], 224, 541, 10), SRC1 + ": top of the cap rail", "high"),
    "waist": V(pick(L["rail_waist"], 560, 935, 8), SRC1, "high"),
    "quarterdeck_fwd_step": V(pick(L["rail_qd_fwd"], 950, 1028, 4), SRC1 + ": first, low step of the QD side (scroll at px ~940)", "high"),
    "quarterdeck": V(pick(L["rail_qd"], 1032, 1296, 8), SRC1 + ": second step from px 1030 (scroll)", "high"),
    "poop": V(pick(L["rail_poop"], 1315, 1662, 10), SRC1 + ": top of the solid side of the toldilla", "high"),
    "poop_open_rail": V(pick(L["poop_open_rail"], 1310, 1665, 8), SRC1 + ": open rail on stanchions above the poop side", "high"),
}}

# ---------------- Plano 2 decks
KX2 = lambda X: (X / 4) * 0.9982 - 121.38
Z2 = lambda Y: (3982 - Y) / 4 * M
d60 = json.load(open(os.path.join(OUT, "p2_decks_raw_k60.json")))
d20 = json.load(open(os.path.join(OUT, "p2_decks_raw.json")))
SRC2 = ("sheet 2 (Plano 2, st2, longitudinal section E 1:75): deck top at the centreline traced, robust deg-4 fit; "
        "st2 deskewed 0.5 deg, registered to Plano 1 by the lower ports (kx = X/4*0.9982-121.38, keel bottom Y=3982)")
decks, deckf = {}, {}
for name, key, src_set, deg in (("orlop", "orlop", d60, 4), ("lower", "lower_deck", d60, 4), ("gun2", "middle_deck", d60, 4),
                                ("upper3", "upper_deck", d60, 4), ("top4", "top_deck", d60, 4), ("poop", "poop", d20, 3)):
    pts = src_set[key]
    x = [KX2(p[0]) for p in pts]; z = [Z2(p[1]) for p in pts]
    f, keep, rms = robust_fit(x, z, deg=deg)
    xk = np.array(x)[keep]
    deckf[name] = f
    decks[name] = V(sample(f, xk.min(), xk.max(), 12), SRC2 + f"; fit rms {rms:.3f} m", "high" if rms < 0.04 else "med")
sheer["upper_deck"] = decks["top4"]
sheer["gun_deck"] = decks["lower"]
sheer["lower_deck"] = decks["lower"]
sheer["orlop"] = decks["orlop"]
sheer["decks_all"] = {"orlop (sollado)": decks["orlop"], "1st battery (36-pdr)": decks["lower"], "2nd battery (24-pdr)": decks["gun2"],
                      "3rd battery (12-pdr)": decks["upper3"], "4th deck (castillo / passamanos / alcazar)": decks["top4"],
                      "toldilla (poop)": decks["poop"]}
sheer["_note_decks"] = ("upper_deck = 4th (top) deck; gun_deck = lower_deck = 1st battery (the schema has one gun deck, "
                        "all five decks + poop are in decks_all). Deck tops at the centreline.")

# ---------------- ports (Plano 1)
ports_raw = json.load(open(os.path.join(OUT, "p1_ports.json")))
def row_ports(zlo, zhi, wmin, wmax, hmin, hmax, xmin, xmax=1500):
    out = []
    for x0, y0, x1, y1 in ports_raw:
        kx0, sill = kz4(x0, y1); kx1, _ = kz4(x1, y0)
        w, h = (x1 - x0) / 4 * M, (y1 - y0) / 4 * M
        if zlo <= sill <= zhi and wmin <= w <= wmax and hmin <= h <= hmax and xmin <= kx0 <= xmax:
            out.append(((kx0 + kx1) / 2, sill, w, h))
    return sorted(out)
ROWS = {"Lower": row_ports(8.7, 9.3, 0.78, 0.95, 0.7, 0.8, 280),
        "Middle": row_ports(10.75, 11.25, 0.75, 0.92, 0.6, 0.72, 260),
        "Upper": row_ports(12.6, 13.15, 0.66, 0.78, 0.5, 0.62, 300),
        "Quarter": row_ports(14.4, 14.8, 0.54, 0.7, 0.44, 0.52, 260, 1300)}
NOTES_P = {
  "Lower": "16 a side (sheets 5/6 also show 16; 1805: 32 x 36-pdr). Small bow port 0.55 x 0.73 m at px 242, sill 9.23.",
  "Middle": "2 more hidden on sheet 1: px ~343 (closed lid with hinges drawn) and px ~1215 (gap of two spacings) -> 16.",
  "Upper": "1 more hidden at px ~695 (gap); small 0.53 m port at px 249; the last (px 1474) is at the quarter-gallery front.",
  "Quarter": "forecastle + quarterdeck row (14); aft of px 1300 the side has cabin windows (stern agent).",
}
ports, sills = {}, {}
for r, lst in ROWS.items():
    ports[r] = {"size_w": V(round(float(np.median([p[2] for p in lst])), 2), SRC1 + ": white interior of the opening, median", "high"),
                "size_h": V(round(float(np.median([p[3] for p in lst])), 2), SRC1 + ": median", "high"),
                "x_list_px": V([round(p[0], 1) for p in lst], SRC1 + ": centres of the openings (connected components)", "high"),
                "x_list_m_from_post": [m_from_post(p[0]) for p in lst], "count_found": len(lst), "note": NOTES_P[r]}
    sills[r] = V([[round(p[0]), round(p[1], 2)] for p in lst], SRC1 + ": sill (bottom of the opening)", "high")
sheer["port_sills"] = sills

# ---------------- wales
sheer["wales"] = V([
    {"name": "main wale (cinta principal), under the Lower ports", "top": pick(L["main_wale_top"], 229, 1577), "bottom": pick(L["main_wale_bot"], 229, 1560)},
    {"name": "wale between Lower and Middle ports", "top": pick(L["band_ml_top"], 229, 1545), "bottom": pick(L["band_ml_bot"], 229, 1545)},
    {"name": "wale between Middle and Upper ports", "top": pick(L["band_um_top"], 229, 1540), "bottom": pick(L["band_um_bot"], 229, 1540)},
    {"name": "wale between Upper and Quarter ports", "top": pick(L["band_qu_top"], 229, 1275, 12), "bottom": pick(L["band_qu_bot"], 229, 1530),
     "note": "top line lost in the mizzen channel deadeyes aft of px 1275"},
], SRC1 + ": the plain strakes between port rows are the wales; aft ends at the quarter gallery", "high")
sheer["paint_bands"] = V(None, "not on plans (black-and-white drawings); bands normally sit on the wales above")
sheer["LA_waterlines"] = V({"LA.1": 2.05, "LA.2": 3.02, "LA.3": 3.99, "LA.4": 5.0, "LA.5": 5.91, "LA.6": 6.88, "LA.7": 7.81, "base_line": 0.50, "keel_bottom": -0.03},
                           SRC1 + ": horizontal waterlines ~0.97 m (3.5 Burgos ft) apart, parallel to the keel", "high")

# ---------------- waterline
wl = {"z_fwd": V(6.95, "sheets 5 and 6 (rig profiles): drawn waterline, mapped by the 12 lower ports (residual <= 5 cm); at stem px 222", "med"),
      "z_aft": V(7.60, "same line at the stern post px 1588; st5 6.92/7.60, st6 6.95/7.59", "med"),
      "x_fwd_px": 222, "x_aft_px": 1588,
      "trim_deg": V(0.74, "sheets 5/6: hull drawn trimmed by the stern 0.72 / 0.77 deg against the waterline", "med"),
      "calado_medio": V(7.94, "title block: calado medio 28 ft 6 in Burgos (0.2786 m/ft); sheet 1 top waterline LA.7 = 7.81, level", "high"),
      "alt_est": {"z_fwd": 7.61, "z_aft": 8.27, "est": "calado medio 7.94 with the 0.66 m trim of sheets 5/6"},
      "note": "Sheets 5/6 give mean 7.28 m, 0.66 m below the title-block calado medio 7.94. Model: 7.8 level."}

# ---------------- masts
SRC4 = "sheet 4 (Plano 4, palos, E 1:75: 0.01905 m per quarter-scale px), spar drawn alone, end to end"
SRC5 = "sheet 5 (Plano 5, standing rigging) deskewed 0.73 deg, registered by the 12 lower ports (rig_tf)"
SRC6 = "sheet 6 (Plano 6, running rigging) deskewed 1.0 deg, registered by the 12 lower ports (rig_tf)"
SRC2m = "sheet 2 (Plano 2): mast centreline measured at many heights from the step"
def mast(x, rake, heel, low_len, low_dia, top_len, tg_len, pole, dbl_l, dbl_t, cap, topp, xt, yards, shr, bks, ch, trestle, h):
    return {"x_px": x, "x_m_from_post": m_from_post(x["v"]), "rake_deg": rake, "heel_z": heel,
            "lower": {"len": low_len, "dia": low_dia}, "top": {"len": top_len}, "tgallant": {"len": tg_len, "pole": pole},
            "doubling_lower": dbl_l, "doubling_top": dbl_t, "cap": cap, "top_platform": topp, "crosstrees": xt,
            "trestletrees_z": trestle, "heights_z": h, "yards": yards, "shrouds": shr, "backstays": bks, "channel": ch}
Y = lambda name, z, zs, ln, ls, c="high": {"name": name, "z": V(z, SRC6 + ": " + zs), "len": V(ln, SRC4 + ": " + ls, c)}
masts = {
 "Fore": mast(
   V(349.4, "sheet 1 stump (349.3) and sheet 2 centreline (349.5)", "high"),
   V(-0.24, SRC2m + ": 5 x4-px forward over 12.4 m; sheets 5/6 draw masts square to their trimmed waterline (~-0.7 deg to the keel)", "med"),
   V(2.9, SRC2m + ": foot in the step (tintero del trinquete)", "med"),
   V(37.5, SRC4 + ": PALO TRINQUETE foot 1998 -> head 30 q", "high"),
   V(1.03, SRC4 + ": width at the castillo mark", "med"),
   V(21.0, SRC4 + ": MASTELERO DE VELACHO 668 -> 1770 q", "high"),
   V(15.5, SRC4 + ": MASTELERILLO DE JUANETE Y SOBRE (one spar: topgallant + royal + pole)", "high"),
   V(6.3, SRC4 + ": part above the topgallant stop", "med"),
   V(5.65, "sheets 5/6: top platform 35.7 -> lower cap top 41.35 (sheet 4 masthead 5.24)", "med"),
   V(2.4, SRC5 + ": crosstrees 53.7 -> topmast cap top 56.1", "med"),
   V([1.85, None, 0.42], SRC6 + ": lower cap fore-aft x height (width not seen in profile)", "med", topmast_cap=[1.02, None, 0.37]),
   {"width": V(7.5, SRC4 + ": COFA DE TRINQUETE plan, athwartships", "med"), "length": V(5.7, SRC4 + " plan, fore-aft (side view st5 4.96)", "med"),
    "front": V("round", SRC4 + ": rounded fore corners, square aft", "high")},
   {"width": V(3.9, SRC4 + ": CRUCETA DE TRINQUETE plan", "low"), "length": V(2.8, SRC5 + " side view", "low")},
   [Y("Course", 32.5, "verga trinquete", 29.87, "VERGA DE TRINQUETE, between yardarm ticks"),
    Y("Topsail", 52.2, "verga de velacho, hoisted", 24.67, "VERGA DE VELACHO"),
    Y("Topgallant", 61.7, "verga de juanete", 16.95, "VERGA DE JUANETE (fore)"),
    Y("Royal", 66.3, "verga de sobrejuanete de proa", 10.69, "VERGA DE SOBREJUANETE (fore)")],
   {"lower": V(10, "sheets 1/5: large deadeyes on the fore channel", "med"), "top": V(5, SRC5 + ": deadeyes on the top rim", "med"), "tgallant": V(3, SRC5, "low")},
   V(5, "sheets 1/5: small deadeyes aft on the channel (backstays)", "low"),
   {"x0_px": V(346, SRC1 + ": channel bar ends", "high"), "x1_px": V(566, SRC1, "high"), "z": V(14.0, SRC1 + ": top of the bar 14.1 fwd -> 13.9 aft", "high"),
    "out": V(1.3, "sheet 3 plan (mesa de guarnicion del trinquete), width", "low")},
   V(35.7, "sheets 5/6 top platform (35.83 / 35.63)", "high"),
   {"top_platform": 35.7, "lower_cap_top": 41.35, "crosstrees": 53.7, "topmast_cap_top": 56.1, "tg_hounds": 63.9, "truck": 68.4,
    "src": SRC5 + " and " + SRC6 + " (truck 68.71 / 68.12)"}),
 "Main": mast(
   V(978.4, "sheet 1 stump (978.3) and sheet 2 centreline (978.5)", "high"),
   V(0.22, SRC2m + ": 5.5 x4-px aft over 14.4 m", "med"),
   V(2.2, SRC2m + ": foot in the step; sheet 4 alcazar mark 12.15 m above the foot gives 2.14", "high"),
   V(42.1, SRC4 + ": PALO MAYOR foot 3218 -> head 1007 q", "high"),
   V(1.14, SRC4 + ": width at the alcazar mark", "med"),
   V(23.24, SRC4 + ": MASTELERO DE GAVIA", "high"),
   V(18.25, SRC4 + ": MASTELERILLO DE JUANETE Y SOBRE (main)", "high"),
   V(7.8, SRC4 + ": above the stop", "med"),
   V(5.2, "sheets 5/6: top 39.1 -> lower cap top 44.3 (sheet 4 masthead 5.35)", "med"),
   V(3.45, SRC5 + ": crosstrees 57.8 -> topmast cap top 61.25", "med"),
   V([1.85, None, 0.5], "sheets 5/6: lower cap fore-aft x height", "med", topmast_cap=[1.19, None, 0.28]),
   {"width": V(7.35, SRC4 + ": COFA DE MAYOR plan", "med"), "length": V(6.0, SRC4 + " plan (side view st5 6.15)", "med"), "front": V("round", SRC4, "high")},
   {"width": V(4.29, SRC4 + ": CRUCETA DEL MAYOR plan", "med"), "length": V(3.07, SRC5 + " side view", "med")},
   [Y("Course", 35.8, "verga mayor (studding-sail boom drawn just above)", 34.87, "VERGA DE MAYOR"),
    Y("Topsail", 56.5, "verga de gavia, hoisted", 27.36, "VERGA DE GAVIA"),
    Y("Topgallant", 66.1, "verga de juanete mayor", 19.22, "VERGA DE JUANETE MAYOR"),
    Y("Royal", 71.3, "verga de sobrejuanete de mayor", 12.40, "VERGA DE SOBREJUANETE (main)", "med")],
   {"lower": V(11, "sheets 1/5: large deadeyes on the main channel", "med"), "top": V(5, SRC5, "med"), "tgallant": V(3, SRC5, "low")},
   V(6, "sheets 1/5: small deadeyes aft on the main channel", "low"),
   {"x0_px": V(978, SRC1, "high"), "x1_px": V(1280, SRC1, "high"), "z": V(14.0, SRC1 + ": 13.94 fwd -> 14.09 aft", "high"), "out": V(1.3, "sheet 3 plan", "low")},
   V(39.1, "sheets 5/6 top platform (39.14 / 39.04)", "high"),
   {"top_platform": 39.1, "lower_cap_top": 44.3, "crosstrees": 57.8, "topmast_cap_top": 61.25, "truck": 74.06, "src": SRC5 + " / " + SRC6}),
 "Mizzen": mast(
   V(1352.9, "sheet 1 stump (1354.9) and sheet 2 centreline (1350.8)", "high"),
   V(0.4, SRC2m + ": 5 x4-px aft over 7.2 m", "low"),
   V(8.8, SRC2m + ": steps on the 1st battery deck (tintero del mesana), not on the keel; sheet 4 deck marks give 9.1", "med"),
   V(27.97, SRC4 + ": PALO MESANA 1810 -> 342 q", "high"),
   V(0.74, SRC4 + ": width at the alcazar mark", "med"),
   V(16.4, SRC4 + ": MASTELERO DE MESANA", "high"),
   V(10.9, SRC4 + ": MASTELERILLO (mizzen)", "high"),
   V(4.3, SRC4 + ": above the stop", "med"),
   V(3.5, SRC6 + ": top 33.4 -> lower cap top 36.9 (sheet 4 masthead 3.87)", "med"),
   V(2.2, SRC5 + ": crosstrees 47.8 -> topmast cap 50.0", "med"),
   V([1.15, None, 0.28], SRC6 + ": lower cap", "med", topmast_cap=[0.83, None, 0.23]),
   {"width": V(5.6, SRC4 + ": COFA DE MESANA plan", "med"), "length": V(3.85, SRC4 + " plan (side views 3.6)", "med"), "front": V("round", SRC4, "high")},
   {"width": V(2.57, SRC4 + ": CRUCETA DE MESANA plan", "low"), "length": V(2.1, SRC5 + " side view", "low")},
   [Y("Crossjack", 31.2, "verga SECA, below the top", 21.93, "VERGA SECA"),
    Y("Topsail", 46.5, "labelled VERGA DE MESANA, above the top = mizzen topsail yard", 18.81, "VERGA DE MESANA"),
    Y("Topgallant", 53.3, "highest mizzen yard", 15.64, "VERGA DE SOBREMESANA")],
   {"lower": V(7, "sheets 1/5: large deadeyes on the mizzen channel", "med"), "top": V(5, SRC5, "low"), "tgallant": V(2, SRC5, "low")},
   V(3, "sheets 1/5", "low"),
   {"x0_px": V(1350, SRC1 + ": channel bar on the poop side, read by eye", "med"), "x1_px": V(1505, SRC1, "med"),
    "z": V(15.7, SRC1 + ": 15.45 fwd -> 15.9 aft, rises with the poop side", "med"), "out": V(1.1, "sheet 3 plan", "low")},
   V(33.4, "sheets 5/6 top platform (33.56 / 33.32)", "high"),
   {"top_platform": 33.4, "lower_cap_top": 36.9, "crosstrees": 47.8, "topmast_cap_top": 50.0, "truck": 58.5, "src": SRC5 + " / " + SRC6 + " (truck 58.98 / 57.97)"}),
}
masts["Mizzen"]["extra_yard_on_plano4"] = V(12.14, SRC4 + ": a 4th VERGA DE JUANETE in the mizzen group, not set on sheet 6 (probably mizzen royal)", "med")
bowsprit = {
  "heel": V([314, 11.86], "sheet 2: heel against the bitts post by the fore mast (st2_x4 X 1745, Y 2830)", "med"),
  "steeve_deg": V(28.5, "sheet 1: hatched bowsprit edges 27.6 / 28.4 deg; sheet 2 edges 29.3 / 29.7", "med"),
  "len": V(22.3, SRC4 + ": BAUPRES 1688 -> 2858 q", "med"), "dia": V(1.0, SRC4 + " (sheet 1 outboard: 0.91)", "low"),
  "jibboom": V(26.3, SRC4 + ": BOTALON DEL FOQUE 1470 -> 2853 q", "med"),
  "flying_jibboom": V(None, "not on plans (sheets 4/5/6: bowsprit + one boom)"),
  "spritsail_yard": V(22.01, SRC4 + ": VERGA CEBADERA; sheet 6: under the bowsprit, centre px ~-63, z ~19.95", "high"),
  "sprit_topsail_yard": V(15.77, SRC4 + ": SOBRECEBADERA; sheet 6: near the jibboom end, centre px ~-408, z ~29.45", "high"),
}
mizzen_rig = {
  "boom_z": V(18.9, SRC6 + ": BOTAVARA 18.74 fwd -> 18.97 aft", "med"),
  "boom_len": V(16.55, SRC4 + ": BOTAVARA (sheet 6 shows 17.0)", "high"),
  "gaff_z": V(30.5, SRC6 + ": throat of the PICO CANGREJA, just under the crossjack", "med"),
  "gaff_len": V(13.49, SRC4 + ": PICO, peak to jaw tips (12.9 to the throat)", "high"),
  "gaff_angle_deg": V(44, SRC6 + ": throat (px 1360, z 30.5) -> peak (px 1580, z 39.3)", "med"),
  "lateen": V(False, "sheet 6: gaff (pico cangreja) + boom (botavara)", "high"),
}
rudder = {
  "profile": V({"aft_edge": [[1629.3, 0.25], [1629.8, 1.48], [1629.3, 2.31], [1628.0, 3.13], [1625.8, 3.95], [1623.5, 4.78], [1622.0, 5.6],
                             [1621.8, 6.42], [1622.5, 7.25], [1623.0, 7.66], [1620.0, 8.07], [1620.5, 8.89], [1622.5, 9.72], [1623.5, 10.13], [1624.3, 10.54]],
                "fore_edge": [[1577.0, 0.66], [1580.8, 1.89], [1584.5, 3.13], [1587.0, 3.95], [1590.8, 5.19], [1594.5, 6.42], [1598.5, 7.66],
                              [1602.3, 8.89], [1605.8, 10.13]], "bottom_z": 0.15},
               SRC1 + ": aft pen line of the blade and the hinge strip along the post, every 0.4 m; ~2.1 m wide at the heel, ~0.9-1.0 m at z 10; pintle straps drawn", "med"),
  "head_z": V(14.7, "sheet 2: tiller (cana) on the 4th deck under the poop; on sheet 1 the blade goes under the counter at z ~10.6", "low"),
}
head = {
  "rails": V([[[76, 15.07], [95, 14.15], [125, 12.92], [155, 12.4], [190, 12.3], [212, 12.5], [225, 13.1], [229, 13.9]],
              [[75, 14.35], [100, 13.13], [130, 12.1], [162, 11.64], [197, 11.58], [220, 11.89], [235, 12.6], [240, 13.74]],
              [[75, 13.74], [105, 12.3], [140, 11.26], [175, 10.85], [215, 10.7]]],
             SRC1 + ": three curved head rails from behind the figure to the bow, read by eye (Renders/measure/p1_head.png)", "low"),
  "platform_z": V(10.75, SRC1 + ": foot of the head timbers (head gratings)", "low"),
  "figure": V("crowned rampant lion; crown top px ~60 z ~16.7, scroll foot px ~95 z ~10.5", SRC1, "med"),
  "hawse_holes": V([[205, 9.72], [215, 9.72]], SRC1 + ": two escobenes", "high"),
  "cathead": {"x_px": V(233, SRC1 + ": square end face of the pescante de gata", "high"), "z": V(15.07, SRC1, "high"),
              "angle_deg": V(None, "elevation not measurable; end face seen square-on (near horizontal)", "low"),
              "plan_angle_from_centreline_deg": V(65, "sheet 3 castillo plan: points outboard and a little forward (25 deg from athwartships)", "med"),
              "outboard_len": V(1.8, "sheet 3 plan: rail to end", "med")},
  "anchor_droop_deg": V(None, "not on plans"),
  "anchor": V({"stock_len": 3.64, "shank_len_est": 5.9}, "sheet 8 (anclas): oak stock labelled 3640 mm; shank by the Burgos-ft ruler (low)", "low"),
}
data = {
  "ship": "SantisimaTrinidad",
  "scale": {"m_per_px_side": M, "keel_bottom_px": KEEL_BOTTOM,
            "x": "keel px of Plans/Previews/sheer_keel.png (bow left); m from the stern post = (1588 - px) * 0.04118",
            "z": "m above the keel bottom",
            "sheets": {"1 stcuader": "lines E 1:75, 4.7625 mm/px, rotated 1.66 deg; sheer_keel.png frame rebuilt exactly (corr 0.985)",
                       "2 st2": "longitudinal section E 1:75, rotated 0.5 deg; registered by the lower ports (residual <= 3 px)",
                       "3 st3": "decks and boats E 1:75 (cathead, channels width)",
                       "4 st4": "spars at 1:75 (checks: heel from deck marks 2.14 vs sheet 2 2.23; tops agree with sheets 5/6 to ~0.5 m)",
                       "5 st5": "standing rigging profile ~1:100, rotated 0.73 deg; similarity fit on 12 lower ports",
                       "6 st6": "running rigging profile, rotated 1.0 deg; similarity fit on 12 lower ports",
                       "8": "anchors"}},
  "waterline": wl, "sheer": sheer,
  "deck_camber_m": V(None, "not on plans", est=0.3, est_src="period practice ~1/50 of the 15.5 m beam"),
  "deck_heights_amidships": {
      "orlop": V(round(float(deckf["orlop"](800)), 2), SRC2 + " at px 800", "high"),
      "lower": V(round(float(deckf["lower"](800)), 2), SRC2, "high"), "gun": V(round(float(deckf["lower"](800)), 2), "= lower (1st battery)", "high"),
      "gun_2": V(round(float(deckf["gun2"](800)), 2), SRC2, "high"), "upper_3": V(round(float(deckf["upper3"](800)), 2), SRC2, "high"),
      "upper": V(round(float(deckf["top4"](800)), 2), SRC2 + ": 4th deck (sheet 3 shows the waist opening, foso del combes, in it)", "high"),
      "poop": V(round(float(deckf["poop"](1250)), 2), SRC2 + " at px 1250", "high")},
  "ports": ports, "masts": masts, "bowsprit": bowsprit, "mizzen_rig": mizzen_rig, "rudder": rudder, "head": head,
  "stern": V(None, "skipped: another agent"),
  "notes": [
    "Усі виміри — з креслень Instituto de Historia y Cultura Naval 1983; скрипти Data/measure_*.py, накладки в Renders/measure/overlay_*.png.",
    "Седловатість палуб несиметрична: найнижче біля px 700-850, до корми підйом більший (1-ша батарея: 8.96 ніс / 8.27 / 8.87 корма).",
    "Планшир (rail) уже містить седловатість; генератор додає ще параболу sheer 0.2 — подвійний облік.",
    "Рангоут Trinidad вищий, ніж у моделі (скопійованої з Victory): клотики 68.4 / 74.1 / 58.5 м від низу кіля (модель 63.0 / 70.4 / 54.9).",
    "Щогли на Plano 2 майже прямовисні до кіля (фок -0.24 deg, грот +0.22, бізань +0.4); на аркушах 5/6 корпус має диферент 0.74 deg на корму.",
    "Висоти рей — з Plano 6 (марселі підняті), довжини — з Plano 4 (між нок-бугелями).",
    "Ватерлінія: аркуші 5/6 дають 6.95 / 7.60, а calado medio у штампі 7.94 — суперечність, див. waterline.note.",
    "Бізань стоїть на палубі 1-ї батареї (heel 8.8 м), а не на кілі.",
    "Бушприт без бом-утлегаря: лише baupres + botalon del foque; дві блінда-реї (cebadera, sobrecebadera).",
  ],
}
json.dump(data, open(os.path.join(ROOT, "Data", "shape_measured.json"), "w", encoding="utf-8"), ensure_ascii=False, indent=1)
print("written", {r: len(v) for r, v in ROWS.items()})

# ---------------- overlay on Plano 1
im = Image.open(os.path.join(OUT, "p1_side_x4.png")).convert("RGB"); d = ImageDraw.Draw(im)
def P(x, z): return (x * 4, KEEL_BOTTOM * 4 - z / M * 4)
def line(pts, c, w=4):
    if len(pts) > 1: d.line([P(*p) for p in pts], fill=c, width=w)
    for p in pts:
        q = P(*p); d.ellipse([q[0] - 5, q[1] - 5, q[0] + 5, q[1] + 5], outline=c, width=2)
for v in sheer["rail"].values(): line(v["v"], (255, 0, 0))
for wv in sheer["wales"]["v"]: line(wv["top"], (0, 170, 0)); line(wv["bottom"], (0, 110, 255))
for v in decks.values(): line(v["v"], (230, 120, 0), 3)
for v in sills.values():
    for x, z in v["v"]:
        q = P(x, z); d.line([q[0] - 14, q[1], q[0] + 14, q[1]], fill=(200, 0, 200), width=5)
for mm in masts.values():
    x = mm["x_px"]["v"]; d.line([P(x, mm["heel_z"]["v"]), P(x, 18)], fill=(0, 0, 0), width=3)
    ch = mm["channel"]; line([[ch["x0_px"]["v"], ch["z"]["v"]], [ch["x1_px"]["v"], ch["z"]["v"]]], (0, 200, 200), 6)
line(rudder["profile"]["v"]["aft_edge"], (255, 0, 0)); line(rudder["profile"]["v"]["fore_edge"], (255, 0, 0))
for rl in head["rails"]["v"]: line(rl, (0, 170, 0))
h = bowsprit["heel"]["v"]; s = math.radians(28.5)
line([h, [h[0] - 22.3 / M * math.cos(s), h[1] + 22.3 * math.sin(s)]], (255, 0, 255), 5)
q = P(head["cathead"]["x_px"]["v"], head["cathead"]["z"]["v"]); d.rectangle([q[0] - 12, q[1] - 12, q[0] + 12, q[1] + 12], outline=(255, 0, 0), width=4)
im.resize((im.width // 4, im.height // 4), Image.LANCZOS).save(os.path.join(OUT, "overlay_plano1_small.png"))
im.crop((0, 0, 2600, 2000)).resize((1300, 1000), Image.LANCZOS).save(os.path.join(OUT, "overlay_plano1_bow.png"))
im.crop((4400, 0, 6860, 2000)).resize((1230, 1000), Image.LANCZOS).save(os.path.join(OUT, "overlay_plano1_stern.png"))

# ---------------- overlay on Plano 6: yards (Plano 4 length at Plano 6 height) + mast heights
reg = json.load(open(os.path.join(OUT, "rig_registration.json")))["st6"]
Ai = np.linalg.inv(np.array([[reg["a"], -reg["b"]], [reg["b"], reg["a"]]]))
def inv6(kx, z):
    X, Yy = Ai @ (np.array([kx, KEEL_BOTTOM - z / M]) - np.array([reg["tx"], reg["ty"]])); return float(X), float(Yy)
im6 = Image.open(os.path.join(OUT, "st6_half.png")).convert("RGB"); d6 = ImageDraw.Draw(im6)
# the masts on sheet 6 stand square to the trimmed waterline: shift each yard to the drawn mast at its height
mast6 = {"Fore": lambda z: 300.3 + (z - 32.5) * (314.3 - 300.3) / (68.1 - 32.5), "Main": lambda z: 918.8 + (z - 35.8) * (946.8 - 918.8) / (71.3 - 35.8),
         "Mizzen": lambda z: 1357.1 + (z - 31.2) * (1332.8 - 1357.1) / (58.0 - 31.2)}
for n, mm in masts.items():
    for yd in mm["yards"]:
        z = yd["z"]["v"]; x = mast6[n](z); hl = yd["len"]["v"] / 2 / M
        d6.line([inv6(x - hl, z), inv6(x + hl, z)], fill=(255, 0, 0), width=7)
    for k, z in mm["heights_z"].items():
        if isinstance(z, (int, float)):
            p = inv6(mast6[n](z), z); d6.ellipse([p[0] - 16, p[1] - 16, p[0] + 16, p[1] + 16], outline=(0, 0, 255), width=6)
for wlz in ((222, 6.95), (1588, 7.60)):
    p = inv6(*wlz); d6.ellipse([p[0] - 18, p[1] - 18, p[0] + 18, p[1] + 18], outline=(255, 0, 255), width=7)
im6.resize((im6.width // 5, im6.height // 5), Image.LANCZOS).save(os.path.join(OUT, "overlay_plano6_small.png"))

# ---------------- overlay on Plano 2: deck fits
im2 = Image.open(os.path.join(OUT, "st2_x4.png")).convert("RGB"); d2 = ImageDraw.Draw(im2)
for v in decks.values():
    d2.line([(((x + 121.38) / 0.9982) * 4, 3982 - z / M * 4) for x, z in v["v"]], fill=(255, 0, 0), width=6)
for mm in masts.values():
    x = (mm["x_px"]["v"] + 121.38) / 0.9982 * 4; d2.line([(x, 3982 - mm["heel_z"]["v"] / M * 4), (x, 3982 - 17 / M * 4)], fill=(0, 0, 255), width=5)
sm = im2.resize((im2.width // 4, im2.height // 4), Image.LANCZOS)
sm.save(os.path.join(OUT, "overlay_plano2_small.png"))
print("overlays", sm.size)
