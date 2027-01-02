using System.ComponentModel;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;
using Microsoft.Win32;
using static ValorantMvm.LoaderTheme;

namespace ValorantMvm;

// What a match still needs on this PC, looked up in the installed packs.
static class MatchNeeds
{
 // agentsMissing: the match was read and lacks agents only, so its map is here. unread: it was not read, so nobody looked for its map.
 internal static MatchFacts Of(ReplayPack? pack, (string Name, string Package)? map, bool agentsMissing, string install, string? build, bool gameFound, bool unread = false)
 {
  var roots = ReplayPacks.AssetRoots(AppContext.BaseDirectory).ToArray(); bool mapReady = agentsMissing && !unread, agentsReady = MadeFor(MapPreparationAssets.Characters) || pack is null && !agentsMissing && (PreparedCharacters.Body is not null || RecordedPlayers.Available);
  bool? effectsReady = null; IReadOnlyCollection<string>? effectsWanted = null; var obstacles = new Dictionary<string, MatchObstacle>(StringComparer.Ordinal);
  if (pack is not null)
  {
   if (MapPreparationMatch.MapForCodename(pack.MapCodename) is { } known) map = known;
   var used = ReplayPacks.MapFor(pack);
   // A map from the installed game is the newest this PC can make, also for a replay of another version.
   mapReady = used is { Placeholder: false, Flat: false } && (ReplayPacks.MapSupports(used, pack.Build) || build is null || ReplayPacks.MapSupports(used, build));
   if (RecordedPlayers.Available) agentsReady = Complete(MapPreparationAssets.Characters, Bodies(pack, build));
   if (Roster(pack) is { } roster)
   {
    var without = EffectSets.Lacking(pack, roster, build); effectsReady = without.Count == 0;
    if (without.Count > 0 && build is not null && !EffectSets.Fits(pack.Build, build)) obstacles[MapPreparationAssets.Effects.Word] = new($"Abilities of game version {EffectSets.VersionName(build)} do not fit this match ({EffectSets.VersionName(pack.Build)}).", false);
    else if (!Complete(MapPreparationAssets.Effects, without)) effectsWanted = EffectSets.HasCommon(roots, build) ? without : [.. without.Append(EffectSets.Common).Distinct(StringComparer.Ordinal)];
   }
  }
  // Without the match's list of players only that there are some can be said.
  effectsReady ??= File.Exists(Path.Combine(NativeVfx.DataDirectory, "native-vfx.json")) || MadeFor(MapPreparationAssets.Effects); var app = AppContext.BaseDirectory; var skins = pack?.Cosmetics is { } layer ? Skins(layer.Path, roots, build) : null;
  // A set that was never asked for the effects and skins of this match is made again, for them and for everything it already holds.
  var baseSoundsReady = GunSoundBank.Find([], app) is not null || MadeFor(MapPreparationAssets.Sounds);
  var soundsReady = baseSoundsReady; string? soundsList = null;
  if (pack is not null) { var used = SoundWishes.OfSet(GunSoundBank.Find(roots, app)); var wanted = SoundWishes.Of(pack); soundsReady &= used.Covers(wanted); if (!soundsReady) soundsList = wanted.With(used).Json(wanted); }
  return new(install, map, mapReady, agentsReady, skins?.Wanted, effectsReady.Value, soundsReady, MapPreparationAssetFiles.Tools(app), gameFound) { EffectsList = effectsWanted is null ? null : EffectSets.List(effectsWanted), EffectsCount = effectsWanted?.Count ?? 0, SoundsList = soundsList, BaseSoundsReady = baseSoundsReady, Obstacles = obstacles, Unmade = skins?.Unmade ?? [], Unread = unread && pack is null };
  bool MadeFor(MapPreparationAssets assets) => MapPreparationAssetFiles.Sets(assets, roots).Any(s => build is null || s.Version == build);
  bool Complete(MapPreparationAssets assets, IReadOnlyCollection<string> without)
  {
   if (MapPreparationMatch.WhyNot(without, [.. MapPreparationAssetFiles.Sets(assets, roots).Where(s => s.Version == build && (assets != MapPreparationAssets.Effects || s.Kit >= EffectSets.Kit))], code => code == EffectSets.Common ? "the effects of guns and the spike" : AgentDisplayNames.Name(code)) is { } why) obstacles[assets.Word] = why;
   return without.Count == 0;
  }
 }
 // The agents this match shows in another version's look or in grey although it needs them, and the spike when the match has one that cannot be drawn.
 // Files of the match's own game version count and those of the installed one, which are the newest this PC can make.
 static List<string> Bodies(ReplayPack pack, string? build)
 {
  var here = ReplayPacks.Agents.Where(p => build is null || p.ReplayBuilds is null || p.ReplayBuilds.Contains(pack.Build, StringComparer.Ordinal) || p.ReplayBuilds.Contains(build, StringComparer.Ordinal)).ToArray();
  var without = (pack.StandIns?.Agents ?? []).Where(code => !here.Any(p => p.PlayerCodes.Contains(code, StringComparer.Ordinal)) || !here.Any(p => p.PovCodes.Contains(code, StringComparer.Ordinal))).ToList();
  if (!SpikeLibrary.Off && HasSpike(pack) && SpikeLibrary.Load() is null) without.Add(MapPreparationMatch.Spike); return without;
 }
 // A record that cannot be read shows no spike, whatever is prepared.
 static bool HasSpike(ReplayPack pack)
 {
  if (pack.Spike is not { } layer) return false;
  try { return SpikeData.Load(layer, pack.ReplaySha256, pack.MatchDataSha256, pack.DurationMs, pack.Counts.Players, []).Any; }
  catch (Exception error) when (error is IOException or UnauthorizedAccessException or InvalidDataException) { return false; }
 }
 // The agents of a match by codename, from its own list of players; null = it cannot be read.
 static HashSet<string>? Roster(ReplayPack pack)
 {
  try
  {
   if (pack.SourceMatch is { } open) return Named(open.Players.Select(p => p.AgentCodename));
   using var match = JsonDocument.Parse(File.ReadAllBytes(Path.Combine(pack.MatchDirectory, "match-data.json"))); return Named(match.RootElement.GetProperty("players").EnumerateArray().Select(p => p.GetProperty("agent_codename").GetString() ?? ""));
  }
  catch (Exception error) when (error is IOException or UnauthorizedAccessException or JsonException or KeyNotFoundException or InvalidOperationException or ArgumentException) { return null; }
  static HashSet<string>? Named(IEnumerable<string> codes) => codes.Where(c => c.Length > 0).ToHashSet(StringComparer.OrdinalIgnoreCase) is { Count: > 0 } named ? named : null;
 }
 // The skins and buddies the replay names, without those already here: the ones to make, and the ones this game version could not give. A folder this
 // version of the app cannot read (an older kit made it) is not here. A plain gun brings its silencer or scope this way where the app has no guns of its own.
 sealed record SkinNeeds(PreparationSkin[] Wanted, (PreparationSkin Skin, string Reason)[] Unmade);
 static SkinNeeds? Skins(string file, IEnumerable<string> roots, string? build)
 {
  try
  {
   using var json = JsonDocument.Parse(File.ReadAllBytes(file)); var here = new HashSet<string>(StringComparer.Ordinal); var own = Path.Combine(CosmeticData.DataDirectory, "cosmetic-manifest.json");
   if (File.Exists(own)) { using var library = JsonDocument.Parse(File.ReadAllBytes(own)); foreach (var v in library.RootElement.GetProperty("variants").EnumerateArray()) here.Add(v.GetProperty("key").GetString() ?? ""); }
   var folders = roots.Select(r => Path.Combine(r, MapPreparationAssets.Skins.Folder)).ToArray(); var gone = new Dictionary<string, string>(StringComparer.Ordinal); foreach (var folder in folders) foreach (var (key, reason) in MapPreparationAssetFiles.LeftOut(folder, build, PreparedCosmetics.Kit)) gone[key] = reason;
   var (skins, buddies) = PreparedCosmetics.Scan(folders); here.UnionWith(skins.Keys); here.UnionWith(buddies.Keys); var guns = File.Exists(Path.Combine(PovRigAnimation.DataDirectory, "pov-manifest.json"));
   var lacking = PreparationSkin.Read(json.RootElement).Where(s => (s.IsPlainGun ? !guns : !s.IsDefault) && !here.Contains(s.Key)).ToArray(); return new([.. lacking.Where(s => !gone.ContainsKey(s.Key))], [.. lacking.Where(s => gone.ContainsKey(s.Key)).Select(s => (s, gone[s.Key]))]);
  }
  catch (Exception error) when (error is IOException or UnauthorizedAccessException or JsonException or KeyNotFoundException or InvalidOperationException) { return null; }
 }
}

// One match while its parts are made. Every finished part makes the app check its prepared replays again, one after another, and a match cannot be
// looked up until its turn has come. What was read before still holds, so the last answer stays until there is a new one.
sealed class MatchReading(Func<ReplayPack?> find, DemoInfo? demo = null, ReplayPack? known = null)
{
 ReplayPack? pack = known;
 internal ReplayPack? Pack => pack = find() ?? pack;
 internal MatchFacts Facts(string install, string? build, bool gameFound)
 {
  var now = Pack; var agents = now is null && demo?.PreparationState == ReplayPreparationState.NeedsAgentAssets;
  // Only a match that was read names the agents it lacks.
  var read = now is not null || agents && demo?.UnsupportedReason?.Contains(':') == true; var map = now is null && !agents && demo is not null ? LoaderWindow.Needs(demo).Map : null;
  return MatchNeeds.Of(now, map, agents, install, build, gameFound, !read && map is null);
 }
 // After a finished part: a match that was never read, because there were no agents to show it with, is read now. Returns why it was not, or null.
 internal async Task<string?> SettleAsync(Action<string> say, CancellationToken token) => Pack is not null || demo?.Sha256 is not { } sha ? null : await UntilReadAsync(demo!.Path, sha, say, true, token).ConfigureAwait(false);
 // again: a part was made since the replay was refused for the lack of it. The refusal can come once more from a look at the packs from before that.
 internal static async Task<string?> UntilReadAsync(string replay, string sha, Action<string> say, bool again, CancellationToken token)
 {
  static bool Refused(ReplayPreparationItem? item) => item?.State is ReplayPreparationState.NeedsMapAssets or ReplayPreparationState.NeedsAgentAssets;
  if (again) { say("Reading the match"); var existing = AutomaticReplayImport.Find(replay); if (existing is null) AutomaticReplayImport.Read(replay); else if (Refused(existing)) AutomaticReplayImport.Retry(replay); }
  else if (AutomaticReplayImport.Find(replay) is null) AutomaticReplayImport.Read(replay);
  var end = DateTime.UtcNow.AddHours(1); DateTime? refused = null;
  for (var last = ""; DateTime.UtcNow < end; await Task.Delay(250, CancellationToken.None).ConfigureAwait(false))
  {
   if (token.IsCancellationRequested) return "Paused.";
   var item = AutomaticReplayImport.Find(replay); var line = item is null ? "Reading the replay" : item.Message; if (line != last) say(last = line);
   if (ReplayPacks.ForSha(sha) is not null && (item is null or { State: ReplayPreparationState.Ready })) return null;
   if (item is null && !AutomaticReplayImport.Running) return AutomaticReplayImport.Details(replay);
   if (item?.State is ReplayPreparationState.UnsupportedVersion or ReplayPreparationState.Failed or ReplayPreparationState.Cancelled) return item.Message;
   if (!Refused(item)) refused = null; else if (!again || DateTime.UtcNow - (refused ??= DateTime.UtcNow) > TimeSpan.FromSeconds(15)) return line;
  }
  return "Reading this replay took more than an hour.";
 }
}

// "Prepare this match": the missing parts with their sizes, made one after another. Pause keeps everything that is finished; Resume goes on. A part
// the installed game could not give whole says why and can be tried again.
sealed class MatchPreparationWindow : Window
{
 const string FastStartReadyMessage = "Ready to open. You can close this window and press New project, or check the remaining parts to prepare them later.";
 sealed class StepRow(Pressable box, Action<bool> paintBox, TextBlock name, TextBlock text, TextBlock percent, Border bar, Border track)
 {
  internal readonly Pressable Box = box;
  internal readonly Action<bool> PaintBox = paintBox;
  internal readonly TextBlock Name = name, Text = text, Percent = percent;
  internal readonly Border Bar = bar, Track = track;
  internal double Fraction;
 }
 readonly StackPanel rows = new(); readonly TextBlock status = MapPreparationWindow.Note("Looking at what this match needs…"), elapsed = MapPreparationWindow.Note(""), cachePath = MapPreparationWindow.Note("");
 readonly Pressable run, quickSkip, locate, changeCache, copyDetails, openLogs, close; readonly TextBlock runLabel, quickSkipLabel, copyLabel;
 readonly Func<GameInstall?, string?, MatchFacts> read; readonly Func<Action<string>, CancellationToken, Task<string?>>? settle;
 readonly string matchTitle; readonly string? match;
 readonly Dictionary<string, StepRow> shown = [];
 readonly HashSet<string> excluded = new(StringComparer.Ordinal);
 GameInstall? game; string? build, lastRunError; volatile string? lastDetailsDirectory; IReadOnlyList<MatchStep> lastSteps = [];
 CancellationTokenSource? running; Stopwatch? runWatch; DispatcherTimer? elapsedTimer; bool closeAfterPause, closed;
 static MatchReadiness Readiness => MatchReadiness.ForChecks ?? MatchReadiness.Live;

 internal MatchPreparationWindow(Window owner, DemoInfo demo) : this(owner, demo.Title, new MatchReading(() => demo.Sha256 is { } sha ? ReplayPacks.ForSha(sha) : null, demo)) { match = demo.Sha256; }
 internal MatchPreparationWindow(Window? owner, string match, MatchReading reading) : this(owner, match, (game, build) => reading.Facts(game?.Folder ?? "", build, game is not null), reading.SettleAsync) { }
 internal MatchPreparationWindow(Window? owner, string title, Func<GameInstall?, string?, MatchFacts> read, Func<Action<string>, CancellationToken, Task<string?>>? settle = null)
 {
  matchTitle = title; this.read = read; this.settle = settle; Owner = owner; Title = "Prepare this match"; Width = 640; SizeToContent = SizeToContent.Height; MaxHeight = SystemParameters.WorkArea.Height; ResizeMode = ResizeMode.NoResize; WindowStartupLocation = WindowStartupLocation.CenterOwner;
  Background = InkB; Foreground = TextB; FontFamily = Body; FontSize = 12; InheritanceBehavior = InheritanceBehavior.SkipToThemeNow; UseLayoutRounding = true; StudioWindow.DarkTitle(this);
  var page = new StackPanel { Margin = new Thickness(28) };
  page.Children.Add(new TextBlock { Text = "Prepare this match", FontSize = 16, FontWeight = FontWeights.SemiBold, Foreground = TextB, Margin = new Thickness(0, 0, 0, 3) }); var name = MapPreparationWindow.Note(title); name.Margin = new Thickness(0, 0, 0, 14); page.Children.Add(name);
  changeCache = MapPreparationWindow.Push("Change…", false, out _); changeCache.Margin = new Thickness(12, 0, 0, 0); changeCache.VerticalAlignment = VerticalAlignment.Center;
  DockPanel.SetDock(changeCache, Dock.Right);
  cachePath.FontSize = 11.5; cachePath.Foreground = DimB; cachePath.TextWrapping = TextWrapping.NoWrap; cachePath.TextTrimming = TextTrimming.CharacterEllipsis;
  var cacheHint = new TextBlock { Text = "Cache folder (reused across all future replays)", FontSize = 11.5, Foreground = MutedB, Margin = new Thickness(0, 0, 0, 2) };
  var cacheBox = new Border { Background = PanelB, BorderBrush = LineB, BorderThickness = new Thickness(1), CornerRadius = new CornerRadius(3), Padding = new Thickness(10, 7, 10, 7), Margin = new Thickness(0, 0, 0, 16), Child = new DockPanel { Children = { changeCache, new StackPanel { VerticalAlignment = VerticalAlignment.Center, Children = { cacheHint, cachePath } } } } };
  page.Children.Add(cacheBox);
  RefreshCacheLine();
  page.Children.Add(rows);
  elapsed.Margin = new Thickness(12, 0, 0, 0); elapsed.Foreground = DimB; elapsed.VerticalAlignment = VerticalAlignment.Top; DockPanel.SetDock(elapsed, Dock.Right);
  page.Children.Add(new DockPanel { Margin = new Thickness(0, 18, 0, 18), Children = { elapsed, status } });
  locate = MapPreparationWindow.Push("Locate VALORANT…", true, out _); locate.Visibility = Visibility.Collapsed;
  run = MapPreparationWindow.Push("Prepare", true, out runLabel); run.IsEnabled = false;
  quickSkip = MapPreparationWindow.Push("Map only", false, out quickSkipLabel); quickSkip.Visibility = Visibility.Collapsed;
  copyDetails = MapPreparationWindow.Push("Copy details", false, out copyLabel); copyDetails.Visibility = Visibility.Collapsed;
  openLogs = MapPreparationWindow.Push("Open logs", false, out _); openLogs.Visibility = Visibility.Collapsed;
  close = MapPreparationWindow.Push("Close", false, out _);
  page.Children.Add(new WrapPanel { Children = { locate, run, quickSkip, copyDetails, openLogs, close } });
  changeCache.Click += async () => await ChangeCacheAsync();
  locate.Click += async () => await LocateGameAsync();
  run.Click += async () =>
  {
   if (running is { } now) { now.Cancel(); run.IsEnabled = false; status.Text = "Pausing…"; }
   else if (CanFastUnlock(lastSteps)) FastUnlock();
   else await RunAsync();
  };
  quickSkip.Click += ToggleAllOptional;
  copyDetails.Click += CopyDetails;
  openLogs.Click += OpenLogs;
  close.Click += Close; Closing += Leaving; Closed += (_, _) => { closed = true; elapsedTimer?.Stop(); }; Loaded += async (_, _) => await LookAsync();
  Content = new ScrollViewer { Content = page, VerticalScrollBarVisibility = ScrollBarVisibility.Auto };
 }
 static bool IsOptionalSelectable(MatchStep step) =>
  MapPreparationMatch.IsOptional(step) &&
  step.Selection is not null &&
  step.State is MatchStepState.Needed or MatchStepState.Paused or MatchStepState.Failed;
 bool IsIncluded(MatchStep step) => !MapPreparationMatch.IsOptional(step) || !excluded.Contains(step.Key);
 bool HasSkippedOptional(IReadOnlyList<MatchStep> steps) => steps.Any(s => IsOptionalSelectable(s) && excluded.Contains(s.Key));
 bool CanFastUnlock(IReadOnlyList<MatchStep> steps) =>
  running is null &&
  match is { } sha &&
  !Readiness.IsKept(sha) &&
  HasSkippedOptional(steps) &&
  steps.Count > 0 &&
  steps.Where(IsIncluded).All(s => s.State is MatchStepState.Ready or MatchStepState.Done) &&
  ReplayPacks.ForSha(sha) is not null;
 void FastUnlock()
 {
  if (match is not { } sha || ReplayPacks.ForSha(sha) is null) return;
  Readiness.Remember(sha, optionalSkipped: true);
  status.Text = FastStartReadyMessage;
  Offer(lastSteps);
 }
 void ToggleOptional(string key)
 {
  if (running is not null) return;
  if (!excluded.Add(key)) excluded.Remove(key);
  RefreshSelection();
 }
 void ToggleAllOptional()
 {
  if (running is not null) return;
  var selectable = lastSteps.Where(IsOptionalSelectable).ToArray();
  if (selectable.Length == 0) return;
  if (selectable.Any(s => !excluded.Contains(s.Key)))
   foreach (var step in selectable) excluded.Add(step.Key);
  else
   foreach (var step in selectable) excluded.Remove(step.Key);
  RefreshSelection();
 }
 void RefreshSelection()
 {
  Show(lastSteps);
  status.Text = MapPreparationMatch.Summary(lastSteps, IsIncluded);
  Offer(lastSteps);
 }
 void RefreshCacheLine()
 {
  var folder = PreparationStorage.AvailableRoot(AppContext.BaseDirectory);
  if (folder is null) { cachePath.Text = "Unavailable — choose a folder on a local drive"; cachePath.ToolTip = null; return; }
  var free = "";
  try
  {
   var root = Path.GetPathRoot(folder);
   if (!string.IsNullOrEmpty(root))
   {
    var gb = new DriveInfo(root).AvailableFreeSpace / 1073741824d;
    free = $"  ·  {gb:0.0} GB free";
   }
  }
  catch (Exception error) when (error is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException) { }
  cachePath.Text = folder + free;
  cachePath.ToolTip = folder;
  changeCache.IsEnabled = running is null && string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable("MVM_WORKSPACE_ROOT"));
 }
 async Task ChangeCacheAsync()
 {
  if (running is not null) return;
  var current = PreparationStorage.AvailableRoot(AppContext.BaseDirectory);
  var dialog = new OpenFolderDialog { Title = "Choose where prepared maps, agents, skins and abilities are cached", InitialDirectory = current is not null && Directory.Exists(current) ? current : "" };
  if (dialog.ShowDialog(this) != true) return;
  try
  {
   var target = PreparationStorage.LocalPath(dialog.FolderName);
   PreparationStorage.Disjoint(target, AppContext.BaseDirectory);
   var moved = false;
   var stoppedImport = false;
   try
   {
    if (current is not null && !string.Equals(PreparationStorage.LocalPath(current), target, StringComparison.OrdinalIgnoreCase) && PreparationStorage.HasCachedData(current))
    {
     var answer = MessageBox.Show(this, $"Existing prepared maps, agents, skins, and replays were found in:\n{current}\n\nMove them to the new folder so you don't have to prepare them again?", "Move cached files?", MessageBoxButton.YesNoCancel, MessageBoxImage.Question);
     if (answer == MessageBoxResult.Cancel) return;
     if (answer == MessageBoxResult.Yes)
     {
      changeCache.IsEnabled = run.IsEnabled = false;
      status.Text = "Moving cached maps and replays…";
      AutomaticReplayImport.Stop(); stoppedImport = true;
      await Task.Run(() => PreparationStorage.MigrateWorkspace(current, target, msg => Dispatcher.BeginInvoke(() => status.Text = msg)));
      moved = true;
     }
    }
    PreparationStorage.SaveChoice(AppContext.BaseDirectory, target);
    AutomaticReplayImport.Restart(Application.Current); stoppedImport = false;
    ReplayPacks.Rediscover();
    RefreshCacheLine();
    status.Text = moved ? "Cached files moved and cache folder updated. Checking what this match needs…" : "Cache folder updated. Checking what this match needs…";
    await LookAsync();
   }
   finally { if (stoppedImport) AutomaticReplayImport.Start(Application.Current); }
  }
  catch (Exception error) when (error is IOException or UnauthorizedAccessException or InvalidDataException or ArgumentException or NotSupportedException)
  { RefreshCacheLine(); Offer(lastSteps); status.Text = "Could not use that folder: " + error.Message; }
 }
 async Task LocateGameAsync()
 {
  if (running is not null) return;
  var dialog = new OpenFolderDialog { Title = "Choose the folder VALORANT is installed in", Multiselect = false };
  if (dialog.ShowDialog(this) != true) return;
  if (GameInstallFinder.FromChoice(dialog.FolderName, out var problem) is not { } chosen) { status.Text = problem; return; }
  GameInstallFinder.SaveChoice(chosen.Folder);
  status.Text = "Checking this match with your VALORANT folder…";
  await LookAsync();
 }
 async Task LookAsync()
 {
  try
  {
   var steps = await Task.Run(() => { game = GameInstallFinder.Find(); build = game is null ? null : MatchReadiness.BuildOf(game.Executable); return MapPreparationMatch.Steps(read(game, build)); });
   if (closed) return;
   lastRunError = null; Show(steps); status.Text = MapPreparationMatch.Summary(steps, IsIncluded); Offer(steps);
  }
  catch (Exception error) when (error is IOException or UnauthorizedAccessException or InvalidDataException or InvalidOperationException or System.Security.SecurityException) { lastRunError = error.Message; status.Text = "This match could not be checked: " + error.Message; Offer(lastSteps); }
 }
 async Task RunAsync()
 {
  using var stop = new CancellationTokenSource(); running = stop; lastRunError = null;
  changeCache.IsEnabled = false;
  locate.Visibility = Visibility.Collapsed; quickSkip.Visibility = Visibility.Collapsed; copyDetails.Visibility = openLogs.Visibility = Visibility.Collapsed;
  runLabel.Text = "Pause"; status.Text = "Preparing. VALORANT has to stay closed.";
  Show(lastSteps);
  runWatch = Stopwatch.StartNew(); elapsed.Text = "Elapsed 0:00";
  elapsedTimer?.Stop();
  elapsedTimer = new DispatcherTimer(DispatcherPriority.Background, Dispatcher) { Interval = TimeSpan.FromSeconds(1) };
  elapsedTimer.Tick += (_, _) => { if (runWatch is { } watch) elapsed.Text = "Elapsed " + FormatElapsed(watch.Elapsed); };
  elapsedTimer.Start();
  var skippedSnapshot = excluded.ToHashSet(StringComparer.Ordinal);
  bool Include(MatchStep step) => !MapPreparationMatch.IsOptional(step) || !skippedSnapshot.Contains(step.Key);
  try
  {
   var service = new MapPreparationService(MapPreparationWindow.Options());
   var (steps, result) = await Task.Run(() => MapPreparationMatch.RunAsync(() => MapPreparationMatch.Steps(read(game, build)),
    (selection, progress, token) => service.RunAsync(selection, p => { if (p.DetailsDirectory is { } dir) lastDetailsDirectory = dir; progress(p); }, token),
    steps => Dispatcher.BeginInvoke(() => Show(steps)), stop.Token, again: true, settle, include: Include));
   if (result.DetailsDirectory is { } detailsDir) lastDetailsDirectory = detailsDir;
   running = null; Show(steps);
   var hasSkippedOptional = HasSkippedOptional(steps);
   if (!result.Stopped && (!hasSkippedOptional || result.Completed) && match is { } sha && ReplayPacks.ForSha(sha) is not null)
    Readiness.Remember(sha, optionalSkipped: hasSkippedOptional);
   status.Text = result.Completed && hasSkippedOptional ? FastStartReadyMessage : result.Message;
   Offer(steps);
   if (result.Stopped) runLabel.Text = "Resume";
  }
  catch (Exception error) when (error is IOException or UnauthorizedAccessException or InvalidDataException or InvalidOperationException or ArgumentException or Win32Exception)
  { running = null; lastRunError = error.Message; status.Text = "The preparation could not go on: " + error.Message; Show(lastSteps); Offer(lastSteps); runLabel.Text = "Resume"; run.IsEnabled = true; }
  finally
  {
   elapsedTimer?.Stop(); if (runWatch is { } watch) { watch.Stop(); elapsed.Text = "Elapsed " + FormatElapsed(watch.Elapsed); }
   running = null; RefreshCacheLine(); if (closeAfterPause) Close();
  }
 }
 void Offer(IReadOnlyList<MatchStep> steps)
 {
  var again = MapPreparationMatch.CanTryAgain(steps, IsIncluded);
  var hasWork = steps.Any(s => IsIncluded(s) && s.State is MatchStepState.Paused or MatchStepState.Needed);
  var paused = steps.Any(s => IsIncluded(s) && s.State == MatchStepState.Paused);
  var canUnlock = !hasWork && !again && CanFastUnlock(steps);
  runLabel.Text = canUnlock ? "Unlock match" : again ? "Try again" : paused ? "Resume" : "Prepare";
  run.IsEnabled = running is null && (again || hasWork || canUnlock);
  locate.Visibility = running is null && game is null ? Visibility.Visible : Visibility.Collapsed;
  var optional = steps.Where(IsOptionalSelectable).ToArray();
  if (running is null && optional.Length > 0)
  {
   var anyChecked = optional.Any(s => !excluded.Contains(s.Key));
   var mapOnly = steps.Any(s => s.Key == "map" && s.State is MatchStepState.Needed or MatchStepState.Paused) &&
    !steps.Any(s => s.Key == MapPreparationAssets.Characters.Word && s.State is MatchStepState.Needed or MatchStepState.Paused);
   quickSkipLabel.Text = anyChecked ? (mapOnly ? "Map only" : "Skip optional") : "Include optional";
   quickSkip.ToolTip = anyChecked ? "Skip skins, abilities, and sounds so you can open the match faster" : "Check all optional parts (skins, abilities, sounds)";
   quickSkip.Visibility = Visibility.Visible;
  }
  else quickSkip.Visibility = Visibility.Collapsed;
  var failed = steps.Any(s => IsIncluded(s) && s.State == MatchStepState.Failed) || lastRunError is not null;
  copyDetails.Visibility = failed ? Visibility.Visible : Visibility.Collapsed;
  openLogs.Visibility = failed && ResolveLogsDirectory() is not null ? Visibility.Visible : Visibility.Collapsed;
 }
 void CopyDetails()
 {
  var lines = new List<string>
  {
   CrashReporter.SystemSummary(), "",
   "Match: " + matchTitle,
   "VALORANT: " + (game is null ? "not found" : $"{game.Folder} (version {GameInstallFinder.VersionText(build)}, {game.FoundBy})"),
   "Status: " + status.Text
  };
  if (lastRunError is not null) lines.Add("Error: " + lastRunError);
  if (ResolveLogsDirectory() is { } logsDir) lines.Add("Logs: " + logsDir);
  if (lastSteps.Count > 0)
  {
   lines.Add("");
   foreach (var step in lastSteps) lines.Add($"{step.Name} ({(IsOptionalSelectable(step) && excluded.Contains(step.Key) ? "Skipped" : step.State)}): {step.Text}");
  }
  try
  {
   Clipboard.SetText(CrashReporter.RedactPaths(string.Join(Environment.NewLine, lines)));
   FlashCopied(copyLabel, "Copy details");
  }
  catch (ExternalException) { }
 }
 void OpenLogs()
 {
  if (ResolveLogsDirectory() is not { } dir) return;
  try { Process.Start(new ProcessStartInfo("explorer.exe", $"\"{dir}\"") { UseShellExecute = true })?.Dispose(); }
  catch (Exception error) when (error is IOException or Win32Exception) { status.Text = "Explorer could not open the logs folder. " + error.Message; }
 }
 string? ResolveLogsDirectory()
 {
  if (lastDetailsDirectory is { Length: > 0 } dir && Directory.Exists(dir)) return dir;
  try
  {
   var prep = Path.Combine(PreparationStorage.ResolveRoot(AppContext.BaseDirectory), ".map-preparation");
   if (Directory.Exists(prep)) return prep;
  }
  catch (Exception error) when (error is IOException or UnauthorizedAccessException or InvalidDataException or ArgumentException or NotSupportedException) { }
  return Directory.Exists(CrashReporter.LogsFolder) ? CrashReporter.LogsFolder : null;
 }
 void FlashCopied(TextBlock label, string original)
 {
  var gen = (label.Tag is int n ? n : 0) + 1; label.Tag = gen; label.Text = "Copied";
  var timer = new DispatcherTimer(DispatcherPriority.Background, Dispatcher) { Interval = TimeSpan.FromMilliseconds(1500) };
  timer.Tick += (_, _) => { timer.Stop(); if (!closed && label.Tag is int cur && cur == gen) label.Text = original; };
  timer.Start();
 }
 static string FormatElapsed(TimeSpan span)
 {
  var total = Math.Max(0, (int)span.TotalSeconds);
  return total >= 3600 ? $"{total / 3600}:{total % 3600 / 60:00}:{total % 60:00}" : $"{total / 60}:{total % 60:00}";
 }
 static (Pressable Box, Action<bool> Paint) MakeCheckbox(Action toggle)
 {
  var isChecked = true;
  var fill = Live(Accent);
  var border = Live(0x0B5BB8);
  var check = new TextBlock { Text = "\uE73E", FontFamily = Glyphs, FontSize = 9, FontWeight = FontWeights.Bold, Foreground = Solid(White), HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center, Style = new Style(typeof(TextBlock)) };
  var box = new Pressable
  {
   Width = 15, Height = 15, CornerRadius = new CornerRadius(3), BorderThickness = new Thickness(1),
   Background = fill, BorderBrush = border, VerticalAlignment = VerticalAlignment.Center,
   Margin = new Thickness(0, 1, 8, 0), Child = check
  };
  void Paint()
  {
   fill.Color = isChecked ? Rgb(box.Down ? 0x0B5BB8 : box.Hot ? 0x2A86F0 : Accent) : Rgb(box.Down ? Header : box.Hot ? RaisedHi : Well);
   border.Color = box.IsKeyboardFocused ? Rgb(isChecked ? White : Accent) : Rgb(isChecked ? 0x0B5BB8 : box.Hot ? Muted : LineHi);
   check.Visibility = isChecked ? Visibility.Visible : Visibility.Collapsed;
   box.ToolTip = isChecked ? "Optional — uncheck to skip for now" : "Skipped — check to prepare this part";
  }
  box.Restyle = _ => Paint();
  box.Click += toggle;
  Paint();
  return (box, value => { isChecked = value; Paint(); });
 }
 void Leaving(object? sender, CancelEventArgs args) { if (running is not { } now) return; args.Cancel = true; closeAfterPause = true; now.Cancel(); run.IsEnabled = close.IsEnabled = false; status.Text = "Pausing before closing…"; }
 internal void Show(IReadOnlyList<MatchStep> steps)
 {
  lastSteps = steps;
  foreach (var step in steps)
  {
   if (!shown.TryGetValue(step.Key, out var row))
   {
    var key = step.Key;
    var (box, paintBox) = MakeCheckbox(() => ToggleOptional(key));
    box.Visibility = Visibility.Collapsed;
    var name = new TextBlock { Foreground = TextB, FontWeight = FontWeights.SemiBold, TextTrimming = TextTrimming.CharacterEllipsis, VerticalAlignment = VerticalAlignment.Center, Style = new Style(typeof(TextBlock)) };
    DockPanel.SetDock(box, Dock.Left);
    var nameCell = new DockPanel { Width = 186, Margin = new Thickness(0, 0, 14, 0), VerticalAlignment = VerticalAlignment.Top, Children = { box, name } };
    var text = MapPreparationWindow.Note("");
    var percent = new TextBlock { Width = 44, TextAlignment = TextAlignment.Right, Foreground = MutedB, FontSize = 11.5, Margin = new Thickness(10, 0, 0, 0), VerticalAlignment = VerticalAlignment.Top, Style = new Style(typeof(TextBlock)) };
    var bar = new Border { Background = AccentB, HorizontalAlignment = HorizontalAlignment.Left, CornerRadius = new CornerRadius(2), Width = 0 };
    var track = new Border { Height = 4, Background = RaisedB, CornerRadius = new CornerRadius(2), Margin = new Thickness(0, 8, 0, 0), Child = bar };
    row = new StepRow(box, paintBox, name, text, percent, bar, track);
    track.SizeChanged += (_, _) => SizeBar(row);
    DockPanel.SetDock(nameCell, Dock.Left); DockPanel.SetDock(percent, Dock.Right);
    rows.Children.Add(new StackPanel { Name = "Part_" + step.Key, Margin = new Thickness(0, 0, 0, 14), Children = { new DockPanel { Children = { nameCell, percent, text } }, track } });
    shown[step.Key] = row;
   }
   var selectable = IsOptionalSelectable(step);
   var skipped = selectable && excluded.Contains(step.Key);
   row.Box.Visibility = selectable ? Visibility.Visible : Visibility.Collapsed;
   row.Box.IsEnabled = selectable && running is null;
   if (selectable) row.PaintBox(!skipped);
   row.Name.Text = step.Name;
   row.Text.Text = skipped ? (string.IsNullOrEmpty(step.Text) ? "Skipped for now" : "Skipped — " + step.Text) : step.Text;
   row.Name.Foreground = step.State == MatchStepState.Unavailable || skipped ? DimB : TextB;
   row.Text.Foreground = skipped ? DimB : step.State switch
   {
    MatchStepState.Failed => DangerB,
    MatchStepState.Ready or MatchStepState.Done => ReadyB,
    MatchStepState.Paused => AmberB,
    _ => MutedB
   };
   row.Bar.Background = skipped ? DimB : step.State switch
   {
    MatchStepState.Ready or MatchStepState.Done => ReadyB,
    MatchStepState.Working => AccentB,
    MatchStepState.Paused => AmberB,
    MatchStepState.Failed => DangerB,
    MatchStepState.Unavailable => DimB,
    _ => AccentB
   };
   row.Fraction = skipped ? 0 : step.State switch
   {
    MatchStepState.Ready or MatchStepState.Done => 1,
    MatchStepState.Working or MatchStepState.Paused => Math.Clamp(step.Progress, 0, 1),
    MatchStepState.Failed => step.Progress > 0 ? Math.Clamp(step.Progress, 0, 1) : 1,
    _ => 0
   };
   row.Percent.Text = skipped ? "" : step.State switch
   {
    MatchStepState.Working => $"{Math.Floor(row.Fraction * 100 + 1e-6):0}%",
    MatchStepState.Paused when row.Fraction > 0 => $"{Math.Floor(row.Fraction * 100 + 1e-6):0}%",
    MatchStepState.Done => "100%",
    _ => ""
   };
   row.Percent.Foreground = step.State switch
   {
    MatchStepState.Working => AccentTextB,
    MatchStepState.Done => ReadyB,
    MatchStepState.Paused => AmberB,
    _ => MutedB
   };
   SizeBar(row);
  }
  static void SizeBar(StepRow row) => row.Bar.Width = Math.Max(0, row.Track.ActualWidth * row.Fraction);
 }
}
