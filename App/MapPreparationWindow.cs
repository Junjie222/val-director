using System.ComponentModel;
using System.Diagnostics;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Microsoft.Win32;
using static ValorantMvm.LoaderTheme;

namespace ValorantMvm;

// An explicit, local-only workflow. This window is safe to ship without map-tools:
// it explains the missing qualified bundle instead of starting a guessed executable.
sealed class MapPreparationWindow : Window
{
 readonly TextBox install = Field(), mappings = Field(), package = Field(), displayName = Field();
 readonly TextBlock status = Note("Select your local installation and its matching mappings. No game files are read until you choose Check and prepare.");
 readonly TextBlock detail = Note("");
 readonly Pressable prepare = Push("Check and prepare map", true, out _), cancel, copy = Push("Copy details", false, out _);
 readonly Tracked cancelLabel;
 readonly StackPanel inputs = new();
 readonly bool toolsInstalled = File.Exists(Path.Combine(AppContext.BaseDirectory, "map-tools", "preparation-tools.json"));
 // Display name and native package of the maps this project has prepared before. A name is not proof of build compatibility:
 // the qualification step checks the installed build and the package itself.
 static readonly (string Name, string Package)[] Presets = [("Pearl", "/Game/Maps/Pitt/Pitt"), ("Haven", "/Game/Maps/Triad/Triad"), ("Lotus", "/Game/Maps/Jam/Jam"), ("Corrode", "/Game/Maps/Rook/Rook")];
 CancellationTokenSource? cancellation;
 bool closeAfterCancel;
 string details = "";

 internal MapPreparationWindow(Window owner)
 {
  Owner = owner; Title = "Prepare a local map"; Width = 720; Height = 650; MinWidth = 600; MinHeight = 560;
  WindowStartupLocation = WindowStartupLocation.CenterOwner; Background = InkB; Foreground = TextB; FontFamily = Body; FontSize = 13;
  InheritanceBehavior = InheritanceBehavior.SkipToThemeNow; UseLayoutRounding = true; StudioWindow.DarkTitle(this);
  cancel = Push("Close", false, out cancelLabel);
  var page = new StackPanel { Margin = new Thickness(28) };
  page.Children.Add(new TextBlock { Text = "Prepare a local map", FontFamily = Display, FontSize = 28, Foreground = TextB, Margin = new Thickness(0, 0, 0, 12) });
  page.Children.Add(Note("Build map geometry, baked lighting, environment, sky and materials from your own installation. VALORANT must be closed. This can take hours and needs at least 15 GB free disk space. Nothing is downloaded or sent."));
  page.Children.Add(inputs);
  Row("VALORANT live folder", install, () => { var dialog = new OpenFolderDialog { Title = "Select the VALORANT live folder", Multiselect = false }; if (dialog.ShowDialog(this) == true) install.Text = dialog.FolderName; });
  Row("Mappings for the exact installed build (.usmap)", mappings, () => { var dialog = new OpenFileDialog { Title = "Select matching local mappings", Filter = "Unreal mappings (*.usmap)|*.usmap", CheckFileExists = true, Multiselect = false }; if (dialog.ShowDialog(this) == true) mappings.Text = dialog.FileName; });
  var mapTitle = Note("Map"); mapTitle.Margin = new Thickness(0, 14, 0, 5); inputs.Children.Add(mapTitle);
  var presets = new WrapPanel();
  foreach (var (name, path) in Presets) { var preset = Push(name, false, out _); preset.Height = 32; preset.MinWidth = 0; preset.Click += () => { package.Text = path; displayName.Text = name; }; presets.Children.Add(preset); }
  inputs.Children.Add(presets);
  Row("Native map package", package, null); package.Text = "/Game/Maps/Rook/Rook";
  Row("Display name", displayName, null); displayName.Text = "Corrode";
  status.Margin = new Thickness(0, 18, 0, 8); page.Children.Add(status); page.Children.Add(detail);
  if (!toolsInstalled)
   status.Text = "Map preparation tools are not installed in this build, so it cannot generate maps. Maps that are already prepared remain available.";
  var buttons = new WrapPanel { Margin = new Thickness(0, 18, 0, 0) };
  buttons.Children.Add(prepare); buttons.Children.Add(cancel); buttons.Children.Add(copy); page.Children.Add(buttons);
  copy.IsEnabled = false; prepare.IsEnabled = toolsInstalled; prepare.Click += async () => await StartAsync();
  cancel.Click += () => { if (cancellation is null) Close(); else { cancellation.Cancel(); status.Text = "Cancelling preparation and stopping its process tree…"; cancel.IsEnabled = false; } };
  copy.Click += () => { try { Clipboard.SetText(details); } catch (System.Runtime.InteropServices.ExternalException) { } };
  Closing += ClosingWindow;
  Content = new ScrollViewer { Content = page, VerticalScrollBarVisibility = ScrollBarVisibility.Auto, HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled };
 }
 // Capture checks only: shows the window off-screen, writes its client area to a new PNG and closes it.
 internal void CaptureTo(string path)
 {
  if (!NativePlacement.Offscreen) throw new InvalidOperationException("Run with MVM_OFFSCREEN=1.");
  ShowActivated = false; ShowInTaskbar = false; WindowStartupLocation = WindowStartupLocation.Manual; Left = NativePlacement.Left; Top = NativePlacement.Top; Show(); UpdateLayout();
  var root = (FrameworkElement)Content; var dpi = VisualTreeHelper.GetDpi(root); double w = root.ActualWidth, h = root.ActualHeight; var bounds = new Rect(0, 0, w, h);
  var visual = new DrawingVisual();
  using (var dc = visual.RenderOpen())
  {
   dc.DrawRectangle(Background, null, bounds);
   dc.DrawRectangle(new VisualBrush(root) { Stretch = Stretch.None, ViewboxUnits = BrushMappingMode.Absolute, Viewbox = bounds, ViewportUnits = BrushMappingMode.Absolute, Viewport = bounds, AlignmentX = AlignmentX.Left, AlignmentY = AlignmentY.Top }, null, bounds);
  }
  var bitmap = new RenderTargetBitmap((int)Math.Ceiling(w * dpi.DpiScaleX), (int)Math.Ceiling(h * dpi.DpiScaleY), 96 * dpi.DpiScaleX, 96 * dpi.DpiScaleY, PixelFormats.Pbgra32); bitmap.Render(visual);
  var encoder = new PngBitmapEncoder(); encoder.Frames.Add(BitmapFrame.Create(bitmap));
  using (var file = new FileStream(path, FileMode.CreateNew, FileAccess.Write, FileShare.None)) encoder.Save(file);
  Close();
 }
 void Row(string label, TextBox field, Action? browse)
 {
  var title = Note(label); title.Margin = new Thickness(0, 14, 0, 5); inputs.Children.Add(title);
  var row = new DockPanel(); if (browse is not null) { var button = Push("Browse", false, out _); button.Height = 34; button.MinWidth = 0; button.Margin = new Thickness(8, 0, 0, 0); button.Click += browse; DockPanel.SetDock(button, Dock.Right); row.Children.Add(button); }
  row.Children.Add(field); inputs.Children.Add(row);
 }
 async Task StartAsync()
 {
  if (cancellation is not null) return;
  var selection = new MapPreparationSelection(install.Text.Trim(), mappings.Text.Trim(), package.Text.Trim(), displayName.Text.Trim());
  using var stop = new CancellationTokenSource(); cancellation = stop; inputs.IsEnabled = false; prepare.IsEnabled = false; cancelLabel.Text = "Cancel"; copy.IsEnabled = false;
  try
  {
   var service = new MapPreparationService(new()
   {
    AppRoot = AppContext.BaseDirectory, ResourceGate = HostResources, GameRunning = GameRunning,
    ValidateInventoryAsync = ValidateInventoryAsync, InventoryChanged = () => { ReplayPacks.RediscoverInventory(); AutomaticReplayImport.PollInstalledPacks(() => true); }
   });
   var updates = new Progress<MapPreparationProgress>(update => { status.Text = update.Message; detail.Text = update.DetailsDirectory is { } directory ? "Retained details: " + directory : ""; });
   // All file hashing and process waiting are off the loader's UI thread.
   var result = await Task.Run(() => service.RunAsync(selection, ((IProgress<MapPreparationProgress>)updates).Report, stop.Token));
   status.Text = result.Message; detail.Text = result.DetailsDirectory is { } directory ? "Retained details: " + directory : "";
   details = result.Message + Environment.NewLine + detail.Text + (result.ManifestPath is null ? "" : Environment.NewLine + "Map manifest: " + result.ManifestPath); copy.IsEnabled = true;
  }
  catch (Exception error) when (error is IOException or UnauthorizedAccessException or InvalidOperationException or ArgumentException or Win32Exception)
  { status.Text = "Map preparation could not start: " + error.Message; details = status.Text; copy.IsEnabled = true; }
  finally
  {
   cancellation = null; inputs.IsEnabled = true; prepare.IsEnabled = toolsInstalled; cancelLabel.Text = "Close"; cancel.IsEnabled = true;
   if (closeAfterCancel) Close();
  }
 }
 void ClosingWindow(object? sender, CancelEventArgs args)
 {
  if (cancellation is null) return;
  args.Cancel = true; closeAfterCancel = true; cancellation.Cancel(); cancel.IsEnabled = false; status.Text = "Stopping preparation before closing. Its partial outputs and receipts will be kept.";
 }
 static Task ValidateInventoryAsync(string manifest, string package, string build, CancellationToken token)
 {
  token.ThrowIfCancellationRequested();
  var attempt = Directory.GetParent(Path.GetDirectoryName(manifest)!)!.Parent!.Parent!.FullName;
  var map = AutomaticReplayInventory.Create(attempt).Maps.FirstOrDefault(m => string.Equals(m.ManifestPath, manifest, StringComparison.OrdinalIgnoreCase));
  if (map is null || map.Placeholder || map.NativePackage != package || map.ReplayBuilds is not [var supported] || supported != build)
   throw new InvalidDataException("The completed map did not pass Studio's exact native-build inventory checks. No map was installed.");
  return Task.CompletedTask;
 }
 static MapPreparationGate HostResources()
 {
  var replay = AutomaticReplayImport.Resources(); if (!replay.CanRun) return new(false, replay.Reason);
  if (HostMemory.Read() is not { } memory || memory.Available < 2UL * 1024 * 1024 * 1024) return new(false, "Map preparation requires at least 2 GB of available physical memory.");
  if (new DriveInfo(Path.GetPathRoot(PreparationStorage.ResolveRoot(AppContext.BaseDirectory))!).AvailableFreeSpace < 15L * 1024 * 1024 * 1024) return new(false, "Map preparation requires at least 15 GB of free disk space.");
  return new(true);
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
 static TextBox Field() => new() { Foreground = TextB, Background = PanelB, BorderBrush = LineHiB, CaretBrush = TextB, SelectionBrush = AccentB, Padding = new Thickness(7), MinHeight = 34, Style = new Style(typeof(TextBox)) };
 static TextBlock Note(string value) => new() { Text = value, TextWrapping = TextWrapping.Wrap, Foreground = MutedB, Style = new Style(typeof(TextBlock)) };
 // The start screen's two button kinds (filled primary, outlined secondary) without its page registry.
 static Pressable Push(string label, bool primary, out Tracked text)
 {
  var fill = primary ? Live(LoaderTheme.Text) : Live(Ink, 0); var border = Live(primary ? LoaderTheme.Text : LineHi);
  text = new Tracked(label, 12, 0.16, FontWeights.Bold, FontStretches.SemiCondensed, primary ? InkB : TextB) { VerticalAlignment = VerticalAlignment.Center, HorizontalAlignment = HorizontalAlignment.Center };
  var p = new Pressable { Height = 40, MinWidth = 120, Padding = new Thickness(18, 0, 18, 0), Margin = new Thickness(0, 0, 10, 0), Background = fill, BorderBrush = border, BorderThickness = new Thickness(1), CornerRadius = new CornerRadius(2), Child = text };
  p.Restyle = s =>
  {
   Motion.Tint(fill, primary ? s.Down ? Rgb(0xCFCAC2) : s.Hot ? Rgb(White) : Rgb(LoaderTheme.Text) : s.Down ? Rgb(0x0E1115) : s.Hot ? Rgb(Raised) : Rgb(Ink, 0));
   Motion.Tint(border, s.IsKeyboardFocused ? Rgb(Accent) : primary ? Rgb(LoaderTheme.Text) : s.Hot ? Rgb(0x3A424C) : Rgb(LineHi));
  };
  return p;
 }
}
