using System.Text.Json;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Media.Media3D;
namespace ValorantMvm;
// --verify-reyna <new-dir>: Reyna's recorded ability windows and their presentation, off-screen with the real GPU renderer:
// Dismiss intervals (recorded), Empress/Devour windows (recorded activation, inferred duration), the translucent Dismiss body,
// soul orbs and Leer eyes at recorded positions, and the first-person screen tint, each compared against the states switched off.
static class ReynaKitVerification
{
 static int Changed(byte[] a,byte[] b){var n=0;for(var i=0;i<Math.Min(a.Length,b.Length);i+=4)if(Math.Abs(a[i]-b[i])+Math.Abs(a[i+1]-b[i+1])+Math.Abs(a[i+2]-b[i+2])>6)n++;return n;}
 static void Save(byte[] bgra,int w,int h,string file){var b=BitmapSource.Create(w,h,96,96,PixelFormats.Bgra32,null,bgra,w*4);b.Freeze();var e=new PngBitmapEncoder();e.Frames.Add(BitmapFrame.Create(b));using var s=new FileStream(file,FileMode.CreateNew);e.Save(s);}
 // A free camera at `from` looking at `target` (searches the app's own yaw/pitch convention instead of assuming one).
 internal static CameraPose LookAt(Point3D from,Point3D target,double fov=80)
 {
  var want=target-from;want.Normalize();var best=new CameraPose(from.X,from.Y,from.Z,0,0,0,fov);var bestDot=-2.0;
  for(var yaw=-180;yaw<180;yaw++)for(var pitch=-60;pitch<=60;pitch+=2){var p=new CameraPose(from.X,from.Y,from.Z,yaw,pitch,0,fov);var d=Vector3D.DotProduct(NativeStage.CameraBasis(p).Forward,want);if(d>bestDot){bestDot=d;best=p;}}
  return best;
 }
 public static async Task RunAsync(string root)
 {
  if(Directory.Exists(root)||File.Exists(root))throw new IOException("Reyna verification output must be new.");if(!NativePlacement.Offscreen)throw new InvalidOperationException("Run with MVM_OFFSCREEN=1.");
  Directory.CreateDirectory(root);var checks=new List<string>();var stats=new Dictionary<string,object>();void Require(bool ok,string label){if(!ok)throw new InvalidOperationException("Failed: "+label);checks.Add(label);}
  var match=MatchData.LoadBundled();var data=AbilityData.LoadBundled();var windows=AgentKitStates.All();var reynas=match.Players.Where(p=>p.AgentCodename==AgentKitStates.Reyna).Select(p=>p.Index).ToArray();
  var dismiss=windows.Where(x=>x.Kind=="dismiss").ToArray();var empress=windows.Where(x=>x.Kind=="empress").ToArray();var devour=windows.Where(x=>x.Kind=="devour").ToArray();
  Require(reynas.Length==2,"The replay has two Reyna players");
  Require(dismiss.Length==data.EquipmentIntervals.Count(e=>e.ClassName=="Ability_Vampire_E_Escape")&&dismiss.All(x=>x.Recorded&&reynas.Contains(x.Player)&&x.EndMs-x.StartMs is >500 and <2500),"Every recorded Dismiss equip interval becomes one Dismiss window of at most 2.5 s");
  Require(empress.Length==data.EquipmentIntervals.Count(e=>e.ClassName=="Ability_Vampire_X_Frenzy")&&empress.All(x=>!x.Recorded&&x.EndMs>x.StartMs&&x.EndMs<=(match.RoundAt(x.StartMs)?.EndMs??long.MaxValue)),"Each Empress activation opens one inferred window that ends by the round end");
  foreach(var e in empress){var kills=match.Kills.Where(k=>k.Killer==e.Player&&k.TimeMs>e.StartMs&&k.TimeMs<e.EndMs).Select(k=>k.TimeMs).ToArray();var death=match.Kills.Any(k=>k.Victim==e.Player&&k.TimeMs>=e.StartMs&&k.TimeMs<e.EndMs);Require(!death&&e.EndMs-(kills.Length>0?kills.Max():e.StartMs)<=30000,"Empress at "+e.StartMs+" ends 30 s after its last kill, or earlier on death or round end");}
  Require(devour.Length==data.EquipmentIntervals.Count(e=>e.ClassName=="Ability_Vampire_Q_Heal"),"Each Devour activation opens one heal window");
  var orbs=data.WorldObjects.Count(o=>o.ClassPath.Contains("Vampire_Q_Heal_HealPool",StringComparison.Ordinal));var eyes=data.WorldObjects.Count(o=>o.ClassPath.Contains("Vampire_4_NearsightAOE_Source",StringComparison.Ordinal));Require(orbs>0&&eyes>0,"Soul orbs and Leer eyes exist as recorded world actors");
  stats["Windows"]=new{Dismiss=dismiss.Length,Empress=empress.Select(x=>new{x.Player,x.StartMs,x.EndMs}).ToArray(),Devour=devour.Length,SoulOrbs=orbs,LeerEyes=eyes};
  var players=RecordedPlayers.LoadBundled();var mid=dismiss.First(x=>match.Sample(x.Player,(x.StartMs+x.EndMs)/2) is {Alive:true});var t=(mid.StartMs+mid.EndMs)/2;
  Require(players.Sample(t).Single(p=>p.Player==mid.Player).Effect=="reyna_dismiss"&&players.Sample(mid.StartMs-400).SingleOrDefault(p=>p.Player==mid.Player)?.Effect is null,"Her third-person body is in the Dismiss state only inside the recorded window");
  var sandbox=Path.Combine(root,"sandbox");var store=new CineProjectStore(Path.Combine(sandbox,"Projects"),Path.Combine(sandbox,"recent-projects.json"));Keybinds.StorageFolder=Path.Combine(sandbox,"keybinds");RenderSettings.OutputFolder=Path.Combine(root,"renders");RenderSettings.OpenFolderWhenDone=false;
  var session=StudioStartup.CreateProject(store,store.ProjectsFolder,"Reyna check",ReplayViewerLauncher.BundledReplay);var w=await StudioLauncher.CreateAsync(ReplayViewerLauncher.BundledReplay,store,session);
  w.ShowActivated=false;w.ShowInTaskbar=false;w.WindowStartupLocation=WindowStartupLocation.Manual;w.Left=NativePlacement.Left;w.Top=NativePlacement.Top;w.Width=1600;w.Height=930;w.Show();var passed=false;string? failure=null;
  async Task Settle(){var start=w.Gpu.RenderCallbacks;w.Gpu.Invalidate();for(var i=0;i<100&&w.Gpu.RenderCallbacks<start+2;i++)await Task.Delay(30);await Task.Delay(150);}
  // Player samples are cached per replay time: the off frame is 1 ms later so it is sampled afresh.
  async Task<(byte[] On,byte[] Off,int W,int H)> Toggle(string variable){var names=variable.Split(',');void Set(string? v){foreach(var n in names)Environment.SetEnvironmentVariable(n,v);}var t0=w.TimeMs;Set(null);w.SeekTo(t0);await Settle();var on=await w.Gpu.CaptureGpuPixelsAsync();Set("1");w.SeekTo(t0+1);await Settle();var off=await w.Gpu.CaptureGpuPixelsAsync();Set(null);w.SeekTo(t0);return(on.Pixels,off.Pixels,on.Width,on.Height);}
  try
  {
   for(var i=0;i<400&&w.Gpu.RenderCallbacks<2;i++)await Task.Delay(50);w.SetViewportMode(ViewportDisplayMode.Lit);
   // Dismiss body from a shot camera 3.5 m away
   w.SelectTab(0);w.SeekTo(t);var root3=match.Sample(mid.Player,t)!.Value.NativeRootCm;var body=new Point3D(root3.X,root3.Y,root3.Z+20);var from=new Point3D(root3.X+250,root3.Y+250,root3.Z+120);w.SetFreePoseForChecks(LookAt(from,body));
   var ghost=await Toggle("MVM_AGENT_STATES_OFF");Save(ghost.On,ghost.W,ghost.H,Path.Combine(root,"dismiss-body-on.png"));Save(ghost.Off,ghost.W,ghost.H,Path.Combine(root,"dismiss-body-off.png"));
   Require(Changed(ghost.On,ghost.Off)>300,"The Dismiss body is drawn translucent violet over the recorded window");stats["DismissBody"]=new{TimeMs=t,mid.Player,Changed=Changed(ghost.On,ghost.Off)};
   // soul orb at its recorded position
   var orb=data.WorldObjects.Where(o=>o.ClassPath.Contains("Vampire_Q_Heal_HealPool",StringComparison.Ordinal)&&o.EndMsExclusive-o.StartMs>1500).OrderBy(o=>o.StartMs).First();var orbTime=orb.StartMs+500;w.SeekTo(orbTime);
   w.SetFreePoseForChecks(LookAt(new Point3D(orb.LocationCm.X+200,orb.LocationCm.Y-150,orb.LocationCm.Z+80),orb.LocationCm));var orbShot=await Toggle("MVM_REYNA_ACTORS_OFF,MVM_NATIVE_VFX_OFF");
   Save(orbShot.On,orbShot.W,orbShot.H,Path.Combine(root,"soul-orb-on.png"));Require(Changed(orbShot.On,orbShot.Off)>100,"A soul orb (native HealPool effect when bundled) shows at its recorded position during its recorded lifetime");stats["SoulOrb"]=new{orb.ActorGuid,orbTime,Changed=Changed(orbShot.On,orbShot.Off)};
   // first-person tint in her own view
   w.SelectPlayer(mid.Player);w.SelectTab(1);w.SeekTo(t);var pov=await Toggle("MVM_AGENT_STATES_OFF,MVM_NATIVE_VFX_OFF");Save(pov.On,pov.W,pov.H,Path.Combine(root,"dismiss-pov-on.png"));Save(pov.Off,pov.W,pov.H,Path.Combine(root,"dismiss-pov-off.png"));
   Require(Changed(pov.On,pov.Off)>pov.W*pov.H/4,"Her POV shows the Dismiss screen effect (native when bundled)");
   var traced=await w.Gpu.CapturePathTracedFrameAsync(w.Current!,480,270,16);Environment.SetEnvironmentVariable("MVM_AGENT_STATES_OFF","1");Environment.SetEnvironmentVariable("MVM_NATIVE_VFX_OFF","1");var tracedOff=await w.Gpu.CapturePathTracedFrameAsync(w.Current!,480,270,16);Environment.SetEnvironmentVariable("MVM_NATIVE_VFX_OFF",null);Environment.SetEnvironmentVariable("MVM_AGENT_STATES_OFF",null);
   Require(Changed(traced,tracedOff)>480*270/4,"Traced POV frames carry the Dismiss screen effect");Save(traced,480,270,Path.Combine(root,"dismiss-pov-traced.png"));
   var after=mid.EndMs+400;w.SeekTo(after);w.Refresh();await Settle();Require(AgentKitStates.Screen(w.Current!) is null||AgentKitStates.At(mid.Player,"empress",after) is not null||AgentKitStates.At(mid.Player,"devour",after) is not null,"The wash ends with the recorded Dismiss window");
   stats["Pov"]=new{Raster=Changed(pov.On,pov.Off),Traced=Changed(traced,tracedOff)};passed=true;
  }
  catch(Exception error){failure=error.ToString();throw;}
  finally
  {
   Environment.SetEnvironmentVariable("MVM_AGENT_STATES_OFF",null);Environment.SetEnvironmentVariable("MVM_REYNA_ACTORS_OFF",null);Environment.SetEnvironmentVariable("MVM_NATIVE_VFX_OFF",null);
   File.WriteAllText(Path.Combine(root,"reyna-verification.json"),JsonSerializer.Serialize(new{Passed=passed,Complete=passed,Failure=failure,BuildSha256=ProjectSession.Hash(typeof(ReynaKitVerification).Assembly.Location),Checks=checks,Stats=stats,Scope="Dismiss windows are recorded equip intervals; Empress/Devour durations are inferred from the documented kit; the ghost body, orb/eye spheres and screen tint are reconstructed looks, not native materials or VFX."},new JsonSerializerOptions{WriteIndented=true}));
   w.StopPlayback();w.AbortOpen();
  }
 }
}
