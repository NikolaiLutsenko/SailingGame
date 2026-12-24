"""
The captain's table under the career's paper map (MECHANICS.md M22.14, issue 314), seen straight from above.

  blender -b --factory-startup -P table.py -- <assets> <out> [--scale 0.33] [--samples 96]

Things lie as a captain left them: over one another, some beyond the screen's edge (16:9: x ±0.889, y ±0.5).

<assets>: what fetch.py downloads (all CC0). Writes <out>/Table.png (soft even light: the cabin's light is the game's) and
<out>/TableHeight.png (no map in it; what stands over the wood, white = HIGHEST: the game casts the shadows from it).
The table lies OVER the game's map with a hole in the shape of the worn sheet, so things can lie on the map's edges.
Units: the map's screen heights at the farthest zoom; the paper is PAPER wide, in the middle.
"""
import bpy, bmesh, math, random, sys, os
import numpy as np
from mathutils import Matrix, Vector

args = sys.argv[sys.argv.index("--") + 1:]
SRC, OUT = os.path.abspath(args[0]), os.path.abspath(args[1])
opt = lambda n, d: type(d)(args[args.index(n) + 1]) if n in args else d
SCALE, SAMPLES = opt("--scale", 1.0), opt("--samples", 96)
WIDE, HIGH, PAPER, HIGHEST = 3072, 1280, 0.86, 0.10

bpy.ops.wm.read_factory_settings(use_empty=True)
scene = bpy.context.scene
random.seed(3)


# ---------------------------------------------------------------- materials

def material(name, color=(0.5, 0.5, 0.5), rough=0.5, metal=0.0, image=None, rough_image=None, normal=None, bump=0.0, grain=0.0, scale=60.0, gain=1.0, sat=1.0):
    m = bpy.data.materials.new(name)
    m.use_nodes = True
    n, l = m.node_tree.nodes, m.node_tree.links
    b = next(x for x in n if x.type == 'BSDF_PRINCIPLED')
    b.inputs['Base Color'].default_value = (*color, 1)
    b.inputs['Roughness'].default_value = rough
    b.inputs['Metallic'].default_value = metal
    def tex(path, data=False):
        t = n.new('ShaderNodeTexImage')
        t.image = bpy.data.images.load(path)
        if data: t.image.colorspace_settings.name = 'Non-Color'
        return t
    if image:
        hs = n.new('ShaderNodeHueSaturation')
        hs.inputs['Value'].default_value, hs.inputs['Saturation'].default_value = gain, sat
        l.new(tex(image).outputs[0], hs.inputs['Color'])
        l.new(hs.outputs[0], b.inputs['Base Color'])
    if rough_image: l.new(tex(rough_image, True).outputs[0], b.inputs['Roughness'])
    if normal:
        k = n.new('ShaderNodeNormalMap')
        l.new(tex(normal, True).outputs[0], k.inputs['Color'])
        l.new(k.outputs[0], b.inputs['Normal'])
    if grain > 0 or bump > 0:
        noise = n.new('ShaderNodeTexNoise')
        noise.inputs['Scale'].default_value, noise.inputs['Detail'].default_value = scale, 8
        c = n.new('ShaderNodeTexCoord')
        l.new(c.outputs['Object'], noise.inputs['Vector'])
        if grain > 0 and not image:
            r = n.new('ShaderNodeValToRGB')
            r.color_ramp.elements[0].position, r.color_ramp.elements[1].position = 0.3, 0.7
            r.color_ramp.elements[0].color = (*[x * (1 - grain) for x in color], 1)
            r.color_ramp.elements[1].color = (*[min(1, x * (1 + grain)) for x in color], 1)
            l.new(noise.outputs[0], r.inputs[0])
            l.new(r.outputs[0], b.inputs['Base Color'])
        if bump > 0:
            k = n.new('ShaderNodeBump')
            k.inputs['Strength'].default_value, k.inputs['Distance'].default_value = bump, 0.002
            l.new(noise.outputs[0], k.inputs['Height'])
            l.new(k.outputs[0], b.inputs['Normal'])
    return m


BRASS = material("brass", (0.60, 0.37, 0.13), 0.28, 1.0, grain=0.35, scale=40)
STEEL = material("steel", (0.42, 0.42, 0.44), 0.35, 1.0, grain=0.2)
LEATHER = material("leather", (0.085, 0.034, 0.012), 0.6, grain=0.5, scale=90, bump=0.5)
BOOK = material("book", (0.075, 0.028, 0.011), 0.6, grain=0.55, scale=70, bump=0.5)
GILT = material("gilt", (0.50, 0.32, 0.11), 0.45, 1.0, grain=0.5, scale=70)
PAGES = material("pages", (0.60, 0.50, 0.34), 0.9, grain=0.15)
GLASS = material("glass", (0.02, 0.03, 0.035), 0.08)
NOTE = material("note", (0.60, 0.49, 0.32), 0.9, grain=0.12, scale=9)
CHART = material("chart", (0.56, 0.43, 0.25), 0.85, grain=0.2, scale=22)
INK = material("ink", (0.035, 0.020, 0.012), 0.8)
RIBBON = material("ribbon", (0.26, 0.018, 0.014), 0.55, grain=0.2)
PEWTER = material("pewter", (0.30, 0.29, 0.27), 0.42, 1.0, grain=0.3)
FEATHER = material("feather", (0.62, 0.57, 0.48), 0.8, grain=0.25, scale=30)
SHEET = material("sheet", (0.72, 0.58, 0.38), 0.9)


# ---------------------------------------------------------------- shapes

def add(name, bm, mat, smooth=False):
    me = bpy.data.meshes.new(name)
    bm.normal_update()
    bm.to_mesh(me)
    bm.free()
    o = bpy.data.objects.new(name, me)
    scene.collection.objects.link(o)
    if mat: me.materials.append(mat)
    if smooth:
        for p in me.polygons: p.use_smooth = True
    return o


def bevel(o, width, segments=3):
    b = o.modifiers.new("b", 'BEVEL')
    b.width, b.segments, b.limit_method = width, segments, 'ANGLE'
    return o


def box(name, x0, y0, x1, y1, z0, z1, mat, round=0.0):
    bm = bmesh.new()
    bmesh.ops.create_cube(bm, size=1, matrix=Matrix.Translation(((x0 + x1) / 2, (y0 + y1) / 2, (z0 + z1) / 2)) @ Matrix.Diagonal((x1 - x0, y1 - y0, z1 - z0, 1)))
    o = add(name, bm, mat)
    return bevel(o, round) if round else o


def lathe(name, profile, mat, steps=64):
    """A body of revolution about x: (x, radius) points."""
    bm = bmesh.new()
    rings = [[bm.verts.new((x, r * math.cos(a), r * math.sin(a))) for a in (2 * math.pi * k / steps for k in range(steps))] for x, r in profile]
    for a, b in zip(rings, rings[1:]):
        for k in range(steps): bm.faces.new((a[k], a[(k + 1) % steps], b[(k + 1) % steps], b[k]))
    bm.faces.new(rings[0]); bm.faces.new(rings[-1])
    bmesh.ops.recalc_face_normals(bm, faces=bm.faces)
    o = add(name, bm, mat, True)
    e = o.modifiers.new("e", 'EDGE_SPLIT')
    e.split_angle = math.radians(35)
    return o


def cut(name, outline, z0, z1, mat, uv, round=0.0):
    """A plate of this outline; uv(x, y) -> its place in the picture."""
    bm = bmesh.new()
    f = bm.faces.new([bm.verts.new((x, y, z0)) for x, y in outline])
    if f.normal.z == 0: f.normal_update()
    if f.normal.z < 0: f.normal_flip()
    top = [g for g in bmesh.ops.extrude_face_region(bm, geom=[f])['geom'] if isinstance(g, bmesh.types.BMVert)]
    for v in top: v.co.z = z1
    bmesh.ops.recalc_face_normals(bm, faces=bm.faces)
    layer = bm.loops.layers.uv.new()
    for f in bm.faces:
        for lp in f.loops: lp[layer].uv = uv(lp.vert.co.x, lp.vert.co.y)
    o = add(name, bm, mat)
    return bevel(o, round, 2) if round else o


def place(parts, x, y, turn, size=1.0, z=0.0):
    root = bpy.data.objects.new("root", None)
    scene.collection.objects.link(root)
    for p in parts: p.parent = root
    root.matrix_world = Matrix.Translation((x, y, z)) @ Matrix.Rotation(math.radians(turn), 4, 'Z') @ Matrix.Scale(size, 4)
    return root


def load(name):
    was = set(bpy.data.objects)
    bpy.ops.import_scene.gltf(filepath=os.path.join(SRC, name, name + ".gltf"))
    return [o for o in bpy.data.objects if o not in was]


# ---------------------------------------------------------------- the table

wood = material("wood", image=f"{SRC}/wood/Diffuse.jpg", rough_image=f"{SRC}/wood/Rough.jpg", normal=f"{SRC}/wood/nor_gl.jpg", gain=1.4, sat=1.0)
box("under", -2, -1, 2, 1, -0.05, -0.012, material("gap", (0.012, 0.007, 0.004), 0.9))
edges, y = [-0.62, -0.335, -0.02, 0.27, 0.62], None
for i, (a, b) in enumerate(zip(edges, edges[1:])):
    u0, v0 = random.random(), random.random()
    bm = bmesh.new()
    bmesh.ops.create_cube(bm, size=1, matrix=Matrix.Translation((0, (a + b) / 2, -0.02 - 0.0006 * (i % 2))) @ Matrix.Diagonal((2.7, b - a - 0.0010, 0.04, 1)))
    layer = bm.loops.layers.uv.new()
    for f in bm.faces:
        for lp in f.loops: lp[layer].uv = (u0 + lp.vert.co.y / 1.15, v0 + lp.vert.co.x / 1.15)   # the grain along the boards
    bevel(add("board", bm, wood), 0.0022, 3)

# ---------------------------------------------------------------- the map's sheet: a hole with worn, torn edges that try to roll up

h, SPAN, N = PAPER / 2, 0.90, 2048
rng = np.random.default_rng(11)
def course(waves, n=N):   # a smooth random course along an edge, about -1..1
    t, out = np.linspace(-SPAN / 2, SPAN / 2, n), np.zeros(n)
    for f, a in waves: out += a * np.sin(2 * np.pi * f * t + rng.uniform(0, 6.28))
    return out
g = np.linspace(-SPAN / 2, SPAN / 2, N)
X, Y = np.meshgrid(g, g)
HELD = [(-.44, -.33), (.42, -.27), (.415, -.40), (.45, .33), (-.44, .27)]   # things lie here: the edge is pressed down
near = np.full((N, N), 9.0)      # how far inside the sheet, over all four edges
lift, dark = np.zeros((N, N)), np.zeros((N, N))
for axis, sign in ((0, -1), (0, 1), (1, -1), (1, 1)):
    A, B = (X, Y) if axis == 0 else (Y, X)       # across the edge, along it
    rag = 0.0022 + 0.0009 * course([(2.1, .7), (5.3, .5), (11, .4)]) + 0.0006 * course([(37, .6), (71, .5), (130, .5), (240, .4)])
    curl = np.clip(0.45 + 0.55 * course([(0.9, .7), (2.3, .6)]), 0, 1)
    for hx, hy in HELD:
        a, b = (hx, hy) if axis == 0 else (hy, hx)
        if a * sign > 0.38: curl *= 1 - np.exp(-((g - b) / 0.075) ** 2)
    rag = np.clip(rag, 0.0004, None) + 0.0035 * curl
    for _ in range(4):                            # tears
        c, w, d = rng.uniform(-.38, .38), rng.uniform(.0012, .0035), rng.uniform(.005, .013)
        rag = np.maximum(rag, d * np.clip(1 - np.abs(g - c - 0.0012 * course([(90, 1)])) / w, 0, 1))
    pick = np.broadcast_to(rag[:, None], (N, N)) if axis == 0 else np.broadcast_to(rag[None, :], (N, N))
    up = np.broadcast_to(curl[:, None], (N, N)) if axis == 0 else np.broadcast_to(curl[None, :], (N, N))
    d = h - A * sign
    near = np.minimum(near, d - pick)
    rise = np.clip(1 - d / 0.075, 0, 1)
    lift = np.maximum(lift, up * 0.024 * rise ** 2)
    away = 1.0 if (axis, sign) in ((0, -1), (1, 1)) else 0.35   # the window is on the left, above: these sides lean from it
    dark = 1 - (1 - dark) * (1 - 0.60 * away * up * rise ** 1.4)
cover = np.clip(near / 0.0009 + 0.5, 0, 1)
dirt = 0.60 * np.exp(-np.clip(near, 0, 1) / 0.0016) + 0.16 * np.exp(-np.clip(near, 0, 1) / 0.012)

stain = 1 - (1 - dark) * (1 - dirt)   # only the edge's: the sheet's own wear is painted with the map (WorldMapPainter.Wear)
px_ = np.stack([cover, stain, np.zeros_like(cover), np.ones_like(cover)], -1).astype(np.float32)
mask = bpy.data.images.new("mask", N, N, float_buffer=True)
mask.colorspace_settings.name = 'Non-Color'
mask.pixels.foreach_set(px_.ravel())
mask.update()

HOLE = bpy.data.materials.new("hole")
HOLE.use_nodes = True
n_, l_ = HOLE.node_tree.nodes, HOLE.node_tree.links
n_.clear()
t_, sp, ho, di, tr, m1, m2, ou = [n_.new('ShaderNode' + k) for k in ('TexImage', 'SeparateColor', 'Holdout', 'BsdfDiffuse', 'BsdfTransparent', 'MixShader', 'MixShader', 'OutputMaterial')]
t_.image, t_.extension = mask, 'EXTEND'
di.inputs[0].default_value = (0.075, 0.040, 0.016, 1)
l_.new(t_.outputs[0], sp.inputs[0])
l_.new(sp.outputs[1], m1.inputs[0]); l_.new(ho.outputs[0], m1.inputs[1]); l_.new(di.outputs[0], m1.inputs[2])
l_.new(sp.outputs[0], m2.inputs[0]); l_.new(tr.outputs[0], m2.inputs[1]); l_.new(m1.outputs[0], m2.inputs[2]); l_.new(m2.outputs[0], ou.inputs[0])

G = 220
bm = bmesh.new()
def lifted(x, y):
    i, j = min(N - 1, max(0, int((x / SPAN + .5) * N))), min(N - 1, max(0, int((y / SPAN + .5) * N)))
    return float(lift[j, i]) + .0016
grid = [[bm.verts.new((x, y, lifted(x, y))) for x in np.linspace(-h, h, G + 1)] for y in np.linspace(-h, h, G + 1)]
uvl = bm.loops.layers.uv.new()
for a, b in zip(grid, grid[1:]):
    for k in range(G):
        f = bm.faces.new((a[k], a[k + 1], b[k + 1], b[k]))
        for lp in f.loops: lp[uvl].uv = (lp.vert.co.x / SPAN + .5, lp.vert.co.y / SPAN + .5)
paper = add("paper", bm, HOLE, True)
# ---------------------------------------------------------------- the octant: the photograph on plates of its own outlines

OCT = f"{SRC}/octant.jpg"
OW, OH, K = 663.0, 900.0, 0.46 / 760.0   # the outlines are in a 663 × 900 copy of the photograph
sx = lambda p: [((x - 325) * K, (450 - y) * K) for x, y in p]
ouv = lambda x, y: ((x / K + 325) / OW, 1 - (450 - y / K) / OH)
photo = material("octant", image=OCT, rough=0.42, gain=0.92, sat=0.78)
disk = lambda x, y, r, n=48: [(x + r * math.cos(2 * math.pi * k / n), y + r * math.sin(2 * math.pi * k / n)) for k in range(n)]
left = [(292, 100), (312, 84), (335, 79), (362, 84), (385, 98), (400, 120), (406, 150), (400, 178), (392, 196), (398, 214), (404, 234), (330, 300), (296, 362), (258, 430), (228, 500), (213, 555), (197, 600), (172, 640), (120, 765), (84, 762),
        (120, 660), (169, 509), (157, 502), (158, 478), (166, 455), (140, 455), (124, 436), (124, 414), (140, 400), (164, 398), (187, 345), (203, 307), (189, 292), (187, 270), (200, 254), (219, 250), (222, 240), (238, 238), (249, 214), (262, 194), (277, 197), (290, 190), (280, 165), (278, 130)]
right = [(392, 196), (408, 236), (430, 238), (443, 256), (446, 285), (434, 305), (430, 322), (460, 430), (497, 545), (552, 660), (556, 680), (548, 690), (567, 748), (537, 756), (487, 628), (470, 596), (440, 470), (400, 330), (340, 200)]
bar = [(192, 592), (480, 596), (490, 629), (172, 637)]
post = [(311, 632), (350, 632), (344, 797), (311, 797)]
arc = lambda t: (28 + (616 - 28) * t, 0)
low = [(33, 780), (90, 803), (150, 817), (220, 824), (300, 826), (380, 821), (440, 813), (520, 795), (590, 770), (613, 755)]
high_ = [(616, 742), (608, 728), (595, 725), (560, 738), (520, 752), (440, 777), (380, 788), (300, 796), (220, 790), (150, 777), (110, 764), (60, 741), (42, 742), (30, 760)]
arm = [(318, 205), (384, 195), (398, 262), (418, 372), (440, 480), (462, 610), (485, 768), (520, 766), (526, 800), (503, 806), (500, 820), (484, 829), (466, 826), (456, 816), (436, 813), (434, 788), (452, 776), (425, 640), (395, 500), (365, 370), (338, 262)]
parts = [cut("oct frame", sx(left), 0.004, 0.016, photo, ouv, 0.0012), cut("oct leg", sx(right), 0.004, 0.0158, photo, ouv, 0.0012),
         cut("oct bar", sx(bar), 0.004, 0.0145, photo, ouv, 0.001), cut("oct post", sx(post), 0.004, 0.0145, photo, ouv, 0.001),
         cut("oct limb", sx(low + high_), 0.003, 0.0175, photo, ouv, 0.001), cut("oct arm", sx(arm), 0.0175, 0.0195, photo, ouv, 0.0005),
         cut("oct pivot", sx(disk(338, 149, 58)), 0.016, 0.0225, photo, ouv, 0.0008),
         cut("oct mirror", sx([(330, 86), (343, 85), (368, 208), (354, 210)]), 0.0225, 0.045, photo, ouv),
         cut("oct sight", sx([(256, 222), (278, 209), (350, 298), (344, 307), (318, 292)]), 0.016, 0.030, photo, ouv),
         cut("oct small", sx(disk(211, 285, 24, 24)), 0.016, 0.028, photo, ouv), cut("oct small2", sx(disk(166, 434, 24, 24)), 0.016, 0.028, photo, ouv),
         cut("oct knob", sx(disk(434, 286, 13, 20)), 0.0155, 0.026, photo, ouv)]
place(parts, -0.690, 0.125, 14, 0.94, 0.004)

# ---------------------------------------------------------------- the coins

coins = material("coins", image=f"{SRC}/coins.jpg", rough=0.45, metal=0.55, gain=1.1)
def coin(x, y, turn, face, z=0.0):
    cx, cy, r = ((247, 225, 184), (654, 225, 184))[face]
    q = 0.0215 / r
    o = cut("coin", [(math.cos(a) * 0.0215, math.sin(a) * 0.0215) for a in (2 * math.pi * k / 72 for k in range(72))], 0, 0.0026, coins,
            lambda px, py: ((px / q + cx) / 900.0, 1 - (cy - py / q) / 449.0), 0.0005)
    place([o], x, y, turn, 1.0, z)
coin(0.398, -0.345, 25, 0, .0022)
coin(0.433, -0.372, -70, 1, .0024)
coin(0.408, -0.383, 140, 0, .0050)
coin(0.505, -0.338, 60, 1)
coin(0.480, -0.470, 200, 0)

# ---------------------------------------------------------------- the spyglass

R = 0.021
glass = [lathe("tube", [(-0.10, R), (0.115, R)], LEATHER),
         lathe("mouth", [(0.112, R + .0016), (0.120, R + .0022), (0.124, R + .0010), (0.150, R + .0010), (0.153, R + .0032), (0.160, R + .0032), (0.162, R + .0012), (0.162, R - .002)], BRASS),
         lathe("lens", [(0.1605, R - .0025), (0.1622, R - .0028)], GLASS),
         lathe("ring", [(-0.106, R + .0004), (-0.105, R + .0020), (-0.098, R + .0020), (-0.096, R + .0004)], BRASS),
         lathe("draw", [(-0.185, R - .0035), (-0.10, R - .0035)], BRASS),
         lathe("ring2", [(-0.190, R - .0030), (-0.189, R - .0012), (-0.182, R - .0012), (-0.180, R - .0030)], BRASS),
         lathe("draw2", [(-0.245, R - .0070), (-0.185, R - .0070)], BRASS),
         lathe("eye", [(-0.262, R - .009), (-0.260, R - .003), (-0.252, R - .0025), (-0.246, R - .005), (-0.243, R - .007)], BRASS)]
place(glass, 0.625, -0.135, 31, 1.0, R + .006)

# ---------------------------------------------------------------- the journal

W, H, T = 0.105, 0.145, 0.030
book = [box("pages", -W + .004, -H + .005, W - .005, H - .005, 0.003, T - .003, PAGES),
        box("cover", -W, -H, W, H, T - .0036, T, BOOK, 0.0016), box("back", -W, -H, W, H, 0, .0036, BOOK, 0.0016),
        box("spine", -W - .006, -H, -W + .010, H, 0.0, T + .0012, BOOK, 0.005)]
for k in (-0.095, -0.045, 0.005, 0.055, 0.105): book.append(box("band", -W - .0075, k - .004, -W + .012, k + .004, 0.002, T + .0030, BOOK, 0.0028))
for m, t in ((0.010, 0.0011), (0.0145, 0.0005)):   # the tooled border
    x0, x1, y0, y1 = -W + .014 + m, W - m, -H + m, H - m
    for r in ((x0, y0, x1, y0 + t), (x0, y1 - t, x1, y1), (x0, y0, x0 + t, y1), (x1 - t, y0, x1, y1)): book.append(box("tool", *r, T - .001, T + .00015, GILT))
book.append(box("strap", W - .052, -H - .0015, W - .036, H + .0015, 0.0, T + .0022, LEATHER, 0.0010))
book.append(box("buckle", W - .056, -.020, W - .032, .006, T + .002, T + .0045, BRASS, 0.0010))
place(book, 0.800, 0.300, -13, 1.0, 0.033)
under = [box("pages2", -.115, -.155, .112, .152, 0.003, .029, PAGES), box("cover2", -.12, -.16, .12, .16, .029, .0325, LEATHER, 0.0016), box("spine2", -.127, -.16, -.108, .16, 0, .033, LEATHER, 0.005)]
place(under, 0.835, 0.335, 8, 1.0)

# ---------------------------------------------------------------- the dividers

def leg(turn):
    bm = bmesh.new()
    rows = [(0.0, .0052, .0034), (-0.012, .0050, .0034), (-0.10, .0034, .0028)]
    ring = [[bm.verts.new((sx_ * w, y_, .004 + sz * t)) for sx_, sz in ((-1, -1), (1, -1), (1, 1), (-1, 1))] for y_, w, t in rows]
    for a, b in zip(ring, ring[1:]):
        for k in range(4): bm.faces.new((a[k], a[(k + 1) % 4], b[(k + 1) % 4], b[k]))
    bm.faces.new(ring[0]); bm.faces.new(ring[-1])
    bmesh.ops.recalc_face_normals(bm, faces=bm.faces)
    a = bevel(add("leg", bm, BRASS), 0.0009, 2)
    b = lathe("point", [(0.098, .0030), (0.104, .0030), (0.106, .0024), (0.172, .0004)], STEEL, 20)
    b.matrix_world = Matrix.Translation((0, 0, .004)) @ Matrix.Rotation(math.radians(-90), 4, 'Z')
    r = place([a, b], 0, 0, turn)
    return r
hinge = lathe("hinge", [(0.0, .0092), (.0085, .0092), (.0095, .0080)], BRASS)
hinge.matrix_world = Matrix.Rotation(math.radians(-90), 4, 'Y')
screw = lathe("screw", [(.0095, .0036), (.0120, .0034), (.0125, .0024)], STEEL, 24)
screw.matrix_world = Matrix.Rotation(math.radians(-90), 4, 'Y')
place([leg(-15), leg(15), hinge, screw], -0.520, 0.335, 52, 1.05, 0.0050)

# ---------------------------------------------------------------- the models: the compass, the candle

def settle(objs, x, y, turn, size, keep=None, lay=None):
    """Meshes of a model (those under a name), its middle over (x, y), the largest side this long, standing on the wood."""
    meshes = [o for o in objs if o.type == 'MESH']
    print("MODEL", [(o.name, tuple(round(d, 3) for d in o.dimensions)) for o in meshes])
    if keep:
        for o in meshes:
            if not keep(o): o.hide_render = True
        meshes = [o for o in meshes if keep(o)]
    if lay:
        for o in objs:
            if o.parent is None: o.matrix_world = Matrix.Rotation(math.radians(lay), 4, 'X') @ o.matrix_world
    bpy.context.view_layer.update()
    pts = [o.matrix_world @ Vector(c) for o in meshes for c in o.bound_box]
    lo, hi = [Vector([f(p[i] for p in pts) for i in range(3)]) for f in (min, max)]
    k = size / max(hi.x - lo.x, hi.y - lo.y)
    m = Matrix.Translation((x, y, 0)) @ Matrix.Rotation(math.radians(turn), 4, 'Z') @ Matrix.Scale(k, 4) @ Matrix.Translation((-(lo.x + hi.x) / 2, -(lo.y + hi.y) / 2, -lo.z))
    for o in objs:
        if o.parent is None: o.matrix_world = m @ o.matrix_world

settle(load("seadogs_compass"), -0.462, -0.325, 24, 0.150)
settle(load("brass_candleholders"), 0.868, -0.235, 0, 0.115, lambda o: "_01" in o.name and "flame" not in o.name.lower())
WAX = material("wax", (0.66, 0.55, 0.36), 0.45, grain=0.1)
for hx, hy in ((0.868, -0.235), (-0.605, -0.235)):
  candle = [lathe("candle", [(0.0, .0125), (.012, .0125), (.0135, .0118), (.0120, .0095), (.0112, .0010)], WAX, 40), lathe("wick", [(.010, .0013), (.0185, .0010)], material("wick", (0.02, 0.015, 0.012), 0.9), 12)]
  for c in candle: c.matrix_world = Matrix.Translation((hx, hy, 0.435)) @ Matrix.Rotation(math.radians(-90), 4, 'Y')

settle(load("brass_candleholders"), -0.605, -0.235, 40, 0.115, lambda o: "_01" in o.name)
WINE = material("wine", (0.045, 0.004, 0.006), 0.12)
mug = [lathe("mug", [(0, .038), (.004, .040), (.010, .037), (.060, .034), (.085, .036), (.088, .0365), (.0885, .0350), (.086, .0338), (.055, .0325)], PEWTER), lathe("wineface", [(.0615, .0329), (.0620, .0327)], WINE)]
for q in mug: q.matrix_world = Matrix.Translation((-0.640, -0.462, 0)) @ Matrix.Rotation(math.radians(-90), 4, 'Y')
bpy.ops.mesh.primitive_torus_add(major_radius=.022, minor_radius=.0042, location=(-0.690, -0.450, .048), rotation=(math.radians(90), 0, math.radians(-14)))
bpy.context.object.data.materials.append(PEWTER)
for q in bpy.context.object.data.polygons: q.use_smooth = True
settle(load("vintage_pocket_watch"), 0.462, 0.325, 28, 0.098, None, -90)

# ---------------------------------------------------------------- the watch's chain, going under the books

bm_path = [(0.487, 0.372), (0.510, 0.392), (0.560, 0.375), (0.592, 0.320), (0.618, 0.282), (0.640, 0.262), (0.668, 0.262), (0.690, 0.285), (0.715, 0.315)]
def along(pts, step):
    out, rest = [], 0.0
    P = [Vector((*p, 0)) for p in pts]
    for i in range(len(P) - 1):
        a, b, c, d = P[max(i - 1, 0)], P[i], P[i + 1], P[min(i + 2, len(P) - 1)]
        for k in range(40):
            t = k / 40
            out.append(0.5 * ((2 * b) + (c - a) * t + (2 * a - 5 * b + 4 * c - d) * t * t + (3 * b - a - 3 * c + d) * t ** 3))
    pick, last = [out[0]], out[0]
    for q in out:
        if (q - last).length >= step: pick.append(q); last = q
    return pick
links = along(bm_path, 0.0062)
for i, (a, b) in enumerate(zip(links, links[1:])):
    bpy.ops.mesh.primitive_torus_add(major_radius=0.0038, minor_radius=0.0009, major_segments=20, minor_segments=8)
    o = bpy.context.object
    o.data.materials.append(BRASS)
    for q in o.data.polygons: q.use_smooth = True
    d = b - a
    o.matrix_world = Matrix.Translation((*((a + b) / 2).xy, 0.0032)) @ Matrix.Rotation(math.atan2(d.y, d.x), 4, 'Z') @ Matrix.Rotation(math.radians(20 if i % 2 else 72), 4, 'X') @ Matrix.Diagonal((1.2, 0.8, 1, 1))

# ---------------------------------------------------------------- the pistol: a photograph on plates, as the octant

PK = 0.42 / 1470.0
px = lambda p: [((x - 850) * PK, (480 - y) * PK) for x, y in p]
puv = lambda x, y: ((x / PK + 850) / 1700.0, 1 - (480 - y / PK) / 964.0)
gun = material("pistol", image=f"{SRC}/pistol.jpg", rough=0.45, gain=1.5)
body = [(112, 640), (118, 616), (165, 600), (200, 580), (240, 535), (290, 488), (345, 450), (400, 424), (460, 398), (520, 384), (570, 376), (640, 370), (1000, 371), (1420, 368), (1440, 361), (1455, 368), (1579, 371), (1581, 398), (1571, 430), (1569, 459), (1500, 457),
        (1418, 460), (1336, 463), (1160, 467), (1060, 472), (960, 480), (800, 488), (700, 494), (600, 495), (500, 503), (430, 523), (370, 548), (325, 578), (295, 613), (278, 650), (272, 683), (261, 712), (235, 736), (180, 742), (142, 717), (123, 694)]
lock = [(556, 370), (554, 350), (566, 336), (580, 326), (576, 312), (587, 290), (599, 267), (606, 268), (603, 288), (614, 290), (616, 264), (630, 258), (642, 268), (641, 284), (634, 290), (645, 325), (657, 368), (740, 378), (748, 400), (820, 445), (815, 465), (690, 467), (560, 472), (442, 478), (436, 470), (480, 425), (570, 400)]
guard = [(432, 526), (446, 536), (453, 552), (480, 571), (520, 578), (555, 571), (585, 550), (600, 515), (599, 494), (588, 494), (590, 515), (575, 545), (550, 565), (518, 571), (485, 564), (462, 548), (455, 530), (448, 516)]
place([cut("pistol", px(body), 0.004, 0.020, gun, puv, 0.0045), cut("lock", px(lock), 0.016, 0.0235, gun, puv, 0.0012), cut("guard", px(guard), 0.009, 0.013, gun, puv, 0.0008)], 0.775, -0.405, 9, 1.0)

# ---------------------------------------------------------------- the papers, the quill, the ink, the rolled chart

FONT = bpy.data.fonts.load(os.path.normpath(os.path.join(os.path.dirname(os.path.abspath(__file__)), "..", "..", "..", "SailingGame/Assets/_Project/Art/Fonts/Resources/Fonts/MarckScript-Regular.ttf")))
def note(x, y, turn, w, h_, z, lines, size=0.0125, curl=0.02):
    bm = bmesh.new()
    n = 24
    up = lambda u, v: curl * (max(0, u + v - 1.35) ** 2 * 1.6 + max(0, 0.45 - u - v) ** 2 * 1.2)
    grid = [[bm.verts.new(((u / n - .5) * w, (v / n - .5) * h_, up(u / n, v / n))) for u in range(n + 1)] for v in range(n + 1)]
    for a, b in zip(grid, grid[1:]):
        for k in range(n): bm.faces.new((a[k], a[k + 1], b[k + 1], b[k]))
    parts = [add("note", bm, NOTE, True)]
    for i, t in enumerate(lines):
        c = bpy.data.curves.new("t", 'FONT')
        c.body, c.font, c.size = t, FONT, size
        o = bpy.data.objects.new("t", c)
        scene.collection.objects.link(o)
        c.materials.append(INK)
        o.location = (-w / 2 + .016 + random.uniform(0, .002), h_ / 2 - .030 - i * size * 1.35, 0.0006)
        o.rotation_euler.z = math.radians(random.uniform(-.6, .6))
        parts.append(o)
    place(parts, x, y, turn, 1.0, z)
LOG = ["Дня 14. Вітер від сходу, свіжий.", "Йдемо під марселями, курс SW.", "О полудні брали сонце: 17° 42'", "північної широти. Течії нема.", "Помпа суха. Води в бочках", "на дев'ять днів, сухарів досить.", "Надвечір бачили берег ліворуч,", "низький, з трьома пагорбами.", "Проміряли: сорок сажнів, пісок.", "На ніч лягли в дрейф.", "", "Дня 15. Туман до сьомої склянки.", "Чули прибій, але землі не видно.", "Боцман латає фок."]
note(-0.815, 0.385, 16, 0.23, 0.31, 0.0006, LOG)
note(-0.700, 0.420, -7, 0.21, 0.28, 0.0022, ["Капітанові, у власні руки.", "", "Пане капітане, вантаж чекає", "на вас у порту до кінця місяця.", "Ціна та, про яку домовлялися.", "Бережіться рифів на північ", "від острова: на мапах їх нема.", "", "Ваш покірний слуга"])
note(0.800, -0.015, -11, 0.24, 0.30, 0.0006, ["Рахунок за вітрила й канати", "", "Парусина, 12 сувоїв  . . .  96", "Канат пеньковий  . . . . .  41", "Смола, 4 бочки  . . . . . .  18", "Цвяхи мідні  . . . . . . . . .  23", "Дошка дубова  . . . . . . .  60", "", "Разом  . . . . . . . . . . . . 238"])

def quill(x, y, turn, z):
    bm = bmesh.new()
    n, rows = 60, []
    bend = lambda t: 0.020 * (t - .2) ** 2
    for i in range(n + 1):
        t = i / n
        wide = 0.0135 * min(1, (t / .12)) ** .7 * (1 - max(0, (t - .72) / .28) ** 2.2) ** .5 if t < 1 else 0
        a, b = wide * random.uniform(.90, 1) * .62, wide * random.uniform(.88, 1)
        X, Y = 0.075 + t * 0.215, bend(t)
        rows.append([bm.verts.new((X + b * .5, Y + b, .001)), bm.verts.new((X, Y, .0042)), bm.verts.new((X + a * .5, Y - a, .001))])
    for a, b in zip(rows, rows[1:]):
        for k in range(2): bm.faces.new((a[k], b[k], b[k + 1], a[k + 1]))
    vane = add("vane", bm, FEATHER, True)
    shaft = lathe("shaft", [(0.0, .0003), (.012, .0015), (.02, .0021), (.09, .0020), (.28, .0006)], material("shaft", (0.58, 0.47, 0.30), 0.4), 14)
    shaft.location.z = .0036
    place([vane, shaft], x, y, turn, 1.0, z)
quill(0.655, 0.045, -28, 0.006)

up90 = Matrix.Rotation(math.radians(-90), 4, 'Y')
pot = [lathe("pot", [(0, .034), (.006, .036), (.010, .030), (.030, .027), (.036, .029), (.040, .029), (.042, .026), (.041, .0135), (.030, .0125)], PEWTER), lathe("inkpool", [(.0295, .0128), (.0300, .0126)], GLASS, 40)]
for q in pot: q.matrix_world = Matrix.Translation((0.545, 0.462, 0)) @ up90

roll = [lathe("roll", [(-.25, .0205), (.25, .0205), (.25, .0190), (.21, .0185)], CHART), lathe("inner", [(.215, .0150), (.2485, .0150), (.2485, .0138), (.20, .0135)], CHART), lathe("dark", [(.20, .0184), (.201, .0183)], INK),
        lathe("tie", [(.120, .0206), (.1205, .0215), (.1285, .0215), (.129, .0206)], RIBBON)]
place(roll, -0.905, -0.345, 74, 1.0, .021)
roll2 = [lathe("roll2", [(-.25, .016), (.25, .016), (.25, .0148), (.21, .0145)], CHART), lathe("dark2", [(.21, .0144), (.211, .0143)], INK)]
place(roll2, -0.862, -0.420, 61, 1.0, .0165)

# ---------------------------------------------------------------- the light, the camera, the pictures

world = bpy.data.worlds.new("w")
scene.world = world
world.use_nodes = True
# a room: light from the window's side, dark from the other, so that the metal has something to mirror
wn, wl = world.node_tree.nodes, world.node_tree.links
wc, wd, wr = wn.new('ShaderNodeTexCoord'), wn.new('ShaderNodeVectorMath'), wn.new('ShaderNodeValToRGB')
wd.operation = 'DOT_PRODUCT'
wd.inputs[1].default_value = Vector((-0.55, 0.50, 0.67)).normalized()
wl.new(wc.outputs['Generated'], wd.inputs[0]); wl.new(wd.outputs['Value'], wr.inputs[0]); wl.new(wr.outputs[0], wn['Background'].inputs[0])
e = wr.color_ramp.elements
e[0].position, e[0].color, e[1].position, e[1].color = 0.25, (0.16, 0.14, 0.13, 1), 0.97, (1.5, 1.42, 1.30, 1)
e.new(0.70).color = (0.62, 0.58, 0.53, 1)
wn['Background'].inputs[1].default_value = 1.0
def area(x, y, z, side, power, color):   # large and soft: forms, no shadows to argue with the lamp's
    d = bpy.data.lights.new("a", 'AREA')
    d.size, d.energy, d.color = side, power, color
    o = bpy.data.objects.new("a", d)
    scene.collection.objects.link(o)
    o.location = (x, y, z)
    o.rotation_euler = (Vector((0, 0, 0)) - o.location).to_track_quat('-Z', 'Y').to_euler()
area(-1.2, 1.5, 2.2, 2.2, 14, (1.0, 0.95, 0.88))

cam = bpy.data.cameras.new("c")
cam.type, cam.ortho_scale = 'ORTHO', WIDE / HIGH
co = bpy.data.objects.new("c", cam)
scene.collection.objects.link(co)
co.location = (0, 0, 3)
scene.camera = co

r = scene.render
r.engine = 'CYCLES'
r.resolution_x, r.resolution_y, r.resolution_percentage = int(WIDE * SCALE), int(HIGH * SCALE), 100
scene.cycles.samples, scene.cycles.use_denoising, scene.cycles.max_bounces = SAMPLES, True, 4
scene.view_settings.view_transform = 'Standard'
r.film_transparent = True
r.image_settings.file_format, r.image_settings.color_mode = 'PNG', 'RGBA'
r.filepath = os.path.join(OUT, "Table.png")
if '--heights' not in sys.argv: bpy.ops.render.render(write_still=True)      # --heights: only them, the picture is there

# the heights: every surface gives off its own
m = bpy.data.materials.new("height")
m.use_nodes = True
n, l = m.node_tree.nodes, m.node_tree.links
n.clear()
g, s, e, o = n.new('ShaderNodeNewGeometry'), n.new('ShaderNodeSeparateXYZ'), n.new('ShaderNodeEmission'), n.new('ShaderNodeOutputMaterial')
d = n.new('ShaderNodeMath')
d.operation, d.inputs[1].default_value, d.use_clamp = 'DIVIDE', HIGHEST, True
l.new(g.outputs['Position'], s.inputs[0]); l.new(s.outputs['Z'], d.inputs[0]); l.new(d.outputs[0], e.inputs[0]); l.new(e.outputs[0], o.inputs[0])
bpy.context.view_layer.material_override = m
world.node_tree.nodes['Background'].inputs[1].default_value = 0
r.film_transparent = False
scene.view_settings.view_transform = 'Raw'
scene.cycles.samples, scene.cycles.use_denoising, scene.cycles.max_bounces = 16, False, 0
r.image_settings.color_mode, r.image_settings.color_depth = 'BW', '8'
r.resolution_x, r.resolution_y = r.resolution_x // 2, r.resolution_y // 2
r.filepath = os.path.join(OUT, "TableHeight.png")
bpy.ops.render.render(write_still=True)

# the sheet ends at its ragged edge, not at its mesh's: past it there is only wood, which must take the sheet's shadow
top = bpy.data.images.load(os.path.join(OUT, "Table.png")); low = bpy.data.images.load(r.filepath)
low.colorspace_settings.name = 'Non-Color'
w, t = low.size
a = np.empty(top.size[0] * top.size[1] * 4, np.float32); top.pixels.foreach_get(a)
b = np.empty(w * t * 4, np.float32); low.pixels.foreach_get(b)
a = a.reshape(top.size[1], top.size[0], 4)[:t * 2, :w * 2, 3].reshape(t, 2, w, 2).mean((1, 3)); b = b.reshape(t, w, 4)
x, y = np.meshgrid(((np.arange(w) + .5) / w - .5) * w / t, (np.arange(t) + .5) / t - .5)
off = h - np.maximum(abs(x), abs(y))
at = lambda v: np.clip(((v / SPAN + .5) * N).astype(int), 0, N - 1)
flat = b[..., 0] * HIGHEST < lift[at(y), at(x)] + .0026      # the sheet or the wood, no thing on them
kept = np.where((off > -.003) & (a <= .92), 1., 0.) + (off >= .02)
for _ in range(3):      # its smallest teeth would only make the shadow noisy
    for k in (0, 1): kept = (np.roll(kept, 1, k) + 2 * kept + np.roll(kept, -1, k)) / 4
kept = np.clip((np.clip(kept, 0, 1) - .3) / .4, 0, 1)
b[..., :3] *= np.where(flat & (off > -.006) & (off < .02), kept * kept * (3 - 2 * kept), 1.)[..., None]
for k in (0, 1): b = (np.roll(b, 1, k) + 2 * b + np.roll(b, -1, k)) / 4      # no stairs in the shadows
low.pixels.foreach_set(b.ravel()); low.filepath_raw = r.filepath; low.file_format = 'PNG'; low.save()
