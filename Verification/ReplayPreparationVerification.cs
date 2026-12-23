using System.Security.Cryptography;
using System.Text.Json;

namespace ValorantMvm;

static class ReplayPreparationPaths
{
 internal static string Inside(string root, string path)
 {
  root = Path.GetFullPath(root).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
  var full = Path.GetFullPath(Path.IsPathRooted(path) ? path : Path.Combine(root, path));
  if (!full.Equals(root, StringComparison.OrdinalIgnoreCase) && !full.StartsWith(root + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase)) throw new InvalidDataException("Preparation path escapes its root");
  NoReparse(full); return full;
 }
 internal static void NoReparse(string path)
 {
  string? current = Path.GetFullPath(path);
  while (!string.IsNullOrEmpty(current))
  {
   if (LinkPaths.IsLink(current)) throw new IOException("Preparation paths cannot use reparse points");
   current = Path.GetDirectoryName(current);
  }
 }
 internal static void EnsureDirectory(string root, string path) { path = Inside(root, path); Directory.CreateDirectory(path); NoReparse(path); }
 internal static JsonDocument ReadJson(string path, int maxBytes)
 {
  NoReparse(path); using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read);
  if (stream.Length > maxBytes) throw new InvalidDataException("Preparation JSON exceeds its byte limit");
  return JsonDocument.Parse(stream, new() { MaxDepth = 48 });
 }
 internal static byte[] ReadBytes(string path, int maxBytes)
 {
  NoReparse(path); using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read);
  var length = stream.Length;
  if (length <= 0 || length > maxBytes) throw new InvalidDataException("Preparation file exceeds its byte limit or is empty");
  var bytes = new byte[(int)length]; stream.ReadExactly(bytes); return bytes;
 }
 internal static async Task<string> HashAsync(string path, CancellationToken cancellationToken)
 {
  NoReparse(path); await using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read, 64 * 1024, FileOptions.Asynchronous | FileOptions.SequentialScan);
  return Convert.ToHexString(await SHA256.HashDataAsync(stream, cancellationToken).ConfigureAwait(false)).ToLowerInvariant();
 }
 internal static bool IsSha(string? value) => value is { Length: 64 } && value.All(Uri.IsHexDigit);
}
static class ReplayPreparationVerification
{
 internal static void ValidateIdentity(ReplayPreparationRequest request, ReplayPreparationWorkerResult result)
 {
  if (result.Schema != "mvm-replay-preparation-result-1" || !string.Equals(request.SourceSha256, result.SourceSha256, StringComparison.OrdinalIgnoreCase) || request.SourceBytes != result.SourceBytes || request.ToolVersion != result.ToolVersion) throw new InvalidDataException("Preparation result source/tool identity does not match its request");
  if (result.LogPaths.Length > 64 || (result.UnavailableLayers.ValueKind == JsonValueKind.Array && result.UnavailableLayers.GetArrayLength() > 64) || (result.UnavailableLayers.ValueKind == JsonValueKind.Object && result.UnavailableLayers.EnumerateObject().Count() > 64)) throw new InvalidDataException("Preparation result list exceeds its limit");
  foreach (var path in result.LogPaths) ReplayPreparationPaths.Inside(request.AttemptRoot, path);
 }
 static void ValidateMapPin(ReplayPreparationRequest request, PreparedMapPin mapPin, string? codename, string build)
 {
  var locations = request.Inventory.Maps
   .Where(candidate => !candidate.Placeholder && candidate.Codename == codename && candidate.NativePackage == mapPin.NativePackage &&
    candidate.ReplayBuilds?.Contains(build, StringComparer.Ordinal) == true &&
    string.Equals(candidate.ManifestSha256, mapPin.ManifestSha256, StringComparison.OrdinalIgnoreCase) &&
    Path.IsPathFullyQualified(candidate.ManifestPath))
   .Select(candidate => Path.GetFullPath(candidate.ManifestPath));
  if (mapPin.ManifestPath is { } location
   ? !locations.Contains(location, StringComparer.OrdinalIgnoreCase)
   : locations.Distinct(StringComparer.OrdinalIgnoreCase).Take(2).Count() != 1)
   throw new InvalidDataException("Prepared replay map differs from the request asset inventory.");
 }
 internal static async Task<byte[]> ValidateAsync(ReplayPreparationRequest request, ReplayPreparationWorkerResult result, CancellationToken cancellationToken)
 {
  ValidateIdentity(request, result);
  if (result.Status != "ready" || !result.ParserCompleted || result.ParserDiagnostics != 0 || !ReplayPreparationPaths.IsSha(result.PublishedManifestSha256) || string.IsNullOrWhiteSpace(result.PublishedManifestPath)) throw new InvalidDataException("Preparation did not provide a completed clean parser and pinned publication");
  var manifest = ReplayPreparationPaths.Inside(request.PublishRoot, result.PublishedManifestPath);
  if (!string.Equals(manifest, Path.Combine(Path.GetFullPath(request.PublishRoot), request.SourceSha256, "replay-manifest.json"), StringComparison.OrdinalIgnoreCase)) throw new InvalidDataException("Published replay is not at its exact-SHA cache destination");
  cancellationToken.ThrowIfCancellationRequested();
  var manifestBytes = ReplayPreparationPaths.ReadBytes(manifest, 4 * 1024 * 1024);
  if (!string.Equals(Convert.ToHexStringLower(SHA256.HashData(manifestBytes)), result.PublishedManifestSha256, StringComparison.OrdinalIgnoreCase)) throw new InvalidDataException("Published replay manifest hash does not match");
  using var document = JsonDocument.Parse(manifestBytes, new() { MaxDepth = 48 }); var root = document.RootElement;
  if (root.GetProperty("schema").GetString() != "mvm-replay-pack-1" || root.GetProperty("source_sha256").GetString() != request.SourceSha256 || root.GetProperty("source_bytes").GetInt64() != request.SourceBytes || root.GetProperty("tool_version").GetString() != request.ToolVersion) throw new InvalidDataException("Published replay identity does not match its source/tool");
  if (root.GetProperty("parser_completed").ValueKind != JsonValueKind.True || root.GetProperty("parser_diagnostics").GetInt32() != 0) throw new InvalidDataException("Published replay parser was incomplete or reported diagnostics");
  var map = root.GetProperty("map");
  var build = root.GetProperty("build").GetString() ?? "";
  var codename = map.GetProperty("codename").GetString();
  var standIns = ReplayPacks.ReadStandIns(Path.GetDirectoryName(manifest)!, root, codename ?? "");
  if (standIns is not null && request.Inventory.StandIns != true) throw new InvalidDataException("Published replay uses stand-ins that were not asked for.");
  var mapPin = ReplayPacks.ReadMapPin(root, map, build);
  if (mapPin is null && standIns?.FlatMap is null) throw new InvalidDataException("Prepared replay is missing its map inventory receipt.");
  if (mapPin is not null) ValidateMapPin(request, mapPin, codename, build);
  if (PreparedAgentSelection.Read(root) is { } selection)
  {
   var inventory = request.Inventory.Agents.ToLookup(agent => Path.GetFullPath(agent.ManifestPath), StringComparer.OrdinalIgnoreCase);
   if (selection.Pins.Any(pin => !inventory[pin.ManifestPath].Any(agent => string.Equals(agent.ManifestSha256, pin.ManifestSha256, StringComparison.OrdinalIgnoreCase))))
    throw new InvalidDataException("Prepared agent selection differs from the request asset inventory.");
  }
  var counts = root.GetProperty("counts");
  var players = counts.GetProperty("players").GetInt32();
  if (!MatchTeams.CountValid(players) || counts.GetProperty("rounds").GetInt32() <= 0 || counts.GetProperty("track_samples").GetInt32() < 2 * players) throw new InvalidDataException("Published replay has empty or invalid match counts");
  var files = root.GetProperty("files"); if (files.ValueKind != JsonValueKind.Array || files.GetArrayLength() is < 1 or > 4096) throw new InvalidDataException("Published replay has no bounded file pins");
  var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase); var directory = Path.GetDirectoryName(manifest)!; long total = 0;
  foreach (var file in files.EnumerateArray())
  {
   cancellationToken.ThrowIfCancellationRequested();
   var relative = file.GetProperty("path").GetString(); if (string.IsNullOrWhiteSpace(relative) || Path.IsPathRooted(relative)) throw new InvalidDataException("Published file pin must be relative");
   var path = ReplayPreparationPaths.Inside(directory, relative); var pin = file.GetProperty("sha256").GetString(); var bytes = file.GetProperty("bytes").GetInt64();
   if (bytes <= 0 || bytes > 1024L * 1024 * 1024 || (total += bytes) > 1024L * 1024 * 1024) throw new InvalidDataException("Published replay exceeds its byte budget");
   if (!seen.Add(path) || !ReplayPreparationPaths.IsSha(pin) || bytes <= 0 || new FileInfo(path).Length != bytes || !string.Equals(await ReplayPreparationPaths.HashAsync(path, cancellationToken).ConfigureAwait(false), pin, StringComparison.OrdinalIgnoreCase)) throw new InvalidDataException("Published replay file pin or byte count does not match");
  }
  if (standIns?.FlatMap is { } flat && !(seen.Contains(flat.ManifestPath!) && seen.Contains(flat.ScenePath))) throw new InvalidDataException("Published flat map is not pinned with the replay");
  return manifestBytes;
 }
}

static class ReplayPreparationAttemptCleanup
{
 internal sealed record Report(string Status, int DeletedFiles, long DeletedBytes, string? Reason = null);
 // Never walks history, other attempts, prepared matches or published packs. Preflight the whole
 // small top-level export set before unlinking any file; a reparse/escape refuses the entire cleanup.
 internal static Report DeleteAcceptedStreams(ReplayPreparationRequest request, ReplayPreparationWorkerResult result, string attemptsRoot, string receiptPath)
 {
  ReplayPreparationVerification.ValidateIdentity(request, result);
  if (result.Status != "ready" || !result.ParserCompleted || result.ParserDiagnostics != 0 || !ReplayPreparationPaths.IsSha(request.SourceSha256) || !ReplayPreparationPaths.IsSha(result.PublishedManifestSha256)) throw new InvalidDataException("Only a clean accepted Ready attempt can prune native streams");
  var cache = Path.GetDirectoryName(ReplayPreparationPaths.Inside(request.OutputRoot, request.PublishRoot))!;
  var expectedAttempts = ReplayPreparationPaths.Inside(cache, "attempts");
  if (!string.Equals(ReplayPreparationPaths.Inside(request.OutputRoot, attemptsRoot), expectedAttempts, StringComparison.OrdinalIgnoreCase)) throw new InvalidDataException("Cleanup attempts root differs from its cache");
  var attempt = ReplayPreparationPaths.Inside(expectedAttempts, request.AttemptRoot);
  if (!string.Equals(Path.GetDirectoryName(attempt), expectedAttempts, StringComparison.OrdinalIgnoreCase)) throw new InvalidDataException("Cleanup requires the current direct child attempt");
  var name = Path.GetFileName(attempt); var prefix = request.SourceSha256[..12] + "-";
  if (!name.StartsWith(prefix, StringComparison.OrdinalIgnoreCase) || name.Length != prefix.Length + 32 || !name[prefix.Length..].All(Uri.IsHexDigit)) throw new InvalidDataException("Cleanup attempt name is not an owned job");
  var expectedReceipt = ReplayPreparationPaths.Inside(cache, Path.Combine("records", request.SourceSha256 + "-" + request.ToolVersion + ".json"));
  if (!string.Equals(ReplayPreparationPaths.Inside(request.OutputRoot, receiptPath), expectedReceipt, StringComparison.OrdinalIgnoreCase)) throw new InvalidDataException("Cleanup Ready receipt escaped its cache");
  using var document = ReplayPreparationPaths.ReadJson(expectedReceipt, 1024 * 1024);
  var accepted = document.RootElement.Deserialize<ReplayPreparationWorkerResult>(ReplayPreparationJson.Options) ?? throw new InvalidDataException("Cleanup requires an atomic Ready receipt");
  ReplayPreparationVerification.ValidateIdentity(request, accepted);
  if (accepted.Status != "ready" || !accepted.ParserCompleted || accepted.ParserDiagnostics != 0 || accepted.PublishedManifestPath != result.PublishedManifestPath || accepted.PublishedManifestSha256 != result.PublishedManifestSha256) throw new InvalidDataException("Cleanup receipt does not match the accepted publication");
  var export = ReplayPreparationPaths.Inside(attempt, Path.Combine("work", "export"));
  if (!Directory.Exists(export)) return new("not_present", 0, 0);
  var files = Directory.EnumerateFiles(export, "*", SearchOption.TopDirectoryOnly).Take(65).ToArray();
  if (files.Length > 64) throw new InvalidDataException("Cleanup export entry count exceeds its bound");
  var streams = new List<(string Path, long Bytes)>(); long bytes = 0;
  foreach (var file in files)
  {
   var fileName = Path.GetFileName(file);
   if (!fileName.EndsWith(".ndjson", StringComparison.OrdinalIgnoreCase) && !fileName.EndsWith(".ndjson.gz", StringComparison.OrdinalIgnoreCase)) continue;
   var path = ReplayPreparationPaths.Inside(export, file); var size = new FileInfo(path).Length;
   if (size < 0 || size > 2L * 1024 * 1024 * 1024 || (bytes += size) > 2L * 1024 * 1024 * 1024) throw new InvalidDataException("Cleanup native stream bytes exceed their bound");
   streams.Add((path, size));
  }
  foreach (var stream in streams) File.Delete(ReplayPreparationPaths.Inside(export, stream.Path));
  return new("completed", streams.Count, bytes);
 }
}
