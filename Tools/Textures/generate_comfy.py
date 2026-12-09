"""Generate a ship's own tileable texture set with a local ComfyUI (Flux dev), upscaled 4x, with normal maps.

    python Tools/Textures/generate_comfy.py Tools/Textures/trinidad_textures.json [--only Name,Name] [--host 127.0.0.1:8188]

For each entry: Flux (1024 px, prompt + the set's suffix) -> made tileable (blended with itself shifted by half, a window
that is 1 in the middle and 0 at the edges: the edges come from the middle of the image, so they meet) -> 4x-UltraSharp
-> 4096 px <Name>_baseColor.png; <Name>_normal.png from the brightness used as height (fine detail only: large-scale
shading taken out first). MECHANICS.md -> M14.

Entry options for the world (islands, PLAN_MapGen step 5):
  "seam": "both"  - a ground texture: the seam is repainted across both axes (no grain direction to hide it along)
  "cutout": true  - leaves and the like: one object on a white background -> <Name>_baseColor.png with alpha (the
                    background keyed out, edge colour spread outward so mipmaps don't fringe white); not tiled
  "size": N       - output side for this entry (default --size)
"""
import io, json, os, sys, time, urllib.request, urllib.parse, argparse
import numpy as np
from PIL import Image, ImageFilter

ROOT = os.path.dirname(os.path.dirname(os.path.dirname(os.path.abspath(__file__))))
ap = argparse.ArgumentParser()
ap.add_argument("spec")
ap.add_argument("--only", default="")
ap.add_argument("--host", default="127.0.0.1:8188")
ap.add_argument("--size", type=int, default=4096)   # UltraSharp gives 4096 from Flux's 1024: kept whole
a = ap.parse_args()
H = "http://" + a.host
S = json.load(open(a.spec, encoding="utf-8"))
OUT = os.path.join(ROOT, S["out_dir"]); os.makedirs(OUT, exist_ok=True)


def post(path, data, ctype):
    req = urllib.request.Request(H + path, data=data, headers={"Content-Type": ctype})
    return json.loads(urllib.request.urlopen(req, timeout=120).read())


def run(graph, out_node):
    pid = post("/prompt", json.dumps({"prompt": graph}).encode(), "application/json")["prompt_id"]
    for _ in range(2400):
        h = json.loads(urllib.request.urlopen(f"{H}/history/{pid}", timeout=30).read())
        if pid in h:
            st = h[pid].get("status", {})
            if st.get("status_str") == "error": raise RuntimeError(json.dumps(st)[:800])
            outs = h[pid].get("outputs", {}).get(out_node, {}).get("images")
            if outs:
                o = outs[0]
                url = f"{H}/view?filename={urllib.parse.quote(o['filename'])}&subfolder={urllib.parse.quote(o['subfolder'])}&type={o['type']}"
                return Image.open(io.BytesIO(urllib.request.urlopen(url, timeout=60).read())).convert("RGB")
        time.sleep(0.5)
    raise TimeoutError(pid)


def upload(img, name):
    import uuid
    b = io.BytesIO(); img.save(b, "PNG"); bd = uuid.uuid4().hex
    body = (f"--{bd}\r\nContent-Disposition: form-data; name=\"image\"; filename=\"{name}\"\r\nContent-Type: image/png\r\n\r\n").encode() \
        + b.getvalue() + f"\r\n--{bd}\r\nContent-Disposition: form-data; name=\"overwrite\"\r\n\r\ntrue\r\n--{bd}--\r\n".encode()
    return post("/upload/image", body, f"multipart/form-data; boundary={bd}")["name"]


def flux(prompt, seed):
    g = {"1": {"class_type": "CheckpointLoaderSimple", "inputs": {"ckpt_name": "flux1-dev-fp8.safetensors"}},
         "2": {"class_type": "CLIPTextEncode", "inputs": {"clip": ["1", 1], "text": prompt}},
         "3": {"class_type": "FluxGuidance", "inputs": {"conditioning": ["2", 0], "guidance": 3.0}},
         "4": {"class_type": "CLIPTextEncode", "inputs": {"clip": ["1", 1], "text": ""}},
         "5": {"class_type": "EmptySD3LatentImage", "inputs": {"width": 1024, "height": 1024, "batch_size": 1}},
         "6": {"class_type": "KSampler", "inputs": {"model": ["1", 0], "positive": ["3", 0], "negative": ["4", 0],
               "latent_image": ["5", 0], "seed": seed, "steps": 28, "cfg": 1.0, "sampler_name": "euler",
               "scheduler": "simple", "denoise": 1.0}},
         "7": {"class_type": "VAEDecode", "inputs": {"samples": ["6", 0], "vae": ["1", 2]}},
         "8": {"class_type": "SaveImage", "inputs": {"images": ["7", 0], "filename_prefix": "ship_tex"}}}
    return run(g, "8")


def upscale(img, name):
    up = upload(img, name)
    g = {"1": {"class_type": "LoadImage", "inputs": {"image": up}},
         "2": {"class_type": "UpscaleModelLoader", "inputs": {"model_name": "4x-UltraSharp.pth"}},
         "3": {"class_type": "ImageUpscaleWithModel", "inputs": {"upscale_model": ["2", 0], "image": ["1", 0]}},
         "4": {"class_type": "SaveImage", "inputs": {"images": ["3", 0], "filename_prefix": "ship_upscale"}}}
    return run(g, "4")


def delight_wrap(img, r=70):
    """delight() for a tileable image: the blur wraps around, so the result still tiles (takes out the inpainted band's
    slightly different brightness)."""
    A = np.asarray(img).astype(np.float32); p = r * 3
    W = Image.fromarray(np.pad(np.asarray(img), ((p, p), (p, p), (0, 0)), mode="wrap"))
    B = np.asarray(W.filter(ImageFilter.GaussianBlur(r))).astype(np.float32)[p:-p, p:-p]
    out = A / np.maximum(B, 1.0) * A.reshape(-1, 3).mean(0)
    return Image.fromarray(np.clip(out, 0, 255).astype(np.uint8))


def delight(img):
    """Take out the large-scale light (vignette, uneven exposure): divide by a heavy blur, keep the mean colour."""
    A = np.asarray(img).astype(np.float32)
    B = np.asarray(img.filter(ImageFilter.GaussianBlur(160))).astype(np.float32)
    out = A / np.maximum(B, 1.0) * A.reshape(-1, 3).mean(0)
    return Image.fromarray(np.clip(out, 0, 255).astype(np.uint8))


def tileable(img, prompt, seed):
    """Shift by half (the old edges meet in a cross in the middle), then let Flux repaint a feathered band along that
    cross (inpainting, differential diffusion): the edges now come from the continuous middle and the cross is new paint."""
    # Along the grain (image Y: planks run vertically) a plain cross-fade with the image shifted by half is invisible;
    # only across the planks (image X) does the seam need repainting (repainting along would add a row of joints)
    A0 = np.asarray(img).astype(np.float32); n = A0.shape[0]
    t = np.sin(np.pi * (np.arange(n) + 0.5) / n)[:, None, None]
    A0 = A0 * t + np.roll(A0, n // 2, axis=0) * (1 - t)
    A = np.roll(np.clip(A0, 0, 255).astype(np.uint8), n // 2, axis=1)
    c = np.abs(np.arange(n) - n / 2)
    band = np.clip(1 - (c - 40) / 90, 0, 1)                    # 1 within 40 px of the seam, 0 beyond 130 px
    M = np.tile(band[None, :], (n, 1))
    up = upload(Image.fromarray(A), "tile_src.png")
    mk = upload(Image.fromarray((M * 255).astype(np.uint8)).convert("RGB"), "tile_mask.png")
    g = {"1": {"class_type": "CheckpointLoaderSimple", "inputs": {"ckpt_name": "flux1-dev-fp8.safetensors"}},
         "2": {"class_type": "CLIPTextEncode", "inputs": {"clip": ["1", 1], "text": prompt}},
         "3": {"class_type": "FluxGuidance", "inputs": {"conditioning": ["2", 0], "guidance": 3.0}},
         "4": {"class_type": "CLIPTextEncode", "inputs": {"clip": ["1", 1], "text": ""}},
         "10": {"class_type": "LoadImage", "inputs": {"image": up}},
         "11": {"class_type": "LoadImageMask", "inputs": {"image": mk, "channel": "red"}},
         "12": {"class_type": "InpaintModelConditioning", "inputs": {"positive": ["3", 0], "negative": ["4", 0], "vae": ["1", 2],
                "pixels": ["10", 0], "mask": ["11", 0], "noise_mask": True}},
         "13": {"class_type": "DifferentialDiffusion", "inputs": {"model": ["1", 0]}},
         "6": {"class_type": "KSampler", "inputs": {"model": ["13", 0], "positive": ["12", 0], "negative": ["12", 1],
               "latent_image": ["12", 2], "seed": seed, "steps": 28, "cfg": 1.0, "sampler_name": "euler",
               "scheduler": "simple", "denoise": 0.92}},
         "7": {"class_type": "VAEDecode", "inputs": {"samples": ["6", 0], "vae": ["1", 2]}},
         "8": {"class_type": "SaveImage", "inputs": {"images": ["7", 0], "filename_prefix": "ship_tile"}}}
    out = np.asarray(run(g, "8")).astype(np.float32)
    # keep the untouched area exactly as it was (the VAE round trip softens it a little)
    m = M[..., None]
    return Image.fromarray(np.clip(out * m + A.astype(np.float32) * (1 - m), 0, 255).astype(np.uint8))


def tileable_both(img, prompt, seed):
    """A ground texture: shift by half on both axes (the old edges now meet in a cross through the middle), then let
    Flux repaint a feathered band along that cross. The rest stays exactly as it was."""
    A = np.roll(np.roll(np.asarray(img), img.size[1] // 2, axis=0), img.size[0] // 2, axis=1)
    n = A.shape[0]
    c = np.abs(np.arange(n) - n / 2)
    band = np.clip(1 - (c - 40) / 90, 0, 1)
    M = np.maximum(band[None, :], band[:, None])
    up = upload(Image.fromarray(A), "tile_src.png")
    mk = upload(Image.fromarray((M * 255).astype(np.uint8)).convert("RGB"), "tile_mask.png")
    g = {"1": {"class_type": "CheckpointLoaderSimple", "inputs": {"ckpt_name": "flux1-dev-fp8.safetensors"}},
         "2": {"class_type": "CLIPTextEncode", "inputs": {"clip": ["1", 1], "text": prompt}},
         "3": {"class_type": "FluxGuidance", "inputs": {"conditioning": ["2", 0], "guidance": 3.0}},
         "4": {"class_type": "CLIPTextEncode", "inputs": {"clip": ["1", 1], "text": ""}},
         "10": {"class_type": "LoadImage", "inputs": {"image": up}},
         "11": {"class_type": "LoadImageMask", "inputs": {"image": mk, "channel": "red"}},
         "12": {"class_type": "InpaintModelConditioning", "inputs": {"positive": ["3", 0], "negative": ["4", 0], "vae": ["1", 2],
                "pixels": ["10", 0], "mask": ["11", 0], "noise_mask": True}},
         "13": {"class_type": "DifferentialDiffusion", "inputs": {"model": ["1", 0]}},
         "6": {"class_type": "KSampler", "inputs": {"model": ["13", 0], "positive": ["12", 0], "negative": ["12", 1],
               "latent_image": ["12", 2], "seed": seed, "steps": 28, "cfg": 1.0, "sampler_name": "euler",
               "scheduler": "simple", "denoise": 0.92}},
         "7": {"class_type": "VAEDecode", "inputs": {"samples": ["6", 0], "vae": ["1", 2]}},
         "8": {"class_type": "SaveImage", "inputs": {"images": ["7", 0], "filename_prefix": "world_tile"}}}
    out = np.asarray(run(g, "8")).astype(np.float32)
    m = M[..., None]
    return Image.fromarray(np.clip(out * m + A.astype(np.float32) * (1 - m), 0, 255).astype(np.uint8))


def box_blur(x, r):
    """Box blur of a float image, radius r, three passes (≈ gaussian); clamps at the edges."""
    for _ in range(3):
        for ax in (0, 1):
            p = np.pad(x, [(r + 1, r) if k == ax else (0, 0) for k in range(2)], mode="edge")
            c = np.cumsum(p, axis=ax)
            x = (np.take(c, range(2 * r + 1, c.shape[ax]), axis=ax) - np.take(c, range(0, c.shape[ax] - 2 * r - 1), axis=ax)) / (2 * r + 1)
    return x


def cutout(img):
    """One object on a white background -> RGBA: alpha from how far a pixel is from the white (small holes closed,
    edge softened), and the colour of the object spread over the transparent part (no white fringe in the mips)."""
    A = np.asarray(img).astype(np.float32)
    # coverage: colour (saturation) or darkness; a grey drop shadow on the white is neither, so it drops out
    sat = (A.max(axis=2) - A.min(axis=2)) * 1.6
    lum = A.mean(axis=2)
    d = np.maximum(sat, (205.0 - lum) * 1.2)
    a = np.clip((d - 26.0) / 40.0, 0, 1)
    am = Image.fromarray((a * 255).astype(np.uint8))
    am = am.filter(ImageFilter.MaxFilter(3)).filter(ImageFilter.MinFilter(3))   # close pin holes (highlights)
    am = am.filter(ImageFilter.MinFilter(3)).filter(ImageFilter.GaussianBlur(0.8))   # eat the light rim a pixel
    a = np.asarray(am).astype(np.float32) / 255.0
    # spread the colour outward: premultiplied colour / alpha over growing blurs fills the transparent part
    # un-mix the white out of the edge pixels: C = a·F + (1 − a)·255 → F (the light rim round every leaf)
    a0 = np.clip((d - 18.0) / 40.0, 0, 1)
    A = np.where(a0[..., None] > 0.05, np.clip((A - (1 - a0[..., None]) * 255.0) / np.maximum(a0[..., None], 0.05), 0, 255), A)
    rgb = A.copy(); filled = a > 0.5
    for r in (2, 6, 16, 40, 100, 250):
        w = box_blur(a, r)
        c = np.dstack([box_blur(A[..., i] * a, r) for i in range(3)]) / np.maximum(w[..., None], 1e-4)
        take = (~filled) & (w > 1e-3)
        rgb[take] = c[take]; filled |= take
    rgb = A * a[..., None] + rgb * (1 - a[..., None])
    return Image.fromarray(np.dstack([np.clip(rgb, 0, 255), a * 255]).astype(np.uint8), "RGBA")


def normal_from(img, strength):
    L = np.asarray(img.convert("L")).astype(np.float32) / 255.0
    sc = img.size[0] / 2048                                     # (the same relief at 4096 px: blur and slope scale)
    blur = np.asarray(img.convert("L").filter(ImageFilter.GaussianBlur(24 * sc))).astype(np.float32) / 255.0
    h = L - blur                                                # fine relief only
    dx = (np.roll(h, -1, 1) - np.roll(h, 1, 1)) * strength * 4 * sc
    dy = (np.roll(h, -1, 0) - np.roll(h, 1, 0)) * strength * 4 * sc
    n = np.dstack([-dx, dy, np.ones_like(h)])
    n /= np.linalg.norm(n, axis=2, keepdims=True)
    return Image.fromarray(np.clip((n + 1) * 127.5, 0, 255).astype(np.uint8))


only = [s for s in a.only.split(",") if s]
for k, (name, e) in enumerate(S["textures"].items()):
    if only and name not in only: continue
    t0 = time.time()
    sfx = e.get("suffix", S["suffix"]); seed = S["seed"] + k * 101 + e.get("seed", 0)
    size = e.get("size", a.size)
    base = flux(e["prompt"] + ", " + sfx, seed)
    if e.get("cutout"):
        big = upscale(base, name + ".png").resize((size, size), Image.LANCZOS)
        rgba = cutout(big)
        rgba.save(os.path.join(OUT, name + "_baseColor.png"), optimize=True)
        normal_from(rgba.convert("RGB"), e.get("normal", 1.0)).save(os.path.join(OUT, name + "_normal.png"), optimize=True)
        print(f"{name}: {time.time() - t0:.1f}s (cutout)")
        continue
    if e.get("seam") == "both": tile = delight_wrap(tileable_both(delight(base), e["prompt"] + ", " + sfx, seed + 7))
    else: tile = delight_wrap(tileable(delight(base), e["prompt"] + ", " + sfx, seed + 7))
    if e.get("rotate"): tile = tile.rotate(e["rotate"], expand=True)        # (a quarter turn keeps it tileable)
    if e.get("tint"):                                                         # colour correction, multiplied
        tile = Image.fromarray(np.clip(np.asarray(tile).astype(np.float32) * np.array(e["tint"]), 0, 255).astype(np.uint8))
    big = upscale(tile, name + ".png").resize((size, size), Image.LANCZOS)
    big.save(os.path.join(OUT, name + "_baseColor.png"), optimize=True)
    normal_from(big, e.get("normal", 1.5)).save(os.path.join(OUT, name + "_normal.png"), optimize=True)
    print(f"{name}: {time.time() - t0:.1f}s")
