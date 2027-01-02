namespace ValorantMvm;

// Installation and explicitly pinned asset inventories are read-only. Only this separate
// per-user boundary owns preparation attempts, receipts and generated packs.
static class PreparationStorage
{
 internal static string ChoiceFile => Path.Combine(LinkPaths.Local, "VALORANT Movie Maker", "workspace-location.txt");
 internal static string? SavedChoice()
 {
  try
  {
   if (!File.Exists(ChoiceFile)) return null;
   var saved = File.ReadAllText(ChoiceFile).Trim();
   return string.IsNullOrWhiteSpace(saved) ? null : saved;
  }
  catch (Exception error) when (error is IOException or UnauthorizedAccessException or System.Security.SecurityException) { return null; }
 }
 internal static void SaveChoice(string appRoot, string? folder)
 {
  if (string.IsNullOrWhiteSpace(folder))
  {
   try { if (File.Exists(ChoiceFile)) File.Delete(ChoiceFile); }
   catch (Exception error) when (error is IOException or UnauthorizedAccessException) { throw new IOException("Could not reset the working folder: " + error.Message, error); }
   return;
  }
  var resolved = LocalPath(folder);
  Disjoint(resolved, appRoot);
  Directory.CreateDirectory(resolved);
  var dir = Path.GetDirectoryName(ChoiceFile)!;
  Directory.CreateDirectory(dir);
  var temp = ChoiceFile + "." + Guid.NewGuid().ToString("N") + ".tmp";
  File.WriteAllText(temp, resolved);
  File.Move(temp, ChoiceFile, true);
 }
 internal static string ResolveRoot(string appRoot, string? configured = null, string? localApplicationData = null)
 {
  configured ??= Environment.GetEnvironmentVariable("MVM_WORKSPACE_ROOT");
  var chosen = !string.IsNullOrWhiteSpace(configured) ? configured
   : localApplicationData is null && SavedChoice() is { } saved ? saved
   : Path.Combine(localApplicationData ?? LinkPaths.Local, "VALORANT Movie Maker", "workspace");
  var root = LocalPath(chosen);
  Disjoint(root, appRoot); return root;
 }
 internal static string LocalPath(string path)
 {
  if (string.IsNullOrWhiteSpace(path) || !Path.IsPathFullyQualified(path) || path.StartsWith("\\", StringComparison.Ordinal) || path.StartsWith("//", StringComparison.Ordinal) || path.Contains('\0') || path.Skip(2).Contains(':'))
   throw new InvalidDataException("Preparation storage requires an absolute local disk path without device or alternate-stream paths.");
  var full = Path.TrimEndingDirectorySeparator(Path.GetFullPath(path));
  if (string.Equals(full, Path.GetPathRoot(full), StringComparison.OrdinalIgnoreCase)) throw new InvalidDataException("A volume root cannot be preparation storage.");
  for (string? current = full; current is not null; current = Path.GetDirectoryName(current))
   if (LinkPaths.IsLink(current)) throw new IOException("Preparation paths cannot use reparse points.");
  return full;
 }
 internal static bool Contains(string root, string path)
 {
  root = Path.TrimEndingDirectorySeparator(Path.GetFullPath(root)); path = Path.GetFullPath(path);
  return path.Equals(root, StringComparison.OrdinalIgnoreCase) || path.StartsWith(root + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase);
 }
 internal static void Disjoint(string output, string input)
 {
  output = LocalPath(output); input = LocalPath(input);
  if (Contains(output, input) || Contains(input, output)) throw new InvalidDataException("Preparation outputs overlap the installation or a read-only input.");
 }
 internal static string Output(string workspace, string path)
 {
  workspace = LocalPath(workspace); var full = Path.GetFullPath(Path.IsPathRooted(path) ? path : Path.Combine(workspace, path));
  if (!Contains(workspace, full)) throw new InvalidDataException("Preparation path escapes its workspace root.");
  if (full.Equals(workspace, StringComparison.OrdinalIgnoreCase)) throw new InvalidDataException("Preparation output must be below its workspace root.");
  LocalPath(full);
  // An explicit asset root stays read-only even when empty, missing or unsupported.
  foreach (var input in ConfiguredReadOnlyRoots()) Disjoint(full, input);
  return full;
 }
 internal static IEnumerable<string> ConfiguredReadOnlyRoots() =>
  (Environment.GetEnvironmentVariable("MVM_DATA_ROOTS") ?? "").Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).Select(Path.GetFullPath);
 internal static string ToolOutput(string appRoot, string workspace, string path)
 {
  var output = Output(workspace, path);
  // Inventory/map work can run before the replay service exists. The installed
  // manifest's external Python directory is still a tool input at that point.
  var manifestPath = Path.Combine(LocalPath(appRoot), "replay-tools", "preparation-tools.json");
  LocalPath(manifestPath);
  if (File.Exists(manifestPath))
  {
   using var stream = File.OpenRead(manifestPath);
   if (stream.Length > 256 * 1024) throw new InvalidDataException("Preparation tool manifest exceeds its byte limit.");
   using var document = System.Text.Json.JsonDocument.Parse(stream);
   if (document.RootElement.TryGetProperty("python", out var python) && python.TryGetProperty("path", out var value) && value.GetString() is { Length: > 0 } runtime)
   {
    var executable = LocalPath(Path.IsPathRooted(runtime) ? runtime : Path.Combine(Path.GetDirectoryName(manifestPath)!, runtime));
    Disjoint(output, Path.GetDirectoryName(executable)!);
   }
  }
  return output;
 }
 internal static void EnsureDirectory(string workspace, string path)
 {
  path = Output(workspace, path); Directory.CreateDirectory(path); LocalPath(path);
 }
 internal static void ValidateOutputs(string appRoot, string workspace, string attempt, string publish, IEnumerable<string> readOnlyRoots)
 {
  Disjoint(workspace, appRoot); attempt = Output(workspace, attempt); publish = Output(workspace, publish); Disjoint(attempt, publish);
  foreach (var input in readOnlyRoots)
  { Disjoint(attempt, input); Disjoint(publish, input); }
 }
 internal static string CacheRoot(string appRoot) => Path.Combine(ResolveRoot(appRoot), "prepared-replays");
 // Discovery must remain usable when only optional writable preparation is unavailable.
 internal static string? AvailableRoot(string appRoot)
 {
  try { return ResolveRoot(appRoot); }
  catch (Exception error) when (error is IOException or InvalidDataException or UnauthorizedAccessException or ArgumentException or NotSupportedException) { return null; }
 }
 internal static IEnumerable<string> RecoveryRoots(string appRoot)
 {
  if (AvailableRoot(appRoot) is { } workspace) yield return Path.Combine(workspace, "prepared-replays");
  yield return Path.Combine(Path.GetFullPath(appRoot), "prepared-replays");
 }
 internal static string PittReceiptPath(string appRoot) => Path.Combine(ResolveRoot(appRoot), "compatibility", ".automatic-replay-pitt-map.json");
 internal static IEnumerable<string> PittReceiptPaths(string appRoot)
 {
  if (AvailableRoot(appRoot) is { } workspace) yield return Path.Combine(workspace, "compatibility", ".automatic-replay-pitt-map.json");
  yield return Path.Combine(appRoot, ".automatic-replay-pitt-map.json");
 }
}
