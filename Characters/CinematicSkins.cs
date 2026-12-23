using System.Text.Json;
namespace ValorantMvm;

// Authored presentation, separate from the replay's carried-weapon observations.
sealed record CineSkinOverride(int Player,string Weapon,string CosmeticKey);
sealed record CinematicSkin(string Key,string Weapon,string Name,string Level,string Chroma,bool ThirdPerson=false)
{
 internal (string Skin,string Level,string Chroma)? NativeMeleeTuple {get;init;}
 public string Variant=>Level+" · "+Chroma;
 public override string ToString()=>Name;
}
static class CinematicSkins
{
 static bool ValidKey(string weapon,string key)
 {
  if(weapon=="Melee"&&key.StartsWith("melee:",StringComparison.Ordinal))
   return key.Length is >=22 and <=38 && key[6..].All(char.IsAsciiHexDigit);
  return key.All(c=>char.IsAsciiLetterOrDigit(c)||c is '_' or '-');
 }
 internal static void Validate(IReadOnlyList<CineSkinOverride>? selections)
 {
  if(selections is null)return;
  if(selections.Count>64*32)throw new InvalidDataException("Too many weapon skin choices in the project.");
  var seen=new HashSet<(int,string)>();
  foreach(var s in selections)
   if(s is null||s.Player is <0 or >63||s.Weapon is null||GeneralPovWeapon.EquipmentCode(s.Weapon)!=s.Weapon||s.CosmeticKey is null||s.CosmeticKey.Length is <1 or >128||!ValidKey(s.Weapon,s.CosmeticKey)||!seen.Add((s.Player,s.Weapon)))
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
  if(catalog is null||CinematicSkinCatalog.IsActive(catalog))return CinematicSkinCatalog.ResolveKey(weapon,selected.CosmeticKey);
  return catalog.Any(s=>s.Key==selected.CosmeticKey&&s.Weapon==weapon)?selected.CosmeticKey:null;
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
  "AK"=>"Vandal","Carbine"=>"Phantom","BasePistol"=>"Classic","Compact"=>"Bandit","Burst"=>"Bulldog","BattleRifle"=>"Warden","LMG"=>"Ares","HMG"=>"Odin","DoubleSniper"=>"Outlaw","AutoPistol"=>"Frenzy","Vector"=>"Stinger",HavenChamber.Headhunter=>"Headhunter",HavenChamber.TourDeForce=>"Tour de Force","PumpShotgun"=>"Bucky","AutoShotgun"=>"Judge","DMR"=>"Guardian","Luger"=>"Ghost","Revolver"=>"Sheriff","Slim"=>"Shorty","Boltsniper"=>"Operator","Leversniper"=>"Marshal","MP5"=>"Spectre","Melee"=>"Knife",_=>code
 };
}

// Catalog entries describe verified local assets, never arbitrary paths from a project file.
static class CinematicSkinCatalog
{
 internal static string CustomDirectory=>Path.Combine(AppContext.BaseDirectory,"source-custom-cosmetics");
 internal sealed record Pack(string Directory,JsonElement Manifest,JsonElement? Clips);
 static readonly Lazy<Pack?> custom=new(ReadCustom,true);
 internal static Pack? CustomPack=>custom.Value;
 internal sealed record Index(IReadOnlyList<CinematicSkin> Rows,Dictionary<string,CinematicSkin> ByKey,Dictionary<string,string> Aliases,Dictionary<string,string> ThirdPersonFallbacks);
 // Read once, and again after skins were prepared on this PC.
 static Lazy<Index> index=new(Load,true);
 internal static void Rediscover()=>Volatile.Write(ref index,new(Load,true));
 internal static IReadOnlyList<CinematicSkin> All=>index.Value.Rows;
 internal static bool IsActive(IReadOnlyList<CinematicSkin> catalog)=>index is {IsValueCreated:true} read&&ReferenceEquals(read.Value.Rows,catalog);
 internal static string? CanonicalKey(string? key)=>key is null?null:index.Value.Aliases.GetValueOrDefault(key,key);
 internal static string? ResolveKey(string weapon,string key)
 {
  var resolved=weapon=="Melee"?CanonicalKey(key)!:key;
  return index.Value.ByKey.TryGetValue(resolved,out var item)&&item.Weapon==weapon?resolved:null;
 }
 internal static string? ThirdPersonFallback(string key)=>index.Value.ThirdPersonFallbacks.GetValueOrDefault(key);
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
 static (string Skin,string Level,string Chroma)? NativeIdentity(JsonElement entry)
 {
  if(!entry.TryGetProperty("source_tuple",out var tuple)||tuple.ValueKind!=JsonValueKind.Object)return null;
  string? Asset(string name)=>tuple.TryGetProperty(name,out var value)&&value.ValueKind==JsonValueKind.String&&value.GetString() is {} s&&
   s.StartsWith("/Game/Equippables/Melee/",StringComparison.OrdinalIgnoreCase)?s.ToUpperInvariant():null;
  return Asset("skin") is {} skin&&Asset("level") is {} level&&Asset("chroma") is {} chroma?(skin,level,chroma):null;
 }
 static string? Label(JsonElement entry,string key)=>entry.TryGetProperty(key,out var v)&&v.ValueKind==JsonValueKind.String&&
  v.GetString() is {Length:>0 and <=160} text&&!string.IsNullOrWhiteSpace(text)&&!text.Any(char.IsControl)?text.Trim():null;
 static (string Level,string Chroma) VariantLabels(JsonElement entry)
 {
  if(!entry.TryGetProperty("source_tuple",out var tuple)||tuple.ValueKind!=JsonValueKind.Object)return ("Prepared level",Label(entry,"chroma_name")??"Recorded variant");
  var level=tuple.TryGetProperty("level",out var l)&&l.ValueKind==JsonValueKind.String?l.GetString()?.Split('/')[^1]:null;
  var upgrade=System.Text.RegularExpressions.Regex.Match(level??"","_Lv([0-9]+)_PrimaryAsset$",System.Text.RegularExpressions.RegexOptions.IgnoreCase);
  var path=tuple.TryGetProperty("chroma",out var c)&&c.ValueKind==JsonValueKind.String?c.GetString()?.Split('/'):null;
  var code=path is {Length:>=2}?path[^2]:null;
  var chroma=Label(entry,"chroma_name")??(code?.Equals("Standard",StringComparison.OrdinalIgnoreCase)==true?"Default variant":code??"Recorded variant");
  return (upgrade.Success?"Level "+upgrade.Groups[1].Value:"Prepared level",chroma);
 }
 internal static Index IndexRows(List<CinematicSkin> rows)
 {
  var aliases=new Dictionary<string,string>(StringComparer.Ordinal);
  var fallback=new Dictionary<string,string>(StringComparer.Ordinal);
  var visible=rows.ToDictionary(s=>s.Key,StringComparer.Ordinal);
  foreach(var family in rows.Where(s=>s.Weapon=="Melee"&&s.NativeMeleeTuple.HasValue).GroupBy(s=>s.NativeMeleeTuple))
  {
   var best=family.Where(s=>s.Key.StartsWith("melee:",StringComparison.Ordinal)).OrderByDescending(s=>s.ThirdPerson).FirstOrDefault();
   if(best is null)continue;
   if(!best.ThirdPerson&&family.FirstOrDefault(s=>s.ThirdPerson) is {} original)
   {fallback[best.Key]=original.Key;visible[best.Key]=best with{ThirdPerson=true};}
   foreach(var copy in family.Where(s=>s.Key!=best.Key)){aliases[copy.Key]=best.Key;visible.Remove(copy.Key);}
  }
  foreach(var local in rows.Where(s=>s.Key.StartsWith("melee:",StringComparison.Ordinal)))
  {
   var raw=local.Key[6..];
   // Preserve a prior raw ID that already names a different bundled upgrade or chroma.
   if(!visible.ContainsKey(raw))aliases.TryAdd(raw,aliases.GetValueOrDefault(local.Key,local.Key));
  }
  return new(visible.Values.OrderBy(s=>CinematicSkins.WeaponName(s.Weapon),StringComparer.OrdinalIgnoreCase)
   .ThenBy(s=>s.Name,StringComparer.OrdinalIgnoreCase).ThenBy(s=>s.Variant,StringComparer.OrdinalIgnoreCase).ToArray(),visible,aliases,fallback);
 }
 static Index Load()
 {
  var result=new List<CinematicSkin>();var primary=Path.Combine(CosmeticData.DataDirectory,"cosmetic-manifest.json");
  if(File.Exists(primary))Read(ActorFixtureCatalog.ReadVerified(primary,PresentationBindings.CosmeticManifestSha256,16<<20),result);
  if(CustomPack is { } pack)Read(ReadPinned(pack.Directory,pack.Manifest),result);
  Prepared(PreparedCosmetics.All.Values,result);
  var sourceKnives=new (string Key,string Name)[]{
   ("7ae00386ab8d5b8c01f1","Tactical Knife"),("e5b60d43e432a568ddf0","RGX 11z Pro Firefly"),
   ("781a4e183cc70cf4f24b","Black.Market Butterfly Knife"),("1d7c8108816d69088d5c","Recon Balisong"),
   ("7cfbf6bc016c0a026b3b","Champions 2022 Butterfly Knife"),("d216b7ea39fc16683fcc","Reaver Karambit")};
  var root=Path.Combine(LinkPaths.Documents,"Valorant-Source","melee");
  var path=Path.Combine(root,"source-cosmetics","cosmetic-manifest.json");
  try
  {
   if(File.Exists(path)&&new FileInfo(path).Length<=16<<20)
   {
    using var doc=JsonDocument.Parse(File.ReadAllBytes(path));
    foreach(var row in doc.RootElement.GetProperty("variants").EnumerateArray())
    {
     var id=row.GetProperty("key").GetString();
     if(id is not { Length: >=16 and <=32 } || !id.All(char.IsAsciiHexDigit) || row.GetProperty("weapon_code").GetString()!="Melee")continue;
     var legacyName=Array.Find(sourceKnives,k=>k.Key==id).Name;
     var name=Label(row,"family_name")??Label(row,"display_name")??legacyName;
     if(string.IsNullOrWhiteSpace(name)||name.Length>160)continue;
     var mesh=row.GetProperty("rig").GetProperty("file").GetString()??"";
     if(!System.Text.RegularExpressions.Regex.IsMatch(mesh,@"^library/[a-f0-9]{64}\.glb$")||!File.Exists(Path.Combine(root,"source-cosmetics",mesh)))continue;
     var pov=Path.Combine(root,"source-pov",id!);
     if(!File.Exists(Path.Combine(pov,"pov-manifest.json"))||!File.Exists(Path.Combine(pov,"pov-animations.bin")))continue;
     var labels=VariantLabels(row);
     var third=row.TryGetProperty("third_person",out var held)&&held.ValueKind==JsonValueKind.Object&&held.TryGetProperty("rig",out var heldRig)&&
      heldRig.ValueKind==JsonValueKind.Object&&heldRig.TryGetProperty("file",out var heldFile)&&heldFile.GetString() is {} heldMesh&&
      System.Text.RegularExpressions.Regex.IsMatch(heldMesh,@"\Alibrary/[a-f0-9]{64}\.glb\z")&&File.Exists(Path.Combine(root,"source-cosmetics",heldMesh));
     if(!result.Any(s=>s.Key=="melee:"+id))
      result.Add(new("melee:"+id,"Melee",name,labels.Level,labels.Chroma,third){NativeMeleeTuple=NativeIdentity(row)});
    }
   }
  }
  catch(Exception e) when(e is IOException or UnauthorizedAccessException or JsonException or InvalidOperationException or KeyNotFoundException)
  {LoadFailure="Additional knives unavailable: "+e.Message;}
  return IndexRows(result);
 }
 // The skins prepared on this PC; one the app brings under the same key keeps its own entry.
 internal static void Prepared(IEnumerable<PreparedCosmetics.Skin> skins,List<CinematicSkin> result)
 {
  var there=result.Select(s=>s.Key).ToHashSet(StringComparer.Ordinal);
  foreach(var skin in skins.Where(s=>s is {Kind:"skin",Tuple:not null}).OrderBy(s=>s.Key,StringComparer.Ordinal))
  {
   if(!there.Add(skin.Key))continue;var level=PreparedCosmetics.LevelNumber(skin.Tuple!.Level);var colours=skin.DefaultVariant?"Default variant":skin.Variant??skin.Tuple.Chroma.Split('/') switch{{Length:>=2} parts=>parts[^2],_=>"Recorded variant"};
   (string,string,string)? knife=skin.Weapon=="Melee"&&new[]{skin.Tuple.Skin,skin.Tuple.Level,skin.Tuple.Chroma}.All(p=>p.StartsWith("/Game/Equippables/Melee/",StringComparison.OrdinalIgnoreCase))?(skin.Tuple.Skin.ToUpperInvariant(),skin.Tuple.Level.ToUpperInvariant(),skin.Tuple.Chroma.ToUpperInvariant()):null;
   result.Add(new(skin.Key,skin.Weapon,skin.Name,level>0?"Level "+level.ToString(System.Globalization.CultureInfo.InvariantCulture):"Default level",colours,skin.ThirdPerson){NativeMeleeTuple=knife});
  }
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
   result.Add(new(key,weapon,name,levelLabel,chroma=="Standard"?"Default variant":chroma,third){NativeMeleeTuple=weapon=="Melee"?NativeIdentity(row):null});
  }
 }
}
