import sys,glob,gzip,json,os
from collections import defaultdict
def med(v): v=sorted(v); return v[len(v)//2] if v else 0
src=sys.argv[1]; frm=sys.argv[2] if len(sys.argv)>2 else ''; to=sys.argv[3] if len(sys.argv)>3 else 'z'
P=defaultdict(lambda: dict(n=0,arc=0,off=[],toward=[],hard=0,vol=0,dist=[]))
files=glob.glob(src+'/*.jsonl.gz') if os.path.isdir(src) and glob.glob(src+'/*.jsonl.gz') else glob.glob(src+'/w*/battles/*.jsonl.gz')
for f in sorted(files)[:int(os.environ.get("NF","100000"))]:
    k=os.path.basename(f)[7:22]
    if frm and not (frm<=k<=to): continue
    rows=[];hp=False;first=None
    try:
        for l in gzip.open(f,'rt',encoding='utf-8'):
            if '"e":"state"' in l or '"e":"fire"' in l:
                j=json.loads(l); rows.append(j)
                if j.get('player'): hp=True
                if first is None: first=j['ship']
    except Exception: continue
    last={}
    for j in rows:
        if j.get('player'): continue
        if not hp and j['ship']!=first: continue     # arena: ship A only
        if j['e']=='fire':
            if j['ship'] in last: P[last[j['ship']]]['vol']+=1
            continue
        m=j.get('aiMode')
        if m in (None,'Idle','Struck') or j.get('dist',999)>=450: continue
        last[j['ship']]=m
        b=j.get('bearing',0); d=P[m]
        d['n']+=1; off=abs(abs(b)-90); d['off'].append(off); d['arc']+=off<=7; d['toward'].append(90-abs(b)); d['hard']+=abs(j.get('helm',0))>=0.9; d['dist'].append(j['dist'])
T=sum(d['n'] for d in P.values()) or 1
print(f"{'mode':10} {'time':>5} {'vol/min':>7} {'in arc':>6} {'off-beam p50':>12} {'bow toward her p50':>18} {'helm hard':>9} {'dist p50':>8}")
for m,d in sorted(P.items(),key=lambda x:-x[1]['n']):
    n=d['n']
    if n<60: continue
    print(f"{m:10} {n/T*100:4.0f}% {d['vol']/(n/60):7.2f} {d['arc']/n*100:5.0f}% {med(d['off']):11.0f}° {med(d['toward']):+17.0f}° {d['hard']/n*100:8.0f}% {med(d['dist']):8.0f}")
