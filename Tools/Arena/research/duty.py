import sys,glob,gzip,json,os
from collections import defaultdict,Counter
src=sys.argv[1]; frm=sys.argv[2] if len(sys.argv)>2 else ''; to=sys.argv[3] if len(sys.argv)>3 else 'z'
D=defaultdict(Counter); SP=defaultdict(list); CH=defaultdict(list)
files=glob.glob(src+'/*.jsonl.gz') or glob.glob(src+'/w*/battles/*.jsonl.gz')
for f in sorted(files)[:int(os.environ.get('NF','100000'))]:
    k=os.path.basename(f)[7:22]
    if frm and not (frm<=k<=to): continue
    first=None;hp=False;rows=[];fires=[]
    try:
        for l in gzip.open(f,'rt',encoding='utf-8'):
            if '"e":"state"' in l:
                j=json.loads(l); rows.append(j); hp|=bool(j.get('player'))
                if first is None: first=j['ship']
            elif ': fires ' in l and 'chance ' in l:
                j=json.loads(l); t=j['text']
                try: fires.append((t.split(': fires')[0].split('] ')[1], float(t.split('chance ')[1].split('%')[0]), float(t.split(', ')[1].split(' m')[0])))
                except Exception: pass
    except Exception: continue
    names={}
    for j in rows:
        if j.get('dist',999)>=450: continue
        w=('player' if j.get('player') else 'bot') if hp else ('A' if j['ship']==first else 'B')
        names[j['ship']]=w
        D[w][j.get('duty','?')]+=1; SP[w].append(j['speed'])
    for n,c,d in fires:
        if n in names: CH[names[n]].append(c)
for w in sorted(D):
    n=sum(D[w].values()); v=sorted(CH[w])
    print(f"  {w:6} {n/60:5.0f} min | duty "+', '.join(f"{k} {c/n*100:.0f}%" for k,c in D[w].most_common(5))+(f" | chance at fire p25/p50/p75 {v[len(v)//4]:.0f}/{v[len(v)//2]:.0f}/{v[3*len(v)//4]:.0f}% (n {len(v)})" if v else ''))
