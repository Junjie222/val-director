using System.Text.Json;
namespace ValorantMvm;

// Authored presentation, separate from the replay's carried-weapon observations.
sealed record CineSkinOverride(int Player,string Weapon,string CosmeticKey);
sealed record CinematicSkin(string Key,string Weapon,string Name,string Level,string Chroma,bool ThirdPerson=false)
{
 public string Variant=>Level+" · "+Chroma;
 public override string ToString()=>Name;
}
static class CinematicSkins
{
 internal static void Validate(IReadOnlyList<CineSkinOverride>? selections)
 {
  if(selections is null)return;
  if(selections.Count>64*32)throw new InvalidDataException("Too many weapon skin choices in the project.");
  var seen=new HashSet<(int,string)>();
  foreach(var s in selections)
   if(s is null||s.Player is <0 or >63||s.Weapon is null||GeneralPovWeapon.EquipmentCode(s.Weapon)!=s.Weapon||s.CosmeticKey is null||s.CosmeticKey.Length is <1 or >128||s.CosmeticKey.Any(c=>!char.IsAsciiLetterOrDigit(c)&&c is not '_' and not '-')||!seen.Add((s.Player,s.Weapon)))
    throw new InvalidDataException("Weapon skin choices must have a valid player, weapon and skin, with one choice per player and weapon.");
 }
 internal static List<CineSkinOverride>? Set(IReadOnlyList<CineSkinOverride>? selections,int player,string weapon,string? key)
 {
  var next=selections?.Where(s=>s.Player!=player||s.Weapon!=weapon).ToList()??[];
  if(key is not null)next.Add(new(player,weapon,key));Validate(next);
  return next.Count==0?null:next.OrderBy(s=>s.Player).ThenBy(s=>s.Weapon,StringComparer.Ordinal).ToList();
 }
 // A saved choice counts only while the catalog still offers that key for that weapon class.
 internal static string? Resolve(IReadOnlyList<CineSkinOverride>? selections,int player,string weapon,IReadOnlyList<CinematicSkin>? catalog=null)
 {
  if(selections?.FirstOrDefault(s=>s.Player==player&&s.Weapon==weapon) is not { } selected)return null;
  return(catalog??CinematicSkinCatalog.All).Any(s=>s.Key==selected.CosmeticKey&&s.Weapon==weapon)?selected.CosmeticKey:null;
 }
 internal static ReplayFrame Apply(ReplayFrame frame,int player,IReadOnlyList<CineSkinOverride>? selections,IReadOnlyList<CinematicSkin>? catalog=null)
 {
  string? key=null;
  if(frame.Pov!=PovKind.None&&(GeneralPovWeapon.EquipmentCode(frame.Equipment)??(frame.Equipment=="MeleeOni2V3"?"Melee":null)) is { } weapon)key=Resolve(selections,player,weapon,catalog);
  // The original recorder has a special pre-baked sword clip. Only an explicit replacement switches it to the general knife rig.
  if(key is not null&&frame.Equipment=="MeleeOni2V3")return frame with{AuthoredCosmeticKey=key,Equipment="Melee"};
  return frame.AuthoredCosmeticKey==key?frame:frame with{AuthoredCosmeticKey=key};
 }
 internal static string WeaponName(string code)=>code switch
 {
  "AK"=>"Vandal","Carbine"=>"Phantom","BasePistol"=>"Classic","Compact"=>"Bandit","Burst"=>"Bulldog","BattleRifle"=>"Warden","LMG"=>"Ares","HMG"=>"Odin","DoubleSniper"=>"Outlaw","AutoPistol"=>"Frenzy","Vector"=>"Stinger","PumpShotgun"=>"Bucky","AutoShotgun"=>"Judge","DMR"=>"Guardian","Luger"=>"Ghost","Revolver"=>"Sheriff","Slim"=>"Shorty","Boltsniper"=>"Operator","Leversniper"=>"Marshal","MP5"=>"Spectre","Melee"=>"Knife",_=>code
 };
}

// Catalog entries describe verified local assets, never arbitrary paths from a project file.
static class CinematicSkinCatalog
{
 internal static string CustomDirectory=>Path.Combine(AppContext.BaseDirectory,"source-custom-cosmetics");
 internal sealed record Pack(string Directory,JsonElement Manifest,JsonElement? Clips);
 static readonly Lazy<Pack?> custom=new(ReadCustom,true);
 internal static Pack? CustomPack=>custom.Value;
 static readonly Lazy<IReadOnlyList<CinematicSkin>> all=new(Load,true);
 internal static IReadOnlyList<CinematicSkin> All=>all.Value;
 internal static string? LoadFailure {get;private set;}
 static Pack? ReadCustom()
 {
  var path=Path.Combine(CustomDirectory,"pack.json");if(!File.Exists(path))return null;
  try
  {
   var bytes=File.ReadAllBytes(path);if(bytes.Length>65536)throw new InvalidDataException("Custom skin pack descriptor is too large.");using var d=JsonDocument.Parse(bytes);var r=d.RootElement;
   if(r.GetProperty("schema").GetString()!="mvm-cinematic-skin-pack-1")throw new InvalidDataException("Unsupported custom skin pack.");
   var manifest=r.GetProperty("manifest").Clone();_=ReadPinned(CustomDirectory,manifest);
   JsonElement? clips=r.TryGetProperty("clips",out var c)?c.Clone():null;if(clips is { } clip)_=ReadPinned(CustomDirectory,clip);
   return new(CustomDirectory,manifest,clips);
  }
  catch(Exception e)when(e is IOException or InvalidDataException or JsonException or KeyNotFoundException or InvalidOperationException or ArgumentException){LoadFailure="Additional skins unavailable: "+e.Message;return null;}
 }
 internal static byte[] ReadPinned(string directory,JsonElement descriptor,int maxBytes=32<<20)
 {
  var name=descriptor.GetProperty("file").GetString()??throw new InvalidDataException("Skin asset path is missing.");var path=Path.GetFullPath(Path.Combine(directory,name));
  if(Path.IsPathRooted(name)||!path.StartsWith(Path.GetFullPath(directory)+Path.DirectorySeparatorChar,StringComparison.OrdinalIgnoreCase))throw new InvalidDataException("Skin asset is outside its pack.");
  return ActorFixtureCatalog.ReadVerified(path,descriptor.GetProperty("sha256").GetString()!,maxBytes);
 }
 static IReadOnlyList<CinematicSkin> Load()
 {
  var result=new List<CinematicSkin>();var primary=Path.Combine(CosmeticData.DataDirectory,"cosmetic-manifest.json");
  if(File.Exists(primary))Read(ActorFixtureCatalog.ReadVerified(primary,PresentationBindings.CosmeticManifestSha256,16<<20),result);
  if(CustomPack is { } pack)Read(ReadPinned(pack.Directory,pack.Manifest),result);
  return result.OrderBy(s=>CinematicSkins.WeaponName(s.Weapon),StringComparer.OrdinalIgnoreCase).ThenBy(s=>s.Name,StringComparer.OrdinalIgnoreCase).ThenBy(s=>s.Variant,StringComparer.OrdinalIgnoreCase).ToArray();
 }
 static void Read(byte[] bytes,List<CinematicSkin> result)
 {
  using var doc=JsonDocument.Parse(bytes);var root=doc.RootElement;if(root.GetProperty("schema").GetString()!="mvm-cosmetic-rigs-1")throw new InvalidDataException("Unsupported skin catalog.");
  foreach(var row in root.GetProperty("variants").EnumerateArray())
  {
   if(!row.TryGetProperty("rig",out var rig)||rig.ValueKind!=JsonValueKind.Object||row.TryGetProperty("render_geometry",out var visible)&&visible.ValueKind==JsonValueKind.False)continue;
   var key=row.GetProperty("key").GetString()!;var weapon=row.GetProperty("weapon_code").GetString()!;if(GeneralPovWeapon.EquipmentCode(weapon)!=weapon||result.Any(s=>s.Key==key))continue;
   var tuple=row.GetProperty("source_tuple");var skin=tuple.GetProperty("skin").GetString()!.Split('/');var level=tuple.GetProperty("level").GetString()!.Split('/')[^1];var start=level.LastIndexOf("_Lv",StringComparison.Ordinal);var end=level.LastIndexOf("_PrimaryAsset",StringComparison.Ordinal);
   var levelLabel=start>=0&&end>start?"Level "+level[(start+3)..end]:"Default level";
   var chroma=tuple.GetProperty("chroma").GetString()!.Split('/')[^2];var name=row.TryGetProperty("display_name",out var label)?label.GetString()!:CinematicSkinNames.Values.GetValueOrDefault(key,skin[^2]);
   // Same test as PovRigAnimation.ThirdPersonCosmetic: a held third-person model exists only for these rows.
   var third=row.TryGetProperty("third_person",out var held)&&held.ValueKind==JsonValueKind.Object&&held.TryGetProperty("rig",out _);
   result.Add(new(key,weapon,name,levelLabel,chroma=="Standard"?"Default variant":chroma,third));
  }
 }
}
