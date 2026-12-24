using System.IO;
using System.Runtime.CompilerServices;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Media.Media3D;
namespace ValorantMvm;

// What a recorded shot does where it meets a wall of the map: the dust, chips and sparks and the mark of the game's own hit effects
// (impacts/world-impacts.json of the prepared effects). Recorded: the shot, its time, its start and the direction of every bullet. The game's
// own: which effect a gun has on which surface and how it grows with the distance to the viewer. Guessed: the wall is the first solid thing
// of the map model in the bullet's way; the map model does not carry the game's surface, so it is read from the name of the wall's
// material; whether a bullet went on through the wall is not recorded, so every hit is one that stops there. Bullets recorded as having hit
// somebody are left out (their own effect is drawn there). The marks have the game's own picture, size and life; they lie on the wall as a
// thin sheet, turned at random like in the game, and end where the wall does. Their size follows the way the bullet flew.
// MVM_WALL_HITS_OFF=1 draws none, MVM_WALL_MARKS_OFF=1 no marks.
internal sealed class WallImpacts
{
 internal const string Schema="mvm-world-impacts-1",FileName="impacts/world-impacts.json",Usual="Concrete";
 internal const double RangeCm=15000;const long MostMs=3000;
 // Size: the effect's scale over the distance to the viewer (cm); empty = always 1.
 internal sealed record Look(NativeVfx.ParticleSystemData System,(double T,double V,string Mode,double Arrive,double Leave)[] Size);
 // Print: the mark it leaves, laid on the wall when it is first looked at; null = none. FlownCm: the way of the bullet, which sets the mark's size.
 internal sealed record WallHit(int Projectile,Point3D At,Vector3D Normal,string Surface,Look Look,double FlownCm,Mark? Mark=null,Lazy<Print?>? Print=null);
 // The mark a hit leaves (a decal in the game): its pictures, half its side at size 1, how long it stays and fades at the end.
 internal sealed record Mark(NativeVfx.Surface[] Surfaces,double HalfCm,double LifeMs,double FadeMs,double TurnBase,double TurnRange,(double T,double V,string Mode,double Arrive,double Leave)[] Size)
 {internal double HalfAt(double flown)=>HalfCm*NativeVfx.EvalCurve(Size,flown,1);}
 // One mark on its wall: the sheet around the hit, in the game's axes.
 internal sealed record Print(Mark Mark,NativeVfx.Surface Surface,NativeVfx.MeshSection Sheet);
 readonly Dictionary<string,Dictionary<string,Look>> guns=new(StringComparer.Ordinal);readonly Dictionary<string,Dictionary<string,Mark>> gunMarks=new(StringComparer.Ordinal);
 readonly object rayGate=new();WorldRays? rays;ConditionalWeakTable<ShotEvents.Shot,WallHit[]> found=new();
 internal NativeVfx Vfx {get;}
 internal long LongestMs {get;}
 // How long the longest mark stays; 0 = the set has none this app can draw.
 internal long MarksMs {get;}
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
  // Only the marks of the classes a bullet stops with are read; a picture that cannot be read is no mark.
  var pictures=new Dictionary<string,NativeVfx.Surface?>(StringComparer.Ordinal);var classMarks=new Dictionary<string,Dictionary<string,Mark>>(StringComparer.Ordinal);
  NativeVfx.Surface? PictureOf(string material)
  {
   if(pictures.TryGetValue(material,out var known))return known;NativeVfx.Surface? made=null;
   try{made=vfx.MarkSurface(material);}catch(Exception error)when(error is IOException or UnauthorizedAccessException or InvalidDataException or NotSupportedException or FormatException or InvalidOperationException){global::System.Diagnostics.Trace.TraceWarning("A mark on walls is left out: {0}",error.Message);}
   return pictures[material]=made;
  }
  Dictionary<string,Mark> MarksOf(string type)
  {
   if(classMarks.TryGetValue(type,out var known))return known;var marks=classMarks[type]=new(StringComparer.Ordinal);
   if(Environment.GetEnvironmentVariable("MVM_WALL_MARKS_OFF")=="1"||NativeVfx.Field(NativeVfx.Field(root.GetProperty("classes"),type),"marks") is not {ValueKind:JsonValueKind.Object} list)return marks;
   foreach(var m in list.EnumerateObject())
   {
    var half=NativeVfx.Num(m.Value,"DecalSize");var life=NativeVfx.Num(m.Value,"LifeSpan");var fade=NativeVfx.Num(m.Value,"FadeOutTime");
    if(half is not (>0 and <=200)||life is not (>0 and <=60)||!double.IsFinite(fade)||NativeVfx.Field(m.Value,"materials") is not {ValueKind:JsonValueKind.Array} materials)continue;
    NativeVfx.Surface[] found=[..materials.EnumerateArray().Where(p=>p.ValueKind==JsonValueKind.String).Select(p=>PictureOf(p.GetString()!)).OfType<NativeVfx.Surface>()];
    if(found.Length>0)marks[m.Name]=new(found,half,life*1000,Math.Clamp(fade,0,life)*1000,NativeVfx.Num(m.Value,"RandomRotationAngleBase"),NativeVfx.Num(m.Value,"RandomRotationAngleRange"),NativeVfx.Text(m.Value,"distance_curve") is { } curve&&curves.TryGetValue(curve,out var size)?size:[]);
   }
   return marks;
  }
  // The effect of a bullet that stops, for the gun's normal shot (a gun's other ways to fire stop alike).
  var bullets=root.GetProperty("bullets");
  foreach(var g in root.GetProperty("guns").EnumerateObject())
  {
   var bullet=NativeVfx.Text(g.Value,"FiringState_GEN_VARIABLE")??g.Value.EnumerateObject().Select(s=>s.Value.GetString()).FirstOrDefault();
   if(bullet is null||NativeVfx.Text(NativeVfx.Field(bullets,bullet),"stop") is not { } stop||!classes.TryGetValue(stop,out var surfaces))continue;
   guns[GeneralPovWeapon.SetCode(g.Name)]=surfaces;if(MarksOf(stop) is {Count:>0} marks)gunMarks[GeneralPovWeapon.SetCode(g.Name)]=marks;
  }
  if(guns.Count==0)throw new InvalidDataException("no gun has an effect that can be drawn");
  LongestMs=Math.Min(MostMs,(long)Math.Ceiling(guns.Values.SelectMany(s=>s.Values).SelectMany(l=>l.System.Emitters).Max(e=>e.Delay+Bursts(e).Max(b=>NativeVfx.Num(b,"Time"))+e.MaxLife)*1000));
  MarksMs=(long)Math.Ceiling(gunMarks.Values.SelectMany(m=>m.Values).Select(m=>m.LifeMs).DefaultIfEmpty(0).Max());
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
 // standing: what else stood in a bullet's way at the time, a door or a wall that breaks (MatchMapObjects.InTheWay).
 internal IReadOnlyList<WallHit> Of(ShotEvents.Shot shot,WorldRays world,Standing? standing=null)
 {
  if(GeneralPovWeapon.EquipmentCode(shot.Weapon) is not { } code||!guns.TryGetValue(code,out var surfaces))return [];
  ConditionalWeakTable<ShotEvents.Shot,WallHit[]> known;lock(rayGate){if(!ReferenceEquals(rays,world)){rays=world;found=new();}known=found;}
  return known.GetValue(shot,s=>[..Find(s,surfaces,gunMarks.GetValueOrDefault(code),world,standing)]);
 }
 internal delegate (double Distance,Vector3D Normal)? Standing(double time,Point3D from,Vector3D way,double range);
 static IEnumerable<WallHit> Find(ShotEvents.Shot shot,Dictionary<string,Look> surfaces,Dictionary<string,Mark>? marks,WorldRays world,Standing? standing)
 {
  foreach(var path in ShotEvents.GetPaths(shot))
  {
   if(path.RecordedEndpoint)continue;var first=world.Wall(path.StartCm,path.Direction,RangeCm);
   // A door or a wall that breaks does not tell what it is made of, so it is taken for stone. It gets no mark: it moves or falls apart.
   if(standing?.Invoke(shot.TimeMs,path.StartCm,path.Direction,first?.Distance??RangeCm) is { } thing)
   {if(surfaces.TryGetValue(Usual,out var plain))yield return new(path.Projectile,path.StartCm+path.Direction*thing.Distance,thing.Normal,Usual,plain,thing.Distance);continue;}
   if(first is not { } wall)continue;
   // The table's own entry for an unknown surface is a splash of water, so a wall that does not tell is taken for stone.
   var surface=SurfaceOf(wall.Material) is { } said&&surfaces.ContainsKey(said)?said:Usual;
   if(!surfaces.TryGetValue(surface,out var look))continue;var at=path.StartCm+path.Direction*wall.Distance;var mark=marks?.GetValueOrDefault(surface);var seed=unchecked(shot.EffectId*31+path.Projectile);
   yield return new(path.Projectile,at,wall.Normal,surface,look,wall.Distance,mark,mark is null?null:new(()=>Lay(mark,world,at,wall.Normal,wall.Distance,seed)));
  }
 }
 // The sheet of a mark, in cells: a cell is there where the wall is within a centimetre of the hit's own plane at all its corners (the game
 // prints no deeper), so no mark hangs over an edge.
 const int Cells=4;const double Deep=1;
 static Print? Lay(Mark mark,WorldRays world,Point3D at,Vector3D normal,double flown,int seed)
 {
  var half=mark.HalfAt(flown);if(half is not (>0 and <=400))return null;var random=new Random(seed);var turn=(mark.TurnBase+mark.TurnRange*random.NextDouble())*Math.PI/180;
  var side=Vector3D.CrossProduct(normal,Math.Abs(normal.Z)<.9?new Vector3D(0,0,1):new Vector3D(1,0,0));side.Normalize();var up=Vector3D.CrossProduct(normal,side);var across=side*Math.Cos(turn)+up*Math.Sin(turn);var along=up*Math.Cos(turn)-side*Math.Sin(turn);
  var near=world.Region(at,half*1.5+2*Deep);const int row=Cells+1;var positions=new Point3D[row*row];var there=new bool[row*row];var uvs=new System.Windows.Point[row*row];var normals=new Vector3D[row*row];
  for(var i=0;i<positions.Length;i++)
  {
   double u=(double)(i%row)/Cells,v=(double)(i/row)/Cells;var offset=across*((u*2-1)*half)+along*((v*2-1)*half);uvs[i]=new(u,v);normals[i]=new(normal.X,-normal.Y,normal.Z);
   if(near.Wall(at+offset+normal*(2*Deep),-normal,3*Deep) is { } hit&&hit.Distance>=Deep){there[i]=true;offset+=normal*(2*Deep-hit.Distance);}positions[i]=new(offset.X,-offset.Y,offset.Z);
  }
  var indices=new List<int>();
  for(var y=0;y<Cells;y++)for(var x=0;x<Cells;x++){var a=y*row+x;if(there[a]&&there[a+1]&&there[a+row]&&there[a+row+1])indices.AddRange([a,a+1,a+row+1,a,a+row+1,a+row]);}
  return indices.Count==0?null:new(mark,mark.Surfaces[random.Next(mark.Surfaces.Length)],new(positions,normals,uvs,[..indices],0));
 }
}
// The picture of a mark. Most marks multiply the wall by twice their picture (BLEND_Modulate2x, grey = unchanged). What such a picture darkens
// is the same as black over the wall at an opacity of 1 - 2 x picture; what it brightens (scratched paint) cannot be drawn that way and is
// left out. Contrast, Dark Minimum and Light_Maximum are the material's own values; that they work on the picture in this order is read from
// their names. The other marks are plain see-through pictures.
internal sealed partial class NativeVfx
{
 static readonly string[] markPictures=["Decal_Texture","Emissive_Base","Texture"];
 internal Surface? MarkSurface(string? material)
 {
  if(material is null||!materials.TryGetValue(material,out var m)||Text(m,"blend") is not { } blend)return null;
  if(!blend.EndsWith("BLEND_Modulate2x",StringComparison.Ordinal))return blend.Contains("BLEND_Translucent",StringComparison.Ordinal)&&SurfaceFor(material) is {Additive:false,Opaque:false} plain?plain:null;
  var named=Field(m,"texture_params");if(markPictures.FirstOrDefault(n=>Text(Field(named,n),"file") is not null) is not { } name)return null;var picture=Field(named,name);var file=Text(picture,"file")!;
  using var stream=OpenTexture(pinnedAssets is null?LegacyAssetPath(file,"texture"):TextureFile(file));var bitmap=new FormatConvertedBitmap(BitmapDecoder.Create(stream,BitmapCreateOptions.PreservePixelFormat,BitmapCacheOption.OnLoad).Frames[0],PixelFormats.Bgra32,null,0);
  var w=bitmap.PixelWidth;var h=bitmap.PixelHeight;if(w>4096||h>4096)throw new InvalidDataException("Native VFX texture exceeds bounded decode.");var px=new byte[w*h*4];bitmap.CopyPixels(px,w*4,0);
  var contrast=Scalar(m,"Contrast")??0;var least=Math.Clamp(Scalar(m,"Dark Minimum")??0,0,1);var most=Math.Clamp(Scalar(m,"Light_Maximum")??1,least,1);var curved=Bool(picture,"srgb");var any=false;
  for(var i=0;i<px.Length;i+=4)
  {
   var grey=(px[i]+px[i+1]+px[i+2])/765d;if(curved)grey=grey<=.04045?grey/12.92:Math.Pow((grey+.055)/1.055,2.4);
   grey=Math.Clamp(Math.Clamp(grey*(1+2*contrast)-contrast,0,1),least,most);px[i]=px[i+1]=px[i+2]=0;px[i+3]=(byte)Math.Round(255*Math.Max(0,1-2*grey));any|=px[i+3]>12;
  }
  return any?new(file+"+mark",material,"EBlendMode::BLEND_Translucent","EMaterialShadingModel::MSM_Unlit",w,h,px,0,1,new(1,1,1),false,name){PinnedTexture=pinnedAssets is not null}:null;
 }
}
internal static partial class NativeVfxScene
{
 // The hits of the recorded shots on the walls of the map at this moment (WallImpacts), farthest first. all = also the marks the camera does
 // not see, which a traced picture can show in a reflection.
 internal static IReadOnlyList<Part> WallHits(ReplayFrame frame,bool all=false)=>WallImpacts.Map is { } world&&WallImpacts.Current is { } looks?WallHits(frame,looks,world,frame.Shots(ShotEvents.LoadBundled()).All,all,RoundStart(MatchData.LoadBundled().Rounds,frame.TimeMs),Standing()):[];
 static WallImpacts.Standing? Standing()=>MapObjectAssets.Shared(ReplayPacks.MapFor(ReplayPacks.Active)) is {Count:>0} assets?(time,from,way,range)=>MatchMapObjects.LoadBundled().InTheWay(time,assets,from,way,range):null;
 // A new round begins with clean walls (assumed: the replay does not say when the game takes the marks away).
 internal static long RoundStart(IReadOnlyList<MatchRound> rounds,long time){var start=0L;foreach(var round in rounds)if(round.StartMs<=time)start=Math.Max(start,round.StartMs);return start;}
 internal static IReadOnlyList<Part> WallHits(ReplayFrame frame,WallImpacts looks,WorldRays world,IReadOnlyList<ShotEvents.Shot> shots,bool all=false,long since=0,WallImpacts.Standing? standing=null)
 {
  var parts=new List<Part>();var marks=new List<(WallImpacts.Print Print,Vector3D At,Vector3D Normal,double Alpha)>();var t=frame.TimeMs;var view=View.Of(frame.Camera);activeVfxView=view;activeBundle=looks.Vfx;using var auditOff=NativeVfx.CacheAuditOff();using var particleScope=BeginParticleSamples(frame,looks.Vfx);
  foreach(var shot in shots)
  {
   if(shot.TimeMs>t)break;if(shot.TimeMs<since)continue;var age=t-shot.TimeMs;if(age>=Math.Max(looks.LongestMs,looks.MarksMs))continue;
   foreach(var hit in looks.Of(shot,world,standing))
   {
    var at=Ue(hit.At);
    if(hit.Mark is { } mark&&age<mark.LifeMs&&(all||MarkSeen(view,at,mark.HalfAt(hit.FlownCm)*1.5,frame.Camera.Fov))&&hit.Print?.Value is { } print)marks.Add((print,(Vector3D)at,Ue(hit.Normal),mark.FadeMs>0?Math.Min(1,(mark.LifeMs-age)/mark.FadeMs):1));
    if(age>=looks.LongestMs)continue;var size=NativeVfx.EvalCurve(hit.Look.Size,(view.Eye-at).Length,1);var place=Trs((Vector3D)at,Rotator(Ue(hit.Normal)),new(size,size,size));
    AddSystem(parts,looks.Vfx,hit.Look.System,new(_=>place,age/1000d,double.PositiveInfinity,unchecked(shot.EffectId*31+hit.Projectile),"Shot on a wall",fixedTransform:true),view,false);
   }
  }
  AddMarks(parts,marks,view.Eye);return Sorted(parts);
 }
 // Not behind the camera, and larger than half a pixel of a picture 3840 wide.
 internal static bool MarkSeen(View view,Point3D at,double radius,double fov)
 {var to=at-view.Eye;return Vector3D.DotProduct(to,view.Forward)>-radius&&radius*2>to.Length*Math.Tan(fov*Math.PI/360)/3840;}
 // All marks of one picture and strength are one part, the farthest first. They lie on solid walls, so whatever is see-through is drawn over
 // them: they come before everything else.
 const double MarkDepth=1e9;
 static void AddMarks(List<Part> parts,List<(WallImpacts.Print Print,Vector3D At,Vector3D Normal,double Alpha)> marks,Point3D eye)
 {
  foreach(var group in marks.GroupBy(m=>(m.Print.Surface,m.Alpha)))
  {
   var surface=group.Key.Surface;var list=group.OrderByDescending(m=>((Point3D)m.At-eye).LengthSquared).ToArray();var v=new float[list.Sum(m=>m.Print.Sheet.Positions.Length)*12];var indices=new int[list.Sum(m=>m.Print.Sheet.Indices.Length)];int first=0,next=0;
   foreach(var mark in list)
   {
    // A little off the wall, more so far away, where the depth of a picture is coarse.
    var sheet=mark.Print.Sheet;var place=mark.At+mark.Normal*Math.Max(.3,((Point3D)mark.At-eye).Length*.0007);
    for(var i=0;i<sheet.Positions.Length;i++)
    {
     var p=sheet.Positions[i]+place;var n=sheet.Normals[i];var uv=sheet.Uvs[i];var k=(first+i)*12;
     v[k]=(float)p.X;v[k+1]=(float)p.Y;v[k+2]=(float)p.Z;v[k+3]=(float)n.X;v[k+4]=(float)n.Y;v[k+5]=(float)n.Z;v[k+6]=v[k+8]=(float)uv.X;v[k+7]=v[k+9]=(float)uv.Y;v[k+11]=-1;
    }
    foreach(var i in sheet.Indices)indices[next++]=first+i;first+=sheet.Positions.Length;
   }
   parts.Add(new(Native(v),indices,surface,new((float)(surface.Emissive*surface.Tint.X),(float)(surface.Emissive*surface.Tint.Y),(float)(surface.Emissive*surface.Tint.Z)),(float)Math.Clamp(group.Key.Alpha*surface.Opacity,0,1),surface.Additive,false,"wall_mark","Shot on a wall / mark",MarkDepth));
  }
 }
 // Two sorted lists of world parts as one.
 internal static IReadOnlyList<Part> Joined(IReadOnlyList<Part> a,IReadOnlyList<Part> b)=>b.Count==0?a:a.Count==0?b:Sorted([..a,..b]);
}
