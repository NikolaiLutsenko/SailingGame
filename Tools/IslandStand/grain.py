# The grain of the far woods (Shaders/WoodsFromAbove.hlsl, WoodsGrain) without the game: a page with sliders over the stand's pictures.
#   python grain.py <folder with NN_full.png and NN_model.png> <radius, m> <out.html> [km ...]
# Left the real wood, right the model's: its own grain is smoothed away and this one is laid over it, by the shader's formulas (the
# stand's camera looks level at the island, so along and height are the screen's own). The page gives the line for "stand.ps1 again".
import base64,io,json,math,os,sys
import numpy as np
from PIL import Image,ImageFilter
src,radius,out=sys.argv[1],float(sys.argv[2]),sys.argv[3]; kms=[int(k) for k in sys.argv[4:]]
def b64(im):
    f=io.BytesIO(); im.save(f,'PNG'); return base64.b64encode(f.getvalue()).decode()
views=[]
for km in kms:
    px=540/math.tan(math.radians(20))/(km*1000+radius); y0=540+45*px
    box=tuple(int(v) for v in (960-900*px,y0-520*px,960+700*px,y0+12*px))
    full,model=(Image.open(f'{src}/{km:02}_{k}.png').convert('RGB').crop(box) for k in ('full','model'))
    m=np.asarray(model).astype(float); green=(m[...,1]>m[...,2]+2)&(m[...,1]>m[...,0]+4)
    g=np.asarray(Image.fromarray((green*255).astype('uint8')).filter(ImageFilter.MedianFilter(5)))>127
    # smooth inside the wood only
    w=g.astype(float); blur=lambda a:sum(np.roll(np.roll(a,i,0),j,1) for i in range(-3,4) for j in range(-3,4))/49
    n=np.maximum(blur(w),1e-3); base=m.copy()
    for c in range(3): base[...,c]=np.where(g,blur(m[...,c]*w)/n,m[...,c])
    f=np.asarray(full).astype(float); fg=(f[...,1]>f[...,2]+2)&(f[...,1]>f[...,0]+4)
    # the grey gaps between its crowns are the wood's too: where the model has wood and a third of the real one around is green
    around=sum(np.roll(np.roll(fg.astype(float),i,0),j,1) for i in range(-2,3) for j in range(-2,3))/25; fg=g&(around>.3)
    rgba=lambda a,k:Image.fromarray(np.dstack([a.clip(0,255),np.where(k,255,254)]).round().astype('uint8'),'RGBA')
    views.append(dict(km=km,m=1/px,full=b64(rgba(f,fg)),base=b64(rgba(base,g))))
page=open(os.path.dirname(os.path.abspath(__file__))+'/grain.html',encoding='utf-8').read()
open(out,'w',encoding='utf-8').write(page.replace('/*DATA*/',f'const VIEWS={json.dumps(views)};'))
print(out,os.path.getsize(out)//1024,'KB')
