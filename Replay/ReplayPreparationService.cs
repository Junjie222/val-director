using System.Text.Json;

namespace ValorantMvm;

// Application lifetime scheduling, independent of windows, active projects and the GL renderer.
sealed class ReplayPreparationService : IDisposable
{
 readonly ReplayPreparationOptions options;
 readonly IReplayPreparationWorker worker;
 readonly string version, formatVersion, workspaceRoot, cacheRoot, publishRoot, attemptsRoot, recordsRoot, rejectedRoot, pythonRoot;
 readonly object sync = new();
 readonly SemaphoreSlim scanGate = new(1, 1);
 readonly CancellationTokenSource stop = new();
 readonly Dictionary<string, Observation> observations = new(StringComparer.OrdinalIgnoreCase);
 readonly Dictionary<string, Entry> entries = new(StringComparer.OrdinalIgnoreCase);
 readonly HashSet<string> manual = new(StringComparer.OrdinalIgnoreCase);
 readonly HashSet<string> again = new(StringComparer.OrdinalIgnoreCase);
 readonly Dictionary<string, int> requestedPriority = new(StringComparer.OrdinalIgnoreCase);
 int nextPriority;
 Task? loop;
 Task pendingCompletion=Task.CompletedTask;
 Job? active;
 bool disposed;
 bool userPaused;
 ReplayPreparationSnapshot? notified;
 string inventoryIdentity = "";
 bool restored;
 string status = "Watching for stable replay files";
 readonly record struct Stamp(long Bytes, long Modified, long Created);
 sealed class Observation(Stamp stamp, DateTime since)
 { internal Stamp Stamp = stamp; internal DateTime Since = since; internal string? Key; internal bool Rejected; internal string Message = "Waiting for the file to finish writing"; }
 sealed class Entry(string sha, long bytes, long modified = 0)
 {
  internal readonly string Sha = sha;
  internal readonly long Bytes = bytes;
  internal long Modified = modified;
  internal int Priority;
  internal ReplayPreparationState State = ReplayPreparationState.Queued;
  internal string Stage = "queued", Message = "Queued for automatic preparation";
  internal string? Manifest;
  internal string? PublishedPin;
  internal bool HasCachedSource;
  internal string[] Unavailable = [];
  internal string[] Logs = [];
  internal string? DetailsDirectory;
  internal bool MatchPrepared;
  internal string? ErrorDetail;
  internal ReplayPreparationProgress? Progress;
  internal bool RestartAfterSourceChange;
  internal bool Installed;
  internal DateTime RetryAfter;
 }
 sealed class Job(Entry entry, string path, Stamp stamp, CancellationTokenSource cancel, ReplayPreparationInventory inventory, string inventoryIdentity, bool republishesSource)
 {
  internal readonly TaskCompletionSource Completion=new(TaskCreationOptions.RunContinuationsAsynchronously);
  internal readonly Entry Entry = entry; internal readonly string Path = path; internal readonly Stamp Stamp = stamp; internal readonly CancellationTokenSource Cancel = cancel;
  internal readonly ReplayPreparationInventory Inventory = inventory; internal readonly string InventoryIdentity = inventoryIdentity;
  internal readonly bool RepublishesSource = republishesSource;
  internal bool ResourceInterrupted, UserCancelled, Accepted;
 }

 internal ReplayPreparationService(ReplayPreparationOptions options, IReplayPreparationWorker? worker = null)
 {
  this.options = options;
  if (options.PollInterval <= TimeSpan.Zero || options.StableFor < TimeSpan.Zero || options.JobTimeout(1) <= TimeSpan.Zero) throw new ArgumentException("Preparation intervals must be positive");
  workspaceRoot = PreparationStorage.ResolveRoot(options.AppRoot, options.WorkspaceRoot);
  PreparationStorage.Disjoint(workspaceRoot, options.SourceFolder);
  cacheRoot = PreparationStorage.Output(workspaceRoot, options.CacheRoot);
  publishRoot = ReplayPreparationPaths.Inside(cacheRoot, "packs"); attemptsRoot = ReplayPreparationPaths.Inside(cacheRoot, "attempts"); recordsRoot = ReplayPreparationPaths.Inside(cacheRoot, "records");
  rejectedRoot = ReplayPreparationPaths.Inside(cacheRoot, "rejected");
  var manifest = ReplayPreparationPaths.Inside(options.AppRoot, options.BundleManifestPath);
  using var document = ReplayPreparationPaths.ReadJson(manifest, 256 * 1024);
  version = ReplayPreparationProcess.ToolVersion(document.RootElement);
  formatVersion = ReplayPreparationProcess.FormatVersion(document.RootElement);
  pythonRoot = Path.GetDirectoryName(ReplayPreparationProcess.PythonPath(options, manifest, document.RootElement))!;
  PreparationStorage.Disjoint(cacheRoot, pythonRoot);
  PreparationStorage.EnsureDirectory(workspaceRoot, cacheRoot);
  foreach (var directory in new[] { publishRoot, attemptsRoot, recordsRoot }) PreparationStorage.EnsureDirectory(workspaceRoot, directory);
  this.worker = worker ?? new ReplayPreparationProcess(options);
 }
 internal event Action<ReplayPreparationSnapshot>? Changed;
 internal event Action<string, string>? Published;
 internal event Action? InventoryChanged;
 internal bool IsCurrentPublication(string manifest, string pin)
 {
  var sha = Path.GetFileName(Path.GetDirectoryName(manifest));
  lock (sync)
   return !disposed && entries.TryGetValue(sha + "-" + version, out var entry) &&
    entry.State == ReplayPreparationState.Ready &&
    string.Equals(entry.Manifest, manifest, StringComparison.OrdinalIgnoreCase) &&
    string.Equals(entry.PublishedPin, pin, StringComparison.OrdinalIgnoreCase);
 }
 internal ReplayPreparationSnapshot Snapshot { get { lock (sync) return CreateSnapshot(); } }
 ReplayPreparationSnapshot CreateSnapshot() => new(observations.OrderBy(x => x.Key, StringComparer.OrdinalIgnoreCase).Select(x =>
  x.Value.Key is { } key && entries.TryGetValue(key, out var entry)
   ? new ReplayPreparationItem(x.Key, entry.Sha, entry.State, entry.Stage, entry.Message, entry.Manifest, entry.Unavailable, entry.Logs, entry.DetailsDirectory, entry.MatchPrepared, entry.ErrorDetail)
   : new ReplayPreparationItem(x.Key, null, ReplayPreparationState.WaitingForFile, "stability", x.Value.Message)).ToArray(), status);
 // Where this file is in the queue, how far it is, and how long the rest should take at this PC's pace. Also covers
 // a saved match read again by a newer copy of Director, which now runs the full steps like any other match.
 internal ReplayPreparationEstimate? Estimate(string path)
 {
  lock (sync)
  {
   if (disposed) return null;
   var now = options.UtcNow();
   var active = entries.Values.FirstOrDefault(e => e.State == ReplayPreparationState.Preparing && e.Progress is not null);
   var waiting = WaitingEntries();
   Entry? entry = null;
   if (observations.FirstOrDefault(x => string.Equals(x.Key, path, StringComparison.OrdinalIgnoreCase)).Value?.Key is { } key)
    entries.TryGetValue(key, out entry);
   if (entry is null || (!ReferenceEquals(entry, active) && Array.IndexOf(waiting, entry) < 0)) return null;
   var rate = ReplayPreparationProgress.DefaultSecondsPerMegabyte;
   var activeLeft = 0d;
   if (active?.Progress is { } progress)
   {
    var done = progress.At(now);
    activeLeft = progress.RemainingSeconds(now);
    // Use this PC's own measured speed once a real part of the reading is done.
    if (done > .15 && active.Bytes > 0)
    {
     var total = activeLeft / Math.Max(.01, 1 - done);
     rate = Math.Clamp(total / (active.Bytes / 1048576d), .5, 120);
    }
   }
   double Extra(Entry item) => item.Bytes / 1048576d * rate;
   var all = active is null ? waiting.Sum(Extra) : activeLeft + waiting.Sum(Extra);
   if (ReferenceEquals(entry, active))
    return new(true, entry.Progress!.At(now), ReplayPreparationProgress.WithoutPercent(entry.Message), TimeSpan.FromSeconds(activeLeft), TimeSpan.Zero, 0, waiting.Length, TimeSpan.FromSeconds(all));
   var at = Array.IndexOf(waiting, entry);
   var before = waiting.Take(at).Sum(Extra);
   return new(false, 0, ReplayPreparationProgress.WithoutPercent(entry.Message), TimeSpan.FromSeconds(Extra(entry)), TimeSpan.FromSeconds(activeLeft + before), at + 1, waiting.Length, TimeSpan.FromSeconds(all));
  }
 }
 internal ReplayPreparationEstimate? Summary()
 {
  lock (sync)
  {
   if (disposed) return null;
   string? path = null;
   foreach (var observation in observations)
    if (observation.Value.Key is { } key && entries.TryGetValue(key, out var entry) &&
        (entry.State == ReplayPreparationState.Preparing || entry.State is ReplayPreparationState.Queued or ReplayPreparationState.WaitingForResources))
    { path = observation.Key; break; }
   return path is null ? null : Estimate(path);
  }
 }
 // 0 to 1 while this file is being read (kept for callers that only show the bar).
 internal double? Progress(string path) => Estimate(path) is { Active: true } e ? e.Done : null;
 internal void Start()
 {
  lock (sync)
  {
   if (disposed || loop is not null) return;
   loop = Task.Run(async () => { try { while (!stop.IsCancellationRequested) { await RefreshAsync().ConfigureAwait(false); await Task.Delay(options.PollInterval, stop.Token).ConfigureAwait(false); } } catch (OperationCanceledException) when (stop.IsCancellationRequested) { } });
  }
 }
 internal void Refresh() { lock (sync) if (disposed) return; _ = RefreshAsync(); }
 internal void Enqueue(string path) => EnqueueInput(path, null, false, false);
 internal void RequestRead(string path, bool prioritize = true) => EnqueueInput(path, null, prioritize, true);
 internal void EnqueueSavedReplay(string path, string verifiedSha) => EnqueueInput(path, verifiedSha, true, true);
 void EnqueueInput(string path, string? verifiedSha, bool prioritize, bool seedObservation)
 {
  path = Path.GetFullPath(path);
  if (!string.Equals(Path.GetExtension(path), ".vrf", StringComparison.OrdinalIgnoreCase)) return;
  bool changed = false;
  Stamp? initialStamp = null;
  if (seedObservation) initialStamp = TryReadStamp(path);
  lock (sync)
  {
   if (disposed) return;
   manual.Add(path);
   var priority = prioritize ? ++nextPriority : 0;
   if (prioritize) requestedPriority[path] = priority;
   if (seedObservation && initialStamp is { Bytes: > 0 } stamp && !observations.ContainsKey(path))
   {
    var now = options.UtcNow();
    var modifiedUtc = new DateTime(stamp.Modified, DateTimeKind.Utc);
    var settled = now - modifiedUtc >= options.StableFor;
    observations[path] = new(stamp, settled ? now - options.StableFor : now) { Message = settled ? "Queued to read" : "Waiting for the file to finish writing" };
    changed = true;
   }
   foreach (var entry in Matching(path))
   {
    if (prioritize && !ReferenceEquals(active?.Entry, entry)) { entry.Priority = priority; changed = true; }
    if (seedObservation && !ReferenceEquals(active?.Entry, entry) && entry.State is ReplayPreparationState.Cancelled or ReplayPreparationState.Failed)
    { QueueRetry(entry); changed = true; }
   }
   // Reopening a saved project with a freshly verified source is an explicit retry of a failure.
   // Background discovery, cancellations and unresolved asset/build requirements keep their states.
   if (verifiedSha is not null && entries.TryGetValue(verifiedSha + "-" + version, out var savedEntry) && savedEntry.State == ReplayPreparationState.Failed)
   { QueueRetry(savedEntry); changed = true; }
  }
  if (changed) Notify();
  Refresh();
 }
 internal string ToolVersion => version;
 internal string FormatVersion => formatVersion;
 internal bool UserPaused { get { lock (sync) return userPaused; } }
 internal void SetUserPaused(bool paused)
 {
  lock (sync)
  {
   if (disposed || userPaused == paused) return;
   userPaused = paused;
   if (paused) status = "Replay preparation paused";
   else if (status == "Replay preparation paused") status = "Watching for stable replay files";
  }
  Notify();
  if (!paused) Refresh();
 }
 internal static bool IsCompatiblePackFormat(JsonElement manifest, string expectedFormat)
 {
  if (!manifest.TryGetProperty("schema", out var schema) || schema.GetString() != "mvm-replay-pack-1") return false;
  if (manifest.TryGetProperty("format_version", out var format) && format.ValueKind == JsonValueKind.String)
   return string.Equals(format.GetString(), expectedFormat, StringComparison.Ordinal);
  return string.Equals(expectedFormat, ReplayPreparationProcess.DefaultFormatVersion, StringComparison.Ordinal);
 }
 // An installed pack from an older version stays in use until its replay is prepared again by this one.
 internal void PrepareAgain(string path, string sha)
 {
  path = Path.GetFullPath(path);
  if (!string.Equals(Path.GetExtension(path), ".vrf", StringComparison.OrdinalIgnoreCase)) return;
  lock (sync)
  {
   if (disposed) return;
   manual.Add(path); again.Add(sha);
   if (entries.TryGetValue(sha + "-" + version, out var entry) && !ReferenceEquals(active?.Entry, entry) && (entry.Installed || entry.State != ReplayPreparationState.Ready)) { entry.Installed = false; QueueRetry(entry); }
  }
  Notify(); Refresh();
 }
 Entry[] WaitingEntries() =>
  entries.Values
   .Where(e => e.State is ReplayPreparationState.Queued or ReplayPreparationState.WaitingForResources)
   .OrderByDescending(e => e.Priority)
   .ThenByDescending(e => e.Modified)
   .ToArray();
 internal void Prioritize(string pathOrSha)
 {
  lock (sync)
  {
   if (disposed) return;
   foreach (var entry in Matching(pathOrSha))
   {
    if (ReferenceEquals(active?.Entry, entry)) continue;
    entry.Priority = ++nextPriority;
    if (entry.State == ReplayPreparationState.Cancelled) QueueRetry(entry);
   }
  }
  Notify(); Refresh();
 }
 internal void Retry(string pathOrSha)
 {
  lock (sync)
  {
   if (disposed) return;
   foreach (var entry in Matching(pathOrSha)) if (!ReferenceEquals(active?.Entry, entry)) QueueRetry(entry);
  }
  Notify(); Refresh();
 }
 static void QueueRetry(Entry entry)
 { entry.State = ReplayPreparationState.Queued; entry.Stage = "queued"; entry.Message = "Retry queued"; entry.Manifest = null; entry.RetryAfter = DateTime.MinValue; }
 internal void Cancel(string pathOrSha)
 {
  lock (sync)
  {
   if (disposed) return;
   foreach (var entry in Matching(pathOrSha))
   {
    // Acceptance is sealed by the Ready receipt. Only optional disk cleanup remains; it is no
    // longer a cancellable preparation and must not be relabelled as a cancelled raw attempt.
    if (ReferenceEquals(active?.Entry, entry) && active.Accepted) continue;
    entry.State = ReplayPreparationState.Cancelled; entry.Stage = "cancelled"; entry.Message = "Preparation cancelled; Retry starts a new attempt"; entry.RestartAfterSourceChange = false; if (ReferenceEquals(active?.Entry, entry)) { active.UserCancelled = true; active.Cancel.Cancel(); }
   }
  }
  Notify();
 }
 internal void Forget(string path, string? sha)
 {
  var full = Path.GetFullPath(path);
  lock (sync)
  {
   if (disposed) return;
   manual.Remove(full);
   requestedPriority.Remove(full);
   observations.Remove(full);
   var targets = new HashSet<Entry>();
   foreach (var e in Matching(full)) targets.Add(e);
   if (sha is { Length: > 0 })
   {
    again.Remove(sha);
    foreach (var e in Matching(sha)) targets.Add(e);
    if (ReplayPreparationPaths.IsSha(sha))
    {
     var cached = CachedSource(sha);
     manual.Remove(cached);
     requestedPriority.Remove(cached);
     observations.Remove(cached);
    }
   }
   foreach (var entry in targets)
   {
    if (ReferenceEquals(active?.Entry, entry)) { active.UserCancelled = true; active.Cancel.Cancel(); }
    var key = entry.Sha + "-" + version;
    entries.Remove(key);
    foreach (var obs in observations.Where(o => string.Equals(o.Value.Key, key, StringComparison.OrdinalIgnoreCase)).Select(o => o.Key).ToArray())
     observations.Remove(obs);
   }
  }
  Notify();
 }
 IEnumerable<Entry> Matching(string value) => entries.Values.Where(e => string.Equals(e.Sha, value, StringComparison.OrdinalIgnoreCase) || observations.Any(o => string.Equals(o.Key, value, StringComparison.OrdinalIgnoreCase) && o.Value.Key == e.Sha + "-" + version)).ToArray();
 // Force even the initial directory scan and immediately-completing hash reads off the caller's UI thread.
 internal Task RefreshAsync() => Task.Run(RefreshCoreAsync);
 // Call only while holding the host's render pause. Cancellation requests alone do not mean
 // that the worker's process tree or an accepted publication's finalization has retired.
 internal async Task WaitForIdleAsync(TimeSpan timeout,CancellationToken cancellation)
 {
  if(timeout<=TimeSpan.Zero||timeout>TimeSpan.FromMinutes(5))throw new ArgumentOutOfRangeException(nameof(timeout));
  using var deadline=CancellationTokenSource.CreateLinkedTokenSource(cancellation);deadline.CancelAfter(timeout);
  try
  {
   await RefreshAsync().WaitAsync(deadline.Token).ConfigureAwait(false);
   while(true)
   {
    Task completion;lock(sync)completion=pendingCompletion;
    await completion.WaitAsync(deadline.Token).ConfigureAwait(false);
    lock(sync)if(ReferenceEquals(completion,pendingCompletion)&&active is null)return;
   }
  }
  catch(OperationCanceledException)when(!cancellation.IsCancellationRequested)
  {throw new TimeoutException("Replay preparation is still stopping or finalizing. Wait for preparation to finish, then retry the photographic still. No photographic scene was exported.");}
 }
 async Task RefreshCoreAsync()
 {
  try { await scanGate.WaitAsync(stop.Token).ConfigureAwait(false); } catch (OperationCanceledException) { return; }
  try
  {
   lock (sync) if (disposed) return;
   var inventory = options.InventoryProvider();
   var nextInventory = inventory.AssetRevision + "\n" + JsonSerializer.Serialize(inventory, ReplayPreparationJson.Options);
   bool inventoryChanged;
   lock (sync)
   {
    inventoryChanged = inventoryIdentity != nextInventory;
    if (inventoryChanged)
    {
     foreach (var entry in entries.Values.Where(e => !e.Installed && (e.State is ReplayPreparationState.Ready or ReplayPreparationState.NeedsMapAssets or ReplayPreparationState.NeedsAgentAssets)))
     { entry.State = ReplayPreparationState.Queued; entry.Stage = "queued"; entry.Message = "Asset inventory changed; checking prepared replay"; entry.Manifest = null; }
     inventoryIdentity = nextInventory;
    }
   }
   if (inventoryChanged) { try { InventoryChanged?.Invoke(); } catch { } }
   if (!restored) { restored = true; RestoreUnchanged(); }
   await ScanAsync().ConfigureAwait(false);
   lock (sync)
   {
    if (disposed) return;
    if (active is { } job && !job.Accepted && !job.Cancel.IsCancellationRequested)
    {
     if (!job.RepublishesSource && !SameSource(job.Path, job.Stamp))
     { job.Entry.RestartAfterSourceChange = true; job.Entry.State = ReplayPreparationState.Cancelled; job.Entry.Message = "Source changed; waiting for a stable file"; job.Cancel.Cancel(); }
     else
     {
      var resource = GetResources(options.RunningGate);
      if (!resource.CanRun) { job.ResourceInterrupted = true; job.Entry.State = ReplayPreparationState.WaitingForResources; job.Entry.Message = Limit(resource.Reason); job.Cancel.Cancel(); }
     }
    }
    if (active is null) StartNext(inventory);
   }
  }
  catch (OperationCanceledException) when (stop.IsCancellationRequested) { }
  catch (Exception error)
  { lock (sync) status = "Replay folder or preparation cache is temporarily unavailable: " + Limit(error.Message); }
  finally { scanGate.Release(); Notify(); }
 }
 // What an accepted match was made with: the app's maps and agents, and every file of the pack by size and time. While none of it has changed,
 // the match is ready at once on the next start; anything else goes through the worker and the loaders again.
 sealed record PackFile(string File, long Bytes, long Modified, long Created);
 sealed record Unchanged(string Schema, string ManifestSha256, string Assets, PackFile[] Files);
 const string UnchangedSchema = "mvm-replay-unchanged-1";
 string UnchangedPath(string sha, string? toolVersion = null) => ReplayPreparationPaths.Inside(recordsRoot, sha + "-" + (toolVersion ?? version) + ".unchanged.json");
 static string AssetsIdentity(string inventory) => Convert.ToHexStringLower(System.Security.Cryptography.SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(inventory)));
 static PackFile[] PackFiles(string pack) => new DirectoryInfo(pack).EnumerateFiles("*", SearchOption.AllDirectories)
  .Select(f => new PackFile(Path.GetRelativePath(pack, f.FullName).Replace('\\', '/'), f.Length, f.LastWriteTimeUtc.Ticks, f.CreationTimeUtc.Ticks)).OrderBy(f => f.File, StringComparer.Ordinal).ToArray();
 void RememberUnchanged(string sha, string pin, string inventory)
 {
  try
  {
   var path = PreparationStorage.Output(workspaceRoot, UnchangedPath(sha)); var temporary = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
   File.WriteAllText(temporary, JsonSerializer.Serialize(new Unchanged(UnchangedSchema, pin, AssetsIdentity(inventory), PackFiles(Path.Combine(publishRoot, sha))))); File.Move(temporary, path, true);
  }
  // Without this note the match is only checked again on the next start.
  catch (Exception error) when (error is IOException or UnauthorizedAccessException or InvalidDataException or System.Security.SecurityException) { }
 }
 void RestoreUnchanged()
 {
  string assets; lock (sync) assets = AssetsIdentity(inventoryIdentity);
  var ready = new List<(string Path, string Sha256)>();
  foreach (var pack in Directory.EnumerateDirectories(publishRoot).Take(128))
  {
   var sha = Path.GetFileName(pack);
   try
   {
    if (!ReplayPreparationPaths.IsSha(sha) || options.IsInstalledReplaySha(sha)) continue;
    ReplayPreparationPaths.NoReparse(pack); var manifest = Path.Combine(pack, "replay-manifest.json");
    if (!File.Exists(manifest)) continue;
    var manifestBytes = ReplayPreparationPaths.ReadBytes(manifest, 4 * 1024 * 1024);
    var manifestSha = Convert.ToHexStringLower(System.Security.Cryptography.SHA256.HashData(manifestBytes));
    using var manifestDoc = JsonDocument.Parse(manifestBytes, new() { MaxDepth = 48 });
    var manifestRoot = manifestDoc.RootElement;
    if (!IsCompatiblePackFormat(manifestRoot, formatVersion)) continue;
    if (!manifestRoot.TryGetProperty("source_sha256", out var srcSha) || srcSha.ValueKind != JsonValueKind.String || !string.Equals(srcSha.GetString(), sha, StringComparison.OrdinalIgnoreCase) ||
        !manifestRoot.TryGetProperty("replay_sha256", out var repSha) || repSha.ValueKind != JsonValueKind.String || !string.Equals(repSha.GetString(), sha, StringComparison.OrdinalIgnoreCase) ||
        !manifestRoot.TryGetProperty("parser_completed", out var parsed) || parsed.ValueKind != JsonValueKind.True ||
        !manifestRoot.TryGetProperty("parser_diagnostics", out var diag) || diag.ValueKind != JsonValueKind.Number || diag.GetInt32() != 0 ||
        !manifestRoot.TryGetProperty("tool_version", out var packVerElement) || packVerElement.ValueKind != JsonValueKind.String || !ReplayPreparationProcess.IsValidToken(packVerElement.GetString())) continue;
    var packVersion = packVerElement.GetString()!;
    var notePath = UnchangedPath(sha, packVersion);
    var receiptPath = ReplayPreparationPaths.Inside(recordsRoot, sha + "-" + packVersion + ".json");
    if (!File.Exists(notePath) || !File.Exists(receiptPath)) continue;
    using var note = ReplayPreparationPaths.ReadJson(notePath, 4 * 1024 * 1024);
    using var receipt = ReplayPreparationPaths.ReadJson(receiptPath, 128 * 1024);
    if (note.RootElement.Deserialize<Unchanged>() is not { Schema: UnchangedSchema, Files: { Length: > 0 } files } unchanged || unchanged.Assets != assets || unchanged.ManifestSha256 != manifestSha) continue;
    if (receipt.RootElement.Deserialize<ReplayPreparationWorkerResult>(ReplayPreparationJson.Options) is not { Status: "ready", ParserCompleted: true, ParserDiagnostics: 0 } result ||
        result.SourceSha256 != sha || result.ToolVersion != packVersion || result.PublishedManifestSha256 != manifestSha ||
        !string.Equals(Path.GetFullPath(result.PublishedManifestPath ?? ""), manifest, StringComparison.OrdinalIgnoreCase)) continue;
    if (!files.SequenceEqual(PackFiles(pack))) continue;
    var source = CachedSource(sha); if (TryReadStamp(source) is not { } stamp || stamp.Bytes != result.SourceBytes) continue;
    lock (sync)
    {
     if (disposed) return;
     var key = sha + "-" + version; if (entries.ContainsKey(key)) continue;
     var entry = new Entry(sha, stamp.Bytes); Apply(entry, result); entry.PublishedPin = manifestSha; entry.HasCachedSource = true;
     entries[key] = entry; observations[source] = new(stamp, options.UtcNow()) { Key = key };
    }
    ready.Add((manifest, manifestSha));
   }
   catch (Exception error) when (error is IOException or UnauthorizedAccessException or InvalidDataException or JsonException or InvalidOperationException or ArgumentException or System.Security.SecurityException) { }
  }
  if (ready.Count == 0) return;
  Notify();
  foreach (var item in ready) if (IsCurrentPublication(item.Path, item.Sha256)) { try { Published?.Invoke(item.Path, item.Sha256); } catch { } }
 }
 async Task ScanAsync()
 {
  var paths = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
  lock (sync) foreach (var path in manual) paths.Add(path);
  if (options.AutoQueueNewFiles)
  {
   try { foreach (var path in Directory.EnumerateFiles(options.SourceFolder, "*", SearchOption.TopDirectoryOnly)) if (string.Equals(Path.GetExtension(path), ".vrf", StringComparison.OrdinalIgnoreCase)) paths.Add(Path.GetFullPath(path)); lock (sync) status = userPaused ? "Replay preparation paused" : "Watching for stable replay files"; }
   catch (DirectoryNotFoundException) { lock (sync) status = "VALORANT Demos folder was not found; checking automatically"; }
   catch (Exception e) when (e is IOException or UnauthorizedAccessException or System.Security.SecurityException) { lock (sync) status = "Demos folder is temporarily unavailable; checking automatically"; return; }
  }
  else
  {
   lock (sync) status = userPaused ? "Replay preparation paused" : "Ready to read replays on demand";
  }
  lock (sync)
  {
   // Prefer a watched original. Keep a verified publication's own replay available when the original moves.
   var available = observations.Where(o => o.Value.Key is not null && paths.Contains(o.Key) && File.Exists(o.Key))
    .Select(o => o.Value.Key!).ToHashSet(StringComparer.OrdinalIgnoreCase);
   foreach (var entry in entries.Values)
    if (entry.HasCachedSource && !available.Contains(entry.Sha + "-" + version)) paths.Add(CachedSource(entry.Sha));
   foreach (var removed in observations.Keys.Where(x => !paths.Contains(x)).ToArray()) observations.Remove(removed);
  }
  foreach (var path in paths.OrderBy(x => x, StringComparer.OrdinalIgnoreCase))
  {
   stop.Token.ThrowIfCancellationRequested();
   // The worker can atomically replace this directory while publishing. Check its final copy at acceptance.
   lock (sync) if (active is { RepublishesSource: true } job && string.Equals(path, job.Path, StringComparison.OrdinalIgnoreCase)) continue;
   Stamp stamp;
   try { ReplayPreparationPaths.NoReparse(path); stamp = ReadStamp(path); }
   catch (Exception error) when (error is IOException or UnauthorizedAccessException or System.Security.SecurityException) { lock (sync) observations.Remove(path); continue; }
   Observation observation;
   lock (sync)
   {
    if (!observations.TryGetValue(path, out observation!) || observation.Stamp != stamp) { observations[path] = new(stamp, options.UtcNow()); continue; }
    if (observation.Key is not null || observation.Rejected || stamp.Bytes <= 0 || options.UtcNow() - observation.Since < options.StableFor) continue;
   }
   string sha;
   try { sha = await ReplayPreparationPaths.HashAsync(path, stop.Token).ConfigureAwait(false); if (!SameSource(path, stamp)) continue; }
   catch (Exception error) when (error is IOException or UnauthorizedAccessException or System.Security.SecurityException) { continue; }
   if (CachedSourceIdentity(path) is { } expected && !string.Equals(sha, expected, StringComparison.OrdinalIgnoreCase))
   {
    lock (sync) { observation.Rejected = true; observation.Message = "Cached replay copy failed its source SHA-256"; }
    continue;
   }
   var key = sha + "-" + version;
   Entry entry; bool added;
   lock (sync)
   {
    observation.Key = key;
    added = !entries.TryGetValue(key, out entry!);
    if (added) entries[key] = entry = new(sha, stamp.Bytes, stamp.Modified);
    else
    {
     if (stamp.Modified > entry.Modified) entry.Modified = stamp.Modified;
     if (entry.RestartAfterSourceChange && !ReferenceEquals(active?.Entry, entry)) { entry.State = ReplayPreparationState.Queued; entry.RestartAfterSourceChange = false; }
    }
    if (requestedPriority.Remove(path, out var priority) && priority > entry.Priority) entry.Priority = priority;
   }
   if (added && options.IsInstalledReplaySha(sha)) lock (sync) if (!again.Contains(sha)) { entry.Installed = true; entry.State = ReplayPreparationState.Ready; entry.Stage = "installed"; entry.Message = "Installed replay pack is available"; }
   // A match whose files or assets changed since it was accepted: the pinned worker's cheap existing-pack branch re-resolves current
   // map/agent assets, and its publication is verified below. A receipt alone never makes Ready (RestoreUnchanged compares every file).
  }
 }
 void StartNext(ReplayPreparationInventory inventory)
 {
  if (userPaused) return;
  var entry = WaitingEntries().FirstOrDefault(e => e.RetryAfter <= options.UtcNow() && observations.Any(o => o.Value.Key == e.Sha + "-" + version && SameSource(o.Key, o.Value.Stamp)));
  if (entry is null) return;
  var source = observations.FirstOrDefault(o => o.Value.Key == entry.Sha + "-" + version && SameSource(o.Key, o.Value.Stamp));
  if (source.Value is null) return;
  // Checking a match that is already prepared takes little memory; it must not wait for the room a new one needs.
  var republishesSource = string.Equals(source.Key, CachedSource(entry.Sha), StringComparison.OrdinalIgnoreCase);
  var resources = GetResources(republishesSource ? options.RunningGate : null);
  if (!resources.CanRun) { entry.State = ReplayPreparationState.WaitingForResources; entry.Stage = "resources"; entry.Message = Limit(resources.Reason); return; }
  entry.State = ReplayPreparationState.Preparing; entry.Stage = "starting"; entry.Message = "Preparing replay in the background";
  // A saved match checked again may only revalidate its files (seconds), or it may run the full steps again
  // when the tools changed; the progress object starts at zero and follows whichever happens.
  entry.Progress = new(entry.Bytes, options.UtcNow());
  var cancel = CancellationTokenSource.CreateLinkedTokenSource(stop.Token); active = new(entry, source.Key, source.Value.Stamp, cancel, inventory, inventoryIdentity, republishesSource);
  var job = active;
  // Earlier accepted jobs may still be in callbacks after active was cleared.
  pendingCompletion=pendingCompletion.IsCompleted?job.Completion.Task:Task.WhenAll(pendingCompletion,job.Completion.Task);
  _ = Task.Run(() => RunAsync(job));
 }
 ReplayPreparationResources GetResources(Func<ReplayPreparationResources>? gate = null)
 { try { return (gate ?? options.ResourceGate)(); } catch (Exception error) { return new(false, "Resource check unavailable: " + Limit(error.Message)); } }
 ReplayPreparationRequest Request(Job job, string attempt) => new("mvm-replay-preparation-request-1", job.Path, job.Entry.Sha, job.Stamp.Bytes, job.Stamp.Modified, version, attempt, publishRoot, Path.GetFullPath(options.AppRoot), job.Inventory) { WorkspaceRoot = workspaceRoot, ReadOnlyRoots = [.. PreparationStorage.ConfiguredReadOnlyRoots(), pythonRoot] };
 async Task RunAsync(Job job)
 {
  (string Path, string Sha256)? published = null;
  string? cleanupReceipt = null;
  ReplayPreparationRequest? request = null;
  ReplayPreparationWorkerResult? result = null;
  try
  {
   var attempt = ReplayPreparationPaths.Inside(attemptsRoot, job.Entry.Sha[..12] + "-" + Guid.NewGuid().ToString("N"));
   PreparationStorage.ValidateOutputs(options.AppRoot, workspaceRoot, attempt, publishRoot, job.Inventory.ReadOnlyRoots);
   PreparationStorage.Disjoint(Path.GetDirectoryName(publishRoot)!, pythonRoot);
   foreach (var input in job.Inventory.ReadOnlyRoots) PreparationStorage.Disjoint(Path.GetDirectoryName(publishRoot)!, input);
   PreparationStorage.EnsureDirectory(workspaceRoot, attempt);
   lock (sync) job.Entry.DetailsDirectory = attempt;
   request = Request(job, attempt);
   using var deadline = CancellationTokenSource.CreateLinkedTokenSource(job.Cancel.Token); deadline.CancelAfter(options.JobTimeout(job.Stamp.Bytes));
   try { result = await worker.RunAsync(request, (stage, message) => { lock (sync) { if (!ReferenceEquals(active, job) || job.Cancel.IsCancellationRequested) return; job.Entry.Stage = Limit(stage); job.Entry.Message = Limit(message); job.Entry.Progress?.Report(stage, message, options.UtcNow()); } Notify(); }, deadline.Token).ConfigureAwait(false); }
   catch (OperationCanceledException) when (!job.Cancel.IsCancellationRequested) { throw new InvalidDataException("Preparation exceeded its time budget; Retry starts a new attempt"); }
   job.Cancel.Token.ThrowIfCancellationRequested();
   var replacesSource = job.RepublishesSource && result.Status == "ready";
   var sourceStamp = replacesSource ? TryReadStamp(job.Path) : job.Stamp;
   if (sourceStamp is not { } acceptedStamp || acceptedStamp.Bytes != job.Stamp.Bytes || !SameSource(job.Path, acceptedStamp) ||
       !string.Equals(await ReplayPreparationPaths.HashAsync(job.Path, deadline.Token).ConfigureAwait(false), job.Entry.Sha, StringComparison.OrdinalIgnoreCase))
   { lock (sync) { job.Entry.RestartAfterSourceChange = true; job.Entry.State = ReplayPreparationState.Cancelled; job.Entry.Message = "Source changed; waiting for a stable file"; job.Cancel.Cancel(); } job.Cancel.Token.ThrowIfCancellationRequested(); }
   if (result.Status == "ready")
   {
    try
    {
     var manifestBytes = await ReplayPreparationVerification.ValidateAsync(request, result, deadline.Token).ConfigureAwait(false);
     await options.ValidatePublishedPackAsync(result.PublishedManifestPath!, manifestBytes).WaitAsync(deadline.Token).ConfigureAwait(false);
    }
    catch
    {
     // A cached-source job can hold the only surviving copy of the replay.
     if (!job.RepublishesSource) Quarantine(request, result);
     throw;
    }
   }
   else ReplayPreparationVerification.ValidateIdentity(request, result);
   job.Cancel.Token.ThrowIfCancellationRequested();
   lock (sync)
   {
    if (disposed || job.Cancel.IsCancellationRequested) return;
    if (sourceStamp is not { } finalStamp || !SameSource(job.Path, finalStamp)) { job.Entry.RestartAfterSourceChange = true; job.Entry.State = ReplayPreparationState.Cancelled; job.Entry.Message = "Source changed; waiting for a stable file"; return; }
    if (replacesSource) observations[job.Path] = new(finalStamp, options.UtcNow()) { Key = job.Entry.Sha + "-" + version };
    if (job.InventoryIdentity != inventoryIdentity && result.Status is "ready" or "needs_map_assets" or "needs_agent_assets")
    { job.Entry.State = ReplayPreparationState.Queued; job.Entry.Stage = "queued"; job.Entry.Message = "Asset inventory changed; rechecking prepared replay"; return; }
    Apply(job.Entry, result);
    if (job.Entry.State == ReplayPreparationState.WaitingForResources) job.Entry.RetryAfter = options.UtcNow() + TimeSpan.FromSeconds(Math.Max(5, options.PollInterval.TotalSeconds * 5));
    if (job.Entry.State == ReplayPreparationState.Ready)
    {
     PreparationStorage.EnsureDirectory(workspaceRoot, recordsRoot);
     var receipt = PreparationStorage.Output(workspaceRoot, ReplayPreparationPaths.Inside(recordsRoot, job.Entry.Sha + "-" + version + ".json"));
     var temporary = receipt + "." + Guid.NewGuid().ToString("N")[..8] + ".tmp";
     File.WriteAllText(temporary, JsonSerializer.Serialize(result, ReplayPreparationJson.Options)); File.Move(temporary, receipt, true);
     job.Entry.PublishedPin = result.PublishedManifestSha256;
     job.Entry.HasCachedSource = true;
     published = (result.PublishedManifestPath!, result.PublishedManifestSha256!);
     job.Accepted = true; cleanupReceipt = receipt;
    }
   }
   // Disk deletion and even metadata reads can block in antivirus/filesystem filters. The actual
   // loaders and atomic Ready receipt have succeeded; prune optional streams without holding sync,
   // so Snapshot/Find remain responsive, then publish the completion callback in finally.
   if (cleanupReceipt is not null) { RememberUnchanged(job.Entry.Sha, result.PublishedManifestSha256!, job.InventoryIdentity); RecordAcceptedCleanup(request, result, cleanupReceipt); PruneSupersededArtifacts(request, result); }
  }
  catch (OperationCanceledException) when (!job.Cancel.IsCancellationRequested)
  { lock (sync) { job.Entry.State = ReplayPreparationState.Failed; job.Entry.Stage = "timeout"; job.Entry.Message = "Preparation exceeded its time budget; Retry starts a new attempt"; } }
  catch (OperationCanceledException)
  {
   lock (sync)
   {
    if (job.ResourceInterrupted && !job.UserCancelled && !disposed) { job.Entry.State = ReplayPreparationState.WaitingForResources; job.Entry.Stage = "resources"; }
    else if (job.Entry.State != ReplayPreparationState.Cancelled) { job.Entry.State = ReplayPreparationState.Cancelled; job.Entry.Stage = "cancelled"; job.Entry.Message = "Preparation cancelled"; }
   }
  }
  catch (Exception error)
  { lock (sync) { if (!disposed && !job.UserCancelled) { job.Entry.State = ReplayPreparationState.Failed; job.Entry.Stage = "failed"; job.Entry.Message = Limit(error.Message); } } }
  finally
  {
   try
   {
   bool refresh;
   lock (sync)
   {
    if (ReferenceEquals(active, job)) active = null;
    if (job.UserCancelled || job.Cancel.IsCancellationRequested || job.Entry.State != ReplayPreparationState.Ready) published = null;
    if (!job.UserCancelled && job.Entry.RestartAfterSourceChange && observations.Any(o => o.Value.Key == job.Entry.Sha + "-" + version && SameSource(o.Key, o.Value.Stamp))) { job.Entry.State = ReplayPreparationState.Queued; job.Entry.RestartAfterSourceChange = false; }
    refresh = job.Entry.State != ReplayPreparationState.WaitingForResources; job.Cancel.Dispose();
   }
   Notify();
   if (published is { } ready && IsCurrentPublication(ready.Path, ready.Sha256))
   { try { Published?.Invoke(ready.Path, ready.Sha256); } catch { } }
   if (refresh && !stop.IsCancellationRequested) Refresh();
   }
   finally{job.Completion.TrySetResult();}
  }
 }
 void RecordAcceptedCleanup(ReplayPreparationRequest request, ReplayPreparationWorkerResult result, string receipt)
 {
  ReplayPreparationAttemptCleanup.Report report;
  try { PreparationStorage.Output(workspaceRoot, request.AttemptRoot); report = ReplayPreparationAttemptCleanup.DeleteAcceptedStreams(request, result, attemptsRoot, receipt); }
  catch (Exception error) when (error is IOException or UnauthorizedAccessException or InvalidDataException or JsonException or KeyNotFoundException or InvalidOperationException or System.Security.SecurityException)
  { report = new("refused", 0, 0, Limit(error.Message)); }
  // Cleanup is bounded best effort and cannot invalidate a genuinely accepted pack.
  try { File.WriteAllText(PreparationStorage.Output(workspaceRoot, ReplayPreparationPaths.Inside(request.AttemptRoot, "cleanup-result.json")), JsonSerializer.Serialize(report, ReplayPreparationJson.Options)); }
  catch (Exception error) when (error is IOException or UnauthorizedAccessException or InvalidDataException or System.Security.SecurityException) { }
 }
 // Bounded post-acceptance garbage collection: remove superseded history backups, old prepared-match
 // checkpoints and older-version receipts for this exact replay SHA after the new publication is accepted.
 void PruneSupersededArtifacts(ReplayPreparationRequest request, ReplayPreparationWorkerResult result)
 {
  var sha = request.SourceSha256;
  if (!ReplayPreparationPaths.IsSha(sha)) return;
  try
  {
   var historyRoot = ReplayPreparationPaths.Inside(cacheRoot, "history");
   if (Directory.Exists(historyRoot))
   {
    var prefix = sha + "-";
    foreach (var dir in Directory.EnumerateDirectories(historyRoot, prefix + "*", SearchOption.TopDirectoryOnly).Take(64))
    {
     var name = Path.GetFileName(dir);
     if (!name.StartsWith(prefix, StringComparison.OrdinalIgnoreCase) || name.Length != prefix.Length + 32 || !name[prefix.Length..].All(Uri.IsHexDigit)) continue;
     try { var target = PreparationStorage.Output(workspaceRoot, ReplayPreparationPaths.Inside(historyRoot, dir)); Directory.Delete(target, recursive: true); }
     catch (Exception error) when (error is IOException or UnauthorizedAccessException or InvalidDataException or System.Security.SecurityException) { }
    }
   }
  }
  catch (Exception error) when (error is IOException or UnauthorizedAccessException or InvalidDataException or System.Security.SecurityException) { }
  try
  {
   var preparedRoot = ReplayPreparationPaths.Inside(cacheRoot, Path.Combine("prepared-matches", sha));
   if (Directory.Exists(preparedRoot))
   {
    var keep = string.IsNullOrWhiteSpace(result.PreparedManifestPath) ? null : Path.GetDirectoryName(Path.GetFullPath(result.PreparedManifestPath));
    foreach (var dir in Directory.EnumerateDirectories(preparedRoot, "*", SearchOption.TopDirectoryOnly).Take(64))
    {
     var full = Path.GetFullPath(dir);
     var name = Path.GetFileName(full);
     if (keep is not null && string.Equals(full, keep, StringComparison.OrdinalIgnoreCase)) continue;
     if (name.Contains("-pending-", StringComparison.OrdinalIgnoreCase)) continue;
     if (!name.StartsWith("prep-v2-", StringComparison.OrdinalIgnoreCase) && !ReplayPreparationPaths.IsSha(name)) continue;
     try
     {
      var target = PreparationStorage.Output(workspaceRoot, ReplayPreparationPaths.Inside(preparedRoot, full));
      Directory.Delete(target, recursive: true);
      var lockFile = target + ".lock";
      if (File.Exists(lockFile)) File.Delete(PreparationStorage.Output(workspaceRoot, ReplayPreparationPaths.Inside(preparedRoot, lockFile)));
     }
     catch (Exception error) when (error is IOException or UnauthorizedAccessException or InvalidDataException or System.Security.SecurityException) { }
    }
   }
  }
  catch (Exception error) when (error is IOException or UnauthorizedAccessException or InvalidDataException or System.Security.SecurityException) { }
  try
  {
   var prefix = sha + "-";
   var keepReceipt = sha + "-" + version + ".json";
   var keepUnchanged = sha + "-" + version + ".unchanged.json";
   foreach (var file in Directory.EnumerateFiles(recordsRoot, prefix + "*.json", SearchOption.TopDirectoryOnly).Take(64))
   {
    var name = Path.GetFileName(file);
    if (!name.StartsWith(prefix, StringComparison.OrdinalIgnoreCase) || !name.EndsWith(".json", StringComparison.OrdinalIgnoreCase)) continue;
    if (string.Equals(name, keepReceipt, StringComparison.OrdinalIgnoreCase) || string.Equals(name, keepUnchanged, StringComparison.OrdinalIgnoreCase)) continue;
    try { File.Delete(PreparationStorage.Output(workspaceRoot, ReplayPreparationPaths.Inside(recordsRoot, file))); }
    catch (Exception error) when (error is IOException or UnauthorizedAccessException or InvalidDataException or System.Security.SecurityException) { }
   }
  }
  catch (Exception error) when (error is IOException or UnauthorizedAccessException or InvalidDataException or System.Security.SecurityException) { }
 }
 void Quarantine(ReplayPreparationRequest request, ReplayPreparationWorkerResult result)
 {
  // Only this worker's exact-SHA generated directory may be moved out of the discoverable root.
  // Keep the rejected bytes for diagnosis; never touch installed/manual packs or source files.
  try
  {
   var directory = ReplayPreparationPaths.Inside(publishRoot, request.SourceSha256);
   if (result.PublishedManifestPath is null || !string.Equals(Path.GetFullPath(result.PublishedManifestPath), Path.Combine(directory, "replay-manifest.json"), StringComparison.OrdinalIgnoreCase) || !Directory.Exists(directory)) return;
   PreparationStorage.Output(workspaceRoot, directory);
   PreparationStorage.EnsureDirectory(workspaceRoot, rejectedRoot);
   Directory.Move(directory, ReplayPreparationPaths.Inside(rejectedRoot, request.SourceSha256 + "-" + Guid.NewGuid().ToString("N")));
  }
  catch (Exception error) when (error is IOException or UnauthorizedAccessException or InvalidDataException or System.Security.SecurityException) { }
 }
 static void Apply(Entry entry, ReplayPreparationWorkerResult result)
 {
  entry.PublishedPin = null;
  entry.State = result.Status switch { "ready" => ReplayPreparationState.Ready, "needs_map_assets" => ReplayPreparationState.NeedsMapAssets, "needs_agent_assets" => ReplayPreparationState.NeedsAgentAssets, "unsupported_version" => ReplayPreparationState.UnsupportedVersion, "waiting_for_resources" => ReplayPreparationState.WaitingForResources, "cancelled" => ReplayPreparationState.Cancelled, _ => ReplayPreparationState.Failed };
  entry.Stage = Limit(result.Stage.Length > 0 ? result.Stage : result.Status); entry.Message = Limit(result.Message.Length > 0 ? result.Message : result.Status.Replace('_', ' ')); entry.Manifest = result.Status == "ready" ? result.PublishedManifestPath : null;
  entry.Unavailable = result.UnavailableLayers.ValueKind switch
  {
   JsonValueKind.Object => result.UnavailableLayers.EnumerateObject().Take(64).Select(p => Limit(p.Name + ": " + p.Value.ToString())).ToArray(),
   JsonValueKind.Array => result.UnavailableLayers.EnumerateArray().Take(64).Select(p => Limit(p.ToString())).ToArray(),
   _ => []
  };
  entry.Logs = result.LogPaths.Take(64).ToArray();
  entry.MatchPrepared = result.MatchPrepared || result.Status == "ready";
  entry.ErrorDetail = string.IsNullOrWhiteSpace(result.ErrorDetail) ? null : Limit(result.ErrorDetail);
 }
 static Stamp ReadStamp(string path) { var info = new FileInfo(path); return new(info.Length, info.LastWriteTimeUtc.Ticks, info.CreationTimeUtc.Ticks); }
 static Stamp? TryReadStamp(string path)
 {
  try { ReplayPreparationPaths.NoReparse(path); return ReadStamp(path); }
  catch (Exception error) when (error is IOException or UnauthorizedAccessException or System.Security.SecurityException) { return null; }
 }
 static bool SameSource(string path, Stamp stamp) => TryReadStamp(path) == stamp;
 string CachedSource(string sha) => Path.Combine(publishRoot, sha, "replay.vrf");
 string? CachedSourceIdentity(string path)
 {
  var sha = Path.GetFileName(Path.GetDirectoryName(path));
  return ReplayPreparationPaths.IsSha(sha) && string.Equals(path, CachedSource(sha!), StringComparison.OrdinalIgnoreCase) ? sha : null;
 }
 static string Limit(string value) => value.Length <= 2048 ? value : value[..2048];
 void Notify() { ReplayPreparationSnapshot snapshot; lock (sync) { if (disposed) return; snapshot = CreateSnapshot(); if (notified is not null && notified.Status == snapshot.Status && notified.Items.SequenceEqual(snapshot.Items)) return; notified = snapshot; } try { Changed?.Invoke(snapshot); } catch { } }
 public void Dispose()
 { lock (sync) { if (disposed) return; disposed = true; stop.Cancel(); active?.Cancel.Cancel(); } }
}
