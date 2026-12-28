"""The mainland (#362): a plain cut by its own rivers, low ranges where the island arc runs ashore, a great river's delta.
The land is grown from a drainage net (slope falls with the river's catchment), then the sea rises and drowns the valleys:
estuaries on the plain, rias in the hills. The city's and the mine's harbours are such valleys. Used by seabed.py; km."""
import numpy as np
from scipy import ndimage as nd
from scipy.sparse import coo_matrix
from scipy.sparse.csgraph import dijkstra

C, G = 0.25, 0.5
MOUTH, CITY, MINE = 1, 2, 3                           # single points of the mark
MARSH, SPIT, LAND = 4, 5, 6                           # the delta, barrier islands and spits, the mainland proper
RISE = 13.0                                           # metres that the sea has risen by


def near(x, y, line, reach):
    """Distance to a polyline and the place along it, 0..1, for the cells within reach."""
    line = np.asarray(line, np.float32)
    lo, hi = line.min(0) - reach, line.max(0) + reach
    i0, i1 = (int(np.clip(q / C, 0, x.shape[0])) for q in (lo[1], hi[1] + C))
    j0, j1 = (int(np.clip(q / C, 0, x.shape[1])) for q in (lo[0], hi[0] + C))
    p, q = x[i0:i1, j0:j1], y[i0:i1, j0:j1]
    best, at = np.full(p.shape, 1e9, np.float32), np.zeros(p.shape, np.float32)
    n = len(line) - 1
    for k in range(n):
        a, e = line[k], line[k + 1] - line[k]
        t = np.clip(((p - a[0]) * e[0] + (q - a[1]) * e[1]) / (e @ e + 1e-9), 0, 1)
        s = np.hypot(p - a[0] - t * e[0], q - a[1] - t * e[1])
        less = s < best
        best[less] = s[less]; at[less] = (k + t[less]) / n
    return np.s_[i0:i1, j0:j1], best, at


def smooth(line, k=5):
    line = np.asarray(line, float)
    if len(line) < 5:
        return line
    pad = np.concatenate([np.repeat(line[:1], k, 0), line, np.repeat(line[-1:], k, 0)])
    w = np.hanning(2 * k + 3)[1:-1]; w /= w.sum()
    out = np.stack([np.convolve(pad[:, c], w, "valid") for c in (0, 1)], 1)
    return np.concatenate([line[:1], out, line[-1:]])


class Net:
    """Rivers of the land: every cell's way down to the sea."""

    def __init__(self, d, rough):
        self.H, self.W = H, W = d.shape
        land = d < 0
        ids = np.arange(H * W).reshape(H, W)
        area = np.ones(H * W)
        shore = np.flatnonzero((nd.binary_dilation(land) & ~land).ravel())
        for _ in range(3):
            cost = (np.exp(1.5 * rough) / area.reshape(H, W) ** 0.3)
            A, B, V = [], [], []
            for di, dj, w in ((0, 1, 1), (1, 0, 1), (1, 1, 1.414), (1, -1, 1.414)):
                a = np.s_[:H - di, max(0, -dj):W - max(0, dj)]; b = np.s_[di:, max(0, dj):W + min(0, dj)]
                ok = (land[a] | land[b])
                p, q, v = ids[a][ok], ids[b][ok], (w * (cost[a] + cost[b]))[ok]
                A += [p, q]; B += [q, p]; V += [v, v]
            graph = coo_matrix((np.concatenate(V), (np.concatenate(A), np.concatenate(B))), (H * W, H * W)).tocsr()
            far, down, _ = dijkstra(graph, indices=shore, min_only=True, return_predecessors=True)
            self.order = np.argsort(far)[:int(np.isfinite(far).sum())]
            self.down = down
            area = self.gather(np.full(H * W, G * G))
        self.land, self.area = land, area

    def gather(self, own):
        total, down = own.tolist(), self.down.tolist()
        for k in self.order[::-1].tolist():
            if down[k] >= 0:
                total[down[k]] += total[k]
        return np.array(total)

    def rise(self, area, uplift):
        """Heights at which every river carries off what its land rises by."""
        k = np.arange(self.H * self.W); p = np.maximum(self.down, 0)
        run = G * np.where((k // self.W != p // self.W) & (k % self.W != p % self.W), 1.414, 1.0)
        up = (np.minimum(uplift.ravel() * area ** -0.45, 260) * run).tolist()
        z, down = [0.0] * len(up), self.down.tolist()
        for k in self.order.tolist():
            if down[k] >= 0:
                z[k] = z[down[k]] + up[k]
        return np.array(z)

    def way(self, k):
        """The way down from a cell to the sea, points in km."""
        out = []
        while k >= 0:
            out.append(((k % self.W + 0.5) * G, (k // self.W + 0.5) * G)); k = self.down[k]
        return np.array(out)


class Shore:
    def __init__(self, r, d, D, x, y, n8, n5, n45, n14, cx, a):
        """d: rough signed distance to the shore, D: distance from the island arc's crest."""
        self.D = D
        self.x, self.y, self.n8, self.n5, self.n45, self.n14 = x, y, n8, n5, n45, n14
        n = d.shape[0]
        rows = 240                                    # the back 120 km hold the mainland
        q = np.s_[:rows * 2:2, ::2]
        self.side = side = r.choice([-1, 1])          # the mine's end of the arc
        range_ = np.exp(-(D / 8) ** 2) * (np.abs(x - cx) > 0.6 * a)
        d = d - 8 * range_ * (y < 75)                 # the ranges run out as capes to meet the arc
        dq, xq, yq = d[q], x[q], y[q]
        toward = nd.zoom(nd.gaussian_filter(d[::4, ::4], 14, mode="nearest"), 4, order=1)     # the shore's general run
        gy, gx = np.gradient(toward[q])
        long = np.hypot(gx, gy) + 1e-6
        self.out = np.stack([gx / long, gy / long], -1)

        def ahead(far):                               # how far off the shore one is after so many km out to sea
            j, i = ((p + far * self.out[..., c]) / G for c, p in ((0, xq), (1, yq)))
            return dq[np.clip(i, 0, rows - 1).astype(int), np.clip(j, 0, dq.shape[1] - 1).astype(int)]
        off = 5 + 1.2 * n8[q]                         # the old shore, before the sea rose
        net = Net(dq - off, 0.6 * n8[q] + 0.55 * n5[q] + 0.35 * r.standard_normal(dq.shape))
        W = net.W
        flat = lambda i, j: i * W + j

        # the great river comes over the back edge and leaves near the wanted place
        want = cx - side * 0.45 * a
        best, open_ = None, np.minimum(ahead(18) - 13, ahead(32) - 24)
        for j in range(int((want - 55) / G), int((want + 55) / G), 4):
            if 4 < j < W - 4:
                w = net.way(flat(1, j))
                dw = dq[(w[:, 1] / G).astype(int), (w[:, 0] / G).astype(int)]
                k = int(np.argmax(dw > -4.5))
                miss = abs(w[k, 0] - want) + 0.4 * abs(w[0, 0] - want) + 4 * max(0, -open_[int(w[k, 1] / G), int(w[k, 0] / G)])
                if best is None or miss < best[0]:
                    best = (miss, flat(1, j), w, k)
        _, spring, w, k = best
        self.trunk, self.apex = smooth(w[:k + 1], 6), w[k]
        own = np.full(net.H * W, G * G); own[spring] = 30000
        area = net.gather(own)
        delta = np.hypot(xq - self.apex[0], yq - self.apex[1])

        # a plain, a few bluffs, and low ranges where the arc runs ashore
        hills = range_[q] * np.clip((78 - yq) / 20, 0, 1)
        bluff = np.clip((n14[q] - 1.1) * 2.2, 0, 1) * (delta > 40)
        uplift = (10 + 3 * n45[q] + 30 * bluff + 115 * hills) * (1 - 0.65 * np.exp(-(delta / 26) ** 2))
        z = net.rise(area, np.maximum(uplift, 3)).reshape(net.H, W)

        # harbours: large drowned valleys, one amid the shore, one under the range on the inner sea's side
        river = area.reshape(net.H, W)

        def valley(score, inland, sink, width):
            """The best valley near the shore; its cell some km up from the mouth; the ground sinks round it."""
            nonlocal z
            m = flat(*np.unravel_index(np.where((dq > -4) & (dq < -1) & (yq > 16), score - 0.5 * np.maximum(0, 11 - ahead(15)), -1e9).argmax(), dq.shape))
            kids = {}
            for c, p in enumerate(net.down):
                if p >= 0:
                    kids.setdefault(p, []).append(c)
            head, far = m, 0
            while far < inland and head in kids:      # up along the largest stream
                nxt = max(kids[head], key=lambda c: area[c])
                if nxt // W < 24 or area[nxt] < 1.5:
                    break
                head = nxt; far += G
            way = smooth(net.way(head), 4)
            on, s, _ = near(x[:rows * 2], y[:rows * 2], way, 60)
            near_ = np.full((rows * 2, n), 99.0, np.float32); near_[on] = s
            s = near_[::2, ::2] * (1 + 0.25 * n8[q])
            z = z - sink * np.exp(-(s / width) ** 2)
            return way
        lone = np.where(delta > 48, 0, -1e6)
        self.city = valley(np.log(river) - ((xq - cx) / 16) ** 2 + lone, 9, 21, 6.0)
        inner = np.exp(-((D[q] + 15) / 5) ** 2) * (np.sign(xq - cx) == side)
        self.mine = valley(np.log(river) + 9 * inner + np.where(inner > 0.1, 0, -1e5), 5, 34, 1.7)

        fine = nd.zoom(nd.gaussian_filter(z, 0.7), 2, order=1)[:rows * 2, :n]
        fine = fine + (0.9 * n5 + 1.2 * n8)[:rows * 2]
        land = np.full(d.shape, -99.0, np.float32)
        inside = nd.zoom((net.land).astype(np.float32), 2, order=1)[:rows * 2, :n] > 0.5
        land[:rows * 2] = np.where(inside, fine - RISE, -99)
        back = y < 5
        land[back] = np.maximum(land[back], 4)
        self.d, self.ground = d, land
        self._delta(r)
        dry = self.ground > 0
        wet = nd.distance_transform_edt(~dry) * C
        self.off = np.where(dry, -nd.distance_transform_edt(dry) * C, wet)
        self.mark = np.where(dry, np.where(self.marsh, MARSH, LAND), 0).astype(np.int8)

    def _delta(self, r):
        """The river's own plain, bulging out to sea and merged softly with the shore; its arms."""
        x, y, n8, n5 = self.x, self.y, self.n8, self.n5
        i, j = int(self.apex[1] / G), int(self.apex[0] / G)
        ax = self.out[i, j]
        head = np.arctan2(ax[0], ax[1])
        dx, dy = x - self.apex[0], y - self.apex[1]
        v, u = dx * ax[0] + dy * ax[1], dx * ax[1] - dy * ax[0]
        self.v, self.u = v, u
        body = (np.hypot(u / 25, (v - 1) / 17) - 1) * 16 + 1.5 * n8 + 1.2 * self.n14
        k = 4.0
        rim = -k * np.logaddexp(-np.clip(self.d, -60, 60) / k, -np.clip(body, -60, 60) / k)       # a soft union
        plain = (rim < 0) & (self.ground < 3.5 + 30 * np.clip((-1 - body) / 5, 0, 1) * np.clip((v + 3) / 5, 0, 1)) & (np.hypot(dx, dy) < 48) & (body < 16)
        on, s, _ = near(x, y, self.trunk, 9)
        vale = np.zeros(x.shape, bool)
        vale[on] = (s < 4.5 + 1.5 * n8[on]) & (self.ground[on] < 7)
        self.marsh = plain | vale
        soft = 1.2 + 0.4 * n5
        pond = (n5 + 0.5 * n8 > 1.55) & plain & (rim > -14)
        self.ground = np.where(self.marsh, np.where(pond, -1.2, np.maximum(soft, 0.4)), self.ground)

        self.arms, self.tips = [], []

        def grow(p, ang, length, width, level, main):
            line, bias = [p], r.normal(0, 0.03)
            for _ in range(int(length)):
                ang = (0.9 if main else 0.965) * ang + r.normal(0, 0.1) + bias    # every arm seeks the sea
                p = (p[0] + np.sin(head + ang), p[1] + np.cos(head + ang))
                line.append(p)
            self.arms.append((smooth(line, 3), width, main, level))
            if level < 2 and (main or r.random() < 0.8):
                f, g = r.uniform(0.25, 0.5, 2)
                grow(p, ang - f, r.uniform(9, 15), width * (1 if main and f < g else 0.72), level + 1, main and f < g)
                grow(p, ang + g, r.uniform(9, 15), width * (1 if main and f >= g else 0.72), level + 1, main and f >= g)
            else:
                self.tips.append((p, ang, main))
        lead = r.integers(3)
        for k, ang in enumerate((-0.7, r.uniform(-0.15, 0.15), 0.7)):
            grow(tuple(self.apex), ang, r.uniform(9, 13), 0.95 if k == lead else 0.5, 0, k == lead)
        self.head = head

    def approach(self, r, way, h, plat):
        """The way from a harbour's head down its valley and out to the open sea, keeping off the shore."""
        line = [tuple(q) for q in way]
        i, j = (int(np.clip(q / G, 0, m - 1)) for q, m in zip(line[-1][::-1], self.out.shape))
        o = np.arctan2(self.out[i, j, 0], self.out[i, j, 1])
        cell = lambda p: (int(np.clip(p[1] / C, 0, h.shape[0] - 1)), int(np.clip(p[0] / C, 0, h.shape[1] - 1)))
        go = lambda p, a, far: (p[0] + far * np.sin(a), p[1] + far * np.cos(a))
        turn, wave, course = r.uniform(0, 6), r.uniform(11, 17), o
        for m in range(70):
            p = line[-1]
            def worth(a):                             # clear of the shore, into the inner sea and not across the arc, to deep water
                ahead = [cell(go(p, o + a, far)) for far in (2, 4, 7, 11)]
                return min(self.off[c] for c in ahead[:3]) - 2.5 * abs(a) - 0.8 * sum(max(0, self.D[c] + 17) for c in ahead[1:]) / 3 + sum(h[c] < -9 for c in ahead)
            best = max(np.linspace(-1.5, 1.5, 31), key=worth)
            course += 0.5 * (o + best - course)
            p = go(p, course + 0.25 * np.sin(m * 2 * np.pi / wave + turn), 1.0)
            line.append(p)
            if h[cell(p)] < -28 or m > 4 and plat[cell(p)]:
                break
        return smooth(line, 3), len(way) / len(line)

    def finish(self, r, h, W, plat):
        """Everything the river and the waves have laid on the sea's floor, and the ways into the harbours."""
        x, y, n8, n5, n14 = self.x, self.y, self.n8, self.n5, self.n14
        h, mark = h.copy(), self.mark.copy()

        # the delta's front and its fingers of levees
        net = np.full(h.shape, 99.0, np.float32)
        parts = []
        for line, width, main, level in self.arms:
            on, s, t = near(x, y, line, 27)
            parts.append((on, s, t, width, main, level))
            net[on] = np.minimum(net[on], s + (2.6 * t if level == 2 else 0))
        sea = h < 0
        front = (net < 27) & sea & (mark == 0)
        h[front] = np.maximum(h[front], np.interp(net[front], [0, 5, 9, 14, 20, 27], [-1.5, -3.5, -9, -26, -300, -2200]))
        marsh = (net < 2.6 + 1.2 * n8) & (h < 1.2) & (mark != LAND)
        h[marsh] = np.where((n5 + 0.4 * n8)[marsh] > 0.8, -1.1, 1.2)
        mark[marsh] = MARSH
        hill = (mark == LAND) & (h > 4)               # lesser arms do not cut through hills
        for on, s, t, width, main, level in parts:
            k = tuple_(on, s < width + 0.7 - (0.45 * t if level == 2 else 0))
            h[k] = np.maximum(h[k], 2); mark[k] = np.where(mark[k] == LAND, LAND, MARSH)
        for on, s, t, width, main, level in parts:
            k = tuple_(on, (s < width * (1 - 0.15 * t)) & (main | ~hill[on]))
            h[k] = np.minimum(h[k], -7.2 if main else -4.3)
        on, s, t = near(x, y, self.trunk, 3)
        k = tuple_(on, s < 1.0 + 0.12 * n8[on])
        h[k] = -7.4
        for p, ang, main in self.tips:                # the bars before the mouths
            q = lambda t: (t[0] + np.sin(self.head + ang), t[1] + np.cos(self.head + ang))
            line = [p]
            for _ in range(45 if main else 5):
                line.append(q(line[-1])); ang *= 0.85 if main else 1
            if main:
                mouth_way = line
            on, s, t = near(x, y, line, 3)
            k = tuple_(on, s < (0.8 if main else 0.5))
            h[k] = np.minimum(h[k], -6.3 if main else -2.9)

        # waves build bars along the low shore, smooth across its bays; quiet sounds lie behind
        dry = (h > 0) & (mark > 0)
        soft = nd.gaussian_filter(dry.astype(np.float32), 14) > 0.42
        ds = nd.distance_transform_edt(~soft) * C
        ways = np.full(h.shape, 99.0, np.float32)
        roads = [(CITY, *self.approach(r, self.city, h, plat), -11, 1.25), (MINE, *self.approach(r, self.mine, h, plat), -9.8, 1.0)]
        for _, way, _, _, wide in roads:
            on, s, _ = near(x, y, way, 14); ways[on] = np.minimum(ways[on], s * 1.25 / wide)
        on, s, _ = near(x, y, mouth_way, 14); ways[on] = np.minimum(ways[on], s * 3)     # no bar shuts the great mouth
        height = nd.zoom(nd.gaussian_filter(nd.maximum_filter(np.where(mark == LAND, h, 0)[::4, ::4], 13), 5), 4, order=1) * (1 + 0.2 * n8)
        low = (height < 90) & (y < 110) & (W > 8) & (net > 5) & (ways > 9) & (self.n45 > -0.9)
        bar = 3.0 + 1.1 * self.n45
        creek = np.abs(n14 - 0.35 * n8) < 0.12
        sound = low & (ds > 0) & (ds < bar) & (h < 0)
        h[sound] = np.where(creek[sound], -4.3, np.clip(-2.4 + 0.8 * n5[sound], -3.8, -0.9))
        isle = low & (np.abs(ds - bar) < 0.38 + 0.2 * np.clip(n8 + 0.8, 0, 1.4)) & (h < 0) & (h > -40)
        gap = n14 > 1.0
        h[isle & ~gap] = 2.5; mark[isle & ~gap] = SPIT
        h[isle & gap] = -4.6

        # the ways in: down the drowned valley and on to deep water
        for code, line, mouth, deep, wide in roads:
            on, s, t = near(x, y, line, 14)
            sub, land = h[on], mark[on] == LAND
            broad = wide * np.maximum(1 + 0.22 * n8[on], 0.95)
            sub[s < broad] = np.minimum(sub[s < broad], deep)
            side = (s < 2.6 * broad) & (sub < 0) & (sub > deep)       # the sides slope up, not a trench
            q = np.clip((s - broad) / (1.6 * broad), 0, 1)
            sub[side] = np.minimum(sub[side], (deep + (-2.2 - deep) * q + 0.8 * n5[on])[side])
            # outside, a broad roadstead free of bars and reefs, wider and wider towards the sea
            fan = wide * (1.6 + 2.2 * np.clip((t - mouth) / max(0.05, 1 - mouth) * 2, 0, 1)) + 0.5 * n8[on]
            free = (s < fan) & (t > mouth) & ~land & (sub > -10)
            sub[free] = -10 - 0.7 * np.abs(n8[on][free])
            mark[on] = np.where(free & (mark[on] != LAND), 0, mark[on])
            a, b = int(line[3][1] / C), int(line[3][0] / C)
            mark[a - 1:a + 2, b - 1:b + 2] = code
        a, b = int(self.apex[1] / C), int(self.apex[0] / C)
        mark[a - 1:a + 2, b - 1:b + 2] = MOUTH

        # free havens along the great arm: up the river in the plain, then down to the mouth
        main = np.concatenate([line for line, _, great, _ in self.arms if great])

        def at(line, share=None, back=None):
            run = np.concatenate([[0], np.cumsum(np.hypot(*np.diff(line, axis=0).T))])
            far = run[-1] * share if back is None else max(0, run[-1] - back)
            return tuple(line[int(np.searchsorted(run, far))])
        self.havens = [(at(self.trunk, back=14), 2), (at(main, 0.28), 2), (at(main, 0.62), 2), (at(main, 0.95), 2)]
        return h, mark


def tuple_(on, mask):
    i, j = np.nonzero(mask)
    return i + on[0].start, j + on[1].start
