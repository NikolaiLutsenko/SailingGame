"""Per ship, within 450 m: where the time of the side toward her goes."""
import sys,glob,gzip,json,os
from collections import defaultdict,Counter
src=sys.argv[1]; frm=sys.argv[2] if len(sys.argv)>2 else ''; to=sys.argv[3] if len(sys.argv)>3 else 'z'; ARC=float(os.environ.get('ARC','12'))
T=defaultdict(Counter); V=Counter()
for f in sorted(glob.glob(src+'/*.jsonl.gz') or glob.glob(src+'/w*/battles/*.jsonl.gz'))[:int(os.environ.get('NF','100000'))]:
    k=os.path.basename(f)[7:22]
    if frm and not (frm<=k<=to): continue
    first=None;hp=False;rows=[]
    try:
        for l in gzip.open(f,'rt',encoding='utf-8'):
            if '"e":"state"' in l:
                j=json.loads(l); rows.append(j); hp|=bool(j.get('player'))
                if first is None: first=j['ship']
    except Exception: continue
    prev={}
    for j in rows:
        w=('player' if j.get('player') else 'bot') if hp else ('A' if j['ship']==first else 'B')
        if 'bearing' not in j: continue
        st=j['bearing']>0; rl=j['stbdReload'] if st else j['portReload']
        p=prev.get(j['ship']); prev[j['ship']]=(j['portReload'],j['stbdReload'])
        if j.get('dist',999)>=450: continue
        if p:
            if j['portReload']>p[0]+8 and p[0]<1: V[w]+=1
            if j['stbdReload']>p[1]+8 and p[1]<1: V[w]+=1
        off=abs(abs(j['bearing'])-90); duty=j.get('duty','Normal')
        c='reloading, crew at the guns' if rl>0 and duty=='Normal' else 'reloading, crew on repairs/fire' if rl>0 else 'loaded, out of arc' if off>ARC else 'loaded, in arc'
        T[w][c]+=1
for w in sorted(T):
    n=sum(T[w].values())
    print(f"  {w:6} {n/60:5.0f} min, {V[w]/(n/60):.2f} volleys/min | "+' | '.join(f"{k} {T[w][k]/n*100:.0f}%" for k in ('reloading, crew at the guns','reloading, crew on repairs/fire','loaded, out of arc','loaded, in arc')))
