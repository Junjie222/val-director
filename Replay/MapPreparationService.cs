using System.Diagnostics;
using System.Text.Json;

namespace ValorantMvm;

sealed record MapPreparationGate(bool Allowed, string Reason = "");
sealed record MapPreparationProgress(string State, string Stage, string Message, string? DetailsDirectory = null);
sealed record MapPreparationResult(bool Completed, string Message, string? ManifestPath, string? DetailsDirectory);
sealed class MapPreparationOptions
{
 internal required string AppRoot { get; init; }
 internal required Func<MapPreparationGate> ResourceGate { get; init; }
 internal required Func<bool> GameRunning { get; init; }
 internal required Func<string, string, string, CancellationToken, Task> ValidateInventoryAsync { get; init; }
 internal Action InventoryChanged { get; init; } = () => { };
 internal TimeSpan Timeout { get; init; } = TimeSpan.FromHours(4);
}

// One explicit preparation at a time. No automatic retries, discovery, downloads, game launch,
// partial layer publication, or modifications to an open project's active map.
sealed class MapPreparationService(MapPreparationOptions options)
{
 static readonly SemaphoreSlim serial = new(1, 1);
 internal async Task<MapPreparationResult> RunAsync(MapPreparationSelection selection, Action<MapPreparationProgress> progress, CancellationToken cancellationToken)
 {
  if (!serial.Wait(0)) return new(false, "Another map preparation is already running. Cancel it or wait for it to finish.", null, null);
  string? attempt = null; var stage = "Check prerequisites";
  using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken); timeout.CancelAfter(options.Timeout);
  var token = timeout.Token;
  try
  {
   token.ThrowIfCancellationRequested(); CheckResources(); progress(new("checking", stage, "Checking local tools and exact install/mappings qualification."));
   using var bundle = await MapPreparationBundle.OpenAsync(options.AppRoot, selection, token).ConfigureAwait(false);
   CheckResources(); token.ThrowIfCancellationRequested();
   var work = MapPreparationFiles.Inside(options.AppRoot, ".map-preparation"); Directory.CreateDirectory(work);
   attempt = MapPreparationFiles.Inside(work, Guid.NewGuid().ToString("N")); Directory.CreateDirectory(attempt);
   Directory.CreateDirectory(Path.Combine(attempt, "tmp"));
   await File.WriteAllTextAsync(Path.Combine(attempt, "request.json"), JsonSerializer.Serialize(new
   {
    schema = "mvm-map-preparation-request-1", selection.InstallRoot, selection.MappingsFile, selection.NativePackage, selection.DisplayName,
    tool_version = bundle.Version, executable_sha256 = bundle.ExecutableSha256, mappings_sha256 = bundle.MappingsSha256,
    replay_build = bundle.ReplayBuild, qualification_receipt = bundle.QualificationReceipt, started_utc = DateTime.UtcNow
   }, new JsonSerializerOptions { WriteIndented = true }), token).ConfigureAwait(false);
   await File.WriteAllTextAsync(Path.Combine(attempt, "primary-asset-job.json"), MapPreparationPlan.MetadataJob(selection), token).ConfigureAwait(false);
   var steps = MapPreparationPlan.Create(bundle, selection, attempt);
   for (var i = 0; i < steps.Count; i++)
   {
    CheckResources(); token.ThrowIfCancellationRequested(); stage = steps[i].Name;
    progress(new("preparing", stage, $"Step {i + 1} of {steps.Count}: {stage}. Closing this window cancels preparation and keeps its receipts.", attempt));
    await MapPreparationProcess.RunAsync(steps[i], bundle.Environment, attempt, i + 1, CheckResources, token).ConfigureAwait(false);
   }
   stage = "Validate completed pack";
   progress(new("checking", stage, "Checking the packaged layers and exact native build before adding the map to inventory.", attempt));
   var staged = MapPreparationPlan.PackDirectory(attempt); var manifest = Path.Combine(staged, "map-manifest.json");
   await MapPreparationPublication.ValidateAsync(manifest, selection.NativePackage, bundle.ReplayBuild, token).ConfigureAwait(false);
   await options.ValidateInventoryAsync(manifest, selection.NativePackage, bundle.ReplayBuild, token).ConfigureAwait(false);
   CheckResources(); token.ThrowIfCancellationRequested();
   var maps = MapPreparationFiles.Inside(options.AppRoot, "packs/maps"); Directory.CreateDirectory(maps);
   var destination = MapPreparationFiles.Inside(maps, "generated-" + Path.GetFileName(attempt));
   // The wrapper detached its hardlinks. Atomic rename installs the whole validated pack, never a partial one.
   Directory.Move(staged, destination);
   var published = Path.Combine(destination, "map-manifest.json");
   Receipt("completed", "All generated layers were packaged and registered for " + bundle.ReplayBuild + ". Native visual parity remains unverified.", published);
   try { options.InventoryChanged(); }
   catch (Exception error) when (error is IOException or UnauthorizedAccessException or InvalidOperationException)
   { return new(true, "Map installed, but inventory refresh failed: " + error.Message + ". Restart Studio to rescan it. Native visual parity remains unverified.", published, attempt); }
   return new(true, "Map added for " + bundle.ReplayBuild + ". Native visual parity remains unverified.", published, attempt);
  }
  catch (OperationCanceledException)
  {
   var reason = cancellationToken.IsCancellationRequested ? "Map preparation cancelled. Partial outputs and receipts were kept; no partial map was installed." : "Map preparation reached its time limit. Partial outputs and receipts were kept; no partial map was installed.";
   Receipt("cancelled", reason); return new(false, reason, null, attempt);
  }
  catch (Exception error) when (error is IOException or UnauthorizedAccessException or InvalidDataException or JsonException or InvalidOperationException or ArgumentException or KeyNotFoundException or System.ComponentModel.Win32Exception or NotSupportedException or FormatException)
  {
   Receipt("failed", error.Message); return new(false, stage + ": " + error.Message, null, attempt);
  }
  finally { serial.Release(); }

  void CheckResources()
  {
   if (options.GameRunning()) throw new InvalidOperationException("VALORANT is running. Close the game before preparing map assets. The game was not stopped or launched.");
   var gate = options.ResourceGate(); if (!gate.Allowed) throw new InvalidOperationException(gate.Reason);
  }
  void Receipt(string state, string message, string? manifest = null)
  {
   if (attempt is null) return;
   // Writing the final receipt must not hide the original failure. All stage logs remain at their fixed paths.
   try { File.WriteAllText(Path.Combine(attempt, "receipt.json"), JsonSerializer.Serialize(new { schema = "mvm-map-preparation-receipt-1", state, stage, message, manifest, finished_utc = DateTime.UtcNow }, new JsonSerializerOptions { WriteIndented = true })); }
   catch (Exception error) when (error is IOException or UnauthorizedAccessException) { }
  }
 }
}

static class MapPreparationPublication
{
 internal static async Task ValidateAsync(string manifestPath, string package, string build, CancellationToken token)
 {
  MapPreparationFiles.LocalPath(manifestPath);
  var root = Path.GetDirectoryName(manifestPath)!;
  using var document = Read(manifestPath); var manifest = document.RootElement;
  if (manifest.GetProperty("schema").GetString() != "mvm-map-pack-1" || manifest.GetProperty("placeholder").ValueKind != JsonValueKind.False ||
   manifest.GetProperty("codename").GetString() != package.Split('/')[3]) throw new InvalidDataException("Pack identity is wrong or the map is a placeholder.");
  var native = manifest.GetProperty("native_compatibility");
  if (native.GetProperty("native_package").GetString() != package || !native.GetProperty("replay_builds").EnumerateArray().Select(v => v.GetString()).SequenceEqual([build]))
   throw new InvalidDataException("Pack compatibility differs from the qualified native package and exact build.");
  var layers = manifest.GetProperty("layers");
  foreach (var layer in new[] { "lightmaps", "volume", "sun" }) if (!layers.TryGetProperty(layer, out _)) throw new InvalidDataException("Completed map is missing its " + layer + " layer.");
  await Pins(manifest.GetProperty("scene")).ConfigureAwait(false); await Pins(layers).ConfigureAwait(false);
  await Pins(native.GetProperty("evidence")).ConfigureAwait(false); await Pins(manifest.GetProperty("generated_pass")).ConfigureAwait(false);
  using var receiptDocument = Read(MapPreparationFiles.Relative(root, manifest.GetProperty("generated_pass").GetProperty("file").GetString()!));
  var receipt = receiptDocument.RootElement;
  if (receipt.GetProperty("schema").GetString() != "mapkit-packaging-receipt/1" || receipt.GetProperty("map").GetString() != package ||
   receipt.GetProperty("scene_sha256").GetString() != manifest.GetProperty("scene").GetProperty("sha256").GetString() ||
   !receipt.GetProperty("layers").EnumerateArray().Select(v => v.GetString()).Order().SequenceEqual(layers.EnumerateObject().Select(p => (string?)p.Name).Order()))
   throw new InvalidDataException("The layer-preserving mapkit packaging receipt is missing or differs from the pack.");
  async Task Pins(JsonElement value)
  {
   token.ThrowIfCancellationRequested();
   if (value.ValueKind == JsonValueKind.Object)
   {
    if (value.TryGetProperty("file", out var file) && value.TryGetProperty("sha256", out var pin))
    {
     var path = MapPreparationFiles.Relative(root, file.GetString() ?? "");
     await using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read, 65536, FileOptions.Asynchronous | FileOptions.SequentialScan);
     if (!MapPreparationFiles.SameSha(Convert.ToHexStringLower(await System.Security.Cryptography.SHA256.HashDataAsync(stream, token).ConfigureAwait(false)), pin.GetString())) throw new InvalidDataException("Pack file hash differs: " + Path.GetFileName(path));
     return;
    }
    foreach (var property in value.EnumerateObject()) await Pins(property.Value).ConfigureAwait(false);
   }
   else if (value.ValueKind == JsonValueKind.Array) foreach (var child in value.EnumerateArray()) await Pins(child).ConfigureAwait(false);
  }
 }
 static JsonDocument Read(string path)
 {
  MapPreparationFiles.LocalPath(path); using var stream = File.OpenRead(path);
  if (stream.Length > 16 << 20) throw new InvalidDataException("Map pack manifest exceeds its byte limit.");
  return JsonDocument.Parse(stream, new JsonDocumentOptions { MaxDepth = 48 });
 }
}
