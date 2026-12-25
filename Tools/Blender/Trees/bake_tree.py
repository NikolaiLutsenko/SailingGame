"""#333: a game tree out of a Poly Haven one (CC0). The .blend holds the tree as one mesh of ~10^6 faces: exact copies of a
few twigs. Their places are found again (same UVs, then a rigid fit), neighbouring twigs are grouped, and each group becomes
one card — the group's own plane and size, the picture of one of 8 real groups. Two levels: many small cards, few big ones.

blender -b --factory-startup --disable-autoexec <name>.blend --python-exit-code 3 --python bake_tree.py -- <name> <height m> <cards near> <cards mid> <out folder> <crossing card's size, 0-1> <pictures from the leafiest share, 0-1>
Writes <name>.bytes (IslandFlora reads it: FloraMeshes.Scanned), <name>_leaf_raw.png, <name>_normal_raw.png, <name>_bark_raw.png;
then finish.py."""
import bpy, numpy as np, sys, struct, time
name, H, K0, K1, out, cross, leafy = sys.argv[sys.argv.index('--') + 1:][:7]; cross = float(cross); leafy = float(leafy)
H = float(H); K = (int(K0), int(K1)); T0 = time.time(); rng = np.random.default_rng(7)

def get(col, attr, n, w, dt):
    a = np.empty(n * w, dt); col.foreach_get(attr, a); return a.reshape(-1, w) if w > 1 else a
def arrays(me):
    n = len(me.polygons)
    return (get(me.vertices, 'co', len(me.vertices), 3, np.float32), get(me.loops, 'vertex_index', len(me.loops), 1, np.int32),
            get(me.uv_layers[0].data, 'uv', len(me.loops), 2, np.float32), get(me.polygons, 'loop_start', n, 1, np.int32),
            get(me.polygons, 'loop_total', n, 1, np.int32), get(me.polygons, 'material_index', n, 1, np.int32))
big = (bpy.data.objects.get(name + '_LOD0') or bpy.data.objects[name + '_b_LOD0']).data      # the pine: three trees in one file
V, LV, UV, LS, LT, MI = arrays(big)
mats = [m for m in big.materials]; uvs_all = [(u.name, get(u.data, 'uv', len(big.loops), 2, np.float32)) for u in big.uv_layers]
def code(uv): q = np.round(uv * 8192).astype(np.int64); return q[:, 0] * 100003 + q[:, 1]
key = code(UV); taken = np.zeros(len(LV), bool); start, size = [], []
src = [o for o in bpy.data.objects if o.type == 'MESH' and o.name.endswith('_LOD0') and '_leaves_' in o.name]
if not src: src = [o for o in bpy.data.objects if o.type == 'MESH' and '_branch_' in o.name and 'dead' not in o.name and 'LOD' not in o.name]
for o in sorted(src, key=lambda o: -len(o.data.polygons)):      # the big twigs first: the small ones are also parts of them
    k = code(arrays(o.data)[2]); n = len(k)
    c = np.nonzero(key[:len(key) - n + 1] == k[0])[0]
    for j in (n // 7, n // 3, n // 2, n - 1): c = c[key[c + j] == k[j]]
    idx = np.linspace(0, n - 1, min(n, 200)).astype(int)
    for a in c:
        if taken[a] or taken[a + n - 1] or (key[a + idx] != k[idx]).mean() > .02: continue
        taken[a:a + n] = True; start.append(a); size.append(n)
start, size = np.array(start), np.array(size); order = np.argsort(start); start, size = start[order], size[order]
loop_twig = np.full(len(LV), -1); 
for i, (a, n) in enumerate(zip(start, size)): loop_twig[a:a + n] = i
face_twig = loop_twig[LS]
P = V[LV]; cen = np.array([P[a:a + n].mean(0) for a, n in zip(start, size)]); area = size.astype(float)
print('TWIGS', len(start), 'faces in them %.0f%%' % (100 * (face_twig >= 0).mean()))
trunk_mat = [i for i, m in enumerate(mats) if 'leaves' not in m.name and 'branch' not in m.name and 'twig' not in m.name]
if not trunk_mat: trunk_mat = [0]
face_c = P[LS]
wood = (face_twig < 0) & np.isin(MI, trunk_mat); fine = (face_twig < 0) & ~wood
scale = H / (V[:, 2].max() - max(0, V[:, 2].min()))

def kmeans(x, k, it=25):
    c = x[rng.choice(len(x), k, False)]
    for _ in range(it):
        d = ((x[:, None] - c[None]) ** 2).sum(2) if len(x) * k < 6e6 else np.stack([((x - q) ** 2).sum(1) for q in c], 1)
        l = d.argmin(1); c = np.array([x[l == j].mean(0) if (l == j).any() else x[rng.integers(len(x))] for j in range(k)])
    return l, c
def nearest(x, c): return np.concatenate([((b[:, None] - c[None]) ** 2).sum(2).argmin(1) for b in np.array_split(x, max(1, len(x) // 20000))])

loops_of = lambda faces: np.concatenate([np.arange(LS[f], LS[f] + LT[f]) for f in faces]) if len(faces) else np.zeros(0, int)
levels, tiles = [], []                                             # per level: (centre, right, up, normal, half w, half h, tile)
fine_i = np.nonzero(fine)[0]; twig_faces = np.nonzero(face_twig >= 0)[0]
for lv in range(2):
    lab, c = kmeans(cen.astype(np.float32), min(K[lv], len(cen)))
    cards = []
    for g in range(len(c)):
        tw = np.nonzero(lab == g)[0]
        if not len(tw): continue
        x = np.concatenate([P[start[t]:start[t] + size[t]:7] for t in tw]); m = x.mean(0)
        w, e = np.linalg.eigh(np.cov((x - m).T))
        n, up, rt = e[:, 0], e[:, 1], e[:, 2]
        if n[2] < 0: n = -n                                        # the card's face up, its long side to the right
        rt = np.cross(up, n)
        a, b = (x - m) @ rt, (x - m) @ up
        m = m + rt * (a.max() + a.min()) / 2 + up * (b.max() + b.min()) / 2
        cards.append([m, rt, up, n, np.ptp(a) / 2 * 1.02, np.ptp(b) / 2 * 1.02, 0, g, sum(size[t] for t in tw)])
    full = np.array([q[8] / (q[4] * q[5]) for q in cards]); sz = np.array([q[4] * q[5] for q in cards])
    good = np.nonzero((sz > np.quantile(sz, .4)) & (sz < np.quantile(sz, .9)))[0]
    good = good[np.argsort(-full[good])][int(len(good) * max(0, .5 - leafy)):][:max(8, int(len(good) * max(.5, leafy)))]                      # leafy ones, of the common size
    pick = good[np.linspace(0, len(good) - 1, 8).astype(int)]
    gfine = nearest(face_c[fine_i], c) if len(fine_i) else np.zeros(0, int)
    ratio = np.array([cards[p][4] / cards[p][5] for p in pick])
    for q in cards:                                                                     # the picture nearest in proportions, two to choose from
        q[6] = int(np.argsort(np.abs(np.log(ratio / (q[4] / q[5]))))[rng.integers(3)])
    for t, p in enumerate(pick):
        g = cards[p][7]; f = np.concatenate([twig_faces[lab[face_twig[twig_faces]] == g], fine_i[gfine == g]])
        tiles.append((lv * 8 + t, cards[p], f))
    levels.append(cards)
print('CARDS', [len(l) for l in levels], '%.0f s' % (time.time() - T0))

# --- the pictures: every tile's twigs laid flat in a 4 × 4 grid, seen from above
def mesh(faces, pos, nm):
    lp = loops_of(faces); used, inv = np.unique(LV[lp], return_inverse=True); lt = LT[faces]
    me = bpy.data.meshes.new(nm); me.vertices.add(len(used)); me.vertices.foreach_set('co', pos(V[used]).astype(np.float32).ravel())
    me.loops.add(len(lp)); me.loops.foreach_set('vertex_index', inv.astype(np.int32).ravel())
    me.polygons.add(len(faces)); me.polygons.foreach_set('loop_start', np.concatenate([[0], np.cumsum(lt)[:-1]]).astype(np.int32)); me.polygons.foreach_set('loop_total', lt.astype(np.int32))
    for m in mats: me.materials.append(m)
    me.polygons.foreach_set('material_index', MI[faces].astype(np.int32))
    for nm_, uv_ in uvs_all: me.uv_layers.new(name=nm_).data.foreach_set('uv', uv_[lp].ravel())
    me.update(calc_edges=True); return me
def pieces(faces, k):                                             # the k biggest separate pieces of the wood: the decimation cannot drop a twig, only thin it
    lp = loops_of(faces); own = np.repeat(np.arange(len(faces)), LT[faces]); used, vi = np.unique(LV[lp], return_inverse=True)
    lab = np.arange(len(used))
    while True:
        f = np.full(len(faces), len(used)); np.minimum.at(f, own, lab[vi]); new = lab.copy(); np.minimum.at(new, vi, f[own]); new = new[new]
        if (new == lab).all(): break
        lab = new
    f = np.full(len(faces), len(used)); np.minimum.at(f, own, lab[vi]); ids, inv = np.unique(f, return_inverse=True)
    lo = np.full((len(ids), 3), 1e9); hi = -lo; np.minimum.at(lo, inv[own], V[LV[lp]]); np.maximum.at(hi, inv[own], V[LV[lp]])
    big_ = np.argsort(-np.linalg.norm(hi - lo, axis=1))[:k]; print('WOOD pieces', len(ids), 'kept', len(big_)); return faces[np.isin(inv, big_)]
wood_mes = [mesh(pieces(np.nonzero(wood)[0], k), lambda v: v, 'wood') for k in (30, 8)]
trunk_img = None; bark_scale = (1, 1); big_uvs = big.uv_layers
for m in [mats[i] for i in trunk_mat]:
    for l in m.node_tree.links:
        if l.to_node.type == 'BSDF_PRINCIPLED' and l.to_socket.name == 'Base Color':
            n = l.from_node
            while n.type != 'TEX_IMAGE': n = next(i.links[0].from_node for i in n.inputs if i.is_linked)
            if trunk_img and 'trunk' in trunk_img.name: continue      # two barks mixed on one trunk: the trunk's own
            trunk_img = n.image; bark_scale = (1, 1); v = n.inputs['Vector']; mp = None
            while v.is_linked and mp is None:
                q = v.links[0].from_node; mp = q if q.type == 'MAPPING' else None; v = q.inputs[0]
            if mp: bark_scale = tuple(mp.inputs['Scale'].default_value)[:2]
            print('BARK', n.image.name, 'scale', bark_scale, 'uv', [u.name for u in big_uvs])
for o in list(bpy.data.objects): bpy.data.objects.remove(o, do_unlink=True)
sc = bpy.context.scene; PAD = .96
for t, (m, rt, up, n, hw, hh, _, _, _), f in tiles:
    tx, ty = t % 4 + .5, 3 - t // 4 + .5
    B = np.stack([rt / hw * .5 * PAD, up / hh * .5 * PAD, n / max(hw, hh) * .5])
    me = mesh(f, lambda v: (v - m) @ B.T + np.array([tx, ty, 0]), f'tile{t}')
    sc.collection.objects.link(bpy.data.objects.new(f'tile{t}', me))
def sockets(m):                                                   # colour and alpha: a Principled's, or the leaves' group's
    for n in m.node_tree.nodes:
        if n.type in ('BSDF_PRINCIPLED', 'GROUP'):
            c = n.inputs.get('Base Color') or n.inputs.get('Diffuse')
            if c is not None and c.is_linked: return c, n.inputs.get('Alpha')
    raise RuntimeError('no colour in ' + m.name)
def outputs(normal):
    for m in mats:
        nt = m.node_tree; colour, alpha = sockets(m); o = next(n for n in nt.nodes if n.type == 'OUTPUT_MATERIAL' and n.is_active_output)
        em = nt.nodes.new('ShaderNodeEmission')
        if normal:
            g = nt.nodes.new('ShaderNodeNewGeometry'); s = nt.nodes.new('ShaderNodeVectorMath'); s.operation = 'MULTIPLY_ADD'
            sx = nt.nodes.new('ShaderNodeSeparateXYZ'); sg = nt.nodes.new('ShaderNodeMath'); sg.operation = 'SIGN'; sv = nt.nodes.new('ShaderNodeVectorMath'); sv.operation = 'SCALE'
            nt.links.new(g.outputs['Normal'], sx.inputs[0]); nt.links.new(sx.outputs[2], sg.inputs[0]); nt.links.new(g.outputs['Normal'], sv.inputs[0]); nt.links.new(sg.outputs[0], sv.inputs['Scale'])
            nt.links.new(sv.outputs[0], s.inputs[0]); s.inputs[1].default_value = (.5, .5, .5); s.inputs[2].default_value = (.5, .5, .5); nt.links.new(s.outputs[0], em.inputs[0])
        else: nt.links.new(colour.links[0].from_socket, em.inputs[0])
        mx = nt.nodes.new('ShaderNodeMixShader'); tr = nt.nodes.new('ShaderNodeBsdfTransparent'); mx.inputs[0].default_value = 1
        if alpha is not None and alpha.is_linked: nt.links.new(alpha.links[0].from_socket, mx.inputs[0])
        nt.links.new(tr.outputs[0], mx.inputs[1]); nt.links.new(em.outputs[0], mx.inputs[2]); nt.links.new(mx.outputs[0], o.inputs['Surface'])
cam = bpy.data.cameras.new('c'); cam.type = 'ORTHO'; cam.ortho_scale = 4; cam.clip_end = 100; co = bpy.data.objects.new('c', cam); co.location = (2, 2, 20); sc.collection.objects.link(co); sc.camera = co
sc.render.engine = 'CYCLES'; sc.cycles.samples = 24; sc.cycles.use_denoising = False; sc.cycles.transparent_max_bounces = 32; sc.cycles.device = 'CPU'
sc.render.film_transparent = True; sc.render.resolution_x = sc.render.resolution_y = 1024; sc.render.resolution_percentage = 100
sc.view_settings.look = 'None'; sc.view_settings.exposure = 0; sc.view_settings.gamma = 1
sc.render.image_settings.file_format = 'PNG'; sc.render.image_settings.color_mode = 'RGBA'
for nm in ('leaf', 'normal'):
    outputs(nm == 'normal'); sc.view_settings.view_transform = 'Raw' if nm == 'normal' else 'Standard'
    sc.render.filepath = f'{out}/{name}_{nm}_raw.png'; bpy.ops.render.render(write_still=True); print('PICTURE', nm, '%.0f s' % (time.time() - T0))
if trunk_img:
    im = trunk_img.copy(); im.scale(512, 512); im.filepath_raw = f'{out}/{name}_bark_raw.png'; im.file_format = 'PNG'; im.save()

# --- the meshes: 0 bark, 1 leaves; Unity's axes (x, z, y), metres
lods = []
for lv, tris in enumerate((700, 220)):
    o = bpy.data.objects.new('w', wood_mes[lv].copy()); sc.collection.objects.link(o); bpy.context.view_layer.objects.active = o
    n = sum(len(p.vertices) - 2 for p in o.data.polygons); d = o.modifiers.new('d', 'DECIMATE'); d.ratio = min(1, tris / n); d.use_collapse_triangulate = True
    me = o.evaluated_get(bpy.context.evaluated_depsgraph_get()).to_mesh(); me.calc_loop_triangles()
    v, lv_, uv = arrays(me)[:3]; nr = get(me.vertex_normals, 'vector', len(me.vertices), 3, np.float32); tri = get(me.loop_triangles, 'loops', len(me.loop_triangles), 3, np.int32)
    wp, wn, wu, wt = v[lv_], nr[lv_], uv * np.array(bark_scale), tri
    cp, cu, cq = [], [], []; cn = []
    ctr = np.average(cen, 0, area)
    for m, rt, up, n, hw, hh, t, _, _ in levels[lv]:
        t += lv * 8; u0, v0 = t % 4 / 4, (3 - t // 4) / 4; e = .25 * (1 - PAD) / 2; flip = rng.random() < .5
        for q in range(2):                                          # crossed by another card: a tuft, not a sheet seen edge-on, from every side
            r_, u_ = (rt, up) if q == 0 else (rt, n)
            h_ = hh if q == 0 else hh * cross
            for x, y in ((-1, -1), (1, -1), (1, 1), (-1, 1)):
                p = m + r_ * hw * x + u_ * h_ * y; cp.append(p)
                cu.append((u0 + e + (.25 - 2 * e) * ((-x if flip else x) + 1) / 2, v0 + e + (.25 - 2 * e) * (y + 1) / 2))
                # mostly the sky's side and the tuft's own: by the crown's side alone half a tree went dark
                a = p - ctr; a = a / np.linalg.norm(a); b = p - m; b = b / np.linalg.norm(b); k = a * .3 + b * .45 + np.array([0, 0, .6]); cn.append(k / np.linalg.norm(k))
            i = len(cp) - 4; cq += [(i, i + 1, i + 2), (i, i + 2, i + 3)]
    cp, cn, cu, cq = map(np.array, (cp, cn, cu, cq))
    lo, hi = cp.min(0), cp.max(0); r = np.maximum((hi - lo) / 2, .1); dp = np.clip(np.linalg.norm((cp - (lo + hi) / 2) / r, axis=1), 0, 1); hgt = np.clip((cp[:, 2] - lo[2]) / (hi - lo)[2], 0, 1)
    cs = (.4 + .6 * dp * dp * (3 - 2 * dp)) * (.72 + .28 * hgt)                       # as FloraMeshes.Shade
    ws = np.where(wp[:, 2] < lo[2], .5 + .2 * np.clip(wp[:, 2] / max(.1, lo[2]), 0, 1), .45)
    pos = np.concatenate([wp, cp]) * scale; nor = np.concatenate([wn, cn]); uvs = np.concatenate([wu, cu]); sh = np.concatenate([ws, cs])
    lods.append((pos[:, [0, 2, 1]], nor[:, [0, 2, 1]], uvs, sh, wt[:, ::-1], (cq + len(wp))[:, ::-1])); print('LOD', lv, 'verts', len(pos), 'wood', len(wt), 'leaf tris', len(cq))
with open(f'{out}/{name}.bytes', 'wb') as f:
    f.write(struct.pack('<4si', b'TREE', len(lods)))
    for p, n, u, s, w, l in lods:
        f.write(struct.pack('<iii', len(p), w.size, l.size)); f.write(np.concatenate([p, n, u, s[:, None]], 1).astype('<f4').tobytes()); f.write(w.astype('<i4').tobytes()); f.write(l.astype('<i4').tobytes())
print('DONE %.0f s' % (time.time() - T0))
