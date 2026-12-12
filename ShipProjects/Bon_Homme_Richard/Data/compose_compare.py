"""Contact sheets for render_compare.py: python compose_compare.py <bhr_dir> <ajax_dir> <out_dir> [<render_refs dir>]
refs_*.png: reference picture | BHR render; ajax_*.png: HMS Ajax | BHR, same camera and scale."""
import sys, os
from PIL import Image, ImageDraw
bd, ad, od = sys.argv[1:4]
REF = "C:/Users/lucen/Downloads/Telegram Desktop/"
os.makedirs(od, exist_ok=True)
def pair(a, b, la, lb, out, H=700, vertical=False):
    A, B = Image.open(a).convert("RGB"), Image.open(b).convert("RGB")
    if vertical:
        W = 1600; A = A.resize((W, int(A.height * W / A.width))); B = B.resize((W, int(B.height * W / B.width)))
        c = Image.new("RGB", (W, A.height + B.height + 10), "white"); c.paste(A, (0, 0)); c.paste(B, (0, A.height + 10))
        pos = [(8, 6), (8, A.height + 16)]
    else:
        A = A.resize((int(A.width * H / A.height), H)); B = B.resize((int(B.width * H / B.height), H))
        c = Image.new("RGB", (A.width + B.width + 10, H), "white"); c.paste(A, (0, 0)); c.paste(B, (A.width + 10, 0))
        pos = [(8, 6), (A.width + 18, 6)]
    d = ImageDraw.Draw(c)
    for (x, y), t in zip(pos, (la, lb)): d.rectangle([x - 4, y - 2, x + 7 * len(t), y + 12], fill="white"); d.text((x, y), t, fill=(200, 0, 0))
    c.save(out); print("[sheet]", out)
pair(REF + "photo_2026-12-12_21-15-35.jpg", f"{bd}/bhr_bow3q_low.png", "reference: 3D hull model", "BHR model", f"{od}/refs_bow3q.png")
pair(REF + "photo_2026-12-12_21-16-58.jpg", f"{bd}/bhr_model3q.png", "reference: kit model", "BHR model", f"{od}/refs_model3q.png")
pair(REF + "photo_2026-12-12_21-19-42.jpg", f"{bd}/bhr_stern3q.png", "reference: engraving (silhouette only)", "BHR model", f"{od}/refs_stern3q.png")
pair(REF + "photo_2026-12-12_20-06-38.jpg", f"{bd}/bhr_model3q.png", "reference: illustration", "BHR model", f"{od}/refs_illustration.png")
rd = sys.argv[4] if len(sys.argv) > 4 else None
pair(REF + "photo_2026-12-12_21-27-38.jpg", f"{bd}/bhr_bow3q_low.png", "reference: Hermione replica afloat", "BHR model", f"{od}/refs_hermione.png")
if rd: pair(REF + "photo_2026-12-12_21-27-47.jpg", f"{rd}/low_ref2.png", "reference: frigate painting", "BHR model", f"{od}/refs_frigate_painting.png")
for v in ("side_ortho", "game3q", "bow3q_low", "stern3q"):
    pair(f"{ad}/ajax_{v}.png", f"{bd}/bhr_{v}.png", "HMS Ajax", "Bon Homme Richard (same camera, same scale)", f"{od}/ajax_vs_bhr_{v}.png", vertical=(v == "side_ortho"))
