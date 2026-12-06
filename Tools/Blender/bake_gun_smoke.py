"""
Bakes a powder-smoke puff into a flipbook with 6-way lighting, for SailingGame's GunSmoke shader.

Run (no UI):
  blender -b --factory-startup -P Tools/Blender/bake_gun_smoke.py -- [--test] [--seed N]

What it does:
  1. Mantaflow gas simulation: a short, violent burst of smoke from a small sphere (a gun's blast seen as one puff),
     strong vorticity + high-res noise for cauliflower billows; it swells, slows and thins out.
  2. Renders every flipbook frame 6 times in Cycles, lit by one sun from the right, left, top, bottom,
     front (camera side) and back - no sky. Orthographic camera looking along +Y.
  3. Packs the frames into two atlases (straight alpha):
       GunSmoke_6way_A.png : R = lit from right (+X), G = top (+Z), B = back (behind the puff, +Y), A = opacity
       GunSmoke_6way_B.png : R = lit from left (-X),  G = bottom (-Z), B = front (camera side, -Y), A = 1
     Frame order: left to right, top to bottom.

Everything is written under E:/SailingGame (cache and renders: Blender/, not in git; atlases: Unity Assets).
"""
import math
import os
import sys
import time

import bpy
import numpy as np

ROOT = os.path.abspath(os.path.join(os.path.dirname(__file__), "..", ".."))
args = sys.argv[sys.argv.index("--") + 1:] if "--" in sys.argv else []
PREVIEW = "--preview" in args            # simulation + 4 frames lit from the top-front, side by side
TEST = "--test" in args or PREVIEW
PACK_ONLY = "--pack-only" in args          # only rebuild the atlases from existing renders
SEED = int(args[args.index("--seed") + 1]) if "--seed" in args else 1

GRID = 4 if TEST else 8                      # atlas is GRID x GRID frames
FRAMES = GRID * GRID
TILE = 128 if TEST else 256                  # pixels per frame
SIM_FRAMES = 72 if not TEST else 40          # simulated frames; the flipbook samples them evenly from FIRST_FRAME
FIRST_FRAME = 2
RESOLUTION = 64 if TEST else 112             # simulation grid (longest side)
NOISE_SCALE = 2                              # high-res noise multiplies the grid for detail
SAMPLES = 16 if TEST else 32

CACHE = os.path.join(ROOT, "Blender", "Cache", f"GunSmoke_{SEED}")
RENDERS = os.path.join(ROOT, "Blender", "Renders", f"GunSmoke_{SEED}")
OUT_DIR = os.path.join(ROOT, "SailingGame", "Assets", "_Project", "Art", "VFX")
BLEND = os.path.join(ROOT, "Blender", "GunSmoke.blend")

T0 = time.time()


def log(msg):
    print(f"[GunSmoke {time.time() - T0:6.1f}s] {msg}", flush=True)


# ------------------------------------------------------------------ scene
bpy.ops.wm.read_factory_settings(use_empty=True)
scene = bpy.context.scene
scene.frame_start = 1
scene.frame_end = SIM_FRAMES
scene.render.fps = 24

# Domain: 6 m cube, the puff is born at its centre
DOMAIN_SIZE = 6.0
bpy.ops.mesh.primitive_cube_add(size=DOMAIN_SIZE, location=(0, 0, 0))
domain = bpy.context.active_object
domain.name = "SmokeDomain"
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
ds.vorticity = 0.35                 # rolling billows
ds.alpha = 0.0                      # density does not sink or rise
ds.beta = 0.25                      # warm smoke rises a little
ds.use_dissolve_smoke = True
ds.use_dissolve_smoke_log = True
ds.dissolve_speed = 60              # thins out slowly; the game fades it the rest of the way
ds.use_noise = True
ds.noise_scale = NOISE_SCALE
ds.noise_strength = 1.4
ds.noise_pos_scale = 1.6
for side in ("front", "back", "right", "left", "top", "bottom"):
    setattr(ds, f"use_collision_border_{side}", False)   # smoke leaves the domain, never piles up on a wall

# Flow: a small sphere that blasts smoke out for a few frames, then stops
bpy.ops.mesh.primitive_uv_sphere_add(radius=0.5, location=(0, 0, -0.4), segments=24, ring_count=12)
emitter = bpy.context.active_object
emitter.name = "Blast"
fmod = emitter.modifiers.new("Fluid", 'FLUID')
fmod.fluid_type = 'FLOW'
fs = fmod.flow_settings
fs.flow_type = 'SMOKE'
fs.flow_behavior = 'INFLOW'
fs.flow_source = 'MESH'
fs.surface_distance = 0.4
fs.volume_density = 1.0
fs.density = 1.0
fs.temperature = 1.5
fs.smoke_color = (1, 1, 1)
fs.use_initial_velocity = True
fs.velocity_factor = 0.0
fs.velocity_normal = 11.0           # outward: the puff bursts open
fs.velocity_random = 5.0            # uneven burst -> lumpy cauliflower outline
fs.subframes = 2
fs.use_inflow = True
fs.keyframe_insert("use_inflow", frame=1)
fs.keyframe_insert("density", frame=1)
fs.use_inflow = False
fs.density = 0.0
fs.keyframe_insert("use_inflow", frame=7)
fs.keyframe_insert("density", frame=7)
emitter.hide_render = True

# The blast: a radial force field pushes the smoke outward for the first frames (a muzzle blast is violent and short)
bpy.ops.object.effector_add(type='FORCE', location=emitter.location)
blast = bpy.context.active_object
blast.name = "BlastForce"
blast.field.shape = 'POINT'
blast.field.flow = 0.0
blast.field.falloff_type = 'SPHERE'
blast.field.use_max_distance = True
blast.field.distance_max = 2.5
BLAST_FORCE = float(args[args.index("--force") + 1]) if "--force" in args else 22.0
for f_, s_ in ((1, BLAST_FORCE), (6, BLAST_FORCE * 0.6), (9, 0.0)):
    blast.field.strength = s_
    blast.field.keyframe_insert("strength", frame=f_)

# Randomness of the burst comes from the seed (Mantaflow's random velocity uses the frame; shift the emitter a little)
rng = np.random.default_rng(SEED)
emitter.location = (rng.uniform(-0.05, 0.05), rng.uniform(-0.05, 0.05), -0.4 + rng.uniform(-0.05, 0.05))
emitter.rotation_euler = tuple(rng.uniform(0, math.tau, 3))

# Smoke material: white, scatters light, slightly forward
mat = bpy.data.materials.new("GunSmokeVolume")
nt = mat.node_tree if mat.node_tree else None
if nt is None:
    mat.use_nodes = True
    nt = mat.node_tree
for n in list(nt.nodes):
    nt.nodes.remove(n)
vol = nt.nodes.new('ShaderNodeVolumePrincipled')
vol.inputs['Color'].default_value = (0.97, 0.97, 0.97, 1)   # white smoke: almost all light is scattered, not absorbed
vol.inputs['Density'].default_value = 5.0
vol.inputs['Anisotropy'].default_value = 0.25
outn = nt.nodes.new('ShaderNodeOutputMaterial')
nt.links.new(vol.outputs['Volume'], outn.inputs['Volume'])
domain.data.materials.append(mat)

# Camera: orthographic, looking along +Y, framing the domain
cam_data = bpy.data.cameras.new("Cam")
cam_data.type = 'ORTHO'
cam_data.ortho_scale = DOMAIN_SIZE
cam = bpy.data.objects.new("Cam", cam_data)
scene.collection.objects.link(cam)
cam.location = (0, -20, 0)
cam.rotation_euler = (math.radians(90), 0, 0)
scene.camera = cam

# Six suns: right, left, top, bottom, front (from the camera), back
LIGHTS = {
    "right":  (0, math.radians(90), 0),      # pointing -X, i.e. light coming from +X
    "left":   (0, math.radians(-90), 0),
    "top":    (0, 0, 0),                     # pointing -Z: from above
    "bottom": (math.radians(180), 0, 0),
    "front":  (math.radians(90), 0, 0),      # pointing +Y: from the camera side
    "back":   (math.radians(-90), 0, 0),
}
suns = {}
for name, rot in LIGHTS.items():
    ld = bpy.data.lights.new(name, 'SUN')
    ld.energy = 4.0
    ld.angle = math.radians(2)
    lo = bpy.data.objects.new(name, ld)
    lo.rotation_euler = rot
    scene.collection.objects.link(lo)
    suns[name] = lo

# World: black (no sky light in the maps; the game adds its own sky)
world = bpy.data.worlds.new("Black")
scene.world = world
world.color = (0, 0, 0)

# Render settings
scene.render.engine = 'CYCLES'
scene.cycles.samples = SAMPLES
scene.cycles.use_denoising = True
scene.cycles.volume_bounces = 8   # white smoke is bright only with multiple scattering
scene.cycles.max_bounces = 8
scene.cycles.volume_step_rate = 1.0
scene.render.film_transparent = True
scene.render.resolution_x = TILE
scene.render.resolution_y = TILE
scene.render.resolution_percentage = 100
scene.view_settings.view_transform = 'Standard'
scene.view_settings.look = 'None'
scene.render.image_settings.file_format = 'PNG'
scene.render.image_settings.color_mode = 'RGBA'
scene.render.image_settings.color_depth = '16'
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
except Exception as e:  # CPU is fine, only slower
    log(f"GPU setup failed, CPU render: {e}")

# ------------------------------------------------------------------ simulate
os.makedirs(CACHE, exist_ok=True)
if PACK_ONLY:
    log("pack only: skipping simulation and renders")
def simulate_and_render():
    log(f"baking simulation: {SIM_FRAMES} frames, grid {RESOLUTION} x noise {NOISE_SCALE}")
    with bpy.context.temp_override(scene=scene, active_object=domain, object=domain, selected_objects=[domain]):
        bpy.ops.fluid.free_all()
        bpy.ops.fluid.bake_all()
    log("simulation done")

    os.makedirs(os.path.dirname(BLEND), exist_ok=True)
    bpy.ops.wm.save_as_mainfile(filepath=BLEND)

    # ------------------------------------------------------------------ render
    os.makedirs(RENDERS, exist_ok=True)
    if PREVIEW:
        for n2, lo in suns.items():
            lo.hide_render = n2 not in ("top", "front")
        shots = [3, SIM_FRAMES // 4, SIM_FRAMES // 2, SIM_FRAMES]
        strip = np.zeros((TILE, TILE * len(shots), 4), dtype=np.float32)
        for k, f in enumerate(shots):
            scene.frame_set(f)
            path = os.path.join(RENDERS, f"preview_{k}.png")
            scene.render.filepath = path
            bpy.ops.render.render(write_still=True)
            img = bpy.data.images.load(path, check_existing=False)
            px = np.empty(TILE * TILE * 4, dtype=np.float32)
            img.pixels.foreach_get(px)
            px = px.reshape(TILE, TILE, 4)
            a = px[..., 3:4]
            strip[:, k * TILE:(k + 1) * TILE, :3] = px[..., :3] * a + 0.3 * (1 - a)   # over mid grey
            strip[:, k * TILE:(k + 1) * TILE, 3] = 1
        img = bpy.data.images.new("strip", TILE * len(shots), TILE)
        img.pixels.foreach_set(strip.ravel())
        img.filepath_raw = os.path.join(RENDERS, "preview_strip.png")
        img.file_format = 'PNG'
        img.save()
        log(f"preview written (frames {shots})")
        sys.exit(0)

    frames = [round(FIRST_FRAME + i * (SIM_FRAMES - FIRST_FRAME) / (FRAMES - 1)) for i in range(FRAMES)]
    for name in LIGHTS:
        for n2, lo in suns.items():
            lo.hide_render = n2 != name
        for i, f in enumerate(frames):
            scene.frame_set(f)
            scene.render.filepath = os.path.join(RENDERS, f"{name}_{i:03d}.png")
            bpy.ops.render.render(write_still=True)
        log(f"rendered '{name}' ({FRAMES} frames)")




if not PACK_ONLY:
    simulate_and_render()

# ------------------------------------------------------------------ pack atlases
def load(path):
    img = bpy.data.images.load(path, check_existing=False)
    img.colorspace_settings.name = 'sRGB'
    w, h = img.size
    px = np.empty(w * h * 4, dtype=np.float32)
    img.pixels.foreach_get(px)
    bpy.data.images.remove(img)
    return px.reshape(h, w, 4)   # rows bottom to top


size = GRID * TILE
atlas_a = np.zeros((size, size, 4), dtype=np.float32)
atlas_b = np.zeros((size, size, 4), dtype=np.float32)
for i in range(FRAMES):
    gx, gy = i % GRID, i // GRID
    # pixel rows run bottom-to-top: frame 0 goes to the top-left tile
    y0 = size - (gy + 1) * TILE
    x0 = gx * TILE
    tiles = {name: load(os.path.join(RENDERS, f"{name}_{i:03d}.png")) for name in LIGHTS}
    alpha = tiles["front"][..., 3]
    for name in LIGHTS:
        tiles[name] = tiles[name][..., 0]    # grey: one channel is enough
    sl = (slice(y0, y0 + TILE), slice(x0, x0 + TILE))
    atlas_a[sl + (0,)] = tiles["right"]
    atlas_a[sl + (1,)] = tiles["top"]
    atlas_a[sl + (2,)] = tiles["back"]
    atlas_a[sl + (3,)] = alpha
    atlas_b[sl + (0,)] = tiles["left"]
    atlas_b[sl + (1,)] = tiles["bottom"]
    atlas_b[sl + (2,)] = tiles["front"]
    atlas_b[sl + (3,)] = 1.0


# Use the whole 8-bit range: the brightest lit smoke (99.7th percentile over all six maps) becomes 0.95.
# The renders are relative anyway; the game sets the sun's strength (GunSmoke shader: _SunScale).
lit = np.concatenate([atlas_a[..., :3][atlas_a[..., 3] > 0.05], atlas_b[..., :3][atlas_a[..., 3] > 0.05]])
peak = float(np.percentile(lit, 99.7)) if lit.size else 1.0
gain = 0.95 / max(peak, 1e-3)
atlas_a[..., :3] *= gain
atlas_b[..., :3] *= gain
log(f"light maps brightened x{gain:.2f}")


def save(arr, path):
    img = bpy.data.images.new(os.path.basename(path), size, size, alpha=True, float_buffer=False)
    img.colorspace_settings.name = 'sRGB'
    img.pixels.foreach_set(np.clip(arr, 0, 1).ravel())
    img.filepath_raw = path
    img.file_format = 'PNG'
    img.save()


os.makedirs(OUT_DIR, exist_ok=True)
suffix = "_test" if TEST else ""
save(atlas_a, os.path.join(OUT_DIR if not TEST else RENDERS, f"GunSmoke_6way_A{suffix}.png"))
save(atlas_b, os.path.join(OUT_DIR if not TEST else RENDERS, f"GunSmoke_6way_B{suffix}.png"))
log(f"atlases written ({GRID}x{GRID} frames of {TILE}px)")
