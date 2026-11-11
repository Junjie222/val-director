using System.Text.Json;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Media.Media3D;
namespace ValorantMvm;

// Third-person aim down sights for recorded players (RecordedPlayers.RecordedAds): while a player's recorded zoom state is a zoom level
// and the weapon has a raised hold, the third-person body raises the gun. Offscreen GPU on a real replay: the recorded scoped intervals
// are found, the pose changes inside them and nowhere else, the weight eases in and out, MVM_TP_ADS_OFF=1 restores the hip hold, and
// stills of scoped players are saved with it on and off. The checks do not judge whether the raised hold matches the game's.
// --verify-tp-ads-gpu <replay.vrf> <new-dir>
static class ThirdPersonAdsVerification
{
 static int Differ(byte[] a,byte[] b){var n=0;for(var i=0;i+3<a.Length;i+=4)if(a[i]!=b[i]||a[i+1]!=b[i+1]||a[i+2]!=b[i+2])n++;return n;}
 internal static CameraPose LookAt(Point3D from,Point3D to,double fov)
 {
  var d=to-from;d.Normalize();var pitch=Math.Asin(d.Z)*180/Math.PI;CameraPose? best=null;var score=double.NegativeInfinity;
  foreach(var yaw in new[]{Math.Atan2(d.X,d.Y),Math.Atan2(d.X,-d.Y),Math.Atan2(d.Y,d.X),-Math.Atan2(d.Y,d.X)})foreach(var p in new[]{pitch,-pitch})
  {var pose=new CameraPose(from.X,from.Y,from.Z,yaw*180/Math.PI,p,0,fov);var s=Vector3D.DotProduct(NativeStage.CameraBasis(pose).Forward,d);if(s>score){score=s;best=pose;}}
  return score>.999&&best is not null?best:throw new InvalidDataException("Camera convention changed.");
 }
 static double Gap(float[] a,float[] b){if(a.Length!=b.Length)return double.MaxValue;double max=0;for(var i=0;i<a.Length;i++)max=Math.Max(max,Math.Abs(a[i]-b[i]));return max;}
 sealed record Scope(int Player,long StartMs,long EndMs,string Weapon);
 internal static async Task RunGpuAsync(string replay,string root)
 {
  root=Path.GetFullPath(root);if(Directory.Exists(root)||File.Exists(root))throw new IOException("Verification output must be new.");Directory.CreateDirectory(root);
  if(!NativePlacement.Available)throw new InvalidOperationException("Set MVM_OFFSCREEN=1.");Environment.SetEnvironmentVariable("MVM_GL_46","1");Environment.SetEnvironmentVariable("MVM_TP_ADS_OFF",null);
  var checks=new List<string>();var stats=new Dictionary<string,object>();
  void Check(bool ok,string name){if(!ok){File.WriteAllText(Path.Combine(root,"stats.json"),JsonSerializer.Serialize(stats,new JsonSerializerOptions{WriteIndented=true}));throw new InvalidDataException(name);}checks.Add(name);}
  var pack=ReplayPacks.ForSha(ProjectSession.Hash(replay))??throw new InvalidDataException("Unknown replay.");ReplayPacks.Activate(pack);
  var map=ReplayPacks.MapFor(pack)??throw new InvalidDataException("Replay has no map pack.");var clip=ReplayClip.MatchOnly(map,replay);var scene=await ReplayViewerLauncher.LoadMapSceneAsync(map);WorldRays.Bind(scene);
  if(!RecordedWeaponState.Available)throw new InvalidDataException("This replay has no recorded weapon state.");
  var match=MatchData.LoadBundled();var bodies=RecordedPlayers.LoadBundled();var weapons=RecordedWeaponState.LoadBundled();
  void Hip(bool on)=>Environment.SetEnvironmentVariable("MVM_TP_ADS_OFF",on?"1":null);
  float[] Pose(int player,long t,bool hip){Hip(hip);try{return bodies.CorePoseForChecks(player,t);}finally{Hip(false);}}
  // The recorded scoped intervals of living players holding a weapon with a raised hold.
  static bool Zoomed(RecordedWeaponState.Sample? s)=>s?.ZoomState?.Name?.StartsWith("ZoomStateLevel",StringComparison.Ordinal)==true;
  var scopes=new List<Scope>();var withoutHold=0;
  for(var p=0;p<match.Players.Count;p++)for(long t=0;t<match.DurationMs;t+=100)
  {
   if(weapons.At(p,t) is not {ZoomState:{ } zoom} now||!Zoomed(now)||scopes.Any(s=>s.Player==p&&s.StartMs==zoom.StartMs)||bodies.AnimationAt(p,t) is not {IsDead:false} state)continue;
   if(!bodies.ActorHasAds(state.Weapon)){withoutHold++;continue;}
   scopes.Add(new(p,zoom.StartMs,zoom.EndMsExclusive,state.Weapon));
  }
  stats["ScopedIntervals"]=scopes.Count;stats["ScopedSamplesWithoutRaisedHold"]=withoutHold;stats["ByWeapon"]=scopes.GroupBy(s=>s.Weapon).ToDictionary(g=>g.Key,g=>g.Count());
  Check(scopes.Count>=3,"The replay records scoped-in intervals on weapons that have a raised hold");
  // Long enough to be fully raised, and alive throughout.
  var settled=scopes.Where(s=>s.EndMs-s.StartMs>=500&&bodies.AnimationAt(s.Player,s.StartMs+300) is {IsDead:false}&&bodies.AnimationAt(s.Player,s.StartMs-200) is {IsDead:false}).ToArray();stats["SettledIntervals"]=settled.Length;
  Check(settled.Length>=2,"Some of them last long enough to settle");
  double least=double.MaxValue,most=0;foreach(var s in settled){var gap=Gap(Pose(s.Player,s.StartMs+300,false),Pose(s.Player,s.StartMs+300,true));least=Math.Min(least,gap);most=Math.Max(most,gap);}
  stats["PoseGapLeast"]=least;stats["PoseGapMost"]=most;Check(least>.01,"Inside every settled scoped interval the body's pose differs from the hip hold");
  var first=settled[0];var ease=new[]{-50L,60,300}.Select(d=>bodies.ThirdPersonAdsForChecks(first.Player,first.StartMs+d)).ToArray();stats["EaseIn"]=ease;
  var wasScoped=first.StartMs>0&&Zoomed(weapons.At(first.Player,first.StartMs-1));
  Check((wasScoped||ease[0]==0&&ease[1] is >0 and <1)&&ease[2]==1,"The raise eases in from the recorded zoom edge and holds");
  Hip(true);var off=bodies.ThirdPersonAdsForChecks(first.Player,first.StartMs+300);Hip(false);Check(off==0,"MVM_TP_ADS_OFF=1 keeps the hip hold");
  // Away from any zoom the pose is exactly the pose without this change.
  var compared=0;double drift=0;var random=new Random(7);
  for(var tries=0;compared<300&&tries<100000;tries++)
  {
   var p=random.Next(match.Players.Count);var t=(long)(random.NextDouble()*match.DurationMs);if(bodies.AnimationAt(p,t) is null||bodies.ThirdPersonAdsForChecks(p,t)!=0)continue;
   drift=Math.Max(drift,Gap(Pose(p,t,false),Pose(p,t,true)));compared++;
  }
  stats["UnscopedPosesCompared"]=compared;stats["UnscopedPoseDrift"]=drift;Check(compared==300&&drift==0,"Players who are not scoped are posed exactly as before");
  // ---- frames: each still looks at a scoped player from the front and a little to the side.
  var gpu=new GpuReplayViewport(scene);var viewer=new Window{Content=gpu,ShowActivated=false,ShowInTaskbar=false,WindowStartupLocation=WindowStartupLocation.Manual,Left=NativePlacement.Left,Top=NativePlacement.Top,Width=960,Height=540};
  gpu.SetReplayFrame(clip.SeekWorld(first.StartMs+300));viewer.Show();for(var tries=0;tries<200&&gpu.RenderCallbacks<2;tries++)await Task.Delay(50);
  void Save(string name,byte[] pixels,int w,int h){var bitmap=BitmapSource.Create(w,h,96,96,PixelFormats.Bgra32,null,pixels,w*4);var encoder=new PngBitmapEncoder();encoder.Frames.Add(BitmapFrame.Create(bitmap));NativeStage.WriteAtomicFile(Path.Combine(root,name+".png"),encoder.Save);}
  try
  {
   RenderSettings.Quality=0;var plain=new CompositionSettings{AdaptiveSampling=false};var stills=new List<object>();var clearest=0;
   foreach(var s in settled.GroupBy(x=>(x.Player,x.Weapon)).Select(g=>g.First()).Take(8))
   {
    var t=s.StartMs+300;if(match.Sample(s.Player,t) is not {Alive:true} at)continue;var yaw=at.ViewYawDeg*Math.PI/180;var centre=at.NativeRootCm;CameraPose? camera=null;
    // The most open of five directions around the player's front, at least 2 m of room.
    foreach(var (reach,d) in new[]{40d,-40,75,-75,15}.Select(side=>{var a=-yaw+side*Math.PI/180;var dir=new Vector3D(Math.Cos(a),Math.Sin(a),0);return(WorldRays.Current!.Hit(centre+new Vector3D(0,0,40),dir,400)?.Distance??400,dir);}).OrderByDescending(x=>x.Item1).Take(1))
     if(reach>=200)camera=LookAt(centre+d*Math.Min(270,reach-30)+new Vector3D(0,0,55),centre+new Vector3D(0,0,30),60);
    if(camera is null)continue;var frame=clip.SeekWorld(t) with{Camera=camera,FirstPersonWeapon=false};var name=$"p{s.Player}-{s.Weapon}-{t}";
    // The first render at a new replay time settles the frame's exposure; it is not one of the two compared.
    await gpu.CaptureExportFrameAsync(frame,960,540,CancellationToken.None,false,null,plain).WaitAsync(TimeSpan.FromMinutes(5));
    Hip(true);var hip=await gpu.CaptureExportFrameAsync(frame,960,540,CancellationToken.None,false,null,plain).WaitAsync(TimeSpan.FromMinutes(5));Hip(false);Save(name+"-hip",hip,960,540);
    var raised=await gpu.CaptureExportFrameAsync(frame,960,540,CancellationToken.None,false,null,plain).WaitAsync(TimeSpan.FromMinutes(5));Save(name+"-raised",raised,960,540);
    var changed=Differ(hip,raised);clearest=Math.Max(clearest,changed);stills.Add(new{Name=name,s.Player,Agent=match.Players[s.Player].AgentName,s.Weapon,TimeMs=t,ChangedPixels=changed});
   }
   stats["Stills"]=stills;Check(clearest>=800,"A Fast render of a scoped player shows the raised gun; MVM_TP_ADS_OFF=1 shows the hip hold");
   File.WriteAllText(Path.Combine(root,"stats.json"),JsonSerializer.Serialize(stats,new JsonSerializerOptions{WriteIndented=true}));
   File.WriteAllText(Path.Combine(root,"verification.json"),JsonSerializer.Serialize(new{Passed=true,Checks=checks,Stats=stats,Gpu=gpu.GpuName,Scope="One replay; Fast 960x540 stills. The zoom state edges are recorded; the raised hold is the weapon's own third-person aim-down-sights pose and the blend times are estimates."},new JsonSerializerOptions{WriteIndented=true}));
  }
  finally{Hip(false);gpu.Stop();viewer.Close();}
 }
}
