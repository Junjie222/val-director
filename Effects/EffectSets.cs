using System.Security.Cryptography;
using System.Text.Json;
namespace ValorantMvm;

// Where a match's ability effects come from: the sets made on this PC from the installed game (packs/effects/generated-<id>/ with
// effects-manifest.json, one native-vfx.json per agent, and the ability-pov/ and creatures/ folders beside them) and the app's own
// source-vfx folder. A set made for the match's game version wins. Without one the nearest version of the same release line is used and
// named in one note; another release line is never used. Every agent of the match takes its effects from the best set that holds it, so
// an agent whose file is missing or changed is left out by name and the others still load.
static class EffectSets
{
 internal const string Manifest="effects-manifest.json",Schema="mvm-effects-set-1",Folder="effects";
 // The same number as KIT in tools/vfxkit/prepare_effects.py. A set of an older kit is still used, and Prepare this match makes a new one.
 internal const int Kit=2;
 // What a set names as left out when an agent is in it without its animations, and the agent folder that holds the effects of guns, spike and orbs.
 internal const string Animations="animations",Common="_Common";
 internal sealed record Agent(string Code,string File,string Sha256,long Bytes,int InGame,int Exported);
 internal sealed record LeftOut(string Agent,string Class,string Reason);
 // Agents null = one whole bundle folder (native-vfx.json and manifest.json). Files = the optional pins of the set's shared files.
 internal sealed record Set(string Root,string[]? Builds,DateTime Made,Agent[]? Agents,LeftOut[] Left,IReadOnlyDictionary<string,string> Files,int Kit=0);
 internal sealed record Usable(Set Set,string Build,bool Exact);
 // One native-vfx.json to load. Sha256 null = a whole bundle, checked against its own manifest.json.
 internal sealed record Source(string Folder,string File,string? Sha256,string? Agent,string Build);
 internal sealed class Choice
 {
  internal required IReadOnlyList<Usable> Sets{get;init;}internal required IReadOnlyList<Source> Sources{get;init;}
  // Agents of the match whose file was refused everywhere it was named, with the reason.
  internal required IReadOnlyDictionary<string,string> Refused{get;init;}
  internal required string Key{get;init;}
  // The agents of the match by codename; null = not known.
  internal IReadOnlySet<string>? Roster{get;init;}
  // The agents of the match no set here holds. A whole bundle does not name its agents, so the ones it has classes of are counted.
  internal IReadOnlyCollection<string> Without
  {
   get
   {
    if(Roster is null)return [];var held=new HashSet<string>(StringComparer.OrdinalIgnoreCase);
    foreach(var s in Sources)if(s.Agent is { } code)held.Add(code);else if(AgentsIn(s.Folder) is {Count:>0} codes)held.UnionWith(codes);else return [];
    return [..Roster.Where(r=>!held.Contains(r)).Order(StringComparer.Ordinal)];
   }
  }
  internal IReadOnlyList<LeftOut> Left=>[..Sets.SelectMany(s=>s.Set.Left)];
  // The other game version some of these effects were made from; null = all of them are from the match's own version.
  internal string? NearBuild=>Sources.Select(s=>s.Build).FirstOrDefault(b=>Sets.Any(s=>s.Build==b&&!s.Exact));
 }
 static readonly object gate=new();static IReadOnlyList<Set>? prepared;static Choice? foldersFor;static readonly Dictionary<string,string[]> folders=new(StringComparer.OrdinalIgnoreCase);static (ReplayPack Pack,string? Folder,bool Exact,Choice Choice)? current;
 static readonly Dictionary<string,HashSet<string>> bundleAgents=new(StringComparer.OrdinalIgnoreCase);
 // MVM_NATIVE_VFX_DIR (checks only) = this folder and nothing else. MVM_ABILITY_POV_NEAR_PATCH_OFF=1 = only the match's own game version.
 static string? Override=>Environment.GetEnvironmentVariable("MVM_NATIVE_VFX_DIR") is {Length:>0} folder?folder:null;
 internal static bool ExactOnly=>Environment.GetEnvironmentVariable("MVM_ABILITY_POV_NEAR_PATCH_OFF")=="1";
 internal static string AppFolder=>Path.Combine(AppContext.BaseDirectory,"source-vfx");
 internal static Choice Current=>For(ReplayPacks.Active);
 // Fixed while a match is open, so every layer draws from the same data; looked for again when there was nothing to use.
 internal static Choice For(ReplayPack pack)
 {
  var folder=Override;var exact=ExactOnly;IReadOnlyList<Set> sets;
  lock(gate)
  {
   if(current is { } c&&ReferenceEquals(c.Pack,pack)&&c.Folder==folder&&c.Exact==exact)return c.Choice;
   sets=folder is not null?[]:prepared??=Discover(ReplayPacks.AssetRoots(AppContext.BaseDirectory));
  }
  var all=folder is not null?(ReadSet(folder)??ReadBundle(folder)) is { } only?[only]:[]:ReadBundle(AppFolder) is { } own?[..sets,own]:sets;
  var choice=Choose(pack.Build,Roster(pack),all,exact,pack.BuiltIn);
  lock(gate)
  {
   if(current is { } c&&ReferenceEquals(c.Pack,pack)&&c.Folder==folder&&c.Exact==exact)return c.Choice;
   current=(pack,folder,exact,choice);return choice;
  }
 }
 internal static void Rediscover(){lock(gate){prepared=null;if(current is {Choice.Sources.Count:0})current=null;}}
 // The folders of the match that hold this file ("creatures/creatures.json"), best set first. A set keeps such a file beside its list or
 // in the folder of each agent; only the folders of the agents this match takes from it are looked at.
 internal static IReadOnlyList<string> FoldersOf(string relative)
 {
  var choice=Current;lock(gate){if(!ReferenceEquals(foldersFor,choice)){foldersFor=choice;folders.Clear();}if(folders.TryGetValue(relative,out var known))return known;}
  var found=FoldersOf(choice,relative);lock(gate)if(ReferenceEquals(foldersFor,choice))folders[relative]=found;return found;
 }
 internal static string[] FoldersOf(Choice choice,string relative)=>[..choice.Sets.SelectMany(s=>choice.Sources.Where(a=>a.Agent is not null&&a.Folder==s.Set.Root).Select(AgentFolder).Prepend(s.Set.Root)).Distinct(StringComparer.OrdinalIgnoreCase).Where(folder=>File.Exists(Path.Combine(folder,relative)))];
 internal static string AgentFolder(Source source)=>Path.GetDirectoryName(ReplayPacks.Inside(source.Folder,source.File))!;
 // The set a folder belongs to: the set's own folder or one inside it.
 internal static Usable? Owner(Choice choice,string folder)
 {
  var path=Path.GetFullPath(folder);foreach(var s in choice.Sets)if(string.Equals(s.Set.Root,path,StringComparison.OrdinalIgnoreCase)||path.StartsWith(s.Set.Root+Path.DirectorySeparatorChar,StringComparison.OrdinalIgnoreCase))return s;return null;
 }
 internal static string? FolderOf(string relative)=>FoldersOf(relative) is [var first,..]?first:null;
 // The agents of a match by codename; null = not known (every agent of a set is then loaded).
 static HashSet<string>? Roster(ReplayPack pack)
 {
  if(pack.SourceMatch is null&&string.IsNullOrEmpty(pack.MatchDirectory))return null;
  try{return MatchData.LoadForPack(pack).Players.Select(p=>p.AgentCodename).Where(c=>c.Length>0).ToHashSet(StringComparer.OrdinalIgnoreCase);}
  catch(Exception error)when(error is IOException or UnauthorizedAccessException or InvalidDataException or JsonException or KeyNotFoundException or InvalidOperationException or FormatException or ArgumentException){return null;}
 }
 // (13, 11) of "++Ares-Core+release-13.11".
 internal static (int Line,int Patch)? Version(string? build)
 {
  const string marker="release-";if(build is null)return null;var at=build.LastIndexOf(marker,StringComparison.Ordinal);if(at<0)return null;var parts=build[(at+marker.Length)..].Split('.');
  return parts.Length==2&&int.TryParse(parts[0],System.Globalization.NumberStyles.None,System.Globalization.CultureInfo.InvariantCulture,out var line)&&int.TryParse(parts[1],System.Globalization.NumberStyles.None,System.Globalization.CultureInfo.InvariantCulture,out var patch)?(line,patch):null;
 }
 // "13.11", for text.
 internal static string VersionName(string? build)=>Version(build) is { } v?$"{v.Line}.{v.Patch:00}":build??"";
 // The game version to use for a match: its own, else the nearest one of the same release line (the newer of two equally near ones).
 internal static string? ChooseBuild(string build,IEnumerable<string> made,bool exactOnly=false)
 {
  var list=made.ToArray();if(list.Contains(build,StringComparer.Ordinal))return build;if(exactOnly||Version(build) is not { } want)return null;
  return list.Where(b=>Version(b) is { } v&&v.Line==want.Line).OrderBy(b=>Math.Abs(Version(b)!.Value.Patch-want.Patch)).ThenByDescending(b=>Version(b)!.Value.Patch).FirstOrDefault();
 }
 // builtIn: the app's own match keeps the app's own bundle first (it carries that match's recorded effect list).
 internal static Choice Choose(string build,IReadOnlySet<string>? roster,IEnumerable<Set> all,bool exactOnly=false,bool builtIn=false)
 {
  var usable=new List<Usable>();foreach(var set in all)if(ChooseBuild(build,set.Builds??[ReplayPacks.Pearl.Build],exactOnly) is { } made)usable.Add(new(set,made,made==build));
  int Distance(Usable u)=>u.Exact?0:Math.Abs(Version(u.Build)!.Value.Patch-Version(build)!.Value.Patch);
  usable=[..usable.OrderBy(u=>builtIn&&u.Set.Agents is null?0:1).ThenBy(u=>u.Exact?0:1).ThenBy(Distance).ThenBy(u=>u.Set.Agents is null?1:0).ThenByDescending(u=>u.Set.Made)];
  var sources=new List<Source>();var held=new HashSet<string>(StringComparer.OrdinalIgnoreCase);var refused=new Dictionary<string,string>(StringComparer.OrdinalIgnoreCase);
  bool Wanted(string code)=>!held.Contains(code)&&(roster is null||roster.Contains(code)||code.StartsWith('_'));
  for(var i=0;i<usable.Count;i++)
  {
   var (set,made,_)=usable[i];
   if(set.Agents is null)
   {
    // A whole bundle is loaded as it is. Its agents are only counted when another set could add to it or it could add to another set.
    var codes=usable.Count==1?null:AgentsIn(set.Root);if(sources.Count>0&&codes is not null&&!codes.Any(c=>roster is null?!held.Contains(c):roster.Contains(c)&&!held.Contains(c)))continue;
    sources.Add(new(set.Root,"native-vfx.json",null,null,made));if(codes is not null)held.UnionWith(codes);else if(roster is not null)held.UnionWith(roster);continue;
   }
   foreach(var agent in set.Agents.Where(a=>Wanted(a.Code)))
   {
    if(Check(set.Root,agent) is { } problem){refused[agent.Code]=problem;continue;}
    sources.Add(new(set.Root,agent.File,agent.Sha256,agent.Code,made));held.Add(agent.Code);refused.Remove(agent.Code);
   }
  }
  // The common effects of an older kit lack what later kits added (the orbs): those of the nearest set of this kit fill the gaps, and what is
  // there stays.
  if(sources.Find(s=>s.Agent==Common) is { } common&&usable.Find(u=>u.Set.Root==common.Folder) is { } from&&from.Set.Kit<Kit)
   foreach(var u in usable)if(u.Set.Kit>=Kit&&u.Set.Agents?.FirstOrDefault(a=>a.Code==Common) is { } fuller&&Check(u.Set.Root,fuller) is null){sources.Add(new(u.Set.Root,fuller.File,fuller.Sha256,fuller.Code,u.Build));break;}
  return new(){Sets=usable,Sources=sources,Refused=refused,Roster=roster,Key=string.Join('|',sources.Select(s=>Path.Combine(s.Folder,s.File)+":"+s.Sha256))};
 }
 // The agents of a match that have effects neither from its own game version nor from the installed one (null = not known: then from the
 // nearest version there is).
 internal static IReadOnlyCollection<string> Lacking(ReplayPack pack,IReadOnlySet<string> roster,string? installed)
 {
  if(Override is not null)return [];IReadOnlyList<Set> sets;lock(gate)sets=prepared??=Discover(ReplayPacks.AssetRoots(AppContext.BaseDirectory));
  return Lacking(pack.Build,roster,ReadBundle(AppFolder) is { } own?[..sets,own]:sets,installed);
 }
 internal static IReadOnlyCollection<string> Lacking(string build,IReadOnlySet<string> roster,IReadOnlyList<Set> all,string? installed)
 {
  all=[..all.Where(s=>s.Agents is null||s.Kit>=Kit)];var without=Incomplete(Choose(build,roster,all,installed is not null));
  return without.Count==0||installed is null||installed==build||!Fits(build,installed)?without:Incomplete(Choose(installed,without.ToHashSet(StringComparer.OrdinalIgnoreCase),all,true));
 }
 // What prepare_effects.py is asked for: the agents of one match no set holds yet, and Common when it is still missing. Every set adds to those before it.
 internal const string Wanted="mvm-effects-wanted-1";
 internal static string List(IEnumerable<string> agents)=>JsonSerializer.Serialize(new{schema=Wanted,agents=agents.Order(StringComparer.Ordinal)});
 // Whether a set of this kit made from this game version holds the effects of guns, spike and orbs.
 internal static bool HasCommon(IEnumerable<string> roots,string? build)=>MapPreparationAssetFiles.Sets(MapPreparationAssets.Effects,roots).Any(s=>s.Kit>=Kit&&s.Version==build&&s.Made.Contains(Common));
 // The agents no set holds, those it holds without their animations, and Common when the best set says it could not be made and no other has it.
 static IReadOnlyCollection<string> Incomplete(Choice choice)
 {
  bool Lost(Usable set,string agent,string part)=>set.Set.Left.Any(l=>l.Class==part&&string.Equals(l.Agent,agent,StringComparison.OrdinalIgnoreCase));
  var still=choice.Sources.Where(s=>s.Agent is { } agent&&choice.Sets.Any(u=>u.Set.Root==s.Folder&&Lost(u,agent,Animations))).Select(s=>s.Agent!);
  return [..choice.Without.Concat(still).Concat(choice.Sets is [var best,..]&&Lost(best,Common,"")||choice.Sets.Any(s=>Lost(s,Common,""))&&!choice.Sources.Any(s=>s.Agent is Common or null)?[Common]:[]).Distinct(StringComparer.OrdinalIgnoreCase).Order(StringComparer.Ordinal)];
 }
 // Whether effects made from this game version are used for a match.
 internal static bool Fits(string build,string made)=>ChooseBuild(build,[made]) is not null;
 static string? Check(string root,Agent agent)
 {
  try
  {
   using var stream=new FileStream(ReplayPacks.Inside(root,agent.File),FileMode.Open,FileAccess.Read,FileShare.Read,65536,FileOptions.SequentialScan);
   return stream.Length!=agent.Bytes||!Convert.ToHexStringLower(SHA256.HashData(stream)).Equals(agent.Sha256,StringComparison.OrdinalIgnoreCase)?"its effect file was changed after it was prepared":null;
  }
  catch(Exception error)when(error is IOException or UnauthorizedAccessException or InvalidDataException){return error is FileNotFoundException or DirectoryNotFoundException?"its effect file is missing":"its effect file cannot be read";}
 }
 // The agents a whole bundle has classes of (names only; the file is not kept).
 static HashSet<string> AgentsIn(string root)
 {
  lock(bundleAgents)
  {
   if(bundleAgents.TryGetValue(root,out var known))return known;var codes=new HashSet<string>(StringComparer.OrdinalIgnoreCase);
   try
   {
    var reader=new Utf8JsonReader(File.ReadAllBytes(Path.Combine(root,"native-vfx.json")),new JsonReaderOptions{MaxDepth=128});var inside=false;
    while(reader.Read())
    {
     if(reader.TokenType!=JsonTokenType.PropertyName||reader.CurrentDepth is not(1 or 2))continue;
     if(reader.CurrentDepth==1){inside=reader.ValueTextEquals("actors"u8);if(!inside){reader.Read();reader.Skip();}continue;}
     if(inside&&CodeOf(reader.GetString()) is { } code)codes.Add(code);reader.Read();reader.Skip();
    }
   }
   catch(Exception error)when(error is IOException or UnauthorizedAccessException or JsonException){/* The loader reports an unreadable bundle. */}
   return bundleAgents[root]=codes;
  }
 }
 // "Hunter" of "/Game/Characters/Hunter/S0/...".
 internal static string? CodeOf(string? path)
 {
  const string root="/Game/Characters/";if(path is null||!path.StartsWith(root,StringComparison.Ordinal))return null;var end=path.IndexOf('/',root.Length);return end>root.Length?path[root.Length..end]:null;
 }
 static Set? ReadBundle(string root)
 {
  if(!File.Exists(Path.Combine(root,"native-vfx.json")))return null;var builds=NativeVfx.ClaimedBuilds(root);
  return new(Path.GetFullPath(root),builds,DateTime.MinValue,null,[],new Dictionary<string,string>());
 }
 internal static IReadOnlyList<Set> Discover(IEnumerable<string> packRoots)
 {
  var sets=new List<Set>();
  foreach(var root in packRoots)
   try
   {
    var folder=new DirectoryInfo(Path.Combine(root,Folder));if(!folder.Exists)continue;
    foreach(var set in folder.EnumerateDirectories().Where(d=>(d.Attributes&FileAttributes.ReparsePoint)==0).OrderBy(d=>d.Name,StringComparer.OrdinalIgnoreCase))if(ReadSet(set.FullName) is { } read)sets.Add(read);
   }
   catch(Exception error)when(error is IOException or UnauthorizedAccessException or System.Security.SecurityException){/* A pack root can disappear between scans. */}
  return [..sets.OrderByDescending(s=>s.Made)];
 }
 // null = no set in this folder, or one this version cannot read (the next one is used).
 internal static Set? ReadSet(string root)
 {
  var path=Path.Combine(root,Manifest);if(!File.Exists(path))return null;
  try{return Read(root,path);}
  catch(Exception error)when(error is IOException or UnauthorizedAccessException or InvalidDataException or JsonException or KeyNotFoundException or InvalidOperationException or FormatException or ArgumentException)
  {global::System.Diagnostics.Trace.TraceWarning("Prepared ability effects ignored: {0}",error.Message);return null;}
 }
 static Set Read(string root,string path)
 {
  var info=new FileInfo(path);if(info.Length>16<<20)throw new InvalidDataException("The list of prepared effects is too large.");
  using var document=JsonDocument.Parse(File.ReadAllBytes(path));var m=document.RootElement;if(NativeVfx.Text(m,"schema")!=Schema)throw new InvalidDataException("The prepared effects have an unknown format.");
  var builds=AutomaticReplayInventory.OptionalReplayBuilds(m,"Prepared effects")??throw new InvalidDataException("The prepared effects name no game version.");
  var agents=new List<Agent>();var codes=new HashSet<string>(StringComparer.OrdinalIgnoreCase);
  foreach(var a in m.GetProperty("agents").EnumerateArray())
  {
   var agent=new Agent(NativeVfx.Text(a,"code")??"",NativeVfx.Text(a,"manifest")??"",(NativeVfx.Text(a,"sha256")??"").ToLowerInvariant(),a.GetProperty("bytes").GetInt64(),(int)NativeVfx.Num(a,"classes_in_game",-1),(int)NativeVfx.Num(a,"classes_exported",-1));
   _=ReplayPacks.Inside(root,agent.File);if(agent.Code.Length is 0 or >64||!ReplayPreparationPaths.IsSha(agent.Sha256)||agent.Bytes<2||!codes.Add(agent.Code))throw new InvalidDataException("The list of prepared effects names an agent wrongly or twice: "+agent.Code);
   agents.Add(agent);
  }
  if(agents.Count==0)throw new InvalidDataException("The prepared effects hold no agent.");
  var left=m.TryGetProperty("left_out",out var l)&&l.ValueKind==JsonValueKind.Array?l.EnumerateArray().Select(x=>new LeftOut(NativeVfx.Text(x,"agent")??"",NativeVfx.Text(x,"class")??"",NativeVfx.Text(x,"reason")??"")).ToArray():[];
  var files=new Dictionary<string,string>(StringComparer.Ordinal);if(m.TryGetProperty("files",out var f)&&f.ValueKind==JsonValueKind.Array)foreach(var x in f.EnumerateArray())if((NativeVfx.Text(x,"file")??NativeVfx.Text(x,"path")) is { } name&&NativeVfx.Text(x,"sha256") is { } sha)files[name.Replace('\\','/')]=sha.ToLowerInvariant();
  return new(Path.GetFullPath(root),builds,info.LastWriteTimeUtc,[..agents],left,files,(int)NativeVfx.Num(m,"kit",0));
 }
 // The pin of a file beside the effects (ability-pov/ability-pov.json), from effects-manifest.json or from the manifest.json of a whole
 // bundle or an agent's folder. A set made on this PC may leave it out: its files were checked when the set was added.
 internal static Func<string,string,bool> Pins(string root)
 {
  if(ReadSet(root) is { } set)return(relative,hash)=>!set.Files.TryGetValue(relative.Replace('\\','/'),out var want)||want==hash;
  if(!File.Exists(Path.Combine(root,"manifest.json")))
  {
   for(var up=Path.GetDirectoryName(Path.GetFullPath(root));up is not null;up=Path.GetDirectoryName(up))
    if(ReadSet(up) is { } holder){var under=Path.GetRelativePath(up,Path.GetFullPath(root)).Replace('\\','/')+"/";return(relative,hash)=>!holder.Files.TryGetValue(under+relative.Replace('\\','/'),out var want)||want==hash;}
  }
  using var manifest=JsonDocument.Parse(File.ReadAllBytes(Path.Combine(root,"manifest.json")));var pins=new HashSet<(string,string)>();
  foreach(var f in manifest.RootElement.GetProperty("files").EnumerateArray())if(NativeVfx.Text(f,"file") is { } file&&NativeVfx.Text(f,"sha256") is { } sha)pins.Add((file.Replace('\\','/'),sha.ToLowerInvariant()));
  return(relative,hash)=>pins.Contains((relative.Replace('\\','/'),hash));
 }
 // The files of held and cast abilities of a set or bundle ("ability_supplements"); null = the folder names none. A row that names its agent is
 // only given for an agent of the match: all of them together are large.
 internal static JsonElement[]? Supplements(string root,IReadOnlySet<string>? roster=null)
 {
  foreach(var name in new[]{Manifest,"manifest.json"})
  {
   var path=Path.Combine(root,name);if(!File.Exists(path))continue;using var doc=JsonDocument.Parse(File.ReadAllBytes(path));
   if(doc.RootElement.ValueKind==JsonValueKind.Object&&doc.RootElement.TryGetProperty("ability_supplements",out var list)&&list.ValueKind==JsonValueKind.Array)
    return [..list.EnumerateArray().Where(row=>roster is null||NativeVfx.Text(row,"agent") is not {Length:>0} agent||roster.Contains(agent)).Select(row=>row.Clone())];
  }
  return null;
 }
}
