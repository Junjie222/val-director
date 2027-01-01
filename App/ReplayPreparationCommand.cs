using System.Diagnostics;
using System.Text.Json;
using System.Windows;

namespace ValorantMvm;

// Prepares one replay without the start screen, through the same service, tools and checks, for long runs from a console and for checks:
//   Valorant-Director.exe --prepare-replay <new result.json> <replay.vrf> [--wait-minutes <n>] [--open <new folder>] [--at <ms>] [--show <parts>]
// Progress lines go to <result.json>.log. --open then opens the match and saves pictures of it (needs MVM_OFFSCREEN=1);
// --show names the parts of StudioCapture to run there instead of the roster, for example roster,play,movie=2.
// Exit 0: the match is ready (and opened); 1: it is not, with the reason in the result; 2: wrong use.
static class ReplayPreparationCommand
{
 internal static async Task<int> RunAsync(Application application, string[] args)
 {
  if (args.Length < 3) return 2;
  var output = Path.GetFullPath(args[1]); var log = output + ".log"; if (File.Exists(output) || File.Exists(log)) return 2;
  var source = Path.GetFullPath(args[2]); var wait = TimeSpan.FromMinutes(60); string? open = null; long? at = null; var show = "roster";
  Directory.CreateDirectory(Path.GetDirectoryName(output)!);
  void Say(string line) => File.AppendAllText(log, $"{DateTime.UtcNow:u} {line}{Environment.NewLine}");
  for (var i = 3; i < args.Length; i++)
   switch (args[i])
   {
    case "--wait-minutes" when i + 1 < args.Length && double.TryParse(args[i + 1], System.Globalization.CultureInfo.InvariantCulture, out var minutes) && minutes is > 0 and <= 1440: wait = TimeSpan.FromMinutes(minutes); i++; break;
    case "--at" when i + 1 < args.Length && long.TryParse(args[i + 1], System.Globalization.CultureInfo.InvariantCulture, out var ms) && ms >= 0: at = ms; i++; break;
    case "--show" when i + 1 < args.Length: show = args[++i]; break;
    case "--open" when i + 1 < args.Length: open = Path.GetFullPath(args[++i]); break;
    default: Say("Unknown argument: " + args[i]); return 2;
   }
  if (!File.Exists(source)) { Say("The replay file was not found."); return 2; }
  // The service watches a folder; an empty one keeps this run to the named replay.
  var empty = Path.Combine(Path.GetTempPath(), "mvm-prepare-replay-" + Guid.NewGuid().ToString("N")); Directory.CreateDirectory(empty);
  var clock = Stopwatch.StartNew(); string? failure = null; ReplayPreparationItem? item = null; ReplayPack? pack = null; var opened = false; double? openSeconds = null;
  try
  {
   var sha = await ReplayPreparationPaths.HashAsync(source, CancellationToken.None); AutomaticReplayImport.Start(application, empty); AutomaticReplayImport.Pending(source, sha, enqueue: true);
   // An installed match that lacks its map is read again, as Set up on the Demos page does.
   static bool Opens(ReplayPack? p) => p is not null && ReplayPacks.MapFor(p) is not null; if (ReplayPacks.ForSha(sha) is { } installed && !Opens(installed)) AutomaticReplayImport.PrepareAgain(source, sha);
   for (var last = ""; clock.Elapsed < wait; await Task.Delay(250))
   {
    item = AutomaticReplayImport.Find(source); var line = item is null ? "waiting" : $"{item.State}: {item.Message}"; if (line != last) Say(last = line);
    pack = ReplayPacks.ForSha(sha);
    if (Opens(pack) && (item is null or { State: ReplayPreparationState.Ready }) || item is null && !AutomaticReplayImport.Running ||
        item?.State is ReplayPreparationState.NeedsMapAssets or ReplayPreparationState.NeedsAgentAssets or ReplayPreparationState.UnsupportedVersion or ReplayPreparationState.Failed or ReplayPreparationState.Cancelled) break;
   }
   var prepared = clock.Elapsed.TotalSeconds; var ready = Opens(pack); if (!ready) failure = item?.Message ?? AutomaticReplayImport.Details(source);
   else if (open is not null)
   {
    Say("Opening the match."); await StudioCapture.RunAsync(open, at ?? pack!.DurationMs / 3, show, pack!.ReplayPath); opened = true; openSeconds = clock.Elapsed.TotalSeconds - prepared;
   }
   var card = pack is null ? null : StudioLauncher.Card(pack, source);
   await File.WriteAllTextAsync(output, JsonSerializer.Serialize(new { Ready = ready, Opened = opened, State = item?.State.ToString(), Message = failure ?? item?.Message, item?.ErrorDetail, item?.DetailsDirectory, PrepareSeconds = Math.Round(prepared, 1), OpenSeconds = openSeconds is { } s ? Math.Round(s, 1) : (double?)null,
    Card = card is null ? null : new { card.Title, card.Subtitle, card.Supported, card.UnsupportedReason, card.Note, Facts = card.Facts.ToDictionary(f => f.Label, f => f.Value) } }, new JsonSerializerOptions { WriteIndented = true }));
   return ready ? 0 : 1;
  }
  catch (Exception error) when (error is IOException or UnauthorizedAccessException or InvalidDataException or InvalidOperationException or ArgumentException or JsonException or NotSupportedException)
  { Say(error.ToString()); await File.WriteAllTextAsync(output, JsonSerializer.Serialize(new { Ready = false, Opened = opened, Message = error.Message }, new JsonSerializerOptions { WriteIndented = true })); return 1; }
  finally { AutomaticReplayImport.Stop(); try { Directory.Delete(empty); } catch (Exception error) when (error is IOException or UnauthorizedAccessException) { Say("The empty watch folder stays: " + error.Message); } }
 }
}
