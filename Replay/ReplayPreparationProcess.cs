using System.Diagnostics;
using System.Text;
using System.Text.Json;

namespace ValorantMvm;

// The only process launcher: an explicitly pinned local Python and worker, with owned-tree cancellation.
sealed class ReplayPreparationProcess(ReplayPreparationOptions options) : IReplayPreparationWorker
{
 readonly record struct FileStamp(string Path, long Bytes, long Modified, long Created);
 sealed record VerifiedBundle(string ManifestPath, string Version, string Python, string Worker, FileStamp[] Stamps);
 readonly object verifySync = new();
 VerifiedBundle? verifiedBundle;

 public async Task<ReplayPreparationWorkerResult> RunAsync(ReplayPreparationRequest request, Action<string, string> status, CancellationToken cancellationToken)
 {
  var workspace = PreparationStorage.ResolveRoot(options.AppRoot, options.WorkspaceRoot);
  if (!string.Equals(Path.GetFullPath(request.AppRoot), Path.GetFullPath(options.AppRoot), StringComparison.OrdinalIgnoreCase) ||
      !string.Equals(Path.GetFullPath(request.OutputRoot), workspace, StringComparison.OrdinalIgnoreCase)) throw new InvalidDataException("Preparation request roots differ from the configured installation/workspace.");
  PreparationStorage.ValidateOutputs(options.AppRoot, workspace, request.AttemptRoot, request.PublishRoot, request.Inventory.ReadOnlyRoots.Concat(request.ReadOnlyRoots));
  var (python, worker) = await VerifyToolsCoreAsync(request.ToolVersion, allowSessionCache: true, cancellationToken).ConfigureAwait(false);
  foreach (var output in new[] { request.AttemptRoot, Path.GetDirectoryName(request.PublishRoot)! })
   PreparationStorage.Disjoint(output, Path.GetDirectoryName(python)!);
  var attempt = PreparationStorage.Output(workspace, request.AttemptRoot);
  var requestPath = ReplayPreparationPaths.Inside(attempt, "request.json"); var statusPath = ReplayPreparationPaths.Inside(attempt, "status.json"); var resultPath = ReplayPreparationPaths.Inside(attempt, "result.json");
  var temp = ReplayPreparationPaths.Inside(attempt, "tmp"); PreparationStorage.EnsureDirectory(workspace, temp);
  await File.WriteAllTextAsync(requestPath, JsonSerializer.Serialize(request, ReplayPreparationJson.Options), cancellationToken).ConfigureAwait(false);
  var start = new ProcessStartInfo(python) { UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true, RedirectStandardError = true, WorkingDirectory = attempt };
  foreach (var argument in new[] { "-B", "-E", "-s", worker, "--request", requestPath, "--status", statusPath, "--result", resultPath }) start.ArgumentList.Add(argument);
  start.Environment["TEMP"] = temp; start.Environment["TMP"] = temp; start.Environment.Remove("PYTHONPATH"); start.Environment.Remove("PYTHONHOME");
  using var process = new Process { StartInfo = start };
  cancellationToken.ThrowIfCancellationRequested();
  if (!process.Start()) throw new IOException("Could not start the pinned replay preparation worker");
  try { process.PriorityClass = ProcessPriorityClass.BelowNormal; } catch (Exception error) when (error is InvalidOperationException or System.ComponentModel.Win32Exception or PlatformNotSupportedException) { }
  using var registration = cancellationToken.Register(() => { try { if (!process.HasExited) process.Kill(entireProcessTree: true); } catch (Exception error) when (error is InvalidOperationException or System.ComponentModel.Win32Exception or NotSupportedException) { } });
  using var outputStop = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
  var stdout = DrainAsync(process.StandardOutput, outputStop.Token); var stderr = DrainAsync(process.StandardError, outputStop.Token);
  try
  {
   var exit = process.WaitForExitAsync(cancellationToken);
   while (!exit.IsCompleted)
   {
    ReadStatus(statusPath, status);
    await Task.WhenAny(exit, Task.Delay(250, cancellationToken)).ConfigureAwait(false); cancellationToken.ThrowIfCancellationRequested();
   }
   await exit.ConfigureAwait(false); ReadStatus(statusPath, status);
   outputStop.CancelAfter(TimeSpan.FromSeconds(2));
   var output = await stdout.ConfigureAwait(false); var errors = await stderr.ConfigureAwait(false);
   await File.WriteAllTextAsync(ReplayPreparationPaths.Inside(attempt, "worker-stdout.log"), output, CancellationToken.None).ConfigureAwait(false);
   await File.WriteAllTextAsync(ReplayPreparationPaths.Inside(attempt, "worker-stderr.log"), errors, CancellationToken.None).ConfigureAwait(false);
   cancellationToken.ThrowIfCancellationRequested();
   if (!File.Exists(resultPath)) throw new InvalidDataException($"Preparation worker exited {process.ExitCode} without a result. {Tail(errors)}");
   using var result = ReplayPreparationPaths.ReadJson(resultPath, 1024 * 1024);
   var parsed = result.RootElement.Deserialize<ReplayPreparationWorkerResult>(ReplayPreparationJson.Options) ?? throw new InvalidDataException("Preparation result is empty");
   if (process.ExitCode != 0 && parsed.Status == "ready") throw new InvalidDataException("Preparation worker failed despite a Ready result");
   return parsed;
  }
  finally
  {
   try { if (!process.HasExited) { process.Kill(entireProcessTree: true); await process.WaitForExitAsync().WaitAsync(TimeSpan.FromSeconds(5)).ConfigureAwait(false); } } catch (Exception error) when (error is InvalidOperationException or System.ComponentModel.Win32Exception or TimeoutException or NotSupportedException) { }
   outputStop.Cancel(); await Task.WhenAll(stdout, stderr).ConfigureAwait(false);
  }
 }
 internal Task<(string Python, string Worker)> VerifyToolsAsync(string version, CancellationToken cancellationToken) =>
  VerifyToolsCoreAsync(version, allowSessionCache: false, cancellationToken);
 async Task<(string Python, string Worker)> VerifyToolsCoreAsync(string version, bool allowSessionCache, CancellationToken cancellationToken)
 {
  var manifestPath = ReplayPreparationPaths.Inside(options.AppRoot, options.BundleManifestPath);
  if (allowSessionCache && TryReuseVerifiedBundle(manifestPath, version, out var cached)) return cached;
  var stamps = new Dictionary<string, FileStamp>(StringComparer.OrdinalIgnoreCase)
  {
   [manifestPath] = ReadFileStamp(manifestPath)
  };
  using var document = ReplayPreparationPaths.ReadJson(manifestPath, 256 * 1024); var manifest = document.RootElement;
  if (ToolVersion(manifest) != version) throw new InvalidDataException("Preparation tool version changed; restart to use the new bundle");
  var bundleRoot = Path.GetDirectoryName(manifestPath)!;
  var pythonPin = manifest.GetProperty("python"); var python = PythonPath(options, manifestPath, manifest);
  stamps[python] = await VerifyPinAsync(python, pythonPin, cancellationToken).ConfigureAwait(false);
  var workerPin = manifest.GetProperty("worker"); var worker = ReplayPreparationPaths.Inside(bundleRoot, workerPin.GetProperty("path").GetString() ?? "");
  stamps[worker] = await VerifyPinAsync(worker, workerPin, cancellationToken).ConfigureAwait(false);
  var files = manifest.GetProperty("files"); if (files.ValueKind != JsonValueKind.Array || files.GetArrayLength() is < 1 or > 4096) throw new InvalidDataException("Preparation bundle has no bounded dependency pins");
  var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
  foreach (var pin in files.EnumerateArray())
  {
   var path = ReplayPreparationPaths.Inside(bundleRoot, pin.GetProperty("path").GetString() ?? "");
   if (!seen.Add(path)) throw new InvalidDataException("Preparation dependency pin is duplicated");
   stamps[path] = await VerifyPinAsync(path, pin, cancellationToken).ConfigureAwait(false);
  }
  if (allowSessionCache)
  {
   var ordered = stamps.Values.OrderBy(s => s.Path, StringComparer.OrdinalIgnoreCase).ToArray();
   if (ordered.All(MatchesStamp))
   {
    lock (verifySync) verifiedBundle = new(manifestPath, version, python, worker, ordered);
   }
  }
  return (python, worker);
 }
 bool TryReuseVerifiedBundle(string manifestPath, string version, out (string Python, string Worker) verified)
 {
  VerifiedBundle? snapshot;
  lock (verifySync) snapshot = verifiedBundle;
  if (snapshot is not null &&
      string.Equals(snapshot.ManifestPath, manifestPath, StringComparison.OrdinalIgnoreCase) &&
      snapshot.Version == version &&
      snapshot.Stamps.All(MatchesStamp))
  {
   verified = (snapshot.Python, snapshot.Worker);
   return true;
  }
  verified = default;
  return false;
 }
 static FileStamp ReadFileStamp(string path)
 {
  ReplayPreparationPaths.NoReparse(path);
  var info = new FileInfo(path);
  if (!info.Exists) throw new FileNotFoundException("Preparation bundle file is missing", path);
  return new(path, info.Length, info.LastWriteTimeUtc.Ticks, info.CreationTimeUtc.Ticks);
 }
 static bool MatchesStamp(FileStamp expected)
 {
  try { return ReadFileStamp(expected.Path) == expected; }
  catch (Exception error) when (error is IOException or UnauthorizedAccessException or System.Security.SecurityException) { return false; }
 }
 internal const string DefaultFormatVersion = "mvm-replay-pack-format-1";
 internal static bool IsValidToken(string? value) =>
  value is { Length: >= 1 and <= 128 } && value.All(c => char.IsAsciiLetterOrDigit(c) || c is '.' or '-' or '_');
 internal static string ToolVersion(JsonElement manifest)
 {
  if(manifest.GetProperty("schema").GetString()!="mvm-replay-preparation-tools-1")throw new InvalidDataException("Unsupported preparation tool manifest");
  var version=manifest.GetProperty("version").GetString()??throw new InvalidDataException("Missing tool version");
  if(!IsValidToken(version))throw new InvalidDataException("Invalid tool version");
  return version;
 }
 internal static string FormatVersion(JsonElement manifest)
 {
  if (manifest.TryGetProperty("format_version", out var value) && value.ValueKind == JsonValueKind.String)
  {
   var format = value.GetString();
   if (!IsValidToken(format)) throw new InvalidDataException("Invalid preparation format version");
   return format!;
  }
  return DefaultFormatVersion;
 }
 // Shared with constructor preflight: qualification of a path grants no output ownership.
 internal static string PythonPath(ReplayPreparationOptions options, string manifestPath, JsonElement manifest)
 {
  var bundleRoot = Path.GetDirectoryName(manifestPath)!;
  var pythonValue = manifest.GetProperty("python").GetProperty("path").GetString() ?? "";
  var python = Path.GetFullPath(Path.IsPathRooted(pythonValue) ? pythonValue : Path.Combine(bundleRoot, pythonValue));
  var appRoot = Path.GetFullPath(options.AppRoot).TrimEnd(Path.DirectorySeparatorChar);
  if (!python.StartsWith(appRoot + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase))
  {
   var allowed = new List<string>
   {
    Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Programs", "Python", "Python312", "python.exe"),
    Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "Python312", "python.exe")
   };
   if (options.InstalledPythonPath is { } installed && string.Equals(Path.GetFileName(installed), "python.exe", StringComparison.OrdinalIgnoreCase) && string.Equals(Path.GetFileName(Path.GetDirectoryName(installed)), "Python312", StringComparison.OrdinalIgnoreCase)) allowed.Add(Path.GetFullPath(installed));
   if (!allowed.Any(path => Path.GetFullPath(path).Equals(python, StringComparison.OrdinalIgnoreCase))) throw new InvalidDataException("Python must be bundled or the explicitly pinned installed Python312 runtime");
  }
  else ReplayPreparationPaths.Inside(options.AppRoot, python);
  ReplayPreparationPaths.NoReparse(python); return python;
 }
 static async Task<FileStamp> VerifyPinAsync(string path, JsonElement pin, CancellationToken cancellationToken)
 {
  var before = ReadFileStamp(path);
  var sha = pin.GetProperty("sha256").GetString();
  if (!ReplayPreparationPaths.IsSha(sha) || !string.Equals(await ReplayPreparationPaths.HashAsync(path, cancellationToken).ConfigureAwait(false), sha, StringComparison.OrdinalIgnoreCase)) throw new InvalidDataException("Preparation tool/dependency pin does not match: " + Path.GetFileName(path));
  var after = ReadFileStamp(path);
  if (after != before) throw new InvalidDataException("Preparation tool/dependency changed during verification: " + Path.GetFileName(path));
  return after;
 }
 static void ReadStatus(string path, Action<string, string> status)
 {
  try
  {
   if (!File.Exists(path)) return;
   using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
   if (stream.Length is <= 0 or > 64 * 1024) return;
   using var document = JsonDocument.Parse(stream, new() { MaxDepth = 48 }); var root = document.RootElement;
   if (root.GetProperty("schema").GetString() != "mvm-replay-preparation-status-1") return;
   status(root.TryGetProperty("stage", out var stage) ? stage.GetString() ?? "" : "", root.TryGetProperty("message", out var message) ? message.GetString() ?? "" : "");
  }
  catch (Exception error) when (error is IOException or UnauthorizedAccessException or JsonException or KeyNotFoundException or InvalidOperationException) { }
 }
 static async Task<string> DrainAsync(StreamReader reader, CancellationToken cancellationToken)
 {
  var output = new StringBuilder(); var buffer = new char[2048];
  try { while (true) { var read = await reader.ReadAsync(buffer, cancellationToken).ConfigureAwait(false); if (read == 0) break; output.Append(buffer, 0, read); if (output.Length > 16 * 1024) output.Remove(0, output.Length - 16 * 1024); } }
  catch (OperationCanceledException) { } catch (IOException) { }
  return output.ToString();
 }
 static string Tail(string value) => value.Length <= 2048 ? value : value[^2048..];
}
