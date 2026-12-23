namespace ValorantMvm;

enum MatchStepState { Ready, Needed, Unavailable, Working, Done, Failed, Paused }
// One thing a match needs. Selection: what to run for it. Megabytes: about how much it adds to the disk; null = not known.
sealed record MatchStep(string Key, string Name, MatchStepState State, string Text, int? Megabytes = null, MapPreparationSelection? Selection = null, double Progress = 0);

// What is known about a match and this PC. Skins: null = this replay's skins were not read.
sealed record MatchFacts(string InstallRoot, (string Name, string Package)? Map, bool MapReady, bool AgentsReady, IReadOnlyList<PreparationSkin>? Skins, bool EffectsReady, bool SoundsReady, IReadOnlySet<string> Tools, bool GameFound = true);

// "Prepare this match": the parts that are missing, one after another, each with the ordinary preparation. A finished part stays when the rest
// is paused, and a part under way goes on where it was.
static class MapPreparationMatch
{
 // Seen on finished sets: maps 0.3 to 0.4 GB, all agents and guns 0.8 GB, about 9 MB per skin, abilities 0.5 GB.
 const int MapSize = 350, AgentsSize = 800, SkinSize = 9, EffectsSize = 500;
 internal static IReadOnlyList<MatchStep> Steps(MatchFacts facts)
 {
  return
  [
   facts.Map is { } map ? Step("map", map.Name, facts.MapReady, "mapkit", "This copy of Director has no map tools.", MapSize, map.Package) : new("map", "Map", facts.MapReady ? MatchStepState.Ready : MatchStepState.Unavailable, facts.MapReady ? "Ready" : "The map of this match is not known to this version."),
   Assets(MapPreparationAssets.Characters, facts.AgentsReady, AgentsSize),
   facts.Skins is not { } skins ? new(MapPreparationAssets.Skins.Word, MapPreparationAssets.Skins.Name, MatchStepState.Unavailable, "The skins of this replay were not read.")
    : Assets(MapPreparationAssets.Skins, skins.Count == 0, SkinSize * skins.Count, PreparationSkin.List(skins)) is var step && step.State == MatchStepState.Needed ? Named(step, skins) : step,
   Assets(MapPreparationAssets.Effects, facts.EffectsReady, EffectsSize), Assets(MapPreparationAssets.Sounds, facts.SoundsReady, null)
  ];
  MatchStep Assets(MapPreparationAssets assets, bool ready, int? size, string? list = null) => Step(assets.Word, assets.Name, ready, assets.Role, assets.Missing, size, assets.Package, list);
  MatchStep Step(string key, string name, bool ready, string tool, string missing, int? size, string package, string? list = null) =>
   ready ? new(key, name, MatchStepState.Ready, "Ready") : !facts.Tools.Contains(tool) ? new(key, name, MatchStepState.Unavailable, missing) : !facts.GameFound ? new(key, name, MatchStepState.Unavailable, "VALORANT was not found on this PC.") :
   new(key, name, MatchStepState.Needed, size is { } mb ? "About " + SizeText(mb) : "Size not known yet", size, new(facts.InstallRoot, null, package, name, list));
 }
 // "3 skins", and what else is made with them: "About 63 MB, with 2 gun buddies and 2 plain guns".
 static MatchStep Named(MatchStep step, IReadOnlyList<PreparationSkin> skins)
 {
  var worn = skins.Where(s => !s.IsBuddy && !s.IsDefault).ToArray(); var rest = skins.Except(worn).ToArray(); return worn.Length == 0 ? step with { Name = PreparationSkin.Count(skins) } : step with { Name = PreparationSkin.Count(worn), Text = step.Text + (rest.Length == 0 ? "" : ", with " + PreparationSkin.Count(rest)) };
 }
 internal static string SizeText(int megabytes) => megabytes >= 1000 ? (megabytes / 1000d).ToString("0.0", System.Globalization.CultureInfo.InvariantCulture) + " GB" : megabytes + " MB";
 internal static string Summary(IReadOnlyList<MatchStep> steps)
 {
  var needed = steps.Where(s => s.State is MatchStepState.Needed or MatchStepState.Paused or MatchStepState.Failed).ToArray(); if (needed.Length == 0) return steps.Any(s => s.State == MatchStepState.Unavailable) ? "Everything this copy can prepare for the match is ready." : "Everything for this match is ready.";
  return (needed.Length == 1 ? "1 part" : needed.Length + " parts") + " to prepare, about " + SizeText(needed.Sum(s => s.Megabytes ?? 0)) + (needed.Any(s => s.Megabytes is null) ? " or more." : ".");
 }
 // Runs what is needed in order. look is asked again before each part, because one part can answer for another. A part that cannot be made does
 // not hold up the others; anything outside the run (paused, the game started, too little memory) stops here with the reason.
 internal static async Task<(IReadOnlyList<MatchStep> Steps, MapPreparationResult Result)> RunAsync(Func<IReadOnlyList<MatchStep>> look, Func<MapPreparationSelection, Action<MapPreparationProgress>, CancellationToken, Task<MapPreparationResult>> prepare, Action<IReadOnlyList<MatchStep>> changed, CancellationToken token)
 {
  var results = new Dictionary<string, MatchStep>(StringComparer.Ordinal); var steps = Look(); changed(steps); string? details = null;
  foreach (var key in steps.Select(s => s.Key).ToArray())
  {
   steps = Look(); var step = steps.First(s => s.Key == key); if (step is not { State: MatchStepState.Needed, Selection: { } selection }) continue;
   if (token.IsCancellationRequested) return Stop(step, "Paused.");
   Set(step with { State = MatchStepState.Working, Text = "Starting" });
   var result = await prepare(selection, p => Set(step with { State = MatchStepState.Working, Text = p.Message, Progress = Math.Max(results.GetValueOrDefault(key)?.Progress ?? 0, Fraction(p.Message)) }), token).ConfigureAwait(false);
   details = result.DetailsDirectory ?? details;
   if (result.Stopped) return Stop(step, result.Message);
   Set(step with { State = result.Completed ? MatchStepState.Done : MatchStepState.Failed, Text = result.Message, Progress = result.Completed ? 1 : 0 });
  }
  steps = Look(); changed(steps); var failed = steps.Where(s => s.State == MatchStepState.Failed).ToArray();
  return (steps, new(failed.Length == 0, failed.Length == 0 ? Summary(steps) : "Not made: " + string.Join("; ", failed.Select(s => s.Name + ": " + s.Text)), null, details));

  IReadOnlyList<MatchStep> Look() => [.. look().Select(s => results.GetValueOrDefault(s.Key) ?? s)];
  void Set(MatchStep step) { lock (results) results[step.Key] = step; steps = [.. steps.Select(s => s.Key == step.Key ? step : s)]; changed(steps); }
  (IReadOnlyList<MatchStep>, MapPreparationResult) Stop(MatchStep step, string reason) { Set(step with { State = MatchStepState.Paused, Text = reason }); return (steps, new(false, reason, null, details) { Stopped = true }); }
 }
 // "Step 3 of 7: Exporting part 42 of 69": the steps finished and the share of the one under way.
 internal static double Fraction(string message)
 {
  var parts = System.Text.RegularExpressions.Regex.Matches(message, @"(\d{1,6}) of (\d{1,6})"); if (parts.Count == 0 || !message.StartsWith("Step ", StringComparison.Ordinal)) return 0;
  double At(int i) => Math.Clamp((int.Parse(parts[i].Groups[1].Value) - 1d) / Math.Max(1, int.Parse(parts[i].Groups[2].Value)), 0, 1);
  return At(0) + (parts.Count > 1 ? At(1) / Math.Max(1, int.Parse(parts[0].Groups[2].Value)) : 0);
 }
}
