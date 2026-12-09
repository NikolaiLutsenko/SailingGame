"""Masthead pennant designs with a local ComfyUI (Flux dev): long strips of bunting, the hoist at the left.

    python Tools/Textures/generate_pennants.py Tools/Textures/pennants.json [--only 01,02] [--host 127.0.0.1:8188]

Flux draws each design at 1536 x 384 (4:1); the edges are trimmed (Flux likes to leave a margin), the large-scale light
taken out, and it is saved as <out_dir>/<nation>/Pennant_<key>.png (2048 x 512): the game hangs a ship's pennants from
her nation's folder (Other: ships of no nation). The game stretches it along the whole pennant
(x = from the mast to the tip, y = across) and cuts the swallow tail itself. MECHANICS.md -> M18.
"""
import io, json, os, time, urllib.request, urllib.parse, argparse
import numpy as np
from PIL import Image, ImageFilter

ROOT = os.path.dirname(os.path.dirname(os.path.dirname(os.path.abspath(__file__))))
ap = argparse.ArgumentParser()
ap.add_argument("spec")
ap.add_argument("--only", default="")
ap.add_argument("--host", default="127.0.0.1:8188")
a = ap.parse_args()
H = "http://" + a.host
S = json.load(open(a.spec, encoding="utf-8"))
OUT = os.path.join(ROOT, S["out_dir"]); os.makedirs(OUT, exist_ok=True)


def post(path, data):
    req = urllib.request.Request(H + path, data=data, headers={"Content-Type": "application/json"})
    return json.loads(urllib.request.urlopen(req, timeout=120).read())


def run(graph, out_node):
    pid = post("/prompt", json.dumps({"prompt": graph}).encode())["prompt_id"]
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


def flux(prompt, seed, w, h):
    g = {"1": {"class_type": "CheckpointLoaderSimple", "inputs": {"ckpt_name": "flux1-dev-fp8.safetensors"}},
         "2": {"class_type": "CLIPTextEncode", "inputs": {"clip": ["1", 1], "text": prompt}},
         "3": {"class_type": "FluxGuidance", "inputs": {"conditioning": ["2", 0], "guidance": 3.5}},
         "4": {"class_type": "CLIPTextEncode", "inputs": {"clip": ["1", 1], "text": ""}},
         "5": {"class_type": "EmptySD3LatentImage", "inputs": {"width": w, "height": h, "batch_size": 1}},
         "6": {"class_type": "KSampler", "inputs": {"model": ["1", 0], "positive": ["3", 0], "negative": ["4", 0],
               "latent_image": ["5", 0], "seed": seed, "steps": 28, "cfg": 1.0, "sampler_name": "euler",
               "scheduler": "simple", "denoise": 1.0}},
         "7": {"class_type": "VAEDecode", "inputs": {"samples": ["6", 0], "vae": ["1", 2]}},
         "8": {"class_type": "SaveImage", "inputs": {"images": ["7", 0], "filename_prefix": "pennant"}}}
    return run(g, "8")


def delight(img, r=120):
    """Take out the large-scale light (uneven exposure) along the strip, keep the mean colour."""
    A = np.asarray(img).astype(np.float32)
    B = np.asarray(img.filter(ImageFilter.GaussianBlur(r))).astype(np.float32)
    L = B.mean(2, keepdims=True)
    out = A / np.maximum(L, 1.0) * L.mean()
    return Image.fromarray(np.clip(out, 0, 255).astype(np.uint8))


only = [s for s in a.only.split(",") if s]
for k, (key, e) in enumerate(S["designs"].items()):
    if only and key not in only: continue
    t0 = time.time()
    seed = e.get("seed_abs", S["seed"] + k * 131 + e.get("seed", 0))
    img = flux(S["prefix"] + e["prompt"] + ", " + S["suffix"], seed, 1536, 384)
    c = e.get("crop", S.get("crop", [0.02, 0.06]))           # trim: share of the width, of the height (each side)
    W, Hh = img.size
    img = img.crop((int(W * c[0]), int(Hh * c[1]), int(W * (1 - c[0])), int(Hh * (1 - c[1]))))
    if e.get("flip"): img = img.transpose(Image.FLIP_LEFT_RIGHT)  # the emblem came out at the wrong end
    img = delight(img).resize((2048, 512), Image.LANCZOS)
    os.makedirs(os.path.join(OUT, e.get("nation", "Other")), exist_ok=True)
    path = os.path.join(OUT, e.get("nation", "Other"), f"Pennant_{key}.png")
    img.save(path)
    print(f"{key}: {e['name']} -> {path} ({time.time() - t0:.0f} s, seed {seed})", flush=True)
