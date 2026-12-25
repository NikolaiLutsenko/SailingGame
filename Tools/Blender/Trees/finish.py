"""#333: the baked pictures made ready for the game: the leaves' colour spread under their transparent edge (else the far mips go
grey), 1024 px. python finish.py <folder of bake_tree.py> <Resources/Trees folder>"""
import sys, glob, os, shutil, numpy as np
from PIL import Image
src, dst = sys.argv[1:3]; os.makedirs(dst, exist_ok=True)
def spread(c, solid, n=48):
    c = c.astype(np.float32); s = solid.copy()
    for _ in range(n):
        w = np.zeros(s.shape, np.float32); a = np.zeros_like(c)
        for ax in (0, 1):
            for d in (-1, 1): r = np.roll(s, d, ax); a += np.roll(c, d, ax) * r[..., None]; w += r
        f = ~s & (w > 0); c[f] = a[f] / w[f][:, None]; s |= f
    c[~s] = c[solid].mean(0); return c
for p in glob.glob(src + '/*_leaf_raw.png'):
    n = os.path.basename(p)[:-13]; a = np.array(Image.open(p).convert('RGBA')); al = a[..., 3]; solid = al > 200
    leaf = np.dstack([spread(a[..., :3], solid), al]).clip(0, 255).astype(np.uint8); Image.fromarray(leaf).save(f'{dst}/{n}_leaf.png')
    b = np.array(Image.open(f'{src}/{n}_normal_raw.png').convert('RGBA')); Image.fromarray(spread(b[..., :3], solid).clip(0, 255).astype(np.uint8)).save(f'{dst}/{n}_normal.png')
    Image.open(f'{src}/{n}_bark_raw.png').convert('RGB').save(f'{dst}/{n}_bark.png'); shutil.copy(f'{src}/{n}.bytes', dst)
    print(n, 'covered %.0f%%' % (100 * (al > 115).mean()), 'mean colour', leaf[..., :3][solid].mean(0).round())
