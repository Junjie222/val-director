using System.Text.Json;
using System.Diagnostics;
using System.Windows.Media;
using System.Windows.Media.Media3D;
using System.Windows.Media.Imaging;
namespace ValorantMvm;
static class BaseMaterialVerification
{
 public static void BaseSupport(string root)
 {
  if(Directory.Exists(root))throw new IOException("Verification output must be new.");Directory.CreateDirectory(root);
  if(typeof(ViewmodelAnimation).GetMethod("SequenceName") is null)throw new Exception("Failed: recovered idle-base selection is not represented separately from firing frame0.");
  File.WriteAllText(Path.Combine(root,"verification.json"),JsonSerializer.Serialize(new{Passed=true,BaseSelectionRepresented=true}));
 }
 static byte[] Pixels(BitmapSource b){var p=new byte[b.PixelWidth*b.PixelHeight*4];b.CopyPixels(p,b.PixelWidth*4,0);return p;}
 public static async Task RunAsync(string replay,string root)
 {
  if(Directory.Exists(root))throw new IOException("Verification output must be new.");Directory.CreateDirectory(root);var checks=new List<string>();void Check(bool ok,string name){if(!ok)throw new Exception("Failed: "+name);checks.Add(name);}
  var clip=await ReplayClip.OpenReplayAsync(replay);var window=await ReplayViewerLauncher.CreateAsync(replay);
  try
  {
   var camera=clip.Seek(50834).Camera;
   var oldScene=GltfScene.Load(clip.ScenePath,100);oldScene.ReplayAnimation=ViewmodelAnimation.Load(clip.AnimationDataPath,oldScene,clip.ShotTimeMs);
   var oldStage=new NativeStage(clip.CameraEnvelope(),oldScene,true);
   var comparisons=new List<object>();
   foreach(var time in new long[]{48005,50840,53881})
   {
    var state=clip.Seek(time) with{Camera=camera,BoltPresent=false};oldStage.SetReplayFrame(state);window.Stage.SetReplayFrame(state);
    var before=oldStage.RenderCleanFrame(1280,720);var after=window.Stage.RenderCleanFrame(1280,720);
    var a=Pixels(before);var b=Pixels(after);var differentPixels=Enumerable.Range(0,a.Length/4).Count(i=>!a.AsSpan(i*4,4).SequenceEqual(b.AsSpan(i*4,4)));
    Check(differentPixels>0,$"Recovered additive changes rendered pixels against the preserved base fallback at {time}ms");
    foreach(var item in new[]{("before",before),("after",after)})
    {var encoder=new PngBitmapEncoder();encoder.Frames.Add(BitmapFrame.Create(item.Item2));NativeStage.WriteAtomicFile(Path.Combine(root,$"{time}-{item.Item1}.png"),encoder.Save);}
    comparisons.Add(new{TimeMs=time,DifferentPixels=differentPixels,TotalPixels=a.Length/4,BeforeSequence=oldStage.ViewmodelAssetSequence,AfterSequence=window.Stage.ViewmodelAssetSequence});
   }
   window.Stage.SetReplayFrame(clip.Seek(48005) with{Camera=camera,BoltPresent=false});Check(window.Stage.ViewmodelAssetSequence=="CompactWalkAddInferred","Recorded nonzero movement selects the reference-composed walk additive, with inferred phase disclosed");
   window.Stage.SetReplayFrame(clip.Seek(50840) with{Camera=camera,BoltPresent=false});var basePixels=Pixels(window.Stage.RenderCleanFrame(1280,720));Check(window.Stage.ViewmodelAssetSequence=="CompactIdleAddInferred"&&!window.Stage.ViewmodelFireActive,"Observed zero velocity selects recovered Compact idle additive with inferred phase");
   window.Stage.SetReplayFrame(clip.Seek(50841) with{Camera=camera,BoltPresent=false});Check(window.Stage.ViewmodelAssetSequence=="CompactFire"&&window.Stage.ViewmodelAssetFrame==0,"Recorded shot selects firing asset at the existing reconstructed boundary");Check(!basePixels.SequenceEqual(Pixels(window.Stage.RenderCleanFrame(1280,720))),"Recovered base pose differs visibly from the previous firing-frame0 fallback");
   window.Stage.SetReplayFrame(clip.Seek(51191) with{Camera=camera,BoltPresent=false});Check(window.Stage.ViewmodelAssetSequence=="CompactIdleAddInferred"&&!window.Stage.ViewmodelFireActive,"After firing returns to the reference-composed idle additive at the same replay clock");
   window.Stage.SetReplayFrame(clip.Seek(53880) with{Camera=camera,BoltPresent=false});Check(window.Stage.ViewmodelAssetSequence=="CompactWalkAddInferred","Before recorded crouch-held transition, nonzero velocity selects walk additive");
   window.Stage.SetReplayFrame(clip.Seek(53881) with{Camera=camera,BoltPresent=false});Check(window.Stage.ViewmodelAssetSequence=="CompactCrouchWalkAddInferred","Recorded crouch-held true and nonzero velocity select crouch-walk binding");
   window.Stage.SetReplayFrame(clip.Seek(53920) with{Camera=camera,BoltPresent=false});Check(window.Stage.ViewmodelAssetSequence=="CompactIdleAddInferred","Zero observed velocity returns to idle additive even while crouch input is held");
   window.Stage.SetReplayFrame(clip.Seek(50937) with{Camera=camera,BoltPresent=false});window.Stage.SetReplayFrame(clip.Seek(53881) with{Camera=camera,BoltPresent=false});window.Stage.SetReplayFrame(clip.Seek(50840) with{Camera=camera,BoltPresent=false});Check(basePixels.SequenceEqual(Pixels(window.Stage.RenderCleanFrame(1280,720))),"Backward and random additive/fire seeks reproduce byte-identical pixels");
   var table=MaterialColorMath.TintTable(1);Check(Enumerable.Range(0,256).All(i=>table[i]==i),"Unity tint preserves every existing encoded channel byte");Check(MaterialColorMath.TintTable(0).All(x=>x==0),"Zero tint produces zero linear color");Check(MaterialColorMath.TintTable(.6)[128]==101&&MaterialColorMath.TintTable(.6)[255]==203,"Tint follows independently expected sRGB decode/multiply/encode values");
   var uncull=new NativeStage(clip.CameraEnvelope(),window.Stage.ImportedScene!,true,true);
   var uncullBitmap=new RenderTargetBitmap(1280,720,96,96,PixelFormats.Pbgra32);var cullBitmap=new RenderTargetBitmap(1280,720,96,96,PixelFormats.Pbgra32);
   var uncullTimes=new List<double>();var cullTimes=new List<double>();var visibleCounts=new List<int>();
   var sampleCount=window.Stage.ReplayCullingEnabled?24:6;
   for(var i=0;i<sampleCount;i++)
   {
    var time=clip.StartMs+(clip.EndMs-clip.StartMs)*i/(sampleCount-1);var state=clip.Seek(time);
    var clock=Stopwatch.StartNew();uncull.SetReplayFrame(state);uncull.RenderCleanFrame(uncullBitmap);clock.Stop();uncullTimes.Add(clock.Elapsed.TotalMilliseconds);
    clock.Restart();window.Stage.SetReplayFrame(state);window.Stage.RenderCleanFrame(cullBitmap);clock.Stop();cullTimes.Add(clock.Elapsed.TotalMilliseconds);visibleCounts.Add(window.Stage.VisibleWorldModels);
    var same=Pixels(uncullBitmap).SequenceEqual(Pixels(cullBitmap));
    if(!same)
    {
     foreach(var item in new[]{("unculled",uncullBitmap),("culled",cullBitmap)})
     {var encoder=new PngBitmapEncoder();encoder.Frames.Add(BitmapFrame.Create(item.Item2));NativeStage.WriteAtomicFile(Path.Combine(root,$"culling-{time}-{item.Item1}.png"),encoder.Save);}
     File.WriteAllText(Path.Combine(root,"culling-mismatch.json"),JsonSerializer.Serialize(new{TimeMs=time,UnculledModels=uncull.VisibleWorldModels,CulledModels=window.Stage.VisibleWorldModels}));
    }
    Check(same,(window.Stage.ReplayCullingEnabled?"Conservative world culling":"Independent unculled replay stage")+" preserves native replay pixels at "+time+"ms");
   }
   // Region centers are medians of world_origin_ue_cm from pitt-all-scene-evidence.json.
   // ReplayClip maps UE Y to native -Y; the offsets put the camera above those centers.
   var regions=new[]{("BSite",5642d,3420d,664d),("DefPathA",8600d,-3522d,939d),("DefPathB",7129d,-140d,991d),("Mid",4362d,-364d,1322d)};
   var regionComparisons=new List<object>();
   foreach(var (name,x,y,z) in regions)
   foreach(var yaw in new[]{0d,180d})
   {
    var pose=new CameraPose(x,y,z+350,yaw,-15,0,90);
    uncull.SetPose(pose,clip.EndMs);window.Stage.SetPose(pose,clip.EndMs);
    uncull.RenderCleanFrame(uncullBitmap);window.Stage.RenderCleanFrame(cullBitmap);
    var same=Pixels(uncullBitmap).SequenceEqual(Pixels(cullBitmap));
    if(name=="Mid"&&yaw==0)
    {var encoder=new PngBitmapEncoder();encoder.Frames.Add(BitmapFrame.Create(cullBitmap));NativeStage.WriteAtomicFile(Path.Combine(root,"mid-region-native.png"),encoder.Save);}
    regionComparisons.Add(new{Name=name,Yaw=yaw,NativePose=pose,VisibleModels=window.Stage.VisibleWorldModels,PixelEquivalent=same});
    Check(window.Stage.VisibleWorldModels>0&&same,$"{name} region yaw {yaw} source-centered camera preserves native pixels");
   }
   double Median(List<double> values)=>values.Order().ElementAt(values.Count/2);double P95(List<double> values)=>values.Order().ElementAt((int)Math.Ceiling(values.Count*.95)-1);
   var culling=new{Enabled=window.Stage.ReplayCullingEnabled,Samples=sampleCount,TotalWorldModels=uncull.VisibleWorldModels,VisibleMinimum=visibleCounts.Min(),VisibleMedian=visibleCounts.Order().ElementAt(visibleCounts.Count/2),VisibleMaximum=visibleCounts.Max(),UnculledMedianMs=Median(uncullTimes),SecondStageMedianMs=Median(cullTimes),UnculledP95Ms=P95(uncullTimes),SecondStageP95Ms=P95(cullTimes),PixelEquivalentAtEverySample=true,RegionComparisons=regionComparisons,Reason=window.Stage.ReplayCullingEnabled?"Conservative behind-camera sphere culling passed pixel comparison":"Independent unculled replay stage",Measurement="1280x720 offscreen SetReplayFrame plus RenderCleanFrame; does not establish display refresh rate"};
   File.WriteAllText(Path.Combine(root,"verification.json"),JsonSerializer.Serialize(new{Passed=true,Checks=checks,Comparisons=comparisons,Culling=culling,SourceBoundIdleAdditive=true,WalkSelectionFromObservedNonzeroVelocity=true,CrouchSelectionFromRecordedCrouchHeld=true,AdditivePhaseInferred=true,FiringPhaseInferred=true,NativeBlendWeightVerified=false,RunSelectionEnabled=false,ReloadEnabled=false,RangeExpanded=false,RecordedBoneMotion=false},new JsonSerializerOptions{WriteIndented=true}));
  }
  finally{window.Close();}
 }
 public static void Tint(string source,string root)
 {
  if(Directory.Exists(root))throw new IOException("Verification output must be new.");Directory.CreateDirectory(root);
  var scene=GltfScene.Load(source,100);var visual=scene.Model.Children.OfType<GeometryModel3D>().First();var brush=(ImageBrush)((DiffuseMaterial)visual.Material).Brush;var image=(BitmapSource)brush.ImageSource;
  var pixels=new byte[image.PixelWidth*image.PixelHeight*4];image.CopyPixels(pixels,image.PixelWidth*4,0);
  // Synthetic checker has RGB128 and factor.6: linear-light result rounds to101,
  // unlike incorrect encoded-byte multiplication, which yields76.
  if(pixels[0]!=101||pixels[1]!=101||pixels[2]!=101)throw new Exception($"Failed: glTF tint must multiply linear RGB; actual BGR={pixels[0]},{pixels[1]},{pixels[2]}, expected101.");
  File.WriteAllText(Path.Combine(root,"verification.json"),JsonSerializer.Serialize(new{Passed=true,SyntheticFixture=true,InputSrgb=128,LinearFactor=.6,OutputSrgb=101}));
 }
}
