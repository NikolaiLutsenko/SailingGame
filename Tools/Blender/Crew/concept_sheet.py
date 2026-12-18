"""Crew concepts (issue #230): Flux pictures of each role in a T-pose and one numbered sheet for the user to pick from.

    python Tools/Blender/Crew/concept_sheet.py <out_dir> [--only 3,7] [--seed0 100]

Needs ComfyUI (Tools/Textures/README_3D.md). Writes c<N>.png (1024x1024), sheet.png and sheet_small.png; pictures that
already exist are kept (delete one to redo it, or pass another --seed0). The T-pose is a must: the auto-rigger bends
elbows badly from arms held at 45 degrees (issue #226)."""
import os, sys, subprocess, argparse
from PIL import Image, ImageDraw, ImageFont

sys.stdout.reconfigure(encoding="utf-8", errors="replace")   # role names are Cyrillic; a cp1252 console would stop the run
ap = argparse.ArgumentParser()
ap.add_argument("out"); ap.add_argument("--only", default=""); ap.add_argument("--seed0", type=int, default=100)
a = ap.parse_args()
os.makedirs(a.out, exist_ok=True)
FLUX = os.path.join(os.path.dirname(__file__), "..", "..", "Textures", "image_to_3d.py")

POSE = ("full body video game character, {who}, {wear}, late 18th century age of sail navy, "
        "standing in a strict T-pose, both arms stretched straight out horizontally to the sides at shoulder height, "
        "elbows straight, open empty hands with palms facing forward, legs slightly apart, feet pointing forward, "
        "front view facing the camera, symmetrical pose, the whole figure in frame from head to feet, "
        "realistic 3D character render with adult proportions, sharp focus, crisp details, soft even studio lighting, "
        "plain pure white background, holding nothing, no weapons, no props, no text")

# role: label for the sheet, what he wears, three looks (face, build, small differences)
ROLES = [
    ("канонір А", "bare-chested, a checked neckerchief tied over the head as a bandana, off-white canvas trousers rolled up to the calf, wide leather belt, barefoot",
     ["a muscular naval gunner about 35, tanned, short dark beard, blue checked bandana",
      "a broad heavy naval gunner about 45, bald under a red bandana, grey moustache, soot smudges on the arms",
      "a lean wiry naval gunner about 28, clean-shaven, sandy hair, dark blue bandana"]),
    ("канонір Б", "an off-white linen shirt with the sleeves rolled up above the elbows, an open dark waistcoat, knee-length canvas breeches, barefoot",
     ["a strong naval gunner about 40, dark hair tied back in a short pigtail, stubble, dark blue waistcoat, grey breeches",
      "a stocky naval gunner about 30, red neckerchief tied on the head, brown waistcoat, off-white breeches",
      "a tall naval gunner about 50, grey hair and grey sideburns, black neckerchief at the throat, dark grey waistcoat"]),
    ("матрос при вітрилах А", "a blue and white horizontally striped shirt, loose wide white canvas trousers ending above the ankle, a black neckerchief at the throat, bare head, barefoot",
     ["an agile young sailor about 25, tanned, short brown hair in a small tarred pigtail, clean-shaven",
      "a wiry sailor about 35, dark curly hair, short beard, a small gold earring",
      "a lean sailor about 45, weathered face, fair hair going grey, stubble"]),
    ("матрос при вітрилах Б", "a short waist-length dark blue seaman's jacket with brass buttons worn open over a checked shirt, loose white canvas trousers, a black low-crowned round tarred hat, black buckled shoes",
     ["a sturdy sailor about 30, brown hair, clean-shaven, red and white checked shirt",
      "a sailor about 40, black beard, blue and white checked shirt, red neckerchief",
      "a slim sailor about 22, blond hair in a pigtail, white shirt with a black neckerchief"]),
    ("морпіх", "a short single-breasted dark blue uniform coat with contrasting collar and cuffs and pewter buttons, two white leather crossbelts crossing on the chest, white breeches, black knee-high gaiters, black shoes, a black round hat with a narrow brim and a small cockade",
     ["a disciplined naval marine soldier about 30, clean-shaven, white collar and cuffs",
      "a naval marine soldier about 40, dark moustache, pale yellow collar and cuffs",
      "a young naval marine soldier about 24, fair hair, sky blue collar and cuffs"]),
    ("боцман", "a short dark blue jacket with brass buttons, a red waistcoat, a silver boatswain's whistle hanging on a chain around the neck, loose white trousers, a black round tarred hat, black buckled shoes",
     ["a stout broad-shouldered boatswain about 50, thick grey sideburns, stern red weathered face",
      "a big barrel-chested boatswain about 45, black beard, heavy brows",
      "a tough stocky boatswain about 55, bald with a grey pigtail, scar on the cheek, no hat"]),
    ("підношувач пороху", "a loose off-white shirt, a short open sleeveless jerkin, knee-length canvas trousers, barefoot",
     ["a slim young adult sailor about 19, a red knitted wool cap, freckles, brown jerkin",
      "a slim young adult sailor about 20, tousled black hair, bare head, dark blue jerkin, blue neckerchief",
      "a slim young adult sailor about 18, short blond hair, grey knitted cap, grey jerkin"]),
    ("лейтенант", "a dark blue naval officer's uniform coat with white lapels, white cuffs and gold buttons, a white waistcoat, white breeches, white stockings, black buckled shoes, a black bicorne hat with a gold loop",
     ["a young naval lieutenant about 27, clean-shaven, brown hair tied with a black ribbon",
      "a naval lieutenant about 35, dark sideburns, sharp face",
      "a naval lieutenant about 45, greying hair, calm weathered face"]),
]

cells = []   # (number, label, path)
only = {int(x) for x in a.only.split(",") if x}
n = 0
for label, wear, looks in ROLES:
    for k, who in enumerate(looks):
        n += 1
        path = os.path.join(a.out, f"c{n}.png")
        cells.append((n, f"{label} — {k + 1}", path))
        if only and n not in only: continue
        if os.path.exists(path) and not only: continue
        r = subprocess.run([sys.executable, FLUX, "flux", POSE.format(who=who, wear=wear), path, "--seed", str(a.seed0 + n)])
        print(f"[concepts] {n} {label}: {'ok' if r.returncode == 0 else 'FAILED'}", flush=True)

COLS, CELL, HEAD = 6, 512, 34
rows = (len(cells) + COLS - 1) // COLS
sheet = Image.new("RGB", (COLS * CELL, rows * (CELL + HEAD)), "white")
d = ImageDraw.Draw(sheet)
small = ImageFont.truetype("arial.ttf", 22); big = ImageFont.truetype("arialbd.ttf", 54)
for i, (num, label, path) in enumerate(cells):
    x, y = (i % COLS) * CELL, (i // COLS) * (CELL + HEAD)
    d.text((x + 8, y + 4), label, fill="black", font=small)
    if os.path.exists(path): sheet.paste(Image.open(path).convert("RGB").resize((CELL, CELL), Image.LANCZOS), (x, y + HEAD))
    d.text((x + 12, y + HEAD + 6), str(num), fill=(200, 0, 0), font=big)
sheet.save(os.path.join(a.out, "sheet.png"))
sheet.resize((sheet.width // 2, sheet.height // 2), Image.LANCZOS).save(os.path.join(a.out, "sheet_small.png"))
print("[concepts] sheet:", os.path.join(a.out, "sheet.png"))
