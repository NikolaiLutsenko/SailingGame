"""Height maps for the terrain's layer textures (PLAN_TerrainAAA 9.1, MECHANICS.md M19.24).

Until now the terrain shader took a layer's height (for the height blend: sand runs between stones, grass in the
hollows) from the albedo's brightness. Brightness is not height: a dark stone reads as a hollow, a light patch of
sand as a bump. Here a depth model (Depth Anything V2 in the local ComfyUI, comfyui_controlnet_aux) estimates the
relief of each top-down texture:

- the texture four times, shifted by 0 or half a tile on each axis (its edges in the middle): the model sees no
  wrap-around, so each run is weighted sin² away from its own borders and the four rolled back add up — the height
  tiles like the texture;
- each run high-passed (minus its blur over ~1/12 of the tile) and spread to ±2.5 standard deviations: only the
  relief of stones, clumps and cracks counts, not the model's guess of the whole frame's slope;
- blended with the brightness high-pass (25 %): fine grain the model smooths away.

Writes <Name>_height.png (16-bit grey, 2048²) next to <Name>_baseColor.png; Editor/IslandArtBuilder puts it in the
albedo array's A instead of the brightness when it exists.

Usage: python Tools/Textures/height_comfy.py Ground_Sand Ground_Rock ...   (no names: every terrain texture)
"""
import io, json, os, sys, time, uuid, urllib.request, urllib.parse
import numpy as np
from PIL import Image, ImageFilter

ROOT = os.path.dirname(os.path.dirname(os.path.dirname(os.path.abspath(__file__))))
TEX = os.path.join(ROOT, "SailingGame/Assets/_Project/Art/Islands/Textures")
H = "http://127.0.0.1:8188"
ALL = ["Ground_Sand", "Ground_Grass", "Ground_Forest", "Ground_Rock", "Ground_Mud", "Ground_Reef", "Rock_Basalt",
       "Ground_Slope", "Seabed_Pebbles", "Seabed_Rock", "Sand_Black", "Sand_Golden", "Beach_Shingle", "Sand_Wet",
       "Beachrock", "Ground_Litter", "Rock_Limestone2", "Rock_Limestone3", "Rock_Basalt2", "Rock_Basalt3",
       "Ground_Slope2", "Ground_Grass2", "Ground_Grass3"]


def post(path, data, ctype):
    req = urllib.request.Request(H + path, data=data, headers={"Content-Type": ctype})
    return json.loads(urllib.request.urlopen(req, timeout=300).read())


def upload(img, name):
    b = io.BytesIO(); img.save(b, "PNG"); bd = uuid.uuid4().hex
    body = (f"--{bd}\r\nContent-Disposition: form-data; name=\"image\"; filename=\"{name}\"\r\nContent-Type: image/png\r\n\r\n").encode() \
        + b.getvalue() + f"\r\n--{bd}\r\nContent-Disposition: form-data; name=\"overwrite\"\r\n\r\ntrue\r\n--{bd}--\r\n".encode()
    return post("/upload/image", body, f"multipart/form-data; boundary={bd}")["name"]


def depth(img):
    up = upload(img, "height_src.png")
    g = {"1": {"class_type": "LoadImage", "inputs": {"image": up}},
         "2": {"class_type": "DepthAnythingV2Preprocessor",
               "inputs": {"image": ["1", 0], "ckpt_name": "depth_anything_v2_vitl.pth", "resolution": 1024}},
         "3": {"class_type": "SaveImage", "inputs": {"images": ["2", 0], "filename_prefix": "terrain_height"}}}
    pid = post("/prompt", json.dumps({"prompt": g}).encode(), "application/json")["prompt_id"]
    for _ in range(3600):
        h = json.loads(urllib.request.urlopen(f"{H}/history/{pid}", timeout=30).read())
        if pid in h:
            st = h[pid].get("status", {})
            if st.get("status_str") == "error": raise RuntimeError(json.dumps(st)[:800])
            outs = h[pid].get("outputs", {}).get("3", {}).get("images")
            if outs:
                o = outs[0]
                url = f"{H}/view?filename={urllib.parse.quote(o['filename'])}&subfolder={urllib.parse.quote(o['subfolder'])}&type={o['type']}"
                d = Image.open(io.BytesIO(urllib.request.urlopen(url, timeout=60).read())).convert("F")
                return np.asarray(d.resize(img.size, Image.BICUBIC), dtype=np.float32)
        time.sleep(0.5)
    raise TimeoutError(pid)


def wrap_blur(a, r):
    """Gaussian blur of radius (sigma) r that wraps round the edges (by FFT: periodic by nature)."""
    fy = np.fft.fftfreq(a.shape[0])[:, None]; fx = np.fft.fftfreq(a.shape[1])[None, :]
    g = np.exp(-2.0 * (np.pi * r) ** 2 * (fx * fx + fy * fy))
    return np.real(np.fft.ifft2(np.fft.fft2(a) * g)).astype(np.float32)


def highpass(a, r):
    a = a - wrap_blur(a, r)
    return a / max(1e-3, float(a.std()))


def main(names):
    for name in names:
        src = os.path.join(TEX, name + "_baseColor.png")
        if not os.path.exists(src): print("missing", src); continue
        t = time.time()
        img = Image.open(src).convert("RGB").resize((1024, 1024), Image.LANCZOS)
        n = img.size[0]
        # four runs shifted by (0 | n/2) on each axis; each is weighted sin² across its own frame on both axes, so
        # every run is used only away from its borders, and the four weights add up to 1 everywhere
        e = (np.sin(np.pi * (np.arange(n) + 0.5) / n) ** 2).astype(np.float32)
        base = np.asarray(img)
        hgt = np.zeros((n, n), np.float32)
        for sy in (0, n // 2):
            for sx in (0, n // 2):
                run = Image.fromarray(np.roll(base, (sy, sx), axis=(0, 1)))
                d = highpass(depth(run), n / 12)
                hgt += np.roll(d * e[:, None] * e[None, :], (-sy, -sx), axis=(0, 1))
        lum = np.asarray(img.convert("L"), dtype=np.float32)
        hgt = highpass(0.75 * highpass(hgt, n / 12) + 0.25 * highpass(lum, n / 50), n / 12)
        out = np.clip(0.5 + hgt / 5.0, 0, 1)             # ±2.5 σ → 0…1
        big = np.asarray(Image.fromarray(out.astype(np.float32), "F").resize((2048, 2048), Image.BICUBIC))
        Image.fromarray((np.clip(big, 0, 1) * 65535).astype(np.uint16)).save(os.path.join(TEX, name + "_height.png"))
        print(f"{name}: {time.time() - t:.1f}s", flush=True)


if __name__ == "__main__":
    main(sys.argv[1:] or ALL)
