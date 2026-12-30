namespace ValorantMvm;

enum MatchStepState { Ready, Needed, Unavailable, Working, Done, Failed, Paused }
// One thing a match needs. Selection: what to run for it. Megabytes: about how much it adds to the disk; null = not known.
sealed record MatchStep(string Key, string Name, MatchStepState State, string Text, int? Megabytes = null, MapPreparationSelection? Selection = null, double Progress = 0);

// Why a part lacks something of this match although the installed game was read for it. CanTryAgain: false = another run cannot change it.
sealed record MatchObstacle(string Text, bool CanTryAgain = true);

// What is known about a match and this PC. Skins: the ones still to make; null = this replay's skins were not read.
sealed record MatchFacts(string InstallRoot, (string Name, string Package)? Map, bool MapReady, bool AgentsReady, IReadOnlyList<PreparationSkin>? Skins, bool EffectsReady, bool SoundsReady, IReadOnlySet<string> Tools, bool GameFound = true)
{
 // By the word of the part. A part that is not ready and has no obstacle can simply be made.
 internal IReadOnlyDictionary<string, MatchObstacle> Obstacles { get; init; } = new Dictionary<string, MatchObstacle>();
 // The agents whose abilities are still to make, as the tool reads them; null = every agent of the game.
 internal string? EffectsList { get; init; }
 internal int EffectsCount { get; init; }
 // Which effects and skins the sounds are made for; null = only those of the plain guns and the steps.
 internal string? SoundsList { get; init; }
 // The skins the installed game could not give, each with the reason.
 internal IReadOnlyList<(PreparationSkin Skin, string Reason)> Unmade { get; init; } = [];
 // The match itself was not read, so its map and skins are not known yet.
 internal bool Unread { get; init; }
}

// "Prepare this match": the parts that are missing, one after another, each with the ordinary preparation. A finished part stays when the rest
// is paused, and a part under way goes on where it was.
static class MapPreparationMatch
{
 // Seen on finished sets: maps 0.3 to 0.4 GB, all agents and guns 0.8 GB, about 9 MB per skin, abilities 45 MB per agent, sounds 0.25 GB. With the effects
 // and skins of a match the sounds are larger; that size is an estimate.
 const int MapSize = 350, AgentsSize = 800, SkinSize = 9, EffectsSize = 1400, AgentEffectsSize = 45, SoundsSize = 250, MatchSoundsSize = 800;
 // The spike, as the finished set of agents and guns names it when it is left out.
 internal const string Spike = "spike";
 internal static IReadOnlyList<MatchStep> Steps(MatchFacts facts)
 {
  return
  [
   facts.Map is { } map ? Step("map", map.Name, facts.MapReady, "mapkit", "This copy of Director has no map tools.", MapSize, map.Package) : new("map", "Map", facts.MapReady ? MatchStepState.Ready : MatchStepState.Unavailable, facts.MapReady ? "Ready" : facts.Unread ? "The map is known once the match is read." : "The map of this match is not known to this version."),
   Assets(MapPreparationAssets.Characters, facts.AgentsReady, AgentsSize),
   Skins(),
   Assets(MapPreparationAssets.Effects, facts.EffectsReady, facts.EffectsList is null ? EffectsSize : AgentEffectsSize * Math.Max(1, facts.EffectsCount), facts.EffectsList), Assets(MapPreparationAssets.Sounds, facts.SoundsReady, facts.SoundsList is null ? SoundsSize : MatchSoundsSize, facts.SoundsList)
  ];
  MatchStep Skins()
  {
   var kind = MapPreparationAssets.Skins; if (facts.Skins is not { } skins) return new(kind.Word, kind.Name, MatchStepState.Unavailable, facts.Unread ? "The skins are known once the match is read." : "The skins of this replay were not read.");
   if (skins.Count == 0 && facts.Unmade.Count > 0) { var gone = facts.Unmade.Select(u => u.Skin).ToArray(); return Assets(kind, false, SkinSize * gone.Length, PreparationSkin.List(gone), Without([PreparationSkin.Count(gone)], [.. facts.Unmade.Select(u => u.Reason)])); }
   var step = Assets(kind, skins.Count == 0, SkinSize * skins.Count, PreparationSkin.List(skins)); return step.State == MatchStepState.Needed ? Named(step, skins) : step;
  }
  MatchStep Assets(MapPreparationAssets assets, bool ready, int? size, string? list = null, MatchObstacle? obstacle = null) => Step(assets.Word, assets.Name, ready, assets.Role, assets.Missing, size, assets.Package, list, obstacle ?? facts.Obstacles.GetValueOrDefault(assets.Word));
  MatchStep Step(string key, string name, bool ready, string tool, string missing, int? size, string package, string? list = null, MatchObstacle? obstacle = null) =>
   ready ? new(key, name, MatchStepState.Ready, "Ready") : !facts.Tools.Contains(tool) ? new(key, name, MatchStepState.Unavailable, missing) : !facts.GameFound ? new(key, name, MatchStepState.Unavailable, "VALORANT was not found on this PC.") :
   obstacle is { CanTryAgain: false } ? new(key, name, MatchStepState.Unavailable, obstacle.Text) :
   new(key, name, obstacle is null ? MatchStepState.Needed : MatchStepState.Failed, obstacle?.Text ?? (size is { } mb ? "About " + SizeText(mb) : "Size not known yet"), size, new(facts.InstallRoot, null, package, name, list));
 }
 // What a part of this match lacks, asked of the finished sets of the installed game version, the newest first. null = it can still be made: there
 // is no set yet, or the one that has it cannot be used. Of the spike only the newest set counts, because only that one is used: one of an older kit
 // does not name it at all.
 internal static MatchObstacle? WhyNot(IReadOnlyCollection<string> lacking, IReadOnlyList<MapPreparationAssetFiles.PreparedSet> sets, Func<string, string> name)
 {
  if (lacking.Count == 0 || sets.Count == 0) return null; var reasons = new List<string>();
  foreach (var part in lacking)
  {
   var set = part == Spike ? sets[0] : sets.FirstOrDefault(s => s.Made.Contains(part) || s.Unmade.ContainsKey(part));
   // Sets made for other matches were never asked for it.
   if (set is null && !sets.Any(s => s.Whole)) return null;
   if (set is null) reasons.Add("Not found in the installed game"); else if (!set.Made.Contains(part) && set.Unmade.TryGetValue(part, out var reason)) reasons.Add(reason); else return null;
  }
  return Without([.. lacking.Select(part => part == Spike ? "the spike" : name(part))], reasons);
 }
 // "Without Skye and Sova. Not found in the installed game."
 static MatchObstacle Without(IReadOnlyList<string> names, IReadOnlyList<string> reasons)
 {
  var few = names.Count > 4 ? [.. names.Take(3), names.Count - 3 + " more"] : names; var why = string.Join(' ', reasons[0].Split([' ', '\r', '\n', '\t'], StringSplitOptions.RemoveEmptyEntries)).TrimEnd('.');
  if (why.Length == 0) why = "It could not be made"; else if (why.Length > 160) why = why[..160].TrimEnd(' ', '.', ',') + " and so on";
  return new("Without " + (few.Count == 1 ? few[0] : string.Join(", ", few.Take(few.Count - 1)) + " and " + few[^1]) + ". " + char.ToUpperInvariant(why[0]) + why[1..] + (reasons.Distinct(StringComparer.Ordinal).Count() > 1 ? ", among other reasons." : "."));
 }
 // "3 skins", and what else is made with them: "About 63 MB, with 2 gun buddies and 2 plain guns".
 static MatchStep Named(MatchStep step, IReadOnlyList<PreparationSkin> skins)
 {
  var worn = skins.Where(s => !s.IsBuddy && !s.IsDefault).ToArray(); var rest = skins.Except(worn).ToArray(); return worn.Length == 0 ? step with { Name = PreparationSkin.Count(skins) } : step with { Name = PreparationSkin.Count(worn), Text = step.Text + (rest.Length == 0 ? "" : ", with " + PreparationSkin.Count(rest)) };
 }
 internal static string SizeText(int megabytes) => megabytes >= 1000 ? (megabytes / 1000d).ToString("0.0", System.Globalization.CultureInfo.InvariantCulture) + " GB" : megabytes + " MB";
 internal static string Summary(IReadOnlyList<MatchStep> steps)
 {
  var needed = steps.Where(s => s.State is MatchStepState.Needed or MatchStepState.Paused).ToArray(); var failed = steps.Count(s => s.State is MatchStepState.Failed or MatchStepState.Unavailable); var lacks = failed == 0 ? "" : (failed == 1 ? "1 part is" : failed + " parts are") + " not complete.";
  if (needed.Length == 0) return failed > 0 ? lacks : "Everything for this match is ready.";
  return (needed.Length == 1 ? "1 part" : needed.Length + " parts") + " to prepare, about " + SizeText(needed.Sum(s => s.Megabytes ?? 0)) + (needed.Any(s => s.Megabytes is null) ? " or more." : ".") + (failed > 0 ? " " + lacks : "");
 }
 internal static bool CanTryAgain(IReadOnlyList<MatchStep> steps) => !steps.Any(s => s.State is MatchStepState.Needed or MatchStepState.Paused) && steps.Any(s => s is { State: MatchStepState.Failed, Selection: not null });
 // "Map: The map is known once the match is read; 3 skins: Without 1 skin."
 static string Named(IEnumerable<MatchStep> steps) => string.Join("; ", steps.Select(s => s.Name + ": " + s.Text.TrimEnd('.'))) + ".";
 // Runs what is needed in order, or with again, when nothing is needed, the parts that are not complete, each once. look is asked again before each
 // part, because one part can answer for another and a match read meanwhile can need more. A part that cannot be made does not hold up the others;
 // anything outside the run (paused, the game started, too little memory) stops here with the reason. settle runs after every finished part and
 // returns why the match could not be read again, or null. The run is complete only when no part of the match is left out; the others are named.
 internal static async Task<(IReadOnlyList<MatchStep> Steps, MapPreparationResult Result)> RunAsync(Func<IReadOnlyList<MatchStep>> look, Func<MapPreparationSelection, Action<MapPreparationProgress>, CancellationToken, Task<MapPreparationResult>> prepare, Action<IReadOnlyList<MatchStep>> changed, CancellationToken token, bool again = false, Func<Action<string>, CancellationToken, Task<string?>>? settle = null)
 {
  var results = new Dictionary<string, MatchStep>(StringComparer.Ordinal); var steps = Look(); changed(steps); string? details = null, unread = null; again = again && CanTryAgain(steps); var tried = new HashSet<string>(StringComparer.Ordinal);
  while ((steps = Look()).FirstOrDefault(s => s.Selection is not null && !tried.Contains(s.Key) && s.State == (again ? MatchStepState.Failed : MatchStepState.Needed)) is { } step)
  {
   var key = step.Key; var selection = step.Selection!; tried.Add(key);
   if (token.IsCancellationRequested) return Stop(step, "Paused.");
   Set(step with { State = MatchStepState.Working, Text = "Starting" });
   var result = await prepare(selection, p => Set(step with { State = MatchStepState.Working, Text = p.Message, Progress = Math.Max(results.GetValueOrDefault(key)?.Progress ?? 0, Fraction(p.Message)) }), token).ConfigureAwait(false);
   details = result.DetailsDirectory ?? details;
   if (result.Stopped) return Stop(step, result.Message);
   if (result.Completed && settle is not null) unread = await settle(line => Set(step with { State = MatchStepState.Working, Text = line, Progress = 1 }), token).ConfigureAwait(false);
   Set(step with { State = result.Completed ? MatchStepState.Done : MatchStepState.Failed, Text = result.Completed ? result.Short ?? result.Message : result.Message, Progress = result.Completed ? 1 : 0 });
  }
  changed(steps); var open = steps.Where(s => s.State is not (MatchStepState.Ready or MatchStepState.Done)).ToArray(); var failed = open.Where(s => results.GetValueOrDefault(s.Key)?.State == MatchStepState.Failed).ToArray(); var skipped = open.Except(failed).ToArray();
  var said = new[] { failed.Length == 0 ? null : "Not made: " + Named(failed), skipped.Length == 0 ? null : "Not ready: " + Named(skipped), unread is null ? null : "The match was not read: " + unread.TrimEnd('.') + "." }.Where(s => s is not null);
  return (steps, new(open.Length == 0 && unread is null, open.Length == 0 && unread is null ? Summary(steps) : string.Join(' ', said), null, details) { Skipped = failed.Length == 0 });

  // A part that was made and still lacks something says what, instead of only that it is done.
  IReadOnlyList<MatchStep> Look() => [.. look().Select(s => results.GetValueOrDefault(s.Key) is { } own && !(own.State == MatchStepState.Done && s.State == MatchStepState.Failed) ? own : s)];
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
