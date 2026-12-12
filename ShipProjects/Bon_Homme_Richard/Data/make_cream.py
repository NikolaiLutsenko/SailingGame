"""BHR_Cream (white strake along the 12-pdr ports, reference painting 2026-12-12): BHR_Ivory re-tinted to a dull lead
white, linear luminance ~0.33 (Unity bleaches bright paint under the noon sun, MECHANICS.md M14.11), normal map copied.
python ShipProjects/Bon_Homme_Richard/Data/make_cream.py"""
import os, shutil
import numpy as np
from PIL import Image
T = os.path.join(os.path.dirname(os.path.abspath(__file__)), "../../../SailingGame/Assets/_Project/Art/Ships/BonHommeRichard/textures")
a = np.asarray(Image.open(os.path.join(T, "BHR_Ivory_baseColor.png")).convert("RGB"), dtype=np.float64) / 255
lin = np.where(a <= 0.04045, a / 12.92, ((a + 0.055) / 1.055) ** 2.4)
# lead white with a touch of cream: per channel so the mean comes to ~(0.36, 0.34, 0.28) linear
lin = lin * np.array([0.437, 0.433, 0.468])
s = np.where(lin <= 0.0031308, lin * 12.92, 1.055 * np.power(np.clip(lin, 0, 1), 1 / 2.4) - 0.055)
Image.fromarray((np.clip(s, 0, 1) * 255 + 0.5).astype(np.uint8)).save(os.path.join(T, "BHR_Cream_baseColor.png"))
shutil.copyfile(os.path.join(T, "BHR_Ivory_normal.png"), os.path.join(T, "BHR_Cream_normal.png"))
m = lin.reshape(-1, 3).mean(0); print("BHR_Cream linear", m.round(3), "lum", round(float(m @ [0.2126, 0.7152, 0.0722]), 3))
