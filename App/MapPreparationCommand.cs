using System.Text.Json;
using System.Windows;

namespace ValorantMvm;

// The Prepare map window without the window, for long runs from a console and for checks:
//   Valorant-Director.exe --prepare-map <new result.json> <map name or package, "agents", "effects", "skins", "sounds" or "match"> [--replay <replay.vrf>] [--install <folder>] [--mappings <file.usmap>] [--wait-minutes <n>] [--no-graphics-check] [--keep-work-files] [--try-again]
// "skins" and "match" need --replay: it is read first when this copy of Director has not read it yet. "match" makes everything that match still lacks, in order.
// --try-again: when nothing is left to make, the parts the installed game could not give whole are made once more.
// Same service, limits and checks as the window. Progress lines go to <result.json>.log. Exit 0: the map was added, or everything of the match is here;
// 1: it was not; 2: wrong use; 3: nothing went wrong, but parts of the match are not here and the result names them with the reason.
static class MapPreparationCommand
{
 // A match read earlier counts only after this run has checked it again, as on the start screen. Returns why it cannot be used, or null.
 static async Task<string?> ReadAsync(Application application, string replay, string sha, Action<string> say)
 {
  if (ReplayPacks.ForSha(sha) is not null) return null;
  // The service watches a folder; an empty one keeps this run to the named replay.
  var empty = Path.Combine(Path.GetTempPath(), "mvm-prepare-map-" + Guid.NewGuid().ToString("N")); Directory.CreateDirectory(empty);
  try
  {
   application.Dispatcher.Invoke(() => { AutomaticReplayImport.Start(application, empty); AutomaticReplayImport.Pending(replay, sha, enqueue: true); });
   return await MatchReading.UntilReadAsync(replay, sha, say, false, CancellationToken.None).ConfigureAwait(false);
  }
  finally { try { Directory.Delete(empty); } catch (Exception error) when (error is IOException or UnauthorizedAccessException) { say("The empty watch folder stays: " + error.Message); } }
 }
 internal static async Task<int> RunAsync(Application application, string[] args)
 {
  if (args.Length < 3) return 2;
  var output = Path.GetFullPath(args[1]); var log = output + ".log"; if (File.Exists(output) || File.Exists(log)) return 2;
  Directory.CreateDirectory(Path.GetDirectoryName(output)!); var gateHold = new object(); void Say(string line) { lock (gateHold) File.AppendAllText(log, $"{DateTime.UtcNow:u} {line}{Environment.NewLine}"); }
  string? install = null, mappings = null, replay = null; var wait = TimeSpan.Zero; var graphics = true; var keep = false; var again = false; MapPreparationResult result;
  try
  {
   for (var i = 3; i < args.Length; i++)
    switch (args[i])
    {
     case "--install" when i + 1 < args.Length: install = args[++i]; break;
     case "--mappings" when i + 1 < args.Length: mappings = Path.GetFullPath(args[++i]); break;
     case "--replay" when i + 1 < args.Length: replay = Path.GetFullPath(args[++i]); break;
     case "--wait-minutes" when i + 1 < args.Length: wait = TimeSpan.FromMinutes(double.Parse(args[++i], System.Globalization.CultureInfo.InvariantCulture)); break;
     case "--no-graphics-check": graphics = false; break;
     case "--keep-work-files": keep = true; break;
     case "--try-again": again = true; break;
     default: Say("Unknown argument: " + args[i]); return 2;
    }
   var known = MapPreparationPlan.Maps.FirstOrDefault(m => m.Name.Equals(args[2], StringComparison.OrdinalIgnoreCase) || m.Package.Equals(args[2], StringComparison.OrdinalIgnoreCase));
   if (MapPreparationAssets.Find(args[2]) is { } assets) known = (assets.Name, assets.Package);
   var match = args[2].Equals("match", StringComparison.OrdinalIgnoreCase); var byReplay = match || known.Package == MapPreparationAssets.Skins.Package;
   if (byReplay && replay is null) { Say("Name the replay with --replay."); return 2; }
   var package = known.Package ?? args[2]; var problem = "VALORANT was not found. Name its folder with --install.";
   var game = install is null ? GameInstallFinder.Find() : GameInstallFinder.FromChoice(install, out problem);
   string? sha = null; if (byReplay) { if (!File.Exists(replay)) { Say("The replay file was not found."); return 2; } sha = await ReplayPreparationPaths.HashAsync(replay!, CancellationToken.None).ConfigureAwait(false); }
   var unread = game is not null && byReplay ? await ReadAsync(application, replay!, sha!, Say).ConfigureAwait(false) : null; var card = unread is null ? null : AutomaticReplayImport.Pending(replay!, sha!);
   if (game is null) result = new(false, problem, null, null);
   // Agents and the map are parts of the match: without them it goes on, and the match is read once they are here.
   else if (unread is not null && !(match && card?.PreparationState is ReplayPreparationState.NeedsAgentAssets or ReplayPreparationState.NeedsMapAssets)) result = new(false, unread, null, null);
   else
   {
    Say($"{game.Folder} ({game.FoundBy}), {package}"); var options = MapPreparationWindow.Options(graphics, keep);
    var end = DateTime.UtcNow + wait; var build = byReplay ? GameInstallFinder.ReadBuild(game.Executable) : null; var reading = new MatchReading(() => sha is null ? null : ReplayPacks.ForSha(sha), card); MatchFacts Facts() => reading.Facts(game.Folder, build, true);
    async Task<MapPreparationResult> Prepare(MapPreparationSelection selection, Action<MapPreparationProgress> progress, CancellationToken token)
    {
     MapPreparationResult made;
     do
     {
      while (!options.ResourceGate().Allowed && DateTime.UtcNow < end) await Task.Delay(TimeSpan.FromSeconds(5), token).ConfigureAwait(false);
      made = await new MapPreparationService(options).RunAsync(selection with { MappingsFile = mappings }, progress, token).ConfigureAwait(false);
     }
     while (made.Message == MapPreparationWindow.LowMemory && DateTime.UtcNow < end); // the memory was taken again before the run started
     return made;
    }
    if (byReplay)
    {
     IReadOnlyList<MatchStep> Look() => [.. MapPreparationMatch.Steps(Facts()).Where(s => match || s.Key == MapPreparationAssets.Skins.Word)];
     var said = new Dictionary<string, string>(StringComparer.Ordinal);
     void Changed(IReadOnlyList<MatchStep> steps) { foreach (var s in steps) { var line = s.Name + ": " + s.State + ". " + s.Text; lock (said) if (said.GetValueOrDefault(s.Key) != line) { said[s.Key] = line; Say(line); } } }
     var first = Look(); Say(MapPreparationMatch.Summary(first)); if (!match && first is [{ State: MatchStepState.Unavailable } none]) result = new(false, none.Text, null, null);
     else result = (await MapPreparationMatch.RunAsync(Look, Prepare, Changed, CancellationToken.None, again, reading.SettleAsync).ConfigureAwait(false)).Result;
    }
    else result = await Prepare(new(game.Folder, mappings, package, known.Name ?? package.Split('/')[^1]), p => Say(p.Message), CancellationToken.None).ConfigureAwait(false);
   }
  }
  catch (Exception error) when (error is IOException or UnauthorizedAccessException or InvalidDataException or InvalidOperationException or ArgumentException or FormatException or NotSupportedException) { result = new(false, error.Message, null, null); }
  finally { application.Dispatcher.Invoke(AutomaticReplayImport.Stop); }
  Say(result.Message); await File.WriteAllTextAsync(output, JsonSerializer.Serialize(result, new JsonSerializerOptions { WriteIndented = true })).ConfigureAwait(false);
  return result.Completed ? 0 : result.Skipped ? 3 : 1;
 }
}
