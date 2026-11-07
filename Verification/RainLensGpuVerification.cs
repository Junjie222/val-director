using System.Text.Json;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
namespace ValorantMvm;

// RunGpuAsync (offscreen GPU): rain on the lens on Haven in the rain, in Fast raster exports, path-traced frames and the Lit viewport. Fast
// and traced frames must equal the CPU pass applied to the same frame without drops (the pass is the last step on the output grid); the
// viewport's GLSL pass must match the CPU pass; MVM_RAIN_LENS_OFF=1 must give the frame without drops; keying the rain off mid-shot must dry
// the lens over a few seconds. Every frame is saved for review. --verify-rain-lens-gpu <replay.vrf> <new-dir>
static partial class RainLensVerification
{
 static string Sha(byte[] p)=>Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(p));
 static (int Within,int Worst,double Mean) Compare(byte[] a,byte[] b,int tolerance)
 {
  int within=0,worst=0;double sum=0;for(var i=0;i<a.Length;i+=4){var d=Math.Max(Math.Abs(a[i]-b[i]),Math.Max(Math.Abs(a[i+1]-b[i+1]),Math.Abs(a[i+2]-b[i+2])));worst=Math.Max(worst,d);sum+=d;if(d<=tolerance)within++;}
  return(within,worst,sum/(a.Length/4));
 }
 internal static async Task RunGpuAsync(string replay,string root)
 {
  root=Path.GetFullPath(root);if(Directory.Exists(root)||File.Exists(root))throw new IOException("Verification output must be new.");Directory.CreateDirectory(root);
  if(!NativePlacement.Available)throw new InvalidOperationException("Set MVM_OFFSCREEN=1.");Environment.SetEnvironmentVariable("MVM_GL_46","1");Environment.SetEnvironmentVariable("MVM_RAIN_LENS_OFF",null);
  var checks=new List<string>();void Check(bool ok,string name){if(!ok)throw new InvalidDataException(name);checks.Add(name);}
  var pack=ReplayPacks.ForSha(ProjectSession.Hash(replay))??throw new InvalidDataException("Unknown replay.");ReplayPacks.Activate(pack);
  var map=ReplayPacks.MapFor(pack)??throw new InvalidDataException("Replay has no map pack.");var clip=ReplayClip.MatchOnly(map,replay);var scene=await ReplayViewerLauncher.LoadMapSceneAsync(map);WorldRays.Bind(scene);
  const long ms=1091069;var camera=new CameraPose(-229.6,3984.8,298.5,270,-12,0,70);ReplayFrame At(long t)=>clip.SeekWorld(t) with{Camera=camera,FirstPersonWeapon=false};var frame=At(ms);
  var gpu=new GpuReplayViewport(scene);var viewer=new Window{Content=gpu,ShowActivated=false,ShowInTaskbar=false,WindowStartupLocation=WindowStartupLocation.Manual,Left=NativePlacement.Left,Top=NativePlacement.Top,Width=960,Height=540};
  gpu.SetReplayFrame(frame);viewer.Show();for(var tries=0;tries<200&&gpu.RenderCallbacks<2;tries++)await Task.Delay(50);
  var frames=new Dictionary<string,string>();var stats=new Dictionary<string,object>();
  void Save(string name,byte[] pixels,int w,int h){frames[name]=Sha(pixels);var bitmap=BitmapSource.Create(w,h,96,96,PixelFormats.Bgra32,null,pixels,w*4);var encoder=new PngBitmapEncoder();encoder.Frames.Add(BitmapFrame.Create(bitmap));NativeStage.WriteAtomicFile(Path.Combine(root,name+".png"),encoder.Save);}
  static void Hatch(bool on)=>Environment.SetEnvironmentVariable("MVM_RAIN_LENS_OFF",on?"1":null);
  var savedKeys=RenderSettings.SceneKeys;var savedComposition=RenderSettings.CaptureComposition();
  var rain=AtmosphereModel.WeatherLook(new CompositionSettings{AdaptiveSampling=false},1);var lens=rain with{RainLens=true,RainLensAmount=.8};
  try
  {
   RenderSettings.Quality=0;RenderSettings.SceneKeys=SceneKeyAnimation.Empty;
   async Task<byte[]> Fast(string name,CompositionSettings c,ReplayFrame f,int w=960,int h=540){var p=await gpu.CaptureExportFrameAsync(f,w,h,CancellationToken.None,false,null,c).WaitAsync(TimeSpan.FromMinutes(5));Save(name,p,w,h);return p;}
   async Task<byte[]> Traced(string name,CompositionSettings c,int w=480,int h=270,int spp=16){var p=await gpu.CapturePathTracedFrameAsync(frame,w,h,spp,null,false,c).WaitAsync(TimeSpan.FromMinutes(10));Save(name,p,w,h);return p;}
   async Task<(byte[] P,int W,int H)> Lit(string name,CompositionSettings c){RenderSettings.Composition=c;gpu.SetReplayFrame(frame);await gpu.CaptureGpuPixelsAsync();var r=await gpu.CaptureGpuPixelsAsync();Save(name,r.Pixels,r.Width,r.Height);return(r.Pixels,r.Width,r.Height);}
   // ---- Fast raster: the drops are the CPU pass over the same frame
   var fRain=await Fast("fast-rain",rain,frame);var fLens=await Fast("fast-lens",lens,frame);var fAgain=await Fast("fast-lens-again",lens,frame);Hatch(true);var fHatch=await Fast("fast-lens-hatch",lens,frame);Hatch(false);
   var fChanged=Compare(fRain,fLens,0);stats["FastChangedPixels"]=fRain.Length/4-fChanged.Within;
   Check(fRain.Length/4-fChanged.Within>500,"Fast: drops are on the lens in the rain");
   Check(fAgain.AsSpan().SequenceEqual(fLens),"Fast: the same frame renders the same drops every time");
   Check(fHatch.AsSpan().SequenceEqual(fRain),"Fast: MVM_RAIN_LENS_OFF=1 gives the frame without drops");
   Check(LensRain.Apply(fRain,960,540,lens,ms).AsSpan().SequenceEqual(fLens),"Fast: the export is exactly the CPU pass over the frame without drops (a final pass on the output grid)");
   // ---- path traced
   var tRain=await Traced("traced-rain",rain);var tLens=await Traced("traced-lens",lens);Hatch(true);var tHatch=await Traced("traced-lens-hatch",lens);Hatch(false);
   var tChanged=tRain.Length/4-Compare(tRain,tLens,0).Within;stats["TracedChangedPixels"]=tChanged;
   Check(tChanged>100,"Traced: drops are on the lens in the rain");
   Check(tHatch.AsSpan().SequenceEqual(tRain),"Traced: MVM_RAIN_LENS_OFF=1 gives the frame without drops");
   Check(LensRain.Apply(tRain,480,270,lens,ms).AsSpan().SequenceEqual(tLens),"Traced: the frame is exactly the CPU pass over the resolved image");
   // ---- the viewport's GLSL pass against the CPU pass on the same image
   var glPass=await gpu.RunOnGlForChecksAsync(r=>r.RainLensForChecks(fRain,960,540,lens,ms));Save("gl-pass-over-fast-rain",glPass,960,540);
   var gl=Compare(fLens,glPass,2);stats["GlVsCpuWithin2"]=gl.Within/(960d*540);stats["GlVsCpuWorst"]=gl.Worst;stats["GlVsCpuMean"]=gl.Mean;
   Check(gl.Within>=960*540*.998&&gl.Worst<=24,"Viewport: the GLSL pass matches the CPU pass (99.8 % of pixels within 2 levels)");
   // ---- Lit viewport
   var lRain=await Lit("lit-rain",rain);var lLens=await Lit("lit-lens",lens);var lw=lRain.W;var lh=lRain.H;
   var lChanged=lRain.P.Length/4-Compare(lRain.P,lLens.P,1).Within;stats["LitChangedPixels"]=lChanged;stats["LitSize"]=lw+"x"+lh;
   var lCpu=LensRain.Apply(lRain.P,lw,lh,lens,ms);var lc=Compare(lCpu,lLens.P,3);stats["LitVsCpuWithin3"]=lc.Within/(double)(lw*lh);
   Check(lChanged>300&&lc.Within>=lw*lh*.99,"Lit viewport: the drops show and match the CPU pass over the same view");
   var lOff=await Lit("lit-rain-look-off",rain with{PreviewEnabled=false});var lOffLens=await Lit("lit-lens-look-off",lens with{PreviewEnabled=false});
   Check(lOff.P.Length/4-Compare(lOff.P,lOffLens.P,1).Within>300,"Lit viewport: the drops show with the Look preview off (a Scene effect)");
   Hatch(true);var lHatch=await Lit("lit-lens-hatch",lens);Hatch(false);Check(lRain.P.Length/4-Compare(lRain.P,lHatch.P,1).Within<lChanged/10+50,"Lit viewport: MVM_RAIN_LENS_OFF=1 draws no drops");
   // ---- heavier rain lands more drops
   int Drops(byte[] a,byte[] b)=>a.Length/4-Compare(a,b,0).Within;
   var light=rain with{RainIntensity=.2};var heavy=rain with{RainIntensity=1};
   var dLight=Drops(await Fast("fast-light-rain",light,frame),await Fast("fast-light-lens",light with{RainLens=true,RainLensAmount=.8},frame));var dHeavy=Drops(await Fast("fast-heavy-rain",heavy,frame),await Fast("fast-heavy-lens",heavy with{RainLens=true,RainLensAmount=.8},frame));
   stats["ChangedLight"]=dLight;stats["ChangedHeavy"]=dHeavy;Check(dHeavy>dLight*2,"Heavier rain puts more drops on the lens");
   var big=Drops(await Fast("fast-heavy-rain-2",heavy,frame),await Fast("fast-heavy-lens-big",heavy with{RainLens=true,RainLensAmount=.8,RainLensDropSize=2.2},frame));stats["ChangedHeavyBigDrops"]=big;Check(big>dHeavy*1.8,"Bigger drops cover more of the frame");
   // ---- the rain keyed off mid-shot: the lens dries out over a few seconds
   const long off=ms+4000;RenderSettings.Composition=lens;
   RenderSettings.SceneKeys=new SceneKeyAnimation([new SceneKeyTrack{Property="rain.intensity",Keys=[new SceneKey{TimeMs=ms-20000,Value=[.9],Ease=SceneKeyEase.Hold},new SceneKey{TimeMs=off,Value=[0],Ease=SceneKeyEase.Hold},new SceneKey{TimeMs=off+60000,Value=[0],Ease=SceneKeyEase.Hold}]}]);
   var dry=new List<int>();
   foreach(var dt in new[]{-300,300,1500,3000,4500,8000})
   {
    var t=off+dt;var keyed=RenderSettings.CompositionAt(t);var f=At(t);var wetLens=await Fast($"dry-{dt:+0;-0}ms-lens",keyed,f);var plainLens=await Fast($"dry-{dt:+0;-0}ms-rain",keyed with{RainLens=false},f);dry.Add(Drops(plainLens,wetLens));
   }
   stats["DryingChangedPixels"]=dry;
   Check(dry[0]>500&&dry[1]>=dry[0]/2,"Keying the rain off leaves the drops on the lens (they do not vanish)");
   Check(dry[2]<dry[1]&&dry[3]<dry[2]&&dry[3]>0&&dry[4]<=dry[3]&&dry[5]==0,"The lens dries out over the next seconds (still wet at 3 s, dry by 8 s)");
   RenderSettings.SceneKeys=SceneKeyAnimation.Empty;
   // ---- larger stills to look at
   await Fast("look-fast-rain",rain,frame,1280,720);await Fast("look-fast-lens",lens,frame,1280,720);var storm=AtmosphereModel.WeatherLook(new CompositionSettings{AdaptiveSampling=false},2) with{Lightning=false};
   await Fast("look-fast-storm",storm,frame,1280,720);await Fast("look-fast-storm-lens",storm with{RainLens=true,RainLensAmount=1,RainLensDropSize=1.4},frame,1280,720);
   await Traced("look-traced-rain",rain,640,360,64);await Traced("look-traced-lens",lens,640,360,64);
   File.WriteAllText(Path.Combine(root,"frames.json"),JsonSerializer.Serialize(frames,new JsonSerializerOptions{WriteIndented=true}));
   File.WriteAllText(Path.Combine(root,"verification.json"),JsonSerializer.Serialize(new{Passed=true,TimeMs=ms,Camera=camera,Checks=checks,Stats=stats,Gpu=gpu.GpuName,Scope="Haven at 1091069 ms in Scene Rain (Drizzle/Rain/Storm looks); Fast 960x540 (1280x720 stills), path tracer 480x270 at 16 samples (640x360 at 64), Lit viewport at the window size."},new JsonSerializerOptions{WriteIndented=true}));
  }
  finally{Hatch(false);RenderSettings.SceneKeys=savedKeys;RenderSettings.RestoreComposition(savedComposition);gpu.Stop();viewer.Close();}
 }
}
