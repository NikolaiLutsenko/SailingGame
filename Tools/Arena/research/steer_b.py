import sys,glob,gzip,json,os,re
from collections import defaultdict
def med(v): v=sorted(v); return v[len(v)//2] if v else 0
src=sys.argv[1]; frm=sys.argv[2] if len(sys.argv)>2 else ''; to=sys.argv[3] if len(sys.argv)>3 else 'z'
R=re.compile(r'\[AI\] (\S+): decision — heading (\d+)° \(now (\d+)°.*?\): (.*)$')
P=defaultdict(lambda: dict(n=0,arc=0,off=[],hard=0,want=[],orders=0))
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
            elif 'decision — heading' in l: rows.append(json.loads(l))
    except Exception: continue
    cur={};want={}
    for j in rows:
        if j['e']=='log':
            m=R.search(j['text'])
            if m:
                w=m.group(4)
                kind='VOLLEY turn' if 'onto the firing heading' in w and 'held within' not in w else ('tactic held near firing heading' if 'held within' in w else w.split(':')[0][:26])
                cur[m.group(1)]=kind; want[m.group(1)]=float(m.group(2)); P[kind]['orders']+=1 if True else 0
            continue
        if j.get('player') or (not hp and j['ship']!=first): continue
        if j.get('aiMode')!='Broadside' or j.get('dist',999)>=450: continue
        kind=cur.get(j['ship'],'?'); d=P[kind]; b=j.get('bearing',0); off=abs(abs(b)-90)
        d['n']+=1; d['arc']+=off<=7; d['off'].append(off); d['hard']+=abs(j.get('helm',0))>=0.9
        if j['ship'] in want: d['want'].append(abs((want[j['ship']]-j['heading']+180)%360-180))
T=sum(d['n'] for d in P.values()) or 1
print(f"in Broadside mode, {T/60:.0f} min | {'who steers':32} {'time':>5} {'in arc':>6} {'off-beam':>8} {'helm hard':>9} {'bow off wanted p50':>18}")
for k,d in sorted(P.items(),key=lambda x:-x[1]['n'])[:7]:
    n=d['n']
    if n<30: continue
    print(f"{'':28}{k:32} {n/T*100:4.0f}% {d['arc']/n*100:5.0f}% {med(d['off']):7.0f}° {d['hard']/n*100:8.0f}% {med(d['want']):17.0f}°")
