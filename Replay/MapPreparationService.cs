using System.Diagnostics;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace ValorantMvm;

sealed record MapPreparationGate(bool Allowed, string Reason = "");
sealed record MapPreparationProgress(string State, string Stage, string Message, string? DetailsDirectory = null);
sealed record MapPreparationResult(bool Completed, string Message, string? ManifestPath, string? DetailsDirectory)
{
 // Something outside the run was in the way or the user stopped it; the same request goes on later.
 internal bool Stopped { get; init; }
 // The same in a few words, for a part's line under "Prepare this match"; null = the message.
 internal string? Short { get; init; }
 // With Completed false: nothing went wrong in the run, but parts of the match are not here and the message names them.
 internal bool Skipped { get; init; }
}
sealed class MapPreparationOptions
{
 internal required string AppRoot { get; init; }
 internal string? WorkspaceRoot { get; init; }
 // Must pass before the run starts; RunningGate is the lower limit that ends a run already under way.
 internal required Func<MapPreparationGate> ResourceGate { get; init; }
 internal Func<MapPreparationGate>? RunningGate { get; init; }
 internal required Func<bool> GameRunning { get; init; }
 internal required Func<string, string, string, CancellationToken, Task> ValidateInventoryAsync { get; init; }
 // The same for agents, abilities, skins and sounds: kind, folder and game version in, one sentence about what was made out. Null: this caller prepares maps only.
 internal Func<MapPreparationAssets, string, string, CancellationToken, Task<string>>? ValidateAssetsAsync { get; init; }
 // Whether this version of the app can show the skin in a folder. Null: every finished one is taken, and one that is already here stays.
 internal Func<string, bool>? AcceptsSkin { get; init; }
 internal Action InventoryChanged { get; init; } = () => { };
 // The game's own pictures of its maps, for the start screen: whether they are still wanted, and the folder they were exported to.
 internal Func<bool> MapPicturesWanted { get; init; } = () => false;
 internal Action<string> SaveMapPictures { get; init; } = _ => { };
 internal TimeSpan Timeout { get; init; } = TimeSpan.FromHours(4);
 // The last lighting check loads the finished atlas in a hidden graphics window. Off: that check is recorded as skipped.
 internal bool GraphicsCheck { get; init; } = true;
 // The exported game files a map was made from take several times its size. They go once the map is added; receipts and logs stay.
 internal bool KeepWorkFiles { get; init; }
}

// One explicit preparation at a time. A stopped one goes on where it was at the next start. No automatic retries, downloads, game launch,
// partial layer publication, or modifications to an open project's active map.
sealed class MapPreparationService(MapPreparationOptions options)
{
 static readonly SemaphoreSlim serial = new(1, 1);
 internal async Task<MapPreparationResult> RunAsync(MapPreparationSelection selection, Action<MapPreparationProgress> progress, CancellationToken cancellationToken)
 {
  if (!serial.Wait(0)) return new(false, "Another map preparation is already running. Cancel it or wait for it to finish.", null, null);
  MapPreparationAttempt? owned = null; string? attempt = null; var stage = "Check prerequisites"; var support = ""; var tested = false;
  var assets = selection.Assets; var folder = "packs/" + (assets?.Folder ?? "maps"); var none = assets is null ? "No map was added. " : "Nothing was added. ";
  using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken); timeout.CancelAfter(options.Timeout);
  var token = timeout.Token;
  try
  {
   token.ThrowIfCancellationRequested(); CheckResources(); progress(new("checking", stage, "Checking the map tools and the installed game."));
   var workspace = PreparationStorage.ResolveRoot(options.AppRoot, options.WorkspaceRoot);
   PreparationStorage.Disjoint(workspace, selection.InstallRoot);
   if (!string.IsNullOrWhiteSpace(selection.MappingsFile)) PreparationStorage.Disjoint(workspace, selection.MappingsFile);
   // Preflight both destinations before creating an attempt or writing failure receipts.
   PreparationStorage.ToolOutput(options.AppRoot, workspace, ".map-preparation");
   PreparationStorage.ToolOutput(options.AppRoot, workspace, folder);
   if (assets is not null && options.ValidateAssetsAsync is null) throw new InvalidOperationException(assets.Name + " cannot be prepared here.");
   if (assets?.ByList == true && string.IsNullOrEmpty(selection.List)) throw new InvalidOperationException("Choose the match whose skins are wanted.");
   using var bundle = await MapPreparationBundle.OpenAsync(options.AppRoot, selection, token).ConfigureAwait(false);
   if (!options.GraphicsCheck) bundle.Environment.Remove("MVM_ATLAS_CHECK");
   CheckRunning(); token.ThrowIfCancellationRequested();
   var work = PreparationStorage.ToolOutput(options.AppRoot, workspace, ".map-preparation"); PreparationStorage.EnsureDirectory(workspace, work);
   owned = MapPreparationAttempt.Open(workspace, work, new(MapPreparationFiles.LocalPath(selection.InstallRoot), selection.NativePackage, selection.DisplayName, bundle.Version, bundle.ExecutableSha256, bundle.NeedsMappings ? null : bundle.MappingsSha256, options.GraphicsCheck,
    selection.List is null ? null : Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(selection.List)))), assets is null);
   attempt = owned.Folder; var run = owned.Run; owned.Begin();
   PreparationStorage.EnsureDirectory(workspace, Path.Combine(attempt, "tmp"));
   if (run > 1) progress(new("checking", stage, "Going on with the run that was stopped.", attempt));
   var pictures = options.MapPicturesWanted(); var index = 0; var count = (assets is null ? 6 : 2) + (bundle.NeedsMappings ? 1 : 0) + (pictures ? 1 : 0);
   if (bundle.NeedsMappings)
   {
    var reused = await MappingsStep().ConfigureAwait(false);
    try { await bundle.UseMappingsAsync(MapPreparationPlan.MappingsFile(attempt), token).ConfigureAwait(false); }
    catch (InvalidDataException) when (reused)
    {
     // Cached mappings failed validation; remove the stale cache entry and regenerate cleanly once.
     TryDeleteFile(MappingsCacheFile());
     var mappingsStep = MapPreparationPlan.Mappings(bundle, attempt);
     MapPreparationAttempt.MoveAside(mappingsStep.Outputs);
     var label = $"stage-{index:00}" + (run > 1 ? "-run-" + run : "") + "-regen";
     await MapPreparationProcess.RunAsync(mappingsStep, bundle.Environment, attempt, label, CheckRunning, token, text => progress(new("preparing", mappingsStep.Name, $"Step {index} of {count}: {text}.", attempt))).ConfigureAwait(false);
     SaveCachedMappings(MapPreparationPlan.MappingsFile(attempt), MappingsCacheFile());
     await bundle.UseMappingsAsync(MapPreparationPlan.MappingsFile(attempt), token).ConfigureAwait(false);
    }
   }
   support = bundle.Support; tested = bundle.Tested;
   await File.WriteAllTextAsync(Path.Combine(attempt, "request.json"), JsonSerializer.Serialize(new
   {
    schema = "mvm-map-preparation-request-1", selection.InstallRoot, selection.MappingsFile, selection.NativePackage, selection.DisplayName,
    tool_version = bundle.Version, executable_sha256 = bundle.ExecutableSha256, mappings_sha256 = bundle.MappingsSha256,
    tested = bundle.Tested, support, graphics_check = options.GraphicsCheck, qualification_receipt = bundle.QualificationReceipt, started_utc = DateTime.UtcNow
   }, new JsonSerializerOptions { WriteIndented = true }), token).ConfigureAwait(false);
   if (assets is not null && selection.List is not null) await File.WriteAllTextAsync(MapPreparationPlan.ListFile(attempt), selection.List, token).ConfigureAwait(false);
   if (assets is null) await File.WriteAllTextAsync(Path.Combine(attempt, "primary-asset-job.json"), MapPreparationPlan.MetadataJob(selection), token).ConfigureAwait(false);
   // The app's effects bundle holds the meshes of ability creatures; their animations are made only for those.
   var effects = Path.Combine(options.AppRoot, "source-vfx"); if (assets != MapPreparationAssets.Characters || !File.Exists(Path.Combine(effects, "native-vfx.json"))) effects = null;
   var steps = MapPreparationPlan.Create(bundle, selection, attempt, effects);
   await Step(steps[0]).ConfigureAwait(false);
   await bundle.UseBuildScanAsync(MapPreparationPlan.BuildScanFile(attempt), token).ConfigureAwait(false);
   if (pictures) await Pictures().ConfigureAwait(false);
   foreach (var step in steps.Skip(1)) await Step(step).ConfigureAwait(false);
   stage = "Validate completed pack";
   progress(new("checking", stage, assets is null ? "Checking the finished map before it is added." : "Checking the finished files before they are added.", attempt));
   var staged = MapPreparationPlan.PackDirectory(attempt, assets); var made = "Map";
   if (assets is not null) made = await options.ValidateAssetsAsync!(assets, staged, bundle.ReplayBuild, token).ConfigureAwait(false);
   else
   {
    var manifest = Path.Combine(staged, "map-manifest.json");
    await MapPreparationPublication.ValidateAsync(manifest, selection.NativePackage, bundle.ReplayBuild, token).ConfigureAwait(false);
    await options.ValidateInventoryAsync(manifest, selection.NativePackage, bundle.ReplayBuild, token).ConfigureAwait(false);
   }
   CheckRunning(); token.ThrowIfCancellationRequested();
   var published = MapPreparationPublication.Publish(options.AppRoot, workspace, attempt, staged, assets, options.AcceptsSkin);
   if (published is null)
   {
    // Finished all the same: another try starts anew instead of looking at the same files again.
    var nothing = "None of them could be made: " + MapPreparationAssetFiles.FirstReason(Path.Combine(PreparationStorage.ToolOutput(options.AppRoot, workspace, folder), "list-" + Path.GetFileName(attempt) + ".json"));
    Receipt("completed", nothing); if (!options.KeepWorkFiles) MapPreparationAttempt.Discard(MapPreparationPlan.WorkFolder(attempt), Path.Combine(attempt, "tmp"));
    return new(false, nothing, null, attempt);
   }
   var done = made + " added for game version " + bundle.ReplayBuild[(bundle.ReplayBuild.LastIndexOf('-') + 1)..] + ". " + support + (bundle.Tested ? "" : assets is null ? " It passed its own checks; look it over before you use it." : " They passed their own checks; look them over before you use them.");
   Receipt("completed", done + (assets is not null ? "" : " All generated layers were packaged for " + bundle.ReplayBuild + ".") + " Native visual parity remains unverified.", published);
   if (!options.KeepWorkFiles) MapPreparationAttempt.Discard(MapPreparationPlan.WorkFolder(attempt), Path.Combine(attempt, "tmp"));
   try { options.InventoryChanged(); }
   catch (Exception error) when (error is IOException or UnauthorizedAccessException or InvalidOperationException)
   { return new(true, done + " Restart Director to see it in the list (" + error.Message + ").", published, attempt); }
   return new(true, done, published, attempt) { Short = MapPreparationAssetFiles.Short(assets, made) };

   // Only for looks: a game version without them, or a picture that cannot be read, does not end the run.
   async Task Pictures()
   {
    try
    {
     await File.WriteAllTextAsync(MapPreparationPlan.PicturesJobFile(attempt), MapPreparationPlan.PicturesJob(), token).ConfigureAwait(false);
     await Step(MapPreparationPlan.Pictures(bundle, attempt)).ConfigureAwait(false); options.SaveMapPictures(Path.Combine(MapPreparationPlan.PicturesFolder(attempt), "export"));
    }
    catch (Exception error) when (error is IOException or UnauthorizedAccessException or InvalidDataException or NotSupportedException or ArgumentException)
    { await File.WriteAllTextAsync(Path.Combine(attempt, "map-pictures-skipped.txt"), error.Message, token).ConfigureAwait(false); }
   }
   string MappingsCacheFile()
   {
    var exeKey = bundle.ExecutableSha256.Length >= 24 ? bundle.ExecutableSha256[..24] : bundle.ExecutableSha256;
    var toolKey = bundle.MappingsToolSha256.Length >= 24 ? bundle.MappingsToolSha256[..24] : bundle.MappingsToolSha256;
    return MapPreparationFiles.Inside(work, $"mappings-{exeKey}-{toolKey}.usmap");
   }
   async Task<bool> MappingsStep()
   {
    var step = MapPreparationPlan.Mappings(bundle, attempt);
    stage = step.Name; index++; if (owned!.Finished(step.Name)) return false;
    CheckRunning(); token.ThrowIfCancellationRequested(); MapPreparationAttempt.MoveAside(step.Outputs);
    void Show(string text) => progress(new("preparing", step.Name, $"Step {index} of {count}: {text}.", attempt));
    Show(stage);
    CheckRunning(); token.ThrowIfCancellationRequested();
    var target = MapPreparationPlan.MappingsFile(attempt);
    var cached = MappingsCacheFile();
    var label = $"stage-{index:00}" + (run > 1 ? "-run-" + run : "");
    if (bundle.ExecutableSha256.Length == 64 && bundle.MappingsToolSha256.Length == 64 && TryReuseCachedMappings(cached, target))
    {
     await File.WriteAllTextAsync(MapPreparationFiles.Inside(attempt, $"{label}-stdout.log"), $"Reused cached mappings ({Path.GetFileName(cached)}).\n", CancellationToken.None).ConfigureAwait(false);
     await File.WriteAllTextAsync(MapPreparationFiles.Inside(attempt, $"{label}-stderr.log"), "", CancellationToken.None).ConfigureAwait(false);
     owned.Finish(step.Name);
     return true;
    }
    await MapPreparationProcess.RunAsync(step, bundle.Environment, attempt, label, CheckRunning, token, Show).ConfigureAwait(false);
    if (bundle.ExecutableSha256.Length == 64 && bundle.MappingsToolSha256.Length == 64) SaveCachedMappings(target, cached);
    owned.Finish(step.Name);
    return false;
   }
   async Task Step(MapPreparationStep step)
   {
    stage = step.Name; index++; if (owned!.Finished(step.Name)) return;
    CheckRunning(); token.ThrowIfCancellationRequested(); MapPreparationAttempt.MoveAside(step.Outputs);
    void Show(string text) => progress(new("preparing", step.Name, $"Step {index} of {count}: {text}.", attempt));
    Show(stage);
    await MapPreparationProcess.RunAsync(step, bundle.Environment, attempt, $"stage-{index:00}" + (run > 1 ? "-run-" + run : ""), CheckRunning, token, Show).ConfigureAwait(false);
    owned.Finish(step.Name);
   }
  }
  catch (OperationCanceledException)
  {
   var reason = cancellationToken.IsCancellationRequested ? "Stopped. " + none + Resume() : "This took longer than the time limit. " + none + Resume();
   Receipt("cancelled", reason); return new(false, reason, null, attempt) { Stopped = true };
  }
  catch (MapPreparationStopped error) { Receipt("stopped", error.Message); return new(false, error.Message + (attempt is null ? "" : " " + Resume()), null, attempt) { Stopped = true }; }
  catch (Exception error) when (error is IOException or UnauthorizedAccessException or InvalidDataException or JsonException or InvalidOperationException or ArgumentException or KeyNotFoundException or System.ComponentModel.Win32Exception or NotSupportedException or FormatException)
  {
   Receipt("failed", error.Message); return new(false, stage + ": " + error.Message, null, attempt);
  }
  finally { owned?.Dispose(); serial.Release(); }

  string Resume() => assets is null ? "Prepare the same map again to go on from here." : "Prepare them again to go on from here.";
  void CheckRunning() => Check(options.RunningGate ?? options.ResourceGate);
  void CheckResources() => Check(options.ResourceGate);
  void Check(Func<MapPreparationGate> resources)
  {
   if (options.GameRunning()) throw new MapPreparationStopped("VALORANT is running. Close the game first.");
   var gate = resources(); if (!gate.Allowed) throw new MapPreparationStopped(gate.Reason);
  }
  void Receipt(string state, string message, string? manifest = null)
  {
   if (attempt is null) return;
   // Writing the final receipt must not hide the original failure. All stage logs remain at their fixed paths.
   try { owned?.End(state, stage, message); File.WriteAllText(PreparationStorage.ToolOutput(options.AppRoot, PreparationStorage.ResolveRoot(options.AppRoot, options.WorkspaceRoot), Path.Combine(attempt, "receipt.json")), JsonSerializer.Serialize(new { schema = "mvm-map-preparation-receipt-1", state, stage, message, tested, support, manifest, finished_utc = DateTime.UtcNow }, new JsonSerializerOptions { WriteIndented = true })); }
   catch (Exception error) when (error is IOException or UnauthorizedAccessException or InvalidDataException or ArgumentException or NotSupportedException or JsonException or InvalidOperationException) { }
  }
 }
 static bool TryReuseCachedMappings(string cached, string target)
 {
  var partial = target + ".partial";
  try
  {
   MapPreparationFiles.LocalPath(cached);
   var info = new FileInfo(cached);
   if (!info.Exists || info.Length == 0 || (info.Attributes & FileAttributes.ReparsePoint) != 0) return false;
   File.Copy(cached, partial, overwrite: true);
   File.Move(partial, target, overwrite: false);
   return true;
  }
  catch (Exception error) when (error is IOException or UnauthorizedAccessException or NotSupportedException)
  {
   TryDeleteFile(partial);
   TryDeleteFile(target);
   return false;
  }
 }
 static void SaveCachedMappings(string source, string cached)
 {
  var partial = cached + "." + Guid.NewGuid().ToString("N")[..8] + ".tmp";
  try
  {
   MapPreparationFiles.LocalPath(cached);
   if (!File.Exists(source) || new FileInfo(source).Length == 0) return;
   File.Copy(source, partial, overwrite: true);
   File.Move(partial, cached, overwrite: true);
  }
  catch (Exception error) when (error is IOException or UnauthorizedAccessException or NotSupportedException)
  {
   TryDeleteFile(partial);
  }
 }
 static void TryDeleteFile(string path)
 {
  try { if (File.Exists(path)) File.Delete(path); }
  catch (Exception error) when (error is IOException or UnauthorizedAccessException or NotSupportedException) { }
 }
}

static class MapPreparationPublication
{
 // The manifest of what was added; null when there was no skin to add and only the reasons were kept.
 internal static string? Publish(string appRoot, string workspace, string attempt, string staged, MapPreparationAssets? assets = null, Func<string, bool>? accepts = null)
 {
  PreparationStorage.Disjoint(workspace, appRoot);
  var attempts = PreparationStorage.ToolOutput(appRoot, workspace, ".map-preparation");
  attempt = MapPreparationFiles.Inside(attempts, attempt);
  var id = Path.GetFileName(attempt);
  if (!string.Equals(Path.GetDirectoryName(attempt), attempts, StringComparison.OrdinalIgnoreCase) || id.Length != 32 || !id.All(Uri.IsHexDigit) ||
      !string.Equals(MapPreparationFiles.LocalPath(staged), MapPreparationPlan.PackDirectory(attempt, assets), StringComparison.OrdinalIgnoreCase))
   throw new InvalidDataException("Map publication requires this owned attempt's exact staged pack.");
  var maps = PreparationStorage.ToolOutput(appRoot, workspace, "packs/" + (assets?.Folder ?? "maps")); PreparationStorage.EnsureDirectory(workspace, maps);
  if (assets?.ByList == true)
  {
   // One folder per skin. A skin another match already brought stays as it is, unless this version of the app cannot show it (an older kit made it).
   var list = Path.Combine(staged, assets.Manifest); var strange = accepts is null ? [] : MapPreparationAssetFiles.Keys(staged).Where(key => !accepts(Path.Combine(staged, key))).ToArray(); if (strange.Length > 0) LeaveOut(list, strange);
   var made = MapPreparationAssetFiles.Keys(staged).Except(strange).Order(StringComparer.Ordinal).ToArray();
   foreach (var key in made)
   {
    string from = Path.Combine(staged, key), target = MapPreparationFiles.Inside(maps, key);
    if (!Directory.Exists(target)) MoveDirectory(from, target); else if (accepts?.Invoke(target) == false) Replace(from, target);
   }
   // What the run could not make is remembered with its reason, so it is not asked for again with the same game version unless the user wants to.
   MoveFile(list, MapPreparationFiles.Inside(maps, "list-" + id + ".json"));
   return made.Length == 0 ? null : Path.Combine(maps, made[0], "cosmetic-manifest.json");
  }
  var destination = MapPreparationFiles.Inside(maps, "generated-" + id);
  // The packager detached its hardlinks. Same-volume rename publishes the complete validated pack.
  MoveDirectory(staged, destination); return Path.Combine(destination, assets?.Manifest ?? "map-manifest.json");
 }
 // The folder in the way keeps its files until the new one is in its place. Its other name is no skin's, so nothing reads it if a part of it cannot be deleted.
 static void Replace(string from, string target)
 {
  var before = target + ".before-" + Guid.NewGuid().ToString("N")[..8]; MoveDirectory(target, before);
  try { MoveDirectory(from, target); } catch (Exception error) when (error is IOException or UnauthorizedAccessException) { MoveDirectory(before, target); throw; }
  MapPreparationAttempt.Discard(before);
 }
 static void MoveDirectory(string from, string to) => RetryMove(() => Directory.Move(from, to));
 static void MoveFile(string from, string to) => RetryMove(() => File.Move(from, to));
 static void RetryMove(Action move)
 {
  // Windows Defender or an index scanner can briefly hold a handle on newly validated files.
  int[] delaysMs = [100, 250, 500, 1000, 2000];
  for (var attempt = 0; ; attempt++)
  {
   try { move(); return; }
   catch (Exception error) when (attempt < delaysMs.Length && IsTransientMoveError(error)) { Thread.Sleep(delaysMs[attempt]); }
  }
 }
 static bool IsTransientMoveError(Exception error) =>
  error is UnauthorizedAccessException ||
  error is IOException io && io.HResult is unchecked((int)0x80070005) or unchecked((int)0x80070020) or unchecked((int)0x80070021);
 static void LeaveOut(string list, IEnumerable<string> keys)
 {
  var root = JsonNode.Parse(File.ReadAllBytes(list))!.AsObject(); if (root["left_out"] is not JsonArray left) root["left_out"] = left = new JsonArray();
  foreach (var key in keys) left.Add((JsonNode)new JsonObject { ["part"] = key, ["reason"] = "this version of Director cannot show it" });
  File.WriteAllText(list, root.ToJsonString());
 }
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
