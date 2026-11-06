using System.Text.Json;
using System.Windows.Media.Media3D;

namespace ValorantMvm;

// A bounded, source-specific second-player track with a recovered presentation
// mesh. Bone phase, body facing and exact game shader remain inferred.
sealed class RecordedSecondActor
{
 internal const string TrackSha256="7d8056bedb66ac2800cb46fc502fe5ed0e9c5b3ddc496f2060be46f321e3d089";
 internal const string ModelSha256="b8621efd690ae4d4131ec66745667acc6e3547a7291cdd747de543cb95101e0e";
 internal static readonly int[] RunFrameNumbers=[0,5,10,15,20,25,30,35];
 internal static readonly string[] RunModelSha256=[
  "cbc10fed610e1fefe0f7287dd2756fc319b04208bfa7e7ea8fe6256f913bc2f7",
  "ec532fbf388b323b3e1e417fe46a087d07c8e6652dcf217c6dbd6bb6686ae100",
  "2c8b98a169a1c8da2a0b9dc9505cf58172ac5dba35dd0e350f92e39c2f98faca",
  "3dfb4415988214267693562281d8852388af4c33400c0b445320c249e6e5902f",
  "d7f6d3eb955aa70290e39cc05ee1a6547b6871ce508aa427430d8ff997e27f0b",
  "9ff317fca0b813b81b9a46cdf7b3aade268a3150315939577178193f854be874",
  "693331c5a7ac34f50f12ccc433d56af9caef5be9e014e42443f9f65bb27c8a43",
  "8f2abaccb321bcca5842d190690019c884e54453f4db7ffe02111770606404e6"];
 internal const long StartMs=458759,EndMs=470228;
 internal const uint Guid=968;
 readonly Sample[] samples;
 // The nine recovered meshes load on a worker (the first viewer frame, 46.927 s, is long before this actor's window);
 // Model/RunModels block until they are ready, so any frame or export inside 458.759-470.228 s always includes the body.
 readonly Task<(GltfScene Model,GltfScene[] Runs)> meshes;
 internal GltfScene Model=>meshes.GetAwaiter().GetResult().Model;
 internal IReadOnlyList<GltfScene> RunModels=>meshes.GetAwaiter().GetResult().Runs;
 internal bool MeshesReady=>meshes.IsCompleted;
 internal Task MeshesLoaded=>meshes;
 // Texture decodes shared across the nine GLBs of the last mesh load (27 -> 3): (decoded, reused).
 internal static (int Decoded,int Reused) LastTextureShare {get;private set;}
 internal int SampleCount=>samples.Length;
 // Replicated root = capsule centre; measured floor under every sample is 100.15 cm below it (inferred half-height).
 internal const double CapsuleHalfHeightCm=100.15;
 internal static double FeetOffsetCm=>Environment.GetEnvironmentVariable("MVM_ACTOR_ROOT_AS_FEET")=="1"?0:CapsuleHalfHeightCm;
 internal readonly record struct Sample(long TimeMs,Point3D NativeRootCm,double SourceViewYawDeg,double SourceWindowSpeedCmS);
 RecordedSecondActor(GltfScene model,GltfScene[] runModels,Sample[] source){meshes=Task.FromResult((model,runModels));samples=source;}
 RecordedSecondActor(Task<(GltfScene,GltfScene[])> source,Sample[] track){meshes=source;samples=track;}
 static string BundledRoot=>Path.Combine(AppContext.BaseDirectory,"source-actor");
 static (Task<Sample[]> Track,Task<(GltfScene,GltfScene[])> Meshes)? preload;static readonly object preloadLock=new();
 // Launch: start the bundled track and meshes on workers before the scene import (ReplayViewerLauncher). The next
 // LoadBundled() takes them; later calls load their own copy as before. MVM_STARTUP_LEGACY=1 keeps the synchronous load.
 internal static void Preload()
 {
  if(GltfScene.StartupLegacy)return;
  lock(preloadLock){if(preload is not null)return;var root=BundledRoot;var track=Path.Combine(root,"actor-968-source-track.json");var model=Path.Combine(root,"smonk-idle-frame0-static.glb");
   preload=(Task.Run(()=>LoadTrack(track)),Task.Run(()=>LoadMeshes(model,root)));}
 }
 internal static RecordedSecondActor LoadBundled()
 {
  var root=BundledRoot;
  if(GltfScene.StartupLegacy)return Load(Path.Combine(root,"actor-968-source-track.json"),Path.Combine(root,"smonk-idle-frame0-static.glb"),root);
  (Task<Sample[]> Track,Task<(GltfScene,GltfScene[])> Meshes)? taken;lock(preloadLock){taken=preload;preload=null;}
  if(taken is { } p)return new RecordedSecondActor(p.Meshes,p.Track.GetAwaiter().GetResult());
  var meshes=Task.Run(()=>LoadMeshes(Path.Combine(root,"smonk-idle-frame0-static.glb"),root));
  return new RecordedSecondActor(meshes,LoadTrack(Path.Combine(root,"actor-968-source-track.json")));
 }
 internal static RecordedSecondActor Load(string trackPath,string modelPath,string? assetDirectory=null)
 {
  if(!GltfScene.StartupLegacy){var track=LoadTrack(trackPath);var (idle,runs)=LoadMeshes(modelPath,assetDirectory);return new RecordedSecondActor(idle,runs,track);}
  if(ProjectSession.Hash(trackPath)!=TrackSha256||ProjectSession.Hash(modelPath)!=ModelSha256)
   throw new InvalidDataException("Second-player source track or recovered mesh changed.");
  var samples=ParseTrack(trackPath);
  var model=GltfScene.Load(modelPath,100,"Smonk S0 recovered third-person mesh / Core idle frame zero");
  if(model.SourceSha256!=ModelSha256||model.Model.Children.Count!=5||model.TriangleCount!=20907)
   throw new InvalidDataException("Recovered third-person mesh structure changed.");
  var runRoot=assetDirectory??Path.GetDirectoryName(modelPath)??throw new InvalidDataException("Actor asset directory missing.");
  var runModels=new GltfScene[RunFrameNumbers.Length];
  for(var i=0;i<runModels.Length;i++)
  {
   var file=Path.Combine(runRoot,$"smonk-run-{RunFrameNumbers[i]:00}.glb");
   if(ProjectSession.Hash(file)!=RunModelSha256[i])throw new InvalidDataException("Recovered running pose changed: "+file);
   var run=GltfScene.Load(file,100,$"Smonk S0 / Core RunN LB frame {RunFrameNumbers[i]} (inferred)");
   if(run.SourceSha256!=RunModelSha256[i]||run.Model.Children.Count!=5||run.TriangleCount!=20907)
    throw new InvalidDataException("Recovered running pose structure changed.");
   runModels[i]=run;
  }
  return new RecordedSecondActor(model,runModels,samples);
 }
 static Sample[] LoadTrack(string trackPath)
 {
  if(ProjectSession.Hash(trackPath)!=TrackSha256)throw new InvalidDataException("Second-player source track or recovered mesh changed.");
  return ParseTrack(trackPath);
 }
 // Each GLB is hashed once (from the bytes it is parsed from) and refused before parsing on a mismatch.
 static (GltfScene,GltfScene[]) LoadMeshes(string modelPath,string? assetDirectory)
 {
  // Test hook: MVM_STARTUP_ACTOR_DELAY_MS holds the mesh load back (<= 60 s) so the renderer's deferred upload path runs.
  if(int.TryParse(Environment.GetEnvironmentVariable("MVM_STARTUP_ACTOR_DELAY_MS"),out var delay)&&delay>0)Thread.Sleep(Math.Min(delay,60_000));
  var share=new GltfScene.TextureShare();
  var model=GltfScene.Load(modelPath,100,"Smonk S0 recovered third-person mesh / Core idle frame zero",share,(ModelSha256,"Second-player source track or recovered mesh changed."));
  if(model.SourceSha256!=ModelSha256||model.Model.Children.Count!=5||model.TriangleCount!=20907)
   throw new InvalidDataException("Recovered third-person mesh structure changed.");
  var runRoot=assetDirectory??Path.GetDirectoryName(modelPath)??throw new InvalidDataException("Actor asset directory missing.");
  var runModels=new GltfScene[RunFrameNumbers.Length];
  for(var i=0;i<runModels.Length;i++)
  {
   var file=Path.Combine(runRoot,$"smonk-run-{RunFrameNumbers[i]:00}.glb");
   var run=GltfScene.Load(file,100,$"Smonk S0 / Core RunN LB frame {RunFrameNumbers[i]} (inferred)",share,(RunModelSha256[i],"Recovered running pose changed: "+file));
   if(run.SourceSha256!=RunModelSha256[i]||run.Model.Children.Count!=5||run.TriangleCount!=20907)
    throw new InvalidDataException("Recovered running pose structure changed.");
   runModels[i]=run;
  }
  LastTextureShare=(share.DecodedCount,share.Reused);InitProfile.Mark("actor 968 meshes loaded");
  return (model,runModels);
 }
 static Sample[] ParseTrack(string trackPath)
 {
  using var json=JsonDocument.Parse(File.ReadAllText(trackPath));var root=json.RootElement;
  if(root.GetProperty("schema").GetString()!="mvm-recorded-second-actor-track-1"||
     root.GetProperty("source_replay_sha256").GetString()!=ReplayClip.ExpectedReplaySha256||
     root.GetProperty("actor_guid").GetUInt32()!=Guid||
     root.GetProperty("class_path").GetString()!="/Game/Characters/Smonk/Smonk_PC"||
     root.GetProperty("renderable").GetBoolean()||
     root.GetProperty("source_window_ms")[0].GetInt64()!=StartMs||
     root.GetProperty("source_window_ms")[1].GetInt64()!=EndMs)
   throw new InvalidDataException("Second-player identity or supported window changed.");
  var source=root.GetProperty("samples").EnumerateArray().ToArray();
  if(source.Length!=1469)throw new InvalidDataException("Second-player sample count changed.");
  var samples=new Sample[source.Length];long prior=StartMs-1;
  for(var i=0;i<source.Length;i++)
  {
   var entry=source[i];var time=entry.GetProperty("time_ms").GetInt64();
   var position=entry.GetProperty("position_cm");
   var x=position[0].GetDouble();var y=position[1].GetDouble();var z=position[2].GetDouble();
   var yaw=entry.GetProperty("yaw").GetDouble();
   if(time<=prior||time-prior>20||!double.IsFinite(x)||!double.IsFinite(y)||!double.IsFinite(z)||!double.IsFinite(yaw))
    throw new InvalidDataException("Second-player movement interval is invalid.");
   var speed=0.0;
   if(i>0)
   {
    var earlier=source[Math.Max(0,i-5)];var priorPosition=earlier.GetProperty("position_cm");
    var seconds=(time-earlier.GetProperty("time_ms").GetInt64())/1000.0;
    var dx=x-priorPosition[0].GetDouble();var dy=y-priorPosition[1].GetDouble();var dz=z-priorPosition[2].GetDouble();
    speed=Math.Sqrt(dx*dx+dy*dy+dz*dz)/seconds;
   }
   samples[i]=new(time,new Point3D(x,-y,z),yaw,speed);prior=time;
  }
  if(samples[0].TimeMs!=StartMs||prior!=EndMs)throw new InvalidDataException("Second-player endpoints changed.");
  return samples;
 }
 // Clip choice and phase are presentation estimates, not recorded animation.
 // Recorded movement selects a running sample only in the measured moving interval.
 internal int RunPoseIndex(Sample sample)
 {
  if(sample.TimeMs>=460000||sample.SourceWindowSpeedCmS<100)return -1;
  var sourceFrame=(int)Math.Floor(((sample.TimeMs-StartMs)*61.666664/1000)%37);
  return Math.Min(RunFrameNumbers.Length-1,(sourceFrame+2)/5);
 }
 internal Sample? Seek(long time)
 {
  if(time<StartMs||time>EndMs)return null;
  var low=0;var high=samples.Length;
  while(low<high){var mid=(low+high)/2;if(samples[mid].TimeMs<=time)low=mid+1;else high=mid;}
  return samples[low-1];
 }
}
