"""Two files of CrewCheck.Run (Editor/CrewCheck.cs) compared: did cheaper code leave every bone, shadow and staff in its place?
python Tools/Perf/crew_compare.py before.bin after.bin"""
import sys, struct, collections
import numpy as np

def read(path):
    d = open(path, 'rb').read(); i = 0
    while i < len(d):
        n = shift = 0
        while True:
            b = d[i]; i += 1; n |= (b & 127) << shift; shift += 7
            if b < 128: break
        name = d[i:i + n].decode(); i += n
        c, = struct.unpack_from('<i', d, i); i += 4
        yield name, np.frombuffer(d, '<f4', c, i); i += 4 * c

worst = collections.defaultdict(lambda: [0, 0.0, 0.0, ''])   # records, mm, degrees, where
lost = 0
a, b = list(read(sys.argv[1])), list(read(sys.argv[2]))
print(len(a), 'records before,', len(b), 'after')
for (na, x), (nb, y) in zip(a, b):
    if na != nb or len(x) != len(y): lost += 1; print('DIFFERENT RECORD', na, len(x), nb, len(y)) if lost < 10 else None; continue
    ship, far, t, who, what = na.split('|')
    kind = who.split()[0] if what != 'bones' else 'helmsman' if 'helmsman' in who else who.split()[0]
    w = worst[(what, kind, far)]; w[0] += 1
    if not len(x): continue
    deg = 0.0
    if what == 'bones':
        x, y = x.reshape(-1, 7).astype('f8'), y.reshape(-1, 7).astype('f8')
        mm = np.linalg.norm(x[:, :3] - y[:, :3], axis=1).max() * 1000
        p, q = x[:, 3:] / np.linalg.norm(x[:, 3:], axis=1)[:, None], y[:, 3:] / np.linalg.norm(y[:, 3:], axis=1)[:, None]
        deg = np.degrees(4 * np.arcsin(np.minimum(np.minimum(np.linalg.norm(p - q, axis=1), np.linalg.norm(p + q, axis=1)) / 2, 1))).max()
    else: mm = np.abs(x - y).max() * 1000
    if not np.isfinite(mm): mm = 1e9
    if mm > w[1]: w[1] = mm; w[3] = na
    w[2] = max(w[2], deg)
for k, w in sorted(worst.items()): print(f'{k[0]:7} {k[1]:10} {k[2]:>4} m: {w[0]:6} records, worst {w[1]:9.4f} mm, {w[2]:8.4f} deg  {w[3]}')
sys.exit(1 if lost or len(a) != len(b) else 0)
