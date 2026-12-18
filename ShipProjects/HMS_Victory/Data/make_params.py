"""HMS Victory: writes build_params.json = the old hand-made params (build_params_pre105.json) + the shapes measured off
the ship's own plans (shape_measured.json, issue #105, MECHANICS.md M13.10) + the 1805 paint scheme the user chose
(scheme C "1805, analysis 2015", ShipProjects/_PaintResearch/paint_schemes.json).

python make_params.py

Units: keel px 0.04118 m (bow left), z = m above the keel bottom. Spars are stored in kit mm with kit_scale 0.0743 m per
kit mm (the hull of the kit is 0.953 of 1:78, so 0.078 * 0.953; with 0.078 the rig was 4.7 % too big for the hull).
Everything below "measured" replaces the old formula / copied value; what the plans do not show stays as before and is
listed in shape._formula (build_ship prints it as "[shape] ...").
"""
import json, os, math, copy
HERE = os.path.dirname(os.path.abspath(__file__))
OLD = json.load(open(os.path.join(HERE, "build_params_pre105.json"), encoding="utf-8"))
SM = json.load(open(os.path.join(HERE, "shape_measured.json"), encoding="utf-8"))
P = copy.deepcopy(OLD)
KIT = 0.0743
SHIFT = 72          # the old deck layout (top view of sheet 4) was mapped on masts 275/872/1260; they stand at
                    # 347/943/1332 (Table02 deck holes; Table03 side view 355/950/1344): +72 px = +2.96 m


def V(o):
    return o["v"] if isinstance(o, dict) and "v" in o else o


def kz(pts):        # [keel px, m from the stern post, z] -> [keel px, z]
    return [[round(p[0], 1), round(p[-1], 3)] for p in V(pts)]


measured, formula = [], []
SH = SM["sheer"]
P["_comment"] = ("HMS Victory (Mantua/Corel kit 1:78, sheets 300 dpi). Written by make_params.py from "
                 "build_params_pre105.json + shape_measured.json - edit that, not this. Keel px 0.04118 m, bow left; "
                 "heights m above the keel bottom. See ../NOTES.md and MECHANICS.md M13.11.")

# ---------------------------------------------------------------------------------------------- waterline
WLm = SM["waterline"]
# The dash line of sheet 4 (5.92 / 5.97 m) is the kit's copper / boot-top line, not the load waterline. User decision
# 2026-12-12: use the historical draft. Victory's listed draught is 28 ft 9 in = 8.76 m (Wikipedia infobox, after the
# RN lists), but on this hull (the kit's heights are 0.953 of 1:78) a WL that deep runs 0.7 m over the lower gun port
# sills (8.01-9.13 m). Historically the lower sills stood ~4.5 ft (1.37 m) over the load WL, so the WL is the deepest
# one that keeps >= 1.30 m under every lower sill, with ~2 ft (0.6 m) trim by the stern (service trim): fwd 6.39 /
# aft 6.99, mean 6.69 m; binding sill px 984.8 (8.04 m), next px 652.5 (8.01 m, 1.32 m). Cf. the 6.95 m draught of
# the Southampton "Technology of Trafalgar" hydrostatic model (eprints.soton.ac.uk/42999).
WL_HIST = {"fwd": 6.39, "aft": 6.99, "src": "historical: deepest draft with lower sills >= 1.30 m over WL, trim 0.6 m "
           "by the stern (28 ft 9 in = 8.76 m listed would drown the kit hull's lower ports)", "conf": "med"}
wl_fwd = [V(WLm["x_fwd_px"]), WL_HIST["fwd"]]
wl_aft = [V(WLm["x_aft_px"]), WL_HIST["aft"]]
P["waterline_z"] = round((wl_fwd[1] + wl_aft[1]) / 2, 2)
formula.append("waterline fwd/aft 6.39 / 6.99 m (historical draft limited by the lower sills >= 1.30 m; plan line "
               "5.92 / 5.97 = copper line)")
_ls = V(SH["port_sills"]["lower"])
_wl = lambda x: wl_fwd[1] + (wl_aft[1] - wl_fwd[1]) * (x - wl_fwd[0]) / (wl_aft[0] - wl_fwd[0])
_fb = min((round(p_[-1] - _wl(p_[0]), 3), p_[0]) for p_ in _ls)
assert _fb[0] >= 1.295, f"lower sill freeboard {_fb}"
print(f"lower gun port sill freeboard min {_fb[0]:.2f} m at px {_fb[1]}")

# ---------------------------------------------------------------------------------------------- rail and decks
R = SH["rail"]
fc, wa, qd, pp = kz(R["forecastle"]), kz(R["waist"]), kz(R["quarterdeck"]), kz(R["poop"])
TAFF = pp[-1][1]
# the generator stands the beakhead bulkhead (arches over the head platform) on the stem: the forecastle runs on to the
# stem (as before); on sheet 4 the bulkhead is at px 259, 3.7 m aft of it, with the beakhead deck in front
rail = [[172.0, fc[0][1]]] + fc + wa + qd + pp
P["top"] = {
    "_comment": "rail = top of the solid side (forecastle 15.0, waist 14.4, quarterdeck 15.7-16.0, poop 16.8-17.3), deck = "
                "the top deck on the centre line (forecastle, waist gangways, quarterdeck; the poop deck is not modelled: "
                "the quarterdeck runs on under the poop bulwark, as before); both measured off sheet 4 (absolute, PCHIP, "
                "no parabola). Well = the open waist between the forecastle and the quarterdeck, floor = the upper deck.",
    "bow_z": fc[0][1], "taffrail_z": TAFF,
    "quarterdeck_step_px": 913,
    "rail": rail,
}
fcd, qdd = kz(SH["forecastle_deck"]), kz(SH["quarterdeck"])
# the waist gangways: between the forecastle's after edge (583) and the quarterdeck's fore edge (913), straight
gang = [[600.0, 14.30], [760.0, 14.28], [895.0, 14.26]]
# aft of the last measured quarterdeck point (1377.6) the deck keeps rising as it does there (under the poop)
q1, q2 = qdd[-2], qdd[-1]
slope = (q2[1] - q1[1]) / (q2[0] - q1[0])
# the last quarterdeck port (px 1512, centre 16.0 m) asks for a cabin floor rising more steeply under the poop
qd_tail = [[1460.0, 14.98], [1545.0, 15.3]]
deck = [[172.0, fcd[0][1]]] + fcd + gang + qdd + qd_tail
P["top"]["deck"] = deck
P["top"]["well"] = {"from_px": 583, "to_px": 913, "gangway": 1.5, "beams": 7, "half_width": 3.5, "lift": 2.1}
measured += ["rail (forecastle, waist, quarterdeck, poop - stepped)", "forecastle and quarterdeck deck lines",
             "upper deck line (well floor)", "waist ends 583 / 913 px (forecastle and quarterdeck breaks)"]
formula += ["waist gangway level (straight between the forecastle and quarterdeck decks)",
            "poop deck not modelled (quarterdeck runs on under the poop bulwark)",
            "deck camber 0.25 m (estimate, no cross-section on the plans)",
            "beakhead bulkhead on the stem (generator; plan: px 259), forecastle run on to it"]
P.pop("sheer", None); P["sheer"] = 0.0
P["deck_below_rail"] = 2.0          # (only the old path; kept)

# ---------------------------------------------------------------------------------------------- ports
PS = SM["ports"]
def row(name, key, extra=None):
    r = next(r for r in P["ports"] if r["row"] == name)
    d = PS[key]
    at = [[round(x, 1), round(z, 3)] for x, z in zip(V(d["x_list_px"]), V(d["centre_z"]))]
    r.update({"count": len(at), "from_px": at[0][0], "to_px": at[-1][0], "size": [V(d["size_w"]), V(d["size_h"])],
              "at": at, "z": round(sum(a[1] for a in at) / len(at), 2)})
    r.pop("above_deck", None)
    if extra: r.update(extra)
    return r
row("Lower", "lower"); row("Middle", "middle"); row("Upper", "upper"); row("Quarter", "quarter", {"top_margin": 0.05})
measured.append("ports: lower 16 (bow port), middle 15 (one is the entry port), upper 15, quarterdeck 5 - places, "
                "heights, sizes")
P["hull_details"]["entry_steps"]["px"] = 943            # the entry port = the middle-row 'port' at 943 (sheet 4)
measured.append("entry port px 943")

# ---------------------------------------------------------------------------------------------- spars
P["kit_scale"] = KIT
def mm(m_):
    return round(m_ / KIT, 1)
MS = SM["masts"]
M = P["masts"]
M["_comment"] = ("Positions: Table02 deck holes; heights of tops, caps, crosstrees, trucks: sheet 5 (Table08) on the "
                 "partners' deck; set yards: sheet 8 (Table06); yard lengths: Table08 labels (kit mm). Stored as kit mm "
                 "with kit_scale 0.0743 (hull 0.953 of 1:78); yard_z in m above the keel bottom.")
# visible geometry per mast: top platform z, lower cap z, crosstrees z, topmast cap z, truck z
RIG = {"Fore": dict(top=V(MS["Fore"]["top_platform"]["z"]), cap=V(MS["Fore"]["lower_cap_z"]),
                    xt=V(MS["Fore"]["crosstrees"]["z"]), tcap=V(MS["Fore"]["topmast_cap_z"]), truck=V(MS["Fore"]["truck_z"])),
       "Main": dict(top=V(MS["Main"]["top_platform"]["z"]), cap=V(MS["Main"]["lower_cap_z"]),
                    xt=V(MS["Main"]["crosstrees"]["z"]), tcap=V(MS["Main"]["topmast_cap_z"]), truck=V(MS["Main"]["truck_z"])),
       "Mizzen": dict(top=V(MS["Mizzen"]["top_platform"]["z"]), cap=V(MS["Mizzen"]["lower_cap_z"]),
                      xt=V(MS["Mizzen"]["crosstrees"]["z"]), tcap=V(MS["Mizzen"]["topmast_cap_z"]), truck=None)}
for nm in ("Fore", "Main", "Mizzen"):
    m, s, g = M[nm], MS[nm], RIG[nm]
    rake = V(s["rake_deg"]); c = math.cos(math.radians(rake))
    m["x_px"] = V(s["x_px"]); m["rake"] = rake
    heel = m["heel_z"]                                   # heels are not on the plans: the old ones (inside the hull)
    L1 = (g["cap"] - heel) / c
    L2 = (g["tcap"] - g["top"]) / c                       # topmast from the top to its cap (the heel hidden in the top)
    if g["truck"] is not None:
        L3 = (g["truck"] - g["xt"]) / c
    else:
        L3 = m["tgallant"][0] * KIT                         # mizzen truck not measured: old topgallant length (kit mm)
        formula.append("Mizzen topgallant mast length (old 165 kit mm)")
    m["lower"] = [mm(L1)] + m["lower"][1:]
    m["top"] = [mm(L2)] + m["top"][1:]
    m["tgallant"] = [mm(L3)] + m["tgallant"][1:]
    m["doubling"] = [round((g["cap"] - g["top"]) / c, 2), round((g["tcap"] - g["xt"]) / c, 2)]
    ys = s["yards"]
    m["yards"] = [[y.get("len_kit_mm") or mm(V(y["len"]))] + o[1:] for y, o in zip(ys, m["yards"])]
    m["yard_z"] = [V(y["z"]) for y in ys]
    tw = V(s["top_platform"]["width"]); m["top_platform"] = [tw, None] if tw else None
    xw = V(s["crosstrees"]["width"]); m["crosstrees"] = [xw, None] if xw else None
    sh = s["shrouds"]
    m["shrouds"] = [V(sh["lower"]), V(sh["top"]), V(sh["tgallant"])]
    ch = s["channel"]
    m["channel"] = [V(ch["x0_px"]), V(ch["x1_px"]), V(ch["z"]), V(ch["out"]) if V(ch["out"]) is not None else ch.get("est")]
    measured.append(f"{nm}: position, rake, top/cap/crosstrees/topmast cap{'/truck' if g['truck'] else ''} heights, "
                    f"yard lengths and set heights, shrouds {m['shrouds'][0]}, channel")
    formula.append(f"{nm} heel (old {heel} m)")
    if not tw: formula.append(f"{nm} top width")
    formula.append(f"{nm} top fore-aft length, caps' size")
    for y in ys:
        if V(y["z"]) is None: formula.append(f"{nm} {y['name']} height (not set on the plans)")
# main topmast shrouds: 4 seen on Table07, partly hidden behind the top - as many as the fore (5)
M["Main"]["shrouds"][1] = 5
formula += ["main topmast shrouds 5 (4 visible, partly hidden)", "topgallant shrouds (old 3)",
            "mizzen topmast shrouds (old 4)"]
M["Mizzen"]["shrouds"][1] = None
# mizzen boom and gaff (Table08): boom 280 mm, gaff 230 mm (the old 185 mm was the ensign staff); the gaff's height and
# angle are not on the plans
MR = SM["mizzen_rig"]
M["Mizzen"]["boom"] = [mm(V(MR["boom_len"])), 6, 3]
M["Mizzen"]["gaff"] = [mm(V(MR["gaff_len"])), 5, 2.5]
M["Mizzen"]["spanker_bundle"] = False  # the game furls the spanker against the mast
measured.append("mizzen boom 20.8 m and gaff 17.1 m (Table08)")
formula += ["gaff height and angle (40 deg)", "boom height"]
# bowsprit: steeve 31 deg, the outer end on sheet 4; it enters the bow at (231.3, 13.38). The heel is taken where the
# spar meets the foremast's fore side (px 335): Table08's 230 mm would run through the foremast from the plan's end
BS = SM["bowsprit"]
st_ = V(BS["steeve_deg"]); ent = V(BS["heel"]); oe = V(BS["outer_end"])
t31 = math.tan(math.radians(st_))
hpx = 335.0; hz = round(ent[1] - (hpx - ent[0]) * 0.04118 * t31, 2)
blen = (hpx - oe[0]) * 0.04118 / math.cos(math.radians(st_))
M["Bowsprit"] = {"heel": [hpx, hz], "steeve": st_, "length": [mm(blen), 10, 8],
                 "jib": [225, 5, 4], "flying": [225, 4, 2],
                 "sprit_yard": [V(BS["spritsail_yard"]), round(blen * 0.8, 2)]}
measured.append(f"bowsprit steeve {st_} deg, outer end, jibboom 225 mm, flying jibboom 225 mm, spritsail yard "
                f"{V(BS['spritsail_yard'])} m")
formula += [f"bowsprit heel at the foremast (px {hpx}, {hz} m; length to the plan's end {blen:.2f} m)",
            "spritsail yard place (0.8 of the bowsprit)"]

# ---------------------------------------------------------------------------------------------- deck layout shift
DI = P["deck_items"]
DI["map_masts_disp"] = [[483, M["Fore"]["x_px"]], [1225, M["Main"]["x_px"]], [1747, M["Mizzen"]["x_px"]]]
for c in DI["casks"]: c[0] += SHIFT
# 2026-12-18 (#231, the user): the capstan bars went through the wheel (bars reach 3.05 m, the wheel stood 2.77 m abaft)
# and four men work at it: 1590 -> 1650, ~1.85 m aft
DI["wheel"] = [1650]
DI["helm_clear"] = [1.8, 1.4]
HDx = P["hull_details"]["extras"]
HDx["belfry_px"] += SHIFT; HDx["binnacle_px"] += SHIFT; HDx["skylight"][0] += SHIFT
for c in HDx["coils"]: c[0] += SHIFT
measured.append("deck layout (top view of sheet 4) on the true mast places (+72 px)")

# ---------------------------------------------------------------------------------------------- head, rudder
formula += ["head platform 12.4 m (old; the measured 13.93 is above the measured head rail)",
            "head rails (old dz 0.3/0.9/1.5 over the platform; only the top rail traced, low)",
            "cathead (not measured)", "rudder (old; head under the counter not measured)", "stern (kept)"]

# ---------------------------------------------------------------------------------------------- paint: 1805
# scheme C "1805, analysis 2015" (paint_schemes.json): graphite grey #3C4048 sides and wales, salmon-cream ochre
# #E2C3A2 bands along the three port rows, port lids grey outside / vermilion #B03222 inside, copper bottom.
# Band edges = the measured thick lines (wales) of sheet 4: each ochre band from the thick line under its port row
# to the thick line over it (upper band: to the thick line over the upper ports).
W = SH["wales"]
blo, bhi = kz(W["below_lower_ports_thick"]), kz(W["above_lower_ports_thick"])
blo_thin = kz(W["below_lower_ports_thin"])       # the main wale = between the thick and the thin line under the ports
mhi, mthin = kz(W["above_middle_ports_thick"]), kz(W["above_middle_ports_thin"])
uhi = kz(W["above_upper_ports_thick"])
# the line over the lower ports stops at px 962 (a ladder): continue it aft parallel to the line under them
d0 = bhi[-1][1] - next(z for x, z in blo if x >= bhi[-1][0] - 1)
bhi_full = bhi + [[x, round(z + d0, 3)] for x, z in blo if x > bhi[-1][0] + 5]
# middle band: from the thick line over the lower ports + the grey strake (~0.45 m over it on the plans: the first
# thin line, the middle sills - 0.4) to the thick line over the middle ports
mid_bot = kz(SH["port_sills"]["middle"])
mid_bot = [[x, round(z - 0.4, 3)] for x, z in mid_bot]
up_bot = [[x, round(z - 0.35, 3)] for x, z in kz(SH["port_sills"]["upper"])]
# the traced upper deck lies only 0.05-0.12 m under the upper port sills (shape_measured notes: the section may be
# ~0.5 m off): the guns in the waist need it 0.4 m lower ([guns] 0 issues); then 2.25 m over the gun deck estimate
WF_DROP = 0.4
P["shape"] = {
    "_comment": "measured shapes (shape_measured.json, issue #105): absolute rail/deck/port lines, drawn waterline, "
                "paint bands along the measured wales. MECHANICS.md M13.10 / M13.11.",
    "absolute_lines": True,
    "waterline": {"fwd": wl_fwd, "aft": wl_aft, "src": WL_HIST["src"], "conf": WL_HIST["conf"]},
    "camber": 0.25,
    "well_floor": [[x, round(z - WF_DROP, 3)] for x, z in kz(SH["upper_deck"])],
    "bands": [
        {"top": bhi_full, "bottom": blo_thin, "mat": "HullOchre"},
        {"top": mhi, "bottom": mid_bot, "mat": "HullOchre"},
        {"top": uhi, "bottom": up_bot, "mat": "HullOchre"},
    ],
}
measured += ["paint band edges (the thick wale lines of sheet 4)"]
formula += ["upper deck (well floor) 0.4 m under the traced line (guns; section suspected ~0.5 m off)",
            "middle / upper ochre band lower edges = sills - 0.4 / 0.35 m (thin lines not traced through)"]
P["paint"] = {"_comment": "1805 (scheme C): grey sides, salmon-ochre bands, copper bottom up to a 0.25 m boot-top "
                          "over the (historical) waterline",
              "default": "HullBlack", "bottom": "Copper", "bottom_above_wl": 0.25, "bands": []}
P["band_material"] = "HullOchre"
# the figurehead the user approved 2026-12-13 (#111; recipe: Tools/Textures/README_3D.md): cherubs holding the royal arms
P["hull_details"]["head"]["figure"] = "model"
P["hull_details"]["head"]["figure_model"] = {"mesh": "figurehead/Victory_Figurehead.glb", "textures": "Victory_Figurehead",
                                             "loc": [0, -33.55, 7.55], "lean_deg": 17}
# own 1805 textures (Tools/Textures/hmsvictory_textures.json, ComfyUI): graphite for HullBlack (sides, lids outside,
# cap rail, yards and tops - dark grey-black), salmon ochre for the bands, vermilion inside; masts natural oiled pine,
# the stern's frames salmon to match the bands
P["texture_overrides"] = {"Plank_02": "Victory_PaintGraphite", "Plank_04": "Victory_PaintSalmon",
                          "Plank_03": "Victory_PaintVermilion", "WoodPlain_01": "Victory_Wood"}
P["mast_tint"] = [1.0, 0.88, 0.7]
P["trim_tint"] = [1.0, 0.84, 0.68]
P["shape"]["_measured"] = measured
P["shape"]["_formula"] = formula
json.dump(P, open(os.path.join(HERE, "build_params.json"), "w", encoding="utf-8"), indent=1, ensure_ascii=False)
print("written; measured", len(measured), "formula", len(formula))
