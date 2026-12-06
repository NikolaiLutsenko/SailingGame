"""
Bakes a burning patch (a fire on a ship's deck) into a flipbook for SailingGame's ship fires.

Run (no UI):
  blender -b --factory-startup -P Tools/Blender/bake_fire.py -- [--preview|--test] [--seed N]

What it does:
  1. Mantaflow fire + smoke: a flat patch of burning stuff (planks, tar, rope) that keeps burning; noisy fuel inflow
     so the tongues flicker and split; high-res noise for detail. The first frames (it catches) are skipped: the
     flipbook is a steady fire, played in a loop in the game.
  2. Renders every flipbook frame twice in Cycles, with no lights (fast):
       heat  : the flame's glow only (emission from the 'flame' field, white) -> how hot / bright, 0..1
       smoke : the smoke's opacity only (black absorbing smoke from the 'density' field) -> alpha
     Orthographic camera looking along +Y; square frames (a low, wide fire).
  3. Packs one atlas (straight, linear): Fire_Flipbook.png : R = heat, G = smoke opacity, B = 0, A = 1.
     Frame order: left to right, top to bottom.

Everything is written under E:/SailingGame (cache and renders: Blender/, not in git; the atlas: Unity Assets).
"""
import math
import os
import sys
import time

import bpy
import numpy as np

ROOT = os.path.abspath(os.path.join(os.path.dirname(__file__), "..", ".."))
args = sys.argv[sys.argv.index("--") + 1:] if "--" in sys.argv else []
PREVIEW = "--preview" in args            # simulation + 4 frames composited side by side
TEST = "--test" in args or PREVIEW
HQ = "--hq" in args                      # preview / test at full resolution
PACK_ONLY = "--pack-only" in args
SEED = int(args[args.index("--seed") + 1]) if "--seed" in args else 1

GRID = 4 if TEST else 8                   # atlas: GRID x GRID frames
FRAMES = GRID * GRID
TILE_W = 96 if TEST and not HQ else 192              # pixels per frame (frames are twice as tall as wide)
TILE_H = TILE_W                           # square frames: a low, wide fire
WARMUP = 70                               # frames while it catches and the plume reaches the top (not used)
SIM_FRAMES = WARMUP + (40 if TEST else 96)
RESOLUTION = 64 if TEST and not HQ else 128          # simulation grid, longest side
NOISE_SCALE = 2
SAMPLES = 8 if TEST and not HQ else 24

CACHE = os.path.join(ROOT, "Blender", "Cache", f"Fire_{SEED}")
RENDERS = os.path.join(ROOT, "Blender", "Renders", f"Fire_{SEED}")
OUT_DIR = os.path.join(ROOT, "SailingGame", "Assets", "_Project", "Art", "VFX")
BLEND = os.path.join(ROOT, "Blender", "Fire.blend")

T0 = time.time()


def log(msg):
    print(f"[Fire {time.time() - T0:6.1f}s] {msg}", flush=True)


# ------------------------------------------------------------------ scene
bpy.ops.wm.read_factory_settings(use_empty=True)
scene = bpy.context.scene
scene.frame_start = 1
scene.frame_end = SIM_FRAMES
scene.render.fps = 24

# Domain: 4.5 m wide, 3 m deep, 4.5 m tall; the burning patch lies on its floor
W, H = 4.5, 4.5
bpy.ops.mesh.primitive_cube_add(size=1.0, location=(0, 0, H * 0.5 - 0.2))
domain = bpy.context.active_object
domain.name = "FireDomain"
domain.scale = (W, 3.0, H)
bpy.ops.object.transform_apply(location=False, rotation=False, scale=True)
mod = domain.modifiers.new("Fluid", 'FLUID')
mod.fluid_type = 'DOMAIN'
ds = mod.domain_settings
ds.domain_type = 'GAS'
ds.resolution_max = RESOLUTION
ds.cache_directory = CACHE
ds.cache_type = 'ALL'
ds.cache_frame_start = 1
ds.cache_frame_end = SIM_FRAMES
ds.cache_data_format = 'OPENVDB'
ds.use_adaptive_timesteps = True
ds.time_scale = 1.0
ds.vorticity = 0.25
ds.alpha = 0.0                       # smoke neither sinks nor rises by its weight
ds.beta = 2.2                        # hot gas rises fast
ds.burning_rate = 0.5               # fuel burns as it rises: tall tongues
ds.flame_smoke = 1.3                 # a lot of smoke from tar and wet wood
ds.flame_vorticity = 0.9             # tongues curl and split
ds.flame_ignition = 1.25
ds.flame_max_temp = 1.75
ds.use_dissolve_smoke = True
ds.use_dissolve_smoke_log = True
ds.dissolve_speed = 25               # the smoke thins out higher up (the game's smoke column takes over)
ds.use_noise = True
ds.noise_scale = NOISE_SCALE
ds.noise_strength = 1.8
ds.noise_pos_scale = 2.0
for side in ("front", "back", "right", "left", "top", "bottom"):
    setattr(ds, f"use_collision_border_{side}", False)

# Flow: several burning heaps of different size spread across the width (planks, tar, rope), each feeding fuel all
# the time: separate tongues that lean together and merge, a wide, low fire
rng = np.random.default_rng(SEED)
HEAPS = [(-1.45, 0.45), (-0.75, 0.6), (0.0, 0.5), (0.7, 0.62), (1.4, 0.42)]   # x, radius
for k, (hx, hr) in enumerate(HEAPS):
    bpy.ops.mesh.primitive_uv_sphere_add(radius=hr, segments=16, ring_count=8,
                                         location=(hx + rng.uniform(-0.1, 0.1), rng.uniform(-0.3, 0.3), -0.1))
    heap = bpy.context.active_object
    heap.name = f"Heap{k}"
    heap.scale = (1.0, 1.0, 0.35)
    bpy.ops.object.transform_apply(location=False, rotation=False, scale=True)
    fmod = heap.modifiers.new("Fluid", 'FLUID')
    fmod.fluid_type = 'FLOW'
    fs = fmod.flow_settings
    fs.flow_type = 'BOTH'
    fs.flow_behavior = 'INFLOW'
    fs.flow_source = 'MESH'
    fs.surface_distance = 0.2
    fs.fuel_amount = float(rng.uniform(1.3, 1.9))
    fs.density = 0.6
    fs.temperature = 1.6
    fs.smoke_color = (0.08, 0.07, 0.06)
    fs.use_initial_velocity = True
    fs.velocity_factor = 0.0
    fs.velocity_normal = 0.3
    fs.velocity_random = 1.4
    fs.velocity_coord = (0.0, 0.0, 1.8)
    fs.subframes = 2
    heap.hide_render = True

# Camera: orthographic, looking along +Y; the frame is W wide, H tall
cam_data = bpy.data.cameras.new("Cam")
cam_data.type = 'ORTHO'
cam_data.ortho_scale = H
cam = bpy.data.objects.new("Cam", cam_data)
scene.collection.objects.link(cam)
cam.location = (0, -20, H * 0.5 - 0.2)
cam.rotation_euler = (math.radians(90), 0, 0)
scene.camera = cam

world = bpy.data.worlds.new("Black")
scene.world = world
world.color = (0, 0, 0)


def volume_material(name, heat):
    """heat: emission from the flame field (white); else black smoke absorbing light by the density field."""
    mat = bpy.data.materials.new(name)
    mat.use_nodes = True
    nt = mat.node_tree
    for n in list(nt.nodes):
        nt.nodes.remove(n)
    out = nt.nodes.new('ShaderNodeOutputMaterial')
    if heat:
        attr = nt.nodes.new('ShaderNodeAttribute')
        attr.attribute_name = "flame"
        mul = nt.nodes.new('ShaderNodeMath')
        mul.operation = 'MULTIPLY'
        mul.inputs[1].default_value = 3.0
        nt.links.new(attr.outputs['Fac'], mul.inputs[0])
        em = nt.nodes.new('ShaderNodeEmission')
        em.inputs['Color'].default_value = (1, 1, 1, 1)
        nt.links.new(mul.outputs['Value'], em.inputs['Strength'])
        nt.links.new(em.outputs['Emission'], out.inputs['Volume'])
    else:
        attr = nt.nodes.new('ShaderNodeAttribute')
        attr.attribute_name = "density"
        mul = nt.nodes.new('ShaderNodeMath')
        mul.operation = 'MULTIPLY'
        mul.inputs[1].default_value = 6.0
        nt.links.new(attr.outputs['Fac'], mul.inputs[0])
        ab = nt.nodes.new('ShaderNodeVolumeAbsorption')
        ab.inputs['Color'].default_value = (0, 0, 0, 1)
        nt.links.new(mul.outputs['Value'], ab.inputs['Density'])
        nt.links.new(ab.outputs['Volume'], out.inputs['Volume'])
    return mat


heat_mat = volume_material("FireHeat", True)
smoke_mat = volume_material("FireSmoke", False)
domain.data.materials.append(heat_mat)

scene.render.engine = 'CYCLES'
scene.cycles.samples = SAMPLES
scene.cycles.use_denoising = False
scene.cycles.volume_bounces = 0
scene.cycles.max_bounces = 0
scene.cycles.volume_step_rate = 1.0
scene.render.film_transparent = True
scene.render.resolution_x = TILE_W
scene.render.resolution_y = TILE_H
scene.render.resolution_percentage = 100
scene.view_settings.view_transform = 'Standard'
scene.view_settings.look = 'None'
scene.render.image_settings.file_format = 'OPEN_EXR'
scene.render.image_settings.color_mode = 'RGBA'
scene.render.image_settings.color_depth = '32'
try:
    prefs = bpy.context.preferences.addons['cycles'].preferences
    for dev_type in ('OPTIX', 'CUDA'):
        try:
            prefs.compute_device_type = dev_type
            prefs.get_devices()
            if any(d.type == dev_type for d in prefs.devices):
                for d in prefs.devices:
                    d.use = d.type == dev_type
                scene.cycles.device = 'GPU'
                log(f"Cycles on GPU ({dev_type})")
                break
        except TypeError:
            continue
except Exception as e:
    log(f"GPU setup failed, CPU render: {e}")


def load(path):
    img = bpy.data.images.load(path, check_existing=False)
    img.colorspace_settings.name = 'Non-Color'
    w, h = img.size
    px = np.empty(w * h * 4, dtype=np.float32)
    img.pixels.foreach_get(px)
    bpy.data.images.remove(img)
    return px.reshape(h, w, 4)   # rows bottom to top


def render_pass(mat, path):
    domain.data.materials[0] = mat
    scene.render.filepath = path
    bpy.ops.render.render(write_still=True)


def blackbody(t):
    """Rough fire colour for a heat value 0..1 (only for the preview picture)."""
    t = np.clip(t, 0, 1)[..., None]
    dark = np.array([0.5, 0.05, 0.0])
    mid = np.array([1.0, 0.45, 0.08])
    hot = np.array([1.0, 0.92, 0.7])
    return np.where(t < 0.5, dark + (mid - dark) * (t / 0.5), mid + (hot - mid) * ((t - 0.5) / 0.5)) * (0.4 + 2.2 * t)


# ------------------------------------------------------------------ simulate + render
os.makedirs(CACHE, exist_ok=True)
os.makedirs(RENDERS, exist_ok=True)
frames = [round(WARMUP + 1 + i * (SIM_FRAMES - WARMUP - 1) / (FRAMES - 1)) for i in range(FRAMES)]
if not PACK_ONLY:
    log(f"baking simulation: {SIM_FRAMES} frames, grid {RESOLUTION} x noise {NOISE_SCALE}")
    with bpy.context.temp_override(scene=scene, active_object=domain, object=domain, selected_objects=[domain]):
        bpy.ops.fluid.free_all()
        bpy.ops.fluid.bake_all()
    log("simulation done")
    os.makedirs(os.path.dirname(BLEND), exist_ok=True)
    bpy.ops.wm.save_as_mainfile(filepath=BLEND)

    if PREVIEW:
        frames = [WARMUP + 2, WARMUP + 12, WARMUP + 24, SIM_FRAMES]
    for i, f in enumerate(frames):
        scene.frame_set(f)
        render_pass(heat_mat, os.path.join(RENDERS, f"heat_{i:03d}.exr"))
        render_pass(smoke_mat, os.path.join(RENDERS, f"smoke_{i:03d}.exr"))
    log(f"rendered {len(frames)} frames x 2 passes")

# ------------------------------------------------------------------ pack
heats = [load(os.path.join(RENDERS, f"heat_{i:03d}.exr"))[..., 0] for i in range(len(frames))]
smokes = [load(os.path.join(RENDERS, f"smoke_{i:03d}.exr"))[..., 3] for i in range(len(frames))]
peak = float(np.percentile(np.concatenate([h[h > 0.01].ravel() for h in heats] or [np.ones(1)]), 99.5))
gain = 1.0 / max(peak, 1e-4)
log(f"heat normalised x{gain:.3f} (99.5th percentile {peak:.3f})")

if PREVIEW:
    n = len(frames)
    strip = np.zeros((TILE_H, TILE_W * n, 4), dtype=np.float32)
    for k in range(n):
        heat = np.clip(heats[k] * gain, 0, 1)
        smoke = np.clip(smokes[k], 0, 1)
        sky = np.array([0.45, 0.6, 0.75])
        col = sky * (1 - smoke[..., None]) + np.array([0.06, 0.055, 0.05]) * smoke[..., None]
        col = col + blackbody(heat) * heat[..., None]
        strip[:, k * TILE_W:(k + 1) * TILE_W, :3] = np.clip(col, 0, 1)
        strip[:, k * TILE_W:(k + 1) * TILE_W, 3] = 1
    img = bpy.data.images.new("strip", TILE_W * n, TILE_H)
    img.pixels.foreach_set(strip.ravel())
    img.filepath_raw = os.path.join(RENDERS, "preview_strip.png")
    img.file_format = 'PNG'
    img.save()
    log(f"preview written: {img.filepath_raw}")
    sys.exit(0)

aw, ah = GRID * TILE_W, GRID * TILE_H
atlas = np.zeros((ah, aw, 4), dtype=np.float32)
for i in range(FRAMES):
    gx, gy = i % GRID, i // GRID
    y0 = ah - (gy + 1) * TILE_H
    x0 = gx * TILE_W
    sl = (slice(y0, y0 + TILE_H), slice(x0, x0 + TILE_W))
    atlas[sl + (0,)] = np.clip(heats[i] * gain, 0, 1)
    atlas[sl + (1,)] = np.clip(smokes[i], 0, 1)
    atlas[sl + (3,)] = 1.0

img = bpy.data.images.new("Fire_Flipbook", aw, ah, alpha=True, float_buffer=False)
img.colorspace_settings.name = 'Non-Color'
img.pixels.foreach_set(atlas.ravel())
os.makedirs(OUT_DIR, exist_ok=True)
img.filepath_raw = os.path.join(OUT_DIR if not TEST else RENDERS, "Fire_Flipbook.png" if not TEST else "Fire_Flipbook_test.png")
img.file_format = 'PNG'
img.save()
log(f"atlas written: {img.filepath_raw} ({GRID}x{GRID} frames of {TILE_W}x{TILE_H})")
