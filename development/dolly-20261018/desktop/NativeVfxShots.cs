using System.Text.Json;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Media.Media3D;
namespace ValorantMvm;
// --capture-native-shots <new-dir> <shots.json>: same-camera review frames of native ability VFX at fixed replay times, raster (and traced
// on request), each with a native-VFX-off frame from the same camera. For before/after review run it twice with the same resolved shots
// file (the earlier presentation: MVM_AUDIT_OFF=1 and MVM_NATIVE_VFX_DIR=<earlier bundle folder>). A shot names either an explicit camera
// ("eye"/"target", app native centimetres) or a recorded actor ("guid", "offset_ms" from its start, "distance", "azimuth"/"elevation" in
// degrees, "lift" cm above the actor): the actor's position comes from its recorded spawn, its recorded pawn track or its inferred flight.
// shots-resolved.json in the output repeats every shot with its explicit eye/target/time and lists the native sources drawn.
static class NativeVfxShots
{
 static void Save(byte[] bgra,int w,int h,string file){var b=BitmapSource.Create(w,h,96,96,PixelFormats.Bgra32,null,bgra,w*4);b.Freeze();var e=new PngBitmapEncoder();e.Frames.Add(BitmapFrame.Create(b));using var s=new FileStream(file,FileMode.CreateNew);e.Save(s);}
 static double Num(JsonElement e,string n,double fallback)=>e.TryGetProperty(n,out var v)&&v.ValueKind==JsonValueKind.Number?v.GetDouble():fallback;
 static Point3D? Point(JsonElement e,string n)=>e.TryGetProperty(n,out var v)&&v.ValueKind==JsonValueKind.Array&&v.GetArrayLength()==3?new(v[0].GetDouble(),v[1].GetDouble(),v[2].GetDouble()):null;
 // Recorded actor position (native cm) at a replay time: inferred flight for projectiles, recorded track for pawns, else the spawn point.
 static Point3D ActorAt(AbilityData data,NativeVfx vfx,AbilityData.Object o,long t)
 {
  var s=Math.Max(0,(t-o.StartMs)/1000d);
  if(o.Kind=="projectile"&&NativeVfxScene.ImpactFor(data,o) is { } impact){var p=NativeVfxScene.Flight(o,impact,s).Position;return new(p.X,-p.Y,p.Z);}
  if(NativeVfxScene.PawnPath(vfx,o) is { } path){var m=path(s);return new(m.OffsetX,-m.OffsetY,m.OffsetZ);}
  return o.LocationCm;
 }
 public static async Task RunAsync(string root,string specFile)
 {
  if(Directory.Exists(root)||File.Exists(root))throw new IOException("Shots output must be new.");if(!NativePlacement.Offscreen)throw new InvalidOperationException("Run with MVM_OFFSCREEN=1.");
  using var spec=JsonDocument.Parse(File.ReadAllBytes(specFile));Directory.CreateDirectory(root);var data=AbilityData.LoadBundled();var vfx=NativeVfx.LoadBundled();var spp=int.TryParse(Environment.GetEnvironmentVariable("MVM_CAPTURE_SPP"),out var n)?n:48;
  var shots=new List<(string Name,long Time,Point3D Eye,Point3D Target,double Fov,bool Traced)>();
  foreach(var x in spec.RootElement.EnumerateArray())
  {
   var name=x.GetProperty("name").GetString()!;if(name.IndexOfAny(Path.GetInvalidFileNameChars())>=0)throw new InvalidDataException("Bad shot name.");var fov=Num(x,"fov",70);var traced=x.TryGetProperty("traced",out var tr)&&tr.ValueKind==JsonValueKind.True;
   if(Point(x,"eye") is { } eye&&Point(x,"target") is { } target){shots.Add((name,(long)Num(x,"time_ms",0),eye,target,fov,traced));continue;}
   var guid=(int)Num(x,"guid",-1);var o=data.WorldObjects.FirstOrDefault(w=>w.ActorGuid==guid)??throw new InvalidDataException($"Unknown actor {guid}.");var t=o.StartMs+(long)Num(x,"offset_ms",0);
   var at=ActorAt(data,vfx,o,t);var aim=new Point3D(at.X,at.Y,at.Z+Num(x,"lift",40));var az=Num(x,"azimuth",35)*Math.PI/180;var el=Num(x,"elevation",25)*Math.PI/180;var dist=Num(x,"distance",500);
   shots.Add((name,t,aim+new Vector3D(Math.Cos(az)*Math.Cos(el)*dist,Math.Sin(az)*Math.Cos(el)*dist,Math.Sin(el)*dist),aim,fov,traced));
  }
  var sandbox=Path.Combine(root,"sandbox");var store=new CineProjectStore(Path.Combine(sandbox,"Projects"),Path.Combine(sandbox,"recent-projects.json"));Keybinds.StorageFolder=Path.Combine(sandbox,"keybinds");RenderSettings.OutputFolder=Path.Combine(root,"renders");RenderSettings.OpenFolderWhenDone=false;
  var session=StudioStartup.CreateProject(store,store.ProjectsFolder,"Native VFX shots",ReplayViewerLauncher.BundledReplay);var w=await StudioLauncher.CreateAsync(ReplayViewerLauncher.BundledReplay,store,session);
  w.ShowActivated=false;w.ShowInTaskbar=false;w.WindowStartupLocation=WindowStartupLocation.Manual;w.Left=NativePlacement.Left;w.Top=NativePlacement.Top;w.Width=1600;w.Height=930;w.Show();
  async Task Settle(){var start=w.Gpu.RenderCallbacks;w.Gpu.Invalidate();for(var i=0;i<100&&w.Gpu.RenderCallbacks<start+2;i++)await Task.Delay(30);await Task.Delay(150);}
  var results=new List<object>();
  try
  {
   for(var i=0;i<400&&w.Gpu.RenderCallbacks<2;i++)await Task.Delay(50);w.SetViewportMode(ViewportDisplayMode.Lit);w.SelectTab(0);var off=Environment.GetEnvironmentVariable("MVM_NATIVE_VFX_OFF");
   foreach(var s in shots)
   {
    var pose=ReynaKitVerification.LookAt(s.Eye,s.Target,s.Fov);w.SetFreePoseForChecks(pose);Environment.SetEnvironmentVariable("MVM_NATIVE_VFX_OFF",off);w.SeekTo(s.Time);await Settle();var on=await w.Gpu.CaptureGpuPixelsAsync();
    Save(on.Pixels,on.Width,on.Height,Path.Combine(root,s.Name+".png"));var parts=w.Gpu.LastNativeVfxParts;var sources=w.Gpu.LastNativeVfxSources.ToArray();
    if(s.Traced){var traced=await w.Gpu.CapturePathTracedFrameAsync(w.Current!,960,540,spp);Save(traced,960,540,Path.Combine(root,s.Name+"-traced.png"));}
    Environment.SetEnvironmentVariable("MVM_NATIVE_VFX_OFF","1");w.SeekTo(s.Time+1);await Settle();var none=await w.Gpu.CaptureGpuPixelsAsync();Environment.SetEnvironmentVariable("MVM_NATIVE_VFX_OFF",off);
    Save(none.Pixels,none.Width,none.Height,Path.Combine(root,s.Name+"-off.png"));
    var changed=0;for(var k=0;k<Math.Min(on.Pixels.Length,none.Pixels.Length);k+=4)if(Math.Abs(on.Pixels[k]-none.Pixels[k])+Math.Abs(on.Pixels[k+1]-none.Pixels[k+1])+Math.Abs(on.Pixels[k+2]-none.Pixels[k+2])>6)changed++;
    results.Add(new{name=s.Name,time_ms=s.Time,eye=new[]{s.Eye.X,s.Eye.Y,s.Eye.Z},target=new[]{s.Target.X,s.Target.Y,s.Target.Z},fov=s.Fov,traced=s.Traced,Parts=parts,ChangedPixels=changed,Sources=sources});
   }
  }
  finally
  {
   File.WriteAllText(Path.Combine(root,"shots-resolved.json"),JsonSerializer.Serialize(results,new JsonSerializerOptions{WriteIndented=true}));
   File.WriteAllText(Path.Combine(root,"shots-meta.json"),JsonSerializer.Serialize(new{Bundle=NativeVfx.DataDirectory,AuditOff=NativeVfx.AuditOff,Evidence=NativeVfx.Evidence},new JsonSerializerOptions{WriteIndented=true}));
   w.StopPlayback();w.AbortOpen();
  }
 }
}
