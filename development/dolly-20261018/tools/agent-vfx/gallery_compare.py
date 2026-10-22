"""Product-wide before/after review of a --capture-native-gallery run against an earlier gallery (e.g. the main branch's).

For every gallery class (NN-Class.png, raster 960x540 BGRA PNGs written by the app) it reads the frame now, the same-time
frame with every switch of the Reyna stream set (NN-Class-stream-off.png, written by the same run), the earlier gallery's frame,
the traced frames and, where present, the HDR-coverage-for-every-agent frame (NN-Class-hdr-all.png). It reports changed pixels
(sum of absolute RGB differences > 6, as the app's checks count them), near-white (every channel >= 235) and near-black (every
channel < 24) counts, whether the two galleries chose the same camera and time, and the per-switch counts the app recorded in
gallery.json. Optionally it writes one review strip per class with a change: earlier gallery | stream switches off | now | traced
now (each halved to 480x270). It does not judge fidelity: the strips are for review. Stdlib only (zlib PNG reader and writer for
8-bit non-interlaced RGB/RGBA). Usage: python gallery_compare.py <gallery> <earlier-gallery> <new.json> [<new-strip-dir>]
"""
import json,os,re,struct,sys,zlib

def read_png(path):
    data=open(path,'rb').read()
    if data[:8]!=b'\x89PNG\r\n\x1a\n': raise ValueError(path+': not a PNG')
    pos=8;idat=[];w=h=ct=None
    while pos<len(data):
        n,=struct.unpack('>I',data[pos:pos+4]);kind=data[pos+4:pos+8];body=data[pos+8:pos+8+n];pos+=12+n
        if kind==b'IHDR':
            w,h,depth,ct,_,_,interlace=struct.unpack('>IIBBBBB',body)
            if depth!=8 or ct not in (2,6) or interlace: raise ValueError(path+': unsupported PNG')
        elif kind==b'IDAT': idat.append(body)
        elif kind==b'IEND': break
    bpp=4 if ct==6 else 3;stride=w*bpp;raw=zlib.decompress(b''.join(idat));out=bytearray(h*w*4);prev=bytearray(stride)
    for y in range(h):
        f=raw[y*(stride+1)];line=bytearray(raw[y*(stride+1)+1:(y+1)*(stride+1)])
        if f==1:
            for i in range(bpp,stride): line[i]=(line[i]+line[i-bpp])&255
        elif f==2:
            for i in range(stride): line[i]=(line[i]+prev[i])&255
        elif f==3:
            for i in range(stride): line[i]=(line[i]+((line[i-bpp] if i>=bpp else 0)+prev[i])//2)&255
        elif f==4:
            for i in range(stride):
                a=line[i-bpp] if i>=bpp else 0;b=prev[i];c=prev[i-bpp] if i>=bpp else 0;p=a+b-c;pa,pb,pc=abs(p-a),abs(p-b),abs(p-c)
                line[i]=(line[i]+(a if pa<=pb and pa<=pc else b if pb<=pc else c))&255
        prev=line
        if bpp==4: out[y*w*4:(y+1)*w*4]=line
        else:
            o=y*w*4
            for x in range(w): out[o+x*4:o+x*4+3]=line[x*3:x*3+3];out[o+x*4+3]=255
    return w,h,out  # RGBA

def write_png(path,w,h,rgba):
    if os.path.exists(path): raise SystemExit(path+' exists')
    raw=b''.join(b'\x00'+bytes(rgba[y*w*4:(y+1)*w*4]) for y in range(h))
    def chunk(k,b): return struct.pack('>I',len(b))+k+b+struct.pack('>I',zlib.crc32(k+b)&0xffffffff)
    open(path,'wb').write(b'\x89PNG\r\n\x1a\n'+chunk(b'IHDR',struct.pack('>IIBBBBB',w,h,8,6,0,0,0))+chunk(b'IDAT',zlib.compress(raw,6))+chunk(b'IEND',b''))

def changed(a,b,threshold=6):
    n=0
    for i in range(0,min(len(a),len(b)),4):
        if abs(a[i]-b[i])+abs(a[i+1]-b[i+1])+abs(a[i+2]-b[i+2])>threshold: n+=1
    return n
def count(a,test): return sum(1 for i in range(0,len(a),4) if test(a[i],a[i+1],a[i+2]))
white=lambda r,g,b:min(r,g,b)>=235
black=lambda r,g,b:max(r,g,b)<24
def half(w,h,px):
    hw,hh=w//2,h//2;o=bytearray(hw*hh*4)
    for y in range(hh):
        for x in range(hw):
            for c in range(4):
                i=((2*y)*w+2*x)*4+c;o[(y*hw+x)*4+c]=(px[i]+px[i+4]+px[i+w*4]+px[i+w*4+4]+2)//4
    return hw,hh,o

def main(gallery,earlier,out,strips=None):
    if os.path.exists(out): raise SystemExit('output must be new')
    if strips:
        if os.path.exists(strips): raise SystemExit('strip folder must be new')
        os.makedirs(strips)
    meta={e['File']:e for e in json.load(open(os.path.join(gallery,'gallery.json'),encoding='utf-8'))['Entries']}
    old={e['File']:e for e in json.load(open(os.path.join(earlier,'gallery.json'),encoding='utf-8'))['Entries']}
    rows=[]
    for name in sorted(meta):
        e=meta[name];p=lambda d,s='':os.path.join(d,name+s+'.png')
        w,h,now=read_png(p(gallery));_,_,off=read_png(p(gallery,'-stream-off'));_,_,traced=read_png(p(gallery,'-traced'))
        main_px=read_png(p(earlier))[2] if os.path.exists(p(earlier)) else None
        all_px=read_png(p(gallery,'-hdr-all'))[2] if os.path.exists(p(gallery,'-hdr-all')) else None
        # the earlier gallery may not record its camera (main's did not): then only its time is compared
        o=old.get(name);same_camera=None if o is None or 'Camera' not in o else o.get('TimeMs')==e.get('TimeMs') and json.dumps(o['Camera'],sort_keys=True)==json.dumps(e.get('Camera'),sort_keys=True)
        row={'File':name,'ClassPath':e['ClassPath'],'TimeMs':e['TimeMs'],'SameTimeAsEarlier':o is not None and o.get('TimeMs')==e['TimeMs'],'SameCameraAsEarlier':same_camera,'SameTimeJitter':e.get('SameTimeJitter'),
             'ChangedVsStreamOff':changed(now,off),'PerSwitchChanged':e.get('PerSwitchChanged'),'AlphaWriteAlphaPixels':e.get('AlphaWriteAlphaPixels'),
             'StreamOffVsEarlier':changed(off,main_px) if main_px else None,'NowVsEarlier':changed(now,main_px) if main_px else None,
             'HdrCoverageParts':len(e.get('HdrCoverageParts') or []),'HdrCoverageAllChanged':e.get('HdrCoverageAllChanged'),
             'NearWhite':{'Earlier':count(main_px,white) if main_px else None,'StreamOff':count(off,white),'Now':count(now,white),'HdrAll':count(all_px,white) if all_px else None,'Traced':count(traced,white)},
             'NearBlack':{'Earlier':count(main_px,black) if main_px else None,'StreamOff':count(off,black),'Now':count(now,black),'Traced':count(traced,black)}}
        rows.append(row);print(name,row['ChangedVsStreamOff'],row['StreamOffVsEarlier'],row['NearWhite'],flush=True)
        if strips and (row['ChangedVsStreamOff']>0 or all_px):
            frames=[main_px or bytearray(w*h*4),off,now,traced]+([all_px] if all_px else [])
            halves=[half(w,h,f)[2] for f in frames];hw,hh=w//2,h//2;sw=hw*len(halves)+4*(len(halves)-1);sheet=bytearray(sw*hh*4)
            for k,f in enumerate(halves):
                x0=k*(hw+4)
                for y in range(hh): sheet[(y*sw+x0)*4:(y*sw+x0+hw)*4]=f[y*hw*4:(y+1)*hw*4]
            for i in range(3,len(sheet),4): sheet[i]=255
            write_png(os.path.join(strips,name+'.png'),sw,hh,sheet)
    json.dump({'Tool':'development/dolly-20261018/tools/agent-vfx/gallery_compare.py','Gallery':os.path.abspath(gallery),'Earlier':os.path.abspath(earlier),
               'Changed':'pixels whose summed absolute RGB difference exceeds 6 levels','NearWhite':'every channel >= 235','NearBlack':'every channel < 24',
               'Strips':'earlier gallery | stream switches off (same run, same time and camera) | now | traced now [| HDR coverage for every agent]','Rows':rows},open(out,'w',encoding='utf-8'),indent=1)

if __name__=='__main__': main(*sys.argv[1:5])
