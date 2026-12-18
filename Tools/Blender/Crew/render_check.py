"""Crew figure (issue #230): renders the check pictures again from the .blend that bake_sailor.py saved, after its
textures were changed on disk (skin_tone.py).

blender -b <out_dir>/<Name>.blend -P render_check.py -- <out_dir> <Name> [<height m>]

Writes <Name>_1_front.png, _2_threequarter.png and _5_face.png over the old ones."""
import bpy, sys, os
from mathutils import Vector

argv = sys.argv[sys.argv.index("--") + 1:]
OUT, NAME = argv[0], argv[1]
HEIGHT = float(argv[2]) if len(argv) > 2 else 1.82
P = OUT
exec(open(os.path.join(os.path.dirname(__file__), "..", "..", "Textures", "ornaments", "lib_r3.py"), encoding="utf-8").read())
for im in bpy.data.images:
    if im.filepath: im.reload()
mid = HEIGHT / 2
for n, loc, tgt, lens in (("1_front", (0, -5.2, mid), (0, 0, mid), 50), ("2_threequarter", (3.7, -3.7, mid + 0.3), (0, 0, mid), 50),
                          ("5_face", (0.35, -1.5, HEIGHT - 0.2), (0, 0, HEIGHT - 0.22), 60)):
    fw = (Vector(tgt) - Vector(loc)).normalized(); right = fw.cross(Vector((0, 0, 1))).normalized()
    rot = (fw * 0.6 + right * 0.45 + Vector((0, 0, -0.75))).to_track_quat("-Z", "Y").to_euler()
    shot(OUT, f"{NAME}_{n}", loc, tgt, lens, rot, res=(900, 1300))
