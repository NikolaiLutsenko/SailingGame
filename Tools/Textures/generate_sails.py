"""Sail weathering maps with a local ComfyUI (Flux dev) for the sail sets (MECHANICS.md -> M2.4).

    python Tools/Textures/generate_sails.py Tools/Textures/sails.json [--only Weather_Old] [--reuse]
    python Tools/Textures/generate_sails.py Tools/Textures/sails.json --only Weather_Old --candidates 4 --cand_dir <dir>

Flux draws old stained cloth (water marks, mildew, sun bleaching, salt). The game lays it over the procedural canvas at
several metres per tile, so only big shapes are kept:
  1. the middle of the picture is cut out (Flux frames "a piece of cloth" with dirty edges);
  2. the overall light (exposure, vignette) is divided out, blurred over a mirrored copy;
  3. it is made tileable: a 128 px band past the edge is blended over the start (the rest stays as it was);
  4. the weave is blurred away (the canvas shader has its own), the colour of the stains kept at 35%;
  5. it is stored as the change from the mean colour around 0.5, at a fixed spread (brightness std 0.1, no 8-bit
     banding): the shader does canvas x (1 + (tex - 0.5) x strength). 2048 px, imported linear.
Flux likes to draw old paper with a vignette, seams and folds: draw candidates, look at them, fix seed_abs in the spec.
Out: <out_dir>/<name>.png; Tools/Textures/Originals/Sails/<name>.png keeps Flux's raw picture (--reuse redoes 1-5).
"""
import io, json, os, time, urllib.request, urllib.parse, argparse
import numpy as np
from PIL import Image, ImageFilter

ROOT = os.path.dirname(os.path.dirname(os.path.dirname(os.path.abspath(__file__))))
ap = argparse.ArgumentParser()
ap.add_argument("spec")
ap.add_argument("--only", default="")
ap.add_argument("--host", default="127.0.0.1:8188")
ap.add_argument("--candidates", type=int, default=0, help="only draw N raw pictures per texture (seed, seed+1, ...) into --cand_dir to pick a seed from")
ap.add_argument("--cand_dir", default="")
ap.add_argument("--reuse", action="store_true", help="process the saved Flux originals again, no generation")
a = ap.parse_args()
H = "http://" + a.host
S = json.load(open(a.spec, encoding="utf-8"))
OUT = os.path.join(ROOT, S["out_dir"]); os.makedirs(OUT, exist_ok=True)
ORIG = os.path.join(ROOT, "Tools", "Textures", "Originals", "Sails"); os.makedirs(ORIG, exist_ok=True)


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


def flux(prompt, seed, w=1024, h=1024):
    g = {"1": {"class_type": "CheckpointLoaderSimple", "inputs": {"ckpt_name": "flux1-dev-fp8.safetensors"}},
         "2": {"class_type": "CLIPTextEncode", "inputs": {"clip": ["1", 1], "text": prompt}},
         "3": {"class_type": "FluxGuidance", "inputs": {"conditioning": ["2", 0], "guidance": 3.0}},
         "4": {"class_type": "CLIPTextEncode", "inputs": {"clip": ["1", 1], "text": ""}},
         "5": {"class_type": "EmptySD3LatentImage", "inputs": {"width": w, "height": h, "batch_size": 1}},
         "6": {"class_type": "KSampler", "inputs": {"model": ["1", 0], "positive": ["3", 0], "negative": ["4", 0],
               "latent_image": ["5", 0], "seed": seed, "steps": 28, "cfg": 1.0, "sampler_name": "euler",
               "scheduler": "simple", "denoise": 1.0}},
         "7": {"class_type": "VAEDecode", "inputs": {"samples": ["6", 0], "vae": ["1", 2]}},
         "8": {"class_type": "SaveImage", "inputs": {"images": ["7", 0], "filename_prefix": "sail"}}}
    return run(g, "8")


def blur(A, r):
    """Gaussian blur (sigma r px) of a float image (H, W, C) by FFT: it wraps around, so a tile still tiles."""
    h, w = A.shape[:2]
    fy = np.fft.fftfreq(h)[:, None]; fx = np.fft.fftfreq(w)[None, :]
    g = np.exp(-2 * (np.pi * r) ** 2 * (fx ** 2 + fy ** 2))
    return np.stack([np.real(np.fft.ifft2(np.fft.fft2(A[..., c]) * g)) for c in range(A.shape[2])], -1)


def make_tileable(A, n):
    """A is (n + o) square: the last o rows / columns are blended over the first o (smoothstep), and the result is the
    first n. Only that narrow band changes, the rest of the picture stays as it was (no double image)."""
    o = A.shape[0] - n
    t = np.linspace(0, 1, o, endpoint=False); t = (t * t * (3 - 2 * t))
    A = A.copy()
    A[:, :o] = A[:, n:] * (1 - t)[None, :, None] + A[:, :o] * t[None, :, None]
    A = A[:, :n]
    A[:o] = A[n:] * (1 - t)[:, None, None] + A[:o] * t[:, None, None]
    return A[:n]


def weather(img, e):
    c = e.get("crop", 0.2)
    W = img.size[0]
    img = img.crop((int(W * c), int(W * c), int(W * (1 - c)), int(W * (1 - c))))
    A = np.asarray(img.resize((1024 + 128, 1024 + 128), Image.LANCZOS)).astype(np.float32) / 255.0
    m = A.shape[0]
    M = np.concatenate([A, A[::-1]], 0); M = np.concatenate([M, M[:, ::-1]], 1)
    L = blur(M.mean(2, keepdims=True), e.get("delight", 120))[:m, :m]
    A = A / np.maximum(L, 1e-3)
    A = make_tileable(A, 1024)
    A = blur(A, e.get("blur", 2.5))
    A = A / A.reshape(-1, 3).mean(0) - 1.0
    Y = A.mean(2, keepdims=True)
    A = Y + (A - Y) * e.get("chroma", 0.35)
    A = A / max(Y.std(), 1e-4) * 0.1
    A = np.clip(0.5 + A * e.get("contrast", 1.0), 0, 1)
    return Image.fromarray((A * 255 + 0.5).astype(np.uint8)).resize((2048, 2048), Image.BICUBIC)


def upload(img, name):
    buf = io.BytesIO(); img.save(buf, "PNG")
    boundary = "----sails"
    body = (f"--{boundary}\r\nContent-Disposition: form-data; name=\"image\"; filename=\"{name}\"\r\n"
            f"Content-Type: image/png\r\n\r\n").encode() + buf.getvalue() + \
           f"\r\n--{boundary}\r\nContent-Disposition: form-data; name=\"overwrite\"\r\n\r\ntrue\r\n--{boundary}--\r\n".encode()
    req = urllib.request.Request(H + "/upload/image", data=body, headers={"Content-Type": f"multipart/form-data; boundary={boundary}"})
    return json.loads(urllib.request.urlopen(req, timeout=60).read())["name"]


def flux_img2img(prompt, seed, img, denoise):
    up = upload(img, "sail_weave_base.png")
    g = {"1": {"class_type": "CheckpointLoaderSimple", "inputs": {"ckpt_name": "flux1-dev-fp8.safetensors"}},
         "2": {"class_type": "CLIPTextEncode", "inputs": {"clip": ["1", 1], "text": prompt}},
         "3": {"class_type": "FluxGuidance", "inputs": {"conditioning": ["2", 0], "guidance": 3.0}},
         "4": {"class_type": "CLIPTextEncode", "inputs": {"clip": ["1", 1], "text": ""}},
         "10": {"class_type": "LoadImage", "inputs": {"image": up}},
         "5": {"class_type": "VAEEncode", "inputs": {"pixels": ["10", 0], "vae": ["1", 2]}},
         "6": {"class_type": "KSampler", "inputs": {"model": ["1", 0], "positive": ["3", 0], "negative": ["4", 0],
               "latent_image": ["5", 0], "seed": seed, "steps": 28, "cfg": 1.0, "sampler_name": "euler",
               "scheduler": "simple", "denoise": denoise}},
         "7": {"class_type": "VAEDecode", "inputs": {"samples": ["6", 0], "vae": ["1", 2]}},
         "8": {"class_type": "SaveImage", "inputs": {"images": ["7", 0], "filename_prefix": "sail_weave"}}}
    return run(g, "8")


def periodic_noise(n, cutoff, rng, shape=None):
    """Smooth random field that tiles (white noise low-passed by FFT), 0 mean, std 1."""
    shape = shape or (n, n)
    w = rng.standard_normal(shape)
    fy = np.fft.fftfreq(shape[0])[:, None]; fx = np.fft.fftfreq(shape[1])[None, :]
    f = np.real(np.fft.ifft2(np.fft.fft2(w) * np.exp(-(fx ** 2 + fy ** 2) / (2 * cutoff ** 2))))
    return (f - f.mean()) / (f.std() + 1e-9)


def weave_base(e, seed):
    """A plain weave drawn from its threads (tiles exactly): each thread its own thickness and shade, thickening into
    slubs along its length (hand-spun flax), over-under at every crossing, round in section (shaded like a cylinder),
    dark gaps where the threads part."""
    n = 1024; T = e.get("threads", 32); P = n / T
    rng = np.random.default_rng(seed)
    y, x = np.mgrid[0:n, 0:n].astype(np.float32)
    def threads(coord, along, k):
        idx = np.floor(coord / P).astype(int) % T
        frac = coord / P - np.floor(coord / P)                     # 0..1 across this thread's lane
        width = e.get("width", 0.86) + 0.12 * (rng.random(T) - 0.5)   # share of the lane (sailcloth: tight)
        shade = 1 + 0.10 * rng.standard_normal(T)
        slub = periodic_noise(n, 0.012, rng, (T, n)) * 0.12        # thickness along each thread
        slub2 = np.maximum(periodic_noise(n, 0.03, rng, (T, n)) - 1.6, 0) * 0.25   # rare lumps
        wdt = np.clip(width[idx] + slub[idx, along.astype(int) % n] + slub2[idx, along.astype(int) % n], 0.3, 0.98)
        d = np.abs(frac - 0.5) * 2 / wdt                           # 0 centre .. 1 edge of the thread
        body = np.clip(1 - d, 0, 1)
        h = np.sqrt(np.clip(1 - d * d, 0, 1))                      # round section
        fibre = 1 + 0.06 * periodic_noise(n, 0.25, rng)            # fibres along it
        return body, h, shade[idx] * fibre, idx
    bw, hw, sw, iw = threads(x, y, 0)                             # warp: vertical threads
    bf, hf, sf, jf = threads(y, x, 1)                             # weft: horizontal threads
    over = ((iw + jf) % 2 == 0)                                    # warp on top at half the crossings
    # crimp: a thread rises where it goes over and dips where it goes under
    cw = 0.75 + 0.25 * np.cos(np.pi * ((y / P) % 2 - (iw % 2)))
    cf = 0.75 + 0.25 * np.cos(np.pi * ((x / P) % 2 - (jf % 2) + 1))
    Hw = hw * cw * (bw > 0); Hf = hf * cf * (bf > 0)
    top_w = np.where(over, Hw >= Hf * 0.6, Hw > Hf * 1.6)
    H = np.where(top_w, Hw, Hf); S = np.where(top_w, sw, sf)
    gap = (bw <= 0) & (bf <= 0)
    light = 0.35 + 0.65 * H                                       # lit from above, rounded threads
    col = np.array(e.get("colour", [0.80, 0.75, 0.64]))
    img = col * (light * S)[..., None]
    img[gap] *= 0.35
    return Image.fromarray(np.clip(img * 255, 0, 255).astype(np.uint8))


def weave(e, seed):
    base = weave_base(e, seed)
    base.save(os.path.join(ORIG, "_weave_base.png"))
    return flux_img2img(S["prefix_detail"] + e["prompt"] + ", " + S["suffix_detail"], seed, base, e.get("denoise", 0.55))


def detail(img, e):
    """Weave detail: exact tile from the 1024 picture (Flux moves the threads a little: a 64 px band is blended; the
    threads lie on the same grid, so they meet), light evened out, stored as the change around 0.5 (brightness only,
    std 0.15): the shader multiplies the canvas by it and takes the relief from it."""
    A = np.asarray(img).astype(np.float32) / 255.0
    m = A.shape[0]
    L = blur(A.mean(2, keepdims=True), 60)
    A = (A / np.maximum(L, 1e-3)).mean(2, keepdims=True)
    o = 64
    A = np.concatenate([A, A[:o]], 0); A = np.concatenate([A, A[:, :o]], 1)   # (periodic base: the start continues)
    A = make_tileable(A, m)
    A = A - A.mean()
    A = np.clip(0.5 + A / max(A.std(), 1e-4) * 0.15, 0, 1)
    g = (A[..., 0] * 255 + 0.5).astype(np.uint8)
    return Image.fromarray(np.dstack([g, g, g])).resize((2048, 2048), Image.LANCZOS)



only = [s for s in a.only.split(",") if s]
for k, (key, e) in enumerate(S["textures"].items()):
    if only and key not in only: continue
    t0 = time.time()
    seed = e.get("seed_abs", S["seed"] + k * 131 + e.get("seed", 0))
    if a.candidates:
        for j in range(a.candidates):
            (weave(e, seed + j) if e["kind"] == "detail" else
             flux(S["prefix_" + e["kind"]] + e["prompt"] + ", " + S["suffix_" + e["kind"]], seed + j)).save(
                os.path.join(a.cand_dir, f"{key}_{seed + j}.png"))
        print(key, "candidates", seed, "..", seed + a.candidates - 1, flush=True)
        continue
    raw = os.path.join(ORIG, key + ".png")
    if a.reuse and os.path.exists(raw):
        img = Image.open(raw).convert("RGB")
    else:
        img = weave(e, seed) if e["kind"] == "detail" else \
            flux(S["prefix_" + e["kind"]] + e["prompt"] + ", " + S["suffix_" + e["kind"]], seed)
        img.save(raw)
    out = detail(img, e) if e["kind"] == "detail" else weather(img, e)
    path = os.path.join(OUT, key + ".png")
    out.save(path)
    print(f"{key}: {path} ({time.time() - t0:.0f} s, seed {seed})", flush=True)
