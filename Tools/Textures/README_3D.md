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
- **Чорні плями на фігурі** — це поля UV (чорне тло між островами): у текстури TRELLIS відступ лише 1 px, а запікання
  без заповнення лишає чорне довкола островів; білінійна вибірка й міп-рівні тягнуть його на шви. Лік: перед запіканням
  заповнити поля текстури високого меша, після запікання — поля низького (pull-push з сусідніх texel'ів, `margin 0`),
  cage 0.02 і промінь 0.06 від розміру фігури. Код: `pushpull()` / `import_bake()` у `Tools/Textures/ornaments/lib_r3.py`.
- **Фігура не може стояти «у корпусі»:** ставити на консоль, нахиляти разом з нахилом корми (Victory: 0.275 м назад
  на 1 м угору), перевіряти променями, що борт за фігурою не виступає (поручні балконів), і відсувати на запас.

## Харнес апруву (рішення користувача 2026-12-12, `.claude/rules/ships.md` → «Прикраси»)

Кожна прикраса проходить ворота; далі наступного кроку без відповіді користувача не йти.

1. **Концепт.** 3–4 варіанти Flux (секунди) на одному аркуші з великими номерами й підписами (сід, промпт).
   Аркуш — `<прототип>/round<N>/sheet_<прикраса>.png`, відкрити користувачеві. Відповідь — номер або що змінити.
   Окремо — для складних груп: кожну фігуру своїм концептом (лев, єдиноріг, щит), а не групою (у групі модель
   змішує ознаки: лев отримує ріг).
2. **3D.** Лише обраний концепт: 2–3 сіди TRELLIS.2 (`--lo` під бюджет), чисте запікання (див. «Чорні плями»),
   постановка на корабель, ті самі ракурси (близько, обличчя, ігрова камера) — аркуш з номерами сідів.
3. **Фарбування.** Розписана чи «під різьбу» (позолота / слонова кістка) — обидва, якщо не очевидно.
4. **Геральдика й написи** — текстурою/деколлю (не з TRELLIS): варіанти (емаль / різьба з позолотою) на аркуші.
5. **Що ШІ не вміє:** архітектура корми (кути, пілястри, обрамлення транця) — концепти Flux «жахливі» (вердикт
   користувача 2026-12-13). Це робить генератор процедурно; ШІ — лише окремі скульптури.
6. **Після апруву** — записати сюди фінальні сіди, промпти, масштаб, точку кріплення й трикутники; лише тоді
   переносити на інші кораблі.

Чекліст якості на кожен 3D-аркуш: обличчя читаються (окремий ракурс), нема чорних плям і швів, геральдика правильна
(1801–1816: Англія ×2, Шотландія, Ірландія, ганноверський щиток), фігура не врізана в корпус, бюджет (фігура ≤ 15k,
корма ≤ 40k LOD0), LOD1 є.

## Апрувлений рецепт: носова фігура HMS Victory (2026-12-13, «топ, апрувлю»)

Результат: `ShipProjects/HMS_Victory/Renders/ornament_proto/round3/approved/figurehead/` (`Victory_Figurehead.glb`
LOD0 14 764 тр., `_LOD1.glb` 3 986 тр., текстури 2K: basecolor з гербом, metallic, roughness, normal; `figurehead.json`).

1. **Концепт Flux** (`image_to_3d.py flux … --seed 66`, 1024²): «18th century baroque ship figurehead carving, a royal
   coat of arms shield under a large gilded royal crown with red velvet cap, two cute chubby baby cherubs with small
   golden wings standing on scroll brackets either side holding the shield, cherubs turned toward the viewer,
   front-facing sweet faces with large clear blue eyes, small noses, gentle smiles, rosy cheeks, light brown curly hair,
   naturalistic painted warm flesh-coloured skin, small red and blue painted sashes, glossy painted carved wood, crisp
   clean carving, front view, full object, isolated on pure white background, museum studio photo».
2. **3D:** `image_to_3d.py trellis fig_paint_s66.png fig66_t1234.glb --seed 1234 --lo 15000` (≈54 s).
3. **Масштаб і кріплення:** висота 3.1 м (за висотою bbox), початок — низ-центр-зад, перед −Y; на Victory
   `T(0, −33.55, 7.55) · RotX(−17°)` (голова форштевня, нахил уперед разом із ним).
4. **Запікання** (Blender, Cycles GPU, 1 семпл, 2048²): base colour / metallic / roughness через EMIT, normal —
   selected-to-active; cage 0.02 і промінь 0.06 від найбільшого розміру; `margin 0`. До запікання поля UV текстури
   TRELLIS заповнити pull-push (чорні texel'і = поле), після — поля низького меша так само. Чорних плям нема.
5. **Герб** (варіант A «емаль», `round2/heraldry_A_enamel.png`, Wikimedia Commons PD, 1801–1816): площина щита — мода
   глибини по центру (y ≈ −0.963 у кадрі фігури); опуклість TRELLIS у центрі щита (|x| < 0.13, z 1.10–1.62)
   вдавлено в площину; герб — у прямокутнику x −0.39…0.41, z 1.08…2.02 (нижче коронного обруча z 2.05), поле щита
   нижче — малинове (0.32, 0.03, 0.04); маска: глибина [y0−0.045, y0+0.10], нормаль до глядача, не шкіра (HSV:
   hue 0.03–0.10, sat 0.25–0.78, val > 0.2). Герб запікається В текстуру кольору (EMIT, self-bake), без декалі в грі.
6. **LOD1:** Decimate 0.27 від ігрового меша (його власні UV лишаються).
7. **У гру** (2026-12-15, `MECHANICS.md` → M13.12): меш без текстур — `ShipProjects/HMS_Victory/Data/figurehead/`; текстури
   `Victory_Figurehead_baseColor / _normal / _mask.png` (mask: R металевість, G = 1 − шорсткість) — у `Art/Ships/HMSVictory/textures`;
   місце — `figure_model` у `make_params.py`. Спрощені копії Unity робить сама (`ShipLodRemesh`), LOD1 з п. 6 не потрібен.
   Метал у матеріалі × 0.45: повний у тіні чорний, хоч рендер Blender гарний — **дивитись у грі, і в тіні, і на сонці**.
Скрипти прототипу (issue #111): `Tools/Textures/ornaments/` — `fig_r3.py` (запікання й герб), `lib_r3.py` (спільне, його
підвантажує `fig_r3.py`), `export_fig.py` (LOD1 і `.glb`). Запускати в Blender. Вхідні меші, герб і сцена лежать у
`ShipProjects/HMS_Victory/Renders/ornament_proto/` — лише на диску, не в git; решта пробних скриптів — там само в `scripts/`.
