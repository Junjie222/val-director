using System.Text.Json;

namespace ValorantMvm;

// What a run was asked to do. Two runs with the same inputs make the same map, so a stopped one can be continued.
sealed record MapPreparationInputs(string InstallRoot, string NativePackage, string DisplayName, string ToolVersion, string ExecutableSha256, string? MappingsSha256, bool GraphicsCheck, string? ListSha256 = null);
// The run ended because of something outside it: the game was started, a render was started, the PC was full.
sealed class MapPreparationStopped(string reason) : InvalidOperationException(reason);
sealed record MapPreparationRunEnd(DateTime Utc, string State, string Stage, string Message);

// The folder of one map being prepared. It remembers which steps finished. A run that was stopped (cancelled, game started, PC switched off,
// out of memory) goes on in the same folder at the next start: finished steps stay, the step that was under way runs again.
// A run that failed twice in the same way is left alone and the next start uses a new folder.
// After an update of the tools a stopped map goes on too: every step runs again, and mapkit keeps the parts that the new tools would make the same way.
sealed class MapPreparationAttempt : IDisposable
{
 sealed record State(string Schema, MapPreparationInputs Inputs, List<string> Steps, List<MapPreparationRunEnd> Runs);
 const string Name = "attempt.json", Schema = "mvm-map-preparation-attempt-1";
 static readonly JsonSerializerOptions indented = new() { WriteIndented = true };
 readonly State state; readonly FileStream hold;
 internal string Folder { get; }
 // 1 for a new folder, 2 for the first continuation.
 internal int Run => state.Runs.Count + 1;
 MapPreparationAttempt(string folder, State state, FileStream hold) { Folder = folder; this.state = state; this.hold = hold; }

 internal static MapPreparationAttempt Open(string workspace, string work, MapPreparationInputs inputs, bool keepsParts = false)
 {
  var folders = new DirectoryInfo(work).EnumerateDirectories().Where(d => d.Name.Length == 32 && d.Name.All(Uri.IsHexDigit) && (d.Attributes & FileAttributes.ReparsePoint) == 0).OrderByDescending(d => d.LastWriteTimeUtc).Take(64).ToArray();
  foreach (var olderTools in keepsParts ? new[] { false, true } : [false])
   foreach (var folder in folders) if (Continue(PreparationStorage.Output(workspace, folder.FullName), inputs, olderTools) is { } earlier) return earlier;
  var fresh = PreparationStorage.Output(workspace, MapPreparationFiles.Inside(work, Guid.NewGuid().ToString("N"))); PreparationStorage.EnsureDirectory(workspace, fresh);
  var attempt = new MapPreparationAttempt(fresh, new(Schema, inputs, [], []), Hold(fresh)); attempt.Save(); return attempt;
 }
 static MapPreparationAttempt? Continue(string folder, MapPreparationInputs inputs, bool olderTools)
 {
  FileStream? hold = null;
  try
  {
   var file = Path.Combine(folder, Name); if (!File.Exists(file) || new FileInfo(file).Length > 1 << 20) return null;
   hold = Hold(folder); // refused while another Director works in it
   var state = JsonSerializer.Deserialize<State>(File.ReadAllBytes(file));
   if (state is not { Schema: Schema, Inputs: not null, Steps: not null, Runs: not null } || (state.Inputs.ToolVersion != inputs.ToolVersion) != olderTools || state.Inputs with { ToolVersion = inputs.ToolVersion } != inputs || state.Runs.LastOrDefault()?.State == "completed" ||
    !olderTools && state.Runs is [.., var before, var last] && last.State == "failed" && before with { Utc = last.Utc } == last) { hold.Dispose(); return null; }
   // Without an end the program was closed or the PC was switched off.
   if (File.Exists(Path.Combine(folder, "running"))) state.Runs.Add(new(DateTime.UtcNow, "interrupted", "", ""));
   // The entry also keeps a failure of the older tools from counting against the new ones.
   if (olderTools) { state.Runs.Add(new(DateTime.UtcNow, "tools updated", "", "")); state = state with { Inputs = inputs, Steps = [] }; }
   return new(folder, state, hold);
  }
  catch (Exception error) when (error is IOException or UnauthorizedAccessException or JsonException or NotSupportedException) { hold?.Dispose(); return null; }
 }
 static FileStream Hold(string folder) => new(Path.Combine(folder, "in-use"), FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None, 1, FileOptions.DeleteOnClose);

 internal void Begin() { Save(); File.WriteAllText(Path.Combine(Folder, "running"), ""); }
 internal bool Finished(string step) => state.Steps.Contains(step);
 internal void Finish(string step) { state.Steps.Add(step); Save(); }
 internal void End(string result, string stage, string message) { state.Runs.Add(new(DateTime.UtcNow, result, stage, message)); Save(); File.Delete(Path.Combine(Folder, "running")); }
 // The tools never write over a file. What an unfinished step left behind is kept under another name.
 internal static void MoveAside(IEnumerable<string> outputs)
 {
  foreach (var output in outputs.Where(o => File.Exists(o) || Directory.Exists(o)))
  {
   var n = 1; while (File.Exists($"{output}.earlier-{n}") || Directory.Exists($"{output}.earlier-{n}")) n++;
   if (File.Exists(output)) File.Move(output, $"{output}.earlier-{n}"); else Directory.Move(output, $"{output}.earlier-{n}");
  }
 }
 // Links inside are removed, not followed. A file that is still in use stays behind; that harms nothing.
 internal static void Discard(params string[] folders)
 {
  foreach (var folder in folders) try { if (Directory.Exists(folder)) Directory.Delete(folder, true); } catch (Exception error) when (error is IOException or UnauthorizedAccessException) { }
 }
 void Save()
 {
  var file = Path.Combine(Folder, Name); var partial = file + ".partial";
  File.WriteAllBytes(partial, JsonSerializer.SerializeToUtf8Bytes(state, indented)); File.Move(partial, file, true);
 }
 public void Dispose() => hold.Dispose();
}
