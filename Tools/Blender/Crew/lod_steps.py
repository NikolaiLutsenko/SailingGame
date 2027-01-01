"""How small a man must be on the screen before his next lighter copy cannot be told from a finer one (MECHANICS.md M3.18).

blender -b --factory-startup -P lod_steps.py -- <out folder> <Name.fbx> [<Name.fbx> ...]: files of export_doll.py (textures beside them).
Every copy is drawn as tall as the man would be (in pixels), from four sides, lit, and set against the finest one drawn as tall;
the difference is in CIE Lab, the eye's own steps: 2.3 is just noticeable on a large patch side by side. Two numbers of a pair:
the mean over the man, and the worst little patch of him (3 x 3 pixels: what is seen as a jump). The table goes to steps.json and
the log; a sheet of the pairs, four times enlarged, to <Name>_steps.png. The borders in Crew.StepPixels are taken from it."""
import bpy, sys, os, json, math, numpy as np
from mathutils import Vector
OUT, *FILES = sys.argv[sys.argv.index('--') + 1:]; os.makedirs(OUT, exist_ok=True)
HIGH = (400, 300, 220, 160, 110, 80, 56, 40, 28, 20, 14, 10); SIDES = (20, 110, 200, 290); MEAN, PATCH = 1.6, 9.
def lab(c):
    c = np.where(c <= .04045, c / 12.92, ((c + .055) / 1.055) ** 2.4); x = c @ np.array(((.4124, .2126, .0193), (.3576, .7152, .1192), (.1805, .0722, .9505))) / (.9505, 1, 1.089)
    f = np.where(x > .008856, np.cbrt(x), 7.787 * x + 16 / 116); return np.stack([116 * f[..., 1] - 16, 500 * (f[..., 0] - f[..., 1]), 200 * (f[..., 1] - f[..., 2])], -1)
def soft(d): p = np.pad(d, 1); return sum(p[1 + y:p.shape[0] - 1 + y, 1 + x:p.shape[1] - 1 + x] for y in (-1, 0, 1) for x in (-1, 0, 1)) / 9
table = {}
for file in FILES:
    name = os.path.basename(file)[:-4]; here = os.path.dirname(file); bpy.ops.wm.read_factory_settings(use_empty=True); S = bpy.context.scene; bpy.ops.import_scene.fbx(filepath=file)
    men = sorted((o for o in S.objects if o.type == 'MESH'), key=lambda o: -len(o.data.polygons)); tri = [sum(len(p.vertices) - 2 for p in o.data.polygons) for o in men]
    def paint(m, hair):
        m.use_nodes = True; t = m.node_tree; b = t.nodes['Principled BSDF']; i = t.nodes.new('ShaderNodeTexImage'); i.image = bpy.data.images.load(os.path.join(here, f"{name}_{'hair' if hair else 'baseColor'}.png")); t.links.new(i.outputs[0], b.inputs['Base Color']); b.inputs['Roughness'].default_value = .88; b.inputs['Metallic'].default_value = 0
        if hair: cut = t.nodes.new('ShaderNodeMath'); cut.operation = 'GREATER_THAN'; cut.inputs[1].default_value = .42; t.links.new(i.outputs[1], cut.inputs[0]); t.links.new(cut.outputs[0], b.inputs['Alpha'])
        elif os.path.exists(os.path.join(here, name + '_normal.png')): n = t.nodes.new('ShaderNodeTexImage'); n.image = bpy.data.images.load(os.path.join(here, name + '_normal.png')); n.image.colorspace_settings.name = 'Non-Color'; u = t.nodes.new('ShaderNodeNormalMap'); t.links.new(n.outputs[0], u.inputs['Color']); t.links.new(u.outputs[0], b.inputs['Normal'])
    [paint(m, 'Hair' in m.name) for m in {m for o in men for m in o.data.materials}]
    for im in bpy.data.images:
        if im.size[0] > 1024: im.scale(1024, 1024)
    P = [men[0].matrix_world @ v.co for v in men[0].data.vertices]; z0, z1 = min(p.z for p in P), max(p.z for p in P); tall = z1 - z0; mid = (z0 + z1) / 2
    w = bpy.data.worlds.new('w'); S.world = w; w.use_nodes = True; w.node_tree.nodes['Background'].inputs[0].default_value = (.50, .60, .70, 1); w.node_tree.nodes['Background'].inputs[1].default_value = .7
    sun = bpy.data.objects.new('sun', bpy.data.lights.new('sun', 'SUN')); sun.data.energy = 3; sun.rotation_euler = (.9, .2, .6); S.collection.objects.link(sun); cam = bpy.data.objects.new('cam', bpy.data.cameras.new('cam')); S.collection.objects.link(cam); S.camera = cam; cam.data.type = 'ORTHO'
    S.render.engine = 'BLENDER_EEVEE'; S.eevee.taa_render_samples = 24; S.view_settings.view_transform = 'Standard'; S.render.image_settings.file_format = 'PNG'; S.render.filepath = os.path.join(OUT, '_one.png'); S.render.filter_size = 1.
    def shot(o, high, side):
        for q in men: q.hide_render = q is not o
        H = int(high * 1.16); S.render.resolution_x, S.render.resolution_y = int(high * .72), H; cam.data.ortho_scale = tall * H / high; a = math.radians(side); d = Vector((math.sin(a), -math.cos(a), .22)).normalized(); cam.location = Vector((0, 0, mid)) + d * 8; cam.rotation_euler = (-d).to_track_quat('-Z', 'Y').to_euler()
        bpy.ops.render.render(write_still=True); im = bpy.data.images.load(S.render.filepath); px = np.empty(im.size[0] * im.size[1] * 4, np.float32); im.pixels.foreach_get(px); px = px.reshape(im.size[1], im.size[0], 4)[::-1, :, :3].copy(); bpy.data.images.remove(im); return px
    res = {}; sheet = {}
    for high in HIGH:
        for side in SIDES:
            fine = shot(men[0], high, side); L = lab(fine); man = np.abs(L - L[0, 0]).sum(-1) > 3
            for k in range(1, len(men)):
                if tri[k] * 60 < high * high * .2: continue                 # hopeless: not worth a picture
                one = shot(men[k], high, side); D = np.sqrt(((lab(one) - L) ** 2).sum(-1)); man2 = man | (D > 3); m, p = float(D[man2].mean()), float(soft(D).max()); q = res.setdefault((high, k), [0., 0.]); q[0] = max(q[0], m); q[1] = max(q[1], p)
                if side == 20: sheet[high, k] = one
            if side == 20: sheet[high, 0] = fine
    print(f'[lod] {name}: triangles {tri}')
    for high in HIGH: print(f'[lod] {name} {high:4d} px: ' + '  '.join(f'{tri[k]}: {res[high, k][0]:.1f} / {res[high, k][1]:.0f}' for k in range(1, len(men)) if (high, k) in res))
    best = {tri[k]: max([h for h in HIGH if (h, k) in res and all(res[g, k][0] <= MEAN and res[g, k][1] <= PATCH for g in HIGH if g <= h and (g, k) in res)], default=0) for k in range(1, len(men))}; print(f'[lod] {name}: unseen up to, px: {best}', flush=True)
    table[name] = {'triangles': tri, 'unseen': best, 'all': {f'{h} {tri[k]}': [round(x, 2) for x in v] for (h, k), v in res.items()}}
    rows = []
    for high in (220, 110, 56):
        n = 1 if high > 200 else 2 if high > 100 else 4; r = [np.repeat(np.repeat(sheet[high, k], n, 0), n, 1) for k in range(len(men)) if (high, k) in sheet]; rows.append(np.concatenate(r, 1))
    W = max(r.shape[1] for r in rows); pic = np.concatenate([np.pad(r, ((0, 6), (0, W - r.shape[1]), (0, 0)), constant_values=.2) for r in rows]); im = bpy.data.images.new('s', W, pic.shape[0]); im.pixels.foreach_set(np.concatenate([pic[::-1], np.ones((*pic.shape[:2], 1))], 2).astype(np.float32).ravel()); im.filepath_raw = os.path.join(OUT, f'{name}_steps.png'); im.file_format = 'PNG'; im.save()
json.dump(table, open(os.path.join(OUT, 'steps.json'), 'w'), indent=1)
