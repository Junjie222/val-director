"""Offline comparison of raster blends for native effect parts brighter than display white (FX mode 5, GpuNativeVfx.cs).

Ports the renderer's UE4 filmic tonemapper (GpuWorldRenderer.cs ueTonemap: slope .88, toe .55, shoulder .26, white clip .04,
blue correction .6, expand gamut 1, sRGB out) and scores, per texel, how far each display-space blend lands from the HDR composite
the engine forms before tonemapping: tonemap(scene x (1 - opacity) + E x opacity), or tonemap(scene + E x opacity) for additive parts.
Backgrounds: dark, mid and the bright sky. Effect classes use exact native values: Sova's TeslaTrail sprite (additive, colour
(0.58, 14.6, 145.7), opacity 0.13), his ElectricTrail ribbon ((9.5, 452, 18057), 0.31), Reyna's Empress eye trail ((40, 9, 80), 0.2),
a Dismiss flare ((77, 20, 60), 0.88) and a mildly over-white part ((2, 1.5, 3), any opacity), each with a random texel brightness and
mask opacity. Deterministic (seeded). It does not model bloom, the engine's translucency lighting or any material graph, and says
nothing about pixel parity with the game. Stdlib only. Usage: python hdr_blend_sim.py <new.json>
"""
import json,math,os,random,sys

def M(*v): return [list(v[0:3]),list(v[3:6]),list(v[6:9])]
SRGB_AP1=M(0.613191478,0.339512089,0.0473663312,0.0702069045,0.916335817,0.0134500113,0.0206188714,0.109567294,0.869606747)
AP1_SRGB=M(1.70505155,-0.62179068,-0.0832583971,-0.130257144,1.14080289,-0.0105485284,-0.024003275,-0.128968769,1.15297171)
AP1_AP0=M(0.695452241,0.140678697,0.163869062,0.0447945634,0.859671118,0.0955343182,-0.0055258826,0.0040252103,1.00150067)
AP0_AP1=M(1.45143932,-0.236510747,-0.214928569,-0.0765537734,1.1762297,-0.0996759264,0.0083161484,-0.0060324498,0.997716301)
WIDE_AP1=M(0.815769156,0.156560801,0.00510710758,0.0256322531,0.975807515,0.00135810885,0.00207815509,0.0327550199,1.04444266)
BLUE_AP1=M(0.938639378,0.0,0.0613606221,0.0,0.830794133,0.169205867,0.0,0.0,1.0)
BLUEINV_AP1=M(1.06537488,0.0,-0.0653710053,0.0,1.20366352,-0.20366772,0.0,0.0,1.0)
AP1_Y=[0.2722287168,0.6740817658,0.0536895174]
def mul(m,v): return [sum(m[r][c]*v[c] for c in range(3)) for r in range(3)]
def dot(a,b): return sum(x*y for x,y in zip(a,b))
def mix(a,b,t): return [x*(1-t)+y*t for x,y in zip(a,b)]
def film(ap1):
    slope,toe,shoulder,bc,wc=.88,.55,.26,0.0,.04
    ap0=mul(AP1_AP0,ap1);mn,mx=min(ap0),max(ap0);sat=(max(mx,1e-10)-max(mn,1e-10))/max(mx,1e-2)
    x=(sat-.4)/.2;t=max(1-abs(.5*x),0);s=.5*(1+math.copysign(1,x)*(1-t*t)) if x!=0 else .5
    r,g,b=ap0;yc=(b+g+r+1.75*math.sqrt(max(b*(b-g)+g*(g-r)+r*(r-b),0)))/3;mid=.08;gain=.05*s
    glow=gain if yc<=2/3*mid else 0 if yc>=2*mid else gain*(mid/yc-.5);ap0=[c*(1+glow) for c in ap0]
    r,g,b=ap0;h=0 if r==g==b else math.degrees(math.atan2(math.sqrt(3)*(g-b),2*r-g-b));h=h+360 if h<0 else h;ch=h-360 if h>180 else h
    u=min(max(1-abs(2*ch/135),0),1);hw=u*u*(3-2*u);hw*=hw;ap0[0]+=hw*sat*(.03-ap0[0])*(1-.82)
    w=[max(c,0) for c in mul(AP0_AP1,ap0)];y=dot(w,AP1_Y);w=[y*(1-.96)+c*.96 for c in w]
    ts=1+bc-toe;ss=1+wc-shoulder;bt=(.18+bc)/ts-1;tm=math.log10(.18)-.5*math.log((1+bt)/(1-bt))*(ts/slope);sm=(1-toe)/slope-tm;shm=shoulder/slope-sm
    out=[]
    for c in w:
        lc=math.log10(max(c,1e-10));st=slope*(lc+sm)
        toeC=-bc+(2*ts)/(1+math.exp((-2*slope/ts)*(lc-tm))) if lc<tm else st
        shC=(1+wc)-(2*ss)/(1+math.exp(min(60,(2*slope/ss)*(lc-shm)))) if lc>shm else st
        k=min(max((lc-tm)/(shm-tm),0),1);k=1-k if shm<tm else k;k=(3-2*k)*k*k;out.append(toeC*(1-k)+shC*k)
    y=dot(out,AP1_Y);return [max(y*(1-.93)+c*.93,0) for c in out]
def tonemap(lin):
    ap1=mul(SRGB_AP1,lin);l=dot(ap1,AP1_Y)
    if l>1e-6:
        ch=[c/l-1 for c in ap1];d=dot(ch,ch);e=(1-2**(-4*d))*(1-2**(-4*l*l));ap1=mix(ap1,mul(WIDE_AP1,ap1),e)
    ap1=mix(ap1,mul(BLUE_AP1,ap1),.6);ap1=film(ap1);ap1=mix(ap1,mul(BLUEINV_AP1,ap1),.6)
    c=[min(max(x,0),1) for x in mul(AP1_SRGB,ap1)];return [math.pow(x,1/2.4)*1.055-.055 if x>=0.00313067 else x*12.92 for x in c]
def clip(v): return [min(max(x,0),1) for x in v]
def blends(E,a,dst,add):
    peak=max(1.0,max(E));c=min(1.0,a*peak);cover=[x*c for x in tonemap([e*a/c for e in E])];base=tonemap(E)
    t=dst if add else [x*(1-a) for x in dst]
    return {'old':clip([x+y*a for x,y in zip(t,base)]),
            'rey-f3 coverage':clip([x+y for x,y in zip(t,cover)]),
            'coverage over (current)':clip([x+y*(1-x) for x,y in zip(dst,cover)]) if add else clip([y+x*(1-c) for x,y in zip(dst,cover)])}
def main(out):
    if os.path.exists(out): raise SystemExit('output must be new')
    rnd=random.Random(20261021)
    backs={'dark':[.03,.03,.04],'mid':[.25,.28,.3],'sky':[1.0,1.15,1.3]}
    kinds={'Sova TeslaTrail sprite (additive)':([0.58,14.6,145.7],0.13,True),'Sova ElectricTrail ribbon':([9.5,452,18057],0.31,False),
           'Reyna Empress eye trail':([40,9,80],0.2,False),'Reyna Dismiss flare':([77,20,60],0.88,False),'mildly over-white part':([2,1.5,3],None,False)}
    rows=[];totals={}
    for bname,h in backs.items():
        dst=tonemap(h)
        for kind,(E0,pa,add) in kinds.items():
            err={}
            for _ in range(200):
                s=rnd.random();mask=rnd.uniform(.05,1);p=pa if pa is not None else rnd.random();a=mask*p;E=[e*s for e in E0]
                if max(E)<=1e-6: continue
                ideal=tonemap([x+e*a for x,e in zip(h,E)]) if add else tonemap([x*(1-a)+e*a for x,e in zip(h,E)])
                for m,v in blends(E,a,dst,add).items(): err.setdefault(m,[]).append(sum(abs(x-y) for x,y in zip(v,ideal))/3*255)
            row={'Background':bname,'BackgroundDisplay':[round(x*255) for x in dst],'Effect':kind,'MeanAbsErrorLevels':{m:round(sum(v)/len(v),1) for m,v in err.items()}}
            rows.append(row)
            for m,v in row['MeanAbsErrorLevels'].items(): totals[m]=round(totals.get(m,0)+v,1)
    json.dump({'Tool':'development/dolly-20261018/tools/agent-vfx/hdr_blend_sim.py','Reference':'tonemap(scene x (1 - opacity) + E x opacity); additive: tonemap(scene + E x opacity); per texel, no bloom',
               'Unit':'mean absolute error per channel in 8-bit display levels against the reference','Rows':rows,'SumOfMeans':totals},open(out,'w'),indent=1)
    print(json.dumps(totals))
if __name__=='__main__': main(sys.argv[1])
