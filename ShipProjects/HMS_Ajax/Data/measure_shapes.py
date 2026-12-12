"""HMS Ajax: shape measurements off the plans -> shape_measured.json (issue #105). MEASURES ONLY, changes no model.

python measure_shapes.py        (needs Plans/*.tif; writes Data/shape_measured.json and Renders/measure/ov_*.png)

Views and frames (TIF px of the 400 dpi scans, 1 px = 4.572 mm real):
 * s2 "1765" = sheet 2 starboard profile 1765 (stern left). Its base line is the WATERLINE (the profile is drawn above
   the water only). keel px (generator, 0.04118 m, bow left) = (12195 - x) * F, as in make_params.py.
 * s2 "1802" = sheet 2 profile 1802 (same hull, same attitude: x_1765 = x_1802 - 6 by the station ticks 6..1,
   y_1765 = y_1802 - 2213 by correlation). The only outside view with the keel under the water.
 * s2 "sec" = sheet 2 'Sezione longitudinale' (inboard profile: keel, WL, all decks). x_1765 = x_sec - 161 (ticks).
 * s2 "midsec" = sheet 2 midship section (ordinata maestra): camber, deck heights, keel and WL at the midship station.
 * s1 = sheet 1 rigged profile 1765; s1 = s2 * 1.003 + offset, s2 (1100, 700) -> s1 (1904, 9628) (make_params.py).
Finding: the 1802 profile and the inboard section both draw the keel at a DRAG to the waterline (0.58 / 0.70 deg,
draught ~4.81 m aft, ~4.36 m forward), while sheet 3 (backbone, used for the hull) has a level keel. So every height
here is given in the KEEL frame (z = m above the keel bottom, keel level, as the generator builds), converted with
the local draught: z = draught(x) + (WL_1765(x) - y) * M.   make_params.py's z2(y) = (3060 - y) * M ignores the drag:
z_keel - z2 = +0.13 m at the stern post ... 0 near the main mast ... -0.23 m at the stem.
"""
import json, os, sys
import numpy as np
from PIL import Image, ImageDraw
HERE = os.path.dirname(os.path.abspath(__file__))
sys.path.insert(0, HERE)
from measure_trace import sheet, follow
from measure_bands import band, runs
ROOT = os.path.dirname(HERE)
OUT = os.path.join(ROOT, "Renders", "measure")
M = 0.004572; F = M / 0.04118
def kx(x): return round((12195 - x) * F, 1)               # s2 1765 x -> keel px
def xm(x): return round((x - 1775) * M, 2)                 # s2 1765 x -> m forward of the stern post (keel px 1156.9)
POST_PX = kx(1775)
S2 = sheet(2)

# ---------------- waterline / keel fits -------------------------------------------------------------------------
def fit_line(pts, tol=4):
    P = np.array(pts, float); p = np.polyfit(P[:, 0], P[:, 1], 1)
    for _ in range(4):
        m = abs(P[:, 1] - np.polyval(p, P[:, 0])) < tol; p = np.polyfit(P[m, 0], P[m, 1], 1)
    return p, float(np.std(P[m, 1] - np.polyval(p, P[m, 0]))), int(m.sum())
def lowest_black(y0, y1, xs):
    out = []
    for x in xs:
        ys = np.nonzero(S2[y0:y1, x - 2:x + 3].all(1))[0]
        if len(ys): out.append((x, y0 + ys.max()))
    return out
def hline(y0, y1, xs, w=15, minf=0.5):
    out = []
    for x in xs:
        c = S2[y0:y1, x - w:x + w].mean(1)
        if c.max() > minf: out.append((x, y0 + int(c.argmax())))
    return out
K02, k02s, _ = fit_line(lowest_black(5200, 5340, range(2100, 9300, 100)))
W02, w02s, _ = fit_line(hline(4230, 4280, list(range(700, 1300, 50)) + list(range(10800, 11800, 50)), 20, 0.3))
KSC, ksc_s, _ = fit_line(lowest_black(11380, 11600, range(1900, 10000, 100)))
WSC, wsc_s, _ = fit_line(hline(10440, 10520, list(range(950, 1350, 25)) + list(range(10900, 11500, 25))))
# 1765 base line (= WL) is not quite straight on the scan: keep it as measured points, interpolate
B65 = hline(2020, 2080, range(1300, 11200, 100), 75, 0.9)
B65x = np.array([p[0] for p in B65], float); B65y = np.array([p[1] for p in B65], float)
def wl65(x): return float(np.interp(x, B65x, B65y))
def draught_02(x): return (np.polyval(K02, x + 6) - np.polyval(W02, x + 6)) * M
def draught_sc(x): return (np.polyval(KSC, x + 161) - np.polyval(WSC, x + 161)) * M
def draught(x): return 0.5 * (draught_02(x) + draught_sc(x))
def z65(x, y): return round(draught(x) + (wl65(x) - y) * M, 3)        # 1765 profile point -> keel frame
def zsec(xs, y): return round((np.polyval(KSC, xs) - y) * M, 3)       # inboard section point -> keel frame
def z02(x2, y): return round((np.polyval(K02, x2) - y) * M, 3)        # 1802 profile point -> keel frame
def s1to2(x, y): return 1100 + (x - 1904) / 1.003, 700 + (y - 9628) / 1.003
def z1(x1, y1):
    x, y = s1to2(x1, y1); return z65(x, y)
def z2_old(y): return (3060 - y) * M                                   # make_params.py's frame

def V(v, src, conf="high", **kw):
    d = {"v": v, "src": src, "conf": conf}; d.update(kw); return d
def line_pts(pts, conv, every=1, xcol=0):
    """[(x1765, y)] -> [[keel px, z, m from post], ...]"""
    return [[kx(x), conv(x, y), xm(x)] for x, y in pts[::every]]
def thin(pts, n=15):
    if len(pts) <= n: return pts
    idx = np.linspace(0, len(pts) - 1, n).round().astype(int); return [pts[i] for i in idx]

R = {"ship": "HMSAjax",
     "scale": {"m_per_px_side": 0.04118, "m_per_tif_px": M,
               "sheets": {"1": "rigged profile 1765 (left) + bow view 1802; s1 = s2*1.003 + offset, s2 (1100,700) -> s1 (1904,9628)",
                          "2": "profiles 1765 (WL-only) and 1802 (with the bottom), deck plan, stern/bow views, inboard "
                               "section ('Sezione longitudinale'), midship section; 1765 x = 1802 x - 6 = section x - 161",
                          "3": "backbone + bulkheads (level keel; hull built from it)",
                          "keel_px": "keel px = (12195 - x_s2_1765) * 0.111025; x_m = metres forward of the stern post "
                                     "(keel px %.1f)" % POST_PX,
                          "z": "m above the keel bottom with the keel LEVEL (generator frame). See notes: plans draw the "
                               "keel at a drag to the WL."}}}
R["notes"] = []
# ---------------- waterline ------------------------------------------------------------------------------------
stem_x = 10690    # stem at the WL on the 1765/1802 profiles
ang02 = np.degrees(np.arctan(K02[0] - W02[0])); angsc = np.degrees(np.arctan(KSC[0] - WSC[0]))
mid_x = 6526      # midship station (tick 'crossed square')
R["waterline"] = {
    "z_aft": V(round(draught(1775), 3), "sheet 2: keel bottom line vs waterline, 1802 profile (%.3f) and inboard section "
               "(%.3f), averaged, at the stern post" % (draught_02(1775), draught_sc(1775))),
    "z_fwd": V(round(draught(stem_x), 3), "same, at the stem on the WL (1802 %.3f, section %.3f)" % (draught_02(stem_x), draught_sc(stem_x))),
    "z_mid": V(round(draught(mid_x), 3), "same at the midship station; midship section on sheet 2 gives 4.535 (keel 5895, WL 4903)"),
    "x_aft_px": kx(1775), "x_fwd_px": kx(stem_x),
    "drag_deg": V(round(-0.5 * (ang02 + angsc), 3), "keel line vs WL: 1802 profile %.3f deg, section %.3f deg" % (-ang02, -angsc), "high"),
    "model_now": {"waterline_z": 4.66, "level": True},
}
# ---------------- decks off the inboard section -----------------------------------------------------------------
UPPER_SEC = [(1340, 9599), (1540, 9613), (1740, 9627), (1940, 9641), (2140, 9653), (2340, 9666), (2540, 9675),
             (2740, 9687), (2940, 9696), (3140, 9705), (3350, 9703), (3800, 9719), (4100, 9729), (4400, 9737),
             (4700, 9747), (5000, 9754), (5300, 9759), (8500, 9735), (8800, 9727), (9400, 9709), (9780, 9694),
             (9980, 9685), (10180, 9675), (10440, 9664), (10640, 9650)]          # top (deck) line of the deck pair
WAIST_SEC = [(5450, 9799), (5900, 9805), (6100, 9808), (6300, 9809), (6500, 9810), (6700, 9809), (6920, 9798),
             (7120, 9798), (7320, 9797), (7540, 9794), (7740, 9793), (7940, 9789), (8140, 9785), (8340, 9774)]
bat = follow(2, (6000, 10186), (1500, 10600), minfill=0.6, tol=4)
orl = follow(2, (6000, 10568), (1800, 10500), minfill=0.6, tol=4)
orl_f = follow(2, (9000, 10600), (8000, 10600), minfill=0.6, tol=4)
def sec_line(pts):
    return [[kx(xs - 161), zsec(xs, y), xm(xs - 161)] for xs, y in pts]
deck_upper = sec_line(UPPER_SEC); deck_waist = sec_line(WAIST_SEC)
deck_bat = sec_line(thin(bat, 18)); deck_orl = sec_line(thin(orl, 15))
# compare with sheet 3 (make_params DECK3, level keel)
DECK3 = [(1250, 935), (1739, 997), (1933, 1013), (2320, 1042), (2940, 1081), (4128, 1134), (5307, 1175), (5900, 1202),
         (7100, 1212), (8300, 1191), (8857, 1191), (9300, 1174), (9689, 1166), (10085, 1152), (10282, 1152), (10600, 1150)]
d3 = sorted([[round((12190 - x) * F, 1), round((2930 - y) * M, 3)] for x, y in DECK3])
def interp_line(L, px):
    L = sorted(L); return float(np.interp(px, [p[0] for p in L], [p[1] for p in L]))
cmp3 = [[p, round(interp_line([q[:2] for q in deck_upper], p) - interp_line(d3, p), 3)] for p in (150, 300, 450, 600, 800, 950, 1050)]
R["sheer"] = {
    "upper_deck": V(deck_upper, "sheet 2 inboard section, top line of the upper deck (quarterdeck and forecastle; the "
                    "waist is open, see upper_deck_waist_gangway), keel frame", "high",
                    vs_sheet3_dz=cmp3, vs_sheet3_note="section minus sheet 3 (make_params DECK3) at keel px: aft/fwd ends "
                    "differ, sheet 3 deck shape is a kit part; section is the drawn ship"),
    "upper_deck_waist_gangway": V(deck_waist, "sheet 2 section: line across the waist (gangway level, ~0.18 m below the "
                                  "quarterdeck line produced)", "med"),
    "gun_deck": V(deck_bat, "sheet 2 section: battery deck (ponte di batteria) top line, traced", "high"),
    "lower_deck": V(None, "not on plans: frigate, single gun deck; the deck below the battery deck is the orlop"),
    "orlop": V(deck_orl, "sheet 2 section: orlop/platform line near the WL (sheet 3 part 21 'frapponte'), traced, aft part to x_sec 7960", "high"),
    "orlop_fwd": V(sec_line(thin(orl_f, 12)), "sheet 2 section: forward platform, ~0.27 m lower than the aft one (step at x_sec ~7980)", "high"),
}
# ---------------- 1765 profile lines ------------------------------------------------------------------------------
RAIL2 = [(1300, 930), (1600, 950), (2000, 985), (2500, 992), (3000, 998), (4000, 1022), (5000, 1036), (5880, 1042),
         (5930, 1240), (7920, 1240), (7960, 1050), (8500, 1046), (9500, 1036), (10100, 1035), (10350, 1028)]
TR = {}
for k, (x, y, lim) in {"qd_open_rail": (4000, 1038, (1150, 5900)), "qd_cap": (4000, 1115, (1150, 5900)),
                       "qd_cap_black_bot": (4000, 1143, (1150, 5900)), "qd_frieze_bot": (4000, 1251, (1150, 4600)),
                       "fc_open_rail": (8800, 1033, (7900, 10500)), "fc_cap": (8800, 1113, (7900, 10500)),
                       "waist_rail": (6400, 1075, (5800, 8000)), "waist_planksheer": (6400, 1260, (5800, 8000))}.items():
    TR[k] = follow(2, (x, y), lim, minfill=0.55, tol=3)
mw = band(2, 6000, 1796, 1985, (1200, 11000), tmin=60)
mw_top = [(x, t) for x, t, b in mw]; mw_bot = [(x, b) for x, t, b in mw if b is not None]
# channel wale: solid band ~40 px, broken by the channels; samples off column runs (see measure log)
CW = [(1900, 1311, 1353), (2000, 1313, 1355), (3050, 1377, 1420), (3500, 1395, 1437)]
for x, t, b in band(2, 6000, 1447, 1491, (5450, 8100), tmin=25, jump=10):
    CW.append((x, t, b))
CW += [(9500, 1359, 1398), (9700, 1345, 1379), (9900, 1327, 1364), (10100, 1308, 1343)]
CW = sorted(set(CW))
R["sheer"].update({
    "rail": V(line_pts(RAIL2, z65), "sheet 2 1765 profile: make_params RAIL2 (top of the side: quarterdeck/forecastle "
              "bulwark tops incl. the open rail, waist planksheer), re-converted to the keel frame; NOT minus the "
              "generator sheer (absolute heights)", "high"),
    "bulwark_cap_qd": V(line_pts(thin(TR["qd_cap"]), z65), "sheet 2 1765: top of the quarterdeck bulwark cap rail, traced", "high"),
    "bulwark_cap_fc": V(line_pts(thin(TR["fc_cap"]), z65), "sheet 2 1765: forecastle bulwark cap rail, traced", "high"),
    "open_rail_qd": V(line_pts(thin(TR["qd_open_rail"]), z65), "sheet 2 1765: open (hammock) rail on stanchions above the "
                      "quarterdeck bulwark, traced", "high"),
    "open_rail_fc": V(line_pts(thin(TR["fc_open_rail"]), z65), "sheet 2 1765: same over the forecastle", "high"),
    "waist_rail": V(line_pts(thin(TR["waist_rail"]), z65), "sheet 2 1765: open rail of the waist (stanchions)", "high"),
    "waist_planksheer": V(line_pts(thin(TR["waist_planksheer"]), z65), "sheet 2 1765: planksheer of the waist", "high"),
})
R["sheer"]["wales"] = [
    {"name": "main_wale_black", "top": V(line_pts(thin(mw_top), z65), "sheet 2 1765: top edge of the black main wale band, traced", "high"),
     "bottom": V(line_pts(thin(mw_bot), z65), "same, bottom edge (black paint, tapers toward the ends)", "high")},
    {"name": "channel_wale_black", "top": V(line_pts(thin([(x, t) for x, t, b in CW]), z65), "sheet 2 1765: top of the black "
     "channel wale (hidden behind the channels 2100-2950, 3700-5450, 8200-9300)", "med"),
     "bottom": V(line_pts(thin([(x, b) for x, t, b in CW]), z65), "same, bottom", "med")}]
R["sheer"]["paint_bands"] = [
    {"name": "qd_cap_rail_black", "top": V(line_pts(thin(TR["qd_cap"]), z65), "sheet 2 1765 cap rail top", "high"),
     "bottom": V(line_pts(thin(TR["qd_cap_black_bot"]), z65), "sheet 2 1765 cap rail bottom", "high")},
    {"name": "qd_frieze_blue", "top": V(line_pts(thin(TR["qd_cap_black_bot"]), z65), "under the cap rail", "high"),
     "bottom": V(line_pts(thin(TR["qd_frieze_bot"]), z65), "sheet 2 1765: lower moulding of the frieze panels", "med")}]
# ---------------- ports -------------------------------------------------------------------------------------------
from measure_ports import rect, LOWER
def white_box(cx, cy):
    col = S2[:, cx - 4:cx + 5].any(1); y0 = cy
    while not col[y0 - 1]: y0 -= 1
    y1 = cy
    while not col[y1 + 1]: y1 += 1
    row = S2[cy - 4:cy + 5, :].any(0); x0 = cx
    while not row[x0 - 1]: x0 -= 1
    x1 = cx
    while not row[x1 + 1]: x1 += 1
    return x0, y0, x1, y1
low = []
for cx, cy in LOWER:
    x0, _, x1, yb = rect(cx, cy, 80, 85)
    rows = [y for y in range(yb - 240, yb - 160) if S2[y, cx - 60:cx + 60].mean() >= 0.75]
    yt = (max(rows) - 5) if rows else None      # lid top line sits just under the channel wale: take its lower edge - 5
    low.append((x0, yt, x1, yb, cx))
qd = [white_box(c, 1185) for c in (3216, 3838, 4634, 5136)]
fc = [white_box(8755, 1200), (9352, 1125, 9488, 1243)]
R["sheer"]["port_sills"] = {
    "Lower": V([[kx(c), z65(c, yb), xm(c)] for x0, yt, x1, yb, c in low], "sheet 2 1765: bottom edge of each closed lid "
               "(lid overlaps the port by its rim; sill ~ lid bottom - 0.05..0.1 m)", "med"),
    "Quarter": V([[kx((a + c) / 2), z65((a + c) / 2, d), xm((a + c) / 2)] for a, b_, c, d in qd], "sheet 2 1765: bottom of the "
                 "open port cut in the frieze (white opening)", "high"),
    "Upper": V([[kx((a + c) / 2), z65((a + c) / 2, d), xm((a + c) / 2)] for a, b_, c, d in fc], "sheet 2 1765: forecastle "
               "ports (2nd one behind the fore mast: low)", "med")}
lw = [round((x1 - x0) * M, 2) for x0, yt, x1, yb, c in low if x1 - x0 > 150]
lh = [round((yb - yt) * M, 2) for x0, yt, x1, yb, c in low if yt]
R["ports"] = {
    "Lower": {"lid_w": V(round(float(np.median(lw)), 2), "sheet 2 1765, median lid width (outer rectangle)", "high"),
              "lid_h": V(round(float(np.median(lh)), 2), "sheet 2 1765, median lid height", "med"),
              "size_w": V(None, "port opening hidden by the closed lids", est=round(float(np.median(lw)) - 0.1, 2),
                          est_src="lid minus rim 0.05 m each side"),
              "lid_boxes_px": [[kx(x0), kx(x1), z65(c, yb), z65(c, yt) if yt else None] for x0, yt, x1, yb, c in low],
              "x_list_px": [kx(c) for *_, c in low]},
    "Quarter": {"size_w": V(round(float(np.median([(c - a) * M for a, b_, c, d in qd])), 2), "sheet 2 1765 white openings", "high"),
                "size_h": V(round(float(np.median([(d - b_) * M for a, b_, c, d in qd])), 2), "same (top = under the cap rail)", "med"),
                "boxes": [[kx(a), kx(c), z65(a, d), z65(a, b_)] for a, b_, c, d in qd],
                "x_list_px": [kx((a + c) / 2) for a, b_, c, d in qd]},
    "Upper": {"size_w": V(round((fc[0][2] - fc[0][0]) * M, 2), "sheet 2 1765, aft forecastle port", "high"),
              "size_h": V(round((fc[0][3] - fc[0][1]) * M, 2), "same", "high"),
              "x_list_px": [kx((a + c) / 2) for a, b_, c, d in fc]},
    "model_now": {"Lower": [0.78, 0.72], "Quarter": [0.48, 0.42], "Upper": [0.48, 0.42]}}
# ---------------- midship section: camber and deck heights ----------------------------------------------------------
# midship section, sheet 2: centre line x 17330, WL y 4903, keel bottom y 5895; deck top lines at x off centre
MS = {"battery": {16450: 4631, 16800: 4608, 17200: 4590, 17450: 4587, 17650: 4589, 18100: 4608, 18250: 4618},
      "upper": {16450: 4212, 16800: 4195, 17200: 4179, 17450: 4177, 17650: 4179, 18100: 4199, 18250: 4209},
      "orlop": {16450: 5006, 16800: 4986, 17200: 4969, 17450: 4967, 17650: 4970, 18100: 4993, 18250: 5003}}
cam = {}
for k, d in MS.items():
    u = np.array([(x - 17330) * M for x in d]); h = np.array([(5895 - y) * M for y in d.values()])
    c = np.polyfit(u ** 2, h, 1)            # h = h0 - k u^2
    cam[k] = (round(float(c[1]), 3), round(float(-c[0]), 4))
half_in = (17330 - 16330) * M                # inner side of the frame at the battery deck (~16330)
R["deck_camber_m"] = V(round(cam["battery"][1] * half_in ** 2, 3), "sheet 2 midship section: parabola through the "
                       "battery deck top line, rise at the centre over the deck at the side (half-width %.2f m); "
                       "upper %.3f, orlop %.3f" % (half_in, cam["upper"][1] * half_in ** 2, cam["orlop"][1] * half_in ** 2), "high",
                       k_per_m2={k: v[1] for k, v in cam.items()})
R["deck_heights_amidships"] = {
    "lower": V(None, "not on plans (single gun deck)"),
    "orlop": V(cam["orlop"][0], "sheet 2 midship section, centre, keel bottom y 5895", "high"),
    "gun": V(cam["battery"][0], "same, battery deck top at the centre", "high"),
    "upper": V(cam["upper"][0], "same, upper deck/gangway line at the centre", "high"),
    "wl": V(round((5895 - 4903) * M, 3), "same section: WL y 4903", "high"),
    "spacing_gun_upper": round(cam["upper"][0] - cam["battery"][0], 3), "model_default_spacing": 2.2}
json.dump(R, open(os.path.join(OUT, "_partial.json"), "w"), indent=1)
print("part 1 ok; drag", R["waterline"]["drag_deg"]["v"], "z_aft", R["waterline"]["z_aft"]["v"], "z_fwd", R["waterline"]["z_fwd"]["v"])
print("vs sheet3", cmp3); print("camber", cam)

# ---------------- rig off sheet 1 (s1 TIF px) ------------------------------------------------------------------------
# SPARS_S1 of make_params.py re-checked on crops (Renders/measure/s1_*.png); fore cap corrected 6350 -> 6445
S1 = {"fore_truck": 1842, "fore_tgallant_yard": 3122, "fore_topmast_cap": 4075, "fore_crosstrees": 4550,
      "fore_topsail_yard": 4749, "fore_cap": 6445, "fore_top": 7105, "fore_course_yard": 7514,
      "main_truck": 843, "main_topmast_cap": 3340, "main_crosstrees": 3805, "main_cap": 5895, "main_top": 6662,
      "main_course_yard": 7155,
      "mizzen_truck": 4022, "mizzen_hounds": 4465, "mizzen_cap": 6650, "mizzen_top": 7150, "mizzen_crossjack_yard": 7530,
      "mizzen_topsail_yard": 5995}
MX = {"Fore": 10282, "Main": 6295, "Mizzen": 3909}            # s1 x of each mast near the tops (for the draught term)
def Z(mast, key): return z1(MX[mast], S1[key])
# horizontal extents on s1 (x0, x1): caps, top platforms, crosstrees/trestletrees; heights of the cap blocks
EXT = {"Fore": {"cap": (10155, 10510, 6445, 6530), "top": (9920, 10710), "xtrees": (10160, 10650),
                "tm_cap": (10295, 10550, 4075, 4140), "shrouds_top": 4, "shrouds_tg": 3},
       "Main": {"cap": (6010, 6330, 5895, 5945), "top": (5810, 6700), "xtrees": (6030, 6420),
                "tm_cap": (6120, 6430, 3340, 3400), "shrouds_top": 5, "shrouds_tg": 3},
       "Mizzen": {"cap": (3720, 3960, 6650, 6715), "top": (3610, 4120), "xtrees": None, "tm_cap": None,
                  "shrouds_top": 3, "shrouds_tg": 0}}
def L1(a, b): return round(abs(b - a) / 1.003 * M, 2)       # s1 px length -> m
# heels off the inboard section (keel frame): main step (5610, 11135), fore (9580, 11057), mizzen on the orlop (3265, 10515)
HEEL = {"Main": (5610, 11135), "Fore": (9580, 11057), "Mizzen": (3265, 10515)}
P = json.load(open(os.path.join(HERE, "build_params.json"), encoding="utf-8"))
kit = 0.078
def kitm(v): return round(v * kit, 2)
masts = {}
for m in ("Fore", "Main", "Mizzen"):
    pm = P["masts"][m]; e = EXT[m]; lm = m.lower()
    heel = zsec(*HEEL[m])
    cap_top = Z(m, lm + "_cap"); top = Z(m, lm + "_top")
    d = {"x_px": V(pm["x_px"], "make_params (sheet 2 profile at the upper deck), reused", "high"),
         "rake_deg": V(pm["rake"], "make_params (sheet 2 profile, WL frame), reused; relative to the level keel subtract "
                       "the drag %.2f deg" % R["waterline"]["drag_deg"]["v"], "med",
                       keel_frame=round(pm["rake"] - R["waterline"]["drag_deg"]["v"], 2)),
         "heel_z": V(heel, "sheet 2 inboard section: foot of the mast on its step (%s)" % ("orlop platform" if m == "Mizzen" else "keelson"), "med",
                     model_now=pm["heel_z"]),
         "cap": V([L1(e["cap"][0], e["cap"][1]), None, L1(e["cap"][2], e["cap"][3])], "sheet 1: lower cap block, fore-aft "
                  "length and depth (athwart width not on the profile)", "high"),
         "cap_top_z": V(cap_top, "sheet 1 lower cap top", "high"),
         "trestletrees_z": V(top, "sheet 1: top platform upper surface (trestletrees just under it)", "high"),
         "top_platform": {"length": V(L1(*e["top"]), "sheet 1: platform fore-aft, aft rim to front edge", "high"),
                          "width": V(None, "not on the 1765 profile (athwart)"),
                          "front": V("round", "sheet 1 1802 bow view / period practice", "low")},
         "doubling_lower": V(round(cap_top - top, 2), "sheet 1: cap top - top platform", "high"),
         "lower": {"len": V(round(cap_top - heel, 2), "cap top (sheet 1) - heel (section)", "med", model_now=kitm(pm["lower"][0])),
                   "dia": V(None, "not measurable (shaded, rigging over it)", est=kitm(pm["lower"][1]), est_src="model")},
         "shrouds": {"lower": V({"Fore": 6, "Main": 8, "Mizzen": 5}[m], "sheet 2 1765: large deadeyes on the channel", "med"),
                     "top": V(e["shrouds_top"], "sheet 1: topmast deadeyes at the top", "high"),
                     "tgallant": V(e["shrouds_tg"], "sheet 1: deadeyes/shrouds at the crosstrees", "high" if e["shrouds_tg"] else "med")},
         "backstays": V(None, "not countable on sheet 1 (rigging overlaps)", est={"Fore": 2, "Main": 2, "Mizzen": 1}[m],
                        est_src="Steel 1794, 32-gun frigate", conf="low")}
    if e["tm_cap"]:
        tmc = Z(m, lm + "_topmast_cap"); xt = Z(m, lm + "_crosstrees"); truck = Z(m, lm + "_truck")
        d.update({"top": {"len": V(round(tmc - top, 2), "sheet 1: topmast cap top - top platform", "high", model_now=kitm(pm["top"][0]))},
                  "tgallant": {"len": V(round(truck - xt, 2), "sheet 1: truck - crosstrees (pole included)", "high", model_now=kitm(pm["tgallant"][0])),
                               "pole": V(None, "royal pole not separable on sheet 1")},
                  "doubling_top": V(round(tmc - xt, 2), "sheet 1: topmast cap top - crosstrees", "high"),
                  "topmast_cap": V([L1(e["tm_cap"][0], e["tm_cap"][1]), None, L1(e["tm_cap"][2], e["tm_cap"][3])], "sheet 1", "high"),
                  "crosstrees": {"length": V(L1(*e["xtrees"]), "sheet 1: fore-aft extent of the crosstrees/trestletrees", "high"),
                                 "width": V(None, "not on the profile"), "z": V(xt, "sheet 1", "high")},
                  "truck_z": V(truck, "sheet 1", "high")})
    else:   # mizzen: pole topmast to the hounds, short pole to the truck, no crosstrees
        hz = Z(m, "mizzen_hounds"); truck = Z(m, "mizzen_truck")
        d.update({"top": {"len": V(round(hz - top, 2), "sheet 1: hounds of the pole topmast - top", "high", model_now=kitm(pm["top"][0]))},
                  "tgallant": {"len": V(round(truck - hz, 2), "sheet 1: pole above the hounds to the truck (no topgallant mast)", "high",
                                        model_now=kitm(pm["tgallant"][0])), "pole": V(round(truck - hz, 2), "sheet 1", "high")},
                  "doubling_top": V(None, "no doubling: pole topmast"),
                  "crosstrees": V(None, "none on sheet 1 (hounds only)", "high"), "truck_z": V(truck, "sheet 1", "high")})
    # yards (lengths iron to iron on sheet 1, from make_params comments; z of the set yards)
    yl = {"Fore": [("Course", 20.8, "fore_course_yard"), ("Topsail", 13.8, "fore_topsail_yard"), ("Topgallant", 8.9, "fore_tgallant_yard")],
          "Main": [("Course", 23.7, "main_course_yard"), ("Topsail", 16.2, None), ("Topgallant", 10.4, None)],
          "Mizzen": [("Crossjack", 17.7, "mizzen_crossjack_yard"), ("Topsail", 11.4, "mizzen_topsail_yard")]}[m]
    d["yards"] = [{"name": n, "len": V(l, "sheet 1, iron to iron (make_params, re-read)", "high"),
                   "z": V(Z(m, k) if k else None, "sheet 1 yard axis" if k else "drawn lowered on the cap on sheet 1: hoisted height not on plans",
                          "high" if k else "low"), "dia": V(None, "not measured", est=kitm(y[1]))}
                  for (n, l, k), y in zip(yl, pm["yards"])]
    d["yard_z_model"] = pm.get("yard_z")
    masts[m] = d
# mizzen topsail yard on sheet 1 is drawn at y 5995 (set, not on the cap): give it
R["masts"] = masts
# channels (sheet 2 1765 profile): extents from the deadeyes (+-0.25 m), board top line under the deadeyes
CH = {"Mizzen": (2150, 2905, 1362, 5), "Main": (3760, 5445, 1405, 8), "Fore": (8240, 9195, 1388, 6)}
for m, (a, b_, y, n) in CH.items():
    masts[m]["channel"] = {"x0_px": V(kx(b_ + 55), "sheet 2 1765: fore end (deadeye + 0.25 m)", "med"),
                           "x1_px": V(kx(a - 55), "sheet 2 1765: aft end", "med"),
                           "z": V(z65((a + b_) / 2, y), "sheet 2 1765: top of the channel board under the deadeyes, mid", "med"),
                           "out": V(None, "not measured (deck plan shows it, not read)"),
                           "deadeyes": n}
# ---------------- bowsprit, jibboom, spritsail yard -----------------------------------------------------------------
bs_heel_s = (9730, 10080)                                   # section: heel on the battery deck against the fore bitts
bs_heel = (bs_heel_s[0] - 161, None)
steeve_wl = 31.44                                           # s2 1765 stub, upper and lower edge fits (both 31.4 deg)
cap1 = (13300, 8730); jbend1 = (14830, 7870); jbheel1 = (12750, 9130)
def pt1(p):
    x, y = s1to2(*p); return [kx(x), z65(x, y), xm(x)], (x, y)
cap_k, cap2 = pt1(cap1); jbe_k, jbe2 = pt1(jbend1); jbh_k, jbh2 = pt1(jbheel1)
heel_k = [kx(bs_heel[0]), zsec(*bs_heel_s), xm(bs_heel[0])]
def dist(a, b): return round(float(np.hypot((a[2] - b[2]), (a[1] - b[1]))), 2)
spr_l = (11330, 14625); spr_iron = (11500, 14460); spr_y = 9240
R["bowsprit"] = {
    "heel": V(heel_k[:2], "sheet 2 inboard section: heel on the battery deck at the fore bitts (x_m %.2f)" % heel_k[2], "med"),
    "steeve_deg": V(round(steeve_wl - R["waterline"]["drag_deg"]["v"], 2), "sheet 2 1765 profile: bowsprit stub, upper/lower "
                    "edge fits 31.4 deg to the WL; minus the drag = to the level keel. Sheet 1 agrees (~29-30 deg)", "high",
                    to_wl=steeve_wl, model_now=P["masts"]["Bowsprit"]["steeve"]),
    "cap": V(cap_k[:2], "sheet 1: bowsprit cap (jack staff foot)", "med"),
    "len": V(dist(heel_k, cap_k), "heel (section) to cap (sheet 1) along the spar", "med", model_now=kitm(P["masts"]["Bowsprit"]["length"][0])),
    "dia": V(round(138 * M * np.cos(np.radians(31.4)), 2), "sheet 2 stub: edge to edge normal to the spar (incl. fish/rounding)", "med",
             model_now=kitm(P["masts"]["Bowsprit"]["length"][1])),
    "jibboom": V(dist(jbh_k, jbe_k), "sheet 1: heel at the spritsail-yard saddle (low) to the boom end", "med",
                 outboard_of_cap=dist(cap_k, jbe_k), end=jbe_k[:2], model_now=kitm(P["masts"]["Bowsprit"]["jib"][0])),
    "flying_jibboom": V(None, "none on sheet 1 (1765)", "high", model_now=kitm(P["masts"]["Bowsprit"]["flying"][0])),
    "spritsail_yard": V(round((spr_iron[1] - spr_iron[0]) / 1.003 * M, 2), "sheet 1: iron to iron (tip to tip %.2f m), axis "
                        "z %.2f at keel px %.1f" % ((spr_l[1] - spr_l[0]) / 1.003 * M, z1(12978, spr_y), kx(s1to2(12978, spr_y)[0])),
                        "high", z=z1(12978, spr_y), x_px=kx(s1to2(12978, spr_y)[0]), model_now=13.6)}
# ---------------- mizzen: lateen ---------------------------------------------------------------------------------------
lat_hi = (2045, 6270); lat_lo = (5385, 9550)
lh_k, _ = pt1(lat_hi); ll_k, _ = pt1(lat_lo)
ang = np.degrees(np.arctan2(lh_k[1] - ll_k[1], (ll_k[2] - lh_k[2])))
R["mizzen_rig"] = {"lateen": V(True, "sheet 1 (1765): long lateen yard crossing the mizzen, no boom, no gaff", "high"),
                   "lateen_yard": V({"aft_end": lh_k[:2], "fwd_end": ll_k[:2], "len": dist(lh_k, ll_k), "angle_deg": round(float(ang), 1)},
                                    "sheet 1: yard ends (2045,6270) and (5385,9550) TIF; angle to the level keel", "med"),
                   "boom_z": V(None, "no boom on sheet 1"), "boom_len": V(None, "no boom on sheet 1"),
                   "gaff_z": V(None, "no gaff on sheet 1"), "gaff_len": V(None, "no gaff"), "gaff_angle_deg": V(None, "no gaff"),
                   "model_now": {"boom": kitm(P["masts"]["Mizzen"]["boom"][0]), "gaff": kitm(P["masts"]["Mizzen"]["gaff"][0]),
                                 "gaff_angle": 40}}
# ---------------- rudder (1765 above WL, 1802 below) ------------------------------------------------------------------
r65_aft = [(1460, 1660), (1462, 1760), (1465, 1835), (1468, 1935), (1460, 2035)]
r65_fwd = [(1560, 2035), (1583, 1935), (1570, 1835), (1566, 1735), (1546, 1660)]
r02_aft = [(1468, 5290), (1462, 5000), (1448, 4700), (1451, 4300)]
r02_fwd = [(1612, 4250), (1640, 4500), (1670, 4700), (1700, 4900), (1730, 5100), (1760, 5290)]
prof = ([[kx(x), z65(x, y)] for x, y in r65_aft] + [[kx(x - 6), z02(x, y)] for x, y in reversed(r02_aft)][::-1][::-1])
aft = [[kx(x), z65(x, y)] for x, y in r65_aft] + [[kx(x - 6), z02(x, y)] for x, y in r02_aft[::-1]][::-1]
outline = ([[kx(x), z65(x, y)] for x, y in r65_aft] + [[kx(x - 6), z02(x, y)] for x, y in sorted(r02_aft, key=lambda p: p[1])] +
           [[kx(x - 6), z02(x, y)] for x, y in sorted(r02_fwd, key=lambda p: -p[1])] + [[kx(x), z65(x, y)] for x, y in r65_fwd])
R["rudder"] = {"profile": V(outline, "aft edge down then forward edge up: sheet 2 1765 profile above the WL, 1802 profile "
                            "below the WL (same aft edge x on both); [keel px, z]", "med"),
               "head_z": V(z65(1460, 1660), "sheet 2 1765: rudder head enters the counter", "med"),
               "width_wl": V(round((1612 - 1450) * M, 2), "sheet 2 1802 at the WL", "high"),
               "width_heel": V(round((1760 - 1468) * M, 2), "sheet 2 1802 at the keel", "high"),
               "fwd_edge_rake_deg": V(round(float(np.degrees(np.arctan((1760 - 1612) / (5290 - 4250)))) - R["waterline"]["drag_deg"]["v"], 1),
                                      "sheet 2 1802, to the keel normal (sheet 3 post ~8.8 deg)", "med"),
               "pintles_z": V([z02(1600, y) for y in (4470, 4800, 5110)], "sheet 2 1802: pintle straps below the WL", "med"),
               "model_now": P["rudder"]}
# ---------------- head -------------------------------------------------------------------------------------------------
HR = [[(10270, 1160), (10350, 1220), (10450, 1265), (10550, 1285), (10650, 1290), (10750, 1280), (10850, 1250), (10930, 1200), (10990, 1120)],
      [(10200, 1180), (10260, 1260), (10350, 1315), (10450, 1335), (10600, 1345), (10750, 1335), (10850, 1310), (10950, 1260), (11020, 1170)],
      [(10150, 1200), (10180, 1300), (10280, 1385), (10400, 1415), (10600, 1425), (10750, 1410), (10850, 1385), (10950, 1330), (11040, 1240)]]
R["head"] = {"rails": V([[[kx(x), z65(x, y)] for x, y in r] for r in HR], "sheet 2 1765 profile: lower edge of the three "
                        "head rails (each a 3-line moulding), read on Renders/measure/head.png at ~10 px", "med"),
             "platform_z": V(z65(10600, 1480), "sheet 2 1765: head grating level (make_params z2(1480), keel frame)", "med"),
             "figure": V("warrior (Ajax): helmet, oval shield, raised sword", "sheet 2 1765 profile / sheet 1", "high"),
             "figure_top": V([kx(11120), z65(11120, 1000)], "sheet 2: helmet crest top ~ (11120, 1000)", "med"),
             "cathead": V({"x_px": kx(10200), "z": z65(10200, 1120)}, "sheet 2 1765: cathead end block (10150-10250, 1100-1140)", "med",
                          angle_deg=None, angle_src="not read (deck plan)"),
             "anchor_droop_deg": V(None, "anchors not drawn hanging on the 1765 profile")}
# ---------------- model comparison (biggest differences) ------------------------------------------------------------
diffs = []
for m in ("Fore", "Main", "Mizzen"):
    d = masts[m]
    diffs.append([m + " heel_z", d["heel_z"]["v"], P["masts"][m]["heel_z"]])
    diffs.append([m + " lower len", d["lower"]["len"]["v"], kitm(P["masts"][m]["lower"][0])])
diffs += [["fore cap top z (SPARS fore_cap 6350 -> 6445)", Z("Fore", "fore_cap"), z1(MX["Fore"], 6350)],
          ["bowsprit steeve", R["bowsprit"]["steeve_deg"]["v"], P["masts"]["Bowsprit"]["steeve"]],
          ["bowsprit len", R["bowsprit"]["len"]["v"], kitm(P["masts"]["Bowsprit"]["length"][0])],
          ["flying jibboom", 0, kitm(P["masts"]["Bowsprit"]["flying"][0])],
          ["mizzen boom / gaff", "lateen yard %.1f m" % R["mizzen_rig"]["lateen_yard"]["v"]["len"], "boom 12.0 / gaff 9.5"],
          ["WL aft/fwd", [R["waterline"]["z_aft"]["v"], R["waterline"]["z_fwd"]["v"]], [4.66, 4.66]],
          ["deck spacing gun->upper", R["deck_heights_amidships"]["spacing_gun_upper"], 2.2],
          ["deck camber", R["deck_camber_m"]["v"], 0.0]]
R["model_differences"] = diffs
R["z_frame_correction"] = {"formula": "z_keel - z2_make_params = draught(x) + (WL_1765(x) - 3060) * 0.004572",
                           "at": [[kx(x), round(draught(x) + (wl65(x) - 3060) * M, 3)] for x in (1775, 3100, 5478, 7500, 9453, 10690)]}
R["notes"] += [
 "Ватерлінію намальовано з диферентом: кіль на профілі 1802 і на поздовжньому розрізі йде під кутом 0.58-0.70° до ВЛ "
 "(осадка ~4.81 м біля ахтерштевня, ~4.36 м біля форштевня). Аркуш 3 (корпус) має рівний кіль, тож усі висоти тут — "
 "у системі рівного кіля: z = осадка(x) + (ВЛ_1765(x) − y)·M.",
 "make_params z2(y) рахує від y=3060 без диференту: висоти профілю 1765 (планшир, порти, пояси) у моделі на корму "
 "занижені до 0.13 м, на ніс завищені до 0.23 м.",
 "fore_cap у SPARS_S1 = 6350 — помилка зчитування: езельгофт фок-щогли на аркуші 1 — y 6445 (на 0.43 м нижче).",
 "Бізань 1765 — латинська рея без гіка й гафеля (аркуш 1).",
 "Утлегар є, бом-утлегаря немає (аркуш 1, 1765).",
 "Щогли на розрізі стоять на 0.2-0.4 м кормовіше, ніж на профілі; x щогл лишено з профілю (make_params).",
 "Корма (транець, галереї) не мірялась — її переробляє інший агент.",
]
json.dump(R, open(os.path.join(ROOT, "Data", "shape_measured.json"), "w", encoding="utf-8"), indent=1, ensure_ascii=False)
print(json.dumps(diffs, ensure_ascii=False))

# bowsprit outboard of the stem head: axis = s2 upper edge line moved down by half the diameter; stem head x ~10450
def bs_axis_y(x): return 7459.81 - 0.611273 * x + 69
sh = (10450, bs_axis_y(10450)); shk = [kx(sh[0]), z65(*sh), xm(sh[0])]
R["bowsprit"]["outboard_from_stem_head"] = V(dist(shk, cap_k), "stem head (s2 x 10450 on the spar axis) to the cap (sheet 1)", "med")
json.dump(R, open(os.path.join(ROOT, "Data", "shape_measured.json"), "w", encoding="utf-8"), indent=1, ensure_ascii=False)

# ---------------- overlays (debug) -------------------------------------------------------------------------------------
def overlay(n, box, items, out, maxw=2400):
    x0, y0, x1, y1 = box
    im = Image.fromarray(((~sheet(n)[y0:y1, x0:x1]) * 255).astype(np.uint8)).convert("RGB")
    k = min(1.0, maxw / (x1 - x0)); im = im.resize((int((x1 - x0) * k), int((y1 - y0) * k)))
    d = ImageDraw.Draw(im)
    for pts, col, kind in items:
        P_ = [((x - x0) * k, (y - y0) * k) for x, y in pts]
        if kind == "line" and len(P_) > 1: d.line(P_, fill=col, width=2)
        for X, Y in P_: d.ellipse([X - 3, Y - 3, X + 3, Y + 3], outline=col, width=2)
    im.save(os.path.join(OUT, out))
red, blu, grn, mag, ora, cya = (230, 0, 0), (0, 60, 255), (0, 170, 0), (200, 0, 200), (255, 140, 0), (0, 180, 200)
low_pts = [((a + c) / 2, yb) for a, yt, c, yb, cc in low]
overlay(2, (1000, 700, 11400, 2150), [
    (RAIL2, red, "line"), (thin(TR["qd_cap"], 40), blu, "line"), (thin(TR["fc_cap"], 30), blu, "line"),
    (thin(TR["qd_open_rail"], 40), cya, "line"), (thin(TR["fc_open_rail"], 30), cya, "line"),
    (thin(TR["waist_planksheer"], 20), mag, "line"), (thin(TR["qd_frieze_bot"], 30), ora, "line"),
    (thin(mw_top, 40), grn, "line"), (thin(mw_bot, 40), grn, "line"),
    ([(x, t) for x, t, b in CW], mag, "pts"), ([(x, b) for x, t, b in CW], mag, "pts"),
    (low_pts, red, "pts"), ([((a + c) / 2, dd) for a, bb, c, dd in qd + fc], red, "pts"),
    ([(x, wl65(x)) for x in range(1300, 11200, 200)], blu, "line")] +
    [([p for p in r], ora, "line") for r in HR] +
    [(r65_aft, red, "line"), (r65_fwd, red, "line")], "ov_profile1765.png")
overlay(2, (800, 9200, 11300, 11600), [
    (UPPER_SEC, red, "pts"), (WAIST_SEC, mag, "pts"), (thin(bat, 40), blu, "line"), (thin(orl, 40), grn, "line"), (thin(orl_f, 30), grn, "line"),
    ([(x, np.polyval(KSC, x)) for x in (1900, 10000)], red, "line"), ([(x, np.polyval(WSC, x)) for x in (900, 11400)], cya, "line"),
    (list(HEEL.values()), ora, "pts"), ([bs_heel_s], ora, "pts")], "ov_section.png")
overlay(2, (1100, 3700, 11200, 5350), [
    ([(x, np.polyval(K02, x)) for x in (1500, 10000)], red, "line"), ([(x, np.polyval(W02, x)) for x in (700, 11800)], cya, "line"),
    (r02_aft, ora, "line"), (r02_fwd, ora, "line")], "ov_1802.png")
rig = []
for m in ("Fore", "Main", "Mizzen"):
    lm = m.lower(); e = EXT[m]
    for kk, v in S1.items():
        if kk.startswith(lm): rig.append(((MX[m], v), kk))
s1pts = [p for p, _ in rig]
caps = []
for m, e in EXT.items():
    caps += [(e["cap"][0], e["cap"][2]), (e["cap"][1], e["cap"][3])]
    caps += [(e["top"][0], S1[m.lower() + "_top"]), (e["top"][1], S1[m.lower() + "_top"])]
    if e["tm_cap"]: caps += [(e["tm_cap"][0], e["tm_cap"][2]), (e["tm_cap"][1], e["tm_cap"][3]),
                             (e["xtrees"][0], S1[m.lower() + "_crosstrees"]), (e["xtrees"][1], S1[m.lower() + "_crosstrees"])]
overlay(1, (900, 500, 15200, 11100), [(s1pts, red, "pts"), (caps, blu, "pts"), ([lat_hi, lat_lo], mag, "line"),
                                      ([cap1, jbend1], grn, "line"), ([jbheel1], grn, "pts"),
                                      ([(spr_l[0], spr_y), (spr_l[1], spr_y)], ora, "line")], "ov_sheet1.png")
for m, (xa, xb, ya, yb) in {"fore": (9700, 10900, 1700, 7400), "main": (5600, 6900, 600, 7000), "miz": (3200, 4400, 3900, 7600)}.items():
    overlay(1, (xa, ya, xb, yb), [(s1pts, red, "pts"), (caps, blu, "pts")], "ov_s1_%s.png" % m, 900)
print("overlays written")
