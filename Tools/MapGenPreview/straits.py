"""Points of interest at sea (#362): who can shut what, where and with what. Used by seabed.py."""
import numpy as np
from scipy import ndimage as nd
from scipy.sparse import coo_matrix
from scipy.sparse.csgraph import dijkstra, maximum_flow, breadth_first_order

G = 0.5                                               # km a cell
FORT, SHIP = 2.0, 6.0                                 # a fort's reach; what one patrolling ship holds
INNER = 2                                             # the inner sea's number among the waters


def links(ok, axis, diag):
    m, n = ok.shape
    ids = np.arange(m * n).reshape(m, n)
    A, B, W = [], [], []
    for di, dj, w in ((0, 1, axis), (1, 0, axis), (1, 1, diag), (1, -1, diag)):
        a = np.s_[:m - di, max(0, -dj):n - max(0, dj)]; b = np.s_[di:, max(0, dj):n + min(0, dj)]
        both = ok[a] & ok[b]
        p, q = ids[a][both], ids[b][both]
        A += [p, q]; B += [q, p]; W += [np.full(len(p), w), np.full(len(p), w)]
    return np.concatenate(A), np.concatenate(B), np.concatenate(W)


def means(lines, landfar, forts_ok=True):
    """The cheapest way to hold these openings together: lines are pairs of ends (cells)."""
    total = sum(max(G, np.hypot(*(np.subtract(a, b))) * G - G) for a, b in lines)
    dots = np.concatenate([np.array([np.add(a, np.multiply(np.subtract(b, a), t)) for t in np.linspace(0.08, 0.92, 9)]) for a, b in lines])
    spots = []
    for e in (e for l in lines for e in l):
        if forts_ok and landfar[int(e[0]), int(e[1])] <= 1.5 and all(np.hypot(*np.subtract(e, s)) * G > 0.8 for s in spots):
            spots.append(e)
    # between two neighbouring openings one fort in the middle serves both
    spots += [tuple(np.add(a, b) / 2) for k, a in enumerate(spots) for b in spots[k + 1:] if np.hypot(*np.subtract(a, b)) * G < 2.5 and landfar[int((a[0] + b[0]) / 2), int((a[1] + b[1]) / 2)] <= 0.5]
    open_, forts = np.ones(len(dots), bool), []
    while open_.any() and spots:
        gain = [(np.hypot(*(dots - s).T) * G <= FORT) & open_ for s in spots]
        k = int(np.argmax([g.sum() for g in gain]))
        if gain[k].sum() == 0:
            break
        forts.append(spots[k]); open_ &= ~gain[k]
    rest = total * open_.mean()
    span = max(np.hypot(*np.subtract(p, q)) for l in lines for p in l for m in lines for q in m) * G
    if rest == 0 and len(forts) == 1:
        return "fort", forts, total
    if span <= SHIP:
        return "ship", [], total
    if rest == 0 and len(forts) <= 2:
        return "forts", forts, total
    if rest <= SHIP and len(forts) <= 2 and span <= SHIP + 2 * FORT + 2:
        return "both", forts, total
    if span <= 2 * SHIP:
        return "ships", [], total
    return "fleet", [], total


def units(how, forts):
    """Forts, ships and fleets that it takes."""
    return {"fort": (1, 0, 0), "forts": (len(forts), 0, 0), "ship": (0, 1, 0), "ships": (0, 2, 0), "both": (len(forts), 1, 0), "fleet": (0, 0, 1), "shut": (0, 0, 0)}[how]


def group(gates, landfar):
    """Neighbouring small openings between the same waters are one strait."""
    left, out = [g for g in gates if "short" not in g], []
    left.sort(key=lambda g: g["w"])
    while left:
        now = [left.pop(0)]
        grown = True
        while grown:
            grown = False
            for g in list(left):
                if set(g["sides"]) == set(now[0]["sides"]) and g["w"] <= SHIP and now[0]["w"] <= SHIP and any(min(np.hypot(*np.subtract(p, q)) for p in (g["a"], g["b"]) for q in (t["a"], t["b"])) * G < 3 for t in now):
                    pts = [p for t in now + [g] for p in (t["a"], t["b"])]
                    if max(np.hypot(*np.subtract(p, q)) for p in pts for q in pts) * G <= 10:
                        now.append(g); left.remove(g); grown = True
        how, forts, total = means([(t["a"], t["b"]) for t in now], landfar)
        out.append(dict(gates=now, sides=now[0]["sides"], w=total, how=how, forts=forts, at=tuple(np.mean([(t["i"], t["j"]) for t in now], 0)), who=now[0]["who"]))
    return out


def settle_guards(groups, ports, landfar, least=5):
    """A fort is a huge investment: at a deep strait that matters, with one nation's ports all round it.
    A world has at least five: when too few straits are worthy, the best of the others get them."""
    spare = []
    for t in groups:
        near = [q["who"] for q in ports if np.hypot(q["i"] - t["at"][0], q["j"] - t["at"][1]) * G < 25]
        hold = max((near.count(w) for w in near), default=0) / max(1, len(near))
        worth = t.get("rank", 99) <= 10 or t.get("share", 0) >= 0.4
        slim = min(g["w"] for g in t["gates"])
        full = t["how"], t["forts"], t["w"]
        if not (len(near) >= 2 and hold >= 0.75 and worth and slim >= 0.8):
            t["how"], t["forts"], t["w"] = means([(g["a"], g["b"]) for g in t["gates"]], landfar, False)
            if full[1] and near:
                spare.append((hold + 0.5 * worth + 0.5 * t.get("share", 0) + 0.4 * min(slim, 2) + 0.1 * min(len(near), 4), len(spare), t, full))
    for _, _, t, full in sorted(spare, key=lambda q: -q[0]):
        if sum(len(q["forts"]) for q in groups) >= least:
            break
        t["how"], t["forts"], t["w"] = full
    for t in groups:
        t["hidden"] = not t["forts"] and t["w"] <= 2   # a narrow way nobody has marked


def regions(pois, lines, waters, deep):
    """Where a fleet keeps the sea itself: before the three places, and between the inner plateau and the ring."""
    room = nd.distance_transform_edt((waters == INNER) & deep) * G
    yy, xx = np.ogrid[:len(waters), :len(waters)]
    out = []
    for _, p in pois:
        d = np.hypot(yy - p[0], xx - p[1]) * G
        c = np.unravel_index(np.where((d > 12) & (d < 60), np.minimum(room, 12) - 0.15 * d - 50 * (room < 4), -99).argmax(), d.shape)
        out.append((c, 12.0))
    out += [(tuple(np.add(t["a"], t["b"]) / 2), min(22.0, t["w"] / 2)) for t in lines]
    return out


def places(h2, waters, far):
    """Three places of the inner sea's mainland coast: the delta, the city and the gold mine (provisional)."""
    land, _ = nd.label(h2 > 0)
    main = land == np.bincount(land[land > 0]).argmax()
    near = nd.distance_transform_edt(waters != INNER) * G
    c = np.argwhere(main & nd.binary_dilation(~main) & (near < 14))
    if len(c) < 60:
        return []
    axis = np.linalg.svd(c - c.mean(0), full_matrices=False)[2][0]
    t = (c - c.mean(0)) @ axis
    part = [c[(t >= np.quantile(t, a)) & (t <= np.quantile(t, b))] for a, b in ((0.08, 0.3), (0.4, 0.62), (0.72, 0.94))]
    deep = [far[p[:, 0], p[:, 1]] for p in part]
    delta, gold = (0, 2) if deep[0].mean() > deep[2].mean() else (2, 0)
    return [("дельта", tuple(part[delta][deep[delta].argmax()])), ("місто", tuple(part[1][deep[1].argmin()])), ("шахта", tuple(part[gold][deep[gold].argmin()]))]


def rank(straits, waters, pois, ports):
    """Which straits of the ring to shut first: the ships from outside take the shortest way to the three places."""
    ring = [s for s in straits if INNER in s["sides"]]
    if not ring or not pois:
        return ring
    c = waters[::2, ::2]                               # 1 km is enough for lengths

    def field(ok, starts):
        a, b, w = links(ok, 1.0, 1.414)
        g = coo_matrix((w, (a, b)), (ok.size, ok.size)).tocsr()
        _, (yi, xi) = nd.distance_transform_edt(~ok, return_indices=True)
        idx = [yi[p] * ok.shape[1] + xi[p] for p in ((min(int(y / 2), ok.shape[0] - 1), min(int(x / 2), ok.shape[1] - 1)) for y, x in starts)]
        return dijkstra(g, indices=idx), (yi, xi)
    inside, outside = c == INNER, (c > 0) & (c != INNER)
    n = c.shape[0]
    rim = [(y, x) for y in (4, n, 2 * n - 6) for x in (4, n, 2 * n - 6) if outside[min(y // 2, n - 1), min(x // 2, n - 1)]]
    homes = [(q["i"], q["j"]) for q in ports if q["role"] == 3 and q["water"] != INNER]
    din, near_in = field(inside, [p for _, p in pois])
    dout, near_out = field(outside, homes + rim)

    def at(near, s):
        y, x = int(s["at"][0] / 2), int(s["at"][1] / 2)
        return near[0][y, x] * n + near[1][y, x]
    A = np.array([din[:, at(near_in, s)] for s in ring])           # strait x place
    B = np.array([dout[:, at(near_out, s)] for s in ring])         # strait x start
    way = A[:, :, None] + B[:, None, :]
    alive = np.ones(len(ring), bool)
    base = way.min(0)
    for k in range(len(ring)):
        now = np.where(alive[:, None, None], way, np.inf)
        first = now.argmin(0)
        share = np.bincount(first[np.isfinite(now.min(0))].ravel(), minlength=len(ring)) / max(1, first.size)
        s = int(np.where(alive, share, -1).argmax())
        ring[s]["rank"], ring[s]["share"] = k + 1, float(share[s])
        alive[s] = False
        if alive.any():
            d = np.where(alive[:, None, None], way, np.inf).min(0) - base
            ring[s]["longer"] = float(np.mean(d[np.isfinite(d)])) if np.isfinite(d).any() else 0.0
    return sorted(ring, key=lambda s: s["rank"])


def inner_lines(waters, plat2, bank):
    """The two shortest lines from the inner plateau to the ring or the coast that part the inner sea."""
    sea = waters == INNER
    mine = np.bincount(bank[(plat2 == 1) & (bank > 0)], minlength=2)
    if mine.sum() == 0:
        return []
    me = bank == mine.argmax()
    c = np.argwhere(me).mean(0)
    # only the ring and the coast count, not an islet amid the sea
    ring = np.unique(bank[nd.binary_dilation((waters > 0) & ~sea, np.ones((3, 3)))])
    away, (yi, xi) = nd.distance_transform_edt(~(np.isin(bank, ring[ring > 0]) & ~me), return_indices=True)
    edge = np.argwhere(me & nd.binary_dilation(sea))
    if len(edge) == 0:
        return []
    ang = np.arctan2(*(edge - c).T)
    best = []
    for k in range(24):
        a = -np.pi + k * np.pi / 12
        on = np.abs(np.angle(np.exp(1j * (ang - a)))) < 0.14
        if on.any():
            e = edge[on]
            p = e[away[e[:, 0], e[:, 1]].argmin()]
            best.append((away[tuple(p)] * G, tuple(p), (yi[tuple(p)], xi[tuple(p)])))
    best.sort()
    whole = sea.sum()
    pairs = sorted((a[0] + b[0], a, b) for k, a in enumerate(best) for b in best[k + 1:])
    for _, a, b in pairs[:60]:
        f = sea.copy()
        for _, p, q in (a, b):
            for t in np.linspace(0, 1, int(np.hypot(*np.subtract(p, q)) * 3) + 4):
                y, x = np.round(np.add(p, np.multiply(np.subtract(q, p), t))).astype(int)
                f[max(0, y - 1):y + 2, max(0, x - 1):x + 2] = False
        size = np.sort(np.bincount(nd.label(f)[0].ravel())[1:])[::-1]
        if len(size) > 1 and size[1] > 0.2 * whole:
            return [dict(w=float(w), a=tuple(map(int, p)), b=tuple(map(int, q))) for w, p, q in (a, b)]
    return []


def blockade(g, port, need, landfar, reach=32, own=3.0):
    """The least line that shuts the port to ships that need this depth, not nearer than its own guns."""
    m = int(reach / G)
    i, j = port["i"], port["j"]
    y0, x0 = max(0, i - m), max(0, j - m)
    ok = g[y0:i + m + 1, x0:j + m + 1] < -need
    H, W = ok.shape
    yy, xx = np.ogrid[:H, :W]
    d = np.hypot(yy + y0 - i, xx + x0 - j) * G
    lab, _ = nd.label(ok, np.ones((3, 3)))
    close = lab[(d <= 2.0) & ok]
    if len(close) == 0:
        return None
    src = (d <= own) & np.isin(lab, np.unique(close))
    dst = ok & (d >= reach - 2)
    a, b, w = links(ok, 39, 28)
    ids = np.arange(H * W).reshape(H, W)
    s, t = H * W, H * W + 1
    p, q = ids[src], ids[dst]
    if len(q) == 0:
        return dict(w=0.0, lines=[], how="shut", forts=[])
    a = np.concatenate([a, np.full(len(p), s), q]); b = np.concatenate([b, p, np.full(len(q), t)])
    w = np.concatenate([w, np.full(len(p) + len(q), 100000)]).astype(np.int32)
    cap = coo_matrix((w, (a, b)), (H * W + 2, H * W + 2)).tocsr()
    res = maximum_flow(cap, s, t)
    if res.flow_value == 0:
        return dict(w=0.0, lines=[], how="shut", forts=[])
    rest = cap - res.flow
    rest.data[rest.data < 0] = 0
    rest.eliminate_zeros()
    seen = np.zeros(H * W + 2, bool)
    seen[breadth_first_order(rest, s, return_predecessors=False)] = True
    S = seen[:H * W].reshape(H, W)
    line = S & nd.binary_dilation(ok & ~S, np.ones((3, 3)))
    seg, n = nd.label(line, np.ones((3, 3)))
    lines = []
    for k in range(1, n + 1):
        c = np.argwhere(seg == k)
        e = c[np.hypot(*(c - c[0]).T).argmax()]; f = c[np.hypot(*(c - e).T).argmax()]
        v = np.subtract(f, e) / (np.hypot(*np.subtract(f, e)) + 1e-6)
        lines.append((tuple(np.clip(e - v + [y0, x0], 0, len(g) - 1)), tuple(np.clip(f + v + [y0, x0], 0, len(g) - 1))))
    each = [means([l], landfar) for l in lines]        # every entrance has its own guard
    need_ = np.sum([units(e[0], e[1]) for e in each], 0)
    how = "fleet" if need_[2] or need_[0] + need_[1] > 4 else "ship" if need_[1] else "fort"
    return dict(w=res.flow_value / 100 * G, lines=lines, how=how, forts=[f for e in each for f in e[1]] if how != "fleet" else [], need=need_,
                ships=[l for l, e in zip(lines, each) if e[0] in ("ship", "ships", "both")] if how != "fleet" else [])
