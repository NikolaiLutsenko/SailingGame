"""Engravings for the career's paper map (MECHANICS.md M22.7), black lines on white, into the game's files:
   python engraving.py picture.png Serpent                      one picture
   python engraving.py sheet.png A B C D E F                    a sheet of six, 3 x 2: their names by rows
int32 width, int32 height, then a byte a pixel, row 0 = bottom: 0 = outside the drawing, 1..255 = its paper..its ink."""
import struct, sys
from pathlib import Path
import numpy as np
from PIL import Image, ImageDraw, ImageFilter

SIDE = 1640   # px: the closest zoom shows the largest at its own size
OUT = Path(__file__).resolve().parents[2] / 'SailingGame/Assets/_Project/Art/CareerDial/Resources/CareerChart'

def save(im, name):
    a = np.asarray(im)
    ys, xs = np.where(a < 140)
    im = im.crop((max(0, xs.min() - 4), max(0, ys.min() - 4), min(im.width, xs.max() + 5), min(im.height, ys.max() + 5)))
    k = SIDE / max(im.size)
    if k < 1: im = im.resize((round(im.width * k), round(im.height * k)), Image.LANCZOS)
    ink = np.clip((225. - np.asarray(im)) / 185., 0, 1)   # the white's grain goes, the thin lines stay
    # the outside: what the white reaches from the edges, the gaps of the thin lines closed first
    wall = Image.fromarray(((ink > .25) * 255).astype('uint8')).filter(ImageFilter.MaxFilter(7))
    room = Image.new('L', (im.width + 2, im.height + 2)); room.paste(wall, (1, 1))
    ImageDraw.floodfill(room, (0, 0), 128)
    out = Image.fromarray(((np.asarray(room)[1:-1, 1:-1] == 128) * 255).astype('uint8')).filter(ImageFilter.MaxFilter(7))
    v = np.where((np.asarray(out) == 0) | (ink > .06), 1 + np.round(ink * 254), 0).astype('uint8')
    (OUT / f'{name}.bytes').write_bytes(struct.pack('<ii', im.width, im.height) + v[::-1].tobytes())
    print(name, im.size)

def gaps(line, n):
    """The middles of the n widest empty runs inside."""
    on = np.where(line)[0]
    runs = sorted(((b - a, (a + b) // 2) for a, b in zip(on, on[1:]) if b - a > 1), reverse=True)[:n]
    return sorted(m for _, m in runs)

im = Image.open(sys.argv[1]).convert('L')
names = sys.argv[2:]
if len(names) == 1: save(im, names[0])
else:
    ink = np.asarray(im) < 140
    y, = gaps(ink.any(axis=1), 1)
    for r, (top, low) in enumerate(((0, y), (y, im.height))):
        xs = [0, *gaps(ink[top:low].any(axis=0), 2), im.width]
        for c in range(3): save(im.crop((xs[c], top, xs[c + 1], low)), names[r * 3 + c])
