using System.ComponentModel;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using static ValorantMvm.LoaderTheme;

namespace ValorantMvm;

// What a match still needs on this PC, looked up in the installed packs.
static class MatchNeeds
{
 internal static MatchFacts Read(string? sha, (string Name, string Package)? map, bool agentsMissing, string install, string? build, bool gameFound)
 {
  var pack = sha is null ? null : ReplayPacks.ForSha(sha); var roots = ReplayPacks.AssetRoots(AppContext.BaseDirectory).ToArray(); bool mapReady = agentsMissing, agentsReady = MadeFor(MapPreparationAssets.Characters) || pack is null && !agentsMissing && (PreparedCharacters.Body is not null || RecordedPlayers.Available);
  if (pack is not null)
  {
   var known = MapPreparationPlan.Maps.FirstOrDefault(m => m.Package.EndsWith("/" + pack.MapCodename, StringComparison.OrdinalIgnoreCase)); if (known.Package is not null) map = known;
   var used = ReplayPacks.MapFor(pack);
   // A map from the installed game is the newest this PC can make, also for a replay of another version.
   mapReady = used is { Placeholder: false, Flat: false } && (ReplayPacks.MapSupports(used, pack.Build) || build is null || ReplayPacks.MapSupports(used, build));
   agentsReady |= pack.StandIns?.Agents is not { Count: > 0 } && RecordedPlayers.Available;
  }
  var app = AppContext.BaseDirectory;
  return new(install, map, mapReady, agentsReady, pack?.Cosmetics is { } layer ? Skins(layer.Path, roots, build) : null, File.Exists(Path.Combine(NativeVfx.DataDirectory, "native-vfx.json")) || MadeFor(MapPreparationAssets.Effects),
   GunSoundBank.Find([], app) is not null || MadeFor(MapPreparationAssets.Sounds), MapPreparationAssetFiles.Tools(app), gameFound);
  bool MadeFor(MapPreparationAssets assets) => MapPreparationAssetFiles.Sets(assets, roots).Any(s => build is null || s.Version == build);
 }
 // The skins and buddies the replay names, without those already here and those this game version could not give. A folder this version of the app
 // cannot read (an older kit made it) is not here. A plain gun brings its silencer or scope this way where the app has no guns of its own.
 static PreparationSkin[]? Skins(string file, IEnumerable<string> roots, string? build)
 {
  try
  {
   using var json = JsonDocument.Parse(File.ReadAllBytes(file)); var here = new HashSet<string>(StringComparer.Ordinal); var own = Path.Combine(CosmeticData.DataDirectory, "cosmetic-manifest.json");
   if (File.Exists(own)) { using var library = JsonDocument.Parse(File.ReadAllBytes(own)); foreach (var v in library.RootElement.GetProperty("variants").EnumerateArray()) here.Add(v.GetProperty("key").GetString() ?? ""); }
   var folders = roots.Select(r => Path.Combine(r, MapPreparationAssets.Skins.Folder)).ToArray(); foreach (var folder in folders) here.UnionWith(MapPreparationAssetFiles.LeftOut(folder, build, PreparedCosmetics.Kit).Keys);
   var (skins, buddies) = PreparedCosmetics.Scan(folders); here.UnionWith(skins.Keys); here.UnionWith(buddies.Keys); var guns = File.Exists(Path.Combine(PovRigAnimation.DataDirectory, "pov-manifest.json"));
   return [.. PreparationSkin.Read(json.RootElement).Where(s => (s.IsPlainGun ? !guns : !s.IsDefault) && !here.Contains(s.Key))];
  }
  catch (Exception error) when (error is IOException or UnauthorizedAccessException or JsonException or KeyNotFoundException or InvalidOperationException) { return null; }
 }
}

// "Prepare this match": the missing parts with their sizes, made one after another. Pause keeps everything that is finished; Resume goes on.
sealed class MatchPreparationWindow : Window
{
 readonly StackPanel rows = new(); readonly TextBlock status = MapPreparationWindow.Note("Looking at what this match needs…"); readonly Pressable run, close; readonly Tracked runLabel;
 readonly Func<GameInstall?, string?, MatchFacts> read; GameInstall? game; string? build; CancellationTokenSource? running; bool closeAfterPause;
 readonly Dictionary<string, (TextBlock Name, TextBlock Text, System.Windows.Shapes.Rectangle Bar, Border Track)> shown = [];

 internal MatchPreparationWindow(Window owner, DemoInfo demo) : this(owner, demo.Title, (game, build) =>
 {
  var agents = demo.PreparationState == ReplayPreparationState.NeedsAgentAssets; var map = LoaderWindow.Needs(demo).Map;
  return MatchNeeds.Read(demo.Sha256, agents ? null : map, agents, game?.Folder ?? "", build, game is not null);
 }) { }
 internal MatchPreparationWindow(Window? owner, string match, Func<GameInstall?, string?, MatchFacts> read)
 {
  this.read = read; Owner = owner; Title = "Prepare this match"; Width = 640; SizeToContent = SizeToContent.Height; MaxHeight = SystemParameters.WorkArea.Height; ResizeMode = ResizeMode.NoResize; WindowStartupLocation = WindowStartupLocation.CenterOwner;
  Background = InkB; Foreground = TextB; FontFamily = Body; FontSize = 13; InheritanceBehavior = InheritanceBehavior.SkipToThemeNow; UseLayoutRounding = true; StudioWindow.DarkTitle(this);
  var page = new StackPanel { Margin = new Thickness(28) };
  page.Children.Add(new TextBlock { Text = "Prepare this match", FontFamily = Display, FontSize = 28, Foreground = TextB, Margin = new Thickness(0, 0, 0, 6) }); var name = MapPreparationWindow.Note(match); name.Margin = new Thickness(0, 0, 0, 18); page.Children.Add(name);
  page.Children.Add(rows); status.Margin = new Thickness(0, 18, 0, 18); page.Children.Add(status);
  run = MapPreparationWindow.Push("Prepare", true, out runLabel); close = MapPreparationWindow.Push("Close", false, out _); run.IsEnabled = false; page.Children.Add(new WrapPanel { Children = { run, close } });
  run.Click += async () => { if (running is { } now) { now.Cancel(); run.IsEnabled = false; status.Text = "Pausing…"; } else await RunAsync(); };
  close.Click += Close; Closing += Leaving; Loaded += async (_, _) => await LookAsync(); Content = new ScrollViewer { Content = page, VerticalScrollBarVisibility = ScrollBarVisibility.Auto };
 }
 async Task LookAsync()
 {
  try
  {
   var steps = await Task.Run(() => { game = GameInstallFinder.Find(); build = game is null ? null : GameInstallFinder.ReadBuild(game.Executable); return MapPreparationMatch.Steps(read(game, build)); });
   Show(steps); status.Text = MapPreparationMatch.Summary(steps); run.IsEnabled = steps.Any(s => s.State == MatchStepState.Needed);
  }
  catch (Exception error) when (error is IOException or UnauthorizedAccessException or InvalidDataException or InvalidOperationException or System.Security.SecurityException) { status.Text = "This match could not be checked: " + error.Message; }
 }
 async Task RunAsync()
 {
  using var stop = new CancellationTokenSource(); running = stop; runLabel.Text = "Pause"; status.Text = "Preparing. VALORANT has to stay closed.";
  try
  {
   var service = new MapPreparationService(MapPreparationWindow.Options());
   var (steps, result) = await Task.Run(() => MapPreparationMatch.RunAsync(() => MapPreparationMatch.Steps(read(game, build)), (selection, progress, token) => service.RunAsync(selection, progress, token), steps => Dispatcher.BeginInvoke(() => Show(steps)), stop.Token));
   Show(steps); status.Text = result.Message; runLabel.Text = result.Stopped ? "Resume" : "Prepare"; run.IsEnabled = steps.Any(s => s.State is MatchStepState.Paused or MatchStepState.Needed or MatchStepState.Failed);
  }
  catch (Exception error) when (error is IOException or UnauthorizedAccessException or InvalidDataException or InvalidOperationException or ArgumentException or Win32Exception) { status.Text = "The preparation could not go on: " + error.Message; runLabel.Text = "Resume"; run.IsEnabled = true; }
  finally { running = null; if (closeAfterPause) Close(); }
 }
 void Leaving(object? sender, CancelEventArgs args) { if (running is not { } now) return; args.Cancel = true; closeAfterPause = true; now.Cancel(); run.IsEnabled = close.IsEnabled = false; status.Text = "Pausing before closing…"; }
 internal void Show(IReadOnlyList<MatchStep> steps)
 {
  foreach (var step in steps)
  {
   if (!shown.TryGetValue(step.Key, out var row))
   {
    var name = new TextBlock { Foreground = TextB, FontWeight = FontWeights.SemiBold, Width = 170, TextTrimming = TextTrimming.CharacterEllipsis, Margin = new Thickness(0, 0, 14, 0) }; var text = MapPreparationWindow.Note("");
    var bar = new System.Windows.Shapes.Rectangle { Fill = AccentB, HorizontalAlignment = HorizontalAlignment.Left, Width = 0 }; var track = new Border { Height = 2, Background = LineB, Margin = new Thickness(0, 10, 0, 0), Child = bar };
    DockPanel.SetDock(name, Dock.Left); rows.Children.Add(new StackPanel { Name = "Part_" + step.Key, Margin = new Thickness(0, 0, 0, 14), Children = { new DockPanel { Children = { name, text } }, track } }); shown[step.Key] = row = (name, text, bar, track);
   }
   row.Name.Text = step.Name; row.Text.Text = step.Text; row.Name.Foreground = step.State == MatchStepState.Unavailable ? DimB : TextB; row.Text.Foreground = step.State == MatchStepState.Failed ? TextB : MutedB;
   row.Bar.Width = Math.Max(0, 584 * (step.State is MatchStepState.Ready or MatchStepState.Done ? 1 : step.Progress));
  }
 }
}
