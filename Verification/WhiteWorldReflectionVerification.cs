using System.Text.Json;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Media.Media3D;
namespace ValorantMvm;

// CPU-only (Run, ShaderContracts): safe while the editor is running. Does not create a GL context or touch preview files.
// --verify-white-world-reflections-gpu <replay.vrf> <new-dir> [player ms]: offscreen GPU. A white-world camera looking down at a recorded
// player on the map floor, rendered with Floor reflections off and on in the Lit viewport, the Fast (raster) export and the path tracer;
// the escape hatches (MVM_WHITE_REFLECT_RASTER_OFF, MVM_WHITE_REFLECT_TRACE_FIX_OFF) and reflection 0 must reproduce the reflection-free bytes.
static class WhiteWorldReflectionVerification
{
 internal static void Run(string output)
 {
  Directory.CreateDirectory(output);var checks=new List<string>();
  void Require(bool ok,string label){if(!ok)throw new InvalidOperationException(label);checks.Add(label);}
  var names=new[]{"WhiteWorldReflectionAmount","WhiteWorldReflectionSoftness"};
  var props=names.Select(n=>typeof(CompositionSettings).GetProperty(n)).ToArray();
  Require(props.All(p=>p is not null),"Reflection controls exist in composition settings");
  var defaults=new CompositionSettings();var original=CompositionState.Merge(null,defaults);
  Require(names.All(n=>!original.TryGetProperty(n,out _)),"Unused controls preserve project field compatibility");
  var settings=new CompositionSettings();props[0]!.SetValue(settings,.65);props[1]!.SetValue(settings,.2);settings.Validate();
  var json=CompositionState.Merge(null,settings);var restored=CompositionState.Read(json)!;
  Require(props.Select(p=>(double)p!.GetValue(restored)!).SequenceEqual(new[]{.65,.2}),"Project composition save/reopen retains both controls");
  using(var preset=JsonDocument.Parse(LookPresets.Serialize(PresetKind.Look,"Glossy floor",settings))){var values=preset.RootElement.GetProperty("Values");Require(values.GetProperty(names[0]).GetDouble()==.65&&values.GetProperty(names[1]).GetDouble()==.2,"Look preset contains both authored reflection controls");}
  using(var preset=JsonDocument.Parse(LookPresets.Serialize(PresetKind.Look,"Original",defaults)))Require(names.All(n=>!preset.RootElement.GetProperty("Values").TryGetProperty(n,out _)),"Default Look preset omits unused reflection controls");
  foreach(var p in props)foreach(var invalid in new[]{-.01,1.01,double.NaN,double.PositiveInfinity}){
   var s=new CompositionSettings();p!.SetValue(s,invalid);var rejected=false;try{s.Validate();}catch(InvalidDataException){rejected=true;}
   Require(rejected,p.Name+" rejects "+invalid);
  }
  // The built-in White world look starts with a polished floor; every other built-in look and a user's saved file stay as they were.
  var white=BuiltInPresets.Find(PresetKind.Look,"Built-in / White world")?.Settings;
  Require(white is {WhiteWorldAmount:1,WhiteWorldReflectionAmount:.35,WhiteWorldReflectionSoftness:.2},"Built-in White world preset sets Floor reflections 0.35 and softness 0.2");
  Require(BuiltInPresets.For(PresetKind.Look).Where(p=>p.Name!="White world").All(p=>p.Settings.WhiteWorldReflectionAmount==0&&p.Settings.WhiteWorldReflectionSoftness==0),"Other built-in looks keep reflections off");
  {
   var saved=LookPresets.Serialize(PresetKind.Look,"White world",new CompositionSettings{WhiteWorldAmount=1});
   using var doc=JsonDocument.Parse(saved);Require(!doc.RootElement.GetProperty("Values").TryGetProperty(names[0],out _),"A user's saved White world look without reflections keeps its file fields");
  }
  // Raster reflections march a buffer of at most ~1920x1080, so 1080p and 4K exports (supersampled 2x) trace the same rays as each other.
  Require(GpuWorldRenderer.WhiteReflectionBufferSize(960,540)==(960,540)&&GpuWorldRenderer.WhiteReflectionBufferSize(1280,720)==(1280,720),"Small frames march reflections at full resolution");
  Require(GpuWorldRenderer.WhiteReflectionBufferSize(3840,2160)==(1920,1080)&&GpuWorldRenderer.WhiteReflectionBufferSize(7680,4320)==(1920,1080)&&GpuWorldRenderer.WhiteReflectionBufferSize(2560,1440)==(1920,1080),"Large and supersampled frames march reflections in a 1920x1080 buffer");
  File.WriteAllText(Path.Combine(output,"cpu-checks.json"),JsonSerializer.Serialize(checks,new JsonSerializerOptions{WriteIndented=true}));
 }
 internal static void ShaderContracts(string source,string output)
 {
  var text=File.ReadAllText(source);var checks=new List<string>();var folder=Path.GetDirectoryName(Path.GetFullPath(source))!;
  void Require(bool ok,string label){if(!ok)throw new InvalidOperationException(label);checks.Add(label);}
  Require(text.Contains("bounce==0&&whiteWorldHit&&uWhiteWorldReflectionAmount>0.0&&uMaxBounces>0&&ng.z>0.65"),"Coat is gated to camera-visible upward world surfaces and available bounce transport");
  Require(text.Contains("vec3 wh=ggxHalf(ng,V,wa);vec3 wl=reflect(-V,wh)")&&text.Contains("o=po;d=wl;continue;"),"Reflection direction enters existing scene traversal, rather than a shadow or screen-space substitute");
  Require(text.Contains("c=c*(1.0-whiteWorldReflection)+max(vec3(0.0),fog(radiance,firstHit)-fog(vec3(0.0),firstHit))"),"Reflected RGB is combined after the white-map luminance treatment, with fog added once");
  Require(text.Contains("if(bounce==0||whiteWorldReflection<=0.0)whiteWorldHit=false"),"Reflected translucent surfaces preserve the white floor classification while disabled coats retain prior behaviour");
  Require(text.Contains("uWhiteWorldReflectionSoftness\"),(float)lens.WhiteWorldReflectionSoftness")&&text.Contains("mix(0.04,0.8,uWhiteWorldReflectionSoftness)"),"Authored softness reaches the GGX roughness lobe");
  // Reflected rays see the white world: map surfaces hit straight from the coat are whitened like camera hits, and a miss sees the white sky.
  Require(text.Contains("bool whiteHere=GATE_WHITE&&matGroup[tr.w]==0u&&(bounce==0||bounce==1&&uWhiteReflectFix&&whiteWorldReflection>0.0);"),"Map surfaces seen in the coat reflection take the white material");
  Require(text.Contains("if(bounce==1&&uWhiteReflectFix&&whiteWorldReflection>0.0){reflectWhite=false;radiance+=through*mix(sky(d),vec3(1.0),uWhiteWorldAmount);}"),"Coat rays that miss reflect the white sky");
  Require(text.Contains("if(reflectWhite){"),"Reflected map surfaces get the white-map luminance treatment");
  Require(text.Contains("GL.Uniform1(U(\"uWhiteReflectFix\"),Environment.GetEnvironmentVariable(\"MVM_WHITE_REFLECT_TRACE_FIX_OFF\")!=\"1\"?1:0)"),"MVM_WHITE_REFLECT_TRACE_FIX_OFF=1 restores the previous reflected content");
  var panel=File.ReadAllText(Path.Combine(folder,"CompositionPanel.cs"));
  Require(!panel.Contains("Requires Render Preview or a path-traced export",StringComparison.Ordinal),"The Floor reflections tooltip no longer says reflections need Render Preview or path tracing");
  var note=System.Text.RegularExpressions.Regex.Matches(panel,@"worldStyle\.Children\.Add\(Props\.Note\(""([^""]*)""\)\)").Select(m=>m.Groups[1].Value).ToArray();
  Require(note.Length==1&&!note[0].Contains("Render Preview",StringComparison.Ordinal)&&note[0].Contains("Lit viewport",StringComparison.Ordinal)&&note[0].Contains("Fast renders",StringComparison.Ordinal)&&note[0].Contains("path-traced",StringComparison.Ordinal),"The World style panel note says Floor reflections show in the Lit viewport, Fast renders and path-traced renders");
  var raster=Path.Combine(folder,"GpuWhiteReflections.cs");
  var rasterText=File.Exists(raster)?File.ReadAllText(raster):"";
  Require(rasterText.Contains("MVM_WHITE_REFLECT_RASTER_OFF",StringComparison.Ordinal),"Raster floor reflections have their escape hatch");
  Require(rasterText.Contains("float gap=wd-sd;bool actor=gap>5.0;float hitThick=actor&&wasFront?max(thick,min(gap,30.0)):thick;wasFront=actor&&(wasFront||z<sd+0.5);",StringComparison.Ordinal),"Rays passing behind a player's front surface (but in front of the map) hit the player");
  Require(rasterText.Contains("bool behind=!front&&actor&&z>wd+0.5&&z-wd<thick;",StringComparison.Ordinal)&&rasterText.Contains("m=textureLod(uMapColor,hitUv,l);",StringComparison.Ordinal),"Rays reaching the map hidden behind a player reflect it with the surrounding map's colour");
  Require(rasterText.Contains("outColor=vec4(hs.rgb/hs.a,w*clamp(hs.a/max(fs,1e-4),0.0,1.0));",StringComparison.Ordinal),"Softness blurs reflection coverage together with its colour");
  var renderer=File.ReadAllText(Path.Combine(folder,"GpuWorldRenderer.cs"));
  Require(renderer.Contains("if(whiteReflect){DrawSorted(translucent.GetRange(0,mapTranslucent));DrawWhiteReflections(",StringComparison.Ordinal)&&renderer.Contains("else DrawSorted(translucent);",StringComparison.Ordinal),"Reflections lie over the map's translucent floor decals; without them translucency draws in one pass as before");
  File.WriteAllText(Path.Combine(output,"shader-contracts.json"),JsonSerializer.Serialize(checks,new JsonSerializerOptions{WriteIndented=true}));
 }
 // ---- GPU
 static int Changed(byte[] a,byte[] b,int tolerance=2){var n=0;for(var i=0;i+3<a.Length;i+=4)if(Math.Abs(a[i]-b[i])>tolerance||Math.Abs(a[i+1]-b[i+1])>tolerance||Math.Abs(a[i+2]-b[i+2])>tolerance)n++;return n;}
 static int Chroma(byte[] p,int i)=>Math.Max(p[i],Math.Max(p[i+1],p[i+2]))-Math.Min(p[i],Math.Min(p[i+1],p[i+2]));
 // Pixels where a near-grey (white) floor picks up colour once reflections are on: players reflected in the floor.
 static int Coloured(byte[] off,byte[] on){var n=0;for(var i=0;i+3<off.Length;i+=4)if(Chroma(off,i)<14&&Chroma(on,i)>=Chroma(off,i)+10)n++;return n;}
 // Mean colourfulness of the pixels reflections changed: the reflected original (textured) map is more colourful than the white world.
 static double ChangedChroma(byte[] off,byte[] on){double sum=0;var n=0;for(var i=0;i+3<off.Length;i+=4)if(Math.Abs(off[i]-on[i])>4||Math.Abs(off[i+1]-on[i+1])>4||Math.Abs(off[i+2]-on[i+2])>4){sum+=Chroma(on,i);n++;}return n==0?0:sum/n;}
 static double Luma(byte[] p,int i)=>.0722*p[i]+.7152*p[i+1]+.2126*p[i+2];
 static double MeanLuma(byte[] p){double s=0;for(var i=0;i+3<p.Length;i+=4)s+=Luma(p,i);return s/(p.Length/4);}
 static int Darker(byte[] off,byte[] on,double by){var n=0;for(var i=0;i+3<off.Length;i+=4)if(Luma(off,i)-Luma(on,i)>=by)n++;return n;}
 // Reflected-pixel shape against the reflection-free frame: boundaries between reflected and unreflected pixels per reflected pixel,
 // the reflection's gradient relative to its own strength (hard edges are high), and its horizontal second difference relative to its
 // strength (vertical streaks and column fragments are high).
 internal sealed record ReflectionShape(int Changed,double TransitionsPerChanged,double EdgeContrast,double Streaks);
 static ReflectionShape Shape(byte[] off,byte[] on,int w,int h)
 {
  var d=new double[w*h];var c=new bool[w*h];for(var i=0;i<w*h;i++){d[i]=Luma(on,i*4)-Luma(off,i*4);c[i]=Math.Abs(d[i])>4;}
  int n=c.Count(v=>v),t=0;double g=0,s=0,l=0,ls=0;
  for(var y=0;y<h;y++)for(var x=0;x<w;x++){var i=y*w+x;if(x+1<w&&c[i]!=c[i+1])t++;if(y+1<h&&c[i]!=c[i+w])t++;
   if(x+1<w&&y+1<h&&(c[i]||c[i+1]||c[i+w])){g+=Math.Abs(d[i+1]-d[i])+Math.Abs(d[i+w]-d[i]);s+=Math.Abs(d[i]);}
   if(x>0&&x+1<w&&(c[i]||c[i-1]||c[i+1])){l+=Math.Abs(d[i+1]-2*d[i]+d[i-1]);ls+=Math.Abs(d[i]);}}
  return new(n,t/(double)Math.Max(n,1),g/Math.Max(s,1e-9),l/Math.Max(ls,1e-9));
 }
 static byte[] Box(byte[] p,int w,int h,int f)
 {
  if(f==1)return p;int ow=w/f,oh=h/f;var o=new byte[ow*oh*4];
  for(var y=0;y<oh;y++)for(var x=0;x<ow;x++)for(var k=0;k<4;k++){var sum=0;for(var j=0;j<f;j++)for(var i=0;i<f;i++)sum+=p[((y*f+j)*w+x*f+i)*4+k];o[(y*ow+x)*4+k]=(byte)((sum+f*f/2)/(f*f));}
  return o;
 }
 static string Sha(byte[] p)=>Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(p));
 internal static async Task RunGpuAsync(string replay,string root,int player,long ms)
 {
  root=Path.GetFullPath(root);if(Directory.Exists(root)||File.Exists(root))throw new IOException("Verification output must be new.");Directory.CreateDirectory(root);
  if(!NativePlacement.Available)throw new InvalidOperationException("Set MVM_OFFSCREEN=1.");Environment.SetEnvironmentVariable("MVM_GL_46","1");
  var checks=new List<string>();var results=new List<object>();void Check(bool ok,string name){if(!ok)throw new InvalidDataException(name);checks.Add(name);}
  var pack=ReplayPacks.ForSha(ProjectSession.Hash(replay))??throw new InvalidDataException("Unknown replay.");ReplayPacks.Activate(pack);
  var map=ReplayPacks.MapFor(pack)??throw new InvalidDataException("Replay has no map pack.");var clip=ReplayClip.MatchOnly(map,replay);var scene=await ReplayViewerLauncher.LoadMapSceneAsync(map);WorldRays.Bind(scene);
  var state=RecordedPlayers.LoadBundled().AnimationAt(player,ms)??throw new InvalidDataException("The player has no recorded body at that time.");var feet=RecordedPlayers.PresentationRoot(state);
  var eye=WorldRays.Current!.ClearView(feet+new Vector3D(0,0,120),380);var look=feet+new Vector3D(0,0,30)-eye;look.Normalize();
  var frame=clip.SeekWorld(ms) with{Camera=new CameraPose(eye.X,eye.Y,eye.Z,Math.Atan2(look.X,look.Y)*180/Math.PI,Math.Asin(look.Z)*180/Math.PI,0,75),FirstPersonWeapon=false};
  var gpu=new GpuReplayViewport(scene);var viewer=new Window{Content=gpu,ShowActivated=false,ShowInTaskbar=false,WindowStartupLocation=WindowStartupLocation.Manual,Left=NativePlacement.Left,Top=NativePlacement.Top,Width=960,Height=540};
  gpu.SetReplayFrame(frame);viewer.Show();for(var tries=0;tries<200&&gpu.RenderCallbacks<2;tries++)await Task.Delay(50);
  void Save(string name,byte[] pixels,int w,int h){var bitmap=BitmapSource.Create(w,h,96,96,PixelFormats.Bgra32,null,pixels,w*4);var encoder=new PngBitmapEncoder();encoder.Frames.Add(BitmapFrame.Create(bitmap));NativeStage.WriteAtomicFile(Path.Combine(root,name+".png"),encoder.Save);}
  static void Env(string name,bool on)=>Environment.SetEnvironmentVariable(name,on?"1":null);
  var baseline=new CompositionSettings{WhiteWorldAmount=1,AdaptiveSampling=false};var reflecting=baseline with{WhiteWorldReflectionAmount=.35,WhiteWorldReflectionSoftness=.2};
  try
  {
   RenderSettings.Quality=0;
   // Lit viewport: the live draw reads the project composition.
   async Task<(byte[] Pixels,int W,int H)> Lit(string name,CompositionSettings c){RenderSettings.Composition=c;gpu.SetReplayFrame(frame);await gpu.CaptureGpuPixelsAsync();var r=await gpu.CaptureGpuPixelsAsync();Save(name,r.Pixels,r.Width,r.Height);return r;}
   async Task<byte[]> Fast(string name,CompositionSettings c,int w=640,int h=360,bool save=true){var p=await gpu.CaptureExportFrameAsync(frame,w,h,CancellationToken.None,false,null,c).WaitAsync(TimeSpan.FromMinutes(5));if(save)Save(name,p,w,h);return p;}
   async Task<byte[]> Traced(string name,CompositionSettings c){var p=await gpu.CapturePathTracedFrameAsync(frame,320,180,16,null,false,c).WaitAsync(TimeSpan.FromMinutes(10));Save(name,p,320,180);return p;}
   var litOff=await Lit("lit-off",baseline);var litOn=await Lit("lit-on",reflecting);Env("MVM_WHITE_REFLECT_RASTER_OFF",true);var litHatch=await Lit("lit-on-raster-off",reflecting);Env("MVM_WHITE_REFLECT_RASTER_OFF",false);
   var litHidden=await Lit("lit-preview-off",reflecting with{PreviewEnabled=false});var litPlain=await Lit("lit-preview-off-plain",new CompositionSettings{PreviewEnabled=false});
   // The live viewport repeats within 2/255 (two live frames of the same scene differ by small steps on the player); exports are byte-exact.
   Check(Changed(litOff.Pixels,litHatch.Pixels)==0,"Lit viewport: MVM_WHITE_REFLECT_RASTER_OFF=1 renders the reflection-free frame (within 2/255)");
   Check(Changed(litHidden.Pixels,litPlain.Pixels)==0,"Lit viewport: with the Look preview off, white world and its reflections stay hidden");
   var litChanged=Changed(litOff.Pixels,litOn.Pixels);var litColoured=Coloured(litOff.Pixels,litOn.Pixels);var litPixels=litOff.W*litOff.H;
   Check(litChanged>litPixels/200,"Lit viewport: Floor reflections change the white floor");
   Check(litColoured>=40,"Lit viewport: the player's colours appear reflected in the white floor");
   var fastOff=await Fast("fast-off",baseline);var fastZero=await Fast("fast-zero",reflecting with{WhiteWorldReflectionAmount=0});var fastOn=await Fast("fast-on",reflecting);
   Env("MVM_WHITE_REFLECT_RASTER_OFF",true);var fastHatch=await Fast("fast-on-raster-off",reflecting);Env("MVM_WHITE_REFLECT_RASTER_OFF",false);var fastAgain=await Fast("fast-on-again",reflecting);
   Check(fastOff.AsSpan().SequenceEqual(fastZero)&&fastOff.AsSpan().SequenceEqual(fastHatch),"Fast export: reflection 0 and MVM_WHITE_REFLECT_RASTER_OFF=1 render the reflection-free frame byte-for-byte");
   Check(fastOn.AsSpan().SequenceEqual(fastAgain),"Fast export: floor reflections are deterministic");
   var fastChanged=Changed(fastOff,fastOn);var fastColoured=Coloured(fastOff,fastOn);
   Check(fastChanged>640*360/200,"Fast export: Floor reflections change the white floor");Check(fastColoured>=40,"Fast export: the player's colours appear reflected in the white floor");
   var sharp=await Fast("fast-on-sharp",reflecting with{WhiteWorldReflectionSoftness=0});var soft=await Fast("fast-on-soft",reflecting with{WhiteWorldReflectionSoftness=1});
   Check(!sharp.AsSpan().SequenceEqual(soft),"Fast export: reflection softness changes the reflection");
   // The player's reflection is one coherent shape (not streaks and fragments), and softness softens its edges, not only its colour.
   var quality=new{Default=Shape(fastOff,fastOn,640,360),Sharp=Shape(fastOff,sharp,640,360),Soft=Shape(fastOff,soft,640,360)};
   File.WriteAllText(Path.Combine(root,"reflection-shape.json"),JsonSerializer.Serialize(quality,new JsonSerializerOptions{WriteIndented=true}));
   // The previous single-pass reflection measured 0.26 (default) and 0.34 (sharp) here.
   Check(quality.Default.Streaks<.18&&quality.Sharp.Streaks<.3,"Fast export: the reflection is coherent rather than vertical streaks and column fragments");
   Check(quality.Soft.EdgeContrast<quality.Sharp.EdgeContrast*.45,"Fast export: higher softness reduces the reflection's edge contrast");
   // Cost and resolution: the Lit viewport frame time with and without reflections, the reflection pass alone, and 1080p/4K export frames.
   async Task<double> LitMs(CompositionSettings c){RenderSettings.Composition=c;gpu.SetReplayFrame(frame);for(var i=0;i<6;i++)await gpu.CaptureGpuPixelsAsync();var ms=new List<double>();for(var i=0;i<30;i++){await gpu.CaptureGpuPixelsAsync();ms.Add(gpu.LastGpuFrameMs);}ms.Sort();return ms[ms.Count/2];}
   var litMsOff=await LitMs(baseline);var litMsOn=await LitMs(reflecting);var renderer=gpu.Renderer!;
   GpuWorldRenderer.TimeWhiteReflections=true;double litPassMs;try{await LitMs(reflecting);litPassMs=renderer.LastWhiteReflectionMs;}finally{GpuWorldRenderer.TimeWhiteReflections=false;}var litBuffer=renderer.LastWhiteReflectionBuffer;
   async Task<(double Seconds,double PassMs,(int,int) Buffer,byte[] Pixels)> Timed(string name,CompositionSettings c,int w,int h,bool save){
    await Fast(name+"-warm",c,w,h,false);var clock=System.Diagnostics.Stopwatch.StartNew();var p=await Fast(name,c,w,h,save);var seconds=clock.Elapsed.TotalSeconds;
    GpuWorldRenderer.TimeWhiteReflections=true;double pass;try{await Fast(name+"-timed",c,w,h,false);pass=c.WhiteWorldReflectionAmount>0?renderer.LastWhiteReflectionMs:0;}finally{GpuWorldRenderer.TimeWhiteReflections=false;}
    return (seconds,pass,c.WhiteWorldReflectionAmount>0?renderer.LastWhiteReflectionBuffer:(0,0),p);}
   var hd0=await Timed("fast-1080p-off",baseline,1920,1080,false);var hd1=await Timed("fast-1080p-on",reflecting,1920,1080,true);
   var uhd0=await Timed("fast-4k-off",baseline,3840,2160,false);var uhd1=await Timed("fast-4k-on",reflecting,3840,2160,true);
   var sd0=await Fast("fast-720p-off",baseline,1280,720,false);var sd1=await Fast("fast-720p-on",reflecting,1280,720,true);
   // The 4K and 1080p reflections against the 720p one, all box-filtered to 640x360: same shape and tone (relative to the reflection's own strength).
   var ref0=Box(sd0,1280,720,2);var ref1=Box(sd1,1280,720,2);
   double Mismatch(byte[] off,byte[] on,int w,int h,int f){var a=Box(off,w,h,f);var b=Box(on,w,h,f);double diff=0,mag=0;for(var i=0;i+3<ref0.Length;i+=4){var r=Luma(ref1,i)-Luma(ref0,i);var o=Luma(b,i)-Luma(a,i);diff+=Math.Abs(r-o);mag+=Math.Abs(r);}return diff/Math.Max(mag,1e-9);}
   var mismatch4k=Mismatch(uhd0.Pixels,uhd1.Pixels,3840,2160,6);var mismatch1080=Mismatch(hd0.Pixels,hd1.Pixels,1920,1080,3);
   var cost=new{LitWindow=new{litOff.W,litOff.H},LitBuffer=new{litBuffer.Width,litBuffer.Height},LitGpuFrameMsOff=litMsOff,LitGpuFrameMsOn=litMsOn,LitReflectionPassMs=litPassMs,
    Export1080p=new{SecondsOff=hd0.Seconds,SecondsOn=hd1.Seconds,hd1.PassMs,Buffer=hd1.Buffer.ToString()},Export4K=new{SecondsOff=uhd0.Seconds,SecondsOn=uhd1.Seconds,uhd1.PassMs,Buffer=uhd1.Buffer.ToString()},
    ReflectionMismatch4KTo720p=mismatch4k,ReflectionMismatch1080pTo720p=mismatch1080};
   File.WriteAllText(Path.Combine(root,"reflection-cost.json"),JsonSerializer.Serialize(cost,new JsonSerializerOptions{WriteIndented=true}));
   Check(hd1.Buffer==(1920,1080)&&uhd1.Buffer==(1920,1080),"1080p and 4K exports (supersampled) march the same 1920x1080 reflection buffer");
   Check(litPassMs<8&&hd1.PassMs<40&&uhd1.PassMs<60,"The reflection pass stays far from a long-dispatch limit (Lit < 8 ms, 1080p < 40 ms, 4K < 60 ms per frame)");
   Check(mismatch4k<.35&&mismatch1080<.35,"The 4K and 1080p reflections match the 720p one once scaled down");
   var traceOff=await Traced("traced-off",baseline);Env("MVM_WHITE_REFLECT_TRACE_FIX_OFF",true);var traceOffOld=await Traced("traced-off-fix-off",baseline);var traceOnOld=await Traced("traced-on-fix-off",reflecting);Env("MVM_WHITE_REFLECT_TRACE_FIX_OFF",false);
   var traceOn=await Traced("traced-on",reflecting);
   Check(traceOff.AsSpan().SequenceEqual(traceOffOld),"Traced: without reflections the reflected-ray fix changes nothing");
   Check(!traceOn.AsSpan().SequenceEqual(traceOnOld),"Traced: MVM_WHITE_REFLECT_TRACE_FIX_OFF=1 selects the previous reflected content");
   var chromaNew=ChangedChroma(traceOff,traceOn);var chromaOld=ChangedChroma(traceOff,traceOnOld);
   Check(chromaNew<chromaOld,"Traced: the reflection shows the white world rather than the original textured map");
   var meanOn=MeanLuma(traceOn)-MeanLuma(traceOff);var meanOld=MeanLuma(traceOnOld)-MeanLuma(traceOff);var traceDarker=Darker(traceOff,traceOn,6);
   Check(Math.Abs(meanOn)<Math.Abs(meanOld)&&Math.Abs(meanOn)<2,"Traced: the white floor keeps its brightness under the reflection (the previous coat reflected the darker textured map)");
   Check(traceDarker>=200,"Traced: darker reflected detail (the player) appears in the white floor");
   results.Add(new{Shape=quality,Cost=cost,Lit=new{litOff.W,litOff.H,Changed=litChanged,Coloured=litColoured,Off=Sha(litOff.Pixels),On=Sha(litOn.Pixels)},Fast=new{Changed=fastChanged,Coloured=fastColoured,Off=Sha(fastOff),On=Sha(fastOn)},
    Traced=new{ChangedChromaFixed=chromaNew,ChangedChromaPrevious=chromaOld,MeanLumaChange=meanOn,MeanLumaChangePrevious=meanOld,Darker=traceDarker,Changed=Changed(traceOff,traceOn),Coloured=Coloured(traceOff,traceOn),Off=Sha(traceOff),On=Sha(traceOn),OnPrevious=Sha(traceOnOld)}});
   File.WriteAllText(Path.Combine(root,"verification.json"),JsonSerializer.Serialize(new{Passed=true,Player=player,TimeMs=ms,frame.Camera,Checks=checks,Results=results,Gpu=gpu.GpuName,Scope="One recorded player on Haven; Lit viewport at the window size, Fast export 640x360 (plus 720p, 1080p and 4K for cost and resolution), path tracer 320x180 at 16 samples."},new JsonSerializerOptions{WriteIndented=true}));
  }
  finally{Environment.SetEnvironmentVariable("MVM_WHITE_REFLECT_RASTER_OFF",null);Environment.SetEnvironmentVariable("MVM_WHITE_REFLECT_TRACE_FIX_OFF",null);gpu.Stop();viewer.Close();}
 }
}
