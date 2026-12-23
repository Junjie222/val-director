using System.Text.Json;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Media.Media3D;
namespace ValorantMvm;
// --capture-native-shots <new-dir> <shots.json> [replay id]: same-camera review frames of native ability VFX at fixed replay times, raster (and traced
// on request), each with a native-VFX-off frame from the same camera. For before/after review run it twice with the same resolved shots
// file (the earlier presentation: MVM_AUDIT_OFF=1 and MVM_NATIVE_VFX_DIR=<earlier bundle folder>). A shot names either an explicit camera
// ("eye"/"target", app native centimetres) or a recorded actor ("guid", "offset_ms" from its start, "distance", "azimuth"/"elevation" in
// degrees, "lift" cm above the actor): the actor's position comes from its recorded spawn, its recorded pawn track or its inferred flight.
// shots-resolved.json in the output repeats every shot with its explicit eye/target/time and lists the native sources drawn.
// "auto": true (actor shots) tries four azimuths (90° apart) at two elevations and keeps the camera where switching the native
// effects off changes the most pixels (the effect is in view, not behind a wall). "only": a substring every drawn native source must
// contain (isolation). "player" (its index, with "time_ms") is that player's own view with the hands and gun. "explode": true also saves one frame per drawn source (<name>-e<k>.png; each key is listed in shots-resolved.json).
static class NativeVfxShots
{
 static void Save(byte[] bgra,int w,int h,string file){var b=BitmapSource.Create(w,h,96,96,PixelFormats.Bgra32,null,bgra,w*4);b.Freeze();var e=new PngBitmapEncoder();e.Frames.Add(BitmapFrame.Create(b));using var s=new FileStream(file,FileMode.CreateNew);e.Save(s);}
 static double Num(JsonElement e,string n,double fallback)=>e.TryGetProperty(n,out var v)&&v.ValueKind==JsonValueKind.Number?v.GetDouble():fallback;
 static Point3D? Point(JsonElement e,string n)=>e.TryGetProperty(n,out var v)&&v.ValueKind==JsonValueKind.Array&&v.GetArrayLength()==3?new(v[0].GetDouble(),v[1].GetDouble(),v[2].GetDouble()):null;
 static int Changed(byte[] a,byte[] b){var c=0;for(var k=0;k<Math.Min(a.Length,b.Length);k+=4)if(Math.Abs(a[k]-b[k])+Math.Abs(a[k+1]-b[k+1])+Math.Abs(a[k+2]-b[k+2])>6)c++;return c;}
 // Recorded actor position (native cm) at a replay time: inferred flight for projectiles, recorded track for pawns, else the spawn point.
 internal static Point3D ActorAt(AbilityData data,NativeVfx vfx,AbilityData.Object o,long t)
 {
  var s=Math.Max(0,(t-o.StartMs)/1000d);
  if(o.Kind=="projectile"&&NativeVfxScene.RecordedPath(vfx,o) is { } flown){var m=flown(s);return new(m.OffsetX,-m.OffsetY,m.OffsetZ);}
  if(o.Kind=="projectile"&&NativeVfxScene.ImpactFor(data,o) is { } impact){var p=NativeVfxScene.Flight(o,impact,s).Position;return new(p.X,-p.Y,p.Z);}
  if(NativeVfxScene.StraightFlight(vfx,o) is { } straight){var m=straight(s);return new(m.OffsetX,-m.OffsetY,m.OffsetZ);}
  if(NativeVfxScene.RecordedPath(vfx,o) is { } path){var m=path(s);return new(m.OffsetX,-m.OffsetY,m.OffsetZ);}
  return o.LocationCm;
 }
 sealed record Shot(string Name,long Time,Point3D Eye,Point3D Target,double Fov,bool Traced,Point3D[] Candidates,string? Only,bool Explode,int Player=-1);
 public static async Task RunAsync(string root,string specFile,string? replay=null)
 {
  if(Directory.Exists(root)||File.Exists(root))throw new IOException("Shots output must be new.");if(!NativePlacement.Offscreen)throw new InvalidOperationException("Run with MVM_OFFSCREEN=1.");
  if(replay is not null)ReplayPacks.Activate(ReplayPacks.All.FirstOrDefault(p=>p.Id==replay||p.ReplaySha256.StartsWith(replay,StringComparison.OrdinalIgnoreCase))??throw new InvalidDataException("No replay pack "+replay));
  var source=replay is null?ReplayViewerLauncher.BundledReplay:ReplayPacks.Active.ReplayPath;using var spec=JsonDocument.Parse(File.ReadAllBytes(specFile));Directory.CreateDirectory(root);var data=AbilityData.LoadBundled();var vfx=NativeVfx.LoadBundled();var spp=int.TryParse(Environment.GetEnvironmentVariable("MVM_CAPTURE_SPP"),out var n)?n:48;
  var shots=new List<Shot>();
  foreach(var x in spec.RootElement.EnumerateArray())
  {
   var name=x.GetProperty("name").GetString()!;if(name.IndexOfAny(Path.GetInvalidFileNameChars())>=0)throw new InvalidDataException("Bad shot name.");var fov=Num(x,"fov",70);var traced=x.TryGetProperty("traced",out var tr)&&tr.ValueKind==JsonValueKind.True;
   var only=x.TryGetProperty("only",out var on)&&on.ValueKind==JsonValueKind.String?on.GetString():null;var explode=x.TryGetProperty("explode",out var ex)&&ex.ValueKind==JsonValueKind.True;
   if(Point(x,"eye") is { } eye&&Point(x,"target") is { } target){shots.Add(new(name,(long)Num(x,"time_ms",0),eye,target,fov,traced,[],only,explode));continue;}
   if(Num(x,"player",-1) is >=0 and var viewer){shots.Add(new(name,(long)Num(x,"time_ms",0),default,default,fov,traced,[],only,explode,(int)viewer));continue;}
   var guid=(int)Num(x,"guid",-1);var o=data.WorldObjects.FirstOrDefault(w=>w.ActorGuid==guid)??throw new InvalidDataException($"Unknown actor {guid}.");var t=o.StartMs+(long)Num(x,"offset_ms",0);
   var at=ActorAt(data,vfx,o,t);var aim=new Point3D(at.X,at.Y,at.Z+Num(x,"lift",40));var az=Num(x,"azimuth",35)*Math.PI/180;var el=Num(x,"elevation",25)*Math.PI/180;var dist=Num(x,"distance",500);
   Point3D Orbit(double a,double e,double d)=>aim+new Vector3D(Math.Cos(a)*Math.Cos(e)*d,Math.Sin(a)*Math.Cos(e)*d,Math.Sin(e)*d);
   var auto=x.TryGetProperty("auto",out var au)&&au.ValueKind==JsonValueKind.True;
   var candidates=auto?(from e in new[]{el,el+25*Math.PI/180} from k in Enumerable.Range(0,4) select Orbit(az+k*Math.PI/2,e,dist)).ToArray():[];
   shots.Add(new(name,t,Orbit(az,el,dist),aim,fov,traced,candidates,only,explode));
  }
  var sandbox=Path.Combine(root,"sandbox");var store=new CineProjectStore(Path.Combine(sandbox,"Projects"),Path.Combine(sandbox,"recent-projects.json"));Keybinds.StorageFolder=Path.Combine(sandbox,"keybinds");RenderSettings.OutputFolder=Path.Combine(root,"renders");RenderSettings.OpenFolderWhenDone=false;
  var session=StudioStartup.CreateProject(store,store.ProjectsFolder,"Native VFX shots",source);var w=await StudioLauncher.CreateAsync(source,store,session);
  w.ShowActivated=false;w.ShowInTaskbar=false;w.WindowStartupLocation=WindowStartupLocation.Manual;w.Left=NativePlacement.Left;w.Top=NativePlacement.Top;w.Width=1600;w.Height=930;w.Show();
  async Task Settle(){var start=w.Gpu.RenderCallbacks;w.Gpu.Invalidate();for(var i=0;i<100&&w.Gpu.RenderCallbacks<start+2;i++)await Task.Delay(30);await Task.Delay(150);}
  var results=new List<object>();var off=Environment.GetEnvironmentVariable("MVM_NATIVE_VFX_OFF");
  async Task<(byte[] On,byte[] Off,int W,int H)> Pair(Point3D eye,Point3D target,double fov,long time)
  {
   w.SetFreePoseForChecks(ReynaKitVerification.LookAt(eye,target,fov));Environment.SetEnvironmentVariable("MVM_NATIVE_VFX_OFF",off);w.SeekTo(time);await Settle();var a=await w.Gpu.CaptureGpuPixelsAsync();
   Environment.SetEnvironmentVariable("MVM_NATIVE_VFX_OFF","1");w.SeekTo(time+1);await Settle();var b=await w.Gpu.CaptureGpuPixelsAsync();Environment.SetEnvironmentVariable("MVM_NATIVE_VFX_OFF",off);return(a.Pixels,b.Pixels,a.Width,a.Height);
  }
  try
  {
   for(var i=0;i<400&&w.Gpu.RenderCallbacks<2;i++)await Task.Delay(50);w.SetViewportMode(ViewportDisplayMode.Lit);w.SelectTab(0);
   foreach(var shot in shots)
   {
    var s=shot;NativeVfxScene.SourceFilter=s.Only is { } only?src=>src.Contains(only,StringComparison.Ordinal):null;
    if(s.Candidates.Length>0)
    {
     var best=(Eye:s.Eye,Changed:-1);foreach(var c in s.Candidates){var p=await Pair(c,s.Target,s.Fov,s.Time);var changed=Changed(p.On,p.Off);if(changed>best.Changed)best=(c,changed);}
     s=s with{Eye=best.Eye};
    }
    if(s.Player>=0)
    {
     w.SelectTab(1);w.SelectPlayer(s.Player);w.SeekTo(s.Time);await Settle();var own=await w.Gpu.CaptureGpuPixelsAsync();Save(own.Pixels,own.Width,own.Height,Path.Combine(root,s.Name+".png"));var held=w.Current!;
     results.Add(new{name=s.Name,time_ms=s.Time,player=s.Player,held.Equipment,held.FirstPersonWeapon,held.Camera.Fov,PovFlashes=w.Gpu.LastPovShotMuzzlesDrawn,Parts=w.Gpu.LastNativeVfxParts,Sources=w.Gpu.LastNativeVfxSources.ToArray()});w.SelectTab(0);continue;
    }
    var pose=ReynaKitVerification.LookAt(s.Eye,s.Target,s.Fov);w.SetFreePoseForChecks(pose);Environment.SetEnvironmentVariable("MVM_NATIVE_VFX_OFF",off);w.SeekTo(s.Time);await Settle();var on=await w.Gpu.CaptureGpuPixelsAsync();
    Save(on.Pixels,on.Width,on.Height,Path.Combine(root,s.Name+".png"));var parts=w.Gpu.LastNativeVfxParts;var sources=w.Gpu.LastNativeVfxSources.ToArray();
    if(s.Traced){var traced=await w.Gpu.CapturePathTracedFrameAsync(w.Current!,960,540,spp);Save(traced,960,540,Path.Combine(root,s.Name+"-traced.png"));}
    Environment.SetEnvironmentVariable("MVM_NATIVE_VFX_OFF","1");w.SeekTo(s.Time+1);await Settle();var none=await w.Gpu.CaptureGpuPixelsAsync();Environment.SetEnvironmentVariable("MVM_NATIVE_VFX_OFF",off);
    Save(none.Pixels,none.Width,none.Height,Path.Combine(root,s.Name+"-off.png"));
    var exploded=new List<object>();
    if(s.Explode)for(var k=0;k<sources.Length;k++)
    {
     var key=sources[k];NativeVfxScene.SourceFilter=src=>src==key;w.SetFreePoseForChecks(pose);w.SeekTo(s.Time);await Settle();var one=await w.Gpu.CaptureGpuPixelsAsync();
     Save(one.Pixels,one.Width,one.Height,Path.Combine(root,$"{s.Name}-e{k:00}.png"));exploded.Add(new{file=$"{s.Name}-e{k:00}.png",source=key,ChangedPixels=Changed(one.Pixels,none.Pixels)});
    }
    NativeVfxScene.SourceFilter=null;
    results.Add(new{name=s.Name,time_ms=s.Time,eye=new[]{s.Eye.X,s.Eye.Y,s.Eye.Z},target=new[]{s.Target.X,s.Target.Y,s.Target.Z},fov=s.Fov,traced=s.Traced,only=s.Only,Parts=parts,ChangedPixels=Changed(on.Pixels,none.Pixels),Sources=sources,Exploded=exploded});
   }
  }
  finally
  {
   File.WriteAllText(Path.Combine(root,"shots-resolved.json"),JsonSerializer.Serialize(results,new JsonSerializerOptions{WriteIndented=true}));
   File.WriteAllText(Path.Combine(root,"shots-meta.json"),JsonSerializer.Serialize(new{Bundle=NativeVfx.DataDirectory,AuditOff=NativeVfx.AuditOff,Evidence=NativeVfx.Evidence},new JsonSerializerOptions{WriteIndented=true}));
   NativeVfxScene.SourceFilter=null;w.StopPlayback();w.AbortOpen();
  }
 }
}
