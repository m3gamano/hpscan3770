import sys,struct,zlib,array
f=sys.argv[1]; d=open(f,'rb').read()
ifd=struct.unpack_from('<I',d,4)[0]; n=struct.unpack_from('<H',d,ifd)[0]; t={}
for i in range(n):
    tid,ty,c,v=struct.unpack_from('<HHII',d,ifd+2+12*i); t[tid]=v
w,h,off,spp=t[256],t[257],t[273],t[277]
raw=d[off:off+w*h*spp*2]
le=array.array('H'); le.frombytes(raw)
be=array.array('H',le); be.byteswap()
def rough(a):  # mean abs diff between horizontally adjacent same-channel samples
    s=0;k=0
    for y in range(0,h,max(1,h//60)):
        b=y*w*spp
        for x in range(0,(w-1)*spp,spp*3): s+=abs(a[b+x]-a[b+x+spp]);k+=1
    return s/k
rl,rb=rough(le),rough(be); a=le if rl<rb else be
print(f"{w}x{h} spp={spp} roughness LE={rl:.0f} BE={rb:.0f} -> {'little' if rl<rb else 'big'}-endian")
lo=set(v&255 for v in a[::7]); print("distinct low bytes:",len(lo),"min",min(a),"max",max(a),"distinct values:",len(set(a[::3])))
for c in range(spp): ch=a[c::spp]; print(" ch",c,"mean",sum(ch)//len(ch))
if len(sys.argv)>2:
    sc=max(1,w//800); rows=[]
    for y in range(0,h,sc):
        r=bytearray([0])
        for x in range(0,w,sc):
            b=(y*w+x)*spp
            for c in range(spp): r.append(a[b+c]>>8)
        rows.append(bytes(r))
    pw=len(range(0,w,sc)); ph=len(rows)
    def ck(tag,data): return struct.pack('>I',len(data))+tag+data+struct.pack('>I',zlib.crc32(tag+data))
    png=b'\x89PNG\r\n\x1a\n'+ck(b'IHDR',struct.pack('>IIBBBBB',pw,ph,8,2 if spp==3 else 0,0,0,0))+ck(b'IDAT',zlib.compress(b''.join(rows),6))+ck(b'IEND',b'')
    open(sys.argv[2],'wb').write(png); print("preview",sys.argv[2],pw,"x",ph)
