using System.Text.Json;

namespace ValorantMvm;

// The Prepare map window without the window, for long runs from a console and for checks:
//   Valorant-Director.exe --prepare-map <new result.json> <map name or package, or "agents"> [--install <folder>] [--mappings <file.usmap>] [--wait-minutes <n>] [--no-graphics-check] [--keep-work-files]
// Same service, limits and checks as the window. Progress lines go to <result.json>.log. Exit 0: the map was added; 1: it was not; 2: wrong use.
static class MapPreparationCommand
{
 internal static async Task<int> RunAsync(string[] args)
 {
  if (args.Length < 3) return 2;
  var output = Path.GetFullPath(args[1]); var log = output + ".log"; if (File.Exists(output) || File.Exists(log)) return 2;
  Directory.CreateDirectory(Path.GetDirectoryName(output)!); var gateHold = new object(); void Say(string line) { lock (gateHold) File.AppendAllText(log, $"{DateTime.UtcNow:u} {line}{Environment.NewLine}"); }
  string? install = null, mappings = null; var wait = TimeSpan.Zero; var graphics = true; var keep = false; MapPreparationResult result;
  try
  {
   for (var i = 3; i < args.Length; i++)
    switch (args[i])
    {
     case "--install" when i + 1 < args.Length: install = args[++i]; break;
     case "--mappings" when i + 1 < args.Length: mappings = Path.GetFullPath(args[++i]); break;
     case "--wait-minutes" when i + 1 < args.Length: wait = TimeSpan.FromMinutes(double.Parse(args[++i], System.Globalization.CultureInfo.InvariantCulture)); break;
     case "--no-graphics-check": graphics = false; break;
     case "--keep-work-files": keep = true; break;
     default: Say("Unknown argument: " + args[i]); return 2;
    }
   var known = MapPreparationPlan.Maps.FirstOrDefault(m => m.Name.Equals(args[2], StringComparison.OrdinalIgnoreCase) || m.Package.Equals(args[2], StringComparison.OrdinalIgnoreCase));
   if (args[2].Equals("agents", StringComparison.OrdinalIgnoreCase) || args[2] == MapPreparationPlan.Characters) known = (MapPreparationPlan.CharactersName, MapPreparationPlan.Characters);
   var package = known.Package ?? args[2]; var problem = "VALORANT was not found. Name its folder with --install.";
   var game = install is null ? GameInstallFinder.Find() : GameInstallFinder.FromChoice(install, out problem);
   if (game is null) result = new(false, problem, null, null);
   else
   {
    Say($"{game.Folder} ({game.FoundBy}), {package}"); var options = MapPreparationWindow.Options(graphics, keep);
    var end = DateTime.UtcNow + wait;
    do
    {
     while (!options.ResourceGate().Allowed && DateTime.UtcNow < end) await Task.Delay(TimeSpan.FromSeconds(5)).ConfigureAwait(false);
     result = await new MapPreparationService(options).RunAsync(new(game.Folder, mappings, package, known.Name ?? package.Split('/')[^1]), p => Say(p.Message), CancellationToken.None).ConfigureAwait(false);
    }
    while (result.Message == MapPreparationWindow.LowMemory && DateTime.UtcNow < end); // the memory was taken again before the run started
   }
  }
  catch (Exception error) when (error is IOException or UnauthorizedAccessException or InvalidDataException or InvalidOperationException or ArgumentException or FormatException or NotSupportedException) { result = new(false, error.Message, null, null); }
  Say(result.Message); await File.WriteAllTextAsync(output, JsonSerializer.Serialize(result, new JsonSerializerOptions { WriteIndented = true })).ConfigureAwait(false);
  return result.Completed ? 0 : 1;
 }
}
