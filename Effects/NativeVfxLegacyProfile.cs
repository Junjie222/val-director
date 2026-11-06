using System.Text.Json;
using System.Text.Json.Nodes;
namespace ValorantMvm;
// Exact compatibility witness for the historical main executable. This is a test oracle, not a runtime switch.
// Each changed frame/source has reviewed before AND after values and a causal stream reference. All other
// measured sources, counts, bounds, alpha, emission, texture, HUD, replay metadata and roots remain exact.
sealed class NativeVfxLegacyProfile
{
 internal const string FixtureSha="d4d1a743669fd4f4a9dfc247940110a2b949413eb1a0eec24ede69fbc916a15c";
 internal const string PreviousDllSha="8cf7d29c52098f3f65c6af0a28012617f15c3ca885ca3dae084d48359caf8cc3";
 readonly Dictionary<(long Time,string Path),JsonElement> records;
 readonly HashSet<(long Time,string Path)> used=[];
 internal NativeVfxLegacyProfile(string previousExe)
 {
  var file=Path.Combine(AppContext.BaseDirectory,"diagnostic-fixtures","studio2-native-vfx-legacy-profile.json");
  if(ProjectSession.Hash(file)!=FixtureSha||ProjectSession.Hash(Path.ChangeExtension(previousExe,".dll"))!=PreviousDllSha)throw new InvalidDataException("The historical VFX compatibility profile requires its exact fixture and previous main DLL.");
  using var doc=JsonDocument.Parse(File.ReadAllBytes(file));var r=doc.RootElement;
  if(r.GetProperty("Schema").GetString()!="studio2-historical-vfx-compatibility-1"||r.GetProperty("BaselineBundleSha256").GetString()!=NativeVfxIsolationProfile.BaselineSha||r.GetProperty("CurrentBundleSha256").GetString()!=NativeVfxIsolationProfile.CurrentSha)throw new InvalidDataException("Wrong historical VFX profile identity.");
  records=r.GetProperty("Records").EnumerateArray().ToDictionary(x=>(x.GetProperty("TimeMs").GetInt64(),x.GetProperty("Path").GetString()!),x=>x.Clone());
  if(records.Count!=261)throw new InvalidDataException("Incomplete historical VFX profile.");
 }
 internal bool AllConsumed=>used.Count==records.Count;
 internal object Summary=>new{FixtureSha,PreviousDllSha,Expected=records.Count,Consumed=used.Count,Causes=records.Values.GroupBy(r=>r.GetProperty("Cause").GetString()!).ToDictionary(g=>g.Key,g=>g.Count())};
 static bool Same(JsonElement? a,JsonElement? b)=>a.HasValue==b.HasValue&&(!a.HasValue||JsonElement.DeepEquals(a.Value,b!.Value));
 bool Allows(long time,string path,JsonElement? before,JsonElement? after)
 {
  if(!records.TryGetValue((time,path),out var r)||r.GetProperty("HasBefore").GetBoolean()!=before.HasValue||r.GetProperty("HasAfter").GetBoolean()!=after.HasValue)return false;
  return (!before.HasValue||JsonElement.DeepEquals(before.Value,r.GetProperty("Before")))&&(!after.HasValue||JsonElement.DeepEquals(after.Value,r.GetProperty("After")));
 }
 // Negative controls guard against turning the exact profile into a broad source/count/removal allowance.
 internal bool RejectsUnexpectedChanges()
 {
  var r=records.First(x=>x.Value.GetProperty("HasBefore").GetBoolean()&&x.Value.GetProperty("HasAfter").GetBoolean()&&x.Value.GetProperty("After").TryGetProperty("Count",out _));
  var before=r.Value.GetProperty("Before");var after=r.Value.GetProperty("After");var changed=JsonNode.Parse(after.GetRawText())!.AsObject();changed["Count"]=after.GetProperty("Count").GetInt32()+1;
  return Allows(r.Key.Time,r.Key.Path,before,after)&&!Allows(r.Key.Time,r.Key.Path,before,JsonSerializer.SerializeToElement(changed))&&!Allows(r.Key.Time,r.Key.Path,before,null)&&!Allows(r.Key.Time,r.Key.Path+" unexpected",before,after);
 }
 static bool Audited(string source)=>NativeVfxScene.AuditClass(source.Split(' ')[0]);
 static JsonElement Select(JsonElement value,IEnumerable<string> keys)=>JsonSerializer.SerializeToElement(keys.ToDictionary(k=>k,k=>value.GetProperty(k)));
 static Dictionary<string,JsonElement> Project(JsonElement r)
 {
  var d=new Dictionary<string,JsonElement>(StringComparer.Ordinal){["Hud"]=r.GetProperty("Hud"),["IsoRoots"]=r.GetProperty("IsoRoots")};
  foreach(var s in r.GetProperty("Sources").EnumerateArray())if(!Audited(s.GetProperty("Source").GetString()!))d["World/"+s.GetProperty("Source").GetString()]=Select(s,["Source","Count","Bounds"]);
  foreach(var a in r.GetProperty("Actors").EnumerateArray())
  {
   if(Audited(a.GetProperty("ClassPath").GetString()!))continue;var prefix="Actor/"+a.GetProperty("ActorGuid").GetInt32()+"/";
   d[prefix+"Metadata"]=Select(a,a.EnumerateObject().Select(x=>x.Name).Where(n=>n!="Components"));
   foreach(var c in a.GetProperty("Components").EnumerateArray())d[prefix+"Component/"+c.GetProperty("Name").GetString()]=c;
  }
  var iso=r.GetProperty("Iso");if(iso.ValueKind!=JsonValueKind.Object){d["Iso"]=iso;return d;}
  // Aggregate arena count/signature includes audited actors and the explicit added sources below. Compare
  // every non-audited source instead; depth-sort ordering does not change a source's measured contents.
  d["Iso/Metadata"]=Select(iso,iso.EnumerateObject().Select(x=>x.Name).Where(n=>n is not("ArenaCameraParts" or "ArenaSignature" or "ArenaSources" or "ArenaNotes" or "Pov")));
  foreach(var s in iso.GetProperty("ArenaSources").EnumerateArray())if(!Audited(s.GetProperty("Source").GetString()!))d["Arena/"+s.GetProperty("Source").GetString()]=s;
  foreach(var n in iso.GetProperty("ArenaNotes").EnumerateArray())if(!Audited(n.GetString()!))d["Note/"+n.GetString()]=JsonSerializer.SerializeToElement(true);
  foreach(var p in iso.GetProperty("Pov").EnumerateArray())
  {
   var prefix="Pov/"+p.GetProperty("Player").GetInt32()+"/";d[prefix+"Parts"]=p.GetProperty("Parts");
   foreach(var s in p.GetProperty("Sources").EnumerateArray())d[prefix+s.GetProperty("Source").GetString()]=s;
  }
  return d;
 }
 internal sealed record Result(int Sources,string[] Mismatches,string[] HiddenComponents,int IntendedDifferences);
 internal Result Compare(long time,JsonElement before,JsonElement after)
 {
  var a=Project(before);var b=Project(after);var unexpected=new List<string>();var hidden=new List<string>();var approved=0;
  foreach(var key in a.Keys.Union(b.Keys))
  {
   JsonElement? av=a.TryGetValue(key,out var aa)?aa:null;JsonElement? bv=b.TryGetValue(key,out var bb)?bb:null;if(Same(av,bv))continue;
   // Retain the original oracle's existing hidden-component allowance; no visible or missing component qualifies.
   if(key.Contains("/Component/",StringComparison.Ordinal)&&av is { } ac&&bv is { } bc&&!ac.GetProperty("Visible").GetBoolean()&&!bc.GetProperty("Visible").GetBoolean()){hidden.Add(key);continue;}
   if(Allows(time,key,av,bv)){used.Add((time,key));approved++;}else unexpected.Add(key);
  }
  return new(b.Keys.Count(k=>k.StartsWith("World/",StringComparison.Ordinal)),[..unexpected],[..hidden],approved);
 }
}
