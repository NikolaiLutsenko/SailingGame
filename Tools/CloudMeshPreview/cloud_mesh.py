"""Generate editable cloud surfaces and a standalone WebGL preview. Requires NumPy."""
import argparse
import base64
import json
from itertools import product
from pathlib import Path
from time import perf_counter

import numpy as np


CORNERS = list(product(range(2), repeat=3))
EDGES = [(a, b) for a in CORNERS for b in CORNERS
         if sum(y - x for x, y in zip(a, b)) == 1 and all(x <= y for x, y in zip(a, b))]
LEVELS = {"Low": 22, "Medium": 36, "High": 72}
SCENES = ("Окремі купчасті", "Середня хмарність", "Суцільне покриття", "Дощ і гроза")


def surface_field(points, step, bottom, origin_points, search_margin=0):
    """Smooth unions of ellipsoids. Coordinates and the sampling step are in km."""
    centers = np.array([p[0] for p in origin_points])
    radii = np.array([p[1] for p in origin_points])
    padding = 4 * step
    lo = (centers - radii).min(axis=0) - padding
    hi = (centers + radii).max(axis=0) + padding
    axes = [start + np.arange(int(np.ceil((end - start) / step)) + 1) * step
            for start, end in zip(lo, hi)]
    x, y, z = np.meshgrid(*axes, indexing="ij", sparse=True)
    field = np.full(tuple(map(len, axes)), 10.0, dtype=np.float32)
    for (cx, cy, cz), (rx, ry, rz), blend in points:
        # Approximate signed distance. The zero of an individual lobe is exact.
        # Evaluate small lobes only near the part of the surface they can move.
        nearest = min(rx, ry, rz)
        reach = 1 + (blend + 2 * step + search_margin) / nearest
        slices = tuple(slice(np.searchsorted(axis, c-r*reach), np.searchsorted(axis, c+r*reach, "right"))
                       for axis, c, r in zip(axes, (cx, cy, cz), (rx, ry, rz)))
        sx, sy, sz = slices
        dx, dy, dz = (x[sx] - cx) / rx, (y[:, sy] - cy) / ry, (z[:, :, sz] - cz) / rz
        radial = np.sqrt(dx**2 + dy**2 + dz**2)
        slope = np.sqrt((dx/rx)**2 + (dy/ry)**2 + (dz/rz)**2)
        d = radial * (radial - 1) / np.maximum(slope, 1e-8)
        d = np.where(radial < .001, -nearest, d)
        local = field[slices]
        overlap = np.maximum(blend - np.abs(local - d), 0)
        local[:] = np.minimum(local, d) - overlap**2 / (4 * blend)
    if bottom is not None:
        base = bottom + .018 * np.sin(x * 3 + z) + .011 * np.cos(z * 4 - x)
        # Keep a nearly level condensation base with a short transition at its edge.
        blend = .064
        overlap = np.maximum(blend - np.abs(field - (base - y)), 0)
        field = np.maximum(field, base - y) + overlap**2 / (4 * blend)
    return field, lo


def surface_net(field, origin, step):
    """One indexed vertex per crossed cell. Join cells around crossed grid edges."""
    shape = np.array(field.shape) - 1
    signs = field < 0
    corner_signs = [signs[tuple(slice(d, d + n) for d, n in zip(c, shape))] for c in CORNERS]
    cells = np.stack(np.nonzero(np.logical_or.reduce(corner_signs) &
                                ~np.logical_and.reduce(corner_signs)), axis=1)
    locations = np.zeros((len(cells), 3), dtype=np.float64)
    weights = np.zeros(len(cells), dtype=np.int32)
    values = {c: field[tuple((cells + c).T)] for c in CORNERS}
    for start, end in EDGES:
        a, b = values[start], values[end]
        cross = (a < 0) != (b < 0)
        fraction = a[cross] / (a[cross] - b[cross])
        locations[cross] += start + fraction[:, None] * (np.array(end) - start)
        weights[cross] += 1
    vertices = origin + step * (cells + locations / weights[:, None])
    index = np.full(shape, -1, dtype=np.int32)
    index[tuple(cells.T)] = np.arange(len(cells))
    faces = []
    for axis in range(3):
        order = (axis, (axis + 1) % 3, (axis + 2) % 3)
        edges = signs.transpose(order)
        adjacent = index.transpose(order)
        start = edges[:-1, 1:-1, 1:-1]
        end = edges[1:, 1:-1, 1:-1]
        mask = start != end
        quad = np.stack((adjacent[:, :-1, :-1][mask], adjacent[:, 1:, :-1][mask],
                         adjacent[:, 1:, 1:][mask], adjacent[:, :-1, 1:][mask]), axis=1)
        if np.any(quad < 0):
            raise ValueError("Surface meets a cell without a vertex")
        flip = ~start[mask]
        quad[flip] = quad[flip][:, [0, 3, 2, 1]]
        faces.extend((quad[:, [0, 1, 2]], quad[:, [0, 2, 3]]))
    faces = np.concatenate(faces)
    # Soften the voxel grid's short edges without collapsing the round lobes.
    edges = np.unique(np.sort(np.concatenate((faces[:, :2], faces[:, 1:], faces[:, [0, 2]])), axis=1), axis=0)
    a, b = edges.T
    degree = np.bincount(edges.ravel(), minlength=len(vertices))[:, None]
    for amount in (.43, -.34, .34, -.29):
        neighbors = np.zeros_like(vertices)
        np.add.at(neighbors, a, vertices[b])
        np.add.at(neighbors, b, vertices[a])
        vertices += amount * (neighbors / np.maximum(degree, 1) - vertices)
    normals = np.zeros_like(vertices)
    triangles = vertices[faces]
    direction = np.cross(triangles[:, 1] - triangles[:, 0], triangles[:, 2] - triangles[:, 0])
    for corner in faces.T:
        np.add.at(normals, corner, direction)
    normals /= np.maximum(np.linalg.norm(normals, axis=1, keepdims=True), 1e-12)
    return vertices, normals, faces, a, b, degree


def bake_crevices(field, origin, step, vertices, normals, width):
    """Soft occlusion for the preview: test the resting surface around each vertex."""
    tangent = np.cross(normals, np.where((np.abs(normals[:, 1]) < .85)[:, None],
                                        (0., 1., 0.), (1., 0., 0.)))
    tangent /= np.maximum(1e-12, np.linalg.norm(tangent, axis=1, keepdims=True))
    bitangent = np.cross(normals, tangent)
    covered = np.zeros(len(vertices))
    shape = np.array(field.shape)
    for angle in np.arange(6) * (np.pi / 3):
        direction = np.cos(angle) * tangent + np.sin(angle) * bitangent
        blocked = np.zeros(len(vertices))
        for distance in (max(1.9 * step, .051 * width), max(3.0 * step, .108 * width)):
            sample = vertices + distance * (direction + .32 * normals)
            coords = np.rint((sample - origin) / step).astype(int)
            valid = np.all((coords >= 0) & (coords < shape), axis=1)
            inside = field[tuple(coords[valid].T)]
            blocked[valid] = np.maximum(blocked[valid], np.clip(.16 - inside / (.65 * step), 0, 1))
        covered += blocked
    return np.clip(covered / 4, 0, 1)


BLOCK_PATTERNS = {
    "crown": [(-.16, .80, .53), (-.83, .36, .48), (.70, .47, .54), (.14, -.10, .43)],
    "tower": [(-.83, .33, .51), (.66, .48, .56), (.09, .76, .49), (2.46, .25, .53)],
    "roll": [(-.89, -.30, .60), (.75, -.37, .57), (.23, .33, .55)],
}


def child_axes(rng, radii, share, pattern):
    """Inherit volume scale, then draw a fresh aspect ratio and long axis."""
    scale = np.cbrt(np.prod(radii)) * share * rng.uniform(.87, 1.11)
    shape, orientation, amount = rng.random(3)
    axes = np.ones(3)
    if shape < (.22 if pattern == "roll" else .36):
        axes[:] = (.94 + .10 * orientation, 1.03, .96 + .13 * amount)
    elif shape < (.49 if pattern == "roll" else .76):
        long_axis = (0 if orientation < .5 else 2) if pattern == "roll" else int(orientation * 3)
        axes[long_axis] = 1.15 + .47 * amount
        axes[(long_axis + 1) % 3] = .88 + .08 * orientation
    else:
        axes[0] = 1.03 + .35 * orientation
        axes[1] = .59 + .23 * amount
        axes[2] = .90 + .15 * (1 - orientation)
    return axes * (scale / np.cbrt(np.prod(axes)))


def divide_block(rng, levels, links, center, radii, facing, depth, pattern="crown", parent=-1):
    """Recursively divide a rounded block into locally layered, overlapping blocks."""
    # Keep the body of each block. Its children shape the exposed face and stay
    # joined to it when the less resolved generations are omitted.
    index = len(levels[depth])
    levels[depth].append((center, radii, radii.min() * .29))
    links[depth].append(parent)
    if depth + 1 == len(levels):
        return

    # Rotate the pattern about the parent's outward direction and shrink its scale
    # every generation. Individual oval proportions are sampled independently.
    for turn, rise, share in BLOCK_PATTERNS[pattern]:
        bearing = facing + turn + rng.uniform(-.20, .20)
        y = np.clip(rise + rng.uniform(-.12, .12), -.25, .93)
        spread = np.sqrt(1 - y*y)
        direction = np.array([spread*np.sin(bearing), y, -spread*np.cos(bearing)])
        child_center = center + radii * direction * rng.uniform(.72, .85)
        child_radii = child_axes(rng, radii, share, pattern)
        divide_block(rng, levels, links, child_center, child_radii, bearing, depth + 1, pattern, index)


def layered_cumulus(rng, half_width, height, lean):
    """Three overlapping macro tiers, each using the same subdivision rule."""
    scale = np.array([half_width, height, half_width])
    # Broad low blocks; a narrower middle step further back; asymmetrical
    # crowns above it. This spacing remains visible at sea-level.
    tiers = [
        [((-.63, .19, .00), (.44, .26, .36), -1.02),
         ((-.13, .18, -.15), (.46, .26, .37), .10),
         ((.46, .17, -.11), (.50, .23, .37), .73)],
        [((-.35, .45, .02), (.40, .33, .35), -.71),
         ((.28, .38, .01), (.39, .30, .32), .56),
         ((.06, .44, .29), (.35, .34, .29), 2.82)],
        [((-.24, .74, .14), (.32, .31, .32), -.35),
         ((.18, .65, .19), (.26, .29, .27), 1.32)],
    ]
    levels = [[], [], [], []]
    links = [[], [], [], []]
    for tier in tiers:
        for center, radii, bearing in tier:
            center = np.array(center) + rng.uniform(-.055, .055, 3)
            center[0] += lean * center[1]
            divide_block(rng, levels, links, center * scale,
                         np.array(radii) * scale * rng.uniform(.93, 1.07, 3),
                         bearing, 0)
    # Preserve the first three seeded tiers from the comparison viewer.
    return levels[:3], links[:3], 0.


def storm(rng):
    """Broad common base, staggered turrets, then a thin downwind anvil."""
    levels = [[
        ((-.45, .38, .20), (1.03, .70, .89), .22),
        ((.52, .33, -.10), (1.03, .65, .77), .23),
    ], [], []]
    links = [[-1, -1], [], []]
    for center_x, center_z, top, width in [(-.49, .05, 3.95, .91), (.63, -.46, 2.78, .78),
                                          (-1.07, .35, 1.96, .66)]:
        for t in np.linspace(.22, .86, 5):
            y = t * top
            x = center_x + .58 * t**2
            radius = width * (1 - .34 * t) * rng.uniform(.89, 1.12)
            center = np.array([x + rng.uniform(-.14, .16), y, center_z + rng.uniform(-.12, .12)])
            radii = np.array([radius, .19 * top, .87 * radius])
            if y < 2.75:
                facing = center_x * .8 + rng.uniform(-.55, .55)
                divide_block(rng, levels, links, center, radii, facing, 0, "tower")
            else:
                levels[0].append((center, radii, .17))
                links[0].append(-1)
    for center, radii in [
        ((.40, 3.48, -.02), (1.10, .48, .86)),
        ((1.24, 3.67, .08), (1.48, .32, .98)),
        ((2.14, 3.77, .10), (1.47, .24, 1.14)),
        ((3.22, 3.83, .07), (1.24, .17, .91)),
        ((2.75, 3.76, -.78), (1.09, .14, .55)),
        ((2.44, 3.70, .91), (.93, .15, .58)),
    ]:
        levels[0].append((center, radii, .14))
        links[0].append(-1)
    return levels, links, 0.


def stratocumulus(rng, closed=False):
    """Broad irregular rolls with open strips between most of the bands."""
    levels = [[], [], []]
    links = [[], [], []]
    bands = [(-1.23, (-2.3, -1.26, -.16, .99, 1.95)),
             (.02, (-2.38, -1.41, -.29, 1.05, 2.16)),
             (1.27, (-1.91, -.87, .20, 1.22))]
    for row, (z, centers) in enumerate(bands):
        for i, start_x in enumerate(centers):
            x = start_x + rng.uniform(-.15, .15)
            depth = z + .18 * np.sin(x * 1.13 + row) + rng.uniform(-.12, .12)
            reach = rng.uniform(.65, .95)
            thickness = rng.uniform(.14, .31)
            wide = rng.uniform(.60, .78) if closed else rng.uniform(.39, .57)
            center = np.array([x, .04 + rng.uniform(-.09, .13), depth])
            radii = np.array([reach, thickness, wide])
            divide_block(rng, levels, links, center, radii, (-1)**i * .42, 0, "roll")
    if not closed:
        for x, z in [(-1.75, -.56), (.58, .65), (1.68, -.60)]:
            levels[0].append(((x, .08, z), (.57, .18, .58), .12))
            links[0].append(-1)
    return levels, links, None


def cloud_library(seed):
    rng = np.random.default_rng(seed)
    return {
        "Cumulus A": layered_cumulus(rng, .75, .46, -.12),
        "Cumulus B": layered_cumulus(rng, .54, .49, .24),
        "Cumulus C": layered_cumulus(rng, .76, .65, .08),
        "Rain cloud": layered_cumulus(rng, 1.49, 1.62, .17),
        "Broken layer": stratocumulus(rng),
        "Joined layer": stratocumulus(rng, closed=True),
        "Thunderhead": storm(rng),
    }


def arrangements(seed):
    rng = np.random.default_rng(seed + 1)

    def place(name, x, y, z, size=1, angle=0):
        return {"name": name, "p": [x, y, z], "size": size, "angle": angle}

    few = [place("Cumulus A", -.5, 1.30, 4.05, 1.05, -.15),
           place("Cumulus B", -1.92, 1.28, 5.95, .88, .46),
           place("Cumulus C", 1.0, 1.34, 6.60, .95, -.37),
           place("Cumulus B", .20 + rng.uniform(-.3, .3), 1.33, 9.20, .71, .28)]
    broken = [*few, place("Broken layer", -4.05, 2.03, 7.9, 1.26, .22),
              place("Broken layer", -5.2, 2.19, 14.8, 1.33, -.18),
              place("Thunderhead", 4.65, 1.42, 18.0, 1.61, -.24)]
    overcast = [place("Joined layer", i * 4.5, 1.63 + .12 * ((i+j) % 3), 1.8 + j * 3.55,
                      1.28, .06 * (i - j)) for i, j in product(range(-2, 3), range(4))]
    stormy = [place("Thunderhead", -1.7, 1.6, 7.3, 1.55, .25),
              place("Rain cloud", 3.1, 1.6, 6.2, 1.4, 1),
              place("Rain cloud", -4.1, 1.72, 10.8, 1.38, .6),
              place("Joined layer", 5.3, 1.7, 10, 1.13, -.3), *few]
    return dict(zip(SCENES, [few, broken, overcast, stormy]))


def encode(array, dtype):
    return base64.b64encode(np.asarray(array, dtype=dtype).tobytes()).decode("ascii")


def project_to_surface(vertices, field, origin, step):
    """Bring an existing mesh onto a simpler field, keeping vertex correspondence."""
    p = vertices.copy()
    size = np.array(field.shape)
    for _ in range(18):
        q = np.clip((p-origin)/step, 0, size-1.00001)
        cell = q.astype(np.int32)
        fraction = q-cell
        value = np.zeros(len(p))
        gradient = np.zeros_like(p)
        for corner in CORNERS:
            weight = np.where(corner, fraction, 1-fraction)
            sample = field[tuple((cell + corner).T)]
            value += sample * weight.prod(axis=1)
            for axis in range(3):
                gradient[:, axis] += ((2*corner[axis]-1) * sample *
                                      weight[:, (axis+1)%3] * weight[:, (axis+2)%3])
        squared = np.sum(gradient**2, axis=1)
        move = gradient * (value / np.maximum(squared, 1e-10))[:, None]
        length = np.linalg.norm(move, axis=1)
        p -= move * (step * np.minimum(.84, 1.65 / np.maximum(length, 1e-8)))[:, None]
        if np.max(np.abs(value)) < .025 * step:
            break
    return p


def deflation_targets(vertices, tiers, origin_points, bottom, width, step, anvil_base):
    """Successively flatten each generation to the actual geometry of its parent."""
    bud = [(center, radii, blend) if center[1] >= anvil_base else
           (center, np.array(radii) * (.83, .72, .83), blend * .83)
           for center, radii, blend in tiers[0]]
    states = [bud] + [[p for tier in tiers[:depth] for p in tier] for depth in range(1, len(tiers))]
    targets = []
    p = vertices
    for shape in reversed(states):
        field, origin = surface_field(shape, step, bottom, origin_points, .20 * width)
        p = project_to_surface(p, field, origin, step)
        # Quantize the displacement relative to the mature mesh at 5 cm precision.
        targets.append(encode(np.rint((p-vertices)*20000), "<i2"))
    return targets[::-1]


def mesh_payload(points, origin_points, bottom, width, samples, tiers, anvil_base=np.inf):
    started = perf_counter()
    step = width / samples
    field, origin = surface_field(points, step, bottom, origin_points)
    vertices, normals, faces, edge_a, edge_b, degree = surface_net(field, origin, step)
    crevices = bake_crevices(field, origin, step, vertices, normals, width)
    for _ in range(2):
        neighbors = np.zeros_like(crevices)
        np.add.at(neighbors, edge_a, crevices[edge_b])
        np.add.at(neighbors, edge_b, crevices[edge_a])
        crevices = .42 * crevices + .58 * neighbors / np.maximum(degree[:, 0], 1)

    edges = np.sort(np.concatenate((faces[:, [0, 1]], faces[:, [1, 2]], faces[:, [2, 0]])), axis=1)
    _, counts = np.unique(edges, axis=0, return_counts=True)
    stats = {
        "vertices": len(vertices), "triangles": len(faces),
        "step_m": round(step * 1000, 1),
        "extent_km": np.ptp(vertices, axis=0).round(2).tolist(),
        "center_km": ((vertices.min(axis=0) + vertices.max(axis=0)) / 2).round(3).tolist(),
        "generation_ms": round((perf_counter() - started) * 1000, 1),
        "boundary_edges": int(np.count_nonzero(counts == 1)),
        "nonmanifold_edges": int(np.count_nonzero(counts > 2)),
        "degenerate_faces": int(np.count_nonzero(np.linalg.norm(
            np.cross(vertices[faces[:, 1]] - vertices[faces[:, 0]],
                     vertices[faces[:, 2]] - vertices[faces[:, 0]]), axis=1) < 1e-10)),
    }
    mesh_data = {**stats, "p": encode(vertices, "<f4"), "n": encode(normals, "<f4"),
                 "c": encode(crevices, "<f4"), "i": encode(faces, "<u4")}
    mesh_data["life"] = deflation_targets(vertices, tiers, origin_points, bottom, width, step, anvil_base)
    return mesh_data, stats


def generate(seed):
    models, measurements = {}, {}
    stages, stage_measurements = {}, {}
    rigs = {}
    for name, (geometry, links, bottom) in cloud_library(seed).items():
        small_cumulus = name.startswith("Cumulus ")
        points = [point for tier in geometry for point in tier]
        rigs[name] = [
            [[parent, *np.r_[center, radii].round(5).tolist()]
             for (center, radii, _), parent in zip(tier, parents, strict=True)]
            for tier, parents in zip(geometry, links, strict=True)
        ]
        width = max(max(p[0][a] + p[1][a] for p in points) -
                    min(p[0][a] - p[1][a] for p in points) for a in (0, 1, 2))
        models[name], measurements[name] = {}, {}
        for level, samples in LEVELS.items():
            if small_cumulus and level == "High":
                samples = 96
            resolved = ([point for point in points if min(point[1]) >= .95 * width / samples]
                        if small_cumulus else points)
            models[name][level], measurements[name][level] = mesh_payload(
                resolved, points, bottom, width, samples, geometry, 3.15 if name == "Thunderhead" else np.inf)
            if name == "Cumulus C" and level == "High":
                for depth in range(1, len(geometry)):
                    prefix = [point for tier in geometry[:depth] for point in tier]
                    stages[str(depth)], stage_measurements[str(depth)] = mesh_payload(
                        prefix, points, bottom, width, samples, geometry[:depth])
                stage_measurements[str(len(geometry))] = measurements[name][level]
    scenes = arrangements(seed)
    counts = {scene: {level: sum(measurements[item["name"]][level]["triangles"] for item in items)
                      for level in LEVELS} for scene, items in scenes.items()}
    return ({"seed": seed, "models": models, "hierarchy": stages, "rigs": rigs, "scenes": scenes},
            {"seed": seed, "models": measurements, "hierarchy": stage_measurements, "scenes": counts})


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--seed", type=int, default=18)
    parser.add_argument("--out", type=Path, default=Path(__file__).parent)
    args = parser.parse_args()
    if args.seed < 0:
        parser.error("seed must be nonnegative")
    args.out.mkdir(parents=True, exist_ok=True)
    data, stats = generate(args.seed)
    template = Path(__file__).with_name("viewer.html").read_text(encoding="utf-8")
    (args.out / "Cloud Mesh Preview.html").write_text(
        template.replace("/* CLOUD_DATA */", json.dumps(data, ensure_ascii=False, separators=(",", ":"))),
        encoding="utf-8")
    (args.out / "mesh-stats.json").write_text(json.dumps(stats, ensure_ascii=False, indent=2), encoding="utf-8")
    for scene, lods in stats["scenes"].items():
        print(f"{scene:21s} " + "  ".join(f"{lod} {count:,}" for lod, count in lods.items()))


if __name__ == "__main__":
    main()

