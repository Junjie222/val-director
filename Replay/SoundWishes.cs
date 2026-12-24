using System.Text.Json;
using System.Text.RegularExpressions;
namespace ValorantMvm;

// The effects and gun skins whose sounds a match can use: what "--wanted" of tools/audiokit/prepare_sounds.py reads, and what a finished set says it was
// asked for. Only the newest set of sounds is used, so a new one is asked for everything the last one held as well.
sealed partial record SoundWishes(IReadOnlySet<string> Effects,IReadOnlySet<(string Skin,string Level)> Skins)
{
 internal const string Schema="mvm-sounds-wanted-1";internal const int MaxEffects=4000,MaxSkins=1000;const int MaxBytes=32<<20;
 [GeneratedRegex(@"\A/Game(?:/[A-Za-z0-9_\-]+)+\z")]private static partial Regex GamePath();
 static bool Fits(string? path)=>path is { Length: >0 and <=300 }&&GamePath().IsMatch(path);
 internal bool Covers(SoundWishes other)=>other.Effects.All(Effects.Contains)&&other.Skins.All(Skins.Contains);
 // Both lists in one, or only this one when that would be more than a set may hold.
 internal SoundWishes With(SoundWishes other)
 {
  var all=new SoundWishes(Effects.Union(other.Effects).ToHashSet(StringComparer.Ordinal),Skins.Union(other.Skins).ToHashSet());return all.Effects.Count>MaxEffects||all.Skins.Count>MaxSkins?this:all;
 }
 // The same list gives the same text, so a stopped run of it goes on.
 internal string Json()=>JsonSerializer.Serialize(new{schema=Schema,effects=Effects.Order(StringComparer.Ordinal).Take(MaxEffects),skins=Skins.OrderBy(s=>s.Skin,StringComparer.Ordinal).ThenBy(s=>s.Level,StringComparer.Ordinal).Take(MaxSkins).Select(s=>new{skin=s.Skin,level=s.Level})});
 // What a match recorded. A part of it that cannot be read asks for nothing.
 internal static SoundWishes Of(ReplayPack pack)
 {
  var effects=new HashSet<string>(StringComparer.Ordinal);var skins=new HashSet<(string,string)>();
  void Effect(string? path){if(Fits(path))effects.Add(path!);}
  Read(Path.Combine(pack.MatchDirectory,"gunfire.json"),root=>{foreach(var shot in root.GetProperty("events").EnumerateArray())Effect(Text(shot,"effect_class") is { } name?name.Split('.')[0]:null);});
  if(pack.RecordedEffects is { } played)Read(played.Path,root=>{foreach(var row in root.GetProperty("effects").EnumerateArray())Effect(Text(row,"path"));});
  if(pack.WorldEffects is { } things)Read(things.Path,root=>{foreach(var row in root.GetProperty("effects").EnumerateArray())Effect(Text(row,"effect"));});
  if(pack.Cosmetics is { } worn)Read(worn.Path,root=>
  {
   foreach(var row in root.GetProperty("asset_tuples").EnumerateArray())
    if(Text(row,"skin") is { } skin&&Text(row,"level") is { } level&&Fits(skin)&&Fits(level)&&skin.StartsWith("/Game/Equippables/Guns/",StringComparison.Ordinal)&&!skin.EndsWith("_Standard_PrimaryAsset",StringComparison.Ordinal))skins.Add((skin,level));
  });
  return new(effects,skins);
 }
 // What the set in this folder was asked for. Nothing for a set without a list, like one from before there were lists.
 internal static SoundWishes OfSet(string? folder)
 {
  var effects=new HashSet<string>(StringComparer.Ordinal);var skins=new HashSet<(string,string)>();
  if(folder is not null)Read(Path.Combine(folder,MapPreparationAssets.Sounds.Manifest),root=>
  {
   if(!root.TryGetProperty("wanted",out var list)||list.ValueKind!=JsonValueKind.Object||Text(list,"schema")!=Schema)return;
   foreach(var path in list.GetProperty("effects").EnumerateArray())if(path.GetString() is { } name&&Fits(name))effects.Add(name);
   foreach(var row in list.GetProperty("skins").EnumerateArray())if(Text(row,"skin") is { } skin&&Text(row,"level") is { } level&&Fits(skin)&&Fits(level))skins.Add((skin,level));
  });
  return new(effects,skins);
 }
 static string? Text(JsonElement row,string name)=>row.ValueKind==JsonValueKind.Object&&row.TryGetProperty(name,out var v)&&v.ValueKind==JsonValueKind.String?v.GetString():null;
 static void Read(string path,Action<JsonElement> use)
 {
  try{var file=new FileInfo(path);if(!file.Exists||file.Length>MaxBytes)return;using var json=JsonDocument.Parse(File.ReadAllBytes(path));use(json.RootElement);}
  catch(Exception error)when(error is IOException or UnauthorizedAccessException or JsonException or KeyNotFoundException or InvalidOperationException){}
 }
}
