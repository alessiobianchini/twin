# Regenerates wwwroot/icon-192.png and icon-512.png from the shapes of icon.svg (standard library only).
# Usage: python scripts/make-icons.py src/Twin.Brain/wwwroot
import zlib,struct,math,sys
def hexc(h): return tuple(int(h[i:i+2],16) for i in (1,3,5))
BG=hexc('#07090F'); CY=hexc('#3CF2FF'); VI=hexc('#8B5CFF')
def lens(x,y):  # gradient over the left circle's box (15..75, 30..90), diagonal
    t=((x-15)/60+(y-30)/60)/2; t=min(1,max(0,t))
    return tuple(CY[i]+(VI[i]-CY[i])*t for i in range(3))
def sample(x,y):
    dl=math.hypot(x-45,y-60); dr=math.hypot(x-75,y-60)
    c=BG
    if dl<=30 and dr<=30: c=lens(x,y)
    if 28<=dl<=32: c=CY
    if 28<=dr<=32: c=VI
    if math.hypot(x-60,y-60)<=3.5: c=BG
    return c
def make(S,path,ss=3):
    scale=0.92*S/120; off=S*0.04
    rows=[]
    for py in range(S):
        row=bytearray([0])
        for px in range(S):
            acc=[0,0,0]
            for sy in range(ss):
                for sx in range(ss):
                    x=(px+(sx+.5)/ss-off)/scale; y=(py+(sy+.5)/ss-off)/scale
                    c=sample(x,y)
                    for i in range(3): acc[i]+=c[i]
            row+=bytes(int(a/(ss*ss)) for a in acc)
        rows.append(bytes(row))
    raw=b''.join(rows)
    def chunk(t,d): 
        c=struct.pack('>I',len(d))+t+d
        return c+struct.pack('>I',zlib.crc32(t+d)&0xffffffff)
    png=b'\x89PNG\r\n\x1a\n'+chunk(b'IHDR',struct.pack('>IIBBBBB',S,S,8,2,0,0,0))+chunk(b'IDAT',zlib.compress(raw,9))+chunk(b'IEND',b'')
    open(path,'wb').write(png)
for S in (192,512): make(S,sys.argv[1]+f'/icon-{S}.png')
