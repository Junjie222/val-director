using System.Text.Json;
using System.Text.Json.Nodes;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace ValorantMvm;

// --verify-trace-speed <new-dir>: CPU/WPF checks of the render-speed pass (variant keys and selection, guide, Low-noise sampling
// persistence, undo and the Render dialog rows). --verify-trace-speed-gpu <replay.vrf> <new-dir>: on Haven, the compiled-out programs,
// the wide fallback variant, the full program, the per-function stacks and the previous build's traversal defaults render byte-identical
// images across feature combinations (glass shadows included), and variant compiles neither stall the GL thread nor count as sampling.
// --verify-trace-speed-gpu <replay.vrf> <new-dir> <ms> <x,y,z,yaw,pitch,fov>: the same identity matrix at a world camera on any map.
static class TraceSpeedVerification
{
 static IEnumerable<DependencyObject> Descendants(DependencyObject parent)
 {
  yield return parent;
  foreach(var child in LogicalTreeHelper.GetChildren(parent).OfType<DependencyObject>())foreach(var item in Descendants(child))yield return item;
 }
 static string Fresh(string root){root=Path.GetFullPath(root);if(Directory.Exists(root)||File.Exists(root))throw new IOException("Verification output must be new.");Directory.CreateDirectory(root);return root;}
 public static void Run(string root)
 {
  root=Fresh(root);var checks=new List<string>();void Check(bool ok,string name){if(!ok)throw new InvalidDataException(name);checks.Add(name);}
  // Variant defines: each switch names a block that exists in the kernel, so a misspelt define cannot silently compile nothing out.
  var source=GpuWorldRenderer.TraceSourceForChecks.ReplaceLineEndings("\n");var none=new GpuWorldRenderer.TraceFeatures(false,false,false,false,false,false,0,false);
  var all=new GpuWorldRenderer.TraceFeatures(true,true,true,true,true,true,-1,false);
  var off=GpuWorldRenderer.TraceFeatureDefines(none,true,true);var names=off.Split('\n',StringSplitOptions.RemoveEmptyEntries).Select(l=>l[8..]).ToArray();
  Check(names.Length==10&&names.All(n=>source.Contains("#ifdef "+n+"\n",StringComparison.Ordinal)),"Every compiled-out feature names a kernel block");
  Check(GpuWorldRenderer.TraceFeatureDefines(all,true,false).Trim().Length==0,"A frame that can reach every feature keeps the full kernel");
  Check(GpuWorldRenderer.TraceFeatureDefines(none,false,true).Trim().Length==0,"MVM_TRACE_SPECIALIZE=0 keeps the full kernel");
  foreach(var (feature,define) in new (Func<GpuWorldRenderer.TraceFeatures,GpuWorldRenderer.TraceFeatures>,string)[]{(f=>f with{Dust=true},"MVM_NO_DUST"),(f=>f with{Shafts=true},"MVM_NO_SHAFT"),(f=>f with{Atmosphere=true},"MVM_NO_ATMOSPHERE"),(f=>f with{WhiteWorld=true},"MVM_NO_WHITE"),(f=>f with{ObjectLights=true},"MVM_NO_OBJECTS"),(f=>f with{Relight=true},"MVM_NO_RELIGHT"),(f=>f with{MaterialKinds=1<<9},"MVM_NO_SMOKE"),(f=>f with{MaterialKinds=1<<7},"MVM_NO_FX78"),(f=>f with{MaterialKinds=1<<8},"MVM_NO_FX78"),(f=>f with{MaterialKinds=1<<5},"MVM_NO_PARTICLES"),(f=>f with{MaterialKinds=1<<6},"MVM_NO_PARTICLES")})
  {var d=GpuWorldRenderer.TraceFeatureDefines(feature(none),true,true);Check(!d.Contains(define+"\n",StringComparison.Ordinal)&&d.Split('\n',StringSplitOptions.RemoveEmptyEntries).Length==9,$"Reaching {define[7..]} keeps only its block compiled");}
  Check(GpuWorldRenderer.TraceFeatureDefines(none with{LowNoise=true},false,false).Contains("#define MVM_LOW_NOISE\n",StringComparison.Ordinal)&&!off.Contains("MVM_LOW_NOISE",StringComparison.Ordinal),"Low-noise sampling is its own program and off by default");
  Check(GpuWorldRenderer.TraceKindBit(0)==1&&GpuWorldRenderer.TraceKindBit(9)==512&&GpuWorldRenderer.TraceKindBit(float.NaN)==-1&&GpuWorldRenderer.TraceKindBit(2.5f)==-1&&GpuWorldRenderer.TraceKindBit(40)==-1,"Unknown material kinds keep every kind compiled");
  // Variant keys: a sample looks its program up by defines; the kernel source is composed only for a compile and must be exactly the
  // source the previous build composed on every sample.
  {
   var prefixes=new[]{"\n#define MVM_FAST_BVH\n#define MVM_NEAR_SHADOW\n#define MVM_VISIBLE_GGX\n#define MVM_REGISTER_TRAVERSAL\n#define MVM_REGISTER_SHADOW\n","\n#define MVM_FAST_BVH\n#define MVM_LOCAL_STACK\n#define MVM_SKY_DOME\n\n#define MVM_PASS_AOVS\n\n#define MVM_ADAPTIVE\n"};
   int[] kinds=[0,1<<5,1<<8,1<<9,-1];var keys=new HashSet<GpuWorldRenderer.TraceVariantKey>();var sources=new HashSet<string>();var identical=true;
   foreach(var prefix in prefixes)for(var i=0;i<256;i++)
   {
    var f=new GpuWorldRenderer.TraceFeatures((i&1)!=0,(i&2)!=0,(i&4)!=0,(i&8)!=0,(i&16)!=0,(i&32)!=0,kinds[i%5],(i&64)!=0);bool specialize=i%7!=0,packed=(i&128)!=0;
    var key=new GpuWorldRenderer.TraceVariantKey(prefix,GpuWorldRenderer.TraceOffBits(f,specialize,packed),f.LowNoise);var composed=GpuWorldRenderer.ComposeTraceSource(key);
    identical&=composed==GpuWorldRenderer.PerSampleTraceSourceForChecks(prefix,f,specialize,packed);keys.Add(key);sources.Add(composed);
   }
   Check(identical,"A variant key composes exactly the source the previous build composed per sample");
   Check(keys.Count==sources.Count&&keys.Count>100,"Every distinct program has its own key and no two keys share one");
   var p=prefixes[0];var need=new GpuWorldRenderer.TraceVariantKey(p,GpuWorldRenderer.TraceOffBits(none,true,true),false);var wide=need with{Off=need.Off&GpuWorldRenderer.TracePackedOnlyBit};
   Check(GpuWorldRenderer.TraceVariantCovers(wide,need)&&GpuWorldRenderer.TraceVariantCovers(need,need)&&GpuWorldRenderer.TraceVariantCovers(need with{Off=0},wide),"A wider variant can draw any frame a narrower one can");
   Check(!GpuWorldRenderer.TraceVariantCovers(need,need with{Off=need.Off&~1})&&!GpuWorldRenderer.TraceVariantCovers(need with{Off=0},need with{Prefix=p+"\n#define MVM_ADAPTIVE\n"})&&!GpuWorldRenderer.TraceVariantCovers(need with{Off=0},need with{LowNoise=true}),"A fallback never compiles out a reached feature and never differs in sampling, pass, adaptive or Low-noise defines");
  }
  // Shared stack: the only per-function stacks left are behind MVM_LOCAL_STACK (the measured control).
  var stackDeclarations=source.Split("int stack[TRACE_STACK];").Length-1;Check(stackDeclarations==2&&source.Contains("#define STACK_DECL int stack[TRACE_STACK];",StringComparison.Ordinal)&&source.Split("STACK_DECL int sp=0;").Length-1==7,"Traversals (including the sunbeam map pass) share one invocation stack");
  // Atmosphere and placed lights: off in a default project, reachable when authored.
  var sun=new System.Windows.Media.Media3D.Vector3D(.3,.2,-.9);
  Check(!GpuWorldRenderer.TraceAtmosphereReachable(AtmosphereFrame.Off)&&!GpuWorldRenderer.TraceAtmosphereReachable(AtmosphereModel.Frame(new(),1000,sun,false)),"A default project compiles the atmosphere out");
  foreach(var (name,s) in new (string,CompositionSettings)[]{("rain",new(){Weather=1,RainIntensity=1}),("wet ground",new(){Weather=1,RainIntensity=0,Wetness=.6}),("night",new(){CustomLighting=true,Night=1}),("clouds",new(){Clouds=true,CloudShadows=.8})})
   Check(GpuWorldRenderer.TraceAtmosphereReachable(AtmosphereModel.Frame(s,1000,sun,false)),$"Authored {name} keeps the atmosphere compiled");
  Check(GpuWorldRenderer.ObjectLightCount(new(),0)==0&&GpuWorldRenderer.ObjectLightCount(new(){Objects=[new SceneObject{Intensity=50}]},0)==1&&GpuWorldRenderer.ObjectLightCount(new(){Objects=[new SceneObject{Kind="prop",Asset="map:1"}]},0)==0,"Placed lights count as the tracer uploads them");
  // Speed/quality guide: grain is an estimate on the measured curve; 128 fixed samples are not called clean.
  Check(RenderSpeedGuide.Curve.All(c=>Math.Abs(RenderSpeedGuide.EstimatedDb(c.Samples,false)-c.Db)<1e-9&&Math.Abs(RenderSpeedGuide.EstimatedDb(c.Samples,true)-c.LowNoiseDb)<1e-9),"The grain estimate passes through every measured point");
  var grades=new[]{16,32,64,128,256,512}.Select(n=>RenderSpeedGuide.Grain(n,false)).ToArray();
  Check(grades.SequenceEqual(["Heavy grain","Heavy grain","Visible grain","Light grain","Clean","Very clean"]),"Grain grades rise with samples and 128 fixed samples read Light grain");
  Check(RenderSpeedGuide.Grain(64,true)=="Visible grain"&&RenderSpeedGuide.Grain(128,true)=="Light grain"&&RenderSpeedGuide.Grain(256,true)=="Clean"&&RenderSpeedGuide.Grain(512,true)=="Very clean","Low-noise grades follow its own measured curve");
  Check(RenderSpeedGuide.Grain(171,true)=="Light grain"&&RenderSpeedGuide.EstimatedDb(171,true)<RenderSpeedGuide.EstimatedDb(256,false),"171 Low-noise samples are not graded as 256 fixed samples");
  var t64=RenderSpeedGuide.Seconds(1280,720,64)-RenderSpeedGuide.FrameOverheadSeconds;var t128=RenderSpeedGuide.Seconds(1280,720,128)-RenderSpeedGuide.FrameOverheadSeconds;Check(Math.Abs(t128-2*t64)<1e-9&&RenderSpeedGuide.Curve.Zip(RenderSpeedGuide.Curve.Skip(1)).All(p=>p.First.Db<p.Second.Db&&p.First.LowNoiseDb<p.Second.LowNoiseDb)&&RenderSpeedGuide.Curve.All(c=>c.LowNoiseDb>c.Db),"Time is linear in samples and the measured curve rises");
  Check(RenderSpeedGuide.Expected(1280,720,0,false,null)=="Live renderer · no grain"&&RenderSpeedGuide.Expected(1280,720,128,false,null).StartsWith("Light grain (estimate) · about ",StringComparison.Ordinal)&&!RenderSpeedGuide.Expected(1280,720,128,false,null).Contains("measured",StringComparison.Ordinal),"Expected row reads estimated grain then time");
  var measured=new RenderTimeEstimate(1280,720,16,1280L*720*16,false,2,0,0,0);
  Check(RenderSpeedGuide.Expected(1280,720,256,false,measured)=="Clean (estimate) · about "+RenderSettings.Duration(32)+" per frame (measured)","Only the time is labelled measured");
  // Persistence: off is omitted and saves as before; on round trips; never part of a Look or Scene preset.
  var plain=JsonSerializer.Serialize(new CompositionSettings());Check(!plain.Contains("LowNoiseSampling",StringComparison.Ordinal),"An untouched look omits Low-noise sampling");
  var merged=CompositionState.Merge(null,new CompositionSettings());Check(!merged.GetRawText().Contains("LowNoiseSampling",StringComparison.Ordinal),"Project composition without it saves byte-identically");
  var on=CompositionState.Merge(null,new CompositionSettings{LowNoiseSampling=true});Check(CompositionState.Read(on) is {LowNoiseSampling:true}&&CompositionState.Read(merged) is {LowNoiseSampling:false},"Low-noise sampling round trips in the project");
  Check(LookPresets.ShotFields.Contains(nameof(CompositionSettings.LowNoiseSampling))&&!LookPresets.LookFields.Contains(nameof(CompositionSettings.LowNoiseSampling))&&!LookPresets.SceneFields.Contains(nameof(CompositionSettings.LowNoiseSampling)),"Low-noise sampling is a render setting, never a preset value");
  // Undo through the same sidebar history as every other Look value.
  var editor=new SceneKeyEditor{MaxTimeMs=1000};var values=new CompositionSettings();var rows=new SceneKeyRows(()=>values,s=>values=s);rows.Bind(new(editor,()=>100,_=>{}));
  Check(rows.Apply(s=>s with{LowNoiseSampling=true})&&values.LowNoiseSampling&&editor.CanUndo,"Turning it on records one undo step");
  editor.Undo();Check(!values.LowNoiseSampling&&values==new CompositionSettings(),"Undo restores the previous sampling exactly");editor.Redo();Check(values.LowNoiseSampling,"Redo turns it back on");
  // Render dialog rows.
  var oldQuality=RenderSettings.Quality;var oldBudget=RenderSettings.CustomSampleBudget;var oldComposition=RenderSettings.CaptureComposition();Window? owner=null;
  try
  {
   RenderSettings.Quality=1;RenderSettings.CustomSampleBudget=null;RenderSettings.RestoreComposition(new());
   owner=new Window{Width=1,Height=1,ShowActivated=false,ShowInTaskbar=false,WindowStartupLocation=WindowStartupLocation.Manual,Left=-20000,Top=-20000};owner.Show();
   var dialog=new RenderDialog(owner,"Shot",1000,"Work area",1000,allowBoth:true){ShowActivated=false,ShowInTaskbar=false,WindowStartupLocation=WindowStartupLocation.Manual,Left=-20000,Top=-20000};
   T C<T>(string name) where T:FrameworkElement=>Descendants(dialog).OfType<T>().Single(c=>c.Name==name);
   var box=C<CheckBox>("CompositionLowNoiseSampling");var expected=C<TextBlock>("RenderExpected");var samples=C<ComboBox>("RenderSamples");
   Check(box.IsChecked==false&&box.IsEnabled&&expected.Text=="Visible grain (estimate) · about "+RenderSettings.Duration(RenderSpeedGuide.Seconds(1280,720,64))+" per frame","Preview quality shows estimated grain and time for 64 samples");
   Check(expected.ToolTip is string tip&&tip.Contains("estimated from a reference frame",StringComparison.Ordinal)&&tip.Contains("Time doubles with samples and is measured",StringComparison.Ordinal),"The Expected row says which part is estimated and which is measured");
   box.IsChecked=true;samples.Text="96";Check(dialog.DraftComposition.LowNoiseSampling&&expected.Text.StartsWith("Light grain (estimate)",StringComparison.Ordinal)&&!RenderSettings.Composition.LowNoiseSampling,"The dialog draft takes Low-noise sampling without applying it");
   samples.Text="512";Check(expected.Text.StartsWith("Very clean (estimate) · about ",StringComparison.Ordinal),"The Expected row follows the sample count");
   C<ComboBox>("RenderQuality").SelectedIndex=0;Check(expected.Text=="Live renderer · no grain"&&!box.IsEnabled,"Fast shows the live renderer and disables sampling");
   Check(!Descendants(dialog).OfType<TextBlock>().Any(t=>t.Text.Contains("can take hours",StringComparison.Ordinal)),"No stale hours warning");
   dialog.Close();
  }
  finally{owner?.Close();RenderSettings.Quality=oldQuality;RenderSettings.CustomSampleBudget=oldBudget;RenderSettings.RestoreComposition(oldComposition);}
  File.WriteAllText(Path.Combine(root,"verification.json"),JsonSerializer.Serialize(new{Passed=true,Checks=checks},new JsonSerializerOptions{WriteIndented=true}));
 }
 // Programs compared per case. PreviousLauncher/PreviousCode are this build with the previous build's program: every feature behind
 // uniforms, per-function stacks, stack descent for camera and shadow rays, near culling off (as the launcher ran it) or on (its code default).
 enum Kernel{Fast,Wide,Full,LocalStack,PreviousLauncher,PreviousCode}
 sealed class Session(GpuReplayViewport gpu,Window viewer,string root)
 {
  public readonly GpuReplayViewport Gpu=gpu;public readonly Window Viewer=viewer;public readonly string Root=root;public readonly List<string> Checks=[];
  public GpuWorldRenderer Renderer=>Gpu.Renderer!;
  public void Check(bool ok,string name){if(!ok)throw new InvalidDataException(name);Checks.Add(name);}
  public async Task<(byte[] Pixels,GpuWorldRenderer.TracePerformance Metrics)> Render(ReplayFrame frame,CompositionSettings look,int w,int h,int spp,Kernel program=Kernel.Fast,bool glassShadows=false)
  {
   var (specialize,localStack)=program switch{Kernel.Full=>("0",(string?)null),Kernel.LocalStack or Kernel.PreviousLauncher or Kernel.PreviousCode=>("0","1"),_=>((string?)null,(string?)null)};
   Environment.SetEnvironmentVariable("MVM_TRACE_SPECIALIZE",specialize);Environment.SetEnvironmentVariable("MVM_TRACE_LOCAL_STACK",localStack);Environment.SetEnvironmentVariable("MVM_TRACE_GLASS_SHADOWS",glassShadows?"1":null);
   // These checks compare traversal programs byte for byte: every one traces exact sunbeam rays (the map is --verify-render-speed's).
   Environment.SetEnvironmentVariable("MVM_TRACE_SHAFT_MAP_OFF","1");GpuWorldRenderer.WideTraceVariantForChecks=program==Kernel.Wide;(bool,bool,bool)? traversal=null;
   try
   {
    if(program is Kernel.PreviousLauncher or Kernel.PreviousCode){traversal=Renderer.SetTraceTraversalForChecks(false,false,program==Kernel.PreviousCode);}
    var pixels=await Gpu.CapturePathTracedFrameAsync(frame,w,h,spp,null,null,look).WaitAsync(TimeSpan.FromMinutes(10));return (pixels,(GpuWorldRenderer.TracePerformance)Gpu.TraceMetrics);
   }
   finally
   {
    Environment.SetEnvironmentVariable("MVM_TRACE_SPECIALIZE",null);Environment.SetEnvironmentVariable("MVM_TRACE_LOCAL_STACK",null);Environment.SetEnvironmentVariable("MVM_TRACE_GLASS_SHADOWS",null);Environment.SetEnvironmentVariable("MVM_TRACE_SHAFT_MAP_OFF",null);GpuWorldRenderer.WideTraceVariantForChecks=false;
    if(traversal is { } t)Renderer.SetTraceTraversalForChecks(t.Item1,t.Item2,t.Item3);
   }
  }
  public void Save(string name,byte[] pixels,int w,int h){var bitmap=BitmapSource.Create(w,h,96,96,PixelFormats.Bgra32,null,pixels,w*4);var encoder=new PngBitmapEncoder();encoder.Frames.Add(BitmapFrame.Create(bitmap));NativeStage.WriteAtomicFile(Path.Combine(Root,name+".png"),encoder.Save);}
  // Every program renders the same bytes. Returns per-program GPU ms per sample.
  public async Task<object> Identity(string name,ReplayFrame frame,CompositionSettings look,int spp,bool glassShadows=false,int w=320,int h=180)
  {
   var fast=await Render(frame,look,w,h,spp,Kernel.Fast,glassShadows);Save(name,fast.Pixels,w,h);var ms=new Dictionary<string,double>{["Fast"]=fast.Metrics.GpuSamplingMs/Math.Max(1,fast.Metrics.Samples)};
   foreach(var program in new[]{Kernel.Wide,Kernel.Full,Kernel.LocalStack,Kernel.PreviousLauncher,Kernel.PreviousCode})
   {
    var other=await Render(frame,look,w,h,spp,program,glassShadows);ms[program.ToString()]=other.Metrics.GpuSamplingMs/Math.Max(1,other.Metrics.Samples);
    Check(fast.Pixels.AsSpan().SequenceEqual(other.Pixels),$"{name}: the {program} program is byte-identical to the default");
   }
   return new{Name=name,GlassShadows=glassShadows,fast.Metrics.Variant,MsPerSample=ms,Sha256=Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(fast.Pixels))};
  }
 }
 static async Task<(Session Session,ReplayClip Clip)> OpenAsync(string replay,string root,ReplayFrame? first,Func<ReplayClip,ReplayFrame> start)
 {
  root=Fresh(root);if(!NativePlacement.Available)throw new InvalidOperationException("Set MVM_OFFSCREEN=1.");Environment.SetEnvironmentVariable("MVM_GL_46","1");
  var pack=ReplayPacks.ForSha(ProjectSession.Hash(replay))??throw new InvalidDataException("Unknown replay.");ReplayPacks.Activate(pack);
  var map=ReplayPacks.MapFor(pack)??throw new InvalidDataException("Replay has no map pack.");var clip=ReplayClip.MatchOnly(map,replay);var scene=await ReplayViewerLauncher.LoadMapSceneAsync(map);
  var gpu=new GpuReplayViewport(scene);var viewer=new Window{Content=gpu,ShowActivated=false,ShowInTaskbar=false,WindowStartupLocation=WindowStartupLocation.Manual,Left=NativePlacement.Left,Top=NativePlacement.Top,Width=1280,Height=840};
  gpu.SetReplayFrame(first??start(clip));viewer.Show();for(var tries=0;tries<200&&gpu.RenderCallbacks<2;tries++)await Task.Delay(50);
  return (new Session(gpu,viewer,root),clip);
 }
 static readonly JsonSerializerOptions Indented=new(){WriteIndented=true};
 // Any map: the identity matrix at a recorded world time and an authored camera.
 public static async Task RunWorldAsync(string replay,string root,long ms,string camera)
 {
  var c=camera.Split(',').Select(v=>double.Parse(v,System.Globalization.CultureInfo.InvariantCulture)).ToArray();if(c.Length!=6)throw new ArgumentException("Camera is x,y,z,yaw,pitch,fov.");
  ReplayFrame At(ReplayClip clip)=>clip.SeekWorld(ms) with{Camera=new CameraPose(c[0],c[1],c[2],c[3],c[4],0,c[5])};
  var (session,clip)=await OpenAsync(replay,root,null,At);var results=new List<object>();
  try
  {
   var frame=At(clip);var cam=frame.Camera;var lamp=new SceneObject{Name="Check light",X=cam.X,Y=cam.Y,Z=cam.Z+40,Intensity=60,RangeCm=1500,Red=1,Green=.5,Blue=.2};
   foreach(var (name,look,glass) in new (string,CompositionSettings,bool)[]{("default",new(),false),("glass-shadows",new(),true),("placed-light-glass",new(){Objects=[lamp]},true),("dust",new(){DustAmount=2},false),
    ("relight",new(){CustomLighting=true,SunIntensity=2},false),("night",new(){CustomLighting=true,Night=1,SunIntensity=.1,SkyIntensity=.15,BakedBounce=.04},false),("white-world",new(){WhiteWorldAmount=1,WhiteWorldReflectionAmount=.5},false)})
    results.Add(await session.Identity(name,frame,look with{AdaptiveSampling=false},8,glass));
   File.WriteAllText(Path.Combine(session.Root,"verification.json"),JsonSerializer.Serialize(new{Passed=true,Replay=Path.GetFileName(Path.GetDirectoryName(replay)),TimeMs=ms,Camera=camera,session.Checks,Cases=results,Gpu=session.Gpu.GpuName,Scope="Byte identity at 8 samples, 320x180, one world camera."},Indented));
  }
  finally{session.Gpu.Stop();session.Viewer.Close();}
 }
 // Haven: the identity matrix on a fixed Jett regression frame and a smoke camera, traced passes, and variant compile behaviour.
 public static async Task RunGpuAsync(string replay,string root)
 {
  MatchData? match=null;ReplayFrame Pov(ReplayClip clip,long ms)=>GeneralPovWeapon.ForPresentation(clip.SeekPov(match??=MatchData.LoadBundled(),8,ms,103));// after the pack is active
  var (session,clip)=await OpenAsync(replay,root,null,c=>Pov(c,2004478));var results=new List<object>();var gpu=session.Gpu;void Check(bool ok,string name)=>session.Check(ok,name);
  try
  {
   ReplayFrame At(long ms,double x,double y,double z,double yaw,double pitch,double fov)=>clip.SeekWorld(ms) with{Camera=new CameraPose(x,y,z,yaw,pitch,0,fov)};
   var jett=Pov(clip,2004478);var cam=jett.Camera;var lamp=new SceneObject{Name="Check light",X=cam.X,Y=cam.Y,Z=cam.Z+40,Intensity=60,RangeCm=1500,Red=1,Green=.5,Blue=.2};
   var cases=new (string Name,ReplayFrame Frame,CompositionSettings Look,bool Glass)[]{
    ("default",jett,new(),false),("shafts-off",jett,new(){ShaftAmount=0},false),("dust",jett,new(){DustAmount=2},false),("rain",jett,new(){Weather=1,RainIntensity=1,Wetness=.7,Puddles=.5,Splashes=1},false),
    ("night",jett,new(){CustomLighting=true,Night=1,SunIntensity=.1,SkyIntensity=.15,BakedBounce=.04},false),("relight",jett,new(){CustomLighting=true,SunIntensity=2},false),
    ("white-world",jett,new(){WhiteWorldAmount=1,WhiteWorldReflectionAmount=.5},false),("placed-light",jett,new(){Objects=[lamp]},false),("depth-of-field",jett,new(){DepthOfField=true,ApertureFStop=2,AutoFocus=false,FocusDistanceCm=300},false),
    ("glass-shadows",jett,new(),true),("placed-light-glass",jett,new(){Objects=[lamp]},true),
    ("smoke",At(844618,-2739.1,5238.9,346.8,270,-24.23,55),new(),false),("adaptive-32",jett,new(){AdaptiveSampling=true},false)};
   // MVM_TRACE_SPEED_CHECK_COMPILE_ONLY=1 (check iteration only) skips the identity matrix and the passes.
   var compileOnly=Environment.GetEnvironmentVariable("MVM_TRACE_SPEED_CHECK_COMPILE_ONLY")=="1";
   if(!compileOnly){
   foreach(var (name,frame,look,glass) in cases)results.Add(await session.Identity(name,frame,name=="adaptive-32"?look:look with{AdaptiveSampling=false},name=="adaptive-32"?32:8,glass));
   {
    var glassOn=await session.Render(jett,new(){AdaptiveSampling=false,Objects=[lamp]},320,180,8,Kernel.Fast,true);var glassOff=await session.Render(jett,new(){AdaptiveSampling=false,Objects=[lamp]},320,180,8);
    results.Add(new{Name="glass-shadows-effect",ChangesImage=!glassOn.Pixels.AsSpan().SequenceEqual(glassOff.Pixels)});
   }
   var lowA=await session.Render(jett,new(){AdaptiveSampling=false,LowNoiseSampling=true},320,180,8);var lowB=await session.Render(jett,new(){AdaptiveSampling=false,LowNoiseSampling=true},320,180,8);var white=await session.Render(jett,new(){AdaptiveSampling=false},320,180,8);
   Check(lowA.Pixels.AsSpan().SequenceEqual(lowB.Pixels),"Low-noise sampling is deterministic");Check(!lowA.Pixels.AsSpan().SequenceEqual(white.Pixels)&&lowA.Metrics.LowNoise&&!white.Metrics.LowNoise,"Low-noise sampling runs its own program and changes only when chosen");
   session.Save("low-noise",lowA.Pixels,320,180);
   // Traced editing passes (the AOV kernel) through the same variants and the previous traversal.
   {
    var passes=new RenderPassSettings();foreach(var l in RenderPassNames.Layers)foreach(var p in RenderPassNames.Passes)passes=passes.With(l,p,true);
    var oldQuality=RenderSettings.Quality;var oldBudget=RenderSettings.CustomSampleBudget;RenderSettings.Quality=1;RenderSettings.CustomSampleBudget=8;
    async Task<PassFrame> Passes(bool previous)
    {
     Environment.SetEnvironmentVariable("MVM_TRACE_SHAFT_MAP_OFF","1");Environment.SetEnvironmentVariable("MVM_TRACE_SPECIALIZE",previous?"0":null);Environment.SetEnvironmentVariable("MVM_TRACE_LOCAL_STACK",previous?"1":null);(bool,bool,bool)? traversal=previous?session.Renderer.SetTraceTraversalForChecks(false,false,false):null;
     try{return await gpu.CapturePassesAsync(jett,320,240,passes,CancellationToken.None,true,null,new CompositionSettings{AdaptiveSampling=false}).WaitAsync(TimeSpan.FromMinutes(10));}
     finally{Environment.SetEnvironmentVariable("MVM_TRACE_SHAFT_MAP_OFF",null);Environment.SetEnvironmentVariable("MVM_TRACE_SPECIALIZE",null);Environment.SetEnvironmentVariable("MVM_TRACE_LOCAL_STACK",null);if(traversal is { } t)session.Renderer.SetTraceTraversalForChecks(t.Item1,t.Item2,t.Item3);}
    }
    static bool Same(PassFrame a,PassFrame b)
    {
     static bool B(byte[]? p,byte[]? q)=>p is null?q is null:q is not null&&p.AsSpan().SequenceEqual(q);
     static bool F(float[]? p,float[]? q)=>p is null?q is null:q is not null&&System.Runtime.InteropServices.MemoryMarshal.AsBytes(p.AsSpan()).SequenceEqual(System.Runtime.InteropServices.MemoryMarshal.AsBytes(q.AsSpan()));
     return a.Layers.Count==b.Layers.Count&&a.Layers.Count>0&&a.Layers.All(p=>b.Layers.TryGetValue(p.Key,out var y)&&B(p.Value.Beauty,y.Beauty)&&B(p.Value.Matte,y.Matte)&&B(p.Value.Surface,y.Surface)&&F(p.Value.Depth,y.Depth)&&F(p.Value.Normal,y.Normal));
    }
    try{var fastPasses=await Passes(false);var oldPasses=await Passes(true);Check(Same(fastPasses,oldPasses),"Traced editing passes match the previous program in every layer and stream");}
    finally{RenderSettings.Quality=oldQuality;RenderSettings.CustomSampleBudget=oldBudget;}
   }
   }
   // Variant compiles. A salt gives fresh keys and a cold driver cache, so each of these is a real compile.
   var r=session.Renderer;var dust=new CompositionSettings{AdaptiveSampling=false,DustAmount=2};object compile;
   try
   {
    var warm=await session.Render(jett,dust,320,180,8);var compilesBefore=r.TraceVariantCompiles;var again=await session.Render(jett,dust,320,180,8);
    Check(r.TraceVariantCompiles==compilesBefore&&again.Pixels.AsSpan().SequenceEqual(warm.Pixels),"A warm render looks its program up without composing or compiling any source");
    // Offline with the background compile: the GL thread polls between frames.
    GpuWorldRenderer.TraceVariantSaltForChecks=Guid.NewGuid().ToString("N");r.ResetTraceCompileStatsForChecks();
    var cold=await session.Render(jett,dust,320,180,8);var background=new{r.TraceParallelCompile,r.TraceVariantCompiles,r.MaxTraceCompileStallMs,r.TraceCompileWallMs,cold.Metrics.SamplingMs,cold.Metrics.GpuSamplingMs};
    Check(cold.Pixels.AsSpan().SequenceEqual(warm.Pixels)&&r.TraceVariantCompiles==1,"A cold variant compile renders the same bytes");
    if(r.TraceParallelCompile)Check(r.MaxTraceCompileStallMs<500&&r.TraceCompileWallMs>4*r.MaxTraceCompileStallMs,$"The variant compiled in the background: the GL thread stalled {r.MaxTraceCompileStallMs:0} ms of a {r.TraceCompileWallMs:0} ms compile");
    // In place (MVM_TRACE_PARALLEL_COMPILE=0, or a driver without the extension): the compile stays out of the measured sampling time.
    GpuWorldRenderer.TraceVariantSaltForChecks=Guid.NewGuid().ToString("N");r.ResetTraceCompileStatsForChecks();var parallel=r.SetParallelCompileForChecks(false);
    (byte[] Pixels,GpuWorldRenderer.TracePerformance Metrics) blocked;try{blocked=await session.Render(jett,dust,320,180,8);}finally{r.SetParallelCompileForChecks(parallel);}
    var inPlace=new{r.TraceVariantCompiles,r.MaxTraceCompileStallMs,blocked.Metrics.SamplingMs,blocked.Metrics.GpuSamplingMs,EstimateSecondsAt256=RenderTimeEstimate.FromMetrics(blocked.Metrics)?.SecondsFor(1280,720,256)};
    Check(blocked.Pixels.AsSpan().SequenceEqual(warm.Pixels)&&r.TraceVariantCompiles==1&&r.MaxTraceCompileStallMs>300&&blocked.Metrics.SamplingMs<r.MaxTraceCompileStallMs,$"A {r.MaxTraceCompileStallMs:0} ms compile inside a sample stays out of the {blocked.Metrics.SamplingMs:0} ms of measured sampling");
    // Live Rendered viewport: first view with nothing compiled waits without stalling; with the wide variant compiled, a newly reached
    // feature draws at once through it while its own variant compiles.
    var progress=new List<object>{background,inPlace};void Note(object o){progress.Add(o);File.WriteAllText(Path.Combine(session.Root,"compile-progress.json"),JsonSerializer.Serialize(progress,Indented));}Note(new{Stage="offline"});
    async Task<(double Stall,int Fallback,double Wall,double Draw)> Live(CompositionSettings look)
    {
     r.ResetTraceCompileStatsForChecks();gpu.MaxCpuDrawSubmissionMs=0;gpu.StartViewportTrace(jett,look,320,180,16);
     for(var tries=0;tries<2400&&!gpu.ViewportTraceDone;tries++)await Task.Delay(50);Check(gpu.ViewportTraceDone,"The live viewport finished its trace");
     var result=(r.MaxTraceCompileStallMs,r.TraceFallbackSamples,r.TraceCompileWallMs,gpu.MaxCpuDrawSubmissionMs);gpu.StopViewportTrace();
     Note(new{Stage="live",look.DustAmount,result.MaxTraceCompileStallMs,result.TraceFallbackSamples,result.TraceCompileWallMs,MaxDrawMs=result.MaxCpuDrawSubmissionMs,r.TraceVariantCompiles,r.TraceVariantWaits,Variants=r.TraceVariantsForChecks});return result;
    }
    object live;
    if(r.TraceParallelCompile)
    {
     GpuWorldRenderer.TraceVariantSaltForChecks=Guid.NewGuid().ToString("N");var first=await Live(new(){AdaptiveSampling=false});
     Check(first.Stall<500,$"The first live view waited for its variant without stalling the UI thread ({first.Stall:0} ms)");
     await session.Render(jett,new(){AdaptiveSampling=false},320,180,8,Kernel.Wide);
     Note(new{Stage="wide",Variants=r.TraceVariantsForChecks});
     var dustLive=await Live(dust);
     Check(dustLive.Fallback>0&&dustLive.Stall<500,$"Turning dust on in the live view drew {dustLive.Fallback} chunks with the wide variant and stalled {dustLive.Stall:0} ms");
     var wideDust=await session.Render(jett,dust,320,180,8,Kernel.Wide);Check(wideDust.Pixels.AsSpan().SequenceEqual(warm.Pixels),"The live fallback draws the same bytes as the exact variant");
     live=new{First=new{first.Stall,first.Fallback,first.Wall,MaxDrawMs=first.Draw},Dust=new{dustLive.Stall,dustLive.Fallback,dustLive.Wall,MaxDrawMs=dustLive.Draw}};
    }
    else live="The driver has no parallel shader compile: variants compile in place as before.";
    compile=new{Background=background,InPlace=inPlace,Live=live};
   }
   finally{GpuWorldRenderer.TraceVariantSaltForChecks=null;GpuWorldRenderer.WideTraceVariantForChecks=false;}
   // Full-size timing on the Jett regression frame: the default against the previous program.
   var fullFast=await session.Render(jett,new(){AdaptiveSampling=false},1280,720,32);var fullOld=await session.Render(jett,new(){AdaptiveSampling=false},1280,720,32,Kernel.PreviousLauncher);
   Check(fullFast.Pixels.AsSpan().SequenceEqual(fullOld.Pixels),"1280x720 user frame is byte-identical to the previous program");
   File.WriteAllText(Path.Combine(session.Root,"verification.json"),JsonSerializer.Serialize(new{Passed=true,session.Checks,Cases=results,Compile=compile,Timing=new{Samples=32,FastMsPerSample=fullFast.Metrics.GpuSamplingMs/32,PreviousMsPerSample=fullOld.Metrics.GpuSamplingMs/32,fullFast.Metrics.Variant},Gpu=gpu.GpuName,Scope="Byte identity at 8 samples per case on Haven; timings are single runs and vary with the GPU clock state."},Indented));
  }
  finally{gpu.Stop();session.Viewer.Close();}
 }
}
