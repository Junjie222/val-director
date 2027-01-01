using System.Collections.Concurrent;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace ValorantMvm;

// Without a mappings file the bundled tool makes one from the installed program. List: what is wanted, for the kinds made from a list (PreparationSkin.List, SoundWishes).
sealed record MapPreparationSelection(string InstallRoot, string? MappingsFile, string NativePackage, string DisplayName, string? List = null) { internal MapPreparationAssets? Assets => MapPreparationAssets.All.FirstOrDefault(a => a.Package == NativePackage); }

// Only the package installed beside Studio is executable. The chooser selects data, never tools.
// Keep every reviewed file open read-only until the run ends, including native probing dependencies.
// A listed game version and map is "tested". Anything else may run too: it is marked as not tested, and the
// pipeline's own checks on that run decide whether the finished map is accepted.
sealed class MapPreparationBundle : IDisposable
{
 internal static readonly string[] RequiredTools = ["mappings", "mapkit", "package_map", "build_scan", "archive_sample", "compatibility", "export", "guard", "census", "builtdata", "environment", "scene_check", "texture", "atlas_check", "characters", "character_export", "animation_export"];
 // Scripts a copy may lack; what they make is then not offered.
 internal static readonly string[] OptionalTools = ["effects", "effect_export", "cosmetics", "sounds", "sound_export"];
 readonly record struct VerifiedStamp(long Bytes, long LastWriteUtcTicks, long CreationUtcTicks);
 static readonly ConcurrentDictionary<string, (VerifiedStamp Stamp, string Sha256)> verifiedFiles = new(StringComparer.OrdinalIgnoreCase);
 readonly List<FileStream> leases = [];
 readonly HashSet<string> pinned = new(StringComparer.OrdinalIgnoreCase);
 JsonElement supported;
 MapPreparationSelection? selection;
 internal string Root { get; private set; } = "";
 internal string Python { get; private set; } = "";
 internal string Version { get; private set; } = "";
 internal string Executable { get; private set; } = "";
 internal string ReplayBuild { get; private set; } = "";
 internal string ExecutableSha256 { get; private set; } = "";
 internal string MappingsToolSha256 { get; private set; } = "";
 internal string MappingsSha256 { get; private set; } = "";
 internal string QualificationReceipt { get; private set; } = "";
 internal bool Tested { get; private set; }
 internal string Support { get; private set; } = "";
 internal bool NeedsMappings => MappingsSha256.Length == 0;
 internal Dictionary<string, string> Tools { get; } = new(StringComparer.Ordinal);
 internal Dictionary<string, string> Environment { get; } = new(StringComparer.Ordinal);

 // Checks the tools beside the app against their own file list. Reads nothing from the game.
 // Reading every byte takes over half a minute from a hard disk. Setup passes contents: false and compares sizes only; a run always reads everything.
 internal static async Task<MapPreparationBundle> OpenToolsAsync(string appRoot, CancellationToken token, bool contents = true)
 {
  MapPreparationFiles.LocalPath(appRoot);
  var bundle = new MapPreparationBundle { Root = MapPreparationFiles.Inside(appRoot, "map-tools") };
  try
  {
   var manifestPath = MapPreparationFiles.Inside(bundle.Root, "preparation-tools.json");
   if (!File.Exists(manifestPath)) throw new FileNotFoundException("The map tools are not part of this copy of Director (map-tools/preparation-tools.json is missing). No game files were read.");
   using var document = JsonDocument.Parse(await bundle.ReadLockedAsync(manifestPath, 4 << 20, token).ConfigureAwait(false));
   var manifest = document.RootElement;
   if (manifest.GetProperty("schema").GetString() != "mvm-map-preparation-tools-1") throw new InvalidDataException("Unsupported map-tools schema.");
   bundle.Version = manifest.GetProperty("version").GetString() ?? "";
   if (bundle.Version.Length is < 1 or > 128) throw new InvalidDataException("Map-tools version is missing or too long.");
   var files = manifest.GetProperty("files");
   if (files.ValueKind != JsonValueKind.Array || files.GetArrayLength() is < 1 or > 8192) throw new InvalidDataException("Map-tools needs a bounded, complete file pin list.");
   var pinShas = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
   var nowTicks = DateTime.UtcNow.Ticks;
   foreach (var pin in files.EnumerateArray())
   {
    var path = MapPreparationFiles.Relative(bundle.Root, pin.GetProperty("path").GetString() ?? "");
    if (!bundle.pinned.Add(path) || path.Equals(manifestPath, StringComparison.OrdinalIgnoreCase)) throw new InvalidDataException("Map-tools file pin is duplicated or self-referential.");
    var expectedBytes = pin.GetProperty("bytes").GetInt64();
    var expectedSha = pin.GetProperty("sha256").GetString();
    if (!contents)
    {
     var file = new FileInfo(path);
     if (!file.Exists || file.Length != expectedBytes) throw new InvalidDataException("Map-tools file is missing or has another size: " + Path.GetFileName(path));
     if (expectedSha is not null) pinShas[path] = expectedSha;
     continue;
    }
    var lease = bundle.Lock(path);
    if (lease.Length != expectedBytes) throw new InvalidDataException("Map-tools file pin does not match: " + Path.GetFileName(path));
    var stamp = new VerifiedStamp(lease.Length, File.GetLastWriteTimeUtc(lease.SafeFileHandle).Ticks, File.GetCreationTimeUtc(lease.SafeFileHandle).Ticks);
    // Reuse in-process verified digests only for settled files (>1s old) so rapid same-tick writes cannot collide.
    var settled = nowTicks - stamp.LastWriteUtcTicks > TimeSpan.TicksPerSecond;
    string verifiedSha;
    if (settled && verifiedFiles.TryGetValue(path, out var cached) && cached.Stamp == stamp && MapPreparationFiles.SameSha(cached.Sha256, expectedSha))
     verifiedSha = cached.Sha256;
    else
    {
     var digest = await SHA256.HashDataAsync(lease, token).ConfigureAwait(false);
     verifiedSha = Convert.ToHexStringLower(digest);
     if (!MapPreparationFiles.SameSha(verifiedSha, expectedSha))
      throw new InvalidDataException("Map-tools file pin does not match: " + Path.GetFileName(path));
     if (settled)
     {
      if (verifiedFiles.Count >= 16384) verifiedFiles.Clear();
      verifiedFiles[path] = (stamp, verifiedSha);
     }
    }
    pinShas[path] = verifiedSha;
   }
   // Reject newly dropped native libraries/scripts, including files in Python's search path.
   foreach (var path in MapPreparationFiles.Tree(bundle.Root))
    if (!path.Equals(manifestPath, StringComparison.OrdinalIgnoreCase) && !bundle.pinned.Contains(path)) throw new InvalidDataException("Map-tools contains an unpinned file: " + Path.GetFileName(path));
   bundle.Python = bundle.Pinned(manifest.GetProperty("python").GetString() ?? "");
   if (!Path.GetFileName(bundle.Python).Equals("python.exe", StringComparison.OrdinalIgnoreCase)) throw new InvalidDataException("Map-tools requires its bundled Python runtime.");
   foreach (var role in RequiredTools) bundle.Tools[role] = bundle.Pinned(manifest.GetProperty("tools").GetProperty(role).GetString() ?? "");
   if (pinShas.TryGetValue(bundle.Tools["mappings"], out var mappingsExeSha))
   {
    var mappingsDll = Path.ChangeExtension(bundle.Tools["mappings"], ".dll");
    bundle.MappingsToolSha256 = pinShas.TryGetValue(mappingsDll, out var mappingsDllSha)
     ? Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(mappingsExeSha + ":" + mappingsDllSha)))
     : mappingsExeSha;
   }
   foreach (var role in OptionalTools) if (manifest.GetProperty("tools").TryGetProperty(role, out var script)) bundle.Tools[role] = bundle.Pinned(script.GetString() ?? "");
   foreach (var (name, key) in new[] { ("MVM_BUNDLE", "dependency_root"), ("MVM_APP_BIN", "renderer_root") })
   {
    var directory = MapPreparationFiles.Relative(bundle.Root, manifest.GetProperty(key).GetString() ?? "");
    if (!Directory.Exists(directory) || !bundle.pinned.Any(p => p.StartsWith(directory + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase))) throw new InvalidDataException("Missing pinned map-tools " + key + ".");
    bundle.Environment[name] = directory;
   }
   foreach (var pair in new[] { ("MVM_AGENT_EXPORT", "export"), ("MVM_RUN_LOCKED", "guard"), ("MVM_MAP_CENSUS", "census"), ("MVM_MAP_BUILTDATA", "builtdata"), ("MVM_MAP_ENV", "environment"), ("MVM_SCENECHECK", "scene_check"), ("MVM_TEXTOOL", "texture"), ("MVM_ATLAS_CHECK", "atlas_check"), ("MVM_CHARACTER_EXPORT", "character_export"), ("MVM_ANIMATION_EXPORT", "animation_export"), ("MVM_EFFECT_EXPORT", "effect_export"), ("MVM_SOUND_EXPORT", "sound_export") }) if (bundle.Tools.TryGetValue(pair.Item2, out var program)) bundle.Environment[pair.Item1] = program;
   bundle.supported = manifest.GetProperty("supported_inputs").Clone();
   if (bundle.supported.ValueKind != JsonValueKind.Array || bundle.supported.GetArrayLength() > 128) throw new InvalidDataException("Map-tools has an invalid list of tested game versions.");
   return bundle;
  }
  catch { bundle.Dispose(); throw; }
 }
 internal static async Task<MapPreparationBundle> OpenAsync(string appRoot, MapPreparationSelection selection, CancellationToken token)
 {
  MapPreparationFiles.LocalPath(selection.InstallRoot);
  if (!string.IsNullOrWhiteSpace(selection.MappingsFile)) MapPreparationFiles.LocalPath(selection.MappingsFile);
  if (selection.Assets is null && !Regex.IsMatch(selection.NativePackage, @"\A/Game/Maps/([A-Za-z0-9_]{1,64})/\1\z") || string.IsNullOrWhiteSpace(selection.DisplayName) || selection.DisplayName.Length > 128)
   throw new InvalidDataException("Choose a map (its package looks like /Game/Maps/Rook/Rook) and a name of at most 128 characters.");
  var bundle = await OpenToolsAsync(appRoot, token).ConfigureAwait(false);
  try
  {
   if (selection.Assets is { } assets && !bundle.Tools.ContainsKey(assets.Role)) throw new InvalidDataException(assets.Missing);
   MapPreparationFiles.Disjoint(appRoot, selection.InstallRoot);
   MapPreparationFiles.Disjoint(bundle.Root, selection.InstallRoot);
   bundle.Executable = MapPreparationFiles.Inside(selection.InstallRoot, "ShooterGame/Binaries/Win64/VALORANT-Win64-Shipping.exe");
   var paks = MapPreparationFiles.Inside(selection.InstallRoot, "ShooterGame/Content/Paks");
   if (!Directory.Exists(paks) || !File.Exists(bundle.Executable)) throw new InvalidDataException("VALORANT was not found in this folder. Choose the folder that contains ShooterGame, normally Riot Games\\VALORANT\\live.");
   bundle.ExecutableSha256 = await HashExecutableAsync(bundle.Executable, token).ConfigureAwait(false);
   bundle.Environment["MVM_PAKS"] = paks; bundle.selection = selection;
   if (!string.IsNullOrWhiteSpace(selection.MappingsFile)) await bundle.UseMappingsAsync(selection.MappingsFile, token).ConfigureAwait(false);
   return bundle;
  }
  catch { bundle.Dispose(); throw; }
 }
 // Takes the mappings for this run and looks the inputs up in the list of tested game versions.
 internal async Task UseMappingsAsync(string file, CancellationToken token)
 {
  if (selection is null || !NeedsMappings) throw new InvalidOperationException("Mappings are chosen once per run.");
  if (!File.Exists(file)) throw new FileNotFoundException("The mappings file does not exist.");
  var sha = Convert.ToHexStringLower(await SHA256.HashDataAsync(Lock(file), token).ConfigureAwait(false));
  var version = supported.EnumerateArray().Where(row => MapPreparationFiles.SameSha(ExecutableSha256, row.GetProperty("executable_sha256").GetString())).ToArray();
  if (version.Length > 0 && !version.Any(row => MapPreparationFiles.SameSha(sha, row.GetProperty("mappings_sha256").GetString())))
   throw new InvalidDataException("This mappings file does not belong to the installed game version. Leave the mappings empty and Director makes the right ones.");
  var matches = version.Where(row => MapPreparationFiles.SameSha(sha, row.GetProperty("mappings_sha256").GetString()) && row.GetProperty("native_packages").EnumerateArray().Any(p => p.GetString() == selection.NativePackage)).ToArray();
  if (matches.Length > 1) throw new InvalidDataException("Map-tools lists the same game version and map more than once.");
  if (matches.Length == 1) await CheckTestedAsync(matches[0], sha, token).ConfigureAwait(false);
  Support = Tested ? "Tested with this game version." : version.Length > 0 && selection.Assets is null ? "This map was not tested with this game version." : "Not tested with this game version.";
  MappingsSha256 = sha; Environment["MVM_USMAP"] = Path.GetFullPath(file);
 }
 async Task CheckTestedAsync(JsonElement row, string mappingsSha, CancellationToken token)
 {
  var build = row.GetProperty("replay_build").GetString() ?? ""; if (!IsBuild(build)) throw new InvalidDataException("A tested game version is missing its replay build.");
  QualificationReceipt = Pinned(row.GetProperty("qualification_receipt").GetString() ?? "");
  using var qualification = JsonDocument.Parse(await ReadLockedAsync(QualificationReceipt, 1 << 20, token).ConfigureAwait(false));
  var proof = qualification.RootElement;
  if (proof.GetProperty("schema").GetString() != "mvm-map-tools-qualification-1" || proof.GetProperty("tool_version").GetString() != Version ||
   !MapPreparationFiles.SameSha(ExecutableSha256, proof.GetProperty("executable_sha256").GetString()) ||
   !MapPreparationFiles.SameSha(mappingsSha, proof.GetProperty("mappings_sha256").GetString()) || proof.GetProperty("replay_build").GetString() != build ||
   !proof.GetProperty("native_packages").EnumerateArray().Any(p => p.GetString() == selection!.NativePackage)) throw new InvalidDataException("Map-tools qualification receipt does not match the selected inputs and tool version.");
  var checks = proof.GetProperty("checks");
  foreach (var required in new[] { "native_dependencies", "mapkit_all_stages", "primary_asset_identity", "signed_archive_sample", "layer_preserving_package", "studio_inventory" })
  {
   var check = checks.GetProperty(required);
   if (check.GetProperty("passed").ValueKind != JsonValueKind.True) throw new InvalidDataException("Map-tools qualification is incomplete: " + required);
   _ = Pinned(check.GetProperty("receipt").GetString() ?? "");
  }
  ReplayBuild = build; Tested = true;
 }
 // The build name found in the installed program by the build scan of this run. A tested row must agree with it.
 internal async Task UseBuildScanAsync(string file, CancellationToken token)
 {
  using var scan = JsonDocument.Parse(await ReadLockedAsync(file, 1 << 20, token).ConfigureAwait(false)); var root = scan.RootElement;
  var builds = root.GetProperty("matches").EnumerateArray().Select(m => m.GetProperty("value").GetString() ?? "").Distinct(StringComparer.Ordinal).ToArray();
  if (root.GetProperty("schema").GetString() != "mvm-installed-native-build-scan-1" || root.GetProperty("complete_scan").ValueKind != JsonValueKind.True || builds is not [var build] || !IsBuild(build) ||
   !MapPreparationFiles.SameSha(ExecutableSha256, root.GetProperty("source_sha256").GetString())) throw new InvalidDataException("The installed game version could not be read from its program file.");
  if (Tested && build != ReplayBuild) throw new InvalidDataException("The installed program names another game version than the tested list.");
  ReplayBuild = build;
 }
 static bool IsBuild(string build) => Regex.IsMatch(build, @"\A\+\+Ares-Core\+release-[0-9]{1,3}\.[0-9]{1,3}\z");
 string Pinned(string relative)
 {
  var path = MapPreparationFiles.Relative(Root, relative);
  if (!pinned.Contains(path)) throw new InvalidDataException("Map-tools role is not pinned: " + relative);
  return path;
 }
 static async Task<string> HashExecutableAsync(string path, CancellationToken token)
 {
  // Do not hold an open FileShare.Read lease on VALORANT-Win64-Shipping.exe across multi-hour runs so Riot Client can patch;
  // build_scan and archive_sample verify executable and container integrity against this digest.
  MapPreparationFiles.LocalPath(path);
  try
  {
   await using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read, 65536, FileOptions.Asynchronous | FileOptions.SequentialScan);
   return Convert.ToHexStringLower(await SHA256.HashDataAsync(stream, token).ConfigureAwait(false));
  }
  catch (IOException error) when (IsSharingViolation(error))
  {
   throw new MapPreparationStopped("VALORANT appears to be updating in Riot Client. Wait for the update to finish and try again.");
  }
 }
 internal static bool IsSharingViolation(IOException error) => error.HResult is unchecked((int)0x80070020) or unchecked((int)0x80070021);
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
   if (LinkPaths.IsLink(current)) throw new IOException("Map preparation refuses reparse-point paths.");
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
