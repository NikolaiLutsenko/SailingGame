import sys,glob,gzip,json,os,re
src=sys.argv[1]; frm=sys.argv[2] if len(sys.argv)>2 else ''; to=sys.argv[3] if len(sys.argv)>3 else 'z'
def q(v,p): v=sorted(v); return v[min(len(v)-1,int(len(v)*p))] if v else 0
fl=[];ho=[];secs=[];n=0;mins=0;ow=0;sinkfl=[]
R=re.compile(r'decision — repairs: (?:(\d+) holes under water, )?flooding (\d+)%(.*)')
for f in sorted(glob.glob(src+'/*.jsonl.gz') or glob.glob(src+'/w*/battles/*.jsonl.gz'))[:int(os.environ.get('NF','100000'))]:
    k=os.path.basename(f)[7:22]
    if frm and not (frm<=k<=to): continue
    try:
        for l in gzip.open(f,'rt',encoding='utf-8'):
            if 'decision — repairs:' in l:
                m=R.search(json.loads(l)['text'])
                if m: n+=1; fl.append(int(m.group(2))); ho.append(int(m.group(1) or 0)); ow+="can't keep up" in m.group(3)
            elif 'ALL HANDS TO REPAIRS —' in l and '[Crew]' in l:
                try: secs.append(float(json.loads(l)['text'].split('— ')[1].split(' s')[0]))
                except Exception: pass
            elif '"e":"state"' in l and '"aiMode"' in l: mins+=1/60
    except Exception: continue
print(f"{src} {frm}: bot-minutes {mins:.0f}, all-hands repairs {n} ({n/max(mins,1):.2f}/min), 'carpenters can't keep up' {ow/max(n,1)*100:.0f}% | flooding at the order p25/p50/p75 {q(fl,.25)}/{q(fl,.5)}/{q(fl,.75)}% | holes p50 {q(ho,.5)} | job p50 {q(secs,.5):.0f} s, total {sum(secs)/60:.0f} min")
