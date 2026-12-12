"""Cloud bench report (issue #58): reads <run>/*.perf.log written by cloudbench.ps1, writes <run>/report.txt.

Per launch (scene x cloud seed): the full scene's GPU frame and the GPU time of every clouds / rain / sun shafts pass
(dev build), then each sweep step: what turning that part off saves = the mean of the full windows on both sides
minus the step's window (frame GPU, and the clouds / rain sums of the pass timers)."""
import re
import sys
from pathlib import Path

LINE = re.compile(r'\[sweep (.+?)\] (.*)')
FRAME = re.compile(r'\| cpu main [\d.]+ render [\d.]+ gpu ([\d.]+) ms')
PASS = re.compile(r'gpu ((?:Clouds|Rain|Sun Shafts|Snowflakes)[A-Za-z ]*?) (-?[\d.]+)(?= |$)')
GROUP = re.compile(r'gpu (clouds|rain|shafts)( max)? (-?[\d.]+)')
STATE = re.compile(r'(cloud cover|storms|storm size|anvils) ([\d.]+)')


def parse(path):
    rows = []
    lines = path.read_text(encoding='utf-8', errors='replace').splitlines()
    # only the last sweep in the file (a log carried over from earlier launches holds theirs too)
    starts = [i for i, l in enumerate(lines) if '=== sweep start' in l]
    for line in lines[starts[-1] if starts else 0:]:
        m = LINE.search(line)
        if not m:
            continue
        tag, rest = m.group(1), m.group(2)
        f = FRAME.search(rest)
        row = {'tag': tag, 'frame': float(f.group(1)) if f else float('nan'), 'pass': {}, 'group': {}, 'max': {}, 'state': {}}
        for name, v in PASS.findall(rest):
            row['pass'][name] = float(v)
        for g, mx, v in GROUP.findall(rest):
            (row['max'] if mx else row['group'])[g] = float(v)
        for k, v in STATE.findall(rest):
            row['state'][k] = float(v)
        rows.append(row)
    return rows


def mean(xs):
    xs = [x for x in xs if x == x]
    return sum(xs) / len(xs) if xs else float('nan')


def report(path):
    rows = parse(path)
    full = [r for r in rows if r['tag'] == 'full']
    if not full:
        return None, f'{path.stem}: no sweep lines\n'
    out = []
    st = full[0]['state']
    out.append(f"== {path.name.replace('.perf.log', '')}  cover {st.get('cloud cover', 0):.2f} storms {st.get('storms', 0):.1f} "
               f"size {st.get('storm size', 0):.2f} anvils {st.get('anvils', 0):.1f}")
    gfull = {g: mean([r['group'].get(g, float('nan')) for r in full]) for g in ('clouds', 'rain', 'shafts')}
    gmax = {g: max([r['max'].get(g, 0.0) for r in full] or [0.0]) for g in ('clouds', 'rain', 'shafts')}
    out.append(f"   full: frame GPU {mean([r['frame'] for r in full]):6.2f} ms | clouds {gfull['clouds']:.2f} (max {gmax['clouds']:.2f}) "
               f"rain {gfull['rain']:.2f} (max {gmax['rain']:.2f}) shafts {gfull['shafts']:.2f}")
    names = sorted({n for r in full for n in r['pass']})
    for n in names:
        v = mean([r['pass'].get(n, float('nan')) for r in full])
        if v >= 0.005:
            out.append(f"      {n:<34} {v:6.2f}")
    out.append(f"   {'step off':<20} {'Δframe':>8} {'Δclouds':>8} {'Δrain':>8}   (ms saved)")
    steps = {}
    for i, r in enumerate(rows):
        if r['tag'] == 'full':
            continue
        before = next((rows[j] for j in range(i - 1, -1, -1) if rows[j]['tag'] == 'full'), None)
        after = next((rows[j] for j in range(i + 1, len(rows)) if rows[j]['tag'] == 'full'), None)
        ref = [x for x in (before, after) if x]
        name = r['tag'].removesuffix(' off')
        d = {
            'frame': mean([x['frame'] for x in ref]) - r['frame'],
            'clouds': mean([x['group'].get('clouds', float('nan')) for x in ref]) - r['group'].get('clouds', float('nan')),
            'rain': mean([x['group'].get('rain', float('nan')) for x in ref]) - r['group'].get('rain', float('nan')),
        }
        steps[name] = d
        out.append(f"   {name:<20} {d['frame']:8.2f} {d['clouds']:8.2f} {d['rain']:8.2f}")
    summary = {'frame': mean([r['frame'] for r in full]), **gfull, 'clouds max': gmax['clouds'], 'steps': steps}
    return summary, '\n'.join(out) + '\n'


def main():
    sys.stdout.reconfigure(encoding='utf-8')
    run = Path(sys.argv[1])
    logs = sorted(run.glob('*.perf.log'))
    text, sums = [], {}
    for p in logs:
        s, t = report(p)
        text.append(t)
        if s:
            sums[p.name.replace('.perf.log', '')] = s
    if sums:
        text.append('== summary (full scene, ms)')
        text.append(f"   {'run':<16} {'frame':>7} {'clouds':>7} {'max':>7} {'rain':>7} {'shafts':>7}")
        for k, s in sums.items():
            text.append(f"   {k:<16} {s['frame']:7.2f} {s['clouds']:7.2f} {s['clouds max']:7.2f} {s['rain']:7.2f} {s['shafts']:7.2f}")
        names = []
        for s in sums.values():
            names += [n for n in s['steps'] if n not in names]
        text.append('\n== Δframe GPU per step, ms saved (columns: runs)')
        text.append('   ' + f"{'step':<16}" + ''.join(f'{k[:11]:>12}' for k in sums))
        for n in names:
            text.append('   ' + f'{n:<16}' + ''.join(f"{s['steps'].get(n, {}).get('frame', float('nan')):12.2f}" for s in sums.values()))
    result = '\n'.join(text)
    (run / 'report.txt').write_text(result, encoding='utf-8')
    print(result)


if __name__ == '__main__':
    main()
