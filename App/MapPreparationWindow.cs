using System.ComponentModel;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using Microsoft.Win32;
using static ValorantMvm.LoaderTheme;

namespace ValorantMvm;

// Builds one map, or the agents and guns, from the installed game, on this PC only. Safe to ship without map-tools: it then says so and starts nothing.
sealed class MapPreparationWindow : Window
{
 readonly TextBox install = Field(), mappings = Field(), package = Field(), displayName = Field();
 readonly TextBlock status = Note("Looking for VALORANT…"), found = Note(""), detail = Note("");
 readonly TextBlock progressPercent = new() { Text = "0%", FontFamily = Body, FontSize = 12, FontWeight = FontWeights.SemiBold, Foreground = TextB, Style = new Style(typeof(TextBlock)) };
 readonly TextBlock progressElapsed = Note("");
 readonly Border progressBar = new() { HorizontalAlignment = HorizontalAlignment.Left, Background = AccentB, CornerRadius = new CornerRadius(2), Width = 0 };
 readonly Border progressTrack;
 readonly StackPanel progressArea;
 readonly Pressable prepare = Push("Prepare map", true, out _), cancel, copy;
 readonly TextBlock cancelLabel, copyLabel, advancedLabel;
 readonly StackPanel inputs = new(), advancedPanel = new() { Visibility = Visibility.Collapsed };
 readonly List<(string Package, string Name, Action<bool> Mark)> presetButtons = [];
 readonly bool toolsInstalled = File.Exists(Path.Combine(AppContext.BaseDirectory, "map-tools", "preparation-tools.json"));
 CancellationTokenSource? cancellation;
 Stopwatch? runWatch;
 DispatcherTimer? elapsedTimer;
 double progressFraction;
 string? autoFoundFolder;
 bool closeAfterCancel, closed, advancedOpen, applyingPreset;
 string details = "";

 internal MapPreparationWindow(Window owner)
 {
  Owner = owner; Title = "Prepare map"; Width = 720; Height = Math.Min(760, SystemParameters.WorkArea.Height); MinWidth = 600; MinHeight = 560;
  WindowStartupLocation = WindowStartupLocation.CenterOwner; Background = InkB; Foreground = TextB; FontFamily = Body; FontSize = 12;
  InheritanceBehavior = InheritanceBehavior.SkipToThemeNow; UseLayoutRounding = true; StudioWindow.DarkTitle(this);
  cancel = Push("Close", false, out cancelLabel);
  copy = Push("Copy details", false, out copyLabel);
  var page = new StackPanel { Margin = new Thickness(28) };
  page.Children.Add(new TextBlock { Text = "Prepare map", FontSize = 16, FontWeight = FontWeights.SemiBold, Foreground = TextB, Margin = new Thickness(0, 0, 0, 8) });
  page.Children.Add(Note("Builds a map, or the agents and guns, from your installed game. Close VALORANT first. This can take hours and needs 15 GB of free disk space."));
  page.Children.Add(inputs);
  Row(inputs, "VALORANT folder", install, () => { var dialog = new OpenFolderDialog { Title = "Choose the folder VALORANT is installed in", Multiselect = false }; if (dialog.ShowDialog(this) == true) ChooseGame(dialog.FolderName); }, "The folder that contains ShooterGame, normally Riot Games\\VALORANT\\live.");
  found.Margin = new Thickness(0, 5, 0, 0); found.Visibility = Visibility.Collapsed; inputs.Children.Add(found);
  var mapTitle = Note("Map"); mapTitle.Margin = new Thickness(0, 14, 0, 5); inputs.Children.Add(mapTitle);
  var presets = new WrapPanel();
  foreach (var (name, path) in MapPreparationPlan.Maps) presets.Children.Add(PresetButton(name, path, name));
  // The skins belong to a match, so they are prepared from its card.
  var tools = toolsInstalled ? MapPreparationAssetFiles.Tools(AppContext.BaseDirectory) : [];
  foreach (var assets in MapPreparationAssets.All.Where(a => !a.ByList))
  {
   var preset = PresetButton(assets.Name, assets.Package, assets.Name);
   preset.IsEnabled = tools.Contains(assets.Role); ToolTipService.SetShowOnDisabled(preset, true);
   preset.ToolTip = !preset.IsEnabled ? assets.Missing : assets == MapPreparationAssets.Characters ? "The default body, arms and guns of every agent. One run covers them all." : "One run covers every agent and gun.";
   presets.Children.Add(preset);
  }
  inputs.Children.Add(presets);
  var advBg = Live(Raised, 0);
  advancedLabel = new TextBlock { Text = "Advanced options ▸", FontFamily = Body, FontSize = 12, Foreground = MutedB, Style = new Style(typeof(TextBlock)) };
  var advToggle = new Pressable { Background = advBg, CornerRadius = new CornerRadius(3), Padding = new Thickness(6, 4, 8, 4), Margin = new Thickness(-6, 12, 0, 0), HorizontalAlignment = HorizontalAlignment.Left, Child = advancedLabel };
  advToggle.Restyle = s => { advBg.Color = s.Hot || s.IsKeyboardFocused ? Rgb(Raised) : Rgb(Raised, 0); advancedLabel.Foreground = s.Hot || s.IsKeyboardFocused ? TextB : MutedB; };
  advToggle.Click += () => SetAdvanced(!advancedOpen);
  inputs.Children.Add(advToggle);
  Row(advancedPanel, "Mappings file (optional)", mappings, () => { var dialog = new OpenFileDialog { Title = "Choose a mappings file for this game version", Filter = "Unreal mappings (*.usmap)|*.usmap", CheckFileExists = true, Multiselect = false }; if (dialog.ShowDialog(this) == true) mappings.Text = dialog.FileName; }, "Leave empty. Director reads the data layout from your installed game.");
  Row(advancedPanel, "Map package", package, null, "The map's own path in the game files. The buttons above fill it in.");
  Row(advancedPanel, "Name in Director", displayName, null);
  inputs.Children.Add(advancedPanel);
  applyingPreset = true;
  package.Text = "/Game/Maps/Rook/Rook"; displayName.Text = "Corrode";
  applyingPreset = false;
  UpdatePresetSelection();
  mappings.TextChanged += (_, _) => { if (!string.IsNullOrWhiteSpace(mappings.Text) && !advancedOpen) SetAdvanced(true); };
  package.TextChanged += (_, _) => OnAdvancedFieldEdited();
  displayName.TextChanged += (_, _) => OnAdvancedFieldEdited();
  // What happens and the buttons stay in sight on a small screen; only the choices scroll.
  var footer = new StackPanel { Margin = new Thickness(28, 0, 28, 28) }; page.Margin = new Thickness(28, 28, 28, 0);
  progressTrack = new Border { Height = 4, Background = RaisedB, CornerRadius = new CornerRadius(2), Margin = new Thickness(0, 6, 0, 0), Child = progressBar };
  progressTrack.SizeChanged += (_, _) => UpdateProgressBar();
  DockPanel.SetDock(progressElapsed, Dock.Right);
  progressArea = new StackPanel { Margin = new Thickness(0, 14, 0, 0), Visibility = Visibility.Collapsed, Children = { new DockPanel { Children = { progressElapsed, progressPercent } }, progressTrack } };
  footer.Children.Add(progressArea);
  status.Margin = new Thickness(0, 14, 0, 6); footer.Children.Add(status); footer.Children.Add(detail);
  if (!toolsInstalled)
  {
   status.Text = "This copy of Director has no map tools, so it cannot build maps. Maps you already have keep working.";
   inputs.Visibility = detail.Visibility = prepare.Visibility = copy.Visibility = Visibility.Collapsed; MinHeight = 0; Height = 280;
  }
  var buttons = new WrapPanel { Margin = new Thickness(0, 18, 0, 0) };
  buttons.Children.Add(prepare); buttons.Children.Add(cancel); buttons.Children.Add(copy); footer.Children.Add(buttons);
  copy.IsEnabled = false; prepare.IsEnabled = toolsInstalled; prepare.Click += async () => await StartAsync();
  cancel.Click += () => { if (cancellation is null) Close(); else { cancellation.Cancel(); status.Text = "Stopping…"; cancel.IsEnabled = false; } };
  copy.Click += () => { try { Clipboard.SetText(CrashReporter.RedactPaths(CrashReporter.SystemSummary() + Environment.NewLine + Environment.NewLine + details)); FlashCopied(copyLabel, "Copy details"); } catch (ExternalException) { } };
  Closing += ClosingWindow; Closed += (_, _) => { closed = true; elapsedTimer?.Stop(); }; Loaded += async (_, _) => await FindGameAsync();
  DockPanel.SetDock(footer, Dock.Bottom);
  Content = new DockPanel { Children = { footer, new ScrollViewer { Content = page, VerticalScrollBarVisibility = ScrollBarVisibility.Auto, HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled } } };
 }
 Pressable PresetButton(string label, string presetPackage, string presetName)
 {
  var active = false; var fill = Live(Raised); var border = Live(LineHi);
  var text = new TextBlock { Text = label, FontFamily = Body, FontSize = 12, Foreground = TextB, VerticalAlignment = VerticalAlignment.Center, HorizontalAlignment = HorizontalAlignment.Center, Style = new Style(typeof(TextBlock)) };
  var button = new Pressable { Height = 28, MinWidth = 0, Padding = new Thickness(12, 0, 12, 0), Margin = new Thickness(0, 0, 8, 8), Background = fill, BorderBrush = border, BorderThickness = new Thickness(1), CornerRadius = new CornerRadius(3), Child = text };
  void Paint()
  {
   fill.Color = active ? Rgb(button.Down ? 0x0B5BB8 : button.Hot ? 0x2A86F0 : Accent) : Rgb(button.Down ? Header : button.Hot ? RaisedHi : Raised);
   border.Color = button.IsKeyboardFocused ? Rgb(active ? White : Accent) : Rgb(active ? 0x0B5BB8 : LineHi);
   text.Foreground = active ? Solid(White) : TextB;
   text.FontWeight = active ? FontWeights.SemiBold : FontWeights.Normal;
  }
  button.Restyle = _ => Paint();
  button.Click += () =>
  {
   applyingPreset = true;
   try { package.Text = presetPackage; displayName.Text = presetName; }
   finally { applyingPreset = false; }
   UpdatePresetSelection();
  };
  presetButtons.Add((presetPackage, presetName, value => { active = value; Paint(); }));
  return button;
 }
 void SetAdvanced(bool open)
 {
  advancedOpen = open;
  advancedPanel.Visibility = open ? Visibility.Visible : Visibility.Collapsed;
  advancedLabel.Text = open ? "Advanced options ▾" : "Advanced options ▸";
 }
 void UpdatePresetSelection()
 {
  var currentPackage = package.Text.Trim();
  foreach (var preset in presetButtons) preset.Mark(string.Equals(currentPackage, preset.Package, StringComparison.OrdinalIgnoreCase));
 }
 void OnAdvancedFieldEdited()
 {
  if (applyingPreset) return;
  UpdatePresetSelection();
  var currentPackage = package.Text.Trim(); var currentName = displayName.Text.Trim();
  var matchesPreset = presetButtons.Any(p => string.Equals(p.Package, currentPackage, StringComparison.OrdinalIgnoreCase) && string.Equals(p.Name, currentName, StringComparison.Ordinal));
  if (!matchesPreset && !advancedOpen) SetAdvanced(true);
 }
 // The map a replay on Home was played on.
 internal void Select((string Name, string Package) map)
 {
  applyingPreset = true;
  try { package.Text = map.Package; displayName.Text = map.Name; }
  finally { applyingPreset = false; }
  UpdatePresetSelection();
  if (!presetButtons.Any(p => string.Equals(p.Package, map.Package, StringComparison.OrdinalIgnoreCase)) && !advancedOpen) SetAdvanced(true);
 }
 // Capture checks only: shows the window off-screen, writes its client area to a new PNG and closes it.
 internal void CaptureTo(string path) => Capture(this, path);
 internal static void Capture(Window window, string path)
 {
  if (!NativePlacement.Offscreen) throw new InvalidOperationException("Run with MVM_OFFSCREEN=1.");
  window.ShowActivated = false; window.ShowInTaskbar = false; window.WindowStartupLocation = WindowStartupLocation.Manual; window.Left = NativePlacement.Left; window.Top = NativePlacement.Top; window.Show(); window.UpdateLayout();
  var root = (FrameworkElement)window.Content; var dpi = VisualTreeHelper.GetDpi(root); double w = root.ActualWidth, h = root.ActualHeight; var bounds = new Rect(0, 0, w, h);
  var visual = new DrawingVisual();
  using (var dc = visual.RenderOpen())
  {
   dc.DrawRectangle(window.Background, null, bounds);
   dc.DrawRectangle(new VisualBrush(root) { Stretch = Stretch.None, ViewboxUnits = BrushMappingMode.Absolute, Viewbox = bounds, ViewportUnits = BrushMappingMode.Absolute, Viewport = bounds, AlignmentX = AlignmentX.Left, AlignmentY = AlignmentY.Top }, null, bounds);
  }
  var bitmap = new RenderTargetBitmap((int)Math.Ceiling(w * dpi.DpiScaleX), (int)Math.Ceiling(h * dpi.DpiScaleY), 96 * dpi.DpiScaleX, 96 * dpi.DpiScaleY, PixelFormats.Pbgra32); bitmap.Render(visual);
  var encoder = new PngBitmapEncoder(); encoder.Frames.Add(BitmapFrame.Create(bitmap));
  using (var file = new FileStream(path, FileMode.CreateNew, FileAccess.Write, FileShare.None)) encoder.Save(file);
  window.Close();
 }
 async Task FindGameAsync()
 {
  if (!toolsInstalled) return;
  var game = await Task.Run(() => { try { return GameInstallFinder.Find(); } catch (Exception error) when (error is IOException or UnauthorizedAccessException or System.Security.SecurityException) { return null; } });
  if (cancellation is not null) return;
  if (install.Text.Length != 0) { if (status.Text.StartsWith("Looking", StringComparison.Ordinal)) status.Text = ""; return; }
  if (game is null) { status.Text = "VALORANT was not found. Choose the folder it is installed in."; return; }
  autoFoundFolder = game.Folder;
  status.Text = ""; await ShowGameAsync(game);
 }
 void ChooseGame(string folder)
 {
  if (GameInstallFinder.FromChoice(folder, out var problem) is { } game) { GameInstallFinder.SaveChoice(game.Folder); status.Text = ""; _ = ShowGameAsync(game); }
  else { install.Text = folder; found.Visibility = Visibility.Collapsed; status.Text = problem; }
 }
 async Task ShowGameAsync(GameInstall game)
 {
  install.Text = game.Folder; found.Visibility = Visibility.Collapsed;
  var build = await Task.Run(() => { try { return GameInstallFinder.ReadBuild(game.Executable); } catch (Exception error) when (error is IOException or UnauthorizedAccessException) { return null; } });
  if (install.Text != game.Folder) return;
  found.Text = "Game version " + GameInstallFinder.VersionText(build) + " (" + game.FoundBy + ")"; found.Visibility = Visibility.Visible;
 }
 void Row(StackPanel target, string label, TextBox field, Action? browse, string? tip = null)
 {
  field.ToolTip = tip; var title = Note(label); title.Margin = new Thickness(0, 14, 0, 5); target.Children.Add(title);
  var row = new DockPanel(); if (browse is not null) { var button = Push("Browse", false, out _); button.Height = 30; button.MinWidth = 0; button.Margin = new Thickness(8, 0, 0, 0); button.Click += browse; DockPanel.SetDock(button, Dock.Right); row.Children.Add(button); }
  row.Children.Add(field); target.Children.Add(row);
 }
 void UpdateProgressBar()
 {
  progressBar.Width = Math.Max(0, progressTrack.ActualWidth * progressFraction);
  progressPercent.Text = $"{Math.Floor(progressFraction * 100 + 1e-6):0}%";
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
 async Task StartAsync()
 {
  if (cancellation is not null) return;
  if (GameInstallFinder.FromChoice(install.Text, out var problem) is not { } game) { status.Text = problem; return; }
  if (install.Text != game.Folder) install.Text = game.Folder;
  if (!string.Equals(game.Folder, autoFoundFolder, StringComparison.OrdinalIgnoreCase)) GameInstallFinder.SaveChoice(game.Folder);
  var selection = new MapPreparationSelection(game.Folder, mappings.Text.Trim() is { Length: > 0 } file ? file : null, package.Text.Trim(), displayName.Text.Trim());
  using var stop = new CancellationTokenSource(); cancellation = stop; inputs.IsEnabled = false; prepare.IsEnabled = false; cancelLabel.Text = "Cancel"; copy.IsEnabled = false;
  progressFraction = 0; progressBar.Background = AccentB; progressArea.Visibility = Visibility.Visible; progressElapsed.Text = "Elapsed 0:00"; UpdateProgressBar();
  runWatch = Stopwatch.StartNew();
  elapsedTimer?.Stop();
  elapsedTimer = new DispatcherTimer(DispatcherPriority.Background, Dispatcher) { Interval = TimeSpan.FromSeconds(1) };
  elapsedTimer.Tick += (_, _) => { if (runWatch is { } watch) progressElapsed.Text = "Elapsed " + FormatElapsed(watch.Elapsed); };
  elapsedTimer.Start();
  try
  {
   var service = new MapPreparationService(Options());
   var updates = new Progress<MapPreparationProgress>(update =>
   {
    status.Text = update.Message; detail.Text = update.DetailsDirectory is { } directory ? "Files: " + directory : "";
    progressFraction = Math.Max(progressFraction, MapPreparationMatch.Fraction(update.Message));
    UpdateProgressBar();
   });
   // All file hashing and process waiting are off the loader's UI thread.
   var result = await Task.Run(() => service.RunAsync(selection, ((IProgress<MapPreparationProgress>)updates).Report, stop.Token));
   status.Text = result.Message; detail.Text = result.DetailsDirectory is { } directory ? "Files: " + directory : "";
   if (result.Completed) { progressFraction = 1; progressBar.Background = ReadyB; }
   else if (result.Stopped) progressBar.Background = AmberB;
   else progressBar.Background = DangerB;
   UpdateProgressBar();
   details = result.Message + Environment.NewLine + detail.Text + (result.ManifestPath is null ? "" : Environment.NewLine + "Map manifest: " + result.ManifestPath); copy.IsEnabled = true;
  }
  catch (Exception error) when (error is IOException or UnauthorizedAccessException or InvalidOperationException or ArgumentException or Win32Exception)
  { progressBar.Background = DangerB; UpdateProgressBar(); status.Text = "Map preparation could not start: " + error.Message; details = status.Text; copy.IsEnabled = true; }
  finally
  {
   elapsedTimer?.Stop(); if (runWatch is { } watch) { watch.Stop(); progressElapsed.Text = "Elapsed " + FormatElapsed(watch.Elapsed); }
   cancellation = null; inputs.IsEnabled = true; prepare.IsEnabled = toolsInstalled; cancelLabel.Text = "Close"; cancel.IsEnabled = true;
   if (closeAfterCancel) Close();
  }
 }
 internal static MapPreparationOptions Options(bool graphicsCheck = true, bool keepWorkFiles = false) => new()
 {
  AppRoot = AppContext.BaseDirectory, ResourceGate = HostResources, RunningGate = RunningResources(), GameRunning = GameRunning, GraphicsCheck = graphicsCheck, KeepWorkFiles = keepWorkFiles,
  ValidateInventoryAsync = ValidateInventoryAsync, ValidateAssetsAsync = ValidateAssetsAsync, AcceptsSkin = folder => PreparedCosmetics.Open(folder) is not null, InventoryChanged = () => { ReplayPacks.RediscoverInventory(); AutomaticReplayImport.PollInstalledPacks(() => true); },
  MapPicturesWanted = () => MapPictures.Wanted, SaveMapPictures = MapPictures.SaveGamePictures
 };
 void ClosingWindow(object? sender, CancelEventArgs args)
 {
  if (cancellation is null) return;
  args.Cancel = true; closeAfterCancel = true; cancellation.Cancel(); cancel.IsEnabled = false; status.Text = "Stopping before closing…";
 }
 static Task ValidateInventoryAsync(string manifest, string package, string build, CancellationToken token)
 {
  token.ThrowIfCancellationRequested();
  var attempt = Directory.GetParent(Path.GetDirectoryName(manifest)!)!.Parent!.Parent!.FullName;
  var map = AutomaticReplayInventory.Create(attempt).Maps.FirstOrDefault(m => string.Equals(m.ManifestPath, manifest, StringComparison.OrdinalIgnoreCase));
  if (map is null || map.Placeholder || map.NativePackage != package || map.ReplayBuilds is not [var supported] || supported != build)
   throw new InvalidDataException("The built map did not match the installed game version or failed verification, so it was not added.");
  return Task.CompletedTask;
 }
 static async Task<string> ValidateAssetsAsync(MapPreparationAssets assets, string folder, string build, CancellationToken token)
 {
  if (assets != MapPreparationAssets.Characters) return await MapPreparationAssetFiles.ValidateAsync(assets, folder, build, token).ConfigureAwait(false);
  var (agents, missing) = await PreparedCharacters.ValidateAsync(folder, build, token).ConfigureAwait(false);
  return agents + (agents == 1 ? " agent" : " agents") + " and the guns" + (missing.Length == 0 ? "" : " (without " + string.Join(", ", missing.Select(AgentDisplayNames.Name)) + ")");
 }
 internal const string LowMemory = "Building a map needs at least 2 GB of free memory. Close other programs and try again.";
 static MapPreparationGate HostResources()
 {
  var replay = AutomaticReplayImport.Resources(); if (!replay.CanRun) return new(false, replay.Reason);
  if (HostMemory.Read() is not { } memory || memory.Available < 2UL * 1024 * 1024 * 1024) return new(false, LowMemory);
  if (new DriveInfo(Path.GetPathRoot(PreparationStorage.ResolveRoot(AppContext.BaseDirectory))!).AvailableFreeSpace < 15L * 1024 * 1024 * 1024) return new(false, "Building a map needs at least 15 GB of free disk space.");
  return new(true);
 }
 // Free memory moves up and down during hours of work, and the exporters wait for memory themselves. Only a render, or a PC that stays nearly full, ends the run.
 static Func<MapPreparationGate> RunningResources()
 {
  DateTime? low = null;
  return () =>
  {
   if (AutomaticReplayImport.Rendering) return new(false, "A render was started. Prepare the map again when it is finished.");
   if (HostMemory.Read() is not { } memory || memory.Available >= 256UL * 1024 * 1024) { low = null; return new(true); }
   low ??= DateTime.UtcNow; return DateTime.UtcNow - low < TimeSpan.FromMinutes(3) ? new(true) : new(false, "The PC ran out of free memory. Close other programs and try again.");
  };
 }
 static bool GameRunning()
 {
  foreach (var name in new[] { "VALORANT", "VALORANT-Win64-Shipping" })
  {
   var processes = Process.GetProcessesByName(name); var running = processes.Length != 0;
   foreach (var process in processes) process.Dispose(); if (running) return true;
  }
  return false;
 }
 static TextBox Field() => new() { Foreground = TextB, Background = Solid(Well), BorderBrush = LineHiB, CaretBrush = TextB, SelectionBrush = AccentB, Padding = new Thickness(6, 5, 6, 5), MinHeight = 30, Style = new Style(typeof(TextBox)) };
 internal static TextBlock Note(string value) => new() { Text = value, TextWrapping = TextWrapping.Wrap, Foreground = MutedB, Style = new Style(typeof(TextBlock)) };
 // The start screen's two button kinds (filled primary, outlined secondary) without its page registry.
 internal static Pressable Push(string label, bool primary, out TextBlock text)
 {
  var fill = Live(primary ? Accent : Raised); var border = Live(primary ? 0x0B5BB8 : LineHi);
  text = new TextBlock { Text = label, FontFamily = Body, FontSize = 12, FontWeight = primary ? FontWeights.SemiBold : FontWeights.Normal, Foreground = primary ? Solid(White) : TextB, VerticalAlignment = VerticalAlignment.Center, HorizontalAlignment = HorizontalAlignment.Center, Style = new Style(typeof(TextBlock)) };
  var p = new Pressable { Height = 30, MinWidth = 88, Padding = new Thickness(12, 0, 12, 0), Margin = new Thickness(0, 0, 8, 0), Background = fill, BorderBrush = border, BorderThickness = new Thickness(1), CornerRadius = new CornerRadius(3), Child = text };
  p.Restyle = s =>
  {
   fill.Color = primary ? Rgb(s.Down ? 0x0B5BB8 : s.Hot ? 0x2A86F0 : Accent) : Rgb(s.Down ? Header : s.Hot ? RaisedHi : Raised);
   border.Color = s.IsKeyboardFocused ? Rgb(primary ? White : Accent) : Rgb(primary ? 0x0B5BB8 : LineHi);
  };
  return p;
 }
}
