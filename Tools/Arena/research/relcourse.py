import sys,glob,gzip,json,os
from multiprocessing import Pool
from collections import Counter
def proc(f):
    sec=Counter(); vol=Counter(); br=Counter(); tr=Counter(); inarc=Counter(); sp=Counter()
    last={}
    try:
        for l in gzip.open(f,'rt',encoding='utf-8'):
            if '"e":"state"' in l:
                j=json.loads(l)
                if j.get('aiMode') in ('Idle','Struck',None): continue
                d=j['dist']
                if d>300: last[j['ship']]=None; continue
                rc=abs((j['heading']-j['foeHeading']+180)%360-180)
                k='parallel' if rc<45 else 'anti' if rc>135 else 'crossing'
                last[j['ship']]=k
                sec[k]+=1; br[k]+=abs(j.get('bearingRate',0)); tr[k]+=j.get('turnRate',0)
                sp[k]+=abs(j['speed']-j['foeSpeed'])
                if abs(abs(j['bearing'])-90)<=7: inarc[k]+=1
            elif '"e":"fire"' in l:
                j=json.loads(l)
                k=last.get(j.get('ship'))
                if k: vol[k]+=1
    except Exception as e: pass
    return sec,vol,br,tr,inarc,sp
if __name__=='__main__':
    files=sorted(glob.glob(os.path.join(sys.argv[1],'w*','battles','*.jsonl.gz')))
    with Pool(24) as p: res=p.map(proc,files,chunksize=4)
    T=[Counter() for _ in range(6)]
    for r in res:
        for a,b in zip(T,r): a.update(b)
    sec,vol,br,tr,inarc,sp=T; tot=sum(sec.values())
    print(sys.argv[1],'engaged (<300 m) ship-min',round(tot/60))
    print(f"{'course':9} {'time':>6} {'vol/min':>7} {'inArc':>6} {'|LOS rate|':>10} {'turnRate':>8} {'|dSpeed|':>8}")
    for k in ('parallel','crossing','anti'):
        s=sec[k] or 1
        print(f"{k:9} {sec[k]/tot*100:5.1f}% {vol[k]/(s/60):7.2f} {inarc[k]/s*100:5.1f}% {br[k]/s:10.2f} {tr[k]/s:8.2f} {sp[k]/s:8.2f}")
