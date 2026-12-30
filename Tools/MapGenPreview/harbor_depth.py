"""Depth-led harbor study. Run this file to compare a wide and a constricted approach."""
from __future__ import annotations

import argparse
from dataclasses import dataclass, field
import heapq
import math
from pathlib import Path

import numpy as np
from PIL import Image, ImageDraw
from scipy import ndimage as nd

from harbors import CELL, SIZE, W, Berth, Span, approach_room, font, mask, pier_enters_land, stroke


@dataclass(frozen=True)
class Vessel:
    name: str
    depth: float
    length: float
    beam: float
    color: str
    yards: float
    ship: str

    @property
    def turn(self):
        return math.hypot(self.length, self.yards) / 2 + CELL


# Hull and neutral lower main yard extents measured in the game's glTF meshes.
LARGE = Vessel("Великі", 9.5, 68.584, 15.729, "#ef685c", 38.113, "Trinidad 2")
VICTORY = Vessel("Великі", 7.52, 67.408, 15.800, "#ef685c", 31.889, "Victory V2")
MEDIUM = Vessel("Середні", 6.2, 54.994, 12.511, "#ed9765", 23.028, "Bon Homme Richard")
SMALL = Vessel("Малі", 2.5, 20, 6, "#ecb6d5", 8, "Мале судно")
VESSELS = (LARGE, VICTORY, MEDIUM, SMALL)
YARD_GAP = 4.5
QUAY_DECK = 8.
HULL_GAP = 2.5


@dataclass
class Place:
    berth: Berth
    vessel: Vessel
    path: list
    room: np.ndarray


@dataclass
class Harbor:
    vessel: Vessel
    regular: bool
    fairway: Span
    spans: list[Span] = field(default_factory=list)
    places: list[Place] = field(default_factory=list)
    central_ships: int = 0


def example(seed, narrow):
    rng = np.random.default_rng(seed)
    x, y = np.meshgrid(np.arange(SIZE[0]) * CELL, np.arange(SIZE[1]) * CELL)
    shift = rng.uniform(-38, 38)
    wave = rng.uniform(0, 2 * math.pi)
    coast = (196 + 9 * np.sin(x[0] / 180 + wave)
             + 205 * np.exp(-((x[0] - 123 - shift) / 169) ** 2)
             + 168 * np.exp(-((x[0] - 1080 - shift) / 156) ** 2))
    land = y <= coast
    offshore = nd.distance_transform_edt(~land, sampling=CELL)
    if narrow:
        axis = 606 + shift + 55 * np.sin((y - 230) / 140 + wave)
        spread = 172 - 69 * np.exp(-((y - 660) / 117) ** 2)
        channel = np.exp(-((x - axis) / spread) ** 4)
        shelf = 5.8 + 6.8 * channel
        depth = shelf * (1 - np.exp(-offshore / (12 + 32 * (1 - channel))))
        depth = np.minimum(depth, 14.2 - 6.85 * np.exp(-((y - 655) / 48) ** 2))
    else:
        shelf = 16 + 1.1 * np.cos((x - 615) / 220 + wave) + offshore * .012
        depth = shelf * (1 - np.exp(-offshore / 16))
    return coast, land, np.where(land, 0, np.maximum(0, depth))


def from_heights(path):
    """Read an oriented harbor raster in metres, with open sea at the bottom."""
    with np.load(path) as data:
        h = data["height"]
    if h.shape != SIZE[::-1] or not np.isfinite(h).all():
        raise ValueError(f"height must be a finite {SIZE[1]}×{SIZE[0]} array at {CELL} m per cell")
    land = h >= 0
    # The upper shore is the first exit from the upper land in each column.
    coast = np.where(np.any(~land, axis=0), np.argmax(~land, axis=0), SIZE[1] - 1).astype(float) * CELL
    return coast, land, np.maximum(0, -h)


def limit_slope(depth, slope):
    """Stress-test the layout on a gentler shelf without adding depth at any cell."""
    result = depth.copy()
    step = CELL * slope
    diagonal = math.sqrt(2) * step
    for _ in range(1 + math.ceil(float(np.max(depth)) / step)):
        deeper = result.copy()
        np.minimum(result[1:], deeper[:-1] + step, out=result[1:])
        np.minimum(result[:-1], deeper[1:] + step, out=result[:-1])
        np.minimum(result[:, 1:], deeper[:, :-1] + step, out=result[:, 1:])
        np.minimum(result[:, :-1], deeper[:, 1:] + step, out=result[:, :-1])
        for row, source_row in ((slice(1, None), slice(None, -1)), (slice(None, -1), slice(1, None))):
            np.minimum(result[row, 1:], deeper[source_row, :-1] + diagonal, out=result[row, 1:])
            np.minimum(result[row, :-1], deeper[source_row, 1:] + diagonal, out=result[row, :-1])
        if np.array_equal(deeper, result):
            break
    return result


def ocean_region(water):
    labels, _ = nd.label(water)
    exits = np.unique(labels[-1])
    return np.isin(labels, exits[exits != 0])


def trace_channel(clearance, open_water, start, preferred_x):
    """Find a deep connected route favoring clearance and a short, direct exit."""
    height, width = clearance.shape
    done = np.zeros_like(open_water)
    cost = np.full_like(clearance, np.inf)
    previous = np.full((height, width, 2), -1, dtype=np.int16)
    cost[start] = 0
    queue = [(0., *start)]
    while queue:
        _, j, i = heapq.heappop(queue)
        if done[j, i]:
            continue
        done[j, i] = True
        if j == height - 1:
            points = []
            while j >= 0:
                points.append((int(i) * CELL, int(j) * CELL))
                j, i = previous[j, i]
            points.reverse()
            return points
        for dj, di in ((1, 0), (1, -1), (1, 1), (0, -1), (0, 1), (-1, 0)):
            u, v = j + dj, i + di
            if not (0 <= u < height and 0 <= v < width and open_water[u, v]) or done[u, v]:
                continue
            if dj and di and not (open_water[j, v] and open_water[u, i]):
                continue
            effort = math.hypot(di, dj) * (1 + 18 / (clearance[u, v] + 6) + abs(v * CELL - preferred_x) / 880)
            next_cost = cost[j, i] + effort
            if next_cost < cost[u, v]:
                cost[u, v] = next_cost
                previous[u, v] = j, i
                heapq.heappush(queue, (next_cost + height - 1 - u, u, v))
    return None


def choose_front(coast, land, depth):
    xs = np.arange(SIZE[0]) * CELL
    for vessel in VESSELS:
        clearance = nd.distance_transform_edt((~land) & (depth >= vessel.depth), sampling=CELL)
        route_width = vessel.beam + 2 * max(6, vessel.beam * .3)
        connected = ocean_region(clearance >= route_width / 2 + CELL)
        head = connected & (clearance >= vessel.turn)
        candidates = []
        for frontage in ((268, 218, 168, 128) if vessel in (LARGE, VICTORY) else (204, 164, 124, 94)):
            for center in range(285, 926, 20):
                sample = abs(xs - center) <= frontage / 2
                grade, intercept = np.polyfit(xs[sample] - center, coast[sample], 1)
                fit = intercept + grade * (xs[sample] - center)
                if abs(grade) > .25 or np.max(abs(fit - coast[sample])) > 17:
                    continue
                front = float(np.max(coast[sample] - fit) + intercept + 2)
                x0, x1 = center - frontage / 2, center + frontage / 2
                shore_y = (front + grade * (x0 - center), front + grade * (x1 - center))
                if max(shore_y) >= SIZE[1] * CELL - 250:
                    continue
                aim_y = round((front + max(135, vessel.length * 1.65)) / CELL)
                ii = round(center / CELL)
                window = head[max(0, aim_y - 12):aim_y + 20, ii - 19:ii + 20]
                js, ix = np.nonzero(window)
                if not js.size:
                    continue
                js = js + max(0, aim_y - 12)
                ix = ix + ii - 19
                at = np.argmax(clearance[js, ix].clip(0, 95) * .44 - np.abs(js - aim_y) * .55 - np.abs(ix - ii) * 1.1)
                score = frontage * .23 + clearance[js[at], ix[at]].clip(0, 115) * .63 - abs(center - W / 2) * .22 - abs(grade) * 95
                quay = Span("stone", [(x0, shore_y[0]), (x1, shore_y[1])], 13)
                candidates.append((float(score), quay, (js[at], ix[at]), center))
        for _, quay, at, x in sorted(candidates, key=lambda c: c[0], reverse=True)[:8]:
            path = trace_channel(clearance, connected, at, x)
            if path:
                # Wide and nearly level cross sections permit a regular comb. Narrow paths keep their contour.
                samples = np.array(path[::8]) / CELL
                widths = 2 * clearance[samples[:, 1].astype(int), samples[:, 0].astype(int)]
                grid_width = max(210., 6 * vessel.turn + 2 * vessel.beam)
                regular = np.quantile(widths, .15) >= grid_width and np.ptp(samples[:, 0]) * CELL < 140
                return vessel, quay, Span("route", path, route_width), bool(regular)
    raise ValueError("No connected approach with space for a shore-supported quay")


def segment(a, b, kind, width):
    return Span(kind, [tuple(a), tuple(b)], width)


def slots(pier, vessel, *, near_tip=False, face=None):
    for a, b in zip(pier.points, pier.points[1:]):
        a, b = np.array(a), np.array(b)
        along = b - a
        length = np.linalg.norm(along)
        along /= length
        n = np.array([-along[1], along[0]])
        first, last = vessel.length / 2 + 5, length - vessel.length / 2 - 2
        if last < first:
            continue
        positions = np.r_[np.arange(first, last, max(8, vessel.length / 4)), last]
        for pos in (positions[::-1] if near_tip else positions):
            for side in (-1, 1):
                outward = side * n
                at = a + pos * along
                if face and not face(at, outward):
                    continue
                center = at + outward * (pier.width / 2 + vessel.beam / 2 + HULL_GAP)
                direction = side * along
                yield Berth(tuple(center), math.atan2(direction[1], direction[0]), vessel.length, vessel.beam), outward


def rigs_overlap(a, a_width, b, b_width, gap):
    """Clearance in continuous metres, independent of how berth masks round to terrain cells."""
    ax = np.array((math.cos(a.angle), math.sin(a.angle)))
    bx = np.array((math.cos(b.angle), math.sin(b.angle)))
    ay, by = np.array((-ax[1], ax[0])), np.array((-bx[1], bx[0]))
    delta = np.subtract(a.center, b.center)
    for axis in (ax, ay, bx, by):
        a_extent = (abs(axis @ ax) * (a.length + gap) + abs(axis @ ay) * (a_width + gap)) / 2
        b_extent = (abs(axis @ bx) * (b.length + gap) + abs(axis @ by) * (b_width + gap)) / 2
        if abs(axis @ delta) >= a_extent + b_extent - 1e-6:
            return False
    return True


def point_on(span, fraction):
    points = np.asarray(span.points)
    segments = np.diff(points, axis=0)
    lengths = np.linalg.norm(segments, axis=1)
    distances = np.cumsum(lengths)
    mark = fraction * distances[-1]
    index = min(len(lengths) - 1, np.searchsorted(distances, mark))
    along = segments[index] / lengths[index]
    return points[index + 1] - along * (distances[index] - mark), along


def simplify(points, tolerance):
    points = np.asarray(points)
    vector = points[-1] - points[0]
    normal = np.array((-vector[1], vector[0])) / np.linalg.norm(vector)
    distances = np.abs((points - points[0]) @ normal)
    far = int(np.argmax(distances))
    if distances[far] <= tolerance:
        return [tuple(points[0]), tuple(points[-1])]
    return simplify(points[:far + 1], tolerance)[:-1] + simplify(points[far:], tolerance)


class Basin:
    def __init__(self, land, depth, harbor):
        self.land = land
        self.depth = depth
        self.harbor = harbor
        self.channel = mask([harbor.fairway])
        self.decks = mask(harbor.spans).copy()
        self.occupied = np.zeros_like(land)
        self.reserved = np.zeros_like(land)
        self.bed = {v: land | (depth < v.depth) for v in VESSELS}

    def access(self, vessel, decks, occupied):
        obstacles = self.bed[vessel] | decks | occupied
        clear = nd.distance_transform_edt(~obstacles, sampling=CELL) >= vessel.beam / 2 + 2 * CELL
        return ocean_region(clear)

    def preserves_access(self, decks, occupied, extra=None):
        places = self.harbor.places + ([extra] if extra else [])
        for vessel in {p.vessel for p in places}:
            connected = self.access(vessel, decks, occupied)
            for place in (p for p in places if p.vessel is vessel):
                i, j = np.rint(np.array(place.path[-1]) / CELL).astype(int)
                if not connected[j, i]:
                    own = mask(berths=[place.berth])
                    if not self.access(vessel, decks, occupied & ~own)[j, i]:
                        return False
        return True

    def position(self, berth, outward, vessel, solid, clearance, connected):
        if not berth.inside_grid() or np.any(mask(berths=[berth]) & (solid | self.reserved)):
            return None
        x, y = berth.center
        along = np.array([math.cos(berth.angle), math.sin(berth.angle)])
        start = np.array([x, y])

        def passable(b):
            return (b.inside_grid() and not np.any(mask(berths=[b]) & solid)
                    and all(not rigs_overlap(b, vessel.yards + max(0, b.beam - vessel.beam),
                                             p.berth, p.vessel.yards, 0.) for p in self.harbor.places))

        for shift in (0., 7.5, 15., 25.):
            lane = start + shift * outward
            sideways = Berth(tuple((start + lane) / 2), berth.angle, vessel.length, vessel.beam + shift)
            if not passable(sideways):
                continue
            for direction in (1, -1):
                for distance in np.arange(0, min(250, vessel.length * 4) + CELL, 3 * CELL):
                    turn = lane + direction * distance * along
                    i, j = np.rint(turn / CELL).astype(int)
                    if not (0 <= i < SIZE[0] and 0 <= j < SIZE[1]):
                        break
                    sweep = Berth(tuple((lane + turn) / 2), berth.angle, vessel.length + distance, vessel.beam)
                    if not passable(sweep):
                        break
                    if clearance[j, i] >= vessel.turn and connected[j, i]:
                        path = [berth.center]
                        if shift:
                            path.append(tuple(lane))
                        if distance:
                            path.append(tuple(turn))
                        room = approach_room(berth, path)
                        if not np.any(room & solid):
                            return Place(berth, vessel, path, room)
        return None

    def add(self, pier, vessel=None, touch=(), connector=None):
        footprint = mask([pier])
        protected = self.channel | self.occupied | self.reserved
        bank_entry = Span("timber", pier.points, pier.width) if pier.kind == "landing" else pier
        complete = footprint | mask([connector]) if connector else footprint
        if np.any(protected & complete) or pier_enters_land(bank_entry, self.land):
            return False
        overlap = self.decks & footprint
        if np.any(overlap) and (not touch or np.any(overlap & ~mask(touch))):
            return False
        if not self.preserves_access(self.decks | complete, self.occupied):
            return False
        if vessel is not None and not self.fill(pier, (vessel,), 1, complete):
            return False
        self.decks |= complete
        self.harbor.spans.append(pier)
        if connector:
            self.harbor.spans.append(connector)
        return True

    def fill(self, pier, vessels, limit, new_deck=False, face=None):
        total = 0
        for vessel in vessels:
            for berth, outward in slots(pier, vessel, near_tip=pier.kind not in ("stone", "quay-pier"), face=face):
                solid = self.bed[vessel] | self.decks | new_deck | self.occupied
                footprint = mask(berths=[berth])
                if np.any(footprint & (solid | self.reserved | self.channel)):
                    continue
                if any(rigs_overlap(berth, vessel.yards, p.berth, p.vessel.yards, YARD_GAP)
                       for p in self.harbor.places):
                    continue
                clearance = nd.distance_transform_edt(~solid, sampling=CELL)
                connected = ocean_region(clearance >= vessel.beam / 2 + 2 * CELL)
                place = self.position(berth, outward, vessel, solid, clearance, connected)
                occupied = self.occupied | footprint
                if place is None or not self.preserves_access(self.decks | new_deck, occupied, place):
                    continue
                self.occupied = occupied
                self.reserved |= place.room
                self.harbor.places.append(place)
                if (total := total + 1) == limit:
                    return total
        return total

    def validate(self):
        for place in self.harbor.places:
            vessel = place.vessel
            footprint = mask(berths=[place.berth])
            obstacles = self.bed[vessel] | self.decks | (self.occupied & ~footprint)
            assert not np.any(place.room & obstacles), f"Blocked approach for {vessel.name} at {place.berth.center}"
            i, j = np.rint(np.array(place.path[-1]) / CELL).astype(int)
            assert self.access(vessel, self.decks, self.occupied & ~footprint)[j, i], f"Lost ocean access at {place.berth.center}"
        assert not np.any(self.channel & (self.decks | self.occupied | self.bed[self.harbor.vessel])), "The common fairway is obstructed"
        for i, a in enumerate(self.harbor.places):
            for b in self.harbor.places[i + 1:]:
                assert not rigs_overlap(a.berth, a.vessel.yards, b.berth, b.vessel.yards, YARD_GAP), "Yard clearance violated"


def generate(coast, land, depth, seed):
    rng = np.random.default_rng(seed)
    vessel, quay, route, regular = choose_front(coast, land, depth)
    a, b = np.asarray(quay.points)
    across = (b - a) / np.linalg.norm(b - a)
    sea = np.array([-across[1], across[0]])
    center = (a + b) / 2
    harbor = Harbor(vessel, regular, route, [quay])
    basin = Basin(land, depth, harbor)
    roots = []

    def shore(x):
        return np.array([x, np.interp(x / CELL, np.arange(len(coast)), coast)])

    def shore_links(root, bank):
        start, end = np.array(root), bank - sea * 4
        midpoint = (start + end) / 2
        # Prefer one straight span. Move one elbow inshore if the straight link crosses deep water.
        candidates = [[start, end], *([start, midpoint - sea * offset, end] for offset in (16, 28, 43, 62))]
        for points in candidates:
            length = sum(math.dist(a, b) for a, b in zip(points, points[1:]))
            if length > 1.45 * math.dist(start, end):
                continue
            walk = Span("walk", [tuple(p) for p in points], 5)
            if not np.any(mask([walk]) & (depth > SMALL.depth)):
                yield walk

    def try_pier(options, service, touch=()):
        for option in options:
            if basin.add(option, service, touch):
                return option
        return None

    # Give each gap a row of moorings. Neighboring rows may have their yards over the deck.
    pitch = vessel.yards + YARD_GAP
    frontage = np.linalg.norm(b - a)
    number = min(7, 1 + int((frontage - 25) / pitch))
    offsets = (np.arange(number) - (number - 1) / 2) * pitch
    if not regular:
        offsets = sorted(offsets, key=lambda x: (-abs(x), x))
    central_classes = (LARGE, VICTORY) if vessel is LARGE else (vessel,)
    outer_classes = tuple(ship for ship in (LARGE, VICTORY, MEDIUM) if ship.depth <= vessel.depth) or (SMALL,)
    for index, offset in enumerate(offsets):
        root = center + across * offset
        lengths = (117, 105, 90, 78) if regular else (115 + 12 * (index % 2), 102, 89, 76)
        lengths += (143, 163, 185)
        for ship in central_classes:
            candidate = try_pier((segment(root, root + sea * length, "quay-pier", QUAY_DECK) for length in lengths), ship, (quay,))
            if candidate is not None:
                break
        if candidate:
            roots.append(candidate)
    if not roots:
        for u in (.17, .83):
            root = a + (b - a) * u
            candidate = try_pier((segment(root, root + sea * length, "quay-pier", 7) for length in (122, 98, 83)),
                                 MEDIUM if vessel.depth > MEDIUM.depth else SMALL, (quay,))
            if candidate:
                roots.append(candidate)
    # Finish the central berths before the outer piers get any of the turning space.
    for finger in roots:
        basin.fill(finger, central_classes, 4)
    basin.fill(quay, central_classes, 4, face=lambda at, outward: outward @ sea > 0)
    harbor.central_ships = sum(p.vessel in (LARGE, VICTORY) for p in harbor.places)

    side_trunks = []
    deep = ocean_region((~land) & (depth >= vessel.depth))
    for side in (-1, 1):
        bank = a if side < 0 else b
        guesses = []
        # Trace the edge of the usable pool, one row at a time. Clip the search to the harbor frontage.
        reach = min(380., abs(bank[0] - center[0]) + 195.)
        columns = np.arange(SIZE[0]) * CELL
        flank = np.where((side * (columns - center[0]) > 30) & (side * (columns - center[0]) < reach))[0]
        edge = np.full(SIZE[1], np.nan)
        for row, cells in enumerate(deep[:, flank]):
            wet = flank[cells]
            if wet.size:
                edge[row] = (wet[0] if side < 0 else wet[-1]) * CELL
        known = np.flatnonzero(np.isfinite(edge))
        if not known.size:
            continue
        edge = nd.median_filter(np.interp(np.arange(len(edge)), known, edge[known]), size=9)
        start_row = max(round((bank[1] + 44) / CELL), known[0])
        for push in (6, 13, 22, -4, 31):
            for head in (-20, 0, 24, 45):
                shore_x = float(edge[start_row] + side * (push + head))
                base = shore(shore_x)
                if not 32 < shore_x < W - 32 or side * (shore_x - bank[0]) < 18:
                    continue
                for length in (255, 224, 185, 156, 126):
                    y = np.arange(base[1] + 24, min(base[1] + length, (SIZE[1] - 6) * CELL), 18)
                    if len(y) < 3:
                        continue
                    x = edge[np.rint(y / CELL).astype(int)] + side * push
                    x[:2] = .55 * x[:2] + .45 * base[0]
                    points = simplify(np.vstack((base, np.column_stack((x, y)))), 9)
                    if max(math.dist(u, v) for u, v in zip(points, points[1:])) < MEDIUM.length + 8:
                        points = [tuple(base), points[-1]]
                    score = length * .16 - abs(push - 9) * .27 - abs(head) * .18
                    guesses.append((score, Span("timber", points, 7.5)))
        ordered = [s for _, s in sorted(guesses, key=lambda c: c[0], reverse=True)]
        for service in outer_classes:
            for trunk in ordered:
                if any(basin.add(trunk, service, connector=walk) for walk in shore_links(trunk.points[0], bank)):
                    side_trunks.append((side, trunk))
                    break
            else:
                continue
            break

    # Working extensions grow from the side trunks into spare deep water alongside the fairway.
    wings = []
    for side, trunk in side_trunks:
        for index, fractions in enumerate(((.77, .87, .64), (.47, .56, .91))):
            lengths = (101, 86, 74) if index == 0 else (79, 68, 57)
            candidates = []
            for t in fractions:
                root, along = point_on(trunk, t)
                branch = np.array([-along[1], along[0]]) * side
                candidates += [segment(root, root + branch * reach, "wing", 5.5) for reach in lengths]
            grown = try_pier(candidates, MEDIUM if vessel.depth >= MEDIUM.depth else SMALL, (trunk,))
            if grown:
                wings.append(grown)

    for finger in [s for _, s in side_trunks] + wings:
        basin.fill(finger, outer_classes, 3)

    # Fill shallow pockets after the working routes are committed. Each small landing has either a measured berth or is decorative.
    placed = 0
    for side, trunk in side_trunks:
        for index, frac in enumerate((.22, .43, .68, .9)):
            root, along = point_on(trunk, frac)
            shallow = -side * np.array([-along[1], along[0]])
            length = float(rng.integers(24, 45))
            pier = segment(root, root + shallow * length, "landing", 3.5)
            if basin.add(pier, SMALL, (trunk,)):
                placed += 1
            elif index % 2 == 0 and basin.add(pier, None, (trunk,)):
                placed += 1
        basin.fill(trunk, (SMALL,), 3, face=lambda at, outward: side * outward[0] > .2)
    if placed < 5:
        for side, trunk in side_trunks:
            bank = a if side < 0 else b
            for t in (.3, .6, .8):
                x = (1 - t) * bank[0] + t * trunk.points[0][0]
                root = shore(x)
                tip = root + (22 + int(rng.integers(8, 24))) * sea
                pier = segment(root, tip, "landing", 3.5)
                basin.add(pier, SMALL) or basin.add(pier)
    basin.validate()
    return harbor


def render(harbor, land, depth, title, path, width=1400):
    t = np.clip(depth / 19, 0, 1)[..., None]
    shallow, deep = np.array([175, 220, 205]), np.array([34, 71, 105])
    image = shallow + (deep - shallow) * t
    image[land] = [224, 211, 166]
    for threshold in (SMALL.depth, MEDIUM.depth, LARGE.depth):
        region = (~land) & (depth >= threshold)
        edge = region & ~nd.binary_erosion(region)
        image[edge] = .58 * image[edge] + .42 * np.array([219, 234, 225])
    cyan = mask([harbor.fairway])
    image[cyan] = .73 * image[cyan] + .27 * np.array([108, 219, 237])
    map_h = round(width * SIZE[1] / SIZE[0])
    page = Image.new("RGB", (width + 64, map_h + 171), "#f4f1e8")
    page.paste(Image.fromarray(image.astype(np.uint8)).resize((width, map_h), Image.Resampling.BILINEAR), (32, 104))
    draw = ImageDraw.Draw(page)
    scale = width / W

    def xy(p):
        return (32 + p[0] * scale, 104 + p[1] * scale)

    for place in harbor.places:
        points = list(map(xy, place.path))
        if len(points) > 1:
            draw.line(points, fill="#bbd7dc", width=1)
        x, y = points[-1]
        radius = place.vessel.turn * scale
        draw.ellipse((x-radius, y-radius, x+radius, y+radius), outline="#95bbc5", width=1)
    colors = {"stone": "#eee4cc", "quay-pier": "#bb7950", "timber": "#ac6f4b", "wing": "#bd8055", "landing": "#ce9873", "walk": "#9a6347"}
    for piece in harbor.spans:
        pts = list(map(xy, piece.points))
        weight = max(2, round(piece.width * scale))
        stroke(draw, pts, weight + 2, "#5a4b41")
        stroke(draw, pts, weight, colors[piece.kind])
    for place in harbor.places:
        b = place.berth
        along = np.array([math.cos(b.angle), math.sin(b.angle)])
        side = np.array([-along[1], along[0]])
        hull = [np.array(b.center) + .44 * b.length * u * along + .43 * b.beam * v * side
                for u, v in ((1, 0), (.53, 1), (-.7, 1), (-1, .45), (-1, -.45), (-.7, -1), (.53, -1))]
        draw.polygon(list(map(xy, hull)), fill=place.vessel.color, outline="#3c3e47")
        if place.vessel in (LARGE, VICTORY):
            center = np.array(b.center)
            tips = [xy(center + side * place.vessel.yards * sign / 2) for sign in (-1, 1)]
            draw.line(tips, fill="#fff3d7", width=2)
    draw.text((32, 21), title, fill="#182b31", font=font(34, True))
    mode = "Регулярна сітка" if harbor.regular else "Пірси вздовж глибокої частини"
    draw.text((34, 65), f"{mode}  ·  фарватер під {harbor.vessel.ship} від {harbor.vessel.depth:g} м", fill="#496269", font=font(21))
    left, bottom = 32, map_h + 124
    for vessel in (LARGE, MEDIUM, SMALL):
        count = sum(p.vessel.name == vessel.name for p in harbor.places)
        draw.rounded_rectangle((left, bottom + 5, left + 21, bottom + 22), radius=4, fill=vessel.color)
        label = f"{vessel.name} · {count}"
        draw.text((left + 30, bottom), label, fill="#182b31", font=font(20))
        left += int(draw.textlength(label, font=font(20))) + 66
    draw.text((left, bottom), "Блакитна смуга — спільний прохід", fill="#496269", font=font(20))
    draw.line((width - 112, bottom + 27, width - 112 + 100 * scale, bottom + 27), fill="#182b31", width=2)
    draw.text((width - 112, bottom), "100 м", fill="#182b31", font=font(18))
    page.save(path)


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--seed", type=int, default=7)
    parser.add_argument("--case", choices=("wide", "victory", "narrow", "both"), default="both")
    parser.add_argument("--terrain", type=Path, help="NPZ with an oriented height array in metres")
    parser.add_argument("--max-slope", type=float, help="Cap the test shelf gradient in metres per metre; does not deepen it")
    parser.add_argument("--out", type=Path, required=True)
    args = parser.parse_args()
    if args.max_slope is not None and (not args.terrain or not 0 < args.max_slope <= 1):
        parser.error("--max-slope needs --terrain and a gradient between zero and one")
    args.out.mkdir(parents=True, exist_ok=True)
    if args.terrain:
        coast, land, depth = from_heights(args.terrain)
        if args.max_slope is not None:
            cases = [("terrain-gentle", "Фор-Лорен · пологий профіль дна", (coast, land, limit_slope(depth, args.max_slope)))]
        else:
            cases = [("terrain", "Фор-Лорен · готовий рельєф", (coast, land, depth))]
    elif args.case == "victory":
        coast, land, depth = example(args.seed, False)
        cases = [("victory", "Фарватер під Victory", (coast, land, np.minimum(depth, 8.8)))]
    else:
        cases = [(name, title, example(args.seed, name == "narrow"))
                 for name, title in (("wide", "Широкий рівний фарватер"), ("narrow", "Вузький нерівний фарватер"))
                 if args.case in (name, "both")]
    for name, title, (coast, land, depth) in cases:
        harbor = generate(coast, land, depth, args.seed)
        counts = {v.name: sum(p.vessel.name == v.name for p in harbor.places) for v in (LARGE, MEDIUM, SMALL)}
        kinds = {k: sum(s.kind == k for s in harbor.spans) for k in ("quay-pier", "timber", "wing", "landing", "walk")}
        print(name, "regular" if harbor.regular else "contour", harbor.vessel.depth, counts, kinds, f"central large: {harbor.central_ships}", flush=True)
        render(harbor, land, depth, title, args.out / f"harbor-depth-{name}.png")


if __name__ == "__main__":
    main()
