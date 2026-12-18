"""Deck props: what a crew leaves about on the open decks - sacks, crates, buckets, casks, shot piles, rope coils,
rolled canvas, sea chests, swabs. Run by build_ship.py inside its own namespace (P, MATS, material, deck_kz, ...),
after every fitting exists: each group is placed at random (seeded per ship, `props.seed`), dropped onto the deck
by a ray from above, and kept only if it touches nothing already built (guns, gratings, masts, the side...).

params: "props": {"seed": 7, "groups": 80, "zones": {"well"|"fore"|"aft": {kind: weight}}}
"""
import random
from mathutils.bvhtree import BVHTree

PR = P.get("props")
if PR:
    tp0 = time.time()
    rng = random.Random(PR.get("seed", 1))
    for mn, tex, tint, kw in (("PropSack", "Sail.002", (0.74, 0.6, 0.42), {"rough": 0.97}),
                              ("PropCanvas", "Sail.002", (0.9, 0.86, 0.74), {"rough": 0.95}),
                              ("PropRope", "Rope_02", (0.8, 0.7, 0.55), {}),
                              ("PropWood", "BarrelWood_01", (1.15, 1.1, 1.05), {}),
                              ("PropDarkWood", "WoodDark", (0.9, 0.85, 0.8), {}),
                              ("CaskWood", "BarrelWood_02", (1.0, 1.0, 1.0), {}),
                              ("CaskWoodDark", "BarrelWood_02", (0.68, 0.6, 0.52), {}),
                              ("CaskWoodGrey", "BarrelWood_01", (0.85, 0.85, 0.82), {}),
                              ("CaskHoop", "BarrelMetal_01", (1.0, 1.0, 1.0), {"rough": 0.5, "metal": 0.4})):
        if mn not in MATS: material(mn, tex, tint, **kw)
    if "PropWater" not in MATS: material("PropWater", color=(0.03, 0.045, 0.05), rough=0.05)
    PM = ["PropSack", "PropCanvas", "PropRope", "PropWood", "PropDarkWood", "CaskWood", "CaskHoop", "Iron", "PropWater",
          "CaskWoodDark", "CaskWoodGrey"]
    PI = {n: i for i, n in enumerate(PM)}
    Xa, Ya, Za = Vector((1, 0, 0)), Vector((0, 1, 0)), Vector((0, 0, 1))

    def nbm():
        b = bmesh.new(); b.loops.layers.uv.new(); return b
    def put(dst, src, mat=None, M_=None):
        if M_ is not None: src.transform(M_)
        if mat is not None:
            for f in src.faces: f.material_index = PI[mat]
        me = bpy.data.meshes.new("tmp"); src.to_mesh(me); src.free(); dst.from_mesh(me); bpy.data.meshes.remove(me)
    def pbox(b, c, sx, sy, sz, mat, yaw=0.0):
        R = Matrix.Rotation(yaw, 3, "Z")
        add_box(b, b.loops.layers.uv.active, Vector(c), R @ Xa, R @ Ya, Za, sx, sy, sz, PI[mat], 1.0)
    def ellipsoid(b, c, sx, sy, sz, mat, u=10, v=6, flat=0.7, M_=None):
        t = nbm(); bmesh.ops.create_uvsphere(t, u_segments=u, v_segments=v, radius=1.0)
        for vv in t.verts:
            x, y, z = vv.co
            z = max(z, -flat)                                      # resting on the ground: flattened underneath
            vv.co = Vector((x * sx * (1 + 0.06 * rng.uniform(-1, 1)), y * sy, (z + flat) * sz))
        put(b, t, mat, (M_ or Matrix()) @ Matrix.Translation(Vector(c)))
    def roundbar(b, c, r, h, mat, axis="Z", segs=10, prof=None):
        t = spar_bm(h, prof or [r, r], segs=segs, start=0)
        rot = Matrix() if axis == "Z" else Matrix.Rotation(math.pi / 2, 4, "Y" if axis == "X" else "X")
        put(b, t, mat, Matrix.Translation(Vector(c)) @ rot)

    # ---- the props, built around the origin with their base at z = 0; each returns its footprint radius
    def sack(b, c=(0, 0, 0), yaw=0.0):
        sx, sy, sz = rng.uniform(0.3, 0.4), rng.uniform(0.2, 0.26), rng.uniform(0.15, 0.2)
        M_ = Matrix.Translation(Vector(c)) @ Matrix.Rotation(yaw, 4, "Z")
        ellipsoid(b, (0, 0, 0), sx, sy, sz, "PropSack", M_=M_)
        t = spar_bm(0.14, [0.07, 0.04], segs=8, start=0)          # the tied neck
        put(b, t, "PropSack", M_ @ Matrix.Translation((sx * 0.92, 0, sz * 0.75)) @ Matrix.Rotation(math.pi / 2, 4, "Y"))
        return sx
    def sacks(b):
        n = rng.randint(2, 6); r = 0.0
        for k in range(n):
            layer = 0 if k < 4 else 1
            cx = (k % 2) * 0.48 - 0.24 + rng.uniform(-0.05, 0.05); cy = ((k % 4) // 2) * 0.62 - 0.31
            if layer: cx, cy = rng.uniform(-0.15, 0.15), rng.uniform(-0.2, 0.2)
            sack(b, (cx, cy, layer * 0.27), rng.uniform(-0.4, 0.4) + (math.pi / 2 if layer else 0))
            r = max(r, math.hypot(cx, cy) + 0.42)
        return r
    def crate(b, c=(0, 0, 0), yaw=0.0, size=None):
        w, d, h = size or (rng.uniform(0.6, 0.95), rng.uniform(0.45, 0.7), rng.uniform(0.4, 0.62))
        x0, y0, z0 = c
        pbox(b, (x0, y0, z0 + h / 2), w, d, h, "PropWood", yaw)
        R = Matrix.Rotation(yaw, 3, "Z")
        for sx_ in (-1, 1):                                        # corner battens and the lid's frame
            for sy_ in (-1, 1):
                p = Vector((x0, y0, 0)) + R @ Vector((sx_ * (w / 2 - 0.02), sy_ * (d / 2 - 0.02), 0))
                pbox(b, (p.x, p.y, z0 + h / 2), 0.07, 0.07, h + 0.01, "PropDarkWood", yaw)
        for sy_ in (-1, 1):
            p = Vector((x0, y0, 0)) + R @ Vector((0, sy_ * (d / 2 - 0.02), 0))
            pbox(b, (p.x, p.y, z0 + h - 0.03), w, 0.07, 0.07, "PropDarkWood", yaw)
            pbox(b, (p.x, p.y, z0 + 0.04), w, 0.07, 0.07, "PropDarkWood", yaw)
        return max(w, d) / 2 + 0.05, h
    def crates(b):
        n = rng.randint(1, 3); r = 0.0
        r0, h0 = crate(b, (0, 0, 0), rng.choice((0, math.pi / 2)) + rng.uniform(-0.1, 0.1))
        r = r0
        if n >= 2: r = max(r, crate(b, (r0 * 1.9, rng.uniform(-0.1, 0.1), 0), rng.uniform(-0.25, 0.25))[0] + r0 * 1.9)
        if n == 3: crate(b, (rng.uniform(-0.08, 0.08), 0, h0), rng.uniform(-0.3, 0.3), (0.55, 0.42, 0.38))
        return r
    def bucket(b, c=(0, 0, 0), tipped=False):
        h, r0, r1 = 0.3, 0.12, 0.155
        M_ = Matrix.Translation(Vector(c))
        if tipped: M_ = M_ @ Matrix.Translation((0, 0, r1)) @ Matrix.Rotation(math.pi / 2, 4, "Y") @ Matrix.Translation((0, 0, -h / 2))
        put(b, spar_bm(h, [r0, (r0 + r1) / 2, r1], segs=10, start=0), "PropWood", M_)
        if not tipped: put(b, spar_bm(0.01, [r1 - 0.01] * 2, segs=12, start=h - 0.04), "PropWater", M_)
        for zz in (0.06, h - 0.06):
            rr = r0 + (r1 - r0) * zz / h + 0.008
            put(b, spar_bm(0.03, [rr, rr], segs=10, start=zz - 0.015, cap=False), "CaskHoop", M_)
        if not tipped:
            arc = [M_ @ Vector((math.cos(a) * r1, 0, h + math.sin(a) * 0.14)) for a in [math.pi * i / 8 for i in range(9)]]
            path_into(b, arc, 0.008, mi=PI["CaskHoop"])
        return r1
    def buckets(b):
        n = rng.randint(2, 6); line = rng.random() < 0.6
        for k in range(n):
            if line: c = (0, (k - (n - 1) / 2) * 0.36, 0)
            else: c = (rng.uniform(-0.4, 0.4), rng.uniform(-0.4, 0.4), 0)
            bucket(b, c, tipped=(k == n - 1 and rng.random() < 0.3))
        return 0.3 + (n * 0.18 if line else 0.4)
    def cask(b, c=(0, 0, 0), lying=False, wood="CaskWood", h=None, rm=None):
        h = h or rng.uniform(0.8, 1.0); rm = rm or rng.uniform(0.26, 0.32)
        prof = [rm + 0.065 * math.sin(math.pi * i / 6) for i in range(7)]
        M_ = Matrix.Translation(Vector(c))
        if lying: M_ = M_ @ Matrix.Translation((0, 0, rm + 0.06 + 0.065)) @ Matrix.Rotation(math.pi / 2, 4, "X") @ Matrix.Translation((0, 0, -h / 2))
        put(b, spar_bm(h, prof, segs=12, start=0), wood, M_)
        for zz in (0.08, 0.22, h - 0.22, h - 0.08):
            rr = rm + 0.065 * math.sin(math.pi * zz / h) + 0.012
            put(b, spar_bm(0.045, [rr, rr], segs=12, start=zz - 0.022, cap=False), "CaskHoop", M_)
        return h, rm
    def lashing(b, pts):
        """A rope round a group (closed loop through pts)."""
        path_into(b, [Vector(p) for p in pts] + [Vector(pts[0])], 0.018, mi=PI["PropRope"])
    def casks(b):
        """One of: a cask on its own; 2-4 standing close together, lashed round; 2-3 lying on chocks, lashed down.
        Each group one shade of wood."""
        wood = rng.choice(("CaskWood", "CaskWood", "CaskWoodDark", "CaskWoodGrey"))
        v = rng.random()
        if v < 0.3:
            h, rm = cask(b, (0, 0, 0), wood=wood); return rm + 0.1
        if v < 0.65:
            n = rng.randint(2, 4); h = rng.uniform(0.85, 1.0); rm = 0.29
            cs = [(0, 0), (0.7, 0), (0.35, 0.6), (1.05, 0.6)][:n]
            for x, y in cs: cask(b, (x, y, 0), wood=wood, h=h, rm=rm)
            # lashing round the group at mid height
            cx = sum(x for x, _ in cs) / n; cy = sum(y for _, y in cs) / n
            R = max(math.hypot(x - cx, y - cy) for x, y in cs) + rm + 0.08
            lashing(b, [(cx + R * math.cos(a), cy + R * 0.92 * math.sin(a), h * 0.55) for a in [2 * math.pi * k / 20 for k in range(20)]])
            return R + 0.1
        n = rng.randint(2, 3); h = rng.uniform(0.85, 1.0); rm = 0.28
        for k in range(n): cask(b, (k * 0.74, 0, 0), lying=True, wood=wood, h=h, rm=rm)
        for sy_ in (-1, 1):                                       # chocks under them
            pbox(b, ((n - 1) * 0.37, sy_ * h * 0.3, 0.06), n * 0.74, 0.12, 0.12, "PropDarkWood")
        zc = rm + 0.125; hw = (n - 1) * 0.37 + rm + 0.1
        for yy in (-h * 0.22, h * 0.22):                          # two lashings over the stack
            lashing(b, [((n - 1) * 0.37 + hw * math.cos(a), yy, zc + (rm + 0.09) * max(math.sin(a), -0.9)) for a in [2 * math.pi * k / 24 for k in range(24)]])
        return max(hw, h / 2) + 0.1
    def shot_pile(b):
        rb, s = 0.085, 0.18
        for sx_ in (-1, 1):
            pbox(b, (sx_ * 0.33, 0, 0.05), 0.07, 0.72, 0.1, "PropDarkWood")
            pbox(b, (0, sx_ * 0.33, 0.05), 0.72, 0.07, 0.1, "PropDarkWood")
        for layer, n in enumerate((3, 2, 1)):
            for i in range(n):
                for j in range(n):
                    t = nbm(); bmesh.ops.create_uvsphere(t, u_segments=8, v_segments=5, radius=rb)
                    put(b, t, "Iron", Matrix.Translation(((i - (n - 1) / 2) * s, (j - (n - 1) / 2) * s, rb + layer * 0.14)))
        return 0.45
    def coils(b):
        n = rng.randint(1, 3)
        for k in range(n):
            R = rng.uniform(0.22, 0.38)
            flemish_into(b, Vector((k * 0.8, rng.uniform(-0.1, 0.1), 0.0)), R, r=0.022, mi=PI["PropRope"])
        return 0.4 + (n - 1) * 0.8
    def canvas(b):
        L, r = rng.uniform(1.4, 2.6), rng.uniform(0.18, 0.28)
        prof = [r * (0.85 + 0.15 * math.sin(math.pi * i / 6)) for i in range(7)]
        put(b, spar_bm(L, prof, segs=10, start=-L / 2), "PropCanvas", Matrix.Translation((0, 0, r * 0.9)) @ Matrix.Rotation(math.pi / 2, 4, "X"))
        for yy in (-L * 0.3, 0, L * 0.3):
            put(b, spar_bm(0.05, [r + 0.012] * 2, segs=10, start=yy - 0.025), "PropRope",
                Matrix.Translation((0, 0, r * 0.9)) @ Matrix.Rotation(math.pi / 2, 4, "X"))
        return L / 2 + 0.1
    def chest(b):
        w, d, h = rng.uniform(0.8, 1.0), rng.uniform(0.45, 0.55), rng.uniform(0.4, 0.5)
        pbox(b, (0, 0, h / 2), w, d, h, "PropDarkWood")
        pbox(b, (0, 0, h + 0.03), w + 0.04, d + 0.04, 0.06, "PropDarkWood")
        for xx in (-w * 0.3, w * 0.3):
            pbox(b, (xx, 0, h / 2 + 0.02), 0.05, d + 0.02, h + 0.06, "CaskHoop")
        for sx_ in (-1, 1):
            t = spar_bm(0.12, [0.025, 0.025], segs=6, start=-0.06)   # rope beckets at the ends
            put(b, t, "PropRope", Matrix.Translation((sx_ * (w / 2 + 0.02), 0, h * 0.7)) @ Matrix.Rotation(math.pi / 2, 4, "X"))
        return w / 2 + 0.1
    def swabs(b):
        n = rng.randint(1, 3)
        for k in range(n):
            y = k * 0.25
            roundbar(b, (-0.8, y, 0.04), 0.025, 1.6, "PropWood", axis="X", segs=6)
            ellipsoid(b, (0.9, y, 0), 0.22, 0.14, 0.09, "PropRope", u=8, v=5)
        return 1.1

    KINDS = {"sacks": sacks, "crates": crates, "buckets": buckets, "casks": casks,
             "coils": coils, "canvas": canvas, "chest": chest, "swabs": swabs}
    ZONES = {"well": {"sacks": 4, "crates": 3, "casks": 3, "canvas": 1, "coils": 1},
             "fore": {"coils": 3, "buckets": 2, "crates": 1, "sacks": 1, "swabs": 1, "casks": 2},
             "aft": {"coils": 3, "buckets": 2, "chest": 1, "canvas": 1, "swabs": 1, "casks": 1}}
    # (shot is not scattered: it is set down by the working guns, below)
    for k_, v_ in PR.get("zones", {}).items(): ZONES[k_] = v_

    # ---- what is already there: one tree of the hull, fittings, guns and masts (rigging and sails left out)
    dg = bpy.context.evaluated_depsgraph_get()
    VS, PS = [], []
    for o in list(bpy.data.objects):
        if o.type != "MESH" or not any(o.name.startswith(p_) for p_ in
                ("Hull", "DeckFittings", "DeckDressing", "Companions", "Cannon_", "Mast_", "PortLining", "Rudder", "Boom",
                 "HelmWheel")):
            continue
        me = o.evaluated_get(dg).to_mesh(); mw = o.matrix_world; base = len(VS)
        VS.extend(mw @ v.co for v in me.vertices)
        PS.extend([base + i for i in p.vertices] for p in me.polygons)
        o.evaluated_get(dg).to_mesh_clear()
    TREE = BVHTree.FromPolygons(VS, PS)
    print(f"[props] obstacle tree {len(PS):,} faces ({time.time() - tp0:.1f}s)")

    PB = nbm(); placed = []
    keep_out = [(Vector((br.x, br.y, 0)) - Vector((ax_.x, ax_.y, 0)) * 0.6, 1.1) for br, ax_, L_, pp_, dz_ in GUNS_OPEN] \
        if "GUNS_OPEN" in globals() else []
    # deck_items.helm_clear [across, along]: half sizes, m, of the deck the helmsmen need round the wheel (ShipHelmsman).
    # A prop that falls there is chosen and placed as ever but not made: the rest of the deck stays as it was
    HCL = DI.get("helm_clear") if DI.get("wheel") else None
    def at_helm(x_, y_, r_):
        return bool(HCL) and abs(x_) < HCL[0] + r_ and abs(y_ - yb(d2px(DI["wheel"][0]))) < HCL[1] + r_
    nhelm = 0
    qd_px = TP["quarterdeck_step_px"]
    goal = PR.get("groups", 80); tries = 0; made = {}

    # ---- shot by the working guns (open decks only): a garland along the side, a pyramid in its frame, or a few balls
    # in a shot tub; how much varies from gun to gun, and some guns have none by them
    RB = 0.085
    def ball(b, c):
        t = nbm(); bmesh.ops.create_uvsphere(t, u_segments=8, v_segments=5, radius=RB); put(b, t, "Iron", Matrix.Translation(Vector(c)))
    def garland(b, n):
        L = n * 0.2 + 0.1
        pbox(b, (0, 0, 0.06), 0.14, L, 0.12, "PropDarkWood")
        for k in range(n): ball(b, (0, -L / 2 + 0.15 + k * 0.2, 0.12 + RB * 0.6))
        return L / 2
    def pyramid(b, layers):
        base = {1: 2, 2: 3, 3: 3}[layers]
        if layers >= 2 or rng.random() < 0.6:
            w = base * 0.19 + 0.12
            for sx_ in (-1, 1):
                pbox(b, (sx_ * w / 2, 0, 0.04), 0.06, w, 0.08, "PropDarkWood")
                pbox(b, (0, sx_ * w / 2, 0.04), w, 0.06, 0.08, "PropDarkWood")
        for layer in range(layers):
            m = base - layer
            for i in range(m):
                for j in range(m):
                    ball(b, ((i - (m - 1) / 2) * 0.19, (j - (m - 1) / 2) * 0.19, RB + layer * 0.135))
        return base * 0.12 + 0.12
    def shot_tub(b, n):
        put(b, spar_bm(0.32, [0.24, 0.26], segs=14, start=0), "CaskWoodDark")
        put(b, spar_bm(0.03, [0.27, 0.27], segs=14, start=0.27, cap=False), "CaskHoop")
        for k in range(n):
            a = 2 * math.pi * k / max(n, 1)
            ball(b, (0.12 * math.cos(a) * (n > 1), 0.12 * math.sin(a) * (n > 1), 0.32 + RB * 0.4))
        return 0.32
    nshot = {"garland": 0, "pyramid": 0, "tub": 0, "none": 0}; why = {"deck": 0, "near": 0, "clash": 0}
    for br_, ax_, L_, pp_, gdeck in (GUNS_OPEN if "GUNS_OPEN" in globals() else []):
        v = rng.random()
        # (the garlands against the side are part of the deck dressing, build_ship.py: their count varies there)
        kind = "none" if v < 0.25 else "pyramid" if v < 0.75 else "tub"
        if kind == "none": nshot["none"] += 1; continue
        done = False
        for attempt in range(8):
            g = nbm()
            if kind == "garland":
                R = garland(g, rng.randint(3, 8)); along = 0.25 + rng.uniform(0, 0.15)     # against the side
            elif kind == "pyramid":
                R = pyramid(g, rng.choice((1, 2, 2, 3))); along = rng.uniform(-0.3, 0.6)
            else:
                R = shot_tub(g, rng.randint(2, 5)); along = rng.uniform(-0.5, 0.4)
            side_y = rng.choice((-1, 1)) * rng.uniform(0.85, 1.35)
            # between this gun and the next, toward the side (garland: right against it)
            q = br_ + ax_ * (L_ * 0.9 if kind == "garland" else along)   # piles by the breech, between the guns
            q = Vector((q.x, q.y + side_y, 0))
            pxq = q.y / SK + X_MID_PX
            if kind == "garland":                         # against the inside of the side at the gun's own deck
                q.x = math.copysign(hull_hb(pxq, gdeck - zb(0) + 0.3) - 0.62, ax_.x)
            # the gun's own deck (under a gangway too: the well floor), the ray starting below anything overhead
            dz_ = zb(deck_kz(pxq, q.x))
            if abs(dz_ - gdeck) > 0.4: dz_ = gdeck
            hit = TREE.ray_cast(Vector((q.x, q.y, dz_ + 0.9)), Vector((0, 0, -1)), 2.0)
            if hit[0] is None or abs(hit[0].z - dz_) > 0.3 or hit[1].z < 0.9:
                g.free(); why["deck"] += 1; continue
            if any((Vector((q.x, q.y)) - Vector((p_.x, p_.y))).length < R + r_ + 0.15 for p_, r_ in placed): g.free(); why["near"] += 1; continue
            g.transform(Matrix.Translation(hit[0] + Vector((0, 0, 0.004))))
            probe = g.copy(); probe.transform(Matrix.Translation((0, 0, 0.03)))
            clash = TREE.overlap(BVHTree.FromBMesh(probe)); probe.free()
            if clash: g.free(); why["clash"] += 1; continue
            if at_helm(q.x, q.y, R): g.free(); nhelm += 1
            else: put(PB, g)
            placed.append((Vector((q.x, q.y, 0)), R)); nshot[kind] += 1; done = True; break
        if not done: nshot["none"] += 1
    print(f"[props] shot by {len(GUNS_OPEN) if 'GUNS_OPEN' in globals() else 0} open-deck guns: {nshot} rejected {why}")
    px_lo, px_hi = stem_px(top_z(HEAD_X)) + 30, stern_px(top_z(stern_px(15))) - 25
    while len(placed) < goal and tries < goal * 60:
        tries += 1
        px = rng.uniform(px_lo, px_hi)
        hb_d = hull_hb(px, deck_top(px)) - 0.9
        if hb_d < 0.8: continue
        x = rng.uniform(-hb_d, hb_d)
        if in_well(px) and abs(abs(x) - well_hw(px)) < 0.6: continue          # not on the edge of the well
        zone = "well" if in_well(px) and abs(x) < well_hw(px) else ("fore" if px < qd_px else "aft")
        if any(x0_ - 0.4 < x < x1_ + 0.4 and min(y0_, y1_) - 0.4 < yb(px) < max(y0_, y1_) + 0.4
               for x0_, x1_, y0_, y1_, zh_ in globals().get("HOLES", [])):
            continue
        z_exp = zb(deck_kz(px, x)); y = yb(px)
        hit = TREE.ray_cast(Vector((x, y, z_exp + 3.0)), Vector((0, 0, -1)), 4.0)
        if hit[0] is None or abs(hit[0].z - z_exp) > 0.3 or hit[1].z < 0.9: continue
        w = ZONES[zone]; kind = rng.choices(list(w), weights=list(w.values()))[0]
        g = nbm(); R = KINDS[kind](g)
        if any((Vector((x, y)) - Vector((p_.x, p_.y))).length < R + r_ + 0.3 for p_, r_ in placed): g.free(); continue
        if any((Vector((x, y)) - Vector((c_.x, c_.y))).length < R + r_ for c_, r_ in keep_out): g.free(); continue
        yaw = rng.choice((0.0, math.pi / 2, math.pi, -math.pi / 2)) + rng.uniform(-0.35, 0.35)
        g.transform(Matrix.Translation(hit[0] + Vector((0, 0, 0.004))) @ Matrix.Rotation(yaw, 4, "Z"))
        probe = g.copy(); probe.transform(Matrix.Translation((0, 0, 0.03)))
        clash = TREE.overlap(BVHTree.FromBMesh(probe)); probe.free()
        if clash: g.free(); continue
        if at_helm(x, y, R): g.free(); nhelm += 1
        else: put(PB, g)
        placed.append((Vector((x, y, 0)), R)); made[kind] = made.get(kind, 0) + 1
    for f in PB.faces:
        if f.material_index == PI["PropRope"]: continue          # (ropes carry their own UVs)
        for l in f.loops:
            co = l.vert.co
            l[PB.loops.layers.uv.active].uv = ((co.y + co.x) / 1.2, co.z / 1.2) if abs(f.normal.z) < 0.7 else (co.x / 1.2, co.y / 1.2)
    if HCL: print(f"[props] {nhelm} of them left out: the helmsmen stand there")
    nf_ = len(PB.faces)
    print(f"[props] {len(placed)} groups ({tries} tries): {made}, {nf_:,} faces ({time.time() - tp0:.1f}s)")
    if nf_:
        new_obj("DeckProps", PB, PM, parent=root)                 # (new_obj frees the bmesh)
