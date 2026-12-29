# RockFar.png, for the far islands (FarIsland.shader: RockHere), out of RockPatches.png: R, G how the relief leans along u and v
# (± 1 m a metre), B how light it is with its hollows / 2; linear. One read instead of three.
import numpy as np,os
from PIL import Image
at=os.path.dirname(os.path.abspath(__file__))+'/../../../SailingGame/Assets/_Project/Shaders/Resources/RockScan/'
WIDE,TALL,NX,NY,SMOOTH=368.,136.,1024,512,2.5   # m, m, texels, m
im=np.asarray(Image.open(at+'RockPatches.png'),dtype=np.float32)[::-1]/255.
im=np.concatenate([np.where(im[...,:3]<=.04045,im[...,:3]/12.92,((im[...,:3]+.055)/1.055)**2.4),im[...,3:]*6-3],2)
light=im[...,:3]@np.array([.2126,.7152,.0722],np.float32)*4*np.clip(1+.3*im[...,3],.5,1.35)
fit=lambda a:a.reshape(NY,a.shape[0]//NY,NX,a.shape[1]//NX).mean((1,3))
h=np.fft.rfft2(fit(im[...,3])); fu=np.fft.rfftfreq(NX,WIDE/NX)[None]; fv=np.fft.fftfreq(NY,TALL/NY)[:,None]
h=h*np.exp(-2*np.pi**2*SMOOTH**2*(fu**2+fv**2))
su=np.fft.irfft2(h*2j*np.pi*fu,(NY,NX)); sv=np.fft.irfft2(h*2j*np.pi*fv,(NY,NX))
b=fit(light); m=im[...,:3].mean((0,1)); print('slopes',su.std(),sv.std(),abs(su).max(),abs(sv).max(),'light mean',b.mean(),'max',b.max(),'hue',m/(m@np.array([.2126,.7152,.0722])))
Image.fromarray((np.clip(np.stack([su*.5+.5,sv*.5+.5,b/2],2),0,1)*255+.5).astype(np.uint8)[::-1]).save(at+'RockFar.png')
