"""Coats of arms for the nations' flags with a local ComfyUI (Flux dev + 4x-UltraSharp), on a transparent background.

    python Tools/Textures/generate_arms.py Tools/Textures/arms.json [--only Solvera,Albria] [--variants v1,v2]
                                           [--seed-add 0] [--host 127.0.0.1:8188]

Flux draws each design at <gen> x <gen> on plain white, UltraSharp takes it 4x up, the white that touches the image
border is keyed out (soft edge, colour freed from the white fringe) and the arms are trimmed to their bounds and centred
on a transparent square of <size> px: <out_dir>/<Nation>/Arms_<variant>.png (+ _raw.png, Flux's own image).
The same PNG goes on any cloth (ensign, pennant, sail): the game or compose_flags.py places it.
"""
import io, json, os, time, urllib.request, urllib.parse, argparse
import numpy as np
from PIL import Image, ImageDraw, ImageFilter

ROOT = os.path.dirname(os.path.dirname(os.path.dirname(os.path.abspath(__file__))))
ap = argparse.ArgumentParser()
ap.add_argument("spec")
ap.add_argument("--only", default="")
ap.add_argument("--variants", default="")
ap.add_argument("--seed-add", type=int, default=0)
ap.add_argument("--rekey", action="store_true", help="only key and fit the saved _raw.png again")
ap.add_argument("--host", default="127.0.0.1:8188")
a = ap.parse_args()
H = "http://" + a.host
S = json.load(open(a.spec, encoding="utf-8"))
OUT = os.path.join(ROOT, S["out_dir"])
GEN, SIZE = S.get("gen", 1280), S.get("size", 2048)


def post(path, data):
    req = urllib.request.Request(H + path, data=data, headers={"Content-Type": "application/json"})
    return json.loads(urllib.request.urlopen(req, timeout=120).read())


def run(graph, out_node):
    pid = post("/prompt", json.dumps({"prompt": graph}).encode())["prompt_id"]
    for _ in range(4800):
        h = json.loads(urllib.request.urlopen(f"{H}/history/{pid}", timeout=30).read())
        if pid in h:
            st = h[pid].get("status", {})
            if st.get("status_str") == "error": raise RuntimeError(json.dumps(st)[:800])
            outs = h[pid].get("outputs", {}).get(out_node, {}).get("images")
            if outs:
                o = outs[0]
                url = f"{H}/view?filename={urllib.parse.quote(o['filename'])}&subfolder={urllib.parse.quote(o['subfolder'])}&type={o['type']}"
                return Image.open(io.BytesIO(urllib.request.urlopen(url, timeout=120).read())).convert("RGB")
        time.sleep(0.5)
    raise TimeoutError(pid)


def flux_up(prompt, seed):
    g = {"1": {"class_type": "CheckpointLoaderSimple", "inputs": {"ckpt_name": "flux1-dev-fp8.safetensors"}},
         "2": {"class_type": "CLIPTextEncode", "inputs": {"clip": ["1", 1], "text": prompt}},
         "3": {"class_type": "FluxGuidance", "inputs": {"conditioning": ["2", 0], "guidance": 3.5}},
         "4": {"class_type": "CLIPTextEncode", "inputs": {"clip": ["1", 1], "text": ""}},
         "5": {"class_type": "EmptySD3LatentImage", "inputs": {"width": GEN, "height": GEN, "batch_size": 1}},
         "6": {"class_type": "KSampler", "inputs": {"model": ["1", 0], "positive": ["3", 0], "negative": ["4", 0],
               "latent_image": ["5", 0], "seed": seed, "steps": 30, "cfg": 1.0, "sampler_name": "euler",
               "scheduler": "simple", "denoise": 1.0}},
         "7": {"class_type": "VAEDecode", "inputs": {"samples": ["6", 0], "vae": ["1", 2]}},
         "8": {"class_type": "UpscaleModelLoader", "inputs": {"model_name": "4x-UltraSharp.pth"}},
         "9": {"class_type": "ImageUpscaleWithModel", "inputs": {"upscale_model": ["8", 0], "image": ["7", 0]}},
         "10": {"class_type": "ImageScale", "inputs": {"image": ["9", 0], "upscale_method": "lanczos",
                "width": SIZE * 2, "height": SIZE * 2, "crop": "disabled"}},
         "11": {"class_type": "SaveImage", "inputs": {"images": ["10", 0], "filename_prefix": "arms"}},
         "12": {"class_type": "SaveImage", "inputs": {"images": ["7", 0], "filename_prefix": "arms_raw"}}}
    return run(g, "11")


def key_white(img, pockets=True):
    """Alpha from the white that touches the border; enclosed white stays (it may be silver)."""
    rgb = np.asarray(img).astype(np.float32)
    h, w = rgb.shape[:2]
    border = np.concatenate([rgb[0], rgb[-1], rgb[:, 0], rgb[:, -1]])
    bg = np.median(border, axis=0)
    diff = np.abs(rgb - bg).max(axis=2)
    near = (diff < 34).astype(np.uint8) * 255
    m = Image.fromarray(near, "L").copy()
    for x, y in [(0, 0), (w - 1, 0), (0, h - 1), (w - 1, h - 1), (w // 2, 0), (w // 2, h - 1), (0, h // 2), (w - 1, h // 2)]:
        if m.getpixel((x, y)) == 255: ImageDraw.floodfill(m, (x, y), 128)
    reached = np.asarray(m) == 128
    # enclosed pockets of the same flat white (between supporters and shield): large, very flat -> background too;
    # silver fields are shaded, their mean distance from the white is higher
    q = 4
    small = Image.fromarray(np.where(reached, 0, (diff < 16) * 255).astype(np.uint8), "L").resize((w // q, h // q), Image.BOX)
    sm = (np.asarray(small) > 250).astype(np.uint8) * 255
    dsm = np.asarray(Image.fromarray(diff.astype(np.uint8), "L").resize((w // q, h // q), Image.BOX)).astype(np.float32)
    lab = Image.fromarray(sm, "L").copy()
    pocket = np.zeros(sm.shape, bool)
    while True:
        arr = np.asarray(lab)
        ys, xs = np.nonzero(arr == 255)
        if len(ys) == 0: break
        ImageDraw.floodfill(lab, (int(xs[0]), int(ys[0])), 100)
        reg = np.asarray(lab) == 100
        if reg.sum() > sm.size * 0.0004 and dsm[reg].mean() < 6: pocket |= reg
        lab.paste(50, mask=Image.fromarray((reg * 255).astype(np.uint8), "L"))
    if pockets and pocket.any():
        big = np.asarray(Image.fromarray((pocket * 255).astype(np.uint8), "L").resize((w, h), Image.NEAREST)) > 0
        reached |= big & (diff < 34)
    # soft edge: inside the reached area alpha grows with distance from the background colour
    alpha = np.where(reached, np.clip((diff - 8) / 26, 0, 1), 1.0)
    a8 = Image.fromarray((alpha * 255).astype(np.uint8), "L").filter(ImageFilter.MinFilter(5)).filter(ImageFilter.GaussianBlur(0.8))
    alpha = np.asarray(a8).astype(np.float32) / 255
    alpha *= despeckle(alpha)
    a = np.maximum(alpha, 1e-3)[..., None]
    col = np.clip((rgb - bg * (1 - a)) / a, 0, 255)               # free the colour from the white fringe
    out = np.dstack([col, alpha * 255]).astype(np.uint8)
    return Image.fromarray(out, "RGBA")


def despeckle(alpha, q=8):
    """1 on the arms' body, 0 on specks and haze: parts smaller than 0.03% of the image and faint alpha far from them."""
    h, w = alpha.shape
    solid = Image.fromarray(((alpha > 0.6) * 255).astype(np.uint8), "L").resize((w // q, h // q), Image.BOX)
    lab = Image.fromarray(((np.asarray(solid) > 100) * 255).astype(np.uint8), "L").copy()
    keep = np.zeros((h // q, w // q), bool)
    while True:
        ys, xs = np.nonzero(np.asarray(lab) == 255)
        if len(ys) == 0: break
        ImageDraw.floodfill(lab, (int(xs[0]), int(ys[0])), 100)
        reg = np.asarray(lab) == 100
        if reg.sum() > keep.size * 0.0003: keep |= reg
        lab.paste(50, mask=Image.fromarray((reg * 255).astype(np.uint8), "L"))
    k = Image.fromarray((keep * 255).astype(np.uint8), "L").filter(ImageFilter.MaxFilter(3)).resize((w, h), Image.BILINEAR)
    return np.asarray(k.filter(ImageFilter.GaussianBlur(2))).astype(np.float32) / 255


def fit(rgba):
    bb = rgba.getchannel("A").point(lambda v: 255 if v > 12 else 0).getbbox()
    rgba = rgba.crop(bb)
    s = SIZE * 0.96 / max(rgba.size)
    rgba = rgba.resize((max(1, round(rgba.width * s)), max(1, round(rgba.height * s))), Image.LANCZOS)
    sq = Image.new("RGBA", (SIZE, SIZE), (0, 0, 0, 0))
    sq.alpha_composite(rgba, ((SIZE - rgba.width) // 2, (SIZE - rgba.height) // 2))
    return sq


only = [n for n in a.only.split(",") if n]
vars_ = [v for v in a.variants.split(",") if v]
for name, n in S["nations"].items():
    if only and name not in only: continue
    d = os.path.join(OUT, name); os.makedirs(d, exist_ok=True)
    for i, (vk, text) in enumerate(n["arms"].items()):
        if vars_ and vk not in vars_: continue
        seed = n.get("seed", 1) + i + a.seed_add
        t = time.time()
        raw = os.path.join(d, f"Arms_{vk}_raw.png")
        if a.rekey: big = Image.open(raw).convert("RGB")
        else: big = flux_up(S["prefix"] + text + S["suffix"], seed); big.save(raw)
        fit(key_white(big, vk not in n.get("no_pockets", []))).save(os.path.join(d, f"Arms_{vk}.png"))
        print(f"{name} {vk} seed {seed}: {time.time() - t:.0f} s", flush=True)
