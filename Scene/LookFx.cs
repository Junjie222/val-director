using System.Windows.Media.Media3D;

namespace ValorantMvm;

// Per-frame inputs of the look that are not settings: the grain frame key (replay time), the metered auto-exposure value and the sun on
// screen. The same values drive the GPU composition (GpuLookFx.cs) and the CPU resolve of traced frames (CompositionProcessor), so both
// produce the same picture.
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
// plus compensation, is approached as a first-order lag that never runs faster than the set number of stops per second.
static class AutoExposureMath
{
 internal const int GridWidth=64,GridHeight=36;internal const double Key=.18,MinEv=-4,MaxEv=4,LowPercentile=.1,HighPercentile=.9;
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
 // One adaptation step in stops. The gap to the target closes as a first-order lag with rate `speed` per second, exact for any
 // frame length, and the step is capped at `speed` stops per second: a large change runs at the set speed, and from about one
 // stop away the exposure eases in. The result never overshoots.
 internal static double Adapt(double current,double target,double seconds,double speed)
 {
  if(!(seconds>0)||!(speed>0)||!double.IsFinite(current))return target;var gap=target-current;
  var move=Math.Min(Math.Abs(gap)*(1-Math.Exp(-seconds*speed)),seconds*speed);return current+Math.CopySign(move,gap);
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

// Lens flare. A source is light above the threshold that is brighter than everything on a ring close around it and than the
// average of a ring further out, so a lamp, a muzzle flash or a glint counts and a bright wall, its edge or the sky does not; the sun is added from its projected direction with its measured
// visibility. Sources are imaged through a seven-blade aperture. That image is repeated along the axis through the frame centre
// as ghosts (each smaller in gain, further out and tinted by its own dispersion), read back toward the centre as a halo, and
// spread along the row as an anamorphic streak. A limiter lowers the whole flare as the average frame gets bright, and the
// result is screen-blended in display space. All work happens on a map of at most 480 texels across, so a supersampled raster
// export and a traced frame of the same output size give the same flare. The GPU passes (GpuLookFx.cs) run these same formulas
// on identical precomputed tables.
static class LensFlareMath
{
 internal const int MaxGhosts=8,MaxWork=480,HaloTaps=64,Blades=7,MaxPrefilterTaps=65;
 internal const float ClassicSourceGain=3f;
 internal static readonly string[] Models=["Current","Classic (legacy)"];
 // Sources: the two ring radii (fractions of the frame height) a light is compared against, how much brighter it has to be than
 // the brightest point of the near ring and than the mean of the far ring, the brightness a source needs, the frame-edge fade
 // and the sun's size.
 internal const float NearRadius=.035f,FarRadius=.11f,NearContrast=.35f,FarContrast=.5f,LitLow=.05f,LitSpan=.2f,EdgeWidth=.06f,SunRadius=.010f;
 // The aperture image and the ghosts made from it.
 internal const float GhostRadius=.035f,BladeRoundness=.25f,BlobGain=40f,GhostFirst=.3f,GhostSpread=1.28f,GhostGain=1.1f,GhostFalloff=.82f,GhostFringe=.010f,GhostFringeStep=.004f,GhostTintShare=.35f,GhostVignette=3f;
 // Halo, streak, limiter and the fade toward a threshold of 1.
 internal const float HaloRadius=.42f,HaloFringe=.03f,HaloGain=.3f,StreakGain=220f,StreakCore=.16f,StreakReach=.9f,StreakOwn=.2f,StreakTinted=1.12f,BudgetHigh=.6f,BudgetLow=.3f,BudgetFloor=.2f,FadeSpan=.15f;
 // Ghost k sits on the far side of the centre for even k and the near side for odd k, each GhostSpread times further out.
 internal static readonly float[] GhostScales=[..Enumerable.Range(0,MaxGhosts).Select(k=>(k%2==0?-1f:1f)*GhostFirst*MathF.Pow(GhostSpread,k))];
 internal static readonly (string Name,float R,float G,float B)[] Tints=[("Tungsten",1f,.84f,.70f),("Neutral",1,1,1),("Honey",1,.76f,.36f),("Daylight",.74f,.84f,1),("Mint",.52f,.90f,.80f),("Blush",1,.68f,.78f),("Lilac",.78f,.68f,1),("Copper",1,.56f,.38f)];
 internal static readonly (string Name,float R,float G,float B)[] StreakTints=[("Ice",.38f,.60f,1),("Aqua",.38f,.92f,1),("Neutral",1,1,1),("Honey",1,.70f,.32f),("Scarlet",1,.36f,.36f),("Orchid",1,.40f,.84f)];
 // A black neighbourhood has a == b; treat that interval as a step (0/0 would poison every later map).
 internal static float Smooth(float a,float b,float x){if(a==b)return x<a?0f:1f;var t=Math.Clamp((x-a)/(b-a),0f,1f);return t*t*(3f-2f*t);}
 internal static float Luma(float r,float g,float b)=>.2126f*r+.7152f*g+.0722f*b;
 internal static float Ramp(float x)=>Math.Clamp(x,0f,1f);
 // The share of a pixel's light that lies above the threshold: 0 at the threshold, 1 at display white.
 internal static float Gate(float lum,float threshold)=>Ramp((lum-threshold)/((1f-threshold)*Math.Max(lum,1e-4f)+1e-4f));
 internal static (int Width,int Height) WorkSize(int width,int height){var w=Math.Clamp((width+3)/4,1,MaxWork);return(w,Math.Max(1,(int)Math.Round((double)w*height/width)));}
 internal static (int Width,int Height) BlobSize((int Width,int Height) work)=>(Math.Max(1,(work.Width+1)/2),Math.Max(1,(work.Height+1)/2));
 internal static float ThresholdFade(double threshold)=>Ramp((1f-(float)threshold)/FadeSpan);
 internal static float CompositeGain(CompositionSettings s)=>(float)s.FlareIntensity*(s.ClassicFlare?1f:ThresholdFade(s.FlareThreshold));
 // Per-ghost constants (scale, chromatic split, tint x gain), identical on both paths. The tint is a cosine band per channel
 // that walks round the spectrum from ghost to ghost, mixed into white by GhostTintShare.
 internal static (float Scale,float Fringe,float R,float G,float B)[] Ghosts()=>[..Enumerable.Range(0,MaxGhosts).Select(k=>
 {
  var gain=GhostGain*MathF.Pow(GhostFalloff,k);float Band(int channel)=>(1f-GhostTintShare+GhostTintShare*(.5f+.5f*MathF.Cos(2f*MathF.PI*(.1f+.21f*k+channel/3f))))*gain;
  return(GhostScales[k],GhostFringe+GhostFringeStep*k,Band(0),Band(1),Band(2));
 })];
 internal static readonly (float X,float Y)[] HaloDirections=[..Enumerable.Range(0,HaloTaps).Select(j=>{var a=(j+.5)*(2*Math.PI/HaloTaps);return((float)Math.Cos(a),(float)Math.Sin(a));})];
 // The aperture: a regular polygon of Blades sides with one corner up, its edges bowed toward a circle by BladeRoundness, radius
 // GhostRadius of the frame width on the blob map, anti-aliased over one texel.
 internal static (int Half,float[] Weights) BlobKernel((int Width,int Height) blob)
 {
  var radius=GhostRadius*blob.Width;var half=(int)MathF.Ceiling(radius)+1;var size=2*half+1;var weights=new float[size*size];var side=2*Math.PI/Blades;
  for(var y=-half;y<=half;y++)for(var x=-half;x<=half;x++)
  {
   var turn=Math.Atan2(y,x)+Math.PI/2;var within=turn-side*Math.Floor(turn/side)-side/2;var polygon=Math.Cos(side/2)/Math.Cos(within);
   var rim=(polygon+(1-polygon)*BladeRoundness)*radius;weights[(y+half)*size+x+half]=(float)Math.Clamp(rim-Math.Sqrt(x*x+y*y)+.5,0,1);
  }
  return(half,weights);
 }
 // Streak line weights by texel distance along the row: a narrow bright core with a long tail (1/(1+(u/core)^2)) that reaches
 // zero at the end of the streak.
 internal static float[] StreakWeights(int workWidth,double streakLength)
 {
  var reach=(float)(streakLength*StreakReach);var weights=new float[workWidth];
  for(var d=0;d<workWidth;d++){var u=d/(float)workWidth/reach;var core=u/StreakCore;var taper=1f-u*u;weights[d]=u>=1?0:taper*taper/(1f+core*core)/workWidth;}
  return weights;
 }
 internal static readonly float[] PrefilterOffsets=[..Enumerable.Range(-4,9).Select(y=>y*.5f)];
 internal static readonly float[] PrefilterWeights=Normalize([..Enumerable.Range(-4,9).Select(y=>MathF.Exp(-y*y/11.52f))]);
 // The streak's height: a Gaussian across the rows, half a texel between taps. Thicker streaks add taps at the same spacing.
 internal static (float[] Offsets,float[] Weights) StreakPrefilter(double thickness)
 {
  if(thickness==1)return(PrefilterOffsets,PrefilterWeights);
  var half=(int)Math.Ceiling(4*thickness);var sigma=(float)thickness;
  return([..Enumerable.Range(-half,2*half+1).Select(y=>y*.5f)],Normalize([..Enumerable.Range(-half,2*half+1).Select(y=>MathF.Exp(-y*y/(11.52f*sigma*sigma)))]));
 }
 static float[] Normalize(float[] w){var s=w.Sum();return [..w.Select(v=>v/s)];}
 // Fades to nothing over EdgeWidth of the frame at every edge, so a source or ghost never ends on a hard line.
 internal static float Edge(float u,float v,float aspect){var a=Ramp(Math.Min(u,1-u)*aspect/EdgeWidth);var b=Ramp(Math.Min(v,1-v)/EdgeWidth);return a*a*b*b;}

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
  // 1. bright: per work texel, the light above the threshold and the plain mean luminance
  var bright=new float[qw*qh*4];
  Parallel.For(0,qh,j=>{var (y0,y1)=AutoExposureMath.Cell(j,qh,height);for(var i=0;i<qw;i++){var (x0,x1)=AutoExposureMath.Cell(i,qw,width);float r=0,g=0,b=0,l=0;
   for(var y=y0;y<y1;y++)for(var x=x0;x<x1;x++){var c=grade(x,y);if(s.ClassicFlare)c=(c.R*ClassicSourceGain,c.G*ClassicSourceGain,c.B*ClassicSourceGain);var lum=Luma(c.R,c.G,c.B);var gate=Gate(lum,threshold);if(white>0)gate*=WhiteWorldGate(white,raw!(x,y));r+=c.R*gate;g+=c.G*gate;b+=c.B*gate;l+=lum;}
   var n=(float)((y1-y0)*(x1-x0));var k=(j*qw+i)*4;bright[k]=r/n;bright[k+1]=g/n;bright[k+2]=b/n;bright[k+3]=l/n;}});
  // 2. source: light brighter than every point of a near ring and than the mean of a far ring, faded at the frame edge; plus the sun
  var source=new float[qw*qh*4];var nearR=NearRadius*qh;var farR=FarRadius*qh;var sunStrength=(float)s.FlareSun;
  Parallel.For(0,qh,j=>{Span<float> t=stackalloc float[4];for(var i=0;i<qw;i++){
   var o=(j*qw+i)*4;var own=bright[o+3];var u=(i+.5f)/qw;var v=(j+.5f)/qh;float nearPeak=0,farMean=0;
   for(var k=0;k<16;k++){var a=(k+.5f)*(2f*MathF.PI/16f);var ca=MathF.Cos(a);var sa=MathF.Sin(a);Bilinear(bright,qw,qh,u+ca*nearR/qw,v+sa*nearR/qh,t);nearPeak=Math.Max(nearPeak,t[3]);Bilinear(bright,qw,qh,u+ca*farR/qw,v+sa*farR/qh,t);farMean+=t[3];}
   var centre=Math.Max(own,1e-4f);var compact=Ramp((own-nearPeak)/(centre*NearContrast));var alone=Ramp((own-farMean/16f)/(centre*FarContrast));var lit=Ramp((Luma(bright[o],bright[o+1],bright[o+2])-LitLow)/LitSpan);var keep=compact*alone*lit*Edge(u,v,aspect);
   float sr=bright[o]*keep,sg=bright[o+1]*keep,sb=bright[o+2]*keep;
   if(sun is {Visibility:>0} sv&&sunStrength>0){var dx=(u-sv.U)*aspect;var dy=v-sv.V;var disc=MathF.Exp(-(dx*dx+dy*dy)/(2f*SunRadius*SunRadius))*sv.Visibility*sunStrength;sr+=disc;sg+=.95f*disc;sb+=.88f*disc;}
   source[o]=sr;source[o+1]=sg;source[o+2]=sb;source[o+3]=1;}});
  // 3. blob: the half-resolution source imaged through the aperture, compressed so a strong source cannot run away
  var (bw,bh)=BlobSize((qw,qh));var half=new float[bw*bh*4];
  for(var j=0;j<bh;j++)for(var i=0;i<bw;i++){float r=0,g=0,b=0;for(var y=0;y<2;y++)for(var x=0;x<2;x++){var k=(Math.Min(2*j+y,qh-1)*qw+Math.Min(2*i+x,qw-1))*4;r+=source[k];g+=source[k+1];b+=source[k+2];}var o=(j*bw+i)*4;half[o]=r*.25f;half[o+1]=g*.25f;half[o+2]=b*.25f;half[o+3]=1;}
  var (kh,kw)=BlobKernel((bw,bh));var ks=2*kh+1;var blob=new float[bw*bh*4];
  Parallel.For(0,bh,j=>{for(var i=0;i<bw;i++){float r=0,g=0,b=0,ws=0;for(var y=-kh;y<=kh;y++)for(var x=-kh;x<=kh;x++){var wt=kw[(y+kh)*ks+x+kh];if(wt<=0)continue;var k=(Math.Clamp(j+y,0,bh-1)*bw+Math.Clamp(i+x,0,bw-1))*4;r+=half[k]*wt;g+=half[k+1]*wt;b+=half[k+2]*wt;ws+=wt;}
   var o=(j*bw+i)*4;float mr=BlobGain*r/ws,mg=BlobGain*g/ws,mb=BlobGain*b/ws;blob[o]=mr/(1f+mr);blob[o+1]=mg/(1f+mg);blob[o+2]=mb/(1f+mb);blob[o+3]=1;}});
  // 4. ghosts and halo at work resolution
  var ghosts=Ghosts();var count=s.FlareGhosts;var haloGain=(float)s.FlareHalo;var ghost=new float[qw*qh*4];
  Parallel.For(0,qh,j=>{for(var i=0;i<qw;i++){
   var u=(i+.5f)/qw;var v=(j+.5f)/qh;float r=0,g=0,b=0;
   float Blob(float bu,float bv,int c){Span<float> q=stackalloc float[4];Bilinear(blob,bw,bh,bu,bv,q);return q[c]*Edge(bu,bv,aspect);}
   for(var k=0;k<count;k++){var gk=ghosts[k];var su=.5f+(u-.5f)/gk.Scale;var sv=.5f+(v-.5f)/gk.Scale;var dx=(su-.5f)*aspect;var dy=sv-.5f;var fade=1f/(1f+GhostVignette*(dx*dx+dy*dy));
    r+=Blob(.5f+(su-.5f)*(1f+gk.Fringe),.5f+(sv-.5f)*(1f+gk.Fringe),0)*gk.R*fade;g+=Blob(su,sv,1)*gk.G*fade;b+=Blob(.5f+(su-.5f)*(1f-gk.Fringe),.5f+(sv-.5f)*(1f-gk.Fringe),2)*gk.B*fade;}
   if(haloGain>0)
   {
    // The halo reads the aperture image a fixed distance toward the frame centre, a little further for red than for blue.
    var cx=(.5f-u)*aspect;var cy=.5f-v;var length=Math.Max(MathF.Sqrt(cx*cx+cy*cy),1e-5f);var hx=cx/length;var hy=cy/length;
    for(var c=0;c<3;c++){var reach=HaloRadius*(1f+(1-c)*HaloFringe);var h=Blob(u+hx*reach/aspect,v+hy*reach,c)*HaloGain*haloGain;if(c==0)r+=h;else if(c==1)g+=h;else b+=h;}
   }
   var o=(j*qw+i)*4;ghost[o]=r;ghost[o+1]=g;ghost[o+2]=b;ghost[o+3]=1;}});
  // 5. streak: a Gaussian across the rows, then the line integral along the row
  var streak=new float[qw*qh*4];
  if(s.FlareStreak>0)
  {
   var pre=new float[qw*qh*4];var filter=StreakPrefilter(s.FlareStreakThickness);
   Parallel.For(0,qh,j=>{Span<float> t=stackalloc float[4];for(var i=0;i<qw;i++){float r=0,g=0,b=0;for(var k=0;k<filter.Offsets.Length;k++){Bilinear(source,qw,qh,(i+.5f)/qw,(j+.5f+filter.Offsets[k])/qh,t);r+=t[0]*filter.Weights[k];g+=t[1]*filter.Weights[k];b+=t[2]*filter.Weights[k];}var o=(j*qw+i)*4;pre[o]=r;pre[o+1]=g;pre[o+2]=b;pre[o+3]=1;}});
   var weights=StreakWeights(qw,s.FlareStreakLength);var tint=StreakTints[s.FlareStreakTint];var gain=(float)s.FlareStreak;
   Parallel.For(0,qh,j=>{for(var i=0;i<qw;i++){float r=0,g=0,b=0;for(var x=0;x<qw;x++){var w=weights[Math.Abs(x-i)];if(w==0)continue;var k=(j*qw+x)*4;r+=pre[k]*w;g+=pre[k+1]*w;b+=pre[k+2]*w;}
    var l=Luma(r,g,b);float tr=StreakGain*(r*StreakOwn+tint.R*l*StreakTinted),tg=StreakGain*(g*StreakOwn+tint.G*l*StreakTinted),tb=StreakGain*(b*StreakOwn+tint.B*l*StreakTinted);
    var o=(j*qw+i)*4;streak[o]=tr/(1f+tr)*gain;streak[o+1]=tg/(1f+tg)*gain;streak[o+2]=tb/(1f+tb)*gain;streak[o+3]=1;}});
  }
  // 6. limiter: the flare is full in a dark frame and falls to BudgetFloor as the average of the frame gets bright; a visible sun keeps it
  float mean=0;Span<float> q=stackalloc float[4];for(var y=0;y<8;y++)for(var x=0;x<8;x++){Bilinear(bright,qw,qh,(x+.5f)/8f,(y+.5f)/8f,q);mean+=q[3];}mean/=64f;
  var budget=Math.Clamp((BudgetHigh-mean)/(BudgetHigh-BudgetLow),BudgetFloor,1f);if(sun is {Visibility:>0} visible&&sunStrength>0)budget=Math.Max(budget,visible.Visibility);
  return new(qw,qh,ghost,streak,s.ClassicFlare?1f:budget,bright,source);
 }
 // Screen blend of the compressed flare onto a display-space colour.
 internal static (float R,float G,float B) Composite(Maps maps,float u,float v,float r,float g,float b,CompositionSettings s,Span<float> scratch)
 {
  var tint=Tints[s.FlareTint];var gain=CompositeGain(s)*maps.Budget;
  Bilinear(maps.Ghost,maps.WorkWidth,maps.WorkHeight,u,v,scratch);float gr=scratch[0]*tint.R,gg=scratch[1]*tint.G,gb=scratch[2]*tint.B;
  Bilinear(maps.Streak,maps.WorkWidth,maps.WorkHeight,u,v,scratch);
  float xr=Math.Max((gr+scratch[0])*gain,0f),xg=Math.Max((gg+scratch[1])*gain,0f),xb=Math.Max((gb+scratch[2])*gain,0f);float fr=xr/(1f+xr),fg=xg/(1f+xg),fb=xb/(1f+xb);
  return(1f-(1f-r)*(1f-fr),1f-(1f-g)*(1f-fg),1f-(1f-b)*(1f-fb));
 }
}
