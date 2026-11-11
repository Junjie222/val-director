using System.Text.Json;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Media.Media3D;
namespace ValorantMvm;

// --capture-ability-classes <replay.vrf> <new-dir> [name,name,...]: one same-camera pair of Fast frames per recorded world ability
// class of a replay, native effects on and off, for looking at what a class draws. The optional list keeps the classes whose name
// contains one of its entries. Each class uses its longest-lived instance at a moment early in its life (a projectile: halfway along
// its placed flight) and the candidate camera, of eight around it, where switching native effects off changes the most pixels.
// MVM_SHOT_DISTANCE=<cm> moves the cameras of placed objects further out (default 320). Writes <class>.png, <class>-off.png and shots.json. It shows frames; it asserts nothing about them.
static class AbilityCloseups
{
 static int Changed(byte[] a,byte[] b){var n=0;for(var i=0;i<Math.Min(a.Length,b.Length);i+=4)if(Math.Abs(a[i]-b[i])+Math.Abs(a[i+1]-b[i+1])+Math.Abs(a[i+2]-b[i+2])>6)n++;return n;}
 static Point3D Native(Point3D ue)=>new(ue.X,-ue.Y,ue.Z);
 internal static async Task RunAsync(string replay,string root,string? filter)
 {
  root=Path.GetFullPath(root);if(Directory.Exists(root)||File.Exists(root))throw new IOException("Capture output must be new.");Directory.CreateDirectory(root);
  if(!NativePlacement.Available)throw new InvalidOperationException("Set MVM_OFFSCREEN=1.");Environment.SetEnvironmentVariable("MVM_GL_46","1");
  var pack=ReplayPacks.ForSha(ProjectSession.Hash(replay))??throw new InvalidDataException("Unknown replay.");ReplayPacks.Activate(pack);
  var map=ReplayPacks.MapFor(pack)??throw new InvalidDataException("Replay has no map pack.");var clip=ReplayClip.MatchOnly(map,replay);var scene=await ReplayViewerLauncher.LoadMapSceneAsync(map);WorldRays.Bind(scene);
  var data=AbilityData.LoadBundled();var match=MatchData.LoadBundled();var names=filter?.Split(',',StringSplitOptions.RemoveEmptyEntries|StringSplitOptions.TrimEntries);
  var gpu=new GpuReplayViewport(scene);var viewer=new Window{Content=gpu,ShowActivated=false,ShowInTaskbar=false,WindowStartupLocation=WindowStartupLocation.Manual,Left=NativePlacement.Left,Top=NativePlacement.Top,Width=960,Height=540};
  gpu.SetReplayFrame(clip.SeekWorld(Math.Min(60000,match.DurationMs)));viewer.Show();for(var tries=0;tries<200&&gpu.RenderCallbacks<2;tries++)await Task.Delay(50);
  void Save(string name,byte[] pixels,int w,int h){var bitmap=BitmapSource.Create(w,h,96,96,PixelFormats.Bgra32,null,pixels,w*4);var encoder=new PngBitmapEncoder();encoder.Frames.Add(BitmapFrame.Create(bitmap));NativeStage.WriteAtomicFile(Path.Combine(root,name+".png"),encoder.Save);}
  var plain=new CompositionSettings{AdaptiveSampling=false};var shots=new List<object>();RenderSettings.Quality=0;
  async Task<byte[]> Frame(CameraPose pose,long t,bool native,int w,int h)
  {
   Environment.SetEnvironmentVariable("MVM_NATIVE_VFX_OFF",native?null:"1");
   try{return await gpu.CaptureExportFrameAsync(clip.SeekWorld(t) with{Camera=pose,FirstPersonWeapon=false},w,h,CancellationToken.None,false,null,plain).WaitAsync(TimeSpan.FromMinutes(5));}
   finally{Environment.SetEnvironmentVariable("MVM_NATIVE_VFX_OFF",null);}
  }
  try
  {
   foreach(var g in data.PresentationWorldObjects.Where(o=>o.Kind is "world_object" or "projectile" or "ability_pawn"&&!o.PresentationAnchorOnly).GroupBy(o=>o.ClassPath).OrderBy(g=>g.Key,StringComparer.Ordinal))
   {
    var name=g.Key.Split('/')[^1];if(names is not null&&!names.Any(n=>name.Contains(n,StringComparison.OrdinalIgnoreCase)))continue;
    var o=g.OrderByDescending(x=>Math.Min(x.EndMsExclusive,match.DurationMs)-x.StartMs).ThenBy(x=>x.StartMs).First();var life=Math.Max(1,Math.Min(o.EndMsExclusive,match.DurationMs)-o.StartMs);
    long t;Point3D target;var distance=double.TryParse(Environment.GetEnvironmentVariable("MVM_SHOT_DISTANCE"),System.Globalization.NumberStyles.Float,System.Globalization.CultureInfo.InvariantCulture,out var wanted)?wanted:320d;
    if(o.Kind=="projectile"&&NativeVfxScene.ImpactFor(data,o) is { } impact){t=o.StartMs+(impact.StartMs-o.StartMs)/2;target=Native(NativeVfxScene.Flight(o,impact,(t-o.StartMs)/1000d).Position);distance=170;}
    else{t=o.StartMs+(long)Math.Clamp(life*.4,Math.Min(300,life-1),2500);target=new Point3D(o.LocationCm.X,o.LocationCm.Y,o.LocationCm.Z+40);}
    if(t<0||t>match.DurationMs)continue;
    var best=(Pose:(CameraPose?)null,Changed:-1);var far=Environment.GetEnvironmentVariable("MVM_SHOT_DISTANCE") is {Length:>0}&&o.Kind!="projectile";
    for(var k=0;k<8;k++)
    {
     var a=k*Math.PI/4;var d=new Vector3D(Math.Cos(a),Math.Sin(a),0);var reach=WorldRays.Current!.Hit(target,d,distance+40)?.Distance??distance+40;if(reach<110)continue;
     var pose=ReynaKitVerification.LookAt(target+d*Math.Min(distance,reach-30)+new Vector3D(0,0,distance*.35),target,60);
     // With a set distance the most open side is taken (a view from outside a large effect); otherwise the side that shows the most.
     var changed=far?(int)reach:Changed(await Frame(pose,t,true,640,360),await Frame(pose,t,false,640,360));if(changed>best.Changed)best=(pose,changed);
    }
    if(best.Pose is null){shots.Add(new{Class=name,Agent=AgentDisplayNames.Name(g.Key.Split("/Characters/")[^1].Split('/')[0]),o.Kind,Instances=g.Count(),o.ActorGuid,TimeMs=t,Note="no open camera position around it"});continue;}
    var on=await Frame(best.Pose,t,true,960,540);var off=await Frame(best.Pose,t,false,960,540);var differs=Changed(on,off);Save(name,on,960,540);Save(name+"-off",off,960,540);
    // What the effect pass draws within 12 m of the target at this moment, by source and material (largest groups first).
    var drawn=NativeVfxScene.RasterWorld(clip.SeekWorld(t) with{Camera=best.Pose,FirstPersonWeapon=false}).Where(p=>p.Vertices.Length>=3&&(new Point3D(p.Vertices[0],p.Vertices[1],p.Vertices[2])-target).Length<1200).GroupBy(p=>(p.Source,p.Surface.Material,p.Kind)).OrderByDescending(x=>x.Count()).Take(14)
     .Select(x=>new{x.Key.Source,Material=x.Key.Material.Split('/')[^1],x.Key.Kind,Parts=x.Count(),Emission=new[]{x.First().Emission.X,x.First().Emission.Y,x.First().Emission.Z},x.First().Alpha,x.First().Additive}).ToArray();
    shots.Add(new{Class=name,Agent=AgentDisplayNames.Name(g.Key.Split("/Characters/")[^1].Split('/')[0]),o.Kind,Instances=g.Count(),o.ActorGuid,TimeMs=t,ChangedPixels=differs,Camera=best.Pose,Drawn=drawn});
   }
  }
  finally{File.WriteAllText(Path.Combine(root,"shots.json"),JsonSerializer.Serialize(new{Build=pack.Build,Map=map.Codename,Bundle=File.Exists(Path.Combine(NativeVfx.DataDirectory,"BUNDLE-SOURCE.txt"))?File.ReadAllText(Path.Combine(NativeVfx.DataDirectory,"BUNDLE-SOURCE.txt")).Trim():null,Shots=shots},new JsonSerializerOptions{WriteIndented=true}));gpu.Stop();viewer.Close();}
 }
}
