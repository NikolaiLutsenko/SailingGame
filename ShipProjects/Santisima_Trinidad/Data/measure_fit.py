"""Robust smooth fit of traced lines (keel px, z) -> sampled points."""
import numpy as np
def robust_fit(x, z, deg=4, tol=0.08, rounds=6, up_only=False):
    x = np.asarray(x, float); z = np.asarray(z, float)
    keep = np.ones(len(x), bool)
    xm, xs = x.mean(), x.std() or 1.0
    for _ in range(rounds):
        c = np.polyfit((x[keep] - xm) / xs, z[keep], deg)
        r = z - np.polyval(c, (x - xm) / xs)
        thr = max(tol, 2.5 * np.median(abs(r[keep])))
        new = (r < thr) & (r > -thr if not up_only else r > -10 * thr)
        if (new == keep).all(): break
        keep = new
    f = lambda q: np.polyval(c, (np.asarray(q, float) - xm) / xs)
    return f, keep, float(np.sqrt(np.mean(r[keep] ** 2)))
def sample(f, x0, x1, n=14):
    xs = np.linspace(x0, x1, n)
    return [[round(float(a)), round(float(f(a)), 2)] for a in xs]
