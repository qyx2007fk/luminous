"""Bake scene-specific animation planes. Run from the source root.
Geometry is authored on a 768 x 432 guide at twice that pixel density.
Only cropped textures and their timelines are needed during playback.
"""
import csv
import math
from pathlib import Path
import random as rand

import numpy as np
from PIL import Image, ImageDraw, ImageFilter, ImageOps

assets = Path("Assets")
size = (1536, 864)
Y, X = np.ogrid[0:432:.5, 0:768:.5]
timeline = []
rand.seed(8943)
rng = np.random.default_rng(67)


def start(index):
    global scene, frame, rgb
    scene = index
    image = Image.open(assets / f"{index}.jpg")
    image.resize((768, 432), Image.Resampling.LANCZOS).save(
        assets / f"t{index}.jpg", quality=94, subsampling=0)
    frame = image.resize(size, Image.Resampling.LANCZOS)
    rgb = np.asarray(frame, dtype=np.float32)


def blank():
    return Image.new("RGBA", size)


def mask(alpha):
    return Image.fromarray(np.clip(alpha * 255, 0, 255).astype("uint8"))


def tint(color, alpha):
    layer = Image.new("RGBA", size, color)
    layer.putalpha(mask(alpha))
    return layer


def region(vertices, feather=3):
    area = Image.new("L", size)
    ImageDraw.Draw(area).polygon([(x*2, y*2) for x, y in vertices], fill=255)
    return np.asarray(area.filter(ImageFilter.GaussianBlur(feather*2)), dtype=np.float32)/255


def plane(name, image, dx=0, dy=0, seconds=1, low=1, high=1, pulse=0,
          mode="sway", phase=0, vertical=None):
    # Leave a transparent border for bilinear filtering at the edge.
    left, top, right, bottom = image.getchannel("A").getbbox()
    left -= 2
    top -= 2
    right += 2
    bottom += 2
    tile = image.crop((left, top, right, bottom))
    name = f"m{scene}-{name}"
    tile.save(assets / (name + ".png"), optimize=True)
    timeline.append([f"{scene}.jpg", name, left, top, tile.width, tile.height,
                     round(dx*2, 4), round(dy*2, 4), seconds, low, high, round(pulse, 4),
                     mode, phase, vertical or round(seconds*.78, 4)])


def drift(name, vertices, dx, dy, seconds, margin=3, vertical=None):
    # Opaque center covers the subject's original position through the entire swing.
    matte = region(vertices, margin)
    subject = frame.convert("RGBA")
    subject.putalpha(mask(matte))
    plane(name, subject, dx, dy, seconds, vertical=vertical)


def halo(x, y, radius, height=None):
    return np.exp(-3*(((X-x)/radius)**2 + ((Y-y)/(height or radius))**2))


def lights(name, points, color, pulse, strength=.54):
    alpha = sum(halo(x, y, radius) for x, y, radius in points)
    plane(name, tint(color, alpha), low=.035, high=strength, pulse=pulse)


def haze(name, x, y, width, height, color, dx, dy, seconds, opacity):
    alpha = np.zeros((size[1], size[0]), dtype=np.float32)
    for _ in range(16):
        cx = x + rand.uniform(-.38, .38)*width
        cy = y + rand.uniform(-.24, .24)*height
        alpha += halo(cx, cy, rand.uniform(.14, .48)*width, rand.uniform(.12, .48)*height)
    plane(name, tint(color, np.minimum(1, alpha*.38)), dx, dy, seconds,
          .07, opacity, seconds*.47)


def water(vertices, strength=1):
    # Horizontal wavelets sample the painting's actual reflected light and color.
    area = region(vertices, 2)
    luminance = rgb.mean(axis=2)
    for n, (dx, dy, pulse) in enumerate([(3, .75, 1.26), (-4.8, 1.3, 1.9)]):
        ripples = rng.random((432, 170+n*55))
        streaks = mask(ripples).resize(size, Image.Resampling.BICUBIC)
        waves = np.asarray(streaks, dtype=np.float32)/255
        bright = np.clip((waves-.56)*2.8, 0, 1)
        reflection = np.clip((luminance-55)/155, .05, 1)
        alpha = area*bright*reflection
        surface = Image.fromarray(np.minimum(255, rgb*1.34+42).astype("uint8"))
        surface.putalpha(mask(alpha))
        plane("waves"+str(n), surface, dx, dy, 2.7+n, .06, .73*strength, pulse,
              phase=n*.49)


def stars(x0, x1, y0, y1, count, color, avoid=None):
    for n in range(2):
        sky = blank()
        pen = ImageDraw.Draw(sky)
        for _ in range(count):
            x = rand.randint(x0, x1)
            y = rand.randint(y0, y1)
            if avoid and avoid(x, y):
                continue
            x, y = x*2, y*2
            radius = rand.choice([1, 1, 1, 2, 2, 3])
            pen.ellipse((x-radius, y-radius, x+radius, y+radius), fill=color)
            if radius == 3:
                pen.line((x-8, y, x+8, y), fill=color)
                pen.line((x, y-10, x, y+10), fill=color)
        plane("spark"+str(n), sky, low=.02, high=.9, pulse=1.32+n*.94, phase=n*.5)


def beams(name, sx, sy, length, spread, tilt, color):
    # Fan of volumetric shafts, narrowing toward the sun.
    depth = np.clip((Y-sy)/length, 0, 1)
    line = X-sx-(Y-sy)*tilt
    alpha = np.zeros((size[1], size[0]))
    for _ in range(16):
        offset = rand.uniform(-spread, spread)
        band = (line-offset*(depth+.18))/(rand.uniform(1, 12)*(depth+.28))
        alpha += np.exp(-band**2)
    fade = np.sin(depth*math.pi)**1.6
    plane(name, tint(color, alpha*fade*.62), 8, 1, 6, .035, .34, 3.9)


def waterfall(name, x, y, width, height, slope=0):
    for n in range(2):
        layer = blank()
        pen = ImageDraw.Draw(layer)
        for _ in range(int(width*3)):
            v = rand.uniform(.12, .88)*height
            u = rand.gauss(0, width*.22) + x + v*slope
            length = rand.uniform(1, height*.11)
            pen.line((2*u, 2*(y+v), 2*(u+slope*length), 2*(y+v+length)),
                     fill=(231, 250, 255, rand.randint(75, 232)), width=rand.randint(1, 3))
        layer = layer.filter(ImageFilter.GaussianBlur(.9))
        travel = height*.15
        plane(name+str(n), layer, slope*travel, travel, 1.07+n*.37,
              0, .87, mode="pass", phase=n*.5)


def petals(name, count, palette, x0, x1, y0, y1, dx, dy, seconds, phase):
    layer = blank()
    for _ in range(count):
        petal = Image.new("RGBA", (24, 24))
        draw = ImageDraw.Draw(petal)
        draw.ellipse((5, 9, 19, 15), fill=rand.choice(palette))
        draw.arc((5, 9, 19, 15), 200, 350, fill="#fff3cf", width=1)
        petal = petal.rotate(rand.randint(0, 179), Image.Resampling.BICUBIC)
        span = rand.randint(8, 29)
        layer.alpha_composite(petal.resize((span, span)), (2*rand.randint(x0, x1), 2*rand.randint(y0, y1)))
    plane(name, layer, dx, dy, seconds, 0, .94, mode="pass", phase=phase)


def gulls(x, y, color, dx, dy, seconds):
    layer = blank()
    draw = ImageDraw.Draw(layer)
    for i in range(9):
        cx, cy = rand.gauss(x, 27)*2, rand.gauss(y, 10)*2
        span = rand.randint(4, 13)
        draw.line([(cx-span, cy-2), (cx-span*.47, cy-3), (cx, cy),
                   (cx+span*.45, cy-4), (cx+span, cy-6)], fill=color, width=2)
    plane("gulls", layer, dx, dy, seconds, 0, .92, mode="pass", phase=.31)


start(0)
water([(99, 251), (525, 248), (535, 271), (593, 263), (753, 250),
       (598, 394), (547, 432), (317, 432), (148, 340)])
drift("sail", [(513, 258), (543, 167), (561, 169), (596, 258), (576, 277), (536, 273)], 2.3, 1.35, 8.4, vertical=1.8)
lights("sun", [(468, 148, 92)], "#ffbc53", 5, .29)
haze("mist", 401, 223, 268, 39, "#ffb392", 40, -3, 11, .39)
gulls(376, 85, "#3b2142", 143, -28, 20)
stars(423, 509, 262, 408, 16, "#fffcc6")

start(1)
water([(16, 290), (409, 286), (727, 311), (592, 403), (530, 432), (188, 432), (80, 343)])
red, green, blue = rgb.transpose(2, 0, 1)
curtain = np.clip((green-red-69)/112, 0, 1)*np.clip((202-Y)/38, 0, 1)
for i, color in enumerate(["#00ffb4", "#72d8ff"]):
    waviness = .48 + .52*np.sin(X/38+i*3.1+Y/89)
    edge = np.clip(np.minimum(X, 768-X)/64, 0, 1)*np.clip(Y/35, 0, 1)
    plane("aurora"+str(i), tint(color, curtain*waviness*edge), [21, -28][i], 5+i*3, 7+i,
          .14, .88, 3.6+i, phase=i*.4)
lights("cabin", [(544, 265, 18), (592, 258, 19), (619, 259, 23), (657, 264, 18)], "#ffc266", 2.4)
haze("chimney", 625, 207, 21, 50, "#e8e4ed", 6, -14, 5, .39)
stars(18, 703, 9, 99, 62, "#c9fbff")

start(2)
stars(7, 753, 2, 168, 86, "#ffe4fa", lambda x,y: math.hypot(x-345, y-137) < 144)
drift("moon", [(500, 28), (548, 20), (554, 71), (499, 81)], -6, 2.4, 15, 4)
plane("ring", tint("#fff2df", halo(423, 165, 30, 24)), 159, -38, 6, 0, .92, mode="pass", phase=.34)
lights("horizon", [(221, 109, 57), (55, 231, 73)], "#ffbf8c", 4, .39)
haze("clouds", 334, 319, 367, 120, "#eabaef", 45, 6, 14, .49)
lights("crystals", [(657, 396, 36), (715, 354, 28), (179, 398, 29)], "#ff93fa", 2.8, .51)

start(3)
drift("bamboo", [(137, 16), (221, 4), (306, 7), (342, 56), (269, 99), (165, 74)],
      1.8, 2.5, 4.2, 6)
waterfall("cascade", 661, 243, 31, 152, -.28)
haze("river", 350, 269, 324, 98, "#fffce9", 59, 4, 13, .58)
haze("spray", 533, 385, 190, 87, "#eefff8", -38, -11, 9, .55)
gulls(375, 99, "#384d47", 92, -17, 21)
beams("bambooRays", 192, -14, 369, 99, .72, "#fff4bf")
lights("sun", [(467, 47, 95)], "#ffdc98", 6, .33)

start(4)
drift("bloom", [(186, 11), (366, 5), (537, 19), (579, 68), (438, 123), (327, 99), (243, 158)],
      1.5, 2.8, 5.6, 8)
drift("bough", [(686, 139), (749, 76), (757, 249), (696, 277), (608, 271)],
      -1.4, 2, 4.7, 7)
water([(34, 293), (708, 297), (606, 370), (454, 432), (365, 432), (162, 371)])
haze("foothills", 365, 239, 342, 60, "#ffcfdd", 48, -6, 14, .5)
lights("rays", [(147, 213, 82)], "#ffd793", 4.6, .54)
for n in range(2):
    petals("sakura"+str(n), 38, ["#ffbdcc", "#fff4e8", "#ff91b6"], 36, 725,
           37, 354, 34+n*26, 109+n*12, 10+n*2, .5*n)
stars(121, 176, 294, 347, 9, "#fffbde")

start(5)
for i, (channel, color) in enumerate([(0, "#ff4569"), (2, "#55d6ff")]):
    neon = np.clip((rgb[:, :, channel]-rgb[:, :, 2-channel]-57)/106, 0, 1)
    area = np.clip((Y-54)/72, 0, 1)*np.clip((330-Y)/39, 0, 1)
    layer = tint(color, neon*area).filter(ImageFilter.GaussianBlur(4))
    plane("neon"+str(i), layer, low=.03, high=.69, pulse=1.45+i*.68)
water([(139, 359), (403, 329), (624, 333), (762, 415), (500, 432), (33, 400)], .76)
haze("steam", 479, 281, 126, 71, "#b9dfff", 7, -19, 4.5, .45)
lights("lantern", [(211, 207, 38), (625, 279, 26), (533, 89, 26)], "#ff874c", 2.4)
for i, (cx, cy) in enumerate([(221, 372), (494, 384), (599, 410), (398, 350), (307, 405)]):
    drop = blank()
    pen = ImageDraw.Draw(drop)
    for radius in [17, 25]:
        pen.ellipse(((cx-radius)*2, cy*2-radius*.36, (cx+radius)*2, cy*2+radius*.36),
                    outline=(212, 234, 255, 185), width=2)
    plane("drop"+str(i), drop, seconds=1.5+i*.19, low=0, high=.83, mode="ripple", phase=i*.19)

start(6)
drift("whale", [(84, 93), (120, 70), (264, 51), (471, 90), (624, 99), (730, 24),
      (750, 181), (632, 157), (557, 162), (484, 159), (437, 190), (478, 262),
      (373, 250), (317, 202), (364, 283), (274, 265), (228, 174), (103, 125)], -6, 3.8, 9)
drift("calf", [(434, 183), (474, 168), (561, 169), (614, 190), (701, 194),
      (705, 229), (602, 245), (584, 263), (483, 271)], -5, 3, 6.7, 2)
beams("shafts", 201, -38, 355, 197, .23, "#cfffff")
beams("depth", 397, -70, 327, 202, .67, "#7afff6")
water([(18, 0), (647, 0), (391, 63), (78, 55)])
drift("jelly", [(551, 287), (596, 278), (624, 316), (628, 369), (581, 355)], 2.4, -5.8, 6)
lights("plankton", [(49, 127, 32), (730, 198, 26), (586, 306, 30)], "#dfacff", 3.2, .43)

start(7)
beams("canopy", 171, 16, 310, 118, 1.17, "#ffe597")
lights("lampL", [(321, 265, 46), (485, 203, 17)], "#ffae32", 1.9, .54)
lights("lampR", [(664, 257, 49), (511, 203, 19)], "#ffbd54", 2.7, .57)
waterfall("stream", 192, 188, 9, 49, -.31)
haze("spray", 184, 218, 108, 65, "#f4e2ce", 14, -9, 6, .5)
for n in range(2):
    petals("leaf"+str(n), 21, ["#ff6d14", "#e93c0b", "#ffae27"], 60, 704, 65, 381,
           -35-n*22, 119, 9+n*4, .5*n)

start(8)
for i, (x, y, width, height) in enumerate([(343, 230, 13, 119), (420, 226, 25, 128), (561, 252, 18, 132)]):
    waterfall("falls"+str(i), x, y, width, height)
drift("island", [(80, 180), (157, 175), (169, 219), (138, 265), (106, 250)], 1, 4, 7.5)
haze("mist", 496, 366, 423, 90, "#fffdeb", 52, -7, 14, .67)
gulls(252, 105, "#ffffff", 129, -31, 17)
lights("spires", [(480, 70, 19), (441, 119, 16), (537, 150, 19)], "#fff7cb", 3, .68)

start(9)
water([(0, 201), (362, 203), (335, 250), (117, 291), (0, 306)])
stars(5, 168, 207, 281, 36, "#fffde4")
gulls(299, 104, "#fffdec", 118, -24, 17)
drift("yacht", [(193, 202), (224, 202), (227, 227), (192, 227)], 5, .8, 12, 1.4)
lights("headlamp", [(632, 152, 12), (604, 220, 10), (662, 219, 10)], "#fffacd", 3, .68)
plane("window", tint("#fffccb", halo(616, 184, 8, 23)), 41, -1, 4.7, 0, .42, mode="pass", phase=.3)
haze("seafoam", 267, 267, 126, 22, "#f7ffff", -14, 3, 3, .45)

start(10)
drift("wisteria", [(90, 8), (244, 7), (273, 58), (196, 97), (130, 162)],
      1.3, .7, 5.1, 6)
water([(112, 374), (282, 322), (359, 306), (365, 332), (425, 327), (426, 305),
       (590, 325), (751, 397), (767, 432), (7, 432)])
drift("skiff", [(345, 304), (376, 277), (426, 284), (430, 329), (351, 334)], 2.5, 1.2, 5, 2, vertical=1.6)
lights("left", [(32, 192, 53), (121, 210, 42), (212, 229, 27), (281, 249, 19)], "#ff9333", 2.25)
lights("right", [(657, 240, 52), (578, 256, 33), (625, 187, 25), (410, 303, 26)], "#ffb24c", 3.1)
haze("mist", 426, 163, 212, 57, "#b9c7fa", 25, 2, 13, .41)
for i, (x, y) in enumerate([(362, 133), (438, 82), (511, 76), (261, 117)]):
    lantern = tint("#ff9d30", halo(x, y, 10, 12))
    pen = ImageDraw.Draw(lantern)
    pen.rounded_rectangle((2*x-5, 2*y-8, 2*x+5, 2*y+6), 3, fill="#ff731c")
    pen.ellipse((2*x-3, 2*y-1, 2*x+3, 2*y+7), fill="#fff8a6")
    plane("wish"+str(i), lantern, 9+i*2, -66, 13+i*3, 0, .93, mode="pass", phase=i*.22)

start(11)
stars(39, 752, 3, 96, 45, "#ffe6ac", lambda x,y: math.hypot(x-383, y-76) < 83)
distance = np.hypot(X-383, Y-75)
corona = np.exp(-np.abs(distance-53)/13)*np.clip((distance-49)/4, 0, 1)
plane("corona", tint("#ffba43", corona), low=.07, high=.75, pulse=3.6)
lights("diamond", [(345, 113, 21), (421, 38, 17)], "#fff3b8", 5, .89)
haze("sand", 266, 229, 396, 43, "#ffd695", 62, -5, 11, .48)
for i, (x, y, slope) in enumerate([(445, 289, -.223), (206, 341, -.09), (580, 252, -.18)]):
    dust = blank()
    pen = ImageDraw.Draw(dust)
    for _ in range(640):
        dx = rand.gauss(0, 48)
        py = y+dx*slope-rand.expovariate(.13)
        px = (x+dx)*2
        pen.line((px, py*2, px+rand.randint(1, 9), py*2-1),
                 fill=(255, 192, 103, rand.randint(32, 165)), width=1)
    plane("wind"+str(i), dust, 44, 44*slope-6, 4+i, 0, .94, mode="pass", phase=i*.32)

with open(assets/"motion.csv", "w", newline="") as out:
    writer = csv.writer(out, lineterminator="\n")
    writer.writerow(("file", "name", "x", "y", "width", "height", "dx", "dy",
                     "seconds", "low", "high", "pulse", "mode", "phase", "vertical"))
    writer.writerows(timeline)
print(f"Baked {len(timeline)} animation planes")
