# Накладає виміри з shape_measured.json на вид збоку Table03 (повернуто: ніс ліворуч) -> Renders/measure/final_overlay.png
import json, os
from PIL import Image, ImageDraw
Image.MAX_IMAGE_PIXELS = None
H = os.path.dirname(os.path.abspath(__file__))
d = json.load(open(os.path.join(H, "shape_measured.json"), encoding="utf-8"))
im = Image.open(os.path.join(H, "..", "Plans", "Table03.tif")).crop((0, 0, 3300, 10900)).convert("L").rotate(90, expand=True).convert("RGB")
W, Hh = im.size  # після повороту: x_img = y_tif, y_img = 3300 - x_tif
dr = ImageDraw.Draw(im)
def P(kpx, z): return (kpx * 6.546 + 182, 3300 - (z / 0.006291 + 203))
def line(pl, c, w=6):
    if len(pl) > 1: dr.line([P(a, z) for a, _, z in pl] if len(pl[0]) == 3 else [P(a, z) for a, z in pl], fill=c, width=w)
sh = d["sheer"]
for k in ("forecastle", "waist", "quarterdeck", "poop"): line(sh["rail"][k]["v"], (255, 0, 0), 8)
for k, c in (("upper_deck", (0, 160, 0)), ("forecastle_deck", (0, 160, 0)), ("quarterdeck", (0, 160, 0)), ("poop_deck", (0, 160, 0)), ("gun_deck", (0, 200, 200)), ("lower_deck", (0, 200, 200))): line(sh[k]["v"], c)
for k, v in sh["port_sills"].items(): line(v["v"], (255, 0, 255), 5)
for k, v in sh["wales"].items(): line(v["v"], (0, 0, 255), 5)
wl = d["waterline"]; dr.line([P(150, wl["z_fwd"]["v"]), P(1560, wl["z_aft"]["v"])], fill=(0, 120, 255), width=6)
for n, m in d["masts"].items():
    x = m["x_px"]["v"]
    for key in ("top_platform", "crosstrees"):
        z = m[key]["z"]["v"]; dr.line([P(x - 15, z), P(x + 15, z)], fill=(255, 128, 0), width=8)
    for y in m["yards"]:
        if y["z"]["v"] is not None: dr.line([P(x - 25, y["z"]["v"]), P(x + 25, y["z"]["v"])], fill=(200, 0, 0), width=8)
    dr.line([P(x, 5), P(x, 70)], fill=(255, 128, 0), width=4)
b = d["bowsprit"]; dr.line([P(*b["heel"]["v"]), P(*b["outer_end"]["v"])], fill=(255, 128, 0), width=6)
for e in d["rudder"]["profile"]["v"]: dr.ellipse([P(e[1], e[2])[0]-12, P(e[1], e[2])[1]-12, P(e[1], e[2])[0]+12, P(e[1], e[2])[1]+12], fill=(255, 0, 0))
im.resize((W // 6, Hh // 6)).save(os.path.join(H, "..", "Renders", "measure", "final_overlay.png"))
im.crop((0, 300, 5500, 2300)).resize((1833, 667)).save(os.path.join(H, "..", "Renders", "measure", "final_overlay_bow.png"))
im.crop((5500, 300, 10900, 2300)).resize((1800, 667)).save(os.path.join(H, "..", "Renders", "measure", "final_overlay_stern.png"))
print(W, Hh)
