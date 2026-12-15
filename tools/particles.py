"""Optional regeneration of effect and cursor textures."""
from pathlib import Path
import random as r
import math
import numpy as np
from PIL import Image, ImageDraw, ImageFilter

r.seed(248)
assets = Path("Assets")
for k in range(6):
    tile = Image.new('RGBA',(768,768))
    for _ in range([38,115,8,51,28,158][k]):
        x,y = r.randrange(768),r.randrange(768)
        sprite = Image.new('RGBA',(96,96))
        pen = ImageDraw.Draw(sprite)
        if k in (0,3):
            rgb = (255,203,115) if k==0 else (195,255,129)
            for rad in range(28,0,-1):
                pen.ellipse((48-rad,48-rad,48+rad,48+rad),fill=(*rgb,int(231*math.exp(-rad/7))))
            pen.ellipse((45,45,51,51),fill=(*rgb,249))
        if k==1:
            rad = r.uniform(1,4)
            pen.ellipse((48-rad,48-rad,48+rad,48+rad),fill=(235,250,255,232))
            sprite = sprite.filter(ImageFilter.GaussianBlur(r.uniform(.2,2.1)))
        if k==2:
            for n in range(86):
                pen.line((90-n,5+n,90-n,6+n),fill=(245,224,255,2*n),width=2)
            pen.ellipse((2,88,7,93),fill='white')
        if k==4:
            pen.ellipse((36,43,60,53),fill='#ffbad3')
            pen.ellipse((40,43,60,49),fill='#ffe6ed')
            sprite = sprite.rotate(r.randrange(180),Image.Resampling.BICUBIC)
        if k==5:
            pen.line((56,10,48,r.randint(44,83)),fill=(185,223,254,143),width=2)
        factor = r.uniform(.4,1)
        sprite.putalpha(sprite.getchannel('A').point(lambda v: v*factor))
        for dx in (-768,0,768):
            for dy in (-768,0,768):
                tile.alpha_composite(sprite,(x+dx-48,y+dy-48))
    tile.save(assets/f'fx{k}.png')

def glow(size,c,falloff=4.5):
    y,x=np.ogrid[-1:1:complex(size),-1:1:complex(size)]
    alpha=np.clip((1-np.sqrt(x*x+y*y)),0,1)**falloff
    img=Image.new('RGBA',(size,size),c)
    img.putalpha(Image.fromarray((alpha*255).astype('uint8')))
    return img

for i,c in enumerate(['#ffce76','#7effee','#c692ff','#fff8cc']):
    im=glow(96,c)
    d=ImageDraw.Draw(im)
    if i==0:
        d.polygon([(48,15),(51,44),(71,48),(51,52),(48,81),(45,52),(25,48),(45,44)],fill='#fff3bf')
    elif i==1:
        d.ellipse((37,37,59,59),fill='#c5fffb')
    elif i==2:
        d.ellipse((15,15,81,81),outline='#efc6ff',width=4)
    else:
        d.polygon([(48,26),(68,48),(48,70),(28,48)],fill='#ffbcca')
    im.save(assets/f'trail{i}.png')

for k,count in enumerate([31,24,79,29,58,43],6):
    tile=Image.new('RGBA',(768,768))
    for _ in range(count):
        sprite=Image.new('RGBA',(96,96))
        d=ImageDraw.Draw(sprite)
        if k==6:
            radius=r.randint(10,31)
            d.ellipse((48-radius,48-radius,48+radius,48+radius),fill=(95,213,255,44),outline=(165,254,255,194),width=2)
            d.arc((52-radius,52-radius,44+radius,44+radius),202,258,fill='white',width=3)
        if k==7:
            points=[]
            for n in range(18):
                t=(n-4.5)*math.pi/9
                radius=[29,13,24,12,23,11,15,7,6,5,4,7,15,11,23,12,24,13][n]
                points.append((48+math.cos(t)*radius,48+math.sin(t)*radius))
            d.polygon(points,fill=r.choice(['#ee4b24','#ff9542','#fe6a36']))
            d.line((48,32,48,67),fill='#a94224',width=2)
            sprite=sprite.rotate(r.randrange(360),Image.Resampling.BICUBIC)
        if k==8:
            sprite=glow(96,'#ff622d',6)
            ImageDraw.Draw(sprite).ellipse((46,41,50,55),fill='#ffdd86')
            sprite=sprite.rotate(r.randint(-44,0))
        if k==9:
            d.polygon([(48,16),(62,47),(48,80),(35,47)],fill=(113,225,255,140),outline='#bdffff',width=2)
            d.polygon([(48,16),(48,80),(35,47)],fill=(230,154,255,165))
            sprite=sprite.rotate(r.randrange(180))
        if k==10:
            sprite=Image.open(assets/'trail0.png').convert('RGBA')
        if k==11:
            for j in range(19):
                t=j*.174
                d.line((48,46,48+18*math.cos(t),46-18*math.sin(t)),fill='#fffde9',width=1)
            d.line((48,46,48,72),fill='#fffdda',width=2)
            sprite=sprite.rotate(r.randint(-75,75))
        scale=r.uniform(.3,.86)
        sprite=sprite.resize((int(96*scale),)*2,Image.Resampling.LANCZOS)
        x,y=r.randrange(768),r.randrange(768)
        for dx in (-768,0):
            for dy in (-768,0):
                tile.alpha_composite(sprite,(x+dx,y+dy))
    tile.save(assets/f'fx{k}.png')

