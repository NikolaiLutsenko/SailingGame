"""Bake a matched ellipsoid / smooth-surface comparison from a captured club hierarchy."""
import json
from pathlib import Path

import numpy as np

from cloud_mesh import encode, surface_field, surface_net


ROOT = Path(__file__).parent
SUNS = np.array([[-.82, .49, -.30], [.22, .16, .96]])
SUNS /= np.linalg.norm(SUNS, axis=1, keepdims=True)
BLOCKERS = 8


def smooth01(x):
    x = np.clip(x, 0, 1)
    return x * x * (3 - 2 * x)


def blocker_table(centers, radii):
    """Keep likely blockers in front of each receiver, ranked by angular coverage."""
    count = len(centers)
    table = np.full((count, 6, 4), -1, dtype=np.float32)
    table[:, 0, :3] = centers
    table[:, 0, 3] = radii.max(axis=1)
    table[:, 1, :3] = radii
    bounds = table[:, 0, 3]
    for light, sun in enumerate(SUNS):
        for owner, position in enumerate(centers):
            delta = centers - position
            t = delta @ sun
            side = np.linalg.norm(delta - t[:, None] * sun, axis=1)
            reach = (bounds + bounds[owner]) * 1.38
            valid = (t > -reach * .48) & (t < reach * 5) & (side < reach)
            valid[owner] = False
            aimed = (1 - side / reach) * bounds / np.maximum(.08, side + np.maximum(t, 0))
            ids = np.flatnonzero(valid)
            ranked = ids[np.argsort(-aimed[ids], kind="stable")[:BLOCKERS]]
            table[owner, 2+light*2:4+light*2].ravel()[:len(ranked)] = ranked
    return table


def soft_shadows(vertices, normals, centers, radii, table):
    """Match the ellipsoid shader's soft blocker estimate at the mesh vertices."""
    distance = []
    for center, radius in zip(centers, radii):
        distance.append(np.abs(np.linalg.norm((vertices-center)/radius, axis=1)-1)*radius.min())
    owner = np.argmin(distance, axis=0)
    shadow = np.zeros((len(vertices), len(SUNS)))
    for receiver in np.unique(owner):
        positions = np.flatnonzero(owner == receiver)
        for light, sun in enumerate(SUNS):
            samples = vertices[positions] + (normals[positions]*.008 + sun*.003)
            shade = np.zeros(len(samples))
            for index in table[receiver, 2+light*2:4+light*2].astype(int).ravel():
                if index < 0:
                    continue
                r = radii[index]
                o, d = (samples-centers[index])/r, sun/r
                t = -(o @ d) / (d @ d)
                nearest = np.linalg.norm(o + np.maximum(t, 0)[:, None]*d, axis=1)
                occlusion = (1-smooth01((nearest-.48)/.91)) * smooth01((t-.006)/.065)
                shade = np.maximum(shade, occlusion)
            shadow[positions, light] = shade
    return shadow


def bake(frame):
    lobes = np.asarray(frame["lobes"])
    centers, radii = lobes[:, :3], lobes[:, 3:]
    minimum, maximum = (centers-radii).min(axis=0), (centers+radii).max(axis=0)
    step = np.max(maximum-minimum)/94
    primitives = [(p, r, r.min()*.36) for p, r in zip(centers, radii)]
    field, origin = surface_field(primitives, step, None, primitives)
    positions, normals, faces, *_ = surface_net(field, origin, step)
    table = blocker_table(centers, radii)
    shadows = soft_shadows(positions, normals, centers, radii, table)
    edges = np.sort(np.concatenate((faces[:, :2], faces[:, 1:], faces[:, [0, 2]])), axis=1)
    _, counts = np.unique(edges, axis=0, return_counts=True)
    assert not np.any(counts == 1), "Unexpected open cloud boundary"
    assert np.isfinite(shadows).all() and np.any(shadows > .20)
    return {
        "time": frame["time"], "lobes": len(lobes), "triangles": len(faces),
        "nonmanifold": int(np.count_nonzero(counts > 2)),
        "min": minimum.tolist(), "max": maximum.tolist(),
        "p": encode(positions, "<f4"), "n": encode(normals, "<f4"),
        "i": encode(faces, "<u4"), "shadow": encode(shadows, "<f4"),
        "blockers": encode(table, "<f4"),
    }


def main():
    source = json.loads((ROOT/"reference-lobes.json").read_text(encoding="utf-8"))
    frames = [bake(frame) for frame in source["frames"]]
    assert [frame["time"] for frame in frames] == [.34, .53, .70]
    data = {"seed": source["seed"], "sun": SUNS.tolist(), "frames": frames}
    template = (ROOT/"cloud_reference_viewer.html").read_text(encoding="utf-8")
    (ROOT/"Cumulus Comparison.html").write_text(
        template.replace("/* CLOUD_REFERENCE */", json.dumps(data, separators=(",", ":"))),
        encoding="utf-8")
    print([(frame["time"], frame["lobes"], frame["triangles"], frame["nonmanifold"]) for frame in frames])


if __name__ == "__main__":
    main()

