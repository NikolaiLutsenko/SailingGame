# Збирає виміри HMS Victory з креслень у Data/shape_measured.json (issue #105).
# Координати Table03 (вид збоку): y = довжина (ніс = мала y), x = висота.
import json, os
SP = r"C:/Users/lucen/AppData/Local/Temp/claude/s/398459137385/scratchpad"
OUT = os.path.join(os.path.dirname(os.path.abspath(__file__)), "shape_measured.json")
KPX = 0.04118; ZS = 0.006291; STERN_KP = 1535.0; KIT = 0.0743  # м/мм набору, узгоджено з корпусом
kp = lambda y: round((y - 182) / 6.546, 1)
ms = lambda y: round((STERN_KP - (y - 182) / 6.546) * KPX, 2)
zz = lambda x: round((x - 203) * ZS, 2)
def V(v, src, conf="med", **kw):
    d = {"v": v, "src": src, "conf": conf}; d.update(kw); return d
def pts(samples, src, conf="med", sect=False):
    out = []
    for y, x in samples:
        if sect: x = x - 4532
        out.append([kp(y), ms(y), zz(x)])
    return V(out, src, conf, fmt="[keel_px, m_від_ахтерштевня, z_м]")
S3 = "аркуш 4 (Table03)"
tracks = json.load(open(os.path.join(SP, "tracks.json")))
ports = json.load(open(os.path.join(SP, "ports.json")))
def thin(name, step=6, lo=None, hi=None):
    s = [(p[0], p[1]) for p in tracks[name] if (lo is None or p[0] >= lo) and (hi is None or p[0] <= hi)]
    sel = s[::step]
    if s and sel[-1] != s[-1]: sel.append(s[-1])
    return sel
# --- порти
rows = {"lower": [], "middle": [], "upper": [], "quarter": []}
for b in ports:
    if b["y0"] in (1751, 1834): continue
    x0 = b["x0"]
    r = "lower" if x0 < 1720 else "middle" if x0 < 2080 else "upper" if x0 < 2450 else "quarter"
    rows[r].append(b)
for r in rows: rows[r].sort(key=lambda b: b["y0"])
rows["quarter"] = [b for b in rows["quarter"] if not (9300 < b["y0"] < 9500)]
port_out, sills = {}, {}
for r, bs in rows.items():
    if not bs: continue
    ws = sorted(b["y1"] - b["y0"] for b in bs if b["y1"] - b["y0"] < 190)
    hs = sorted(b["x1"] - b["x0"] for b in bs)
    w = ws[len(ws)//2] * ZS; h = hs[len(hs)//2] * ZS
    port_out[r] = {
        "count": V(len(bs), f"{S3}, вид збоку, чорні прямокутники портів (детектор measure_ports.py)", "high"),
        "size_w": V(round(w, 2), f"{S3}, медіана ширини чорного отвору без рамки (рамка +~0.16 м з кожного боку)", "med"),
        "size_h": V(round(h, 2), f"{S3}, медіана висоти чорного отвору без рамки", "med"),
        "x_list_px": V([kp((b["y0"] + b["y1"]) / 2) for b in bs], f"{S3}, центри портів, keel px", "high"),
        "centre_z": V([zz((b["x0"] + b["x1"]) / 2) for b in bs], f"{S3}, висота центру кожного порту", "high"),
    }
    sills[r] = pts([((b["y0"] + b["y1"]) / 2, b["x0"]) for b in bs], f"{S3}, нижній край чорного отвору = поріг (кожен порт)", "high")
mid = [b for b in rows["middle"] if b["y1"] - b["y0"] > 190]
if mid: port_out["middle"]["entry_port"] = V([kp(mid[0]["y0"]), kp(mid[0]["y1"])], f"{S3}, широкий отвір серед середнього ряду (вхідний порт)", "med")
# --- палуби (розріз, x розрізу - 4532)
upper_deck = [(1900,6740),(2200,6728),(2600,6714),(3000,6702),(3500,6686),(4000,6676),(4500,6672),(5000,6672),(5500,6674),(6000,6678),(6500,6682),(7000,6693),(7500,6712),(8000,6726),(8500,6742),(9000,6762),(9500,6784),(10000,6812),(10200,6823)]
fc = [(2000,7065),(2300,7041),(2600,7041),(2800,7030),(3300,7027),(3600,7025),(4000,7010)]
qd = [(6157,7000),(6500,7004),(7000,7009),(7500,7022),(8000,7034),(8300,7045),(8500,7057),(9200,7078)]
poop = [(8500,7395),(9300,7405),(9800,7414),(10300,7420)]
def interp(samples, y):
    for (a, xa), (b, xb) in zip(samples, samples[1:]):
        if a <= y <= b: return xa + (xb - xa) * (y - a) / (b - a)
    return samples[0][1] if y < samples[0][0] else samples[-1][1]
ud_side = [(y, x - 4532) for y, x in upper_deck]
# відступ поріг верхнього ряду -> верхня палуба
offs = [b["x0"] - interp(ud_side, (b["y0"]+b["y1"])/2) for b in rows["upper"]]
off_meas = sorted(offs)[len(offs)//2]   # лише 0.12 м — нереально (див. notes)
off = 0.6 / ZS                          # типовий поріг порту над палубою 0.6 м
def deck_from(row):
    return [((b["y0"]+b["y1"])/2, b["x0"] - off) for b in rows[row]]
rail_fc = [(1880,2605),(2500,2600),(3000,2595),(3500,2585),(3990,2578)]
rail_w = [(4010,2487),(5200,2489),(6400,2492)]
rail_qd = [(6430,2700),(7000,2710),(7500,2722),(8000,2735),(8380,2748)]
rail_p = [(8450,2875),(8700,2890),(9200,2895),(9600,2905),(10000,2930),(10300,2955)]
cam = None
data = {
 "ship": "HMS Victory (гра: HMSVictory)",
 "scale": {
  "plans": V("Mantua Art. 738, 1:78, TIF 300 dpi; Table03=аркуш 4 (вид збоку/зверху/розріз), Table02 (кіль 14, палуба 15/16), Table04=аркуш 3 (кіль+перебірки), Table05=аркуш 7 (біжучий такелаж), Table07=аркуш 6 (стоячий такелаж, руслені), Table08=аркуш 5 (рангоут з підписами L/ø), Table06=аркуш 8 (вітрила)", "", "high"),
  "keel_px_m": V(KPX, "build_params scale_keel (Table02 preview px)", "high"),
  "table03_px_m": V(ZS, "реєстрація: кіль 14 з Table02 накладено на вид збоку Table03: keel_px=(y-182)/6.546, z=(x-203)*0.006291 (k_bow.png, k_stern.png)", "high"),
  "hull_vs_kit": V(0.953, "справжні 1:78 при 300 dpi = 0.006604 м/px; корпус моделі = 0.953 від масштабу набору", "high"),
  "spar_m_per_kit_mm": V(KIT, "узгоджено з корпусом (0.078*0.953); build_params зараз KIT=0.078 -> рангоут на 4.7% завеликий відносно корпусу", "high"),
  "rig_sheets": V(0.73, "Table05/07/08 надруковані ~0.73 від Table03; Table08 = 8.63-8.74 px/мм набору", "med"),
  "stern_post_keel_px": V(1535, "Table03 ахтерштевень (10230-182)/6.546=1535, збігається з build_params", "high")},
 "waterline": {
  "z_fwd": V(zz(1144), f"{S3}, штрих-пунктир x≈1144 біля носа", "med"),
  "z_aft": V(zz(1152), f"{S3}, штрих-пунктир x≈1150-1154 біля корми", "med"),
  "x_fwd_px": V(kp(1560), f"{S3}, де ватерлінія сходить з форштевня (приблизно)", "low"),
  "x_aft_px": V(kp(10240), f"{S3}, біля ахтерштевня", "low"),
  "note": "Лінія майже рівна (диферент ~0.05 м). Модель: waterline_z 6.6 -> на плані 5.9 м. Можливо, це лише лінія показу набору (мідь до неї)."},
 "sheer": {
  "rail": {"forecastle": pts(rail_fc, f"{S3}, верх суцільного борту під гамачною сіткою, очима по кропах"),
           "waist": pts(rail_w, f"{S3}, верх фальшборту шкафуту"),
           "quarterdeck": pts(rail_qd, f"{S3}, верх фальшборту шканців"),
           "poop": pts(rail_p, f"{S3}, верх фальшборту юту"),
           "netting_top": V({"bow": zz(2715), "waist": zz(2665), "qd": [zz(2790), zz(2830)], "poop": [zz(3070), zz(3105)]}, f"{S3}, верх гамачних сіток", "low")},
  "upper_deck": pts(upper_deck, f"{S3}, поздовжній розріз, верх заштрихованої палуби (x розрізу-4532)", "high", sect=True),
  "forecastle_deck": pts(fc, f"{S3}, розріз, бак", "med", sect=True),
  "quarterdeck": pts(qd, f"{S3}, розріз, шканці (передній край y≈6157)", "med", sect=True),
  "poop_deck": pts(poop, f"{S3}, розріз, ют", "med", sect=True),
  "gun_deck": dict(pts(deck_from("middle"), f"{S3}: поріг середнього ряду мінус типові 0.6 м (поріг над палубою; виміряний відступ верхнього ряду лише 0.12 м — сумнівний)", "low"), est=True),
  "lower_deck": dict(pts(deck_from("lower"), f"{S3}: поріг нижнього ряду мінус 0.6 м", "low"), est=True),
  "orlop": V(None, "not on plans"),
  "port_sills": sills,
  "wales": {
   "below_lower_ports_thick": pts(thin("1311"), f"{S3}, товста лінія під нижніми портами (низ основного поясу), трекінг", "high"),
   "below_lower_ports_thin": pts(thin("1381", lo=1900), f"{S3}, тонка лінія під нижніми портами", "med"),
   "above_lower_ports_thick": pts(thin("1612", step=3), f"{S3}, товста лінія над нижніми портами; лише до y 6480 (далі трап)", "med"),
   "above_middle_ports_thick": pts(thin("1964"), f"{S3}, товста лінія над середніми портами", "high"),
   "above_middle_ports_thin": pts(thin("2062"), f"{S3}, тонка лінія над середніми портами", "high"),
   "above_upper_ports_thick": pts(thin("2339"), f"{S3}, товста лінія над верхніми портами", "high")},
  "paint_bands": V("Межі смуг = лінії wales вище (жовта смуга вздовж кожного ряду портів між товстими лініями, чорне між ними). Кольорів на кресленні нема.", f"{S3}, лише лінії", "low"),
  "note": "Борт і палуби — несиметричні криві зі сходинками бак/шкафут/шканці/ют, мінімум ~y 4500-5000 (keel px ~690), корма вища за ніс на ~0.5-1 м. Генератор не повинен додавати свій sheer поверх."},
 "deck_camber_m": V(None, "not on plans (поперечного розрізу нема; Table04 — перебірки, погибь не розмічена)", "low", est=0.25),
 "deck_heights_amidships": {
  "upper_deck_z": V(zz(6672-4532), f"{S3}, розріз, y 4500-5000", "high"),
  "gun_deck_z_est": V(zz(interp(deck_from("middle"), 4900)), "оцінка з порогів", "low"),
  "lower_deck_z_est": V(zz(interp(deck_from("lower"), 4900)), "оцінка з порогів", "low"),
  "forecastle_z": V(zz(7027-4532), f"{S3}, розріз", "med"),
  "quarterdeck_z": V(zz(7009-4532), f"{S3}, розріз", "med"),
  "poop_z": V(zz(7405-4532), f"{S3}, розріз", "med")},
 "ports": port_out,
}
exec(open(os.path.join(os.path.dirname(os.path.abspath(__file__)),"measure_write_rig.py"),encoding="utf-8").read())
json.dump(data, open(OUT, "w", encoding="utf-8"), ensure_ascii=False, indent=1)
print("ok", {r: len(b) for r, b in rows.items()}, "off_meas_px", off_meas, "->", round(off_meas*ZS, 2))
