using System.Text.Json;

namespace ValorantMvm;

// Small pinned fixtures exercise the production atlas loader without a renderer.
static class SourceLightmapLoadVerification
{
 internal static void Run(string output)
 {
  Directory.CreateDirectory(output);
  var raw=Enumerable.Range(0,96).Select(i=>(byte)i).ToArray();
  var pin=Convert.ToHexStringLower(System.Security.Cryptography.SHA256.HashData(raw));
  const string atlasName="lightmap-atlas.bin",uvName="lightmap-uv.bin",bindingsName="lightmap-bindings.json";
  var scene=new string('a',64);

  SourceLightmaps.Set Load(string name,byte[] atlas,long[] offsets,long[] sizes,string? atlasPin=null)
  {
   var folder=Path.Combine(output,name);Directory.CreateDirectory(folder);
   var atlasPath=Path.Combine(folder,atlasName);File.WriteAllBytes(atlasPath,atlas);
   var uvPath=Path.Combine(folder,uvName);File.WriteAllBytes(uvPath,new byte[8]);
   var bindings=Path.Combine(folder,bindingsName);
   File.WriteAllText(bindings,JsonSerializer.Serialize(new
   {
    SceneSha256=scene,Atlas=new{File=atlasName,Sha256=atlasPin??ProjectSession.Hash(atlasPath),Width=9,Height=11,Levels=2,LevelOffsets=offsets,LevelBytes=sizes},
    Uv=new{File=uvName,Sha256=ProjectSession.Hash(uvPath),Floats=2},Coefficients=new[]{new float[16]},
    Meshes=new Dictionary<string,int>(),Nodes=new Dictionary<string,int>(),Textures=new Dictionary<string,int>()
   }));
   var map=new MapPack{Codename="LightmapReadFixture",Name="Lightmap read fixture",BuiltIn=false,Placeholder=false,
    ScenePath=Path.Combine(folder,"scene.glb"),SceneSha256=scene,Root=folder,
    Layers=JsonSerializer.SerializeToElement(new{lightmaps=new{file=bindingsName,sha256=ProjectSession.Hash(bindings)}})};
   return SourceLightmaps.Load(map,scene);
  }

  void Refused(Action load,string label,string message)
  {
   try{load();}
   catch(InvalidDataException error)when(error.Message.Contains(message,StringComparison.Ordinal)){return;}
   throw new InvalidDataException("Lightmap read check failed: "+label);
  }

  // Keep the legacy DXT5 block rounding and permit pinned padding, reversed
  // offsets, surplus metadata entries and a mip ending exactly at EOF.
  var valid=Load("valid",raw,[32,4,300],[64,16,1]);
  if(valid.Width!=9||valid.Height!=11||valid.Levels.Length!=2||!valid.Levels[0].AsSpan().SequenceEqual(raw.AsSpan(32,64))||
     !valid.Levels[1].AsSpan().SequenceEqual(raw.AsSpan(4,16)))
   throw new InvalidDataException("Lightmap read check failed: exact legacy mip bytes.");
  var tampered=(byte[])raw.Clone();tampered[0]^=1; // A byte outside both mips still belongs to the atlas pin.
  Refused(()=>Load("tampered",tampered,[32,4],[64,16],pin),"unused bytes must remain covered by the atlas pin","atlas or UVs changed");
  Refused(()=>Load("truncated",raw[..^1],[32,4],[64,16]),"truncated atlas with refreshed hash","atlas level size changed");
  Refused(()=>Load("negative",raw,[-1,4],[64,16]),"negative offset","atlas level size changed");
  Refused(()=>Load("overflow",raw,[long.MaxValue,4],[64,16]),"offset arithmetic overflow","atlas level size changed");
  Refused(()=>Load("short-offsets",raw,[32],[64,16]),"missing offset entry","atlas level size changed");
  Refused(()=>Load("short-sizes",raw,[32,4],[64]),"missing size entry","atlas level size changed");
 }
}
