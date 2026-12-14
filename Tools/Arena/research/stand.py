"""Stand: A's fire rate in the player-like scenarios (kite, circle). usage: stand.py run [run...]"""
import sys,glob,json
from collections import defaultdict
def load(r):
    D=defaultdict(lambda: dict(n=0,sec=0,v=0,bv=0,zero=0,first=[],band=0,ok=0,M=defaultdict(float)))
    for f in glob.glob(f'ArenaData/{r}/w*/arena_index.jsonl'):
        for l in open(f,encoding='utf-8'):
            j=json.loads(l); m=j.get('scenarioM') or {}; d=D[j.get('scenario','?')]
            d['n']+=1; d['sec']+=j['dur']; v=m.get('volleys',0); d['v']+=v; d['bv']+=m.get('bVolleys',0); d['zero']+=v==0
            if m.get('firstFire',-1)>=0: d['first'].append(m['firstFire'])
            d['ok']+=bool(j.get('scenarioOk', m.get('ok',0)))
            for k,x in m.items():
                if isinstance(x,(int,float)): d['M'][k]+=x
    return D
runs=sys.argv[1:]; R={r:load(r) for r in runs}
for sc in sorted({s for r in R.values() for s in r}):
    print(f"\n== {sc}")
    print(f"{'run':14} {'n':>4} {'A vol/min':>9} {'B vol/min':>9} {'A 0 volleys':>11} {'first fire p50':>14} {'broadside time':>14} {'grape far s':>11} {'turn dry s':>10}")
    for r in runs:
        d=R[r].get(sc)
        if not d or not d['n']: continue
        m=d['sec']/60; f=sorted(d['first']); M=d['M']; n=d['n']
        print(f"{r:14} {n:4} {d['v']/m:9.2f} {d['bv']/m:9.2f} {d['zero']/n*100:10.0f}% {(f[len(f)//2] if f else -1):13.0f}s {M.get('broadsideSec',0)/d['sec']*100:13.0f}% {M.get('grapeFarSec',0)/n:11.1f} {M.get('turnDrySec',0)/n:10.1f}")
