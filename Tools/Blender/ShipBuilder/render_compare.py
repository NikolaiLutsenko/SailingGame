"""Two ships from the same cameras, one above the other.

blender -b --factory-startup -P render_compare.py -- <top.gltf> <bottom.gltf> <out dir> [top label] [bottom label]
Environment RENDER_EEVEE=1: lit EEVEE render with the full materials (colour factors such as tarred rope show), not
Workbench. The "wheel" view aims at each ship's own HelmWheel; every other view has the same camera for both.
"""
import bpy, sys, os
import numpy as np
from mathutils import Vector

A = sys.argv[sys.argv.index("--") + 1:]
OUT, LABELS = A[2], (A[3:5] + ["", ""])[:2]
os.makedirs(OUT, exist_ok=True)
VIEWS = (("side", (1, 0, .05), (0, -4, 26), 118), ("bow", (.9, -1, .3), (0, -27, 10), 44), ("stern", (.9, 1, .3), (0, 22, 8), 40),
         ("deck", (.7, -.8, .9), (0, 12, 9), 24), ("wheel", (.8, -1, .55), None, 12), ("whole", (.9, 1, .35), (0, -4, 26), 122))
W, H = 1600, 1100
for k, path in enumerate(A[:2]):
    bpy.ops.wm.read_factory_settings(use_empty=True)
    bpy.ops.import_scene.gltf(filepath=path)
    bpy.context.view_layer.update()
    sc = bpy.context.scene
    for im in bpy.data.images:
        if im.source == "FILE" and not im.packed_file and not os.path.exists(bpy.path.abspath(im.filepath)):
            print("[missing picture]", im.filepath)
    if os.environ.get("RENDER_EEVEE"):
        import math
        sc.render.engine = "BLENDER_EEVEE"
        sc.world = bpy.data.worlds.new("w"); sc.world.use_nodes = True
        bg = sc.world.node_tree.nodes["Background"]
        bg.inputs[0].default_value, bg.inputs[1].default_value = (.55, .65, .78, 1), 1.0
        sun = bpy.data.objects.new("sun", bpy.data.lights.new("sun", "SUN"))
        sun.data.energy, sun.data.angle = 3.2, math.radians(2)
        sun.rotation_euler = (math.radians(50), math.radians(10), math.radians(-35))
        sc.collection.objects.link(sun)
        sc.view_settings.view_transform = "AgX"
        sc.eevee.taa_render_samples = 32
    else:
        sc.render.engine = "BLENDER_WORKBENCH"
        sh = sc.display.shading
        sh.light, sh.color_type, sh.show_cavity, sh.show_backface_culling = "STUDIO", "TEXTURE", True, True
        sc.world = bpy.data.worlds.new("w")
        sc.world.color = (.5, .6, .7)
        sc.view_settings.view_transform = "Standard"
    sc.render.resolution_x, sc.render.resolution_y = W, H
    for a in dir(sc.render):
        if a.startswith("use_stamp_"):
            setattr(sc.render, a, False)
    sc.render.use_stamp, sc.render.use_stamp_note, sc.render.stamp_note_text = True, True, LABELS[k]
    sc.render.stamp_font_size = 34
    cam = bpy.data.objects.new("cam", bpy.data.cameras.new("cam"))
    sc.collection.objects.link(cam)
    sc.camera = cam
    cam.data.type, cam.data.clip_end = "ORTHO", 900
    wheel = bpy.data.objects.get("HelmWheel")
    for n, d, t, s in VIEWS:
        t = Vector(t) if t else wheel.matrix_world.translation + Vector((0, 0, .5))
        d = Vector(d).normalized()
        cam.location = t + d * 300
        cam.rotation_euler = (-d).to_track_quat("-Z", "Y").to_euler()
        cam.data.ortho_scale = s
        sc.render.filepath = os.path.join(OUT, f"_{n}_{k}.png")
        bpy.ops.render.render(write_still=True)
for n, *_ in VIEWS:
    px = []
    for k in (1, 0):        # (pictures start at the bottom row)
        f = os.path.join(OUT, f"_{n}_{k}.png")
        im = bpy.data.images.load(f)
        a = np.empty(W * H * 4, np.float32)
        im.pixels.foreach_get(a)
        px.append(a.reshape(H, W, 4))
        bpy.data.images.remove(im)
        os.remove(f)
    line = np.ones((6, W, 4), np.float32)
    im = bpy.data.images.new(n, W, H * 2 + 6)
    im.pixels.foreach_set(np.concatenate([px[0], line, px[1]]).ravel())
    im.filepath_raw, im.file_format = os.path.join(OUT, f"compare_{n}.png"), "PNG"
    im.save()
    print("[compare]", im.filepath_raw)
