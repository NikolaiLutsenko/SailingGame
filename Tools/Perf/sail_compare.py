"""The sails' script run (PerfSweep.SailScript, -sailScript, #265) before and after: medians by phase over the runs.
python Tools/Perf/sail_compare.py before1.log [before2.log ...] -- after1.log [after2.log ...]
One log alone: the table of that run (medians over its runs of one)."""
import re, sys, statistics

PHASES = ['base', 'furl', 'set', 'holes', 'break', 'repair', 'base2']
KEYS = ['Sails', 'Sails.Frames', 'Sails.Push', 'Sails.Upload', 'Sails.Wait', 'Sails.Shown', 'Sails.Wind',
        'Sails.Springs', 'Sails.Yards', 'SailRopes', 'SailCrews', 'SailShadow']
LINE = re.compile(r'\[script (\w+)\]')

def read(path):
    """phase -> {key: value} of one run (the last line of a phase wins: a run is one pass)."""
    out = {}
    for line in open(path, encoding='utf-8', errors='replace'):
        m = LINE.search(line)
        if not m or ' ours ' not in line:
            continue
        ours = line.split(' ours ', 1)[1].split(' ms/frame', 1)[0].split()
        v = {ours[i]: float(ours[i + 1]) for i in range(0, len(ours) - 1, 2)}
        for tag, pat in (('main', r'cpu main ([\d.]+)'), ('frame', r'frame avg ([\d.]+)')):
            g = re.search(pat, line)
            if g:
                v[tag] = float(g.group(1))
        # what the sails cost on the main thread: the four timers (Frames, Push, Upload and the rest are inside Sails)
        v['total'] = v.get('Sails', 0) + v.get('SailRopes', 0) + v.get('SailCrews', 0) + v.get('SailShadow', 0)
        out[m.group(1)] = v
    return out

def medians(paths):
    runs = [read(p) for p in paths]
    res = {}
    for ph in PHASES:
        have = [r[ph] for r in runs if ph in r]
        if have:
            res[ph] = {k: statistics.median(h.get(k, 0.0) for h in have) for k in KEYS + ['total', 'main', 'frame']}
            res[ph]['n'] = len(have)
    return res

args = sys.argv[1:]
if '--' in args:
    cut = args.index('--')
    before, after = medians(args[:cut]), medians(args[cut + 1:])
else:
    before, after = medians(args), None

for ph in PHASES:
    if ph not in before:
        continue
    b = before[ph]
    print(f"\n{ph}  (runs: {b['n']}{', ' + str(after[ph]['n']) if after and ph in after else ''})")
    for k in ['total'] + KEYS + ['main', 'frame']:
        if after and ph in after:
            a = after[ph][k]
            d = f"{(a - b[k]) / b[k] * 100:+.0f}%" if b[k] > 0.005 else ''
            print(f"  {k:<14}{b[k]:7.3f} -> {a:7.3f} ms  {d}")
        elif b[k] > 0:
            print(f"  {k:<14}{b[k]:7.3f} ms")
