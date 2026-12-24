using System.Text.Json;
using System.Text.RegularExpressions;
namespace ValorantMvm;

// The effects, gun skins and voice lines whose sounds a match can use: what "--wanted" of tools/audiokit/prepare_sounds.py reads, and what a finished set says it was
// asked for. Only the newest set of sounds is used, so a new one is asked for everything the last one held as well.
sealed partial record SoundWishes(IReadOnlySet<string> Effects,IReadOnlySet<(string Skin,string Level)> Skins)
{
 internal const string Schema="mvm-sounds-wanted-1";internal const int MaxEffects=4000,MaxSkins=1000,MaxLines=8000;const int MaxBytes=32<<20;
 // Voice lines by the name of their sound event. Scene: the sounds of kills and of the planted spike, which no list of effects names.
 internal IReadOnlySet<string> Lines {get;init;}=new HashSet<string>(StringComparer.Ordinal);internal bool Scene {get;init;}
 [GeneratedRegex(@"\A[A-Za-z0-9_\-]{1,128}\z")]private static partial Regex EventName();
 [GeneratedRegex(@"\A/Game(?:/[A-Za-z0-9_\-]+)+\z")]private static partial Regex GamePath();
 static bool Fits(string? path)=>path is { Length: >0 and <=300 }&&GamePath().IsMatch(path);
 internal bool Covers(SoundWishes other)=>other.Effects.All(Effects.Contains)&&other.Skins.All(Skins.Contains)&&other.Lines.All(Lines.Contains)&&(Scene||!other.Scene);
 // Both lists in one, or only this one when that would be more than a set may hold.
 internal SoundWishes With(SoundWishes other)
 {
  var all=new SoundWishes(Effects.Union(other.Effects).ToHashSet(StringComparer.Ordinal),Skins.Union(other.Skins).ToHashSet()){Lines=Lines.Union(other.Lines).ToHashSet(StringComparer.Ordinal),Scene=Scene||other.Scene};return all.Effects.Count>MaxEffects||all.Skins.Count>MaxSkins||all.Lines.Count>MaxLines?this:all;
 }
 // The same list gives the same text, so a stopped run of it goes on. first: what the open match uses, when the list holds more than that. A set has a
 // largest size, and what is first in it is made first.
 internal string Json(SoundWishes? first=null)
 {
  var list=new Dictionary<string,object>{["schema"]=Schema,["effects"]=Effects.Order(StringComparer.Ordinal).Take(MaxEffects).ToArray(),["skins"]=Skins.OrderBy(s=>s.Skin,StringComparer.Ordinal).ThenBy(s=>s.Level,StringComparer.Ordinal).Take(MaxSkins).Select(s=>new{skin=s.Skin,level=s.Level}).ToArray()};
  if(Lines.Count>0)list["lines"]=Lines.Order(StringComparer.Ordinal).Take(MaxLines).ToArray();if(Scene)list["scene"]=true;
  if(first is not null&&!first.Covers(this))list["first"]=first.Effects.Concat(first.Skins.Select(s=>s.Level)).Concat(first.Lines).Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal).ToArray();
  return JsonSerializer.Serialize(list);
 }
 // What a match recorded. A part of it that cannot be read asks for nothing.
 internal static SoundWishes Of(ReplayPack pack)
 {
  var effects=new HashSet<string>(StringComparer.Ordinal);var skins=new HashSet<(string,string)>();var lines=new HashSet<string>(StringComparer.Ordinal);var scene=false;
  void Effect(string? path){if(Fits(path))effects.Add(path!);}
  Read(Path.Combine(pack.MatchDirectory,"gunfire.json"),root=>{foreach(var shot in root.GetProperty("events").EnumerateArray())Effect(Text(shot,"effect_class") is { } name?name.Split('.')[0]:null);});
  if(pack.RecordedEffects is { } played)Read(played.Path,root=>{foreach(var row in root.GetProperty("effects").EnumerateArray())Effect(Text(row,"path"));});
  if(pack.WorldEffects is { } things)Read(things.Path,root=>{foreach(var row in root.GetProperty("effects").EnumerateArray())Effect(Text(row,"effect"));});
  if(pack.Cosmetics is { } worn)Read(worn.Path,root=>
  {
   foreach(var row in root.GetProperty("asset_tuples").EnumerateArray())
    if(Text(row,"skin") is { } skin&&Text(row,"level") is { } level&&Fits(skin)&&Fits(level)&&skin.StartsWith("/Game/Equippables/Guns/",StringComparison.Ordinal)&&!skin.EndsWith("_Standard_PrimaryAsset",StringComparison.Ordinal))skins.Add((skin,level));
  });
  if(pack.VoiceLines is { } spoken)Read(spoken.Path,root=>{foreach(var row in root.GetProperty("lines").EnumerateArray())if(Text(row,"event") is { } name&&EventName().IsMatch(name))lines.Add(name);});
  Read(Path.Combine(pack.MatchDirectory,"match-data.json"),root=>scene=root.TryGetProperty("kills",out var kills)&&kills.ValueKind==JsonValueKind.Array&&kills.GetArrayLength()>0);
  return new(effects,skins){Lines=lines,Scene=scene};
 }
 // What the set in this folder was asked for. Nothing for a set without a list, like one from before there were lists. What had no room in it counts only
 // when the set was made for that very match: for another one it can still be made, by a set that begins with it.
 internal static SoundWishes OfSet(string? folder)
 {
  var effects=new HashSet<string>(StringComparer.Ordinal);var skins=new HashSet<(string,string)>();var lines=new HashSet<string>(StringComparer.Ordinal);var scene=false;
  if(folder is not null)Read(Path.Combine(folder,MapPreparationAssets.Sounds.Manifest),root=>
  {
   if(!root.TryGetProperty("wanted",out var list)||list.ValueKind!=JsonValueKind.Object||Text(list,"schema")!=Schema)return;
   foreach(var path in list.GetProperty("effects").EnumerateArray())if(path.GetString() is { } name&&Fits(name))effects.Add(name);
   foreach(var row in list.GetProperty("skins").EnumerateArray())if(Text(row,"skin") is { } skin&&Text(row,"level") is { } level&&Fits(skin)&&Fits(level))skins.Add((skin,level));
   if(list.TryGetProperty("lines",out var spoken)&&spoken.ValueKind==JsonValueKind.Array)foreach(var row in spoken.EnumerateArray())if(row.ValueKind==JsonValueKind.String&&row.GetString() is { } name&&EventName().IsMatch(name))lines.Add(name);
   scene=list.TryGetProperty("scene",out var asked)&&asked.ValueKind==JsonValueKind.True;
   if(!root.TryGetProperty("full",out var full)||full.ValueKind!=JsonValueKind.Array||!list.TryGetProperty("first",out var first)||first.ValueKind!=JsonValueKind.Array)return;
   var gone=full.EnumerateArray().Select(p=>p.GetString()).ToHashSet(StringComparer.Ordinal);gone.ExceptWith(first.EnumerateArray().Select(p=>p.GetString()));effects.RemoveWhere(gone.Contains);lines.RemoveWhere(gone.Contains);skins.RemoveWhere(s=>gone.Contains(s.Item2));
  });
  return new(effects,skins){Lines=lines,Scene=scene};
 }
 static string? Text(JsonElement row,string name)=>row.ValueKind==JsonValueKind.Object&&row.TryGetProperty(name,out var v)&&v.ValueKind==JsonValueKind.String?v.GetString():null;
 static void Read(string path,Action<JsonElement> use)
 {
  try{var file=new FileInfo(path);if(!file.Exists||file.Length>MaxBytes)return;using var json=JsonDocument.Parse(File.ReadAllBytes(path));use(json.RootElement);}
  catch(Exception error)when(error is IOException or UnauthorizedAccessException or JsonException or KeyNotFoundException or InvalidOperationException){}
 }
}
