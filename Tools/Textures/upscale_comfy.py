"""Upscale the ships' source textures 4x with a local ComfyUI (model 4x-UltraSharp), keeping them tileable.

    python Tools/Textures/upscale_comfy.py [--size 4096] [--host 127.0.0.1:8188] [folders...]

For every *_baseColor.png / *_normal.png smaller than --size:
- the original is copied once to Tools/Textures/Originals/<folder>/ (re-runs always start from the original);
- the image is wrapped around by 64 px on every side (so the upscaler sees the other edge: the result still tiles),
  sent through ComfyUI (LoadImage -> UpscaleModelLoader -> ImageUpscaleWithModel -> SaveImage), the wrap cropped off,
  resized to --size; a 512 px original needs two passes (512 -> 2048 -> 8192, down to 4096);
- normal maps are renormalised afterwards (the upscaler treats them as colour).
MECHANICS.md -> M14 (texture rules).
"""
import io, json, os, shutil, sys, time, urllib.request, uuid, argparse
import numpy as np
from PIL import Image

ROOT = os.path.dirname(os.path.dirname(os.path.dirname(os.path.abspath(__file__))))
ART = os.path.join(ROOT, "SailingGame", "Assets", "_Project", "Art", "Ships")
DEFAULT = [os.path.join(ART, "AleksandrFrigate", "textures"), os.path.join(ART, "HMSVictory", "textures")]
ORIG = os.path.join(ROOT, "Tools", "Textures", "Originals")
PAD = 64

ap = argparse.ArgumentParser()
ap.add_argument("--size", type=int, default=4096)   # rule: every ship texture 4096 (MECHANICS M14.1)
ap.add_argument("--host", default="127.0.0.1:8188")
ap.add_argument("--model", default="4x-UltraSharp.pth")
ap.add_argument("--force", action="store_true", help="redo textures already at --size (from the originals)")
ap.add_argument("folders", nargs="*")
a = ap.parse_args()
H = "http://" + a.host


def post(path, data, ctype):
    req = urllib.request.Request(H + path, data=data, headers={"Content-Type": ctype})
    return json.loads(urllib.request.urlopen(req, timeout=120).read())


def upload(img, name):
    b = io.BytesIO(); img.save(b, "PNG")
    bd = uuid.uuid4().hex
    body = (f"--{bd}\r\nContent-Disposition: form-data; name=\"image\"; filename=\"{name}\"\r\n"
            f"Content-Type: image/png\r\n\r\n").encode() + b.getvalue() + \
           f"\r\n--{bd}\r\nContent-Disposition: form-data; name=\"overwrite\"\r\n\r\ntrue\r\n--{bd}--\r\n".encode()
    return post("/upload/image", body, f"multipart/form-data; boundary={bd}")["name"]


def upscale(img, name):
    up = upload(img, name)
    graph = {"1": {"class_type": "LoadImage", "inputs": {"image": up}},
             "2": {"class_type": "UpscaleModelLoader", "inputs": {"model_name": a.model}},
             "3": {"class_type": "ImageUpscaleWithModel", "inputs": {"upscale_model": ["2", 0], "image": ["1", 0]}},
             "4": {"class_type": "SaveImage", "inputs": {"images": ["3", 0], "filename_prefix": "ship_upscale"}}}
    pid = post("/prompt", json.dumps({"prompt": graph}).encode(), "application/json")["prompt_id"]
    for _ in range(600):
        h = json.loads(urllib.request.urlopen(f"{H}/history/{pid}", timeout=30).read())
        if pid in h:
            st = h[pid].get("status", {})
            if st.get("status_str") == "error": raise RuntimeError(json.dumps(st)[:500])
            outs = h[pid].get("outputs", {}).get("4", {}).get("images")
            if outs:
                o = outs[0]
                url = f"{H}/view?filename={urllib.parse.quote(o['filename'])}&subfolder={urllib.parse.quote(o['subfolder'])}&type={o['type']}"
                return Image.open(io.BytesIO(urllib.request.urlopen(url, timeout=60).read())).convert("RGB")
        time.sleep(0.5)
    raise TimeoutError(name)


import urllib.parse
for folder in a.folders or DEFAULT:
    keep = os.path.join(ORIG, os.path.basename(os.path.dirname(folder)))
    os.makedirs(keep, exist_ok=True)
    for fn in sorted(os.listdir(folder)):
        if not fn.endswith(("_baseColor.png", "_normal.png")): continue
        path = os.path.join(folder, fn); src = os.path.join(keep, fn)
        if not os.path.exists(src):
            if Image.open(path).width >= a.size: print(f"skip {fn} (made at full size)"); continue   # (generated sets)
            shutil.copy2(path, src)
        if not a.force and Image.open(path).width >= a.size: print(f"skip {fn} (done)"); continue   # (resume an interrupted run)
        im = Image.open(src)
        if im.width >= a.size: print(f"skip {fn} ({im.width})"); continue
        alpha = im.getchannel("A") if im.mode == "RGBA" else None
        rgb = np.asarray(im.convert("RGB"))
        t0 = time.time(); npass = 0
        while True:                                    # 4x per pass until the size is reached
            wrapped = np.pad(rgb, ((PAD, PAD), (PAD, PAD), (0, 0)), mode="wrap")
            big = np.asarray(upscale(Image.fromarray(wrapped), f"ship{npass}_" + fn)).astype(np.float32)
            k = big.shape[0] / wrapped.shape[0]
            p = int(round(PAD * k)); big = big[p:big.shape[0] - p, p:big.shape[1] - p]
            rgb = np.clip(big, 0, 255).astype(np.uint8); npass += 1
            if rgb.shape[0] >= a.size: break
        out = Image.fromarray(rgb).resize((a.size, a.size), Image.LANCZOS)
        if fn.endswith("_normal.png"):
            n = np.asarray(out).astype(np.float32) / 127.5 - 1.0
            n /= np.maximum(np.linalg.norm(n, axis=2, keepdims=True), 1e-4)
            out = Image.fromarray(np.clip((n + 1.0) * 127.5, 0, 255).astype(np.uint8))
        if alpha is not None:
            out.putalpha(alpha.resize((a.size, a.size), Image.LANCZOS))
        out.save(path, optimize=True)
        print(f"{fn}: {im.width} -> {a.size}  ({time.time() - t0:.1f}s, {os.path.getsize(path) / 1e6:.1f} MB)")
