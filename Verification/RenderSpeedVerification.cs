using System.Text.Json;
namespace ValorantMvm;
// --verify-render-speed <new.json>: CPU only. The Render dialog's per-frame estimate against a measured Haven shot (500725 ms,
// 1920x1080, RTX 5060): warm frames took 29.3 s at 512 samples, 17.4 s at 256 Low-noise and 25.3 s at 384
// Low-noise. Calibration metrics below are copied from those runs: the cold 512 still (abl-user.json, scene build in PrepareMs) and the
// second 256 Low-noise bench frame (r2-lownoise-256.png.bench.json). Also the sunbeam visibility map's coverage and hatches.
static class RenderSpeedVerification
{
 static GpuWorldRenderer.TracePerformance Metrics(int samples,double prepareMs,double dynamicMs,double samplingMs,double gpuMs,double resolveMs,long pixelSamples,long converged,bool lowNoise,double oneTimeMs,bool interactive=false,bool adaptive=true)
  =>new(1920,1080,samples,samples*6,samples,prepareMs,dynamicMs,samplingMs,gpuMs,samplingMs*.9,resolveMs,true,0,true,0,0,1,0,new(adaptive,.02,16,samples,pixelSamples,pixelSamples/(1920d*1080),32,samples,converged,1920L*1080),false,true,true){LowNoise=lowNoise,OneTimeMs=oneTimeMs,Interactive=interactive};
 public static void Run(string output)
 {
  if(File.Exists(output)||Directory.Exists(output))throw new IOException("Output must be new.");
  var passed=new List<string>();var values=new Dictionary<string,double>();void Check(bool ok,string name){if(!ok)throw new InvalidOperationException("Check failed: "+name);passed.Add(name);}
  bool Near(double value,double truth,string key){values[key]=value;return Math.Abs(value/truth-1)<=.10;}
  var cold=Metrics(512,7249.5901,454.3217,15196.1693,28125.6666,72.6659,989866912,233557,false,7240.0526);
  var warmLow=Metrics(256,.0486,465.1613,8722.7126,16307.1504,61.1502,510962360,180171,true,0);
  var cn=RenderTimeEstimate.FromMetrics(cold);var wn=RenderTimeEstimate.FromMetrics(warmLow);Check(cn is not null&&wn is not null,"Export-path metrics calibrate the estimate");var c=cn!;var w=wn!;
  Check(Near(c.SecondsFor(1920,1080,512,false,true),29.3,"cold512->512"),"A cold 512-sample still predicts the measured 29.3 s warm frame within 10%");
  Check(Near(c.SecondsFor(1920,1080,256,true,true),17.4,"cold512->256LN"),"It predicts 256 Low-noise samples (17.4 s) within 10%");
  Check(Near(c.SecondsFor(1920,1080,384,true,true),25.3,"cold512->384LN"),"It predicts 384 Low-noise samples (25.3 s) within 10%");
  Check(Near(w.SecondsFor(1920,1080,512,false,true),29.3,"warm256LN->512"),"A warm 256 Low-noise frame predicts 512 samples within 10%");
  Check(Near(w.SecondsFor(1920,1080,256,true,true),17.4,"warm256LN->256LN"),"A warm frame predicts its own budget within 10%");
  Check(Math.Abs(c.OneTimeSeconds-7.2400526)<1e-6&&c.PrepareSeconds<.05,"The scene build is one-time preparation, not per-frame cost");
  Check(Math.Abs(c.SecondsFor(1920,1080,256,true,true)/w.SecondsFor(1920,1080,256,true,true)-1)<.05,"Cold and warm calibrations agree within 5%");
  Check(c.ExpectedMeanSamples(512,true)<512&&Math.Abs(c.ExpectedMeanSamples(512,true)-c.MeanSamplesPerPixel)<1e-6,"At its own budget the adaptive mean is the measured mean");
  Check(c.ExpectedMeanSamples(256,false)==256&&c.ExpectedMeanSamples(1024,true)<=1024&&c.ExpectedMeanSamples(1024,true)>c.ExpectedMeanSamples(512,true),"Fixed sampling pays the whole budget; adaptive grows with it");
  var fixedCal=RenderTimeEstimate.FromMetrics(Metrics(64,.05,10,800,1000,5,1920L*1080*64,0,false,0,adaptive:false))!;Check(fixedCal.ExpectedMeanSamples(256,true)==256,"A fixed-sampling calibration never assumes adaptive savings");
  Check(Math.Abs(c.SecondsFor(1920,1080,512,true,true)/c.SecondsFor(1920,1080,512,false,true)-RenderTimeEstimate.LowNoiseSampleCost)<.02,"Low-noise samples cost the measured extra per sample");
  Check(RenderTimeEstimate.FromMetrics(Metrics(16,.05,10,800,1000,5,1920L*1080*16,0,false,0,interactive:true)) is null,"A Rendered-viewport trace never calibrates the estimate");
  Check(RenderSpeedGuide.Expected(1920,1080,256,true,c).Contains(RenderSettings.Duration(c.SecondsFor(1920,1080,256,true,true)),StringComparison.Ordinal),"The samples row shows the Low-noise estimate");
  // MVM_RENDER_ESTIMATE_OFF=1 = previous estimate (cold preparation on every frame, whole budget at the cold frame's cost per sample).
  Environment.SetEnvironmentVariable("MVM_RENDER_ESTIMATE_OFF","1");
  try{var old=RenderTimeEstimate.FromMetrics(cold)!;values["legacy512"]=old.SecondsFor(1920,1080,512,false,true);Check(Math.Abs(old.SecondsFor(1920,1080,512,false,true)-(7.2495901+.4543217+.0726659+28.1256666*512*1920*1080/989866912d))<1e-6,"The hatch restores the previous estimate");
   Check(RenderTimeEstimate.FromMetrics(Metrics(16,.05,10,800,1000,5,1920L*1080*16,0,false,0,interactive:true)) is not null,"The hatch restores calibration from any trace");}
  finally{Environment.SetEnvironmentVariable("MVM_RENDER_ESTIMATE_OFF",null);}
  // Sunbeam map: four nested square grids (ratio 3) whose outer one holds every scattering point (beam range plus lens), started sunward
  // of the whole world box; MVM_TRACE_SHAFT_MAP_OFF=1, tinted-glass shadows, the live viewport and the stack traversals keep the exact ray.
  var r=GpuWorldRenderer.ShaftMapRadii(8600,3);Check(r.Length==4&&r[3]>=8603&&Math.Abs(r[2]*3-r[3])<1e-3&&Math.Abs(r[1]*3-r[2])<1e-3&&Math.Abs(r[0]*3-r[1])<1e-3,"Four nested cascades cover the beam range and lens");
  var lo=new System.Numerics.Vector3(-535404.8f,-134441.5f,-52100.9f);var hi=new System.Numerics.Vector3(557962.6f,554182.6f,252245.9f);var eye=new System.Numerics.Vector3(3977f,4477f,1781f);var ls=System.Numerics.Vector3.Normalize(new(-.7f,-.6f,.33f));
  var start=GpuWorldRenderer.ShaftMapStart(lo,hi,eye,ls,r[3]);var corners=Enumerable.Range(0,8).Select(i=>new System.Numerics.Vector3((i&1)!=0?hi.X:lo.X,(i&2)!=0?hi.Y:lo.Y,(i&4)!=0?hi.Z:lo.Z));
  Check(corners.All(k=>System.Numerics.Vector3.Dot(k-eye,ls)<start)&&start>r[3],"Map rays start sunward of every world corner and covered point");
  Check(GpuWorldRenderer.ShaftMapWanted(true,false,false,true,true)&&!GpuWorldRenderer.ShaftMapWanted(false,false,false,true,true)&&!GpuWorldRenderer.ShaftMapWanted(true,true,false,true,true)&&!GpuWorldRenderer.ShaftMapWanted(true,false,true,true,true)&&!GpuWorldRenderer.ShaftMapWanted(true,false,false,false,true)&&!GpuWorldRenderer.ShaftMapWanted(true,false,false,true,false),"Only exports with sunbeams, no glass shadows and the register traversal use the map");
  Environment.SetEnvironmentVariable("MVM_TRACE_SHAFT_MAP_OFF","1");try{Check(!GpuWorldRenderer.ShaftMapWanted(true,false,false,true,true),"MVM_TRACE_SHAFT_MAP_OFF=1 keeps the exact ray");}finally{Environment.SetEnvironmentVariable("MVM_TRACE_SHAFT_MAP_OFF",null);}
  var src=GpuWorldRenderer.TraceSourceForChecks;
  Check(System.Text.RegularExpressions.Regex.Matches(src,@"shaftSun\(x,Ls\)").Count==2&&!src.Contains("phase*uSunRadiance*transmit(x,Ls,1e30)",StringComparison.Ordinal),"Both scattering sites read sun visibility through the map");
  File.WriteAllText(output,JsonSerializer.Serialize(new{Passed=true,Checks=passed,Values=values},new JsonSerializerOptions{WriteIndented=true}));
 }
}
