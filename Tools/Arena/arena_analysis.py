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
                over N m for T s, as the record says), approaches that got nowhere, ground escapes, from the sampled records
  12 decisions  (2026-12-11) the bot's own judgement against what happened, from the sampled records: the risk he
                reckoned (her fire meanwhile, HP) against the hull he really lost in that time, for "yes" and for "no";
                the 20 s verdict of a move against how the battle was going anyway, against 40 / 60 s, and what it
                leaves out (rig, water); the arena's coin (probe): "yes" against "no" in like situations
                (--only decisions: this section alone, written to analysis_decisions.txt)
  13 close in   (v39) every close-in decision with the state when it was taken: move score yes / no by distance,
                her other side loaded, her reload left, abeam or not, hull lead, closing speed, class
  14 no winner  (v40 research) battles without a winner: by wind and class, how they end, and what every ship did second
                by second between the last moment under 350 m and the end — running, steering round the ground, onto a
                firing heading, a tactic's heading away from her, turning back, heading for her
  15 dead arc   the hold off her bow or stern (holdDeadArc / the cripple): time really in the arc, by what he was doing,
                his speed against hers, sail, distance, how long a stay lasts
  16 grape      time within grape range, how long such spells last, what is in the guns there, what is fired there, the
                bot's own shot-worth draws by distance, grape drawn out of the guns unfired
  17 repairs    tactical repair yes / no by the window he saw and by where he lay from her
  18 retreat    what follows "run" and "fight on": lost, escaped, won — by his rig against hers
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
    'tacticalRepair': ('AI: tactical repair', 'AI: plain repair'),
    'crossBow': ('AI: cross her bow', 'AI: no crossing'), 'mastHunt': ('AI: hunt a mast', 'AI: chain anywhere'),
    'weatherGauge': ('AI: weather gauge', 'AI: no weather gauge'),
    'hitRepairer': ('AI: hit the repairer', 'AI: leave the repairer'), 'chase': ('AI: chase', 'AI: let her go')}
# habit -> the behaviour metric it should move
# (hothead, opensFar, slowThinker, fidgety removed in v37: the axes do it; older runs still list them)
HABIT_CHECK = {'hatesChain': 'chainShare', 'neverThroughWind': 'tacks', 'sparesMen': 'grapeShare',
               'vengeful': 'chainShare', 'fearsFire': 'fightFire'}

out_lines = []


def escape_rule(text):
    """'over 1050 m for 90 s' as the battle's own log line words it (BattleManager.escapeDistance / escapeTime, M20.1)."""
    g = re.search(r'over (\d+) m for (\d+) s', text)
    return f'over {g.group(1)} m for {g.group(2)} s' if g else 'over the escape distance'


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
    cells, lcells = collections.defaultdict(list), collections.defaultdict(list)
    for s in S:
        cells[(cls(s), cls(s['opp']), s['level'], s['opp']['level'])].append(1 if s['won'] else 0)
        lcells[(cls(s), cls(s['opp']), s['level'], s['opp']['level'])].append(1 if s['opp']['won'] else 0)
    base = {k: m(v) for k, v in cells.items()}
    lbase = {k: m(v) for k, v in lcells.items()}
    for s in S:
        s['res'] = (1 if s['won'] else 0) - base[(cls(s), cls(s['opp']), s['level'], s['opp']['level'])]
        s['lres'] = (1 if s['opp']['won'] else 0) - lbase[(cls(s), cls(s['opp']), s['level'], s['opp']['level'])]   # defeats, the same way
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
    # 2026-12-11 (the user: "Mind hardly moves the wins, Aggression hurts — is that right?"): a win is not the whole
    # story while 4 battles of 10 have no winner — an axis may keep its captain from LOSING (he breaks off) and show
    # nothing in the wins. Both, with the noise: the standard error of a low-against-high-third difference
    se = float(np.sqrt(2 * 0.21 / max(len(S) / 3, 1)) * 100)
    say(f'  wins and defeats apart (residuals, low third -> high third; one standard error of a difference ~ {se:.1f} pp; * > 1.8 se, ** > 2.5 se):')
    mark = lambda d: '**' if abs(d) > 2.5 * se else '* ' if abs(d) > 1.8 * se else '  '
    for kind, names in (('axis', list(S[0]['captain']['axes'])), ('trick', list(S[0]['captain']['tricks']))):
        for ax in names:
            get = (lambda s: s['captain']['axes'][ax]) if kind == 'axis' else (lambda s: s['captain']['tricks'].get(ax, 0))
            lo = [s for s in S if get(s) < (0.33 if kind == 'axis' else 0.3)]
            hi = [s for s in S if get(s) > (0.67 if kind == 'axis' else 0.7)]
            if len(lo) < 30 or len(hi) < 30:
                continue
            w0, w1 = m([s['res'] for s in lo]) * 100, m([s['res'] for s in hi]) * 100
            l0, l1 = m([s['lres'] for s in lo]) * 100, m([s['lres'] for s in hi]) * 100
            say(f'    {kind:5s} {ax:16s} won {w0:+5.1f} -> {w1:+5.1f} ({w1 - w0:+5.1f}) {mark(w1 - w0)}  lost {l0:+5.1f} -> {l1:+5.1f} ({l1 - l0:+5.1f}) {mark(l1 - l0)}  '
                f'no winner {-(w0 + l0):+5.1f} -> {-(w1 + l1):+5.1f}')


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
    # 2026-12-11: own Range third (rows) against hers (columns) — a far captain against a close one is a tug of war
    tier = lambda x: 0 if x < .33 else 2 if x > .67 else 1
    for c in CLASSES:
        say(f'{c}: median round volley distance, own Range (rows close/mid/far) x hers (columns):')
        for r in range(3):
            row = []
            for q in range(3):
                v = [s['volleyDist'][0] for s in S if cls(s) == c and s['volleys'][0] and tier(s['captain']['axes']['range']) == r
                     and tier(s['opp']['captain']['axes']['range']) == q]
                row.append(f'{np.median(v):5.0f} (n{len(v):4d})' if v else '      -     ')
            say('   ', ['close', 'mid  ', 'far  '][r], '  '.join(row))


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
                ids.append((os.path.dirname(f), d['id'], d.get('mapTheme', '?')))
    random.seed(seed)
    ids = random.sample(ids, min(n, len(ids)))
    wrap = lambda a: (a + 180) % 360 - 180
    hits, base_twa, base_mode, avoid = [], [], collections.Counter(), []
    for wdir, bid, theme in ids:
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
                    hits.append(dict(theme=theme, twa=abs(st['twa']), mode=st.get('aiMode'), sail=st['sail'], speed=d['speed'], hp=d['share'],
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
    # v37 (the user: why do mountain maps take 2x the groundings?): by map theme — how early the ground was seen
    for th in sorted({h['theme'] for h in hits}):
        r = [h for h in hits if h['theme'] == th]
        ww = [h['warned'] for h in r if h['warned'] is not None]
        say(f'  theme {th}: impacts {len(r)}, warned {len(ww) / len(r) * 100:.0f}%, warning p50 {np.median(ww) if ww else float("nan"):.0f} s before, '
            f'speed p50 {np.median([h["speed"] for h in r]):.1f} m/s, hull lost {sum(h["hp"] for h in r):.1f}')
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
                         else escape_rule(t) if 'over ' in t else 'other'] += 1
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
    pursuit(ids)
    turns(ids)


def pursuit(ids):
    """While one side retreats: what the other does — his mode, his bow off the line to her, the range opening (2026-12-11)."""
    modes_, off, closing, stall_plans = collections.Counter(), [], [], collections.Counter()
    for wdir, bid in ids:
        p = glob.glob(os.path.join(wdir, 'battles', f'*{bid}*.jsonl.gz'))
        if not p:
            continue
        try:
            last = {}
            for line in gzip.open(p[0], 'rt', encoding='utf-8'):
                if '"state"' not in line and 'approach gets nowhere' not in line:
                    continue
                d = json.loads(line)
                if d['e'] == 'log':
                    g = re.search(r'approach gets nowhere \(\d+x, \d+ m\) — (.+?) \(', d['text'])
                    if g:
                        stall_plans[g.group(1)] += 1
                    continue
                if d['e'] != 'state':
                    continue
                last[d['ship']] = d
                o = last.get(d.get('foe'))
                if o is None or o.get('aiMode') != 'Retreat' or d.get('aiMode') == 'Retreat' or abs(o['t'] - d['t']) > 1.5:
                    continue
                modes_[d.get('aiMode')] += 1
                off.append(abs(d['bearing']))
                closing.append(d['closing'])
        except (OSError, EOFError, ValueError):
            pass
    tot = sum(modes_.values()) or 1
    say('while she retreats, the other: modes ' + ', '.join(f'{k} {v * 100 // tot}%' for k, v in modes_.most_common()) +
        (f'; his bow off the line to her p25/50/75 {np.percentile(off, [25, 50, 75]).round().tolist()}°, '
         f'closing p25/50/75 {np.percentile(closing, [25, 50, 75]).round(1).tolist()} m/s' if off else ''))
    if stall_plans:
        say(f'approach got nowhere twice, then (M6.12.11): {dict(stall_plans)}')


def turns(ids):
    """Turns of 60°+ by kind: how long they took, the speed kept, the exchange, and the bot's own reckoning (plan) of it."""
    T = collections.defaultdict(list)
    for wdir, bid in ids:
        p = glob.glob(os.path.join(wdir, 'battles', f'*{bid}*.jsonl.gz'))
        if not p:
            continue
        try:
            for line in gzip.open(p[0], 'rt', encoding='utf-8'):
                if '"turn"' not in line:
                    continue
                d = json.loads(line)
                if d['e'] == 'turn' and abs(d['deg']) >= 60:
                    T[d['kind']].append(d)
        except (OSError, EOFError, ValueError):
            pass
    say('turns of 60°+ (kind: n, median turn, time, speed in/least/out, exchange mean, bot\'s plan / real time p50):')
    for k, v in sorted(T.items()):
        med = lambda f: np.median([f(x) for x in v])
        pl = [x['dur'] / x['plan'] for x in v if x.get('plan', 0) > 1]
        say(f'  {k:5s} n {len(v):5d}  {med(lambda x: abs(x["deg"])):.0f}°  {med(lambda x: x["dur"]):.0f} s  '
            f'speed {med(lambda x: x["speedIn"]):.1f} / {med(lambda x: x["speedMin"]):.1f} / {med(lambda x: x["speedOut"]):.1f}  '
            f'exchange {np.mean([x["exchange"] for x in v]):+.3f}' + (f'  real/plan p50 {np.median(pl):.2f} (n {len(pl)})' if pl else ''))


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


DECISION_KINDS = (('a ram', 'ram', None), ('closing in for grape', 'close in', None), ('turning bow or stern', 'turn away', 12),
                  ('a feint', 'feint', 10), ('crossing her bow', 'cross bow', None), ('a chase', 'chase', 20),
                  ('the weather gauge', 'gauge', 10), ('pressing her while', 'hit repairer', 15),
                  ('a tactical repair', 'tac repair', 25), ('putting off the repairs', 'defer', 12), ('the dead arc', 'cripple', None),
                  ('runs from a fight', 'retreat', 20), ('hunting her weakest', 'mast hunt', 20))
DECISION_RE = re.compile(r'\[AI\] (\S+): decision — (.+): leaning (\d+)\s*%, worth ([\d.]+) \(sees ([\d.]+)\)'
                         r'(?:, risk (\d+) HP \(([\d.]+), sees ([\d.]+) × dread ([\d.]+)\))? → chance (\d+)\s*% → (YES|no)')
WINDOW_RE = {'ram': (re.compile(r'in (\d+) s at'), 0), 'close in': (re.compile(r'(\d+) s to get there'), 3),
             'cross bow': (re.compile(r'\((\d+) s for us'), 0), 'cripple': (re.compile(r'(\d+) s to get round'), 20)}


class Track:
    """One ship's states of a record, a second apart: values at any time."""
    KEYS = ('hp', 'hull', 'crew', 'rig', 'flood', 'dist', 'aspect', 'foeSideReload', 'bearing')

    def __init__(self):
        self.t = []
        self.v = {k: [] for k in self.KEYS}

    def add(self, d):
        self.t.append(d['t'])
        for k in self.KEYS:
            self.v[k].append(d.get(k) or 0.0)

    def at(self, k, t):
        return float(np.interp(t, self.t, self.v[k]))

    def lost(self, t0, t1):
        """Shares of the hull and of the crew lost between two moments (the move score's two halves, M12)."""
        crew0 = max(self.v['crew'][0], 1)
        return self.at('hull', t0) - self.at('hull', t1), (self.at('crew', t0) - self.at('crew', t1)) / crew0


def decisions(run, n, seed):
    """The bot's own judgement against what happened (2026-12-11, the user: the net would learn wrong if the risk and
    the "it worked / it did not" verdict are wrong). Nothing here changes the game: it reads the records."""
    head('12 decisions: the risk he reckoned and the 20 s verdict against what happened')
    ids = []
    for f in glob.glob(os.path.join(run, 'w*', 'arena_index.jsonl')):
        for line in open(f, encoding='utf-8'):
            try:
                ids.append((os.path.dirname(f), json.loads(line)))
            except ValueError:
                pass
    random.seed(seed)
    ids = random.sample(ids, min(n, len(ids)))
    corr = lambda xs, ys: float(np.corrcoef(xs, ys)[0, 1]) if len(xs) > 2 and np.std(xs) > 0 and np.std(ys) > 0 else float('nan')
    risk = collections.defaultdict(list)      # kind -> (go, probed, reckoned HP, real HP, hull share, crew share, real HP had he waited the same time before)
    moves = []                                # (move, score, exchange 20 s before, 40 s, 60 s, won, rig exchange, flood exchange, nothing happened, probed)
    rams = collections.Counter()
    ram_rows = []                             # (she off his bow at the decision, the stem struck, s he reckoned, range)
    read = 0
    for wdir, b in ids:
        p = glob.glob(os.path.join(wdir, 'battles', f'*{b["id"]}*.jsonl.gz'))
        if not p:
            continue
        won = {b['a']['ship']: b['a']['won'], b['b']['ship']: b['b']['won']}
        tr, logs, mvs, blows, end = collections.defaultdict(Track), [], [], [], 0.0
        try:
            for line in gzip.open(p[0], 'rt', encoding='utf-8'):
                if '"state"' in line[:16]:
                    d = json.loads(line)
                    tr[d['ship']].add(d)
                    end = max(end, d['t'])
                elif '"move"' in line[:16]:
                    d = json.loads(line)
                    if d['move'].startswith('AI: '):
                        mvs.append(d)
                elif '"collision"' in line[:20]:
                    blows.append(json.loads(line))
                elif 'decision — ' in line or 'PROBE' in line:
                    logs.append(json.loads(line))
        except (OSError, EOFError, ValueError):
            continue
        if len(tr) != 2 or any(len(x.t) < 30 for x in tr.values()):
            continue
        read += 1
        foe = dict(zip(tr, reversed(list(tr))))

        def exchange(ship, t0, t1, keys=None):
            me, her = tr[ship], tr[foe[ship]]
            if keys:
                return sum((her.at(k, t0) - her.at(k, t1)) - (me.at(k, t0) - me.at(k, t1)) for k in keys)
            return sum(her.lost(t0, t1)) - sum(me.lost(t0, t1))

        probed = set()
        for d in logs:
            t, text = d['t'], d['text']
            g = re.match(r'\[AI\] (\S+): PROBE — ', text)
            if g:
                probed.add((g.group(1), round(t, 1)))
                continue
            g = DECISION_RE.match(text)
            if not g or g.group(1) not in tr:
                continue
            ship, what = g.group(1), g.group(2)
            kind, win = next(((k, w) for key, k, w in DECISION_KINDS if what.startswith(key)), (None, None))
            if kind is None:
                continue
            if win is None:
                rx, extra = WINDOW_RE[kind]
                w = rx.search(what)
                win = min(float(w.group(1)), 60) + extra if w else 20
            go = g.group(11) == 'YES'
            if kind == 'ram' and go:
                hit = [c for c in blows if c.get('striker') == ship and c.get('kind') == 'Ram' and 0 <= c['t'] - t <= win + 10]
                rams['yes'] += 1
                rams['struck'] += bool(hit)
                rams['struck after 20 s'] += bool(hit) and hit[0]['t'] - t > 20
                # v39 (the bow gate, M16.4): where she was off his bow when he decided, and how long he reckoned
                me_ = tr[ship]
                i_ = int(np.argmin(np.abs(np.array(me_.t) - t)))
                ram_rows.append((abs(me_.v['bearing'][i_]), bool(hit), win, me_.v['dist'][i_]))
            if g.group(6) is None or t + win > end:
                continue
            me = tr[ship]
            hp0 = me.v['hp'][0] / max(me.v['hull'][0], 1e-3)
            hull, crew = me.lost(t, t + win)
            before = me.lost(max(t - win, 0), t)[0] * hp0 if t >= win else None
            risk[kind].append((go, (ship, round(t, 1)) in probed, float(g.group(6)), hull * hp0, hull, crew, before,
                               abs(abs(me.at('aspect', t)) - 90), me.at('dist', t), me.at('foeSideReload', t)))
        for d in mvs:
            ship, t, w = d['ship'], d['at'], d.get('window', 20)   # its own window since v34 (M12)
            if ship not in tr or t + w > end:
                continue
            me, her = tr[ship], tr[foe[ship]]
            quiet = abs(sum(me.lost(t, t + w))) + abs(sum(her.lost(t, t + w))) < 1e-4
            moves.append((d['move'], d['score'], exchange(ship, t - 20, t) if t >= 20 else None,
                          exchange(ship, t, t + 40) if t + 40 <= end else None, exchange(ship, t, t + 60) if t + 60 <= end else None,
                          bool(won.get(ship)), exchange(ship, t, t + w, ('rig',)), -exchange(ship, t, t + w, ('flood',)), quiet,
                          (ship, round(t, 1)) in probed, d.get('verdict', 'even')))
    say(f'{read} sampled battles read')

    say('\n-- the risk: HP he reckoned her fire would take in the time of the action against the hull really lost in that time --')
    say('   (real / reckoned 1 = right; "had it anyway" = hull lost in the same time just BEFORE the decision: her fire he pays')
    say('    whatever he decides; men% of loss = the share of what he lost (men + hull, as shares) that was men — the risk counts hull only)')
    say(f'   {"decision":13s} {"":4s} {"n":>5s} {"reckoned":>9s} {"real":>7s} {"real/reck":>9s} {"r":>6s} {"anyway":>7s} {"men% of loss":>12s}')
    for kind in [k for _, k, _ in DECISION_KINDS if k in risk]:
        for go in (True, False):
            v = [x for x in risk[kind] if x[0] == go]
            if len(v) < 5:
                continue
            reck, real = np.array([x[2] for x in v]), np.array([x[3] for x in v])
            anyway = [x[6] for x in v if x[6] is not None]
            hull, crew = sum(max(x[4], 0) for x in v), sum(max(x[5], 0) for x in v)
            say(f'   {kind:13s} {"yes" if go else "no":4s} {len(v):5d} {reck.mean():9.0f} {real.mean():7.0f} {real.sum() / max(reck.sum(), 1):9.2f} '
                f'{corr(reck, real):+6.2f} {m(anyway):7.0f} {crew / max(hull + crew, 1e-6) * 100:11.0f}%')
    allv = [x for v in risk.values() for x in v]
    if allv:
        reck, real = np.array([x[2] for x in allv]), np.array([x[3] for x in allv])
        say(f'   all: n {len(allv)}, reckoned {reck.mean():.0f} HP, real {real.mean():.0f} HP, real / reckoned {real.sum() / max(reck.sum(), 1):.2f}, r {corr(reck, real):+.2f}; '
            f'reckoned > 0 and nothing lost: {np.mean(real < 1) * 100:.0f}%')
        for lo, hi in ((1, 50), (50, 150), (150, 400), (400, 1e9)):
            sel = (reck >= lo) & (reck < hi)
            if sel.sum() >= 5:
                say(f'     reckoned {lo:.0f}-{hi if hi < 1e8 else 0:.0f} HP: n {sel.sum():5d}  real mean {real[sel].mean():6.0f}  median {np.median(real[sel]):6.0f}')
        say('   by where he was from her beam when he decided (0° = square on her broadside, 90° = her bow or stern) and by the distance:')
        off, dist = np.array([x[7] for x in allv]), np.array([x[8] for x in allv])
        for lo, hi in ((0, 25), (25, 50), (50, 91)):
            sel = (off >= lo) & (off < hi)
            if sel.sum() >= 5:
                say(f'     {lo:2d}-{hi:2d}° off her beam: n {sel.sum():5d}  reckoned {reck[sel].mean():5.0f}  real {real[sel].mean():5.0f}  '
                    f'real / reckoned {real[sel].sum() / max(reck[sel].sum(), 1):.2f}  nothing lost {np.mean(real[sel] < 1) * 100:.0f}%')
        for lo, hi in ((0, 100), (100, 200), (200, 350), (350, 9999)):
            sel = (dist >= lo) & (dist < hi)
            if sel.sum() >= 5:
                say(f'     {lo:3d}-{hi:4d} m: n {sel.sum():5d}  reckoned {reck[sel].mean():5.0f}  real {real[sel].mean():5.0f}  '
                    f'real / reckoned {real[sel].sum() / max(reck[sel].sum(), 1):.2f}  nothing lost {np.mean(real[sel] < 1) * 100:.0f}%')
        busy = np.array([x[9] for x in allv]) > 0.5
        for name, sel in (('her side reloading (it fired lately)', busy), ('her side loaded and silent', ~busy)):
            if sel.sum() >= 5:
                say(f'     {name:37s}: n {sel.sum():5d}  reckoned {reck[sel].mean():5.0f}  real {real[sel].mean():5.0f}  '
                    f'real / reckoned {real[sel].sum() / max(reck[sel].sum(), 1):.2f}  nothing lost {np.mean(real[sel] < 1) * 100:.0f}%')
                near = sel & (off < 25)
                say(f'     {"  … and he within 25° of her beam":37s}: n {near.sum():5d}  real / reckoned {real[near].sum() / max(reck[near].sum(), 1):.2f}')
    if rams['yes']:
        say(f'   rams decided: {rams["yes"]}; the stem struck in {rams["struck"] / rams["yes"] * 100:.0f}%; of those, later than the 20 s the move '
            f'is scored over: {rams["struck after 20 s"] / max(rams["struck"], 1) * 100:.0f}%')
        for lo, hi in ((0, 20), (20, 45), (45, 70), (70, 90), (90, 181)):
            r = [x for x in ram_rows if lo <= x[0] < hi]
            if r:
                say(f'     she {lo:3d}-{hi:3d}° off his bow at the decision: n {len(r):4d} ({len(r) / len(ram_rows) * 100:3.0f}%), the stem struck {np.mean([x[1] for x in r]) * 100:3.0f}%, '
                    f'range p50 {np.median([x[3] for x in r]):4.0f} m, reckoned {np.median([x[2] for x in r]):3.0f} s')

    say('\n-- the verdict: a move\'s score (exchange over 20 s) against how the battle was going anyway --')
    if moves:
        sc = np.array([x[1] for x in moves])
        pre = [(x[1], x[2]) for x in moves if x[2] is not None]
        say(f'   moves scored: {len(moves)}; nothing at all happened in their 20 s: {np.mean([x[8] for x in moves]) * 100:.0f}%; '
            f'verdicts good {np.mean([x[10] == "good" for x in moves]) * 100:.0f}% / even {np.mean([x[10] == "even" for x in moves]) * 100:.0f}% '
            f'/ bad {np.mean([x[10] == "bad" for x in moves]) * 100:.0f}%')
        say(f'   score against the exchange of the 20 s BEFORE the move: r {corr([a for a, _ in pre], [b for _, b in pre]):+.2f} '
            f'(what the verdict owes to the battle\'s run, not the move)')
        for name, w in (('winners', True), ('losers', False)):
            v = np.array([x[1] for x in moves if x[5] == w])
            vd = [x[10] for x in moves if x[5] == w]
            if len(v):
                say(f'   {name:8s} n {len(v):6d}  mean score {v.mean() * 100:+.2f}%  verdict good {np.mean([x == "good" for x in vd]) * 100:.0f}%  '
                    f'bad {np.mean([x == "bad" for x in vd]) * 100:.0f}%')
        for k, name in ((3, '40 s'), (4, '60 s')):
            v = [(x[1], x[k]) for x in moves if x[k] is not None and not x[8]]
            if len(v) > 20:
                a, bb = np.array([x for x, _ in v]), np.array([y for _, y in v])
                flip = np.mean(((a > 0.02) & (bb < -0.02)) | ((a < -0.02) & (bb > 0.02)))
                say(f'   20 s score against the exchange over {name}: r {corr(a, bb):+.2f}; verdict turned over (good <-> bad) {flip * 100:.0f}% (n {len(v)})')
        rig = np.array([x[6] for x in moves])
        fl = np.array([x[7] for x in moves])
        even = np.array([x[10] == 'even' for x in moves])
        say(f'   (before v34 the score left these out; since then they are in it) the rig moved by 5%+ of its pull (one side more than the other) in {np.mean(abs(rig) >= 0.05) * 100:.0f}% of the moves, '
            f'the water by 3%+ in {np.mean(abs(fl) >= 0.03) * 100:.0f}%; of the "even" verdicts {np.mean((abs(rig[even]) >= 0.05) | (abs(fl[even]) >= 0.03)) * 100 if even.any() else 0:.0f}% had one of the two')

        say('\n-- yes against no, per decision: all rolls, and the arena\'s coin alone (like situations) — mean score, %, ± its error --')
        pairs = [('AI: ram', 'AI: no ram'), ('AI: close in', 'AI: keep the range'), ('AI: turn away', 'AI: hold on'),
                 ('AI: put off repairs', 'AI: repair under fire'), ('AI: run', 'AI: fight on'), ('AI: rake the cripple', 'AI: leave the cripple')] + \
                [v for v in TRICK_MOVES.values() if v[0] != 'AI: rake the cripple']
        by = collections.defaultdict(list)
        for x in moves:
            by[(x[0], x[9])].append((x[1], x[2] if x[2] is not None else 0.0, x[4]))

        def cell(v, k=0):
            v = [x[k] for x in v if x[k] is not None]
            return f'{np.mean(v) * 100:+5.1f} ±{np.std(v) / max(np.sqrt(len(v)), 1) * 100:3.1f} (n {len(v):4d})' if len(v) >= 3 else f'{"-":>19s}'
        say(f'   {"decision":22s} {"yes, his own":>19s} {"no, his own":>19s} | {"yes, coin":>19s} {"no, coin":>19s} | coin, before: yes / no | coin, 60 s: yes / no')
        for yes, no in pairs:
            if not by.get((yes, False)) and not by.get((yes, True)):
                continue
            say(f'   {yes[4:]:22s} {cell(by[(yes, False)])} {cell(by[(no, False)])} | {cell(by[(yes, True)])} {cell(by[(no, True)])} | '
                f'{cell(by[(yes, True)], 1)[:11]} / {cell(by[(no, True)], 1)[:11]} | {cell(by[(yes, True)], 2)[:11]} / {cell(by[(no, True)], 2)[:11]}')


def delta(tr, ship, foe, t0, w=20.0):
    """What each side lost over the window, as the move score counts it (shares): hull, crew, water, rig — ours and hers."""
    out = {}
    for who, key in ((ship, 'my'), (foe, 'her')):
        x = tr.get(who)
        if x is None or len(x.t) < 2:
            continue
        crew0 = max(x.v['crew'][0], 1)
        out[key + 'Hull'] = x.at('hull', t0) - x.at('hull', t0 + w)
        out[key + 'Crew'] = (x.at('crew', t0) - x.at('crew', t0 + w)) / crew0
        out[key + 'Flood'] = x.at('flood', t0 + w) - x.at('flood', t0)
        out[key + 'Rig'] = x.at('rig', t0) - x.at('rig', t0 + w)
    return out


def close_in(run, n, seed, yes_move='AI: close in', no_move='AI: keep the range', title='close in'):
    """v39 (2026-12-11, the user: "find out why he thinks of closing in where it never pays, and write rules that pay"):
    every close-in decision with the state at that moment (the record's 'decision' event) and its move score — yes against
    no, by the situation. Where yes beats no, closing in pays; where both are bad, the moment itself is wrong."""
    head(f'13 {title}: where it pays — move score yes / no by the situation at the decision (all rolls and coins)')
    ids = []
    for f in glob.glob(os.path.join(run, 'w*', 'arena_index.jsonl')):
        for line in open(f, encoding='utf-8'):
            try:
                ids.append((os.path.dirname(f), json.loads(line)['id']))
            except ValueError:
                pass
    random.seed(seed)
    ids = random.sample(ids, min(n, len(ids)))
    rows = []
    for wdir, bid in ids:
        p = glob.glob(os.path.join(wdir, 'battles', f'*{bid}*.jsonl.gz'))
        if not p:
            continue
        dec, score, klass, shots = [], {}, {}, []
        tr = collections.defaultdict(Track)
        try:
            for line in gzip.open(p[0], 'rt', encoding='utf-8'):
                if '"state"' in line[:16]:
                    d = json.loads(line)
                    tr[d['ship']].add(d)
                elif '"result"' in line[:16]:
                    d = json.loads(line)
                    shots.append((d['ship'], d['fired'], d.get('hpLost') or 0.0, d.get('crewKilled') or 0))
                elif '"arena"' in line[:16]:
                    d = json.loads(line)
                    klass[d['a']] = SHORT.get(d['aClass'], 'F')
                    klass[d['b']] = SHORT.get(d['bClass'], 'F')
                elif '"decision"' in line[:20] and yes_move in line:
                    d = json.loads(line)
                    if d.get('move') == yes_move and d.get('how') != 'gate':
                        dec.append(d)
                elif '"move"' in line[:16] and (yes_move in line or no_move in line):
                    d = json.loads(line)
                    if d['move'] in (yes_move, no_move):
                        score[(d['ship'], round(d['at'], 1))] = d['score']
        except (OSError, EOFError, ValueError):
            continue
        for d in dec:
            sc = score.get((d['ship'], round(d['t'], 1)))
            if sc is None:
                continue
            ours = min(d.get('portReload') or 0, d.get('stbdReload') or 0)
            t0, foe = d['t'], d.get('foe')
            win = [x for x in shots if t0 < x[1] <= t0 + 20]
            mine = [x for x in win if x[0] == d['ship']]
            hers = [x for x in win if x[0] == foe]
            rows.append(dict(go=d['go'], sc=sc, dist=d['dist'], other=d.get('foeOtherSideReload') or 0, side=d.get('foeSideReload') or 0,
                             abeam=abs(abs(d.get('aspect') or 0) - 90) < 35, lead=(d.get('hull') or 0) - (d.get('foeHull') or 0),
                             closing=d.get('closing') or 0, cls=klass.get(d['ship'], '?'), hull=d.get('hull') or 0, ours=ours,
                             flood=d.get('flood') or 0, holes=d.get('holes') or 0, worth=d.get('worth') or 0,
                             since=d.get('sinceFoeFired', -1), probe=d.get('how') == 'probe',
                             myV=len(mine), herV=len(hers), myHP=sum(x[2] for x in mine), herHP=sum(x[2] for x in hers),
                             myFirst=min([x[1] - t0 for x in mine], default=99), herFirst=min([x[1] - t0 for x in hers], default=99),
                             **delta(tr, d['ship'], foe, t0)))
    if not rows:
        say(f'no {title} decisions')
        return
    say(f'decisions {len(rows)} (yes {sum(r["go"] for r in rows)}, coin {sum(r["probe"] for r in rows)})')
    say('  the 20 s after: broadsides fired, hull HP they took, the first one after (s) — his / hers:')
    for go in (True, False):
        r = [x for x in rows if x['go'] == go]
        if r:
            say(f'    {"yes" if go else "no ":3s} volleys {m([x["myV"] for x in r]):.2f} / {m([x["herV"] for x in r]):.2f}   HP {m([x["myHP"] for x in r]):5.0f} / {m([x["herHP"] for x in r]):5.0f}   '
                f'first {np.median([x["myFirst"] for x in r]):4.1f} / {np.median([x["herFirst"] for x in r]):4.1f} s')
    say('  the 20 s after, lost as shares (what the move score is made of) — his / hers:')
    for go in (True, False):
        r = [x for x in rows if x['go'] == go and 'myHull' in x and 'herHull' in x]
        if r:
            say(f'    {"yes" if go else "no ":3s} hull {m([x["myHull"] for x in r]) * 100:5.1f} / {m([x["herHull"] for x in r]) * 100:5.1f}%   '
                f'crew {m([x["myCrew"] for x in r]) * 100:5.1f} / {m([x["herCrew"] for x in r]) * 100:5.1f}%   '
                f'water {m([x["myFlood"] for x in r]) * 100:+5.1f} / {m([x["herFlood"] for x in r]) * 100:+5.1f}%   '
                f'rig {m([x["myRig"] for x in r]) * 100:5.1f} / {m([x["herRig"] for x in r]) * 100:5.1f}%')

    def cell(v):
        v = [r['sc'] for r in v]
        return f'{np.mean(v) * 100:+6.1f} ±{np.std(v) / max(np.sqrt(len(v)), 1) * 100:4.1f} (n {len(v):4d})' if len(v) >= 5 else f'{"-":>21s}'

    def table(title, key, buckets):
        say(f'  {title}:')
        for name, test in buckets:
            r = [x for x in rows if test(x[key])]
            say(f'    {name:24s} yes {cell([x for x in r if x["go"]])}   no {cell([x for x in r if not x["go"]])}')
    table('distance', 'dist', [('< 200 m', lambda v: v < 200), ('200-275 m', lambda v: 200 <= v < 275), ('275-350 m', lambda v: 275 <= v < 350), ('350+ m', lambda v: v >= 350)])
    table('her OTHER side', 'other', [('loaded (<= 1 s)', lambda v: v <= 1), ('reloading', lambda v: v > 1)])
    table('her side to us, reload left', 'side', [('< 8 s', lambda v: v < 8), ('8-12 s', lambda v: 8 <= v < 12), ('12+ s', lambda v: v >= 12)])
    table('he is', 'abeam', [('abeam of her (in her arc)', lambda v: v), ('off her bow or stern', lambda v: not v)])
    table('hull, ours - hers', 'lead', [('behind (< -0.1)', lambda v: v < -0.1), ('even', lambda v: -0.1 <= v <= 0.1), ('ahead (> 0.1)', lambda v: v > 0.1)])
    table('closing speed', 'closing', [('opening (< 0)', lambda v: v < 0), ('closing 0-3 m/s', lambda v: 0 <= v < 3), ('closing 3+ m/s', lambda v: v >= 3)])
    table('our hull', 'hull', [('< 0.5', lambda v: v < 0.5), ('0.5-0.8', lambda v: 0.5 <= v < 0.8), ('0.8+', lambda v: v >= 0.8)])
    table('class', 'cls', [(c, (lambda c: lambda v: v == c)(c)) for c in 'VTF'])
    table('our water', 'flood', [('< 10%', lambda v: v < 0.1), ('10-20%', lambda v: 0.1 <= v < 0.2), ('20-35%', lambda v: 0.2 <= v < 0.35), ('35%+', lambda v: v >= 0.35)])
    table('our side: reload left (the sooner one)', 'ours', [('loaded (< 1 s)', lambda v: v < 1), ('1-5 s', lambda v: 1 <= v < 5), ('5+ s', lambda v: v >= 5)])
    table('worth he saw', 'worth', [('< 0.3', lambda v: v < 0.3), ('0.3-0.6', lambda v: 0.3 <= v < 0.6), ('0.6+', lambda v: v >= 0.6)])
    say('  her other side loaded AND distance:')
    for name, lo, hi in (('< 200 m', 0, 200), ('200-300 m', 200, 300), ('300+ m', 300, 9e9)):
        for ld in (True, False):
            r = [x for x in rows if lo <= x['dist'] < hi and (x['other'] <= 1) == ld]
            say(f'    {name:10s} other side {"loaded   " if ld else "reloading"} yes {cell([x for x in r if x["go"]])}   no {cell([x for x in r if not x["go"]])}')


HEAD_RE = re.compile(r'\[AI\] (\S+): decision — heading (\d+)° \(now (\d+)°, wind from (\d+)°\): (.*)')
TAC_RE = re.compile(r'\[AI\] (\S+): decision — a tactical repair \(flooding (\d+)%, (.+?)\): leaning')
WORTH_RE = re.compile(r'shot worth at (\d+) m \(.*taste x([\d.]+)/([\d.]+)/([\d.]+)\): Round ([\d.]+)% \(p (\d+) ?%\), Chain ([\d.]+)% \(p (\d+) ?%\), '
                      r'Grape ([\d.]+)% \(p (\d+) ?%\) → draws (\w+)')
wrap180 = lambda a: (a + 180) % 360 - 180


def research(run, B, n, seed):
    """Sections 14-18 (2026-12-11, the user's list of open problems after v39b_check): one reading of the sampled
    records for all five. Nothing here changes the game."""
    ids = []
    for f in glob.glob(os.path.join(run, 'w*', 'arena_index.jsonl')):
        for line in open(f, encoding='utf-8'):
            try:
                ids.append((os.path.dirname(f), json.loads(line)))
            except ValueError:
                pass
    random.seed(seed)
    ids = random.sample(ids, min(n, len(ids)))
    kind_of = lambda b: 'won' if 'won' in b['outcome'] else 'escaped' if 'escaped' in b['outcome'] else b['outcome']

    cat = collections.defaultdict(collections.Counter)            # 14: class group -> what he was doing -> ship-seconds
    cat_t = collections.defaultdict(lambda: collections.defaultdict(collections.Counter))
    ground_share = collections.defaultdict(lambda: [0, 0])          # (group, outcome) -> [ground seconds, fighting seconds]
    ends = collections.defaultdict(list)
    arc_rows, arc_stays, arc_exit = [], [], collections.Counter()   # 15
    by_range = collections.defaultdict(lambda: np.zeros(6))         # 16
    spells, close_rows, fired, draws, unfired, grape_volleys = collections.defaultdict(list), [], [], [], 0, 0
    tac = []                                                        # 17
    runs = []                                                       # 18
    edges = [0, 100, 175, 250, 350, 500, 1e9]

    for wdir, b in ids:
        p = glob.glob(os.path.join(wdir, 'battles', f'*{b["id"]}*.jsonl.gz'))
        if not p:
            continue
        dur = b['dur']
        c = cls(b['a'])
        grp = 'F' if c == 'F' else 'VT'
        st, want, hits, endlog = collections.defaultdict(list), collections.defaultdict(list), [], ''
        tac_log, score, dec = [], {}, {}
        try:
            for line in gzip.open(p[0], 'rt', encoding='utf-8'):
                tag = line[:20]
                if '"state"' in tag:
                    d = json.loads(line)
                    if d['t'] <= dur + 0.5 and d.get('dist') is not None:
                        st[d['ship']].append(d)
                elif '"hit"' in tag:
                    hits.append(json.loads(line)['t'])
                elif '"fire"' in tag:
                    d = json.loads(line)
                    fired.append((grp, d['dist'], d['ammo']))
                    grape_volleys += d['ammo'] == 'Grape'
                elif '"log"' in tag:
                    if 'decision — heading' in line:
                        d = json.loads(line)
                        g = HEAD_RE.match(d['text'])
                        if g:
                            want[g.group(1)].append((d['t'], float(g.group(2)), g.group(5)))
                    elif '[Battle]' in line and ('escaped —' in line or 'broke off' in line):
                        endlog = json.loads(line)['text']
                    elif 'a tactical repair (' in line and 'decision —' in line:
                        tac_log.append(json.loads(line))
                    elif 'shot worth at' in line:
                        g = WORTH_RE.search(json.loads(line)['text'])
                        if g:
                            draws.append([float(x) for x in g.groups()[:10]] + [g.group(11)])
                    elif 'draws the Grape, loads' in line and '[Cannons]' in line:
                        unfired += 1
                elif '"move"' in tag:
                    if 'AI: tactical repair' in line or 'AI: plain repair' in line:
                        d = json.loads(line)
                        score[(d['ship'], round(d['at'], 1))] = d['score']
                elif '"decision"' in tag:
                    if '"AI: tactical repair"' in line or '"AI: run"' in line:
                        d = json.loads(line)
                        dec.setdefault(d['move'], []).append(d)
        except (OSError, EOFError, ValueError):
            continue
        if len(st) != 2 or any(len(x) < 20 for x in st.values()):
            continue
        outcome = kind_of(b)
        side = {b['a']['ship']: ('a', 'b'), b['b']['ship']: ('b', 'a')}
        any_l = next(iter(st.values()))
        last_hit = max([h for h in hits if h <= dur], default=0.0)
        t_close = max([d['t'] for d in any_l if d['dist'] < 350], default=None)

        # ---- 14: how it ended, and every ship-second since the last moment under 350 m
        if outcome != 'won':
            a, cc = list(st.values())
            ea, ec = a[-1], cc[-1]
            how = 'time out' if outcome == 'time out' else 'broke off (quiet, nobody running)' if 'broke off' in endlog \
                else escape_rule(endlog) if 'over ' in endlog else 'no hits, one running'
            ends[how].append(dict(modes=tuple(sorted((ea['aiMode'], ec['aiMode']))), dist=ea['dist'], closing=m([d['closing'] for d in a[-10:]]),
                                  since_hit=dur - last_hit, cls=c))
        for ship, L in st.items():
            W, i, cur, prev, in_arc, was_hold = want.get(ship, []), 0, None, None, None, False
            since = None
            for d in L:
                while i < len(W) and W[i][0] <= d['t']:
                    cur = W[i]
                    i += 1
                # 16: time by range (one ship's states are enough for the range), spells within 175 m
                if ship == b['a']['ship']:
                    by_range[grp][int(np.searchsorted(edges, d['dist'], side='right')) - 1] += 1
                    if d['dist'] < 175:
                        since = d['t'] if since is None else since
                    elif since is not None:
                        spells[grp].append(d['t'] - since)
                        since = None
                if d['dist'] < 175 and d['aiMode'] in ('Approach', 'Broadside', 'Rake'):
                    close_rows.append((grp, d.get('portAmmo') == 'Grape' or d.get('stbdAmmo') == 'Grape', d['speed'], d['sail'], abs(d['closing'])))
                if cur is None:
                    prev = d
                    continue
                why, mode = cur[2], d['aiMode']
                line_to_her = d['heading'] + d['bearing']
                want_off = abs(wrap180(cur[1] - line_to_her))
                err = wrap180(cur[1] - d['heading'])
                rate = wrap180(d['heading'] - prev['heading']) / max(d['t'] - prev['t'], 0.1) if prev else 0.0
                ground = 'ground ahead' in why
                if mode in ('Approach', 'Broadside', 'Rake'):
                    g2 = ground_share[(grp, 'won' if outcome == 'won' else 'no winner')]
                    g2[0] += ground
                    g2[1] += 1
                if outcome in ('escaped', 'broke off') and t_close is not None and d['t'] >= t_close:
                    if mode in ('Retreat', 'Lure', 'Evade'):
                        k = '1 running (retreat, feint, evade)'
                    elif ground:
                        k = '2 steering round the ground'
                    elif why.startswith('volley'):
                        k = '3 onto a firing heading'
                    elif want_off > 75:
                        k = f'4 the tactic wants a heading over 75° off the line to her ({mode})'
                    elif abs(err) >= 45:
                        k = '5 turning back to her: ' + ('the long way round' if 'long way' in why else 'the wrong way' if rate * np.sign(err) < -0.3 else 'the short way')
                    else:
                        k = '6 on a heading for her'
                    cat[grp][k] += 1
                    tb = int((d['t'] - t_close) // 30) * 30
                    if tb <= 120:
                        cat_t[grp][tb][k[0]] += 1
                # ---- 15: the dead-arc hold
                hold = mode == 'Rake' and ('dead arc' in why or (was_hold and why.startswith('volley')))
                asp = abs(d.get('aspect', 90))
                arc = asp < 35 or asp > 145
                if hold:
                    sub = 'lying broadside to her end' if 'lying off' in why else 'onto a firing heading' if why.startswith('volley') \
                        else 'round the ground' if ground else 'rounding to her end'
                    arc_rows.append((grp, sub, arc, d['dist'], d['speed'], d.get('foeSpeed', 0), d['sail'], d['closing'],
                                     d['speed'] / max(np.radians(abs(d['turnRate'])), 1e-3)))
                    if arc and in_arc is None:
                        in_arc = d['t']
                    if not arc and in_arc is not None:
                        arc_stays.append(d['t'] - in_arc)
                        arc_exit['swung out of the arc' if d['dist'] < 290 else 'went out by distance'] += 1
                        in_arc = None
                elif in_arc is not None:
                    arc_stays.append(d['t'] - in_arc)
                    arc_exit['the hold ended (mode or plan changed)'] += 1
                    in_arc = None
                was_hold = hold
                prev = d
            if since is not None:
                spells[grp].append(L[-1]['t'] - since)

        # ---- 17: tactical repair
        dmap = {(d['ship'], round(d['t'], 1)): d for d in dec.get('AI: tactical repair', [])}
        for d in tac_log:
            g = TAC_RE.match(d['text'])
            if not g:
                continue
            k = (g.group(1), round(d['t'], 1))
            if k in score and k in dmap:
                dd = dmap[k]
                tac.append(dict(go=dd['go'], sc=score[k], what=re.sub(r'[\d.]+', '#', g.group(3)), aspect=abs(dd.get('aspect') or 0), dist=dd['dist'],
                                side=dd.get('foeSideReload') or 0))
        # ---- 18: the first "run" decision of a side
        seen = set()
        for d in dec.get('AI: run', []):
            s = d['ship']
            if d.get('how') == 'gate' or s in seen or s not in side:
                continue
            seen.add(s)
            me, op = side[s]
            out = 'won' if b[me]['won'] else 'lost' if b[op]['won'] else 'escaped' if b['outcome'] == ('A escaped' if me == 'a' else 'B escaped') else 'no winner otherwise'
            ret = [x for x in st[s] if x['t'] >= d['t'] and x['aiMode'] == 'Retreat']
            runs.append(dict(go=d['go'], out=out, rig=d['rig'] - d['foeRig'], lead=d['hull'] - d['foeHull'],
                             spd=m([x['speed'] for x in ret]), her=m([x.get('foeSpeed', 0) for x in ret])))

    # ------------------------------------------------------------------ 14
    head('14 no winner: where the battles without a winner come from')
    say('by wind and class (all battles of the run): battles, won / escaped / broke off / time out %, median length:')
    for c in CLASSES:
        for lo, hi in ((0, 3), (3, 6), (6, 9), (9, 12), (12, 99)):
            bb = [b for b in B if cls(b['a']) == c and cls(b['b']) == c and lo <= b['wind'] < hi]
            if len(bb) >= 8:
                k = collections.Counter(kind_of(b) for b in bb)
                say(f'  {c} wind {lo:2d}-{hi:2d} m/s  n {len(bb):4d}  ' + '  '.join(f'{x} {k[x] / len(bb) * 100:3.0f}%' for x in ('won', 'escaped', 'broke off', 'time out')) +
                    f'   {np.median([b["dur"] for b in bb]):4.0f} s   avg speed {m([s["avgSpeed"] for b in bb for s in (b["a"], b["b"])]):.1f} m/s')
    say('how they ended (sampled records): modes of the two at the end, the range, was it closing:')
    for how, v in sorted(ends.items(), key=lambda x: -len(x[1])):
        md = collections.Counter(x['modes'] for x in v).most_common(3)
        say(f'  {how:34s} n {len(v):4d}  {dict(collections.Counter(x["cls"] for x in v))}  range p50 {np.median([x["dist"] for x in v]):5.0f} m, '
            f'closing at the end {np.mean([x["closing"] > 1 for x in v]) * 100:.0f}%, opening {np.mean([x["closing"] < -1 for x in v]) * 100:.0f}%; '
            + ', '.join(f'{a}+{c2} {n2}' for (a, c2), n2 in md))
    say('steering round the ground, share of the time in fighting modes (Approach, Broadside, Rake):')
    for (g, o), (gs, tot) in sorted(ground_share.items()):
        say(f'  {g:2s} {o:9s} {gs / max(tot, 1) * 100:5.1f}% of {tot} ship-seconds')
    for g in sorted(cat):
        tot = sum(cat[g].values())
        say(f'{g}: escapes and break-offs, every ship-second from the last moment under 350 m to the end ({tot}):')
        for k, v in sorted(cat[g].items()):
            say(f'  {v / tot * 100:5.1f}%  {k}')
        say('  by the time since then (1 running / 2 ground / 3 firing heading / 4 tactic away / 5 turning back / 6 for her):')
        for tb in sorted(cat_t[g]):
            cc, t = cat_t[g][tb], sum(cat_t[g][tb].values())
            say(f'    {tb:3d}-{tb + 30:3d} s: ' + '  '.join(f'{x}: {cc[x] / t * 100:3.0f}%' for x in '123456'))

    # ------------------------------------------------------------------ 15
    head('15 dead arc: the hold off her bow or stern')
    if arc_rows:
        for g in ('VT', 'F'):
            X = [r for r in arc_rows if r[0] == g]
            if len(X) < 50:
                continue
            say(f'{g}: {len(X)} ship-seconds of the hold; in her dead arc (within 35° of her keel) {m([r[2] for r in X]) * 100:.0f}%; '
                f'range p25/50/75 {np.percentile([r[3] for r in X], [25, 50, 75]).round().tolist()} m; his speed p50 {np.median([r[4] for r in X]):.1f} m/s, hers {np.median([r[5] for r in X]):.1f}; '
                f'sail {m([r[6] for r in X]):.2f} (all set {m([r[6] > 0.95 for r in X]) * 100:.0f}% of the time); his turning circle now p50 {np.median([r[8] for r in X]):.0f} m radius')
            for sub in ('rounding to her end', 'lying broadside to her end', 'onto a firing heading', 'round the ground'):
                Y = [r for r in X if r[1] == sub]
                if len(Y) >= 20:
                    say(f'  {sub:27s} {len(Y) / len(X) * 100:4.0f}% of the hold  in the arc {m([r[2] for r in Y]) * 100:3.0f}%  range p50 {np.median([r[3] for r in Y]):4.0f} m  '
                        f'speed {np.median([r[4] for r in Y]):4.1f} / hers {np.median([r[5] for r in Y]):4.1f}  sail {m([r[6] for r in Y]):.2f}')
            for lo, hi in ((0, 100), (100, 200), (200, 290), (290, 9999)):
                Y = [r for r in X if lo <= r[3] < hi]
                say(f'  at {lo:3d}-{hi:4d} m: {len(Y) / len(X) * 100:4.0f}% of the hold, in the arc {m([r[2] for r in Y]) * 100 if Y else 0:3.0f}%')
        if arc_stays:
            say(f'stays in the arc: n {len(arc_stays)}, lasting p25/50/75/90 {np.percentile(arc_stays, [25, 50, 75, 90]).round().tolist()} s; ended: {dict(arc_exit)}')
    else:
        say('no dead-arc hold in the sample')

    # ------------------------------------------------------------------ 16
    head('16 grape: time in its range, and what is fired there')
    for g in sorted(by_range):
        t = by_range[g]
        say(f'{g}: share of battle time at 0-100 / 100-175 / 175-250 / 250-350 / 350-500 / 500+ m: {(t / t.sum() * 100).round(1).tolist()}')
        sp = spells[g]
        if sp:
            say(f'  spells within 175 m: {len(sp)}, lasting p25/50/75/90 {np.percentile(sp, [25, 50, 75, 90]).round().tolist()} s')
        X = [r for r in close_rows if r[0] == g]
        if X:
            say(f'  within 175 m in a fighting mode: own speed p50 {np.median([r[2] for r in X]):.1f} m/s, sail {m([r[3] for r in X]):.2f}, the range changing {np.median([r[4] for r in X]):.1f} m/s (p50); '
                f'grape in a side {m([r[1] for r in X]) * 100:.0f}% of that time')
        for lo, hi in ((0, 100), (100, 175), (175, 250)):
            ff = [f for f in fired if f[0] == g and lo <= f[1] < hi]
            if ff:
                say(f'  broadsides fired at {lo}-{hi} m: {len(ff)}; ' + ', '.join(f'{k} {v / len(ff) * 100:.0f}%' for k, v in collections.Counter(f[2] for f in ff).most_common()))
    if draws:
        say('his own shot-worth draws (worth = share of her defeat a minute, as he reckons it):')
        for lo, hi in ((0, 100), (100, 175), (175, 250), (250, 350)):
            R = np.array([x[:10] for x in draws if lo <= x[0] < hi])
            picks = [x[10] for x in draws if lo <= x[0] < hi]
            if len(R) < 20:
                continue
            reach = R[:, 8] > 0
            say(f'  {lo:3d}-{hi:3d} m: draws {len(R):5d}; grape reaches in {reach.mean() * 100:3.0f}%; worth Round {R[:, 4].mean():4.0f}%, Grape {R[reach, 8].mean() if reach.any() else 0:4.0f}%; '
                f'drawn: ' + ', '.join(f'{k} {v / len(picks) * 100:.0f}%' for k, v in collections.Counter(picks).most_common()))
    say(f'grape broadsides fired {grape_volleys}; grape drawn out of the guns unfired (a reload lost each time) {unfired}')

    # ------------------------------------------------------------------ 17
    head('17 tactical repair: yes / no by the window he saw and by where he lay (move score, %)')

    def cell(v):
        v = [r['sc'] for r in v]
        return f'{np.mean(v) * 100:+6.1f} ±{np.std(v) / max(np.sqrt(len(v)), 1) * 100:4.1f} (n {len(v):3d})' if len(v) >= 5 else f'{"-":>20s}'
    say(f'decisions {len(tac)} (yes {sum(r["go"] for r in tac)}). "no" repairs too, at once, but goes on fighting; "yes" turns stern to her while the men work')
    for w, _ in collections.Counter(r['what'] for r in tac).most_common():
        r = [x for x in tac if x['what'] == w]
        say(f'  {w:44s} yes {cell([x for x in r if x["go"]])}   no {cell([x for x in r if not x["go"]])}')
    for name, key, bk in (('he is off her bow, °', 'aspect', ((0, 50), (50, 130), (130, 181))), ('distance, m', 'dist', ((0, 150), (150, 250), (250, 350), (350, 9999))),
                          ('her side toward him, reload left, s', 'side', ((0, 1), (1, 8), (8, 99)))):
        say(f'  {name}:')
        for lo, hi in bk:
            r = [x for x in tac if lo <= x[key] < hi]
            say(f'    {lo:4d}-{hi:4d}   yes {cell([x for x in r if x["go"]])}   no {cell([x for x in r if not x["go"]])}')

    # ------------------------------------------------------------------ 18
    head('18 retreat: what follows the first "run" / "fight on" of a side')
    for go in (True, False):
        r = [x for x in runs if x['go'] == go]
        if r:
            cc = collections.Counter(x['out'] for x in r)
            say(f'{"run" if go else "fight on":8s} n {len(r):4d}: ' + ', '.join(f'{k} {v / len(r) * 100:.0f}%' for k, v in cc.most_common()) +
                f'   (hull lead at the decision {m([x["lead"] for x in r]):+.2f})')
    for name, test in (('his rig better by 10%+', lambda x: x > 0.1), ('rigs alike', lambda x: abs(x) <= 0.1), ('his rig worse by 10%+', lambda x: x < -0.1)):
        r = [x for x in runs if x['go'] and test(x['rig'])]
        if len(r) >= 8:
            cc = collections.Counter(x['out'] for x in r)
            say(f'  run, {name:22s} n {len(r):4d}: ' + ', '.join(f'{k} {v / len(r) * 100:.0f}%' for k, v in cc.most_common()) +
                f'; his speed running {np.nanmean([x["spd"] for x in r]):.1f} m/s, hers {np.nanmean([x["her"] for x in r]):.1f}')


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
    if '--only' in args and args[args.index('--only') + 1] == 'research':   # sections 14-18 alone -> analysis_research.txt
        research(run, B, min(n, 500), seed)
        with open(os.path.join(run, 'analysis_research.txt'), 'w', encoding='utf-8') as f:
            f.write('\n'.join(out_lines) + '\n')
        return
    if '--only' in args and args[args.index('--only') + 1] == 'decisions':
        decisions(run, min(n, 500), seed)
        with open(os.path.join(run, 'analysis_decisions.txt'), 'w', encoding='utf-8') as f:
            f.write('\n'.join(out_lines) + '\n')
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
        decisions(run, min(n, 500), seed)
        close_in(run, min(n, 500), seed)
        close_in(run, min(n, 500), seed, 'AI: put off repairs', 'AI: repair under fire', 'put off repairs')
        research(run, B, min(n, 500), seed)
    with open(os.path.join(run, 'analysis.txt'), 'w', encoding='utf-8') as f:
        f.write('\n'.join(out_lines) + '\n')
    print('\n->', os.path.join(run, 'analysis.txt'))


if __name__ == '__main__':
    if hasattr(sys.stdout, 'reconfigure'):
        sys.stdout.reconfigure(encoding='utf-8')
    main()
