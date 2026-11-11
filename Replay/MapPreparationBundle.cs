using System.Security.Cryptography;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace ValorantMvm;

sealed record MapPreparationSelection(string InstallRoot, string MappingsFile, string NativePackage, string DisplayName);

// Only the package installed beside Studio is executable. The chooser selects data, never tools.
// Keep every reviewed file open read-only until the run ends, including native probing dependencies.
sealed class MapPreparationBundle : IDisposable
{
 internal static readonly string[] RequiredTools = ["mapkit", "package_map", "build_scan", "archive_sample", "compatibility", "export", "guard", "census", "builtdata", "environment", "scene_check", "texture", "atlas_check"];
 readonly List<FileStream> leases = [];
 internal string Root { get; private set; } = "";
 internal string Python { get; private set; } = "";
 internal string Version { get; private set; } = "";
 internal string ReplayBuild { get; private set; } = "";
 internal string ExecutableSha256 { get; private set; } = "";
 internal string MappingsSha256 { get; private set; } = "";
 internal string QualificationReceipt { get; private set; } = "";
 internal Dictionary<string, string> Tools { get; } = new(StringComparer.Ordinal);
 internal Dictionary<string, string> Environment { get; } = new(StringComparer.Ordinal);

 internal static async Task<MapPreparationBundle> OpenAsync(string appRoot, MapPreparationSelection selection, CancellationToken token)
 {
  MapPreparationFiles.LocalPath(appRoot);
  MapPreparationFiles.LocalPath(selection.InstallRoot);
  MapPreparationFiles.LocalPath(selection.MappingsFile);
  if (!Regex.IsMatch(selection.NativePackage, @"\A/Game/Maps/([A-Za-z0-9_]{1,64})/\1\z") || string.IsNullOrWhiteSpace(selection.DisplayName) || selection.DisplayName.Length > 128)
   throw new InvalidDataException("Choose a native map package and a display name (at most 128 characters).");
  var bundle = new MapPreparationBundle { Root = MapPreparationFiles.Inside(appRoot, "map-tools") };
  try
  {
   var manifestPath = MapPreparationFiles.Inside(bundle.Root, "preparation-tools.json");
   if (!File.Exists(manifestPath)) throw new FileNotFoundException("Map preparation is unavailable: the reviewed map-tools/preparation-tools.json bundle is missing. Install a qualified map-tools bundle for this Studio version; no game files were read.");
   using var document = JsonDocument.Parse(await bundle.ReadLockedAsync(manifestPath, 4 << 20, token).ConfigureAwait(false));
   var manifest = document.RootElement;
   if (manifest.GetProperty("schema").GetString() != "mvm-map-preparation-tools-1") throw new InvalidDataException("Unsupported map-tools schema.");
   bundle.Version = manifest.GetProperty("version").GetString() ?? "";
   if (bundle.Version.Length is < 1 or > 128) throw new InvalidDataException("Map-tools version is missing or too long.");
   var files = manifest.GetProperty("files");
   if (files.ValueKind != JsonValueKind.Array || files.GetArrayLength() is < 1 or > 8192) throw new InvalidDataException("Map-tools needs a bounded, complete file pin list.");
   var pinned = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
   foreach (var pin in files.EnumerateArray())
   {
    var path = MapPreparationFiles.Relative(bundle.Root, pin.GetProperty("path").GetString() ?? "");
    if (!pinned.Add(path) || path.Equals(manifestPath, StringComparison.OrdinalIgnoreCase)) throw new InvalidDataException("Map-tools file pin is duplicated or self-referential.");
    var lease = bundle.Lock(path);
    var digest = await SHA256.HashDataAsync(lease, token).ConfigureAwait(false);
    if (lease.Length != pin.GetProperty("bytes").GetInt64() || !MapPreparationFiles.SameSha(Convert.ToHexStringLower(digest), pin.GetProperty("sha256").GetString()))
     throw new InvalidDataException("Map-tools file pin does not match: " + Path.GetFileName(path));
   }
   // Reject newly dropped native libraries/scripts, including files in Python's search path.
   foreach (var path in MapPreparationFiles.Tree(bundle.Root))
    if (!path.Equals(manifestPath, StringComparison.OrdinalIgnoreCase) && !pinned.Contains(path)) throw new InvalidDataException("Map-tools contains an unpinned file: " + Path.GetFileName(path));
   string Pinned(string relative)
   {
    var path = MapPreparationFiles.Relative(bundle.Root, relative);
    if (!pinned.Contains(path)) throw new InvalidDataException("Map-tools role is not pinned: " + relative);
    return path;
   }
   bundle.Python = Pinned(manifest.GetProperty("python").GetString() ?? "");
   if (!Path.GetFileName(bundle.Python).Equals("python.exe", StringComparison.OrdinalIgnoreCase)) throw new InvalidDataException("Map-tools requires its bundled Python runtime.");
   foreach (var role in RequiredTools) bundle.Tools[role] = Pinned(manifest.GetProperty("tools").GetProperty(role).GetString() ?? "");
   foreach (var (name, key) in new[] { ("MVM_BUNDLE", "dependency_root"), ("MVM_APP_BIN", "renderer_root") })
   {
    var directory = MapPreparationFiles.Relative(bundle.Root, manifest.GetProperty(key).GetString() ?? "");
    if (!Directory.Exists(directory) || !pinned.Any(p => p.StartsWith(directory + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase))) throw new InvalidDataException("Missing pinned map-tools " + key + ".");
    bundle.Environment[name] = directory;
   }
   foreach (var pair in new[] { ("MVM_AGENT_EXPORT", "export"), ("MVM_RUN_LOCKED", "guard"), ("MVM_MAP_CENSUS", "census"), ("MVM_MAP_BUILTDATA", "builtdata"), ("MVM_MAP_ENV", "environment"), ("MVM_SCENECHECK", "scene_check"), ("MVM_TEXTOOL", "texture"), ("MVM_ATLAS_CHECK", "atlas_check") }) bundle.Environment[pair.Item1] = bundle.Tools[pair.Item2];
   MapPreparationFiles.Disjoint(appRoot, selection.InstallRoot);
   MapPreparationFiles.Disjoint(bundle.Root, selection.InstallRoot);
   var exe = MapPreparationFiles.Inside(selection.InstallRoot, "ShooterGame/Binaries/Win64/VALORANT-Win64-Shipping.exe");
   var paks = MapPreparationFiles.Inside(selection.InstallRoot, "ShooterGame/Content/Paks");
   if (!Directory.Exists(paks) || !File.Exists(exe)) throw new InvalidDataException("Select the VALORANT live folder containing ShooterGame/Content/Paks and its shipping executable.");
   if (!File.Exists(selection.MappingsFile)) throw new FileNotFoundException("Select the local .usmap mappings file for this exact installed build.");
   bundle.ExecutableSha256 = Convert.ToHexStringLower(await SHA256.HashDataAsync(bundle.Lock(exe), token).ConfigureAwait(false));
   bundle.MappingsSha256 = Convert.ToHexStringLower(await SHA256.HashDataAsync(bundle.Lock(selection.MappingsFile), token).ConfigureAwait(false));
   var rows = manifest.GetProperty("supported_inputs");
   if (rows.ValueKind != JsonValueKind.Array || rows.GetArrayLength() is < 1 or > 128) throw new InvalidDataException("Map-tools has no qualified install/mappings pairs.");
   var matches = rows.EnumerateArray().Where(row => MapPreparationFiles.SameSha(bundle.ExecutableSha256, row.GetProperty("executable_sha256").GetString()) &&
    MapPreparationFiles.SameSha(bundle.MappingsSha256, row.GetProperty("mappings_sha256").GetString()) && row.GetProperty("native_packages").EnumerateArray().Any(p => p.GetString() == selection.NativePackage)).ToArray();
   if (matches.Length != 1) throw new InvalidDataException("This exact executable, mappings file and native map have no unique qualified toolchain receipt. A matching filename is not build evidence. Obtain or qualify a bundle for these input SHA-256 values.");
   bundle.ReplayBuild = matches[0].GetProperty("replay_build").GetString() ?? "";
   if (!Regex.IsMatch(bundle.ReplayBuild, @"\A\+\+Ares-Core\+release-[0-9]{1,3}\.[0-9]{1,3}\z")) throw new InvalidDataException("Qualified input is missing its exact replay build.");
   bundle.QualificationReceipt = Pinned(matches[0].GetProperty("qualification_receipt").GetString() ?? "");
   using var qualification = JsonDocument.Parse(await bundle.ReadLockedAsync(bundle.QualificationReceipt, 1 << 20, token).ConfigureAwait(false));
   var proof = qualification.RootElement;
   if (proof.GetProperty("schema").GetString() != "mvm-map-tools-qualification-1" || proof.GetProperty("tool_version").GetString() != bundle.Version ||
    !MapPreparationFiles.SameSha(bundle.ExecutableSha256, proof.GetProperty("executable_sha256").GetString()) ||
    !MapPreparationFiles.SameSha(bundle.MappingsSha256, proof.GetProperty("mappings_sha256").GetString()) || proof.GetProperty("replay_build").GetString() != bundle.ReplayBuild ||
    !proof.GetProperty("native_packages").EnumerateArray().Any(p => p.GetString() == selection.NativePackage)) throw new InvalidDataException("Map-tools qualification receipt does not match the selected inputs and tool version.");
   var checks = proof.GetProperty("checks");
   foreach (var required in new[] { "native_dependencies", "mapkit_all_stages", "primary_asset_identity", "signed_archive_sample", "layer_preserving_package", "studio_inventory" })
   {
    var check = checks.GetProperty(required);
    if (check.GetProperty("passed").ValueKind != JsonValueKind.True) throw new InvalidDataException("Map-tools qualification is incomplete: " + required);
    _ = Pinned(check.GetProperty("receipt").GetString() ?? "");
   }
   bundle.Environment["MVM_PAKS"] = paks; bundle.Environment["MVM_USMAP"] = Path.GetFullPath(selection.MappingsFile);
   return bundle;
  }
  catch { bundle.Dispose(); throw; }
 }
 FileStream Lock(string path) { MapPreparationFiles.LocalPath(path); var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read, 65536, FileOptions.Asynchronous | FileOptions.SequentialScan); leases.Add(stream); return stream; }
 async Task<byte[]> ReadLockedAsync(string path, int max, CancellationToken token)
 {
  var stream = Lock(path); if (stream.Length is < 2 || stream.Length > max) throw new InvalidDataException("Map-tools manifest exceeds its byte limit.");
  var bytes = new byte[(int)stream.Length]; await stream.ReadExactlyAsync(bytes, token).ConfigureAwait(false); return bytes;
 }
 public void Dispose() { foreach (var lease in leases) lease.Dispose(); leases.Clear(); }
}

static class MapPreparationFiles
{
 internal static string LocalPath(string path)
 {
  if (string.IsNullOrWhiteSpace(path) || !Path.IsPathFullyQualified(path) || path.StartsWith("\\", StringComparison.Ordinal) || path.StartsWith("//", StringComparison.Ordinal) || path.Contains('\0') || path.Skip(2).Contains(':'))
   throw new InvalidDataException("Map preparation requires explicit local disk paths, without network, device or alternate-stream paths.");
  var full = Path.GetFullPath(path);
  for (string? current = full; current is not null; current = Path.GetDirectoryName(current))
   if ((File.Exists(current) || Directory.Exists(current)) && (File.GetAttributes(current) & FileAttributes.ReparsePoint) != 0) throw new IOException("Map preparation refuses reparse-point paths.");
  return full;
 }
 internal static string Inside(string root, string path)
 {
  root = LocalPath(root).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
  var full = LocalPath(Path.GetFullPath(path, root));
  if (!full.StartsWith(root + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase)) throw new InvalidDataException("Map preparation path escapes its output root.");
  return full;
 }
 internal static string Relative(string root, string path)
 {
  if (string.IsNullOrWhiteSpace(path) || Path.IsPathRooted(path) || path.Contains(':') || path.Split('/', '\\').Any(p => p is ".." or ".")) throw new InvalidDataException("Map-tools paths must be relative and contained.");
  return Inside(root, path);
 }
 internal static void Disjoint(string a, string b)
 {
  a = LocalPath(a).TrimEnd('\\', '/') + Path.DirectorySeparatorChar; b = LocalPath(b).TrimEnd('\\', '/') + Path.DirectorySeparatorChar;
  if (a.StartsWith(b, StringComparison.OrdinalIgnoreCase) || b.StartsWith(a, StringComparison.OrdinalIgnoreCase)) throw new InvalidDataException("Preparation output, tools and game installation must be separate directories.");
 }
 internal static IEnumerable<string> Tree(string root)
 {
  var pending = new Stack<string>(); pending.Push(root); var count = 0;
  while (pending.TryPop(out var directory)) foreach (var entry in Directory.EnumerateFileSystemEntries(directory))
  {
   if (++count > 32768) throw new InvalidDataException("Map-tools file tree exceeds its limit.");
   LocalPath(entry); if (Directory.Exists(entry)) pending.Push(entry); else yield return entry;
  }
 }
 internal static bool SameSha(string? a, string? b) => a is { Length: 64 } && b is { Length: 64 } && a.All(Uri.IsHexDigit) && b.All(Uri.IsHexDigit) && a.Equals(b, StringComparison.OrdinalIgnoreCase);
}
