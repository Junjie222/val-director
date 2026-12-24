using System.IO;
using System.Security.Cryptography;
using System.Text.Json;
using System.Windows.Media.Media3D;
namespace ValorantMvm;

// The native static subset is explicit: recorded actor transforms/lifecycle, recovered
// realm meshes and authored placements, and the native orb's actual frame mask. This
// consumer does not execute Unreal Blueprint, custom material graphs or Cascade.
internal sealed class AbilityPresentation
{
 internal const string ManifestSha256="dcaa11f6525661ebbb312e4209af5b48af870debaf532b051c690617695aa9c6";
 internal const string Fidelity="Recorded lifecycle/transforms; native arena CDO, orb frame, shield FrameAll and cover mesh. Cover/floor use recovered native packed patterns, LUTs and HDR parameters with a reconstructed static shader translation. Cover phase is inferred; full material graphs/animation, native realm lighting and exact FXC attachment remain unreproduced.";
 // Iso's private meshes; empty when this copy does not have them. Everything else sampled here comes from the match and the prepared sets.
 readonly AbilityData data;readonly RecordedPlayers.Part[] realm=[],shield=[];readonly RecordedPlayers.Part? orb;
 readonly IsoCoverPresentation? covers;
 static readonly ReplayCache<AbilityPresentation> bundled=new();
 internal static bool Available=>AbilityData.Available;
 internal static bool IsoAssets=>AbilityData.Available&&File.Exists(Path.Combine(AbilityData.DirectoryPath,"assets-manifest.json"))&&Environment.GetEnvironmentVariable("MVM_ISO_PREPARED")!="1";
 // The effects prepared on this PC stand in for the meshes this copy does not have (NativeVfxIsoWorld.cs).
 static NativeVfx? Prepared=>!IsoAssets&&NativeVfx.Available?NativeVfx.LoadBundled():null;
 RecordedPlayers.Part[] RealmOf(AbilityData.Object arena)=>realm.Length>0?realm:Prepared is { } vfx?NativeVfxScene.IsoArenaParts(vfx,arena.ClassPath):[];
 // The arena the camera is in, when it is drawn: only then does its own light replace the map's.
 internal AbilityData.Object? ArenaShown(ReplayFrame frame)=>Environment.GetEnvironmentVariable("MVM_ABILITY_REALM_OFF")!="1"&&data.ArenaForCamera(frame.Camera) is { } arena&&arena.Active(frame.TimeMs)&&
  !(frame.Hidden is not null&&frame.HidesPlayer(PlayerVisibility.OwnerOf(arena)))&&RealmOf(arena).Length>0?arena:null;
 internal AbilityData Data=>data;
 internal int RealmParts=>realm.Length;
 internal int RealmTriangles=>realm.Sum(x=>x.Indices.Length/3);
 internal int CoverParts=>covers?.Parts??0;
 internal int CoverTriangles=>covers?.Triangles??0;
 internal static AbilityPresentation LoadBundled()=>bundled.Get(_=>new(IsoAssets?AbilityData.DirectoryPath:null,AbilityData.LoadBundled()));
 internal AbilityPresentation(string? directory,AbilityData source)
 {
  data=source;if(directory is null)return;var bytes=File.ReadAllBytes(Path.Combine(directory,"assets-manifest.json"));
  if(bytes.Length>1<<20||Convert.ToHexString(SHA256.HashData(bytes)).ToLowerInvariant()!=ManifestSha256)throw new InvalidDataException("Ability resource manifest changed.");
  using var doc=JsonDocument.Parse(bytes);var root=doc.RootElement;if(root.GetProperty("schema").GetString()!="mvm-ability-assets-1")throw new InvalidDataException("Ability resource schema is unsupported.");
  var assets=new Dictionary<string,RecordedPlayers.Part[]>(StringComparer.Ordinal);var share=new GltfScene.TextureShare();
  foreach(var item in root.GetProperty("models").EnumerateArray())
  {
   var code=item.GetProperty("code").GetString()!;var file=item.GetProperty("file").GetString()!;var path=Path.GetFullPath(Path.Combine(directory,file));
   if(!path.StartsWith(Path.GetFullPath(directory)+Path.DirectorySeparatorChar,StringComparison.OrdinalIgnoreCase))throw new InvalidDataException("Ability resource escaped its directory.");
   var scene=GltfScene.Load(path,100,code,share,(item.GetProperty("sha256").GetString()!,"Native ability source changed."));var parts=new List<RecordedPlayers.Part>();
   foreach(var model in scene.Model.Children.OfType<GeometryModel3D>())
   {
    if(model.Geometry is not MeshGeometry3D geometry||model.Material is null)continue;var vertices=new float[geometry.Positions.Count*12];
    for(var i=0;i<geometry.Positions.Count;i++){var p=geometry.Positions[i];var n=geometry.Normals[i];var uv=geometry.TextureCoordinates.Count>i?geometry.TextureCoordinates[i]:default;var k=i*12;vertices[k]=(float)p.X;vertices[k+1]=(float)p.Y;vertices[k+2]=(float)p.Z;vertices[k+3]=(float)n.X;vertices[k+4]=(float)n.Y;vertices[k+5]=(float)n.Z;vertices[k+6]=(float)uv.X;vertices[k+7]=(float)uv.Y;vertices[k+11]=-1;}
    var part=new RecordedPlayers.Part(vertices,geometry.TriangleIndices.ToArray(),model.Material,model.BackMaterial is not null,scene.GpuBlendMaterials.Contains(model.Material),scene.GpuOpaqueAlphaMaterials.Contains(model.Material));
    if(code=="iso_arena")
    {
     if(!scene.GpuSourceMaterialNames.TryGetValue(model.Material,out var sourceName))throw new InvalidDataException("Native realm material source name is missing.");
     part=IsoNativeMaterials.ApplyRealmPart(directory,part,sourceName);
    }
    parts.Add(part);
   }
   if(parts.Count==0)throw new InvalidDataException("Ability source has no renderable geometry: "+code);assets.Add(code,parts.ToArray());
  }
  realm=assets["iso_arena"];orb=assets["iso_orb_frame"].Single();shield=assets["iso_shield_frame"];
  if(realm.Length!=16||orb.Indices.Length!=6)throw new InvalidDataException("Ability source geometry no longer matches native bindings.");
  covers=IsoCoverPresentation.LoadOptional(directory);
 }
 internal IReadOnlyList<RecordedPlayers.Instance> Sample(ReplayFrame frame)
 {
  if(frame.TimeMs<0||frame.TimeMs>data.DurationMs)return [];var result=new List<RecordedPlayers.Instance>();
  if(ArenaShown(frame) is { } arena)
  {
   var parts=RealmOf(arena);result.Add(new(arena.ActorGuid,-1,arena.LocationCm,arena.YawDeg,parts,parts.Length,0,arena.ClassPath,realm.Length>0?"iso_arena_native_static_subset":"iso_arena_prepared_meshes"));
   if(covers is not null)result.AddRange(covers.Sample(data,arena,frame.TimeMs));else if(Prepared is { } walls)result.AddRange(IsoCoverPresentation.Place(data,arena,frame.TimeMs,NativeVfxScene.IsoCoverParts(walls),"iso_cover_prepared_mesh"));
  }
  if(orb is not null&&Environment.GetEnvironmentVariable("MVM_ABILITY_ORBS_OFF")!="1")
  {
   var basis=NativeStage.CameraBasis(frame.Camera);var forward=basis.Forward;var up=basis.Up;var right=Vector3D.CrossProduct(forward,up);right.Normalize();up.Normalize();forward.Normalize();
   foreach(var source in data.At(frame.TimeMs).Where(x=>x.Kind=="iso_orb"))
   {
    // Native active LoopingSphere emitter is a 50 cm camera-facing sprite. Preserve
    // its source UV/mask, rotate only the engine sprite quad to the current camera.
    var v=(float[])orb.Vertices.Clone();for(var k=0;k<v.Length;k+=12)
    {var x=orb.Vertices[k];var y=orb.Vertices[k+2];var p=right*x+up*y;v[k]=(float)p.X;v[k+1]=(float)p.Y;v[k+2]=(float)p.Z;v[k+3]=(float)-forward.X;v[k+4]=(float)-forward.Y;v[k+5]=(float)-forward.Z;}
    var part=orb with{Vertices=v};result.Add(new(source.ActorGuid,-1,source.LocationCm,0,[part],1,0,source.ClassPath,"iso_orb_native_sprite_static_subset"));
   }
  }
  result.AddRange(AgentKitStates.WorldActors(data,frame.TimeMs));
  result.AddRange(HavenChamberWorld.Sample(data,frame.TimeMs));result.AddRange(HavenJettKnives.Sample(frame.TimeMs));
  if(shield.Length>0&&Environment.GetEnvironmentVariable("MVM_ABILITY_SHIELDS_OFF")!="1")
  {
   var match=MatchData.LoadBundled();foreach(var source in data.At(frame.TimeMs).Where(x=>x.Kind=="iso_shield"&&x.ContextCharacterGuid!=frame.PovCharacterGuid))
   {
    // The native FXC has a 3P shooter-character emitter only. Follow its recorded
    // effect-context pawn; the source particle mesh is not shown over that pawn's POV.
    var player=match.IndexOfGuid(source.ContextCharacterGuid);if(player<0||match.Sample(player,frame.TimeMs) is not {Alive:true} sample)continue;
    result.Add(new(source.ActorGuid,-1,sample.NativeRootCm,sample.ViewYawDeg,shield,shield.Length,0,source.ClassPath,"iso_shield_native_frame_static_subset"));
   }
  }
  else if(Environment.GetEnvironmentVariable("MVM_ABILITY_SHIELDS_OFF")!="1"&&Prepared is { } effects)result.AddRange(NativeVfxScene.IsoShields(effects,data,frame));
  // Player visibility: an ability object leaves with its owner (unattributed objects stay).
  if(frame.Hidden is not null)result.RemoveAll(x=>frame.HidesPlayer(OwnerOf(x)));
  return result;
 }
 Dictionary<int,AbilityData.Object>? objects;
 // The owning player of a sampled ability instance: Jett's knives carry their thrower; recorded actors resolve like their native effects
 // (PlayerVisibility.OwnerOf). -1 = unattributed.
 internal int OwnerOf(RecordedPlayers.Instance instance)
 {
  if(instance.Pose=="jett_knife_native_mesh_inferred_flight"){var knives=HavenJettKnives.All();var i=instance.Guid-HavenJettKnives.GuidBase;return i>=0&&i<knives.Count?knives[i].Player:-1;}
  objects??=data.WorldObjects.Concat(data.PresentationWorldObjects).GroupBy(o=>o.ActorGuid).ToDictionary(g=>g.Key,g=>g.First());
  return objects.TryGetValue(instance.Guid,out var o)?PlayerVisibility.OwnerOf(o):-1;
 }
}
