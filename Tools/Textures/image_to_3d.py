"""Ship ornament from a local ComfyUI: Flux concept image -> 3D mesh (Hunyuan3D 2.1), or image -> height map (Depth
Anything 3). Uses ComfyUI's own (native) nodes only; weights and setup: Tools/Textures/README_3D.md.

    python Tools/Textures/image_to_3d.py flux  "<prompt>" out.png [--seed N] [--w 1024 --h 1024]
    python Tools/Textures/image_to_3d.py mesh  in.png out.glb [--seed N] [--octree 384] [--steps 50]
    python Tools/Textures/image_to_3d.py trellis in.png out.glb [--seed N] [--faces 300000] [--tex 2048] [--lo 15000]
    python Tools/Textures/image_to_3d.py depth in.png out_height.png [--res 1512]

mesh: one object on a plain background; it is cut out with BiRefNet and put on white (like the official Hunyuan
pipeline's rembg step) - without that, a grey/gradient background comes back as a wall behind the object. Output: an untextured, dense mesh (~0.5-1.5M tris) - decimate in Blender.
trellis: TRELLIS.2 (shape + PBR colour): the same graph as ComfyUI's template "3d_pixal3d_trellis2_image_to_model"
with the switch on TRELLIS.2, minus previews and the normal/AO bakes: textured, UV-unwrapped mesh (--faces) + baked
base colour / metallic / roughness (--tex px) in one glb (keep --faces high: it is the bake source); --lo N adds
<out>_lo.glb: the same shape as a clean N-face game mesh with its own UVs, untextured - bake colour, metal,
roughness and normal onto it from the textured mesh (Blender, selected-to-active). --qem: QEM decimation of the main mesh.
depth: greyscale height (white = near/raised), min-max normalised, same size as the input.
"""
import io, json, sys, time, uuid, argparse, urllib.request, urllib.parse
import numpy as np
from PIL import Image, ImageFilter

ap = argparse.ArgumentParser()
ap.add_argument("cmd", choices=["flux", "mesh", "trellis", "depth"])
ap.add_argument("src"); ap.add_argument("dst")
ap.add_argument("--host", default="127.0.0.1:8188")
ap.add_argument("--seed", type=int, default=1)
ap.add_argument("--w", type=int, default=1024); ap.add_argument("--h", type=int, default=1024)
ap.add_argument("--steps", type=int, default=0)
ap.add_argument("--octree", type=int, default=384)
ap.add_argument("--res", type=int, default=1512)
ap.add_argument("--faces", type=int, default=300000)
ap.add_argument("--tex", type=int, default=2048)
ap.add_argument("--qem", action="store_true")
ap.add_argument("--lo", type=int, default=0)
ap.add_argument("--guidance", type=float, default=3.5)
a = ap.parse_args()
H = "http://" + a.host


def post(path, data, ctype):
    req = urllib.request.Request(H + path, data=data, headers={"Content-Type": ctype})
    return json.loads(urllib.request.urlopen(req, timeout=120).read())


def run(graph, out_node, kind="images"):
    pid = post("/prompt", json.dumps({"prompt": graph}).encode(), "application/json")["prompt_id"]
    for _ in range(7200):
        h = json.loads(urllib.request.urlopen(f"{H}/history/{pid}", timeout=30).read())
        if pid in h:
            st = h[pid].get("status", {})
            if st.get("status_str") == "error": raise RuntimeError(json.dumps(st)[:1500])
            outs = h[pid].get("outputs", {}).get(out_node, {})
            o = (outs.get(kind) or outs.get("3d") or outs.get("images") or [None])[0]
            if o:
                url = f"{H}/view?filename={urllib.parse.quote(o['filename'])}&subfolder={urllib.parse.quote(o.get('subfolder', ''))}&type={o.get('type', 'output')}"
                return urllib.request.urlopen(url, timeout=120).read()
            if st.get("completed"): raise RuntimeError("no output: " + json.dumps(h[pid].get("outputs"))[:800])
        time.sleep(0.5)
    raise TimeoutError(pid)


def upload(img, name):
    b = io.BytesIO(); img.save(b, "PNG"); bd = uuid.uuid4().hex
    body = (f"--{bd}\r\nContent-Disposition: form-data; name=\"image\"; filename=\"{name}\"\r\nContent-Type: image/png\r\n\r\n").encode() \
        + b.getvalue() + f"\r\n--{bd}\r\nContent-Disposition: form-data; name=\"overwrite\"\r\n\r\ntrue\r\n--{bd}--\r\n".encode()
    return post("/upload/image", body, f"multipart/form-data; boundary={bd}")["name"]


def matte(img):
    """Object mask (0..1) from BiRefNet (ComfyUI's native RemoveBackground)."""
    up = upload(img.convert("RGB"), "orn_matte_in.png")
    g = {"1": {"class_type": "LoadBackgroundRemovalModel", "inputs": {"bg_removal_name": "birefnet.safetensors"}},
         "2": {"class_type": "LoadImage", "inputs": {"image": up}},
         "3": {"class_type": "RemoveBackground", "inputs": {"bg_removal_model": ["1", 0], "image": ["2", 0]}},
         "4": {"class_type": "MaskToImage", "inputs": {"mask": ["3", 0]}},
         "5": {"class_type": "SaveImage", "inputs": {"images": ["4", 0], "filename_prefix": "ornament/matte"}}}
    m = Image.open(io.BytesIO(run(g, "5"))).convert("L").resize(img.size, Image.LANCZOS)
    return np.asarray(m).astype(np.float32) / 255


def key_to_white(img):
    """Background -> pure white (BiRefNet matte), object padded square with a margin (what Hunyuan's conditioner
    expects: the official pipeline does the same with rembg)."""
    A = np.asarray(img.convert("RGB")).astype(np.float32)
    M = matte(img)
    M = np.where(M > 0.08, M, 0)
    ys, xs = np.where(M > 0.5)
    y0, y1, x0, x1 = ys.min(), ys.max(), xs.min(), xs.max()
    out = A * M[..., None] + 255 * (1 - M[..., None])
    crop = out[y0:y1 + 1, x0:x1 + 1]
    s = int(max(crop.shape[:2]) * 1.15)
    canvas = np.full((s, s, 3), 255, np.float32)
    oy, ox = (s - crop.shape[0]) // 2, (s - crop.shape[1]) // 2
    canvas[oy:oy + crop.shape[0], ox:ox + crop.shape[1]] = crop
    return Image.fromarray(canvas.astype(np.uint8)).resize((1024, 1024), Image.LANCZOS)


t0 = time.time()
if a.cmd == "flux":
    g = {"1": {"class_type": "CheckpointLoaderSimple", "inputs": {"ckpt_name": "flux1-dev-fp8.safetensors"}},
         "2": {"class_type": "CLIPTextEncode", "inputs": {"clip": ["1", 1], "text": a.src}},
         "3": {"class_type": "FluxGuidance", "inputs": {"conditioning": ["2", 0], "guidance": a.guidance}},
         "4": {"class_type": "CLIPTextEncode", "inputs": {"clip": ["1", 1], "text": ""}},
         "5": {"class_type": "EmptySD3LatentImage", "inputs": {"width": a.w, "height": a.h, "batch_size": 1}},
         "6": {"class_type": "KSampler", "inputs": {"model": ["1", 0], "positive": ["3", 0], "negative": ["4", 0],
               "latent_image": ["5", 0], "seed": a.seed, "steps": a.steps or 28, "cfg": 1.0, "sampler_name": "euler",
               "scheduler": "simple", "denoise": 1.0}},
         "7": {"class_type": "VAEDecode", "inputs": {"samples": ["6", 0], "vae": ["1", 2]}},
         "8": {"class_type": "SaveImage", "inputs": {"images": ["7", 0], "filename_prefix": "ornament/concept"}}}
    open(a.dst, "wb").write(run(g, "8"))
elif a.cmd == "mesh":
    src = key_to_white(Image.open(a.src)); src.save(a.dst.rsplit(".", 1)[0] + "_input.png")
    up = upload(src, "orn_mesh_in.png")
    g = {"1": {"class_type": "ImageOnlyCheckpointLoader", "inputs": {"ckpt_name": "hunyuan_3d_v2.1.safetensors"}},
         "2": {"class_type": "ModelSamplingAuraFlow", "inputs": {"model": ["1", 0], "shift": 1.0}},
         "3": {"class_type": "LoadImage", "inputs": {"image": up}},
         "4": {"class_type": "CLIPVisionEncode", "inputs": {"clip_vision": ["1", 1], "image": ["3", 0], "crop": "center"}},
         "5": {"class_type": "Hunyuan3Dv2Conditioning", "inputs": {"clip_vision_output": ["4", 0]}},
         "6": {"class_type": "EmptyLatentHunyuan3Dv2", "inputs": {"resolution": 4096, "batch_size": 1}},
         "7": {"class_type": "KSampler", "inputs": {"model": ["2", 0], "positive": ["5", 0], "negative": ["5", 1],
               "latent_image": ["6", 0], "seed": a.seed, "steps": a.steps or 50, "cfg": 5.0, "sampler_name": "euler",
               "scheduler": "normal", "denoise": 1.0}},
         "8": {"class_type": "VAEDecodeHunyuan3D", "inputs": {"samples": ["7", 0], "vae": ["1", 2], "num_chunks": 32000,
               "octree_resolution": a.octree}},
         "9": {"class_type": "VoxelToMesh", "inputs": {"voxel": ["8", 0], "algorithm": "surface net", "threshold": 0.6}},
         "10": {"class_type": "SaveGLB", "inputs": {"mesh": ["9", 0], "filename_prefix": "ornament/mesh"}}}
    open(a.dst, "wb").write(run(g, "10", "3d"))
elif a.cmd == "trellis":
    up = upload(Image.open(a.src).convert("RGB"), "orn_trellis_in.png")
    K = lambda model, pos, lat, seed, steps, cfg, sch: {"class_type": "KSampler", "inputs": {"model": model, "positive": [pos, 0],
        "negative": [pos, 1], "latent_image": lat, "seed": seed, "steps": steps, "cfg": cfg, "sampler_name": "euler",
        "scheduler": sch, "denoise": 1.0}}
    g = {"unet": {"class_type": "UNETLoader", "inputs": {"unet_name": "trellis_2_int8_convrot.safetensors", "weight_dtype": "default"}},
         "svae": {"class_type": "VAELoader", "inputs": {"vae_name": "trellis_2_shape_vae_bf16.safetensors"}},
         "tvae": {"class_type": "VAELoader", "inputs": {"vae_name": "trellis_2_texture_vae_bf16.safetensors"}},
         "clipv": {"class_type": "CLIPVisionLoader", "inputs": {"clip_name": "dino_v3_L_naf_fp32.safetensors"}},
         "bgm": {"class_type": "LoadBackgroundRemovalModel", "inputs": {"bg_removal_name": "birefnet.safetensors"}},
         "img": {"class_type": "LoadImage", "inputs": {"image": up}},
         "mask": {"class_type": "RemoveBackground", "inputs": {"bg_removal_model": ["bgm", 0], "image": ["img", 0]}},
         "crop": {"class_type": "ImageCropToMask", "inputs": {"images": ["img", 0], "masks": ["mask", 0], "width": 1024, "height": 1024,
                  "pad_factor": 1.1, "grow_mask": 0, "background": "#000000"}},
         "cond": {"class_type": "Trellis2Conditioning", "inputs": {"clip_vision_model": ["clipv", 0], "image": ["crop", 0]}},
         # structure: CFG 7.5 for the first 2/3 of the steps, rescaled 0.7, shift 5 (template: "match the original pipeline")
         "co1": {"class_type": "CFGOverride", "inputs": {"model": ["unet", 0], "cfg": 1.0, "start_percent": 0.667, "end_percent": 1.0}},
         "rs1": {"class_type": "RescaleCFG", "inputs": {"model": ["co1", 0], "multiplier": 0.7}},
         "ms1": {"class_type": "ModelSamplingSD3", "inputs": {"model": ["rs1", 0], "shift": 5.0}},
         "elat": {"class_type": "EmptyTrellis2LatentStructure", "inputs": {"batch_size": 1}},
         "k1": K(["ms1", 0], "cond", ["elat", 0], a.seed, 12, 7.5, "normal"),
         "vox": {"class_type": "VaeDecodeStructureTrellis2", "inputs": {"samples": ["k1", 0], "vae": ["svae", 0], "resolution": "32"}},
         # shape at 512, then upsampled to 1536
         "co2": {"class_type": "CFGOverride", "inputs": {"model": ["unet", 0], "cfg": 1.0, "start_percent": 0.769, "end_percent": 1.0}},
         "rs2": {"class_type": "RescaleCFG", "inputs": {"model": ["co2", 0], "multiplier": 0.5}},
         "ss": {"class_type": "Trellis2ShapeStage", "inputs": {"positive": ["cond", 0], "negative": ["cond", 1], "voxel": ["vox", 0]}},
         "k2": {"class_type": "KSampler", "inputs": {"model": ["rs2", 0], "positive": ["ss", 0], "negative": ["ss", 1], "latent_image": ["ss", 2],
                "seed": a.seed + 1, "steps": 20, "cfg": 7.5, "sampler_name": "euler", "scheduler": "normal", "denoise": 1.0}},
         "us": {"class_type": "Trellis2UpsampleStage", "inputs": {"positive": ["ss", 0], "negative": ["ss", 1], "shape_latent": ["k2", 0],
                "vae": ["svae", 0], "target_resolution": 1536}},
         "k3": {"class_type": "KSampler", "inputs": {"model": ["rs2", 0], "positive": ["us", 0], "negative": ["us", 1], "latent_image": ["us", 2],
                "seed": a.seed + 2, "steps": 12, "cfg": 7.5, "sampler_name": "euler", "scheduler": "simple", "denoise": 1.0}},
         "shape": {"class_type": "VaeDecodeShapeTrellis", "inputs": {"samples": ["k3", 0], "vae": ["svae", 0]}},
         "ts": {"class_type": "Trellis2TextureStage", "inputs": {"positive": ["us", 0], "negative": ["us", 1], "shape_latent": ["k3", 0]}},
         "k4": {"class_type": "KSampler", "inputs": {"model": ["unet", 0], "positive": ["ts", 0], "negative": ["ts", 1], "latent_image": ["ts", 2],
                "seed": a.seed + 3, "steps": 12, "cfg": 1.0, "sampler_name": "euler", "scheduler": "normal", "denoise": 1.0}},
         "tex": {"class_type": "VaeDecodeTextureTrellis", "inputs": {"samples": ["k4", 0], "vae": ["tvae", 0], "shape_subdivides": ["shape", 1]}},
         "rm": {"class_type": "RemeshMesh", "inputs": {"mesh": ["shape", 0], "resolution": 768, "sign_mode": "udf", "sign_mode.qef": False,
                "sign_mode.drop_inverted_components": False, "sign_mode.drop_enclosed_components": False, "band": 1.0, "project_back": 0.0,
                "fix_poles": False, "smooth_iters": 0, "drop_small_components": 0.01, "precluster_max_verts": 20000000}},
         "dec": {"class_type": "DecimateMesh", "inputs": {"mesh": ["rm", 0], "target_face_count": a.faces, **(
                {"placement_mode": "qem", "placement_mode.line_quadric_weight": 0.0, "placement_mode.feature_edge_quadric_weight": 0.0,
                 "placement_mode.feature_edge_min_dihedral_deg": 30.0, "placement_mode.clamp_v_to_edge": True} if a.qem else {"placement_mode": "midpoint"})}},
         # game mesh of the same shape (same run = same shape): coarse remesh (clean, manifold) -> --lo faces -> own UVs,
         # untextured; colour/metal/roughness/normal are baked onto it from the textured high mesh in Blender
         "rml": {"class_type": "RemeshMesh", "inputs": {"mesh": ["dec", 0], "resolution": 256, "sign_mode": "udf", "sign_mode.qef": False,
                 "sign_mode.drop_inverted_components": False, "sign_mode.drop_enclosed_components": False, "band": 1.0, "project_back": 0.5,
                 "fix_poles": True, "smooth_iters": 2, "drop_small_components": 0.02, "precluster_max_verts": 20000000}},
         "dlo": {"class_type": "DecimateMesh", "inputs": {"mesh": ["rml", 0], "target_face_count": a.lo, "placement_mode": "qem",
                 "placement_mode.line_quadric_weight": 0.0, "placement_mode.feature_edge_quadric_weight": 0.0,
                 "placement_mode.feature_edge_min_dihedral_deg": 30.0, "placement_mode.clamp_v_to_edge": True}},
         "snl": {"class_type": "MeshSmoothNormals", "inputs": {"mesh": ["dlo", 0], "crease_angle": 180.0}},
         "uvl": {"class_type": "UnwrapMesh", "inputs": {"mesh": ["snl", 0], "segmenter": "pec", "resolution": 2048, "padding": 4, "weld_distance": 0.0002}},
         "flo": {"class_type": "MeshToFile3D", "inputs": {"mesh": ["uvl", 0]}},
         "savelo": {"class_type": "SaveGLB", "inputs": {"mesh": ["flo", 0], "filename_prefix": "ornament/trellis_lo"}},
         "sn": {"class_type": "MeshSmoothNormals", "inputs": {"mesh": ["dec", 0], "crease_angle": 180.0}},
         "uv": {"class_type": "UnwrapMesh", "inputs": {"mesh": ["sn", 0], "segmenter": "pec", "resolution": a.tex, "padding": 1, "weld_distance": 0.0002}},
         "bake": {"class_type": "BakeTextureFromVoxel", "inputs": {"mesh": ["uv", 0], "voxel_colors": ["tex", 0], "reference_mesh": ["shape", 0], "texture_size": a.tex}},
         "app": {"class_type": "ApplyTextureToMesh", "inputs": {"mesh": ["uv", 0], "base_color": ["bake", 0], "metallic": ["bake", 1], "roughness": ["bake", 2]}},
         "f3d": {"class_type": "MeshToFile3D", "inputs": {"mesh": ["app", 0]}},
         "save": {"class_type": "SaveGLB", "inputs": {"mesh": ["f3d", 0], "filename_prefix": "ornament/trellis"}}}
    if not a.lo:
        for k in ("rml", "dlo", "snl", "uvl", "flo", "savelo"): g.pop(k)
    open(a.dst, "wb").write(run(g, "save", "3d"))
    if a.lo: open(a.dst.rsplit(".", 1)[0] + "_lo.glb", "wb").write(run(g, "savelo", "3d"))   # cached: returns at once
else:
    up = upload(Image.open(a.src).convert("RGB"), "orn_depth_in.png")
    g = {"1": {"class_type": "LoadDA3Model", "inputs": {"model_name": "depth_anything_3_mono_large.safetensors", "weight_dtype": "default"}},
         "2": {"class_type": "LoadImage", "inputs": {"image": up}},
         "3": {"class_type": "DA3Inference", "inputs": {"da3_model": ["1", 0], "image": ["2", 0], "resolution": a.res,
               "resize_method": "upper_bound_resize", "mode": "mono"}},
         "4": {"class_type": "DA3Render", "inputs": {"da3_geometry": ["3", 0], "output": "depth", "output.normalization": "min_max", "output.apply_sky_clip": False}},
         "5": {"class_type": "SaveImage", "inputs": {"images": ["4", 0], "filename_prefix": "ornament/depth"}}}
    open(a.dst, "wb").write(run(g, "5"))
print(f"[image_to_3d] {a.cmd} -> {a.dst} in {time.time() - t0:.1f}s")
