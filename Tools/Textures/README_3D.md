# Картинка → 3D і рельєф у локальному ComfyUI (різьблення й фігури кораблів)

Прототип: issue #111. Скрипт: `Tools/Textures/image_to_3d.py`. Генерація займає GPU: працювати під замком `comfy`, якщо
паралельно працюють інші агенти.

## Що встановлено

Окремих custom nodes **не треба**: у ComfyUI 0.40 (Comfy Desktop) вузли Hunyuan3D 2.1, TRELLIS.2, Depth Anything 3,
BiRefNet і обробка мешів (remesh, decimate, UV, bake) уже є в ядрі. Потрібні лише ваги. Перезапуск ComfyUI не потрібен:
нові файли моделей видно одразу.

Теки моделей — спільні для Comfy Desktop (`<ComfyUI-Shared>/models/…`; шлях — у `extra-model-paths` інстансу Comfy
Desktop, рядок `base_path`). Усі ваги — з офіційних репозиторіїв Comfy-Org на Hugging Face:

| Файл | Тека | Розмір | Звідки |
|---|---|---|---|
| `hunyuan_3d_v2.1.safetensors` | `checkpoints/` | 7.4 GB | `Comfy-Org/hunyuan3D_2.1_repackaged` |
| `trellis_2_int8_convrot.safetensors` | `diffusion_models/` | 5.3 GB | `Comfy-Org/TRELLIS.2` (`diffusion_models/`) |
| `trellis_2_shape_vae_bf16.safetensors` | `vae/` | 1.1 GB | `Comfy-Org/Pixal3D` (`vae/`) |
| `trellis_2_texture_vae_bf16.safetensors` | `vae/` | 0.95 GB | `Comfy-Org/Pixal3D` (`vae/`) |
| `dino_v3_L_naf_fp32.safetensors` | `clip_vision/` | 1.2 GB | `Comfy-Org/Pixal3D` (`clip_vision/`) |
| `birefnet.safetensors` | `background_removal/` | 0.44 GB | `Comfy-Org/BiRefNet` |
| `depth_anything_3_mono_large.safetensors` | `geometry_estimation/` | 1.3 GB | `Comfy-Org/Depth-Anything-3` |

Разом ≈ 17.7 GB. Завантаження (приклад; `<M>` — тека моделей):

```sh
curl -L -o <M>/checkpoints/hunyuan_3d_v2.1.safetensors https://huggingface.co/Comfy-Org/hunyuan3D_2.1_repackaged/resolve/main/hunyuan_3d_v2.1.safetensors
curl -L -o <M>/diffusion_models/trellis_2_int8_convrot.safetensors https://huggingface.co/Comfy-Org/TRELLIS.2/resolve/main/diffusion_models/trellis_2_int8_convrot.safetensors
curl -L -o <M>/vae/trellis_2_shape_vae_bf16.safetensors https://huggingface.co/Comfy-Org/Pixal3D/resolve/main/vae/trellis_2_shape_vae_bf16.safetensors
curl -L -o <M>/vae/trellis_2_texture_vae_bf16.safetensors https://huggingface.co/Comfy-Org/Pixal3D/resolve/main/vae/trellis_2_texture_vae_bf16.safetensors
curl -L -o <M>/clip_vision/dino_v3_L_naf_fp32.safetensors https://huggingface.co/Comfy-Org/Pixal3D/resolve/main/clip_vision/dino_v3_L_naf_fp32.safetensors
curl -L -o <M>/background_removal/birefnet.safetensors https://huggingface.co/Comfy-Org/BiRefNet/resolve/main/background_removal/birefnet.safetensors
curl -L -o <M>/geometry_estimation/depth_anything_3_mono_large.safetensors https://huggingface.co/Comfy-Org/Depth-Anything-3/resolve/main/geometry_estimation/depth_anything_3_mono_large.safetensors
```

Графи в скрипті повторюють шаблони ComfyUI `3d_hunyuan3d-v2.1`, `3d_pixal3d_trellis2_image_to_model` (перемикач на
TRELLIS.2) і `utility_depth_anything3_image_depth_estimation`. Динамічні входи (`mode`, `sign_mode`, `placement_mode`) в API
передаються плоскими ключами: `"sign_mode": "udf", "sign_mode.qef": false`.

## Як користуватись

```sh
# 1. концепт: один об'єкт на білому тлі, вид спереду / 3/4 (Flux dev)
python Tools/Textures/image_to_3d.py flux "<prompt>" concept.png --seed 22 [--w 1536 --h 768]
# 2a. фігура з кольором (TRELLIS.2): fig.glb (~300k, текстура — джерело запікання) + fig_lo.glb (ігровий меш з UV)
python Tools/Textures/image_to_3d.py trellis concept.png fig.glb --seed 42 --lo 15000
# 2b. лише форма, без кольору (Hunyuan3D 2.1), щільний меш ~0.5–1.3M
python Tools/Textures/image_to_3d.py mesh concept.png fig_shape.glb
# 3. рельєф: карта висот з картинки фризу (Depth Anything 3), білий = виступає
python Tools/Textures/image_to_3d.py depth frieze.png frieze_height.png --res 1792
```

Далі в Blender: на `_lo` запекти з високого меша base colour, metallic, roughness (через EMIT) і нормалі (selected-to-active).
Зразок — прототип `ShipProjects/HMS_Victory/Renders/ornament_proto/` (скрипт збирання описано в issue #111).

## Числа (RTX 5090, 32 GB)

| Крок | Час | VRAM (пік, уся карта) |
|---|---|---|
| Flux, концепт 1024² | 9–16 s | ~14 GB |
| BiRefNet | < 2 s | — |
| Hunyuan3D 2.1, форма (octree 384, 50 кроків) | 45–72 s | ~20.5 GB |
| TRELLIS.2, форма + PBR (1536, 300k, текстура 2K) + ігровий меш `--lo` | 30–60 s | 12–17.6 GB |
| Depth Anything 3, 1792 px | ~8 s | — |

## Підводні камені

- **Тло.** Без вирізання (BiRefNet) сіре чи градієнтне тло Hunyuan робить стіною за фігурою.
- **TRELLIS ділить вершини по швах UV.** Якщо децимувати його 300k-меш у Blender, кожен острів UV стискається окремо
  (уламки, плями з полів текстури). Тому ігровий меш робиться в ComfyUI окремою гілкою (`--lo`: remesh 256 → QEM → свої
  UV), а колір запікається з високого меша.
- **Текстура TRELLIS прямо на низькому меші** (`--faces 15000` без `--lo`) дає сірі дірки: низька поверхня відходить
  від вокселів кольору. Запікати в Blender.
- **Нормалі з іншого прогону не годяться**: навіть з тим самим сідом форма трохи інша (розміри на ~3 %), карта нормалей
  дає плями. Високий і низький меші — з одного прогону.
- **`midpoint`-децимація до кількох тисяч трикутників ламає тонкі фігури** (від драпіровки лишаються шматки) — для
  малих бюджетів QEM після грубого remesh.
- **Пам'ять.** Гілка `--lo` бере 300k-меш, а не сирий меш форми (мільйони трикутників): з сирого remesh упирався в
  32 GB і висів у спільній пам'яті. Після OOM допомагає `POST /free` (`{"unload_models": true, "free_memory": true}`).
- **Геральдика й дрібні написи** губляться: воксельна текстура TRELLIS (~1536³) не тримає левів на щиті 0.6 м. Дрібну
  геральдику краще класти деколлю чи окремою текстурою щита.
