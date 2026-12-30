using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace ValorantMvm;

// Exercises the actual studio and the same GPU readback used by its PNG exporter.
static class PlayerVisibilityVerification
{
 static int Changed(byte[] a,byte[] b){var n=0;for(var i=0;i<a.Length;i+=4)if(a[i]!=b[i]||a[i+1]!=b[i+1]||a[i+2]!=b[i+2])n++;return n;}
 static void Png(byte[] pixels,int width,int height,string path)
 {var image=BitmapSource.Create(width,height,96,96,PixelFormats.Bgra32,null,pixels,width*4);var encoder=new PngBitmapEncoder();encoder.Frames.Add(BitmapFrame.Create(image));NativeStage.WriteAtomicFile(path,encoder.Save);}
 static IEnumerable<DependencyObject> Descendants(DependencyObject node)
 {
  yield return node;
  for(var i=0;i<VisualTreeHelper.GetChildrenCount(node);i++)
   foreach(var child in Descendants(VisualTreeHelper.GetChild(node,i)))yield return child;
 }
 internal static async Task Settle(StudioWindow w)
 {
  await w.Gpu.CaptureGpuPixelsAsync().WaitAsync(TimeSpan.FromSeconds(60));
  if(w.GpuFailure is { } error)throw new InvalidOperationException("GPU could not present the requested player frame.",error);
 }
 public static async Task RunAsync(string root)
 {
  if(Directory.Exists(root)||File.Exists(root))throw new IOException("Verification output must be new.");
  if(!NativePlacement.Offscreen)throw new InvalidOperationException("Run offscreen.");
  Directory.CreateDirectory(root);var checks=new List<string>();
  void Require(bool okay,string label){if(!okay)throw new InvalidOperationException(label);checks.Add(label);}
  var sandbox=Path.Combine(root,"sandbox");
  var store=new CineProjectStore(Path.Combine(sandbox,"Projects"),Path.Combine(sandbox,"recent.json"));
  Keybinds.StorageFolder=Path.Combine(sandbox,"keys");RenderSettings.OpenFolderWhenDone=false;RenderSettings.Quality=0;
  var session=StudioStartup.CreateProject(store,store.ProjectsFolder,"Player visibility check",ReplayViewerLauncher.BundledReplay);
  var w=await StudioLauncher.CreateAsync(ReplayViewerLauncher.BundledReplay,store,session);
  w.ShowActivated=false;w.ShowInTaskbar=false;w.WindowStartupLocation=WindowStartupLocation.Manual;
  w.Left=NativePlacement.Left;w.Top=NativePlacement.Top;w.Width=1600;w.Height=930;w.Show();
  var stats=new Dictionary<string,object>();
  try
  {
   w.ShowPropertySection("camera");await Settle(w);await DollyVerification.CaptureAsync(w,Path.Combine(root,"studio-details.png"));
   var sections=Descendants(w).OfType<Expander>().Select(e=>e.Header?.ToString()).ToArray();
   Require(!sections.Intersect(new[]{"Replay","Player","Render"}).Any(),"Details must omit Replay, Player and Render.");
   Require(w.Properties.Ids.SequenceEqual(new[]{"camera","look","scene","objects","skins","overlays","sound"})&&sections.Contains("Transform")&&sections.Contains("Lens"),"Properties shows the camera transform and lens on its Camera page, with Scene, Look and Overlays pages beside it.");
   Require(Descendants(w).OfType<FrameworkElement>().Any(e=>e.Name=="Outliner")&&Descendants(w).OfType<FrameworkElement>().Any(e=>e.Name=="CampathList"),"The Outliner lists cameras and keys on the left.");
   var match=MatchData.LoadBundled();var source=w.Gpu.PlayerSource;var startingPose=w.FreePose;
   Require(w.Gpu.PlayersEnabled&&source is {AgentCount:>=8,WeaponCount:>=15},"The recorded agents and every weapon class are loaded.");
   foreach(var t in new long[]{0,12600,200000,460000,462000,600000,1003000})
   {
    var expected=match.Players.Where(p=>match.Sample(p.Index,t) is {Alive:true}).Select(p=>p.CharacterGuid).Order().ToArray();
    var actual=source!.Sample(t);Require(actual.Where(p=>!p.IsDead).Select(p=>p.Guid).Order().SequenceEqual(expected),$"Living bodies at {t} ms match alive recorded players, including sample gaps.");
    Require(actual.All(p=>p.BodyParts>0&&p.Parts.All(part=>part.Vertices.Length>0&&part.Indices.Length>0&&part.Vertices.All(float.IsFinite))),$"Every body at {t} ms has finite renderable geometry.");
    bool Holds(RecordedPlayers.Instance p)=>GeneralPovWeapon.Supports(match.EquipmentAt(p.Player,p.IsDead?t-p.DeathAgeMs-1:t))&&!source.GunRecordedDropped(p.Player,t);
    Require(actual.All(p=>p.GunParts>0==Holds(p)),$"Every body at {t} ms has its supported recorded weapon, using pre-death equipment for corpses unless the gun was recorded falling. Differs: {string.Join(", ",actual.Where(p=>p.GunParts>0!=Holds(p)).Select(p=>$"{p.Player} dead={p.IsDead} parts={p.GunParts} drawn={p.Equipment} recorded={match.EquipmentAt(p.Player,p.IsDead?t-p.DeathAgeMs-1:t)}"))}");
    Require(actual.Where(p=>p.IsDead).All(p=>p.DeathAgeMs is >=0 and <RecordedPlayers.DeathLifetimeMs&&p.Equipment==(GeneralPovWeapon.EquipmentCode(match.EquipmentAt(p.Player,t-p.DeathAgeMs-1))??"")&&match.Kills.Any(k=>k.Victim==p.Player&&k.TimeMs==t-p.DeathAgeMs&&match.RoundAt(k.TimeMs)?.Number==match.RoundAt(t)?.Number)),$"Corpse instances at {t} ms are tied to a recorded death in this round and retain its equipment.");
   }
   foreach(var kill in match.Kills.Where(k=>match.Sample(k.Victim,k.TimeMs-1) is {Alive:true}).Take(10))
   {
    var corpse=source!.Sample(kill.TimeMs).SingleOrDefault(p=>p.Player==kill.Victim);Require(corpse is {IsDead:true,DeathAgeMs:0},$"Victim {kill.Victim} becomes a retained corpse at recorded death {kill.TimeMs}.");
    Require(corpse!.Equipment==(GeneralPovWeapon.EquipmentCode(match.EquipmentAt(kill.Victim,kill.TimeMs-1))??""),$"Victim {kill.Victim}'s corpse keeps the weapon recorded immediately before death.");
    Require(!source.Sample(kill.TimeMs+RecordedPlayers.DeathLifetimeMs).Any(p=>p.Player==kill.Victim&&p.IsDead&&p.DeathAgeMs>=RecordedPlayers.DeathLifetimeMs),$"Victim {kill.Victim}'s original corpse expires after its bounded lifetime.");
   }
   var probes=new(long Time,int Player)[]{(12600,0),(18368,1),(2237,2),(22924,3),(19010,4),(1167,5),(2587,6),(18316,7),(12740,8),(12490,9)};
   var seen=new List<object>();w.SelectTab(1);
   foreach(var probe in probes)
   {
    w.SelectPlayer(probe.Player);w.SeekTo(probe.Time);var frame=w.Current!;
    Require(frame.FirstPersonWeapon&&frame.AnimationRule==GeneralPovWeapon.Rule&&w.Gpu.ViewmodelContent is not null,$"Player {probe.Player} gets a reconstructed matching Classic outside recorder spans.");
    var withGun=await w.Gpu.CaptureExportFrameAsync(frame,640,360,CancellationToken.None,true);
    Require(!w.Gpu.LastPlayerGuids.Contains(match.Players[probe.Player].CharacterGuid),$"Player {probe.Player} does not draw their own third-person body in POV.");
    var withoutGun=await w.Gpu.CaptureExportFrameAsync(frame,640,360,CancellationToken.None,false);var changed=Changed(withGun,withoutGun);
    Require(changed>100,$"Player {probe.Player} gun is visibly rendered ({changed} changed pixels).");
    Png(withGun,640,360,Path.Combine(root,$"pov-player-{probe.Player}.png"));seen.Add(new{probe.Player,probe.Time,frame.Equipment,ChangedPixels=changed,Bodies=w.Gpu.LastPlayerBodiesDrawn});
   }
   stats["PlayerPov"]=seen;
   var classes=new(int Player,long Time)[]{(0,26028),(0,178383),(0,197410),(0,677863),(1,199981),(1,202201),(1,302708),(2,559529),(3,663047),(4,670549),(6,200755),(7,935974),(9,937662)};
   foreach(var probe in classes)
   {
    w.SelectPlayer(probe.Player);w.SeekTo(probe.Time);var frame=w.Current!;Require(frame.FirstPersonWeapon,$"Recorded {frame.Equipment} has a matching POV model.");
    var pixels=await w.Gpu.CaptureExportFrameAsync(frame,640,360,CancellationToken.None,true);
    var noGun=await w.Gpu.CaptureExportFrameAsync(frame,640,360,CancellationToken.None,false);
    Require(Changed(pixels,noGun)>100,$"Recorded {frame.Equipment} visibly changes the exported GPU frame.");
    Png(pixels,640,360,Path.Combine(root,$"pov-class-{GeneralPovWeapon.EquipmentCode(frame.Equipment)}.png"));
   }
   w.SelectTab(0);w.SeekTo(460000);var player=source!.Sample(460000).First(p=>p.Guid==866);var target=player.Root;
   var dx=target.X-startingPose.X;var dy=target.Y-startingPose.Y;var dz=target.Z+100-startingPose.Z;
   var pose=startingPose with{Yaw=Math.Atan2(dx,dy)*180/Math.PI,Pitch=Math.Atan2(dz,Math.Sqrt(dx*dx+dy*dy))*180/Math.PI,Fov=40};
   w.SetFreePoseForChecks(pose);var bodyFrame=w.Current!;var bodies=await w.Gpu.CaptureExportFrameAsync(bodyFrame,640,360,CancellationToken.None,false);
   Require(w.Gpu.LastPlayerBodiesDrawn>=5&&w.Gpu.LastPlayerGunsDrawn>0,"Free camera submits multiple recorded player bodies with equipped guns.");
   Require(w.Gpu.LastPlayerGuids.Contains(866),"The recovered Jett body is present in free camera.");
   Environment.SetEnvironmentVariable("MVM_PLAYERS_OFF","1");byte[] oldFrame;
   try{oldFrame=await w.Gpu.CaptureExportFrameAsync(bodyFrame,640,360,CancellationToken.None,false);}finally{Environment.SetEnvironmentVariable("MVM_PLAYERS_OFF",null);}
   Png(bodies,640,360,Path.Combine(root,"freecam-body.png"));Png(oldFrame,640,360,Path.Combine(root,"freecam-without-bodies.png"));
   Require(Changed(bodies,oldFrame)>100,"Recorded players visibly change free-camera GPU output ("+Changed(bodies,oldFrame)+" pixels).");
   var again=await w.Gpu.CaptureExportFrameAsync(bodyFrame,640,360,CancellationToken.None,false);Require(bodies.SequenceEqual(again),"Paused body/gun export is deterministic after toggling players.");
   await DollyVerification.CaptureAsync(w,Path.Combine(root,"studio-freecam.png"));
   var inside=bodyFrame with{Camera=bodyFrame.Camera with{X=target.X,Y=target.Y,Z=target.Z+150}};
   await w.Gpu.CaptureExportFrameAsync(inside,640,360,CancellationToken.None,false);Require(!w.Gpu.LastPlayerGuids.Contains(866),"Free camera inside a body hides the intersecting body and gun.");
   await w.Gpu.CaptureExportFrameAsync(bodyFrame,640,360,CancellationToken.None,false);Require(w.Gpu.LastPlayerGuids.Contains(866),"Flying out of a body at paused time restores it.");
   var rec=match.RecordingPlayer;var recorded=w.ClipForChecks.SeekPov(match,rec,462000,103);var presented=GeneralPovWeapon.ForPresentation(recorded);Require(presented.RecordedPovCamera==recorded.Camera&&presented.Magazine==recorded.Magazine&&presented.Reserve==recorded.Reserve&&presented.Player==recorded.Player&&presented.Pov==recorded.Pov,"Recording-player source aim, ammo and identity remain intact while recorded cosmetics and native weapon presentation are applied.");
   Require(GeneralPovWeapon.ForPresentation(presented)==presented,"Repeated presentation does not accumulate camera motion, zoom or provenance.");
   var trace=await w.Gpu.CapturePathTracedFrameAsync(bodyFrame,320,240,4,null,false).WaitAsync(TimeSpan.FromMinutes(3));
   Require(w.Gpu.LastPlayerBodiesDrawn>=5,"Path-traced export receives multiple recorded bodies.");Png(trace,320,240,Path.Combine(root,"freecam-traced.png"));
   stats["BodyDifferencePixels"]=Changed(bodies,oldFrame);stats["CachedBodyPoses"]=source.CachedPoses;
  }
  finally{w.Close();}
  File.WriteAllText(Path.Combine(root,"player-visibility-verification.json"),JsonSerializer.Serialize(new{Passed=true,Checks=checks,Stats=stats,Scope="Actual offscreen studio/GPU PNG renderer and path tracer; recorded roots/life/equipment, inferred poses. Physical input and game-fidelity animation are not verified."},new JsonSerializerOptions{WriteIndented=true}));
 }
}
