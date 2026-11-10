using System.Windows.Media.Media3D;

namespace ValorantMvm;

// Per-frame inputs of the look that are not settings: the grain frame key (replay time), the metered auto-exposure value and the sun on
// screen. The same values drive the GPU composition (GpuLookFx.cs) and the CPU resolve of traced frames (CompositionProcessor), so both
// produce the same picture. Everything here is a re-implementation of lens/exposure behaviour on our own data; no code or
// donor data from it is used.
sealed record LookFrame(long FrameKey=0,double? AutoExposureEv=null,LookSun? Sun=null)
{
 internal static readonly LookFrame None=new();
}
// Top-down UV of the sun's direction on the frame (may lie up to Margin outside it) and how much of its disc is open sky (0..1).
readonly record struct LookSun(float U,float V,float Visibility);

// The path tracer's thin lens (GpuPathTracer): focal length in cm = 1.8 / tan(hfov/2) (36 mm sensor), aperture radius = focal/(2N),
// a planar focus surface at forward distance s. A point at forward depth z is spread over a disc of radius R·|1/z − 1/s| in tan units.
static class LookLens
{
 internal static double ApertureRadiusCm(double fovDeg,double fstop,double blurStrength=1)=>1.8/Math.Tan(fovDeg*Math.PI/360)/(2*fstop)*Math.Clamp(double.IsFinite(blurStrength)?blurStrength:1,1,100);
 // Signed circle-of-confusion radius as a fraction of the image width: negative in front of the focus distance, positive behind it.
 internal static double CocWidthFraction(double depthCm,double focusCm,double fovDeg,double fstop,double blurStrength=1)
 {var tanH=Math.Tan(fovDeg*Math.PI/360);var inverse=double.IsPositiveInfinity(depthCm)?0:1/Math.Max(depthCm,1e-3);return ApertureRadiusCm(fovDeg,fstop,blurStrength)*(1/Math.Max(focusCm,10)-inverse)/(2*tanH);}
 // The tracer's autofocus: the pinhole depth at the screen centre, else 10 m.
 internal const double SkyFocusCm=1000;
 internal const float SunMargin=.15f;
 // Where a direction toward the sun lands on a top-down frame, or null when it is behind the camera or well outside the frame.
 // The flare source the user anchored in place of the sun. It is not hidden by geometry: an anchor is an authored light, not a measured one.
 internal static LookSun? Anchored(CameraPose camera,CompositionSettings s,int width,int height)
 {
  if(s.FlareSun<=0)return null;if(s.FlareAnchor==1)return new LookSun((float)s.FlareAnchorX,(float)s.FlareAnchorY,1);
  var toward=new Vector3D(s.FlareAnchorWorldX-camera.X,s.FlareAnchorWorldY-camera.Y,s.FlareAnchorWorldZ-camera.Z);if(toward.LengthSquared<1)return null;
  return Project(camera,toward,width,height) is { } uv?new LookSun(uv.U,uv.V,EdgeFade(uv.U,uv.V)):null;
 }
 internal static (float U,float V)? Project(CameraPose pose,Vector3D towardSun,int width,int height)
 {
  var basis=NativeStage.CameraBasis(pose);var right=Vector3D.CrossProduct(basis.Forward,basis.Up);right.Normalize();towardSun.Normalize();
  var depth=Vector3D.DotProduct(towardSun,basis.Forward);if(depth<1e-6)return null;var tanH=Math.Tan(pose.Fov*Math.PI/360);var tanV=tanH*height/width;
  var u=.5+.5*Vector3D.DotProduct(towardSun,right)/(tanH*depth);var v=.5-.5*Vector3D.DotProduct(towardSun,basis.Up)/(tanV*depth);
  if(!(u>-SunMargin&&u<1+SunMargin&&v>-SunMargin&&v<1+SunMargin))return null;return((float)u,(float)v);
 }
 // Fades a sun entering the frame from the margin in, instead of popping.
 internal static float EdgeFade(float u,float v)=>Math.Clamp(1+Math.Min(Math.Min(u,1-u),Math.Min(v,1-v))/SunMargin,0f,1f);
 // The probe disc centre, kept inside the frame so off-frame suns read the nearest edge.
 internal static (float X,float Y) ProbeCentre(float u,float v,int width,int height,float radius)=>(Math.Clamp(u*width,radius,Math.Max(radius,width-radius)),Math.Clamp(v*height,radius,Math.Max(radius,height-radius)));
 internal static float ProbeRadius(int height)=>Math.Max(1.5f,.006f*height);
}

// Eye adaptation: the frame's linear luminance is metered on a 64×36
// grid, centre-weighted, averaged in log2 between the 10th and 90th percentiles; the exposure that brings that average to mid-grey,
// plus compensation, is approached at a constant number of stops per second and eased in over the last 1.5 stops.
static class AutoExposureMath
{
 internal const int GridWidth=64,GridHeight=36;internal const double Key=.18,MinEv=-4,MaxEv=4,TransitionStops=1.5,ReferenceFrameSeconds=1/60d,LowPercentile=.1,HighPercentile=.9;
 internal static (int Start,int End) Cell(int index,int cells,int size){var a=(int)((long)index*size/cells);var b=(int)((long)(index+1)*size/cells);if(a>size-1)a=size-1;if(b<=a)b=a+1;return(a,b);}
 static readonly float[] LinearF=Enumerable.Range(0,256).Select(i=>{var c=i/255d;return (float)(c<=.04045?c/12.92:Math.Pow((c+.055)/1.055,2.4));}).ToArray();
 // Mean linear luminance per grid cell of a top-down BGRA frame (the GPU pass computes the same cells from the framebuffer).
 internal static float[] MeterGrid(byte[] bgra,int width,int height)
 {
  var grid=new float[GridWidth*GridHeight];
  Parallel.For(0,GridHeight,j=>{var (y0,y1)=Cell(j,GridHeight,height);for(var i=0;i<GridWidth;i++){var (x0,x1)=Cell(i,GridWidth,width);float sum=0;for(var y=y0;y<y1;y++)for(var x=x0;x<x1;x++){var k=(y*width+x)*4;sum+=.2126f*LinearF[bgra[k+2]]+.7152f*LinearF[bgra[k+1]]+.0722f*LinearF[bgra[k]];}grid[j*GridWidth+i]=sum/((y1-y0)*(x1-x0));}});
  return grid;
 }
 static double Weight(int i,int j){var dx=((i+.5)/GridWidth-.5)*GridWidth/(double)GridHeight;var dy=(j+.5)/GridHeight-.5;return .25+.75*Math.Exp(-(dx*dx+dy*dy)/(2*.3*.3));}
 internal static double MeteredLog2(float[] grid)
 {
  if(grid.Length!=GridWidth*GridHeight)throw new ArgumentException("A meter grid has 64 × 36 cells.");
  var cells=new (double Log,double Weight)[grid.Length];double total=0;
  for(var j=0;j<GridHeight;j++)for(var i=0;i<GridWidth;i++){var l=grid[j*GridWidth+i];var v=Math.Log2(Math.Max(float.IsFinite(l)?l:0,1/1024d));var w=Weight(i,j);cells[j*GridWidth+i]=(v,w);total+=w;}
  Array.Sort(cells,(a,b)=>a.Log.CompareTo(b.Log));var lo=total*LowPercentile;var hi=total*HighPercentile;double run=0,sum=0,kept=0;
  foreach(var c in cells){var a=Math.Max(run,lo);var b=Math.Min(run+c.Weight,hi);if(b>a){sum+=c.Log*(b-a);kept+=b-a;}run+=c.Weight;}
  return kept>0?sum/kept:Math.Log2(Key);
 }
 internal static double TargetEv(double meteredLog2,double compensation)=>Math.Clamp(Math.Log2(Key)-meteredLog2+compensation,MinEv,MaxEv);
 // One adaptation step in stops: linear at `speed` stops/s while far, then exponential over the last TransitionStops (rate-matched).
 internal static double Adapt(double current,double target,double seconds,double speed)
 {
  if(!(seconds>0)||!(speed>0)||!double.IsFinite(current))return target;var difference=target-current;
  if(Math.Abs(difference)>TransitionStops){var step=seconds*speed;return difference>0?Math.Min(target,current+step):Math.Max(target,current-step);}
  var start=TransitionStops/speed;var scale=ReferenceFrameSeconds/((1-Math.Pow(2,-ReferenceFrameSeconds*speed))*start);return current+difference*Math.Min(1,(1-Math.Pow(2,-seconds*speed))*scale);
 }
}
// An adapting exposure across consecutive frames. Exports advance it by the frame duration, so a sequence is deterministic.
sealed class AutoExposureState
{
 double? current;
 internal double? Current=>current;
 internal void Reset()=>current=null;
 internal void Restore(double? value)=>current=value;
 internal double Next(double target,double seconds,double speed,bool snap=false){current=snap||current is null?target:AutoExposureMath.Adapt(current.Value,target,seconds,speed);return current.Value;}
}

// Film grain: value noise on a lattice whose cell is GrainSizePx at 1080 lines (scaled with the output height), keyed by seed and frame,
// triangular in −1..1, weighted toward the midtones, added in display space. Integer hashing keeps GPU and CPU identical.
static class FilmGrain
{
 internal const float Strength=.16f;
 internal static uint Hash(uint x){unchecked{x^=x>>16;x*=0x7feb352du;x^=x>>15;x*=0x846ca68bu;x^=x>>16;return x;}}
 internal static uint Key(long frameKey,int seed){unchecked{return Hash((uint)seed*0x9E3779B9u^(uint)frameKey)^Hash((uint)(frameKey>>32)+0x632BE5ABu);}}
 internal static float CellScale(CompositionSettings s,int height)=>1f/Math.Max(.35f,(float)(s.GrainSizePx*height/1080d));
 static float Lattice(uint key,int x,int y,uint channel){unchecked{var h=Hash((uint)x^Hash((uint)y^Hash(key+channel*0x85EBCA6Bu)));var g=Hash(h);return ((h>>8)+(float)(g>>8))*(1f/16777216f)-1f;}}
 internal static float Noise(uint key,float gx,float gy,uint channel)
 {
  var fx0=MathF.Floor(gx);var fy0=MathF.Floor(gy);var fx=gx-fx0;var fy=gy-fy0;var x=(int)fx0;var y=(int)fy0;fx=fx*fx*(3f-2f*fx);fy=fy*fy*(3f-2f*fy);
  var a=Lattice(key,x,y,channel);var b=Lattice(key,x+1,y,channel);var c=Lattice(key,x,y+1,channel);var d=Lattice(key,x+1,y+1,channel);var top=a+(b-a)*fx;var bottom=c+(d-c)*fx;return top+(bottom-top)*fy;
 }
 internal static float Weight(float luma)=>.2f+.8f*(4f*luma*(1f-luma));
 static byte Quantize(float v)=>(byte)Math.Clamp((int)MathF.Round(Math.Clamp(v,0f,1f)*255f,MidpointRounding.AwayFromZero),0,255);
 // Top-down BGRA in place of a copy. Letterbox rows stay black.
 internal static byte[] Apply(byte[] pixels,int width,int height,CompositionSettings s,long frameKey)
 {
  ArgumentNullException.ThrowIfNull(pixels);ArgumentNullException.ThrowIfNull(s);s.Validate();if(width<=0||height<=0||pixels.Length!=checked(width*height*4))throw new ArgumentException("Grain needs one complete BGRA frame.");
  var output=(byte[])pixels.Clone();if(!s.HasFilmEffects)return output;var key=Key(frameKey,s.GrainSeed);var inv=CellScale(s,height);var amount=(float)s.GrainAmount*Strength;var barHalf=s.LetterboxAspect>0?Math.Min(1,width/(s.LetterboxAspect*height)):1;
  Parallel.For(0,height,y=>
  {
   var ny=(y+.5)*2/height-1;if(Math.Abs(ny)>barHalf)return;var gy=(y+.5f)*inv;
   for(var x=0;x<width;x++)
   {
    var i=(y*width+x)*4;float r=pixels[i+2]/255f,g=pixels[i+1]/255f,b=pixels[i]/255f;var w=Weight(.2126f*r+.7152f*g+.0722f*b)*amount;var gx=(x+.5f)*inv;
    if(s.GrainColour){r+=w*Noise(key,gx,gy,0);g+=w*Noise(key,gx,gy,1);b+=w*Noise(key,gx,gy,2);}else{var n=w*Noise(key,gx,gy,0);r+=n;g+=n;b+=n;}
    output[i+2]=Quantize(r);output[i+1]=Quantize(g);output[i]=Quantize(b);
   }
  });return output;
 }
 // The same final-grid noise at native display precision; alpha is retained.
 static ushort Quantize16(float v)=>(ushort)Math.Clamp((int)MathF.Round(Math.Clamp(v,0f,1f)*65535f,MidpointRounding.AwayFromZero),0,65535);
 internal static ushort[] Apply(ushort[] pixels,int width,int height,CompositionSettings s,long frameKey)
 {
  ArgumentNullException.ThrowIfNull(pixels);ArgumentNullException.ThrowIfNull(s);s.Validate();if(width<=0||height<=0||pixels.Length!=checked(width*height*4))throw new ArgumentException("Grain needs one complete RGBA16 frame.");
  var output=(ushort[])pixels.Clone();if(!s.HasFilmEffects)return output;var key=Key(frameKey,s.GrainSeed);var inv=CellScale(s,height);var amount=(float)s.GrainAmount*Strength;var barHalf=s.LetterboxAspect>0?Math.Min(1,width/(s.LetterboxAspect*height)):1;
  Parallel.For(0,height,y=>
  {
   var ny=(y+.5)*2/height-1;if(Math.Abs(ny)>barHalf)return;var gy=(y+.5f)*inv;
   for(var x=0;x<width;x++)
   {
    var i=(y*width+x)*4;float r=pixels[i]/65535f,g=pixels[i+1]/65535f,b=pixels[i+2]/65535f;var w=Weight(.2126f*r+.7152f*g+.0722f*b)*amount;var gx=(x+.5f)*inv;
    if(s.GrainColour){r+=w*Noise(key,gx,gy,0);g+=w*Noise(key,gx,gy,1);b+=w*Noise(key,gx,gy,2);}else{var n=w*Noise(key,gx,gy,0);r+=n;g+=n;b+=n;}
    output[i]=Quantize16(r);output[i+1]=Quantize16(g);output[i+2]=Quantize16(b);
   }
  });return output;
 }
}

// Lens flare: a source is a pixel whose graded luminance passes a soft knee above the threshold
// AND that is small (rings around it are darker) — so bright walls or sky never throw a frame-sized copy; the sun is added from its
// projected direction with its measured visibility. Sources become aperture-shaped blobs (hexagonal, rounded) that are mirrored through
// the frame centre as ghosts, averaged into a halo ring and integrated along the row into an anamorphic streak. Every layer saturates
// and the result is screen-blended in display space with a budget that falls when much of the frame is near white, so it cannot white
// out a frame. All work happens on a map of at most 480 texels across, so a supersampled raster export and a traced frame of the same
// output size give the same flare. The GPU passes (GpuLookFx.cs) run these exact formulas on identical precomputed tables.
static class LensFlareMath
{
 internal const int MaxGhosts=8,MaxWork=480,HaloTaps=64,Blades=6,MaxPrefilterTaps=65;
 internal const float ClassicSourceGain=4f;
 internal static readonly string[] Models=["Current","Classic (legacy)"];
 internal const float Ceil=1.05f,IsoRadius=.045f,IsoLo=.04f,IsoHi=.20f,WideRadius=.13f,WideLo=.75f,WideHi=.95f,WideIsoLo=.30f,WideIsoHi=.70f,RelMargin=.06f,RelSoft=.06f,MinLo=.10f,MinHi=.30f,Border=.05f;
 internal const float GhostRadius=.04f,BlobGain=50f,BladeRoundness=.15f,GhostGain=1.2f,GhostFringe=.012f,HaloGain=.25f,HaloFringe=.02f,StreakGain=260f,SunRadius=.012f,BudgetArea=.01f,BudgetPow=.6f,BudgetLo=.75f,BudgetHi=.95f,FadeSpan=.2f;
 internal static readonly float[] GhostScales=[-.50f,.35f,-.80f,.62f,-1.10f,.85f,-1.45f,1.20f];
 internal static readonly (string Name,float R,float G,float B)[] Tints=[("Warm",1f,217/255f,184/255f),("White",1,1,1),("Gold",1,200/255f,87/255f),("Cool",184/255f,212/255f,1),("Teal",127/255f,224/255f,212/255f),("Rose",1,166/255f,196/255f),("Violet",196/255f,166/255f,1),("Ember",1,138/255f,92/255f)];
 internal static readonly (string Name,float R,float G,float B)[] StreakTints=[("Blue",92/255f,148/255f,1),("Cyan",92/255f,240/255f,1),("White",1,1,1),("Amber",1,177/255f,77/255f),("Red",1,92/255f,92/255f),("Magenta",1,92/255f,216/255f)];
 // A black neighbourhood has peak == 0, so its relative thresholds coincide.
 // Treat that interval as a step; 0/0 would poison every subsequent flare map.
 internal static float Smooth(float a,float b,float x){if(a==b)return x<a?0f:1f;var t=Math.Clamp((x-a)/(b-a),0f,1f);return t*t*(3f-2f*t);}
 internal static float Luma(float r,float g,float b)=>.2126f*r+.7152f*g+.0722f*b;
 internal static (int Width,int Height) WorkSize(int width,int height){var w=Math.Clamp((width+3)/4,1,MaxWork);return(w,Math.Max(1,(int)Math.Round((double)w*height/width)));}
 internal static (int Width,int Height) BlobSize((int Width,int Height) work)=>(Math.Max(1,(work.Width+1)/2),Math.Max(1,(work.Height+1)/2));
 internal static float ThresholdFade(double threshold)=>Smooth(0,1,Math.Clamp((1f-(float)threshold)/FadeSpan,0f,1f));
 internal static float CompositeGain(CompositionSettings s)=>(float)s.FlareIntensity*(s.ClassicFlare?1f:ThresholdFade(s.FlareThreshold));
 // Per-ghost constants (scale, chromatic split, tint × gain) and the halo ring directions, identical on both paths.
 internal static (float Scale,float Fringe,float R,float G,float B)[] Ghosts()
 {
  static float Hue(float h,float o){var t=h+o;t-=MathF.Floor(t);return Math.Clamp(MathF.Abs(t*6f-3f)-1f,0f,1f);}
  return [..Enumerable.Range(0,MaxGhosts).Select(k=>{var h=.07f+.19f*k;h-=MathF.Floor(h);var gain=GhostGain/(1f+.3f*k);float T(float o)=>(1f+(Hue(h,o)-1f)*.3f)*gain;return(GhostScales[k],GhostFringe*(1f+.5f*k),T(0),T(2f/3f),T(1f/3f));})];
 }
 internal static readonly (float X,float Y)[] HaloDirections=[..Enumerable.Range(0,HaloTaps).Select(j=>{var a=(j+.5)*(2*Math.PI/HaloTaps);return((float)Math.Cos(a),(float)Math.Sin(a));})];
 // Rounded hexagonal aperture kernel over the blob map (radius GhostRadius of the frame width), anti-aliased at its edge.
 internal static (int Half,float[] Weights) BlobKernel((int Width,int Height) blob)
 {
  var radius=GhostRadius*blob.Width;var half=(int)MathF.Ceiling(radius)+1;var size=2*half+1;var weights=new float[size*size];var sector=2*Math.PI/Blades;
  for(var y=-half;y<=half;y++)for(var x=-half;x<=half;x++)
  {var theta=Math.Atan2(y,x);var t=theta-sector*Math.Floor(theta/sector);var p=Math.Cos(Math.PI/Blades)/Math.Cos(t-sector*.5);var boundary=(p+(1-p)*BladeRoundness)*radius;weights[(y+half)*size+x+half]=(float)Math.Clamp(boundary-Math.Sqrt(x*x+y*y)+.5,0,1);}
  return(half,weights);
 }
 // Streak line weights by texel distance along the row: exp(−3u) tapered to zero over the last half of the reach.
 internal static float[] StreakWeights(int workWidth,double streakLength)
 {
  var reach=(float)(streakLength*.8);var weights=new float[workWidth];
  for(var d=0;d<workWidth;d++){var u=d/(float)workWidth/reach;weights[d]=u>=1?0:MathF.Exp(-3f*u)*(1f-Smooth(.5f,1f,u))/workWidth;}
  return weights;
 }
 internal static readonly float[] PrefilterOffsets=[..Enumerable.Range(-4,9).Select(y=>y*.375f)];
 internal static readonly float[] PrefilterWeights=Normalize([..Enumerable.Range(-4,9).Select(y=>MathF.Exp(-y*y/8f))]);
 // Keep the original nine taps at 1x. Wider streaks add densely spaced taps rather than pulling nine samples apart into visible bands.
 internal static (float[] Offsets,float[] Weights) StreakPrefilter(double thickness)
 {
  if(thickness==1)return(PrefilterOffsets,PrefilterWeights);
  var half=(int)Math.Ceiling(4*thickness);var sigma=(float)thickness;
  return([..Enumerable.Range(-half,2*half+1).Select(y=>y*.375f)],Normalize([..Enumerable.Range(-half,2*half+1).Select(y=>MathF.Exp(-y*y/(8f*sigma*sigma)))]));
 }
 static float[] Normalize(float[] w){var s=w.Sum();return [..w.Select(v=>v/s)];}
 internal static float Border2(float u,float v,float aspect)=>Smooth(0,Border,Math.Min(u,1-u)*aspect)*Smooth(0,Border,Math.Min(v,1-v));

 // ---- CPU passes over float RGBA maps (row-major, top-down). They mirror the GLSL in GpuLookFx.cs line for line.
 internal sealed record Maps(int WorkWidth,int WorkHeight,float[] Ghost,float[] Streak,float Budget,float[] Bright,float[] Source);
 internal static void Bilinear(float[] map,int w,int h,float u,float v,Span<float> rgba)
 {
  var px=u*w-.5f;var py=v*h-.5f;var fx0=MathF.Floor(px);var fy0=MathF.Floor(py);var fx=px-fx0;var fy=py-fy0;var ix=(int)Math.Clamp(fx0,-2f,w+1f);var iy=(int)Math.Clamp(fy0,-2f,h+1f);
  int x0=Math.Clamp(ix,0,w-1),x1=Math.Clamp(ix+1,0,w-1),y0=Math.Clamp(iy,0,h-1),y1=Math.Clamp(iy+1,0,h-1);
  for(var c=0;c<4;c++){var a=map[(y0*w+x0)*4+c];var b=map[(y0*w+x1)*4+c];var d=map[(y1*w+x0)*4+c];var e=map[(y1*w+x1)*4+c];var top=a+(b-a)*fx;var bottom=d+(e-d)*fx;rgba[c]=top+(bottom-top)*fy;}
 }
 // `grade` maps one top-down source pixel to graded linear RGB, or neutral linear RGB for Classic. Classic's fixed sensitivity
 // finds ordinary bright lights without changing the image exposure, contrast or colour balance.
 // Over Look > White world the white map is paper, not light. Small white gaps between dark shapes (an arm against the map) used to
 // count as isolated lights and streak across the picture. As White world rises a neutral pixel stops being a flare source; coloured
 // ones (muzzle flashes, abilities, the sun and the flare anchor) still flare. MVM_FLARE_WHITE_WORLD_OFF=1 = every bright pixel counts.
 internal static float WhiteWorldShare(CompositionSettings s)=>Environment.GetEnvironmentVariable("MVM_FLARE_WHITE_WORLD_OFF")=="1"?0f:(float)s.WhiteWorldAmount;
 internal static float WhiteWorldGate(float share,(float R,float G,float B) raw){var mx=Math.Max(raw.R,Math.Max(raw.G,raw.B));var mn=Math.Min(raw.R,Math.Min(raw.G,raw.B));return 1f-share*(1f-Smooth(.08f,.25f,mx>1e-4f?(mx-mn)/mx:0f));}
 // `raw` is the same pixel before the grade (linear display light); without it White world does not thin the sources.
 internal static Maps Compute(int width,int height,Func<int,int,(float R,float G,float B)> grade,CompositionSettings s,LookSun? sun,Func<int,int,(float R,float G,float B)>? raw=null)
 {
  var (qw,qh)=WorkSize(width,height);var aspect=(float)width/height;var threshold=(float)s.FlareThreshold;var white=raw is null?0f:WhiteWorldShare(s);
  // 1. bright: gated graded colour and plain mean luminance per work texel
  var bright=new float[qw*qh*4];
  Parallel.For(0,qh,j=>{var (y0,y1)=AutoExposureMath.Cell(j,qh,height);for(var i=0;i<qw;i++){var (x0,x1)=AutoExposureMath.Cell(i,qw,width);float r=0,g=0,b=0,l=0;
   for(var y=y0;y<y1;y++)for(var x=x0;x<x1;x++){var c=grade(x,y);if(s.ClassicFlare)c=(c.R*ClassicSourceGain,c.G*ClassicSourceGain,c.B*ClassicSourceGain);var lum=Luma(c.R,c.G,c.B);var gate=Smooth(threshold,Ceil,lum);if(white>0)gate*=WhiteWorldGate(white,raw!(x,y));r+=c.R*gate;g+=c.G*gate;b+=c.B*gate;l+=lum;}
   var n=(float)((y1-y0)*(x1-x0));var k=(j*qw+i)*4;bright[k]=r/n;bright[k+1]=g/n;bright[k+2]=b/n;bright[k+3]=l/n;}});
  // 2. source: small, isolated sources only, faded at the frame edge; plus the sun found from its direction
  var source=new float[qw*qh*4];var isoR=IsoRadius*qh;var wideR=WideRadius*qh;var sunStrength=(float)s.FlareSun;
  Parallel.For(0,qh,j=>{Span<float> t=stackalloc float[4];for(var i=0;i<qw;i++){
   float peak=0;for(var y=-1;y<=1;y++)for(var x=-1;x<=1;x++)peak=Math.Max(peak,bright[(Math.Clamp(j+y,0,qh-1)*qw+Math.Clamp(i+x,0,qw-1))*4+3]);
   var u=(i+.5f)/qw;var v=(j+.5f)/qh;float ring=0,wide=0;
   for(var k=0;k<16;k++){var a=(k+.5f)*(2f*MathF.PI/16f);var ca=MathF.Cos(a);var sa=MathF.Sin(a);Bilinear(bright,qw,qh,u+ca*isoR/qw,v+sa*isoR/qh,t);ring+=Smooth(peak-RelMargin-RelSoft,peak-RelMargin,t[3]);Bilinear(bright,qw,qh,u+ca*wideR/qw,v+sa*wideR/qh,t);wide+=Smooth(peak*WideLo,peak*WideHi,t[3]);}
   var iso=(1f-Smooth(IsoLo,IsoHi,ring/16f))*(1f-Smooth(WideIsoLo,WideIsoHi,wide/16f));var o=(j*qw+i)*4;var floor=Smooth(MinLo,MinHi,Luma(bright[o],bright[o+1],bright[o+2]));var keep=iso*floor*Border2(u,v,aspect);
   float sr=bright[o]*keep,sg=bright[o+1]*keep,sb=bright[o+2]*keep;
   if(sun is {Visibility:>0} sv&&sunStrength>0){var dx=(u-sv.U)*aspect;var dy=v-sv.V;var blob=MathF.Exp(-(dx*dx+dy*dy)/(2f*SunRadius*SunRadius))*sv.Visibility*sunStrength;sr+=blob;sg+=.96f*blob;sb+=.9f*blob;}
   source[o]=sr;source[o+1]=sg;source[o+2]=sb;source[o+3]=1;}});
  // 3. blob: the aperture-shaped mean of the half-resolution source, saturated
  var (bw,bh)=BlobSize((qw,qh));var half=new float[bw*bh*4];
  for(var j=0;j<bh;j++)for(var i=0;i<bw;i++){float r=0,g=0,b=0;for(var y=0;y<2;y++)for(var x=0;x<2;x++){var k=(Math.Min(2*j+y,qh-1)*qw+Math.Min(2*i+x,qw-1))*4;r+=source[k];g+=source[k+1];b+=source[k+2];}var o=(j*bw+i)*4;half[o]=r*.25f;half[o+1]=g*.25f;half[o+2]=b*.25f;half[o+3]=1;}
  var (kh,kw)=BlobKernel((bw,bh));var ks=2*kh+1;var blob=new float[bw*bh*4];
  Parallel.For(0,bh,j=>{for(var i=0;i<bw;i++){float r=0,g=0,b=0,ws=0;for(var y=-kh;y<=kh;y++)for(var x=-kh;x<=kh;x++){var wt=kw[(y+kh)*ks+x+kh];if(wt<=0)continue;var k=(Math.Clamp(j+y,0,bh-1)*bw+Math.Clamp(i+x,0,bw-1))*4;r+=half[k]*wt;g+=half[k+1]*wt;b+=half[k+2]*wt;ws+=wt;}
   var o=(j*bw+i)*4;blob[o]=1f-MathF.Exp(-BlobGain*r/ws);blob[o+1]=1f-MathF.Exp(-BlobGain*g/ws);blob[o+2]=1f-MathF.Exp(-BlobGain*b/ws);blob[o+3]=1;}});
  // 4. ghosts and halo at work resolution
  var ghosts=Ghosts();var count=s.FlareGhosts;var haloGain=(float)s.FlareHalo;var ghost=new float[qw*qh*4];
  Parallel.For(0,qh,j=>{for(var i=0;i<qw;i++){
   var u=(i+.5f)/qw;var v=(j+.5f)/qh;float r=0,g=0,b=0;
   float Blob(float bu,float bv,int c){Span<float> q=stackalloc float[4];Bilinear(blob,bw,bh,bu,bv,q);return q[c]*Border2(bu,bv,aspect);}
   for(var k=0;k<count;k++){var gk=ghosts[k];var su=.5f+(u-.5f)/gk.Scale;var sv=.5f+(v-.5f)/gk.Scale;var dx=(su-.5f)*aspect;var dy=sv-.5f;var fade=1f-.7f*Smooth(.4f,1.1f,MathF.Sqrt(dx*dx+dy*dy));
    r+=Blob(.5f+(su-.5f)*(1f+gk.Fringe),.5f+(sv-.5f)*(1f+gk.Fringe),0)*gk.R*fade;g+=Blob(su,sv,1)*gk.G*fade;b+=Blob(.5f+(su-.5f)*(1f-gk.Fringe),.5f+(sv-.5f)*(1f-gk.Fringe),2)*gk.B*fade;}
   if(haloGain>0){var hx=(u-.5f)*aspect;var hy=v-.5f;var radius=MathF.Sqrt(hx*hx+hy*hy);var blobs=2f*MathF.PI*radius/(2f*GhostRadius*aspect);
    for(var c=0;c<3;c++){var rr=radius*(1f+(1-c)*HaloFringe);float sum=0;foreach(var d in HaloDirections)sum+=Blob(.5f+d.X*rr/aspect,.5f+d.Y*rr,c);var h=sum/HaloTaps*blobs*HaloGain*haloGain;if(c==0)r+=h;else if(c==1)g+=h;else b+=h;}}
   var o=(j*qw+i)*4;ghost[o]=r;ghost[o+1]=g;ghost[o+2]=b;ghost[o+3]=1;}});
  // 5. streak: vertical pre-filter, then the line integral along the row
  var streak=new float[qw*qh*4];
  if(s.FlareStreak>0)
  {
   var pre=new float[qw*qh*4];var filter=StreakPrefilter(s.FlareStreakThickness);
   Parallel.For(0,qh,j=>{Span<float> t=stackalloc float[4];for(var i=0;i<qw;i++){float r=0,g=0,b=0;for(var k=0;k<filter.Offsets.Length;k++){Bilinear(source,qw,qh,(i+.5f)/qw,(j+.5f+filter.Offsets[k])/qh,t);r+=t[0]*filter.Weights[k];g+=t[1]*filter.Weights[k];b+=t[2]*filter.Weights[k];}var o=(j*qw+i)*4;pre[o]=r;pre[o+1]=g;pre[o+2]=b;pre[o+3]=1;}});
   var weights=StreakWeights(qw,s.FlareStreakLength);var tint=StreakTints[s.FlareStreakTint];var gain=(float)s.FlareStreak;
   Parallel.For(0,qh,j=>{for(var i=0;i<qw;i++){float r=0,g=0,b=0;for(var x=0;x<qw;x++){var w=weights[Math.Abs(x-i)];if(w==0)continue;var k=(j*qw+x)*4;r+=pre[k]*w;g+=pre[k+1]*w;b+=pre[k+2]*w;}
    var l=Luma(r,g,b)*1.7f;r+=(tint.R*l-r)*.85f;g+=(tint.G*l-g)*.85f;b+=(tint.B*l-b)*.85f;var o=(j*qw+i)*4;streak[o]=(1f-MathF.Exp(-StreakGain*r))*gain;streak[o+1]=(1f-MathF.Exp(-StreakGain*g))*gain;streak[o+2]=(1f-MathF.Exp(-StreakGain*b))*gain;streak[o+3]=1;}});
  }
  // 6. budget: full while little of the frame is near white; a visible sun keeps it
  float area=0;Span<float> q=stackalloc float[4];for(var y=0;y<16;y++)for(var x=0;x<16;x++){Bilinear(bright,qw,qh,(x+.5f)/16f,(y+.5f)/16f,q);area+=Smooth(BudgetLo,BudgetHi,q[3]);}area/=256f;
  var budget=MathF.Pow(Math.Clamp(BudgetArea/Math.Max(area,1e-9f),0f,1f),BudgetPow);if(sun is {Visibility:>0} visible&&sunStrength>0)budget=Math.Max(budget,visible.Visibility);
  return new(qw,qh,ghost,streak,s.ClassicFlare?1f:budget,bright,source);
 }
 // Screen blend of the saturated flare onto a display-space colour.
 internal static (float R,float G,float B) Composite(Maps maps,float u,float v,float r,float g,float b,CompositionSettings s,Span<float> scratch)
 {
  var tint=Tints[s.FlareTint];var gain=CompositeGain(s)*maps.Budget;
  Bilinear(maps.Ghost,maps.WorkWidth,maps.WorkHeight,u,v,scratch);float gr=scratch[0]*tint.R,gg=scratch[1]*tint.G,gb=scratch[2]*tint.B;
  Bilinear(maps.Streak,maps.WorkWidth,maps.WorkHeight,u,v,scratch);
  var fr=1f-MathF.Exp(-Math.Max((gr+scratch[0])*gain,0f));var fg=1f-MathF.Exp(-Math.Max((gg+scratch[1])*gain,0f));var fb=1f-MathF.Exp(-Math.Max((gb+scratch[2])*gain,0f));
  return(1f-(1f-r)*(1f-fr),1f-(1f-g)*(1f-fg),1f-(1f-b)*(1f-fb));
 }
}
