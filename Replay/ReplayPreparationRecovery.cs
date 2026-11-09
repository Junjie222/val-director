using System.Text.Json;

namespace ValorantMvm;

static class ReplayPreparationRecovery
{
 internal sealed record CachedSource(string Sha256, long Bytes, string SourcePath, string ManifestPath);
 internal sealed record RecoveryResult(IReadOnlyList<CachedSource> Sources, IReadOnlyDictionary<string, string> Errors);
 // Cached copies are merely input candidates. Current worker pins and actual desktop loaders still
 // have to validate the complete pack before the host can expose it as an accepted replay.
 internal static Task<RecoveryResult> FindCachedSourcesAsync(string appRoot, string cacheRoot, CancellationToken cancellationToken) => Task.Run(async () =>
 {
  var packs = PacksRoot(appRoot, cacheRoot); var sources = new List<CachedSource>(); var errors = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
  if (!Directory.Exists(packs)) return new RecoveryResult(sources, errors);
  var directories = Directory.EnumerateDirectories(packs, "*", SearchOption.TopDirectoryOnly).Take(129).ToArray();
  if (directories.Length > 128) errors["*"] = "Startup replay cache recovery is limited to 128 directories; a saved project's exact SHA can still be checked on demand.";
  foreach (var directory in directories.Take(128).Order(StringComparer.OrdinalIgnoreCase))
  {
   cancellationToken.ThrowIfCancellationRequested(); var sha = Path.GetFileName(directory);
   if (!ReplayPreparationPaths.IsSha(sha)) continue;
   try { if (await ReadCachedSourceAsync(packs, sha, cancellationToken).ConfigureAwait(false) is { } source) sources.Add(source); }
   catch (Exception error) when (error is IOException or InvalidDataException or UnauthorizedAccessException or JsonException or KeyNotFoundException or InvalidOperationException or ArgumentException or System.Security.SecurityException) { errors[sha.ToLowerInvariant()] = error.Message; }
  }
  return new RecoveryResult(sources, errors);
 }, cancellationToken);

 internal static Task<CachedSource?> FindCachedSourceAsync(string appRoot, string cacheRoot, string sha256, CancellationToken cancellationToken) => Task.Run(() =>
 {
  if (!ReplayPreparationPaths.IsSha(sha256)) throw new InvalidDataException("Saved project replay SHA-256 is malformed");
  return ReadCachedSourceAsync(PacksRoot(appRoot, cacheRoot), sha256.ToLowerInvariant(), cancellationToken);
 }, cancellationToken);

 static string PacksRoot(string appRoot, string cacheRoot) => ReplayPreparationPaths.Inside(ReplayPreparationPaths.Inside(appRoot, cacheRoot), "packs");
 static async Task<CachedSource?> ReadCachedSourceAsync(string packs, string sha256, CancellationToken cancellationToken)
 {
  cancellationToken.ThrowIfCancellationRequested(); var pack = ReplayPreparationPaths.Inside(packs, sha256);
  if (!Directory.Exists(pack)) return null;
  var manifest = Path.Combine(pack, "replay-manifest.json");
  var sha = sha256.ToLowerInvariant();
  string source;
  long? expectedBytes;
  try
  {
   using var document = ReplayPreparationPaths.ReadJson(manifest, 4 * 1024 * 1024); var root = document.RootElement;
   var bytes = root.GetProperty("source_bytes").GetInt64(); var version = root.GetProperty("tool_version").GetString();
   if (root.GetProperty("schema").GetString() != "mvm-replay-pack-1" || !SameSha(root.GetProperty("source_sha256"), sha) || !SameSha(root.GetProperty("replay_sha256"), sha) || bytes is <= 0 or > 1024L * 1024 * 1024 || root.GetProperty("replay_bytes").GetInt64() != bytes || string.IsNullOrWhiteSpace(version) || version.Length > 128) throw new InvalidDataException("Cached replay source identity is inconsistent");
   var replay = root.GetProperty("replay");
   if (!SameSha(replay.GetProperty("sha256"), sha) || replay.GetProperty("bytes").GetInt64() != bytes) throw new InvalidDataException("Cached replay copy pin differs from its source identity");
   var relative = replay.GetProperty("file").GetString();
   if (string.IsNullOrWhiteSpace(relative) || Path.IsPathRooted(relative) || !string.Equals(Path.GetExtension(relative), ".vrf", StringComparison.OrdinalIgnoreCase)) throw new InvalidDataException("Cached replay copy must be a pack-relative VRF file");
   source = ReplayPreparationPaths.Inside(pack, relative);
   expectedBytes = bytes;
  }
  catch (Exception error) when (error is IOException or UnauthorizedAccessException or InvalidDataException or JsonException or KeyNotFoundException or InvalidOperationException or ArgumentException or FormatException)
  {
   // A damaged receipt can hide the only copy of the demo. Only the canonical filename and exact directory SHA can recover it.
   source = ReplayPreparationPaths.Inside(pack, "replay.vrf");
   if (!File.Exists(source)) throw new InvalidDataException("Cached replay source manifest is invalid and the canonical copy is missing: " + error.Message, error);
   expectedBytes = null;
  }
  var before = Stamp(source);
  if (before.Bytes <= 0 || (expectedBytes is { } bytesPin ? before.Bytes != bytesPin : before.Bytes > 256L * 1024 * 1024) ||
      !string.Equals(await ReplayPreparationPaths.HashAsync(source, cancellationToken).ConfigureAwait(false), sha, StringComparison.OrdinalIgnoreCase))
   throw new InvalidDataException("Cached replay copy failed its source SHA-256 or byte pin");
  ReplayPreparationPaths.NoReparse(source);
  if (Stamp(source) != before) throw new InvalidDataException("Cached replay copy changed while being validated");
  return new(sha, before.Bytes, source, manifest);
 }
 static bool SameSha(JsonElement value, string expected) => value.ValueKind == JsonValueKind.String && ReplayPreparationPaths.IsSha(value.GetString()) && string.Equals(value.GetString(), expected, StringComparison.OrdinalIgnoreCase);
 static (long Bytes, long Modified, long Created) Stamp(string path) { var file = new FileInfo(path); return (file.Length, file.LastWriteTimeUtc.Ticks, file.CreationTimeUtc.Ticks); }

 // This also runs entirely off the calling context: registry inspection and final source hashing
 // must never synchronously block the loader's WPF thread.
 internal static Task<string> WaitForShaAsync(string sha256, Func<string?> resolveAccepted, Func<ReplayPreparationSnapshot> snapshot, Action<ReplayPreparationItem?>? progress, CancellationToken cancellationToken) => Task.Run(async () =>
 {
  if (!ReplayPreparationPaths.IsSha(sha256)) throw new InvalidDataException("Saved project replay SHA-256 is malformed");
  while (true)
  {
   cancellationToken.ThrowIfCancellationRequested();
   if (resolveAccepted() is { Length: > 0 } source)
   {
    var path = Path.GetFullPath(source);
    if (!string.Equals(await ReplayPreparationPaths.HashAsync(path, cancellationToken).ConfigureAwait(false), sha256, StringComparison.OrdinalIgnoreCase)) throw new InvalidDataException("Saved project replay resolver returned a different replay SHA-256");
    return path;
   }
   var item = snapshot().Items.FirstOrDefault(value => string.Equals(value.Sha256, sha256, StringComparison.OrdinalIgnoreCase)); progress?.Invoke(item);
   if (item?.State == ReplayPreparationState.Cancelled) throw new OperationCanceledException(item.Message, cancellationToken);
   if (item?.State is ReplayPreparationState.Failed or ReplayPreparationState.NeedsMapAssets or ReplayPreparationState.NeedsAgentAssets or ReplayPreparationState.UnsupportedVersion) throw new InvalidDataException(item.Message);
   await Task.Delay(200, cancellationToken).ConfigureAwait(false);
  }
 }, cancellationToken);
}
