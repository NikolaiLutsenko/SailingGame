import sys,glob,gzip,json,os
from multiprocessing import Pool
from collections import Counter
def band(v): return '0-1.5' if v<1.5 else '1.5-3' if v<3 else '3-5' if v<5 else '5-8' if v<8 else '8+'
def proc(f):
    sec=Counter(); vol=Counter(); irons=Counter(); tr=Counter(); slowwhy=Counter()
    last={}
    try:
        for l in gzip.open(f,'rt',encoding='utf-8'):
            if '"e":"state"' in l:
                j=json.loads(l)
                if j.get('aiMode') in ('Idle','Struck',None): continue
                if j['dist']>450: last[j['ship']]=None; continue
                k=band(j['speed']); last[j['ship']]=k
                sec[k]+=1; tr[k]+=j.get('turnRate',0)
                if k in('0-1.5','1.5-3'):
                    twa=abs(j.get('twa',180)); rig=j.get('rig',1); sail=j.get('sail',1)
                    w='in irons (twa<45)' if twa<45 else 'rig<0.5' if rig<0.5 else 'sail<0.5' if sail<0.5 else 'duty:'+str(j.get('duty')) if j.get('duty')!='Normal' else 'other'
                    slowwhy[w]+=1
            elif '"e":"fire"' in l:
                j=json.loads(l); k=last.get(j.get('ship'))
                if k: vol[k]+=1
    except Exception: pass
    return sec,vol,tr,slowwhy
if __name__=='__main__':
    files=sorted(glob.glob(os.path.join(sys.argv[1],'w*','battles','*.jsonl.gz')))
    with Pool(24) as p: res=p.map(proc,files,chunksize=4)
    T=[Counter() for _ in range(4)]
    for r in res:
        for a,b in zip(T,r): a.update(b)
    sec,vol,tr,why=T; tot=sum(sec.values())
    print('within 450 m, ship-min',round(tot/60))
    for k in ('0-1.5','1.5-3','3-5','5-8','8+'):
        s=sec[k] or 1
        print(f"speed {k:6} m/s: time {sec[k]/tot*100:5.1f}%  vol/min {vol[k]/(s/60):5.2f}  turnRate {tr[k]/s:4.1f} deg/s")
    sw=sum(why.values())
    print('slow (<3 m/s) why:',{k:f"{v/sw*100:.0f}%" for k,v in why.most_common()})
