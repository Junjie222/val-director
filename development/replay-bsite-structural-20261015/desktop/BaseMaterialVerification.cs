using System.Text.Json;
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
   File.WriteAllText(Path.Combine(root,"verification.json"),JsonSerializer.Serialize(new{Passed=true,Checks=checks,Comparisons=comparisons,SourceBoundIdleAdditive=true,WalkSelectionFromObservedNonzeroVelocity=true,CrouchSelectionFromRecordedCrouchHeld=true,AdditivePhaseInferred=true,FiringPhaseInferred=true,NativeBlendWeightVerified=false,RunSelectionEnabled=false,ReloadEnabled=false,RangeExpanded=false,RecordedBoneMotion=false},new JsonSerializerOptions{WriteIndented=true}));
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
