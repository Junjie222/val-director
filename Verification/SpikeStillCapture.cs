using System.Text.Json;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Media.Media3D;
namespace ValorantMvm;

// Stills of the spike in a recorded match, for looking at them: on a carrier's back, in the hands, flying, lying, being planted, planted, being
// defused and defused, blowing up, and hands that hold nothing or a totem; from outside, close up and from the player's own eyes, with the traced frames
// beside them when samples are given and the match has its real map with its light. The moments are found in the replay's own record. It saves frames and what was asked for; it judges nothing.
// --capture-spike <replay.vrf> <new-dir> [traced samples]; MVM_CAPTURE_SPIKE_ONLY = only the stills whose name starts with this
static class SpikeStillCapture
{
 // Player is -1 for a spike that no player holds; Creature then names one that carries, plants or defuses. Side: where the camera stands from the player, in degrees from its front.
 internal sealed record Shot(string Name,long TimeMs,int Player,double Side,bool Traced=false,int? Creature=null,SpikeData.Place? Blast=null);
 internal static IReadOnlyList<Shot> Plan(SpikeData spike,MatchData match)
 {
  var shots=new List<Shot>();string Held(int player,long time)=>match.EquipmentAt(player,time)??"";
  // Every time a kind of moment has gone on for `after` milliseconds, in match order.
  List<(int Player,long TimeMs)> Moments(Func<int,long,bool> fits,long after)
  {
   var found=new List<(int,long)>();
   for(var p=0;p<match.Players.Count;p++){var since=-1L;for(var t=0L;t<match.DurationMs;t+=100){if(!fits(p,t)||match.Sample(p,t) is not {Alive:true}){since=-1;continue;}if(since<0)since=t;if(t-since>=after&&t-since<after+100)found.Add((p,t));}}
   return found.OrderBy(m=>m.Item2).ToList();
  }
  void Take(string name,List<(int Player,long TimeMs)> from,int most,double side,bool traced=false)
  {for(var i=0;i<most&&i<from.Count;i++){var m=from[(int)((i+.5)*from.Count/Math.Min(most,from.Count))];shots.Add(new(name+(most>1?$"-{i+1}":""),m.TimeMs,m.Player,side,traced&&i==0));}}
  Take("back",Moments((p,t)=>spike.Carries(p,t)&&Held(p,t)!=SpikePresentation.Carried,1500),2,180,true);
  Take("draw",Moments((p,t)=>Held(p,t)==SpikePresentation.Carried,300),1,0);
  Take("held",Moments((p,t)=>Held(p,t)==SpikePresentation.Carried&&spike.PlantingBy(p,t) is null,900),2,0,true);
  foreach(var (plant,n) in spike.Plants.Where(p=>p is {Completed:true,CreatureGuid:null}&&p.EndMs-p.StartMs>3500).Take(2).Select((p,i)=>(p,i+1)))foreach(var into in new[]{900L,2200,3600})shots.Add(new($"plant-{n}-{into}",plant.StartMs+into,plant.Player,20,n==1&&into==2200));
  foreach(var (planted,n) in spike.World.Take(2).Select((p,i)=>(p,i+1))){shots.Add(new($"planted-{n}-beep",planted.StartMs+3020,-1,30,n==1));shots.Add(new($"planted-{n}-between",planted.StartMs+3900,-1,30));}
  if(spike.World.FirstOrDefault(p=>p.EndMsExclusive-p.StartMs>41_000) is { } late)shots.Add(new("planted-late",late.StartMs+40_500,-1,30));
  foreach(var (defuse,n) in spike.Defuses.Where(d=>d.CreatureGuid is null&&d.EndMs-d.StartMs>2000).OrderByDescending(d=>d.Completed).Take(2).Select((d,i)=>(d,i+1)))
  {foreach(var into in new[]{400L,1900,5200})if(into<defuse.EndMs-defuse.StartMs)shots.Add(new($"defuse-{n}-{into}",defuse.StartMs+into,defuse.Player,20,n==1&&into==1900));if(defuse.Completed)shots.Add(new($"defused-{n}",defuse.EndMs+900,-1,30));}
  if(spike.Dropped.Where(d=>!d.Flies(d.EndMs-1)).OrderByDescending(d=>d.EndMs-d.StartMs).FirstOrDefault() is { } lies)shots.Add(new("dropped",(Math.Max(lies.StartMs,lies.Flight.Count>0?lies.Flight[^1].TimeMs:0)+lies.EndMs)/2,-1,30,true));
  if(spike.Dropped.Where(d=>d.Flight.Count>2).MaxBy(d=>d.Flight[^1].TimeMs-d.Flight[0].TimeMs) is { } flies)shots.Add(new("thrown",(flies.Flight[0].TimeMs+flies.Flight[^1].TimeMs)/2,-1,30));
  if(spike.Plants.FirstOrDefault(p=>p.CreatureGuid is not null) is { } sent)
  {if(spike.Carried.FirstOrDefault(c=>c.CreatureGuid==sent.CreatureGuid) is { } taken&&sent.StartMs-taken.StartMs>700)shots.Add(new("creature-runs",(taken.StartMs+sent.StartMs)/2,-1,60,true,sent.CreatureGuid));foreach(var into in new[]{900L,2200,3700})if(into<sent.EndMs-sent.StartMs)shots.Add(new($"creature-plants-{into}",sent.StartMs+into,-1,60,into==2200,sent.CreatureGuid));}
  if(spike.Defuses.FirstOrDefault(d=>d.CreatureGuid is not null&&d.EndMs-d.StartMs>2500) is { } helped)shots.Add(new("creature-defuses",helped.StartMs+2500,-1,60,false,helped.CreatureGuid));
  if(spike.Exploded.FirstOrDefault() is { } blast)foreach(var after in new[]{250L,900,1600,2600,5000})shots.Add(new($"explodes-{after}",blast.TimeMs+after,-1,30,after is 900 or 2600,null,blast.At));
  Take("empty",Moments((p,t)=>Held(p,t)=="Equippable_Unarmed",700),1,0);
  foreach(var name in Enumerable.Range(0,match.Players.Count).SelectMany(p=>Moments((q,t)=>q==p&&Held(q,t).Contains("Totem",StringComparison.Ordinal),1200).Select(m=>Held(m.Player,m.TimeMs))).Distinct().Order().Take(3))Take(name,Moments((p,t)=>Held(p,t)==name,1200),1,0);
  return shots.OrderBy(s=>s.TimeMs).ToArray();
 }
 internal static async Task RunAsync(string replay,string root,int samples)
 {
  root=Path.GetFullPath(root);if(Directory.Exists(root)||File.Exists(root))throw new IOException("Capture output must be new.");if(samples is <0 or >1024)throw new ArgumentOutOfRangeException(nameof(samples));Directory.CreateDirectory(root);
  if(!NativePlacement.Available)throw new InvalidOperationException("Set MVM_OFFSCREEN=1.");Environment.SetEnvironmentVariable("MVM_GL_46","1");
  var pack=ReplayPacks.ForSha(ProjectSession.Hash(replay))??throw new InvalidDataException("Unknown replay.");ReplayPacks.Activate(pack);
  var map=ReplayPacks.MapFor(pack)??throw new InvalidDataException("Replay has no map pack.");var clip=ReplayClip.MatchOnly(map,replay);var scene=await ReplayViewerLauncher.LoadMapSceneAsync(map);WorldRays.Bind(scene);
  var match=MatchData.LoadBundled();var spike=SpikeData.LoadBundled();var library=SpikeLibrary.Load();var light=library?.Light??new SpikeLight(45,[],[]);var only=Environment.GetEnvironmentVariable("MVM_CAPTURE_SPIKE_ONLY")??"";var plan=Plan(spike,match).Where(s=>s.Name.StartsWith(only,StringComparison.Ordinal)).ToArray();var stills=new List<object>();if(map is not {BuiltIn:true} and not {HasSourceLighting:true})samples=0;
  void Report(string? gpu)=>File.WriteAllText(Path.Combine(root,"spike.json"),JsonSerializer.Serialize(new{Prepared=library is not null,Note=SpikePresentation.Note(),Carried=spike.Carried.Count,Dropped=spike.Dropped.Count,Plants=spike.Plants.Count,Defuses=spike.Defuses.Count,Exploded=spike.Exploded.Count,spike.LeftOut,Stills=stills,Gpu=gpu,TracedSamples=samples,Scope="Fast 960x540 stills; the moments come from the replay's record."},new JsonSerializerOptions{WriteIndented=true}));
  if(plan.Length==0){Report(null);return;}
  var gpu=new GpuReplayViewport(scene);var viewer=new Window{Content=gpu,ShowActivated=false,ShowInTaskbar=false,WindowStartupLocation=WindowStartupLocation.Manual,Left=NativePlacement.Left,Top=NativePlacement.Top,Width=960,Height=540};
  gpu.SetReplayFrame(clip.SeekWorld(plan[0].TimeMs));viewer.Show();for(var tries=0;tries<200&&gpu.RenderCallbacks<2;tries++)await Task.Delay(50);
  if(gpu.SurfaceMaskUnit!=3)throw new InvalidDataException("The glow and metal pictures of held objects are not read from their own place.");
  try
  {
   RenderSettings.Quality=0;var plain=new CompositionSettings{AdaptiveSampling=false};
   void Save(string name,byte[] pixels){var bitmap=BitmapSource.Create(960,540,96,96,PixelFormats.Bgra32,null,pixels,960*4);var encoder=new PngBitmapEncoder();encoder.Frames.Add(BitmapFrame.Create(bitmap));NativeStage.WriteAtomicFile(Path.Combine(root,name+".png"),encoder.Save);}
   async Task Draw(string name,ReplayFrame frame,bool hands,bool traced)
   {
    // The first render at a new replay time settles the frame's exposure; the second is saved.
    for(var pass=0;pass<2;pass++){var pixels=await gpu.CaptureExportFrameAsync(frame,960,540,CancellationToken.None,hands,null,plain).WaitAsync(TimeSpan.FromMinutes(5));if(pass==1)Save(name,pixels);}
    if(traced&&samples>0)Save(name+"-traced",await gpu.CapturePathTracedFrameAsync(frame,960,540,samples,null,hands).WaitAsync(TimeSpan.FromMinutes(10)));
   }
   foreach(var shot in plan)
   {
    var t=shot.TimeMs;var world=clip.SeekWorld(t);Point3D aim;double yaw;
    if(shot.Player>=0){if(match.Sample(shot.Player,t) is not {Alive:true} at){stills.Add(new{shot.Name,TimeMs=t,Skipped="The player is not alive."});continue;}aim=at.NativeRootCm+new Vector3D(0,0,at.Crouched?5:30);yaw=at.ViewYawDeg;}
    else if(shot.Blast is { } blast){aim=new(blast.X,-blast.Y,blast.Z+150);yaw=0;}
    else if(shot.Creature is { } guid)
    {if(NativeVfxScene.CreatureAt(guid,t) is not { } creature){stills.Add(new{shot.Name,TimeMs=t,Skipped="The creature is not in the effect set."});continue;}var place=creature.At(creature.Age);aim=new(place.OffsetX,-place.OffsetY,place.OffsetZ+15);yaw=Math.Atan2(place.M12,place.M11)*180/Math.PI;}
    else if(SpikePresentation.StandingAt(spike,t,light) is { } stands){aim=stands.Root+new Vector3D(0,0,12);yaw=stands.Yaw;}
    else{stills.Add(new{shot.Name,TimeMs=t,Skipped="The spike is not in the world by itself."});continue;}
    CameraPose View(double distance,double lift,double fov)
    {
     // The most open of a few directions around the wanted side.
     var (reach,d)=new[]{0d,35,-35,70,-70,120,-120,180}.Take(shot.Blast is null?5:8).Select(turn=>{var a=(-yaw+shot.Side+turn)*Math.PI/180;var dir=new Vector3D(Math.Cos(a),Math.Sin(a),0);return(Math.Min(distance,(WorldRays.Current!.Hit(aim+new Vector3D(0,0,lift),dir,distance+30)?.Distance??distance+30)-15),dir);}).OrderByDescending(x=>x.Item1).First();
     return ThirdPersonAdsVerification.LookAt(aim+d*Math.Max(40,reach)+new Vector3D(0,0,lift),aim,fov);
    }
    if(shot.Blast is not null)
    {
     // From the ground and from above the whole blast, which is some 35 metres to each side. A set that has the effect must also draw it.
     var near=world with{Camera=View(1400,350,75),FirstPersonWeapon=false};await Draw(shot.Name+"-wide",near,false,shot.Traced);await Draw(shot.Name+"-far",world with{Camera=ThirdPersonAdsVerification.LookAt(aim+new Vector3D(-5200,-3000,5200),aim,60),FirstPersonWeapon=false},false,shot.Traced);
     var parts=NativeVfxScene.RasterWorld(near).Where(p=>p.Source.StartsWith(NativeVfxScene.SpikeDetonation,StringComparison.Ordinal)).GroupBy(p=>p.Source.Split(" / ")[^1]).ToDictionary(g=>g.Key,g=>g.Count());
     stills.Add(new{shot.Name,TimeMs=t,Effect=parts});Report(gpu.GpuName);if(parts.Count==0&&NativeVfxScene.Enabled&&NativeVfx.LoadBundled().ActorFor(NativeVfxScene.SpikeDetonation) is not null)throw new InvalidDataException("The explosion is in the effect set and is not drawn.");continue;
    }
    await Draw(shot.Name+"-wide",world with{Camera=View(shot.Player<0?260:300,shot.Player<0?110:60,55),FirstPersonWeapon=false},false,false);
    await Draw(shot.Name+"-close",world with{Camera=View(shot.Creature is not null?170:shot.Player<0?90:150,shot.Player<0?45:25,shot.Player<0?50:62),FirstPersonWeapon=false},false,shot.Traced);
    PovRigAnimation.PoseInfo? pose=null;var own=false;
    if(shot.Player>=0)
    {
     var eyes=GeneralPovWeapon.ForPresentation(clip.SeekPov(match,shot.Player,t,match.PovHorizontalFov));own=eyes.FirstPersonWeapon;
     // The viewport builds the arms for the frame it is showing; give it that frame and a few draws before the capture.
     gpu.SetReplayFrame(eyes);var drawn=gpu.RenderCallbacks;for(var tries=0;tries<100&&gpu.RenderCallbacks<drawn+5;tries++)await Task.Delay(50);
     await Draw(shot.Name+"-pov",eyes,own,shot.Traced);pose=GeneralPovWeapon.PoseInfo(eyes);
    }
    stills.Add(new{shot.Name,TimeMs=t,shot.Player,Equipment=shot.Player>=0?match.EquipmentAt(shot.Player,t):null,FirstPersonDrawn=own,Hands=pose is null?null:new{pose.Weapon,pose.State,pose.ArmClip,pose.GunClip,pose.ArmParts,pose.GunParts},Standing=shot.Player<0?SpikePresentation.StandingAt(spike,t,light)?.State:null});Report(gpu.GpuName);
   }
   Report(gpu.GpuName);
  }
  finally{gpu.Stop();viewer.Close();}
 }
}
