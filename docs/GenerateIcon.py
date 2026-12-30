"""Original Night Drive Radio app icon, rendered with Pillow.

Vector-like primitives at 4x supersampling. No network, fonts or external
artwork. Run from anywhere with Python 3 and Pillow installed:
  python docs/GenerateIcon.py
"""
from pathlib import Path
from PIL import Image, ImageDraw
from io import BytesIO
import struct
import math

ROOT = Path(__file__).resolve().parents[1]
OUT = ROOT / "assets"
S = 4
W = 256
N = W * S

def xy(v):
    return tuple(round(x*S) for x in v)

def rr(draw, box, radius, fill, outline=None, width=1):
    draw.rounded_rectangle(xy(box), round(radius*S), fill=fill,
                           outline=outline, width=round(width*S))

def ln(draw, points, fill, width=1):
    draw.line([xy(p) for p in points], fill=fill, width=round(width*S), joint="curve")

def poly(draw, points, fill):
    draw.polygon([xy(p) for p in points], fill=fill)

def ellipse(draw, box, fill, outline=None, width=1):
    draw.ellipse(xy(box), fill=fill, outline=outline, width=round(width*S))

def render():
    # Midnight graphite with a cool, subtly illuminated upper edge.
    icon = Image.new("RGBA", (N,N), (0,0,0,0))
    mask = Image.new("L", (N,N), 0)
    ImageDraw.Draw(mask).rounded_rectangle(xy((7,7,249,249)), 52*S, fill=255)
    surface = Image.new("RGB",(N,N))
    pixels = surface.load()
    for y in range(N):
        t=y/(N-1)
        for x in range(N):
            # A quiet, global vertical gradient; deliberately no neon haze.
            h = max(0, 1-math.hypot((x/N-.48)*1.5,(t-.10)*.9))
            pixels[x,y]=(round(12+12*h+5*(1-t)), round(16+13*h+4*(1-t)), round(19+16*h+3*(1-t)))
    icon.paste(surface, (0,0), mask)
    d=ImageDraw.Draw(icon)
    rr(d,(8,8,248,248),51,None,(76,82,80,255),1.6)
    rr(d,(14,14,242,242),46,None,(38,45,46,255),1.1)

    # A two-lane road converging toward the stereo; thin lines evoke headlights.
    amber=(255,175,79,255)
    ln(d,[(72,49),(98,57)],(157,98,43,255),4)
    ln(d,[(184,49),(158,57)],(157,98,43,255),4)
    ln(d,[(87,43),(106,49)],(255,199,112,255),3)
    ln(d,[(169,43),(150,49)],(255,199,112,255),3)
    # Radio front panel, elevated from the upper/lower fascia.
    rr(d,(25,74,231,184),23,(7,10,12,255))
    rr(d,(25,69,231,175),21,(43,47,47,255),(98,101,94,255),1.4)
    rr(d,(32,76,224,168),16,(18,23,24,255),(7,10,11,255),1)
    # Large analog tuner, orange illuminated trim and simple radial index.
    ellipse(d,(38,88,108,158),(8,12,13,255),(57,63,61,255),2)
    d.arc(xy((43,93,103,153)),20,320,fill=(245,151,53,255),width=5*S)
    ellipse(d,(50,100,96,146),(39,45,45,255),(91,95,89,255),1.2)
    # Brushed-metal inset and indicator mark.
    ellipse(d,(56,106,90,140),(22,28,30,255))
    ln(d,[(72.5,124),(85,112)],(255,205,127,255),3.7)
    ellipse(d,(69,120.5,76,127.5),(245,174,88,255))
    # Warm amber segmented level meter on dark LCD. Thick bars survive 16 px.
    rr(d,(115,91,217,155),10,(9,14,14,255),(78,78,67,255),1.3)
    rr(d,(121,96,211,150),6,(60,35,17,255),(108,66,33,255),1)
    for i, height in enumerate([10,22,32,18,28,12]):
        left=129+i*13
        rr(d,(left,139-height,left+7.5,139),2,amber)
    ln(d,[(129,143),(203,143)],(193,101,37,255),1.5)
    # Control hierarchy: a small bronze locator beneath the panel,
    # then twin converging road markings at the bottom of the badge.
    ln(d,[(115,166),(141,166)],(194,130,62,255),2.1)
    poly(d,[(117,183),(122,183),(111,221),(101,221)],(252,180,83,255))
    poly(d,[(139,183),(134,183),(145,221),(155,221)],(252,180,83,255))
    return icon

source=render()
sizes=(16,24,32,48,64,128,256)
pngs=[]
for size in sizes:
    im=source.resize((size,size),Image.Resampling.LANCZOS)
    buff=BytesIO()
    im.save(buff, format="PNG", optimize=True)
    pngs.append(buff.getvalue())
# Construct the ICO explicitly rather than relying on implicit size selection.
header=struct.pack("<HHH",0,1,len(sizes))
offset=6+16*len(sizes)
entries=[]
for size,data in zip(sizes,pngs):
    dim=0 if size==256 else size
    entries.append(struct.pack("<BBBBHHII",dim,dim,0,0,1,32,len(data),offset))
    offset+=len(data)
(OUT/"app.ico").write_bytes(header+b"".join(entries)+b"".join(pngs))
source.resize((256,256), Image.Resampling.LANCZOS).save(OUT/"app-icon.png",optimize=True)

# Evidence of full-size and true small-size renders against both shell themes.
preview=Image.new("RGB",(840,360),(233,232,225))
draw=ImageDraw.Draw(preview)
draw.rectangle((420,0,839,359),fill=(34,40,44))
for offset in (0,420):
    im=source.resize((200,200),Image.Resampling.LANCZOS)
    preview.paste(im,(110+offset,28),im)
    x=offset+28
    for size in (64,48,32,24,16):
        im=source.resize((size,size),Image.Resampling.LANCZOS)
        preview.paste(im,(x,275+(64-size)//2),im)
        x+=size+30
artifacts=ROOT/"artifacts"
artifacts.mkdir(exist_ok=True)
preview.save(artifacts/"nightdrive-icon-preview.png")
print("Icon sizes:", sizes)
