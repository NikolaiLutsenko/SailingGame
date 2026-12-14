"""The waits where the guns do not come on, one line each (python waits5.py <run> [lo hi]): shot in the guns, range,
where she was, the gunner's main reason, who steered."""
import sys,glob,gzip,json,os,re
from collections import defaultdict,Counter
src='ArenaData/'+sys.argv[1]; lo=float(sys.argv[2]) if len(sys.argv)>2 else 300; hi=float(sys.argv[3]) if len(sys.argv)>3 else 450
def q(v,p): v=sorted(v); return v[min(len(v)-1,int(len(v)*p))] if v else 0
def da(a,b): return (b-a+180)%360-180
num=lambda s: re.sub(r'[-+]?\d+(\.\d+)?','N',s)
D=re.compile(r'decision — heading (\d+)° \(now (\d+)°.*?\): (.*)$')
out=[]; G=Counter(); GA=Counter(); tot=0
for f in sorted(glob.glob(src+'/w*/battles/*.jsonl.gz')):
    ships=defaultdict(list); logs=defaultdict(list)
    for l in gzip.open(f,'rt',encoding='utf-8'):
        if '"e":"state"' in l:
            j=json.loads(l)
            if 'bearing' in j: ships[j['ship']].append(j)
        elif '"e":"log"' in l and '[AI] ' in l and ('holds fire' in l or 'decision — heading' in l):
            j=json.loads(l); x=j['text']; nm=x[5:x.find(':',5)]; logs[nm].append((j['t'],x))
    for name,rows in ships.items():
        for side,key,ak in (('P','portReload','portAmmo'),('S','stbdReload','stbdAmmo')):
            start=None
            for i in range(1,len(rows)):
                a,b=rows[i-1],rows[i]
                if a[key]>0 and b[key]<=0 and lo<=b['dist']<hi and (b['bearing']>0)==(side=='S') and b.get('aiMode') not in (None,'Idle','Struck','Retreat'): start=i
                elif start is not None and (b[key]>a[key]+8 or i==len(rows)-1 or b.get('aiMode') in ('Retreat','Struck')):
                    w=b['t']-rows[start]['t']
                    if w>10:
                        seg=rows[start:i]; n=len(seg)
                        other=sum(1 for r in seg if (r['bearing']>0)!=(side=='S'))/n
                        crip=sum(1 for r in seg if r.get('rig',1)<0.5 or r['speed']<2)/n
                        far=sum(1 for r in seg if r['dist']>520)/n
                        rep=sum(1 for r in seg if r.get('duty','Normal')!='Normal')/n
                        if crip<=0.5 and other<=0.4 and far<=0.4 and rep<=0.5:
                            t0=rows[start]['t']; full='Port' if side=='P' else 'Starboard'
                            cg=Counter(); cs=Counter()
                            for t,x in logs[name]:
                                if t<t0-3 or t>b['t']: continue
                                if full+' loaded, holds fire' in x: cg[num(x.split('holds fire — ')[1]).split(':')[0][:26]]+=1
                                else:
                                    m=D.search(x)
                                    if m:
                                        ww=m.group(3); cs['volley turn' if 'onto the firing heading' in ww and 'held within' not in ww else ww.split(':')[0].split(';')[0][:12]]+=1
                            ah=[]
                            for r in seg:
                                e=da(90 if side=='S' else -90,r['bearing']); ah.append(-e if side=='S' else e)
                            g=cg.most_common(1)[0][0] if cg else '(nothing said)'
                            am=str(seg[0].get(ak,'?'))
                            out.append((w,am,seg[0]['dist'],seg[-1]['dist'],q(ah,.5),g,cs.most_common(1)[0][0] if cs else '-',seg[0].get('aiMode'),os.path.basename(f)[16:27],name,t0))
                            G[g]+=w; GA[(am,g)]+=w; tot+=w
                    start=None
print(f"{len(out)} waits, {tot/60:.0f} ship-min")
print('by main reason: '+' | '.join(f"{k} {v/tot*100:.0f}%" for k,v in G.most_common()))
print('by shot + reason: '+' | '.join(f"{a} / {k} {v/tot*100:.0f}%" for (a,k),v in GA.most_common(10)))
for o in sorted(out,reverse=True)[:int(os.environ.get('TOP','40'))]:
    print(f"{o[0]:4.0f} s {o[1]:6} {o[2]:3.0f}->{o[3]:3.0f} m  she {o[4]:+4.0f}° of beam  {o[5]:26} steer {o[6]:12} {o[7]:9} {o[8]} {o[9]} t{o[10]:.0f}")
