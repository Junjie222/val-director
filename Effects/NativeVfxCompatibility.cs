using System.IO;
using System.Security.Cryptography;
using System.Text.Json;

namespace ValorantMvm;

internal sealed partial class NativeVfx
{
 static readonly object compatibilityGate=new();
 static readonly Dictionary<string,(string[]? Builds,IReadOnlyDictionary<string,HashSet<string>> Scoped)> claims=new(StringComparer.OrdinalIgnoreCase);
 const string ScopedEvidenceSchema="mvm-ability-bundle-patch-evidence-1";

 // Whether the active match has ability effects to draw from: a set of its own game version, or of the nearest one of its release line
 // (EffectSets.Choose). Nothing was compared for another version, so the match's effect note and the frame's evidence name it.
 internal static bool AbilityPatchCompatible=>EffectSets.Current.Sources.Count>0;
 // The other game version this folder's data was made from; null = the match's own version, or data this match does not use.
 internal static string? NearPatchBuild(string directory)=>EffectSets.Owner(EffectSets.Current,directory) is {Exact:false} other?other.Build:null;
 internal static string[]? ClaimedBuilds(string directory){lock(compatibilityGate)return Claims(directory).Builds;}

 // Scoped claims (manifest scoped_replay_builds): classes whose bundle entries were rebuilt from another replay build's install and
 // found equal, each pinned to an evidence file inside the bundle. Where the bundle is not used as a whole (another release line, or
 // exact versions only) they admit just those classes' shared world actors. MVM_SCOPED_ABILITY_CLAIMS_OFF=1 ignores them.
 static bool ScopedClaimsOn=>Environment.GetEnvironmentVariable("MVM_SCOPED_ABILITY_CLAIMS_OFF")!="1";
 internal static bool ScopedClaimActive=>BundleAvailable&&ScopedClaimsOn&&ScopedFor(DataDirectory) is {Count:>0};
 // The bundle may be read for drawing: wholly compatible, or through a scoped claim for the active build.
 internal static bool DrawAvailable=>Available||ScopedClaimActive;
 internal static bool IsClassPatchCompatible(string classPath)
 {
  if(!BundleAvailable)return false;
  if(AbilityPatchCompatible)return true;
  return ScopedClaimsOn&&ScopedFor(DataDirectory) is { } classes&&classes.Contains(Package(classPath)??classPath);
 }
 // The active build's scoped classes; null when the match already uses the data as a whole or the bundle lists none for it.
 static HashSet<string>? ScopedFor(string directory)
 {
  if(AbilityPatchCompatible)return null;var build=ReplayPacks.Active.Build;
  lock(compatibilityGate)return Claims(directory).Scoped.TryGetValue(build,out var classes)?classes:null;
 }

 static (string[]? Builds,IReadOnlyDictionary<string,HashSet<string>> Scoped) Claims(string directory)
 {if(!claims.TryGetValue(directory,out var known))claims[directory]=known=ReadCompatibleBuilds(directory);return known;}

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
