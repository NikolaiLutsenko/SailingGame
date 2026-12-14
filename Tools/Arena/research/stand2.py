import sys,glob,gzip,json,os
from collections import Counter,defaultdict
def med(v): v=sorted(v); return v[len(v)//2] if v else 0
sc=sys.argv[1]
for r in sys.argv[2:]:
    ids=set()
    for f in glob.glob(f'ArenaData/{r}/w*/arena_index.jsonl'):
        for l in open(f,encoding='utf-8'):
            j=json.loads(l)
            if j.get('scenario')==sc: ids.add(j['id'])
    P=defaultdict(lambda: dict(n=0,arc=0,load=0,arcL=0,vol=0,hard=0,off=[],mode=Counter(),dist=[],why=Counter(),ammo=Counter()))
    for f in glob.glob(f'ArenaData/{r}/w*/battles/*.jsonl.gz'):
        if not any(i in f for i in ids): continue
        first=None
        for l in gzip.open(f,'rt',encoding='utf-8'):
            if '"e":"state"' in l or '"e":"fire"' in l:
                j=json.loads(l); s=j['ship']
                if first is None: first=s
                d=P['A' if s==first else 'B']
                if j['e']=='fire': d['vol']+=1; continue
                b=j.get('bearing',0); off=abs(abs(b)-90)
                st=b>0
                loaded=(j.get('stbdReload',9)<=0 and j.get('stbdGuns',0)>0) if st else (j.get('portReload',9)<=0 and j.get('portGuns',0)>0)
                d['n']+=1; d['off'].append(off); d['arc']+=off<=7; d['load']+=loaded; d['arcL']+=(off<=7 and loaded)
                d['hard']+=abs(j.get('helm',0))>=0.9; d['mode'][j.get('aiMode')]+=1; d['dist'].append(j.get('dist',0))
                if loaded: d['ammo'][j.get('stbdAmmo' if st else 'portAmmo')]+=1
    print(f"== {r} / {sc}")
    for w in ('A','B'):
        d=P[w]; n=d['n'] or 1; m=n/60
        print(f"  {w}: {m:5.0f} min  vol/min {d['vol']/m:.2f} | in arc {d['arc']/n*100:3.0f}% | near side loaded {d['load']/n*100:3.0f}% | loaded&in arc {d['arcL']/n*100:3.0f}% | off-beam p50 {med(d['off']):3.0f} | helm hard {d['hard']/n*100:3.0f}% | dist p50 {med(d['dist']):.0f} | modes {', '.join(f'{k} {v/n*100:.0f}%' for k,v in d['mode'].most_common(4))} | loaded near ammo {dict(d['ammo'])}")
