import sys,glob,gzip,json,os,re
from multiprocessing import Pool
from collections import Counter
R=re.compile(r'^\[AI\] (\S+): decision — heading (\d+)° \(now (\d+)°.*?\): (.*)$')
def kind(w):
    mods=[]
    if '; ground ahead' in w: return 'GROUND: bears away'
    if 'onto the firing heading' in w: return 'VOLLEY: onto the firing heading'
    base=w.split(':')[0].split(';')[0]
    base=re.sub(r'[\d.]+','N',base)[:38]
    if '; held within' in w: return base+' +held near firing heading'
    if '; keeps the turn he began' in w: return base+' +keeps turn begun'
    return base
def proc(f):
    sec=Counter(); offarc=Counter(); trans=Counter(); jumps=Counter(); n=Counter()
    cur={}; curh={}
    try:
        for l in gzip.open(f,'rt',encoding='utf-8'):
            if '"e":"log"' in l and 'decision — heading' in l:
                j=json.loads(l); m=R.match(j['text'])
                if not m: continue
                s=m.group(1); k=kind(m.group(4)); h=float(m.group(2))
                if s in cur:
                    d=abs((h-curh[s]+180)%360-180)
                    if cur[s]!=k: trans[(cur[s],k)]+=1
                    if d>60: jumps[(cur[s],k)]+=1
                cur[s]=k; curh[s]=h; n[k]+=1
            elif '"e":"state"' in l:
                j=json.loads(l)
                if j.get('aiMode') in ('Idle','Struck',None) or j['dist']>450: continue
                k=cur.get(j['ship'],'?'); sec[k]+=1
                b=j['bearing']; near='port' if b<0 else 'stbd'
                if j.get(near+'Reload',1)<=0 and abs(abs(b)-90)>7: offarc[k]+=1
    except Exception as e: pass
    return sec,offarc,trans,jumps,n
if __name__=='__main__':
    files=sorted(glob.glob(os.path.join(sys.argv[1],'w*','battles','*.jsonl.gz')))
    with Pool(24) as p: res=p.map(proc,files,chunksize=4)
    T=[Counter() for _ in range(5)]
    for r in res:
        for a,b in zip(T,r): a.update(b)
    sec,off,trans,jumps,n=T; tot=sum(sec.values()); ot=sum(off.values())
    print(f"within 450 m: {tot/60:.0f} ship-min; near side loaded & off arc {ot/tot*100:.0f}% of it")
    print(f"{'who steers (last heading decision)':66} {'time':>6} {'of loaded-off-arc':>17} {'orders/min':>10}")
    for k,v in sec.most_common(16):
        print(f"{k:66} {v/tot*100:5.1f}% {off[k]/ot*100:16.1f}% {n[k]/(v/60):10.1f}")
    print('\nheading order jumps over 60 deg (from -> to), per ship-minute total %.2f:'%(sum(jumps.values())/(tot/60)))
    for (a,b),v in jumps.most_common(14): print(f"  {v/(tot/60):5.2f}/min  {a}  ->  {b}")
