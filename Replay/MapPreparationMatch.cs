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
 // Base gun and footstep sounds are already prepared; only extra match-specific skin/effect/voice sounds remain.
 internal bool BaseSoundsReady { get; init; }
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
   Assets(MapPreparationAssets.Effects, facts.EffectsReady, facts.EffectsList is null ? EffectsSize : AgentEffectsSize * Math.Max(1, facts.EffectsCount), facts.EffectsList),
   SoundsStep()
  ];
  MatchStep SoundsStep()
  {
   var kind = MapPreparationAssets.Sounds;
   if (facts.SoundsReady || !facts.BaseSoundsReady || facts.SoundsList is null)
    return Assets(kind, facts.SoundsReady, facts.SoundsList is null ? SoundsSize : MatchSoundsSize, facts.SoundsList);
   var step = Assets(kind, false, MatchSoundsSize - SoundsSize, facts.SoundsList);
   return step.State == MatchStepState.Needed
    ? step with { Name = "Match sounds", Text = "Extra skin, ability & voice sounds (base gun sounds ready) · about " + SizeText(MatchSoundsSize - SoundsSize) }
    : step;
  }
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
 internal static bool IsOptional(string key) =>
  key == MapPreparationAssets.Skins.Word ||
  key == MapPreparationAssets.Effects.Word ||
  key == MapPreparationAssets.Sounds.Word;
 internal static bool IsOptional(MatchStep step) => IsOptional(step.Key);
 static bool Included(MatchStep step, Func<MatchStep, bool>? include) => include is null || !IsOptional(step.Key) || include(step);
 internal static string SizeText(int megabytes) => megabytes >= 1000 ? (megabytes / 1000d).ToString("0.0", System.Globalization.CultureInfo.InvariantCulture) + " GB" : megabytes + " MB";
 internal static string Summary(IReadOnlyList<MatchStep> steps, Func<MatchStep, bool>? include = null)
 {
  var active = steps.Where(s => Included(s, include)).ToArray();
  var needed = active.Where(s => s.State is MatchStepState.Needed or MatchStepState.Paused).ToArray();
  var failed = active.Count(s => s.State is MatchStepState.Failed or MatchStepState.Unavailable);
  var skipped = include is null ? 0 : steps.Count(s => !Included(s, include) && s.State is MatchStepState.Needed or MatchStepState.Paused or MatchStepState.Failed);
  var lacks = failed == 0 ? "" : (failed == 1 ? "1 part is" : failed + " parts are") + " not complete.";
  var skippedNote = skipped == 0 ? "" : $" ({(skipped == 1 ? "1 optional part" : skipped + " optional parts")} skipped — you can add {(skipped == 1 ? "it" : "them")} later.)";
  if (needed.Length == 0) return failed > 0 ? lacks + skippedNote : skipped > 0 ? "Ready to open." + skippedNote : "Everything for this match is ready.";
  return (needed.Length == 1 ? "1 part" : needed.Length + " parts") + " to prepare, about " + SizeText(needed.Sum(s => s.Megabytes ?? 0)) + (needed.Any(s => s.Megabytes is null) ? " or more." : ".") + (failed > 0 ? " " + lacks : "") + skippedNote;
 }
 internal static bool CanTryAgain(IReadOnlyList<MatchStep> steps, Func<MatchStep, bool>? include = null)
 {
  var active = steps.Where(s => Included(s, include));
  return !active.Any(s => s.State is MatchStepState.Needed or MatchStepState.Paused) && active.Any(s => s is { State: MatchStepState.Failed, Selection: not null });
 }
 // "Map: The map is known once the match is read; 3 skins: Without 1 skin."
 static string Named(IEnumerable<MatchStep> steps) => string.Join("; ", steps.Select(s => s.Name + ": " + s.Text.TrimEnd('.'))) + ".";
 // Runs what is needed in order, or with again, when nothing is needed, the parts that are not complete, each once. look is asked again before each
 // part, because one part can answer for another and a match read meanwhile can need more. A part that cannot be made does not hold up the others;
 // anything outside the run (paused, the game started, too little memory) stops here with the reason. settle runs after every finished part and
 // returns why the match could not be read again, or null. include (when given) filters optional parts; core parts (map, agents) always run.
 // The run is complete when no included part is left out; any remaining included parts are named.
 internal static async Task<(IReadOnlyList<MatchStep> Steps, MapPreparationResult Result)> RunAsync(Func<IReadOnlyList<MatchStep>> look, Func<MapPreparationSelection, Action<MapPreparationProgress>, CancellationToken, Task<MapPreparationResult>> prepare, Action<IReadOnlyList<MatchStep>> changed, CancellationToken token, bool again = false, Func<Action<string>, CancellationToken, Task<string?>>? settle = null, Func<MatchStep, bool>? include = null)
 {
  var results = new Dictionary<string, MatchStep>(StringComparer.Ordinal); var steps = Look(); changed(steps); string? details = null, unread = null; again = again && CanTryAgain(steps, include); var tried = new HashSet<string>(StringComparer.Ordinal);
  while ((steps = Look()).FirstOrDefault(s => Included(s, include) && s.Selection is not null && !tried.Contains(s.Key) && s.State == (again ? MatchStepState.Failed : MatchStepState.Needed)) is { } step)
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
  changed(steps); var active = steps.Where(s => Included(s, include)).ToArray(); var open = active.Where(s => s.State is not (MatchStepState.Ready or MatchStepState.Done)).ToArray(); var failed = open.Where(s => results.GetValueOrDefault(s.Key)?.State == MatchStepState.Failed).ToArray(); var skipped = open.Except(failed).ToArray();
  var said = new[] { failed.Length == 0 ? null : "Not made: " + Named(failed), skipped.Length == 0 ? null : "Not ready: " + Named(skipped), unread is null ? null : "The match was not read: " + unread.TrimEnd('.') + "." }.Where(s => s is not null);
  var complete = open.Length == 0 && unread is null;
  return (steps, new(complete, complete ? Summary(steps, include) : string.Join(' ', said), null, details) { Skipped = failed.Length == 0 });

  // A part that was made and still lacks something says what, instead of only that it is done.
  IReadOnlyList<MatchStep> Look() => [.. look().Select(s => results.GetValueOrDefault(s.Key) is { } own && !(own.State == MatchStepState.Done && s.State == MatchStepState.Failed) ? own : s)];
  void Set(MatchStep step) { lock (results) results[step.Key] = step; steps = [.. steps.Select(s => s.Key == step.Key ? step : s)]; changed(steps); }
  (IReadOnlyList<MatchStep>, MapPreparationResult) Stop(MatchStep step, string reason) { Set(step with { State = MatchStepState.Paused, Text = reason }); return (steps, new(false, reason, null, details) { Stopped = true }); }
 }
 // Resolves a known VALORANT map codename or falls back to /Game/Maps/<codename>/<codename> for unknown/future maps.
 internal static (string Name, string Package)? MapForCodename(string? codename)
 {
  if (string.IsNullOrWhiteSpace(codename)) return null;
  var known = MapPreparationPlan.Maps.FirstOrDefault(m => m.Package.EndsWith("/" + codename, StringComparison.OrdinalIgnoreCase));
  if (known.Package is not null) return known;
  return System.Text.RegularExpressions.Regex.IsMatch(codename, @"^[A-Za-z0-9_]{1,64}$") ? (codename, $"/Game/Maps/{codename}/{codename}") : null;
 }
 // Weighted progress for preparation status messages. Heavy stages (mapkit, prepare_characters, cosmetics, effects, sounds) are weighted by
 // their real sub-stages so the bar advances smoothly instead of jumping to ~99% early and stalling.
 internal static double Fraction(string message)
 {
  if (string.IsNullOrEmpty(message)) return 0;
  if (message.StartsWith("Checking the finished ", StringComparison.Ordinal)) return 0.99;
  if (!message.StartsWith("Step ", StringComparison.Ordinal)) return 0;
  var parts = System.Text.RegularExpressions.Regex.Matches(message, @"(\d{1,6}) of (\d{1,6})"); if (parts.Count == 0) return 0;
  int step = int.Parse(parts[0].Groups[1].Value), total = Math.Max(1, int.Parse(parts[0].Groups[2].Value));
  double SubPart() => parts.Count > 1 ? Math.Clamp((int.Parse(parts[1].Groups[1].Value) - 1d) / Math.Max(1, int.Parse(parts[1].Groups[2].Value)), 0, 1) : 0;
  var colon = message.IndexOf(": ", StringComparison.Ordinal);
  var body = colon >= 0 ? message[(colon + 2)..] : "";

  // Map runs always have 6..8 steps: fast pre-steps, one dominant mapkit step at (total - 4), and 4 fast packaging steps.
  if (total >= 6)
  {
   var mapStep = total - 4;
   if (step < mapStep) return Math.Clamp(0.04 * (step - 1d) / Math.Max(1, mapStep - 1), 0, 0.04);
   if (step == mapStep)
   {
    var sub = MapkitSubFraction(body, SubPart());
    return 0.04 + 0.88 * sub;
   }
   return Math.Clamp(0.92 + 0.08 * (step - mapStep - 1d + SubPart()) / 4d, 0.92, 0.99);
  }

  // Fast pre-steps of asset runs (mappings / build_scan / map pictures) stay in [0..0.04] so the heavy final step starts near 4%, not 50%.
  if (step < total && IsFastPreStep(body))
   return Math.Clamp(0.04 * (step - 1d) / Math.Max(1, total - 1), 0, 0.04);

  // Heavy asset runs (agents & guns, skins, abilities, sounds) do nearly all work in the final step.
  if (step == total && AssetSubFraction(body, SubPart()) is { } assetSub)
   return 0.04 + 0.95 * assetSub;

  double At(int i) => Math.Clamp((int.Parse(parts[i].Groups[1].Value) - 1d) / Math.Max(1, int.Parse(parts[i].Groups[2].Value)), 0, 1);
  return At(0) + (parts.Count > 1 ? At(1) / total : 0);
 }
 static bool IsFastPreStep(string body) =>
  body.StartsWith("Read the game's data layout", StringComparison.Ordinal) ||
  body.StartsWith("Read the installed game version", StringComparison.Ordinal) ||
  body.StartsWith("Read the pictures of the maps", StringComparison.Ordinal);
 static double MapkitSubFraction(string body, double subPart)
 {
  if (body.StartsWith("Exporting part ", StringComparison.Ordinal)) return 0.04 + 0.56 * subPart;
  if (body.StartsWith("Listing what the map is made of", StringComparison.Ordinal)) return 0.02;
  if (body.StartsWith("Preparing wall marks and signs", StringComparison.Ordinal)) return 0.62;
  if (body.StartsWith("Putting the map together", StringComparison.Ordinal)) return 0.66;
  if (body.StartsWith("Checking the geometry", StringComparison.Ordinal)) return 0.74;
  if (body.StartsWith("Building the baked light", StringComparison.Ordinal)) return 0.78;
  if (body.StartsWith("Checking the baked light", StringComparison.Ordinal)) return 0.88;
  if (body.StartsWith("Building sun, sky and fog", StringComparison.Ordinal)) return 0.90;
  if (body.StartsWith("Building the materials", StringComparison.Ordinal)) return 0.93;
  if (body.StartsWith("Reading water, light and mist", StringComparison.Ordinal)) return 0.96;
  if (body.StartsWith("Reading steam, sparks and dust", StringComparison.Ordinal)) return 0.975;
  if (body.StartsWith("Reading the objects that change", StringComparison.Ordinal)) return 0.99;
  return 0;
 }
 static double? AssetSubFraction(string body, double subPart)
 {
  // prepare_characters: body animations -> guns -> creatures -> agents -> package
  if (body.StartsWith("Export and pack the agents and guns", StringComparison.Ordinal)) return 0.00;
  if (body.StartsWith("Listing the agents and guns", StringComparison.Ordinal)) return 0.02;
  if (body.StartsWith("Exporting the body animations", StringComparison.Ordinal)) return 0.06;
  if (body.StartsWith("Exporting the guns", StringComparison.Ordinal)) return 0.14 + 0.26 * subPart;
  if (body.StartsWith("Exporting the animations of ability creatures", StringComparison.Ordinal)) return 0.42;
  if (body.StartsWith("Exporting agent ", StringComparison.Ordinal)) return 0.45 + 0.50 * subPart;
  if (body.StartsWith("Putting the agents and guns together", StringComparison.Ordinal)) return 0.96;
  // prepare_cosmetics: lookup -> meshes/materials -> shared materials -> animations -> stage
  if (body.StartsWith("Export and pack the skins", StringComparison.Ordinal)) return 0.00;
  if (body.StartsWith("Looking up the skins", StringComparison.Ordinal)) return 0.05;
  if (body.StartsWith("Exporting the skins' meshes and materials", StringComparison.Ordinal)) return 0.12 + 0.38 * subPart;
  if (body.StartsWith("Exporting the skins' shared materials", StringComparison.Ordinal)) return 0.50 + 0.15 * subPart;
  if (body.StartsWith("Exporting the skins' animations", StringComparison.Ordinal)) return 0.65 + 0.20 * subPart;
  if (body.StartsWith("Putting the skins together", StringComparison.Ordinal)) return 0.85 + 0.13 * subPart;
  // prepare_effects: list -> prepare abilities -> retry animations -> package
  if (body.StartsWith("Export and pack the abilities", StringComparison.Ordinal)) return 0.00;
  if (body.StartsWith("Listing the abilities", StringComparison.Ordinal)) return 0.03;
  if (body.StartsWith("Preparing the abilities", StringComparison.Ordinal)) return 0.06 + 0.78 * subPart;
  if (body.StartsWith("Trying the ability animations again", StringComparison.Ordinal)) return 0.85 + 0.10 * subPart;
  if (body.StartsWith("Putting the ability effects together", StringComparison.Ordinal)) return 0.96;
  // prepare_sounds: events -> recorded effects -> spike/kills -> banks -> key -> render
  if (body.StartsWith("Export and pack the sounds", StringComparison.Ordinal)) return 0.00;
  if (body.StartsWith("Reading which sounds the guns use", StringComparison.Ordinal)) return 0.05;
  if (body.StartsWith("Reading which sounds the recorded effects use", StringComparison.Ordinal)) return 0.20;
  if (body.StartsWith("Looking up the sounds of the spike and of kills", StringComparison.Ordinal)) return 0.35;
  if (body.StartsWith("Reading the sound banks", StringComparison.Ordinal)) return 0.50;
  if (body.StartsWith("Opening the missing sounds", StringComparison.Ordinal)) return 0.70;
  if (body.StartsWith("Making the gun sounds", StringComparison.Ordinal)) return 0.82;
  return null;
 }
}
