using System.Reflection;
using System.Text.Json;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
namespace ValorantMvm;

// Blood on a white world (BloodFx.cs): pools and splatter keep their red over Look > World style 'White world' in raster (Lit, Fast) and
// the tracer; MVM_BLOOD_WHITE_WORLD_OFF=1 restores the bleached look.
// Run (CPU, no GL context): the shader contracts of the three programs that draw it. --verify-blood-white-world <new-dir>
// RunGpuAsync (offscreen GPU): a recorded kill's floor pool and wall splatter on Haven, with and without white world, blood, floor
// reflections and the escape hatch. Every frame's hash is written before any check, so a run of the previous build is the 'before'
// reference: passing its folder proves frames without blood or without white world (and the hatch) are byte-identical to it.
// --verify-blood-white-world-gpu <replay.vrf> <new-dir> [before-dir]
static class BloodWhiteWorldVerification
{
 const BindingFlags Any=BindingFlags.Static|BindingFlags.Public|BindingFlags.NonPublic;
 // Line endings follow each source file, so shader text is compared with them normalised.
 static string Const(Type type,string name)=>(type.GetField(name,Any)?.GetRawConstantValue() as string??throw new InvalidDataException(type.Name+"."+name+" is missing.")).ReplaceLineEndings("\n");
 static string Between(string text,string start,string end){var a=text.IndexOf(start,StringComparison.Ordinal);if(a<0)return "";var b=text.IndexOf(end,a,StringComparison.Ordinal);return b<0?"":text[a..(b+end.Length)];}
 static bool Before(string text,string first,string second){var a=text.IndexOf(first,StringComparison.Ordinal);var b=text.IndexOf(second,StringComparison.Ordinal);return a>=0&&b>a;}
 internal static int Run(string output)
 {
  Directory.CreateDirectory(output);var checks=new List<string>();
  void Check(bool ok,string name){if(!ok)throw new InvalidDataException("Blood on white world failed: "+name);checks.Add(name);}
  var renderer=typeof(GpuWorldRenderer);var world=Const(renderer,"FragmentShader");var trace=Const(renderer,"TraceShader");var composite=Const(renderer,"WhiteSsrCompositeFragment");
  // Escape hatch, read every frame so a running viewport can compare both looks.
  var off=typeof(BloodFx).GetProperty("WhiteWorldOff",Any);var saved=Environment.GetEnvironmentVariable("MVM_BLOOD_WHITE_WORLD_OFF");
  try
  {
   Environment.SetEnvironmentVariable("MVM_BLOOD_WHITE_WORLD_OFF","1");var on1=off?.GetValue(null) is true;Environment.SetEnvironmentVariable("MVM_BLOOD_WHITE_WORLD_OFF",null);var on0=off?.GetValue(null) is true;
   Check(off is not null&&on1&&!on0,"MVM_BLOOD_WHITE_WORLD_OFF=1 selects the previous (bleached) look");
  }
  finally{Environment.SetEnvironmentVariable("MVM_BLOOD_WHITE_WORLD_OFF",saved);}
  // Raster: the white target is stained by the blood coverage the world pass already computed, so the white map's shading (taken from the
  // lit, blood-darkened colour) keeps its shadows and the stain fades in with White world rather than jumping.
  Check(world.Contains("uniform bool uBloodWhiteWorld;",StringComparison.Ordinal),"Raster world shader takes the blood-on-white switch");
  Check(world.Contains("bloodCover=b;",StringComparison.Ordinal)&&Before(world,"bloodCover=b;","vec3 white=vec3(0.75+1.5*light/(1.0+light));"),"Raster keeps the blood coverage for the white-world step");
  Check(Before(world,"vec3 white=vec3(0.75+1.5*light/(1.0+light));","wv*=bloodStain(bloodCover,waveDesat);")&&Before(world,"wv*=bloodStain(bloodCover,waveDesat);","outColor.rgb=mix(outColor.rgb,wv,uWhiteWorldAmount);"),"Raster stains the white target after the white-world treatment is computed");
  Check(world.Contains("if(uBloodWhiteWorld&&bloodCover>0.0)wv*=bloodStain(bloodCover,waveDesat);",StringComparison.Ordinal),"Raster stains only blood pixels and only with the switch on (other frames are untouched)");
  var stain=Between(world,"vec3 bloodStain(","}");
  Check(stain.Contains("uBloodStain",StringComparison.Ordinal)&&world.Contains("outColor.rgb*=mix(vec3(1.0),uBloodStain,b)",StringComparison.Ordinal)&&BloodFx.Stain(new CompositionSettings()).SequenceEqual(new[]{.42f,.035f,.04f}),"The white-world stain is the same colour the map's blood uses (the original red by default)");
  Check(stain.Length>0&&stain==Between(trace,"vec3 bloodStain(","}"),"Raster and tracer share one stain function (colour-wave drain included)");
  // Tracer: the camera hit's coverage carried to the white-map treatment.
  Check(trace.Contains("uniform bool uBloodWhiteWorld;",StringComparison.Ordinal)&&trace.Contains("if(whiteHere&&bounce==0&&uBloodWhiteWorld)whiteBlood=b;",StringComparison.Ordinal),"Tracer records blood coverage on camera-visible white map hits");
  Check(Before(trace,"vec3 white=vec3(0.75+1.5*light/(1.0+light));","if(whiteBlood>0.0)white*=bloodStain(whiteBlood,whiteWave);")&&Before(trace,"if(whiteBlood>0.0)white*=bloodStain(whiteBlood,whiteWave);","c=mix(c,white,uWhiteWorldAmount);"),"Tracer stains the white target before mixing it in");
  // Wet, not bleached: the white floor coat stays as a faint sheen over blood instead of washing it pink.
  Check(trace.Contains("if(whiteBlood>0.0)whiteWorldReflection*=1.0-0.75*whiteBlood;",StringComparison.Ordinal),"Tracer: the white floor coat thins over blood");
  Check(composite.Contains("if(uBloodWhiteWorld&&uBloodCount>0)w*=1.0-0.75*blood(p,ng);",StringComparison.Ordinal)&&Before(composite,"w*=1.0-0.75*blood(p,ng);","if(w<=0.002)discard;"),"Raster: the floor reflection thins over blood");
  var bloodFn=Between(world,"float blood(vec3 p,vec3 n){","return cover;}");var noiseFn=Between(world,"float turfNoise(vec2 p){","}");
  Check(bloodFn.Length>0&&bloodFn==Between(composite,"float blood(vec3 p,vec3 n){","return cover;}")&&noiseFn==Between(composite,"float turfNoise(vec2 p){","}"),"The reflection composite places blood exactly where the world pass does");
  File.WriteAllText(Path.Combine(output,"blood-white-world-cpu.json"),JsonSerializer.Serialize(new{Passed=true,Checks=checks},new JsonSerializerOptions{WriteIndented=true}));return 0;
 }
 // ---- GPU
 // Captures are BGRA. A blood pixel is clearly red: red channel well above green and blue.
 static bool Red(byte[] p,int i)=>p[i+2]>=45&&p[i+2]>=2.2*p[i+1]&&p[i+2]>=2.2*p[i];
 static double Luma(byte[] p,int i)=>.0722*p[i]+.7152*p[i+1]+.2126*p[i+2];
 static bool Differs(byte[] a,byte[] b,int i,int tol)=>Math.Abs(a[i]-b[i])>tol||Math.Abs(a[i+1]-b[i+1])>tol||Math.Abs(a[i+2]-b[i+2])>tol;
 static string Sha(byte[] p)=>Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(p));
 internal static async Task RunGpuAsync(string replay,string root,string? before)
 {
  root=Path.GetFullPath(root);if(Directory.Exists(root)||File.Exists(root))throw new IOException("Verification output must be new.");Directory.CreateDirectory(root);
  if(!NativePlacement.Available)throw new InvalidOperationException("Set MVM_OFFSCREEN=1.");Environment.SetEnvironmentVariable("MVM_GL_46","1");Environment.SetEnvironmentVariable("MVM_BLOOD_WHITE_WORLD_OFF",null);
  var checks=new List<string>();void Check(bool ok,string name){if(!ok)throw new InvalidDataException(name);checks.Add(name);}
  var pack=ReplayPacks.ForSha(ProjectSession.Hash(replay))??throw new InvalidDataException("Unknown replay.");ReplayPacks.Activate(pack);
  var map=ReplayPacks.MapFor(pack)??throw new InvalidDataException("Replay has no map pack.");var clip=ReplayClip.MatchOnly(map,replay);var scene=await ReplayViewerLauncher.LoadMapSceneAsync(map);WorldRays.Bind(scene);
  // Haven: the Wraith kill at 1086569 ms, 4.5 s later (pool spread, splatter on the wall beside it), looking down at both.
  const long ms=1091069;var frame=clip.SeekWorld(ms) with{Camera=new CameraPose(-229.6,3984.8,298.5,270,-26.49,0,62),FirstPersonWeapon=false};
  var gpu=new GpuReplayViewport(scene);var viewer=new Window{Content=gpu,ShowActivated=false,ShowInTaskbar=false,WindowStartupLocation=WindowStartupLocation.Manual,Left=NativePlacement.Left,Top=NativePlacement.Top,Width=960,Height=540};
  gpu.SetReplayFrame(frame);viewer.Show();for(var tries=0;tries<200&&gpu.RenderCallbacks<2;tries++)await Task.Delay(50);
  var frames=new Dictionary<string,string>();
  void Save(string name,byte[] pixels,int w,int h){frames[name]=Sha(pixels);var bitmap=BitmapSource.Create(w,h,96,96,PixelFormats.Bgra32,null,pixels,w*4);var encoder=new PngBitmapEncoder();encoder.Frames.Add(BitmapFrame.Create(bitmap));NativeStage.WriteAtomicFile(Path.Combine(root,name+".png"),encoder.Save);}
  static void Hatch(bool on)=>Environment.SetEnvironmentVariable("MVM_BLOOD_WHITE_WORLD_OFF",on?"1":null);
  var plain=new CompositionSettings{AdaptiveSampling=false};var white=plain with{WhiteWorldAmount=1};var blood=plain with{Blood=true};var both=white with{Blood=true};
  var glossy=both with{WhiteWorldReflectionAmount=.35,WhiteWorldReflectionSoftness=.2};var whiteGlossy=white with{WhiteWorldReflectionAmount=.35,WhiteWorldReflectionSoftness=.2};
  var decals=BloodFx.Active(both,ms);
  try
  {
   RenderSettings.Quality=0;
   async Task<byte[]> Fast(string name,CompositionSettings c,int w=640,int h=360){var p=await gpu.CaptureExportFrameAsync(frame,w,h,CancellationToken.None,false,null,c).WaitAsync(TimeSpan.FromMinutes(5));Save(name,p,w,h);return p;}
   async Task<byte[]> Traced(string name,CompositionSettings c,int w=320,int h=180,int spp=16){var p=await gpu.CapturePathTracedFrameAsync(frame,w,h,spp,null,false,c).WaitAsync(TimeSpan.FromMinutes(10));Save(name,p,w,h);return p;}
   async Task<byte[]> Lit(string name,CompositionSettings c){RenderSettings.Composition=c;gpu.SetReplayFrame(frame);await gpu.CaptureGpuPixelsAsync();var r=await gpu.CaptureGpuPixelsAsync();Save(name,r.Pixels,r.Width,r.Height);return r.Pixels;}
   // Every frame first (with the hatch where it should change nothing), then the hashes, then the checks.
   var f=new Dictionary<string,byte[]>();var t=new Dictionary<string,byte[]>();
   foreach(var (name,c) in new[]{("plain",plain),("white",white),("blood",blood),("both",both),("glossy",glossy),("white-glossy",whiteGlossy)}){f[name]=await Fast("fast-"+name,c);Hatch(true);f[name+"-hatch"]=await Fast("fast-"+name+"-hatch",c);Hatch(false);}
   foreach(var (name,c) in new[]{("plain",plain),("white",white),("blood",blood),("both",both),("glossy",glossy)}){t[name]=await Traced("traced-"+name,c);Hatch(true);t[name+"-hatch"]=await Traced("traced-"+name+"-hatch",c);Hatch(false);}
   var litBoth=await Lit("lit-both",both);Hatch(true);var litBothHatch=await Lit("lit-both-hatch",both);Hatch(false);var litBlood=await Lit("lit-blood",blood);
   // Larger stills to look at.
   await Fast("look-fast-white",white,1280,720);await Fast("look-fast-both",both,1280,720);await Fast("look-fast-glossy",glossy,1280,720);Hatch(true);await Fast("look-fast-both-hatch",both,1280,720);await Fast("look-fast-glossy-hatch",glossy,1280,720);Hatch(false);
   await Traced("look-traced-both",both,640,360,64);await Traced("look-traced-glossy",glossy,640,360,64);Hatch(true);await Traced("look-traced-glossy-hatch",glossy,640,360,64);Hatch(false);
   File.WriteAllText(Path.Combine(root,"frames.json"),JsonSerializer.Serialize(frames,new JsonSerializerOptions{WriteIndented=true}));
   Check(decals.Any(d=>d.Kind==0)&&decals.Any(d=>d.Kind==1),"The recorded kill leaves a floor pool and a wall splatter at this time");
   // Without blood, or without white world, the change does nothing (hatch on and off render the same bytes).
   foreach(var n in new[]{"plain","white","blood","white-glossy"})Check(f[n].AsSpan().SequenceEqual(f[n+"-hatch"]),"Fast: "+n+" frame is unchanged by MVM_BLOOD_WHITE_WORLD_OFF");
   foreach(var n in new[]{"plain","white","blood"})Check(t[n].AsSpan().SequenceEqual(t[n+"-hatch"]),"Traced: "+n+" frame is unchanged by MVM_BLOOD_WHITE_WORLD_OFF");
   var stats=new Dictionary<string,object>();
   // Blood pixels: red in the blood-only frame (the map here has no red of its own).
   int[] Mask(byte[] p){var m=new List<int>();for(var i=0;i+3<p.Length;i+=4)if(Red(p,i))m.Add(i);return m.ToArray();}
   int RedIn(byte[] p,int[] mask)=>mask.Count(i=>Red(p,i));
   var fm=Mask(f["blood"]);var tm=Mask(t["blood"]);var lm=Mask(litBlood);
   stats["FastBloodPixels"]=fm.Length;stats["TracedBloodPixels"]=tm.Length;stats["LitBloodPixels"]=lm.Length;stats["FastRedInPlain"]=RedIn(f["plain"],fm);stats["FastRedInWhite"]=RedIn(f["white"],fm);
   foreach(var n in new[]{"both","both-hatch","glossy","glossy-hatch"}){stats["FastRed_"+n]=RedIn(f[n],fm);stats["TracedRed_"+n]=RedIn(t[n],tm);}
   stats["LitRed_both"]=RedIn(litBoth,lm);stats["LitRed_both-hatch"]=RedIn(litBothHatch,lm);
   File.WriteAllText(Path.Combine(root,"stats.json"),JsonSerializer.Serialize(stats,new JsonSerializerOptions{WriteIndented=true}));
   Check(fm.Length>=400&&tm.Length>=60&&lm.Length>=400&&RedIn(f["plain"],fm)<fm.Length/20,"Blood is visible on the original map (raster, traced, Lit) where the map itself is not red");
   Check(RedIn(f["white"],fm)==0,"White world alone leaves those pixels white");
   Check(RedIn(f["both"],fm)>=fm.Length*.6,"Fast: blood stays red on the white world");
   Check(RedIn(f["glossy"],fm)>=fm.Length*.5,"Fast: blood stays red under white floor reflections");
   Check(RedIn(t["both"],tm)>=tm.Length*.5&&RedIn(t["glossy"],tm)>=tm.Length*.4,"Traced: blood stays red on the white world, with and without floor reflections");
   Check(RedIn(litBoth,lm)>=lm.Length*.6,"Lit viewport: blood stays red on the white world");
   Check(RedIn(f["both-hatch"],fm)<fm.Length*.1&&RedIn(t["both-hatch"],tm)<tm.Length*.1&&RedIn(litBothHatch,lm)<lm.Length*.1,"MVM_BLOOD_WHITE_WORLD_OFF=1 restores the bleached look");
   // Only blood pixels change against the white-world frame; they stay shaded (not black) and darker than the white floor around them.
   var changed=new List<int>();for(var i=0;i+3<f["both"].Length;i+=4)if(Differs(f["white"],f["both"],i,2))changed.Add(i);
   var bloodChanged=new HashSet<int>();for(var i=0;i+3<f["blood"].Length;i+=4)if(Differs(f["plain"],f["blood"],i,0))bloodChanged.Add(i);
   var outside=changed.Count(i=>!bloodChanged.Contains(i));stats["FastChangedByBlood"]=changed.Count;stats["FastChangedOutsideBlood"]=outside;
   Check(changed.Count>0&&outside==0,"Fast: on the white world blood changes only pixels blood changes on the original map");
   var redBoth=fm.Where(i=>Red(f["both"],i)).ToArray();var meanRed=redBoth.Average(i=>(double)f["both"][i+2]);var meanWhite=fm.Average(i=>Luma(f["white"],i));stats["FastMeanBloodRed"]=meanRed;stats["FastMeanWhiteUnderBlood"]=meanWhite;
   Check(meanRed>=60&&meanRed<meanWhite,"Fast: blood on white is a lit red, darker than the white floor under it");
   File.WriteAllText(Path.Combine(root,"stats.json"),JsonSerializer.Serialize(stats,new JsonSerializerOptions{WriteIndented=true}));
   if(before is { } b)
   {
    var old=JsonSerializer.Deserialize<Dictionary<string,string>>(File.ReadAllText(Path.Combine(Path.GetFullPath(b),"frames.json")))!;
    // Byte-identical to the previous build: every frame without blood or without white world, and the hatch's bloody white frames.
    foreach(var n in new[]{"fast-plain","fast-white","fast-blood","fast-white-glossy","traced-plain","traced-white","traced-blood","look-fast-white"})Check(old[n]==frames[n],n+" is byte-identical to the previous build");
    foreach(var n in new[]{"fast-both","fast-glossy","traced-both","traced-glossy","look-fast-both","look-fast-glossy","look-traced-glossy"})Check(old[n]==frames[n+"-hatch"],n+" with MVM_BLOOD_WHITE_WORLD_OFF=1 is byte-identical to the previous build");
   }
   File.WriteAllText(Path.Combine(root,"verification.json"),JsonSerializer.Serialize(new{Passed=true,TimeMs=ms,frame.Camera,Before=before,Checks=checks,Stats=stats,Gpu=gpu.GpuName,Scope="Haven, Wraith kill at 1086569 ms seen 4.5 s later; Fast 640x360 (and 1280x720 stills), path tracer 320x180 at 16 samples (and 640x360 at 64), Lit viewport at the window size."},new JsonSerializerOptions{WriteIndented=true}));
  }
  finally{Hatch(false);gpu.Stop();viewer.Close();}
 }
}
