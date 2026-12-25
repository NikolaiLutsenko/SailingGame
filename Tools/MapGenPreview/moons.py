"""The moon of the career's weather dial (MECHANICS.md M22.12): the user's sheet of six moons and the sleeping one into Moons.png,
   python moons.py sheet.png sleeping.png
Six pictures one over another, by the moon's age: new, young crescent, first quarter, full, last quarter, old crescent.
r: ink (white paper = 1), g: the body; the circle of every phase is in the same place. The sheet's gibbous one is not used (the user)."""
import sys
from pathlib import Path
import numpy as np
from PIL import Image, ImageDraw, ImageFilter

CELL, R = 320, 152   # px: a picture's side, the moon's radius in it
OUT = Path(__file__).resolve().parents[2] / 'SailingGame/Assets/_Project/Art/CareerDial/Resources/CareerDial/Moons.png'

def body(grey, seed=(0, 0)):
    """What the white outside does not reach."""
    wall = Image.fromarray(((grey < 150) * 255).astype('uint8'))
    room = Image.new('L', (wall.width + 2, wall.height + 2)); room.paste(wall, (1, 1))
    ImageDraw.floodfill(room, seed, 128)
    return np.asarray(room)[1:-1, 1:-1] != 128

def cell(grey, cx, cy, r):
    """The picture with its circle (cx, cy, r) in the middle, at the cell's size."""
    k = r / R; half = CELL / 2 * k
    box = tuple(round(v) for v in (cx - half, cy - half, cx + half, cy + half))
    big = Image.new('L', (box[2] - box[0], box[3] - box[1]), 255)
    big.paste(Image.fromarray(grey), (-box[0], -box[1]))
    g = np.asarray(big)
    solid = Image.fromarray((body(g) * 255).astype('uint8')).resize((CELL, CELL), Image.LANCZOS)
    ink = Image.fromarray((255 - np.clip((235. - g) / 195., 0, 1) * 255).astype('uint8')).resize((CELL, CELL), Image.LANCZOS)
    return np.dstack([np.asarray(ink), np.asarray(solid)])

sheet, asleep = (np.asarray(Image.open(p).convert('L')) for p in sys.argv[1:3])

def part(col, row):
    h, w = sheet.shape
    g = sheet[row * h // 2:(row + 1) * h // 2, col * w // 3:(col + 1) * w // 3]
    ys, xs = np.where(body(g) & (np.asarray(Image.fromarray(g).filter(ImageFilter.MedianFilter(3))) < 150))
    return g, xs.min(), xs.max(), ys.min(), ys.max()

def moon(col, row, lit):
    """lit: the side with the round edge, 1 right, -1 left, 0 both."""
    g, x0, x1, y0, y1 = part(col, row)
    r = (y1 - y0 + 1) / 2
    cx = (x0 + x1) / 2 if lit == 0 else x1 - r if lit > 0 else x0 + r
    print(col, row, 'r', r, 'centre', cx, (y0 + y1) / 2)
    return cell(g, cx, (y0 + y1) / 2, r)

ys, xs = np.where(asleep < 110)
new = cell(asleep, (xs.min() + xs.max()) / 2, (ys.min() + ys.max()) / 2, (ys.max() - ys.min() + 1) / 2)
stack = np.vstack([new, moon(0, 0, 1), moon(1, 0, 1), moon(0, 1, 0), moon(1, 1, -1), moon(2, 1, -1)])
Image.fromarray(np.dstack([stack, np.zeros(stack.shape[:2], 'uint8')])).save(OUT)
print(OUT, stack.shape)
