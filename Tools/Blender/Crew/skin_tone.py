"""Crew figures (issue #230): gives a figure the skin colour of another one, so the whole crew looks like one set.

    python Tools/Blender/Crew/skin_tone.py <donor_dir> <donor Name> <figure_dir> <Name> [<figure_dir> <Name> ...]

Both folders come from bake_sailor.py (<Name>_basecolor.png, <Name>_upload.zip with the OBJ). Skin is found in the
texture by place and colour: the hands give the figure's own skin colour; every texel of the head, arms and feet that is
close to it is skin. Those texels are moved in Lab so that their average and contrast match the donor's skin; shading,
wrinkles and the face stay. The first run keeps the bake as <Name>_basecolor_orig.png and later runs start from it.
Writes <Name>_basecolor.png, <Name>_skinmask.png (white = repainted) and puts the new texture into the zip."""
import os, sys, zipfile, shutil
import numpy as np
from PIL import Image, ImageFilter


def lab(rgb):                       # sRGB 0..1 -> CIE Lab
    c = np.where(rgb > 0.04045, ((rgb + 0.055) / 1.055) ** 2.4, rgb / 12.92)
    m = np.array([[0.4124, 0.3576, 0.1805], [0.2126, 0.7152, 0.0722], [0.0193, 0.1192, 0.9505]])
    xyz = c @ m.T / np.array([0.95047, 1.0, 1.08883])
    f = np.where(xyz > 0.008856, np.cbrt(xyz), 7.787 * xyz + 16 / 116)
    return np.stack([116 * f[..., 1] - 16, 500 * (f[..., 0] - f[..., 1]), 200 * (f[..., 1] - f[..., 2])], -1)


def rgb(l):                         # CIE Lab -> sRGB 0..1
    fy = (l[..., 0] + 16) / 116; fx = fy + l[..., 1] / 500; fz = fy - l[..., 2] / 200
    f = np.stack([fx, fy, fz], -1)
    xyz = np.where(f > 0.206893, f ** 3, (f - 16 / 116) / 7.787) * np.array([0.95047, 1.0, 1.08883])
    m = np.linalg.inv(np.array([[0.4124, 0.3576, 0.1805], [0.2126, 0.7152, 0.0722], [0.0193, 0.1192, 0.9505]]))
    c = np.clip(xyz @ m.T, 0, 1)
    return np.where(c > 0.0031308, 1.055 * c ** (1 / 2.4) - 0.055, 12.92 * c)


def where_map(folder, name, size):
    """For each texel: the point of the figure it paints (x across, y up; metres), nan outside the UV islands."""
    v, vt, tris = [], [], []
    with zipfile.ZipFile(os.path.join(folder, name + "_upload.zip")) as z:
        for line in z.read(name + ".obj").decode().splitlines():
            p = line.split()
            if not p: continue
            if p[0] == "v": v.append([float(p[1]), float(p[2])])
            elif p[0] == "vt": vt.append([float(p[1]), float(p[2])])
            elif p[0] == "f":
                c = [(int(q.split("/")[0]) - 1, int(q.split("/")[1]) - 1) for q in p[1:]]
                tris += [(c[0], c[i], c[i + 1]) for i in range(1, len(c) - 1)]
    v, vt = np.array(v), np.array(vt)
    out = np.full((size, size, 2), np.nan, np.float32)
    for a, b, c in tris:
        uv = np.array([vt[a[1]], vt[b[1]], vt[c[1]]]) * [size, -size] + [0, size]      # pixel x, pixel y (row 0 on top)
        x0, y0 = np.floor(uv.min(0)).astype(int) - 1; x1, y1 = np.ceil(uv.max(0)).astype(int) + 1
        x0, y0, x1, y1 = max(x0, 0), max(y0, 0), min(x1, size), min(y1, size)
        if x1 <= x0 or y1 <= y0: continue
        gx, gy = np.meshgrid(np.arange(x0, x1) + 0.5, np.arange(y0, y1) + 0.5)
        d = (uv[1, 1] - uv[2, 1]) * (uv[0, 0] - uv[2, 0]) + (uv[2, 0] - uv[1, 0]) * (uv[0, 1] - uv[2, 1])
        if abs(d) < 1e-12: continue
        w0 = ((uv[1, 1] - uv[2, 1]) * (gx - uv[2, 0]) + (uv[2, 0] - uv[1, 0]) * (gy - uv[2, 1])) / d
        w1 = ((uv[2, 1] - uv[0, 1]) * (gx - uv[2, 0]) + (uv[0, 0] - uv[2, 0]) * (gy - uv[2, 1])) / d
        w2 = 1 - w0 - w1
        m = (w0 >= -0.02) & (w1 >= -0.02) & (w2 >= -0.02)                             # a little over the edge: no seams
        p = w0[..., None] * v[a[0]] + w1[..., None] * v[b[0]] + w2[..., None] * v[c[0]]
        out[y0:y1, x0:x1][m] = p[m]
    # the margin around each UV island is sampled too (filtering, mip levels): it has to be repainted with its island,
    # or the old colour shows as dark lines along the seams
    for _ in range(12):
        hole = np.isnan(out[..., 0])
        if not hole.any(): break
        acc = np.zeros_like(out); cnt = np.zeros(out.shape[:2], np.float32)
        for dy, dx in ((0, 1), (0, -1), (1, 0), (-1, 0)):
            sh = np.roll(out, (dy, dx), (0, 1)); ok = ~np.isnan(sh[..., 0])
            acc[ok] += sh[ok]; cnt += ok
        fill = hole & (cnt > 0)
        out[fill] = acc[fill] / cnt[fill][:, None]
    return out


def skin(folder, name):
    """Texture (Lab), soft mask of the skin, and the skin's average and spread in Lab."""
    orig = os.path.join(folder, name + "_basecolor_orig.png")
    if not os.path.exists(orig): shutil.copy(os.path.join(folder, name + "_basecolor.png"), orig)
    im = Image.open(orig).convert("RGB"); size = im.width
    L = lab(np.asarray(im, np.float32) / 255)
    pos = where_map(folder, name, size)
    x, y = np.abs(pos[..., 0]), pos[..., 1]
    span, top = np.nanmax(x), np.nanmax(y)
    hands = x > 0.90 * span
    ref = np.median(L[hands], 0)                                   # the figure's own skin colour
    place = (y > 0.80 * top) | (x > 0.26) | (y < 0.11)             # head and neck, arms, feet
    d = L - ref
    near = (np.abs(d[..., 1]) < 9) & (np.abs(d[..., 2]) < 11) & (d[..., 0] > -32) & (d[..., 0] < 26) & (L[..., 1] > 3)
    m = place & near
    mean, std = L[m].mean(0), L[m].std(0)
    soft = np.asarray(Image.fromarray((m * 255).astype(np.uint8)).filter(ImageFilter.GaussianBlur(1.5)), np.float32) / 255
    return im, L, soft, mean, std, ref


d_dir, d_name = sys.argv[1], sys.argv[2]
_, _, _, t_mean, t_std, t_ref = skin(d_dir, d_name)
print(f"[skin] donor {d_name}: Lab {np.round(t_mean, 1)}, spread {np.round(t_std, 1)}")
for folder, name in zip(sys.argv[3::2], sys.argv[4::2]):
    im, L, soft, mean, std, ref = skin(folder, name)
    k = float(np.clip(t_std[0] / max(std[0], 1e-3), 0.7, 1.4))     # light skin shows more contrast than dark
    new = L.copy()
    new[..., 0] = t_mean[0] + (L[..., 0] - mean[0]) * k
    new[..., 1:] = L[..., 1:] + (t_mean[1:] - mean[1:])
    out = L + (new - L) * soft[..., None]
    res = Image.fromarray((np.clip(rgb(out), 0, 1) * 255 + 0.5).astype(np.uint8))
    tex = os.path.join(folder, name + "_basecolor.png"); res.save(tex)
    Image.fromarray((soft * 255).astype(np.uint8)).save(os.path.join(folder, name + "_skinmask.png"))
    zp = os.path.join(folder, name + "_upload.zip"); tmp = zp + ".tmp"
    with zipfile.ZipFile(zp) as zin, zipfile.ZipFile(tmp, "w", zipfile.ZIP_DEFLATED) as zout:
        for it in zin.infolist():
            if it.filename == name + "_basecolor.png": zout.write(tex, it.filename)
            else: zout.writestr(it, zin.read(it.filename))
    os.replace(tmp, zp)
    print(f"[skin] {name}: skin {soft.mean() * 100:.1f}% of the texture, Lab {np.round(mean, 1)} -> {np.round(t_mean, 1)}, contrast x{k:.2f}")
