using System.IO;
using System.Security.Cryptography;
using System.Text.Json;
using System.Windows.Media.Media3D;
namespace ValorantMvm;

// Actual enabled native wall mesh with recovered native patterned HDR materials.
// Cooked graph expressions and intro RPC are unavailable. The inferred phase
// is deliberately separate from the replay actor's level-load spawn at 67 ms.
internal sealed class IsoCoverPresentation
{
 internal const string ManifestSha256="e11ac030aec1996be72af68974eec30304e81d02045c2e51909b8a7125fa302a";
 internal const long StartRelativeMs=880,EndRelativeMs=4300;
 internal const string PhaseBasis="Inferred first recorded realm sample; native activation plus emitter delay and conservative native cover timer bound. Intro RPC, procedural material animation and exact FXC attachment are unavailable.";
 readonly RecordedPlayers.Part[] parts;
 internal int Parts=>parts.Length;
 internal int Triangles=>parts.Sum(x=>x.Indices.Length/3);
 internal static IsoCoverPresentation? LoadOptional(string directory)
 {
  var manifest=Path.Combine(directory,"cover-manifest.json");if(!File.Exists(manifest))return null;
  return new(directory,manifest);
 }
 static void Need(bool condition,string message){if(!condition)throw new InvalidDataException("Iso cover source: "+message);}
 static string PinnedPath(string directory,string file,string hash)
 {
  var root=Path.GetFullPath(directory)+Path.DirectorySeparatorChar;var path=Path.GetFullPath(Path.Combine(directory,file));
  Need(path.StartsWith(root,StringComparison.OrdinalIgnoreCase),"resource escaped its directory");
  Need(File.Exists(path)&&Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(path))).ToLowerInvariant()==hash,"resource hash changed: "+file);return path;
 }
 IsoCoverPresentation(string directory,string manifest)
 {
  var bytes=File.ReadAllBytes(manifest);Need(bytes.Length is >0 and <(1<<20)&&Convert.ToHexString(SHA256.HashData(bytes)).ToLowerInvariant()==ManifestSha256,"manifest changed");
  using var doc=JsonDocument.Parse(bytes);var root=doc.RootElement;
  Need(root.GetProperty("schema").GetString()=="mvm-iso-cover-assets-1"&&root.GetProperty("source_ability_data_sha256").GetString()==AbilityData.DataSha256,"schema or recorded source identity");
  Need(root.GetProperty("native_emitter").GetString()=="Wall Background"&&root.GetProperty("native_named_material_slot").GetString()=="Wall1","native emitter binding");
  var timing=root.GetProperty("timing");Need(timing.GetProperty("anchor").GetString()=="inferred_first_recorded_realm_sample_not_actor_spawn"&&timing.GetProperty("visibility_start_relative_ms").GetInt64()==StartRelativeMs&&timing.GetProperty("visibility_end_relative_ms").GetInt64()==EndRelativeMs,"explicit source-relative inferred window");
  var sources=root.GetProperty("sources");Need(sources.GetArrayLength()==16,"source evidence count");
  foreach(var source in sources.EnumerateArray())PinnedPath(directory,source.GetProperty("file").GetString()!,source.GetProperty("sha256").GetString()!);
  var model=root.GetProperty("model");var hash=model.GetProperty("sha256").GetString()!;var path=PinnedPath(directory,model.GetProperty("file").GetString()!,hash);
  Need(model.GetProperty("triangles").GetInt32()==2704&&model.GetProperty("parts").GetInt32()==1,"source geometry declaration");
  var scene=GltfScene.Load(path,100,"Iso native cover patterned emission",new GltfScene.TextureShare(),(hash,"Native Iso cover geometry changed."));var decoded=new List<RecordedPlayers.Part>();var nativeMaterial=IsoNativeMaterials.Cover(directory);
  foreach(var visual in scene.Model.Children.OfType<GeometryModel3D>())
  {
   if(visual.Geometry is not MeshGeometry3D geometry||visual.Material is null)continue;var vertices=new float[geometry.Positions.Count*12];
   for(var i=0;i<geometry.Positions.Count;i++){var p=geometry.Positions[i];var n=geometry.Normals[i];var uv=geometry.TextureCoordinates.Count>i?geometry.TextureCoordinates[i]:default;var k=i*12;vertices[k]=(float)p.X;vertices[k+1]=(float)p.Y;vertices[k+2]=(float)p.Z;vertices[k+3]=(float)n.X;vertices[k+4]=(float)n.Y;vertices[k+5]=(float)n.Z;vertices[k+6]=(float)uv.X;vertices[k+7]=(float)uv.Y;vertices[k+11]=-1;}
   var material=Environment.GetEnvironmentVariable("MVM_ISO_NATIVE_MATERIALS_OFF")=="1"?visual.Material:nativeMaterial;
   decoded.Add(new(vertices,geometry.TriangleIndices.ToArray(),material,visual.BackMaterial is not null,false,true));
  }
  parts=decoded.ToArray();Need(Parts==1&&Triangles==2704,"source geometry no longer matches native wall mesh");
 }
 internal IReadOnlyList<RecordedPlayers.Instance> Sample(AbilityData data,AbilityData.Object arena,long timeMs)=>Place(data,arena,timeMs,parts,"iso_cover_native_mesh_inferred_phase_native_patterned_emission");
 internal static IReadOnlyList<RecordedPlayers.Instance> Place(AbilityData data,AbilityData.Object arena,long timeMs,RecordedPlayers.Part[] parts,string pose)
 {
  if(Environment.GetEnvironmentVariable("MVM_ABILITY_COVERS_OFF")=="1")return [];
  if(parts.Length==0||data.RealmUseAt(arena.ActorGuid,timeMs) is not { } use)return [];var (anchor,end)=use;
  if(timeMs<anchor+StartRelativeMs||timeMs>=anchor+EndRelativeMs||timeMs>end)return [];
  // Recorded cover actors are unclosed level children. Association uses their
  // native local placement near this arena; a second unvisited arena stays empty.
  return data.WorldObjects.Where(x=>x.Kind=="iso_cover"&&x.Active(timeMs)&&Math.Abs(x.LocationCm.Z-arena.LocationCm.Z)<.01&&Math.Pow(x.LocationCm.X-arena.LocationCm.X,2)+Math.Pow(x.LocationCm.Y-arena.LocationCm.Y,2)<1000d*1000)
   .Select(x=>new RecordedPlayers.Instance(x.ActorGuid,-1,x.LocationCm,x.YawDeg,parts,parts.Length,0,x.ClassPath,pose)).ToArray();
 }
}
