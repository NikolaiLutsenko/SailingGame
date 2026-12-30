"""Standalone harbor layout studies. Run with --help for seeds, depth and output."""
from __future__ import annotations

import argparse
from dataclasses import dataclass
from itertools import pairwise
from pathlib import Path
import json
import math

import numpy as np
from PIL import Image, ImageDraw, ImageFont
from scipy import ndimage as nd

CELL = 2.5
SIZE = (480, 352)
W = int(SIZE[0] * CELL)
WOOD, STONE, WALK, LANDING = "#c78952", "#dbd3bf", "#f5be77", "#e5a47a"
INK, MUTED, PAPER = "#182b31", "#496269", "#f4f1e8"
CASES = {
    "T": ("Відкритий берег", 1, 6, 4.5),
    "F": ("Полога бухта", 1, 80, 4.5),
    "H": ("Берег із мисами", 2, 105, 6.5),
    "L": ("Кам’яний порт на вигині", 3, 105, 9.5),
    "E": ("Велика захищена затока", 3, 195, 9.5),
    "T+": ("Гавань для малої осадки", 1, 38, 2.5),
}


@dataclass(frozen=True)
class Profile:
    length_delta: int = 0
    heading: int = 0
    bend: int = 0
    arms: str = ""


# Each row combines dissimilar fingers in multi-pier ports. Single-pier ports use the first profile.
PROFILES = (
    (Profile(-20, -9, -8, "L"), Profile(21, 9, 8, "T"), Profile(35, 13, -7, "F")),
    (Profile(27, 11, 14, "F"), Profile(-19, -10, 12, "L"), Profile(12, 12, 13, "L+")),
    (Profile(42, -14, 30, "L+"), Profile(5, 13, -24, "F"), Profile(-22, 10, -12, "L")),
)


@dataclass
class Span:
    kind: str
    points: list[tuple[float, float]]
    width: float
    pier: int | None = None


@dataclass
class Berth:
    center: tuple[float, float]
    angle: float
    length: float
    beam: float
    kind: str = "trunk"

    def corners(self):
        dx, dy = math.cos(self.angle), math.sin(self.angle)
        x, y = self.center
        return [(x + a * dx - b * dy, y + a * dy + b * dx)
                for a, b in [(-self.length / 2, -self.beam / 2), (self.length / 2, -self.beam / 2),
                             (self.length / 2, self.beam / 2), (-self.length / 2, self.beam / 2)]]

    def inside_grid(self):
        return all(0 <= x < SIZE[0] * CELL and 0 <= y < SIZE[1] * CELL for x, y in self.corners())


def stone_berth(a, b):
    dx, dy = b[0] - a[0], b[1] - a[1]
    length = math.hypot(dx, dy)
    center = ((a[0] + b[0]) / 2 - dy * 20 / length, (a[1] + b[1]) / 2 + dx * 20 / length)
    return Berth(center, math.atan2(dy, dx), 92, 24, "stone")


def stroke(draw, points, width, fill):
    draw.line(points, fill=fill, width=width, joint="curve")
    radius = width / 2
    for x, y in points[1:-1]:
        draw.ellipse((x - radius, y - radius, x + radius, y + radius), fill=fill)


def mask(spans=(), berths=(), circle=None):
    image = Image.new("1", SIZE)
    draw = ImageDraw.Draw(image)
    for item in spans:
        stroke(draw, [(x / CELL, y / CELL) for x, y in item.points], max(1, round(item.width / CELL)), 1)
    for berth in berths:
        draw.polygon([(x / CELL, y / CELL) for x, y in berth.corners()], fill=1)
    if circle:
        x, y, r = (value / CELL for value in circle)
        draw.ellipse((x - r, y - r, x + r, y + r), fill=1)
    return np.asarray(image, dtype=bool)


def terrain(seed, shape, relief):
    rng = np.random.default_rng(seed)
    x = np.arange(SIZE[0]) * CELL
    offset = rng.uniform(-40, 40)
    phase = rng.uniform(0, 2 * math.pi)
    # Land wraps the head of the bay. Its two arms taper in plan and in height.
    coast = 246 + 12 * np.sin(x / 105 + phase) + 8 * np.sin(x / 58 + phase * 2)
    for direction, weight in [(-1, 1), (1, .72 if shape in ("F", "L", "T+") else .94)]:
        head = W / 2 + offset + direction * 443
        coast += relief * weight * np.exp(-((x - head) / (138 + rng.uniform(-12, 12))) ** 2)
    land = np.arange(SIZE[1])[:, None] * CELL <= coast
    offshore = nd.distance_transform_edt(~land, sampling=CELL)
    # These are natural profiles of the sample coasts. The layout never changes this grid.
    shelf, drop = {"T": (8, 19), "F": (8, 16), "H": (11, 18), "L": (19, 7), "E": (19, 8), "T+": (6, 42)}[shape]
    depth = (shelf * -np.expm1(-offshore / drop) + offshore * .024) * (1 + .12 * np.sin(x / 90 + phase)[None, :])
    elevation = nd.distance_transform_edt(land, sampling=CELL) * .045
    if relief > 70:
        hills = np.exp(-((x - (W / 2 + offset - 400)) / 160) ** 2)
        elevation += elevation * (2.3 * hills[None, :])
    return coast, land, depth, elevation


def make_layout(shape, center, coast, land, variant=0):
    def shore(x, offset=0):
        return (x, float(np.interp(x / CELL, np.arange(len(coast)), coast)) + offset)

    stone, timber, walks, ships = [], [], [], []
    large = CASES[shape][1] == 3
    if large:
        xs = [center - 168, center - 56, center + 56, center + 168]
        quay = [shore(x, 6) for x in xs]
        stone.append(Span("stone", quay, 12))
        ships.extend(stone_berth(a, b) for a, b in pairwise(quay))
        nodes = [xs[0], xs[-1]]
        roots = [center - 340, center - 222, center + 233] if shape == "E" else [center + 213, center + 333, center + 452]
    else:
        roots = [center - 68, center + 68] if shape == "H" else [center]
        nodes = []

    def finger(x, identifier, profile, arms, trunk_berths=()):
        start = shore(x, 4)
        base = 142 if large else 126 if shape == "F" else 118
        length = base + profile.length_delta
        hinge = 40 if large and variant == 3 else 20
        entry = math.radians(profile.heading)
        outer = math.radians(profile.heading + profile.bend)

        def step(point, heading, u, v):
            return (point[0] + u * math.cos(heading) + v * math.sin(heading),
                    point[1] - u * math.sin(heading) + v * math.cos(heading))

        joint = step(start, entry, 0, hinge)

        def point(u, v):
            if v <= hinge:
                return step(start, entry, u, v)
            return step(joint, outer, u, v - hinge)

        line = [start, joint, point(0, length)] if profile.bend else [start, point(0, length)]
        timber.append(Span("timber", line, 9, identifier))
        def moor(u, v, crosswise=False):
            heading = outer if v > hinge else entry
            ships.append(Berth(point(u, v), (0 if crosswise else math.pi / 2) - heading, 60, 14))

        for back, reach, working in arms:
            along = length - back
            heading = outer if along > hinge else entry
            join = point(0, along)
            end = step(join, heading, reach, 0)
            timber.append(Span("wing" if working else "landing", [join, end], 8 if working else 5, identifier))
            if working:
                # Center a full berth along the perpendicular arm, on its seaward face.
                ships.append(Berth(step(join, heading, reach / 2, 15), -heading, 60, 14, "wing"))
        for side, back in trunk_berths:
            moor(side * 16, length - back)
        return point(0, 11)

    walk_ends = []
    for k, x in enumerate(roots):
        profile = PROFILES[(variant - 1) % len(PROFILES)][k] if variant else Profile()
        if shape in ("T", "T+"):
            arms = [(9, -74, True), (9, 82 + 4 * variant, True)]
            if variant in (0, 2):
                arms.append((92, -37, False))
            finger(x, k, profile, arms, [(1, 52)])
        elif shape == "F":
            mirror = -1 if variant == 2 else 1
            arms = [(50, mirror * (78 - 2 * variant), True), (9, mirror * (88 + 3 * variant), True)]
            finger(x, k, profile, arms, [(-mirror, 49)])
        elif shape == "H":
            side = -1 if k == 0 else 1
            arms = [(10, side * (79 + 4 * variant), True)]
            walk_ends.append(finger(x, k, profile, arms, [(-side, 50)]))
        else:
            side = -1 if k == 0 else 1
            form = profile.arms or ("L", "T", "F")[k]
            span = 78 + 6 * k + 3 * variant
            arms = [(10, side * span, True)]
            trunk = []
            if form == "F":
                arms.append((54, side * (span - 9), True))
            elif form == "T":
                arms.append((10, -side * 74, True))
            else:
                trunk.append((-side, 52))
                if form == "L+" or k == 2:
                    arms.append((100, -side * 42, False))
            finger(x, k, profile, arms, trunk)
        nodes.append(x)

    if shape == "H":
        # The crossbar is also the boardwalk, close to the roots of both piers.
        a, b = walk_ends
        between = [shore(x, 11) for x in np.linspace(a[0], b[0], 12)[1:-1]]
        walks.append(Span("walk", [a, *between, b], 5))
        nodes = []
    decorative = [span for span in timber if span.kind == "landing"]
    timber = [span for span in timber if span.kind != "landing"]
    working_water = mask(berths=ships)

    def add_landing(span):
        neighbors = mask([*stone, *(other for other in timber if other.pier != span.pier)])
        if np.any(mask([span]) & (working_water | neighbors)) or pier_enters_land(span, land):
            return False
        timber.append(span)
        return True

    for candidate in decorative:
        add_landing(candidate)

    if shape in ("E", "L"):
        # A small-boat landing reinforces the quay at the tip without using a working berth.
        x = min(roots) - 53 if shape == "E" else max(roots) + 47
        if 65 <= x <= W - 65:
            y = shore(x, 6)[1]
            if add_landing(Span("landing", [(x, y), (x, y + 38), (x + 30, y + 38)], 6, len(roots))):
                nodes.append(x)
    for a, b in pairwise(sorted(nodes)):
        if large and a >= center - 168 and b <= center + 168:
            continue
        walks.append(Span("walk", [shore(x, 4) for x in np.linspace(a, b, max(2, math.ceil((b - a) / 10)))], 4))

    return stone + timber + walks, ships


def pier_enters_land(span, land):
    points = span.points
    if span.kind == "timber" or (span.kind == "landing" and len(points) > 2):
        # A trunk or standalone landing can overlap the beach at its base. The rest stays afloat.
        a, b = points[:2]
        distance = math.dist(a, b)
        t = min(1, 12 / distance)
        points = [(a[0] + (b[0] - a[0]) * t, a[1] + (b[1] - a[1]) * t), *points[1:]]
    return np.any(mask([Span(span.kind, points, span.width)]) & land)


def berth_approach(berth, blocked):
    """Find a clear turn and an optional sideways move between the berth and its neighboring lane."""
    radius = math.hypot(berth.length, berth.beam) / 2 + CELL
    clear = nd.distance_transform_edt(~blocked, sampling=CELL) >= radius
    labels, _ = nd.label(clear)
    open_labels = np.unique(labels[-1])
    open_labels = open_labels[open_labels != 0]
    x, y = berth.center
    dx, dy = math.cos(berth.angle), math.sin(berth.angle)
    step = 2 * CELL
    if not open_labels.size:
        return None
    for shift in (0, 10, -10, 20, -20, 35, -35, 50, -50, 70, -70):
        lane = (x - shift * dy, y + shift * dx)
        sideways = Berth(((x + lane[0]) / 2, (y + lane[1]) / 2), berth.angle, berth.length, berth.beam + abs(shift))
        if not sideways.inside_grid() or np.any(mask(berths=[sideways]) & blocked):
            continue
        for sign in (1, -1):
            for offset in range(0, max(180, int(berth.length * 3)) + 1, round(step)):
                end = (lane[0] + sign * offset * dx, lane[1] + sign * offset * dy)
                sweep = Berth(((lane[0] + end[0]) / 2, (lane[1] + end[1]) / 2), berth.angle, berth.length + offset, berth.beam + CELL)
                if not sweep.inside_grid() or np.any(mask(berths=[sweep]) & blocked):
                    break
                if radius <= end[0] < W - radius and radius <= end[1] < SIZE[1] * CELL - radius:
                    i, j = (round(c / CELL) for c in end)
                    if labels[j, i] in open_labels:
                        points = [berth.center]
                        if shift:
                            points.append(lane)
                        if offset:
                            points.append(end)
                        return points
    return None


def approach_room(berth, path):
    """Reserve both the measured translation and the full rotation footprint."""
    angle = berth.angle
    dx, dy = math.cos(angle), math.sin(angle)
    spans = [Berth(((a[0] + b[0]) / 2, (a[1] + b[1]) / 2), angle,
                   berth.length + abs((b[0] - a[0]) * dx + (b[1] - a[1]) * dy),
                   berth.beam + max(CELL, abs((b[1] - a[1]) * dx - (b[0] - a[0]) * dy)))
             for a, b in pairwise(path)]
    radius = math.hypot(berth.length, berth.beam) / 2 + CELL
    return mask(berths=spans, circle=(*path[-1], radius))


def fill_open_faces(spans, berths, approaches, land, depth, target, limit, *, faces=None):
    """Fit end-to-end berths on both sides, preserving all approaches that already passed."""
    occupied = land | mask(spans) | (depth < target) | mask(berths=berths)
    movement = np.zeros_like(land)
    additions = []
    for berth, approach in zip(berths, approaches, strict=True):
        movement |= approach_room(berth, approach)

    # Start from open tips so additional inner places do not waste the easiest waterfront.
    for span in (s for s in (spans if faces is None else faces) if s.kind in ("timber", "wing")):
        for a, b in reversed(list(pairwise(span.points))):
            dx, dy = b[0] - a[0], b[1] - a[1]
            length = math.hypot(dx, dy)
            if length < 74:
                continue
            angle = math.atan2(dy, dx)
            for along in np.arange(length - 35, 34, -10):
                for side in (-1, 1):
                    if len(additions) == limit:
                        return additions
                    out = side * (span.width / 2 + 12)
                    center = (a[0] + along * dx / length - out * dy / length,
                              a[1] + along * dy / length + out * dx / length)
                    berth = Berth(center, angle, 60, 14, "extra")
                    footprint = mask(berths=[berth])
                    if not berth.inside_grid() or np.any(footprint & (occupied | movement)):
                        continue
                    approach = berth_approach(berth, occupied)
                    if approach:
                        additions.append(berth)
                        occupied |= footprint
                        movement |= approach_room(berth, approach)
    return additions


def small_boats(spans, berths, approaches, land, depth):
    """Give medium landings a small-craft berth where the local shallows permit one."""
    unavailable = land | (depth < 2.5) | mask(spans) | mask(berths=berths)
    reserved = np.zeros_like(land)
    for berth, path in zip(berths, approaches, strict=True):
        reserved |= approach_room(berth, path)
    boats = []
    for span in (s for s in spans if s.kind == "landing"):
        a, b = span.points[-2:]
        dx, dy = b[0] - a[0], b[1] - a[1]
        angle = math.atan2(dy, dx)
        for side in (1, -1):
            out = side * (span.width / 2 + 6)
            center = ((a[0] + b[0]) / 2 - out * math.sin(angle), (a[1] + b[1]) / 2 + out * math.cos(angle))
            boat = Berth(center, angle, 19, 6, "small_boat")
            footprint = mask(berths=[boat])
            if not boat.inside_grid() or np.any(footprint & (unavailable | reserved)):
                continue
            path = berth_approach(boat, unavailable)
            if not path:
                continue
            boats.append(boat)
            unavailable |= footprint
            reserved |= approach_room(boat, path)
            break
    return boats


def check(spans, berths, land, depth, target):
    built = mask(spans)
    if any(pier_enters_land(span, land) for span in spans if span.kind in ("timber", "wing")):
        return "робочий пірс заходить у берег", [], []
    # Branches may meet their own trunk; independent timber piers stay separate.
    occupied = mask([span for span in spans if span.kind == "stone"]).copy()
    for pier in sorted({span.pier for span in spans if span.pier is not None}):
        pieces = mask([span for span in spans if span.pier == pier])
        if np.any(pieces & occupied):
            return "пірси перетинаються", [], []
        occupied |= pieces

    declared = np.zeros_like(land)
    minima = []
    footprints = []
    for berth in berths:
        footprint = mask(berths=[berth])
        if not berth.inside_grid():
            return "місце швартування за межами ділянки", [], []
        if np.any(footprint & (land | built | declared)):
            return "місце швартування перекрите", [], []
        declared |= footprint
        footprints.append(footprint)
        minima.append(float(depth[footprint].min()))
    if min(minima) < target:
        return "замілко біля причалу", minima, []
    unsafe = land | built | (depth < target)
    approaches = [berth_approach(berth, unsafe | (declared & ~own)) for berth, own in zip(berths, footprints, strict=True)]
    if any(a is None for a in approaches):
        return "до місця швартування немає підходу", minima, approaches
    return None, minima, approaches


def fit_berths(spans, original, land, depth, target, role):
    base = check(spans, original, land, depth, target)
    reason, _, routes = base
    # A berth with no approach can be replaced along a free pier edge. Structural faults reject the layout.
    if reason and (not routes or any(b.kind == "stone" and path is None for b, path in zip(original, routes, strict=True))):
        return original, base, 0
    kept = [berth for berth, path in zip(original, routes, strict=True) if path]
    connected = [path for path in routes if path]
    count = sum(b.kind != "stone" for b in kept)
    limit = {1: 4, 2: 6, 3: 8}[role]
    extra = fill_open_faces(spans, kept, connected, land, depth, target, max(0, limit - count))
    berths = kept + extra
    if len(berths) < (8 if role == 3 else 2):
        return original, base, 0
    final = check(spans, berths, land, depth, target)
    if final[0]:
        return original, base, 0
    return berths, final, len(extra)


def arm_in_use(arm, berths):
    a, b = arm.points
    dx, dy = b[0] - a[0], b[1] - a[1]
    length = math.hypot(dx, dy)
    direction = math.atan2(dy, dx)
    for berth in berths:
        if abs(math.cos(berth.angle - direction)) < .999:
            continue
        x, y = berth.center[0] - a[0], berth.center[1] - a[1]
        along, offset = (x * dx + y * dy) / length, abs(x * dy - y * dx) / length
        if berth.length / 2 <= along <= length - berth.length / 2 and 10 <= offset <= 18:
            return True
    return False


def dimensions(spans):
    for span in (s for s in spans if s.kind == "timber"):
        segments = list(pairwise(span.points))
        headings = [math.degrees(math.atan2(b[0] - a[0], b[1] - a[1])) for a, b in segments]
        yield {"length_m": round(sum(math.dist(a, b) for a, b in segments), 1),
               "heading_deg": round(headings[0], 1), "bend_deg": round(headings[-1] - headings[0], 1)}


def font(size, bold=False):
    names = ("segoeuib.ttf", "DejaVuSans-Bold.ttf") if bold else ("segoeui.ttf", "DejaVuSans.ttf")
    for name in (str(Path("C:/Windows/Fonts") / names[0]), names[1]):
        try:
            return ImageFont.truetype(name, size)
        except OSError:
            pass
    return ImageFont.load_default(size=size)


def draw_case(title, shape, coast, land, depth, heights, target, result, layout, boats):
    top, bottom = 90, 650
    size = (608, round((bottom - top) * 608 / W))
    water = np.clip(depth / 21, 0, 1)[..., None]
    shallow, deep = np.array((137, 200, 191)), np.array((31, 71, 99))
    rgb = shallow * (1 - water) + deep * water
    t = np.clip(heights / 65, 0, 1)[..., None]
    base, peak = np.array((211, 203, 162)), np.array((75, 108, 86))
    ay, ax = np.gradient(heights)
    relief = np.clip(1 + (ax - ay) * .065, .80, 1.2)[..., None]
    ground = (base * (1 - t) + peak * t) * relief
    rgb = np.where(land[..., None], ground, rgb)
    too_shallow = ~land & (depth < target)
    rgb[too_shallow] = rgb[too_shallow] * .74 + np.array((209, 225, 176)) * .26
    coast_px = np.rint(coast / CELL).astype(int)
    rgb[coast_px, np.arange(SIZE[0])] = (238, 222, 175)
    rgb = rgb[round(top / CELL):round(bottom / CELL)]
    image = Image.fromarray(np.clip(rgb, 0, 255).astype(np.uint8)).resize(size, Image.Resampling.BICUBIC).convert("RGBA")
    layer = Image.new("RGBA", size)
    draw = ImageDraw.Draw(layer)
    scale = size[0] / W
    def xy(point):
        return (point[0] * scale, (point[1] - top) * scale)

    spans, vessels = layout
    reason, minima, approaches = result
    for path in approaches:
        if path and len(path) > 1:
            draw.line([xy(p) for p in path], fill="#89cbd0", width=1)
    for j, berth in enumerate([*vessels, *boats]):
        corners = [xy(p) for p in berth.corners()]
        blocked = (j < len(minima) and minima[j] < target) or (j < len(approaches) and approaches[j] is None)
        draw.polygon(corners, fill=(230, 111, 78, 110) if blocked else (196, 239, 239, 52))
        edge = "#ffba94" if blocked else "#ffe6a1" if berth.kind == "extra" else "#d9faf6"
        draw.line(corners + [corners[0]], fill=edge, width=1)
        cx, cy = berth.center
        angle = berth.angle
        dx, dy = math.cos(angle), math.sin(angle)
        hull = [(berth.length * -.39, 0), (-berth.length * .26, -berth.beam * .29),
                (berth.length * .24, -berth.beam * .32), (berth.length * .39, 0),
                (berth.length * .24, berth.beam * .32), (-berth.length * .26, berth.beam * .29)]
        draw.polygon([xy((cx + a * dx - b * dy, cy + a * dy + b * dx)) for a, b in hull],
                     fill="#f1c29f" if berth.kind == "small_boat" else (242, 245, 224, 249), outline=(40, 80, 91, 255))
    for span in spans:
        color = {"stone": STONE, "walk": WALK, "landing": LANDING}.get(span.kind, WOOD)
        points = [xy(p) for p in span.points]
        width = max(2, round(span.width * scale))
        stroke(draw, points, width + 2, "#574331")
        stroke(draw, points, width, color)
    draw.line([(size[0] - 121, size[1] - 24), (size[0] - 121 + 200 * scale, size[1] - 24)], fill="#e3f0e8", width=2)
    draw.text((size[0] - 121, size[1] - 47), "200 м", fill="#e3f0e8", font=font(15))
    image = Image.alpha_composite(image, layer).convert("RGB")
    card = Image.new("RGB", (size[0], size[1] + 98), PAPER)
    card.paste(image, (0, 88))
    g = ImageDraw.Draw(card)
    g.text((0, 0), f"{shape}   {title}", fill=INK, font=font(24, True))
    if reason:
        summary = f"Відхилено · {reason}"
    else:
        large = sum(v.beam > 14 for v in vessels)
        berths = f"{large} великих + {len(vessels) - large} малих" if large else f"{len(vessels)} малі місця"
        summary = f"{berths}  /  від {min(minima):.1f} м, потрібно {target:.1f} м".replace(".", ",")
    g.text((0, 33), summary, fill=MUTED, font=font(17))
    sizes = list(dimensions(spans))
    lengths = " / ".join(f"{pier['length_m']:.0f}" for pier in sizes)
    working_wings = sum(span.kind == "wing" for span in spans)
    details = f"Довжини {lengths} м  ·  Робочі відгалуження {working_wings}"
    extras = sum(b.kind == "extra" for b in vessels)
    if extras:
        details += f"  ·  +{extras} місця" if extras > 1 else "  ·  +1 місце"
    if boats:
        details += f"   ·   Малі човни {len(boats)}"
    g.text((0, 57), details, fill=MUTED, font=font(16))
    return card


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--seed", default=14, type=int)
    parser.add_argument("--shape", nargs="+", choices=CASES, default=list(CASES))
    depth_options = parser.add_mutually_exclusive_group()
    depth_options.add_argument("--depth", type=float, help="minimum natural depth at a berth, in meters")
    depth_options.add_argument("--draft", type=float, help="ship draft in meters; requires 0.5 m of extra water")
    parser.add_argument("--variants", type=int, choices=range(4), default=0,
                        help="number of alternative pier combinations per port, beyond the base layout")
    parser.add_argument("--out", type=Path, default=Path("Screenshots/MapGen/Harbors"))
    args = parser.parse_args()
    if args.seed < 0:
        parser.error("--seed must be nonnegative")
    if args.depth is not None and not 0 < args.depth <= 25:
        parser.error("--depth must be between 0 and 25 m")
    if args.draft is not None and not 0 < args.draft <= 24.5:
        parser.error("--draft must be between 0 and 24.5 m")
    args.out.mkdir(parents=True, exist_ok=True)
    cards, report = [], {}
    for shape in args.shape:
        title, role, enclosure, target = CASES[shape]
        target = args.draft + .5 if args.draft is not None else args.depth or target
        coast, land, depth, heights = terrain(args.seed + list(CASES).index(shape) * 53, shape, enclosure)
        for variant in range(args.variants + 1):
            spans, original = make_layout(shape, W / 2, coast, land, variant)
            berths, result, extras = fit_berths(spans, original, land, depth, target, role)
            reason, minima, approaches = result
            tag = f"{shape}-{variant + 1}" if args.variants else shape
            if reason is None:
                spans = [span for span in spans if span.kind != "wing" or arm_in_use(span, berths)]
            boats = small_boats(spans, berths, approaches, land, depth) if reason is None else []
            cards.append(draw_case(title, tag, coast, land, depth, heights, target, result, (spans, berths), boats))
            record = {"fits": reason is None, "role": role, "design_depth_m": target, "rejected_reason": reason,
                      "timber_piers": list(dimensions(spans)),
                      "spans": [vars(v) for v in spans], "berths": [vars(v) for v in berths],
                      "extra_berths": extras, "small_boat_berths": [vars(v) for v in boats]}
            if minima:
                record.update(minimum_depth_m=round(min(minima), 3), berth_depths_m=[round(v, 3) for v in minima])
            if approaches:
                record["berth_approaches"] = approaches
            report[tag] = record
            print(f"{tag}: {reason or 'fits'}, {len(berths)} berths, requires {target:.1f} m", flush=True)

    cols = 2 if len(cards) == 4 else min(3, len(cards))
    rows = math.ceil(len(cards) / cols)
    margin, gap, header = 38, 26, 130
    cw, ch = cards[0].size
    sheet = Image.new("RGB", (margin * 2 + cols * cw + (cols - 1) * gap, header + rows * ch + margin), PAPER)
    g = ImageDraw.Draw(sheet)
    g.text((margin, 22), "Планування гаваней", fill=INK, font=font(38, True))
    g.text((margin, 72), f"Синтетичний рельєф  ·  сід {args.seed}", fill=MUTED, font=font(19))
    x = max(margin, sheet.width - 670)
    y = 77 if cols > 1 else 105
    for color, label in [(STONE, "Камінь"), (WOOD, "Робочі пірси"), (WALK, "Поміст"),
                         (LANDING, "Посадки"), ("#89cbd0", "Підхід"), ("#b5d3b5", "Мілина")]:
        g.rectangle((x, y, x + 14, y + 14), color, outline=MUTED)
        g.text((x + 21, y - 3), label, fill=INK, font=font(16))
        x += 32 + round(g.textlength(label, font=font(16)))
    for i, card in enumerate(cards):
        sheet.paste(card, (margin + (i % cols) * (cw + gap), header + (i // cols) * ch))
    suffix = "" if args.shape == list(CASES) else "-" + "-".join(v.replace("+", "plus") for v in args.shape)
    if args.variants:
        suffix += f"-v{args.variants + 1}"
    if args.draft is not None:
        suffix += f"-draft-{args.draft:g}"
    if args.depth is not None:
        suffix += f"-depth-{args.depth:g}"
    path = args.out / f"harbors-{args.seed}{suffix}.png"
    sheet.save(path)
    path.with_suffix(".json").write_text(json.dumps(report, indent=2), encoding="utf-8")
    print(path.resolve())
    return 0 if any(row["fits"] for row in report.values()) else 1


if __name__ == "__main__":
    raise SystemExit(main())
