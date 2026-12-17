"""The wool tile for the flags' cloth: Flux (local ComfyUI) draws plain coarse wool bunting, UltraSharp takes it up;
compose_flags.py lays its high-pass over every flag as the weave (cloth()).

    python Tools/Textures/cloth_flags.py Tools/Textures/arms.json --tile [--seed 11] [--host 127.0.0.1:8188]

Out: Tools/Textures/flag_wool.png (grey, 1536 px, in the repo). Img2img of the whole flag was tried (#205): at denoise 0.35 nothing changed, at 0.6
Flux redrew the arms and still painted flat colour, so only the cloth comes from Flux and the design stays exact.
"""
import io, json, os, time, urllib.request, urllib.parse, argparse
from PIL import Image

ROOT = os.path.dirname(os.path.dirname(os.path.dirname(os.path.abspath(__file__))))
ap = argparse.ArgumentParser()
ap.add_argument("spec"); ap.add_argument("--seed", type=int, default=11)
ap.add_argument("--host", default="127.0.0.1:8188")
ap.add_argument("--tile", action="store_true", help="draw the wool tile compose_flags.py lays its weave from")
a = ap.parse_args()
H = "http://" + a.host
S = json.load(open(a.spec, encoding="utf-8"))
OUT = os.path.join(ROOT, S["out_dir"])
TILE = ("A flat front-on macro textile scan of plain undyed coarse wool bunting cloth filling the whole frame, loose plain weave "
        "with clearly visible individual threads, slubs and uneven yarn thickness, a few tiny fibres, perfectly flat, "
        "even soft lighting, no shadows, no folds, no pattern, seamless tileable texture")


def post(path, data, ctype="application/json"):
    req = urllib.request.Request(H + path, data=data, headers={"Content-Type": ctype})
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


def wool(seed):
    g = {"1": {"class_type": "CheckpointLoaderSimple", "inputs": {"ckpt_name": "flux1-dev-fp8.safetensors"}},
         "2": {"class_type": "CLIPTextEncode", "inputs": {"clip": ["1", 1], "text": TILE}},
         "3": {"class_type": "FluxGuidance", "inputs": {"conditioning": ["2", 0], "guidance": 3.5}},
         "4": {"class_type": "CLIPTextEncode", "inputs": {"clip": ["1", 1], "text": ""}},
         "5": {"class_type": "EmptySD3LatentImage", "inputs": {"width": 1024, "height": 1024, "batch_size": 1}},
         "6": {"class_type": "KSampler", "inputs": {"model": ["1", 0], "positive": ["3", 0], "negative": ["4", 0],
               "latent_image": ["5", 0], "seed": seed, "steps": 30, "cfg": 1.0, "sampler_name": "euler",
               "scheduler": "simple", "denoise": 1.0}},
         "7": {"class_type": "VAEDecode", "inputs": {"samples": ["6", 0], "vae": ["1", 2]}},
         "8": {"class_type": "UpscaleModelLoader", "inputs": {"model_name": "4x-UltraSharp.pth"}},
         "9": {"class_type": "ImageUpscaleWithModel", "inputs": {"upscale_model": ["8", 0], "image": ["7", 0]}},
         "10": {"class_type": "ImageScale", "inputs": {"image": ["9", 0], "upscale_method": "lanczos",
                "width": 2048, "height": 2048, "crop": "disabled"}},
         "11": {"class_type": "SaveImage", "inputs": {"images": ["10", 0], "filename_prefix": "wool"}}}
    return run(g, "11")


if a.tile:
    p = os.path.join(ROOT, "Tools", "Textures", "flag_wool.png")
    wool(a.seed).convert("L").resize((1536, 1536), Image.LANCZOS).save(p, optimize=True); print("wool tile", p)
