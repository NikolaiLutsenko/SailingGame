"""The career world's seabed first (#362): shelf, island arc, plateaus, drowned isthmus, reef fields.
Prototype, needs scipy: python seabed.py <out dir> <seed>..."""
import sys, os
import numpy as np
from scipy import ndimage as nd
from scipy.sparse import coo_matrix
from scipy.sparse.csgraph import dijkstra
import straits
import mainland
from PIL import Image, ImageDraw, ImageFont

N, KM = 1600, 400.0
C = KM / N


def noise(r, wave, beta=1.9):
    """Smooth noise, deviation 1; the largest features are about `wave` km."""
    f = np.hypot(np.fft.fftfreq(N, C)[:, None], np.fft.rfftfreq(N, C)[None, :])
    a = (1 + (f * wave) ** 2) ** (-(beta + 1) / 2)
    a[0, 0] = 0
    z = np.fft.irfft2(np.fft.rfft2(r.standard_normal((N, N))) * a, (N, N))
    return (z / z.std()).astype(np.float32)


def step(a, b, x):
    t = np.clip((x - a) / (b - a), 0, 1)
    return t * t * (3 - 2 * t)


def build(seed):
    r = np.random.default_rng(seed)
    u = r.uniform
    y, x = np.mgrid[0:N, 0:N].astype(np.float32) * C
    X = x + 11 * noise(r, 90) + 1.6 * noise(r, 14, 1.5)
    Y = y + 11 * noise(r, 90) + 1.6 * noise(r, 14, 1.5)
    n60, n35, n30, n8, n5 = noise(r, 60), noise(r, 35), noise(r, 30), noise(r, 9, 1.3), noise(r, 4.5, 1.2)
    ang = u(0.2, 1.1) * r.choice([-1, 1])            # the wind comes from the ocean, y grows away from the mainland
    wind = np.array([np.sin(ang), np.cos(ang)])      # towards where it blows from
    h = -2200 + 260 * noise(r, 70)

    # the island arc: a bent ridge that shuts an inner sea off
    cx, cy, a, b = 200 + u(-35, 35), u(30, 55), u(125, 160), u(165, 215)
    px, py = (X - cx) / a, (Y - cy) / b
    rr = np.hypot(px, py) + 1e-4
    D = (rr - 1) * rr / (np.hypot((X - cx) / a ** 2, (Y - cy) / b ** 2) + 1e-6)
    th = np.arctan2(py, px)
    ends = [0, np.pi]
    r.shuffle(ends)                                   # one end is a drowned isthmus, the other a wide strait
    knots = np.linspace(-0.3, np.pi + 0.3, 15)
    crest = np.interp(th, knots, u(-900, -90, 15))
    crest = crest + (-14 - crest) * (1 - step(0.28, 0.5, np.abs(th - ends[0])))
    crest = crest + (-1300 - crest) * (1 - step(0.2, 0.4, np.abs(th - ends[1])))
    wide = 12 + 13 * (1 - step(0.25, 0.6, np.abs(th - ends[0])))
    h -= 1100 * np.exp(-((D - 34) / 11) ** 2)        # the trench on the ocean side
    flat = np.maximum(np.abs(D) - 0.55 * wide, 0)
    h = np.maximum(h, crest - 2300 * (1 - np.exp(-(flat / np.where(D > 0, 8, 13)) ** 2)))

    def cone(x0, y0, R, H, turn, long, shelf):
        k = int((R * 6 + 42) / C)      # the coordinates are bent by up to some 35 km
        i, j = int(y0 / C), int(x0 / C)
        w = np.s_[max(0, i - k):max(0, min(N, i + k)), max(0, j - k):max(0, min(N, j + k))]
        if h[w].size == 0:
            return
        dx, dy = X[w] - x0, Y[w] - y0
        p, q = dx * np.cos(turn) + dy * np.sin(turn), -dx * np.sin(turn) + dy * np.cos(turn)
        d = np.hypot(p / long, q) / R + 0.26 * n8[w] * min(1, 6 / R) + 0.12 * n30[w]
        h[w] = np.maximum(h[w], np.interp(d, [0, 0.55, 1, 1 + shelf, 1.6 + shelf, 3.2 + shelf], [H, H * 0.35, 0, -16, -350, -2400]))

    def along(t, off):
        n = np.array([np.cos(t) / a, np.sin(t) / b]); n /= np.hypot(*n)
        return cx + a * np.cos(t) + n[0] * off, cy + b * np.sin(t) + n[1] * off, np.arctan2(b * np.cos(t), -a * np.sin(t))

    first = float(np.arcsin(np.clip((62 - cy) / b, 0.03, 0.3)))   # the arc comes up to the shelf at both ends
    t, wides, fields = first, 0, []
    great = u(0.6, np.pi - 0.6, r.integers(1, 3))     # the arc's one or two larger islands
    while t < np.pi - first:                          # volcanoes on the crest, in clusters with straits between
        speed = np.hypot(a * np.sin(t), b * np.cos(t))
        R, long = float(np.exp(u(0.0, 1.05))), u(1.1, 1.8)
        if len(great) and t > great.min():
            R, great = u(4, 5), np.delete(great, great.argmin())
        t += R * long / speed
        px0, py0, turn = along(t, u(-4, 4))
        cone(px0, py0, R, 170 * R ** 0.9, turn + u(-0.4, 0.4), long, u(0.2, 0.9))
        for _ in range(r.integers(2, 6)):
            q, far = u(0, 2 * np.pi), R * u(1.4, 2.2) + 3
            cone(px0 + np.cos(q) * far, py0 + np.sin(q) * far, u(0.5, 1.4), 90, u(0, 3), u(1, 1.8), u(0.4, 1.4))
        strait = r.random() < 0.26 or t > 1.7 and wides == 0
        wides += strait
        gap = u(14, 23) if strait else u(4, 10)
        if not strait and r.random() < 0.6:           # this gap is overgrown with reefs
            fields.append((t + (R * long + gap / 2) / speed, u(9, 17), u(9, 15), u(-3, 6), speed))
        t += (R * long + gap) / speed
    t0 = u(0.7, 1.5)
    t = t0
    while t < t0 + 0.9:                               # an older, low outer row on a part of it
        px0, py0, turn = along(t, u(19, 26))
        cone(px0, py0, u(1.0, 2.7), 70, turn, u(1, 1.9), u(0.8, 1.9))
        t += u(8, 20) / np.hypot(a * np.sin(t), b * np.cos(t))

    # plateaus: flat, shallow, steep-edged, with a deep canyon let in
    spots = [(cx + u(-35, 35), cy + b * u(0.42, 0.55), u(30, 42)), (u(62, 95), u(312, 340), u(38, 50)), (u(305, 338), u(312, 340), u(38, 50))]
    plat = np.zeros((N, N), np.int8)                  # 1 lies in the inner sea, 2 and 3 in the ocean
    for which, (x0, y0, size) in enumerate(spots, 1):
        turn, thin = u(0, np.pi), u(0.5, 0.75)
        dx, dy = X - x0, Y - y0
        p, q = dx * np.cos(turn) + dy * np.sin(turn), -dx * np.sin(turn) + dy * np.cos(turn)
        e = (1 - np.hypot(p / size, q / (size * thin))) * size * 0.8 + 5.5 * n60 + 3 * n30
        bend = q - 0.012 * u(-1, 1) * p ** 2 - u(-0.2, 0.2) * size
        if r.random() < 0.6:
            e = np.minimum(e, np.maximum(np.abs(bend) - np.clip(4 + 0.13 * (p + size * 0.3), 0, 9), -(p + size * 0.25)))
        gy, gx = np.gradient(e)
        face = -(gx * wind[0] + gy * wind[1]) / (np.hypot(gx, gy) + 1e-6)
        top = np.interp(e, [-14, -4, 0, 1.5, 9], [-2400, -700, -26, -9, -6]) - 2.2 * n8 * (e > 0)
        rim = step(0.4, 1.4, e) * (1 - step(2.6, 4.6, e)) * step(-0.1, 0.5, face)
        top += np.where(0.45 * n35 + 0.85 * n8 > 0.55, 32, np.where(n8 > -0.75, 6.5, 0)) * rim           # keys, or a broken reef
        top = np.where((e > 5) & (0.6 * n30 + 0.9 * n8 > 1.75), 6 + 6 * n30 + 3 * n8, top)                      # low inner islands
        h = np.maximum(h, top)
        plat[e > -1] = which

    # the mainland with its shelf and the broken reef on its edge
    d = np.minimum(Y - 36 - 11 * noise(r, 120) - 3 * noise(r, 45, 1.6), y - 20 - 2 * n30)   # no bay reaches the map's back edge
    shore = mainland.Shore(r, d, D, x, y, n8, n5, noise(r, 45), noise(r, 14, 1.4), cx, a)
    d = shore.off
    plat = plat + np.where(D > 34, 10, np.where((D < -16) & (d > 0), 20, 0)).astype(np.int8)
    W = np.clip(20 + 15 * noise(r, 150) + 10 * np.exp(-(np.hypot(x - shore.apex[0], y - shore.apex[1]) / 45) ** 2), 5, 55)
    shelf = -3 - 20 * np.clip(d / W, 0, 1) - 2300 * step(0, 24, d - W)
    edge = step(-4.5, -3, d - W) * (1 - step(-1.6, -0.6, d - W)) * (W > 11) * (n35 > -0.55) * (n8 > -0.7)
    shelf = np.where(edge > 0.5, -1.4 + 1.6 * (n5 > 1.9), shelf)
    drowned = shore.ground > -90                      # the valleys that the sea has filled
    h = np.maximum(h, np.where(drowned & (d > 0), np.clip(shore.ground, -7.5, -0.8), shelf))
    h = np.where(d < 0, shore.ground, h)

    for _ in range(r.integers(6, 10)):                # lone islands in the ocean
        x0, y0 = u(15, 385), u(110, 385)
        if h[int(y0 / C), int(x0 / C)] < -1500:
            cone(x0, y0, u(1.0, 2.4), 150, u(0, 3), u(1, 1.7), u(0.3, 1.6))

    # fields of reefs across gaps of the arc and all along the drowned isthmus, with a labyrinth of drowned valleys
    inside = np.full_like(h, 9)
    for tm, half, deep, off, speed in fields:
        inside = np.minimum(inside, np.hypot((th - tm) * speed / half, (D - off) / deep))
    inside = np.minimum(inside, np.maximum(np.abs(th - ends[0]) / 0.47, np.abs(D) / 15)) + 0.16 * n30 + 0.07 * n8
    vale = noise(r, 26, 1.7)
    gy, gx = np.gradient(vale, C)
    off = np.abs(vale) / (np.hypot(gx, gy) + 0.02)    # km from a valley's middle
    breadth = 0.75 + 0.35 * n30
    ground = np.interp(inside, [0, 0.8, 1, 1.25, 1.8], [-5.2, -6.2, -12, -60, -2400]) - 1.1 * n8
    ground = np.where(off < breadth, np.minimum(ground, -9.5 - 2 * (1 - off / np.maximum(breadth, 0.1))), ground)
    h = np.maximum(h, ground)
    grown = (inside < 0.95) & (off > breadth + 0.25)

    # reef fields: where the ground comes near the surface; thick in the middle, loose at the rim
    ok = step(-75, -28, h) * (1 - step(-6, -3, h))
    heart = np.where(inside < 0.95, 0.75 * grown, ok * step(-0.5, 0.9, n35))
    patch = n5 + 0.5 * n8 + 1.5 * heart
    h = np.where((h < -3) & (heart > 0.05) & (patch > 1.75), np.where(patch > 3.7, 3, -1.5), h)
    h = np.where((h < 0) & (h > -60), np.minimum(h + 1.2 * n5, -0.3), h)
    h, mark = shore.finish(r, h, W, plat % 10 > 0)
    havens = np.zeros((N, N), np.int8)
    for (hx, hy), role in shore.havens:
        havens[int(np.clip(hy / C, 2, N - 3)), int(np.clip(hx / C, 2, N - 3))] = role
    mark = mark + 10 * havens
    if seed % 2 == 0:
        h, plat, mark, wind = h[:, ::-1], plat[:, ::-1], mark[:, ::-1], wind * [-1, 1]
    k = seed // 2 % 4
    for _ in range(k):                                # the mainland may lie on any side
        h, plat, mark, wind = np.rot90(h), np.rot90(plat), np.rot90(mark), np.array([wind[1], -wind[0]])
    lab, _ = nd.label(h > 0)
    main = (np.bincount(lab.ravel()) * C * C > 500)[lab] & (lab > 0)
    lakes = nd.binary_fill_holes(np.pad(main, 1))[1:-1, 1:-1] & ~main & (mark % 10 == mainland.LAND)
    return np.where(lakes, 5, h), wind, plat.copy(), mark.copy()


def islands(h):
    lab, n = nd.label(h > 0)
    return sorted(np.bincount(lab.ravel())[1:] * C * C, reverse=True)[2:]


# ---- ports, nations and passages, on a grid of 500 m ----
M, G = N // 2, 2 * C
GREAT, MIDDLE = 8.1, 5.8
NEED = {3: 9.4, 2: 6.6}                               # a port's own fairway is dredged by the tide to this depth


def pool(h):
    return h.reshape(M, 2, M, 2).max((1, 3))          # the shallowest of the four


def grid(cost):
    """The neighbouring cells joined, each step at its cost."""
    m, n = cost.shape
    ids, flat = np.arange(m * n).reshape(m, n), cost.ravel()
    rows, cols, w = [], [], []
    for di, dj, k in ((0, 1, 1), (1, 0, 1), (1, 1, 1.414), (1, -1, 1.414)):
        a = ids[:m - di, max(0, -dj):n - max(0, dj)].ravel(); b = ids[di:, max(0, dj):n + min(0, dj)].ravel()
        c = (flat[a] + flat[b]) / 2 * k
        ok = np.isfinite(c)
        rows += [a[ok], b[ok]]; cols += [b[ok], a[ok]]; w += [c[ok], c[ok]]
    return coo_matrix((np.concatenate(w), (np.concatenate(rows), np.concatenate(cols))), (m * n, m * n)).tocsr()


def dredge(h, way, depth, width, r):
    fat = nd.gaussian_filter1d(r.standard_normal(len(way) + 1), 5) * 5
    for (i, j), f in zip(way, fat):
        rad = np.clip(width + 0.3 * f, 0.7, 1.7)
        ci, cj, m = 2 * i + 1, 2 * j + 1, int(rad / C) + 1
        win = np.s_[max(0, ci - m):min(N, ci + m + 1), max(0, cj - m):min(N, cj + m + 1)]
        yy, xx = np.ogrid[win]
        near = (yy - ci) ** 2 + (xx - cj) ** 2 <= (rad / C) ** 2
        h[win] = np.where(near & (h[win] < 3.5), np.minimum(h[win], -depth), h[win])


def cut(h, ports, who, gates, r):
    """A drowned valley through a bank by the nation's ports, where the way round is long."""
    def banks(g):
        lab, _ = nd.label(g >= -GREAT, np.ones((3, 3)))
        return int((np.bincount(lab.ravel())[1:] * G * G > 150).sum())

    g, k = pool(h), int(50 / G)
    lab, _ = nd.label(g < -GREAT)
    sea = lab == np.bincount(lab[lab > 0]).argmax()   # closed pools inside a bank are no way out
    had = banks(g)
    wander = noise(r, 9, 1.4)[::2, ::2]
    tries = []
    for q in [q for q in ports if q["who"] == who]:
        i0, j0 = max(0, q["i"] - k), max(0, q["j"] - k)
        win = np.s_[i0:q["i"] + k, j0:q["j"] + k]
        w = g[win]
        free = sea[win]
        shore = np.argwhere(free & nd.binary_dilation(~free, iterations=3))
        if len(shore) < 50:
            continue
        for a in shore[r.choice(len(shore), 3, replace=False)]:
            around = dijkstra(grid(np.where(free, G, np.inf)), indices=a[0] * w.shape[1] + a[1], limit=120).reshape(w.shape)
            b = shore[np.hypot(*(shore - a).T) * G < 34]
            b = b[np.hypot(*(b - a).T) * G > 4]
            if len(b) == 0:
                continue
            direct = np.hypot(*(b - a).T) * G
            gain = np.minimum(around[b[:, 0], b[:, 1]], 120) - 2.5 * direct - 0.4 * np.hypot(*((a + b) / 2 + [i0, j0] - [q["i"], q["j"]]).T) * G
            near = [np.hypot((a[0] + b[:, 0]) / 2 + i0 - t["i"], (a[1] + b[:, 1]) / 2 + j0 - t["j"]) * G for t in gates if t["kind"] == "held"]
            if near:
                gain = np.where(np.min(near, 0) < 14, -1e9, gain)
            m = gain.argmax()
            if direct[m] * 2.5 < around[tuple(b[m])] and around[tuple(b[m])] > 48:
                tries.append((gain[m], a, b[m], i0, j0, win))
    for _, a, b, i0, j0, win in sorted(tries, key=lambda t: -t[0])[:8]:
        w = g[win]
        cost = np.where(w < -GREAT, 0.5, np.where(w < 0, 1 + 0.12 * np.clip(GREAT + w, 0, 9), 60)) * np.exp(0.6 * wander[win])
        n = w.shape[1]
        _, back = dijkstra(grid(cost), indices=a[0] * n + a[1], return_predecessors=True)
        at, way = b[0] * n + b[1], []
        while at >= 0:
            way.append((at // n + i0, at % n + j0)); at = back[at]
        new = h.copy()
        dredge(new, [c for c in way if g[c] > -9.4], 9.4, 0.9, r)
        if banks(pool(new)) > had:                    # the bank is parted indeed
            h[:] = new
            return True
    return False


def carve(h, ports, r):
    """Each large port keeps a way to the open water; it follows what deep there is."""
    wander = noise(r, 9, 1.4)[::2, ::2]
    ids = np.arange(M * M).reshape(M, M)
    for role in (3, 2):
        g = pool(h)
        need = NEED[role] - 0.9
        lab, _ = nd.label(g < -need)
        big = lab == np.bincount(lab[lab > 0]).argmax()
        cost = np.where(big, 0.05, np.where(g < -need, 0.6, np.where(g < 0, 1.6 + 0.25 * np.clip(need + g, 0, 9), 60)) * np.exp(0.55 * wander))
        graph = grid(cost)
        start = ids[big & ~nd.binary_erosion(big)]
        _, back, _ = dijkstra(graph, indices=start, min_only=True, return_predecessors=True)
        for q in ports:
            if q["role"] != role:
                continue
            k, way = ids[q["i"], q["j"]], []
            while k >= 0:
                way.append(divmod(k, M)); k = back[k]
            q["way"], q["path"] = len(way) * G, way
            dredge(h, way, NEED[role], 1.05 if role == 3 else 0.8, r)


def plan(h, wind, plat, mark, seed):
    neutral = [(int(i / 2), int(j / 2), int(mark[i, j] // 10)) for i, j in np.argwhere(mark >= 10)]
    mark %= 10
    zone, plat = plat // 10, plat % 10                # 1 the ocean, 2 the inner sea, 0 between them
    r = np.random.default_rng(seed + 1000)
    land, n = nd.label(h[::2, ::2] > 0)
    area = np.bincount(land.ravel()) * G * G; area[0] = 0
    shore = mark[::2, ::2] >= mainland.MARSH          # the mainland with its delta and barrier islands belongs to nobody
    ours = np.array(nd.mean(shore, land, range(n + 1))) < 0.5
    main = -1
    deep = pool(h) < -GREAT
    far = nd.distance_transform_edt(~deep) * G
    ports = []
    water, _ = nd.label(land == 0)
    sea = water == np.bincount(water[water > 0]).argmax()
    coast = nd.binary_dilation(sea) & (land > 0)
    on = plat[::2, ::2]
    home = nd.maximum_position(on > 0, land, range(n + 1))
    home = np.array([on[q] for q in home]); home[0] = 0

    def settle(k, most):
        i, j = np.nonzero((land == k) & coast)
        in_ = (i > 20) & (j > 20) & (i < M - 20) & (j < M - 20)
        i, j = i[in_], j[in_]
        if len(i) == 0:
            return
        windward = ((j - j.mean()) * wind[0] + (i - i.mean()) * wind[1]) * G
        score = far[i, j] + 0.25 * windward + r.uniform(0, 0.8, len(i))
        for _ in range(2 if area[k] > 60 else 1):
            for q in ports:
                score = np.where(np.hypot(i - q["i"], j - q["j"]) * G < 9, 1e9, score)
            b = score.argmin()
            if score[b] < 1e8 and len(ports) < most:
                ports.append(dict(i=int(i[b]), j=int(j[b]), far=float(far[i[b], j[b]]), way=0.0, plat=int(home[k])))

    # sites: every plateau first, then larger islands, never crowded; the large ones hold two
    order = sorted((k for k in range(1, n + 1) if ours[k]), key=lambda k: -area[k] ** 0.5 * r.uniform(0.6, 1.4))
    for w in (1, 2, 3):
        had = len(ports)
        for least in (1.5, 0.7, 0.3):
            for k in order:
                if home[k] == w and area[k] >= least and len(ports) < had + (8 if least > 1 else 6) and not any(land[q["i"], q["j"]] == k for q in ports):
                    settle(k, had + 8)
    for k in order:
        if home[k] == 0 and area[k] >= 3:
            settle(k, 56)

    # six nations, each in its own waters and of nearly the same size
    P = np.array([[q["i"], q["j"]] for q in ports], float)
    base = np.array([q["plat"] for q in ports])       # the first three hold a plateau each
    heart = [P[base == w].mean(0) for w in (1, 2, 3)]
    rest = P[base == 0]
    while len(heart) < 6:
        heart.append(rest[np.min([np.hypot(*(rest - c).T) for c in heart], 0).argmax()])
    heart, cap = np.array(heart), int(np.ceil(len(P) / 6))
    for _ in range(12):
        d = np.hypot(P[:, None, 0] - heart[:, 0], P[:, None, 1] - heart[:, 1])
        own = base - 1
        left = [cap - int((own == w).sum()) for w in range(6)]
        for k, w in sorted(np.ndindex(d.shape), key=lambda q: d[q]):
            if own[k] < 0 and left[w] > 0:
                own[k] = w; left[w] -= 1
        heart[3:] = [P[own == w].mean(0) for w in range(3, 6)]
    names = r.permutation(6) + 1
    for q, w in zip(ports, own):
        q["who"] = int(names[w])
    for w in range(1, 7):                             # the nearest to deep water are its great ports
        mine = sorted((q for q in ports if q["who"] == w), key=lambda q: q["far"])
        for k, q in enumerate(mine):
            q["role"] = 3 if k < max(2, len(mine) // 3) else 2 if k < len(mine) * 0.75 else 1
    carve(h, ports, r)

    gates = passages(h, (land > 0) & shore, ports, zone[::2, ::2])
    share(h, ports, gates)
    cuts_out[0] = 0
    for _ in range(4):                                # everyone holds at least two gates of its own
        poor = [w for w in range(1, 7) if sum(g["who"] == w and g["kind"] in ("held", "guns") for g in gates) < 2]
        made = sum(cut(h, ports, w, gates, r) for w in poor)
        cuts_out[0] += made
        if not made:
            break
        gates = passages(h, (land > 0) & shore, ports, zone[::2, ::2])
        share(h, ports, gates)
    names, waters = judge(h, ports, gates)
    entries(h, ports)
    g = pool(h)
    landfar = nd.distance_transform_edt(land == 0) * G
    groups = straits.group(gates, landfar)
    pois = [(name, tuple((np.argwhere(mark == k).mean(0) / 2).astype(int))) for name, k in (("дельта", 1), ("місто", 2), ("шахта", 3))]
    ring = straits.rank(groups, sea_map[0], pois, ports)
    straits.settle_guards(groups, ports, landfar)
    need = {"дельта": MIDDLE - 0.1, "місто": GREAT, "шахта": GREAT}
    sea_out["poi_shut"] = [(name, e, straits.blockade(g, dict(i=e[0], j=e[1]), need[name], landfar, reach=48)) for name, e in pois]
    bank, _ = nd.label(~(g < -GREAT), np.ones((3, 3)))
    small = np.bincount(bank.ravel()) * G * G < 5
    bank[small[bank]] = 0
    for q in ports:
        q["shut"] = {k: straits.blockade(g, q, v, landfar) for k, v in ((3, GREAT), (2, MIDDLE - 0.1)) if q["role"] >= k}
    sea_out["neutral"] = [dict(i=i, j=j, role=k, shut=straits.blockade(g, dict(i=i, j=j), {2: MIDDLE - 0.1, 1: 2.4}[k], landfar, reach=48)) for i, j, k in neutral]
    # how wide the great ships' way from the open inner sea into the city and the mine is
    room, sea_out["open"] = nd.distance_transform_edt(g < -GREAT) * G, []
    for name, e in pois[1:]:
        wide = 0.0
        for w in np.arange(0.5, 8.1, 0.5):
            part, _ = nd.label(room > w / 2, np.ones((3, 3)))
            heart_ = np.bincount(part[(sea_map[0] == 2) & (part > 0)], minlength=2).argmax()
            near_ = part[max(0, e[0] - 8):e[0] + 9, max(0, e[1] - 8):e[1] + 9]
            if not heart_ or not (near_ == heart_).any():
                break
            wide = float(w)
        sea_out["open"].append(wide)
    # the generator's own inner sea against the one found
    core_ = (zone[::2, ::2] == 2) & (g < -GREAT) & (bank == 0)
    sea_out.update(groups=groups, ring=ring, pois=pois, lines=[], regions=straits.regions(pois, straits.inner_lines(sea_map[0], on, bank), sea_map[0], g < -GREAT),
                   other=max([0.0] + [float((core_ & (sea_map[0] == k)).sum() * G * G) for k in range(3, int(sea_map[0].max()) + 1)]),
                   lost=float(np.mean(sea_map[0][core_] <= 1)) if core_.any() else 1.0)
    # the career begins on the outer plateau with the easier water
    easy = {w: float(np.mean(h[(plat == w) & (h < 0)] < -MIDDLE)) for w in (2, 3)}
    first = max(easy, key=easy.get)
    spot = np.argwhere(on == first).mean(0)
    start_out.update(who=next(q["who"] for q in ports if q["plat"] == first), at=spot, easy=easy[first], ports=[int((base == w).sum()) for w in (1, 2, 3)])
    return ports, gates, names, waters


start_out, sea_out = {}, {}


def entries(h, ports):
    """Where the fairway of a port on a plateau comes out, and whether shutting it shuts the port."""
    g = pool(h)
    for role in (3, 2):
        free = g < -(NEED[role] - 0.9)
        lab, _ = nd.label(free)
        big = lab == np.bincount(lab[lab > 0]).argmax()
        room = nd.distance_transform_edt(free)
        for q in ports:
            if q["role"] != role or not q["plat"] or len(q["path"]) < 5:
                continue
            # the narrowest place of the outer half of its way
            outer = q["path"][len(q["path"]) // 2:-1] or q["path"][-1:]
            i, j = min(outer, key=lambda c: room[c] + 0.02 * len(outer))
            yy, xx = np.ogrid[:M, :M]
            shut = free & ((yy - i) ** 2 + (xx - j) ** 2 > (room[i, j] + 1.5) ** 2)
            part, _ = nd.label(shut)
            sea = np.bincount(part[part > 0]).argmax()
            a, b = q["i"], q["j"]
            q["door"], q["sole"] = (int(i), int(j)), not (part[a - 3:a + 4, b - 3:b + 4] == sea).any()


def passages(h, coast, ports, zone):
    """Where two banks stand close and a great ship has no short way round."""
    free = pool(h) < -GREAT
    offing = nd.distance_transform_edt(~coast) * G
    lab, n = nd.label(~free, np.ones((3, 3)))
    area = np.bincount(lab.ravel()) * G * G
    small = area < 5
    lab[small[lab]] = 0                               # lone shoals do not make a passage
    dist, (si, sj) = nd.distance_transform_edt(lab == 0, return_indices=True)
    cell = lab[si, sj]
    # shut every strait narrower than w, for w from small to large: what parts from the sea then is a water of its own,
    # if somebody lives there or it is large, and its mouths are narrow for its size
    passable = lab == 0
    graph = grid(np.where(passable, (dist + 0.5) ** -4.0, np.inf))

    def spread(core):
        """Every cell goes to the water it is most openly joined with: the bounds run through the narrows, without holes."""
        start = np.flatnonzero((core > 0) & passable & ((nd.maximum_filter(core, 3) != nd.minimum_filter(core, 3))))
        _, _, source = dijkstra(graph, indices=start, min_only=True, return_predecessors=True)
        source = source.reshape(M, M)
        return np.where(passable, np.where(core > 0, core, np.where(source >= 0, core.ravel()[np.maximum(source, 0)], 0)), 0)
    core = spread(np.where(passable, zone, 0).astype(int))
    count = 2
    for w in (1, 1.5, 2, 3, 4.5, 6, 8, 10, 13, 16, 20, 25, 30, 36, 44):
        open_ = dist * G > w / 2
        for k in range(1, count + 1 if w <= 16 else 2):   # a water already found is parted only by a real strait
            bits, m = nd.label((core == k) & open_)
            if m < 2:
                continue
            area_ = np.bincount(bits.ravel(), minlength=m + 1) * G * G
            if w > 2:                                 # with the margins that the narrowing took
                away, (yi, xi) = nd.distance_transform_edt(bits == 0, return_indices=True)
                area_ = np.bincount(np.where(free & (away * G <= w / 2 + G), bits[yi, xi], 0).ravel(), minlength=m + 1) * G * G
            edge = set(np.unique(np.concatenate([bits[0], bits[-1], bits[:, 0], bits[:, -1]]))) - {0} if k == 1 else set()
            home = np.zeros(m + 1)
            reach = int((w / 2 + 3) / G)
            for q in ports:
                near_ = bits[max(0, q["i"] - reach):q["i"] + reach + 1, max(0, q["j"] - reach):q["j"] + reach + 1]
                home[np.unique(near_)] += 1
            good = [b for b in range(1, m + 1) if b not in edge and area_[b] >= 100 and (home[b] > 0 or area_[b] > 3000) and w < max(0.24 * area_[b] ** 0.5, 30.5 * (area_[b] > 8000))]
            if not good or k > 1 and len(good) < 2:
                continue
            rest = good if k == 1 else sorted(good, key=lambda b: -area_[b])[1:]
            stays = bits == max(good, key=lambda b: area_[b]) if k > 1 else np.isin(bits, list(edge))
            if k == straits.INNER:                    # the inner sea is one sea: only its lagoons are waters of their own
                rest = [b for b in rest if area_[b] < 1500]
                stays = ~np.isin(bits, rest)
            core[(core == k) & ~stays] = 0
            for b in rest:
                count += 1
                core[bits == b] = count
    waters = spread(core)
    gates = []

    def gate(comp, a, b):
        at = np.argwhere(comp)
        c = at[dist[comp].argmax()]
        near = np.argwhere(~passable[max(0, c[0] - 90):c[0] + 91, max(0, c[1] - 90):c[1] + 91]) + [max(0, c[0] - 90), max(0, c[1] - 90)]
        one = np.array([si[tuple(c)], sj[tuple(c)]])
        v, u = one - c, near - c
        far = np.hypot(*u.T) + 1e-6
        opposite = u @ v / (far * (np.hypot(*v) + 1e-6)) < -0.5
        two = near[np.where(opposite, far, 1e9).argmin()] if opposite.any() else 2 * c - one
        w = max(G, float(np.hypot(*(one - two)) * G - G))
        line = nd.binary_dilation(comp, np.ones((3, 3)))
        ends = []
        for k in (a, b):
            y = np.argwhere(free & ~line & (waters == k) & window(c, 12 + int(w / G)))
            if len(y) == 0:
                return
            ends.append(tuple(int(q) for q in y[np.hypot(*(y - c).T).argmin()]))
        gates.append(dict(w=w, i=int(c[0]), j=int(c[1]), a=tuple(map(int, one)), b=tuple(map(int, two)), line=line, ends=ends, sides=(int(a), int(b)),
                          kind="held" if w <= 3 else "guns" if w <= 10 else "wide" if w <= 25 else "loose"))

    def window(c, m):
        f = np.zeros((M, M), bool)
        f[max(0, c[0] - m):c[0] + m, max(0, c[1] - m):c[1] + m] = True
        return f
    big_ = nd.maximum_filter(waters, 3)
    low_ = nd.minimum_filter(np.where(waters > 0, waters, 9999), 3)
    bound = (waters > 0) & (big_ != low_)
    for a, b in {(int(p), int(q)) for p, q in zip(low_[bound], big_[bound])}:
        comps, m = nd.label(bound & (low_ == a) & (big_ == b), np.ones((3, 3)))
        for k in range(1, m + 1):
            gate(comps == k, a, b)

    # narrow ways through a bank, which shut nothing off but save a long way round
    cell = lab[si, sj]
    found = []
    for di, dj in ((0, 1), (1, 0)):
        a, b = np.s_[:M - di, :M - dj], np.s_[di:, dj:]
        i, j = np.nonzero((cell[a] != cell[b]) & (lab[a] == 0) & (offing[a] > 14))
        i2, j2 = i + di, j + dj
        wide = np.hypot(si[i, j] - si[i2, j2], sj[i, j] - sj[i2, j2]) * G - G
        found += [(w, i_, j_, si[i_, j_], sj[i_, j_], si[p, q], sj[p, q]) for w, i_, j_, p, q in zip(wide, i, j, i2, j2) if w <= 3]
    found.sort()
    tried = []
    for w, i, j, a0, a1, b0, b1 in found:
        if any(np.hypot(i - y, j - x) * G < 10 for y, x in tried) or any(np.hypot(i - g["i"], j - g["j"]) * G < 8 for g in gates):
            continue
        tried.append((i, j))
        line = np.zeros_like(free)
        for t in np.linspace(0, 1, int(w / G) * 3 + 8):
            line[int(round(a0 + (b0 - a0) * t)), int(round(a1 + (b1 - a1) * t))] = True
        line = nd.binary_dilation(line, np.ones((3, 3)))
        near = 14
        y0, x0 = max(0, i - near), max(0, j - near)
        here = np.s_[y0:i + near, x0:j + near]
        side, _ = nd.label((free & ~line)[here])
        rim_ = nd.binary_dilation(line[here], np.ones((3, 3)))
        touch = np.bincount(side[rim_], minlength=2); touch[0] = 0
        room = np.bincount(side.ravel(), minlength=len(touch))
        two = sorted(np.nonzero(touch)[0], key=lambda k: -room[k])[:2]
        if len(two) < 2 or room[two[1]] < 6:
            continue
        ends = []
        for k in two:
            y, x = np.nonzero((side == k) & rim_)
            ends.append((int(y[0] + y0), int(x[0] + x0)))
        k = int(waters[i, j])
        g = dict(w=float(max(w, G)), i=int(i), j=int(j), a=(int(a0), int(a1)), b=(int(b0), int(b1)), line=line, ends=ends, sides=(k, k), kind="held", short=True)
        if round_(free, [g], 60) > 45:
            gates.append(g)
    global sea_map
    sea_map = (waters, 1)
    return gates


def round_(free, group, limit):
    """Km from one side of a strait to the other when it, with its neighbours round the same islets, is shut."""
    g, m = group[0], int(limit / G * 0.75) + 8
    i0, j0 = max(0, g["i"] - m), max(0, g["j"] - m)
    win = np.s_[i0:g["i"] + m, j0:g["j"] + m]
    f = free[win].copy()
    for t in group:
        f &= ~t["line"][win]
    (a0, a1), (b0, b1) = g["ends"]
    d = dijkstra(grid(np.where(f, G, np.inf)), indices=(a0 - i0) * f.shape[1] + a1 - j0, limit=limit)
    d = d[(b0 - i0) * f.shape[1] + b1 - j0]
    return float(d) if np.isfinite(d) else float(limit)


def judge(h, ports, gates):
    """Where each strait leads and how much longer the way is without it."""
    free = pool(h) < -GREAT
    whole, ocean = sea_map
    _, (ni, nj) = nd.distance_transform_edt(whole == 0, return_indices=True)
    for q in ports:
        q["water"] = int(whole[ni[q["i"], q["j"]], nj[q["i"], q["j"]]])
    names = {ocean: "океан", 0: "мілина"}
    inner = sorted({k for g in gates for k in g["sides"]} - {ocean, 0}, key=lambda k: -(whole == k).sum())
    names.update({k: "море" if k == 2 else "АБВГҐДЕЄЖЗИІКЛМНОПРСТУФХЦЧШЩЮЯ"[i % 30] for i, k in enumerate(inner)})
    left = list(gates)
    while left:
        group = [left.pop(0)]
        for g in list(left):
            if set(g["sides"]) == set(group[0]["sides"]) and "short" not in g and "short" not in group[0] and any(np.hypot(g["i"] - t["i"], g["j"] - t["j"]) * G < (g["w"] + t["w"]) / 2 + 20 for t in group):
                group.append(g); left.remove(g)
        far = round_(free, group, 250)
        if far < max(15, group[0]["w"]) and "short" not in group[0]:   # the next strait does as well: they count as one
            more = [g for g in left if set(g["sides"]) == set(group[0]["sides"]) and "short" not in g and np.hypot(g["i"] - group[0]["i"], g["j"] - group[0]["j"]) * G < 45]
            left = [g for g in left if not any(g is t for t in more)]
            group += more
            far = round_(free, group, 250) if more else far
        for g in group:
            g["round"] = far
    waters = []
    for k in inner:
        at = np.argwhere(whole == k)
        d = nd.distance_transform_edt(whole == k)
        waters.append(dict(name=names[k], area=len(at) * G * G, at=np.unravel_index(d.argmax(), d.shape), id=k,
                           ports=sum(q["water"] == k for q in ports), mouths=sorted((g["w"] for g in gates if k in g["sides"] and "short" not in g), reverse=True)))
    return names, waters


sea_map = None


def share(h, ports, gates):
    """A held gate is the nearest port's. Every nation must come to the ocean past no foreign held gate."""
    held = [g for g in gates if g["kind"] == "held"]
    for g in gates:
        q = min(ports, key=lambda q: np.hypot(q["i"] - g["i"], q["j"] - g["j"]))
        g["who"] = q["who"]
    free = pool(h) < -GREAT

    def out(who, but=None):
        f = free.copy()
        for g in held:
            if g["who"] != who and g is not but:
                f &= ~g["line"]
        lab, _ = nd.label(f)
        rim = set(np.unique(np.concatenate([lab[0], lab[-1], lab[:, 0], lab[:, -1]]))) - {0}
        ok = 0
        for q in ports:
            if q["who"] == who and q["role"] == 3:
                ok += bool(rim & set(np.unique(lab[q["i"] - 3:q["i"] + 4, q["j"] - 3:q["j"] + 4])))
        return ok

    for who in range(1, 7):
        if out(who) == 0:
            for g in sorted((g for g in held if g["who"] != who), key=lambda g: min(np.hypot(q["i"] - g["i"], q["j"] - g["j"]) for q in ports if q["who"] == who)):
                if out(who, g):
                    g["who"] = who; g["moved"] = True
                    break
    gates_out.clear()
    gates_out.update({w: (out(w), sum(q["who"] == w and q["role"] == 3 for q in ports)) for w in range(1, 7)})


gates_out, cuts_out = {}, [0]


def relief(h, mark, waters):
    """The world seen from above: depths by the ships that they bear, the inner sea green, the lagoons violet."""
    stops = [-3400, -2200, -1200, -400, -80, -30, -20, -8.1, -8, -4.6, -4.5, -2, -1.9, 0]
    cols = [(9, 22, 58), (14, 36, 84), (20, 52, 108), (28, 74, 134), (38, 98, 158), (46, 116, 172), (56, 132, 184), (74, 156, 196),
            (104, 186, 204), (128, 204, 204), (166, 220, 196), (190, 226, 190), (240, 222, 160), (246, 230, 172)]
    land = ([0, 25, 250, 700, 1400], [(196, 188, 128), (134, 150, 88), (112, 128, 76), (128, 112, 80), (150, 134, 112)])
    im = np.stack([np.where(h > 0, np.interp(h, land[0], [c[k] for c in land[1]]), np.interp(h, stops, [c[k] for c in cols])) for k in range(3)], -1)
    mark = mark % 10
    im[(mark == mainland.MARSH) & (h > 0)] = (118, 156, 96)
    gy, gx = np.gradient(np.where(h > 0, h * np.where(mark == mainland.LAND, 4.5, 1.3), h * 0.22))
    im *= np.clip(1 + (-gx - gy) * 0.0042, 0.62, 1.35)[..., None]
    w = np.repeat(np.repeat(waters, 2, 0), 2, 1)
    wet = h <= 0
    im[(w == 2) & wet] = im[(w == 2) & wet] * 0.72 + np.array([20, 120, 90]) * 0.42      # the inner sea is green, the lesser waters violet
    im[(w > 2) & wet] = im[(w > 2) & wet] * 0.72 + np.array([120, 50, 150]) * 0.42
    return Image.fromarray(np.clip(im, 0, 255).astype(np.uint8))


def draw(h, wind, plat, mark, seed, path):
    ports, gates, names, waters = plan(h, wind, plat, mark, seed)
    img = Image.new("RGB", (N + 320, N), (250, 247, 236))
    mark = mark % 10
    img.paste(relief(h, mark, sea_map[0]))
    g = ImageDraw.Draw(img)
    font = ImageFont.truetype("segoeui.ttf", 22)
    size = islands(h)
    big = [s for s in size if s >= 1]
    g.rectangle((0, 0, 520, 40), fill=(250, 247, 236)); g.text((12, 5), f"сід {seed}: 400 × 400 км, островів від 1 км²: {len(big)}", font=font, fill=(20, 20, 20))
    rows = [("суша", (134, 150, 88)), ("0–2 м: риф, мілина", (240, 222, 160)), ("2–4,6 м: малі", (166, 220, 196)), ("4,6–8 м: середні", (104, 186, 204)), ("8–30 м: усі", (56, 132, 184)), ("глибоке море", (14, 36, 84))]
    for i, (s, c) in enumerate(rows):
        g.rectangle((N + 16, 60 + i * 34, N + 50, 84 + i * 34), fill=c, outline=(60, 60, 60)); g.text((N + 60, 55 + i * 34), s, font=font, fill=(20, 20, 20))
    for i, (c, s) in enumerate((((120, 255, 120), "тримають форти"), ((255, 235, 90), "корабель, або з фортами"), ((255, 90, 90), "лише армада"), ((255, 150, 150), "коло: район армади"))):
        g.line((N + 16, 300 + i * 34, N + 50, 300 + i * 34), fill=c, width=6); g.text((N + 60, 285 + i * 34), s, font=font, fill=(20, 20, 20))
    g.text((N + 16, 425), "число: черга; ?: невідомий\nзелене: внутрішнє море", font=font, fill=(20, 20, 20))
    for i, (k, s) in enumerate(((10, "порт для всіх кораблів"), (8, "порт для середніх"), (6, "порт для малих"))):
        g.ellipse((N + 33 - k, 515 + i * 34 - k, N + 33 + k, 515 + i * 34 + k), fill=(250, 200, 40), outline=(0, 0, 0), width=2); g.text((N + 60, 499 + i * 34), s, font=font, fill=(20, 20, 20))
    g.line((N + 16, 690, N + 216, 690), fill=(20, 20, 20), width=4); g.text((N + 226, 674), "50 км", font=font, fill=(20, 20, 20))
    g.ellipse((N - 130, 20, N - 20, 130), fill=(250, 247, 236), outline=(20, 20, 20))
    c, w = np.array([N - 75, 75]), wind * 42
    g.line((*(c + w), *(c - w)), fill=(20, 20, 20), width=4); g.ellipse((*(c - w - 7), *(c - w + 7)), fill=(20, 20, 20))
    flags = [None, (214, 48, 49), (250, 200, 40), (240, 128, 30), (170, 90, 215), (40, 190, 90), (245, 245, 245)]
    plain = img.copy()
    px = lambda e: (float(2 * e[1] + 1), float(2 * e[0] + 1))

    def fort(g, e, col):
        x, y = px(e)
        g.rectangle((x - 7, y - 7, x + 7, y + 7), fill=col, outline=(0, 0, 0), width=2)

    def ship(g, lines, col):
        x, y = np.mean([px(e) for l in lines for e in l], 0)
        g.polygon([(x - 13, y - 4), (x + 13, y - 4), (x + 7, y + 7), (x - 7, y + 7)], fill=col, outline=(0, 0, 0), width=2)

    paint = {"fort": (120, 255, 120), "forts": (120, 255, 120), "ship": (255, 235, 90), "both": (255, 235, 90), "ships": (255, 235, 90), "fleet": (255, 90, 90)}
    for t in sea_out["groups"]:
        lines = [(q["a"], q["b"]) for q in t["gates"]]
        for a, b in lines:
            g.line((*px(a), *px(b)), fill=paint[t["how"]], width=5)
        for e in t["forts"]:
            fort(g, e, flags[t["who"]])
        if t["how"] in ("ship", "ships", "both") and not t.get("hidden"):
            ship(g, lines, flags[t["who"]])
        if t.get("hidden"):
            x, y = px(t["at"])
            g.ellipse((x - 11, y - 11, x + 11, y + 11), fill=(70, 80, 110), outline=(255, 255, 255), width=2)
            g.text((x, y - 1), "?", font=font, fill=(255, 255, 255), anchor="mm")
        if "rank" in t:
            x, y = px(t["at"])
            g.text((x + 14, y - 14), str(t["rank"]), font=font, fill=(255, 255, 255), stroke_width=3, stroke_fill=(0, 0, 0))
    for (y, x), rad in sea_out["regions"]:
        x, y, rad = float(2 * x), float(2 * y), rad / C
        for k in range(0, 360, 12):
            g.arc((x - rad, y - rad, x + rad, y + rad), k, k + 7, fill=(255, 110, 110), width=4)
    for t in sea_out["lines"]:
        g.line((*px(t["a"]), *px(t["b"])), fill=(90, 235, 255), width=4)
        x, y = np.mean([px(t["a"]), px(t["b"])], 0)
        g.text((x + 6, y), f"{t['w']:.0f}", font=font, fill=(90, 235, 255), stroke_width=3, stroke_fill=(10, 20, 50))
    for q in sea_out["neutral"]:
        (x, y), k = px((q["i"], q["j"])), 4 + 2 * q["role"]
        g.rectangle((x - k, y - k, x + k, y + k), fill=(255, 215, 60), outline=(0, 0, 0), width=2)
    for name, e in sea_out["pois"]:
        x, y = px(e)
        g.regular_polygon((x, y, 17), 5, fill=(255, 215, 60), outline=(0, 0, 0))
        g.text((x, y + 30), name, font=font, fill=(255, 235, 140), anchor="mm", stroke_width=3, stroke_fill=(0, 0, 0))
    y, x = 2 * start_out["at"]
    g.text((x, y), "СТАРТ", font=ImageFont.truetype("segoeuib.ttf", 34), fill=(255, 240, 150), anchor="mm", stroke_width=4, stroke_fill=(10, 20, 50))
    for q in ports:
        x, y, k = 2 * q["j"] + 1, 2 * q["i"] + 1, 4 + 2 * q["role"]
        g.ellipse((x - k, y - k, x + k, y + k), fill=flags[q["who"]], outline=(0, 0, 0), width=2)
    big_font = ImageFont.truetype("segoeuib.ttf", 40)
    for w in waters:
        y, x = 2 * w["at"][0], 2 * w["at"][1]
        g.text((x, y), "ВНУТРІШНЄ МОРЕ" if w["id"] == 2 else w["name"], font=big_font, fill=(255, 255, 255), anchor="mm", stroke_width=3, stroke_fill=(10, 20, 50))
    HOW = {"fort": "форт", "forts": "2 форти", "ship": "корабель", "ships": "2 кораблі", "both": "форт+кор.", "fleet": "армада"}
    y = 740
    need = np.sum([straits.units(t["how"], t["forts"]) for t in sea_out["ring"]] or [(0, 0, 0)], 0)
    g.text((N + 16, 1500), f"Закрити все море:\n{need[0]} фортів, {need[1]} кораблів,\n{need[2]} армад", font=font, fill=(20, 20, 20))
    g.text((N + 16, y), "Черга: км, чим, частка\nшляхів, довше на км", font=font, fill=(20, 20, 20)); y += 66
    for t in sea_out["ring"][:22]:
        g.text((N + 16, y), f"{t['rank']}. {t['w']:.0f} {HOW[t['how']]} {t['share']:.0%} +{t.get('longer', 0):.0f}", font=font, fill=(20, 20, 20)); y += 30
    img.save(path)
    # the second picture: how every port can be shut
    g = ImageDraw.Draw(plain)
    g.rectangle((N, 0, N + 320, N), fill=(250, 247, 236))
    for q in ports:
        cut_ = q["shut"].get(q["role"])
        x, y = px((q["i"], q["j"]))
        if cut_ and cut_["how"] != "shut":
            for a, b in cut_["lines"]:
                g.line((x, y, *np.mean([px(a), px(b)], 0)), fill=flags[q["who"]], width=1)
                g.line((*px(a), *px(b)), fill=paint[cut_["how"]], width=5)
            for e in cut_["forts"]:
                fort(g, e, (235, 235, 235))
            for l in cut_["ships"]:
                ship(g, [l], (235, 235, 235))
        k = 4 + 2 * q["role"]
        g.ellipse((x - k, y - k, x + k, y + k), fill=flags[q["who"]], outline=(0, 0, 0), width=2)
    for name, e, cut_ in sea_out["poi_shut"]:
        x, y = px(e)
        if cut_:
            for a, b in cut_["lines"]:
                g.line((*px(a), *px(b)), fill=paint[cut_["how"]], width=7)
        g.regular_polygon((x, y, 17), 5, fill=(255, 215, 60), outline=(0, 0, 0))
        g.text((x, y + 30), name, font=font, fill=(255, 235, 140), anchor="mm", stroke_width=3, stroke_fill=(0, 0, 0))
    for i, (c, s) in enumerate((((120, 255, 120), "порт замикають форти"), ((255, 235, 90), "корабель, або з фортами"), ((255, 90, 90), "лише армада"))):
        g.line((N + 16, 60 + i * 34, N + 50, 60 + i * 34), fill=c, width=6); g.text((N + 60, 45 + i * 34), s, font=font, fill=(20, 20, 20))
    g.text((N + 16, 160), "Лінія: де найдешевше\nперекрити порт ворогові\nдля його кораблів,\nне ближче 3 км до порту", font=font, fill=(20, 20, 20))
    plain.save(path.replace("ports", "blockade"))
    count = lambda k: "/".join(str(sum(bool(q["shut"].get(k)) and q["shut"][k]["how"] in w for q in ports)) for w in (("fort",), ("ship",), ("fleet",), ("shut",)))
    print(f"seed {seed}: inner sea lost {sea_out['lost']:.1%}; largest lagoon {sea_out['other']:.0f} km2; ring {len(sea_out['ring'])} straits: " + " ".join(f"{t['w']:.0f}{t['how']}" for t in sea_out["ring"]) + f"; inner lines {[round(t['w']) for t in sea_out['lines']]}; places {len(sea_out['pois'])}; to shut the sea {need.tolist()}")
    print(f"seed {seed}: open way city/mine {sea_out['open']} km; forts {sum(len(t['forts']) for t in sea_out['groups'])} at {sum(bool(t['forts']) for t in sea_out['groups'])} straits, hidden {sum(bool(t.get('hidden')) for t in sea_out['groups'])}; places " + ", ".join(f"{q} {c['w']:.1f} km {c['how']} by {len(c['lines'])}" if c and c["how"] != "shut" else f"{q} CUT OFF" for q, _, c in sea_out['poi_shut']) + '; havens shut off ' + str(sum(q['shut'] is None or q['shut']['how'] == 'shut' for q in sea_out['neutral'])))
    print(f"seed {seed}: ports shut by forts/ship/fleet/always shut: great {count(3)}, middling {count(2)}; no answer {sum(v is None for q in ports for v in q['shut'].values())}")
    doors = [q for q in ports if "door" in q]
    f = pool(h) < -GREAT
    for t in gates:
        f &= ~t["line"]
    lab, n = nd.label(f)
    w = np.where(sea_map[0] > 0, sea_map[0], 0)
    lo, hi = nd.minimum(np.where(w > 0, w, 9999), lab, range(1, n + 1)), nd.maximum(w, lab, range(1, n + 1))
    leaks = sum(1 for p, q in zip(lo, hi) if q > 0 and p != q)
    main, _ = nd.label(h[::2, ::2] > 0)
    inland = sum(not (nd.binary_dilation(f[max(0, q["i"] - 40):q["i"] + 41, max(0, q["j"] - 40):q["j"] + 41]).any()) for q in ports)
    print(f"seed {seed}: holes in the bounds {leaks}, ports with no deep sea within 20 km {inland}")
    print(f"seed {seed}: plateau ports {start_out['ports']}, start water for middling {start_out['easy']:.0%}; port doors {len(doors)}, sole {sum(q['sole'] for q in doors)}")
    print(f"seed {seed}: waters " + "; ".join(f"{w['name']} {w['area']:.0f} km2, {w['ports']} ports, ways in " + "/".join(f"{q:.0f}" for q in w["mouths"]) for w in waters))
    print(f"seed {seed}: the way round, km (250 = none nearer): " + " ".join(f"{names[t['sides'][0]]}-{names[t['sides'][1]]}:{t['w']:.0f}>{t['round']:.0f}" for t in gates))
    print(f'seed {seed}: islands over 200/100/50/20/5/1 km2: ' + '/'.join(str(sum(q >= m for q in size)) for m in (200, 100, 50, 20, 5, 1)) + f', all their land {sum(size):.0f} km2')
    sea = h <= 0
    held = [g for g in gates if g["kind"] == "held"]
    print(f"seed {seed}: ports {len(ports)} (great/middling/small " + "/".join(str(sum(q["role"] == k for q in ports)) for k in (3, 2, 1)) + f"), fairways up to {max(q['way'] for q in ports):.0f} km; gates held/under guns/wide/loose " + "/".join(str(sum(g["kind"] == k for g in gates)) for k in ("held", "guns", "wide", "loose")) + f", shortcuts among them {sum('short' in g for g in gates)}"
          + "; by nation: " + ", ".join(f"{sum(q['who'] == w for q in ports)} ports {sum(g['who'] == w for g in held)}+{sum(g['who'] == w and g['kind'] == 'guns' for g in gates)} gates out {gates_out[w][0]}/{gates_out[w][1]}" for w in range(1, 7)) + f"; gates handed over {sum('moved' in g for g in held)}, valleys cut {cuts_out[0]}")
    print(f"seed {seed}: islands from 1 km2 {len(big)}, largest {', '.join(f'{s:.0f}' for s in size[:4])} km2, smaller specks {len(size) - len(big)}; of the sea: 0-2 m {np.mean(h[sea] > -2):.1%}, 2-8 m {np.mean((h[sea] <= -2) & (h[sea] > -8)):.1%}, 8-30 m {np.mean((h[sea] <= -8) & (h[sea] > -30)):.1%}")


if __name__ == "__main__":
    os.makedirs(sys.argv[1], exist_ok=True)
    for s in map(int, sys.argv[2:]):
        draw(*build(s), s, os.path.join(sys.argv[1], f"ports{s}.png"))
