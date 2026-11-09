using System.Text.Json;

namespace ValorantMvm;

// Only the asset loader and unrelated replay/map objects are fake. Run.ps1 copies the current
// production discovery, refresh, path checks and installed-pack polling code without rewriting it.
sealed class ReplayPack
{
 internal string Build {get;init;}="++Ares-Core+release-11.09";
 internal bool BuiltIn {get;init;}
 internal PackLayer? RecordedEffects {get;init;}=new();
 internal string ReplayPath {get;init;}="unused-replay";
}
sealed class PackLayer {}
sealed class MapPack { internal string ScenePath {get;init;}="unused-map"; }
static class AutomaticReplayImport { internal static bool IsCached(string path)=>false; }
static class NativeVfx
{
 internal static string? Text(JsonElement element,string name)=>element.ValueKind==JsonValueKind.Object&&
  element.TryGetProperty(name,out var value)&&value.ValueKind==JsonValueKind.String?value.GetString():null;
}
static partial class ReplayPacks
{
 static readonly object installedGate=new();
 internal static (ReplayPack Pack,long Version) ActiveSelection {get;set;}=(new(),1);
 static readonly MapPack Pitt=new();
 static readonly ReplayPack Pearl=new();
 static MapPack ReadMap(string path)=>throw new InvalidDataException("Unexpected map fixture.");
 static ReplayPack ReadReplay(string path)=>throw new InvalidDataException("Unexpected replay fixture.");
 static bool PackReadFailure(Exception error)=>error is IOException or UnauthorizedAccessException or InvalidDataException;
 internal static void RediscoverInventory()=>NativeVfxScene.RediscoverRecordedWorld(retryOnly:true);
 internal static void ResetInstalled()=>installedSnapshot=null;
}
internal static partial class NativeVfxScene
{
 sealed record RecordedWorldAssets(string Directory,string Pin);
 static Action? duringLoad;
 static bool failLoad;
 static RecordedWorldAssets? LoadRecordedWorldAssets(ReplayPack pack,PackLayer layer,string directory,string pin)
 {
  duringLoad?.Invoke();
  return failLoad?null:new(directory,pin);
 }

 internal static async Task<int> RunChecks(string output)
 {
  const string build="++Ares-Core+release-11.09",otherBuild="++Ares-Core+release-11.10";
  var pin=new string('a',64);var pin2=new string('b',64);
  var app=Directory.CreateDirectory(Path.Combine(output,"app")).FullName;
  var external=Directory.CreateDirectory(Path.Combine(output,"external")).FullName;
  var alternate=Directory.CreateDirectory(Path.Combine(output,"alternate")).FullName;
  var local=Directory.CreateDirectory(Path.Combine(app,"packs")).FullName;
  var cases=new List<object>();var failed=0;
  void Check(string name,bool passed)
  {
   cases.Add(new{Name=name,Passed=passed});if(!passed)failed++;
   Console.WriteLine((passed?"PASS ":"FAIL ")+name);
  }
  string DirectoryFor(string root,string targetBuild=build)=>Path.Combine(root,"recorded-vfx",targetBuild);
  string SelectionPath(string root,string targetBuild=build)=>Path.Combine(DirectoryFor(root,targetBuild),"selection.json");
  void Stage(string root,string sha,string targetBuild=build)
  {
   Directory.CreateDirectory(DirectoryFor(root,targetBuild));
   File.WriteAllText(SelectionPath(root,targetBuild),JsonSerializer.Serialize(new
    {schema="mvm-recorded-vfx-selection-1",replay_build=targetBuild,manifest_sha256=sha}));
  }
  void Remove(string root)=>File.Delete(SelectionPath(root));
  RecordedWorldConfig Read()=>ReadRecordedWorldConfiguration(app,build);
  bool Selected(RecordedWorldConfig value,string root,string sha)=>!value.Invalid&&value.Assets==(DirectoryFor(root),sha);
  void Roots(string? value)=>Environment.SetEnvironmentVariable("MVM_DATA_ROOTS",value);
  void Override(string? directory,string? sha)
  {
   Environment.SetEnvironmentVariable("MVM_RECORDED_VFX_DIR",directory);
   Environment.SetEnvironmentVariable("MVM_RECORDED_VFX_MANIFEST_SHA256",sha);
  }
  var envNames=new[]{"MVM_DATA_ROOTS","MVM_RECORDED_VFX_DIR","MVM_RECORDED_VFX_MANIFEST_SHA256"};
  var oldEnv=envNames.ToDictionary(name=>name,Environment.GetEnvironmentVariable);
  var oldApp=AppContext.GetData("APP_CONTEXT_BASE_DIRECTORY");
  try
  {
   AppContext.SetData("APP_CONTEXT_BASE_DIRECTORY",app+Path.DirectorySeparatorChar);
   Roots(external);Override(null,null);
   Check("Missing exact-build receipt is unconfigured",Read()==new RecordedWorldConfig(null));
   Stage(external,pin,otherBuild);
   Check("A neighboring build cannot supply the active build",Read().Assets is null&&!Read().Invalid);
   Stage(external,pin.ToUpperInvariant());
   Check("Configured external asset root supplies exact build and normalized independent pin",Selected(Read(),external,pin));
   Roots($"{external};{external}{Path.DirectorySeparatorChar};{Path.Combine(external,".")}");
   Check("Aliases of one canonical external root do not create ambiguity",Selected(Read(),external,pin));
   Stage(alternate,pin);Roots($"{alternate};{external}");
   Check("Two external locations with identical pins are ambiguous",Read().Invalid&&Read().Assets is null);
   Stage(alternate,pin2);Roots($"{external};{alternate}");
   Check("Two external locations with different pins are ambiguous",Read().Invalid&&Read().Assets is null);
   Roots($"{alternate};{external}");
   Check("Reordering external roots never picks an arbitrary candidate",Read().Invalid);
   Stage(local,pin2);
   Check("App-local exact-build receipt takes precedence over external ambiguity",Selected(Read(),local,pin2));
   File.WriteAllText(SelectionPath(local),"{}");
   Check("Malformed app-local receipt prevents external fallback",Read().Invalid&&Read().Assets is null);
   Remove(local);Roots(external);
   File.WriteAllText(SelectionPath(external),JsonSerializer.Serialize(new
    {schema="mvm-recorded-vfx-selection-1",replay_build=otherBuild,manifest_sha256=pin}));
   Check("External receipt declaring a different build is rejected",Read().Invalid);
   File.WriteAllText(SelectionPath(external),$$"""{"schema":"mvm-recorded-vfx-selection-1","replay_build":"{{build}}","manifest_sha256":"{{pin}}","manifest_sha256":"{{pin}}"}""");
   Check("Duplicate receipt fields are rejected",Read().Invalid);
   File.WriteAllText(SelectionPath(external),new string(' ',4097));
   Check("Receipt byte bound is enforced before parsing",Read().Invalid);
   Stage(external,pin);Stage(alternate,pin2);File.WriteAllText(SelectionPath(alternate),"{}");Roots($"{external};{alternate}");
   Check("Malformed competing external receipt prevents fallback",Read().Invalid);
   Roots(external);
   Check("Traversal and partial build names are never used as paths",new[]{"..",@"..\outside","11.09",build+"/../x"}
    .All(value=>ReadRecordedWorldConfiguration(app,value)==new RecordedWorldConfig(null)));
   var pack=new ReplayPack();ReplayPacks.ActiveSelection=(pack,1);
   Override(DirectoryFor(alternate),pin2.ToUpperInvariant());
   Check("Complete explicit override wins and normalizes its pin",RecordedWorldConfiguration(pack).Assets==(DirectoryFor(alternate),pin2));
   Override(DirectoryFor(alternate),null);
   Check("Directory-only override is invalid, not an invitation to discover",RecordedWorldConfiguration(pack).Invalid);
   Override(null,pin);
   Check("Pin-only override is invalid, not an invitation to discover",RecordedWorldConfiguration(pack).Invalid);
   foreach(var badPath in new[]{"relative",@"\\server\share",@"//server/share",@"\\?\C:\assets",external+":stream"})
   {
    Override(badPath,pin);
    Check("Unsafe explicit path is rejected: "+badPath.Replace('\0','?'),RecordedWorldConfiguration(pack).Invalid);
   }
   // Windows truncates environment-variable values at NUL, so exercise path validation directly.
   var nulRejected=false;
   try{_=RecordedWorldLocalPath(external+'\0');}catch(ArgumentException){nulRejected=true;}
   Check("Embedded NUL is rejected by local path validation",nulRejected);
   Override(external,"bad-pin");
   Check("Malformed override pin is rejected",RecordedWorldConfiguration(pack).Invalid);
   Override(null,null);
   var reparse=Path.Combine(output,"reparse-root");
   if(!Directory.Exists(reparse)||(File.GetAttributes(reparse)&FileAttributes.ReparsePoint)==0)
    throw new InvalidOperationException("Run.ps1 must create the repository-local junction fixture.");
   Stage(Path.Combine(output,"reparse-target"),pin);
   Roots(reparse);
   Check("External reparse root is rejected without loading its receipt",Read().Invalid);
   Check("Installed selection polling does not traverse reparse roots",RecordedWorldSelectionFiles(reparse).Length==0);
   Override(reparse,pin);
   Check("Explicit override cannot bypass reparse checks",RecordedWorldConfiguration(pack).Invalid);
   Override(null,null);Roots(external);
   Check("Legacy local-only helper does not accidentally consult external roots",ReadLocalRecordedWorldSelection(app,build) is null);
   RediscoverRecordedWorld();
   Check("Configuration initially discovers the external selection",Selected(RecordedWorldConfiguration(pack),external,pin));
   Stage(alternate,pin2);Roots(alternate);
   Check("Changing MVM_DATA_ROOTS invalidates the cached configuration",Selected(RecordedWorldConfiguration(pack),alternate,pin2));
   Roots(external);RediscoverRecordedWorld();
   _=RecordedWorldConfiguration(pack);Stage(external,pin2);
   Check("Unchanged inventory uses its cached configuration",Selected(RecordedWorldConfiguration(pack),external,pin));
   recordedWorldAssets=new(DirectoryFor(external),pin);recordedWorldKey=(pack,DirectoryFor(external),pin);
   var warmed=recordedWorldAssets;
   RediscoverRecordedWorld(retryOnly:true);
   Check("Inventory invalidation preserves the warmed bundle but rereads receipt selection",
    ReferenceEquals(recordedWorldAssets,warmed)&&Selected(RecordedWorldConfiguration(pack),external,pin2));
   RediscoverRecordedWorld();ReplayPacks.ResetInstalled();
   Check("Initial installed-pack poll establishes its snapshot",ReplayPacks.RefreshInstalledPacks(null));
   Check("Unchanged exact-build receipt does not repeat invalidation",!ReplayPacks.RefreshInstalledPacks(null));
   _=RecordedWorldConfiguration(pack);Stage(external,pin);File.SetLastWriteTimeUtc(SelectionPath(external),DateTime.UtcNow.AddMinutes(1));
   Check("Receipt modification triggers installed-pack refresh",ReplayPacks.RefreshInstalledPacks(null));
   Check("Receipt polling invalidates cached selection",Selected(RecordedWorldConfiguration(pack),external,pin));
   Remove(external);
   Check("Receipt removal triggers installed-pack refresh",ReplayPacks.RefreshInstalledPacks(null));
   Check("Removed selection cannot remain cached",RecordedWorldConfiguration(pack).Assets is null);
   Stage(external,pin2);
   Check("Receipt creation triggers installed-pack refresh",ReplayPacks.RefreshInstalledPacks(null));
   Check("Newly installed selection is discovered",Selected(RecordedWorldConfiguration(pack),external,pin2));
   var newRoot=Path.Combine(output,"new-root");Roots(newRoot);RediscoverRecordedWorld();
   _=RecordedWorldConfiguration(pack);_=ReplayPacks.RefreshInstalledPacks(null);Stage(newRoot,pin);
   Check("A previously missing data root is noticed when installed",ReplayPacks.RefreshInstalledPacks(null)&&Selected(RecordedWorldConfiguration(pack),newRoot,pin));
   Roots(external);RediscoverRecordedWorld();
   Check("Explicit refresh publishes discovered external assets",await RefreshRecordedWorldAsync(pack,()=>true)&&recordedWorldAssets?.Pin==pin2);
   warmed=recordedWorldAssets;
   Check("Unchanged verified refresh preserves warmed caches",await RefreshRecordedWorldAsync(pack,()=>true)&&ReferenceEquals(warmed,recordedWorldAssets));
   failLoad=true;
   Check("Discarded refresh does not clear a working binding",!await RefreshRecordedWorldAsync(pack,()=>false)&&ReferenceEquals(warmed,recordedWorldAssets));
   Check("Failed verification clears unavailable binding on accepted refresh",await RefreshRecordedWorldAsync(pack,()=>true)&&recordedWorldAssets is null);
   failLoad=false;
   Check("Repaired asset can bind under the same manifest pin",await RefreshRecordedWorldAsync(pack,()=>true)&&recordedWorldAssets?.Pin==pin2);
   warmed=recordedWorldAssets;
   Check("Inventory invalidation prevents an older refresh from publishing",!await RefreshRecordedWorldAsync(pack,()=>
    {RediscoverRecordedWorld(retryOnly:true);return true;})&&ReferenceEquals(warmed,recordedWorldAssets));
   Check("Data-root change at publication prevents stale refresh",!await RefreshRecordedWorldAsync(pack,()=>
    {Roots(alternate);return true;})&&ReferenceEquals(warmed,recordedWorldAssets));
   Roots(external);
   Check("Override change at publication prevents stale refresh",!await RefreshRecordedWorldAsync(pack,()=>
    {Override(DirectoryFor(alternate),pin);return true;})&&ReferenceEquals(warmed,recordedWorldAssets));
   Override(null,null);
   Check("Replay activation change prevents stale refresh",!await RefreshRecordedWorldAsync(pack,()=>
    {ReplayPacks.ActiveSelection=(new ReplayPack(),2);return true;})&&ReferenceEquals(warmed,recordedWorldAssets));
   ReplayPacks.ActiveSelection=(pack,3);
   duringLoad=()=>Stage(external,pin);
   Check("Receipt mutation while loading prevents stale refresh",!await RefreshRecordedWorldAsync(pack,()=>true)&&ReferenceEquals(warmed,recordedWorldAssets));
   duringLoad=null;
   Check("Stable retry after receipt mutation publishes the new pin",await RefreshRecordedWorldAsync(pack,()=>true)&&recordedWorldAssets?.Pin==pin);
  }
  finally
  {
   AppContext.SetData("APP_CONTEXT_BASE_DIRECTORY",oldApp);
   foreach(var (name,value) in oldEnv)Environment.SetEnvironmentVariable(name,value);
   duringLoad=null;failLoad=false;RediscoverRecordedWorld();
  }
  File.WriteAllText(Path.Combine(output,"results.json"),JsonSerializer.Serialize(new{Checks=cases.Count,Failed=failed,Cases=cases},new JsonSerializerOptions{WriteIndented=true}));
  Console.WriteLine($"{cases.Count-failed}/{cases.Count} passed");
  return failed==0?0:1;
 }
}
static class Program
{
 static Task<int> Main(string[] args)=>NativeVfxScene.RunChecks(Path.GetFullPath(args.Single()));
}
