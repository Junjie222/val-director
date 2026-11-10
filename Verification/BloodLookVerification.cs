using System.Text.Json;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
namespace ValorantMvm;

// Blood look (Scene > Blood, BloodFx.cs): pool size, splatter size, density, droplet size, reach, colour and seed, and the keyable amount.
// Offscreen GPU, the same recorded Haven kill as BloodWhiteWorldVerification: each setting changes the frame the way its control says,
// in Fast renders, the tracer and the Lit viewport; a keyed amount is sampled by replay time. Default settings are compared with the
// previous build by BloodWhiteWorldVerification (its frames.json), not here.
// --verify-blood-look-gpu <replay.vrf> <new-dir>
static class BloodLookVerification
{
 // Captures are BGRA.
 static bool Red(byte[] p,int i)=>p[i+2]>=45&&p[i+2]>=2.2*p[i+1]&&p[i+2]>=2.2*p[i];
 static bool Blue(byte[] p,int i)=>p[i]>=45&&p[i]>=1.6*p[i+2]&&p[i]>=1.15*p[i+1];
 static int Count(byte[] p,Func<byte[],int,bool> test){var n=0;for(var i=0;i+3<p.Length;i+=4)if(test(p,i))n++;return n;}
 static int Differ(byte[] a,byte[] b){var n=0;for(var i=0;i+3<a.Length;i+=4)if(a[i]!=b[i]||a[i+1]!=b[i+1]||a[i+2]!=b[i+2])n++;return n;}
 internal static async Task RunGpuAsync(string replay,string root)
 {
  root=Path.GetFullPath(root);if(Directory.Exists(root)||File.Exists(root))throw new IOException("Verification output must be new.");Directory.CreateDirectory(root);
  if(!NativePlacement.Available)throw new InvalidOperationException("Set MVM_OFFSCREEN=1.");Environment.SetEnvironmentVariable("MVM_GL_46","1");Environment.SetEnvironmentVariable("MVM_BLOOD_WHITE_WORLD_OFF",null);
  var checks=new List<string>();void Check(bool ok,string name){if(!ok)throw new InvalidDataException(name);checks.Add(name);}
  var pack=ReplayPacks.ForSha(ProjectSession.Hash(replay))??throw new InvalidDataException("Unknown replay.");ReplayPacks.Activate(pack);
  var map=ReplayPacks.MapFor(pack)??throw new InvalidDataException("Replay has no map pack.");var clip=ReplayClip.MatchOnly(map,replay);var scene=await ReplayViewerLauncher.LoadMapSceneAsync(map);WorldRays.Bind(scene);
  const long kill=1086569,ms=1091069;var frame=clip.SeekWorld(ms) with{Camera=new CameraPose(-229.6,3984.8,298.5,270,-26.49,0,62),FirstPersonWeapon=false};
  var gpu=new GpuReplayViewport(scene);var viewer=new Window{Content=gpu,ShowActivated=false,ShowInTaskbar=false,WindowStartupLocation=WindowStartupLocation.Manual,Left=NativePlacement.Left,Top=NativePlacement.Top,Width=960,Height=540};
  gpu.SetReplayFrame(frame);viewer.Show();for(var tries=0;tries<200&&gpu.RenderCallbacks<2;tries++)await Task.Delay(50);
  void Save(string name,byte[] pixels,int w,int h){var bitmap=BitmapSource.Create(w,h,96,96,PixelFormats.Bgra32,null,pixels,w*4);var encoder=new PngBitmapEncoder();encoder.Frames.Add(BitmapFrame.Create(bitmap));NativeStage.WriteAtomicFile(Path.Combine(root,name+".png"),encoder.Save);}
  var plain=new CompositionSettings{AdaptiveSampling=false};var blood=plain with{Blood=true};
  var looks=new (string Name,CompositionSettings Look)[]
  {
   ("default",blood),("seed",blood with{BloodSeed=7}),("pool-off",blood with{BloodPoolSize=0}),("splatter-off",blood with{BloodSplatterSize=0}),("amount-0",blood with{BloodAmount=0}),
   ("dense",blood with{BloodSplatterDensity=1}),("sparse",blood with{BloodSplatterDensity=0}),("droplets",blood with{BloodDropletSize=3}),("big",blood with{BloodPoolSize=2,BloodSplatterSize=2}),
   ("blue",blood with{BloodRed=.09,BloodGreen=.24,BloodBlue=.75}),("blue-white",blood with{BloodRed=.09,BloodGreen=.24,BloodBlue=.75,WhiteWorldAmount=1})
  };
  try
  {
   RenderSettings.Quality=0;
   async Task<byte[]> Fast(string name,CompositionSettings c,int w=640,int h=360){c.Validate();var p=await gpu.CaptureExportFrameAsync(frame,w,h,CancellationToken.None,false,null,c).WaitAsync(TimeSpan.FromMinutes(5));Save(name,p,w,h);return p;}
   async Task<byte[]> Traced(string name,CompositionSettings c,int w=320,int h=180,int spp=16){var p=await gpu.CapturePathTracedFrameAsync(frame,w,h,spp,null,false,c).WaitAsync(TimeSpan.FromMinutes(10));Save(name,p,w,h);return p;}
   async Task<byte[]> Lit(string name,CompositionSettings c){RenderSettings.Composition=c;gpu.SetReplayFrame(frame);await gpu.CaptureGpuPixelsAsync();var r=await gpu.CaptureGpuPixelsAsync();Save(name,r.Pixels,r.Width,r.Height);return r.Pixels;}
   var f=new Dictionary<string,byte[]>{["plain"]=await Fast("fast-plain",plain)};foreach(var (name,look) in looks)f[name]=await Fast("fast-"+name,look);
   var tPlain=await Traced("traced-plain",plain);var tDefault=await Traced("traced-default",blood);var tBlue=await Traced("traced-blue",looks.First(l=>l.Name=="blue").Look);var tSeed=await Traced("traced-seed",blood with{BloodSeed=7});
   var litPlain=await Lit("lit-plain",plain);var litDefault=await Lit("lit-default",blood);var litSeed=await Lit("lit-seed",blood with{BloodSeed=7});var litBlue=await Lit("lit-blue",looks.First(l=>l.Name=="blue").Look);
   foreach(var name in new[]{"default","seed","dense","sparse","droplets","big","blue","blue-white"})await Fast("look-"+name,looks.First(l=>l.Name==name).Look,1280,720);
   // Blood pixels of a frame: the ones that differ from the same frame without blood (the pool on the dark floor is not a clear red).
   int[] Mask(byte[] clean,byte[] bloody){var m=new List<int>();for(var i=0;i+3<bloody.Length;i+=4)if(bloody[i]!=clean[i]||bloody[i+1]!=clean[i+1]||bloody[i+2]!=clean[i+2])m.Add(i);return m.ToArray();}
   // How blue a frame is over those pixels: mean of blue minus red.
   double Blueness(byte[] p,int[] mask)=>mask.Length==0?0:mask.Average(i=>(double)p[i]-p[i+2]);
   var cover=looks.Where(l=>l.Name!="blue-white").ToDictionary(l=>l.Name,l=>Mask(f["plain"],f[l.Name]).Length);var stats=new Dictionary<string,object>();foreach(var (k,v) in cover)stats["FastBloodPixels_"+k]=v;
   var fm=Mask(f["plain"],f["default"]);var tm=Mask(tPlain,tDefault);var lm=Mask(litPlain,litDefault);var white=await Fast("fast-white",plain with{WhiteWorldAmount=1});var wm=Mask(white,f["blue-white"]);
   stats["FastBlueness_default"]=Blueness(f["default"],fm);stats["FastBlueness_blue"]=Blueness(f["blue"],fm);stats["TracedBloodPixels"]=tm.Length;stats["TracedBlueness_default"]=Blueness(tDefault,tm);stats["TracedBlueness_blue"]=Blueness(tBlue,tm);
   stats["LitBloodPixels"]=lm.Length;stats["LitBlueness_default"]=Blueness(litDefault,lm);stats["LitBlueness_blue"]=Blueness(litBlue,lm);stats["WhiteBloodPixels_blue"]=wm.Length;stats["WhiteBlue_blue"]=wm.Count(i=>Blue(f["blue-white"],i));stats["WhiteRed_blue"]=wm.Count(i=>Red(f["blue-white"],i));
   stats["LitDiffer_seed"]=Differ(litDefault,litSeed);stats["FastDiffer_seed"]=Differ(f["default"],f["seed"]);stats["TracedDiffer_seed"]=Differ(tDefault,tSeed);stats["FastDiffer_droplets"]=Differ(f["default"],f["droplets"]);
   File.WriteAllText(Path.Combine(root,"stats.json"),JsonSerializer.Serialize(stats,new JsonSerializerOptions{WriteIndented=true}));
   var decals=BloodFx.Active(blood,ms);Check(decals.Any(d=>d.Kind==0)&&decals.Any(d=>d.Kind==1)&&cover["default"]>=1000&&tm.Length>=150&&lm.Length>=1000,"The recorded kill leaves a floor pool and a wall splatter at this time (Fast, traced, Lit)");
   Check(BloodFx.Active(blood with{BloodPoolSize=0},ms).All(d=>d.Kind==1)&&cover["pool-off"]<cover["default"]*.7&&cover["pool-off"]>0,"Pool size 0 removes the pool and keeps the splatter");
   Check(BloodFx.Active(blood with{BloodSplatterSize=0},ms).All(d=>d.Kind==0)&&cover["splatter-off"]<cover["default"]&&cover["splatter-off"]>0&&cover["pool-off"]+cover["splatter-off"]<=cover["default"]*1.05,"Splatter size 0 removes the splatter and keeps the pool");
   Check(BloodFx.Active(blood with{BloodAmount=0},ms).Count==0&&f["amount-0"].AsSpan().SequenceEqual(f["plain"]),"Amount 0 draws no blood: the frame is the frame without blood");
   Check(cover["big"]>cover["default"]*1.5,"Larger pool and splatter sizes cover more");
   Check(cover["dense"]>cover["default"]&&cover["default"]>cover["sparse"]&&cover["sparse"]>=cover["splatter-off"],"Splatter density runs from a few drops to a heavy stain");
   Check(Differ(f["default"],f["droplets"])>=200,"Droplet size changes the splatter's blotches");
   Check(Differ(f["default"],f["seed"])>=200&&Math.Abs(cover["seed"]-cover["default"])<cover["default"]*.5&&Differ(tDefault,tSeed)>=30&&Differ(litDefault,litSeed)>=200,"The seed changes the pattern, not the amount (Fast, traced, Lit)");
   Check(Blueness(f["blue"],fm)>Blueness(f["default"],fm)+12&&Blueness(f["default"],fm)<0,"Fast: the blood colour is the colour chosen (red by default, blue when blue is chosen)");
   Check(wm.Length>=1000&&wm.Count(i=>Blue(f["blue-white"],i))>=wm.Length*.5&&wm.Count(i=>Red(f["blue-white"],i))==0,"Fast: the chosen colour stays over White world");
   Check(Blueness(tBlue,tm)>Blueness(tDefault,tm)+4&&Blueness(litBlue,lm)>Blueness(litDefault,lm)+12,"Traced and Lit: the blood colour is the colour chosen");
   // Keys: Blood amount keyed 0 at the kill and 2 four seconds later is sampled by replay time and sizes the decals.
   var keyed=new SceneKeyAnimation([new SceneKeyTrack{Property="blood.amount",Keys=[new SceneKey{TimeMs=kill,Value=[0],Ease=SceneKeyEase.Linear},new SceneKey{TimeMs=kill+4000,Value=[2],Ease=SceneKeyEase.Linear}]}]);
   var early=keyed.Sample(blood,kill+1000);var late=keyed.Sample(blood,kill+4000);
   double Pool(CompositionSettings c,long t)=>BloodFx.Active(c,t).Where(d=>d.Kind==0).Select(d=>d.RadiusCm).DefaultIfEmpty(0).Max();
   stats["KeyedAmountEarly"]=early.BloodAmount;stats["KeyedAmountLate"]=late.BloodAmount;stats["KeyedPoolEarlyCm"]=Pool(early,kill+4000);stats["KeyedPoolLateCm"]=Pool(late,kill+4000);
   Check(Math.Abs(early.BloodAmount-.5)<1e-6&&Math.Abs(late.BloodAmount-2)<1e-6&&keyed.Sample(blood,kill).BloodAmount==0,"A keyed Blood amount is sampled by replay time");
   Check(Pool(late,kill+4000)>Pool(early,kill+4000)*1.5&&BloodFx.Active(keyed.Sample(blood,kill),kill+4000).Count==0,"The sampled amount sizes the blood: none at 0, a larger pool at 2");
   // A keyed switch never blends: Blood keyed off at the kill and on two seconds later is off until that key, whatever the ease.
   var switched=new SceneKeyAnimation([new SceneKeyTrack{Property="blood.on",Keys=[new SceneKey{TimeMs=kill,Value=[0],Ease=SceneKeyEase.Default},new SceneKey{TimeMs=kill+2000,Value=[1],Ease=SceneKeyEase.Default}]}]);
   Check(!switched.Sample(blood,kill-5000).Blood&&!switched.Sample(blood,kill+1999).Blood&&switched.Sample(blood,kill+2000).Blood&&switched.Sample(plain,kill+9000).Blood&&BloodFx.Active(switched.Sample(blood,kill+1000),kill+1000).Count==0&&BloodFx.Active(switched.Sample(plain,ms),ms).Count>0,"A keyed Blood switch holds until its next key: no blood before it, blood after it");
   var channel=SceneKeyCatalog.Get("blood.amount");Check(channel is {Min:0,Max:3,Gate:SceneKeyGate.Blood}&&SceneKeyCatalog.OpenGate(plain,channel).Blood&&!SceneKeyCatalog.GateOpen(plain,channel)&&SceneKeyCatalog.GateOpen(blood,channel),"Keying a blood value turns Blood on; with Blood off its keys wait");
   File.WriteAllText(Path.Combine(root,"stats.json"),JsonSerializer.Serialize(stats,new JsonSerializerOptions{WriteIndented=true}));
   File.WriteAllText(Path.Combine(root,"verification.json"),JsonSerializer.Serialize(new{Passed=true,TimeMs=ms,frame.Camera,Checks=checks,Stats=stats,Gpu=gpu.GpuName,Scope="Haven, Wraith kill at 1086569 ms seen 4.5 s later; Fast 640x360 (and 1280x720 stills), path tracer 320x180 at 16 samples, Lit viewport at the window size."},new JsonSerializerOptions{WriteIndented=true}));
  }
  finally{gpu.Stop();viewer.Close();}
 }
}
