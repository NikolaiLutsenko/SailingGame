"""Fine stern for build_ship.py: run (exec) inside its stern section when hull_details.stern.fine is set
(MECHANICS.md -> M13.8). It replaces the plain stern decoration (window bands, blob carving, plain quarter gallery
windows, the lantern) with what the plans' stern views show:

- sash windows: recessed glass, frames with depth, sash bars (panes nc x nr), fluted pilasters or turned colonnettes
  between the lights, cornice and sill mouldings built from stacked profiles;
- the name frieze (field, carved scrolls, a plaque with the name in relief letters), the counter with plank seams;
- the carved upper counter (a field under an arch, figures, cipher, wreathed lights) - its programme picked by
  fine.carving ("ajax1765", "bhr1779", "bhr1779_rich");
- an open taffrail (cap rail on stanchions or turned balusters), ensign staff, lanterns (cage, panes, crown);
- quarter galleries: sash lights with a pilaster, mouldings, a scaled roof, a carved drop with acanthus leaves and a
  pendant, a carved bracket;
- rudder chains, gudgeon straps on the stern post.

Carving is built as relief: curves swept with a half-round section that tapers (scrolls, leaves, limbs), ellipsoids
flattened toward the surface (bodies, heads), Blender text for the letters. All of it goes into HullDetails, so it
gets the usual _LOD1/_LOD2 copies. Runs in build_ship.py's globals: tr_fn, hbw, ztop_t, spt, slab, loft_sheet, q_fn_for,
dmerge, dbox, tube_path, DM, db, duv ... (see the stern section there)."""

SF = sg["fine"]
_tri0 = len(db.faces)                        # faces from here on are marked "nobevel" at the end
_MARK = [sum(len(f.verts) - 2 for f in db.faces)]
TRI_LOG = []
# fine.lod {part label: 1 = left out of the LOD1 and LOD2 copies, 2 = left out of LOD2} -> face attribute "lod_drop"
# (build_ship.py deletes those faces from the LOD copies before decimating them)
LODT = SF.get("lod", {})
_FI = [len(db.faces)]
LOD_RANGES = []


def _mark(label):
    """Triangles added since the last mark (printed at the end: the budget per part)."""
    t = sum(len(f.verts) - 2 for f in db.faces)
    for i_, e_ in enumerate(TRI_LOG):                 # a part marked again (both quarter galleries): one sum
        if e_.rsplit(" ", 1)[0] == label:
            TRI_LOG[i_] = f"{label} {int(e_.rsplit(' ', 1)[1]) + t - _MARK[0]}"; break
    else:
        TRI_LOG.append(f"{label} {t - _MARK[0]}")
    _MARK[0] = t
    f_ = len(db.faces)
    lv_ = LODT.get(label, LODT.get(label.split(":")[0]))          # "carving:arms" -> the level of "carving"
    if lv_: LOD_RANGES.append((_FI[0], f_, lv_))
    _FI[0] = f_
GLASS = SF.get("glass", "SternGlass")
FRM = SF.get("frame_material", TRIM)          # window frames, mouldings
BAR = SF.get("bar_material", "HullBlack")     # sash bars
CARV = SF.get("carving_material", "Gilt")


SLAB_DZ = SF.get("slab_dz", 0.12)


def slab(fn, OUT, us, z0, z1, off, thick, mat, dz=None):
    """build_ship's slab, subdivided in height: the transom and the galleries curve in z (the counter's rake), and a
    tall flat slab would sink into them between its top and bottom edges. fine.slab_dz: rows every dz m (0.12)."""
    nz = max(2, int(math.ceil((z1 - z0) / (dz or SLAB_DZ))) + 1)
    zs = urange(z0, z1, nz)
    loft_sheet([[spt(fn, OUT, u, z, off) for z in zs] + [spt(fn, OUT, u, z, off + thick) for z in zs[::-1]] for u in us], mat)


# ------------------------------------------------------------------ surface helpers
def nrm_at(fn, OUT, u, z):
    e = 1e-3
    n = (fn(u + e, z) - fn(u - e, z)).cross(fn(u, z + e) - fn(u, z - e)).normalized()
    return n if n.dot(OUT) >= 0 else -n


def tu(x, z):
    """Transom: plan x (m from the centre line) -> the surface parameter u."""
    return x / hbw(z)


def on_surf(fn, OUT, uz, off=0.0):
    """Points of a curve given as (u, z) on a surface, set off along its normal; side and normal vectors."""
    pts = [fn(u, z) for u, z in uz]
    P, S, N = [], [], []
    for i, (u, z) in enumerate(uz):
        n = nrm_at(fn, OUT, u, z)
        t = pts[min(i + 1, len(pts) - 1)] - pts[max(i - 1, 0)]
        t = t.normalized() if t.length > 1e-7 else Vector((1, 0, 0))
        s = n.cross(t)
        s = s.normalized() if s.length > 1e-7 else Vector((0, 0, 1))
        P.append(pts[i] + n * off); S.append(s); N.append(n)
    return P, S, N


def sweep_prof(P, S, N, prof, mat, scale=None, caps=True):
    """Sweep a closed 2D profile [(side, normal)...] along P; scale[i] = (ks, kn) per point."""
    tmp = bmesh.new(); tmp.loops.layers.uv.new()
    R = []
    for i, p in enumerate(P):
        ks, kn = scale[i] if scale else (1.0, 1.0)
        R.append([tmp.verts.new(p + S[i] * (a * ks) + N[i] * (b * kn)) for a, b in prof])
    L = len(prof)
    for i in range(len(R) - 1):
        for j in range(L):
            j2 = (j + 1) % L
            tmp.faces.new([R[i][j], R[i][j2], R[i + 1][j2], R[i + 1][j]])
    if caps:
        for ring in (R[0], R[-1]):
            try: tmp.faces.new(ring)
            except ValueError: pass
    dmerge(tmp, mat, recalc=True)


def half_round(segs=5, base=-0.35):
    """Half-ellipse section, flat back sunk a little into the surface (no gap on curved ground)."""
    pr = [(math.cos(math.pi * k / segs), math.sin(math.pi * k / segs)) for k in range(segs + 1)]
    return pr + [(-1.0, base), (1.0, base)]


HR5, HR3 = half_round(5), half_round(3)
# fine.res < 1 (Bon Homme Richard: 0.6): fewer points along curves and round sections (a triangle budget); 1 = as before
RES = SF.get("res", 1.0)
def NR(n): return n if RES >= 1 else max(3, int(round(n * RES)))
HR_DEF = HR5 if RES >= 1 else HR3
CIRC8 = [(math.cos(2 * math.pi * k / 8), math.sin(2 * math.pi * k / 8)) for k in range(8)]
CIRC6 = [(math.cos(2 * math.pi * k / 6), math.sin(2 * math.pi * k / 6)) for k in range(6)]


def _per(v, t):
    return v(t) if callable(v) else v


def relief(fn, OUT, uz, w, h, mat, off=0.0, prof=None):
    """Carved strip: half-round section, width w and height h (numbers or functions of t 0..1) along a curve."""
    if len(uz) < 2: return
    P, S, N = on_surf(fn, OUT, uz, off)
    n = len(uz)
    sc = [(max(1e-3, _per(w, i / (n - 1)) / 2), max(1e-3, _per(h, i / (n - 1)))) for i in range(n)]
    sweep_prof(P, S, N, prof or HR_DEF, mat, sc)


def rail(fn, OUT, uz, w, h, mat, off=0.0):
    """Square-section rail/moulding along a curve: w across, h proud of the surface."""
    if len(uz) < 2: return
    P, S, N = on_surf(fn, OUT, uz, off)
    sweep_prof(P, S, N, [(-w / 2, -0.02), (w / 2, -0.02), (w / 2, h), (-w / 2, h)], mat)


def tx(xz):
    """Transom curve in plan metres (x, z) -> (u, z)."""
    return [(tu(x, z), z) for x, z in xz]


def T_relief(xz, w, h, mat=None, off=0.0, prof=None):
    relief(tr_fn, OUT_T, tx(xz), w, h, mat or CARV, off, prof)


def T_frame(x, z, off=0.0):
    u = tu(x, z)
    e = 1e-3
    p = tr_fn(u, z)
    T = (tr_fn(u + e, z) - tr_fn(u - e, z)).normalized()
    N = nrm_at(tr_fn, OUT_T, u, z)
    U = N.cross(T).normalized()
    if U.z < 0: U = -U
    return p + N * off, T, U, N


def S_frame(fn, OUT, u, z, off=0.0):
    """Any surface fn(u, z): point (set off along the normal), tangent along u, up, normal."""
    e = 1e-3
    p = fn(u, z)
    T = (fn(u + e, z) - fn(u - e, z)).normalized()
    N = nrm_at(fn, OUT, u, z)
    U = N.cross(T).normalized()
    if U.z < 0: U = -U
    return p + N * off, T, U, N


def S_ellip(fn, OUT, u, z, ra, rb, depth, mat, off=0.0, u_=8, v_=5):
    """Flat ellipsoid lying on a surface (low relief: depth a few cm), ra along u, rb up."""
    p, T, U, N = S_frame(fn, OUT, u, z, off)
    ellip(p, (T, U, N), (ra, rb, depth), mat, u_, v_)


def star_bm(r, depth, pts=5, inner=0.42):
    """Faceted star (local x right, y up, z out), its points raised to a ridge at the centre."""
    tmp = bmesh.new(); tmp.loops.layers.uv.new()
    ring = [((r if k % 2 == 0 else r * inner) * math.cos(math.pi / 2 + math.pi * k / pts),
             (r if k % 2 == 0 else r * inner) * math.sin(math.pi / 2 + math.pi * k / pts)) for k in range(2 * pts)]
    bot = [tmp.verts.new((x, y, -0.01)) for x, y in ring]
    top = [tmp.verts.new((x * 0.92, y * 0.92, depth * 0.4)) for x, y in ring]
    c = tmp.verts.new((0, 0, depth))
    n = len(ring)
    for i in range(n):
        j = (i + 1) % n
        tmp.faces.new([bot[i], bot[j], top[j], top[i]]); tmp.faces.new([top[i], top[j], c])
    tmp.faces.new(bot[::-1])
    return tmp


def S_star(fn, OUT, u, z, r, depth, mat, off=0.0):
    p, T, U, N = S_frame(fn, OUT, u, z, off)
    bm_ = star_bm(r, depth)
    M = Matrix((T, U, N)).transposed().to_4x4(); M.translation = p
    bm_.transform(M); dmerge(bm_, mat, recalc=True)


def ellip(c, axes, radii, mat, u=10, v=6):
    tmp = bmesh.new(); tmp.loops.layers.uv.new()
    if RES < 1: u, v = max(6, NR(u)), max(4, NR(v))
    bmesh.ops.create_uvsphere(tmp, u_segments=u, v_segments=v, radius=1.0)
    Mx = Matrix((axes[0] * radii[0], axes[1] * radii[1], axes[2] * radii[2])).transposed().to_4x4()
    Mx.translation = Vector(c); tmp.transform(Mx)
    dmerge(tmp, mat, recalc=True)


def T_ellip(x, z, ra, rb, depth, mat=None, ang=0.0, off=0.0, u=10, v=6):
    """Ellipsoid lying on the transom at (x, z): ra along ang (deg from the horizontal), rb across, depth outward."""
    p, T, U, N = T_frame(x, z, off)
    a = math.radians(ang)
    A = T * math.cos(a) + U * math.sin(a); B = -T * math.sin(a) + U * math.cos(a)
    ellip(p, (A, B, N), (ra, rb, depth), mat or CARV, u, v)


def T_box(x, z, w, h, d, mat, off=0.0):
    p, T, U, N = T_frame(x, z, off + d / 2)
    add_box(db, duv, p, T, N, U, w, d, h, DM[mat], 2.0)


def T_field(x0, x1, zlo, zhi, mat, off=0.0, thick=0.03, n=25):
    """A painted field on the transom between two height curves zlo(x), zhi(x)."""
    n = NR(n)
    cols = []
    xs = [x0 + (x1 - x0) * i / (n - 1) for i in range(n)]
    nz = max(2, max(int(math.ceil(abs(_per(zhi, x) - _per(zlo, x)) / SLAB_DZ)) + 1 for x in xs))
    for x in xs:
        a, b = _per(zlo, x), _per(zhi, x)
        zs = urange(a, b, nz)
        cols.append([spt(tr_fn, OUT_T, tu(x, z), z, off) for z in zs] + [spt(tr_fn, OUT_T, tu(x, z), z, off + thick) for z in zs[::-1]])
    loft_sheet(cols, mat)


def T_slab(x0, x1, z0, z1, off, thick, mat, n=25):
    n = NR(n)
    slab(tr_fn, OUT_T, [tu(x0 + (x1 - x0) * i / (n - 1), (z0 + z1) / 2) for i in range(n)], z0, z1, off, thick, mat)


def text_bm(s, size, depth, bold=False):
    """Letters as a mesh (Blender's built-in font), centred, local x right, y up, z out (0..depth)."""
    cu = bpy.data.curves.new("SternText", "FONT")
    cu.body = s; cu.size = size; cu.extrude = depth / 2; cu.align_x = "CENTER"; cu.align_y = "CENTER"
    cu.resolution_u = 2
    if bold: cu.offset = size * 0.035
    ob = bpy.data.objects.new("SternText", cu); coll.objects.link(ob)
    dg = bpy.context.evaluated_depsgraph_get()
    me = bpy.data.meshes.new_from_object(ob.evaluated_get(dg))
    bm_ = bmesh.new(); bm_.from_mesh(me)
    bm_.transform(Matrix.Translation((0, 0, depth / 2)))
    bpy.data.objects.remove(ob); bpy.data.curves.remove(cu); bpy.data.meshes.remove(me)
    bmesh.ops.triangulate(bm_, faces=bm_.faces)
    return bm_


def T_text(s, x, z, size, depth, mat, off=0.0, bold=False):
    p, T, U, N = T_frame(x, z, off)
    bm_ = text_bm(s, size, depth, bold)
    M = Matrix((-T, U, N)).transposed().to_4x4(); M.translation = p     # seen from astern: reading toward -x
    bm_.transform(M)
    dmerge(bm_, mat, recalc=False)


# ------------------------------------------------------------------ ornament curves (2D, plan metres)
def spiral(cx, cz, r0, r1, a0, a1, n=14):
    return [(cx + (r0 + (r1 - r0) * i / (n - 1)) * math.cos(a0 + (a1 - a0) * i / (n - 1)),
             cz + (r0 + (r1 - r0) * i / (n - 1)) * math.sin(a0 + (a1 - a0) * i / (n - 1))) for i in range(n)]


def qbez(p0, p1, p2, n=10):
    return [((1 - t) ** 2 * p0[0] + 2 * (1 - t) * t * p1[0] + t * t * p2[0],
             (1 - t) ** 2 * p0[1] + 2 * (1 - t) * t * p1[1] + t * t * p2[1]) for t in (i / (n - 1) for i in range(n))]


def volute_end(p, d, r, turn, n=None):
    """Spiral curling from point p (heading d, unit 2D) inward, radius r, turn = +1 (left) / -1 (right)."""
    nx, nz = -d[1] * turn, d[0] * turn                       # toward the centre of the curl
    cx, cz = p[0] + nx * r, p[1] + nz * r
    a0 = math.atan2(p[1] - cz, p[0] - cx)
    n = n or NR(12)
    return spiral(cx, cz, r, r * 0.25, a0, a0 + turn * 1.6 * math.pi, n)[1:]


def scroll_path(p0, p1, bow, r0, r1, t0=1, t1=1, n=None):
    """C/S-scroll: an arc from p0 to p1 bowed sideways by 'bow', each end curled into a volute (r0, r1; t = turn sign,
    0 = no volute)."""
    mid = ((p0[0] + p1[0]) / 2, (p0[1] + p1[1]) / 2)
    dx, dz = p1[0] - p0[0], p1[1] - p0[1]; L = math.hypot(dx, dz) or 1.0
    c = (mid[0] - dz / L * bow, mid[1] + dx / L * bow)
    body = qbez(p0, c, p1, n or NR(12))
    path = body
    if t1:
        d = (body[-1][0] - body[-2][0], body[-1][1] - body[-2][1]); l_ = math.hypot(*d); d = (d[0] / l_, d[1] / l_)
        path = path + volute_end(body[-1], d, r1, t1)
    if t0:
        d = (body[0][0] - body[1][0], body[0][1] - body[1][1]); l_ = math.hypot(*d); d = (d[0] / l_, d[1] / l_)
        path = volute_end(body[0], d, r0, t0)[::-1] + path
    return path


def taper_w(w, lo=0.25):
    """Width along a scroll: thickest a third of the way along, thin at both curls."""
    return lambda t: w * (lo + (1 - lo) * math.sin(math.pi * min(1.0, max(0.0, t))) ** 0.7)


def leaf_path(base, tip, bend, n=None):
    mid = ((base[0] + tip[0]) / 2, (base[1] + tip[1]) / 2)
    dx, dz = tip[0] - base[0], tip[1] - base[1]; L = math.hypot(dx, dz) or 1.0
    return qbez(base, (mid[0] - dz / L * bend, mid[1] + dx / L * bend), tip, n or NR(9))


def leaf_w(w, lobes=3):
    """Acanthus leaf outline along its length: broad, lobed, pointed tip."""
    return lambda t: w * max(0.08, math.sin(math.pi * min(1.0, t * 0.92 + 0.04)) ** 0.6 *
                             (1 - 0.35 * t) * (0.8 + 0.2 * abs(math.cos(lobes * math.pi * t))))


def T_scroll(p0, p1, bow, r0, r1, t0, t1, w, h, mat=None, off=0.0):
    T_relief(scroll_path(p0, p1, bow, r0, r1, t0, t1), taper_w(w), lambda t: h * (0.5 + 0.5 * math.sin(math.pi * t)),
             mat, off)


def T_leaf(base, tip, bend, w, h, mat=None, off=0.0):
    T_relief(leaf_path(base, tip, bend), leaf_w(w), lambda t: h * (1 - 0.6 * t), mat, off, HR3)


# ------------------------------------------------------------------ figures in relief (transom)
def T_limb(pts, radii, mat=None, off=0.0, flat=0.7):
    """Round limb lying on the surface: pts (x, z), radii per point; flattened toward the surface."""
    uz = tx(pts)
    P, S, N = on_surf(tr_fn, OUT_T, uz, off)
    P = [p + n * (r * flat) for p, n, r in zip(P, N, radii)]
    sweep_prof(P, S, N, CIRC8 if RES >= 1 else CIRC6, mat or CARV, [(r, r * flat) for r in radii])


def figure(x, z, s, side, pose, mat=None, off=0.03):
    """A human figure in relief, its pelvis at (x, z), height ~1.6*s m; side = +1 faces right (toward +x), -1 left.
    pose: 'recline' (lying along the arch, torso up, head toward the centre), 'putto' (child, chubby), 'term'
    (standing caryatid ending in a tapering pedestal), 'warrior' (recline with helmet, shield, spear)."""
    m = mat or CARV
    def P(a, b): return (x + side * a * s, z + b * s)
    def R(r): return r * s
    if pose == "term":
        T_ellip(*P(0, 0.42), R(0.13), R(0.2), R(0.1), m)                          # chest
        T_ellip(*P(0, 0.18), R(0.11), R(0.16), R(0.09), m)                        # waist
        T_ellip(*P(0, 0.75), R(0.085), R(0.1), R(0.09), m, u=10, v=7)             # head
        T_ellip(*P(0, 0.84), R(0.1), R(0.05), R(0.07), m)                         # hair
        T_limb([P(-0.14, 0.55), P(-0.17, 0.35), P(-0.02, 0.27)], [R(0.04), R(0.035), R(0.03)], m, off)   # arms folded
        T_limb([P(0.14, 0.55), P(0.17, 0.35), P(0.02, 0.3)], [R(0.04), R(0.035), R(0.03)], m, off)
        T_limb([P(0, 0.05), P(0, -0.25), P(0, -0.55)], [R(0.1), R(0.07), R(0.045)], m, off)            # pedestal
        for k in (-1, 1):                                                                              # leaf base
            T_leaf(P(0, -0.5), P(k * 0.2, -0.75), k * 0.05 * s, R(0.12), R(0.05), m, off)
        T_ellip(*P(0, -0.6), R(0.1), R(0.06), R(0.05), m)
        return
    putto = pose == "putto"
    k = 1.35 if putto else 1.0
    def limb(pts, r0, r1):
        n_ = len(pts)
        T_limb([P(*q) for q in pts], [R(r0 + (r1 - r0) * i / (n_ - 1)) * k for i in range(n_)], m, off, 0.75)
    def blobp(a, b, ra, rb, ang=0.0, d=None):
        T_ellip(*P(a, b), R(ra) * k, R(rb) * k, R(d if d else min(ra, rb) * 0.85) * k, m, ang=ang * side, off=off, u=12, v=8)
    if putto:   # a winged child lying along the arch, head toward the centre, one arm reaching up
        J = dict(chest=(0.13, 0.17), head=(0.25, 0.37), sh1=(0.2, 0.27), el1=(0.33, 0.36), wr1=(0.44, 0.46),
                 sh2=(0.08, 0.25), el2=(-0.02, 0.12), wr2=(-0.1, 0.06),
                 kn1=(-0.24, 0.1), an1=(-0.4, 0.0), kn2=(-0.22, -0.06), an2=(-0.38, -0.12))
        hr = 0.11
    else:
        J = dict(chest=(0.19, 0.26), head=(0.33, 0.56), sh1=(0.27, 0.4), el1=(0.45, 0.5), wr1=(0.58, 0.68),
                 sh2=(0.13, 0.38), el2=(0.02, 0.2), wr2=(-0.13, 0.1),
                 kn1=(-0.4, 0.13), an1=(-0.76, 0.0), kn2=(-0.36, -0.1), an2=(-0.74, -0.13))
        hr = 0.085
    # legs first (behind), then the body over them
    limb([(-0.02, 0.02), J["kn1"], J["an1"]], 0.085, 0.04)
    limb([(0.0, -0.03), J["kn2"], J["an2"]], 0.085, 0.04)
    for an, kn in ((J["an1"], J["kn1"]), (J["an2"], J["kn2"])):           # feet, pointing on
        da, db_ = an[0] - kn[0], an[1] - kn[1]; L = math.hypot(da, db_) or 1
        blobp(an[0] + da / L * 0.05, an[1] + db_ / L * 0.05, 0.06, 0.03, math.degrees(math.atan2(db_, da * side)) * side)
    blobp(0.0, 0.0, 0.14, 0.11, 15)                                         # hips
    blobp((J["chest"][0]) * 0.55, J["chest"][1] * 0.5, 0.11, 0.13, 60)     # waist
    blobp(*J["chest"], 0.13, 0.16, 65)                                      # chest
    if not putto:
        for dd in (-0.06, 0.06):                                            # breasts / pectorals
            blobp(J["chest"][0] + 0.05 + dd * 0.4, J["chest"][1] + dd, 0.05, 0.05, 0, 0.06)
    neck = ((J["chest"][0] + J["head"][0]) / 2, (J["chest"][1] + J["head"][1]) / 2 + 0.02)
    limb([J["chest"], neck], 0.05, 0.04)
    hd = J["head"]
    blobp(*hd, hr, hr * 1.15, -10, hr * 0.95)                               # head
    if pose == "warrior":                                                   # helmet with a crest and a plume
        blobp(hd[0] - 0.01, hd[1] + 0.05, hr * 1.1, hr * 0.75, -10)
        T_relief([P(hd[0] - 0.12, hd[1] + 0.06), P(hd[0] - 0.02, hd[1] + 0.17), P(hd[0] + 0.1, hd[1] + 0.13)],
                 lambda t: R(0.05) * (1 - 0.6 * t), R(0.05), m, off + R(0.06))
    else:                                                                   # hair: knot and curls
        blobp(hd[0] - 0.05, hd[1] + 0.05, hr * 0.7, hr * 0.55, 30)
        for j in range(4):
            a_ = math.radians(110 + 40 * j)
            blobp(hd[0] + hr * 0.9 * math.cos(a_), hd[1] + hr * 0.95 * math.sin(a_), 0.028, 0.028)
    limb([J["sh2"], J["el2"], J["wr2"]], 0.05, 0.03)                        # resting arm
    limb([J["sh1"], J["el1"], J["wr1"]], 0.05, 0.03)                        # raised arm
    for wr, el in ((J["wr1"], J["el1"]), (J["wr2"], J["el2"])):             # hands
        blobp(wr[0] + (wr[0] - el[0]) * 0.25, wr[1] + (wr[1] - el[1]) * 0.25, 0.04, 0.03)
    if not putto:                                                           # drapery over the hips: folds
        for j, (w_, dz_) in enumerate(((0.26, 0.0), (0.2, 0.07), (0.16, -0.07))):
            T_relief([P(-0.32, -0.06 + dz_), P(-0.1, 0.06 + dz_), P(0.1, 0.02 + dz_), P(0.22, 0.14 + dz_)],
                     lambda t, w_=w_: R(w_) * (0.4 + 0.6 * math.sin(math.pi * t)), R(0.07), m, off + R(0.05))
    if pose == "warrior":
        sh = P(0.5, 0.18)                                                   # oval shield in front, a boss
        T_ellip(*sh, R(0.2), R(0.27), R(0.06), m, ang=-15 * side, off=off + R(0.08), u=16, v=6)
        T_relief([(sh[0] + R(0.2) * math.cos(2 * math.pi * j / 24), sh[1] + R(0.27) * math.sin(2 * math.pi * j / 24)) for j in range(25)],
                 R(0.03), R(0.03), m, off + R(0.1))
        T_ellip(*sh, R(0.05), R(0.05), R(0.05), m, off=off + R(0.13))
        T_limb([P(0.66, 1.0), P(0.46, 0.4), P(0.26, -0.24)], [R(0.018)] * 3, m, off + R(0.05))   # spear
        T_ellip(*P(0.68, 1.06), R(0.03), R(0.08), R(0.02), m, ang=70 * side, off=off + R(0.05))
    if putto:                                                               # wings from the shoulders
        for j in range(4):
            T_leaf(P(0.1, 0.3), P(-0.02 - 0.07 * j, 0.5 + 0.07 * j), 0.03 * side * s, R(0.09), R(0.04), m, off)
        T_relief([P(0.08, -0.08), P(-0.1, 0.0), P(-0.25, -0.04)], lambda t: R(0.12) * math.sin(math.pi * t) + 0.01, R(0.05), m, off + R(0.06))


def wreath(x, z, rx, rz, mat=None, glass=True, n=11, off=0.02):
    """Laurel wreath round an oval light: a twisted ring with paired leaves and berries."""
    m = mat or CARV
    ring = [(x + rx * math.cos(2 * math.pi * k / 32), z + rz * math.sin(2 * math.pi * k / 32)) for k in range(33)]
    T_relief(ring, 0.06, 0.05, m, off)
    for k in range(n):
        a = 2 * math.pi * k / n
        cx, cz = x + rx * math.cos(a), z + rz * math.sin(a)
        ta = (-math.sin(a), math.cos(a))
        for sgn in (-1, 1):                                    # a pair of leaves pointing along the ring
            ox, oz = math.cos(a) * 0.045 * sgn, math.sin(a) * 0.045 * sgn
            T_relief(leaf_path((cx + ox, cz + oz), (cx + ox + ta[0] * 0.13, cz + oz + ta[1] * 0.13), 0.015 * sgn, 5),
                     leaf_w(0.06), 0.03, m, off + 0.02, HR3)
    if glass:
        g = [(x + rx * 0.72 * math.cos(2 * math.pi * k / 20), z + rz * 0.72 * math.sin(2 * math.pi * k / 20)) for k in range(21)]
        T_relief(g, 0.04, 0.05, m, off)                        # inner frame
        cols = []
        for i in range(9):
            xx = x - rx * 0.72 + rx * 1.44 * i / 8
            hz = rz * 0.72 * math.sqrt(max(0.0, 1 - ((xx - x) / (rx * 0.72)) ** 2))
            cols.append([spt(tr_fn, OUT_T, tu(xx, z - hz), z - hz, off - 0.01), spt(tr_fn, OUT_T, tu(xx, z + hz), z + hz, off - 0.01),
                         spt(tr_fn, OUT_T, tu(xx, z + hz), z + hz, off + 0.01), spt(tr_fn, OUT_T, tu(xx, z - hz), z - hz, off + 0.01)])
        loft_sheet(cols, GLASS)


# ------------------------------------------------------------------ windows (any surface fn(u, z))
def sash_lights(fn, OUT, spans, z0, z1, panes, pier_kind="fluted", frame=None, bars=None, inset=0.07):
    """Lights between u-spans [(u0, u1), ...] from z0 to z1: glass set back by inset, reveals, a moulded frame, sash
    bars (nc columns x nr rows of panes), piers between the spans (fluted pilasters / turned colonnettes)."""
    frame = frame or FRM; bars = bars or BAR
    nc, nr = panes
    zm = (z0 + z1) / 2
    for u0, u1 in spans:
        al = arc_len(fn, u0, u1, zm); k = (u1 - u0) / max(al, 1e-3)
        fw = 0.07                                                          # frame width
        ua, ub = u0 + fw * k, u1 - fw * k
        za, zb_ = z0 + fw, z1 - fw
        US_ = urange(ua, ub, NR(max(3, int(al / 0.25) + 2)))
        slab(fn, OUT, US_, za, zb_, 0.012, 0.012, GLASS)                       # glass
        # reveals (the light's sides inside the frame), dark (fine.res < 1: none, the frame's own sides do)
        if RES >= 1:
            slab(fn, OUT, US_, za - 0.004, za + 0.014, 0.0, inset, "HullBlack")
            slab(fn, OUT, US_, zb_ - 0.014, zb_ + 0.004, 0.0, inset, "HullBlack")
            for uu in (ua, ub):
                slab(fn, OUT, [uu - 0.009 * k, uu + 0.009 * k], za, zb_, 0.0, inset, "HullBlack")
        # frame: a moulding standing inset + 0.03 proud, with a step (bead) on its inner edge
        US2 = urange(u0, u1, NR(max(3, int(al / 0.25) + 2)))
        for zz0, zz1 in ((z0, za), (zb_, z1)):
            slab(fn, OUT, US2, zz0, zz1, 0.0, inset + 0.03, frame)
        for uu0, uu1 in ((u0, ua), (ub, u1)):
            slab(fn, OUT, [uu0, uu1], z0, z1, 0.0, inset + 0.03, frame)
        for zz in ((za, zb_) if RES >= 1 else ()):
            slab(fn, OUT, US_, zz - 0.012, zz + 0.012, 0.0, inset + 0.005, frame)
        # sash bars, a little behind the frame's face
        tb = 0.03
        for i in range(1, nc):
            uu = ua + (ub - ua) * i / nc
            slab(fn, OUT, [uu - tb / 2 * k, uu + tb / 2 * k], za, zb_, 0.0, inset * 0.6, bars)
        for j in range(1, nr):
            zz = za + (zb_ - za) * j / nr
            slab(fn, OUT, US_, zz - tb / 2, zz + tb / 2, 0.0, inset * 0.6, bars)
    # piers between spans
    for (a0, a1), (b0, b1) in zip(spans, spans[1:]):
        pier(fn, OUT, a1, b0, z0 - 0.02, z1 + 0.02, pier_kind, frame)


def pier(fn, OUT, u0, u1, z0, z1, kind, mat):
    """Fluted pilaster (base, shaft with three flutes, capital) or a turned colonnette between u0 and u1."""
    zm = (z0 + z1) / 2
    al = arc_len(fn, u0, u1, zm); k = (u1 - u0) / max(al, 1e-3)
    um = (u0 + u1) / 2
    if kind == "column":
        r = min(0.08, al * 0.3)
        p0 = spt(fn, OUT, um, z0 + 0.12, r + 0.01); p1 = spt(fn, OUT, um, z1 - 0.12, r + 0.01)
        col = spar_bm((p1 - p0).length, [r * 0.8, r, r * 0.75, r * 0.9, r * 0.7, r * 0.85], segs=8, start=0)
        d = (p1 - p0).normalized(); q = d.to_track_quat("Z", "Y")
        col.transform(Matrix.Translation(p0) @ q.to_matrix().to_4x4())
        dmerge(col, mat)
        for zz, hh in ((z0, 0.12), (z1 - 0.12, 0.12)):
            slab(fn, OUT, [um - 1.6 * r * k, um + 1.6 * r * k], zz, zz + hh, -0.01, 2 * r + 0.03, mat)
        return
    if kind == "term":
        # a term (caryatid-like pier) in low relief: a pedestal tapering down to its foot, an acanthus leaf at its top,
        # a draped bust and a head (flat ellipsoids, a few cm proud), a band of hair, an Ionic capital with volutes
        H = z1 - z0; du = u1 - u0
        slab(fn, OUT, [u0, u1], z0, z1, -0.01, 0.04, "HullBlack")                                 # back
        slab(fn, OUT, [u0 - 0.01 * k, u1 + 0.01 * k], z0, z0 + 0.09, -0.01, 0.09, mat)            # foot
        zt_ = z0 + 0.09 + H * 0.48                                                                # pedestal
        relief(fn, OUT, [(um, z) for z in urange(z0 + 0.08, zt_, 4)], lambda t: (0.3 + 0.5 * t) * al,
               lambda t: 0.05 + 0.02 * t, mat, 0.0)
        for sg_ in (-1, 1):                                                                       # leaf at its top
            relief(fn, OUT, [(um, zt_ + 0.02), (um + sg_ * 0.25 * du, zt_ - 0.06), (um + sg_ * 0.4 * du, zt_ - 0.18)],
                   leaf_w(0.07), lambda t: 0.03 * (1 - 0.5 * t), mat, 0.04, HR3)
        S_ellip(fn, OUT, um, z0 + H * 0.64, 0.42 * al, H * 0.13, 0.05, mat)                       # bust
        relief(fn, OUT, [(um - 0.4 * du, z0 + H * 0.6), (um, z0 + H * 0.55), (um + 0.4 * du, z0 + H * 0.6)],
               0.035, 0.025, mat, 0.04)                                                            # drapery fold
        S_ellip(fn, OUT, um, z0 + H * 0.81, 0.24 * al, H * 0.065, 0.05, mat)                      # head
        relief(fn, OUT, [(um - 0.3 * du, z0 + H * 0.84), (um, z0 + H * 0.875), (um + 0.3 * du, z0 + H * 0.84)],
               0.04, 0.03, mat, 0.035)                                                             # hair
        slab(fn, OUT, [u0 - 0.03 * k, u1 + 0.03 * k], z1 - 0.13, z1 - 0.07, -0.01, 0.09, mat)     # capital
        slab(fn, OUT, [u0 - 0.05 * k, u1 + 0.05 * k], z1 - 0.07, z1, -0.01, 0.11, mat)
        for sg_ in (-1, 1):                                                                       # volutes
            cxu, cz_ = um + sg_ * 0.36 * du, z1 - 0.17
            relief(fn, OUT, [(cxu + sg_ * (0.06 - 0.008 * j) * math.cos(a_) * k, cz_ + (0.06 - 0.008 * j) * math.sin(a_))
                             for j, a_ in enumerate(math.radians(90 - sg_ * 50 * jj) for jj in range(7))],
                   0.03, 0.025, mat, 0.04, HR3)
        return
    w = al
    slab(fn, OUT, [u0, u1], z0, z1, -0.01, 0.05, "HullBlack" if mat == "Gilt" else mat)          # back
    slab(fn, OUT, [u0 + 0.03 * k, u1 - 0.03 * k], z0 + 0.12, z1 - 0.14, -0.01, 0.07, mat)        # shaft
    for i in range(3):                                                                        # flutes (fillets)
        uu = u0 + (u1 - u0) * (i + 1) / 4
        slab(fn, OUT, [uu - 0.012 * k, uu + 0.012 * k], z0 + 0.16, z1 - 0.18, -0.01, 0.1, mat)
    slab(fn, OUT, [u0 - 0.015 * k, u1 + 0.015 * k], z0, z0 + 0.12, -0.01, 0.1, mat)              # base
    slab(fn, OUT, [u0 - 0.03 * k, u1 + 0.03 * k], z1 - 0.14, z1 - 0.08, -0.01, 0.11, mat)        # capital
    slab(fn, OUT, [u0 - 0.045 * k, u1 + 0.045 * k], z1 - 0.08, z1, -0.01, 0.13, mat)


def moulding(fn, OUT, us, z, kind, mat):
    """Stacked-profile moulding along us at height z: 'cornice' (steps out going up), 'sill' (steps out going down),
    'band' (a flat band between two beads)."""
    if kind == "cornice":
        steps = ((-0.1, -0.06, 0.06), (-0.06, -0.02, 0.1), (-0.02, 0.03, 0.15), (0.03, 0.06, 0.11))
        if RES < 1: steps = ((-0.1, -0.03, 0.08), (-0.03, 0.06, 0.14))          # (fine.res < 1: two steps)
        for dz0, dz1, d in steps:
            slab(fn, OUT, us, z + dz0, z + dz1, -0.01, d, mat)
    elif kind == "sill":
        steps = ((-0.06, -0.03, 0.1), (-0.03, 0.02, 0.15), (0.02, 0.06, 0.1), (0.06, 0.1, 0.06))
        if RES < 1: steps = ((-0.06, 0.03, 0.14), (0.03, 0.1, 0.08))
        for dz0, dz1, d in steps:
            slab(fn, OUT, us, z + dz0, z + dz1, -0.01, d, mat)
    else:
        slab(fn, OUT, us, z - 0.06, z + 0.06, -0.01, 0.06, mat)
        for dz in (-0.06, 0.06):
            slab(fn, OUT, us, z + dz - 0.018, z + dz + 0.018, -0.01, 0.1, mat)


# ------------------------------------------------------------------ the transom
XW = hbw((tr["tiers"][0][0] + tr["tiers"][0][1]) / 2)
print(f"[stern-fine] transom half-width {XW:.2f} m at the windows, {hbw(zA):.2f} at the counter, {hbw(zT):.2f} at the rail; "
      f"y {y_tr(zA):.2f}..{y_tr(zT):.2f}")
LT = SF["lights"]
lz0, lz1 = LT["z"]
EDGE = SF.get("edge", 0.97)               # where the side timbers stand (u)
US_ALL = urange(-EDGE, EDGE, NR(21))

# counter: painted, planked (seams), moulding on its upper edge
CO = SF.get("counter")
if CO:
    cz0, cz1 = CO["z"]
    slab(tr_fn, OUT_T, urange(-EDGE, EDGE, NR(21)), cz0, cz1, 0.0, 0.02, CO.get("mat", "HullBlack"))
    zz = cz0 + CO.get("seam", 0.2)
    while zz < cz1 - 0.05:
        slab(tr_fn, OUT_T, urange(-EDGE, EDGE, NR(21)), zz - 0.008, zz + 0.008, 0.0, 0.026, "HullBlack")
        zz += CO.get("seam", 0.2)
    moulding(tr_fn, OUT_T, urange(-EDGE, EDGE, NR(21)), cz0 + 0.04, "band", FRM)

_mark("counter")
# name frieze: dark field between two mouldings, carved scrolls, the plaque with the name
FZ = SF.get("frieze")
if FZ:
    fz0, fz1 = FZ["z"]
    slab(tr_fn, OUT_T, US_ALL, fz0, fz1, 0.0, 0.025, FZ.get("field", "HullBlack"))
    moulding(tr_fn, OUT_T, US_ALL, fz0 + 0.0, "band", FRM)
    fm = (fz0 + fz1) / 2; fh = fz1 - fz0
    PL = FZ.get("plaque")
    pw = PL["w"] / 2 if PL else 0.0
    if FZ.get("scrolls", True):
        # running acanthus scroll each side of the plaque: S-curves with leaves, out to the corners
        xe = hbw(fm) * EDGE - 0.15
        for s in (-1, 1):
            n_ = max(2, int((xe - pw - 0.2) / 0.85))
            step = (xe - pw - 0.2) / n_
            for i in range(n_):
                xa = s * (pw + 0.15 + step * i); xb = s * (pw + 0.15 + step * (i + 1))
                up = 1 if i % 2 == 0 else -1
                T_scroll((xa, fm - up * fh * 0.25), (xb, fm + up * fh * 0.22), up * s * fh * 0.25, fh * 0.16, fh * 0.2,
                         0, -up * s, 0.05, 0.035, None, 0.025)
                T_leaf((xa + s * step * 0.3, fm - up * fh * 0.05), (xa + s * step * 0.85, fm - up * fh * 0.3),
                       up * s * 0.04, 0.09, 0.03, None, 0.025)
    if PL:
        ph = PL["h"] / 2
        oval = [(pw * math.cos(2 * math.pi * k / 36), fm + ph * math.sin(2 * math.pi * k / 36)) for k in range(37)]
        cols = []
        for i in range(13):
            xx = -pw * 0.97 + 1.94 * pw * i / 12
            hz = ph * 0.97 * math.sqrt(max(0.0, 1 - (xx / pw) ** 2))
            cols.append([spt(tr_fn, OUT_T, tu(xx, fm - hz), fm - hz, 0.02), spt(tr_fn, OUT_T, tu(xx, fm + hz), fm + hz, 0.02),
                         spt(tr_fn, OUT_T, tu(xx, fm + hz), fm + hz, 0.05), spt(tr_fn, OUT_T, tu(xx, fm - hz), fm - hz, 0.05)])
        loft_sheet(cols, PL.get("field", "HullBlack"))
        T_relief(oval, 0.07, 0.07, None, 0.02)
        T_text(PL["text"], 0, fm, PL.get("size", ph * 1.15), 0.03, CARV, 0.05, True)

_mark("frieze")
# window tier: sill, lights between piers, cornice
moulding(tr_fn, OUT_T, US_ALL, lz0 - 0.08, "sill", FRM)
moulding(tr_fn, OUT_T, US_ALL, lz1 + 0.08, "cornice", FRM)
slab(tr_fn, OUT_T, US_ALL, lz0 - 0.02, lz1 + 0.02, 0.0, 0.02, LT.get("back", "HullBlack"))    # dark ground behind the piers
pr = LT["pier"]; lzm = (lz0 + lz1) / 2
if LT.get("spans_x"):           # lights only where the plan has them (Bon Homme Richard: one each side), piers at piers_x
    spans = [(tu(xa, lzm), tu(xb, lzm)) for xa, xb in LT["spans_x"]]
    for sp_ in spans: sash_lights(tr_fn, OUT_T, [sp_], lz0, lz1, LT["panes"])
    pier_x = LT.get("piers_x", [])
else:                           # n lights evenly between x0 and x1, a pier between each two and at both ends
    x0_, x1_ = LT["x"]; n_ = LT["n"]
    wl = (x1_ - x0_ - (n_ + 1) * pr) / n_
    spans = []
    for i in range(n_):
        xa = x0_ + pr + i * (wl + pr); xb = xa + wl
        spans.append((tu(xa, lzm), tu(xb, lzm)))
    sash_lights(tr_fn, OUT_T, spans, lz0, lz1, LT["panes"], LT.get("pier_kind", "fluted"))
    pier_x = [x0_ + pr / 2, x1_ - pr / 2]
for xe in pier_x:                                                                          # end piers
    ue = tu(xe, lzm); ku = pr / 2 / hbw(lzm)
    pier(tr_fn, OUT_T, ue - ku * 0.8, ue + ku * 0.8, lz0 - 0.02, lz1 + 0.02, LT.get("pier_kind", "fluted"), FRM)

_mark("lights")
# side timbers of the transom: a moulded border down each side, from the counter up to the rail
for s in (-1, 1):
    zs0 = max(zA, (SF["frieze"]["z"][0] if SF.get("frieze") else lz0) - 0.05)
    side_ = [(s * EDGE, z) for z in urange(zs0, zT, 16)]
    rail(tr_fn, OUT_T, side_, 0.16, 0.12, FRM)
    rail(tr_fn, OUT_T, [(s * (EDGE - 0.035), z) for z in urange(zs0, zT, 16)], 0.05, 0.17, FRM)

_mark("side")
# upper counter: the field under the arch, the arch moulding, the carved panel above, the taffrail
PN = SF.get("panel")
OPEN = tr.get("open_rail", 0.0)
def z_wall(x):
    return ztop_wall(tu(x, zT))
if PN:
    azc, axe, aze = PN["arch"]                     # arch: height at the centre, half-width, height at its ends
    def z_arch(x):
        t = min(1.0, abs(x) / axe)
        return aze + (azc - aze) * math.sqrt(max(0.0, 1 - t * t))
    zc_top = lz1 + 0.14
    if PN.get("under"):
        T_field(-axe, axe, zc_top, z_arch, PN["under"], 0.0, 0.02, 31)
    xw = hbw(zT) * EDGE
    if PN.get("field"):
        T_field(-xw + 0.05, xw - 0.05, lambda x: max(zc_top, z_arch(x)) if abs(x) < axe else zc_top,
                lambda x: z_wall(x) - 0.04, PN["field"], 0.0, 0.02, 41)
    arch = [(x, z_arch(x)) for x in urange(-axe, axe, 31)]
    T_relief(arch, 0.12, 0.08, FRM, 0.0)
    T_relief([(x, z - 0.08) for x, z in arch], 0.05, 0.05, FRM, 0.0)
    # top of the carved panel (under the open rail)
    top_ = [(x, z_wall(x) - 0.02) for x in urange(-xw, xw, 41)]
    T_relief(top_, 0.12, 0.1, FRM, 0.0)

_mark("panel")
# taffrail: cap rail along the crest on stanchions (an open rail where the transom stops short of the crest)
TF = SF.get("taffrail", {})
xw = hbw(zT) * EDGE
crest = [(x, ztop_t(tu(x, zT)) - 0.02) for x in urange(-xw, xw, 41)]
P_, S_, N_ = on_surf(tr_fn, OUT_T, tx(crest), 0.0)
cw, ch = TF.get("cap", [0.18, 0.16])
sweep_prof(P_, [Vector((0, 0, 1))] * len(P_), N_, [(-0.0, -0.3), (ch, -0.3), (ch, 0.12), (0, 0.12)], FRM)  # cap: z up, out
P2, _, N2 = on_surf(tr_fn, OUT_T, tx([(x, z - 0.06) for x, z in crest]), 0.0)
sweep_prof(P2, [Vector((0, 0, 1))] * len(P2), N2, [(-0.04, -0.1), (0.04, -0.1), (0.04, 0.17), (-0.04, 0.17)], FRM)  # bead
if OPEN > 0:
    kind = TF.get("kind", "posts")
    if kind == "balusters":
        for x in urange(-xw + 0.25, xw - 0.25, max(3, int(2 * xw / TF.get("pitch", 0.28)))):
            u = tu(x, zT); zb0 = ztop_wall(u); zb1 = ztop_t(u) - 0.03
            if zb1 - zb0 < 0.08 or abs(x) < TF.get("gap_x", 0.0): continue      # gap_x: room for a centre panel
            p0 = spt(tr_fn, OUT_T, u, zb0, -0.12)
            bal = spar_bm(zb1 - zb0, [0.045, 0.07, 0.04, 0.06, 0.035], segs=NR(8), start=0)
            bal.transform(Matrix.Translation(p0)); dmerge(bal, TF.get("mat", FRM))
    for x in TF.get("posts_x", []):
        u = tu(x, zT); zb0 = ztop_wall(u) - 0.05; zb1 = ztop_t(u)
        p0 = spt(tr_fn, OUT_T, u, (zb0 + zb1) / 2, -0.1)
        add_box(db, duv, p0, Vector((1, 0, 0)), Vector((0, 1, 0)), Vector((0, 0, 1)), 0.1, 0.12, zb1 - zb0, DM[TF.get("mat", FRM)], 2.0)

_mark("taffrail")
# carving programme
CK = SF.get("carving")
if CK == "ajax1765":
    # HMS Ajax 1765 (sheet 2 'vista della poppa'): the GR cipher in a wreath held by two putti, oval lights in laurel
    # wreaths either side, a reclining woman with a wheat sheaf (left) and a warrior with helmet, shield and spear
    # (right) lying along the arch, palm fronds in the corners, caryatid terms at the ends of the window tier
    zc = PN["arch"][0]; zw_c = z_wall(0)
    zm_ = (zc + zw_c) / 2
    ry = (zw_c - zc) / 2 - 0.04
    wreath(0, zm_ + 0.02, 0.42, ry, None, glass=False, n=16)
    T_text("GR", 0, zm_ + 0.02, ry * 1.1, 0.05, CARV, 0.03, True)
    for s in (-1, 1):
        figure(s * 0.98, zm_ - 0.16, 0.62, -s, "putto")                         # putti, heads toward the cipher
        wreath(s * 1.48, zm_ - 0.04, 0.2, 0.2, None, glass=True, n=12)        # oval lights
    figure(-2.55, z_arch(-2.55) + 0.1, 0.88, 1, "recline")                  # woman with the sheaf, head to the centre
    for j in range(7):                                                        # the sheaf: ears fanning up
        a = math.radians(60 + j * 9)
        T_leaf((-2.25, z_arch(-2.25) + 0.1), (-2.25 + 0.55 * math.cos(a) - 0.25, z_arch(-2.25) + 0.1 + 0.55 * math.sin(a)),
               0.03, 0.06, 0.035, None, 0.05)
    figure(2.55, z_arch(2.55) + 0.1, 0.88, -1, "warrior")
    for s in (-1, 1):                                                         # palm fronds in the corners
        xc = s * (xw - 0.45); zc2 = z_arch(min(abs(xc), PN["arch"][1])) + 0.05 if abs(xc) < PN["arch"][1] else lz1 + 0.2
        for j in range(5):
            a = math.radians(95 - s * (j * 18 - 30))
            T_leaf((xc, zc2), (xc + 0.5 * math.cos(a), zc2 + 0.5 * math.sin(a)), s * 0.05, 0.12, 0.04, None, 0.02)
    xt = SF.get("terms_x")
    if xt:
        for s in (-1, 1):
            figure(s * xt, lz0 + 0.45, 0.62, s, "term")
elif CK == "bhr1779":
    # Bon Homme Richard (sheet 2 'vista da poppa', detail 158): a gilt cartouche of C-scrolls on the blue field
    # between the two lights, a scroll-ended name board under the tier
    CT = SF["cartouche"]
    cx0, cx1 = CT["x"]; cz0, cz1 = CT["z"]
    cm = (cz0 + cz1) / 2; ch_ = cz1 - cz0
    if CT.get("field"):
        T_field(-cx1, cx1, cz0, cz1, CT["field"], 0.02, 0.015, 21)        # (over the tier's dark ground)
    # shield-shaped cartouche: a scalloped top, curling C-scrolls each side, a shell at the bottom
    for s in (-1, 1):
        T_scroll((s * 0.05, cz1 - 0.08), (s * cx0 * 0.8, cz1 - ch_ * 0.12), s * 0.12, 0.08, 0.1, 0, -s, 0.08, 0.06)
        T_scroll((s * cx0 * 0.75, cz1 - ch_ * 0.2), (s * cx0 * 0.62, cm - ch_ * 0.25), -s * 0.18, 0.1, 0.13, s, s, 0.09, 0.06)
        T_scroll((s * cx0 * 0.6, cm - ch_ * 0.3), (s * 0.1, cz0 + 0.12), s * 0.15, 0.1, 0.06, 0, -s, 0.07, 0.05)
        T_scroll((s * cx0 * 0.98, cm + ch_ * 0.05), (s * cx1 * 0.97, cz0 + 0.18), -s * 0.12, 0.1, 0.12, -s, s, 0.06, 0.05)
        for j in range(3):
            T_leaf((s * cx0 * 0.7, cm), (s * (cx0 * 0.7 + 0.25 + 0.05 * j), cm + 0.1 - 0.15 * j), s * 0.03, 0.08, 0.03)
    for j in range(7):                                                        # shell at the bottom
        a = math.radians(200 + j * 20)
        T_relief([(0, cz0 + 0.2), (0.22 * math.cos(a), cz0 + 0.2 + 0.18 * math.sin(a) * -1)], lambda t: 0.02 + 0.04 * t, 0.04)
    T_ellip(0, cm + 0.05, 0.16, 0.2, 0.05, None)                              # boss
    nb = SF.get("name_board")
    if nb:
        bz = nb["z"]; bw = nb["w"] / 2; bh = nb["h"] / 2
        T_slab(-bw, bw, bz - bh, bz + bh, 0.0, 0.04, nb.get("field", "HullBlack"))
        for zz in (bz - bh, bz + bh): T_relief([(-bw, zz), (bw, zz)], 0.04, 0.05, FRM)
        for s in (-1, 1):                                                     # scroll ends
            T_scroll((s * bw, bz - bh), (s * bw, bz + bh), s * 0.12, 0.05, 0.06, s, -s, 0.05, 0.05)
            T_relief([(s * (bw + 0.12), bz), (s * (bw + 0.32), bz)], lambda t: 0.08 * (1 - t) + 0.02, 0.04)
        T_text(nb["text"], 0, bz, bh * 1.25, 0.025, nb.get("letters", CARV), 0.04, True)

elif CK == "bhr1779_rich":
    # Bon Homme Richard, ex French East Indiaman Duc de Duras (Lorient 1766): a carved and gilt French stern of the
    # 1760s in the manner of the contemporary model of the Indiaman La Paix (1764, NMM Greenwich, L2782): a stern walk
    # with a balustrade carrying the name, the plan's two lights (sheet 2, 130) framed in gilt between low-relief terms,
    # a blue field between them with an anchor medallion, laurel swags and C-scrolls, a red band with a gilt rope, the
    # black upper counter with the arms (oval shield: a blue chief with 13 stars, red and white pales), a shell crest,
    # mantling, crossed palms, trophies of flags and a gun each side, rosettes, terms at the corners, and a carved
    # centre panel (a star in a sunburst) in the open taffrail. Heights from the plans, ornament from the references.
    RB = SF["rich"]
    G = CARV
    _mark("carving")

    # ---- the colour fields first (kept down to LOD2): blue between the lights, the red band over the cornice
    CF = RB["centre"]; fx = CF["x"]
    T_field(-fx, fx, lz0 - 0.02, lz1 + 0.02, CF.get("field", "RoyalBlue"), 0.02, 0.015, 21)
    bz0, bz1 = RB["band"]
    xb_ = hbw((bz0 + bz1) / 2) * EDGE - 0.08
    T_field(-xb_, xb_, bz0, bz1, RB.get("band_mat", "RoyalRed"), 0.0, 0.025, 31)
    _mark("fields")

    # ---- window tier centre: gilt border, medallion with an anchor, rocaille frame, laurel swags, ribbon drops
    zl0, zl1 = lz0 - 0.0, lz1 + 0.0
    for zz in (zl0 + 0.03, zl1 - 0.03):
        T_relief([(x, zz) for x in urange(-fx, fx, 13)], 0.05, 0.04, G, 0.02)
    for s in (-1, 1):
        T_relief([(s * (fx - 0.03), z) for z in urange(zl0 + 0.03, zl1 - 0.03, 5)], 0.05, 0.04, G, 0.02)
    mz = (lz0 + lz1) / 2 + CF.get("medal_dz", 0.0); mrx, mrz = CF["medal"]
    def oval(cx, cz, rx, rz, n=28):
        return [(cx + rx * math.cos(2 * math.pi * k / n), cz + rz * math.sin(2 * math.pi * k / n)) for k in range(n + 1)]
    T_relief(oval(0, mz, mrx, mrz, 18), 0.08, 0.06, G, 0.02)
    T_relief(oval(0, mz, mrx - 0.08, mrz - 0.08, 16), 0.03, 0.035, G, 0.02)
    # fouled anchor: shank, stock, arms, flukes, ring, a cable round the shank
    T_limb([(0, mz + mrz * 0.6), (0, mz - mrz * 0.56)], [0.03, 0.026], G, 0.02)
    T_limb([(-mrx * 0.42, mz + mrz * 0.42), (mrx * 0.42, mz + mrz * 0.42)], [0.024, 0.024], G, 0.02)
    R_ = mrx * 0.55; c_ = mz - mrz * 0.6 + R_
    arm = [(R_ * math.sin(math.radians(a)), c_ - R_ * math.cos(math.radians(a))) for a in range(-66, 67, 12)]
    T_relief(arm, 0.055, 0.04, G, 0.02)
    for s, (ax_, az_) in ((-1, arm[0]), (1, arm[-1])):
        T_leaf((ax_ - s * 0.02, az_ - 0.03), (ax_ + s * 0.07, az_ + 0.12), s * 0.02, 0.09, 0.03, G, 0.02)
    T_relief(oval(0, mz + mrz * 0.68, 0.05, 0.05, 12), 0.022, 0.025, G, 0.02)
    T_relief([(0.12 * math.sin(2.2 * math.pi * t), mz + mrz * (0.55 - 0.95 * t)) for t in (i / 10 for i in range(11))],
             0.025, 0.03, G, 0.045)
    # rocaille frame round the medallion: C-scrolls, a shell on top, acanthus sprays at the sides
    for s in (-1, 1):
        T_scroll((s * 0.08, mz + mrz + 0.07), (s * (mrx + 0.2), mz + mrz * 0.3), s * 0.1, 0.07, 0.09, 0, -s, 0.07, 0.05, G, 0.02)
        T_scroll((s * (mrx + 0.13), mz - mrz * 0.15), (s * 0.12, mz - mrz - 0.09), -s * 0.12, 0.08, 0.06, s, 0, 0.07, 0.05, G, 0.02)
        for j in range(3):
            T_leaf((s * (mrx + 0.08), mz + 0.02), (s * (mrx + 0.34 + 0.04 * j), mz + 0.14 - 0.13 * j), s * 0.03, 0.08, 0.03, G, 0.02)
    for j in range(7):
        a = math.radians(25 + j * 21.7)
        T_relief([(0, mz + mrz + 0.04), (0.2 * math.cos(a), mz + mrz + 0.04 + 0.17 * math.sin(a))],
                 lambda t: 0.02 + 0.04 * t, 0.035, G, 0.02)
    # laurel swags from the frame to the lights' piers, berries; a ribbon dropping at each end
    for s in (-1, 1):
        a_ = (s * (mrx + 0.22), mz + mrz * 0.55); b_ = (s * (fx - 0.1), zl1 - 0.12)
        sw = qbez(a_, ((a_[0] + b_[0]) / 2, min(a_[1], b_[1]) - 0.32), b_, 7)
        T_relief(sw, lambda t: 0.04 + 0.07 * math.sin(math.pi * t), 0.05, G, 0.02)
        T_relief([(s * (fx - 0.1 + 0.03 * math.sin(3 * math.pi * t)), zl1 - 0.14 - (zl1 - zl0 - 0.5) * t) for t in (i / 5 for i in range(6))],
                 lambda t: 0.06 * (1 - 0.5 * t), 0.025, G, 0.02, HR3)
        T_relief([(s * (fx - 0.1) - 0.08, zl1 - 0.09), (s * (fx - 0.1), zl1 - 0.13), (s * (fx - 0.1) + 0.08, zl1 - 0.09)],
                 0.05, 0.03, G, 0.03, HR3)                                      # bow knot

    _mark("carving:centre")
    # ---- hoods over the lights: a shell between two scrolls, on the red band
    for xa, xb in LT["spans_x"]:
        xc = (xa + xb) / 2; zc_ = bz0 + 0.03
        for j in range(5):
            a = math.radians(20 + j * 35)
            T_relief([(xc, zc_), (xc + 0.22 * math.cos(a), zc_ + 0.2 * math.sin(a))], lambda t: 0.02 + 0.06 * t, 0.035, G, 0.03)
        for s in (-1, 1):
            T_scroll((xc + s * 0.12, zc_ + 0.01), (xc + s * 0.42, zc_ + 0.03), s * 0.06, 0.05, 0.06, 0, -s, 0.05, 0.04, G, 0.03)
    _mark("carving:hoods")
    # gilt rope along the red band's foot, a bead along its top
    xr = xb_ - 0.05; n_r = int(2 * xr / 0.16)
    for i in range(n_r):
        x0_ = -xr + 2 * xr * i / n_r
        T_relief([(x0_, bz0 - 0.035), (x0_ + 0.1, bz0 + 0.035)], 0.07, 0.035, G, 0.02, HR3)
    T_relief([(x, bz1) for x in urange(-xr, xr, 25)], 0.04, 0.035, G, 0.02)

    _mark("carving:rope")
    # ---- the upper counter: arms, crest, mantling, palms, trophies, rosettes, a gilt border under the open rail
    sz, srx, srz = RB["arms"]["z"], RB["arms"]["r"][0], RB["arms"]["r"][1]
    zc = sz + srz * 0.3                                                   # the chief's lower edge
    def oz(x, sg_): return sz + sg_ * srz * math.sqrt(max(0.0, 1 - (x / srx) ** 2))
    xch = srx * 0.95
    T_field(-xch, xch, lambda x: zc, lambda x: max(zc + 0.005, oz(x, 1) - 0.01), "RoyalBlue", 0.02, 0.015, 15)
    T_field(-srx * 0.98, srx * 0.98, lambda x: min(zc - 0.005, oz(x, -1) + 0.01), lambda x: zc, RB.get("pale2", "TrimIvory"),
            0.02, 0.015, 11)
    npal = 13; wpal = 2 * srx / npal
    FLAT = [(-1.0, -0.3), (1.0, -0.3), (1.0, 1.0), (-1.0, 1.0)]
    for i in range(0, npal, 2):                                        # 7 red pales on the white
        xm_ = -srx + wpal * (i + 0.5)
        T_relief([(xm_, oz(xm_, -1) + 0.03), (xm_, (oz(xm_, -1) + zc) / 2), (xm_, zc - 0.005)], wpal, 0.012, "RoyalRed", 0.035, FLAT)
    T_relief(oval(0, sz, srx, srz, 22), 0.1, 0.07, G, 0.02)
    T_relief(oval(0, sz, srx + 0.09, srz + 0.09, 22), 0.04, 0.04, G, 0.02)
    T_relief([(x, zc) for x in urange(-xch, xch, 9)], 0.03, 0.03, G, 0.035)
    for row_z, xs_ in ((0.08, (-0.3, -0.18, -0.06, 0.06, 0.18, 0.3)), (0.2, (-0.24, -0.12, 0.0, 0.12, 0.24)), (0.31, (-0.06, 0.06))):
        for x_ in xs_:
            sx_ = x_ * srx / 0.48
            S_star(tr_fn, OUT_T, tu(sx_, zc + row_z * srz / 0.62), zc + row_z * srz / 0.62, 0.042, 0.03, G, 0.035)
    _mark("carving:shield")
    # shell crest
    zs_ = sz + srz + 0.08
    for j in range(9):
        a = math.radians(14 + j * 19)
        T_relief([(0, zs_), (0.3 * math.cos(a), zs_ + 0.27 * math.sin(a))], lambda t: 0.025 + 0.055 * t, 0.045, G, 0.02)
    T_relief([(0.31 * math.cos(math.radians(a)), zs_ + 0.28 * math.sin(math.radians(a))) for a in range(8, 173, 12)], 0.035, 0.04, G, 0.02)
    T_ellip(0, zs_ - 0.02, 0.09, 0.05, 0.04, G, off=0.02)
    for s in (-1, 1):
        # mantling: C-scrolls off the shield's shoulders and foot, acanthus between
        T_scroll((s * 0.22, sz + srz - 0.02), (s * (srx + 0.34), sz + srz * 0.15), s * 0.16, 0.09, 0.12, 0, -s, 0.08, 0.06, G, 0.02)
        T_scroll((s * (srx + 0.12), sz - srz * 0.15), (s * 0.24, sz - srz - 0.12), -s * 0.15, 0.1, 0.07, s, 0, 0.07, 0.05, G, 0.02)
        for j in range(2):
            T_leaf((s * (srx + 0.08), sz + 0.08), (s * (srx + 0.42), sz + 0.25 - 0.25 * j), s * 0.04, 0.11, 0.035, G, 0.02)
        _mark("carving:mantling")
        # palm frond crossing under the shield
        st_ = qbez((-s * 0.25, sz - srz - 0.2), (s * (srx + 0.3), sz - srz * 0.75), (s * (srx + 0.5), sz + srz * 0.5), 11)
        T_relief(st_, lambda t: 0.04 * (1 - 0.6 * t), 0.035, G, 0.02)
        for i in range(3, 11, 2):
            t = i / 10; px_, pz_ = st_[i]; qx_, qz_ = st_[i - 1]
            dx_, dz_ = px_ - qx_, pz_ - qz_; L_ = math.hypot(dx_, dz_) or 1; dx_, dz_ = dx_ / L_, dz_ / L_
            ll = 0.2 * (1 - 0.45 * t)
            for k in (-1, 1):
                ca, sa = math.cos(math.radians(40)), math.sin(math.radians(40)) * k
                ex, ez = dx_ * ca - dz_ * sa, dx_ * sa + dz_ * ca
                T_relief([(px_, pz_), (px_ + ex * ll * 0.5, pz_ + ez * ll * 0.5), (px_ + ex * ll * 1.2, pz_ + ez * ll * 1.2)],
                         leaf_w(0.07), lambda t_: 0.025 * (1 - 0.5 * t_), G, 0.02, HR3)
        _mark("carving:palms")
        # trophy of arms: two crossed flags on staffs with spear heads, a gun across, shot, a ribbon at the crossing
        trx, tz = s * RB["trophy"]["x"], RB["trophy"].get("z", sz)
        for k in (-1, 1):
            a0 = (trx - k * 0.42, tz - 0.6); a1 = (trx + k * 0.42, tz + 0.6)
            T_limb([a0, a1], [0.024, 0.02], G, 0.02)
            T_leaf((a1[0], a1[1] - 0.02), (a1[0] + k * 0.07, a1[1] + 0.13), 0.0, 0.06, 0.03, G, 0.02)
            fx0, fx1 = sorted((a1[0], a1[0] - k * 0.46))                    # the flag: a thin waving sheet
            def ftop(x, a1=a1, k=k):
                t = abs(x - a1[0]) / 0.46
                return a1[1] - 0.04 + 0.035 * math.sin(2.5 * math.pi * t) - 0.06 * t + k * 0.03
            T_field(fx0, fx1, lambda x, f=ftop, a1=a1: f(x) - 0.27 + 0.05 * abs(x - a1[0]) / 0.46, ftop, G,
                    0.02 + 0.012 * (k + 1), 0.02, 9)
        T_limb([(trx - s * 0.5, tz - 0.32), (trx + s * 0.5, tz - 0.27)], [0.075, 0.055], G, 0.04)
        T_ellip(trx + s * 0.5, tz - 0.27, 0.02, 0.07, 0.06, G, off=0.04)
        T_ellip(trx - s * 0.55, tz - 0.32, 0.05, 0.05, 0.05, G, off=0.04)
        for bx, bz_ in ((-0.08, -0.52), (0.08, -0.52), (0.0, -0.42)):
            T_ellip(trx + bx, tz + bz_ - 0.02, 0.06, 0.06, 0.05, G, off=0.02, u=8, v=5)
        for k in (-1, 1):
            T_ellip(trx + k * 0.07, tz + 0.02, 0.07, 0.04, 0.035, G, ang=k * 25, off=0.05, u=8, v=4)
        _mark("carving:trophy")
        # rosette
        rx_, rz_ = s * RB["rosette"][0], RB["rosette"][1]
        for j in range(8):
            a = 2 * math.pi * j / 8
            T_ellip(rx_ + 0.075 * math.cos(a), rz_ + 0.075 * math.sin(a), 0.065, 0.035, 0.03, G, ang=math.degrees(a), off=0.02, u=6, v=4)
        T_ellip(rx_, rz_, 0.05, 0.05, 0.045, G, off=0.03, u=8, v=5)
    _mark("carving:rosette")
    # gilt border under the open rail
    xwp = hbw(13.4) * EDGE
    T_relief([(x, z_wall(x) - 0.05) for x in urange(-xwp + 0.12, xwp - 0.12, 23)], 0.1, 0.08, FRM, 0.0)
    T_relief([(x, z_wall(x) - 0.15) for x in urange(-xwp + 0.15, xwp - 0.15, 23)], 0.035, 0.04, FRM, 0.0)
    _mark("carving:border")
    # terms at the corners of the upper counter (on the side timbers' inner edge)
    TM = RB.get("terms")
    if TM:
        z0t, z1t = TM["z"]
        for s in (-1, 1):
            xa_, xb_t = s * (xwp - TM["x"][0]), s * (xwp - TM["x"][1])
            zmid = (z0t + z1t) / 2
            pier(tr_fn, OUT_T, tu(min(xa_, xb_t), zmid), tu(max(xa_, xb_t), zmid), z0t, z1t, "term", G)

    _mark("carving:terms")
    # ---- centre panel of the open taffrail: a star in a sunburst, gilt frame, scrolls rising over the cap, a shell
    TP_ = RB.get("taff_panel")
    if TP_:
        pw_ = TP_["w"] / 2
        p0z = z_wall(0) - 0.03; p1z = ztop_t(0) - 0.06
        T_slab(-pw_, pw_, p0z, p1z, -0.05, 0.08, "HullBlack")
        pc = (p0z + p1z) / 2
        for zz in (p0z + 0.03, p1z - 0.03):
            T_relief([(x, zz) for x in urange(-pw_, pw_, 9)], 0.04, 0.04, G, 0.03)
        for s in (-1, 1):
            T_relief([(s * (pw_ - 0.02), z) for z in urange(p0z + 0.03, p1z - 0.03, 4)], 0.04, 0.04, G, 0.03)
        S_star(tr_fn, OUT_T, tu(0, pc), pc, 0.12, 0.05, G, 0.03)
        for j in range(16):
            a = 2 * math.pi * (j + 0.5) / 16; r1 = 0.26 if j % 2 == 0 else 0.2
            T_relief([(0.14 * math.cos(a), pc + 0.14 * math.sin(a)), (r1 * math.cos(a), pc + r1 * math.sin(a))],
                     lambda t: 0.04 * (1 - t) + 0.006, 0.03, G, 0.03)
        for s in (-1, 1):
            T_scroll((s * pw_, p0z + 0.06), (s * (pw_ - 0.22), p1z + 0.26), s * 0.14, 0.08, 0.07, 0, s, 0.07, 0.05, G, 0.03)
            T_leaf((s * (pw_ - 0.05), p1z), (s * (pw_ + 0.22), p1z + 0.14), s * 0.03, 0.09, 0.03, G, 0.03)
        zt_ = ztop_t(0) + 0.1
        for j in range(7):
            a = math.radians(20 + j * 23.3)
            T_relief([(0, zt_), (0.22 * math.cos(a), zt_ + 0.2 * math.sin(a))], lambda t: 0.02 + 0.05 * t, 0.04, G, 0.0)
        T_relief([(0.23 * math.cos(math.radians(a)), zt_ + 0.21 * math.sin(math.radians(a))) for a in range(15, 166, 15)], 0.035, 0.035, G, 0.0)
    _mark("carving")

    # ---- the stern walk: a floor on gilt consoles, a balustrade round it, the name on a plaque at its centre
    WK = RB.get("walk")
    if WK:
        zf, D_, th_, hr_ = WK["z"], WK["depth"], WK.get("thick", 0.14), WK.get("rail_h", 0.75)
        ue = EDGE
        def wdep(u): return D_ * (0.35 + 0.65 * math.sqrt(max(0.0, 1 - (abs(u) / ue) ** 6)))
        def W_fn(u, z):
            p = tr_fn(u, zf)
            return Vector((p.x, p.y + wdep(u), zb(z)))
        OUT_W = Vector((0, 1, 0))
        UW = urange(-ue, ue, 17)
        def inner(u, z):
            p = tr_fn(u, zf)
            return Vector((p.x, p.y - 0.06, zb(z)))
        loft_sheet([[inner(u, zf - th_), inner(u, zf), W_fn(u, zf), W_fn(u, zf - th_)] for u in UW], "HullBlack")
        loft_sheet([[inner(u, zf), inner(u, zf + 0.025), W_fn(u, zf + 0.025) - Vector((0, 0.02, 0)), W_fn(u, zf) - Vector((0, 0.02, 0))]
                    for u in UW], "Deck")
        def hrail(pts, w, h, mat):
            P, S, N = [], [], []
            for i, p in enumerate(pts):
                t = (pts[min(i + 1, len(pts) - 1)] - pts[max(i - 1, 0)]); t.z = 0; t.normalize()
                P.append(p); S.append(Vector((0, 0, 1))); N.append(Vector((t.y, -t.x, 0)))
            sweep_prof(P, S, N, [(-h / 2, -w / 2), (h / 2, -w / 2), (h / 2, w / 2), (-h / 2, w / 2)], mat)
        RAIL_M = WK.get("rail_mat", FRM)
        for zz, w_, h_, m_ in ((zf + 0.06, 0.1, 0.08, RAIL_M), (zf + hr_, 0.15, 0.07, RAIL_M)):
            hrail([inner(-ue, zz)] + [W_fn(u, zz) for u in UW] + [inner(ue, zz)], w_, h_, m_)
        dmerge(tube_path([W_fn(u, zf - 0.03) + Vector((0, 0.015, 0)) for u in UW], 0.03, 6), G)          # fascia beads
        dmerge(tube_path([W_fn(u, zf - th_ + 0.02) + Vector((0, 0.01, 0)) for u in UW], 0.025, 5), G)
        # balusters along the edge, a gap for the plaque
        PQ = WK.get("plaque"); pqw = PQ["w"] / 2 if PQ else 0.0
        fine_u = urange(-ue, ue, 400); pts_ = [W_fn(u, zf) for u in fine_u]
        acc = 0.0; nxt = WK.get("pitch", 0.2) * 0.5
        for i in range(1, len(fine_u)):
            acc += (pts_[i] - pts_[i - 1]).length
            if acc < nxt: continue
            nxt += WK.get("pitch", 0.2)
            if abs(pts_[i].x) < pqw + 0.08: continue
            bal = spar_bm(hr_ - 0.135, [0.035, 0.055, 0.03, 0.05, 0.028], segs=5, start=0)
            bal.transform(Matrix.Translation(pts_[i] + Vector((0, -0.01, 0.1)))); dmerge(bal, WK.get("baluster_mat", "RoyalRed"))
        for s in (-1, 1):                                                    # end posts with a vase
            pe = (W_fn(s * ue, zf) + inner(s * ue, zf)) / 2 + Vector((0, 0.05, 0))
            post_ = spar_bm(hr_ + 0.05, [0.07, 0.07, 0.06, 0.07], segs=8, start=0)
            post_.transform(Matrix.Translation(pe)); dmerge(post_, RAIL_M)
            vase = spar_bm(0.42, [0.05, 0.1, 0.12, 0.07, 0.04, 0.06, 0.01], segs=8, start=0)
            vase.transform(Matrix.Translation(pe + Vector((0, 0, hr_ + 0.05)))); dmerge(vase, G)
        if PQ:
            kq = 1.0 / hbw(zf)
            pz0, pz1 = zf + 0.12, zf + hr_ - 0.05
            slab(W_fn, OUT_W, urange(-pqw * kq, pqw * kq, 9), pz0, pz1, -0.03, 0.06, PQ.get("field", "PortBlack"))
        _mark("walk")
        if PQ:
            pm = (pz0 + pz1) / 2
            for zz in (pz0 + 0.02, pz1 - 0.02):
                relief(W_fn, OUT_W, [(u, zz) for u in urange(-pqw * kq, pqw * kq, 9)], 0.04, 0.04, G, 0.03)
            for s in (-1, 1):                                                # scroll ends of the plaque
                pth = scroll_path((s * pqw, pz0 + 0.02), (s * pqw, pz1 - 0.02), s * 0.16, 0.07, 0.08, s, -s)
                relief(W_fn, OUT_W, [(x_ * kq, z_) for x_, z_ in pth], taper_w(0.06), 0.045, G, 0.03)
            p_, T_, U_, N_ = S_frame(W_fn, OUT_W, 0.0, pm, 0.03)
            bm_ = text_bm(PQ["text"], PQ.get("size", 0.22), 0.025, True)
            M_ = Matrix((-T_, U_, N_)).transposed().to_4x4(); M_.translation = p_
            bm_.transform(M_); dmerge(bm_, G, recalc=False)
        for x_ in WK.get("consoles_x", []):                                  # gilt consoles under the floor
            u = x_ / hbw(zf)
            top_ = W_fn(u, zf - th_) - Vector((0, wdep(u) * 0.25, 0.01))
            bot_ = inner(u, zf - th_ - WK.get("console_h", 0.6)) + Vector((0, 0.08, 0))
            mid_ = Vector((top_.x, (top_.y + bot_.y) / 2 - 0.05, (top_.z + bot_.z) / 2))
            dmerge(tube_path([top_, top_.lerp(mid_, 0.5) + Vector((0, 0.06, 0)), mid_, mid_.lerp(bot_, 0.5) - Vector((0, 0.06, 0)), bot_], 0.055, 5), G)
            blob(bot_ + Vector((0, 0.04, -0.02)), 0.07, 0.06, 0.07, G, 6, 4)
            blob(top_ + Vector((0, 0.04, -0.06)), 0.06, 0.06, 0.06, G, 6, 4)
        _mark("walk_carving")

_mark("carving")
# ensign staff on the taffrail
SS = SF.get("staff")
if SS:
    u = 0.0; zr = ztop_t(u)
    base = spt(tr_fn, OUT_T, u, zr - 0.6, -0.35)
    rk = math.radians(SS.get("rake", 6.0))
    d = Vector((0, math.sin(rk), math.cos(rk)))
    st = spar_bm(SS["h"] + 0.6, [SS["r"] * 1.1, SS["r"], SS["r"] * 0.65], segs=10, start=0)
    st.transform(Matrix.Translation(base) @ d.to_track_quat("Z", "Y").to_matrix().to_4x4())
    dmerge(st, SS.get("mat", "DarkWood"))
    top = base + d * (SS["h"] + 0.6)
    blob(top + d * 0.05, SS["r"] * 1.5, SS["r"] * 1.5, SS["r"] * 1.2, FRM, 10, 6)          # truck
    cl = base + d * (0.6 + 0.12)                                                       # clamp on the rail
    add_box(db, duv, cl, Vector((1, 0, 0)), Vector((0, 1, 0)), Vector((0, 0, 1)), 0.34, 0.3, 0.1, DM[FRM], 2.0)


_mark("staff")
def lantern(c, r, h, mat=None, sides=6):
    """Stern lantern: a glazed prism (sides panes), gilt corner posts, base and drip, domed crown with spikes and a ball.
    c = the centre of the glass."""
    m = mat or FRM
    g = spar_bm(h, [r * 0.92, r, r, r * 0.95], segs=sides, start=-h / 2)
    g.transform(Matrix.Translation(c)); dmerge(g, GLASS)
    for k in range(sides):
        a = 2 * math.pi * k / sides
        p = Vector((c.x + r * 1.03 * math.cos(a), c.y + r * 1.03 * math.sin(a), c.z))
        add_box(db, duv, p, Vector((math.cos(a), math.sin(a), 0)), Vector((-math.sin(a), math.cos(a), 0)), Vector((0, 0, 1)),
                0.05, 0.05, h + 0.04, DM[m], 2.0)
    for zz, rr, hh in ((c.z - h / 2 - 0.05, r * 1.12, 0.1), (c.z + h / 2 + 0.04, r * 1.15, 0.08), (c.z, r * 1.04, 0.03)):
        ring_ = spar_bm(hh, [rr, rr], segs=sides * 2, start=-hh / 2)
        ring_.transform(Matrix.Translation((c.x, c.y, zz))); dmerge(ring_, m)
    drip = spar_bm(r * 0.9, [r * 1.05, r * 0.7, r * 0.3, r * 0.06], segs=sides * 2, start=0)
    drip.transform(Matrix.Translation((c.x, c.y, c.z - h / 2 - 0.1)) @ Matrix.Rotation(math.pi, 4, "X")); dmerge(drip, m)
    dome = spar_bm(r * 1.1, [r * 1.1, r * 0.95, r * 0.6, r * 0.2, r * 0.05], segs=sides * 2, start=0)
    dome.transform(Matrix.Translation((c.x, c.y, c.z + h / 2 + 0.08))); dmerge(dome, m)
    for k in range(sides):                                                     # crown spikes on the dome's rim
        a = 2 * math.pi * (k + 0.5) / sides
        p = Vector((c.x + r * 1.1 * math.cos(a), c.y + r * 1.1 * math.sin(a), c.z + h / 2 + 0.1))
        sp = spar_bm(r * 0.55, [0.03, 0.012], segs=4, start=0); sp.transform(Matrix.Translation(p)); dmerge(sp, m)
    blob((c.x, c.y, c.z + h / 2 + 0.1 + r * 1.2), r * 0.18, r * 0.18, r * 0.22, m, 8, 5)


LN = SF.get("lanterns")
if LN:
    for L_ in LN:
        x = L_["x"]; u = tu(x, zT); zr = ztop_t(u)
        rail_p = spt(tr_fn, OUT_T, u, zr - 0.03, -0.1)
        r, h = L_.get("r", 0.3), L_.get("h", 0.75)
        if L_.get("aft"):                       # on an iron crane reaching aft over the taffrail
            c = Vector((rail_p.x, rail_p.y + L_["aft"], zb(L_["z"])))
            top = c + Vector((0, 0, h / 2 + r * 1.6 + 0.25))
            crane = [rail_p + Vector((0, 0, 0.05)), rail_p + Vector((0, 0.2, 0.45)),
                     rail_p + Vector((0, L_["aft"] * 0.6, top.z - rail_p.z + 0.1)), Vector((c.x, c.y, top.z + 0.05))]
            dmerge(tube_path(crane, 0.035, 6), "Iron")
            dmerge(tube_path([crane[0], rail_p + Vector((0, L_["aft"] * 0.45, 0.3)), crane[2]], 0.025, 5), "Iron")  # stay
            dmerge(tube_path([Vector((c.x, c.y, top.z + 0.05)), Vector((c.x, c.y, top.z - 0.25))], 0.02, 5), "Iron")
        else:                                   # on a tall post (stanchion) standing on the rail
            post_h = L_.get("post", 1.2)
            c = Vector((rail_p.x, rail_p.y, rail_p.z + post_h + h / 2 + 0.15))
            pst = spar_bm(post_h, [0.07, 0.05, 0.06, 0.045], segs=8, start=0)
            pst.transform(Matrix.Translation(rail_p)); dmerge(pst, L_.get("post_mat", "Iron"))
            for k in range(4):                  # bracket arms under the lantern's base
                a = math.pi / 2 * k
                dmerge(tube_path([Vector((c.x, c.y, c.z - h / 2 - 0.4)),
                                  Vector((c.x + r * 0.9 * math.cos(a), c.y + r * 0.9 * math.sin(a), c.z - h / 2 - 0.08))], 0.02, 4), "Iron")
        lantern(c, r, h, None, L_.get("sides", 6))


_mark("lanterns")
# ------------------------------------------------------------------ quarter galleries
QF = SF.get("quarter")
if QF:
    for s in (-1, 1):
        fn = q_fn_for(s); OUT_Q = Vector((s, 0.3, 0))
        for z0, z1 in qg["tiers"]:
            sp_ = [tuple(sp) for sp in QF["lights"]]
            sash_lights(fn, OUT_Q, sp_, z0 + 0.12, z1 - 0.1, QF["panes"], QF.get("pier_kind", "fluted"))
            moulding(fn, OUT_Q, urange(0.04, 1.0, NR(17)), z0 + 0.02, "sill", FRM)
            moulding(fn, OUT_Q, urange(0.06, 1.0, NR(17)), z1 + 0.04, "cornice", FRM)
            slab(fn, OUT_Q, urange(0.05, 1.0, NR(17)), z0 + 0.05, z1, 0.0, 0.015, "HullBlack")
        # carved band between the gallery's bottom and the sill: S-scrolls in relief on a dark band
        zt0 = qg["tiers"][0][0]
        zband = (qz0 + zt0) / 2
        bh_ = min(0.14, (zt0 - qz0) * 0.3)
        if QF.get("band_zh"): zband, bh_ = QF["band_zh"]                # (fine.quarter.band_zh: its own height)
        slab(fn, OUT_Q, urange(0.04, 1.0, NR(17)), zband - bh_, zband + bh_, 0.0, 0.02, QF.get("band", "HullBlack"))
        moulding(fn, OUT_Q, urange(0.04, 1.0, NR(17)), zband - bh_ - 0.06, "band", FRM)
        if LODT: _mark("galleries")
        QLEN = arc_len(fn, 0.1, 0.95, zband) / 0.85             # metres per unit of u
        if QF.get("band_carving") == "festoon":                 # laurel swags between rosettes
            for i in range(4):
                ua, ub = 0.12 + 0.21 * i, 0.12 + 0.21 * (i + 1)
                pth = qbez((ua * QLEN, zband + bh_ * 0.45), ((ua + ub) / 2 * QLEN, zband - bh_ * 1.1), (ub * QLEN, zband + bh_ * 0.45), 6)
                relief(fn, OUT_Q, [(x_ / QLEN, z_) for x_, z_ in pth], lambda t: 0.03 + 0.05 * math.sin(math.pi * t), 0.035, CARV, 0.02)
            for i in range(5):                                  # knots where the swags hang
                relief(fn, OUT_Q, [(0.12 + 0.21 * i, zband + bh_ * 0.8), (0.12 + 0.21 * i, zband + bh_ * 0.1)], 0.06, 0.04, CARV, 0.02)
        else:
          for i in range(4):
            ua, ub = 0.12 + 0.21 * i, 0.12 + 0.21 * (i + 1)
            up = 1 if i % 2 == 0 else -1
            pth = scroll_path((ua * QLEN, zband - up * bh_ * 0.5), (ub * QLEN, zband + up * bh_ * 0.45), up * bh_ * 0.5,
                              bh_ * 0.3, bh_ * 0.4, 0, -up)
            relief(fn, OUT_Q, [(x_ / QLEN, z_) for x_, z_ in pth], taper_w(0.045), 0.035, CARV, 0.02)
        # roof: fish scales over the dome, a gilt ridge
        if QF.get("roof") == "scales":
            nrow = 5
            for j in range(nrow):
                zz = qz1 + 0.05 + (DOME * 0.85) * j / nrow
                g = math.sqrt(max(0.05, 1 - ((zz - qz1) / DOME) ** 2))
                nu = max(4, int(11 * g))
                for i in range(nu):
                    uu = 0.1 + 0.86 * (i + 0.5 * (j % 2)) / nu
                    if uu > 0.98: continue
                    p = spt(fn, OUT_Q, uu, zz, 0.0)
                    nn = nrm_at(fn, OUT_Q, uu, zz)
                    tt = (fn(uu + 1e-3, zz) - fn(uu - 1e-3, zz)).normalized()
                    up_ = nn.cross(tt).normalized()
                    if up_.z < 0: up_ = -up_
                    w_ = arc_len(fn, 0.1, 0.96, zz) / nu * 0.55
                    ellip(p - up_ * 0.03, (tt, up_, nn), (w_, 0.08, 0.035), CARV, 6, 3)
            relief(fn, OUT_Q, [(u, qz1 + DOME * 0.9) for u in urange(0.12, 0.97, 12)], 0.06, 0.05, FRM, 0.0)
        elif QF.get("roof") == "ribbed":                        # gilt ribs over the dome, a bead at the eaves and the crown
            for i in range(6):
                uu = 0.16 + 0.78 * i / 5
                relief(fn, OUT_Q, [(uu, qz1 + 0.04 + DOME * 0.86 * j / 4) for j in range(5)],
                       lambda t: 0.08 * (1 - 0.6 * t), 0.045, CARV, 0.0)
            relief(fn, OUT_Q, [(u, qz1 + 0.05) for u in urange(0.1, 0.98, 9)], 0.07, 0.05, CARV, 0.0)
            relief(fn, OUT_Q, [(u, qz1 + DOME * 0.9) for u in urange(0.12, 0.97, 12)], 0.06, 0.05, FRM, 0.0)
        # drop: a bell hanging under the gallery, acanthus leaves round it (or gadroons), a pendant at its point
        if QF.get("drop") in ("acanthus", "pendant"):
            H = QF.get("drop_h", 0.6); zb0 = qz0 - 0.02
            yc = fn(0.55, qz0).y
            def bell_fn(u, z, fn=fn, s=s):
                t = min(1.0, max(0.0, (zb0 - z) / H))
                p = fn(u, qz0)
                y = yc + (p.y - yc) * (1 - 0.55 * t)
                pxq = y / SK + X_MID_PX
                xh = s * (hull_hb(pxq, min(zb0 - H * t, top_z(pxq) - 0.05)) - 0.03)
                r = max(0.0, math.cos(t * math.pi / 2)) ** 0.7
                return Vector((xh + (p.x - xh) * min(1.0, r), y, zb(zb0 - H * t)))
            zs_ = urange(zb0, zb0 - H, NR(9))
            cols = []
            for u in urange(0.06, 0.99, NR(14)):
                outer_ = [bell_fn(u, z) for z in zs_]
                inner_ = [Vector((p.x - s * 0.3, p.y, p.z)) for p in outer_]
                cols.append(outer_ + inner_[::-1])
            loft_sheet(cols, QF.get("drop_material", CARV))
            if QF["drop"] == "pendant":                          # gadroons down the bell, a bead round its top
                for i in range(7):
                    uu = 0.14 + 0.78 * i / 6
                    relief(bell_fn, OUT_Q, [(uu, zb0 - 0.04), (0.55 + (uu - 0.55) * 0.85, zb0 - H * 0.4), (0.55 + (uu - 0.55) * 0.55, zb0 - H * 0.78)],
                           lambda t: 0.08 * (1 - 0.5 * t), 0.045, CARV, 0.0)
                relief(bell_fn, OUT_Q, [(u, zb0 - 0.05) for u in urange(0.08, 0.97, 12)], 0.06, 0.05, CARV, 0.0)
                pf = bell_fn(0.55, zb0 - H * 0.98)
                pend = spar_bm(0.75, [0.13, 0.09, 0.05, 0.1, 0.11, 0.06, 0.03, 0.06, 0.02, 0.003], segs=NR(10), start=0)
                pend.transform(Matrix.Translation(pf + Vector((0, 0, 0.06))) @ Matrix.Rotation(math.pi, 4, "X"))
                dmerge(pend, CARV)
            if QF["drop"] == "acanthus":
                for i in range(10):                                  # acanthus leaves, tips curling out
                    uu = 0.12 + 0.82 * i / 9
                    relief(bell_fn, OUT_Q, [(uu, zb0 - 0.03), (uu + 0.005 * (i - 4.5), zb0 - H * 0.3), (0.55 + (uu - 0.55) * 0.75, zb0 - H * 0.55)],
                           leaf_w(0.11), lambda t: 0.03 + 0.05 * t, CARV, 0.0, HR3)
                for j in range(2):                                   # scale rows lower down
                    zz = zb0 - H * (0.68 + 0.13 * j)
                    for i in range(7 - 2 * j):
                        uu = 0.3 + 0.5 * (i + 0.5) / (7 - 2 * j)
                        p = spt(bell_fn, OUT_Q, uu, zz, 0.0); nn = nrm_at(bell_fn, OUT_Q, uu, zz)
                        ellip(p, (Vector((0, 1, 0)), Vector((0, 0, 1)), nn), (0.05, 0.04, 0.025), CARV, 6, 3)
                pf = bell_fn(0.55, zb0 - H * 0.98)
                pend = spar_bm(0.4, [0.1, 0.075, 0.04, 0.065, 0.025, 0.004], segs=10, start=0)
                pend.transform(Matrix.Translation(pf + Vector((0, 0, 0.06))) @ Matrix.Rotation(math.pi, 4, "X"))
                dmerge(pend, CARV)
        # carved bracket at the gallery's forward end: an S-scroll from the band down onto the side
        fwd = fn(0.05, qz0 - 0.1)
        QL2 = arc_len(fn, 0.0, 0.3, qz0 + 0.3) / 0.3
        pth = scroll_path((0.05 * QL2, qz1 - 0.05), (0.02 * QL2, qz0 - 0.35), 0.12, 0.08, 0.1, 1, -1)
        relief(fn, OUT_Q, [(max(0.0, x_ / QL2), z_) for x_, z_ in pth], taper_w(0.1), 0.07, CARV, 0.0)
        # knob on the roof
        pt_ = fn(0.55, qz1 + DOME * 0.97)
        if QF.get("finial") == "vase":                          # an urn with a flame
            tb_ = spar_bm(0.7, [0.07, 0.12, 0.15, 0.1, 0.05, 0.08, 0.06, 0.03, 0.005], segs=NR(10), start=0)
        else:
            tb_ = spar_bm(0.35, [0.1, 0.07, 0.09, 0.04, 0.01], segs=10, start=0)
        tb_.transform(Matrix.Translation(pt_ + Vector((-s * 0.06, 0, -0.04)))); dmerge(tb_, CARV)
        if LODT: _mark("gallery_carving")

_mark("galleries")
# ------------------------------------------------------------------ rudder chains, gudgeons
RC = SF.get("chains")
if RC:
    for s in (-1, 1):
        a = spt(tr_fn, OUT_T, s * 0.88, RC["from_z"], 0.06)
        b = Vector((0, yb(SN["post_px_x"]) + RC.get("aft", 0.7), zb(RC["to_z"])))
        n_ = NR(22); sag = RC.get("sag", 0.6)
        pts = [a.lerp(b, i / (n_ - 1)) - Vector((0, 0, sag * math.sin(math.pi * i / (n_ - 1)))) for i in range(n_)]
        for i in range(n_ - 1):                                    # links: alternating flat rings
            c = (pts[i] + pts[i + 1]) / 2; d = (pts[i + 1] - pts[i])
            L = d.length; d.normalize()
            side = d.cross(Vector((0, 0, 1)) if abs(d.z) < 0.9 else Vector((1, 0, 0))).normalized()
            if i % 2: side = d.cross(side).normalized()
            lk = [c + d * (L * 0.62 * math.cos(2 * math.pi * k / 6)) + side * (0.045 * math.sin(2 * math.pi * k / 6)) for k in range(7)]
            dmerge(tube_path(lk, 0.014, 4), "Iron")
        blob(a, 0.05, 0.05, 0.05, "Iron", 6, 4)
GU = SF.get("gudgeons")
if GU:
    # gudgeon straps: iron bands from the stern post forward along the hull, either side, at the pintles' heights
    ppx = SN["post_px_x"]
    for zg in GU:
        for s in (-1, 1):
            pts = [Vector((s * (hull_hb(ppx - 28 + 28 * i / 5, zg) + 0.03), yb(ppx - 28 + 28 * i / 5), zb(zg))) for i in range(6)]
            pts.append(Vector((s * 0.25, yb(ppx) + 0.12, zb(zg))))
            dmerge(tube_path(pts, 0.04, 4), "Iron")
_mark("chains")
if LOD_RANGES:                       # fine.lod: which faces the LOD copies leave out (build_ship.py, the LODs)
    _ld = db.faces.layers.int.get("lod_drop") or db.faces.layers.int.new("lod_drop")
    db.faces.ensure_lookup_table()
    for _a, _b, _lv in LOD_RANGES:
        for _f in db.faces[_a:_b]: _f[_ld] = _lv
    _tl = [(len(_f.verts) - 2, _f[_ld]) for _f in db.faces[_tri0:]]
    print(f"[stern-fine] LOD tags: LOD0 {sum(t for t, _ in _tl)} tris, kept for LOD1 {sum(t for t, v in _tl if v != 1)}, "
          f"for LOD2 {sum(t for t, v in _tl if v == 0)} (before decimation)")
_lay = db.faces.layers.int.get("nobevel") or db.faces.layers.int.new("nobevel")
db.faces.ensure_lookup_table()
for _f in db.faces[_tri0:]: _f[_lay] = 1
print(f"[stern-fine] {CK or 'no carving'}: {sum(int(t.split()[-1]) for t in TRI_LOG)} tris (before LOD; not bevelled): " + ", ".join(TRI_LOG))
