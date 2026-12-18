"""Check pictures of a rigged crew figure at the wheel (issue #226): takes the Mixamo FBX, puts the baked textures back
on it, stands it at a mock-up of the double wheel with the hands on the rim, renders.

blender -b --factory-startup -P pose_helmsman.py -- <rigged.fbx> <texture_prefix> <out_dir> [<wheel turn, degrees> [<right hand> <left hand>, degrees on the rim]]

<texture_prefix>_basecolor.png / _normal.png / _roughness.png come from bake_sailor.py. Mixamo reads the OBJ's metres
as centimetres, so the armature arrives at scale 0.01: it is set back to 1 here (in Unity: scale factor 100).
The wheel is build_ship.py's: radius 0.8 m, axle 1.35 m above the deck, wheels 0.42 m either side, 10 handles.
The figure faces -Y (the bow); "Left" bones are on +X."""
import bpy, sys, os, math
from mathutils import Vector, Matrix
sys.path.insert(0, os.path.dirname(os.path.abspath(__file__)))
from crew_lib import weld, mitten

argv = sys.argv[sys.argv.index("--") + 1:]
FBX, TEX, OUT = argv[0], argv[1], argv[2]
TURN = math.radians(float(argv[3])) if len(argv) > 3 else 0.0
os.makedirs(OUT, exist_ok=True)
for o in list(bpy.data.objects): bpy.data.objects.remove(o)
sc = bpy.context.scene

WOOD = (0.33, 0.20, 0.10); DECK = (0.62, 0.50, 0.34); IRON = (0.08, 0.08, 0.09)
R, HZ, HS, NS = 0.8, 1.35, 0.42, 10


def plain(name, rgb, rough=0.8):
    m = bpy.data.materials.new(name)
    try: m.use_nodes = True
    except Exception: pass
    b = m.node_tree.nodes["Principled BSDF"]; b.inputs["Base Color"].default_value = (*[v ** 2.2 for v in rgb], 1)
    b.inputs["Roughness"].default_value = rough
    return m


def prim(op, mat, **kw):
    op(**kw); ob = bpy.context.active_object; ob.data.materials.append(mat)
    for p in ob.data.polygons: p.use_smooth = op is not bpy.ops.mesh.primitive_cube_add
    return ob


def wheel_mockup(turn):
    wood, iron = plain("MockWood", WOOD), plain("MockIron", IRON, 0.5)
    for sy in (-1, 1):
        ob = prim(bpy.ops.mesh.primitive_cube_add, wood, size=1, location=(0, sy * (HS + 0.16), (HZ + 0.1) / 2)); ob.scale = (0.22, 0.14, HZ + 0.1)
        ob = prim(bpy.ops.mesh.primitive_cube_add, wood, size=1, location=(0, sy * (HS + 0.16), 0.08)); ob.scale = (0.6, 0.3, 0.16)
        prim(bpy.ops.mesh.primitive_torus_add, wood, major_radius=R, minor_radius=0.05, major_segments=40, minor_segments=8,
             location=(0, sy * HS, HZ), rotation=(math.pi / 2, 0, 0))
        prim(bpy.ops.mesh.primitive_cylinder_add, wood, radius=0.13, depth=0.16, location=(0, sy * HS, HZ), rotation=(math.pi / 2, 0, 0))
        for k in range(NS):
            a = turn + 2 * math.pi * (k + 0.5) / NS; r0, r1 = 0.12, R + 0.24
            prim(bpy.ops.mesh.primitive_cylinder_add, wood, radius=0.027, depth=r1 - r0, vertices=8,
                 location=(math.cos(a) * (r0 + r1) / 2, sy * HS, HZ + math.sin(a) * (r0 + r1) / 2), rotation=(0, math.pi / 2 - a, 0))
    prim(bpy.ops.mesh.primitive_cylinder_add, wood, radius=0.2, depth=2 * HS - 0.2, location=(0, 0, HZ), rotation=(math.pi / 2, 0, 0))
    prim(bpy.ops.mesh.primitive_cylinder_add, iron, radius=0.035, depth=2 * HS + 0.5, location=(0, 0, HZ), rotation=(math.pi / 2, 0, 0))


def ik(a, t, l1, l2, pole):
    """Two bones from a to t: the middle joint and the end the chain really reaches."""
    d = t - a; L = min(d.length, (l1 + l2) * 0.999); n = d.normalized()
    cs = max(-1.0, min(1.0, (l1 * l1 + L * L - l2 * l2) / (2 * l1 * L)))
    p = pole - pole.project(n); p.normalize()
    return a + n * (l1 * cs) + p * (l1 * math.sqrt(1 - cs * cs)), a + n * L


# ---------------------------------------------------------------- the figure
bpy.ops.import_scene.fbx(filepath=FBX)
arm = next(o for o in bpy.data.objects if o.type == "ARMATURE"); body = next(o for o in bpy.data.objects if o.type == "MESH")
arm.animation_data_clear(); arm.scale = (1, 1, 1)
STAND_BACK = 0.47                                        # from the wheel's plane to the middle of his body: arms half bent, cuffs clear of the chest
SPOT = Vector((0.80, HS + STAND_BACK, 0)); arm.location = SPOT      # on the +X side, abaft the after wheel
m = bpy.data.materials.new("Crew"); m.use_nodes = True; nt = m.node_tree; b = nt.nodes["Principled BSDF"]
def tex(kind, cs):
    n = nt.nodes.new("ShaderNodeTexImage"); n.image = bpy.data.images.load(f"{TEX}_{kind}.png"); n.image.colorspace_settings.name = cs
    return n
nt.links.new(tex("basecolor", "sRGB").outputs[0], b.inputs["Base Color"])
nt.links.new(tex("roughness", "Non-Color").outputs[0], b.inputs["Roughness"])
nm = nt.nodes.new("ShaderNodeNormalMap"); nt.links.new(tex("normal", "Non-Color").outputs[0], nm.inputs["Color"]); nt.links.new(nm.outputs[0], b.inputs["Normal"])
body.data.materials.clear(); body.data.materials.append(m)
weld(body)
for p in body.data.polygons: p.use_smooth = True

FINGER = mitten(body, arm)
bpy.context.view_layer.update()

A = arm.matrix_world.copy(); Ainv = A.inverted(); PB = arm.pose.bones
bone = lambda n: PB["mixamorig:" + n]
world = lambda pb: A @ pb.matrix
def set_world(pb, M): pb.matrix = Ainv @ M; bpy.context.view_layer.update()


def aim_bone(pb, new_dir):
    """Turns the bone the shortest way so that it points along new_dir (its head stays on the parent)."""
    M = world(pb); Rm = M.to_3x3().normalized(); q = Rm.col[1].rotation_difference(new_dir)
    M2 = (q.to_matrix() @ Rm).to_4x4(); M2.translation = M.translation; set_world(pb, M2)


def turn_about(pb, axis, ang):
    M = world(pb); h = M.translation.copy()
    set_world(pb, Matrix.Translation(h) @ Matrix.Rotation(ang, 4, axis) @ Matrix.Translation(-h) @ M)


GRIP_ALONG, GRIP_OFF = 0.075, 0.05         # where the rim lies in the fist: from the wrist along the hand, and off the palm (half the rim)
PALM_REST = Vector((0, -1, 0))             # this mesh's T-pose has the palms facing forward


def grip(side, G, h):
    """Hand of `side` ("Left" / "Right") closes on the handle at G whose axis is h."""
    up, fore, hand = bone(side + "Arm"), bone(side + "ForeArm"), bone(side + "Hand")
    n_loc = (world(hand).to_3x3().normalized().inverted() @ PALM_REST)
    S = world(up).translation.copy(); l1 = (world(fore).translation - S).length; l2 = (world(hand).translation - world(fore).translation).length
    d = (G - S).normalized() * 0.5 + Vector((0, -1, 0)) * 0.5; d -= d.project(h); d.normalize()   # the hand: forward, square to the handle
    N = h.cross(d).normalized()
    if N.x * (1 if side == "Right" else -1) < 0: N = -N       # palms face each other across the rim: right hand inside it, left hand outside
    W = G - d * GRIP_ALONG - N * GRIP_OFF
    s = 1 if side == "Left" else -1
    E, Wr = ik(S, W, l1, l2, Vector((s * 0.9, 0.25, -1.0)))                                       # elbows down and out, never into the body
    aim_bone(up, E - S); aim_bone(fore, Wr - E)
    y_l = Vector((0, 1, 0)); n_l = (n_loc - n_loc.project(y_l)).normalized()
    F_loc = Matrix((y_l, n_l, y_l.cross(n_l))).transposed(); F_new = Matrix((d, N, d.cross(N))).transposed()
    Rh = F_new @ F_loc.inverted()
    # the forearm takes most of the hand's twist, or the wrist wrings like a rag
    tw = (world(fore).to_3x3().normalized().inverted() @ Rh).to_quaternion()
    ang = 2 * math.atan2(tw.y, tw.w); ang = (ang + math.pi) % (2 * math.pi) - math.pi
    Mf = world(fore); set_world(fore, Mf @ Matrix.Rotation(ang * 0.75, 4, "Y"))
    M = Rh.to_4x4(); M.translation = world(hand).translation; set_world(hand, M)
    K = d.cross(N).normalized()                                                                   # fingers curl about the handle's axis
    for i, a in ((1, 38), (2, 48), (3, 32)):                                                      # the mitten: an open C round the thick rim
        pb = PB.get(f"mixamorig:{side}Hand{FINGER}{i}")
        if pb: turn_about(pb, K, math.radians(a))
    for i, a in ((1, 20), (2, 30)):
        pb = PB.get(f"mixamorig:{side}HandThumb{i}")
        if pb: turn_about(pb, K, math.radians(a))
    print(f"[helm] {side}: arm {l1:.3f} + {l2:.3f} m, reach asked {(W - S).length:.3f} m")


def rim(deg):
    """Point of the after wheel's rim at this angle from his side's horizontal, and the rim's direction there."""
    a = math.radians(deg)
    return Vector((math.cos(a) * R, HS, HZ + math.sin(a) * R)), Vector((-math.sin(a), 0, math.cos(a)))


# He holds the RIM in front of his chest, one hand above the other, like a rail: the handles of a wheel this big pass
# at the height of his eyes and of his knees, 0.57 m apart, so a grip on them puts a fist in front of his face.
# Spokes are at TURN + 18 + 36 k degrees: a hand keeps 6 degrees clear of them.
RIGHT_AT, LEFT_AT = (float(argv[4]), float(argv[5])) if len(argv) > 5 else (6.0, -8.0)
turn_about(bone("Spine"), Vector((1, 0, 0)), math.radians(3)); turn_about(bone("Spine1"), Vector((1, 0, 0)), math.radians(3))   # leans to the wheel
grip("Right", *rim(RIGHT_AT)); grip("Left", *rim(LEFT_AT))
turn_about(bone("Head"), Vector((0, 0, 1)), math.radians(-10))

# ---------------------------------------------------------------- scene and pictures
wheel_mockup(TURN)
prim(bpy.ops.mesh.primitive_plane_add, plain("MockDeck", DECK), size=400, location=(0, 0, 0))
sc.render.engine = "BLENDER_EEVEE"
try: sc.eevee.taa_render_samples = 48
except Exception: pass
try: sc.view_settings.view_transform = "Standard"
except Exception: pass
w = bpy.data.worlds.new("W"); sc.world = w
try: w.use_nodes = True
except Exception: pass
w.node_tree.nodes["Background"].inputs["Color"].default_value = (0.55, 0.68, 0.85, 1)
w.node_tree.nodes["Background"].inputs["Strength"].default_value = 0.9
sun = bpy.data.objects.new("Sun", bpy.data.lights.new("Sun", "SUN")); sun.data.energy = 3.5; sc.collection.objects.link(sun)
cam = bpy.data.objects.new("Cam", bpy.data.cameras.new("Cam")); sc.collection.objects.link(cam); sc.camera = cam; cam.data.clip_start = 0.05
views = {
    "1_from_bow": ((3.4, -2.8, 1.9), (0.6, 0.5, 1.15), 45, (1500, 1100)),
    "2_from_aft": ((3.2, 3.6, 2.1), (0.5, 0.4, 1.15), 45, (1500, 1100)),
    "3_side": ((5.2, 0.6, 1.4), (0.6, 0.55, 1.1), 50, (1500, 1100)),
    "4_hands": ((2.1, -0.9, 1.75), (0.85, 0.45, 1.35), 60, (1500, 1100)),
    "5_game_distance": ((7, 24, 13), (0.3, 0, 1.0), 35, (1500, 1000)),
}
for n, (loc, tgt, lens, size) in views.items():
    loc, tgt = Vector(loc), Vector(tgt)
    cam.location = loc; cam.data.lens = lens; cam.rotation_euler = (tgt - loc).to_track_quat("-Z", "Y").to_euler()
    fw = (tgt - loc).normalized(); right = fw.cross(Vector((0, 0, 1))).normalized()
    sun.rotation_euler = (fw * 0.6 + right * 0.45 + Vector((0, 0, -0.75))).to_track_quat("-Z", "Y").to_euler()
    sc.render.resolution_x, sc.render.resolution_y = size
    sc.render.filepath = os.path.join(OUT, n + ".png"); bpy.ops.render.render(write_still=True)
    print(f"[render] {n}")
bpy.ops.wm.save_as_mainfile(filepath=os.path.join(OUT, "helmsman.blend"))
