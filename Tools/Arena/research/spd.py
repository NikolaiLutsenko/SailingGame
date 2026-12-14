import sys,glob,gzip,json,os
from collections import defaultdict
def q(v,p): v=sorted(v); return v[min(len(v)-1,int(len(v)*p))] if v else 0
src=sys.argv[1]; frm=sys.argv[2] if len(sys.argv)>2 else ''; to=sys.argv[3] if len(sys.argv)>3 else 'z'
P=defaultdict(lambda: defaultdict(list))
files=glob.glob(src+'/*.jsonl.gz') or glob.glob(src+'/w*/battles/*.jsonl.gz')
for f in sorted(files)[:int(os.environ.get('NF','100000'))]:
    k=os.path.basename(f)[7:22]
    if frm and not (frm<=k<=to): continue
    rows=[];hp=False;first=None
    try:
        for l in gzip.open(f,'rt',encoding='utf-8'):
            if '"e":"state"' in l:
                j=json.loads(l); rows.append(j); hp|=bool(j.get('player'))
                if first is None: first=j['ship']
    except Exception: continue
    for j in rows:
        if j.get('dist',999)>=450: continue
        if hp: w='player' if j.get('player') else 'bot'
        else: w='A' if j['ship']==first else 'B'
        if w!='player' and j.get('aiMode') in (None,'Idle','Struck'): continue
        d=P[w]; d['spd'].append(j['speed']); d['tr'].append(j['turnRate']); d['rig'].append(j.get('rig',1)); d['sail'].append(j['sail']); d['twa'].append(j['twa']); d['wind'].append(j.get('wind',0)); d['slow'].append(j['speed']<3)
for w,d in sorted(P.items()):
    n=len(d['spd'])
    print(f"  {w:6} {n/60:5.0f} min | speed p25/p50/p75 {q(d['spd'],.25):4.1f}/{q(d['spd'],.5):4.1f}/{q(d['spd'],.75):4.1f} | under 3 m/s {sum(d['slow'])/n*100:3.0f}% | turn rate p25/p50 {q(d['tr'],.25):.1f}/{q(d['tr'],.5):.1f} | rig p50 {q(d['rig'],.5):.2f} | sail p50 {q(d['sail'],.5):.2f} | twa p25/p50 {q(d['twa'],.25):.0f}/{q(d['twa'],.5):.0f} | wind p50 {q(d['wind'],.5):.1f}")
