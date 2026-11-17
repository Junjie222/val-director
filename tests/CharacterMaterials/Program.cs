using System.Buffers.Binary;
using System.IO;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Reflection;
using System.Security.Cryptography;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Media.Media3D;
using ValorantMvm;

internal static class Program
{
 [STAThread]
 static int Main(string[] args)
 {
  var output=Path.GetFullPath(args[0]);Directory.CreateDirectory(output);var checks=new List<object>();var failed=0;
  void Check(string name,bool pass){checks.Add(new{Name=name,Passed=pass});Console.WriteLine((pass?"PASS ":"FAIL ")+name);if(!pass)failed++;}
  string Fixture(string name,JsonObject material,byte[]? rgba=null)
  {
   material["name"]??=name;var root=new JsonObject{["asset"]=new JsonObject{["version"]="2.0"},["materials"]=new JsonArray(material)};byte[] binary=[];
   if(rgba is not null)
   {
    var bgra=new byte[]{rgba[2],rgba[1],rgba[0],rgba[3]};var bitmap=BitmapSource.Create(1,1,96,96,PixelFormats.Bgra32,null,bgra,4);var encoder=new PngBitmapEncoder();encoder.Frames.Add(BitmapFrame.Create(bitmap));using var stream=new MemoryStream();encoder.Save(stream);binary=stream.ToArray();
    root["buffers"]=new JsonArray(new JsonObject{["byteLength"]=binary.Length});root["bufferViews"]=new JsonArray(new JsonObject{["buffer"]=0,["byteLength"]=binary.Length});root["images"]=new JsonArray(new JsonObject{["bufferView"]=0,["mimeType"]="image/png"});root["textures"]=new JsonArray(new JsonObject{["source"]=0});
   }
   var json=Encoding.UTF8.GetBytes(root.ToJsonString());var js=(json.Length+3)&~3;var bs=(binary.Length+3)&~3;var glb=new byte[28+js+bs];"glTF"u8.CopyTo(glb);BinaryPrimitives.WriteInt32LittleEndian(glb.AsSpan(4),2);BinaryPrimitives.WriteInt32LittleEndian(glb.AsSpan(8),glb.Length);BinaryPrimitives.WriteInt32LittleEndian(glb.AsSpan(12),js);"JSON"u8.CopyTo(glb.AsSpan(16));glb.AsSpan(20,js).Fill(32);json.CopyTo(glb,20);BinaryPrimitives.WriteInt32LittleEndian(glb.AsSpan(20+js),bs);new byte[]{66,73,78,0}.CopyTo(glb,24+js);binary.CopyTo(glb,28+js);var file=Path.Combine(output,name+".glb");File.WriteAllBytes(file,glb);return file;
  }
  CharacterMaterials.Surface? Read(string name,JsonObject material,byte[]? rgba=null)=>CharacterMaterials.Read(Fixture(name,material,rgba)).GetValueOrDefault(name);
  static JsonObject Pbr(double metal,double rough)=>new(){["pbrMetallicRoughness"]=new JsonObject{["metallicFactor"]=metal,["roughnessFactor"]=rough}};
  static byte[]? Mra(CharacterMaterials.Surface? surface){if(surface?.Mra is not { } map)return null;var bytes=new byte[map.PixelWidth*map.PixelHeight*4];map.CopyPixels(bytes,map.PixelWidth*4,0);return bytes;}
  var matte=Read("matte-cloth",Pbr(0,1));var mp=Mra(matte);
  Check("Explicit matte character material survives without optional textures",mp is not null);
  Check("Scalar-only matte carrier is a frozen one-pixel linear MRA map",matte?.Mra is {PixelWidth:1,PixelHeight:1,IsFrozen:true}&&mp is [255,255,0,255]);
  var partial=Mra(Read("mixed-material",Pbr(.6,.25)));
  Check("Fractional metallic and roughness factors are retained independently",partial is [255,64,153,255]);
  var defaults=Mra(Read("gltf-default-factors",new JsonObject{["pbrMetallicRoughness"]=new JsonObject()}));
  Check("Present glTF PBR block retains its default scalar factors",defaults is [255,255,255,255]);
  var orm=Pbr(.5,.25);orm["pbrMetallicRoughness"]!["metallicRoughnessTexture"]=new JsonObject{["index"]=0};
  Check("ORM channels and factors retain linear metallic/roughness; absent AO stays one",Mra(Read("orm",orm,[32,128,204,255])) is [255,32,102,255]);
  var ao=Pbr(.1,.8);ao["occlusionTexture"]=new JsonObject{["index"]=0,["strength"]=.5};
  Check("AO-only texture does not erase scalar metal and roughness",Mra(Read("ao",ao,[64,10,20,255])) is [160,204,26,255]);
  var translucent=Pbr(0,1);translucent["alphaMode"]="BLEND";
  Check("Translucent native effects remain outside solid body surface transport",Read("translucent",translucent) is null);
  var unlit=Pbr(0,1);unlit["extensions"]=new JsonObject{["KHR_materials_unlit"]=new JsonObject()};
  Check("Unlit native effects retain their existing path",Read("unlit",unlit) is null);
  Check("Unspecified legacy surface retains the existing fallback",Read("legacy",new JsonObject()) is null);
  var norm=new JsonObject{["normalTexture"]=new JsonObject{["index"]=0}};var normal=Read("normal-only",norm,[128,128,255,255]);
  Check("Normal-only legacy surface is still registered without inventing MRA data",normal is {Normal:not null,Mra:null});
  var merge=typeof(CharacterMaterials).Assembly.GetType("ValorantMvm.CharacterSurfaceLibrary")?.GetMethod("Merge",BindingFlags.Static|BindingFlags.NonPublic);
  Check("Hash-pinned material supplements are supported",merge is not null);
  if(merge is not null)
  {
   var source=Fixture("surface-base",Pbr(0,1));var supplemental=Fixture("surface-extra",new JsonObject{["name"]="surface-base",["normalTexture"]=new JsonObject{["index"]=0}},[128,128,255,255]);
   static string Sha(string file)=>Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(file))).ToLowerInvariant();
   JsonObject Entry(string original,string carrier,string hash)=>new(){["appearanceSha256"]=original,["surface"]=new JsonObject{["file"]=carrier,["sha256"]=hash}};
   string Library(string name,params JsonObject[] entries){var path=Path.Combine(output,name);Directory.CreateDirectory(path);File.Copy(supplemental,Path.Combine(path,"surface.glb"),true);File.WriteAllText(Path.Combine(path,"manifest.json"),new JsonObject{["schema"]="mvm-character-surfaces-1",["appearances"]=new JsonArray(entries.Select(e=>(JsonNode)e).ToArray())}.ToJsonString());return path;}
   void Merge(Dictionary<string,CharacterMaterials.Surface> surfaces,string root)=>merge.Invoke(null,[source,surfaces,root]);
   bool Reject(string root){try{Merge(CharacterMaterials.Read(source),root);return false;}catch(TargetInvocationException e)when(e.InnerException is InvalidDataException){return true;}}
   var originalSha=Sha(source);var extraSha=Sha(supplemental);var valid=Library("valid",Entry(originalSha,"surface.glb",extraSha));var surfaces=CharacterMaterials.Read(source);var originalMra=surfaces["surface-base"].Mra;
   Merge(surfaces,valid);
   Check("Matching pinned normal supplement is decoded and merged",surfaces["surface-base"].Normal is not null);
   Check("Normal-only supplement preserves original MRA source",ReferenceEquals(originalMra,surfaces["surface-base"].Mra));
   var untouched=CharacterMaterials.Read(source);var saved=untouched["surface-base"];Merge(untouched,Path.Combine(output,"absent"));Check("Absent supplement library preserves original material object",ReferenceEquals(saved,untouched["surface-base"]));
   var mismatch=Library("other-appearance",Entry(new string('0',64),"surface.glb",extraSha));Merge(untouched,mismatch);Check("Different appearance version never receives an old supplement",ReferenceEquals(saved,untouched["surface-base"]));
   Check("Changed carrier is rejected instead of silently changing shading",Reject(Library("bad-pin",Entry(originalSha,"surface.glb",new string('0',64)))));
   Check("Duplicate appearance pins are rejected",Reject(Library("duplicate",Entry(originalSha,"surface.glb",extraSha),Entry(originalSha,"surface.glb",extraSha))));
   Check("Carrier path traversal is rejected",Reject(Library("traversal",Entry(originalSha,"../surface-extra.glb",extraSha))));
   var unknown=Fixture("surface-unknown",new JsonObject{["name"]="unrelated-material",["normalTexture"]=new JsonObject{["index"]=0}},[128,128,255,255]);var unknownLibrary=Library("unknown-material",Entry(originalSha,"surface.glb",Sha(unknown)));File.Copy(unknown,Path.Combine(unknownLibrary,"surface.glb"),true);
   Check("Supplement cannot add or replace unrelated materials",Reject(unknownLibrary));
   if(args.Length==3)
   {
    var asset=CharacterMaterials.Read(args[1]);var before=new Dictionary<string,CharacterMaterials.Surface>(asset);merge.Invoke(null,[args[1],asset,args[2]]);
    Check("Installed character supplement restores at least two missing native normal maps",asset.Count(p=>before[p.Key].Normal is null&&p.Value.Normal is not null)>=2);
    Check("Recovered PBR masks replace only supported body surfaces",asset.Count(p=>!ReferenceEquals(before[p.Key].Mra,p.Value.Mra))>=2&&asset.Count==before.Count);
   }
  }
  File.WriteAllText(Path.Combine(output,"results.json"),JsonSerializer.Serialize(new{Passed=failed==0,Failed=failed,Checks=checks.Count,Results=checks},new JsonSerializerOptions{WriteIndented=true}));return failed==0?0:1;
 }
}

namespace ValorantMvm
{
 // Only the appearance container is needed to compile the real material decoder in isolation.
 sealed class GltfScene
 {
  internal const int MaximumBytes=256*1024*1024;
  internal Dictionary<Material,string> GpuSourceMaterialNames {get;}=[];
 }
}
