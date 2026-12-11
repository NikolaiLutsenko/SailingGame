"""Arena analysis: what the captains' characters really do, and where the balance is off (MECHANICS.md M20.7).

    python arena_analysis.py <run dir> [--volleys N] [--seed S]
    .\\arena.ps1 analyse -Run main

Reads <run>/w*/arena_index.jsonl (one line per battle) and a sample of the full records
(<run>/w*/battles/*.jsonl.gz, N battles, default 900) for per-volley numbers. Prints everything and writes it to
<run>/analysis.txt (overwritten each time).

Win "residual" = won (0/1) minus the win rate of the same cell (own class, her class, own level, her level): what a
trait adds once the ship and the level are taken out. Class and level decide most battles, so a raw win rate per
trait says nothing.

Sections:
  1 balance     classes and levels, how battles end, escapes, time outs, Victory vs Trinidad
  2 axes        each of the 17 axes: what behaviour it moves (|r| >= 0.05) and the win residual
  3 range       the Range axis against the real fighting distance
  4 tricks      mastery -> how often "yes", the win residual, average move score yes / no
  5 habits      win residual and the behaviour each habit should change
  6 world       shore and shoals, speeds, fires, striking colours
  7 modes       Rake mode by class pair; damage per volley by situation
  8 volleys     per gun by distance (round, grape) and by aspect (raking), from the records
  9 shore       real groundings (> 2 m/s) from the records: angle to the wind and mode at impact against all sailing
                time, the decision before, the ground warning (the first of an unbroken run of warnings), and
                whether "bears away" finds a safe heading
  10 behaviour  retreat by the captain's fear and battle sense (M6.11.2); how "escapes" ended (no hits for 120 s vs
                over 700 m for 60 s), approaches that got nowhere, ground escapes, from the sampled records
Change it when a question needs it; keep the sections and their order so runs compare.
"""
import collections
import glob
import gzip
import json
import os
import random
import re
import sys

import numpy as np

SHORT = {'HMS Victory (1765)': 'V', 'Santísima Trinidad (1769)': 'T'}   # anything else: the frigate, F
CLASSES = 'VTF'
TRICK_MOVES = {
    'cripple': ('AI: rake the cripple', 'AI: leave the cripple'), 'feint': ('AI: feint', 'AI: no feint'),
    'ambush': ('AI: ambush', 'AI: no ambush'), 'tacticalRepair': ('AI: tactical repair', 'AI: plain repair'),
    'crossBow': ('AI: cross her bow', 'AI: no crossing'), 'mastHunt': ('AI: hunt a mast', 'AI: chain anywhere'),
    'weatherGauge': ('AI: weather gauge', 'AI: no weather gauge'),
    'hitRepairer': ('AI: hit the repairer', 'AI: leave the repairer'), 'chase': ('AI: chase', 'AI: let her go')}
# habit -> the behaviour metric it should move
HABIT_CHECK = {'hatesChain': 'chainShare', 'neverThroughWind': 'tacks', 'hothead': 'volleyDist', 'sparesMen': 'grapeShare',
               'opensFar': 'volleyDist', 'vengeful': 'chainShare', 'fearsFire': 'fightFire', 'slowThinker': 'modeSwitches',
               'fidgety': 'modeSwitches'}

out_lines = []


def say(*a):
    s = ' '.join(str(x) for x in a)
    print(s)
    out_lines.append(s)


def head(t):
    say('')
    say('=== ' + t + ' ===')


m = lambda xs: float(np.mean(xs)) if len(xs) else float('nan')
cls = lambda s: SHORT.get(s['class'], 'F')
habits = lambda s: s['captain'].get('habits', []) or []


def mv(s, name):
    return s['moves'].get(name, [0, 0])[0]


def mode_share(s, k):
    return s['modes'].get(k, 0) / max(1, sum(s['modes'].values()))


def load(run):
    B = []
    for f in glob.glob(os.path.join(run, 'w*', 'arena_index.jsonl')):
        for line in open(f, encoding='utf-8'):
            try:
                B.append(json.loads(line))
            except ValueError:
                pass   # a line cut by a stop
    S = []
    for b in B:
        for me, op in (('a', 'b'), ('b', 'a')):
            s = b[me]
            s['opp'] = b[op]
            s['battle'] = b
            s['escaped'] = b['outcome'] == ('A escaped' if me == 'a' else 'B escaped')
            S.append(s)
    cells = collections.defaultdict(list)
    for s in S:
        cells[(cls(s), cls(s['opp']), s['level'], s['opp']['level'])].append(1 if s['won'] else 0)
    base = {k: m(v) for k, v in cells.items()}
    for s in S:
        s['res'] = (1 if s['won'] else 0) - base[(cls(s), cls(s['opp']), s['level'], s['opp']['level'])]
    return B, S


def dur_min(s):
    return max(s['battle']['dur'] / 60, 0.5)


METRICS = {
    'volleyDist': lambda s: s['volleyDist'][0] if s['volleys'][0] else None,
    'volleys/min': lambda s: sum(s['volleys']) / dur_min(s),
    'chainShare': lambda s: s['volleys'][1] / max(1, sum(s['volleys'])),
    'grapeShare': lambda s: s['volleys'][2] / max(1, sum(s['volleys'])),
    'Rake%': lambda s: mode_share(s, 'Rake'),
    'Broadside%': lambda s: mode_share(s, 'Broadside'),
    'Approach%': lambda s: mode_share(s, 'Approach'),
    'Retreat%': lambda s: mode_share(s, 'Retreat'),
    'Ram%': lambda s: mode_share(s, 'Ram'),
    'Evade%': lambda s: mode_share(s, 'Evade'),
    'closeIn': lambda s: mv(s, 'AI: close in') / max(1, mv(s, 'AI: close in') + mv(s, 'AI: keep the range')),
    'ramYes': lambda s: mv(s, 'AI: ram') / max(1, mv(s, 'AI: ram') + mv(s, 'AI: no ram')),
    'turnAway': lambda s: mv(s, 'AI: turn away') / max(1, mv(s, 'AI: turn away') + mv(s, 'AI: hold on')),
    'fightOn': lambda s: mv(s, 'AI: fight on') / max(1, mv(s, 'AI: fight on') + mv(s, 'AI: run with few men')),
    'repairs': lambda s: mv(s, 'repairs'),
    'fightFire': lambda s: mv(s, 'fight the fire'),
    'modeSwitches': lambda s: sum(1 for k in s['modes']),
    'avgSail': lambda s: s['avgSail'],
    'avgSpeed': lambda s: s['avgSpeed'],
    'windward': lambda s: s['windward'],
    'tacks': lambda s: s['tacks'],
    'shoreHits': lambda s: s['shoreHits'],
    'shoals': lambda s: s['shoals'],
    'escaped': lambda s: 1 if s['escaped'] else 0,
    'hpDealt/min': lambda s: sum(s['hpDealt']) / dur_min(s),
    'hitsPerGun': lambda s: s['balls'][0] / max(1, s['gunsFired'][0]),
}


def corr(xs, ys):
    p = [(x, y) for x, y in zip(xs, ys) if y is not None]
    if len(p) < 50:
        return None
    x = np.array([a for a, _ in p], float)
    y = np.array([b for _, b in p], float)
    if x.std() == 0 or y.std() == 0:
        return 0.0
    return float(np.corrcoef(x, y)[0, 1])


def low_high(xs, ys):
    p = [(x, y) for x, y in zip(xs, ys) if y is not None]
    return m([y for x, y in p if x < 0.33]), m([y for x, y in p if x > 0.67])


def balance(B, S):
    head('1 balance')
    say(f'battles {len(B)}, sides {len(S)}, mechanics version {sorted({b.get("v") for b in B})}')
    say('outcomes', dict(collections.Counter(b['outcome'] for b in B)))
    say('loser end', dict(collections.Counter(s['end'] + (f' ({s["strikeWhy"]})' if s.get('strikeWhy') else '') for s in S if not s['won'] and s['opp']['won'])))
    say('win % (row vs column), class:')
    for a in CLASSES:
        say('  ' + a + ' ' + '  '.join(f'{c}:{m([s["won"] for s in S if cls(s) == a and cls(s["opp"]) == c]) * 100:5.1f}' for c in CLASSES))
    say('win % (row vs column), level:')
    for a in ('Easy', 'Normal', 'Hard'):
        say(f'  {a:6s} ' + '  '.join(f'{c}:{m([s["won"] for s in S if s["level"] == a and s["opp"]["level"] == c]) * 100:5.1f}' for c in ('Easy', 'Normal', 'Hard')))
    say('how battles end, by class pair:')
    oc = collections.defaultdict(collections.Counter)
    for b in B:
        ca, cb = SHORT.get(b['a']['class'], 'F'), SHORT.get(b['b']['class'], 'F')
        o = b['outcome']
        who = ca if o.startswith('A') else cb
        tag = 'win ' + who if o.endswith('won') else ('esc ' + who if 'escaped' in o else o)
        oc[''.join(sorted(ca + cb))][tag] += 1
    for k, v in sorted(oc.items()):
        n = sum(v.values())
        esc = sum(x for t, x in v.items() if t.startswith('esc'))
        say(f'  {k}: n {n}, escapes {esc / n * 100:.0f}%, broke off {v.get("broke off", 0) / n * 100:.0f}%  {dict(v)}')
    esc = [s for s in S if s['escaped']]
    if esc:
        say(f'escapers: hull left p10/p50/p90 {np.percentile([s["hp"] for s in esc], [10, 50, 90]).round(2)}, crew {m([s["crew"] for s in esc]):.2f}, '
            f'speed {m([s["avgSpeed"] for s in esc]):.1f} vs pursuer {m([s["opp"]["avgSpeed"] for s in esc]):.1f} m/s, pursuer chased {m([mv(s["opp"], "AI: chase") > 0 for s in esc]) * 100:.0f}%')
    vt = [s for s in S if cls(s) == 'V' and cls(s['opp']) == 'T']
    if vt:
        say('Victory vs Trinidad (V / T): ' + ', '.join(f'{k} {m([s[k] for s in vt]):.2f}/{m([s["opp"][k] for s in vt]):.2f}'
                                                     for k in ('hp', 'crew', 'hpMax', 'crewMax', 'firesMax', 'gunsKnocked', 'shoreHits')) +
            f', guns a round volley {m([s["gunsFired"][0] / max(1, s["volleys"][0]) for s in vt]):.1f}/{m([s["opp"]["gunsFired"][0] / max(1, s["opp"]["volleys"][0]) for s in vt]):.1f}')
    fw = [s for s in S if cls(s) == 'F' and cls(s['opp']) != 'F' and s['won']]
    if fw:
        say(f'frigate wins over a ship of the line: {len(fw)}; levels {dict(collections.Counter(s["level"] + ">" + s["opp"]["level"] for s in fw))}; '
            f'loser shore HP {m([s["opp"]["shoreHp"] for s in fw]):.0f}')


def axes(S):
    head('2 axes: behaviour moved (r, low<0.33 -> high>0.67), then win residual')
    vals = {k: [f(s) for s in S] for k, f in METRICS.items()}
    res = [s['res'] for s in S]
    for ax in S[0]['captain']['axes']:
        xs = [s['captain']['axes'][ax] for s in S]
        parts = []
        for k, ys in vals.items():
            r = corr(xs, ys)
            if r is not None and abs(r) >= 0.05:
                lo, hi = low_high(xs, ys)
                parts.append(f'{k} {r:+.2f} ({lo:.3g}->{hi:.3g})')
        lo, hi = low_high(xs, res)
        say(f'{ax:16s} win r {corr(xs, res):+.3f} ({lo * 100:+.1f} -> {hi * 100:+.1f} pp) | ' + ('; '.join(parts) or 'moves nothing'))


def range_axis(B, S):
    head('3 range axis vs the real distance')
    for c in CLASSES:
        ss = [s for s in S if cls(s) == c]
        xs = [s['captain']['axes']['range'] for s in ss]
        ys = [METRICS['volleyDist'](s) for s in ss]
        lo, hi = low_high(xs, ys)
        say(f'{c}: round volley distance r {corr(xs, ys):+.2f}, close captain {lo:.0f} m -> far captain {hi:.0f} m')
    for name, cond in (('both close', lambda a, b: a < .33 and b < .33), ('both far', lambda a, b: a > .67 and b > .67)):
        bb = [b for b in B if cond(b['a']['captain']['axes']['range'], b['b']['captain']['axes']['range'])]
        if bb:
            say(f'{name}: n {len(bb)}, avg distance {m([b["a"]["avgDist"] for b in bb]):.0f}, closest {m([b["a"]["minDist"] for b in bb]):.0f}, '
                f'sides firing grape {m([s["volleys"][2] > 0 for b in bb for s in (b["a"], b["b"])]) * 100:.0f}%')
    vd = [METRICS['volleyDist'](s) for s in S if s['volleys'][0]]
    say('round volley distance p10/25/50/75/90', np.percentile(vd, [10, 25, 50, 75, 90]).round())


def tricks(S):
    head('4 tricks: "yes" share by mastery (<0.3 -> >0.7), sides using, win residual, move score yes/no')
    for t, (y, n) in TRICK_MOVES.items():
        def yes_share(ss):
            Y = sum(mv(s, y) for s in ss)
            N = sum(mv(s, n) for s in ss)
            return Y / max(1, Y + N), Y + N
        lo = [s for s in S if s['captain']['tricks'].get(t, 0) < 0.3]
        hi = [s for s in S if s['captain']['tricks'].get(t, 0) > 0.7]
        a, na = yes_share(lo)
        b, nb = yes_share(hi)

        def score(name):
            L = [s['moves'][name] for s in S if name in s['moves']]
            c = sum(x[0] for x in L)
            return sum(x[0] * x[1] for x in L) / max(1, c)
        say(f'{t:15s} yes {a * 100:3.0f}% (n{na}) -> {b * 100:3.0f}% (n{nb}) | used by {m([mv(s, y) > 0 for s in S]) * 100:3.0f}% | '
            f'win {m([s["res"] for s in lo]) * 100:+.1f} -> {m([s["res"] for s in hi]) * 100:+.1f} pp | score yes {score(y):+.2f} no {score(n):+.2f}')


def habit_section(S):
    head('5 habits: win residual, and the behaviour each should change (with / without)')
    for h in sorted({h for s in S for h in habits(s)}):
        w = [s for s in S if h in habits(s)]
        o = [s for s in S if h not in habits(s)]
        extra = ''
        k = HABIT_CHECK.get(h)
        if k:
            f = METRICS[k]
            extra = f'{k} {m([x for x in map(f, w) if x is not None]):.3g} vs {m([x for x in map(f, o) if x is not None]):.3g}'
        say(f'{h:17s} n {len(w):5d} win {m([s["res"] for s in w]) * 100:+.1f} pp  {extra}')
    lost = [s for s in S if not s['won'] and s['opp']['won']]
    for h in ('neverStrikes', 'strikesEarly', None):
        ss = [s for s in lost if (h in habits(s) if h else not ({'neverStrikes', 'strikesEarly'} & set(habits(s))))]
        # 2026-12-11: by his own limits (water, men) apart from forced (no men to work her, sinking with no rig) —
        # "never strikes" struck in 13% of his defeats, all of them forced
        own = m([s['end'] == 'struck' and s.get('strikeWhy') in ('water', 'men') for s in ss]) * 100
        say(f'  struck colours among losers, {h or "others"}: {m([s["end"] == "struck" for s in ss]) * 100:.1f}% (n{len(ss)}), by his own limits {own:.1f}%')


def world(B, S):
    head('6 world: shore, speed, fire')
    for c in CLASSES:
        ss = [s for s in S if cls(s) == c]
        say(f'{c}: shore hit by {m([s["shoreHits"] > 0 for s in ss]) * 100:.1f}% of sides, {m([s["shoreHits"] for s in ss]):.2f} hits/side, '
            f'{m([s["shoreHp"] for s in ss]) / ss[0]["hpMax"] * 100:.1f}% hull lost to shore; shoals {m([s["shoals"] for s in ss]):.2f}; '
            f'speed avg {m([s["avgSpeed"] for s in ss]):.1f} m/s ({m([s["avgSpeed"] for s in ss]) * 1.944:.0f} kn), max p50/p90 {np.percentile([s["maxSpeed"] for s in ss], [50, 90]).round(1)}; '
            f'fire on {m([s["firesMax"] > 0 for s in ss]) * 100:.0f}% of sides')
    hit = [s for s in S if s['shoreHits'] > 0]
    if hit:
        say(f'shore hitters: hits p50/p90/p99 {np.percentile([s["shoreHits"] for s in hit], [50, 90, 99]).round()}, seamanship {m([s["captain"]["axes"]["seamanship"] for s in hit]):.2f} vs all {m([s["captain"]["axes"]["seamanship"] for s in S]):.2f}; '
            'by level ' + ', '.join(f'{lv} {m([s["shoreHits"] > 0 for s in S if s["level"] == lv]) * 100:.1f}%' for lv in ('Easy', 'Normal', 'Hard')))
    say('by map theme: ' + ', '.join(f'{t} shore {m([b["a"]["shoreHits"] + b["b"]["shoreHits"] for b in B if b.get("mapTheme") == t]):.2f}/battle'
                                     for t in sorted({b.get('mapTheme') for b in B if b.get('mapTheme')})))
    for lo, hi in ((0, 4), (4, 8), (8, 12), (12, 99)):
        ss = [s for s in S if lo <= s['battle']['wind'] < hi]
        say(f'  wind {lo}-{hi} m/s: ' + ', '.join(f'{c} avg {m([s["avgSpeed"] for s in ss if cls(s) == c]):.1f} max p50 {np.median([s["maxSpeed"] for s in ss if cls(s) == c] or [0]):.1f}' for c in CLASSES))


def modes(B, S):
    head('7 modes and situations')
    say('Rake mode share < 10% vs > 30% -> win (same class pair):')
    for a in CLASSES:
        for c in CLASSES:
            ss = [s for s in S if cls(s) == a and cls(s['opp']) == c]
            lo = [s['won'] for s in ss if mode_share(s, 'Rake') < .1]
            hi = [s['won'] for s in ss if mode_share(s, 'Rake') > .3]
            say(f'  {a} vs {c}: {m(lo) * 100:3.0f}% (n{len(lo)}) -> {m(hi) * 100:3.0f}% (n{len(hi)})')
    say('modes, share of time: winners ' + ', '.join(f'{k} {m([mode_share(s, k) for s in S if s["won"]]) * 100:.0f}%' for k in ('Approach', 'Broadside', 'Rake', 'Retreat', 'Ram', 'Lure', 'Evade')))
    say('                      losers  ' + ', '.join(f'{k} {m([mode_share(s, k) for s in S if not s["won"] and s["opp"]["won"]]) * 100:.0f}%' for k in ('Approach', 'Broadside', 'Rake', 'Retreat', 'Ram', 'Lure', 'Evade')))
    rt = [s for s in S if s['modes'].get('Retreat', 0) > 0]
    say(f'sides that retreated at all: {len(rt) / len(S) * 100:.0f}%, of them won {m([s["won"] for s in rt]) * 100:.0f}%, escaped {m([s["escaped"] for s in rt]) * 100:.0f}%')
    sit = collections.defaultdict(lambda: np.zeros(5))
    for s in S:
        for k, v in s.get('sit', {}).items():
            sit[(cls(s), k)] += np.array(v)
    say('per volley by situation (volleys, hull HP, crew, balls a gun):')
    for (c, k), v in sorted(sit.items()):
        if v[0] > 200:
            say(f'  {c} {k:15s} {int(v[0]):6d}  hull {v[3] / v[0]:6.1f}  crew {v[4] / v[0]:5.1f}  balls/gun {v[2] / max(1, v[1]):.2f}')


def volleys(run, n, seed):
    head(f'8 volleys from {n} sampled records: per gun')
    files = glob.glob(os.path.join(run, 'w*', 'battles', '*.jsonl.gz'))
    random.seed(seed)
    files = random.sample(files, min(n, len(files)))
    rows = []
    after = collections.defaultdict(list)   # ammo -> (her rig lost by the volley, her speed change in 30 s, her turn rate change)
    for f in files:
        fires, states, done = {}, collections.defaultdict(list), []
        try:
            for line in gzip.open(f, 'rt', encoding='utf-8'):
                d = json.loads(line)
                if d['e'] == 'state':
                    states[d['ship']].append((d['t'], d.get('rig', 1.0), d.get('speed', 0.0), d.get('turnRate', 0.0)))
                elif d['e'] == 'fire':
                    fires[(d['ship'], d['volley'])] = d
                elif d['e'] == 'result':
                    fr = fires.get((d['ship'], d['volley']))
                    g = d.get('guns', 0)
                    if fr and g > 0:
                        rows.append((d['ammo'], fr['dist'], abs(fr['aspect']), d['hits'] / g, d['hpLost'] / g, d['crewKilled'] / g,
                                     d.get('rakingHits', 0), d.get('pens', 0) / g))
                        if d.get('hits', 0) > 0 and d.get('targets') and ',' not in d['targets']:
                            done.append((d['ammo'], d['targets'], fr['t'], d['t']))
        except (OSError, ValueError, EOFError):
            pass   # a record cut by a stop
        # 2026-12-11 (the user: chain is good only if it slows her): what a volley that hit did to her rig, speed, turning
        for ammo, ship, t0, t1 in done:
            st = states.get(ship)
            if not st:
                continue
            def at(t):
                best = None
                for x in st:
                    if x[0] <= t:
                        best = x
                    else:
                        break
                return best
            a, b, c = at(t0), at(t1 + 3), at(t1 + 30)
            if a and b and c and c[0] > t1 + 20:
                after[ammo].append((a[1] - b[1], c[2] - a[2], c[3] - a[3]))
    say(f'volleys {len(rows)}')
    say('what a volley that hit did to her: rig (SailPower) lost, her speed and turn rate 30 s later vs at the shot')
    for ammo in ('Round', 'Chain', 'Grape'):
        r = after.get(ammo, [])
        if len(r) >= 15:
            say(f'  {ammo:5s} n{len(r):5d} rig -{m([x[0] for x in r]) * 100:.2f}%  speed {m([x[1] for x in r]):+.2f} m/s  turn rate {m([x[2] for x in r]):+.2f} deg/s')
    for ammo, step, top in (('Round', 50, 600), ('Chain', 50, 450), ('Grape', 50, 300)):
        say(f'{ammo} by distance: hits, hull HP, crew, penetrations (a gun)')
        for lo in range(0, top, step):
            r = [x for x in rows if x[0] == ammo and lo <= x[1] < lo + step]
            if len(r) >= 15:
                say(f'  {lo:3d}-{lo + step:3d} m n{len(r):5d} hits {m([x[3] for x in r]):.2f} hull {m([x[4] for x in r]):.2f} crew {m([x[5] for x in r]):.2f} pens {m([x[7] for x in r]):.2f}')
    say('Round by aspect (our bearing off her bow), 100-350 m: hull, crew, raking balls a volley')
    for lo in range(0, 180, 15):
        r = [x for x in rows if x[0] == 'Round' and lo <= x[2] < lo + 15 and 100 <= x[1] < 350]
        if len(r) >= 30:
            say(f'  {lo:3d}-{lo + 15:3d} deg n{len(r):5d} hits {m([x[3] for x in r]):.2f} hull {m([x[4] for x in r]):.2f} crew {m([x[5] for x in r]):.2f} raking {m([x[6] for x in r]):.1f}')


DEC_RE = re.compile(r'\[AI\] (\S+): decision — heading (\d+)° \(now (\d+)°, wind from (\d+)°\): ([^;:]+)')
AVOID_RE = re.compile(r'\[AI\] (\S+): ground ahead in (\d+) s \(risk ([\d.]+)\) — bears away to (\d+)° \(risk ([\d.]+)\)')


def shore(run, n, seed):
    head(f'9 shore: real groundings (> 2 m/s) in {n} sampled battles that had any')
    ids = []
    for f in glob.glob(os.path.join(run, 'w*', 'arena_index.jsonl')):
        for line in open(f, encoding='utf-8'):
            try:
                d = json.loads(line)
            except ValueError:
                continue
            if d['a']['shoreHits'] + d['b']['shoreHits'] > 0:
                ids.append((os.path.dirname(f), d['id']))
    random.seed(seed)
    ids = random.sample(ids, min(n, len(ids)))
    wrap = lambda a: (a + 180) % 360 - 180
    hits, base_twa, base_mode, avoid = [], [], collections.Counter(), []
    for wdir, bid in ids:
        p = glob.glob(os.path.join(wdir, 'battles', f'*{bid}*.jsonl.gz'))
        if not p:
            continue
        state, dec, warn, wind_from, last_warn = {}, {}, {}, {}, {}
        try:
            for line in gzip.open(p[0], 'rt', encoding='utf-8'):
                d = json.loads(line)
                e = d['e']
                if e == 'state':
                    state[d['ship']] = d
                    base_twa.append(abs(d['twa']))
                    base_mode[d.get('aiMode')] += 1
                elif e == 'log':
                    g = DEC_RE.search(d['text'])
                    if g:
                        dec[g.group(1)] = (d['t'], g.group(5).strip().split(' ')[0])
                        wind_from[g.group(1)] = float(g.group(4))
                    g = AVOID_RE.search(d['text'])
                    if g:
                        s, st = g.group(1), state.get(g.group(1))
                        # the first warning of an unbroken run (gaps under 10 s): how long he really had
                        if s not in warn or d['t'] - last_warn.get(s, -99) > 10:
                            warn[s] = d['t']
                        last_warn[s] = d['t']
                        if st and s in wind_from:
                            wf = wind_from[s]
                            avoid.append((abs(wrap(st['heading'] - wf)), abs(wrap(float(g.group(4)) - wf)), float(g.group(3)), float(g.group(5))))
                elif e == 'shore' and d['speed'] > 2 and d['ship'] in state:
                    s, st = d['ship'], state[d['ship']]
                    dc = dec.get(s)
                    hits.append(dict(twa=abs(st['twa']), mode=st.get('aiMode'), sail=st['sail'], speed=d['speed'], hp=d['share'],
                                     dec=dc[1] if dc and d['t'] - dc[0] < 15 else '-',
                                     warned=d['t'] - warn[s] if s in warn and d['t'] - last_warn[s] < 30 else None))
        except (OSError, EOFError, ValueError):
            pass
    if not hits:
        say('no groundings')
        return
    edges = [0, 45, 90, 135, 180]
    pct = lambda xs: (np.histogram(xs, bins=edges)[0] / max(1, len(xs)) * 100).round()
    say(f'impacts {len(hits)}; angle to the wind 0-45 (close-hauled) / 45-90 / 90-135 / 135-180 (running), %:')
    say(f'  at impact      {pct([h["twa"] for h in hits])}')
    say(f'  all sailing    {pct(base_twa)}')
    say(f'  hull lost (share of max, summed) {[round(sum(h["hp"] for h in hits if lo <= h["twa"] < lo + 45), 1) for lo in edges[:-1]]}')
    tot = sum(base_mode.values())
    say('mode at impact %: ' + ', '.join(f'{k} {v / len(hits) * 100:.0f} (all time {base_mode[k] / tot * 100:.0f})' for k, v in collections.Counter(h['mode'] for h in hits).most_common()))
    say('last decision (< 15 s) before impact: ' + str(collections.Counter(h['dec'] for h in hits).most_common(10)))
    w = [h['warned'] for h in hits if h['warned'] is not None]
    say(f'warned of ground in the last 30 s: {len(w) / len(hits) * 100:.0f}%, the warnings began {np.median(w) if w else float("nan"):.0f} s before (p50); '
        f'at impact: speed p50 {np.median([h["speed"] for h in hits]):.1f} m/s, sail p50 {np.median([h["sail"] for h in hits]):.2f}')
    if avoid:
        a = np.array(avoid)
        say(f'"bears away" turns {len(a)}: angle to the wind {a[:, 0].mean():.0f} -> {a[:, 1].mean():.0f}, more downwind in {np.mean(a[:, 1] > a[:, 0]) * 100:.0f}%; '
            f'risk {a[:, 2].mean():.2f} -> {a[:, 3].mean():.2f}, a safe heading (risk 0) found in {np.mean(a[:, 3] == 0) * 100:.0f}%')


def fear_sense(s):
    """Captain.Fear, Captain.BattleSense and RetreatMind (M6.11.2) from the axes."""
    ax = s['captain']['axes']
    fear = 0.6 * (1 - ax['risk']) + 0.4 * (1 - ax['nerve'])
    sense = 0.6 * ax['mind'] + 0.4 * ax['cunning']
    return fear, sense, min(1.0, max(0.0, (max(fear, sense) - 0.7) / 0.2))


def behaviour(run, S, n, seed):
    head('10 behaviour: retreat by character, how escapes end, approaches and ground escapes')
    say('retreat by RetreatMind (max of fear, battle sense; 0 = neither coward nor quick head) — sides, '
        '"AI: run" share, tactical repair, escaped:')
    for lo, hi, name in ((0, 1e-9, 'none (0)'), (1e-9, 0.5, 'some (0-0.5)'), (0.5, 1.01, 'strong (0.5-1)')):
        g = [s for s in S if lo <= fear_sense(s)[2] < hi]
        if g:
            say(f'  {name:15s} n {len(g):4d}  run {m([mv(s, "AI: run") > 0 for s in g]):.2f}  '
                f'tactical repair {m([mv(s, "AI: tactical repair") > 0 for s in g]):.2f}  escaped {m([s["escaped"] for s in g]):.2f}')
    ids = []
    for f in glob.glob(os.path.join(run, 'w*', 'arena_index.jsonl')):
        for line in open(f, encoding='utf-8'):
            try:
                ids.append((os.path.dirname(f), json.loads(line)['id']))
            except ValueError:
                pass
    random.seed(seed)
    ids = random.sample(ids, min(n, len(ids)))
    ends, stalls, escapes, escape_len = collections.Counter(), 0, 0, []
    for wdir, bid in ids:
        p = glob.glob(os.path.join(wdir, 'battles', f'*{bid}*.jsonl.gz'))
        if not p:
            continue
        try:
            for line in gzip.open(p[0], 'rt', encoding='utf-8'):
                d = json.loads(line)
                if d['e'] != 'log':
                    continue
                t = d['text']
                if t.startswith('[Battle]') and ('escaped' in t or 'broke off' in t):
                    ends['broke off (quiet, nobody running)' if 'broke off' in t else 'no hits, one running' if 'no hits' in t
                         else 'over 700 m for 60 s' if 'over ' in t else 'other'] += 1
                elif 'approach gets nowhere' in t:
                    stalls += 1
                elif 'round the ground — ' in t:
                    g = re.search(r'\((\d+) s\)$', t)
                    if g:
                        escapes += 1
                        escape_len.append(int(g.group(1)))
        except (OSError, EOFError, ValueError):
            pass
    say(f'in {len(ids)} sampled battles: escapes ended by {dict(ends)}; "approach gets nowhere" {stalls}; '
        f'ground escapes {escapes}, lasting p50/p90 {np.percentile(escape_len, [50, 90]).round().tolist() if escape_len else "-"} s')


def rig_hunters(run, n, seed):
    """Rig hunters (rigTarget > 0.67) against the rest (< 0.33): what they shot, and what they did once her rig was
    under half — modes, distance, time in her dead arc (we within 35° of her bow or stern), chain still in the guns,
    and how fast each hull went before and after. Added 2026-12-11 (the user: why do rig hunters lose?)."""
    ids = []
    for f in glob.glob(os.path.join(run, 'w*', 'arena_index.jsonl')):
        for line in open(f, encoding='utf-8'):
            try:
                ids.append((os.path.dirname(f), json.loads(line)))
            except ValueError:
                pass
    random.seed(seed)
    ids = random.sample(ids, min(n, len(ids)))
    agg = collections.defaultdict(lambda: collections.defaultdict(list))
    for wdir, b in ids:
        p = glob.glob(os.path.join(wdir, 'battles', f'*{b["id"]}*.jsonl.gz'))
        if not p:
            continue
        sides = {b['a']['ship']: b['a'], b['b']['ship']: b['b']}
        states, fires, results = collections.defaultdict(list), [], {}
        try:
            for line in gzip.open(p[0], 'rt', encoding='utf-8'):
                d = json.loads(line)
                if d['e'] == 'state' and d.get('dist') is not None:
                    states[d['ship']].append(d)
                elif d['e'] == 'fire':
                    fires.append(d)
                elif d['e'] == 'result':
                    results[(d['ship'], d['volley'])] = d
        except (OSError, EOFError, ValueError):
            continue
        for ship, sd in sides.items():
            r = sd['captain']['axes'].get('rigTarget', 0.5)
            g = 'hunters' if r > 0.67 else 'others' if r < 0.33 else None
            if not g or not states.get(ship):
                continue
            a, st = agg[g], states[ship]
            a['won'].append(sd['won'])
            for f in fires:
                res = results.get((ship, f['volley'])) if f['ship'] == ship else None
                if not res or not res.get('guns'):
                    continue
                a['ammo'].append(f['ammo'])
                if f['ammo'] == 'Chain':
                    a['chainRig'].append(f.get('foeRig', 1))
            t0 = next((x['t'] for x in st if x.get('foeRig', 1) < 0.5), None)
            a['broke'].append(t0 is not None)
            if t0 is None:
                continue
            ph, pre = [x for x in st if x['t'] >= t0], [x for x in st if x['t'] < t0]
            a['wonAfter'].append(sd['won'])
            a['dist'].append(float(np.median([x['dist'] for x in ph])))
            a['deadArc'].append(np.mean([abs(x.get('aspect', 90)) < 35 or abs(x.get('aspect', 90)) > 145 for x in ph]))
            a['chainIn'].append(np.mean([(x.get('portAmmo') == 'Chain') + (x.get('stbdAmmo') == 'Chain') for x in ph]) / 2)
            md = collections.Counter(x['aiMode'] for x in ph)
            for m in ('Approach', 'Broadside', 'Rake', 'Retreat', 'Ram'):
                a['m' + m].append(md.get(m, 0) / len(ph))

            def rate(lst, key):
                return (lst[0][key] - lst[-1][key]) / max(lst[-1]['t'] - lst[0]['t'], 1) * 60 if len(lst) >= 10 else None
            for k, key, lst in (('ourBefore', 'hull', pre), ('ourAfter', 'hull', ph), ('herBefore', 'foeHull', pre), ('herAfter', 'foeHull', ph)):
                v = rate(lst, key)
                if v is not None:
                    a[k].append(v)
    say('\n== Rig hunters (rigTarget > 0.67) vs the rest (< 0.33) ==')
    for g in ('others', 'hunters'):
        a = agg[g]
        if not a['won']:
            continue
        m = lambda k: np.mean(a[k]) if a[k] else float('nan')
        ammo = collections.Counter(a['ammo'])
        tot = max(sum(ammo.values()), 1)
        say(f'{g}: sides {len(a["won"])}, won {m("won") * 100:.0f}%; volleys {", ".join(f"{k} {v / tot * 100:.0f}%" for k, v in ammo.most_common())}; '
            f'chain fired at a rig already under half {np.mean([x < 0.5 for x in a["chainRig"]]) * 100 if a["chainRig"] else 0:.0f}%')
        say(f'  her rig broke (< 50%) in {m("broke") * 100:.0f}% of battles; after that: won {m("wonAfter") * 100:.0f}%, distance med {m("dist"):.0f} m, '
            f'in her dead arc {m("deadArc") * 100:.0f}% of the time, chain in the guns {m("chainIn") * 100:.0f}%')
        say(f'  modes after: ' + ', '.join(f'{x} {m("m" + x) * 100:.0f}%' for x in ('Approach', 'Broadside', 'Rake', 'Retreat', 'Ram')))
        say(f'  hull lost %/min: ours {m("ourBefore") * 100:.1f} -> {m("ourAfter") * 100:.1f}, hers {m("herBefore") * 100:.1f} -> {m("herAfter") * 100:.1f}')


def main():
    args = sys.argv[1:]
    if not args:
        print(__doc__)
        return
    run = args[0]
    n = int(args[args.index('--volleys') + 1]) if '--volleys' in args else 900
    seed = int(args[args.index('--seed') + 1]) if '--seed' in args else 1
    B, S = load(run)
    if not B:
        print('No battles in', run)
        return
    balance(B, S)
    axes(S)
    range_axis(B, S)
    tricks(S)
    habit_section(S)
    world(B, S)
    modes(B, S)
    if n > 0:
        volleys(run, n, seed)
        shore(run, min(n, 500), seed)
        rig_hunters(run, n, seed)
        behaviour(run, S, min(n, 500), seed)
    with open(os.path.join(run, 'analysis.txt'), 'w', encoding='utf-8') as f:
        f.write('\n'.join(out_lines) + '\n')
    print('\n->', os.path.join(run, 'analysis.txt'))


if __name__ == '__main__':
    if hasattr(sys.stdout, 'reconfigure'):
        sys.stdout.reconfigure(encoding='utf-8')
    main()
