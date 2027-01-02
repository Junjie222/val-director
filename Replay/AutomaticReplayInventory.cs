using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace ValorantMvm;

// Compatibility is an explicit receipt for the currently recovered assets, not a codename-to-future-build guess.
// The worker rechecks manifest and asset pins before Ready. This provider reuses file stamps between scans and hashes
// declared lightmap payloads only when their own stamps change.
static class AutomaticReplayInventory
{
 const string CurrentBuild = "++Ares-Core+release-13.08";
 const string BodyManifestSha256 = "3fdb85cd1acd7cd94a27e527bb29c84c96b18cbe9a0450b8942a426fbef5c731";
 const string PovManifestSha256 = PovRigAnimation.ManifestSha256;
 internal const string PittReceiptName = ".automatic-replay-pitt-map.json";
 static readonly object gate = new();
 sealed record LightmapDigest(string Stamp, string? Sha256);
 sealed record Cached(string Generation, IReadOnlyList<string> Dependencies, ReplayPreparationInventory Inventory,
  Dictionary<string, LightmapDigest> LightmapDigests, bool RetryLightmaps);
 sealed record KnownMap(string Code, string Package, string ManifestSha256, string SceneSha256, string Evidence);
 static readonly Dictionary<string, Cached> cache = new(StringComparer.OrdinalIgnoreCase);
 static readonly KnownMap[] knownMaps =
 [
  new("Triad", "/Game/Maps/Triad/Triad", "6deb56dc4e0bb13bda7d396787ade2700455d39ea438ba22a78946ee7e01a5f0",
   "3a5a2ec910ea67b40756e20693e4899868bfc3abd9352d68d6b29db33926fbb8",
   "Header-only observation 2026-10-25 of a development replay's map header and the prepared scene manifest."),
  new("Rook", "/Game/Maps/Rook/Rook", "ed91bbedfa346d4a1e8cba0fa9fe750318b10b469d11cbfee9623c4801005795",
   "a84bef58e834b4caf206e45bfe352263ff5239b43168cef5725ebc0def78c690",
   "Header-only observation 2026-10-25 of a development replay's prepared replay manifest.")
 ];

 internal static ReplayPreparationInventory Create(string appRoot, Func<string, string, string, bool>? lightmapValidator = null)
 {
  appRoot = Path.GetFullPath(appRoot).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
  ReplayPreparationPaths.NoReparse(appRoot);
  if (!Directory.Exists(appRoot)) throw new DirectoryNotFoundException("Replay preparation application root is missing.");
  lock (gate)
  {
   var files = Manifests(appRoot);
   string StampForApp(string path) => Stamp(path, appRoot);
   var fileStamps = files.ToDictionary(path => path, StampForApp, StringComparer.OrdinalIgnoreCase);
   cache.TryGetValue(appRoot, out var previous);
   // Explicit validators are scoped to this call and never consume or populate the default cache.
   if (lightmapValidator is not null) previous = null;
   var generation = Generation(files, previous?.Dependencies ?? [], path => fileStamps.TryGetValue(path, out var stamp) ? stamp : StampForApp(path));
   if (previous is { RetryLightmaps: false } && previous.Generation == generation) return previous.Inventory;
   var maps = new List<ReplayPreparationMap>();
   var agents = new List<ReplayPreparationAgent>();
   var dependencies = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
   var lightmapDigests = previous is null ? new(StringComparer.OrdinalIgnoreCase)
    : new Dictionary<string, LightmapDigest>(previous.LightmapDigests, StringComparer.OrdinalIgnoreCase);
   var retryLightmaps = false;
   bool CheckLightmaps(string path, string pin, string scenePin)
   {
    if (lightmapValidator is not null) return lightmapValidator(path, pin, scenePin);
    try
    {
     using var bindings = SourceLightmaps.ReadBindings(path, pin, scenePin, 16 << 20);
     var atlas = SourceLightmaps.ReadSidecar(bindings.RootElement.GetProperty("Atlas"));
     var uv = SourceLightmaps.ReadSidecar(bindings.RootElement.GetProperty("Uv"));
     var folder = Path.GetDirectoryName(path)!;
     // Record both locations before checking either file, including when they are missing.
     var atlasPath = TrackDependency(folder, atlas.File, dependencies);
     var uvPath = TrackDependency(folder, uv.File, dependencies);
     return CheckSidecar(atlasPath, atlas.Sha256) && CheckSidecar(uvPath, uv.Sha256);
    }
    catch (Exception error) when (error is IOException or UnauthorizedAccessException)
    {
     retryLightmaps = true;
     return false;
    }
   }
   bool CheckSidecar(string path, string pin)
   {
    if (!File.Exists(path)) return false;
    var stamp = dependencies[path];
    if (lightmapDigests.TryGetValue(path, out var previousDigest) && previousDigest.Stamp == stamp)
     return previousDigest.Sha256 == pin;
    ReplayPreparationPaths.NoReparse(path);
    using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read, 64 << 10, FileOptions.SequentialScan);
    var sha = stream.Length <= Array.MaxLength ? Convert.ToHexStringLower(SHA256.HashData(stream)) : null;
    if (Stamp(path) != stamp) { retryLightmaps = true; return false; }
    lightmapDigests[path] = new(stamp, sha);
    return sha == pin;
   }
   AddPitt(appRoot, maps, dependencies, CheckLightmaps);
   foreach (var pittReceipt in PreparationStorage.PittReceiptPaths(appRoot)) fileStamps[pittReceipt] = StampForApp(pittReceipt);
   foreach (var path in files)
   {
    try
    {
     var supplemental = string.Equals(Path.GetFileName(path), "agents-manifest.json", StringComparison.OrdinalIgnoreCase);
     var (manifest, pin) = supplemental ? ReadAgentManifest(path) : ReadManifest(path);
     using (manifest)
     {
      var value = manifest.RootElement;
      var schema = Text(value, "schema");
      if (supplemental != (schema == "mvm-agent-pack-1")) continue;
      if (schema == "mvm-map-pack-1")
      {
       if (value.TryGetProperty("placeholder", out var placeholder) && placeholder.GetBoolean()) continue;
       if (value.TryGetProperty("native_compatibility", out _))
       {
        var registered = RegisteredMap(value, path, pin, dependencies, CheckLightmaps);
        if (registered is not null) maps.Add(registered);
        continue;
       }
       var known = knownMaps.FirstOrDefault(m => m.Code == Text(value, "codename") && m.ManifestSha256 == pin);
       if (known is null) continue;
       if (!value.TryGetProperty("scene", out var scene) || Text(scene, "sha256") != known.SceneSha256 || !MapFilesExist(value, Path.GetDirectoryName(path)!, dependencies, CheckLightmaps)) continue;
       maps.Add(new(known.Code, path, pin, false, known.Package, [CurrentBuild],
        known.Evidence + " Exact recovered map-manifest and scene pins only; no compatibility beyond " + CurrentBuild + " or native visual parity is claimed."));
      }
      else if (schema is "mvm-player-assets-1" or "mvm-pov-rigs-1" or "mvm-agent-pack-1")
      {
       if (schema == "mvm-player-assets-1" && (path != Path.Combine(appRoot, "source-players", "players-manifest.json") || pin != BodyManifestSha256)) continue;
       if (schema == "mvm-pov-rigs-1" && (path != Path.Combine(appRoot, "source-pov", "pov-manifest.json") || pin != PovManifestSha256)) continue;
       var root = Path.GetDirectoryName(path)!;
       if (schema == "mvm-agent-pack-1")
       {
        _ = AgentReplayBuilds(value);
        ReplayPacks.ValidateAgentEntries(value, root);
       }
       var (bodyCodes, povCodes) = AgentRoles(value, schema, root, dependencies);
       // Older workers read Codes only. Keep their original same-manifest coverage rule.
       var codes = schema == "mvm-agent-pack-1" ? bodyCodes.Intersect(povCodes, StringComparer.Ordinal).ToArray() : bodyCodes.Concat(povCodes).ToArray();
       agents.Add(new(path, pin, codes) { BodyCodes = bodyCodes, PovCodes = povCodes });
      }
     }
    }
    catch (Exception error) when (error is IOException or UnauthorizedAccessException or JsonException or InvalidDataException or InvalidOperationException or KeyNotFoundException or FormatException or ArgumentException)
    {
     // A missing/changed/malformed manifest contributes no advertised assets; the worker reports the missing requirement.
    }
   }
   var dependencyList = dependencies.Keys.Order(StringComparer.OrdinalIgnoreCase).ToArray();
   // Record the observed stamps. A repair during discovery is picked up on the next scan.
   generation = Generation(files, dependencyList, path => fileStamps.TryGetValue(path, out var stamp) ? stamp : dependencies[path]);
   var inventory = new ReplayPreparationInventory(maps.ToArray(), agents.ToArray())
   { AgentSelection = "desktop-order-1", StandIns = true, AssetRevision = Hash(Encoding.UTF8.GetBytes(generation)) };
   foreach (var path in lightmapDigests.Keys.Where(path => !dependencies.ContainsKey(path)).ToArray()) lightmapDigests.Remove(path);
   if (lightmapValidator is null) cache[appRoot] = new(generation, dependencyList, inventory, lightmapDigests, retryLightmaps);
   return inventory;
  }
 }

 static string Generation(IEnumerable<string> manifests, IEnumerable<string> dependencies, Func<string, string> stamp) =>
  string.Join("\n", manifests.Concat(dependencies).Distinct(StringComparer.OrdinalIgnoreCase).Select(stamp));

 static string[] Manifests(string appRoot) =>
 [
   .. PackManifests(appRoot, "map-manifest.json").Concat(PreparationStorage.PittReceiptPaths(appRoot)).Order(StringComparer.OrdinalIgnoreCase),
   Path.Combine(appRoot, "source-players", "players-manifest.json"),
   Path.Combine(appRoot, "source-pov", "pov-manifest.json"),
   .. AgentManifests(appRoot)
 ];

 internal static string[] AgentManifests(string appRoot) => PackManifests(appRoot, "agents-manifest.json");

 static string[] PackManifests(string appRoot, string name)
 {
  var files = new List<string>();
  var options = new EnumerationOptions { RecurseSubdirectories = true, MaxRecursionDepth = 6, IgnoreInaccessible = true, AttributesToSkip = FileAttributes.System };
  foreach (var packs in ReplayPacks.AssetRoots(appRoot))
  {
   try
   {
    ReplayPreparationPaths.NoReparse(packs);
    files.AddRange(Directory.EnumerateFiles(packs, name, options).Where(path => !LinkPaths.HasLink(path, packs)).Order(StringComparer.OrdinalIgnoreCase));
   }
   catch (Exception error) when (error is IOException or UnauthorizedAccessException or InvalidDataException)
   {
    // A root can disappear during discovery or resolve through a reparse point.
   }
  }
  return files.Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
 }

 static string Stamp(string path) => Stamp(path, null);
 static string Stamp(string path, string? appRoot)
 {
  var key = path;
  if (appRoot is { Length: > 0 })
  {
   var prefix = appRoot.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar) + Path.DirectorySeparatorChar;
   if (path.StartsWith(prefix, StringComparison.OrdinalIgnoreCase)) key = "<app>\\" + path[prefix.Length..];
  }
  try
  {
   ReplayPreparationPaths.NoReparse(path);
   var file = new FileInfo(path);
   return key + "|" + (file.Exists ? $"{file.Length}|{file.LastWriteTimeUtc.Ticks}|{file.CreationTimeUtc.Ticks}" : "missing");
  }
  catch (Exception error) when (error is IOException or UnauthorizedAccessException) { return key + "|unavailable"; }
 }

 internal static (JsonDocument Manifest, string Sha256) ReadAgentManifest(string path) => ReadManifest(path, 4 * 1024 * 1024);

 internal static (JsonDocument Manifest, string Sha256) ReadManifest(string path, int maxBytes = 16 * 1024 * 1024)
 {
  ReplayPreparationPaths.NoReparse(path);
  using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read);
  if (stream.Length < 2 || stream.Length > maxBytes) throw new InvalidDataException("Asset inventory manifest exceeds its byte limit.");
  using var bytes = new MemoryStream((int)stream.Length); stream.CopyTo(bytes);
  var data = bytes.ToArray();
  return (JsonDocument.Parse(data, new() { MaxDepth = 48 }), Hash(data));
 }

 static string Text(JsonElement value, string key) => value.ValueKind == JsonValueKind.Object && value.TryGetProperty(key, out var item) && item.ValueKind == JsonValueKind.String ? item.GetString() ?? "" : "";
 static (string[] Bodies, string[] Pov) AgentRoles(JsonElement manifest, string schema, string root, IDictionary<string, string> dependencies)
 {
  static bool Pinned(JsonElement entry, string name) =>
   entry.ValueKind == JsonValueKind.Object && entry.TryGetProperty(name, out var value) && Reference(value);
  string[] Complete(string key, bool body)
  {
   var codes = new HashSet<string>(StringComparer.Ordinal);
   if (!manifest.TryGetProperty(key, out var entries) || entries.ValueKind != JsonValueKind.Array) return [];
   foreach (var entry in entries.EnumerateArray())
   {
    var code = Text(entry, "code");
    if (code.Length is not (> 0 and <= 64) || !code.All(c => char.IsAsciiLetterOrDigit(c) || c == '_')) continue;
    if (!Pinned(entry, "rig") || body && (!Pinned(entry, "appearance") || !Pinned(entry, "skeleton"))) continue;
    if (!body && (!entry.TryGetProperty("materials", out var materials) || materials.ValueKind != JsonValueKind.Array ||
     materials.GetArrayLength() == 0 || materials.EnumerateArray().Any(material => !Pinned(material, "base_color")))) continue;
    try { if (ReferencedFilesExist(entry, root, dependencies)) codes.Add(code); }
    catch (Exception error) when (error is IOException or UnauthorizedAccessException or InvalidDataException or ArgumentException)
    {
     // Keep the declared candidate for ordered selection, even if its assets cannot be advertised as complete.
    }
   }
   return codes.Order(StringComparer.Ordinal).ToArray();
  }
  if (schema == "mvm-player-assets-1") return (Complete("agents", true), []);
  if (schema == "mvm-pov-rigs-1") return ([], Complete("agents", false));
  return (Complete("players", true), Complete("pov", false));
 }

 static string TrackDependency(string root, string relative, IDictionary<string, string> dependencies)
 {
  var path = ReplayPacks.Inside(root, relative);
  if (!dependencies.ContainsKey(path)) dependencies.Add(path, Stamp(path));
  ReplayPreparationPaths.NoReparse(path);
  return path;
 }

 static bool ReferencedFilesExist(JsonElement value, string root, IDictionary<string, string> dependencies)
 {
  if (value.ValueKind == JsonValueKind.Object)
  {
   if (value.TryGetProperty("file", out var file) && value.TryGetProperty("sha256", out var pin))
   {
    if (file.ValueKind != JsonValueKind.String || !ReplayPreparationPaths.IsSha(pin.GetString())) return false;
    var relative = file.GetString()!;
    if (Path.IsPathRooted(relative)) return false;
    return File.Exists(TrackDependency(root, relative, dependencies));
   }
   foreach (var property in value.EnumerateObject())
    if (property.Name is not ("source" or "tools" or "layer_sources") && !ReferencedFilesExist(property.Value, root, dependencies)) return false;
  }
  else if (value.ValueKind == JsonValueKind.Array)
   foreach (var child in value.EnumerateArray()) if (!ReferencedFilesExist(child, root, dependencies)) return false;
  return true;
 }

 static bool MapFilesExist(JsonElement manifest, string root, IDictionary<string, string> dependencies, Func<string, string, string, bool> checkLightmaps)
 {
  // Match DataPacks.ReadMap: provenance such as layer_sources and derived_layers is not runtime content.
  if (!manifest.TryGetProperty("scene", out var scene) || !ReferencedFilesExist(scene, root, dependencies)) return false;
  if (!manifest.TryGetProperty("layers", out var layers)) return true;
  if (!ReferencedFilesExist(layers, root, dependencies)) return false;
  if (layers.ValueKind != JsonValueKind.Object || !layers.TryGetProperty("lightmaps", out var lightmaps) || lightmaps.ValueKind != JsonValueKind.Object) return true;
  return Reference(lightmaps) && checkLightmaps(TrackDependency(root, Text(lightmaps, "file"), dependencies), Text(lightmaps, "sha256"), Text(scene, "sha256"));
 }

 static ReplayPreparationMap? RegisteredMap(JsonElement manifest, string path, string manifestPin, IDictionary<string, string> dependencies, Func<string, string, string, bool> checkLightmaps)
 {
  var code = Text(manifest, "codename");
  if (code.Length is not (> 0 and <= 64) || !code.All(c => char.IsAsciiLetterOrDigit(c) || c == '_')) return null;
  var claim = manifest.GetProperty("native_compatibility");
  if (claim.ValueKind != JsonValueKind.Object) return null;
  var package = Text(claim, "native_package");
  if (package != "/Game/Maps/" + code + "/" + code || !Builds(claim, out var builds)) return null;
  var basis = Text(claim, "basis");
  if (string.IsNullOrWhiteSpace(basis) || basis.Length > 4096) return null;
  if (!manifest.TryGetProperty("scene", out var scene) || !Reference(scene)) return null;
  if (!claim.TryGetProperty("evidence", out var evidence) || !Reference(evidence)) return null;
  var relative = Text(evidence, "file");
  if (Path.IsPathRooted(relative)) return null;
  var root = Path.GetDirectoryName(path)!;
  // Track invalid and missing proofs too: replacing/restoring them must invalidate the cached inventory.
  var evidencePath = TrackDependency(root, relative, dependencies);
  if (!File.Exists(evidencePath)) return null;
  var (document, evidencePin) = ReadManifest(evidencePath, 1024 * 1024);
  using (document)
  {
   var proof = document.RootElement;
   if (evidencePin != Text(evidence, "sha256") || Text(proof, "schema") != "mvm-map-compatibility-evidence-1" ||
    Text(proof, "codename") != code || Text(proof, "native_package") != package || !Builds(proof, out var observedBuilds) || !builds.SequenceEqual(observedBuilds)) return null;
   if (proof.TryGetProperty("scene_sha256", out _) && Text(proof, "scene_sha256") != Text(scene, "sha256")) return null;
   if (Text(proof, "kind") is not ("source_native_metadata" or "source_replay_header")) return null;
   var propertyProof = Text(proof, "native_property_proof");
   if (string.IsNullOrWhiteSpace(propertyProof) || propertyProof.Length > 32768) return null;
   if (!proof.TryGetProperty("property_chain", out var chain) || chain.ValueKind != JsonValueKind.Array || chain.GetArrayLength() is < 1 or > 512) return null;
   foreach (var property in chain.EnumerateArray())
   {
    if (property.ValueKind != JsonValueKind.Object || !property.TryGetProperty("source", out var source) || !Reference(source) ||
     Text(source, "file").Length > 32768 || Text(property, "json_pointer") is not { Length: > 0 and <= 4096 } pointer ||
     !pointer.StartsWith('/') || !property.TryGetProperty("value", out _)) return null;
   }
   // Native source property chains are retained as evidence; their historical/source paths are never opened here.
  }
  if (!manifest.TryGetProperty("layers", out var layers) || layers.ValueKind != JsonValueKind.Object || !layers.EnumerateObject().Any() ||
   !MapFilesExist(manifest, root, dependencies, checkLightmaps)) return null;
  return new(code, path, manifestPin, false, package, builds,
   basis + " Pinned native compatibility evidence: " + relative + " SHA-256 " + evidencePin + ". Only the explicitly observed full replay builds are registered; native visual parity is separate.");
 }

 static bool Reference(JsonElement value) => value.ValueKind == JsonValueKind.Object &&
  Text(value, "file") is { Length: > 0 and <= 32768 } file && !string.IsNullOrWhiteSpace(file) && !file.Contains('\0') && Text(value, "sha256") is { Length: 64 } pin &&
  pin.All(c => c is >= '0' and <= '9' or >= 'a' and <= 'f');

 internal static string[]? AgentReplayBuilds(JsonElement manifest)=>OptionalReplayBuilds(manifest,"Agent pack");

 internal static bool IsFullReplayBuild(string build)=>System.Text.RegularExpressions.Regex.IsMatch(build,
  @"\A\+\+Ares-Core\+release-[0-9]{1,3}\.[0-9]{1,3}\z",System.Text.RegularExpressions.RegexOptions.CultureInvariant);

 internal static string[]? OptionalReplayBuilds(JsonElement manifest,string source)
 {
  if (manifest.ValueKind!=JsonValueKind.Object) throw new InvalidDataException(source+" manifest must be a JSON object.");
  if (!manifest.TryGetProperty("replay_builds", out _)) return null;
  if (!Builds(manifest, out var builds)) throw new InvalidDataException(source+" replay_builds must list distinct full replay patch names.");
  return builds;
 }

 static bool Builds(JsonElement value, out string[] builds)
 {
  builds = [];
  if (!value.TryGetProperty("replay_builds", out var entries) || entries.ValueKind != JsonValueKind.Array || entries.GetArrayLength() is < 1 or > 16) return false;
  var found = new HashSet<string>(StringComparer.Ordinal);
  foreach (var entry in entries.EnumerateArray())
  {
   if (entry.ValueKind != JsonValueKind.String || entry.GetString() is not { } build || !IsFullReplayBuild(build) || !found.Add(build)) return false;
  }
  builds = found.Order(StringComparer.Ordinal).ToArray(); return true;
 }

 static void AddPitt(string appRoot, List<ReplayPreparationMap> maps, IDictionary<string, string> dependencies, Func<string, string, string, bool> checkLightmaps)
 {
  var bytes = JsonSerializer.SerializeToUtf8Bytes(new
  {
   schema = "mvm-map-pack-1", codename = "Pitt", name = "Pearl", placeholder = false,
   note = "Pinned built-in Pearl scene and recovered layers. Native visual parity remains separately unverified.",
   scene = new { file = "playback-data/B Site Replay Slice.glb", sha256 = ReplayClip.ExpectedSceneSha256, leaves = 9271, triangle_cap = 3_200_000 },
   layers = MapPack.PittLayers(),
   play_area = new { min_cm = new[] { -10000, -16000, -9000 }, max_cm = new[] { 21000, 16000, 11000 } },
   source = new
   {
    replay = "playback-data/owned.vrf", replay_sha256 = ReplayClip.ExpectedReplaySha256, native_package = "/Game/Maps/Pitt/Pitt", replay_build = CurrentBuild,
    basis = "Header-only observation 2026-10-25 plus the ReplayClip.cs and DataPacks.cs built-in scene/layer pins."
   }
  }, ReplayPreparationJson.Options);
  using var manifest = JsonDocument.Parse(bytes);
  try { if (!MapFilesExist(manifest.RootElement, appRoot, dependencies, checkLightmaps)) return; }
  catch (Exception error) when (error is IOException or UnauthorizedAccessException or InvalidDataException or JsonException or InvalidOperationException or KeyNotFoundException or ArgumentException) { return; }
  string? path = null;
  try
  {
   if (PreparationStorage.AvailableRoot(appRoot) is { } workspace)
   {
    var receipt = PreparationStorage.ToolOutput(appRoot, workspace, PreparationStorage.PittReceiptPath(appRoot));
    PreparationStorage.EnsureDirectory(workspace, PreparationStorage.ToolOutput(appRoot, workspace, Path.GetDirectoryName(receipt)!));
    WriteChanged(PreparationStorage.ToolOutput(appRoot, workspace, receipt), bytes);
    path = receipt;
   }
  }
  catch (Exception error) when (error is IOException or UnauthorizedAccessException or InvalidDataException or ArgumentException or NotSupportedException or JsonException or InvalidOperationException)
  { /* Optional compatibility synthesis must not hide other inventory. */ }
  if (path is null)
  {
   try
   {
    path = Path.Combine(appRoot, PittReceiptName);
    if (!File.Exists(path) || !ReplayPreparationPaths.ReadBytes(path, 4 << 20).AsSpan().SequenceEqual(bytes)) return;
   }
   catch (Exception error) when (error is IOException or UnauthorizedAccessException or InvalidDataException or ArgumentException or NotSupportedException) { return; }
  }
  maps.Add(new("Pitt", path, Hash(bytes), false, "/Game/Maps/Pitt/Pitt", [CurrentBuild],
   "Header-only observation 2026-10-25 of owned replay " + ReplayClip.ExpectedReplaySha256 + "; built-in ReplayClip/DataPacks scene/layer pins and pinned metadata inventory are recorded in the generated receipt. Only " + CurrentBuild + " is advertised; native visual parity is separate.") { AssetRoot = appRoot });
 }

 static void WriteChanged(string path, byte[] bytes)
 {
  ReplayPreparationPaths.NoReparse(path);
  if (File.Exists(path))
  {
   using var current = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read);
   if (current.Length == bytes.Length)
   {
    var previous = new byte[bytes.Length]; current.ReadExactly(previous);
    if (previous.AsSpan().SequenceEqual(bytes)) return;
   }
  }
  var temporary = path + "." + Guid.NewGuid().ToString("N")[..8] + ".tmp";
  try
  {
   using (var output = new FileStream(temporary, FileMode.CreateNew, FileAccess.Write, FileShare.None, 4096, FileOptions.WriteThrough)) { output.Write(bytes); output.Flush(true); }
   ReplayPreparationPaths.NoReparse(path); File.Move(temporary, path, true);
  }
  finally { if (File.Exists(temporary)) File.Delete(temporary); }
 }

 static string Hash(byte[] bytes) => Convert.ToHexString(SHA256.HashData(bytes)).ToLowerInvariant();
}
