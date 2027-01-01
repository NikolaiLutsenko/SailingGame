"""The moves of a live actor for the crew (MECHANICS.md M3.20): clips of Fab packs -> one small file the game reads (Ship/CrewMoves).

blender -b --factory-startup -P bake_moves.py -- <figure.fbx: any figure of HumanBuilder> <clips folder> <out: Assets/.../Resources/Crew/Moves.bytes> [move ...]

The clips: "Villagers" by Kalungis_Arcana on Fab (free), exported to glb, not in git: NapoleonGame/Saved/Fab/villagers/x.
Turned over from skeleton to skeleton by directions, as Art/Folk/act.py of NapoleonGame does: every bone goes from its rest as the
actor's does, and where the two rests differ (legs, arms, hands) the difference is taken out first. So a move is written as the
turn of each bone from the figure's rest, in the figure's own space, and fits every figure of the same rest whatever his build.

The file (little endian): "CREWMOV1", int32 moves, int32 joints; of every move: string name (length byte + ascii), float32 frames a
second, int32 frames, byte loops, float32 pace (metres a second for a man whose legs are 1 m from hip to ankle; 0: he stays),
then frame by frame: 3 float32 of the hips (x right, y up, z ahead, from the rest, in lengths of his legs), and int16 x y z w of every joint."""
import bpy, sys, math, struct, os
from mathutils import Matrix, Vector, Quaternion

FIG, SRC, OUT, *ONLY = sys.argv[sys.argv.index('--') + 1:]
#  name: clip, frames a second kept, loops, walks[, from, to: s of the clip]
MOVES = {
    'idle': ('A_Idle', 15, 1, 0), 'break1': ('A_Idle_Break_01', 15, 0, 0), 'break2': ('A_Idle_Break_02', 15, 0, 0), 'break3': ('A_Idle_Break_03', 15, 0, 0),
    'break4': ('A_Idle_Break_04', 15, 0, 0), 'break5': ('A_Idle_Break_05', 15, 0, 0), 'walk': ('A_WalkFwd_Loop_L', 30, 1, 1),
    'idle2': ('A_Smith_Hammer_Idle', 15, 1, 0), 'bandage': ('A_Heal_Bandage', 15, 0, 0),      # from foot to foot; ties something round his hand
    'talk': ('A_Merch_Haggle_Gesture', 15, 0, 0), 'show': ('A_Merch_Show_Item', 15, 0, 0),
    # at work the game leads them by the tool (CrewTarget.work): haul - from upright to bent over a rope drawn down; heave - thrown forward, then
    # back against the rope, and forward again; ram - drawn back, then the whole body behind the staff; feed - reaches ahead with both hands
    'haul': ('A_Smith_Bellows_Loop', 20, 0, 0, 1.2, 2.1), 'heave': ('A_Fish_Reel', 20, 1, 0, 6.4, 8.4),
    'ram': ('A_Wood_Saw', 20, 0, 0, 13.2, 14.1), 'push': ('A_Maid_Sweep', 20, 0, 0, 3.2, 4.8),                                # a staff in both hands: upright, then the whole body after it, the feet where they are
    'feed': ('A_Live_Feed_Animal', 20, 0, 0, 1.8, 2.8),
}
JOINTS = ['pelvis', 'spine_01', 'spine_02', 'spine_03', 'neck_01', 'head'] + [n + s for s in ('_l', '_r') for n in ('clavicle', 'upperarm', 'lowerarm', 'hand', 'thigh', 'calf', 'foot', 'ball')]
FROM = {'spine_02': 'spine_03', 'spine_03': 'spine_05'}                    # the actor has five bones of the spine
LIMBS = {'upperarm': 'lowerarm', 'lowerarm': 'hand', 'thigh': 'calf', 'calf': 'foot'}

bpy.ops.wm.read_factory_settings(use_empty=True); S = bpy.context.scene
def load(path):
    have = set(S.objects)
    (bpy.ops.import_scene.fbx if path.endswith('.fbx') else bpy.ops.import_scene.gltf)(filepath=path)
    new = [o for o in S.objects if o not in have]
    for o in [o for o in new if o.type == 'MESH']: bpy.data.objects.remove(o, do_unlink=True)
    new = [o for o in S.objects if o not in have]
    return next(o for o in new if o.type == 'ARMATURE'), new
me, _ = load(FIG); me.animation_data_clear()
turn3 = lambda m: m.to_3x3().normalized()
at = lambda o, n: o.matrix_world @ o.data.bones[n].head_local
def frame(d, u): d = d.normalized(); u = (u - d * u.dot(d)).normalized(); return Matrix((d, u, d.cross(u))).transposed()
def palm(o, s): w, i, p = at(o, 'hand' + s), at(o, 'index_01' + s), at(o, 'pinky_01' + s); return (i + p) / 2 - w, i - p
def fix(o, n, h):
    """What turns our rest of the bone into the actor's."""
    k, s = (n[:-2], n[-2:]) if n[-2:] in ('_l', '_r') else (n, '')
    if k == 'hand': return frame(*palm(o, s)) @ frame(*palm(me, s)).transposed()
    if k not in LIMBS: return Matrix.Identity(3)
    a, b = at(me, LIMBS[k] + s) - at(me, n), at(o, LIMBS[k] + s) - at(o, h)
    return a.normalized().rotation_difference(b.normalized()).to_matrix()
legs = lambda o: (at(o, 'thigh_l') - at(o, 'calf_l')).length + (at(o, 'calf_l') - at(o, 'foot_l')).length
MINE = legs(me)
unity = lambda v: (-v.x, v.z, -v.y)                                        # he looks along -Y with his left at +X; there: x to his right, y up, z ahead
def quat(q): return (q.x, -q.z, q.y, q.w)                                  # the same change of axes, its hand changed

def bake(name):
    clip, rate, loops, walks, *cut = MOVES[name]; S.render.fps = 30; S.render.fps_base = 1
    o, new = load(os.path.join(SRC, clip + '.glb')); fps = S.render.fps; f0, f1 = (int(round(x)) for x in o.animation_data.action.frame_range)
    if cut: f1 = f0 + int(round(cut[1] * fps)); f0 += int(round(cut[0] * fps))
    n = f1 - f0
    ow = o.matrix_world; rest = {j: turn3(ow @ o.data.bones[FROM.get(j, j)].matrix_local) for j in JOINTS}; F = {j: fix(o, j, FROM.get(j, j)) for j in JOINTS}
    size = 1 / legs(o); P0 = at(o, 'pelvis')
    def raw(k): S.frame_set(f0 + k); return {j: (turn3(ow @ o.pose.bones[FROM.get(j, j)].matrix) @ rest[j].transposed()).to_quaternion() for j in JOINTS}, (ow @ o.pose.bones['pelvis'].head) - P0
    A, B = raw(0), raw(n); gap = B[1] - A[1]; pace = math.hypot(gap.x, gap.y) * size / (n / fps) if walks else 0.; count = max(1, round(n / fps * rate)); frames = []
    for i in range(count + (0 if loops else 1)):
        x = i * n / count; k = int(x); S.frame_set(f0 + k, subframe=x - k)
        R = {j: (turn3(ow @ o.pose.bones[FROM.get(j, j)].matrix) @ rest[j].transposed()).to_quaternion() for j in JOINTS}; p = (ow @ o.pose.bones['pelvis'].head) - P0; w = x / n
        if loops:                                                          # what its end lacks of its beginning is spread over the whole of it
            p = p - gap * w
            for j in JOINTS: d = A[0][j] @ B[0][j].inverted(); d = d if d.w >= 0 else -d; u = w - .5; R[j] = Quaternion().slerp(d if u > 0 else d.inverted(), abs(u)) @ R[j]
        M = {j: R[j].to_matrix() @ F[j] for j in JOINTS}; p = Vector((p.x - A[1].x, p.y - A[1].y, p.z)) * size
        # the soles on the deck whatever his legs are: from the hips down the thigh, the shin and the foot
        hip = at(me, 'pelvis') + p * MINE; low = 9.
        for s in ('_l', '_r'):
            q = hip + M['pelvis'] @ (at(me, 'thigh' + s) - at(me, 'pelvis'))
            for a, b in (('thigh', 'calf'), ('calf', 'foot'), ('foot', 'ball')): q = q + M[a + s] @ (at(me, b + s) - at(me, a + s)); low = min(low, q.z - at(me, b + s).z) if b in ('foot', 'ball') else low
        p.z -= low / MINE; frames.append((unity(p), [quat(M[j].to_quaternion()) for j in JOINTS]))
    b = struct.pack('<B', len(name)) + name.encode() + struct.pack('<fiBf', rate if not loops else count / (n / fps), len(frames), loops, pace); last = [None] * len(JOINTS)
    for p, Q in frames:
        b += struct.pack('<3f', *p)
        for i, q in enumerate(Q):
            if last[i] and sum(a * c for a, c in zip(last[i], q)) < 0: q = tuple(-a for a in q)      # the short way from frame to frame
            last[i] = q; b += struct.pack('<4h', *(int(round(max(-1, min(1, a)) * 32767)) for a in q))
    for x in new: bpy.data.objects.remove(x, do_unlink=True)
    print(f'[moves] {name}: {clip}, {n / fps:.1f} s, {len(frames)} frames, pace {pace:.2f} legs a second ({pace * MINE:.2f} m/s), {len(b) // 1024} KB', flush=True); return b

names = ONLY or list(MOVES); data = [bake(x) for x in names]
with open(OUT, 'wb') as f: f.write(b'CREWMOV1' + struct.pack('<ii', len(data), len(JOINTS)) + b''.join(data))
print('[moves] wrote', OUT, os.path.getsize(OUT) // 1024, 'KB')
