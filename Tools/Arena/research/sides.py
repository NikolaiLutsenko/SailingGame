"""A -FixSides run: how the side with the fix did against the side without (python sides.py <run>)."""
import sys,glob,json,math
w=l=d=0; va=[];vb=[]
for f in glob.glob(f'ArenaData/{sys.argv[1]}/w*/arena_index.jsonl'):
    for line in open(f,encoding='utf-8'):
        j=json.loads(line); a,b=j['a'],j['b']
        if bool(a.get('fixes'))==bool(b.get('fixes')): continue
        fx,no=(a,b) if a.get('fixes') else (b,a)
        if fx.get('won'): w+=1
        elif no.get('won'): l+=1
        else: d+=1
        dur=max(j.get('dur',1),1)/60
        def vol(s):
            v=s.get('volleys',0); return (sum(v) if isinstance(v,list) else v)/dur
        va.append(vol(fx)); vb.append(vol(no))
n=w+l
p=w/max(n,1); se=math.sqrt(p*(1-p)/max(n,1))
print(f"{sys.argv[1]}: with the fix won {w}, lost {l}, no winner {d} -> {p*100:.1f}% of decided (+-{1.96*se*100:.1f} pp); volleys/min with {sum(va)/max(len(va),1):.2f}, without {sum(vb)/max(len(vb),1):.2f}")
