"""Arena analysis: what the captains' characters really do, and where the balance is off (MECHANICS.md M20.7).

    python arena_analysis.py <run dir> [--volleys N] [--seed S]
    python arena_analysis.py <run A> --pair <run B>     runs with the same seeds, battle n against n (M20.10)
    python arena_analysis.py <run A> --diverge <run B>  the same two runs: when and why the twins part, the noise of every number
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
  19 v40        (2026-12-12, research after v40_check; every record of the run; --only v40 -> analysis_v40.txt) silence in
                reach (under 350 m, both sides loaded, no broadside for 30 s: what he did, the bot's own last check), turns
                onto a firing heading that gave no broadside, the ground watch (where a way round starts, by map theme),
                heading flips and sail orders a minute, turns with and without sail taken in, sail by mode, what ends the
                dead-arc hold and whether he has the way to keep up with her swing, the moment of "approach gets nowhere",
                rams (hull lost before / after the blow), the Range axis by distance band, grape drawn unfired by reason,
                what follows "run", the last 300 s by outcome
  21 character  (2026-12-12, issue 96; every record; --only character -> analysis_character.txt) is the leaning felt,
                per decision rather than per battle: every `decision` event — how decided (roll / probe / gate / veto),
                go share, go - chance; for the rolls the go share by leaning band and its slope (meant 1.00 = the leaning
                alone decides, formula = the event's chance against the leaning, measured, clustered error) with a
                verdict; rolls a battle and seconds between re-rolls (RollHold); the text-only rolls (back into the
                fight, grape near), the yards (time share) and the rolls seen but not parsed
--pair also prints (issue 96) checkpoints for a sequential check — B - A of no winner / A won / length on the first 100,
200, 400, 800, 1200… battles, Pocock |z| >= 2.41, futility inside ±--effect pp (3) / ±--effect-len min (0.5) — the
paired battles needed for 2 / 3 / 5 pp, and, with records in both runs, every decision's go share A against B.
One battle by hand: --list <outcome text>, --trace <battle id> [--from T] [--to T] [--step N] (see trace()).
Change it when a question needs it; keep the sections and their order so runs compare.
"""
import collections
import glob
import gzip
import json
import math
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


def clean_turn(d):
    """A turn record that went where it was planned (2026-12-12, #104): the record's turn is one swing and may carry several
    of the bot's orders, while its plan is the first one's — real / plan over such swings read 2.45 for fast tacks. From v42
    the record has "wantJumps" (the wanted heading jumped > 30° during the turn: 0 = one order); before, the turn made within
    ±20% of the degrees planned."""
    if 'wantJumps' in d:
        return d['wantJumps'] == 0
    pd = d.get('planDeg', 0)
    return pd >= 20 and abs(abs(d['deg']) - pd) <= 0.2 * pd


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
        pl = [x['dur'] / x['plan'] for x in v if x.get('plan', 0) > 1 and clean_turn(x)]   # #104: clean turns only
        say(f'  {k:5s} n {len(v):5d}  {med(lambda x: abs(x["deg"])):.0f}°  {med(lambda x: x["dur"]):.0f} s  '
            f'speed {med(lambda x: x["speedIn"]):.1f} / {med(lambda x: x["speedMin"]):.1f} / {med(lambda x: x["speedOut"]):.1f}  '
            f'exchange {np.mean([x["exchange"] for x in v]):+.3f}' + (f'  real/plan p50 {np.median(pl):.2f} (clean turns n {len(pl)})' if pl else ''))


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


TRACE_SKIP = ('gun ports under water', 'no volley for', 'loaded, holds fire', 'shot worth at', 'gunnery vs', 'accuracy at', 'spread at', '[Pennants]', 'position —', 'knowledge —', 'aim ', 'memory —')


def list_battles(run, what):
    """--list <text>: the battles whose outcome has the text ('' = all) — id, classes, levels, wind, map, length."""
    B, _ = load(run)
    for b in sorted(B, key=lambda b: b['id']):
        if what in b['outcome']:
            say(f'{b["id"]}  w{b["worker"]:<2d} {b["outcome"]:10s} {cls(b["a"])}{cls(b["b"])} {b["a"]["level"]:6s}/{b["b"]["level"]:6s} wind {b["wind"]:4.1f} from {b["windFrom"]:3.0f}°  '
                f'{b.get("mapTheme", "?"):16s} {b["dur"]:4.0f} s  hull {b["a"]["hp"]:.2f}/{b["b"]["hp"]:.2f}  shore {b["a"]["shoreHits"]}/{b["b"]["shoreHits"]}')


def trace(run, bid, t0, t1, step):
    """--trace <battle id> [--from T] [--to T] [--step N]: one battle second by second — both ships' states every N s
    (mode, range, her off his bow, his way and sail, heading, angle to the wind, hull, helm) and every line the bot
    logged between (the noisy ones left out). A negative --from / --to counts back from the end. For following by
    hand what the sections only count (M20.7)."""
    p = glob.glob(os.path.join(run, 'w*', 'battles', f'*{bid}*.jsonl.gz'))
    if not p:
        say('no such battle', bid)
        return
    ev = []
    for line in gzip.open(p[0], 'rt', encoding='utf-8'):
        try:
            ev.append(json.loads(line))
        except ValueError:
            pass
    end = max(d['t'] for d in ev)
    t0 = end + t0 if t0 < 0 else t0
    t1 = end + t1 if t1 <= 0 else t1
    for d in ev:
        if d['e'] == 'arena':
            say(f'{bid}: {d["a"]} {SHORT.get(d["aClass"], "F")} {d["aLevel"]} against {d["b"]} {SHORT.get(d["bClass"], "F")} {d["bLevel"]}; length {end:.0f} s')
    nxt = collections.defaultdict(lambda: -1e9)
    for d in ev:
        t = d['t']
        if t < t0 or t > t1:
            continue
        e = d['e']
        if e == 'state':
            if t >= nxt[d['ship']]:
                nxt[d['ship']] = t + step - 0.5
                say(f'{t:6.0f} {d["ship"][:6]:6s} {d.get("aiMode", "?"):9s} range {d.get("dist", 0):5.0f} she {d.get("bearing", 0):+5.0f}° off his bow, he {d.get("aspect", 0):+5.0f}° off hers | '
                    f'way {d["speed"]:4.1f} sail {d["sail"]:.2f} helm {d["helm"]:+.1f} hdg {d["heading"]:3.0f}° twa {d["twa"]:+4.0f} | hull {d["hull"]:.2f} rig {d["rig"]:.2f} water {d["flood"]:.2f} '
                    f'| guns {d.get("portAmmo", "?")[:2]} {d.get("portReload", 0):2.0f}s / {d.get("stbdAmmo", "?")[:2]} {d.get("stbdReload", 0):2.0f}s | at {d["x"]:5.0f},{d["z"]:5.0f}')
        elif e == 'log':
            x = d['text']
            if ('[AI]' in x or '[Battle]' in x or '[Shore]' in x or '[Cannons]' in x or '[Collisions]' in x) and not any(k in x for k in TRACE_SKIP):
                say(f'{t:6.0f}   · {x[:260]}')
        elif e in ('fire', 'shore', 'collision', 'turn', 'sailcut', 'end'):
            keep = {k: (round(v, 1) if isinstance(v, float) else v) for k, v in d.items()
                    if k in ('ship', 'side', 'ammo', 'guns', 'dist', 'speed', 'share', 'kind', 'deg', 'dur', 'plan', 'planDeg', 'speedIn', 'speedMin', 'speedOut', 'sailIn', 'sailMin',
                             'ended', 'from', 'low', 'to', 'striker', 'outcome', 'struck', 'hp')}
            say(f'{t:6.0f}   = {e} {keep}')


NOVOLLEY_RE = re.compile(r'\[AI\] (\S+): no volley for (\d+) s — (\w+), (\d+) m, speed ([\d.-]+) m/s.*?\| Port (.*?) \| Starboard (.*)$')
SAIL_RE = re.compile(r'\[AI\] (\S+): sail (\d)/3 tiers')
GROUND_RE = re.compile(r'\[AI\] (\S+): ground ahead in (-?\d+) s \(risk ([\d.]+)\) — bears away to (\d+)° \(risk ([\d.]+)\), turning [^,]+, holds it till clear \((starts|a clearly better way)\)')
CLEAR_RE = re.compile(r'\[AI\] (\S+): round the ground — (.+?) \((\d+) s\)')
STALL_RE = re.compile(r'\[AI\] (\S+): approach gets nowhere \((\d+) → (\d+) m in 20 s\)')
MODE_RE = re.compile(r'\[AI\] (\S+): (\w+) → (\w+) \(')
TIGHT_RE = re.compile(r'\[AI\] (\S+): takes in sail to turn tighter \((\d+)° left: (\d+) s at (\d)/3, (\d+) s under (\d)/3; way needed ([\d.]+)\)')
REDRAW_RE = re.compile(r'\[AI\] (\S+): decision — (\w+): draws the (\w+) \(can\'t reach the enemy at (\d+) m')
RIGX_RE = re.compile(r'\[AI\] (\S+): her rig is worse off .* — (uses her slowness|fights on as before)')


GAVEUP_RE = re.compile(r'gave up \(heading off (-?[\d.]+)°, turning (-?[\d.]+)°/s of ([\d.]+), speed (-?[\d.]+) m/s; last check: (.*)\)$')


def why_no_shot(x):
    """One side's 'last check' of a 'no volley for N s' line, as a kind (the numbers out)."""
    x = x.split('last check: ')[-1]
    if 'reloading' in x[:40]:
        return 'reloading'
    plan = 'turning onto it' if 'turning onto it' in x else 'planned' if x.rstrip().endswith('planned') else None
    g = re.search(r'no plan(?:: (.*))?$', x)
    if g:
        plan = 'no plan: ' + re.sub(r'[\d.]+', '#', g.group(1) or 'none')
    first = re.sub(r'[\d.]+', '#', x.split(',')[0].split(':')[0])[:40]
    return f'{first} / {plan}' if plan else first


def v40_research(run, B):
    """Section 19 (2026-12-12, the brief "what did not move / got worse after v40"): one reading of EVERY record of the
    run (not a sample: the cuts are thin). Nothing here changes the game."""
    head('19 v40 research: silence in reach, the ground watch, flip-flops, turns and sail, the hold, stalls, rams, the end')
    wrap = wrap180
    silent = collections.Counter()                # what a ship in reach with a loaded side and no volley was doing
    silent_why = collections.Counter()            # the bot's own "last check" of the side toward her
    reach_s = 0
    first_volley, no_volley_battles = [], 0
    g_start, g_len, g_replans = [], [], []        # ground escapes: (s to the ground, speed, ...), lengths, replans in one
    g_share = collections.defaultdict(lambda: [0, 0])   # speed band -> [escaping ship-s, fighting ship-s]
    theme = collections.defaultdict(collections.Counter)
    theme_ground = collections.defaultdict(lambda: [0, 0])
    flips, sail_orders, ship_min = 0, 0, 0.0
    turns_ = []
    tight = []
    tiers = collections.defaultdict(lambda: np.zeros(4))   # mode -> ship-s at sail < 0.4 / 0.4-0.85 / 0.85+, sum of speed
    hold_next, hold_len, rigx = collections.Counter(), [], collections.Counter()
    stall_rows = []
    ram_rows = []
    tail = collections.defaultdict(list)          # outcome -> per battle last-300-s numbers
    rng = collections.defaultdict(lambda: collections.defaultdict(lambda: np.zeros(3)))   # range third -> distance band -> [s, own hull lost, her hull lost]
    rng_in = collections.defaultdict(list)
    redraw = collections.Counter()
    gave, gave_why, dropped, dropped_n, gave_off, gave_rate = collections.Counter(), collections.Counter(), collections.Counter(), [0], [], []
    dropped_planned = collections.Counter()       # 2026-12-12: the reason of the side that was planned (its last volley heading call)
    run_rows = []
    quiet_end = []
    feint_n = collections.Counter()
    fire_turns, hold_feas = [], []
    for f in glob.glob(os.path.join(run, 'w*', 'arena_index.jsonl')):
        for line in open(f, encoding='utf-8'):
            try:
                b = json.loads(line)
            except ValueError:
                continue
            p = glob.glob(os.path.join(os.path.dirname(f), 'battles', f'*{b["id"]}*.jsonl.gz'))
            if not p:
                continue
            st, logs, fires, turns_b, blows, decs = collections.defaultdict(list), [], [], [], [], []
            try:
                for ln in gzip.open(p[0], 'rt', encoding='utf-8'):
                    tag = ln[:22]
                    if '"state"' in tag:
                        d = json.loads(ln)
                        if d.get('dist') is not None and d['t'] <= b['dur'] + 0.5:
                            st[d['ship']].append(d)
                    elif '"log"' in tag:
                        if '[AI]' in ln and ('no volley for' in ln or 'tiers' in ln or 'ground' in ln or 'gets nowhere' in ln or ' → ' in ln or 'turn tighter' in ln
                                             or 'draws the' in ln or 'her rig is worse' in ln or 'decision — heading' in ln or 'gave up (' in ln or 'plan dropped' in ln):
                            logs.append(json.loads(ln))
                    elif '"fire"' in tag:
                        fires.append(json.loads(ln))
                    elif '"turn"' in tag:
                        turns_b.append(json.loads(ln))
                    elif '"collision"' in tag:
                        blows.append(json.loads(ln))
                    elif '"decision"' in tag and ('"AI: ram"' in ln or '"AI: run"' in ln):
                        decs.append(json.loads(ln))
            except (OSError, EOFError, ValueError):
                continue
            if len(st) != 2 or any(len(x) < 20 for x in st.values()):
                continue
            dur, c = b['dur'], cls(b['a'])
            grp = 'F' if c == 'F' else 'VT'
            outcome = 'won' if 'won' in b['outcome'] else 'escaped' if 'escaped' in b['outcome'] else b['outcome']
            th = b.get('mapTheme', '?')
            theme[th][outcome] += 1
            sides = {b['a']['ship']: b['a'], b['b']['ship']: b['b']}
            ft = sorted(x['t'] for x in fires)
            first_volley.append(ft[0] if ft else dur)
            no_volley_battles += not ft
            fire_t = collections.defaultdict(list)
            for x in fires:
                fire_t[x['ship']].append(x['t'])
            ship_min += 2 * dur / 60
            # ---- the bot's lines, by ship
            want, esc, novol, tl = (collections.defaultdict(list) for _ in range(4))
            vside = {}                                # ship -> the side of his last heading call if it was "volley …", else None
            open_esc, stalls_b = {}, []
            for d in logs:
                x, t = d['text'], d['t']
                g = HEAD_RE.match(x)
                if g:
                    W = want[g.group(1)]
                    h = float(g.group(2))
                    if W and t - W[-1][0] <= 4 and abs(wrap(h - W[-1][1])) > 90:
                        flips += 1
                    W.append((t, h, g.group(5)))
                    mv_ = re.match(r'volley (Port|Starboard)', g.group(5))
                    vside[g.group(1)] = mv_.group(1) if mv_ else None
                    continue
                if SAIL_RE.match(x):
                    sail_orders += 1
                    continue
                g = GROUND_RE.match(x)
                if g:
                    s = g.group(1)
                    if g.group(6) == 'starts':
                        open_esc[s] = [t, 0]
                        esc[s].append((t, float(g.group(2))))
                    elif s in open_esc:
                        open_esc[s][1] += 1
                    continue
                g = CLEAR_RE.match(x)
                if g:
                    g_len.append(int(g.group(3)))
                    if g.group(1) in open_esc:
                        g_replans.append(open_esc.pop(g.group(1))[1])
                    continue
                g = NOVOLLEY_RE.match(x)
                if g:
                    novol[g.group(1)].append((t, why_no_shot(g.group(6)), why_no_shot(g.group(7))))
                    continue
                if ': volley ' in x and '— gave up (' in x:
                    g = GAVEUP_RE.search(x)
                    if g:
                        gave['all'] += 1
                        gave_off.append(abs(float(g.group(1))))
                        gave_rate.append(abs(float(g.group(2))) / max(float(g.group(3)), 0.1))
                        gave_why[re.sub(r'-?[\d.]+', '#', g.group(5))[:70]] += 1
                    continue
                if 'volley plan dropped — ' in x:
                    for part in x.split('volley plan dropped — ')[1].split('; Starboard: '):
                        dropped[re.sub(r'-?[\d.]+', '#', part.replace('Port: ', ''))[:70]] += 1
                    dropped_n[0] += 1
                    gd = re.match(r'\[AI\] (\S+): volley plan dropped — Port: (.*); Starboard: (.*)$', x)
                    had = vside.get(gd.group(1)) if gd else None
                    dropped_planned[re.sub(r'-?[\d.]+', '#', gd.group(2 if had == 'Port' else 3))[:70] if had else
                                    'the planned side not known (no volley heading call before it)'] += 1
                    continue
                g = STALL_RE.match(x)
                if g:
                    stalls_b.append([g.group(1), t, float(g.group(2)), float(g.group(3))])
                    continue
                g = TIGHT_RE.match(x)
                if g:
                    tl[g.group(1)].append(t)
                    tight.append((float(g.group(2)), float(g.group(3)), int(g.group(4)), float(g.group(5)), int(g.group(6)), float(g.group(7))))
                    continue
                g = REDRAW_RE.match(x)
                if g:
                    S = st.get(g.group(1), [])
                    near = min(S, key=lambda q: abs(q['t'] - t)) if S else None
                    if g.group(3) == 'Grape' and near:
                        dd = float(g.group(4))
                        redraw['she is nearly done (hull < 15%): round shot instead' if near.get('foeHull', 1) < 0.15
                               else f'out of its reach, at {"under 250" if dd < 250 else "250-350" if dd < 350 else "350+"} m'] += 1
                    continue
                g = RIGX_RE.match(x)
                if g:
                    rigx[g.group(2)] += 1
                    continue
                g = MODE_RE.match(x)
                if g and g.group(3) == 'Lure':
                    feint_n[g.group(1) + b['id']] += 1
            for ship, L in st.items():
                me = sides.get(ship)
                if me is None:
                    continue
                W, i, cur = want[ship], 0, None
                FT, fi, last_fire = fire_t[ship], 0, -99.0
                NV, ni, nv = novol[ship], 0, None
                third = 'close' if me['captain']['axes']['range'] < 0.33 else 'far' if me['captain']['axes']['range'] > 0.67 else None
                hold_since, prev, in175 = None, None, 0
                for d in L:
                    t = d['t']
                    while i < len(W) and W[i][0] <= t:
                        cur = W[i]
                        i += 1
                    while fi < len(FT) and FT[fi] <= t:
                        last_fire = FT[fi]
                        fi += 1
                    while ni < len(NV) and NV[ni][0] <= t:
                        nv = NV[ni]
                        ni += 1
                    why, mode = (cur[2] if cur else ''), d['aiMode']
                    ground = 'ground ahead' in why
                    fighting = mode in ('Approach', 'Broadside', 'Rake')
                    if fighting:
                        k = '0-3 m/s' if d['speed'] < 3 else '3-6 m/s' if d['speed'] < 6 else '6-9 m/s' if d['speed'] < 9 else '9+ m/s'
                        g_share[(grp, k)][0] += ground
                        g_share[(grp, k)][1] += 1
                        theme_ground[th][0] += ground
                        theme_ground[th][1] += 1
                    tiers[mode][0 if d['sail'] < 0.4 else 1 if d['sail'] < 0.85 else 2] += 1
                    tiers[mode][3] += d['speed']
                    # in reach, both sides loaded, no volley of his for 30 s: what is he doing
                    if d['dist'] < 350 and d.get('portReload', 1) <= 0 and d.get('stbdReload', 1) <= 0 and d.get('portGuns', 0) + d.get('stbdGuns', 0) > 0:
                        reach_s += 1
                        if t - last_fire > 30:
                            k = 'running (retreat, feint, evade)' if mode in ('Retreat', 'Lure', 'Evade') else 'round the ground' if ground \
                                else 'onto a firing heading' if why.startswith('volley') else f'{mode}: the tactic steers'
                            silent[k] += 1
                            if nv and t - nv[0] < 6:
                                silent_why[nv[1] if d.get('bearing', 0) < 0 else nv[2]] += 1   # she is to port of his bow: the port side's check
                    # the hold: what follows it
                    hold = mode == 'Rake' and 'dead arc' in why
                    if hold and hold_since is None:
                        hold_since = t
                    if not hold and hold_since is not None and not (mode == 'Rake' and why.startswith('volley')):
                        hold_len.append(t - hold_since)
                        hold_since = None
                        hold_next[f'{mode}: {why.split(":")[0].split(";")[0][:40]}' + ('; round the ground' if ground else '')] += 1
                    # the range axis: time and the exchange by distance band
                    if third and prev is not None and fighting:
                        band = 0 if d['dist'] < 100 else 1 if d['dist'] < 175 else 2 if d['dist'] < 250 else 3 if d['dist'] < 350 else 4 if d['dist'] < 500 else 5
                        r = rng[third][band]
                        r[0] += t - prev['t']
                        r[1] += max(prev['hull'] - d['hull'], 0)
                        r[2] += max(prev.get('foeHull', 1) - d.get('foeHull', 1), 0)
                    in175 += d['dist'] < 175
                    prev = d
                if third:
                    first = next((x for x in L if x['dist'] < 175), None)
                    rng_in[third].append((in175 / max(len(L), 1), first['hull'] if first else None, first['t'] if first else None, me['won']))
                for t, secs in esc[ship]:
                    near = min(L, key=lambda q: abs(q['t'] - t))
                    g_start.append((secs, near['speed']))
                # turns onto a firing heading: a run of "volley …" heading calls — did a broadside come of it
                k = 0
                while k < len(W):
                    if not W[k][2].startswith('volley'):
                        k += 1
                        continue
                    j = k
                    while j + 1 < len(W) and W[j + 1][2].startswith('volley'):
                        j += 1
                    t_a, t_b = W[k][0], (W[j + 1][0] if j + 1 < len(W) else L[-1]['t'])
                    nxt = W[j + 1][2] if j + 1 < len(W) else 'the end'
                    near = min(L, key=lambda q: abs(q['t'] - t_a))
                    fire_turns.append(dict(key=(b['id'], ship), ta=t_a, tb=t_b, dur=t_b - t_a, fired=any(t_a <= x <= t_b + 3 for x in FT), dist=near['dist'], v=near['speed'],
                                           swing=abs(wrap(W[k][1] - near['heading'])), ground=any('ground ahead' in W[q][2] for q in range(k, j + 1)),
                                           tight=any(t_a - 1 <= x <= t_b for x in tl[ship]),
                                           then='round the ground' if 'ground ahead' in nxt else nxt.split(':')[0][:28]))
                    k = j + 1
                # the hold: can he keep up with her swing — her turn rate (hard over, as she is) × the range against his way
                her = {int(q['t']): q for q in st.get(L[0].get('foe'), [])}
                i2, cur2 = 0, None
                for d in L:
                    while i2 < len(W) and W[i2][0] <= d['t']:
                        cur2 = W[i2]
                        i2 += 1
                    o = her.get(int(d['t']))
                    if o and cur2 and d['aiMode'] == 'Rake' and 'dead arc' in cur2[2]:
                        asp = abs(d.get('aspect', 90))
                        hold_feas.append((np.radians(o.get('turnRate', 0)) * d['dist'], d['speed'], o.get('turnRate', 0), o['speed'], asp < 35 or asp > 145, o.get('rig', 1), d['dist']))
            # ---- turns
            for d in turns_b:
                if abs(d['deg']) >= 60 and d.get('plan', 0) > 1:
                    began = d['t'] - d['dur']
                    took = any(began - 2 <= x <= d['t'] for x in tl[d['ship']])
                    turns_.append((d['kind'], abs(d['deg']), d['dur'], d['plan'], d['speedIn'], d['speedMin'], d.get('sailIn', 1), d.get('sailMin', 1), took, grp, d.get('planDeg', 0), clean_turn(d)))
            # ---- stalls: the state at the stall
            for r in stalls_b:
                L = st.get(r[0], [])
                near = min(L, key=lambda q: abs(q['t'] - r[1])) if L else None
                W = [x for x in want[r[0]] if x[0] <= r[1]]
                if near:
                    o = min(st[near['foe']], key=lambda q: abs(q['t'] - r[1])) if near.get('foe') in st else None
                    stall_rows.append(dict(d0=r[2], d1=r[3], sail=near['sail'], v=near['speed'], her=near.get('foeSpeed', 0), twa=abs(near['twa']), off=abs(near['bearing']),
                                           hermode=o['aiMode'] if o else '?', ground='ground ahead' in (W[-1][2] if W else '')))
            # ---- rams: hull lost before and after the blow; the first "run" of a side
            for d in decs:
                s, t0 = d['ship'], d['t']
                L = st.get(s, [])
                if not d.get('go') or d.get('how') == 'gate' or len(L) < 5:
                    continue
                if d['move'] == 'AI: ram':
                    hit = [x for x in blows if x.get('striker') == s and x.get('kind') == 'Ram' and 0 <= x['t'] - t0 <= 60]
                    tt, hh = [q['t'] for q in L], [q['hp'] for q in L]
                    hp = lambda t: float(np.interp(t, tt, hh))
                    win = d.get('window', 20)
                    t_hit = hit[0]['t'] if hit else None
                    ram_rows.append(dict(reck=d.get('riskHP', 0), win=win, hit=bool(hit), t_hit=(t_hit - t0) if hit else None,
                                         before=hp(t0) - hp(min(t_hit, t0 + win)) if hit else hp(t0) - hp(t0 + win),
                                         after=(hp(t_hit) - hp(t0 + win)) if hit and t_hit < t0 + win else 0.0,
                                         later=hp(t0 + win) - hp(t0 + win + 20)))
                elif not any(r['id'] == b['id'] + s for r in run_rows):
                    L = [q for q in L if q['t'] >= t0]
                    if len(L) < 5:
                        continue
                    ret = [q for q in L if q['aiMode'] == 'Retreat']
                    me, op = sides[s], sides[[k for k in sides if k != s][0]]
                    Wg = [x for x in want[s] if x[0] >= t0]
                    run_rows.append(dict(id=b['id'] + s, out='lost' if op['won'] else 'not lost', left=dur - t0, d0=L[0]['dist'],
                                         dmax=max(q['dist'] for q in L), ret=len(ret) / len(L), hull0=L[0]['hull'],
                                         ground=float(np.mean(['ground ahead' in x[2] for x in Wg])) if Wg else 0.0,
                                         spd=m([q['speed'] for q in ret]), her=m([q.get('foeSpeed', 0) for q in ret])))
            # ---- the last 300 s
            a = next(iter(st.values()))
            t0 = max(dur - 300, 0)
            La = [q for q in a if q['t'] >= t0]
            if len(La) > 30:
                both = [q for L in st.values() for q in L if q['t'] >= t0]
                vol = sum(1 for x in fires if x['t'] >= t0)
                o = {int(q['t']): q['aiMode'] for q in st[La[0]['foe']]} if La[0].get('foe') in st else {}
                mp = collections.Counter(tuple(sorted((q['aiMode'], o.get(int(q['t']), '?')))) for q in La)
                lost = sum(next(q for q in L if q['t'] >= t0)['hull'] - L[-1]['hull'] for L in st.values())
                tail[outcome].append(dict(dist=np.median([q['dist'] for q in La]), vol=vol / (len(La) / 60) / 2, speed=m([q['speed'] for q in both]),
                                          sail=m([q['sail'] for q in both]), hull=lost / 2 / (len(La) / 60), modes=mp.most_common(1)[0][0],
                                          arc=m([abs(q.get('aspect', 90)) < 35 or abs(q.get('aspect', 90)) > 145 for q in both]),
                                          loaded=m([q.get('portReload', 1) <= 0 and q.get('stbdReload', 1) <= 0 for q in both]),
                                          ground=m([1.0 if 'ground ahead' in x[2] else 0.0 for W in want.values() for x in W if x[0] >= t0])))
            if outcome == 'broke off':
                last_fire = max([x['t'] for x in fires], default=0.0)
                La = [q for q in a if q['t'] >= last_fire]
                if La:
                    quiet_end.append((min(q['dist'] for q in La), np.mean([q['dist'] < 350 for q in La]), len(ft), dur))

    n_b = len(first_volley)
    say(f'{n_b} records read (all of the run)')
    # ------------------------------------------------------------ silence
    say('\n-- silence: in reach (under 350 m), both sides loaded, no broadside of his for 30 s — what he was doing (ship-seconds) --')
    tot = sum(silent.values())
    say(f'   ship-seconds under 350 m with both sides loaded {reach_s}; of them silent for 30 s+ {tot} ({tot / max(reach_s, 1) * 100:.0f}%); '
        f'battles with no broadside at all {no_volley_battles}; the first broadside of a battle p25/50/75/90 {np.percentile(first_volley, [25, 50, 75, 90]).round().tolist()} s')
    for k, v in silent.most_common(8):
        say(f'   {v / max(tot, 1) * 100:5.1f}%  {k}')
    tw = sum(silent_why.values())
    say('   the bot\'s own last check of the side toward her, those seconds:')
    for k, v in silent_why.most_common(12):
        say(f'   {v / max(tw, 1) * 100:5.1f}%  {k}')
    if quiet_end:
        q = np.array(quiet_end)
        say(f'   broke off: n {len(q)}; never a broadside {int((q[:, 2] == 0).sum())}; under 5 broadsides {int((q[:, 2] < 5).sum())}; after the last broadside the closest they came p25/50/75 '
            f'{np.percentile(q[:, 0], [25, 50, 75]).round().tolist()} m, under 350 m again in {np.mean(q[:, 0] < 350) * 100:.0f}% of them (mean share of that time under 350 m: {q[:, 1].mean() * 100:.0f}%)')
    say(f'   feints begun (→ Lure): {sum(feint_n.values())} by {len(feint_n)} sides; sides with 2+ {sum(v >= 2 for v in feint_n.values())}')
    say('\n-- turns onto a firing heading (a run of "volley …" heading calls): did a broadside come of it --')
    FTn = fire_turns
    if FTn:
        def row(name, v):
            if len(v) >= 20:
                nf = [x for x in v if not x['fired']]
                say(f'   {name:34s} n {len(v):5d}  a broadside came of {np.mean([x["fired"] for x in v]) * 100:3.0f}%  lasting p50 {np.median([x["dur"] for x in v]):3.0f} s '
                    f'(without one: p50 {np.median([x["dur"] for x in nf]) if nf else 0:3.0f} s, {sum(x["dur"] for x in nf):6.0f} s in all)')
        row('all', FTn)
        for lo, hi in ((0, 175), (175, 350), (350, 9999)):
            row(f'range {lo}-{hi} m', [x for x in FTn if lo <= x['dist'] < hi])
        for lo, hi in ((0, 20), (20, 60), (60, 181)):
            row(f'{lo}-{hi}° to swing at the start', [x for x in FTn if lo <= x['swing'] < hi])
        for lo, hi in ((0, 3), (3, 6), (6, 99)):
            row(f'his way {lo}-{hi} m/s', [x for x in FTn if lo <= x['v'] < hi])
        row('the ground watch cut in', [x for x in FTn if x['ground']])
        row('sail taken in to turn tighter', [x for x in FTn if x['tight'] and not x['ground']])
        row('neither', [x for x in FTn if not x['tight'] and not x['ground']])
        nf = [x for x in FTn if not x['fired']]
        say('   without a broadside, then: ' + ', '.join(f'{k} {v * 100 // max(len(nf), 1)}%' for k, v in collections.Counter(x['then'] for x in nf).most_common(7)))
        # 2026-12-12: a run without a broadside that comes back within 10 s is a fragment of one turn (the press uncommitting
        # him, a plan dropped and made again): chained into episodes
        by_ship = collections.defaultdict(list)
        for x in FTn:
            by_ship[x['key']].append(x)
        eps = []
        for L in by_ship.values():
            L.sort(key=lambda x: x['ta'])
            i = 0
            while i < len(L):
                j = i
                while j + 1 < len(L) and not L[j]['fired'] and L[j + 1]['ta'] - L[j]['tb'] < 10:
                    j += 1
                eps.append((j - i + 1, L[j]['fired'], L[j]['tb'] - L[i]['ta']))
                i = j + 1
        if eps:
            E = np.array(eps, dtype=float)
            say(f'   episodes (runs re-entered within 10 s, no broadside between, chained): n {len(E)}, a broadside came of {E[:, 1].mean() * 100:3.0f}%; '
                f'runs without a broadside re-entered so {(len(FTn) - len(E)) / max(len(nf), 1) * 100:3.0f}%')
            for lo, hi, name in ((1, 1, '1 run'), (2, 2, '2 runs'), (3, 4, '3-4 runs'), (5, 999, '5+ runs')):
                m_ = (E[:, 0] >= lo) & (E[:, 0] <= hi)
                if m_.sum():
                    say(f'     {name:8s} {m_.mean() * 100:4.1f}% of episodes, a broadside came of {E[m_, 1].mean() * 100:3.0f}%, lasting p50 {np.median(E[m_, 2]):4.1f} s')
    # ------------------------------------------------------------ ground
    say('\n-- the ground watch: where a way round the ground starts, how long it lasts, how often it is re-planned --')
    if g_start:
        G = np.array(g_start, float)
        dist_g = G[:, 0] * np.maximum(G[:, 1], 2.5)
        say(f'   ways round the ground begun {len(G)} ({len(G) / max(n_b, 1):.1f} a battle): the ground was {np.percentile(G[:, 0], [25, 50, 75, 90]).round().tolist()} s of way off (p25/50/75/90), '
            f'= {np.percentile(dist_g, [25, 50, 75, 90]).round().tolist()} m; his way then p50 {np.median(G[:, 1]):.1f} m/s')
        for lo, hi in ((0, 3), (3, 6), (6, 9), (9, 99)):
            sel = (G[:, 1] >= lo) & (G[:, 1] < hi)
            if sel.sum() >= 10:
                say(f'     way {lo}-{hi:2d} m/s: n {sel.sum():5d}  the ground {np.median(G[sel, 0]):3.0f} s off = {np.median(dist_g[sel]):4.0f} m (p50), p90 {np.percentile(dist_g[sel], 90):4.0f} m')
    if g_len:
        say(f'   finished {len(g_len)}: lasting p50/p75/p90 {np.percentile(g_len, [50, 75, 90]).round().tolist()} s, at the 60 s limit {np.mean(np.array(g_len) >= 59) * 100:.0f}%; '
            f're-planned ("a clearly better way") {m(g_replans):.1f} times each, 3+ times in {np.mean(np.array(g_replans) >= 3) * 100 if g_replans else 0:.0f}%')
    say('   share of the fighting time spent round the ground, by his way:')
    for (g, k), (a, t) in sorted(g_share.items()):
        say(f'     {g:2s} {k:8s} {a / max(t, 1) * 100:5.1f}% of {t} ship-seconds')
    say('   by map theme: battles, without a winner, round the ground (share of the fighting time):')
    for th, cnt in sorted(theme.items(), key=lambda x: -sum(x[1].values())):
        nn = sum(cnt.values())
        a, t = theme_ground[th]
        say(f'     {th:16s} n {nn:4d}  no winner {(nn - cnt["won"]) / nn * 100:3.0f}% (broke off {cnt["broke off"]}, time out {cnt["time out"]}, escaped {cnt["escaped"]})  round the ground {a / max(t, 1) * 100:4.1f}%')
    # ------------------------------------------------------------ flip-flops
    say('\n-- flip-flops: the heading wanted swings over 90° within 4 s; sail orders --')
    say(f'   heading flips {flips} ({flips / max(ship_min, 1):.2f} a ship-minute); sail orders {sail_orders} ({sail_orders / max(ship_min, 1):.2f} a ship-minute)')
    # ------------------------------------------------------------ turns
    say('\n-- turns of 60°+ (not through the wind): sail taken in for the turn ("takes in sail to turn tighter") or not --')
    T = turns_
    for name, test in (('sail taken in', lambda x: x[8]), ('sail as it was', lambda x: not x[8])):
        for lo, hi in ((0, 4), (4, 7), (7, 99)):
            v = [x for x in T if test(x) and lo <= x[4] < hi and x[0] != 'tack']
            if len(v) >= 15:
                say(f'   {name:14s} way in {lo}-{hi:2d} m/s: n {len(v):4d}  {np.median([x[1] for x in v]):3.0f}°  {np.median([x[2] for x in v]):3.0f} s  '
                    f'{np.median([x[2] / x[1] * 90 for x in v]):4.1f} s per 90°  least way {np.median([x[5] for x in v]):.1f}  least sail {np.median([x[7] for x in v]):.2f}  '
                    f'real/plan p50 (clean) {np.median([x[2] / x[3] for x in v if x[11]] or [np.nan]):.2f}')
    # 2026-12-12: the plan is made for the heading wanted when the turn begins, and that heading moves on as she swings
    # (the turn made is often longer than the one planned): seconds a degree made against seconds a degree planned
    for k in ('turn', 'wear', 'tack'):
        for lo, hi in ((0, 5), (5, 99)):
            v = [x for x in T if x[0] == k and lo <= x[4] < hi and len(x) > 10 and x[10] >= 20]
            if len(v) >= 15:
                say(f'   {k:5s} way in {lo}-{hi:2d} m/s, a degree made / a degree planned: n {len(v):4d}  p25/50/75 '
                    f'{np.percentile([(x[2] / x[1]) / (x[3] / x[10]) for x in v], [25, 50, 75]).round(2).tolist()}; '
                    f'planned {np.median([x[10] for x in v]):.0f}° (p50), made {np.median([x[1] for x in v]):.0f}°')
    for k in ('turn', 'wear', 'tack'):
        for lo, hi in ((0, 3), (3, 5), (5, 8), (8, 99)):
            v = [x for x in T if x[0] == k and lo <= x[4] < hi]
            if len(v) >= 15:
                cl = [x[2] / x[3] for x in v if x[11]] or [np.nan]
                say(f'   {k:5s} way in {lo}-{hi:2d} m/s: n {len(v):4d}  real/plan (clean turns, n {len([x for x in v if x[11]])}) p25/50/75 {np.percentile(cl, [25, 50, 75]).round(2).tolist()}  {np.median([x[2] / x[1] * 90 for x in v]):4.1f} s per 90°')
    if tight:
        X = np.array(tight)
        say(f'   "takes in sail to turn tighter" {len(X)} ({len(X) / max(n_b, 1):.1f} a battle): {np.median(X[:, 0]):.0f}° left (p50); he reckons {np.median(X[:, 1]):.0f} s against {np.median(X[:, 3]):.0f} s under the sail he had '
            f'(saves p50 {np.median(X[:, 3] - X[:, 1]):.0f} s, {np.median((X[:, 3] - X[:, 1]) / X[:, 3]) * 100:.0f}%); to one tier in {np.mean(X[:, 2] == 1) * 100:.0f}%; way needed: '
            + ', '.join(f'{k:g} {v / len(X) * 100:.0f}%' for k, v in sorted(collections.Counter(X[:, 5]).items())))
    # ------------------------------------------------------------ sail by mode
    say('\n-- sail set by mode: share of the time under 0.4 / 0.4-0.85 / over 0.85 of the canvas, mean way --')
    for md in ('Approach', 'Broadside', 'Rake', 'Retreat', 'Lure'):
        r = tiers.get(md)
        if r is not None and r[:3].sum() > 200:
            t = r[:3].sum()
            say(f'   {md:9s} {r[0] / t * 100:3.0f}% / {r[1] / t * 100:3.0f}% / {r[2] / t * 100:3.0f}%   way {r[3] / t:.1f} m/s   ({int(t)} ship-seconds)')
    # ------------------------------------------------------------ the hold
    say('\n-- the dead-arc hold: how long a stretch of it lasts and what follows it --')
    if hold_len:
        say(f'   stretches {len(hold_len)}, lasting p25/50/75/90 {np.percentile(hold_len, [25, 50, 75, 90]).round().tolist()} s; "her rig is worse off" rolls that changed his mind: {dict(rigx)}')
        tot = sum(hold_next.values())
        for k, v in hold_next.most_common(8):
            say(f'   {v / tot * 100:5.1f}%  then {k}')
    if hold_feas:
        H = np.array(hold_feas, float)
        ok = H[:, 1] >= H[:, 0]
        say(f'   can he keep up with her swing? her turn rate hard over p50 {np.median(H[:, 2]):.1f}°/s (her way {np.median(H[:, 3]):.1f} m/s, her rig {np.median(H[:, 5]):.2f}): to stay off her end at his range he needs '
            f'{np.median(H[:, 0]):.1f} m/s across (p50), he makes {np.median(H[:, 1]):.1f}; he has the way for it {ok.mean() * 100:.0f}% of the hold')
        say(f'   in her dead arc: with the way for it {H[ok, 4].mean() * 100 if ok.any() else 0:.0f}%, without {H[~ok, 4].mean() * 100 if (~ok).any() else 0:.0f}%')
        for lo, hi in ((0.0, 0.4), (0.4, 0.7), (0.7, 1.01)):
            sel = (H[:, 5] >= lo) & (H[:, 5] < hi)
            if sel.sum() >= 50:
                say(f'     her rig {lo:.1f}-{hi:.1f}: {sel.mean() * 100:3.0f}% of the hold  her turn rate {np.median(H[sel, 2]):.1f}°/s  needs {np.median(H[sel, 0]):4.1f} m/s, makes {np.median(H[sel, 1]):.1f}  in the arc {H[sel, 4].mean() * 100:.0f}%')
    # ------------------------------------------------------------ stalls
    say('\n-- "approach gets nowhere": the moment --')
    R = stall_rows
    if R:
        say(f'   n {len(R)} ({len(R) / max(n_b, 1):.1f} a battle); range then p25/50/75 {np.percentile([r["d1"] for r in R], [25, 50, 75]).round().tolist()} m; the range grew in {np.mean([r["d1"] > r["d0"] for r in R]) * 100:.0f}%; '
            f'his way {np.median([r["v"] for r in R]):.1f} m/s, hers {np.median([r["her"] for r in R]):.1f}; his sail under 0.85 in {np.mean([r["sail"] < 0.85 for r in R]) * 100:.0f}%, under 0.4 in {np.mean([r["sail"] < 0.4 for r in R]) * 100:.0f}%')
        say(f'   steering round the ground then {np.mean([r["ground"] for r in R]) * 100:.0f}%; she {np.median([r["off"] for r in R]):.0f}° off his bow (p50), over 90° in {np.mean([r["off"] > 90 for r in R]) * 100:.0f}%; '
            f'close-hauled (under 60° to the wind) {np.mean([r["twa"] < 60 for r in R]) * 100:.0f}%; her mode: ' + ', '.join(f'{k} {v * 100 // len(R)}%' for k, v in collections.Counter(r["hermode"] for r in R).most_common(4)))
    # ------------------------------------------------------------ rams
    say('\n-- rams decided ("yes"): the hull lost before the blow, after it within the window, and in the 20 s after the window --')
    for name, test in (('the stem struck', lambda r: r['hit']), ('no blow', lambda r: not r['hit'])):
        v = [r for r in ram_rows if test(r)]
        if len(v) >= 3:
            say(f'   {name:15s} n {len(v):3d}  reckoned {m([r["reck"] for r in v]):4.0f} HP over {m([r["win"] for r in v]):.0f} s; lost before the blow {m([r["before"] for r in v]):4.0f}, after it in the window {m([r["after"] for r in v]):4.0f}, '
                f'in the 20 s after the window {m([r["later"] for r in v]):4.0f}' + (f'; the blow came {np.median([r["t_hit"] for r in v]):.0f} s after the decision (p50)' if name[0] == 't' else ''))
    # ------------------------------------------------------------ range axis
    say('\n-- the Range axis: close captains (< 0.33) against far ones (> 0.67) — time and the exchange by distance (fighting modes) --')
    for third in ('close', 'far'):
        r = rng_in.get(third, [])
        if not r:
            continue
        came = [x for x in r if x[1] is not None]
        say(f'   {third:5s} n {len(r)}: under 175 m {m([x[0] for x in r]) * 100:.0f}% of the battle; came under 175 m at all {len(came) / len(r) * 100:.0f}%, first after {np.median([x[2] for x in came]):.0f} s with hull {m([x[1] for x in came]):.2f}; '
            f'won {m([x[3] for x in r]) * 100:.0f}%')
        total = sum(v[0] for v in rng[third].values())
        for bi, name in enumerate(('0-100', '100-175', '175-250', '250-350', '350-500', '500+')):
            x = rng[third][bi]
            if x[0] > 300:
                say(f'       {name:8s} m: {x[0] / total * 100:4.1f}% of his fighting time; hull lost %/min: his {x[1] / x[0] * 6000:5.2f}, hers {x[2] / x[0] * 6000:5.2f}')
    # ------------------------------------------------------------ grape
    say('\n-- a turn onto a firing heading given up, a volley plan dropped: why (2026-12-12) --')
    if gave['all']:
        say(f'   given up {gave["all"]} ({gave["all"] / max(len(B), 1):.1f} a battle): the heading still {np.median(gave_off):.0f}° off (p50), '
            f'p75 {np.percentile(gave_off, 75):.0f}°; turning at {np.median(gave_rate):.2f} of the hard-over rate (p50)')
        for k, v in gave_why.most_common(8):
            say(f'   {v:5d} ({v / gave["all"] * 100:3.0f}%)  last check: {k}')
    tot = sum(dropped.values())
    say(f'   plans dropped {dropped_n[0]} ({dropped_n[0] / max(len(B), 1):.1f} a battle); the sides\' reasons:')
    for k, v in dropped.most_common(10):
        say(f'   {v:5d} ({v / max(tot, 1) * 100:3.0f}%)  {k}')
    tot = sum(dropped_planned.values())
    say(f'   the same drops, the reason of the planned side only (2026-12-12; the side of his last "volley …" heading call):')
    for k, v in dropped_planned.most_common(10):
        say(f'   {v:5d} ({v / max(tot, 1) * 100:3.0f}%)  {k}')
    say('\n-- grape drawn out of the guns unfired: why --')
    tot = sum(redraw.values())
    for k, v in redraw.most_common():
        say(f'   {v:4d} ({v / max(tot, 1) * 100:3.0f}%)  {k}')
    # ------------------------------------------------------------ retreat
    say('\n-- after the first "run" of a side --')
    for name in ('lost', 'not lost'):
        v = [r for r in run_rows if r['out'] == name]
        if len(v) >= 3:
            say(f'   {name:8s} n {len(v):3d}  hull at the decision {m([r["hull0"] for r in v]):.2f}; the battle went on {np.median([r["left"] for r in v]):.0f} s (p50); range {np.median([r["d0"] for r in v]):.0f} m then, '
                f'the furthest he got {np.median([r["dmax"] for r in v]):.0f} m; in Retreat {m([r["ret"] for r in v]) * 100:.0f}% of that time; his way running {np.nanmean([r["spd"] for r in v]):.1f}, hers {np.nanmean([r["her"] for r in v]):.1f}; '
                f'round the ground {m([r["ground"] for r in v]) * 100:.0f}% of his heading calls')
    # ------------------------------------------------------------ the end
    say('\n-- the last 300 s of a battle, by how it ended (per battle, medians) --')
    for o in ('won', 'time out', 'broke off', 'escaped'):
        v = tail.get(o, [])
        if len(v) >= 5:
            say(f'   {o:9s} n {len(v):3d}  range {np.median([x["dist"] for x in v]):4.0f} m  broadsides a ship-minute {np.median([x["vol"] for x in v]):.2f}  hull lost %/min {np.median([x["hull"] for x in v]) * 100:.2f}  '
                f'way {np.median([x["speed"] for x in v]):.1f}  sail {np.median([x["sail"] for x in v]):.2f}  both sides loaded {np.median([x["loaded"] for x in v]) * 100:.0f}% of the time  '
                f'round the ground {np.nanmedian([x["ground"] for x in v]) * 100:.0f}% of the heading calls  in her dead arc {np.median([x["arc"] for x in v]) * 100:.0f}%; modes mostly: '
                + ', '.join(f'{a}+{c2} {n2}' for (a, c2), n2 in collections.Counter(x['modes'] for x in v).most_common(3)))


def fixes_section(B, S):
    """Section 20 (M20.11): the bot fixes on trial — what each did, from the run's random sets."""
    names = sorted({f for b in B for s in ('a', 'b') for f in b[s].get('fixes', [])})
    if not names:
        return
    V = [b for b in B if b['outcome'] != 'aborted']
    say('\n' + '=' * 100)
    say(f'20. FIXES ON TRIAL (M20.11): {", ".join(names)}; {len(V)} battles; key "{V[0].get("fixKey", "") if V else ""}"')
    say('=' * 100)

    def has(s, f):
        return f in s.get('fixes', [])

    def count(b, f):
        return has(b['a'], f) + has(b['b'], f)

    def share(v, pred):
        n = len(v)
        if not n:
            return float('nan'), float('nan')
        p = sum(1 for b in v if pred(b)) / n
        return p, math.sqrt(max(p * (1 - p), 1e-9) / n)

    def wind_band(b):
        w = b.get('wind', 0)
        return '0-6' if w < 6 else '6-12' if w < 12 else '12+'

    def no_win(b):
        return b['winner'] == ''

    verdicts = []
    for f in names:
        say(f'\n-- {f} --')
        say('   ships with it   battles  no winner        broke off  time out  escaped')
        cells = {}
        for c in (0, 1, 2):
            v = [b for b in V if count(b, f) == c]
            cells[c] = v
            if not v:
                continue
            p, se = share(v, no_win)
            say(f'   {c}               {len(v):6d}   {p * 100:5.1f}% ± {se * 100:4.1f}   {share(v, lambda b: b["outcome"] == "broke off")[0] * 100:5.1f}%   '
                f'{share(v, lambda b: b["outcome"] == "time out")[0] * 100:5.1f}%   {share(v, lambda b: "escaped" in b["outcome"])[0] * 100:5.1f}%')
        p0, s0 = share(cells[0], no_win)
        p2, s2 = share(cells[2], no_win)
        diff, dse = p2 - p0, math.sqrt(s0 ** 2 + s2 ** 2) if cells[0] and cells[2] else float('nan')
        worse_band = []
        say('   no winner by wind, 0 ships with it -> 2:')
        for band in ('0-6', '6-12', '12+'):
            a0, e0 = share([b for b in cells[0] if wind_band(b) == band], no_win)
            a2, e2 = share([b for b in cells[2] if wind_band(b) == band], no_win)
            if math.isfinite(a0) and math.isfinite(a2):
                say(f'      {band:5s} m/s  {a0 * 100:5.1f}% -> {a2 * 100:5.1f}%  ({(a2 - a0) * 100:+.1f} ± {math.sqrt(e0 ** 2 + e2 ** 2) * 100:.1f} pp)')
                if a2 - a0 > 2 * math.sqrt(e0 ** 2 + e2 ** 2):
                    worse_band.append(band)
        say('   no winner by class, 0 -> 2:')
        for c in sorted({cls(b['a']) for b in V}):
            a0, _ = share([b for b in cells[0] if cls(b['a']) == c], no_win)
            a2, _ = share([b for b in cells[2] if cls(b['a']) == c], no_win)
            if math.isfinite(a0) and math.isfinite(a2):
                say(f'      {c:12s}  {a0 * 100:5.1f}% -> {a2 * 100:5.1f}%')
        # one with it, one without: who wins
        one = [b for b in cells[1] if b['winner']]
        won = sum(1 for b in one if has(b['a' if b['winner'] == 'A' else 'b'], f))
        pw = won / len(one) if one else float('nan')
        sew = math.sqrt(max(pw * (1 - pw), 1e-9) / len(one)) if one else float('nan')
        say(f'   one ship with it, a winner: {len(one)} battles, the ship with it won {pw * 100:.1f}% ± {sew * 100:.1f}')
        wi = [s['res'] for s in S if has(s, f)]
        wo = [s['res'] for s in S if not has(s, f)]
        if wi and wo:
            say(f'   win residual (class x class x level x level taken out): with it {m(wi):+.3f}, without {m(wo):+.3f} (ships {len(wi)} / {len(wo)})')
        say('   behaviour, ships with it / without:')
        for k, fn in METRICS.items():
            xi = [x for x in (fn(s) for s in S if has(s, f)) if x is not None]
            xo = [x for x in (fn(s) for s in S if not has(s, f)) if x is not None]
            if len(xi) >= 10 and len(xo) >= 10:
                say(f'      {k:16s} {m(xi):8.3f} / {m(xo):8.3f}')
        for k in ('shoreHits', 'avgSpeed', 'avgSail', 'minDist', 'avgDist', 'letPass'):
            xi = [s.get(k, 0) for s in S if has(s, f)]
            xo = [s.get(k, 0) for s in S if not has(s, f)]
            if xi and xo:
                say(f'      {k:16s} {m(xi):8.3f} / {m(xo):8.3f}')
        if not (cells[0] and cells[2]):
            v = 'too few battles'
        elif diff <= -0.03 and -diff > 2 * dse and not worse_band and (not one or pw >= 0.5 - sew):
            v = 'BETTER'
        elif diff > 2 * dse or worse_band or (one and pw < 0.5 - 2 * sew):
            v = 'WORSE'
        else:
            v = 'no change seen'
        verdicts.append((f, v, diff, dse, pw))
    if len(names) > 1:
        say('\n-- pairs of fixes: no winner when both / only the first / only the second / neither (ships with it in the battle) --')
        for i, f in enumerate(names):
            for g in names[i + 1:]:
                cell = collections.defaultdict(list)
                for b in V:
                    cell[(count(b, f) > 0, count(b, g) > 0)].append(b)
                if min(len(x) for x in cell.values()) < 150 or len(cell) < 4:
                    say(f'   {f} x {g}: fewer than 150 battles in a cell, not shown')
                    continue
                say(f'   {f} x {g}: ' + '  '.join(f'{lab} {share(cell[key], no_win)[0] * 100:.1f}% ({len(cell[key])})'
                                                for lab, key in (('both', (True, True)), ('first', (True, False)), ('second', (False, True)), ('neither', (False, False)))))
    say('\n-- verdicts (M20.11 "when a fix is accepted"; a find in a mix is confirmed by a paired run) --')
    for f, v, d, e, pw in verdicts:
        say(f'   {f:16s} {v:15s} no winner 0 -> 2 ships: {d * 100:+.1f} ± {e * 100:.1f} pp; with it won {pw * 100:.0f}% of one-against-one')


def pair(run_a, run_b, effect=3.0, effect_len=0.5):
    """M20.10: two runs with the same seeds, battle n against battle n. Checks that what the seeds fix matched, then the
    paired differences B - A: McNemar for shares (won / no winner), paired t for numbers. Then (issue 96) the
    checkpoints for a sequential check and the battles needed (checkpoints()), and, when both runs have records, the
    go share of every decision's rolls A against B (character_pair())."""
    def index(run):
        got, twice = {}, []
        for f in glob.glob(os.path.join(run, 'w*', 'arena_index.jsonl')):
            for line in open(f, encoding='utf-8'):
                try:
                    b = json.loads(line)
                except ValueError:
                    continue
                if 'botSeed' in b:
                    if b['n'] in got:
                        twice.append(b['n'])   # a claim taken over while its first copy still finished it: a fault of the claims
                    got[b['n']] = b
        return got, sorted(twice)
    (A, twice_a), (Bx, twice_b) = index(run_a), index(run_b)
    name_a, name_b = (os.path.basename(os.path.normpath(r)) for r in (run_a, run_b))
    say(f'== pair: {name_a} ({len(A)} battles) against {name_b} ({len(Bx)}) ==')
    if not A or not Bx:
        say('   no battles with seeds (M20.10) in one of the runs')
        return
    ka = next(iter(A.values()))
    kb = next(iter(Bx.values()))
    seeds = [(k, ka[k], kb[k]) for k in ('botSeed', 'weatherSeedRun', 'mapSeedRun')]
    if ka['mapSeedRun'] or kb['mapSeedRun']:   # issue 96: a pool of N maps; two runs with different pools are not twins
        seeds.append(('mapPool', ka.get('mapPool', 0), kb.get('mapPool', 0)))
    seeds.append(('knowledge', ka.get('knowledge', '?'), kb.get('knowledge', '?')))   # 2026-12-12: the bot's knowledge file (hash)
    say('   seeds ' + ', '.join(f'{k} {x}' + ('' if x == y else f' / {y} (DIFFERENT)') for k, x, y in seeds))
    if ka.get('knowledge', '?') != kb.get('knowledge', '?'):
        say('   WARNING: the bots loaded different knowledge files (hash): the runs are not twins, a difference may be the knowledge, not the fix')
    fixed_bot = ka['botSeed'] != 0 and ka['botSeed'] == kb['botSeed']
    fixed_weather = ka['weatherSeedRun'] != 0 and ka['weatherSeedRun'] == kb['weatherSeedRun']
    fixed_map = ka['mapSeedRun'] != 0 and ka['mapSeedRun'] == kb['mapSeedRun']   # with different pools the battles' maps differ: reported below
    for name, tw in ((name_a, twice_a), (name_b, twice_b)):
        if tw:
            say(f'   !! {name}: {len(tw)} battle numbers in the index TWICE (a fault of the claims): {tw[:10]}')
    only_a, only_b = sorted(set(A) - set(Bx)), sorted(set(Bx) - set(A))
    if only_a or only_b:
        say(f'   only in {name_a}: {len(only_a)} {only_a[:10]};  only in {name_b}: {len(only_b)} {only_b[:10]}')
    same_fix_key = ka.get('fixKey', '') == kb.get('fixKey', '')
    say(f'   fix keys: ' + (f'the same ("{ka.get("fixKey", "")}"), sets compared' if same_fix_key else f'"{ka.get("fixKey", "")}" / "{kb.get("fixKey", "")}", sets not compared'))
    both = sorted(set(A) & set(Bx))
    # Cut short (hung 30 min) or with a map that failed to build: not a comparison of the same battle
    dropped = [n for n in both if 'aborted' in (A[n]['outcome'], Bx[n]['outcome']) or A[n].get('mapFailed') or Bx[n].get('mapFailed')]
    both = [n for n in both if n not in set(dropped)]
    say(f'   {len(both)} battles in both' + (f' ({len(dropped)} left out: aborted or the map failed — {dropped[:10]})' if dropped else ''))
    if not both:
        return

    def cond(b):
        c = {}
        if fixed_bot:
            for s in ('a', 'b'):
                cap = b[s].get('captain') or {}
                c[s] = (b[s]['class'], b[s]['level'], tuple(sorted((cap.get('axes') or {}).items())), tuple(sorted((cap.get('tricks') or {}).items())))
            c['start'] = (round(b['startDist'], 1), round(b['startBearing'], 1), round(b['startTurn'], 1))
            if same_fix_key:   # the same fix keys: the same sets (M20.11); "with a fix against without" — not compared
                c['fixes'] = (tuple(b['a'].get('fixes', [])), tuple(b['b'].get('fixes', [])), tuple(b.get('battleFixes', [])))
        if fixed_weather:
            c['weather'] = (b.get('weatherSeed'), b.get('weather'), b.get('timeOfDay'), round(b.get('wind', 0), 2), round(b.get('windFrom', 0), 1))
        if fixed_map:
            c['map'] = (b.get('mapSeed'), b.get('mapTheme'), b.get('spotFound'))
        return c
    bad = collections.Counter()
    for n in both:
        ca, cb = cond(A[n]), cond(Bx[n])
        for k in ca:
            if ca[k] != cb.get(k):
                bad[k] += 1
    same = sum(1 for n in both if A[n]['outcome'] == Bx[n]['outcome'] and abs(A[n]['dur'] - Bx[n]['dur']) < 0.5)
    say('   conditions matched in every battle' if not bad else '   conditions DIFFER: ' + ', '.join(f'{k} in {v} battles' for k, v in bad.items()))
    say(f'   battles with the same outcome and length (should be few: the throws inside a battle are not seeded): {same}')

    def p_norm(z):
        return math.erfc(abs(z) / math.sqrt(2))

    def share(name, f):
        xa = [f(A[n]) for n in both]
        xb = [f(Bx[n]) for n in both]
        b01 = sum(1 for x, y in zip(xa, xb) if not x and y)
        b10 = sum(1 for x, y in zip(xa, xb) if x and not y)
        chi = (abs(b01 - b10) - 1) ** 2 / (b01 + b10) if b01 + b10 else 0.0
        p = math.erfc(math.sqrt(chi / 2)) if b01 + b10 else 1.0
        d = (sum(xb) - sum(xa)) / len(both) * 100
        say(f'   {name:22s} A {sum(xa) / len(both) * 100:5.1f}%  B {sum(xb) / len(both) * 100:5.1f}%  B-A {d:+5.1f} pp  (only A {b10}, only B {b01}; McNemar p {p:.3f})')

    def number(name, f):
        d = [f(Bx[n]) - f(A[n]) for n in both]
        d = [x for x in d if x is not None and math.isfinite(x)]
        if len(d) < 3:
            return
        mean = sum(d) / len(d)
        sd = math.sqrt(sum((x - mean) ** 2 for x in d) / (len(d) - 1))
        se = sd / math.sqrt(len(d))
        p = p_norm(mean / se) if se > 0 else 1.0
        av = sum(f(A[n]) for n in both) / len(both)
        say(f'   {name:22s} A {av:7.2f}  B-A {mean:+7.2f} ± {1.96 * se:.2f} (95%)  paired t p {p:.3f}')

    say('\n-- B - A, battle by battle --')
    share('A side won', lambda b: b['winner'] == 'A')
    share('B side won', lambda b: b['winner'] == 'B')
    share('no winner', lambda b: b['winner'] == '')
    for o in ('time out', 'broke off'):
        share(o, lambda b, o=o: b['outcome'] == o)
    number('length, min', lambda b: b['dur'] / 60)
    number('broadsides a minute', lambda b: (sum(b['a']['volleys']) + sum(b['b']['volleys'])) / max(b['dur'] / 60, 0.5))
    number('hull lost (both)', lambda b: (1 - b['a'].get('hp', 1)) + (1 - b['b'].get('hp', 1)))
    scenarios_pair(A, Bx, both)
    checkpoints(A, Bx, both, effect, effect_len)
    character_pair(run_a, run_b, both)


# Issue 96, step 4 (2026-12-12): a captain's character per DECISION, not per battle outcome — ~100 rolls a battle
CHAR_BUCKETS = ((0.0, 0.15), (0.15, 0.30), (0.30, 0.45), (0.45, 0.55), (0.55, 0.70), (0.70, 0.85), (0.85, 1.01))
# 15…85% rolls the bot logs as text only, EVERY roll logged: (regex: ship, outcome, lean %), name, axis, the "go" word.
# The % in the line is the leaning itself (Captain.LeanOf). Dashes and arrows matched loosely ('.{1,3}').
CHAR_TEXT = (
    (re.compile(r'\[AI\] (\S+): quiet for \d+ s and ahead .{1,3} (back into the fight|stays off) \(Aggression .{1,3} (\d+)%'),
     'back into the fight', 'Aggression', 'back into the fight'),
    (re.compile(r'\[AI\] (\S+): grape near .{1,3} (YES|no) at \d+ m \(.*Crew target .{1,3} (\d+)%'),
     'grape near', 'Crew target', 'YES'))
# Logged on a change only, but never reset and rolled from the first second: the time share "left short" is the roll's p
CHAR_YARDS = re.compile(r'\[AI\] (\S+): the yards .{1,3} (left short of the wind|braced right round) \(Manoeuvre (\d+)%\)')
# Seen in the records, not parsed: logged on a change only (the share of "yes" among the lines says nothing), some reset
# silently, some without the %
CHAR_UNPARSED = (('grape plan', 'grape plan: round shot first (Mind; on a change only, reset silently)'),
                 ('(Predation', 'chase pressed: all sail and chain (Predation; on a change only, reset when she stops running)'),
                 ('her rig is worse off', 'use her slowness (Rig target, Mind, Manoeuvre; on a change only, no % in the line)'),
                 ('holds his fire till he is in', 'hold fire till in (Fire discipline; on a change only, no %)'),
                 ('fires on the way in', 'fire on the way in (the same roll, the other way)'))
CHAR_KEYS = ('and ahead', 'grape near', 'the yards') + tuple(k for k, _ in CHAR_UNPARSED)
_char_cache = {}


def char_read(run):
    """Every record of the run, one pass a file, only what character() and the paired table need: `decision` events,
    the text rolls above, the battle number (the `arena` event) and the length (the `end` event). Cached per run."""
    if run in _char_cache:
        return _char_cache[run]
    idx = {}
    for f in glob.glob(os.path.join(run, 'w*', 'arena_index.jsonl')):
        for line in open(f, encoding='utf-8'):
            try:
                b = json.loads(line)
                idx[b['id']] = b
            except (ValueError, KeyError):
                pass
    out = []
    for p in sorted(glob.glob(os.path.join(run, 'w*', 'battles', '*.jsonl.gz'))):
        bid = os.path.basename(p)[:-len('.jsonl.gz')]
        bid = bid[len('battle_'):] if bid.startswith('battle_') else bid
        r = {'id': bid, 'n': None, 'dur': None, 'dec': [], 'txt': [], 'yards': [], 'seen': collections.Counter()}
        try:
            with gzip.open(p, 'rt', encoding='utf-8') as fh:
                for line in fh:
                    k = line[:24]
                    if '"decision"' in k:
                        e = json.loads(line)
                        r['dec'].append((e['ship'], e['move'], e.get('noMove', ''), e.get('how', ''), bool(e.get('go')),
                                         e.get('lean'), e.get('chance'), e['t']))
                    elif '"log"' in k:
                        if '[AI]' not in line or not any(c in line for c in CHAR_KEYS):
                            continue
                        e = json.loads(line)
                        x, t = e['text'], e['t']
                        hit = False
                        for rx, name, _, yes in CHAR_TEXT:
                            g = rx.search(x)
                            if g:
                                r['txt'].append((g.group(1), name, g.group(2) == yes, int(g.group(3)) / 100, t))
                                hit = True
                        g = CHAR_YARDS.search(x)
                        if g:
                            r['yards'].append((g.group(1), t, g.group(2).startswith('left')))
                            hit = True
                        if not hit:
                            for c, name in CHAR_UNPARSED:
                                if c in x:
                                    r['seen'][name] += 1
                    elif '"arena"' in k:
                        r['n'] = json.loads(line).get('n')
                    elif '"end"' in k:
                        r['dur'] = json.loads(line)['t']
        except (OSError, EOFError, ValueError):
            pass   # a record cut by a stop: what was read counts
        b = idx.get(bid)
        r['index'] = b
        if b:
            r['n'] = b.get('n', r['n'])
            r['dur'] = r['dur'] or b.get('dur')
        out.append(r)
    _char_cache[run] = out
    return out


def char_fit(x, y, g):
    """Least-squares slope of y on x and its standard error, clustered by g (a ship in a battle: his rolls are not
    independent — the same captain, the same battle). nan when there is no spread in x."""
    x, y = np.asarray(x, float), np.asarray(y, float)
    if len(x) < 10 or x.std() < 1e-4:
        return float('nan'), float('nan')
    X = np.column_stack([np.ones(len(x)), x])
    xtx = np.linalg.inv(X.T @ X)
    beta = xtx @ (X.T @ y)
    e = y - X @ beta
    _, inv = np.unique(np.asarray(g), return_inverse=True)
    G = int(inv.max()) + 1
    S = np.zeros((G, 2))
    np.add.at(S, inv, X * e[:, None])
    V = xtx @ (S.T @ S) @ xtx * (G / max(G - 1, 1))
    return float(beta[1]), float(math.sqrt(max(V[1, 1], 0.0)))


def char_verdict(n, b, se, meant=1.0):
    if n < 100 or not math.isfinite(se) or se >= 0.3:
        return 'too few rolls to tell'
    if b + 2 * se < meant / 3:
        return 'HARDLY MOVED by the leaning'
    if b + 2 * se < meant:
        return 'moved, less than meant'
    if b - 2 * se > meant:
        return 'moved MORE than meant'
    return 'follows the leaning'


def char_buckets(rows):
    """rows: (lean, go, chance or None) -> 'lean band: go share ± 1 error (n, mean chance)' for bands with >= 20 rolls."""
    parts = []
    for lo, hi in CHAR_BUCKETS:
        r = [x for x in rows if lo <= x[0] < hi]
        if len(r) < 20:
            continue
        p = m([x[1] for x in r])
        se = math.sqrt(p * (1 - p) / len(r))
        ch = [x[2] for x in r if x[2] is not None]
        parts.append(f'{lo:.2f}-{min(hi, 1):.2f} {p * 100:3.0f}±{se * 100:.0f}% (n{len(r)}' + (f', ch {m(ch) * 100:.0f}%)' if ch else ')'))
    return '  '.join(parts) or '-'


def character(run):
    """Section 21 (issue 96, step 4): is a captain's character felt — per decision, not per battle. Every `decision`
    event (M20.5) of every record: how it was decided (roll / probe / veto / gate), and for the rolls the share of "go"
    against the leaning written in the event (`lean`: the axes' mix 15…85% after the trick's mastery, lessons, anger
    and learning). "Meant" = the slope if the leaning alone decided (go share = lean, slope 1). "Formula" = the slope of
    the event's own `chance` on the leaning (M6.9.3: the worth he sees bends the chance, so less than 1 even when all is
    right). "Measured" = the slope of go (0/1) on lean, error clustered by ship-in-battle. go − chance checks that the
    roll keeps to its chance. Then how often each is rolled and how long a roll holds (RollHold), the text-only rolls
    (every roll logged), the yards (time share, logged on a change) and what was seen but not parsed."""
    head('21 character by decisions: is the leaning felt, roll by roll (issue 96)')
    R = char_read(run)
    if not R:
        say('   no records')
        return
    nb = len(R)
    say(f'{nb} records, {sum(len(r["dec"]) for r in R)} decision events. Slopes: go share per 1.0 of leaning; meant 1.00 = '
        f'the leaning alone decides; formula = the event\'s own chance against the leaning; measured ± 1 error (clustered '
        f'by ship in a battle). Verdict: hardly moved = measured + 2 errors under a third of meant.')
    per = collections.defaultdict(list)
    for r in R:
        for ship, mv_, nomv, how, go, lean, ch, t in r['dec']:
            per[(mv_, nomv)].append((r['id'] + '/' + ship, how, go, lean, ch, t))
    order = sorted(per, key=lambda k: -len(per[k]))
    short = lambda k: k[0].replace('AI: ', '') + ' / ' + k[1].replace('AI: ', '')
    say('\n-- how decided (share of all evaluations); go share; go - chance over the rolls (should be ~0) --')
    say(f'   {"decision":40s} {"evals":>6s} {"/bat":>5s} {"roll":>5s} {"probe":>5s} {"gate":>5s} {"veto":>5s} {"go all":>6s} '
        f'{"go roll":>7s} {"chance":>6s} {"go-chance":>12s} {"probe go":>8s}')
    for k in order:
        E = per[k]
        hw = collections.Counter(e[1] for e in E)
        rolls = [e for e in E if e[1] == 'roll' and e[3] is not None]
        probes = [e for e in E if e[1] == 'probe']
        go_r = m([e[2] for e in rolls])
        chs = [e[4] for e in rolls if e[4] is not None]
        dz = ''
        if chs:
            d = go_r - m(chs)
            se = math.sqrt(sum(c * (1 - c) for c in chs)) / len(chs)
            dz = f'{d * 100:+5.1f}±{se * 100:3.1f}' + ('!!' if se > 0 and abs(d) > 3 * se else '  ')
        say(f'   {short(k)[:40]:40s} {len(E):6d} {len(E) / nb:5.1f} ' + ' '.join(f'{hw[h] / len(E) * 100:4.0f}%' for h in ('roll', 'probe', 'gate', 'veto')) +
            f' {m([e[2] for e in E]) * 100:5.0f}% {go_r * 100:6.0f}% {m(chs) * 100:5.0f}% {dz:>12s} ' +
            (f'{m([e[2] for e in probes]) * 100:6.0f}%' if probes else '     -'))
    say('\n-- the leaning, rolls only: meant vs measured; below, go share by leaning band (n, mean chance) --')
    say(f'   {"decision":40s} {"rolls":>6s} {"lean p10-p90":>12s} {"meant":>6s} {"formula":>8s} {"measured":>14s}  verdict')
    for k in order:
        rolls = [e for e in per[k] if e[1] == 'roll' and e[3] is not None]
        if not rolls:
            continue
        x = [e[3] for e in rolls]
        b, se = char_fit(x, [float(e[2]) for e in rolls], [e[0] for e in rolls])
        cr = [e for e in rolls if e[4] is not None]
        bf, _ = char_fit([e[3] for e in cr], [e[4] for e in cr], [e[0] for e in cr])
        q = np.percentile(x, [10, 90])
        say(f'   {short(k)[:40]:40s} {len(rolls):6d} {q[0]:5.2f}-{q[1]:4.2f}  {1.0:6.2f} {bf:8.2f} {b:+6.2f} ± {se:4.2f}  {char_verdict(len(rolls), b, se)}')
        say(f'      {char_buckets([(e[3], e[2], e[4]) for e in rolls])}')
    say('\n-- how often, and does a roll hold: rolls a battle; median seconds between rolls of the same decision by the same ship')
    say('   (RollHold ~ base × ThinkScale 0.6…1.6); between any two evaluations (gate included); share of re-rolls under 2 s --')
    for k in order:
        gaps, gaps_any = [], []
        by = collections.defaultdict(list)
        for e in per[k]:
            by[e[0]].append((e[5], e[1]))
        for v in by.values():
            v.sort()
            ts = [t for t, h in v if h == 'roll']
            gaps += [b - a for a, b in zip(ts, ts[1:])]
            ta = [t for t, _ in v]
            gaps_any += [b - a for a, b in zip(ta, ta[1:])]
        nr = sum(1 for e in per[k] if e[1] == 'roll')
        say(f'   {short(k)[:40]:40s} rolls/battle {nr / nb:5.2f}  roll gap ' + (f'{np.median(gaps):6.1f} s (n{len(gaps)}, <2 s {m([g < 2 for g in gaps]) * 100:3.0f}%)' if gaps else '     -          ') +
            '  any gap ' + (f'{np.median(gaps_any):6.1f} s' if gaps_any else '-'))
    # Text-only rolls, every roll logged
    say('\n-- rolls logged as text only (every roll logged; lean = the % in the line) --')
    tx = collections.defaultdict(list)
    for r in R:
        for ship, name, go, lean, t in r['txt']:
            tx[name].append((r['id'] + '/' + ship, go, lean, t))
    for _, name, axis, yes in CHAR_TEXT:
        E = tx.get(name, [])
        if not E:
            say(f'   {name} ({axis}): none in the records')
            continue
        b, se = char_fit([e[2] for e in E], [float(e[1]) for e in E], [e[0] for e in E])
        gaps = []
        by = collections.defaultdict(list)
        for e in E:
            by[e[0]].append(e[3])
        for v in by.values():
            v.sort()
            gaps += [y - x for x, y in zip(v, v[1:])]
        say(f'   {name + " (" + axis + ", go = " + yes + ")":58s} rolls {len(E):5d} ({len(E) / nb:.2f}/battle), go {m([e[1] for e in E]) * 100:3.0f}% vs mean lean '
            f'{m([e[2] for e in E]) * 100:3.0f}%; slope meant 1.00, measured {b:+.2f} ± {se:.2f}  {char_verdict(len(E), b, se)}; roll gap '
            + (f'{np.median(gaps):.0f} s' if gaps else '-'))
        say(f'      {char_buckets([(e[2], e[1], None) for e in E])}')
    # The yards: rolled from the first second every RollHold(30 s), logged on a change, never reset — the time share
    # "left short of the wind" (from 0 s: braced) is the roll's p = LeanOfMix(1 − Manoeuvre)
    ys = []
    for r in R:
        b = r['index']
        if not b or not r['dur']:
            continue
        for side in ('a', 'b'):
            s = b.get(side) or {}
            ax = ((s.get('captain') or {}).get('axes') or {}).get('manoeuvre')
            if ax is None:
                continue
            ch = sorted((t, v) for sh, t, v in r['yards'] if sh == s.get('ship'))
            state, last, short_t = False, 0.0, 0.0
            for t, v in ch:
                if state:
                    short_t += t - last
                state, last = v, t
            if state:
                short_t += r['dur'] - last
            ys.append((r['id'] + '/' + side, 0.15 + 0.70 * (1 - ax), short_t / r['dur'], len(ch)))
    if ys:
        b, se = char_fit([y[1] for y in ys], [y[2] for y in ys], [y[0] for y in ys])
        say(f'   {"the yards left short (1 - Manoeuvre; time share)":58s} ship-battles {len(ys)}, time short {m([y[2] for y in ys]) * 100:.0f}% vs mean lean '
            f'{m([y[1] for y in ys]) * 100:.0f}%; slope meant 1.00, measured {b:+.2f} ± {se:.2f}  {char_verdict(len(ys), b, se)}; changes a battle {m([y[3] for y in ys]):.1f}')
        parts = []
        for lo, hi in CHAR_BUCKETS:
            v = [y[2] for y in ys if lo <= y[1] < hi]
            if len(v) >= 20:
                parts.append(f'{lo:.2f}-{min(hi, 1):.2f} {m(v) * 100:3.0f}±{float(np.std(v)) / math.sqrt(len(v)) * 100:.0f}% (n{len(v)})')
        say('      ' + ('  '.join(parts) or '-'))
    seen = collections.Counter()
    for r in R:
        seen.update(r['seen'])
    if seen:
        say('   seen, not parsed (lines):')
        for name, v in seen.most_common():
            say(f'      {v:6d}  {name}')


LEVELS = ('Easy', 'Normal', 'Hard')
LEVEL_BANDS = ((0.0, 0.35), (0.35, 0.6), (0.6, 1.01))


def level_read(run, stride=1):
    """Every `decision` event of the run with the level of the ship that made it (from the index: side -> ship, level).
    stride > 1 reads every stride-th record only (a 10 000-battle run in a minute). Rows: (ship-in-battle, move, noMove,
    how, go, lean, worth, seen, net, level)."""
    lv = {}
    for f in glob.glob(os.path.join(run, 'w*', 'arena_index.jsonl')):
        for line in open(f, encoding='utf-8'):
            try:
                b = json.loads(line)
            except ValueError:
                continue
            for side in ('a', 'b'):
                s = b.get(side) or {}
                if s.get('ship'):
                    lv[(b.get('id'), s['ship'])] = s.get('level', '?')
    rows = []
    for i, p in enumerate(sorted(glob.glob(os.path.join(run, 'w*', 'battles', '*.jsonl.gz')))):
        if i % stride:
            continue
        bid = os.path.basename(p)[:-len('.jsonl.gz')]
        bid = bid[len('battle_'):] if bid.startswith('battle_') else bid
        try:
            with gzip.open(p, 'rt', encoding='utf-8') as fh:
                for line in fh:
                    if '"decision"' not in line[:24]:
                        continue
                    e = json.loads(line)
                    if e.get('lean') is None:
                        continue
                    rows.append((bid + '/' + e['ship'], e['move'], e.get('noMove', ''), e.get('how', ''), bool(e.get('go')),
                                 e['lean'], e.get('worth', 0.0), e.get('seen', 0.0), e.get('net', 0.0), lv.get((bid, e['ship']), '?')))
        except (OSError, EOFError, ValueError):
            pass
    return rows


def level_character(run, stride=1):
    """Section 22 (issue 104): LEVEL vs CHARACTER. The user: a captain's character must be felt; the level may change
    only HOW WELL he does it, not WHAT he decides. For every decision with a pair of moves: the go share over ALL his
    evaluations (a gate or veto counts as "no") by level x leaning band — at the same leaning the levels should agree; the
    share settled by a gate before any roll, by level; the slope of go on leaning per level (meant 1.0); and how far his
    misjudging moved the worth (mean |seen - worth|) and how often it crossed 0.5 (a flip: he saw it good when it was poor,
    or the other way). Verdict per decision: the largest go-share gap between levels inside one leaning band, in errors."""
    head('22 level vs character: does the level change WHAT is decided? (issue 104)')
    R = level_read(run, stride)
    if not R:
        say('   no decision events')
        return
    say(f'{len(R)} decision events{" (every " + str(stride) + "th record)" if stride > 1 else ""}. go = share of "yes" over all evaluations '
        f'(gate/veto = no); bands of leaning {", ".join(f"{a:.2f}-{min(b, 1):.2f}" for a, b in LEVEL_BANDS)}; E/N/H = Easy/Normal/Hard.')
    per = collections.defaultdict(list)
    for r in R:
        per[(r[1], r[2])].append(r)
    short = lambda k: (k[0].replace('AI: ', '') + ' / ' + k[1].replace('AI: ', ''))[:34]
    say(f'\n   {"decision":34s} {"lvl":3s} {"evals":>6s} {"gate":>5s} {"go":>4s}  ' +
        '  '.join(f'{"go@" + format(a, ".2f") + "-" + format(min(b, 1), ".2f"):>15s}' for a, b in LEVEL_BANDS) +
        f'  {"slope":>11s} {"|err|":>5s} {"flip":>5s}')
    verdicts = []
    for k in sorted(per, key=lambda k: -len(per[k])):
        E = per[k]
        if len(E) < 60:
            continue
        cells = {}
        for lvl in LEVELS:
            L = [e for e in E if e[9] == lvl]
            if not L:
                continue
            gate = m([e[3] in ('gate', 'veto') for e in L])
            band = []
            for a, b in LEVEL_BANDS:
                x = [e[4] for e in L if a <= e[5] < b]
                if len(x) >= 20:
                    p = m(x)
                    band.append(f'{p * 100:3.0f}±{math.sqrt(p * (1 - p) / len(x)) * 100:2.0f}% n{len(x):<5d}')
                    cells.setdefault((a, b), []).append((lvl, p, len(x)))
                else:
                    band.append(f'{"-":>15s}')
            b_, se = char_fit([e[5] for e in L], [float(e[4]) for e in L], [e[0] for e in L])
            err = m([abs(e[7] - e[6]) for e in L])
            flip = m([(e[7] >= 0.5) != (e[6] >= 0.5) for e in L])
            say(f'   {short(k):34s} {lvl[0]:3s} {len(L):6d} {gate * 100:4.0f}% {m([e[4] for e in L]) * 100:3.0f}%  ' + '  '.join(band) +
                f'  {b_:+5.2f}±{se:4.2f} {err:5.2f} {flip * 100:4.0f}%')
        worst, wtxt = 0.0, 'same at every leaning'
        for (a, b), c in cells.items():
            for i in range(len(c)):
                for j in range(i + 1, len(c)):
                    (l1, p1, n1), (l2, p2, n2) = c[i], c[j]
                    se = math.sqrt(max(p1 * (1 - p1) / n1 + p2 * (1 - p2) / n2, 1e-9))
                    z = abs(p1 - p2) / se
                    if z > worst and abs(p1 - p2) >= 0.05:
                        worst, wtxt = z, f'{l1[0]} {p1 * 100:.0f}% vs {l2[0]} {p2 * 100:.0f}% at lean {a:.2f}-{min(b, 1):.2f} ({z:.1f} errors)'
        verdicts.append((short(k), 'LEVEL CHANGES WHAT' if worst >= 3 else 'level hardly matters', wtxt))
    say('\n-- verdict: the largest gap between levels at the same leaning (>= 5 pp and 3 errors = the level decides) --')
    for name, v, t in verdicts:
        say(f'   {name:34s} {v:20s} {t}')


def character_pair(run_a, run_b, both):
    """In pair(): go share of every decision's ROLLS in A and in B, battle n against n. Two-proportion B − A treats every
    roll as independent, which it is not (the same captain, the same battle, a roll held for a while): the per-battle
    paired version — mean over battles of (go share B − go share A), paired t, over battles with rolls in both — is the
    honest one. This is how a change in a character weight is checked with few battles."""
    RA = {r['n']: r for r in char_read(run_a) if r['n'] is not None}
    RB = {r['n']: r for r in char_read(run_b) if r['n'] is not None}
    ns = [n for n in both if n in RA and n in RB]
    say('\n-- character by decisions, rolls only (A against B; per battle = paired over battles with rolls in both) --')
    if not ns:
        say('   no records in both runs')
        return
    def rolls(r):
        d = collections.defaultdict(list)
        for ship, mv_, _, how, go, lean, _, _ in r['dec']:
            if how == 'roll':
                d[mv_.replace('AI: ', '')].append((go, lean if lean is not None else float('nan')))
        return d
    ra, rb = {n: rolls(RA[n]) for n in ns}, {n: rolls(RB[n]) for n in ns}
    names = collections.Counter()
    for n in ns:
        for k, v in list(ra[n].items()) + list(rb[n].items()):
            names[k] += len(v)
    say(f'   {len(ns)} battles with records in both')
    for k, _ in names.most_common():
        xa = [x for n in ns for x in ra[n].get(k, [])]
        xb = [x for n in ns for x in rb[n].get(k, [])]
        if len(xa) < 5 or len(xb) < 5:
            say(f'   {k:22s} too few rolls (A {len(xa)}, B {len(xb)})')
            continue
        pa, pb = m([g for g, _ in xa]), m([g for g, _ in xb])
        se = math.sqrt(pa * (1 - pa) / len(xa) + pb * (1 - pb) / len(xb))
        d = pb - pa
        diffs = [m([g for g, _ in rb[n][k]]) - m([g for g, _ in ra[n][k]]) for n in ns if ra[n].get(k) and rb[n].get(k)]
        if len(diffs) >= 3:
            md = sum(diffs) / len(diffs)
            sd = math.sqrt(sum((x - md) ** 2 for x in diffs) / (len(diffs) - 1))
            mse = sd / math.sqrt(len(diffs))
            pbat = f'{md * 100:+5.1f} ± {mse * 100:4.1f} pp t {md / mse if mse > 0 else 0:+5.2f} ({len(diffs)})'
        else:
            pbat = f'- ({len(diffs)} battles)'
        la, lb = float(np.nanmean([l for _, l in xa])), float(np.nanmean([l for _, l in xb]))
        say(f'   {k:22s} A {pa * 100:5.1f}% (n{len(xa):5d})  B {pb * 100:5.1f}% (n{len(xb):5d})  B-A {d * 100:+5.1f} ± {se * 100:4.1f} pp z {d / se if se > 0 else 0:+5.2f} | '
            f'per battle {pbat} | lean {la:.2f} -> {lb:.2f} | rolls/battle {len(xa) / len(ns):.1f} -> {len(xb) / len(ns):.1f}')


# Pocock's constant two-sided boundary for alpha 0.05 by the number of looks (5 looks: 2.413)
POCOCK = {1: 1.960, 2: 2.178, 3: 2.289, 4: 2.361, 5: 2.413, 6: 2.453, 7: 2.485, 8: 2.512, 9: 2.535, 10: 2.555}


def checkpoints(A, Bx, both, effect=3.0, effect_len=0.5):
    """Issue 96, step 6: sequential checking of a paired run. The paired B − A of 'no winner', 'A side won' and 'length'
    on the first 100, 200, 400, 800, 1200, 1600, 2000… battles by battle number n (only the looks the runs reached),
    each with its z (mean of the per-battle differences / its standard error).
    Rule: looking at the same growing run several times and stopping at the first |z| >= 1.96 would raise false alarms
    from 5% to ~14% at 5 looks. A constant (Pocock) boundary keeps the whole at 5%: |z| >= 2.41 for up to 5 looks
    (100…1200), a larger one after (2.45 at 6, 2.51 at 8, 2.56 at 10) -> "difference shown, can stop". Futility (non-
    binding): the 95% interval at this look lies wholly inside ±effect (default 3 pp for shares, --effect; 0.5 min for
    length, --effect-len) -> "no difference of that size, can stop". Otherwise "go on". Looks here are not evenly spaced
    (they double), which makes Pocock's boundary slightly conservative, never lax."""
    say('\n-- checkpoints (sequential check; Pocock boundary |z| >= 2.41 up to 5 looks: "difference shown"; 95% interval '
        f'inside ±{effect:g} pp (length ±{effect_len:g} min): "no difference of that size"; else "go on") --')
    top = max(both) + 1 if both else 0
    looks = [N for N in [100, 200, 400, 800] + list(range(1200, 100001, 400)) if N <= top] or [top]
    fs = (('no winner', lambda b: float(b['winner'] == ''), True), ('A side won', lambda b: float(b['winner'] == 'A'), True),
          ('length, min', lambda b: b['dur'] / 60, False))
    verdict = {}
    for i, N in enumerate(looks):
        sub = [n for n in both if n < N]
        bound = POCOCK.get(max(5, i + 1), 2.6)
        parts = []
        for name, f, is_share in fs:
            d = [f(Bx[n]) - f(A[n]) for n in sub]
            if len(d) < 3:
                continue
            mean = sum(d) / len(d)
            se = math.sqrt(sum((x - mean) ** 2 for x in d) / (len(d) - 1)) / math.sqrt(len(d))
            k = 100.0 if is_share else 1.0
            eff = effect / 100 if is_share else effect_len
            z = mean / se if se > 0 else 0.0
            if abs(z) >= bound:
                v = 'shown, stop'
            elif abs(mean) + 1.96 * se < eff:
                v = 'none that size, stop'
            else:
                v = 'go on'
            verdict[name] = (N, len(d), v)
            parts.append(f'{name} {mean * k:+5.1f} ± {se * k:4.1f}{" pp" if is_share else " min"} z {z:+5.2f} {v}')
        say(f'   first {N:5d} ({len(sub):4d}, |z| >= {bound:.2f}): ' + ' | '.join(parts))
    say('   verdict at the last look: ' + '; '.join(f'{k} — {v} ({c} battles)' for k, (_, c, v) in verdict.items()))
    # How many paired battles to see an effect in 'no winner', from the spread of the paired differences measured here
    d = [float(Bx[n]['winner'] == '') - float(A[n]['winner'] == '') for n in both]
    if len(d) >= 30:
        mean = sum(d) / len(d)
        sd = math.sqrt(sum((x - mean) ** 2 for x in d) / (len(d) - 1))
        say(f'   power, no winner: sd of a paired difference {sd:.3f} (pairs that differ {m([x != 0 for x in d]) * 100:.0f}%). Paired battles needed '
            '(two errors / 80% power at |z| 1.96 / 80% power at the Pocock 2.41):')
        say('      ' + '   '.join(f'{e} pp: {(2 * sd / (e / 100)) ** 2:5.0f} / {((1.96 + 0.84) * sd / (e / 100)) ** 2:5.0f} / {((2.41 + 0.84) * sd / (e / 100)) ** 2:5.0f}'
                                  for e in (2, 3, 5)))


def scenarios(B):
    """M20.13: arena scenarios (-arenaScenario, ArenaScenarios.cs) — short staged situations with a known right answer,
    ship A judged. Per scenario: played, judged (an unstaged instance — e.g. no ground near the map's spot — is left
    out), the success share ± its 95% error, the median seconds to the verdict, the commonest failure reasons (and the
    bot's mode / the guns' own reasons in the note), and the share by class pair, by wind band and by lean bucket of the
    axis the scenario names (the share should follow it as a chance, not jump as a rule)."""
    rows = [b for b in B if b.get('scenario')]
    head('scenarios (M20.13)')
    if not rows:
        say('   no scenario battles in this run (arena.ps1 start -Scenario all)')
        return

    def share(xs):
        n = len(xs)
        if not n:
            return '      -'
        p = sum(xs) / n
        return f'{p * 100:5.1f}% ± {1.96 * math.sqrt(p * (1 - p) / n) * 100:4.1f} (n {n})'

    def band(b):
        w = b.get('scenarioWind') or b.get('wind') or 0
        return '0-6' if w < 6 else '6-12' if w < 12 else '12+'

    def bucket(v):
        return None if v is None else '0-0.33' if v < 1 / 3 else '0.33-0.67' if v < 2 / 3 else '0.67-1'

    by = collections.defaultdict(list)
    for b in rows:
        by[b['scenario']].append(b)
    say(f'   {len(rows)} scenario battles: ' + ', '.join(f'{k} {len(v)}' for k, v in sorted(by.items())))
    # 2026-12-12 (#104): one line a scenario — n, staged, success, its key numbers (scenarioM: mean over the staged ones)
    say('\n-- one line a scenario (2026-12-12): n, staged, success, mean of what it measured --')
    for name in sorted(by):
        bs = by[name]
        st = [b for b in bs if b.get('scenarioOk') is not None]
        okn = sum(1 for b in st if b['scenarioOk'])
        say(f'   {name:11s} n {len(bs):3d}  staged {len(st) / max(len(bs), 1) * 100:4.0f}%  success {okn / max(len(st), 1) * 100:4.0f}%  ' + scen_means(st))
        vars_ = collections.defaultdict(list)
        for b in st:
            if b.get('scenarioVar'):
                vars_[b['scenarioVar']].append(b)
        if len(vars_) > 1:
            for v, vb in sorted(vars_.items()):
                say(f'      {v:16s} n {len(vb):3d}  success {sum(1 for b in vb if b["scenarioOk"]) / len(vb) * 100:4.0f}%  ' + scen_means(vb))
        # losing: "ran" against his leaning to run (the fix's roll): a slope 15-85%, not a step
        if name == 'losing':
            for v, vb in sorted(vars_.items()) or [('all', st)]:
                pts = [(b['scenarioM'].get('runLean'), b['scenarioM'].get('ran')) for b in vb
                       if b.get('scenarioM') and b['scenarioM'].get('runLean') is not None and b['scenarioM'].get('ran') is not None]
                if not pts:
                    continue
                cells = []
                for lo, hi in ((0.0, 0.2), (0.2, 0.45), (0.45, 0.7), (0.7, 1.0)):
                    xs = [r_ for l_, r_ in pts if lo <= l_ < hi]
                    cells.append(f'lean {lo:.2f}-{hi:.2f}: ran {np.mean(xs) * 100:3.0f}% (n {len(xs)})' if xs else f'lean {lo:.2f}-{hi:.2f}: -')
                P = np.array(pts, dtype=float)
                r_ = float(np.corrcoef(P[:, 0], P[:, 1])[0, 1]) if len(P) > 2 and P[:, 0].std() > 0 and P[:, 1].std() > 0 else float('nan')
                say(f'      ran by leaning, {v}: ' + ';  '.join(cells) + f';  r {r_:+.2f}')
    for name in sorted(by):
        bs = by[name]
        judged = [b for b in bs if b.get('scenarioOk') is not None]
        ok = [1 if b['scenarioOk'] else 0 for b in judged]
        say(f'\n-- {name}: played {len(bs)}, judged {len(judged)}, limit {bs[0].get("scenarioLimit", "?")} s, axis {bs[0].get("scenarioAxis", "-")} --')
        uns = collections.Counter(b.get('scenarioWhy', '?') for b in bs if b.get('scenarioOk') is None)
        for k, v in uns.most_common(3):
            say(f'   unstaged {v:4d}  {k}')
        if not judged:
            continue
        say(f'   success      {share(ok)}')
        t_ok = [b['scenarioSec'] for b in judged if b['scenarioOk'] and b.get('scenarioSec') is not None]
        t_all = [b['scenarioSec'] for b in judged if b.get('scenarioSec') is not None]
        say(f'   verdict at   median {np.median(t_all):.1f} s (successes {np.median(t_ok) if t_ok else float("nan"):.1f} s)')
        fails = [b for b in judged if not b['scenarioOk']]
        if fails:
            say('   failures by reason:')
            for k, v in collections.Counter(b.get('scenarioWhy', '?') for b in fails).most_common(5):
                say(f'      {v:4d}  {k}')
            notes = collections.Counter(re.sub(r'\d+(\.\d+)?', '#', (b.get('scenarioNote') or '-'))[:90] for b in fails)
            say('   failures by note (mode; the guns\' own reason):')
            for k, v in notes.most_common(5):
                say(f'      {v:4d}  {k}')
        bfire = [b for b in judged if b.get('scenarioBFire') is not None]
        if bfire:
            say(f'   B fired before the verdict in {len(bfire)} of {len(judged)} (median {np.median([b["scenarioBFire"] for b in bfire]):.1f} s)')
        for title, key in (('class A-B', lambda b: cls(b['a']) + '-' + cls(b['b'])), ('wind m/s', band),
                           (f'{bs[0].get("scenarioAxis", "axis")} of A', lambda b: bucket(b.get('scenarioAxisValue')))):
            groups = collections.defaultdict(list)
            for b in judged:
                k = key(b)
                if k is not None:
                    groups[k].append(1 if b['scenarioOk'] else 0)
            if len(groups) > 0:
                order = {'0-6': 0, '6-12': 1, '12+': 2}
                say(f'   by {title}: ' + ';  '.join(f'{k} {share(v)}' for k, v in sorted(groups.items(), key=lambda kv: (order.get(kv[0], 9), kv[0]))))
        xs = [b['scenarioAxisValue'] for b in judged if b.get('scenarioAxisValue') is not None]
        ys = [1 if b['scenarioOk'] else 0 for b in judged if b.get('scenarioAxisValue') is not None]
        if len(xs) >= 10 and np.std(xs) > 0 and np.std(ys) > 0:
            say(f'   axis against success: r {float(np.corrcoef(xs, ys)[0, 1]):+.2f} (lean 15-85%: a chance follows the axis as a slope, not a step)')


SCEN_KEYS = {   # 2026-12-12 (#104): the key numbers printed first, the rest after
    'grape': ['grapeShare', 'nearVolleys', 'firstGrape', 'herMenLost', 'ourMenLost', 'rangeAxis'],
    'volleyturn': ['fired', 'firstFire', 'drops', 'commits', 'turnDeg', 'twaFire'],
    'cripple': ['chainVolleys', 'volleys', 'rakeVolleys', 'herHullLost', 'deadArcSec', 'herSail0', 'herSailEnd'],
    'losing': ['ran', 'runAt', 'runRolls', 'runLean', 'ourSail', 'herSail'],
    'ground': ['struck', 'strikeAt', 'roundGroundSec', 'distEnd', 'volleys', 'groundAhead', 'tries'],
    'turn': ['ratio', 'real', 'plan', 'speedAtOrder', 'longWay', 'turnDeg'],
    'rake': ['deadArcSec', 'volleys', 'aspect0', 'dist0'],
    'kite': ['volleys', 'firstFire', 'bVolleys', 'bHits', 'closing', 'distEnd', 'bandShare', 'grapeFarSec',
             'returnFire', 'angleOff', 'grapeBarred', 'settles', 'broadsideShare', 'turnBig'],   # #133
    'circle': ['volleys', 'firstFire', 'outArc', 'helmErr', 'planLead', 'helmTurn', 'helmFull', 'turnSec', 'turnDrySec', 'bVolleys', 'bHits', 'bandShare',
               'bRate', 'bBeamOff', 'bHelm', 'helmAll', 'helmTrack', 'planClock', 'gaveUp', 'drops', 'distEnd', 'bHelmCap'],   # #133
    'steer': ['onSec', 'onRatio', 'plan', 'helmMean', 'helmAgainst', 'rateShare', 'wantLag', 'overshoot', 'longWay',
              'goalDeg', 'speedAtOrder'],   # #140
    'ram': ['stemHit', 'anyTouch', 'hitSec', 'missBy', 'dropped', 'dropSec', 'dropOff', 'aimFrozenSec', 'ramModeSec',
            'planSec', 'planAt', 'bowGateNotes', 'cross', 'bSail'],   # #140
    'island': ['shoreHit', 'reachSec', 'sideFlips', 'detours', 'detourSec', 'roundSec', 'distEnd', 'groundAhead',
               'distB', 'tries'],   # #140
}


def scen_means(bs):
    """Means of each scenarioM key over these battles (a key absent in a battle: not counted; 'n' when not in all)."""
    if not bs:
        return ''
    keys = []
    name = bs[0].get('scenario', '')
    for b in bs:
        for k in (b.get('scenarioM') or {}):
            if k not in keys:
                keys.append(k)
    first = [k for k in SCEN_KEYS.get(name, []) if k in keys]
    parts = []
    for k in first + [k for k in keys if k not in first and k not in ('dist0', 'staleplan', 'way', 'twa0')]:
        xs = [b['scenarioM'][k] for b in bs if (b.get('scenarioM') or {}).get(k) is not None]
        if xs:
            parts.append(f'{k} {np.mean(xs):.2f}' + ('' if len(xs) == len(bs) else f' (n {len(xs)})'))
    return ', '.join(parts)


def scenarios_pair(A, Bx, both):
    """M20.13, inside pair(): each scenario's success as one more paired share (the same n and the same scenario in both
    runs, both judged), McNemar as for the other shares."""
    names = sorted({A[n]['scenario'] for n in both if A[n].get('scenario') and A[n].get('scenario') == Bx[n].get('scenario')})
    if not names:
        return
    say('\n-- scenarios (M20.13): success B - A, instance by instance --')
    for name in names:
        ns = [n for n in both if A[n].get('scenario') == name and Bx[n].get('scenario') == name
              and A[n].get('scenarioOk') is not None and Bx[n].get('scenarioOk') is not None]
        if not ns:
            continue
        xa = [bool(A[n]['scenarioOk']) for n in ns]
        xb = [bool(Bx[n]['scenarioOk']) for n in ns]
        b01 = sum(1 for x, y in zip(xa, xb) if not x and y)
        b10 = sum(1 for x, y in zip(xa, xb) if x and not y)
        chi = (abs(b01 - b10) - 1) ** 2 / (b01 + b10) if b01 + b10 else 0.0
        p = math.erfc(math.sqrt(chi / 2)) if b01 + b10 else 1.0
        d = (sum(xb) - sum(xa)) / len(ns) * 100
        say(f'   {name:22s} A {sum(xa) / len(ns) * 100:5.1f}%  B {sum(xb) / len(ns) * 100:5.1f}%  B-A {d:+5.1f} pp  '
            f'(n {len(ns)}; only A {b10}, only B {b01}; McNemar p {p:.3f})')
        # 2026-12-12 (#104): the key numbers, instance by instance (both have the key)
        for k in SCEN_KEYS.get(name, []):
            pr = [(A[n_]['scenarioM'][k], Bx[n_]['scenarioM'][k]) for n_ in ns
                  if (A[n_].get('scenarioM') or {}).get(k) is not None and (Bx[n_].get('scenarioM') or {}).get(k) is not None]
            if pr:
                P = np.array(pr, dtype=float)
                dd = P[:, 1] - P[:, 0]
                se = dd.std(ddof=1) / math.sqrt(len(dd)) if len(dd) > 1 else float('nan')
                say(f'      {k:16s} A {P[:, 0].mean():7.2f}  B {P[:, 1].mean():7.2f}  B-A {dd.mean():+7.2f} ± {1.96 * se:.2f} (n {len(dd)})')


def diverge(run_a, run_b):
    """Issue 96, M20.10: two runs with the same seeds — when and why battle n of A stops being battle n of B, from the
    records' `state` lines second by second, and how much of every index number the conditions decide (the
    correlation between the twins; the rest is the throws inside the battle)."""
    def index(run):
        got = {}
        for f in glob.glob(os.path.join(run, 'w*', 'arena_index.jsonl')):
            for line in open(f, encoding='utf-8'):
                try:
                    b = json.loads(line)
                except ValueError:
                    continue
                if 'botSeed' in b and b['outcome'] != 'aborted' and not b.get('mapFailed'):
                    got[b['n']] = (b, os.path.dirname(f))
        return got

    def record(at):
        b, d = at
        p = glob.glob(os.path.join(d, 'battles', f'*{b["id"]}*.jsonl.gz'))
        ev = []
        for line in gzip.open(p[0], 'rt', encoding='utf-8') if p else ():
            try:
                ev.append(json.loads(line))
            except ValueError:
                pass
        return ev

    num = re.compile(r'[-+]?\d+(?:\.\d+)?')
    kind = lambda x: num.sub('#', re.sub(r'\[AI\] \S+:', '[AI]', x))[:64]
    A, Bx = index(run_a), index(run_b)
    both = sorted(set(A) & set(Bx))
    name_a, name_b = (os.path.basename(os.path.normpath(r)) for r in (run_a, run_b))
    say(f'== diverge: {name_a} against {name_b}, {len(both)} battles in both ==')
    if not both:
        return
    ka, kb = A[both[0]][0].get('knowledge', '?'), Bx[both[0]][0].get('knowledge', '?')   # 2026-12-12: the bot's knowledge file (hash)
    say(f'   seeds bot {A[both[0]][0]["botSeed"]}, roll {A[both[0]][0].get("rollSeed")}, knowledge {ka}' + ('' if ka == kb else f' / {kb} (DIFFERENT)'))
    if ka != kb:
        say('   WARNING: the bots loaded different knowledge files (hash): the twins can part for that alone')
    marks = ('any', 'ship 1 m', 'ship 10 m', 'ship 50 m', 'ship 100 m', 'heading 10°', 'heading 45°', 'range 50 m', 'mode')
    rows, t0_kinds, why, carried = [], collections.Counter(), collections.Counter(), 0
    for n in both:
        ra, rb = record(A[n]), record(Bx[n])
        sa = {(e['ship'], round(e['t'])): e for e in ra if e['e'] == 'state'}
        sb = {(e['ship'], round(e['t'])): e for e in rb if e['e'] == 'state'}
        ships = sorted({k[0] for k in sa})
        at = dict.fromkeys(marks)
        for t in range(int(min(A[n][0]['dur'], Bx[n][0]['dur'])) + 1):
            dp = dh = dg = 0.0
            anyd = md = False
            for ship in ships:
                a, b = sa.get((ship, t)), sb.get((ship, t))
                if not a or not b:
                    continue
                p = math.hypot(a['x'] - b['x'], a['z'] - b['z'])
                h = abs((a['heading'] - b['heading'] + 180) % 360 - 180)
                dp, dh, dg = max(dp, p), max(dh, h), max(dg, abs(a.get('dist', 0) - b.get('dist', 0)))
                anyd |= p > 0.002 or h > 0.002 or abs(a['heel'] - b['heel']) > 0.002 or abs(a['speed'] - b['speed']) > 0.002
                md |= a.get('aiMode') != b.get('aiMode')
            for k, v in zip(marks, (anyd, dp > 1, dp > 10, dp > 50, dp > 100, dh > 10, dh > 45, dg > 50, md)):
                if v and at[k] is None:
                    at[k] = t
        t = at['any']
        if t is not None:   # what differs in the orders at the first second the ships differ
            w = set()
            for ship in ships:
                for tt in (t - 1, t):
                    a, b = sa.get((ship, tt)), sb.get((ship, tt))
                    if a and b:
                        w |= {k for k in ('helm', 'sail', 'wind') if abs(a[k] - b[k]) > 0.005}
            why[', '.join(sorted(w)) or 'same helm, sail and wind (waves, physics)'] += 1
        # State left over from the battle before on this copy: a side still reloading at second 0
        if any(e['portReload'] > 0 or e['stbdReload'] > 0 for r in (sa, sb) for (s, tt), e in r.items() if tt == 0):
            carried += 1
        la = collections.Counter(e['text'] for e in ra if e['e'] == 'log' and e['t'] < 0.011 and '[AI]' in e['text'])
        lb = collections.Counter(e['text'] for e in rb if e['e'] == 'log' and e['t'] < 0.011 and '[AI]' in e['text'])
        for k in {kind(x) for x in (la - lb) + (lb - la)}:
            t0_kinds[k] += 1
        fire = min([e['t'] for r in (ra, rb) for e in r if e['e'] == 'fire'] or [1e9])
        rows.append((at, fire, A[n][0]['winner'] == Bx[n][0]['winner']))
    say('\n-- second at which the twins differ by … (median; 10% / 90% of battles; never) --')
    for k in marks:
        v = [r[0][k] if r[0][k] is not None else 1e9 for r in rows]
        q = lambda p: (lambda x: f'{x:5.0f}' if x < 1e8 else '    -')(float(np.percentile(v, p)))
        say(f'   {k:12s} {q(50)} s   {q(10)} / {q(90)}   never {sum(1 for x in v if x > 1e8)}')
    say('   (any: position, heading, heel or way differ at all)')
    say('\n-- at the first second they differ, the orders differ in --')
    for k, v in why.most_common():
        say(f'   {v:4d}  {k}')
    say(f'\n-- a side still reloading at second 0 (left over from the battle before): {carried} of {len(rows)} pairs --')
    say('\n-- lines the bot logged at second 0 that the twin did not (pairs) --')
    for k, v in t0_kinds.most_common(12):
        say(f'   {v:4d}  {k}')
    fires = [r[1] for r in rows]
    say(f'\n-- first broadside (the earlier twin): median {np.median(fires):.0f} s; before it the twins were over 10 m apart in '
        f'{sum(1 for r in rows if r[0]["ship 10 m"] is not None and r[0]["ship 10 m"] < r[1])} pairs, over 50 m in '
        f'{sum(1 for r in rows if r[0]["ship 50 m"] is not None and r[0]["ship 50 m"] < r[1])} of {len(rows)} --')
    for cut in (60, 120):
        early = [r[2] for r in rows if r[0]['range 50 m'] is not None and r[0]['range 50 m'] < cut]
        late = [r[2] for r in rows if not (r[0]['range 50 m'] is not None and r[0]['range 50 m'] < cut)]
        say(f'   same winner when the range parts by 50 m before {cut} s: {m(early) * 100:.0f}% of {len(early)}; later or never: {m(late) * 100:.0f}% of {len(late)}')

    def numbers(b):
        a, e = b['a'], b['b']
        la, lb, mins = 1 - a.get('hp', 1), 1 - e.get('hp', 1), max(b['dur'] / 60, 0.5)
        vol = sum(a['volleys']) + sum(e['volleys'])
        return {'no winner': float(b['winner'] == ''), 'A won': float(b['winner'] == 'A'), 'broke off': float(b['outcome'] == 'broke off'),
                'length, min': b['dur'] / 60, 'hull lost (both)': la + lb, 'hull lost (the worse)': max(la, lb),
                'hull lost a minute': (la + lb) / mins, 'exchange A - B': lb - la, 'broadsides a minute': vol / mins,
                'crew lost (both)': 2 - a.get('crew', 1) - e.get('crew', 1), 'rig lost (both)': 2 - a.get('rig', 1) - e.get('rig', 1),
                'distance': (a.get('avgDist', 0) + e.get('avgDist', 0)) / 2}
    na, nb = [numbers(A[n][0]) for n in both], [numbers(Bx[n][0]) for n in both]
    nw = np.array([x['no winner'] for x in na + nb])
    say('\n-- how much the conditions decide: the twins\' correlation r; 1 - r is the throws inside the battle --')
    say('   "3 pp": a change that turned 3 pp of no-winner battles into decided ones would move this number by so many of')
    say('   its errors on 400 paired battles (from how decided and no-winner battles differ in it)')
    say(f'   {"":22s} {"mean":>8s} {"sd":>8s} {"r":>6s} {"inside":>7s} {"1 error of B-A / 400":>21s} {"3 pp":>6s}')
    for k in na[0]:
        xa, xb = np.array([x[k] for x in na]), np.array([x[k] for x in nb])
        allx = np.concatenate([xa, xb])
        if allx.std() == 0:
            continue
        r = float(np.corrcoef(xa, xb)[0, 1])
        se = float((xb - xa).std(ddof=1)) / math.sqrt(400)
        shift = 0.03 * abs(allx[nw == 0].mean() - allx[nw == 1].mean()) if 0 < nw.mean() < 1 else 0.0
        say(f'   {k:22s} {allx.mean():8.3f} {allx.std(ddof=1):8.3f} {r:+6.2f} {(1 - r) * 100:6.0f}% {se:21.4f} {(shift / se if se > 0 else 0.0):6.2f}')


def main():
    args = sys.argv[1:]
    if not args:
        print(__doc__)
        return
    run = args[0]
    opt = lambda k, d: args[args.index(k) + 1] if k in args else d
    if '--list' in args:
        list_battles(run, opt('--list', ''))
        return
    if '--pair' in args:
        pair(run, opt('--pair', ''), float(opt('--effect', 3)), float(opt('--effect-len', 0.5)))
        with open(os.path.join(run, 'analysis_pair.txt'), 'w', encoding='utf-8') as f:
            f.write('\n'.join(out_lines) + '\n')
        print('\n->', os.path.join(run, 'analysis_pair.txt'))
        return
    if '--diverge' in args:
        diverge(run, opt('--diverge', ''))
        with open(os.path.join(run, 'analysis_diverge.txt'), 'w', encoding='utf-8') as f:
            f.write('\n'.join(out_lines) + '\n')
        print('\n->', os.path.join(run, 'analysis_diverge.txt'))
        return
    if '--trace' in args:
        trace(run, opt('--trace', ''), float(opt('--from', 0)), float(opt('--to', 0)), float(opt('--step', 5)))
        return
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
    if '--only' in args and args[args.index('--only') + 1] == 'v40':   # section 19 alone -> analysis_v40.txt
        v40_research(run, B)
        with open(os.path.join(run, 'analysis_v40.txt'), 'w', encoding='utf-8') as f:
            f.write('\n'.join(out_lines) + '\n')
        return
    if '--only' in args and args[args.index('--only') + 1] == 'fixes':   # section 20 alone -> analysis_fixes.txt
        fixes_section(B, S)
        with open(os.path.join(run, 'analysis_fixes.txt'), 'w', encoding='utf-8') as f:
            f.write('\n'.join(out_lines) + '\n')
        return
    if '--only' in args and args[args.index('--only') + 1] == 'character':   # section 21 alone -> analysis_character.txt
        character(run)
        with open(os.path.join(run, 'analysis_character.txt'), 'w', encoding='utf-8') as f:
            f.write('\n'.join(out_lines) + '\n')
        return
    if '--only' in args and args[args.index('--only') + 1] == 'level':   # section 22 alone -> analysis_level.txt
        level_character(run, int(opt('--stride', 1)))
        with open(os.path.join(run, 'analysis_level.txt'), 'w', encoding='utf-8') as f:
            f.write('\n'.join(out_lines) + '\n')
        print('\n->', os.path.join(run, 'analysis_level.txt'))
        return
    if '--only' in args and args[args.index('--only') + 1] == 'decisions':
        decisions(run, min(n, 500), seed)
        with open(os.path.join(run, 'analysis_decisions.txt'), 'w', encoding='utf-8') as f:
            f.write('\n'.join(out_lines) + '\n')
        return
    if '--only' in args and args[args.index('--only') + 1] == 'scenarios':   # M20.13 alone -> analysis_scenarios.txt
        scenarios(B)
        with open(os.path.join(run, 'analysis_scenarios.txt'), 'w', encoding='utf-8') as f:
            f.write('\n'.join(out_lines) + '\n')
        print('\n->', os.path.join(run, 'analysis_scenarios.txt'))
        return
    if any(b.get('scenario') for b in B):   # a scenario run (M20.13): its own section first
        scenarios(B)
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
        v40_research(run, B)
        character(run)
        level_character(run)
    fixes_section(B, S)
    with open(os.path.join(run, 'analysis.txt'), 'w', encoding='utf-8') as f:
        f.write('\n'.join(out_lines) + '\n')
    print('\n->', os.path.join(run, 'analysis.txt'))


if __name__ == '__main__':
    if hasattr(sys.stdout, 'reconfigure'):
        sys.stdout.reconfigure(encoding='utf-8')
    main()
