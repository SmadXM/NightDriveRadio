from pathlib import Path
import math,time,subprocess,sys,hashlib
import numpy as np
from PIL import Image,ImageDraw,ImageFilter,ImageFont
import imageio_ffmpeg
ROOT=Path(__file__).resolve().parents[1]/'Work'/'GeneratedMotion'
ROOT.mkdir(parents=True,exist_ok=True)
ASSETS=Path(__file__).resolve().parents[1]/'assets'
W,H=1280,720; SX,SY=W/1672,H/941; FPS=24; N=336; T=N/FPS
SCENES={
'wet':('cockpit.png',(890,411),[(0,141),(17,207),(41,285),(72,376),(108,466),(142,548),(160,577),(181,595),(224,586),(245,572),(292,553),(339,541),(389,535),(438,533),(486,539),(531,548),(575,564),(614,576),(648,584),(711,579),(768,574),(822,568),(900,567),(980,569),(1060,573),(1150,574),(1230,577),(1315,580),(1400,580),(1490,585),(1565,588),(1615,599),(1650,590),(1672,575)],[(590,0),(1672,0),(1672,55),(1620,48),(1560,41),(1500,31),(1390,31),(1260,29),(1150,18),(1000,13),(870,8),(740,4)],(1085,43,1567,200)),
'dry':('cockpit-dry.png',(838,380),[(0,0),(243,0),(250,54),(268,131),(286,212),(307,295),(331,376),(350,439),(362,480),(380,500),(400,511),(444,502),(483,483),(526,474),(578,465),(618,466),(670,477),(715,490),(758,501),(810,487),(880,477),(925,469),(967,477),(1027,484),(1085,486),(1144,484),(1208,479),(1280,476),(1350,481),(1433,488),(1510,495),(1580,503),(1630,515),(1672,491)],[(1417,0),(1511,0),(1488,57),(1442,58)],(1252,40,1672,191)),
'snow':('cockpit-snow.png',(852,400),[(0,0),(148,0),(163,87),(178,182),(192,266),(208,358),(221,434),(243,507),(263,545),(288,561),(328,557),(359,548),(390,535),(431,521),(470,514),(514,509),(559,511),(605,517),(653,532),(695,542),(751,529),(800,524),(860,522),(921,524),(984,530),(1050,534),(1115,536),(1180,538),(1260,541),(1360,533),(1450,538),(1540,544),(1608,558),(1640,548),(1672,522)],[(876,0),(1672,0),(1672,40),(1590,35),(1500,30),(1420,24),(1300,18),(1170,13),(1010,7)],(1228,72,1672,229))
}
def smooth(x):x=max(0,min(1,x));return x*x*(3-2*x)
def run(key):
 src,center,bottom,roof,mirror=SCENES[key]
 SOURCE=Image.open(ASSETS/src).convert('RGB').resize((W,H),Image.Resampling.LANCZOS)
 CX,CY=center[0]*SX,center[1]*SY
 mask=Image.new('L',(W,H));md=ImageDraw.Draw(mask)
 def polygon(coords):md.polygon([(round(x*SX),round(y*SY)) for x,y in coords],fill=255)
 polygon(bottom+[(1672,941),(0,941)])
 polygon(roof)
 # Mirror silhouette: trace just the assembly, and anchor a smooth surrounding zone.
 if key=='wet':polygon([(1088,77),(1110,50),(1143,41),(1220,42),(1342,44),(1480,50),(1534,63),(1556,89),(1565,117),(1563,148),(1552,171),(1528,181),(1444,184),(1366,182),(1344,183),(1341,196),(1305,198),(1284,183),(1218,179),(1151,173),(1116,163),(1098,143),(1089,113)])
 if key=='dry':polygon([(1256,83),(1270,56),(1304,44),(1558,42),(1630,45),(1666,64),(1672,80),(1672,146),(1662,163),(1633,169),(1498,169),(1497,188),(1450,189),(1447,171),(1300,167),(1270,157),(1255,140)])
 if key=='snow':polygon([(1229,132),(1244,103),(1267,82),(1302,76),(1408,71),(1562,76),(1625,82),(1652,99),(1668,130),(1668,174),(1651,196),(1616,207),(1466,209),(1462,226),(1427,227),(1421,208),(1303,204),(1265,194),(1242,182),(1230,160)])
 mask=mask.filter(ImageFilter.GaussianBlur(1.0)); mask.save(ROOT/f'{key}-mask.png')
 ghost_source=mask.filter(ImageFilter.MaxFilter(13)).filter(ImageFilter.GaussianBlur(12))
 xs=list(range(0,W,28))+[W];ys=list(range(0,H,28))+[H]
 vertices={}
 ml,mt,mr,mb=mirror
 for y in ys:
  for x in xs:
   u=x-CX;v=y-CY
   rawx=x/SX;rawy=y/SY
   # Camera-space proxy nearest of road/side planes; skyline lies at infinity.
   inv=max(max(0,v)/(1800*SY),max(0,-u)/(8500*SX),max(0,u)/(8500*SX),1/190)
   # Damp outward motion before a pixel can pull a copy of the real mirror into the scene.
   dx=max(ml-rawx,rawx-mr,0);dy=max(mt-rawy,rawy-mb,0)
   mirrorWeight=smooth(math.hypot(dx,dy)/260)
   # Near the top, low side-plane movement avoids stretching the roof lining.
   topWeight=.35+.65*smooth((rawy-15)/120)
   vertices[x,y]=(u,v,inv)
 boxes=[(x0,y0,x1,y1) for y0,y1 in zip(ys,ys[1:]) for x0,x1 in zip(xs,xs[1:])]
 rng=np.random.default_rng(42 if key=='wet' else 17)
 particles=[(float(rng.uniform(0,W)),float(rng.uniform(0,H*.72)),float(rng.uniform(.8,2.1)),float(rng.uniform(5,15)),int(rng.integers(10,25)),float(rng.uniform(.08,.35))) for i in range(90 if key=='wet' else 55)]
 def raw(t,distance):
  lat=.08*math.sin(2*math.pi*t/T)
  proj={}
  for xy,(u,v,inv) in vertices.items():
   d=1+distance*inv;proj[xy]=(CX+(u+lat*inv*820*SX)/d,CY+v/d)
  mesh=[(box,(*proj[box[:2]],*proj[(box[0],box[3])],*proj[box[2:]],*proj[(box[2],box[1])])) for box in boxes]
  out=SOURCE.transform((W,H),Image.Transform.MESH,mesh,Image.Resampling.BICUBIC)
  # Restore original exterior only where the transformed source would accidentally sample the cabin.
  ghost=ghost_source.transform((W,H),Image.Transform.MESH,mesh,Image.Resampling.BILINEAR)
  out=Image.composite(SOURCE,out,ghost)
  if key!='dry':
   weather=Image.new('RGBA',(W,H));d=ImageDraw.Draw(weather,'RGBA')
   for x0,y0,s,l,a,sl in particles:
    yy=(y0+t*s*H*.72/T)%(H*.72+20)-10;xx=(x0-t*s*sl*26)%W
    if key=='wet':d.line((xx,yy,xx-l*sl,yy+l),fill=(156,174,184,a),width=1)
    else:d.ellipse((xx,yy,xx+1.6,yy+1.6),fill=(210,220,236,a+20))
   out=Image.alpha_composite(out.convert('RGBA'),weather).convert('RGB')
  return Image.composite(SOURCE,out,mask)
 startframe=raw(0,0)
 def frame(i):
  t=i/FPS;im=raw(t,t*.50)
  # A single editorial slow dissolve, no reverse shot. Exact end equals the first frame.
  if t>T-1.6:im=Image.blend(im,startframe,smooth((i-(N-39))/38))
  return im
 sheet=Image.new('RGB',(1280,760),(16,19,23));draw=ImageDraw.Draw(sheet)
 font=ImageFont.truetype(r'C:\Windows\Fonts\segoeui.ttf',16)
 for j,i in enumerate([0,96,192,290]):
  p=frame(i).resize((640,360),Image.Resampling.LANCZOS);x=j%2*640;y=j//2*380
  sheet.paste(p,(x,y));draw.text((x+10,y+360),f'{key} | {i/FPS:.1f} sec | forward {i/FPS*.50:.1f} m',font=font,fill=(230,212,180))
 sheet.save(ROOT/f'{key}-storyboard.jpg',quality=93)
 # Candidate preview still before dissolve.
 frame(290).save(ROOT/f'{key}-near-end.jpg',quality=94)
 if '--preview' in sys.argv:return
 ffmpeg=imageio_ffmpeg.get_ffmpeg_exe();out=ROOT/f'night-drive-{key}.mp4'
 cmd=[ffmpeg,'-hide_banner','-loglevel','error','-y','-f','rawvideo','-pix_fmt','rgb24','-s',f'{W}x{H}','-r',str(FPS),'-i','-','-an','-c:v','libx264','-preset','veryfast','-crf','20','-pix_fmt','yuv420p','-threads','2','-movflags','+faststart',str(out)]
 p=subprocess.Popen(cmd,stdin=subprocess.PIPE,creationflags=subprocess.CREATE_NO_WINDOW|0x00004000)
 start=time.monotonic()
 for i in range(N):
  if time.monotonic()-start>48:p.stdin.close();p.terminate();raise SystemExit('time limit reached')
  p.stdin.write(frame(i).tobytes())
 p.stdin.close();rc=p.wait(timeout=10)
 if rc:raise SystemExit(rc)
 print(key,'render_sec',round(time.monotonic()-start,1),'bytes',out.stat().st_size,'SHA256',hashlib.sha256(out.read_bytes()).hexdigest(),flush=True)
for key in SCENES:run(key)
