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
   window.Stage.SetReplayFrame(clip.Seek(50840) with{Camera=camera,BoltPresent=false});var basePixels=Pixels(window.Stage.RenderCleanFrame(1280,720));Check(window.Stage.ViewmodelAssetSequence=="CompactIdleBaseFallback"&&!window.Stage.ViewmodelFireActive,"Before shot selects recovered bound base pose without labeling moving actor as idle state");
   window.Stage.SetReplayFrame(clip.Seek(50841) with{Camera=camera,BoltPresent=false});Check(window.Stage.ViewmodelAssetSequence=="CompactFire"&&window.Stage.ViewmodelAssetFrame==0,"Recorded shot selects firing asset at the existing reconstructed boundary");Check(!basePixels.SequenceEqual(Pixels(window.Stage.RenderCleanFrame(1280,720))),"Recovered base pose differs visibly from the previous firing-frame0 fallback");
   window.Stage.SetReplayFrame(clip.Seek(51191) with{Camera=camera,BoltPresent=false});Check(window.Stage.ViewmodelAssetSequence=="CompactIdleBaseFallback"&&basePixels.SequenceEqual(Pixels(window.Stage.RenderCleanFrame(1280,720))),"After firing returns to byte-identical base pose");
   window.Stage.SetReplayFrame(clip.Seek(50937) with{Camera=camera,BoltPresent=false});window.Stage.SetReplayFrame(clip.Seek(48005) with{Camera=camera,BoltPresent=false});window.Stage.SetReplayFrame(clip.Seek(50840) with{Camera=camera,BoltPresent=false});Check(basePixels.SequenceEqual(Pixels(window.Stage.RenderCleanFrame(1280,720))),"Backward and random base/fire seeks are deterministic");
   var table=MaterialColorMath.TintTable(1);Check(Enumerable.Range(0,256).All(i=>table[i]==i),"Unity tint preserves every existing encoded channel byte");Check(MaterialColorMath.TintTable(0).All(x=>x==0),"Zero tint produces zero linear color");Check(MaterialColorMath.TintTable(.6)[128]==101&&MaterialColorMath.TintTable(.6)[255]==203,"Tint follows independently expected sRGB decode/multiply/encode values");
   File.WriteAllText(Path.Combine(root,"verification.json"),JsonSerializer.Serialize(new{Passed=true,Checks=checks,BaseSelectionInferred=true,FiringPhaseInferred=true,BlendImplemented=false,LocomotionImplemented=false,ReloadEnabled=false,RangeExpanded=false,RecordedBoneMotion=false},new JsonSerializerOptions{WriteIndented=true}));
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
