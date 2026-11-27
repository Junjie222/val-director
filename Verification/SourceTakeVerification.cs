using System.IO;
using System.Text.Json;
using System.Windows;
using System.Windows.Media.Media3D;

namespace ValorantMvm;

static class SourceTakeVerification
{
 internal static async Task Run(string projectPath,string output,bool dataOnly)
 {
  if(!NativePlacement.Offscreen)throw new InvalidOperationException("Use MVM_OFFSCREEN=1 for the Source take check.");
  var folder=Path.GetDirectoryName(Path.GetFullPath(output))!;
  var store=new CineProjectStore(folder,Path.Combine(folder,"check-recents.json"));
  var (saved,path)=await StudioLauncher.ResolveSavedProjectAsync(projectPath,null,CancellationToken.None);
  var pack=await Task.Run(()=>SourceTakeSession.Open(saved,projectPath));
  var map=pack.SourceMap??throw new InvalidDataException("The captured map was not resolved.");
  var match=pack.SourceMatch??throw new InvalidDataException("The captured camera track is missing.");
  if(pack.ReplayPath!=path)throw new InvalidDataException("The original take was not resolved.");
  var session=store.Open(projectPath,pack.DurationMs);
  if(dataOnly)
  {
   var binding=session.Project.Demo.SourceTake!;
   var restored=CineProjectStore.Parse(CineProjectStore.Serialize(session.Project),pack.DurationMs);
   if(restored.Demo.SourceTake!=binding||CineProjectStore.HashFile(map.ScenePath)!=binding.SceneSha256)
    throw new InvalidDataException("The project or installed scene failed its source identity check.");
   var actor=session.Project.SceneObjects!.Single(o=>o.Id==session.Project.SelectedActorId);
   var track=actor.Actor!.Track!.Decode();
   var fallback=ReplayClip.MatchOnly(map,"source-take check");
   var samples=new List<object>();
   foreach(var t in new[]{track.StartMs,(track.StartMs+track.EndMs)/2,track.EndMs,track.StartMs})
   {
    var actual=fallback.SeekWorld(match,t).Camera;var expected=track.Sample(t);
    if(Math.Abs(expected.X-actual.X)>8||Math.Abs(expected.Y-actual.Y)>8||Math.Abs(expected.EyeZ-actual.Z)>12)
     throw new InvalidDataException("The original recording and exported actor disagree at "+t+" ms.");
    var mapProps=pack.MapProps?.At(t).Select(o=>new{o.Object.Name,Mesh=o.Object.Asset,
       Triangles=pack.MapProps.Load(o.Object.Asset!).Sum(p=>p.Indices.Length/3),X=o.Position.X,Y=o.Position.Y,Z=o.Position.Z,
       Forward=o.Direction(new Vector3D(1,0,0))}).ToArray();
    samples.Add(new{TimeMs=t,Camera=actual,MapProps=mapProps});
   }
   var skies=map.Has("sky_dome")?SourceSkyDome.LoadAll(map).Select(d=>new{d.Width,d.Height,d.Triangles,d.TextureSha256,d.PanoramaTurns,
      FarCm=SourceSkyDome.FarDistance(d.Bounds,new Point3D())}).ToArray():[];
   var sun=map.Has("sun")?SourceLighting.Load(map):null;var fog=map.Has("fog")?SourceFog.Load(map):null;
   File.WriteAllText(output,JsonSerializer.Serialize(new{Map=pack.MapCodename,Scene=binding.SceneSha256,Take=pack.ReplaySha256,Skies=skies,
    Sun=sun?.SunHex,Fog=fog!=null,Samples=samples,Rows=match.TrackSamples,Bodies=session.Project.SceneObjects!.Count(o=>o.Kind=="actor"&&!o.Hidden)}));return;
  }
  var window=await StudioLauncher.CreateSourceAsync(pack,store,session);
  try
  {
   window.ShowActivated=false;window.ShowInTaskbar=false;window.WindowStartupLocation=WindowStartupLocation.Manual;
   window.Left=NativePlacement.Left;window.Top=NativePlacement.Top;window.Width=1100;window.Height=700;
   window.Show();window.SelectTab(1);
   var actor=session.Project.SceneObjects!.First(o=>o.Id==session.Project.SelectedActorId);
   var track=actor.Actor!.Track!.Decode();
   var samples=new List<object>();
   var times=new List<long>{track.StartMs,(track.StartMs+track.EndMs)/2,track.EndMs,track.StartMs};
   var tracer=actor.Actor.ShotTracers?.FirstOrDefault(x=>x.TimeMs>=track.StartMs&&x.TimeMs+15<track.EndMs);
   if(tracer is not null)times.Add(tracer.TimeMs+15);
   foreach(var t in times)
   {
    window.SeekTo(t);
    var begin=window.Gpu.RenderCallbacks;
    window.Gpu.Invalidate();
    for(var i=0;i<300&&window.Gpu.RenderCallbacks==begin&&window.GpuFailure is null;i++)await Task.Delay(40);
    if(window.GpuFailure is { } error)throw error;
    var frame=window.Current??throw new InvalidDataException("No Studio frame was available.");
    if(window.Gpu.RenderCallbacks==begin||frame.ActorView is not { } view||view.Id!=actor.Id)
     throw new InvalidDataException("The Studio did not render the recorded runner's POV.");
    var expected=track.Sample(t);var camera=frame.Camera;
    if(Math.Abs(camera.X-expected.X)>5||Math.Abs(camera.Y-expected.Y)>5||Math.Abs(camera.Z-expected.EyeZ)>12)
     throw new InvalidDataException("Studio camera differs from its captured track at "+t+" ms.");
    if(tracer is not null&&t==tracer.TimeMs+15&&window.Gpu.LastShotTracersDrawn==0)
     throw new InvalidDataException("The runner fired a recorded shot but no tracer was drawn.");
    var props=pack.MapProps?.At(t).Select(o=>new{o.Object.Name,X=o.Position.X,Y=o.Position.Y,Z=o.Position.Z,
        Forward=o.Direction(new Vector3D(1,0,0))}).ToArray();
    if(props!=null&&window.Gpu.LastRecordedMapProps!=props.Length)throw new InvalidDataException("Recorded world objects were lost during playback.");
    samples.Add(new{TimeMs=t,frame.Camera,view.Weapon,view.RecentShots.Length,window.Gpu.LastShotTracersDrawn,
      window.Gpu.LastRecordedMapProps,MapProps=props});
   }
   if(!window.HiddenPlayersForChecks.SequenceEqual([0])||window.MatchForChecks.Players.Count!=1||window.Gpu.ViewmodelContent is null)
    throw new InvalidDataException("The actor list contains data from outside the recording.");
   var sky=map.Has("sky_dome");var sun=map.Has("sun");var fog=map.Has("fog");
   var gpu=window.Gpu;
   if(sky&&(!gpu.SkyDomeLoaded||!gpu.LastSkyDomeDrawn||gpu.SkyDomeTriangles<1)||sun&&!gpu.SourceSunEnabled||sun&&fog&&!gpu.SourceFogEnabled)
    throw new InvalidDataException($"A prepared map layer was not drawn. Sky {gpu.LastSkyDomeDrawn}, sun {gpu.SourceSunEnabled}, fog {gpu.SourceFogEnabled}.");
   var atmosphere=new{Sky=sky,Sun=sun,Fog=fog,gpu.LastSkyDomeDrawn,gpu.SkyDomeTriangles,
    SkyWidth=gpu.SkyDomeTextureSize.Width,SkyHeight=gpu.SkyDomeTextureSize.Height,gpu.SourceSunEnabled,gpu.SourceFogEnabled};
   File.WriteAllText(output,JsonSerializer.Serialize(new{Map=pack.MapCodename,map.SceneSha256,TakeSha256=pack.ReplaySha256,
    Path=path,Samples=samples,Frames=gpu.RenderCallbacks,Atmosphere=atmosphere,Bodies=session.Project.SceneObjects!.Count(o=>o.Kind=="actor"&&!o.Hidden)}));
  }
  finally{window.AbortOpen();}
 }
}
