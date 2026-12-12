"""Side-by-side of the model's side view (render_refs.py side_ortho) and the user's reference painting at the same scale:
the painting is scaled so its hull (cutwater at the water .. taffrail) is as long as the model's, both aligned at the
waterline and the stem. python refs_compare.py <side_ortho.png> <painting.jpg> <out.png> [label]
Painting points (photo_2026-12-12_20-07-00.jpg, 677 x 497 px, measured 2026-12-12): stem at the water x 130, taffrail
x 518, waterline row 391, waist rail row 355 (rail 36 px over the water = 0.093 x hull length)."""
import sys
from PIL import Image, ImageDraw
side, paint, out = sys.argv[1:4]
label = sys.argv[4] if len(sys.argv) > 4 else ""
P_STEM, P_TAFF, P_WL, P_RAIL = 130, 518, 391, 355
M_PX_PER_M = 2000 / 62.0                      # side_ortho: ortho_scale 62 m over 2000 px, camera z 6 at row 500
M_WL = int(round(500 + 6 * M_PX_PER_M))
m = Image.open(side).convert("RGB")
# model hull ends on the row 1 m over the water (dark hull pixels against the grey sky)
row = int(M_WL - 1.0 * M_PX_PER_M)
xs = [x for x in range(m.width) if sum(m.getpixel((x, row))) < 330]
m_stem, m_taff = min(xs), max(xs)
k = (m_taff - m_stem) / (P_TAFF - P_STEM)
p = Image.open(paint).convert("RGB")
p = p.resize((int(p.width * k), int(p.height * k)), Image.LANCZOS)
ox, oy = int(m_stem - P_STEM * k), int(M_WL - P_WL * k)   # painting offset in model pixels
top, bot = M_WL - int(13 * M_PX_PER_M), M_WL + int(1.5 * M_PX_PER_M)
W = m.width; H = bot - top
c = Image.new("RGB", (W, 2 * H + 30), (255, 255, 255))
c.paste(p.crop((-ox, top - oy, -ox + W, bot - oy)), (0, 0))
c.paste(m.crop((0, top, W, bot)), (0, H + 30))
d = ImageDraw.Draw(c)
L = (m_taff - m_stem) / M_PX_PER_M
for y0 in (0, H + 30):
    d.line([(0, y0 + M_WL - top), (W, y0 + M_WL - top)], fill=(0, 140, 255), width=2)
d.text((10, 5), f"reference painting, scaled to the model's hull length ({L:.1f} m); rail over water {P_WL - P_RAIL} px = "
                f"{(P_WL - P_RAIL) / (P_TAFF - P_STEM):.3f} x length", fill=(200, 0, 0))
d.text((10, H + 34), f"model {label}: hull {L:.1f} m (stem at the water .. taffrail), blue = waterline", fill=(200, 0, 0))
c.save(out)
print(f"[compare] model hull {L:.2f} m, scale {k:.3f}, painting rail over water {(P_WL - P_RAIL) * L / (P_TAFF - P_STEM):.2f} m at this length")
