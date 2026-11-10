using System.IO;
using System.Security.Cryptography;
using System.Text.Json;

namespace ValorantMvm;

internal sealed partial class NativeVfx
{
 static readonly object compatibilityGate=new();
 static string? compatibilityDirectory;
 static string[]? compatibleBuilds;
 static IReadOnlyDictionary<string,HashSet<string>> scopedClasses=new Dictionary<string,HashSet<string>>();
 const string ScopedEvidenceSchema="mvm-ability-bundle-patch-evidence-1";

 // The shared bundle stays fixed while a replay is active. Cache its claim, then check the active patch on every use.
 internal static bool AbilityPatchCompatible=>IsAbilityPatchCompatible(DataDirectory);
 internal static bool IsAbilityPatchCompatible(string directory)
 {
  var build=ReplayPacks.Active.Build;
  lock(compatibilityGate)
  {
   ReadClaims(directory);
   return compatibleBuilds is null?build==ReplayPacks.Pearl.Build:compatibleBuilds.Contains(build,StringComparer.Ordinal);
  }
 }

 // First-person ability viewmodels only: a bundle built for another patch of the same release line (13.08 under a 13.09 replay) is
 // used as it is. Nothing was compared for that patch, so the frame's evidence names the bundle's build. World actors keep the
 // exact and scoped gates below. MVM_ABILITY_POV_NEAR_PATCH_OFF=1 keeps the viewmodels off on every build but the bundle's own.
 internal static bool AbilityPovPatchUsable=>IsAbilityPovPatchUsable(DataDirectory);
 internal static bool IsAbilityPovPatchUsable(string directory)=>IsAbilityPatchCompatible(directory)||NearPatchBuild(directory) is not null;
 internal static string? NearPatchBuild(string directory)
 {
  if(Environment.GetEnvironmentVariable("MVM_ABILITY_POV_NEAR_PATCH_OFF")=="1")return null;
  var build=ReplayPacks.Active.Build;var line=ReleaseLine(build);if(line is null)return null;
  lock(compatibilityGate)
  {
   ReadClaims(directory);
   var builds=compatibleBuilds??[ReplayPacks.Pearl.Build];
   return builds.Contains(build,StringComparer.Ordinal)?null:builds.FirstOrDefault(b=>ReleaseLine(b)==line);
  }
 }
 // "13" of "++Ares-Core+release-13.09".
 static string? ReleaseLine(string? build)
 {
  const string marker="release-";if(build is null)return null;var at=build.LastIndexOf(marker,StringComparison.Ordinal);if(at<0)return null;
  var rest=build[(at+marker.Length)..];var dot=rest.IndexOf('.');return dot>0&&rest[..dot].All(char.IsAsciiDigit)?rest[..dot]:null;
 }

 // Scoped claims (manifest scoped_replay_builds): classes whose bundle entries were rebuilt from another replay build's install and
 // found equal, each pinned to an evidence file inside the bundle. They admit only those classes' shared world actors on that build;
 // first-person ability viewmodels, ability animations and every other class stay off. MVM_SCOPED_ABILITY_CLAIMS_OFF=1 ignores them.
 static bool ScopedClaimsOn=>Environment.GetEnvironmentVariable("MVM_SCOPED_ABILITY_CLAIMS_OFF")!="1";
 internal static bool ScopedClaimActive=>BundleAvailable&&ScopedClaimsOn&&ScopedFor(DataDirectory) is {Count:>0};
 // The bundle may be read for drawing: wholly compatible, or through a scoped claim for the active build.
 internal static bool DrawAvailable=>Available||ScopedClaimActive;
 internal static bool IsClassPatchCompatible(string classPath)
 {
  if(!BundleAvailable)return false;
  var directory=DataDirectory;
  if(IsAbilityPatchCompatible(directory))return true;
  return ScopedClaimsOn&&ScopedFor(directory) is { } classes&&classes.Contains(Package(classPath)??classPath);
 }
 // The active build's scoped classes; null when the bundle already covers that build as a whole or lists none for it.
 static HashSet<string>? ScopedFor(string directory)
 {
  var build=ReplayPacks.Active.Build;
  lock(compatibilityGate)
  {
   ReadClaims(directory);
   if(compatibleBuilds is null?build==ReplayPacks.Pearl.Build:compatibleBuilds.Contains(build,StringComparer.Ordinal))return null;
   return scopedClasses.TryGetValue(build,out var classes)?classes:null;
  }
 }

 static void ReadClaims(string directory)
 {
  if(string.Equals(compatibilityDirectory,directory,StringComparison.OrdinalIgnoreCase))return;
  (compatibleBuilds,scopedClasses)=ReadCompatibleBuilds(directory);
  compatibilityDirectory=directory;
 }

 // Legacy manifests cover the bundled replay's build. An unreadable or invalid manifest allows no builds.
 static (string[]? Builds,IReadOnlyDictionary<string,HashSet<string>> Scoped) ReadCompatibleBuilds(string directory)
 {
  var none=new Dictionary<string,HashSet<string>>();
  var path=Path.Combine(directory,"manifest.json");
  if(!File.Exists(path))return ([],none);
  try
  {
   using var stream=File.OpenRead(path);
   using var manifest=JsonDocument.Parse(stream);
   var builds=AutomaticReplayInventory.OptionalReplayBuilds(manifest.RootElement,"Native ability bundle");
   return (builds,ReadScopedClaims(directory,manifest.RootElement));
  }
  catch(Exception error)when(error is IOException or UnauthorizedAccessException or JsonException or InvalidDataException)
  {
   global::System.Diagnostics.Trace.TraceWarning("Native ability presentation disabled: {0}",error.Message);
   return ([],none);
  }
 }

 // A malformed list invalidates the manifest. A well-formed claim whose evidence is missing, changed, or does not name this bundle,
 // build and classes is dropped on its own.
 static IReadOnlyDictionary<string,HashSet<string>> ReadScopedClaims(string directory,JsonElement manifest)
 {
  var scoped=new Dictionary<string,HashSet<string>>(StringComparer.Ordinal);
  if(!manifest.TryGetProperty("scoped_replay_builds",out var claims))return scoped;
  static InvalidDataException Malformed()=>new("Native ability bundle scoped_replay_builds is malformed.");
  if(claims.ValueKind!=JsonValueKind.Array||claims.GetArrayLength() is <1 or >16)throw Malformed();
  foreach(var claim in claims.EnumerateArray())
  {
   if(claim.ValueKind!=JsonValueKind.Object||claim.EnumerateObject().Count()!=3)throw Malformed();
   var build=Text(claim,"replay_build");var listed=Field(claim,"classes");var evidence=Field(claim,"evidence");
   if(build is null||!AutomaticReplayInventory.IsFullReplayBuild(build)||listed.ValueKind!=JsonValueKind.Array||listed.GetArrayLength() is <1 or >512)throw Malformed();
   if(evidence.ValueKind!=JsonValueKind.Object||evidence.EnumerateObject().Count()!=2)throw Malformed();
   var file=Text(evidence,"file");var pin=Text(evidence,"sha256");
   if(file is null||pin is null||!ScopedEvidenceFile(file)||!ScopedPin(pin))throw Malformed();
   var classes=new HashSet<string>(StringComparer.Ordinal);
   foreach(var entry in listed.EnumerateArray())
   {
    var path=entry.ValueKind==JsonValueKind.String?entry.GetString():null;
    if(path is null||!ScopedClassPath(path)||!classes.Add(path))throw Malformed();
   }
   if(!ScopedEvidenceHolds(directory,manifest,build,classes,file,pin))continue;
   if(!scoped.TryGetValue(build,out var known))scoped[build]=known=new(StringComparer.Ordinal);
   known.UnionWith(classes);
  }
  return scoped;
 }

 // A bundle-relative file with forward slashes; a package path (no object suffix); a lower-case SHA-256.
 static bool ScopedEvidenceFile(string file)
 {
  if(file.Length is 0 or >260||Path.IsPathRooted(file)||file.Contains('\\')||file.Contains(':'))return false;
  foreach(var part in file.Split('/'))if(part is ""or"."or"..")return false;
  return true;
 }
 static bool ScopedClassPath(string path)
 {
  if(path.Length is <=6 or >260||!path.StartsWith("/Game/",StringComparison.Ordinal))return false;
  foreach(var c in path)if(c is '.' or '\'' or '\\' or ':'||char.IsWhiteSpace(c)||char.IsControl(c))return false;
  return true;
 }
 static bool ScopedPin(string pin)
 {
  if(pin.Length!=64)return false;
  foreach(var c in pin)if(c is not(>='0' and <='9' or >='a' and <='f'))return false;
  return true;
 }

 static bool ScopedEvidenceHolds(string directory,JsonElement manifest,string build,HashSet<string> classes,string file,string pin)
 {
  try
  {
   var bytes=ReplayPreparationPaths.ReadBytes(ReplayPreparationPaths.Inside(directory,file),4<<20);
   if(Convert.ToHexStringLower(SHA256.HashData(bytes))!=pin)throw new InvalidDataException("evidence file changed");
   using var json=JsonDocument.Parse(bytes);var root=json.RootElement;
   if(Text(root,"schema")!=ScopedEvidenceSchema||Text(root,"replay_build")!=build)throw new InvalidDataException("evidence names another schema or replay build");
   var bundlePin=Text(Field(root,"bundle"),"native_vfx_sha256");
   if(bundlePin is null||bundlePin!=Text(manifest,"native-vfx.json"))throw new InvalidDataException("evidence names another bundle");
   var verified=Field(root,"verified_classes");
   if(verified.ValueKind!=JsonValueKind.Array)throw new InvalidDataException("evidence lists no verified classes");
   var names=new HashSet<string>(StringComparer.Ordinal);
   foreach(var v in verified.EnumerateArray())if(v.ValueKind==JsonValueKind.String)names.Add(v.GetString()!);
   if(!classes.IsSubsetOf(names))throw new InvalidDataException("claim lists a class its evidence does not verify");
   return true;
  }
  catch(Exception error)when(error is IOException or UnauthorizedAccessException or JsonException or InvalidDataException)
  {
   global::System.Diagnostics.Trace.TraceWarning("Scoped ability claim for {0} ignored: {1}",build,error.Message);
   return false;
  }
 }
}
