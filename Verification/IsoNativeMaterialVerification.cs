using System.IO;
using System.Text.Json;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Media.Media3D;
namespace ValorantMvm;

internal static class IsoNativeMaterialVerification
{
 internal static int Run(string output)
 {
  if(File.Exists(output)||Directory.Exists(output))throw new IOException("Refusing to overwrite Iso verification output.");
  var checks=new List<object>();var textures=new List<object>();void Check(bool ok,string name){checks.Add(new{Name=name,Passed=ok});if(!ok)throw new InvalidDataException(name);}
  void Write(bool passed,Exception? error=null)
  {Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(output))!);File.WriteAllText(output,JsonSerializer.Serialize(new{Passed=passed,Checks=checks,Textures=textures,Error=error?.ToString(),MaterialManifestSha256=IsoNativeMaterials.ManifestSha256,SourceTimeMs=525378,Limit="Source/material/geometry checks only. Native GPU images and reference appearance require separate visual acceptance; cooked material graph and realm lights remain reconstructed or unavailable."},new JsonSerializerOptions{WriteIndented=true}));}
  try
  {
  var data=AbilityData.LoadBundled();var source=AbilityPresentation.LoadBundled();var match=MatchData.LoadBundled();var clip=ReplayClip.Load(ReplayClip.DataDirectory);
  var frame=clip.SeekPov(match,2,525378,103);Check(frame.TimeMs==525378&&frame.PovCharacterGuid==1204&&data.CameraInRealm(frame.Camera,frame.TimeMs),"Exact reported Iso POV is in its recorded arena at 525378 ms");
  var instances=source.Sample(frame);var covers=instances.Where(x=>x.Pose.StartsWith("iso_cover_",StringComparison.Ordinal)).ToArray();
  Check(AbilityPresentation.IsoAssets&&covers.Length==3&&covers.Select(x=>x.Guid).Order().SequenceEqual(new[]{1178,1182,1186}),"Exact reported frame retains the same three native wall actor identities");
  foreach(var wall in covers)
  {
   var recorded=data.WorldObjects.Single(x=>x.ActorGuid==wall.Guid);Check(wall.Root==recorded.LocationCm&&wall.Yaw==recorded.YawDeg,"Wall "+wall.Guid+" preserves recorded placement and yaw");
   var part=wall.Parts.Single();Check(part.Indices.Length==2704*3&&!part.Blend&&part.OpaqueAlpha,"Wall "+wall.Guid+" preserves native geometry and opaque depth surface");
   Check(IsoNativeMaterials.TryGet(part.Material,out var binding)&&binding is{Textured:true,Role:"wall"}&&binding.Emission==System.Numerics.Vector3.One,"Wall "+wall.Guid+" uses the native background without spreading 65x side-border emission across it");
  }
  var realm=instances.Single(x=>x.Pose.StartsWith("iso_arena_",StringComparison.Ordinal));Check(realm.Parts.Count==16&&realm.Parts.Sum(x=>x.Indices.Length/3)==8980,"All native realm meshes remain present");
  var floor=realm.Parts.Single(p=>IsoNativeMaterials.TryGet(p.Material,out var b)&&b is{Role:"floor"});
  Check(IsoNativeMaterials.TryGet(floor.Material,out var floorBinding)&&floorBinding is{Textured:true,Role:"floor"},"Native source-named FlowerFloor has its recovered pattern and exact MI colours");
  var water=realm.Parts.Single(p=>IsoNativeMaterials.TryGet(p.Material,out var b)&&b is{Role:"water"});
  Check(water.Blend&&!water.OpaqueAlpha&&IsoNativeMaterials.TryGet(water.Material,out var waterBinding)&&waterBinding is{Textured:true,Opacity:.5f,Translucent:true},"Native source-named WaterSurface retains its authored half-opacity instead of blocking FlowerFloor");
  static (float Min,float Max) Range(RecordedPlayers.Part part,int axis){var a=Enumerable.Range(0,part.Vertices.Length/12).Select(i=>part.Vertices[i*12+axis]);return(a.Min(),a.Max());}
  var floorHeight=Range(floor,2);var waterHeight=Range(water,2);Check(waterHeight.Min-floorHeight.Max>13&&waterHeight.Max-floorHeight.Min<14,"The restored translucent WaterSurface remains at its native geometry above FlowerFloor");
  foreach(var part in covers.SelectMany(x=>x.Parts).Append(floor))
  {
   var u=Range(part,6);var v=Range(part,7);textures.Add(new{Role=IsoNativeMaterials.TryGet(part.Material,out var b)?b?.Role:null,U=new{u.Min,u.Max},V=new{v.Min,v.Max}});
   Check(float.IsFinite(u.Min)&&float.IsFinite(v.Min)&&u.Max-u.Min>.99f&&v.Max-v.Min>.99f,"Native wall/floor preserves spatial TEXCOORD0 even when its original static GLB material was untextured");
  }
  foreach(var part in new[]{covers[0].Parts[0],floor})
  {
   Check(IsoNativeMaterials.TryGet(part.Material,out var binding)&&binding is{Textured:true},"Pattern material retains its native source role");var role=binding!.Role;
   using var manifest=JsonDocument.Parse(File.ReadAllBytes(Path.Combine(AbilityData.DirectoryPath,"iso-materials-manifest.json")));var descriptor=manifest.RootElement.GetProperty(role);
   var file=Path.Combine(AbilityData.DirectoryPath,descriptor.GetProperty("file").GetString()!);using var stream=File.OpenRead(file);var expected=BitmapDecoder.Create(stream,BitmapCreateOptions.PreservePixelFormat,BitmapCacheOption.OnLoad).Frames[0];
   BitmapSource expectedBitmap=expected.Format==PixelFormats.Bgra32?expected:new FormatConvertedBitmap(expected,PixelFormats.Bgra32,null,0);var expectedPixels=new byte[expectedBitmap.PixelWidth*expectedBitmap.PixelHeight*4];expectedBitmap.CopyPixels(expectedPixels,expectedBitmap.PixelWidth*4,0);
   var image=((ImageBrush)((EmissiveMaterial)part.Material).Brush).ImageSource as BitmapSource??throw new InvalidDataException("Native pattern bitmap missing");
   var bitmap=image.Format==PixelFormats.Bgra32?image:new FormatConvertedBitmap(image,PixelFormats.Bgra32,null,0);var pixels=new byte[bitmap.PixelWidth*bitmap.PixelHeight*4];bitmap.CopyPixels(pixels,bitmap.PixelWidth*4,0);
   var colours=new HashSet<int>();for(var i=0;i<pixels.Length;i+=4)colours.Add(pixels[i]|pixels[i+1]<<8|pixels[i+2]<<16);
   var sourceColours=new HashSet<int>();for(var i=0;i<expectedPixels.Length;i+=4)sourceColours.Add(expectedPixels[i]|expectedPixels[i+1]<<8|expectedPixels[i+2]<<16);
   textures.Add(new{Role=role,Width=bitmap.PixelWidth,Height=bitmap.PixelHeight,DistinctRgbColours=colours.Count,SourceWidth=expectedBitmap.PixelWidth,SourceHeight=expectedBitmap.PixelHeight,SourceDistinctRgbColours=sourceColours.Count,SourceFile=descriptor.GetProperty("file").GetString(),PixelsMatch=expectedPixels.AsSpan().SequenceEqual(pixels)});
   Check(bitmap.PixelWidth==descriptor.GetProperty("width").GetInt32()&&bitmap.PixelHeight==descriptor.GetProperty("height").GetInt32(),"Native "+role+" dimensions match its pinned source manifest");
   if(role=="wall")
   {
    var saturated=0;var nonViolet=0;for(var i=0;i<pixels.Length;i+=4){if(Math.Max(pixels[i],Math.Max(pixels[i+1],pixels[i+2]))>=180)saturated++;if(pixels[i]<=pixels[i+1]||pixels[i]<=pixels[i+2])nonViolet++;}
    Check(colours.Count>8&&saturated==0&&nonViolet==0,"Opaque Wall1 retains patterned native violet background colours without opaque white translucent-layer highlights");
   }
   else Check(sourceColours.Count>1&&colours.SetEquals(sourceColours)&&expectedPixels.AsSpan().SequenceEqual(pixels),"Native "+role+" preserves every source pattern pixel instead of a uniform colour");
  }
  var normal=source.Sample(clip.SeekPov(match,2,540601,103));Check(!normal.Any(x=>x.Pose.StartsWith("iso_arena_",StringComparison.Ordinal)||x.Pose.StartsWith("iso_cover_",StringComparison.Ordinal)),"Realm materials add no arena objects to ordinary map playback");
  var again=source.Sample(frame).Where(x=>x.Pose.StartsWith("iso_cover_",StringComparison.Ordinal)).ToArray();Check(again.Zip(covers).All(x=>ReferenceEquals(x.First.Parts[0].Material,x.Second.Parts[0].Material)),"Arbitrary seeks reuse immutable materials without per-frame cache growth");
  Write(true);return 0;
  }
  catch(Exception error){Write(false,error);throw;}
 }
}
