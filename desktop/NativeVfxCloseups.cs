using System.IO;
using System.Text.Json;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Media.Media3D;
namespace ValorantMvm;
// --capture-native-closeups <new-dir> [cameras.json]: same-camera close-ups of recorded effects whose Cascade translation the coverage
// pass touched (sprite alignment and pivots, camera-facing meshes, size-module order, draw limits, trails), raster with native effects
// on and off, and traced. Without a cameras file each shot takes the candidate camera where switching native effects off changes the
// most pixels and saves the poses to cameras.json; with one, those poses and times are reused exactly, so another build renders the
// same views for a before/after review. Uses only the studio window's check hooks (no evaluator internals).
static class NativeVfxCloseups
{
 // Fraction: share of a projectile's recorded flight; OffsetMs: after a world object's recorded spawn. Distance/Height: the world-object
 // candidate ring around the actor (eight headings).
 sealed record Shot(string Name,string Class,double Fraction,long OffsetMs,double Distance,double Height);
 sealed record Saved(string Name,long TimeMs,CameraPose Pose,int Changed);
 static readonly Shot[] Shots=
 [
  new("mosh-explosion","Patch_Aggrobot_C_ExplodeyPatch",0,3300,480,170),
  new("gekko-reclaim-orb","GameObject_Aggrobot_Reclaim_Orb_Turret",0,1200,260,110),
  new("sova-shock-dart","Projectile_Hunter_4_ExplosiveBolt",.5,0,0,0),
  new("sova-recon-bolt","Projectile_Hunter_Q_RevealBolt",.5,0,0,0),
  new("sova-bolt-impact","GameObject_Hunter_Q_SonarBolt",0,300,260,80),
  new("reyna-leer","GameObject_Vampire_4_NearsightAOE_Source",0,900,320,30),
  new("reyna-soul-orb","GameObject_Vampire_Q_Heal_HealPool_High",0,900,220,60),
  new("miks-heal","GameObject_Thumper_Heal",0,1000,320,170),
  new("miks-concuss-dart","Projectile_Thumper_Concuss",.5,0,0,0),
 ];
 static int Changed(byte[] a,byte[] b){var n=0;for(var i=0;i<Math.Min(a.Length,b.Length);i+=4)if(Math.Abs(a[i]-b[i])+Math.Abs(a[i+1]-b[i+1])+Math.Abs(a[i+2]-b[i+2])>6)n++;return n;}
 static void Save(byte[] bgra,int w,int h,string file){var b=BitmapSource.Create(w,h,96,96,PixelFormats.Bgra32,null,bgra,w*4);b.Freeze();var e=new PngBitmapEncoder();e.Frames.Add(BitmapFrame.Create(b));using var s=new FileStream(file,FileMode.CreateNew);e.Save(s);}
 static Point3D Native(Point3D ue)=>new(ue.X,-ue.Y,ue.Z);
 public static async Task RunAsync(string root,string? cameraFile)
 {
  if(Directory.Exists(root)||File.Exists(root))throw new IOException("Close-up output must be new.");if(!NativePlacement.Offscreen)throw new InvalidOperationException("Run with MVM_OFFSCREEN=1.");
  var reuse=cameraFile is null?null:JsonSerializer.Deserialize<Saved[]>(File.ReadAllText(cameraFile))!.ToDictionary(s=>s.Name,StringComparer.Ordinal);
  Directory.CreateDirectory(root);var data=AbilityData.LoadBundled();var saved=new List<Saved>();var spp=int.TryParse(Environment.GetEnvironmentVariable("MVM_CAPTURE_SPP"),out var n)?n:48;
  var sandbox=Path.Combine(root,"sandbox");var store=new CineProjectStore(Path.Combine(sandbox,"Projects"),Path.Combine(sandbox,"recent-projects.json"));Keybinds.StorageFolder=Path.Combine(sandbox,"keybinds");RenderSettings.OutputFolder=Path.Combine(root,"renders");RenderSettings.OpenFolderWhenDone=false;
  var session=StudioStartup.CreateProject(store,store.ProjectsFolder,"Native VFX close-ups",ReplayViewerLauncher.BundledReplay);var w=await StudioLauncher.CreateAsync(ReplayViewerLauncher.BundledReplay,store,session);
  w.ShowActivated=false;w.ShowInTaskbar=false;w.WindowStartupLocation=WindowStartupLocation.Manual;w.Left=NativePlacement.Left;w.Top=NativePlacement.Top;w.Width=1600;w.Height=930;w.Show();
  async Task Settle(){var start=w.Gpu.RenderCallbacks;w.Gpu.Invalidate();for(var i=0;i<100&&w.Gpu.RenderCallbacks<start+2;i++)await Task.Delay(30);await Task.Delay(150);}
  async Task<(byte[] Pixels,int Width,int Height)> Frame(CameraPose pose,long t,bool native){Environment.SetEnvironmentVariable("MVM_NATIVE_VFX_OFF",native?null:"1");try{w.SetFreePoseForChecks(pose);w.SeekTo(t+1);w.SeekTo(t);await Settle();var c=await w.Gpu.CaptureGpuPixelsAsync();return(c.Pixels,c.Width,c.Height);}finally{Environment.SetEnvironmentVariable("MVM_NATIVE_VFX_OFF",null);}}
  try
  {
   for(var i=0;i<400&&w.Gpu.RenderCallbacks<2;i++)await Task.Delay(50);w.SetViewportMode(ViewportDisplayMode.Lit);w.SelectTab(0);
   foreach(var shot in Shots)
   {
    var o=data.WorldObjects.Where(x=>x.ClassPath.EndsWith("/"+shot.Class,StringComparison.Ordinal)).OrderByDescending(x=>x.EndMsExclusive-x.StartMs).ThenBy(x=>x.StartMs).FirstOrDefault();if(o is null)continue;
    long t;var candidates=new List<CameraPose>();
    if(o.Kind=="projectile")
    {
     if(NativeVfxScene.ImpactFor(data,o) is not { } impact)continue;t=o.StartMs+(long)((impact.StartMs-o.StartMs)*shot.Fraction);var at=NativeVfxScene.Flight(o,impact,(t-o.StartMs)/1000d);var target=Native(at.Position);
     var dir=Native((Point3D)NativeVfx.RotateUe(new(1,0,0),at.Rotation))-new Point3D();dir.Normalize();var side=Vector3D.CrossProduct(dir,new(0,0,1));if(side.LengthSquared<1e-6)side=new(0,1,0);side.Normalize();
     foreach(var s in new[]{1,-1})candidates.Add(ReynaKitVerification.LookAt(target-dir*110+side*55*s+new Vector3D(0,0,22),target,70));
    }
    else
    {
     t=o.StartMs+shot.OffsetMs;var target=new Point3D(o.LocationCm.X,o.LocationCm.Y,o.LocationCm.Z+40);
     for(var k=0;k<8;k++){var a=k*Math.PI/4;candidates.Add(ReynaKitVerification.LookAt(target+new Vector3D(Math.Cos(a)*shot.Distance,Math.Sin(a)*shot.Distance,shot.Height),target,60));}
    }
    var best=(Pose:candidates[0],Changed:-1);
    if(reuse is not null&&reuse.TryGetValue(shot.Name,out var known)){t=known.TimeMs;best=(known.Pose,known.Changed);}
    else foreach(var pose in candidates){var changed=Changed((await Frame(pose,t,true)).Pixels,(await Frame(pose,t,false)).Pixels);if(changed>best.Changed)best=(pose,changed);}
    var on=await Frame(best.Pose,t,true);var off=await Frame(best.Pose,t,false);
    Save(on.Pixels,on.Width,on.Height,Path.Combine(root,shot.Name+".png"));Save(off.Pixels,off.Width,off.Height,Path.Combine(root,shot.Name+"-off.png"));
    w.SetFreePoseForChecks(best.Pose);w.SeekTo(t);await Settle();var traced=await w.Gpu.CapturePathTracedFrameAsync(w.Current!,960,540,spp);Save(traced,960,540,Path.Combine(root,shot.Name+"-traced.png"));
    saved.Add(new(shot.Name,t,best.Pose,best.Changed));
   }
  }
  finally{File.WriteAllText(Path.Combine(root,"cameras.json"),JsonSerializer.Serialize(saved,new JsonSerializerOptions{WriteIndented=true}));w.StopPlayback();w.AbortOpen();}
 }
}
