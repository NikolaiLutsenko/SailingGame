# Частина measure_write.py: рангоут, бушприт, кермо, ніс. Виконується через exec (ті самі V, kp, zz, KIT).
S8 = "аркуш 5 (Table08), рангоут, вісь щогли = tif x"
S6 = "аркуш 8 (Table06), вид спереду з поставленими вітрилами"
S7 = "аркуш 6 (Table07), руслені й вант-путенси"
def mz(partner_z, x8, x8p, k):  # висота деталі щогли з Table08
    return round(partner_z + (x8 - x8p) / k * KIT, 2)
def mm(px, k): return round(px / k, 1)
def mast(name, xpx_hole, xpx_stub, P, k, f, yards, top_w, xt_w, shr, chan):
    t = f["top"]
    d = {
     "x_px": V(xpx_hole, f"Table02 палуба 15/16: отвір щогли (зсув превʼю->keel 179±3 по пазах перебірок B02-B10); вид збоку Table03 дає {xpx_stub}", "high"),
     "rake_deg": V(0.5, "Table07/Table03: щогли намальовано майже вертикально; інструкція набору — вертикально", "med"),
     "heel_z": V(None, "not on plans (пʼята в наборі — умовна)", est=mz(P, f["heel"], f["partner"], k) if f.get("heel") else None),
     "partner_z_assumed": V(P, "палуба, крізь яку йде щогла (розріз Table03); база для висот з Table08", "med"),
     "lower": {"len": V(mm(f["cap"] - f["heel"], k) if f.get("heel") else None, f"{S8}, пʼята->верх езельгофта, мм набору (×{KIT} м)", "high" if f.get("heel") else "low")},
     "top": {"len": V(mm(f["tmcap"] - f["tmheel"], k), f"{S8}, пʼята стеньги->езельгофт стеньги, мм", "med")},
     "tgallant": {"len": V(mm(f["truck"] - f["xt"], k), f"{S8}, салінг->клотик (брам-стеньга з флагштоком), мм", "low"), "pole": V(None, "not on plans окремо")},
     "doubling_lower": V(round((f["cap"] - f["tmheel"]) / k * KIT, 2), f"{S8}, езельгофт - пʼята стеньги, м", "med"),
     "doubling_top": V(None, "not on plans (пʼята брам-стеньги не видна чітко)", est=round((f["tmcap"] - f["xt"]) / k * KIT + 1.5, 2)),
     "cap": V(None, "not on plans у розмірах"),
     "top_platform": {"z": V(mz(P, t, f["partner"], k), f"{S8}, марс", "med"), "width": V(top_w, f"{S6}, ширина марса (6.15 px/мм за довжиною реї)", "low"), "length": V(None, "not on plans"), "front": V(None, "not on plans")},
     "crosstrees": {"z": V(mz(P, f["xt"], f["partner"], k), f"{S8}, салінг", "med"), "width": V(xt_w, f"{S6}", "low"), "length": V(None, "not on plans")},
     "lower_cap_z": V(mz(P, f["cap"], f["partner"], k), f"{S8}, езельгофт нижньої щогли", "med"),
     "topmast_cap_z": V(mz(P, f["tmcap"], f["partner"], k), f"{S8}, езельгофт стеньги", "med"),
     "truck_z": V(mz(P, f["truck"], f["partner"], k), f"{S8}, клотик", "med"),
     "trestletrees_z": V(mz(P, t, f["partner"], k) - 0.3, f"{S8}, під марсом", "low"),
     "yards": yards, "shrouds": shr, "backstays": chan.pop("backstays"), "channel": chan}
    return d
def yard(name, zv, srcz, conf, lmm, srcl, lconf="high"):
    return {"name": name, "z": V(zv, srcz, conf), "len": V(round(lmm * KIT, 2), f"{srcl}: {lmm} мм набору ×{KIT}", lconf), "len_kit_mm": lmm}
F = dict(heel=239, partner=1311, top=3158, cap=3712, tmheel=2972, xt=5018, tmcap=5290, truck=6877)
M = dict(heel=400, partner=1405, top=3630, cap=4215, tmheel=3465, xt=5590, tmcap=5910, truck=7790)
zt_f = mz(14.44, F["top"], F["partner"], 8.74); zt_m = mz(14.27, M["top"], M["partner"], 8.63)
r6 = "висота над марсом із Table06 у частках марс->салінг, переведена в мм Table08"
fore = mast("Fore", 347, 355.5, 14.44, 8.74, F,
  [yard("fore_course", round(zt_f - 31*KIT, 2), f"{S6}: 31 мм під марсом", "med", 350, "Table08 L"),
   yard("fore_topsail", round(zt_f + 201*KIT, 2), f"{S6}: {r6}, 201 мм над марсом", "med", 260, "Table08 L"),
   yard("fore_topgallant", round(zt_f + 323*KIT, 2), f"{S6}: 323 мм над марсом", "med", 170, "Table08 L"),
   yard("fore_royal", None, "not on plans у поставленому стані (на Table06 лише 3 вітрила)", "low", 125, "Table08 L")],
  5.7, 2.9,
  {"lower": V(11, f"{S7}: 11 великих юферсів на русленях з борту", "med"), "top": V(5, "Table07: 5 юферсів путенс-вант на марсі", "low"), "tgallant": V(None, "not on plans (не порахувати)")},
  {"backstays": V(2, f"{S7}: 2 малі юферси в кінці русленя", "med"),
   "x0_px": V(kp(2440), f"{S3}, вид зверху: руслень", "med"), "x1_px": V(kp(3980), f"{S3}, вид зверху", "med"),
   "z": V(zz(2435), f"{S3}, вид збоку: брус русленя x 2420-2450", "med"), "out": V(1.26, f"{S3}, вид зверху: виступ від планширя ~200 px", "low")})
main = mast("Main", 943, 949.9, 14.27, 8.63, M,
  [yard("main_course", round(zt_m - 28*KIT, 2), f"{S6}: 28 мм під марсом", "med", 410, "Table08 L"),
   yard("main_topsail", round(zt_m + 201*KIT, 2), f"{S6}: {r6}, 201 мм над марсом", "med", 295, "Table08 L"),
   yard("main_topgallant", round(zt_m + 360*KIT, 2), f"{S6}: 360 мм над марсом", "med", 195, "Table08 L"),
   yard("main_royal", None, "not on plans у поставленому стані", "low", 143, "Table08 L")],
  None, None,
  {"lower": V(11, f"{S7}: 11 великих юферсів", "med"), "top": V(4, "Table07: 4 видно на марсі (частково закрито)", "low"), "tgallant": V(None, "not on plans")},
  {"backstays": V(3, f"{S7}: 1 малий на русленях + 2 на окремому бакштаг-русленці", "med"),
   "x0_px": V(kp(6349), f"{S3}, вид зверху", "med"), "x1_px": V(kp(7960), f"{S3}, вид зверху", "med"),
   "z": V(zz(2454), f"{S3}, вид збоку y 7400", "low"), "out": V(None, "not measured", est=1.3)})
zt_z = 30.5
miz = {
 "x_px": V(1332, "Table02 палуба: отвір щогли; Table03 вид збоку 1343.6", "high"),
 "rake_deg": V(1.0, "Table07 майже вертикально", "low"),
 "heel_z": V(None, "not on plans"),
 "top_platform": {"z": V(zt_z, f"{S6}: 1090 px над планширем юту при ~6 px/мм; Table08 бізань не має позначки палуби", "low"), "width": V(4.5, S6, "low")},
 "crosstrees": {"z": V(round(zt_z + 177*KIT, 2), f"{S8}: марс->салінг 177 мм (3180->4700 px)", "low"), "width": V(2.0, S6, "low")},
 "lower_cap_z": V(round(zt_z + 390/8.6*KIT, 2), f"{S8}: езельгофт x≈3570", "low"),
 "topmast_cap_z": V(round(zt_z + 1800/8.6*KIT, 2), f"{S8}: x≈4980", "low"),
 "lower": {"len": V(None, "not measured (модель 387 мм)")}, "top": {"len": V(None, "not measured (модель 215)")}, "tgallant": {"len": V(None, "not measured")},
 "yards": [
   {"name": "crossjack", "z": V(round(zt_z - 28*KIT, 2), S6, "low"), "len": V(round(251*KIT, 2), f"{S6}: 1544 px / 6.15 = ~251 мм (модель 280 = довжина гіка?)", "med"), "len_kit_mm": 251},
   {"name": "mizzen_topsail", "z": V(round(zt_z + 144*KIT, 2), S6, "low"), "len": V(round(195*KIT, 2), f"{S6}: ~193 мм", "med"), "len_kit_mm": 195},
   {"name": "mizzen_topgallant", "z": V(round(zt_z + 263*KIT, 2), S6, "low"), "len": V(round(130*KIT, 2), f"{S6}: ~131 мм", "med"), "len_kit_mm": 130}],
 "shrouds": {"lower": V(6, f"{S7}: 6 великих юферсів", "med"), "top": V(None, "not counted"), "tgallant": V(None, "not on plans")},
 "backstays": V(2, f"{S7}: 2 малі на окремому русленці", "med"),
 "channel": {"x0_px": V(kp(9080), f"{S3}, вид зверху", "med"), "x1_px": V(kp(10007), f"{S3}, вид зверху", "med"), "z": V(zz(2557), f"{S3}, вид збоку y 9300", "low"), "out": V(None, "not measured", est=1.0)}}
data["masts"] = {"Fore": fore, "Main": main, "Mizzen": miz}
data["bowsprit"] = {
 "heel": V([kp(1696), zz(2330)], f"{S3}, вид збоку: де бушприт входить у бак/перебірку гальюна (не справжня пʼята)", "med"),
 "steeve_deg": V(31, f"{S3}, вид збоку: верхня кромка 32.7°, нижня 29.4° (конус); Table08 теж ~31°", "high"),
 "len": V(round(230*KIT, 2), "Table08: L=230 мм ø10/8", "high"),
 "jibboom": V(round(225*KIT, 2), "Table08: L=225 мм ø5/4 (у моделі 250 — це блінда-рей)", "high"),
 "flying_jibboom": V(round(225*KIT, 2), "Table08: L=225 мм ø4/2", "high"),
 "spritsail_yard": V(round(250*KIT, 2), "Table08: L=250 мм ø5/2.5", "high"),
 "sprit_topsail_yard": V(round(175*KIT, 2), "Table08: L=175 мм ø3/1.5", "high"),
 "dolphin_striker": V(round(90*KIT, 2), "Table08: L=90 мм ø2/1.5", "high"),
 "outer_end": V([kp(400), zz(3110)], f"{S3}, вид збоку: кінець бушприта (езельгофт)", "med")}
data["mizzen_rig"] = {
 "boom_z": V(None, "not on plans у поставленому стані", est=19.5), "boom_len": V(round(280*KIT, 2), "Table08: L=280 мм ø6/3, з усами 98", "high"),
 "gaff_z": V(None, "not measured (Table05/07 — гафель видно, висота не знята)", est=26.0), "gaff_len": V(round(230*KIT, 2), "Table08: L=230 мм ø5/2.5 з усами; 185 мм у моделі — це флагшток (Table07 ø3×185)", "high"),
 "gaff_angle_deg": V(None, "not measured", est=40), "lateen": V(False, "Table06/07: гафельна бізань, латинської реї нема", "high"),
 "ensign_staff": V(round(185*KIT, 2), "Table07: ø3×185 мм", "high")}
data["rudder"] = {
 "profile": V([["fore", kp(10188), zz(400)], ["fore", kp(10224), zz(1000)], ["aft", kp(10604), zz(400)], ["aft", kp(10597), zz(1000)], ["aft", kp(10551), zz(1250)], ["aft", kp(10513), zz(1550)], ["aft", kp(10495), zz(1750)]], f"{S3}, вид збоку: передня й задня кромки пера по ink runs", "med", fmt="[кромка, keel_px, z]"),
 "bottom_z": V(zz(255), f"{S3}", "med"),
 "head_z": V(None, "not measured (під кормовим підзором; корму робить інший агент)", est=13.5)}
data["head"] = {
 "beakhead_bulkhead_x_px": V(kp(1880), f"{S3}, розріз", "med"),
 "platform_z": V(zz(6950-4532), f"{S3}, розріз: верх решітки гальюна (вид збоку теж ~x 2429)", "med"),
 "figure": V({"top_x_px": kp(633), "top_z": zz(2862), "desc": "герб з короною, два янголи/купідони, голови внизу"}, f"{S3}, вид збоку", "med"),
 "rails": V([[kp(y), zz(x)] for y, x in [(790, 2380), (1100, 2300), (1450, 2260), (1700, 2300), (1860, 2400)]], f"{S3}, вид збоку: верхній поручень гальюна від фігури до бака (очима)", "low"),
 "cathead": {"x_px": V(None, "not measured", est=230), "z": V(None, "not measured", est=15.2), "angle_deg": V(None, "not measured", est=35)},
 "anchor_droop_deg": V(None, "not on plans")}
data["model_compare"] = V([
 "щогли x 275/872/1260 -> план 347/943/1332 keel px (усі на ~3.0 м в корму)",
 "ватерлінія 6.6 -> 5.9 м",
 "нижні порти центр 8.7 -> 8.07 м; середні 10.7 -> 10.39; верхні 12.85 -> 12.88",
 "нижніх портів 15 -> 16 (є носовий), quarter 6 -> 5",
 "гафель 185 -> 230 мм; утлегар 250 -> 225; блінда-рей 13.6 м -> 18.6 м",
 "steeve 25 -> 31°",
 "KIT 0.078 -> 0.0743 (рангоут +4.7% відносно корпусу)",
 "борт: парабола sheer 0.5 -> сходинки бак 15.0 / шкафут 14.4 / шканці 15.7-16.0 / ют 16.8-17.3",
 "rig.json: клотики над ВЛ фок 56.4 / грот 63.8 (план 55.9 / 63.3) — близько",
 "крюйсель-рей 280 -> ~251 мм"], "build_params.json, HMSVictory.rig.json", "med")
data["notes"] = [
 "Корму (транець, галереї, вікна) не міряли — її робить інший агент.",
 "Масштаб: корпус моделі = 0.953 від 1:78; рангоут з підписів Table08 у мм перераховано з 0.0743 м/мм (узгоджено з корпусом). З 0.078 (як у build_params) усе на 4.7% більше.",
 "Висоти деталей щогл = палуба-партнерс (припущення: фок — бак 14.44, грот — шканці 14.27) + відстань по Table08. Клотик грота над ВЛ 63.3 м — збігається з реальним Victory (~62.5 м).",
 "Палуби з розрізу: верхня палуба лише на 0.05-0.12 м нижче порогів верхніх портів — підозріло; можливо, розріз зсунутий на ~0.5 м. Гарматна й нижня палуби — оцінка поріг-0.6 м.",
 "Висоти рей бізані — грубо (Table08 не має позначки палуби для бізані).",
 "Кількість вант — з юферсів на русленях Table07 (однієї сторони); частина великих юферсів може бути бакштагами стеньги.",
 "Накладання: Renders/measure/final_overlay.png."]
