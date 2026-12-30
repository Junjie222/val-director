using System.IO;
using System.Text.Json;
using System.Windows.Media.Media3D;

namespace ValorantMvm;

// Steam, sparks, dust and leaves a map places itself (layer "particles", mvm-level-particles-1): the game's own particle systems from the
// prepared map, played by the same translation as ability effects. They run from the start of the match, so their moment follows the replay
// time and a seek shows the same frame again. Values a placement sets for its own system are only named (Own). MVM_LEVEL_PARTICLES_OFF=1
// leaves them out.
sealed class LevelParticles
{
 internal const string Schema="mvm-level-particles-1",LayerName="particles";const int MostPlaced=4000;
 // Before the match starts they already ran for a while, so no fountain is seen starting.
 internal const double RanBefore=600;
 internal sealed record Placed(string Name,NativeVfx.ParticleSystemData System,Matrix3D At,double Farthest,int Seed);
 internal required NativeVfx Vfx {get;init;}internal required IReadOnlyList<Placed> All {get;init;}internal int Own {get;private init;}
 static readonly object gate=new();static (string Key,LevelParticles? Loaded) kept;
 internal static bool On=>Environment.GetEnvironmentVariable("MVM_LEVEL_PARTICLES_OFF")!="1";
 internal static LevelParticles? Current=>On&&ReplayPacks.ActiveMap is { } map&&map.Has(LayerName)?For(map):null;
 internal static LevelParticles? For(MapPack map)
 {
  if(map.Layer(LayerName) is not { } layer)return null;var key=layer.Path+"|"+layer.Sha256;
  lock(gate)
  {
   if(kept.Key==key)return kept.Loaded;LevelParticles? found=null;
   try{found=Read(LayerRows.File(layer.Path,layer.Sha256),layer.Folder,map.Codename);}
   catch(Exception e)when(LayerRows.Unreadable(e)){MatchGaps.Set(MatchGaps.MapParticles,[new(MatchGaps.MapParticles,"steam, sparks and dust",GapMark.Missing,"Not shown: "+e.Message+".")]);}
   kept=(key,found);return found;
  }
 }
 internal static LevelParticles Read(byte[] json,string folder,string codename)
 {
  using var doc=JsonDocument.Parse(json);var root=doc.RootElement;
  if(root.GetProperty("schema").GetString()!=Schema||!string.Equals(root.GetProperty("codename").GetString(),codename,StringComparison.OrdinalIgnoreCase))throw new InvalidDataException("the particles belong to another map or version");
  var rows=root.GetProperty("placed");if(rows.GetArrayLength()>MostPlaced)throw new InvalidDataException("too many particle systems");var vfx=new NativeVfx(folder);var placed=new List<Placed>();var own=0;
  static double[] Numbers(JsonElement e,string name,int count){var n=e.GetProperty(name).EnumerateArray().Select(v=>LayerRows.Number(v)??throw new InvalidDataException($"{name} is no number")).ToArray();return n.Length==count?n:throw new InvalidDataException($"{name} has the wrong length");}
  foreach(var row in rows.EnumerateArray())
  {
   if(vfx.System(row.GetProperty("system").GetString()) is not { } system)throw new InvalidDataException("a particle system is missing");
   if(row.TryGetProperty("parameters",out var set)&&set.GetArrayLength()>0||row.TryGetProperty("materials",out var painted)&&painted.EnumerateArray().Any(m=>m.ValueKind==JsonValueKind.String))own++;
   placed.Add(new(row.GetProperty("name").GetString()??"",system,Matrix(Numbers(row,"location",3),Numbers(row,"rotation",4),Numbers(row,"scale",3)),row.TryGetProperty("farthest",out var far)?LayerRows.Number(far)??0:0,placed.Count+1));
  }
  return new(){Vfx=vfx,All=placed,Own=own};
 }
 // The placement in the game's own axes; rows are the mesh's axes and its place.
 internal static Matrix3D Matrix(double[] t,double[] q,double[] s)
 {
  double x=q[0],y=q[1],z=q[2],w=q[3];
  return new(s[0]*(1-2*(y*y+z*z)),s[0]*2*(x*y+w*z),s[0]*2*(x*z-w*y),0,s[1]*2*(x*y-w*z),s[1]*(1-2*(x*x+z*z)),s[1]*2*(y*z+w*x),0,s[2]*2*(x*z+w*y),s[2]*2*(y*z-w*x),s[2]*(1-2*(x*x+y*y)),0,t[0],t[1],t[2],1);
 }
 // What a camera can see of them: near enough and not behind it. A system is taken to reach as far as Reach from its place.
 const double Reach=1500,DefaultFarthest=12000;
 internal static bool Shown(Placed p,Point3D eye,Vector3D forward){var to=new Vector3D(p.At.OffsetX-eye.X,p.At.OffsetY-eye.Y,p.At.OffsetZ-eye.Z);return to.Length<=(p.Farthest>0?p.Farthest:DefaultFarthest)&&Vector3D.DotProduct(to,forward)>=-Reach;}
}

internal static partial class NativeVfxScene
{
 internal static IReadOnlyList<Part> LevelParts(ReplayFrame frame)=>LevelParticles.Current is { } level?LevelParts(level,frame):[];
 internal static IReadOnlyList<Part> LevelParts(LevelParticles level,ReplayFrame frame)
 {
  var parts=new List<Part>();var view=View.Of(frame.Camera);var kept=activeBundle;activeBundle=level.Vfx;
  try
  {
   using var auditOff=NativeVfx.CacheAuditOff();using var samples=BeginParticleSamples(frame,level.Vfx,false);var age=LevelParticles.RanBefore+frame.TimeMs/1000d;
   foreach(var p in level.All)if(LevelParticles.Shown(p,view.Eye,view.Forward))AddSystem(parts,level.Vfx,p.System,new(_=>p.At,age,double.PositiveInfinity,p.Seed*7919,"map / "+p.Name,null,true),view,false);
  }
  finally{activeBundle=kept;}
  return Sorted(parts);
 }
}
