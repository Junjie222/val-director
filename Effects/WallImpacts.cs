using System.IO;
using System.Runtime.CompilerServices;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Windows.Media.Media3D;
namespace ValorantMvm;

// What a recorded shot does where it meets a wall of the map: the dust, chips and sparks of the game's own hit effects
// (impacts/world-impacts.json of the prepared effects). Recorded: the shot, its time, its start and the direction of every bullet. The game's
// own: which effect a gun has on which surface and how it grows with the distance to the viewer. Guessed: the wall is the first solid thing
// of the map model in the bullet's way; the map model does not carry the game's surface, so it is read from the name of the wall's
// material; whether a bullet went on through the wall is not recorded, so every hit is one that stops there. Bullets recorded as having hit
// somebody are left out (their own effect is drawn there), and so are the marks on the wall: they are decals, which this app cannot draw.
// MVM_WALL_HITS_OFF=1 draws none.
internal sealed class WallImpacts
{
 internal const string Schema="mvm-world-impacts-1",FileName="impacts/world-impacts.json",Usual="Concrete";
 internal const double RangeCm=15000;const long MostMs=3000;
 // Size: the effect's scale over the distance to the viewer (cm); empty = always 1.
 internal sealed record Look(NativeVfx.ParticleSystemData System,(double T,double V,string Mode,double Arrive,double Leave)[] Size);
 internal sealed record WallHit(int Projectile,Point3D At,Vector3D Normal,string Surface,Look Look);
 readonly Dictionary<string,Dictionary<string,Look>> guns=new(StringComparer.Ordinal);
 readonly object rayGate=new();WorldRays? rays;ConditionalWeakTable<ShotEvents.Shot,WallHit[]> found=new();
 internal NativeVfx Vfx {get;}
 internal long LongestMs {get;}
 internal IReadOnlyCollection<string> Guns=>guns.Keys;
 // ---- the open match
 static readonly object gate=new();static (string Folder,NativeVfx Vfx,WallImpacts? Value)? loaded;static (long Version,WorldRays? Rays,WorldRays? Use)? map;
 // null = nothing prepared, or a table this version cannot read: shots then leave the walls as they are.
 internal static WallImpacts? Current
 {
  get
  {
   if(Environment.GetEnvironmentVariable("MVM_WALL_HITS_OFF")=="1"||!NativeVfx.Available||EffectSets.FolderOf(FileName) is not { } folder)return null;var vfx=NativeVfx.LoadBundled();
   lock(gate)
   {
    if(loaded is { } known&&known.Folder==folder&&ReferenceEquals(known.Vfx,vfx))return known.Value;WallImpacts? made=null;
    try{made=new(folder,vfx);}
    catch(Exception error)when(error is IOException or UnauthorizedAccessException or InvalidDataException or JsonException or KeyNotFoundException or InvalidOperationException or FormatException or ArgumentException)
    {global::System.Diagnostics.Trace.TraceWarning("Prepared wall hits ignored: {0}",error.Message);}
    loaded=(folder,vfx,made);return made;
   }
  }
 }
 // The map the bullets run into; null while the real map of the open match is not the one that is loaded.
 internal static WorldRays? Map
 {
  get
  {
   var (pack,version)=ReplayPacks.ActiveSelection;var now=WorldRays.Current;
   lock(gate)
   {
    if(map is { } known&&known.Version==version&&ReferenceEquals(known.Rays,now))return known.Use;
    var use=now is not null&&ReplayPacks.MapFor(pack) is {Placeholder:false} own&&own.SceneSha256.Equals(now.Identity,StringComparison.OrdinalIgnoreCase)?now:null;
    map=(version,now,use);return use;
   }
  }
 }
 // ---- the table
 internal WallImpacts(string folder,NativeVfx vfx)
 {
  Vfx=vfx;var bytes=File.ReadAllBytes(Path.Combine(folder,FileName));
  if(!EffectSets.Pins(folder)(FileName,Convert.ToHexStringLower(SHA256.HashData(bytes))))throw new InvalidDataException("the table was changed after it was prepared");
  using var doc=JsonDocument.Parse(bytes);var root=doc.RootElement;if(NativeVfx.Text(root,"schema")!=Schema)throw new InvalidDataException("unknown format");
  var curves=new Dictionary<string,(double T,double V,string Mode,double Arrive,double Leave)[]>(StringComparer.Ordinal);
  foreach(var c in root.GetProperty("curves").EnumerateObject())
  {
   var keys=c.Value.GetProperty("Keys").EnumerateArray().Select(k=>(T:NativeVfx.Num(k,"Time"),V:NativeVfx.Num(k,"Value"),Mode:NativeVfx.Text(k,"InterpMode")??"RCIM_Linear",Arrive:NativeVfx.Num(k,"ArriveTangent"),Leave:NativeVfx.Num(k,"LeaveTangent"))).OrderBy(k=>k.T).ToArray();
   if(keys.All(k=>double.IsFinite(k.T+k.V+k.Arrive+k.Leave)))curves[c.Name]=keys;
  }
  var bursts=new Dictionary<string,NativeVfx.ParticleSystemData?>(StringComparer.Ordinal);var classes=new Dictionary<string,Dictionary<string,Look>>(StringComparer.Ordinal);
  foreach(var c in root.GetProperty("classes").EnumerateObject())
  {
   var surfaces=new Dictionary<string,Look>(StringComparer.Ordinal);if(NativeVfx.Field(c.Value,"particles") is not {ValueKind:JsonValueKind.Object} list)continue;
   foreach(var p in list.EnumerateObject())
   {
    if(NativeVfx.Text(p.Value,"particle") is not { } path)continue;if(!bursts.TryGetValue(path,out var burst))bursts[path]=burst=vfx.System(path) is { } system?Burst(system):null;
    if(burst is not null)surfaces[p.Name]=new(burst,NativeVfx.Text(p.Value,"distance_curve") is { } curve&&curves.TryGetValue(curve,out var size)?size:[]);
   }
   if(surfaces.Count>0)classes[c.Name]=surfaces;
  }
  // The effect of a bullet that stops, for the gun's normal shot (a gun's other ways to fire stop alike).
  var bullets=root.GetProperty("bullets");
  foreach(var g in root.GetProperty("guns").EnumerateObject())
  {
   var bullet=NativeVfx.Text(g.Value,"FiringState_GEN_VARIABLE")??g.Value.EnumerateObject().Select(s=>s.Value.GetString()).FirstOrDefault();
   if(bullet is not null&&NativeVfx.Text(NativeVfx.Field(bullets,bullet),"stop") is { } stop&&classes.TryGetValue(stop,out var surfaces))guns[GeneralPovWeapon.SetCode(g.Name)]=surfaces;
  }
  if(guns.Count==0)throw new InvalidDataException("no gun has an effect that can be drawn");
  LongestMs=Math.Min(MostMs,(long)Math.Ceiling(guns.Values.SelectMany(s=>s.Values).SelectMany(l=>l.System.Emitters).Max(e=>e.Delay+Bursts(e).Max(b=>NativeVfx.Num(b,"Time"))+e.MaxLife)*1000));
 }
 // The short bursts of a hit. Left out: helper particles without a look of their own, trails that follow them, and the glowing crack, whose
 // shape is made by a material graph this app does not have.
 static readonly HashSet<string> leftOut=new(StringComparer.Ordinal){"/Engine/EngineMaterials/DefaultParticle","/Game/VFX/Materials/HotCrack_RDF"};
 static JsonElement[] Bursts(NativeVfx.Emitter e)=>NativeVfx.Field(e.Spawn,"BurstList") is {ValueKind:JsonValueKind.Array} list?[..list.EnumerateArray()]:[];
 static NativeVfx.ParticleSystemData? Burst(NativeVfx.ParticleSystemData system)
 {var kept=system.Emitters.Where(e=>e.Kind=="sprite"&&e.Loops==1&&e.MaxLife>0&&double.IsFinite(e.MaxLife)&&e.Material is { } m&&!leftOut.Contains(m)&&Bursts(e).Length>0).ToArray();return kept.Length==0?null:system with{Emitters=kept};}
 // ---- the walls
 // What the words of a map material's name say about it. The family comes first in these names (Sand_M3_CobbleStoneSand is sand), so the
 // first word that says anything counts.
 static readonly Dictionary<string,string> words=new[]
 {
  ("Wood","wood wooden plank timber crate bark"),("Metal","metal steel iron copper bronze rust rusty pipe rainpipe vent corrugated grate antenna"),("Glass","glass window"),("Sand","sand"),("Dirt","dirt soil"),("Mud","mud"),("Gravel","gravel"),
  ("Grass","grass foliage leaf leaves plant tree vegetation hay flower bush ivy"),("Snow","snow"),("Water","water puddle"),("Cloth","cloth fabric rug carpet curtain awning towel pillow sack tarp flag"),("CeramicTile","tile ceramic"),
  ("Concrete","concrete stone brick plaster adobe rock slate marble basalt asphalt cobble cobblestone")
 }.SelectMany(s=>s.Item2.Split(' ').Select(w=>(Word:w,Surface:s.Item1))).ToDictionary(x=>x.Word,x=>x.Surface,StringComparer.Ordinal);
 static readonly HashSet<string> noWall=new(StringComparer.Ordinal){"sky","vista","backdrop","cloud","decal","graffiti"};
 static readonly Regex wordPattern=new("[A-Z]?[a-z]+|[A-Z]+(?![a-z])",RegexOptions.CultureInvariant);
 static IEnumerable<string> Words(string name)
 {foreach(var word in wordPattern.Matches(name).Select(m=>m.Value.ToLowerInvariant())){yield return word;if(word.Length>3&&word[^1]=='s')yield return word[..^1];}}
 // null = the name does not tell.
 internal static string? SurfaceOf(string? material)=>material is null?null:Words(material).Select(w=>words.GetValueOrDefault(w)).FirstOrDefault(s=>s is not null);
 // Whether a bullet stops at it: not at the far backdrop, at a picture on a wall or between the leaves of a cut-out plant.
 internal static bool Stops(string? material,bool cutOut)=>material is null||!Words(material).Any(noWall.Contains)&&!(cutOut&&SurfaceOf(material)=="Grass");
 // Where the bullets of a shot meet the map, found once per shot.
 internal IReadOnlyList<WallHit> Of(ShotEvents.Shot shot,WorldRays world)
 {
  if(GeneralPovWeapon.EquipmentCode(shot.Weapon) is not { } code||!guns.TryGetValue(code,out var surfaces))return [];
  ConditionalWeakTable<ShotEvents.Shot,WallHit[]> known;lock(rayGate){if(!ReferenceEquals(rays,world)){rays=world;found=new();}known=found;}
  return known.GetValue(shot,s=>[..Find(s,surfaces,world)]);
 }
 static IEnumerable<WallHit> Find(ShotEvents.Shot shot,Dictionary<string,Look> surfaces,WorldRays world)
 {
  foreach(var path in ShotEvents.GetPaths(shot))
  {
   if(path.RecordedEndpoint||world.Wall(path.StartCm,path.Direction,RangeCm) is not { } wall)continue;
   // The table's own entry for an unknown surface is a splash of water, so a wall that does not tell is taken for stone.
   var surface=SurfaceOf(wall.Material) is { } said&&surfaces.ContainsKey(said)?said:Usual;
   if(surfaces.TryGetValue(surface,out var look))yield return new(path.Projectile,path.StartCm+path.Direction*wall.Distance,wall.Normal,surface,look);
  }
 }
}
internal static partial class NativeVfxScene
{
 // The hits of the recorded shots on the walls of the map at this moment (WallImpacts), farthest first.
 internal static IReadOnlyList<Part> WallHits(ReplayFrame frame)=>WallImpacts.Map is { } world&&WallImpacts.Current is { } looks?WallHits(frame,looks,world,frame.Shots(ShotEvents.LoadBundled()).All):[];
 internal static IReadOnlyList<Part> WallHits(ReplayFrame frame,WallImpacts looks,WorldRays world,IReadOnlyList<ShotEvents.Shot> shots)
 {
  var parts=new List<Part>();var t=frame.TimeMs;var view=View.Of(frame.Camera);activeVfxView=view;activeBundle=looks.Vfx;using var auditOff=NativeVfx.CacheAuditOff();using var particleScope=BeginParticleSamples(frame,looks.Vfx);
  foreach(var shot in shots)
  {
   if(shot.TimeMs>t)break;if(t-shot.TimeMs>=looks.LongestMs)continue;
   foreach(var hit in looks.Of(shot,world))
   {
    var at=Ue(hit.At);var size=NativeVfx.EvalCurve(hit.Look.Size,(view.Eye-at).Length,1);var place=Trs((Vector3D)at,Rotator(Ue(hit.Normal)),new(size,size,size));
    AddSystem(parts,looks.Vfx,hit.Look.System,new(_=>place,(t-shot.TimeMs)/1000d,double.PositiveInfinity,unchecked(shot.EffectId*31+hit.Projectile),"Shot on a wall",fixedTransform:true),view,false);
   }
  }
  return Sorted(parts);
 }
 // Two sorted lists of world parts as one.
 internal static IReadOnlyList<Part> Joined(IReadOnlyList<Part> a,IReadOnlyList<Part> b)=>b.Count==0?a:a.Count==0?b:Sorted([..a,..b]);
}
