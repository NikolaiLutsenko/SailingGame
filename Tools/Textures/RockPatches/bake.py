# RockPatches.png: the scans' patches laid over 8 x 8 cells of 46 x 17 m, wrapped. One read in RockSkin.shader and in RockSkin.Scan.
import time,numpy as np
from PIL import Image
import os
here=os.path.dirname(os.path.abspath(__file__)); to=here+'/../../../SailingGame/Assets/_Project/Shaders/Resources/RockScan/'
src,out,relief=here+'/RockScan.png',to+'RockPatches.png',to+'RockPatchesRelief.bytes'
CX,CY,W,H=8,8,46.,17.; NX,NY=4096,2048; SS=2
im=np.asarray(Image.open(src).convert('RGBA'),dtype=np.float32)/255.; im=im[::-1]          # v up
lin=lambda c: np.where(c<=.04045,c/12.92,((c+.055)/1.055)**2.4); srgb=lambda c: np.where(c<=.0031308,c*12.92,1.055*np.maximum(c,1e-9)**(1/2.4)-.055)
im=np.concatenate([lin(im[...,:3]),im[...,3:]],2).astype(np.float32); sh,sw=im.shape[:2]
M=0xFFFFFFFF
def mix(h):
    h&=M; h^=h>>15; h=h*0x2C1B3C6D&M; h^=h>>12; h=h*0x297A2D39&M; return h^(h>>15)
def bil(u,v):
    x=np.clip(u*sw-.5,0,sw-1.001); y=np.clip(v*sh-.5,0,sh-1.001); i=x.astype(np.int32); j=y.astype(np.int32); fx=(x-i)[...,None].astype(np.float32); fy=(y-j)[...,None].astype(np.float32)
    return (im[j,i]*(1-fx)+im[j,i+1]*fx)*(1-fy)+(im[j+1,i]*(1-fx)+im[j+1,i+1]*fx)*fy
def read(px,py,h):
    size=.75+.55*(h>>24)/255.; h=mix(h+0x9E3779B9); other=(h&255)>158; side=-1. if (h>>8)&1 else 1.; wide,tall=(368.,41.2) if other else (163.6,40.4)
    u=np.clip((40.+(wide-80.)*((h>>16)&255)/255.+px*side)/wide,0,1); v=.5+np.clip(py/tall*.82,-.48,.48); v=.625+v*.2236328 if other else .00390625+v*.4912109
    c=bil(u,v); c[...,3]=(c[...,3]-.5)*4.4*size; return c
def block(ci,cj,nx,ny):   # one cell, supersampled
    x=(ci+(np.arange(nx*SS)+.5)/(nx*SS))*W; y=(cj+(np.arange(ny*SS)+.5)/(ny*SS))*H; x,y=np.meshgrid(x,y)
    P=[]
    for b in range(-1,2):
        for a in range(-1,2):
            h=mix(((ci+a)%CX*0x9E3779B1&M)^((cj+b)%CY*0x85EBCA77&M)); tx=x-(ci+a+.15+.7*(h&255)/255.)*W; ty=y-(cj+b+.15+.7*((h>>8)&255)/255.)*H
            r=np.radians(12.*(((h>>16)&255)/255.-.5)); by=1/(.75+.55*(h>>24)/255.); qx=(tx*np.cos(r)+ty*np.sin(r))*by; qy=(ty*np.cos(r)-tx*np.sin(r))*by
            P.append((1-np.maximum(abs(qx)/40,abs(qy)/17),qx,qy,h))
    F=np.stack([p[0] for p in P]); o=np.argsort(-F,0,kind='stable')[:3]; f1,f2,f3=[np.take_along_axis(F,o[k:k+1],0)[0] for k in range(3)]
    res=np.zeros(x.shape+(4,),np.float32); r1=res.copy(); r2=res.copy()
    for q,p in enumerate(P):
        for k,t in ((0,r1),(1,r2)):
            m=o[k]==q
            if m.any(): t[m]=read(p[1][m],p[2][m],p[3])
    k1=((f1-f3)*np.exp(.5*r1[...,3]))**4+1e-12; k2=((f2-f3)*np.exp(.5*r2[...,3]))**4; k=(k2/(k1+k2))[...,None].astype(np.float32)
    r=r1*(1-k)+r2*k
    return r.reshape(ny,SS,nx,SS,4).mean((1,3))
nx,ny=NX//CX,NY//CY; full=np.zeros((NY,NX,4),np.float32); t=time.time()
for cj in range(CY):
    for ci in range(CX): full[cj*ny:(cj+1)*ny,ci*nx:(ci+1)*nx]=block(ci,cj,nx,ny)
print('%.0f s'%(time.time()-t),'relief',full[...,3].min(),full[...,3].max(),'mean colour',full[...,:3].mean((0,1)))
a=full[...,3]/6.+.5   # ±3 m
png=np.concatenate([srgb(full[...,:3]),a[...,None]],2); Image.fromarray((np.clip(png,0,1)*255+.5).astype(np.uint8)[::-1]).save(out)
small=full[...,3].reshape(256,8,512,8).mean((1,3)); (np.clip(small/6.+.5,0,1)*255+.5).astype(np.uint8).tofile(relief)
