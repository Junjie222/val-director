namespace ValorantMvm;
static partial class SceneObjectsVerification
{
 // Real world draws through the shared shader, with baked lightmaps disabled. These catch a global light-count branch
 // changing unlit pixels, and a local-light early return skipping the atmosphere's exposed/sheltered wet-film treatment.
 static async Task UnbakedLightingChecks(StudioWindow w,string root)
 {
  const int width=640,height=360;var results=new List<(string Name,bool Passed,int Changed)>();
  int Pixels(byte[] a,byte[] b,int firstRow=0,int threshold=0){var count=0;for(var i=firstRow*width*4;i<a.Length;i+=4)if(Math.Abs(a[i]-b[i])+Math.Abs(a[i+1]-b[i+1])+Math.Abs(a[i+2]-b[i+2])>threshold)count++;return count;}
  async Task Pose(long time,double pitch){w.SelectTab(1);w.SeekTo(time);await Task.Delay(100);var pose=w.Current!.Camera with{Pitch=pitch};w.SelectTab(0);w.SetFreePoseForChecks(pose);w.SeekTo(time);await Task.Delay(100);}
  async Task<byte[]> Raster(CompositionSettings v)=>await w.Gpu.CaptureExportFrameAsync(w.Current!,width,height,CancellationToken.None,false,null,v);
  void Record(string name,bool passed,int changed)=>results.Add((name,passed,changed));
  var priorLm=Environment.GetEnvironmentVariable("MVM_SOURCE_LIGHTMAPS_OFF");var priorMra=Environment.GetEnvironmentVariable("MVM_SOURCE_MRA_OFF");
  try
  {
   Environment.SetEnvironmentVariable("MVM_SOURCE_LIGHTMAPS_OFF","1");await Pose(710000,-75);
   var far=new SceneObject{Name="Active outside range",X=100000,Y=100000,Z=100000,RangeCm=1,RadiusCm=0,Intensity=50};
   var dry=new CompositionSettings{Weather=1,RainIntensity=0,Wetness=0,Puddles=0};
   foreach(var fallback in new[]{false,true})
   {
    Environment.SetEnvironmentVariable("MVM_SOURCE_MRA_OFF",fallback?"1":null);var mode=fallback?"fallback":"mra";
    foreach(var fog in new[]{false,true})
    {
     var settings=fog?dry with{ExposureEv=-2,CustomFog=true,FogDensity=3,FogStartCm=0}:dry;
     var off=await Raster(settings);var on=await Raster(settings with{Objects=[far]});var changed=Pixels(off,on);
     Record($"Active out-of-range light preserves every unbaked {mode} pixel ({(fog?"exposure and fog":"default")})",off.SequenceEqual(on),changed);
     if(!fallback&&!fog){Save(off,width,height,Path.Combine(root,"unbaked-dry-off.png"));Save(on,width,height,Path.Combine(root,"unbaked-dry-far.png"));}
    }
    var wet=dry with{Wetness=1};var wetOff=await Raster(wet);var wetFar=await Raster(wet with{Objects=[far]});
    Record($"Active out-of-range light preserves wet unbaked {mode} pixels",wetOff.SequenceEqual(wetFar),Pixels(wetOff,wetFar));
    var c=w.Current!.Camera;var near=far with{Name="Active near street",X=c.X,Y=c.Y,Z=c.Z+100,RangeCm=2000,Intensity=4};
    var nearDry=await Raster(dry with{Objects=[near]});var nearWet=await Raster(wet with{Objects=[near]});var wetChanged=Pixels(nearDry,nearWet,108,9);
    Record($"Exposed unbaked {mode} retains wet film with an in-range active light",wetChanged>width*(height-108)*.15,wetChanged);
    var contribution=Pixels(await Raster(dry),nearDry);Record($"In-range light still illuminates unbaked {mode} surfaces",contribution>200,contribution);
    if(!fallback){Save(wetFar,width,height,Path.Combine(root,"unbaked-wet-far.png"));Save(nearDry,width,height,Path.Combine(root,"unbaked-near-dry.png"));Save(nearWet,width,height,Path.Combine(root,"unbaked-near-wet.png"));}
   }
   Environment.SetEnvironmentVariable("MVM_SOURCE_MRA_OFF",priorMra);await Pose(270000,-10);var shelter=w.Current!.Camera;var local=far with{X=shelter.X,Y=shelter.Y,Z=shelter.Z+50,RangeCm=1500,Intensity=4};
   var coveredDry=await Raster(dry with{Objects=[local]});var coveredWet=await Raster(dry with{Wetness=1,Objects=[local]});var covered=Pixels(coveredDry,coveredWet,198);
   Record("Sheltered unbaked floor remains byte-identical when wetness changes with an active light",covered==0,covered);
   Save(coveredDry,width,height,Path.Combine(root,"unbaked-shelter-dry.png"));Save(coveredWet,width,height,Path.Combine(root,"unbaked-shelter-wet.png"));
  }
  finally{Environment.SetEnvironmentVariable("MVM_SOURCE_LIGHTMAPS_OFF",priorLm);Environment.SetEnvironmentVariable("MVM_SOURCE_MRA_OFF",priorMra);}
  stats["UnbakedLighting"]=results.Select(r=>new{r.Name,r.Passed,ChangedPixels=r.Changed}).ToArray();
  foreach(var r in results)Check(r.Passed,r.Name+"; changed="+r.Changed);
 }
}
