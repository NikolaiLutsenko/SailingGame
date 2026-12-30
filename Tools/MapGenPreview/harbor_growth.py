"""Preview one harbor as successive additions to the same shore. Requires numpy, scipy and Pillow."""
from __future__ import annotations

import argparse
from dataclasses import asdict, dataclass
from itertools import pairwise
import json
import math
from pathlib import Path

import numpy as np
from PIL import Image, ImageDraw
from scipy import ndimage as nd

from harbors import (
    CELL, INK, MUTED, PAPER, SIZE, W, Span, arm_in_use, check, fill_open_faces, font,
    mask, pier_enters_land, small_boats, stone_berth, stroke, terrain,
)

PHASES = (
    ("Стара пристань", "Місцевий причал, човновий спуск і склади біля берега", "#96663c"),
    ("Торговий порт", "Кам’яна набережна і регулярний ряд складів", "#d3d1c6"),
    ("Порт розрісся", "Довгий вантажний пірс, добудоване крило й човнові посадки", "#be7b48"),
    ("Пізня добудова", "Зовнішній пірс і нові поперечні причали різної довжини", "#e0ad72"),
)
DEPTH = 9.5


@dataclass(frozen=True)
class Pattern:
    title: str
    relief: int
    quay_sizes: tuple[int, ...]
    old: tuple[int, int]
    cargo: tuple[int, int, int, int]
    outer: tuple[int, int, int, int]
    elbow: bool = True


# Each pattern changes the priorities of the same incremental generator, not its berth checks.
# Dock tuples give shoreline position, length, alignment and preferred first wing length.
PATTERNS = {
    "mixed": Pattern("Торговий порт із двома крилами", 205, (348,), (339, 108),
                     (935, 296, -16, 129), (149, 252, 24, 114)),
    "quayside": Pattern("Велика набережна й вантажний пірс", 154, (424, 386, 348), (305, 92),
                        (925, 321, -22, 137), (173, 181, 11, 96), False),
    "landing": Pattern("Рибальська пристань, що стала портом", 187, (232,), (340, 143),
                       (901, 206, 14, 104), (157, 201, 31, 95), False),
    "outport": Pattern("Велике зовнішнє розширення", 239, (348,), (371, 103),
                       (955, 219, -11, 109), (137, 318, 32, 136)),
}


@dataclass
class Piece:
    span: Span
    phase: int
    use: str

    @property
    def material(self):
        return "stone" if self.span.kind == "stone" else "timber"


@dataclass
class Phase:
    pieces: list
    berths: list
    paths: list
    boats: list


def develop(seed, pattern=PATTERNS["mixed"]):
    coast, land, depth, heights = terrain(seed + 212, "E", pattern.relief)
    rng = np.random.default_rng(seed)
    pieces, berths, paths, history = [], [], [], []

    def shore(x, offset=0):
        return (x, float(np.interp(x / CELL, np.arange(len(coast)), coast)) + offset)

    def on_land_walk(a, b):
        samples = max(2, math.ceil(abs(a - b) / 12))
        return Span("walk", [shore(x, -2) for x in np.linspace(a, b, samples)], 5)

    def same_face(berth, pier):
        a, b = pier.points[0], pier.points[-1]
        length = math.dist(a, b)
        dx, dy = (b[0] - a[0]) / length, (b[1] - a[1]) / length
        x, y = berth.center[0] - a[0], berth.center[1] - a[1]
        return berth.kind != "stone" and 0 < x * dx + y * dy < length and abs(x * dy - y * dx) < 25

    def commit(options, phase, use, minimum=0, extra=0, stone=False, rework=None):
        earlier_arms = [p.span for p in pieces if rework and p.span.kind == "wing" and p.span.pier == rework.pier]
        straight_arms = [span for span in earlier_arms if len(span.points) == 2]
        kept = berths if rework is None else [b for b in berths if not same_face(b, rework) and
                                             not any(arm_in_use(arm, [b]) for arm in straight_arms)]
        replaced = len(berths) - len(kept)
        for additions in options:
            spans = [p.span for p in pieces] + additions
            if earlier_arms and np.any(mask(additions) & mask(earlier_arms)):
                continue
            if stone:
                # The masonry is shore-supported and separated from earlier timber decks.
                masonry = mask([additions[0]])
                older_decks = mask([p.span for p in pieces if p.span.kind in ("timber", "wing", "landing")])
                if not np.any(masonry & land) or np.any(masonry & nd.binary_dilation(older_decks)):
                    continue
            if any(pier_enters_land(span, land) for span in additions if span.kind == "landing"):
                continue
            # Preserve the open approach in the head of the bay and the earlier stages' working berths.
            if np.any(mask(additions) & mask(circle=(625, 575, 75))):
                continue
            new = []
            if stone:
                quay = additions[0]
                for a, b in pairwise(quay.points):
                    berth = stone_berth(a, b)
                    x, y = berth.center
                    margin = (quay.width - 12) / 2 + CELL
                    berth.center = (x - math.sin(berth.angle) * margin, y + math.cos(berth.angle) * margin)
                    new.append(berth)
            if kept or new:
                result = check(spans, kept + new, land, depth, DEPTH)
                if result[0]:
                    continue
                current_paths = result[2]
            else:
                current_paths = []
            if extra:
                faces = additions if rework is None else [*additions, *earlier_arms, rework]
                new += fill_open_faces(spans, kept + new, current_paths, land, depth, DEPTH, extra + replaced, faces=faces)
            if len(new) < minimum + replaced:
                continue
            combined = kept + new
            working_arms = [arm for arm in (*straight_arms, *additions) if arm.kind == "wing" and len(arm.points) == 2]
            if any(not arm_in_use(arm, combined) for arm in working_arms):
                continue
            if combined:
                result = check(spans, combined, land, depth, DEPTH)
                if result[0]:
                    continue
            else:
                result = (None, [], [])
            pieces.extend(Piece(span, phase, use) for span in additions)
            berths[:] = combined
            paths[:] = result[2]
            return True
        return False

    def timber_options(x, length, headings, width, link=None, kind="timber"):
        pier = len(pieces) + 1
        for offset in (0, -22, 24, -49, 51):
            root = x + offset
            start = shore(root, 4)
            for heading in headings:
                angle = math.radians(heading)
                for reach in (length, length - 25):
                    end = (start[0] + math.sin(angle) * reach, start[1] + math.cos(angle) * reach)
                    if not 20 < end[0] < W - 20 or end[1] > 790:
                        continue
                    options = [Span(kind, [start, end], width, pier)]
                    if link is not None:
                        options.append(on_land_walk(link, root))
                    yield options

    def short_landing(x, length, direction, phase, link):
        pier = len(pieces) + 1
        def options():
            for shift in (0, -18, 22, -46, 47):
                root = x + shift
                ax, ay = shore(root, 4)
                bend = (ax + 6 * direction, ay + length * .55)
                end = (bend[0] + length * .52 * direction, bend[1] + length * .28)
                small = Span("landing", [(ax, ay), bend, end], 5, pier)
                yield [small, on_land_walk(link, root)]
        return commit(options(), phase, "човнова посадка")

    def snapshot():
        spans = [p.span for p in pieces]
        visible_boats = small_boats(spans, berths, paths, land, depth)
        history.append(Phase(pieces.copy(), berths.copy(), paths.copy(), visible_boats))

    def arms(pier, reaches, fractions, sides=(1, -1)):
        a, b = pier.points
        length = math.dist(a, b)
        dx, dy = (b[0] - a[0]) / length, (b[1] - a[1]) / length
        for reach in reaches:
            for frac in fractions:
                join = (a[0] + (b[0] - a[0]) * frac, a[1] + (b[1] - a[1]) * frac)
                for side in sides:
                    end = (join[0] - side * dy * reach, join[1] + side * dx * reach)
                    if 20 < end[0] < W - 20 and end[1] < 770:
                        yield [Span("wing", [join, end], 9, pier.pier)]

    def elbow(pier):
        a, b = pier.points
        angle = math.atan2(b[0] - a[0], b[1] - a[1])
        for deflection in (-30, 25, -46, 44):
            heading = angle + math.radians(deflection)
            join = (b[0] + 28 * math.sin(angle), b[1] + 28 * math.cos(angle))
            tip = (join[0] + 105 * math.sin(heading), join[1] + 105 * math.cos(heading))
            if 22 < tip[0] < W - 22 and tip[1] < 765:
                yield [Span("wing", [b, join, tip], 10, pier.pier)]

    old = pattern.old[0] + float(rng.integers(-17, 18))
    commit(timber_options(old, pattern.old[1], (-17, 5, -28, 18), 9), 0, "стара пристань", minimum=1, extra=2)
    short_landing(old - 76, 48, 1, 0, old)
    if pattern == PATTERNS["landing"]:
        short_landing(old + 50, 39, -1, 0, old)
    snapshot()

    quay_center = 620 + float(rng.integers(-12, 13))
    def quays():
        for frontage in pattern.quay_sizes:
            slots = max(2, round(frontage / 109))
            for shift in (0, 17, -19, 36, -34, 60, 85):
                x = quay_center + shift
                stations = np.linspace(x - frontage / 2, x + frontage / 2, slots * 8 + 1)
                shore_y = np.array([shore(v)[1] for v in stations])
                slope, base = np.polyfit(stations - x, shore_y, 1)
                for outward in (3, 6, 0):
                    bank = base + slope * (stations - x) + outward
                    if bank.max() >= SIZE[1] * CELL or np.max(np.abs(bank - shore_y)) > 15:
                        continue
                    run = [(float(v), float(y)) for v, y in zip(stations[::8], bank[::8], strict=True)]
                    yield [Span("stone", run, 16), on_land_walk(old, run[0][0])]
    commit(quays(), 1, "запланована набережна", minimum=2, stone=True)
    quay_end = next((p.span.points[-1][0] for p in pieces if p.material == "stone"), quay_center)
    snapshot()

    position, reach, heading, wing = pattern.cargo
    outer = position + float(rng.integers(-17, 18))
    commit(timber_options(outer, reach, (heading, -28, 7, -37), 16, quay_end),
           2, "вантажний пірс", minimum=2, extra=5)
    cargo = next((p.span for p in pieces if p.phase == 2 and p.span.kind == "timber"), None)
    if cargo is not None:
        commit(arms(cargo, (wing, wing - 15, 92), (.56, .65, .46)), 2, "перше вантажне крило", minimum=1, extra=2, rework=cargo)
    old_pier = next((p.span for p in pieces if p.phase == 0 and p.span.kind == "timber"), None)
    if old_pier is not None:
        commit(arms(old_pier, (84, 76), (.72, .81, .63, .88)), 2, "крило старої пристані", minimum=1, extra=2, rework=old_pier)
    short_landing(old + 65, 51, 1, 2, old)
    short_landing(quay_end + 30, 58, -1, 2, outer)
    snapshot()

    position, reach, heading, wing = pattern.outer
    new = position + float(rng.integers(-17, 18))
    commit(timber_options(new, reach, (heading, 13, 39, 0, -12), 12, old),
           3, "зовнішній пірс", minimum=2, extra=4)
    if cargo is not None:
        commit(arms(cargo, (91, 78, 102), (.86, .76, .95, .29)), 3, "друге вантажне крило", minimum=1, extra=2, rework=cargo)
        if pattern.elbow:
            commit(elbow(cargo), 3, "ламане продовження вантажного пірса", minimum=1, extra=2, rework=cargo)
    outport = next((p.span for p in pieces if p.phase == 3 and p.span.kind == "timber"), None)
    if outport is not None:
        commit(arms(outport, (wing, wing - 17, 85), (.74, .63, .84)), 3, "довге крило зовнішнього пірса", minimum=1, extra=2, rework=outport)
        commit(arms(outport, (79, 86, 74), (.45, .91, .54), (-1, 1)), 3, "коротше робоче крило", minimum=1, extra=2, rework=outport)
    short_landing(old - 20, 42, -1, 3, old)
    snapshot()
    return coast, land, depth, heights, history


def render_map(phase, coast, land, depth, heights, seed, width):
    top, bottom = 48, 780
    scale = width / W
    rgb = np.zeros((*land.shape, 3), np.float32)
    t = np.clip(depth / 25, 0, 1)[..., None]
    rgb[:] = np.array([158, 197, 180]) * (1 - t) + np.array([37, 70, 87]) * t
    up = np.clip(heights / 55, 0, 1)[..., None]
    ground = np.array([224, 209, 163]) * (1 - up) + np.array([102, 130, 94]) * up
    tilt = np.clip(1 + (np.gradient(heights, axis=1) - np.gradient(heights, axis=0)) * .05, .87, 1.11)
    rgb[land] = (ground * tilt[..., None])[land]
    coast_px = np.rint(coast / CELL).astype(int)
    rgb[coast_px, np.arange(SIZE[0])] = (239, 224, 178)
    rgb = rgb[round(top / CELL):round(bottom / CELL)]
    base = Image.fromarray(np.clip(rgb, 0, 255).astype(np.uint8)).resize(
        (width, round((bottom - top) * scale)), Image.Resampling.BICUBIC).convert("RGBA")
    layer = Image.new("RGBA", base.size)
    draw = ImageDraw.Draw(layer)

    def xy(p):
        return (p[0] * scale, (p[1] - top) * scale)

    # Small shore-side clusters communicate the scale and the different plans behind the frontages.
    def yard(piece, index):
        span = piece.span
        if span.kind not in ("stone", "timber"):
            return
        rng = np.random.default_rng(seed + 41 * index)
        ax, ay = span.points[0]
        if piece.material == "stone":
            bx, by = span.points[-1]
            length = math.dist((ax, ay), (bx, by))
            dx, dy = (bx - ax) / length, (by - ay) / length
            centers = [(ax + u * dx + row * dy, ay + u * dy - row * dx)
                       for row in (30, 56) for u in np.arange(20, length - 14, 29)]
        else:
            dx, dy = 1, 0
            centers = [(ax + dx, ay - dy) for dx, dy in [(12, 21), (-13, 30), (29, 43), (-35, 49), (4, 65)]]
        for x, y in centers:
            if not 20 < x < W - 20 or not top < y < bottom:
                continue
            if piece.material == "stone":
                w, h = 20, 12
            else:
                x += rng.uniform(-3, 3)
                y += rng.uniform(-3, 3)
                w, h = rng.uniform(8, 17), rng.uniform(7, 12)
            if any(cy >= float(np.interp(cx / CELL, np.arange(len(coast)), coast))
                   for cx in (x - w / 2, x + w / 2) for cy in (y - h / 2, y + h / 2)):
                continue
            corners = [(x + u * dx - v * dy, y + u * dy + v * dx)
                       for u, v in ((-w / 2, -h / 2), (w / 2, -h / 2), (w / 2, h / 2), (-w / 2, h / 2))]
            draw.polygon([xy(corner) for corner in corners], fill=PHASES[piece.phase][2], outline="#75664d")

    for index, piece in enumerate(phase.pieces):
        yard(piece, index)
    for path in phase.paths:
        if len(path) > 1:
            draw.line([xy(p) for p in path], fill=(142, 204, 209, 117), width=max(1, round(scale)))
    for berth in phase.berths + phase.boats:
        x, y = berth.center
        dx, dy = math.cos(berth.angle), math.sin(berth.angle)
        bow, beam = berth.length / 2, berth.beam * .35
        hull = [(-bow * .84, 0), (-bow * .55, -beam), (bow * .62, -beam),
                (bow * .92, 0), (bow * .62, beam), (-bow * .55, beam)]
        corners = [xy(point) for point in berth.corners()]
        draw.line(corners + [corners[0]], fill=(226, 241, 218, 161), width=1)
        draw.polygon([xy((x + a * dx - b * dy, y + a * dy + b * dx)) for a, b in hull],
                     fill="#f8e9c8" if berth.beam > 14 else "#f0e2b9", outline="#33454a")
    for piece in phase.pieces:
        span = piece.span
        masonry = piece.material == "stone"
        color = "#d3d1c6" if masonry else "#c9a963" if span.kind == "walk" else PHASES[piece.phase][2]
        points = [xy(p) for p in span.points]
        w = max(2, round(span.width * scale))
        stroke(draw, points, w + 2, "#63676a" if masonry else "#504736")
        stroke(draw, points, w, color)
        for a, b in pairwise(span.points):
            length = math.dist(a, b)
            if not length or span.width < 8:
                continue
            dx, dy = (b[0] - a[0]) / length, (b[1] - a[1]) / length
            half = span.width * .43
            for u in np.arange(4, length - 2, 9 if masonry else 5):
                x, y = a[0] + dx * u, a[1] + dy * u
                draw.line([xy((x - dy * half, y + dx * half)), xy((x + dy * half, y - dx * half))],
                          fill=(91, 91, 84, 73) if masonry else (78, 48, 28, 72), width=1)
    a, b = width - round(200 * scale) - 25, width - 25
    y = base.height - 24
    draw.line([(a, y), (b, y)], fill="#e5eddb", width=2)
    draw.text((a, y - 22), "200 м", font=font(15), fill="#e5eddb")
    return Image.alpha_composite(base, layer).convert("RGB")


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--seed", type=int, default=14)
    parser.add_argument("--pattern", choices=PATTERNS, default="mixed", help="development priorities for this port")
    parser.add_argument("--out", type=Path, default=Path("Screenshots/MapGen/Harbors"))
    args = parser.parse_args()
    if args.seed < 0:
        parser.error("--seed must be nonnegative")
    pattern = PATTERNS[args.pattern]
    coast, land, depth, heights, history = develop(args.seed, pattern)
    images = [render_map(phase, coast, land, depth, heights, args.seed, 760) for phase in history]
    final = render_map(history[-1], coast, land, depth, heights, args.seed, 1576)
    w, h = images[0].size
    margin, gap = 35, 56
    sheet = Image.new("RGB", (w * 2 + gap + margin * 2, 108 + (h + 70) * 2 + margin), PAPER)
    draw = ImageDraw.Draw(sheet)
    draw.text((margin, 16), pattern.title, fill=INK, font=font(40, True))
    draw.text((margin, 67), f"Чотири етапи на одному березі · синтетичний рельєф · сід {args.seed}",
              fill=MUTED, font=font(20))
    for i, (phase, image) in enumerate(zip(history, images, strict=True)):
        x, y = margin + i % 2 * (w + gap), 110 + i // 2 * (h + 70)
        title, notes, color = PHASES[i]
        draw.rectangle((x, y + 8, x + 14, y + 22), fill=color, outline=INK)
        draw.text((x + 25, y), title, fill=INK, font=font(26, True))
        draw.text((x, y + 35), f"{notes} · місць {len(phase.berths)}", fill=MUTED, font=font(16))
        sheet.paste(image, (x, y + 61))
    args.out.mkdir(parents=True, exist_ok=True)
    suffix = "" if args.pattern == "mixed" else f"-{args.pattern}"
    path = args.out / f"harbor-growth-{args.seed}{suffix}"
    sheet.save(path.with_suffix(".png"))
    final.save(path.with_name(path.name + "-final").with_suffix(".png"))
    path.with_suffix(".json").write_text(json.dumps([asdict(stage) for stage in history], indent=2), encoding="utf-8")
    for i, phase in enumerate(history):
        added = [p.use for p in phase.pieces if p.phase == i and p.span.kind != "walk"]
        print(i + 1, len(phase.berths), len(phase.boats), added)
    return 0 if all(a.pieces != b.pieces for a, b in pairwise(history)) and history[0].berths else 1


if __name__ == "__main__":
    raise SystemExit(main())
