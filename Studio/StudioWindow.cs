using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Media.Imaging;
using System.Windows.Media.Media3D;
namespace ValorantMvm;
// The studio editor over the whole recorded match (dolly pass). One window, one GPU renderer, two tabs:
// Free camera = a free camera (Dolly "playback free-cam"): flying never stops playback and mouse 3 drops a campath key at the current
// replay time; the camera follows the campath only during Play cinematic / Follow campath. Player view = the selected player's recorded
// POV ("POV + weapon" only for the recording player inside the 16 validated spans; "camera only" where the player is alive with recorded
// movement; "no POV" elsewhere). Campaths, playhead and render settings live in a *.mvmcine project. While a render runs every editing
// control is locked, so nothing can change the camera, player or tab of the frames being written.
sealed partial class StudioWindow : Window
{
 [DllImport("user32.dll")]static extern bool SetCursorPos(int x,int y);
 [DllImport("dwmapi.dll")]static extern int DwmSetWindowAttribute(nint hwnd,int attribute,ref int value,int size);
 internal const double PovFov=103;
 static readonly bool actorShown=Environment.GetEnvironmentVariable("MVM_SOURCE_ACTOR_968")=="1";
 readonly ReplayClip clip;readonly MatchData match;readonly GpuReplayViewport gpu;readonly ReplayPack replay=ReplayPacks.Active;readonly CineProjectStore store;CineProjectSession? session;CineProject project;CinematicShotEditor editor;
 readonly CompositionPanel composition;readonly SceneEnvironmentPanel sceneEnvironment;readonly SceneKeyRows movementKeys;readonly MovementKeyCache movementKeyCache=new();readonly SequencerTimeline seq=new();readonly PlayersList strip=new();readonly CrosshairOverlay crosshair=new();readonly PlayerTagsOverlay tags=new();readonly ValorantHudOverlay gameHud=new();readonly RenderProgressOverlay progressOverlay=new();
 LookPreviewController? lookPreview;
 readonly ReplayAudioPreview audioPreview=new();readonly NativeAudioPreviewCoordinator nativeAudioPreview;NativeReplayAudioSession? nativeAudioSession;string? nativeAudioProblem,lastNativeAudioProblem,gunSoundText;GunSoundCoverage? gunSounds;MenuItem? nativeAudioMenu;readonly Segmented shading=new("ViewportDisplayMode");readonly TextBlock speedLabel=new(){Text="▾"};Button? cinematicButton;StackPanel objectsOutliner=null!;readonly PropertiesHost properties=new();readonly TextBlock traceChip=new();Border traceBadge=null!;UIElement[] outlinerParts=[],propertyParts=[];bool outlinerShown=true,propertiesShown=true;
 // A render callback must not invalidate layout and schedule itself ahead of queued keyboard input.
 // One bounded Input-priority tick drives both clocks alongside queued key events; Background can starve during rendering.
 readonly System.Windows.Threading.DispatcherTimer presentationTimer=new(System.Windows.Threading.DispatcherPriority.Input){Interval=TimeSpan.FromMilliseconds(16)};
 readonly Stopwatch presentationPulseClock=Stopwatch.StartNew();double lastPresentationPulseMs=double.NegativeInfinity;
 long lastPropertyUiMs;
 readonly Grid viewport,viewportHost;readonly TextBlock status=new(),readout=new(),modeChip=new(),viewportTip=new(),povBanner=new(),roundLabel=new(),lensLabel=new(),playerInfo=new(),replayInfo=new(),renderSummary=new(),toastText=new(),keyHeader=new();
 readonly Border hint,banner,toast;readonly TextBox timeField=new(){Width=96};readonly TextBox[] poseFields=new TextBox[6];readonly ValueField lens=new("CameraFov",10,150,.5,1,"°");readonly Slider flySpeed=new(){Minimum=Math.Log(10),Maximum=Math.Log(20000),IsMoveToPointEnabled=true};
 readonly StackPanel campaths=new(){Name="CampathList"};readonly ComboBox interp=new(){Margin=new(0,0,0,8)};readonly StackPanel keyRows=new();readonly Button playButton,renderButton;readonly CheckBox followSwitch;readonly TextBlock playGlyph=Glyph(""),pauseGlyph=Glyph(""),flySpeedText=new();
 readonly EffectSwitchesPanel effectsPanel=new();readonly AudioMixPanel audioMixPanel=new();
 internal EffectSwitchesPanel EffectsPanel=>effectsPanel;
 readonly PovFeel feel;PovFeelPanel feelPanel=null!;readonly PivotMarker pivotMarker=new();PovFeel.Components? lastFeel;PovFeelSettings feelSettings=PovFeelSettings.Default;SortedDictionary<string,double>? feelSource;
 readonly SmoothView smooth;readonly ValueField smoothTightness=new("SmoothViewTightness",0,100,1,0,"%"),smoothMix=new("SmoothViewStabilization",0,100,1,0,"%"),smoothTilt=new("SmoothViewStrafeTilt",-SmoothView.MaxTiltDeg,SmoothView.MaxTiltDeg,.1,1,"°");CheckBox smoothToggle=null!,smoothAim=null!;readonly TextBlock smoothReadout=new();SmoothView.Result lastSmooth;
 readonly CheckBox showCampaths=new(){Content="Show camera paths",IsChecked=true};readonly CheckBox cleanPlaybackBox=new(){Name="CleanPlaybackToggle",Content="Hide overlays while a cinematic plays"};MenuItem? cleanPlaybackItem;bool autoHideOverlays=StudioPreferences.AutoHideOverlaysInCinematic,cleanView;readonly CheckBox showTags=new(){Content="Player tags (recorded positions)",IsChecked=true},showCrosshair=new(){Content="Crosshair (VALORANT default)"},showGameHud=new(){Name="ShowGameHudToggle",Content="Show game HUD (VALORANT 1:1)"};
 readonly ColumnDefinition leftColumn,rightColumn;readonly RowDefinition timelineRow;readonly MatchGapsLine gapsLine;readonly UIElement[] sidePanels;readonly FrameworkElement[] lockable;readonly Button[] speedButtons;readonly TextBox customSpeed=new(){Name="PlaybackSpeedCustom"};readonly Menu menu;
 int tab;int player;long time;bool playing;double speed=1;readonly Stopwatch clock=new();long playFrom;bool pathPlayback;CameraPose? cinematicReturn;
 CameraPose freePose=new(0,0,0,0,0,0,PovFov);bool followPath;string? selectedKeyId;bool unsaved;long changes;bool dirty{get=>unsaved;set{unsaved=value;if(value)changes++;}}bool rendering;CancellationTokenSource? renderCts;bool uiHidden;bool updating;Window? infoWindow;
 bool looking,flyMode;Point lastMouse;Point? lockScreen;FrameworkElement? captured;readonly HashSet<Key> held=[];bool flying;readonly Stopwatch flyClock=new();Vector3D flyVelocity;double rollVelocity;
 readonly Action keybindsChanged;string lastTitle="";StackPanel cameraPageRoot=null!;BoneCameraPanel? boneCamera;
 readonly IReadOnlyList<MatchMoment> moments;readonly MomentsPanel momentsPanel=new();Button loopButton=null!;
 internal IReadOnlyList<MatchMoment> Moments=>ActiveMoments;internal MomentsPanel MomentsOutliner=>momentsPanel;internal int LoopWraps {get;private set;}
 // Checks inspect a context menu instead of opening it.
 internal Action<ContextMenu>? ContextMenuForChecks {get;set;}
 void ShowMenu(ContextMenu menu,UIElement? target=null){if(ContextMenuForChecks is { } hook){hook(menu);return;}if(target is not null){menu.PlacementTarget=target;menu.Placement=PlacementMode.Bottom;}menu.IsOpen=true;}
 // Scene keys (scene-keys pass): the project's animated Scene/Look properties, with their own undo history. Edit › Undo walks campath
 // and scene-key edits in the order they were made.
 readonly SceneKeyEditor sceneKeys=new();bool loadingKeys;readonly EditorHistoryOrder historyOrder=new();List<int> undoOrder=>historyOrder.Undo;List<int> redoOrder=>historyOrder.Redo;int seenCampathEdits,seenSceneEdits;
 readonly List<MovementPresetValues> movementUndo=[],movementRedo=[];MovementPresetBar movementPresets=null!;StackPanel movementPresetHost=null!;
 readonly List<(PresetKind Kind,CompositionSettings Values)> presetUndo=[],presetRedo=[];
 readonly List<int> compoundSceneUndo=[],compoundSceneRedo=[];bool groupingSceneEdits;int groupedSceneEdits;
 sealed record CameraDefaultsState(EffectSwitch Blinds,PovFeelSettings Feel,SmoothViewSettings Smooth,double PlayerFov,bool ResetFree,CameraPose FreePose);
 internal MovementPresetBar MovementPresetsBar=>movementPresets;
 readonly ListBox objectList=new(){Name="SceneObjectOutliner",MaxHeight=210,BorderThickness=new(0),Margin=new(4)};readonly StackPanel objectsPage=new(){Name="ObjectsPage"};SceneObjectsPanel? objectPanel;SceneObjectGizmo? objectGizmo;
 // The combined undo order before the latest step (a cancelled drag withdraws its step) and whether the project was unsaved before a drag.
 bool dirtyBeforeDrag;
 internal SceneKeyEditor SceneKeys=>sceneKeys;
 internal SceneObjectsPanel ObjectPanel=>objectPanel!;
 internal ReplayFrame? Current {get;private set;}
 internal int Tab=>tab;internal int SelectedPlayer=>player;internal long TimeMs=>time;internal bool IsPlaying=>playing;internal bool FollowPath=>followPath;internal CameraPose FreePose=>freePose;internal bool IsRendering=>rendering;internal bool FlyMode=>flyMode;
 internal CinematicShotEditor Editor=>editor;internal GpuReplayViewport Gpu=>gpu;internal CineProject Project=>project;internal CineProjectSession? Session=>session;internal bool Dirty=>dirty;internal string StatusText=>status.Text;
 internal ReplayClip ClipForChecks=>clip;internal ReplayPack Replay=>replay;internal MatchData MatchForChecks=>match;
 // Read the map name from the open replay/loaded scene, including the bundled Pearl replay.
 string MapInfoLine=>gpu.SourceScene.SourceMap is { } map?(map.Flat?$"Map: {map.Name}; flat map made from the players' paths.":map.Placeholder?$"Map: {map.Name}; placeholder footprint.":map.HasSourceLighting?$"Map: {map.Name} · loaded scene with recovered lighting and materials.":$"Map: {map.Name} · loaded scene (base colour, flat shading)."):$"Map: {replay.MapName} · loaded scene.";
 string SceneLabel=>gpu.SourceScene.SourceMap is { } map?map.Name+(map.Flat?" flat map":map.Placeholder?" placeholder footprint":" scene"):replay.MapName+" scene";
 internal void SetFreePoseForChecks(CameraPose pose)=>MoveFree(pose);
 internal string StatusTextForChecks=>status.Text;
 // The exact frame a Shot work-area render draws at t (free camera, no player weapon layer).
 internal ReplayFrame FrameAtForChecks(long t)=>ShotFrame(t,editor.PathPose(t,freePose)??freePose,editor.Active);
 internal SequencerTimeline Timeline=>seq;internal PlayersList PlayerRows=>strip;internal RenderProgressOverlay ProgressOverlay=>progressOverlay;internal bool PanelsHidden=>uiHidden;internal string? LastRenderPath {get;private set;}
 internal bool CleanPlaybackActive=>cleanView;internal bool AutoHideOverlays=>autoHideOverlays;internal bool CampathsDrawn=>gpu.ShowCampaths;internal bool GizmoShown=>objectGizmo is {Visibility:Visibility.Visible};internal bool ModeChipShown=>!uiHidden&&!hintClean;internal MenuItem? CleanPlaybackMenuItem=>cleanPlaybackItem;internal double ToastOpacity=>toast.Opacity;internal void ToastForChecks(string text)=>Toast(text);internal void SetSpeedForChecks(double v)=>SetSpeed(v);internal CheckBox CleanPlaybackBox=>cleanPlaybackBox;internal CheckBox ShowCampathsBox=>showCampaths;internal CheckBox ShowTagsBox=>showTags;
 internal bool CrosshairShown=>crosshair.Visibility==Visibility.Visible;internal bool GameHudShown=>gameHud.Visibility==Visibility.Visible;internal (int X,int Y)? CrosshairOffset=>crosshair.LastOffset;internal (int Width,int Height) CrosshairDevicePixels=>crosshair.DevicePixels;internal string ModeChipText=>modeChip.Text;internal string SmoothReadoutText=>smoothReadout.Text;internal int TagsShown=>tags.Visibility==Visibility.Visible?tags.VisibleTags.Count:0;internal string BannerText=>banner.Visibility==Visibility.Visible?povBanner.Text:"";
 // The renderer reports its own failure; a check that only waited for frames would hide it.
 internal void RequireGpu(){if(GpuFailure is { } error)throw new InvalidOperationException("The viewport stopped: "+error.Message,error);if(gpu.RenderCallbacks<2)throw new TimeoutException($"The viewport drew {gpu.RenderCallbacks} frames. {status.Text}");}
 internal string ReplayInfoText=>replayInfo.Text;internal int SelectedKeyIndex=>selectedKeyId is null?-1:editor.Active.Keys.FindIndex(k=>k.Id==selectedKeyId);internal Panel KeyRowsForChecks=>keyRows;internal int UndoStepsForChecks=>undoOrder.Count;internal double LensValueForChecks=>lens.Value;internal Exception? GpuFailure {get;private set;}
 internal bool ReturnToStart {get;private set;}internal string? OpenNext {get;private set;}
 Brush Res(string key,byte r,byte g,byte b)=>TryFindResource(key) as Brush??new SolidColorBrush(Color.FromRgb(r,g,b));
 static TextBlock Glyph(string glyph,double size=13)=>new(){Text=glyph,FontFamily=new("Segoe MDL2 Assets"),FontSize=size,VerticalAlignment=VerticalAlignment.Center};
 static StackPanel IconLabel(string glyph,string label,Brush? brush=null){var i=Glyph(glyph);if(brush is not null)i.Foreground=brush;return new StackPanel{Orientation=Orientation.Horizontal,Children={i,new TextBlock{Text=label,Margin=new(6,0,0,0),VerticalAlignment=VerticalAlignment.Center}}};}
 static string Clock(long ms)=>TimelineInk.Clock(ms);
 static string Plural(int n,string one)=>$"{n} {one}{(n==1?"":"s")}";
 readonly Border windowFrame=new();readonly TextBlock titleBarProject=new(){FontSize=11.5,VerticalAlignment=VerticalAlignment.Center,HorizontalAlignment=HorizontalAlignment.Center,TextTrimming=TextTrimming.CharacterEllipsis,IsHitTestVisible=false},studioMaxGlyph=new(){Text="\uE922",FontFamily=new("Segoe MDL2 Assets"),FontSize=10,VerticalAlignment=VerticalAlignment.Center,HorizontalAlignment=HorizontalAlignment.Center};
 internal static void DarkTitle(Window w)=>w.SourceInitialized+=(s,e)=>{try{var on=1;_=DwmSetWindowAttribute(new WindowInteropHelper(w).Handle,20,ref on,sizeof(int));}catch(Exception){}};
 void ApplyStudioChrome()
 {
  WindowStyle=WindowStyle.None;ResizeMode=ResizeMode.CanResize;
  System.Windows.Shell.WindowChrome.SetWindowChrome(this,new System.Windows.Shell.WindowChrome{CaptionHeight=36,ResizeBorderThickness=new(6),GlassFrameThickness=new(0,0,0,1),CornerRadius=new(0),UseAeroCaptionButtons=false});
  SourceInitialized+=(_,_)=>
  {
   var handle=new WindowInteropHelper(this).Handle;int dark=1,round=2,border=0x00383838;
   try{DwmSetWindowAttribute(handle,20,ref dark,4);DwmSetWindowAttribute(handle,33,ref round,4);DwmSetWindowAttribute(handle,34,ref border,4);}catch(Exception){}
  };
  void SyncWindowChromeState()
  {
   var max=WindowState==WindowState.Maximized;
   windowFrame.Margin=max?LoaderWindow.MaximizedInset(VisualTreeHelper.GetDpi(this).DpiScaleX):new Thickness(0);
   studioMaxGlyph.Text=max?"\uE923":"\uE922";
  }
  StateChanged+=(_,_)=>SyncWindowChromeState();
  DpiChanged+=(_,_)=>SyncWindowChromeState();
  Loaded+=(_,_)=>SyncWindowChromeState();
 }
 FrameworkElement StudioTitleBar()
 {
  var bar=new Grid{Height=36,Background=LoaderTheme.HeaderB};
  bar.ColumnDefinitions.Add(new(){Width=GridLength.Auto});
  bar.ColumnDefinitions.Add(new(){Width=new GridLength(1,GridUnitType.Star)});
  bar.ColumnDefinitions.Add(new(){Width=GridLength.Auto});
  var leftGroup=new StackPanel{Orientation=Orientation.Horizontal,VerticalAlignment=VerticalAlignment.Center,Margin=new(12,0,0,0)};
  var brand=new TextBlock{Text="Valorant Director",FontSize=12,FontWeight=FontWeights.SemiBold,Foreground=LoaderTheme.TextB,VerticalAlignment=VerticalAlignment.Center,Margin=new(0,0,14,0)};
  leftGroup.Children.Add(brand);
  System.Windows.Shell.WindowChrome.SetIsHitTestVisibleInChrome(menu,true);
  menu.Margin=new(0);
  leftGroup.Children.Add(menu);
  bar.Children.Add(leftGroup);

  titleBarProject.Foreground=LoaderTheme.MutedB;
  titleBarProject.Margin=new(16,0,16,0);
  Grid.SetColumn(titleBarProject,1);
  bar.Children.Add(titleBarProject);

  Pressable ChromeBtn(TextBlock glyph,Action click,bool close,string name)
  {
   var bg=LoaderTheme.Live(LoaderTheme.Ink,0);
   var fg=LoaderTheme.Live(LoaderTheme.Muted);
   glyph.Foreground=fg;glyph.HorizontalAlignment=HorizontalAlignment.Center;
   var p=new Pressable{Name=name,Width=46,Height=35,VerticalAlignment=VerticalAlignment.Top,Background=bg,Child=glyph,Cursor=Cursors.Arrow,Focusable=false};
   System.Windows.Shell.WindowChrome.SetIsHitTestVisibleInChrome(p,true);
   p.Restyle=s=>{bg.Color=s.Down?(close?LoaderTheme.Rgb(0x9E2318):LoaderTheme.Rgb(LoaderTheme.Raised)):s.Hot?(close?LoaderTheme.Rgb(0xC42B1C):LoaderTheme.Rgb(LoaderTheme.RaisedHi)):LoaderTheme.Rgb(LoaderTheme.Ink,0);fg.Color=s.Hot?LoaderTheme.Rgb(close?LoaderTheme.White:LoaderTheme.Text):LoaderTheme.Rgb(LoaderTheme.Muted);};
   p.Click+=click;
   return p;
  }
  var minGlyph=new TextBlock{Text="\uE921",FontFamily=new("Segoe MDL2 Assets"),FontSize=10,VerticalAlignment=VerticalAlignment.Center};
  var closeGlyph=new TextBlock{Text="\uE8BB",FontFamily=new("Segoe MDL2 Assets"),FontSize=10,VerticalAlignment=VerticalAlignment.Center};
  var buttons=new StackPanel{Orientation=Orientation.Horizontal};
  buttons.Children.Add(ChromeBtn(minGlyph,()=>WindowState=WindowState.Minimized,false,"StudioMinimize"));
  buttons.Children.Add(ChromeBtn(studioMaxGlyph,()=>WindowState=WindowState==WindowState.Maximized?WindowState.Normal:WindowState.Maximized,false,"StudioMaximize"));
  buttons.Children.Add(ChromeBtn(closeGlyph,Close,true,"StudioClose"));
  Grid.SetColumn(buttons,2);
  bar.Children.Add(buttons);
  var divider=new System.Windows.Shapes.Rectangle{Height=1,Fill=LoaderTheme.DividerB,VerticalAlignment=VerticalAlignment.Bottom,IsHitTestVisible=false};
  Grid.SetColumnSpan(divider,3);
  bar.Children.Add(divider);
  return bar;
 }
 internal StudioWindow(ReplayClip clip,MatchData match,GltfScene scene,CineProjectStore store,CineProjectSession? session,CineProject project)
 {
  this.clip=clip;this.match=match;this.store=store;this.session=session;this.project=project;UseScreenFolder();smooth=new SmoothView(match,clip);feel=new PovFeel(match,smooth);nativeAudioPreview=new(Dispatcher,NativeAudioPreviewCoordinator.CacheRoot(AppContext.BaseDirectory));LoadNativeAudio();GpuWorldRenderer.PovViewFilter=f=>Present(f,f.Player,out _,out _);ApplyStudioChrome();
  Title="Valorant Director";Width=1600;Height=930;MinWidth=1100;MinHeight=700;Background=Res("Base",21,21,21);
  movementKeys=new(KeyValues,SetKeyValues);composition=new(KeyValues,SetKeyValues);BuildLookShader();sceneEnvironment=new SceneEnvironmentPanel(ShownPose,KeyValues,SetKeyValues);editor=NewEditor();moments=MatchMoments.For(match);ApplyProject(project,false);
  var muted=Res("Muted",140,140,140);
  var root=new Grid();windowFrame.Background=Res("Base",21,21,21);windowFrame.Child=root;Content=windowFrame;
  foreach(var h in new[]{GridLength.Auto,GridLength.Auto,new GridLength(1,GridUnitType.Star),new GridLength(4)})root.RowDefinitions.Add(new(){Height=h});
  timelineRow=new RowDefinition{Height=new GridLength(TimelineRest),MinHeight=TimelineRest};root.RowDefinitions.Add(timelineRow);root.RowDefinitions.Add(new(){Height=GridLength.Auto});root.SizeChanged+=(s,e)=>UpdateTimelineBounds();
  // ---- menu
  menu=new Menu{Padding=new(0,2,0,2),VerticalAlignment=VerticalAlignment.Center,Background=Brushes.Transparent,Margin=new(0,0,10,0)};
  MenuItem Item(string header,string gesture,Action action){var m=new MenuItem{Header=header,InputGestureText=gesture};m.Click+=(s,e)=>{CrashReporter.Note("Menu: "+header);Act(action);};return m;}
  MenuItem Top(string header,params object[] items){var m=new MenuItem{Header=header};foreach(var i in items)m.Items.Add(i);menu.Items.Add(m);return m;}
  string G(KeyAction a)=>Keybinds.Describe(a);
  var recent=new MenuItem{Header="Open recent"};recent.Items.Add(new MenuItem{Header="(loading…)",IsEnabled=false});recent.SubmenuOpened+=async(s,e)=>{if(e.OriginalSource!=recent)return;await FillRecentAsync(recent);};
  var earlier=new MenuItem{Header="Earlier versions"};earlier.Items.Add(new MenuItem{Header="(loading…)",IsEnabled=false});earlier.SubmenuOpened+=(s,e)=>{if(e.OriginalSource==earlier)FillVersions(earlier);};
  // Save and Save As skip Act: they stay usable while a render runs (RenderLock).
  MenuItem SaveCommand(string header,string gesture,Func<bool> action){var m=new MenuItem{Header=header,InputGestureText=gesture};m.Click+=(s,e)=>{try{action();}catch(Exception error){status.Text="Project not saved: "+error.Message;status.ToolTip=error.ToString();}};return m;}
  var saveItem=SaveCommand("Save project","Ctrl+S",()=>SaveProject());var saveAsItem=SaveCommand("Save project as…","",()=>SaveProjectAs());
  // Without val-sim this would only close the project.
  var playHere=Item("Play yourself from here","",PlayFromHere);if(PlayYourself.FindPlayer() is null){playHere.IsEnabled=false;playHere.InputGestureText=PlayYourself.Released?"Needs val-sim":"Soon";}
  Top("File",Item("New project…","",NewProject),Item("Open…","",OpenProject),recent,new Separator(),saveItem,saveAsItem,earlier,new Separator(),playHere,new Separator(),
   Item("Import camera (.mvmshot.json)…","",ImportShot),Item("Attach audio recording (.wav)…","",AttachAudio),Item("Remove audio recording","",()=>SetAudioTrackForChecks(null)),NativeAudioMenuItem(),new Separator(),Item("Close project (start screen)","",CloseToStart),Item("Exit","Alt+F4",Close));
  Top("Edit",Item("Undo","Ctrl+Z",UndoAny),Item("Redo","Ctrl+Y",RedoAny),new Separator(),Item("Add / update key at playhead",G(KeyAction.AddKey),AddKey),Item("Delete key",G(KeyAction.DeleteKey),DeleteKey),Item("Replace selected key with current view",G(KeyAction.ReplaceKey),ReplaceSelectedKey),Item("Apply selected key's view here",G(KeyAction.ApplyKeyView),ApplySelectedKeyView),Item("Copy selected keys","Ctrl+C",CopyCameraKeys),Item("Paste keys at playhead","Ctrl+V",PasteCameraKeys),
   Item("Previous key",G(KeyAction.PreviousKey),()=>JumpKey(-1)),Item("Next key",G(KeyAction.NextKey),()=>JumpKey(1)),new Separator(),Item("New camera","",NewCamera),Item("Duplicate camera","",()=>editor.Duplicate()),Item("Rename camera…","",RenameCampath),Item("Delete camera","",()=>editor.DeleteActive()),
   new Separator(),Item("Key animated scene properties",G(KeyAction.KeyScene),KeyAllScene),Item("Remove all scene keys","",()=>{if(sceneKeys.Tracks.Count>0&&(NativePlacement.Offscreen||MessageBox.Show(this,$"Stop animating every Scene and Look property? This removes {sceneKeys.KeyCount} keys. Undo restores them.","Remove all scene keys",MessageBoxButton.OKCancel,MessageBoxImage.Question)==MessageBoxResult.OK))sceneKeys.RemoveAll();}),
   new Separator(),Item("Controls & keybinds…","F1",ShowKeybinds));
  Top("View",Item("Player view","",()=>SetTab(1)),Item("Camera","",()=>SetTab(0)),Item("Free camera from this player's view","",TakeOverFromPlayer),Item("Camera graph",G(KeyAction.ToggleGraph),ToggleGraph),Item("Level view",G(KeyAction.LevelView),LevelLiveView),new Separator(),Item("Fly mode / hide panels","Tab",ToggleUi),CleanPlaybackMenu(),Item("Fit timeline to this round","F",FitRound),Item("Fit whole match","",FitFull),Item("Show every player's row","",()=>seq.PlayersExpanded=!seq.PlayersExpanded),Item("Show POV coverage","",()=>seq.CoverageVisible=!seq.CoverageVisible),Item("Show match events","",()=>seq.AllKillsVisible=!seq.AllKillsVisible),Item("Show moments","",()=>seq.MomentsVisible=!seq.MomentsVisible),new Separator(),Item("Cameras and players panel","",ToggleOutliner),Item("Settings panel","",ToggleSettings),layoutsMenu);
  layoutsMenu.SubmenuOpened+=(s,e)=>{if(e.OriginalSource==layoutsMenu)FillLayouts();};
   var screens=new MenuItem{Header="Add screen"};foreach(var (label,model) in new[]{("CRT TV",ScreenSettings.Crt),("Flat screen",ScreenSettings.Flat),("Floating panel",ScreenSettings.Panel)})screens.Items.Add(Item(label,"",()=>{properties.Select("objects");objectPanel?.AddScreen(model);}));
   screens.Items.Add(Item("Screen from your model (.glb)…","",()=>{properties.Select("objects");objectPanel?.AddCustomScreenFromMenu();}));
   Top("Scene",Item("Add spotlight","",()=>{properties.Select("objects");objectPanel?.Add("spot");}),Item("Add downward spotlight","",()=>{properties.Select("objects");objectPanel?.AddDownwardSpotlight();}),screens,Item("Add actor","",()=>{properties.Select("objects");objectPanel?.AddActor();}),Item("Actor animations…","",OpenAnimations),new Separator(),Item("Paint tool",G(KeyAction.PaintTool),TogglePaintTool),Item("New spray group","",()=>{properties.Select("objects");objectPanel?.NewPaintGroup();}),Item("Image spray…","",()=>{properties.Select("objects");if(tab!=0)SetTab(0);objectPanel?.ChooseBrushImage();}),new Separator(),Item("Scene objects","",()=>{properties.Select("objects");objectPanel?.OpenEditor();}));
  var loopItem=new MenuItem{Header="Loop playback",InputGestureText=G(KeyAction.ToggleLoop),IsCheckable=true};loopItem.Click+=(s,e)=>Act(seq.ToggleLoop);
  var timelineMenu=Top("Timeline",Item("Play / pause",G(KeyAction.PlayPause),TogglePlay),new Separator(),
   Item("Previous frame",G(KeyAction.PreviousFrame),()=>StepFrame(-1)),Item("Next frame",G(KeyAction.NextFrame),()=>StepFrame(1)),Item("Previous recorded sample",G(KeyAction.PreviousSample),()=>StepSample(-1)),Item("Next recorded sample",G(KeyAction.NextSample),()=>StepSample(1)),new Separator(),loopItem,Item("Loop in at playhead",G(KeyAction.SetLoopIn),()=>seq.SetLoopIn(time)),Item("Loop out at playhead",G(KeyAction.SetLoopOut),()=>seq.SetLoopOut(time)),
   Item("Loop to work area","",seq.LoopToWorkArea),Item("Work area to loop","",WorkAreaToLoop),Item("Clear loop","",seq.ClearLoop),new Separator(),
   Item("Previous kill (selected player)",G(KeyAction.PreviousKill),()=>StepEvent(true,-1)),Item("Next kill (selected player)",G(KeyAction.NextKill),()=>StepEvent(true,1)),Item("Previous match event",G(KeyAction.PreviousEvent),()=>StepEvent(false,-1)),Item("Next match event",G(KeyAction.NextEvent),()=>StepEvent(false,1)),new Separator(),
   Item("Work area start at playhead",G(KeyAction.SetWorkAreaStart),()=>seq.SetWorkAreaStart(time)),Item("Work area end at playhead",G(KeyAction.SetWorkAreaEnd),()=>seq.SetWorkAreaEnd(time)),Item("Work area: whole replay","",seq.ResetWorkArea),new Separator(),SlowKillsMenu());
  timelineMenu.SubmenuOpened+=(s,e)=>loopItem.IsChecked=seq.LoopEnabled;
  renderMenu=Top("Render",Item("Render…","F12",()=>RenderAsync().Forget(this)),Item("Render current frame (last settings)","Ctrl+F12",()=>RenderStillAsync().Forget(this)),Item("Render clips…","",()=>RenderClipsAsync().Forget(this)),Item("Photographic still…","",()=>RenderPhotographicStillAsync().Forget(this)),renderMenuLine=new Separator());renderMenu.SubmenuOpened+=(s,e)=>{if(e.OriginalSource==renderMenu)FillRenderMenu();};FillRenderMenu();
  Top("Help",Item(FindCommandLabel,G(KeyAction.FindCommand),FindCommand),Item("Controls & keybinds","F1",ShowKeybinds),Item("What this match shows","",()=>MatchGapsWindow.Open(this)),Item("Replay info and limits","I",ShowInfo),new Separator(),
   Item("Copy diagnostic details","",CopyDiagnosticDetails),Item("Open logs folder","",OpenLogsFolder),Item("Report a bug…","",ReportBug),new Separator(),Item("About Valorant Director","",ShowAbout));
  // ---- custom dark title bar (Row 0) + compact studio action bar (Row 1)
  var titleBar=StudioTitleBar();Grid.SetRow(titleBar,0);root.Children.Add(titleBar);
  var toolbar=new DockPanel{Background=Res("Panel",28,28,28),LastChildFill=false};var toolbarBorder=new Border{Child=toolbar,BorderBrush=Res("Divider",10,10,10),BorderThickness=new(0,0,0,1),Padding=new(8,4,8,4)};
  // In the bar at the bottom: what this match lacks. A scene without a match has nothing to say.
  if(replay.SourceMap is null){MatchGaps.Collect(match);MatchGaps.Set(MatchGaps.GunSounds,MatchGaps.ForGuns(gunSounds,gunSoundText));MatchGaps.Set(MatchGaps.EffectSounds,MatchGaps.ForEffectSounds(nativeAudioSession));MatchGaps.Set(MatchGaps.Sounds,MatchGaps.ForOtherSounds(replay,nativeAudioSession));}gapsLine=new(this,true);Grid.SetRow(toolbarBorder,1);root.Children.Add(toolbarBorder);
  var left=new StackPanel{Orientation=Orientation.Horizontal};DockPanel.SetDock(left,Dock.Left);toolbar.Children.Add(left);var right=new StackPanel{Orientation=Orientation.Horizontal};DockPanel.SetDock(right,Dock.Right);toolbar.Children.Add(right);
  Button Tool(object content,string tip,Action action,string? style="Tool"){var b=new Button{Content=content,ToolTip=tip,Margin=new(2,0,0,0),Focusable=false};if(style is not null)b.Style=TryFindResource(style) as Style;b.Click+=(s,e)=>Act(action);return b;}
  undoButton=Tool(Glyph("\uE7A7",12),"Undo (Ctrl+Z)",UndoAny);undoButton.Name="ToolbarUndo";right.Children.Add(undoButton);redoButton=Tool(Glyph("\uE7A6",12),"Redo (Ctrl+Y)",RedoAny);redoButton.Name="ToolbarRedo";redoButton.Margin=new(0,0,10,0);right.Children.Add(redoButton);
  leftPanelButton=Tool(Glyph("\uE90C"),"Cameras and players panel",ToggleOutliner);leftPanelButton.Name="ToggleLeftPanel";right.Children.Add(leftPanelButton);rightPanelButton=Tool(Glyph("\uE90D"),"Settings panel",ToggleSettings);rightPanelButton.Name="ToggleRightPanel";rightPanelButton.Margin=new(0,0,10,0);right.Children.Add(rightPanelButton);
  foreach(var choice in ViewportDisplayModes.Choices)shading.Add(choice.Label,choice.Detail,"Shading"+choice.Mode);
  shading.SelectionChanged+=i=>{if(!updating)Act(()=>SetViewportMode(ViewportDisplayModes.Choices[i].Mode));};
  shading.Height=28;shading.VerticalAlignment=VerticalAlignment.Center;shading.Margin=new(0,0,8,0);right.Children.Add(shading);SyncShading();
  renderButton=Tool(IconLabel("\uE714","Render…",Brushes.White),"Render a still or video (F12)",()=>RenderAsync().Forget(this),"Primary");renderButton.Height=28;renderButton.Padding=new(14,0,14,0);right.Children.Add(renderButton);
  // The middle of the bar: find anything, play the camera.
  var find=new Button{Name="ToolbarFind",Focusable=false,Height=28,Margin=new(0,0,10,0),Padding=new(9,0,7,0),HorizontalContentAlignment=HorizontalAlignment.Stretch,HorizontalAlignment=HorizontalAlignment.Center,ToolTip="Find any command, setting, player, round or camera"};
  var findRow=new DockPanel();var findKeys=new TextBlock{Text=G(KeyAction.FindCommand),FontSize=10.5,Foreground=Res("Muted",140,140,140),VerticalAlignment=VerticalAlignment.Center};DockPanel.SetDock(findKeys,Dock.Right);findRow.Children.Add(findKeys);var findGlass=Glyph("\uE721");findGlass.FontSize=11;findRow.Children.Add(findGlass);var findWord=new TextBlock{Text="Search",FontSize=11.5,Foreground=Res("Muted",140,140,140),VerticalAlignment=VerticalAlignment.Center,Margin=new(7,0,0,0)};findRow.Children.Add(findWord);find.Content=findRow;find.Click+=(s,e)=>Act(FindCommand);
  cinematicButton=Tool(IconLabel("\uE768","Play camera",Res("Play",76,194,90)),"Play the active camera from its first key ("+G(KeyAction.PlayPath)+"); "+G(KeyAction.Stop)+" stops and gives the free camera back. Needs two keys.",PlayCinematic,null);cinematicButton.Name="PlayCinematic";cinematicButton.Height=28;cinematicButton.Margin=new(0);ToolTipService.SetShowOnDisabled(cinematicButton,true);
  var middle=new StackPanel{Orientation=Orientation.Horizontal,HorizontalAlignment=HorizontalAlignment.Center,Margin=new(12,0,12,0),Children={find,cinematicButton}};toolbar.LastChildFill=true;toolbar.Children.Add(middle);
  void FitToolbar(){var wide=toolbar.ActualWidth>=1340;var word=toolbar.ActualWidth>=1180;find.Width=wide?220:word?120:36;findRow.Width=word?find.Width-20:double.NaN;findWord.Visibility=word?Visibility.Visible:Visibility.Collapsed;findKeys.Visibility=wide?Visibility.Visible:Visibility.Collapsed;}toolbar.SizeChanged+=(s,e)=>FitToolbar();FitToolbar();
  // ---- main: outliner | viewport | properties
  var main=new Grid();Grid.SetRow(main,2);root.Children.Add(main);
  leftColumn=new ColumnDefinition{Width=new GridLength(LeftWidth),MinWidth=StudioLayout.MinLeft};rightColumn=new ColumnDefinition{Width=new GridLength(RightWidth),MinWidth=StudioLayout.MinRight};
  main.ColumnDefinitions.Add(leftColumn);main.ColumnDefinitions.Add(new(){Width=new GridLength(4)});main.ColumnDefinitions.Add(new(){Width=new GridLength(1,GridUnitType.Star)});main.ColumnDefinitions.Add(new(){Width=new GridLength(4)});main.ColumnDefinitions.Add(rightColumn);
  var ls=new GridSplitter{HorizontalAlignment=HorizontalAlignment.Stretch,ResizeBehavior=GridResizeBehavior.PreviousAndNext,Background=Res("Divider",10,10,10),Focusable=false};Grid.SetColumn(ls,1);main.Children.Add(ls);var rs=new GridSplitter{HorizontalAlignment=HorizontalAlignment.Stretch,ResizeBehavior=GridResizeBehavior.PreviousAndNext,Background=Res("Divider",10,10,10),Focusable=false};Grid.SetColumn(rs,3);main.Children.Add(rs);
  // outliner, from the top: the cameras, the keys of the active one, the players, the scene objects. It scrolls as a whole; the moments stay at its foot.
  // Keep shot editing prominent; optional match moments stay collapsed until requested.
  var outliner=new Grid{Name="Outliner",Background=Res("Panel",28,28,28)};var leftPanel=new Border{Child=outliner};Grid.SetColumn(leftPanel,0);main.Children.Add(leftPanel);
  outliner.RowDefinitions.Add(new());outliner.RowDefinitions.Add(new(){Height=GridLength.Auto});var parts=new StackPanel();outliner.Children.Add(new ScrollViewer{Name="OutlinerScroller",Content=parts,VerticalScrollBarVisibility=ScrollBarVisibility.Auto,HorizontalScrollBarVisibility=ScrollBarVisibility.Disabled,Focusable=false});
  void Place(SidePart part){parts.Children.Add(part.Header);parts.Children.Add(part.Body);}
  playersPart=new("PlayersPart","Players",strip,()=>strip.SelectedName,StudioChrome.Icon("\uE76B","Previous player",()=>Act(()=>strip.Cycle(-1)),"PreviousPlayer"),StudioChrome.Icon("\uE76C","Next player",()=>Act(()=>strip.Cycle(1)),"NextPlayer"));
  var campathMenu=new ContextMenu();void MenuEntry(string header,Action action){var m=new MenuItem{Header=header};m.Click+=(s,e)=>Act(action);campathMenu.Items.Add(m);}
  MenuEntry("New camera",NewCamera);MenuEntry("Duplicate",()=>editor.Duplicate());MenuEntry("Rename…",RenameCampath);MenuEntry("Delete",()=>editor.DeleteActive());
  var retime=AddRetimeEntries(campathMenu);void SyncRetime(){foreach(var r in retime)r.IsEnabled=editor.Active.Keys.Count>=2;}campathMenu.Opened+=(s,e)=>SyncRetime();
  Button? more=null;more=StudioChrome.Icon("\uE712","Camera options",()=>{SyncRetime();ShowMenu(campathMenu,more);},"CampathOptions");
  campathsPart=new("CampathsPart","Cameras",CameraList(),()=>tab==1?"Player view":editor.Active.Name,StudioChrome.Icon("\uE710","New camera",()=>Act(NewCamera),"NewCampath"),more);Place(campathsPart);
   Button? addObject=null;addObject=StudioChrome.Icon("\uE710","Add scene object",()=>ObjectAddMenu(addObject!).IsOpen=true,"SceneObjectAdd");
   objectsPart=new("ObjectsPart","Objects",objectList,()=>$"{objectList.Items.Count}",addObject);objectsOutliner=new StackPanel();objectsOutliner.Children.Add(objectsPart.Header);objectsOutliner.Children.Add(objectsPart.Body);
  var addKeyIcon=StudioChrome.Icon("\uE710","Add or update a key at the playhead ("+G(KeyAction.AddKey)+"); playback keeps running",()=>Act(AddKey),"AddKeyHere");addKeyIcon.Foreground=Res("Key",240,163,48);
  UIElement[] keyTools=[addKeyIcon,StudioChrome.Icon("\uE74D","Delete key ("+G(KeyAction.DeleteKey)+")",()=>Act(DeleteKey))];
  var keyPanel=new StackPanel{Margin=new(12,4,8,6)};
  interp.ItemsSource=new[]{"Spline (legacy)","Linear","Ease in / out","Cinematic (smooth)"};interp.Focusable=false;interp.Margin=new(0);interp.SelectionChanged+=(s,e)=>{if(!updating&&interp.SelectedIndex>=0)Act(()=>editor.SetInterpolation(interp.SelectedIndex switch{1=>CameraInterpolation.Linear,2=>CameraInterpolation.EaseInOut,3=>CameraInterpolation.Cinematic,_=>CameraInterpolation.Spline}));};
  keyHeader.FontSize=11;keyHeader.TextWrapping=TextWrapping.Wrap;keyHeader.Foreground=muted;keyHeader.Margin=new(0,2,0,2);keyPanel.Children.Add(keyHeader);keyPanel.Children.Add(keyRows);
  // A long list of keys scrolls by itself, so that the players stay near; a short one leaves the wheel to the whole panel.
  var keysScroller=new ScrollViewer{Content=keyPanel,MaxHeight=240,VerticalScrollBarVisibility=ScrollBarVisibility.Auto,HorizontalScrollBarVisibility=ScrollBarVisibility.Disabled,Focusable=false};keysScroller.PreviewMouseWheel+=(s,e)=>{if(keysScroller.ScrollableHeight>0)return;e.Handled=true;parts.RaiseEvent(new MouseWheelEventArgs(e.MouseDevice,e.Timestamp,e.Delta){RoutedEvent=UIElement.MouseWheelEvent});};
  keysPart=new("KeysPart","Camera keys",keysScroller,()=>Plural(editor.Active.Keys.Count,"key"),keyTools);Place(keysPart);Place(playersPart);parts.Children.Add(objectsOutliner);
  momentsPanel.Height=220;momentsSection=new Expander{Name="MomentsSection",Header="Moments",IsExpanded=false,Content=momentsPanel,Focusable=false};Grid.SetRow(momentsSection,1);outliner.Children.Add(momentsSection);
  viewportHost=new Grid{Background=new SolidColorBrush(Color.FromRgb(8,8,8)),ClipToBounds=true};Grid.SetColumn(viewportHost,2);main.Children.Add(viewportHost);
  viewport=new Grid{HorizontalAlignment=HorizontalAlignment.Center,VerticalAlignment=VerticalAlignment.Center,ClipToBounds=true};viewportHost.Children.Add(viewport);
  gpu=new GpuReplayViewport(scene,authoredCamera:tab==0);gpu.UseMinimalChrome();gpu.Failed+=error=>{GpuFailure=error;status.Text="GPU preview stopped: "+LowMemory.Plain(error);status.ToolTip=error.ToString();};viewport.Children.Add(gpu);gpu.ViewportTraceProgress+=OnViewportTraceProgress;gpu.ViewportTraceFailed+=error=>{traceBadge.Visibility=Visibility.Collapsed;status.Text="Rendered view stopped: "+LowMemory.Plain(error);};
  meterTimer.Tick+=(s,e)=>composition.ShowMeteredExposure(RenderSettings.Composition.AutoExposure?gpu.LiveAutoExposureEv:null);meterTimer.Start();
  memoryTimer.Tick+=(s,e)=>{CheckMemory(false);if(!rendering)gpu.GiveBackTracer(MemoryWatchdog.Read());};if(MemoryWatchdog.Enabled(NativePlacement.Offscreen,MemoryWatchdog.ReaderForChecks is not null))memoryTimer.Start();
  CrashReporter.SetProject(this,CrashState);
  lookPreview=new LookPreviewController(gpu,()=>!playing&&!rendering&&!looking&&!flyMode&&!flying,(m,b)=>{});composition.SettingsChanged+=OnCompositionChanged;sceneEnvironment.SettingsChanged+=OnSceneEnvironmentChanged;
  string? PresetName(string title,string value)=>Prompt(title,"Preset name",value,title.StartsWith("Rename",StringComparison.Ordinal)?"Rename":"Save");bool PresetSure(string message)=>NativePlacement.Offscreen||MessageBox.Show(this,message,"Valorant Director",MessageBoxButton.OKCancel,MessageBoxImage.Question)==MessageBoxResult.OK;
   composition.PresetPrompt=PresetName;composition.PresetConfirm=PresetSure;sceneEnvironment.PresetPrompt=PresetName;sceneEnvironment.PresetConfirm=PresetSure;composition.Message+=Note;sceneEnvironment.Message+=Note;composition.FocusAidChanged+=OnFocusAidChanged;composition.FocusSelectedPlayerRequested+=FocusSelectedPlayer;
   // Presets use the same baseline transaction as every other sidebar edit.
   composition.CanFocusGun=()=>tab==1&&Current?.FirstPersonWeapon==true&&gpu.ViewmodelContent is not null&&!rendering;composition.FocusGunRequested+=()=>FocusGunAsync().Forget(this);
  tags.IsHitTestVisible=false;viewport.Children.Add(tags);crosshair.IsHitTestVisible=false;viewport.Children.Add(crosshair);gameHud.IsHitTestVisible=false;gameHud.Visibility=Visibility.Collapsed;viewport.Children.Add(gameHud);BuildTitlesOverlay();viewport.Children.Add(pivotMarker);
  viewportTip.FontSize=11.5;viewportTip.Foreground=new SolidColorBrush(Color.FromArgb(220,220,220,220));viewportTip.Margin=new(14,0,0,0);
  hint=new Border{Background=new SolidColorBrush(Color.FromArgb(150,0,0,0)),CornerRadius=new(3),Padding=new(8,4,8,4),Margin=new(8),HorizontalAlignment=HorizontalAlignment.Left,VerticalAlignment=VerticalAlignment.Top,IsHitTestVisible=false,Child=new StackPanel{Orientation=Orientation.Horizontal,Children={chipName,chipLine,viewportTip}}};viewport.Children.Add(hint);
  traceChip.Foreground=Brushes.White;traceChip.FontSize=11;traceBadge=new Border{Background=new SolidColorBrush(Color.FromArgb(150,0,0,0)),CornerRadius=new(3),Padding=new(8,4,8,4),Margin=new(8),HorizontalAlignment=HorizontalAlignment.Right,VerticalAlignment=VerticalAlignment.Top,IsHitTestVisible=false,Child=traceChip,Visibility=Visibility.Collapsed};viewport.Children.Add(traceBadge);
  povBanner.Foreground=Brushes.White;povBanner.FontSize=13;povBanner.TextWrapping=TextWrapping.Wrap;povBanner.TextAlignment=TextAlignment.Center;
  banner=new Border{Background=new SolidColorBrush(Color.FromArgb(185,10,10,10)),CornerRadius=new(4),Padding=new(16,10,16,10),HorizontalAlignment=HorizontalAlignment.Center,VerticalAlignment=VerticalAlignment.Center,MaxWidth=560,IsHitTestVisible=false,Child=povBanner,Visibility=Visibility.Collapsed};viewport.Children.Add(banner);
  toastText.Foreground=Brushes.White;toastText.FontSize=15;toastText.FontWeight=FontWeights.SemiBold;toastText.TextWrapping=TextWrapping.Wrap;toastText.TextAlignment=TextAlignment.Center;toastText.MaxWidth=620;
  toast=new Border{Background=new SolidColorBrush(Color.FromArgb(200,14,112,224)),CornerRadius=new(4),Padding=new(14,7,14,7),Margin=new(0,0,0,24),HorizontalAlignment=HorizontalAlignment.Center,VerticalAlignment=VerticalAlignment.Bottom,IsHitTestVisible=false,Child=toastText,Opacity=0};viewport.Children.Add(toast);
  viewport.Children.Add(progressOverlay);progressOverlay.CancelRequested+=()=>{renderCts?.Cancel();gpu.CancelTrace();};progressOverlay.OpenFolderRequested+=()=>OpenFolder(LastRenderPath);
  viewportHost.SizeChanged+=(s,e)=>LayoutViewport();
  // properties: Camera | Scene | Look | Overlays
  var rightPanel=new Border{Child=properties,ClipToBounds=true};Grid.SetColumn(rightPanel,4);main.Children.Add(rightPanel);
  var cameraPage=new StackPanel{Name="CameraPage"};cameraPageRoot=cameraPage;cameraPage.Children.Add(cameraOwner);BuildPlayerView(cameraPage);
  movementPresetHost=new StackPanel{Name="MovementPresetHost",Margin=new(12,4,6,4)};
  movementPresets=new MovementPresetBar("MovementPreset",()=>new MovementPresetValues(SmoothSettings,FeelSettings),v=>Act(()=>ApplyMovementPreset(v)),PresetName,PresetSure);
  movementPresets.Message+=Note;Props.Wide(Props.Row(movementPresetHost,"Movement",movementPresets,"Player view smoothing, handheld motion, recoil, bob and sway. Weapon FOV, handedness and offsets stay as you set them."));cameraPage.Children.Add(movementPresetHost);effectsPanel.BlindsRow.Margin=new(12,0,6,4);cameraPage.Children.Add(effectsPanel.BlindsRow);
  var lensBody=Props.OpenSection(cameraPage,"Lens","CameraLensSection",()=>$"{18/Math.Tan(Math.Max(1,ShownCamera.Fov)*Math.PI/360):0} mm",()=>Act(()=>SetLens(DefaultCameraFov)),()=>Math.Abs((ShownCamera).Fov-DefaultCameraFov)>.01);Props.Row(lensBody,"Field of view",lens,"Horizontal field of view (mouse wheel in the viewport)");lens.ValueChanged+=v=>{if(!updating)Act(()=>SetLens(v));};
  frameShape.SelectionChanged+=(s,e)=>{if(!updating)Act(()=>SetFrameShape(frameShape.SelectedIndex));};Props.Row(lensBody,"Frame",frameShape,"Shape of the rendered picture. Other shapes keep the height of the 16:9 view.");
  var navigation=Props.OpenSection(cameraPage,"Flight","CameraNavigationSection");
  flySpeed.ValueChanged+=(s,e)=>{if(updating)return;Keybinds.FlySpeedCmS=Math.Exp(e.NewValue);SyncSpeedText();};flySpeed.Focusable=false;flySpeedText.FontSize=11.5;flySpeedText.IsHitTestVisible=false;flySpeedText.HorizontalAlignment=HorizontalAlignment.Center;flySpeedText.VerticalAlignment=VerticalAlignment.Center;Props.Row(navigation,"Fly speed",new Grid{Children={flySpeed,flySpeedText}},"How fast the Free camera flies ("+G(KeyAction.SpeedUp)+" / "+G(KeyAction.SpeedDown)+")");
  followSwitch=Props.AsSwitch(new CheckBox{Name="FollowCampath",Content="Follow keys",ToolTip="On: the picture follows this camera's keys at the playhead instead of your free camera ("+G(KeyAction.ResetToPath)+" turns it on, "+G(KeyAction.Stop)+" or flying turns it off)"});followSwitch.Click+=(s,e)=>Act(()=>SetFollow(!followPath));
  var path=Props.OpenSection(cameraPage,"Path","CameraPathSection");Props.Row(path,"Motion",interp,"How the camera moves between its keys; needs two keys");path.Children.Add(followSwitch);
  string Cm(double v)=>(v/100).ToString("0.0",System.Globalization.CultureInfo.InvariantCulture);
  var transform=Props.Section(cameraPage,"Position",false,"CameraTransformSection",()=>{var p=ShownCamera;return $"{Cm(p.X)}, {Cm(p.Y)}, {Cm(p.Z)} m · yaw {p.Yaw:0}°";});
  string[] axis=["X","Y","Z","Pitch","Yaw","Roll (tilt)"];
  for(var i=0;i<6;i++){var f=new TextBox{ToolTip=axis[i]+(i<3?" (cm)":" (degrees)")+" · Enter applies, Esc reverts"};poseFields[i]=f;f.KeyDown+=(s,e)=>{if(e.Key==Key.Enter){CommitPose();FocusViewport();UpdateReadouts();e.Handled=true;}else if(e.Key==Key.Escape){FocusViewport();UpdateReadouts();e.Handled=true;}};}
  Props.Triple(transform,"Place",poseFields[..3]);Props.Triple(transform,"Rotation",poseFields[3..]);
  Props.Buttons(transform,Props.Command("Level view","CameraLevelView",()=>Act(LevelLiveView),$"Roll 0° and the default {CineProject.DefaultFov:0.#}° lens on the live Free camera ({G(KeyAction.LevelView)}). No key or undo step."));
  // Smooth View (Player view): presentation smoothing of the recorded view angles plus the true-aim crosshair.
  var boneBody=Props.Section(cameraPage,"Attach to a player",false,"BoneCameraSection",()=>editor.Active.BoneAttachment?.Bone??"Off");
  boneCamera=new(BoneCameraTargets(),BoneNamesForTarget,a=>Act(()=>
  {
   if(a is not null&&!followPath)cinematicReturn=freePose;
   editor.SetBoneAttachment(a,editor.Active.BoneFallback??freePose);if(a is not null){followPath=true;if(tab!=0)SetTabCore(0);}Refresh();
  }));boneBody.Children.Add(boneCamera);
  if(boneBody.Parent is Expander boneSection)boneSection.Expanded+=(s,e)=>boneCamera.Initialize(sandboxFeed is not null?SelectedSandboxIndex:player,project.SelectedActorId);
  BuildLookAt(cameraPage);
  smoothToggle=new CheckBox{Name="SmoothViewEnabled",ToolTip="Player view and its renders: smooth the recorded view angles ("+G(KeyAction.ToggleSmoothView)+")"};smoothToggle.Checked+=(s,e)=>{if(!updating)Act(()=>EditSmooth(x=>x.Enabled=true));};smoothToggle.Unchecked+=(s,e)=>{if(!updating)Act(()=>EditSmooth(x=>x.Enabled=false));};
  var smoothBody=Props.Section(cameraPage,"Aim smoothing",false,"SmoothViewSection",()=>string.IsNullOrWhiteSpace(smoothReadout.Text)?"Off":smoothReadout.Text,
   ()=>Act(()=>EditSmooth(x=>{var d=SmoothViewSettings.Default;x.Tightness=d.Tightness;x.Stabilization=d.Stabilization;x.StrafeTilt=d.StrafeTiltDeg;x.TrueAimCrosshair=d.TrueAimCrosshair;})),()=>{var s=SmoothAt(time);return s with{Enabled=false}!=SmoothViewSettings.Default;},smoothToggle,movementKeys.Add("smooth.enabled",smoothToggle,_=>{}));
  Props.KeyRow(smoothBody,"Aim tightness",smoothTightness,movementKeys.Add("smooth.tightness",smoothTightness,m=>smoothTightness.KeyState=m),"How closely the view follows the recorded aim: low floats, high stays close to the recording");smoothTightness.ValueChanged+=v=>{if(!updating)Act(()=>EditSmooth(x=>x.Tightness=v/100,smoothTightness.DragGesture));};
  Props.KeyRow(smoothBody,"Stabilization",smoothMix,movementKeys.Add("smooth.stabilization",smoothMix,m=>smoothMix.KeyState=m),"Blend from the recorded view (0%) to the fully smoothed view (100%)");smoothMix.ValueChanged+=v=>{if(!updating)Act(()=>EditSmooth(x=>x.Stabilization=v/100,smoothMix.DragGesture));};
  Props.KeyRow(smoothBody,"Strafe tilt",smoothTilt,movementKeys.Add("smooth.strafeTilt",smoothTilt,m=>smoothTilt.KeyState=m),"Roll into recorded sideways movement, reached at full running speed (0 = off, negative leans away)");smoothTilt.ValueChanged+=v=>{if(!updating)Act(()=>EditSmooth(x=>x.StrafeTilt=Math.Round(v,2),smoothTilt.DragGesture));};
  foreach(var field in new[]{smoothTightness,smoothMix,smoothTilt})field.DragCancelled+=token=>{movementKeys.CancelGesture(token);SyncSmooth();Refresh();};
  smoothAim=Props.ToggleKey(smoothBody,"Crosshair on true aim","SmoothViewTrueAim",b=>movementKeys.Add("smooth.trueAim",b,_=>{}),v=>{if(!updating)Act(()=>EditSmooth(x=>x.TrueAimCrosshair=v));},"Draw the crosshair where the player aimed in the recording rather than at the centre of the smoothed view");
  smoothReadout.Name="SmoothViewReadout";smoothReadout.Visibility=Visibility.Collapsed;smoothBody.Children.Add(smoothReadout);
  // POV feel (Player view): Motion, Weapon and Viewmodel sections.
  feelPanel=new PovFeelPanel(cameraPage,()=>FeelAt(time),(change,message)=>Act(()=>EditFeel(change,message)),G(KeyAction.TogglePovFeel),movementKeys,(change,message,gesture)=>Act(()=>EditFeel(change,message,gesture)));feelPanel.PivotMarkerChanged+=()=>Refresh();
  skinPanel=new(()=>SelectedActor is null?player:0,()=>SelectedActor?.Name??match.Players[player].Label,()=>SelectedActor is {Actor:{ } actor}?actor.SkinOverrides:this.project.SkinOverrides,(weapon,key)=>Act(()=>ChooseSkin(weapon,key)),()=>Act(ResetPlayerSkins));skinPanel.LeaveSearch=FocusViewport;
  Props.PageReset(cameraPage,"Reset camera to default","CameraResetDefaults",()=>Act(ResetCameraDefaults),"Lens, aim smoothing, Motion, Weapon, Viewmodel and the flash switch back to their defaults, including their keys");
  properties.Add("camera","Camera",cameraPage,"Lens, movement, smoothing and POV feel");properties.Add("look","Look",composition,"Colour, depth of field, lens and finish");properties.Add("scene","World",sceneEnvironment,"Sun, sky, night, fog and weather");properties.Add("objects","Objects",objectsPage,"Lights, actors, screens, props and paint");properties.Add("skins","Skins",skinPanel,"Weapon and knife skins for the selected player or actor");
  var overlaysPage=new StackPanel{Name="OverlaysPage"};var overlayBody=Props.Section(overlaysPage,"Shown on the picture",true,"OverlaysSection",()=>string.Join(" · ",new[]{(showCampaths,"camera paths"),(showTags,"tags"),(showCrosshair,"crosshair"),(showGameHud,"game HUD")}.Where(o=>o.Item1.IsChecked==true).Select(o=>o.Item2).DefaultIfEmpty("none")));
  foreach(var box in new[]{showCampaths,showTags,showCrosshair,showGameHud}){Props.AsSwitch(box);overlayBody.Children.Add(box);if(box==showTags)box.ToolTip="Bodies follow recorded positions and equipment; body animation and attachments are inferred.";if(box==showCrosshair)box.ToolTip="VALORANT's default crosshair; the player's own settings are not in the replay.";if(box==showGameHud)box.ToolTip="1:1 VALORANT in-game HUD (top bar, round timer/spike, killfeed, and POV abilities/ammo), shown in the viewport and in every render.";}
  BuildTitles(overlaysPage);
  var effectsBody=Props.Section(overlaysPage,"Effects",false,"EffectsSection",()=>effectsPanel.Summary,effectsPanel.Reset,()=>effectsPanel.Modified);effectsBody.Children.Add(effectsPanel);effectsPanel.Changed+=OnEffectsChanged;var soundPage=new StackPanel{Name="SoundPage"};var soundBody=Props.Section(soundPage,"Replay sounds",true,"SoundSection",()=>audioMixPanel.Modified?"Changed":"Normal",audioMixPanel.Reset,()=>audioMixPanel.Modified);soundBody.Children.Add(audioMixPanel);audioMixPanel.Changed+=OnAudioMixChanged;composition.FlarePinPoint=()=>{var pose=ShownCamera;var f=NativeStage.CameraBasis(pose).Forward;f.Normalize();return(pose.X+f.X*2000,pose.Y+f.Y*2000,pose.Z+f.Z*2000);};
  properties.Add("overlays","Overlays",overlaysPage,"What is drawn over the picture: camera paths, tags, crosshair, titles and effects");properties.Add("sound","Sound",soundPage,"How loud the replay's own sounds are");
  properties.Revealing+=RevealSetting;
  showTags.Checked+=(s,e)=>ChangeTags(true);showTags.Unchecked+=(s,e)=>ChangeTags(false);showCrosshair.Checked+=(s,e)=>ChangeCrosshair(true);showCrosshair.Unchecked+=(s,e)=>ChangeCrosshair(false);
  showCampaths.Checked+=(s,e)=>ChangeCampaths(true);showCampaths.Unchecked+=(s,e)=>ChangeCampaths(false);
  showGameHud.Checked+=(s,e)=>ChangeGameHud(true);showGameHud.Unchecked+=(s,e)=>ChangeGameHud(false);
  Props.AsSwitch(cleanPlaybackBox);cleanPlaybackBox.IsChecked=autoHideOverlays;cleanPlaybackBox.ToolTip=CleanPlaybackTip;overlayBody.Children.Add(cleanPlaybackBox);
  cleanPlaybackBox.Checked+=(s,e)=>SetAutoHideOverlays(true);cleanPlaybackBox.Unchecked+=(s,e)=>SetAutoHideOverlays(false);
  // ---- timeline (fixed below the viewport; fills its height)
  var tsplit=new GridSplitter{HorizontalAlignment=HorizontalAlignment.Stretch,VerticalAlignment=VerticalAlignment.Stretch,ResizeDirection=GridResizeDirection.Rows,ResizeBehavior=GridResizeBehavior.PreviousAndNext,Background=Res("Divider",10,10,10),Focusable=false};Grid.SetRow(tsplit,3);root.Children.Add(tsplit);
  tsplit.DragCompleted+=(s,e)=>{timelinePanelHeight=timelineRow.ActualHeight;UpdateTimelineBounds();};
  var tpanel=new DockPanel{Name="TimelinePanel",Background=Res("Panel",28,28,28)};var bottomPanel=new Border{Child=tpanel};Grid.SetRow(bottomPanel,4);root.Children.Add(bottomPanel);
  var transport=new DockPanel{Background=Res("PanelHeader",38,38,38),LastChildFill=false};var tb=new Border{Child=transport,Padding=new(6,3,6,3),BorderBrush=Res("Divider",10,10,10),BorderThickness=new(0,0,0,1)};DockPanel.SetDock(tb,Dock.Top);tpanel.Children.Add(tb);
  // From the left: playback, the time, the speed and the round. The timeline's own tools are on the right.
  transport.LastChildFill=true;var tr=new StackPanel{Orientation=Orientation.Horizontal,HorizontalAlignment=HorizontalAlignment.Right};DockPanel.SetDock(tr,Dock.Right);transport.Children.Add(tr);
  var clock=new DockPanel();transport.Children.Add(clock);var tl=new StackPanel{Orientation=Orientation.Horizontal,Margin=new(0,0,8,0)};clock.Children.Add(tl);
  tl.Children.Add(Tool(Glyph("\uE892"),"Round start",()=>SeekTo(sandboxFeed is { } sb?sb.ClipStartMs:match.RoundAt(time)?.StartMs??0)));
  var frameBack=Tool(Glyph("\uE96F"),"Previous frame ("+G(KeyAction.PreviousFrame)+"): one frame at the render frame rate, camera held. Previous recorded sample: "+G(KeyAction.PreviousSample),()=>StepFrame(-1));frameBack.Name="FrameBack";tl.Children.Add(frameBack);
  playButton=Tool(playGlyph,"Play / pause ("+G(KeyAction.PlayPause)+"; Space in the Player view)",TogglePlay);playButton.Foreground=Res("Play",76,194,90);tl.Children.Add(playButton);
  var frameForward=Tool(Glyph("\uE970"),"Next frame ("+G(KeyAction.NextFrame)+"): one frame at the render frame rate, camera held. Next recorded sample: "+G(KeyAction.NextSample),()=>StepFrame(1));frameForward.Name="FrameForward";tl.Children.Add(frameForward);
  tl.Children.Add(Tool(Glyph("\uE893"),"Round end",()=>SeekTo(sandboxFeed is { } sb?sb.ClipEndMs:match.RoundAt(time)?.EndMs??match.DurationMs)));
  loopButton=Tool(Glyph("\uE8EE"),"Loop playback ("+G(KeyAction.ToggleLoop)+") between the green ruler marks; "+G(KeyAction.SetLoopIn)+" / "+G(KeyAction.SetLoopOut)+" set in / out at the playhead. Renders use the work area.",()=>seq.ToggleLoop());loopButton.Name="LoopToggle";
  timeField.Margin=new(2,0,4,0);timeField.ToolTip="Replay time (m:ss.fff or seconds); Enter jumps, Esc reverts";timeField.KeyDown+=(s,e)=>{if(e.Key==Key.Enter){if(ParseTime(timeField.Text) is long t)Act(()=>SeekTo(t));else status.Text="Type a time like 7:42.5 or 462.5.";FocusViewport();UpdateReadouts();e.Handled=true;}else if(e.Key==Key.Escape){FocusViewport();UpdateReadouts();e.Handled=true;}};clock.Children.Add(timeField);
  clock.Children.Add(new TextBlock{Text=$"of {match.DurationMs/60000}:{match.DurationMs/1000%60:00}",FontSize=11.5,Foreground=muted,VerticalAlignment=VerticalAlignment.Center,Margin=new(2,0,14,0)});
  var speedRow=new StackPanel{Orientation=Orientation.Horizontal};double[] speeds=[.25,.5,1,2,4];speedButtons=new Button[speeds.Length];for(var i=0;i<speeds.Length;i++){var v=speeds[i];speedButtons[i]=Tool(v<1?$"{v:0.##}x":$"{v:0}x","Playback speed",()=>SetSpeed(v));speedButtons[i].MinWidth=38;speedButtons[i].Margin=new(0);speedButtons[i].Padding=new(5,2,5,2);speedRow.Children.Add(speedButtons[i]);}customSpeed.Width=52;customSpeed.Margin=new(4,0,0,0);customSpeed.VerticalAlignment=VerticalAlignment.Center;customSpeed.Text="1";customSpeed.ToolTip="Custom playback speed, 0.01x to 4x. Type a value and press Enter.";void CommitCustomSpeed(){if(ReplaySpeed.TryParse(customSpeed.Text,out var typed))Act(()=>SetSpeed(typed));else{customSpeed.Text=ReplaySpeed.Number(speed);status.Text=ReplaySpeed.Range;}}customSpeed.KeyDown+=(s,e)=>{if(e.Key==Key.Enter){CommitCustomSpeed();FocusViewport();e.Handled=true;}};customSpeed.LostKeyboardFocus+=(s,e)=>CommitCustomSpeed();
  tr.Children.Add(RampButton());
  var speedPopup=new Popup{StaysOpen=false,AllowsTransparency=true,Placement=PlacementMode.Top,Child=new Border{Background=Res("PanelHeader",38,38,38),BorderBrush=Res("Line",56,56,56),BorderThickness=new(1),CornerRadius=new(4),Padding=new(10,6,6,6),Child=new StackPanel{Orientation=Orientation.Horizontal,Children={new TextBlock{Text="Other speed",FontSize=11.5,Foreground=muted,VerticalAlignment=VerticalAlignment.Center,Margin=new(0,0,6,0)},customSpeed}}}};
  var speedButton=Tool(speedLabel,"Another playback speed",()=>{speedPopup.IsOpen=!speedPopup.IsOpen;if(speedPopup.IsOpen){customSpeed.Focus();customSpeed.SelectAll();}});speedButton.Name="PlaybackSpeed";speedButton.Margin=new(0);speedButton.Padding=new(7,2,7,2);speedPopup.PlacementTarget=speedButton;speedRow.Children.Add(speedButton);speedRow.Children.Add(speedPopup);
  clock.Children.Add(new Border{Child=speedRow,Background=Res("Field",15,15,15),CornerRadius=new(4),Padding=new(2),VerticalAlignment=VerticalAlignment.Center});SyncSpeedButtons();
  roundLabel.FontSize=11.5;roundLabel.Foreground=muted;roundLabel.VerticalAlignment=VerticalAlignment.Center;roundLabel.Margin=new(16,0,12,0);clock.Children.Add(roundLabel);tr.Children.Add(loopButton);
  var trackMenu=new MenuItem{Header="Show"};
  void TrackToggle(string label,Func<bool> get,Action<bool> set){var item=new MenuItem{Header=label,IsCheckable=true};item.Click+=(s,e)=>Act(()=>set(item.IsChecked));trackMenu.SubmenuOpened+=(s,e)=>item.IsChecked=get();trackMenu.Items.Add(item);}
  TrackToggle("All player rows",()=>seq.PlayersExpanded,v=>seq.PlayersExpanded=v);TrackToggle("POV coverage",()=>seq.CoverageVisible,v=>seq.CoverageVisible=v);TrackToggle("Match events",()=>seq.AllKillsVisible,v=>seq.AllKillsVisible=v);TrackToggle("Moments",()=>seq.MomentsVisible,v=>seq.MomentsVisible=v);
  // The timeline options menu: what to show, the render range and the loop.
  MenuItem WorkMenu(){var m=new MenuItem{Header="Work area (render range)"};void Add(string label,Action action){var item=new MenuItem{Header=label};item.Click+=(s,e)=>Act(action);m.Items.Add(item);}Add("Start at playhead  "+G(KeyAction.SetWorkAreaStart),()=>seq.SetWorkAreaStart(time));Add("End at playhead  "+G(KeyAction.SetWorkAreaEnd),()=>seq.SetWorkAreaEnd(time));Add("Fit work area",()=>seq.Fit(seq.WorkArea.StartMs,seq.WorkArea.EndMs));if(editor.Active.Keys.Count>=2)Add("Use active camera range",()=>seq.SetWorkArea(new(editor.Active.Keys[0].TimeMs,editor.Active.Keys[^1].TimeMs),true));Add("Use this round",()=>{if(match.RoundAt(time) is { } r)seq.SetWorkArea(new(r.StartMs,r.EndMs),true);});Add("Whole replay",seq.ResetWorkArea);m.Items.Add(new Separator());if(seq.Loop is not null)Add("Work area to loop",WorkAreaToLoop);Add("Loop to work area",seq.LoopToWorkArea);return m;}
  MenuItem LoopItems(){var from=seq.LoopMenu(null);var m=new MenuItem{Header="Loop"};foreach(var item in from.Items.Cast<object>().ToArray()){from.Items.Remove(item);m.Items.Add(item);}return m;}
  Button? timelineOptions=null;timelineOptions=Tool(Glyph("\uE713"),"Timeline options: rows to show, work area and loop",()=>{var m=new ContextMenu();(trackMenu.Parent as ContextMenu)?.Items.Remove(trackMenu);m.Items.Add(trackMenu);m.Items.Add(WorkMenu());m.Items.Add(LoopItems());ShowMenu(m,timelineOptions);},null);timelineOptions.Name="TimelineOptions";
  tr.Children.Add(Tool(Glyph("\uE740"),"Fit the timeline to this round (F)",FitRound));
  graphButton=Tool(IconLabel("","Graph"),"Camera graph ("+G(KeyAction.ToggleGraph)+"): the active camera's position, rotation, FOV and speed as curves. Drag a key up or down to change its value, sideways to retime it.",ToggleGraph);graphButton.Name="GraphToggle";tr.Children.Insert(1,graphButton);tr.Children.Add(timelineOptions);
  var timelineBar=new ScrollBar{Name="TimelineViewBar",Orientation=Orientation.Horizontal,Height=12,Margin=new(SequencerTimeline.HeaderWidth,1,10,2),Focusable=false,ToolTip="Slide along the timeline. Wheel on the timeline zooms."};DockPanel.SetDock(timelineBar,Dock.Bottom);tpanel.Children.Add(timelineBar);var syncingTimelineBar=false;
  void SyncTimelineBar(){var span=seq.ViewEnd-seq.ViewStart;syncingTimelineBar=true;timelineBar.Minimum=seq.Min;timelineBar.Maximum=Math.Max(seq.Min,seq.Max-span);timelineBar.ViewportSize=span;timelineBar.LargeChange=span*.8;timelineBar.SmallChange=span*.1;timelineBar.Value=seq.ViewStart;timelineBar.IsEnabled=seq.Max-seq.Min-span>=1;syncingTimelineBar=false;}
  seq.ViewChanged+=SyncTimelineBar;timelineBar.ValueChanged+=(s,e)=>{if(!syncingTimelineBar)seq.ScrollViewTo(e.NewValue);};timelineBar.PreviewMouseWheel+=(s,e)=>{timelineBar.Value-=Math.Sign(e.Delta)*timelineBar.SmallChange;e.Handled=true;};SyncTimelineBar();
  var timelineScroller=new ScrollViewer{Name="TimelineScroller",Content=seq,VerticalScrollBarVisibility=ScrollBarVisibility.Auto,HorizontalScrollBarVisibility=ScrollBarVisibility.Disabled,Focusable=false};var timelineArea=new Grid();timelineArea.Children.Add(timelineScroller);timelineArea.Children.Add(graph);tpanel.Children.Add(timelineArea);timelineLanes=timelineScroller;
  // the viewport height also lets the Scene property lanes fold into their summary lane when they would not fit
  void FitTimeline(){seq.MinHeight=Math.Max(0,timelineScroller.ViewportHeight);seq.VisibleHeight=timelineScroller.ViewportHeight;}
  timelineScroller.SizeChanged+=(s,e)=>FitTimeline();timelineScroller.ScrollChanged+=(s,e)=>{seq.VerticalViewOffset=timelineScroller.VerticalOffset;if(e.ViewportHeightChange!=0)FitTimeline();};
  var statusBar=StatusBar();Grid.SetRow(statusBar,5);root.Children.Add(statusBar);
  sidePanels=[leftPanel,ls,rightPanel,rs,tsplit,bottomPanel,statusBar];lockable=[..RenderLock.MenuLocks(menu,saveItem,saveAsItem,nativeAudioMenu!).Where(l=>l.IsEnabled),middle,right,leftPanel,rightPanel,bottomPanel];outlinerParts=[leftPanel,ls];propertyParts=[rightPanel,rs];
  SyncPanelSizes();SyncCameraKind();
  // ---- timeline data
  seq.SetRange(0,match.DurationMs,true);project.WorkArea??=InitialWorkArea();seq.SetWorkArea(project.WorkArea);gpu.DisplayMode=project.ViewportMode;seq.WorkAreaChanged+=area=>{this.project.WorkArea=area;dirty=true;UpdateReadouts();};
  seq.SetLoopState(project.Loop);seq.LoopChanged+=OnLoopChanged;seq.LoopArmed+=BringIntoLoop;UpdateLoopUi();
  momentsPanel.FilterChanged+=()=>seq.SetMoments(TimelineFeed.Moments(momentsPanel.Shown));SyncMatchFeed(force:true);
  momentsPanel.Selected+=m=>seq.SelectedMoment=m.Id;momentsPanel.Activated+=m=>Act(()=>GoToMoment(m));momentsPanel.ContextRequested+=m=>Act(()=>MomentMenu(m));momentsPanel.ClipsRequested+=()=>RenderClipsAsync().Forget(this);momentsPanel.KillActivated+=r=>Act(()=>{if(sandboxFeed is not null)SelectSandboxActor(r.Killer);else SelectPlayer(r.Killer);SeekTo(Math.Max(0,r.TimeMs-2000));});
  seq.MomentClicked+=m=>Act(()=>{if(m.Id>=0&&m.Id<ActiveMoments.Count)GoToMoment(ActiveMoments[m.Id]);});seq.MomentContext+=m=>Act(()=>{if(m.Id<0||m.Id>=ActiveMoments.Count)return;momentsPanel.Select(m.Id);seq.SelectedMoment=m.Id;MomentMenu(ActiveMoments[m.Id]);});
  WireSpeedEdits();WireFocusTracking();
  seq.ViewChanged+=()=>graph.SetView(seq.ViewStart,seq.ViewEnd);graph.SetView(seq.ViewStart,seq.ViewEnd);graph.Scrub+=ms=>Act(()=>SeekTo(ms));graph.ViewRequested+=(start,end)=>seq.Fit(start,end);
  graph.KeySelected+=id=>Act(()=>{var i=editor.Active.Keys.FindIndex(k=>k.Id==id);if(i>=0)seq.SelectCameraKey(i);});graph.KeyActivated+=id=>Act(()=>GoToKey(editor.Active.Keys.FindIndex(k=>k.Id==id)));
  graph.KeyEdited+=(id,ms,pose)=>Act(()=>{if(editor.EditKey(id,ms,pose)){selectedKeyId=editor.LastKeyId??selectedKeyId;dirty=true;}RebuildKeys();Note(editor.LastMessage);});
  seq.Scrub+=ms=>Act(()=>SeekTo(ms));seq.KeySelectionChanged+=()=>Act(OnKeySelectionChanged);seq.KeyDoubleClicked+=i=>Act(()=>GoToKey(i));seq.KeyMoved+=(i,ms)=>Act(()=>{editor.MoveKey(i,ms);selectedKeyId=editor.LastKeyId??selectedKeyId;RebuildKeys();Note(editor.LastMessage);});seq.KeysMoved+=(ids,delta)=>Act(()=>{editor.MoveKeys(ids,delta);RebuildKeys();Note(editor.LastMessage);});seq.KeyContext+=i=>Act(()=>KeyMenu(i));
  seq.MarkerClicked+=m=>Act(()=>{if(sandboxFeed is not null){if(m.Player!=SelectedSandboxIndex&&m.OtherPlayer!=SelectedSandboxIndex&&m.Player>=0)SelectSandboxActor(m.Player);}else if(m.Player!=player&&m.OtherPlayer!=player&&m.Player>=0)SelectPlayer(m.Player);SeekTo(Math.Max(0,m.TimeMs-2000));});seq.PlayerSelected+=i=>Act(()=>{if(sandboxFeed is not null)SelectSandboxActor(i);else SelectPlayer(i);});strip.PlayerSelected+=i=>Act(()=>SelectStripPlayer(i));strip.VisibilityRequested+=(i,c)=>Act(()=>SetPlayerVisibility(i,c));
  editor.Changed+=OnEditorChanged;keybindsChanged=()=>Dispatcher.BeginInvoke(()=>{SyncSpeed();UpdateReadouts();});Keybinds.Changed+=keybindsChanged;
  // ---- scene keys: panels key at the playhead; the timeline shows a Scene keys lane per animated property
  var keyBinding=new SceneKeyBinding(sceneKeys,()=>time,t=>Act(()=>SeekTo(t)));composition.Keys.Bind(keyBinding);sceneEnvironment.Keys.Bind(keyBinding);movementKeys.Bind(keyBinding);effectsPanel.Keys.Bind(keyBinding);effectsPanel.Keys.Failed+=m=>status.Text=m;composition.Keys.Failed+=m=>status.Text=m;sceneEnvironment.Keys.Failed+=m=>status.Text=m;movementKeys.Failed+=m=>status.Text=m;movementKeys.Edited+=OnMovementEdited;
  objectPanel=new(keyBinding,ShownPose,match,scene,objectList);objectsPage.Children.Add(objectPanel);objectPanel.Message+=Note;objectPanel.Changed+=()=>{OnCompositionChanged(objectPanel,EventArgs.Empty);objectGizmo?.InvalidateVisual();};objectPanel.PaintPreview+=()=>{if(!playing&&!rendering)Refresh();};objectPanel.SelectionChanged+=()=>{if(objectPanel.Selected is not null)properties.Select("objects");objectGizmo?.InvalidateVisual();};objectGizmo=new(objectPanel,()=>Current);viewport.Children.Add(objectGizmo);
  objectPanel.AnimationsRequested+=OpenAnimations;foreach(var sync in new Action<Action>[]{a=>objectPanel.SelectionChanged+=a,a=>objectPanel.Changed+=a,a=>objectPanel.ActionChosen+=a})sync(()=>animations?.Sync());
  foreach(var rows in new[]{composition.Keys,sceneEnvironment.Keys,movementKeys,effectsPanel.Keys}){rows.GestureStarted+=()=>dirtyBeforeDrag=dirty;rows.GestureCancelled+=()=>{dirty=dirtyBeforeDrag;status.Text="Drag cancelled: nothing changed.";UpdateReadouts();};}
  objectPanel!.GestureStarted+=()=>dirtyBeforeDrag=dirty;objectPanel.GestureCancelled+=()=>{dirty=dirtyBeforeDrag;status.Text="Drag cancelled: nothing changed.";UpdateReadouts();};
  audioMixPanel.GestureStarted+=()=>dirtyBeforeDrag=dirty;
  audioMixPanel.GestureCancelled+=CancelSidebarGesture;lens.DragCancelled+=CancelSidebarGesture;
  seq.DragStarted+=()=>dirtyBeforeDrag=dirty;seq.DragCancelled+=()=>{dirty=dirtyBeforeDrag;status.Text="Drag cancelled: nothing changed.";UpdateReadouts();};
  sceneKeys.Changed+=OnSceneKeysChanged;seq.SceneKeyClicked+=t=>Act(()=>SeekTo(t));seq.SceneKeysMoved+=(items,delta)=>Act(()=>{sceneKeys.MoveMany(items,delta);Note(sceneKeys.LastMessage);});seq.SceneKeyMoved+=(id,from,to)=>Act(()=>{sceneKeys.Move(id,from,to);Note(sceneKeys.LastMessage);});seq.SceneKeyContext+=(id,t)=>Act(()=>SceneKeyMenu(id,t));seq.ScenePropertyClicked+=id=>Act(()=>ShowSceneProperty(id));
  loadingKeys=true;try{OnSceneKeysChanged();}finally{loadingKeys=false;}
  // ---- input
   presentationTimer.Tick+=(s,e)=>PulsePresentation();
   prewarmTimer.Tick+=(s,e)=>PrewarmTick();prewarmTimer.Start();Task.Run(CinematicShotEditor.Warm).Forget(this);
  OpenableFiles.AcceptDrops(this,()=>!rendering&&!openingFile&&!checkpointClosePending,path=>_=OpenFileAsync(path));
  PreviewKeyDown+=OnKeyDown;PreviewKeyUp+=(s,e)=>{if(held.Remove(Keybinds.RealKey(e)))e.Handled=true;};PreviewMouseDown+=OnMouseButton;
  var surface=gpu.RenderSurface;
  surface.PreviewMouseDown+=(s,e)=>LeaveFields();
  surface.MouseRightButtonDown+=(s,e)=>{if(rendering)return;if(flyMode){e.Handled=true;return;}if(tab==1)Act(TakeOverFromPlayer);BeginLook(surface,e.GetPosition(surface),false);e.Handled=true;};
   surface.MouseRightButtonUp+=(s,e)=>{if(looking&&!flyMode){EndLook();e.Handled=true;}};surface.LostMouseCapture+=(s,e)=>{if(looking){EndLook();StopFly();}};surface.MouseMove+=(s,e)=>{if(looking)ProcessLook(e.GetPosition(surface),e.RightButton==MouseButtonState.Pressed);};
  surface.MouseWheel+=(s,e)=>{if(tab!=0||rendering)return;Act(()=>{var p=ShownPose();MoveFree(p with{Fov=Math.Clamp(p.Fov-e.Delta/120d*2,10,150)});});e.Handled=true;};
  InitPaint(surface);
   Deactivated+=(s,e)=>{EndLook();StopFly();};Closing+=OnClosing;Closed+=(s,e)=>{checkpoints?.Dispose();CrashReporter.ClearProject(this);GpuWorldRenderer.PovViewFilter=null;lookPreview?.Dispose();StopPlayback();StopFly();presentationTimer.Stop();prewarmTimer.Stop();prewarmCancel.Cancel();PreparedPictures.Clear();if(presentationFrameHooked){System.Windows.Media.CompositionTarget.Rendering-=OnPresentationFrame;presentationFrameHooked=false;}audioPreview.Dispose();nativeAudioPreview.Dispose();Keybinds.Changed-=keybindsChanged;editor.Changed-=OnEditorChanged;composition.SettingsChanged-=OnCompositionChanged;sceneEnvironment.SettingsChanged-=OnSceneEnvironmentChanged;effectsPanel.Changed-=OnEffectsChanged;EffectSwitches.Current=EffectSwitches.Default;sceneKeys.Changed-=OnSceneKeysChanged;RenderSettings.SceneKeys=SceneKeyAnimation.Empty;RenderSettings.Composition=RenderSettings.Composition with{Objects=[]};viewportTraceTimer.Stop();meterTimer.Stop();memoryTimer.Stop();infoWindow?.Close();gpu.Stop();WorldRays.Clear();NativeVfx.ClearBundled();};
  if(Keybinds.LoadWarning is { } warning)status.Text=warning;
  if(LookPresets.LastNewProjectNote is { } presetNote){status.Text=presetNote;LookPresets.LastNewProjectNote=null;}
  SyncSpeed();SyncSmooth();feelPanel.Sync();RebuildCampaths();SetTabCore(tab);FitFull();
   // Every page opens on its main settings; the rest is one line each until it is asked for.
   string[] mainSections=["LookExposureSection","LookColourSection","SceneSunSection","OverlaysSection"];foreach(var page in new DependencyObject[]{cameraPage,sceneEnvironment,composition,overlaysPage})foreach(var section in Props.Logical(page).OfType<Expander>())section.IsExpanded=mainSections.Contains(section.Name);
  ApplyLayout(StudioLayouts.Last,false);FillLayouts();Loaded+=(s,e)=>FitPanels();
  if(ProjectCheckpoints.ForApplication() is { } checkpointStore)checkpoints=new(Dispatcher,checkpointStore,()=>dirty&&!DragCancel.Active,CaptureCheckpoint,changes:()=>changes);
 }
 CinematicShotEditor NewEditor()=>new(project.Shots,replay.ReplaySha256,match.DurationMs,t=>WithWorldSkins(clip.SeekWorld(match,t)) with{MotionEvidence="authored camera over the recorded world (no player weapon layer)"});
 // The player a new project follows: the recording player, else the first player (a replay pack may name no recording player).
 int HomePlayer=>match.RecordingPlayer>=0?match.RecordingPlayer:0;
 // A new project's playhead: 7:40 on the first replay (unchanged); on another replay 3 s before the home player's first kill (else the
 // first kill, else the start), so the first frame shows recorded action rather than a buy phase.
 long DefaultPlayheadMs=>replay.BuiltIn?460000:Math.Max(0,(match.Kills.FirstOrDefault(k=>k.Killer==HomePlayer&&k.Victim!=HomePlayer)??match.Kills.FirstOrDefault())?.TimeMs-3000??0);
 // Applies a project's saved state (used at start and when another project is opened in this window).
 void ApplyProject(CineProject p,bool rebuild)
 {
  if(replay.SourceMap is not null)p.HiddenPlayers=[0];
  player=p.SelectedPlayer>=0&&p.SelectedPlayer<match.Players.Count?p.SelectedPlayer:HomePlayer;tab=p.ActiveTab==CineProject.TabPlayer?1:0;
  time=Math.Clamp(p.PlayheadMs>0||p.SelectedActorId is not null?p.PlayheadMs:DefaultPlayheadMs,0,match.DurationMs);freePose=match.PovCameraOrLastValid(HomePlayer,time,p.ShotCameraFov).Pose;followPath=false;pathPlayback=false;selectedKeyId=null;
  RenderSettings.Quality=Math.Clamp(p.Render.Quality,0,RenderSettings.Qualities.Length-1);RenderSettings.CustomSampleBudget=p.Render.SampleBudget;RenderSettings.Size=NativePlacement.Offscreen?0:Math.Clamp(p.Render.Size,0,RenderSettings.Sizes.Length-1);if(!NativePlacement.Offscreen&&p.Render is {CustomWidth:{ } customWidth,CustomHeight:{ } customHeight})RenderSettings.CustomSize=(customWidth,customHeight);LayoutViewport(false);RenderSettings.Rate=Math.Clamp(p.Render.Rate,0,RenderSettings.Rates.Length-1);
  RenderSettings.CustomFrameRate=p.Render.FrameRate;RenderSettings.Speed=p.Render.Speed??1;RenderSettings.MotionBlurSamples=p.Render.MotionBlurSamples??MotionBlurSettings.DefaultSamples;RenderSettings.ShutterAngle=p.Render.ShutterAngle??MotionBlurSettings.DefaultShutterDeg;RenderSettings.MotionBlurSplitSamples=p.Render.MotionBlurSplitSamples??true;RenderSettings.TimeCurve=p.Render.TimeCurve;seq.TimeCurve=RenderSettings.TimeCurve;RenderSettings.Freezes=p.Render.Freezes;seq.Freezes=RenderSettings.Freezes;RenderSettings.Format=ExportFormats.Parse(p.Render.Format)??(p.Render.Video?ExportFormat.H264:ExportFormat.Png8);audioPreview.SetTrack(p.Audio);SyncNativeAudio();
  RenderSettings.StillFormat=ExportFormats.Parse(p.Render.StillFormat)??ExportFormat.Png8;RenderSettings.Range=ExportFormats.ParseRange(p.Render.VideoLevels)??VideoRange.Limited;RenderSettings.TransparentSky=p.Render.TransparentSky==true;RenderSettings.CameraData=p.Render.CameraData==true;
  RenderSettings.Passes=p.Render.Passes??new();EffectSwitches.Current=p.Effects??EffectSwitches.Default;effectsPanel.Refresh();audioMixPanel.Set(p.AudioMix??AudioMix.Default);nativeAudioPreview.SetMix(p.AudioMix??AudioMix.Default);
  RenderSettings.RestoreComposition(null);RenderSettings.Look=Math.Clamp(p.Render.Look,0,RenderSettings.Looks.Length-1);RenderSettings.Focus=Math.Clamp(p.Render.Focus,0,RenderSettings.Focuses.Length-1);if(!NativePlacement.Offscreen)RenderSettings.OutputFolder=string.IsNullOrWhiteSpace(p.Render.OutputFolder)?RenderSettings.DefaultOutputFolder:p.Render.OutputFolder;cinematicReturn=null;
  if(CompositionState.Read(p.Composition) is { } savedLook)RenderSettings.RestoreComposition(savedLook);LookShaders.Use(p.LookShader);lookShaderPanel?.Sync();
  RenderSettings.Composition=RenderSettings.Composition with{Objects=SceneObjects.Copy(p.SceneObjects)};
  if(RecordedPovRange() is { } recorded&&!recorded.ContainsFrame(time))time=recorded.Restart(p.WorkArea);
  loadingKeys=true;try{sceneKeys.MaxTimeMs=match.DurationMs;sceneKeys.Load(p.SceneKeys);RenderSettings.SceneKeys=sceneKeys.Animation;}finally{loadingKeys=false;}historyOrder.Clear();movementUndo.Clear();movementRedo.Clear();presetUndo.Clear();presetRedo.Clear();compoundSceneUndo.Clear();compoundSceneRedo.Clear();skinUndo.Clear();skinRedo.Clear();ClearVisibilityHistory();ClearSpeedHistory();SyncHidden();movementPresets?.ForgetActive();seenSceneEdits=sceneKeys.Edits;
  if(p.SelectedActorId is { } initId&&RenderSettings.Composition.Objects?.FirstOrDefault(o=>o.Id==initId&&!o.Hidden&&o.Kind=="actor") is { } initialActor)freePose=SceneActors.CameraFor(initialActor,editor.Shots,time,p.ShotCameraFov);
  composition.Refresh();sceneEnvironment.RestoreProjectSettings();
  objectPanel?.ProjectChanged();skinPanel?.Sync();
  updating=true;try{showCrosshair.IsChecked=p.Crosshair.Enabled;showGameHud.IsChecked=p.ShowGameHud;}finally{updating=false;}titlesPanel?.Sync();if(smoothToggle is not null)SyncSmooth();feelPanel?.Sync();
  if(p.ActiveShotId is { } id&&editor.Shots.Any(s=>s.Id==id))editor.Select(id);
  if(!rebuild)return;
  CheckOutputFolder();p.WorkArea??=InitialWorkArea();seq.SetWorkArea(p.WorkArea);seq.SetLoopState(p.Loop);UpdateLoopUi();SetViewportMode(p.ViewportMode);SyncMatchFeed(force:true);RebuildCampaths();SetTabCore(tab);FitFull();dirty=false;UpdateReadouts();
 }
 // A project whose render folder differs from the default (checked on Home) is checked as it opens; a problem goes on the status line.
 void CheckOutputFolder()
 {
  var folder=RenderSettings.OutputFolder;if(!StartupChecks.Enabled(NativePlacement.Offscreen,StartupChecks.IssuesForChecks is not null)||string.Equals(folder,RenderSettings.DefaultOutputFolder,StringComparison.OrdinalIgnoreCase))return;
  Task.Run(()=>StartupChecks.OutputIssue(folder)).ContinueWith(t=>{if(t.IsCompletedSuccessfully&&t.Result is { } issue&&RenderSettings.OutputFolder==folder)ReportError(issue.Title+": "+issue.Text);},TaskScheduler.FromCurrentSynchronizationContext());
 }
 void Act(Action action){if(rendering){status.Text=$"Rendering… Esc or Cancel render stops it. Saving ({Keybinds.Describe(KeyAction.Save)}) still works.";return;}try{action();}catch(Exception error){status.Text=error.Message;status.ToolTip=error.ToString();}}
 void Note(string text){if(!string.IsNullOrEmpty(text))status.Text=text;}
 internal void ReportError(string text){status.Text=text;status.ToolTip=text;}
 void Toast(string text,int holdMs=1100)
 {
  toastText.Text=text;var fade=new DoubleAnimationUsingKeyFrames();fade.KeyFrames.Add(new LinearDoubleKeyFrame(1,KeyTime.FromTimeSpan(TimeSpan.FromMilliseconds(80))));fade.KeyFrames.Add(new LinearDoubleKeyFrame(1,KeyTime.FromTimeSpan(TimeSpan.FromMilliseconds(holdMs))));fade.KeyFrames.Add(new LinearDoubleKeyFrame(0,KeyTime.FromTimeSpan(TimeSpan.FromMilliseconds(holdMs+400))));
  toast.BeginAnimation(OpacityProperty,fade);
 }
 // ---- time, frames and camera
 CameraPose ShotPose(long t)=>followPath&&editor.PathPose(t,freePose) is { } p?p:freePose;
 CameraPose ShownPose()=>tab==0?ShotPose(time):ShownCamera;
 // The camera on screen with the field of view it has at 16:9, as panels, keys and projects store it.
 CameraPose ShownCamera=>Current is { } f?OutputFraming.FromOutput(f.Camera):freePose;
 ReplayFrame FrameAt(long t){lastFeel=null;return tab==1?PovFrame(player,t,out lastSmooth,out lastFeel):ShotFrame(t,ShotPose(t),followPath?editor.Active:null,out lastFeel);}
 // The Player view frame for every path (viewport, stills, work-area and POV renders): recorded POV, presentation, then Smooth View.
 internal SmoothViewSettings SmoothSettings=>project.SmoothView?.Settings??SmoothViewSettings.Default;
 CompositionSettings KeyValues()=>MovementKeyCatalog.Attach(RenderSettings.Composition,SmoothSettings,FeelSettings) with{EffectKeys=EffectSwitches.Current};
 void SetKeyValues(CompositionSettings values)
 {
  values.Validate();if(values.MovementKeys is { } movement)
  {
   movement.Validate();if(movement.Smooth!=SmoothSettings){var s=movement.Smooth;project.SmoothView=new(){Enabled=s.Enabled,Tightness=s.Tightness,Stabilization=s.Stabilization,StrafeTilt=s.StrafeTiltDeg,TrueAimCrosshair=s.TrueAimCrosshair};}
   if(!movement.Feel.Equals(FeelSettings))project.PovFeel=movement.Feel.ToStored();
  }
  if(values.EffectKeys is { } effects&&effects!=EffectSwitches.Current)EffectSwitches.Current=effects;
  RenderSettings.Composition=values with{MovementKeys=null,EffectKeys=null};
 }
 internal MovementKeyState MovementAt(long t)=>movementKeyCache.Sample(sceneKeys.Animation,RenderSettings.Composition,SmoothSettings,FeelSettings,t);
 internal SmoothViewSettings SmoothAt(long t)=>MovementAt(t).Smooth;
 internal SceneKeyRows MovementKeys=>movementKeys;
 internal SmoothView SmoothForChecks=>smooth;
 internal ReplayFrame PovFrame(int who,long t)=>PovFrame(who,t,out _,out _);
 ReplayFrame PovFrame(int who,long t,out SmoothView.Result result,out PovFeel.Components? feelResult)
 {
  if(OutsideFrame(who,t) is { } outside){result=default;feelResult=null;return OutputFraming.ToOutput(outside);}
  if(ActorPovAt(t) is { } actor){result=default;return OutputFraming.ToOutput(PresentActor(actor,out feelResult));}
  return OutputFraming.ToOutput(Present(GeneralPovWeapon.ForPresentation(WithCinematicSkin(clip.SeekPov(match,who,t,project.PlayerCameraFov),who)),who,out result,out feelResult));
 }
 ReplayFrame PresentActor(ReplayFrame actor,out PovFeel.Components? feelResult)
 {
  feelResult=null;
  var feelAt=FeelAt(actor.TimeMs);
  if(feelAt.Active&&actor.Pov!=PovKind.None){actor=feel.Apply(actor,-1,feelAt,out var e);feelResult=e;}
  return actor;
 }
 // One presentation chain for the viewport, stills, POV / work-area renders and muzzle-particle births: the recorded POV presentation, POV
 // feel's reconstructed-kick scale, Smooth View, then POV feel's camera and viewmodel layer. Unchanged frames when both are off.
 ReplayFrame Present(ReplayFrame presented,int who,out SmoothView.Result result,out PovFeel.Components? feelResult)
 {
  if(presented.ActorView is not null){result=default;return PresentActor(presented,out feelResult);}
  presented=WithCinematicSkin(presented,who);
  var movement=MovementAt(presented.TimeMs);var settings=movement.Smooth;var feelAt=movement.Feel;result=default;feelResult=null;
  if(feelAt.Active&&feelAt.ViewKick!=1)presented=PovFeel.ScaleViewKick(presented,feelAt);
  if(settings.Active){result=smooth.Evaluate(presented,who,settings);presented=smooth.Apply(presented,who,settings,result);}
  if(feelAt.Active&&presented.Pov!=PovKind.None){presented=feel.Apply(presented,who,feelAt,out var e);feelResult=e;}
  return presented;
 }
 // Baselines stay in project.PovFeel. Sparse SceneKeys sample every camera and weapon presentation at its replay time.
 internal PovFeelSettings FeelSettings{get{if(!ReferenceEquals(feelSource,project.PovFeel)){feelSettings=PovFeelSettings.FromStored(project.PovFeel);feelSource=project.PovFeel;}return feelSettings;}}
 internal PovFeelSettings FeelAt(long t)=>MovementAt(t).Feel;
 internal PovFeelPanel FeelPanel=>feelPanel;internal PivotMarker PivotMarkerForChecks=>pivotMarker;internal PovFeel FeelForChecks=>feel;internal PovFeel.Components? LastFeel=>lastFeel;
 void EditFeel(Func<PovFeelSettings,PovFeelSettings> change,string message,object? gesture=null)
 {
  if(rendering||!movementKeys.Apply(s=>{var m=s.MovementKeys!;return s with{MovementKeys=m with{Feel=change(m.Feel)}};},gesture))return;OnMovementEdited();status.Text=message;
 }
 void OnMovementEdited(){if(rendering)return;dirty=true;SyncSmooth();feelPanel.Sync();movementPresets.Refresh();seq.SetSceneKeys(SceneLanes());Refresh();}
 internal void SetPovFeelForChecks(PovFeelSettings s)=>EditFeel(_=>s,"POV feel set by a check");
 void TogglePovFeel()=>EditFeel(s=>s.With(PovFeelSettings.Enable,s.Enabled?0:1),FeelSettings.Enabled?"POV feel bypassed: the Player view shows the native look.":"POV feel on.");
 // Burns the crosshair into an export frame at the true aim (Smooth View) or the centre; false when the aim is off-frame.
 bool DrawCrosshair(byte[] px,int w,int h,ReplayFrame frame){if(SmoothView.AimPixels(frame,w,h,SmoothAt(frame.TimeMs).TrueAimCrosshair) is not { } o)return false;CrosshairRaster.Draw(px,w,h,CrosshairStyle.For(frame),o.X,o.Y);return true;}
 bool DrawCrosshair(DeepFrame deep,ReplayFrame frame){if(SmoothView.AimPixels(frame,deep.Width,deep.Height,SmoothAt(frame.TimeMs).TrueAimCrosshair) is not { } o)return false;DeepOverlays.Crosshair(deep,CrosshairStyle.For(frame),o.X,o.Y);return true;}
 void DrawGameHud(byte[] px,int w,int h,ReplayFrame frame,int who,bool isPlayerView,bool includeKillFeed=true){if(project.ShowGameHud)ValorantHudOverlay.BlendOnto(px,w,h,frame,match,who,isPlayerView,GunOutline,includeKillFeed:includeKillFeed);}
 void DrawGameHud(DeepFrame deep,ReplayFrame frame,int who,bool isPlayerView,bool includeKillFeed=true){if(project.ShowGameHud)ValorantHudOverlay.BlendOnto(deep,frame,match,who,isPlayerView,GunOutline,includeKillFeed:includeKillFeed);}
 void EditSmooth(Action<CineSmoothView> change,object? gesture=null)
 {
  if(rendering)return;var shown=SmoothAt(time);var next=new CineSmoothView{Enabled=shown.Enabled,Tightness=shown.Tightness,Stabilization=shown.Stabilization,StrafeTilt=shown.StrafeTiltDeg,TrueAimCrosshair=shown.TrueAimCrosshair};change(next);SmoothViewSettings.Validate(next.Tightness,next.Stabilization,next.StrafeTilt);
  if(!movementKeys.Apply(s=>s with{MovementKeys=s.MovementKeys! with{Smooth=next.Settings}},gesture))return;OnMovementEdited();
  status.Text=next.Enabled?"Smooth View on: the Player view shows smoothed recorded view angles.":"Smooth View off: the Player view shows the recorded view.";
 }
 internal void SetSmoothViewForChecks(SmoothViewSettings? s){if(s is null){project.SmoothView=null;dirty=true;SyncSmooth();Refresh();return;}EditSmooth(x=>{x.Enabled=s.Enabled;x.Tightness=s.Tightness;x.Stabilization=s.Stabilization;x.StrafeTilt=s.StrafeTiltDeg;x.TrueAimCrosshair=s.TrueAimCrosshair;});}
 void ToggleSmoothView()=>EditSmooth(x=>x.Enabled=!x.Enabled);
 internal void ApplyMovementPreset(MovementPresetValues values)
 {
  if(rendering)return;var before=MovementPresets.Capture(SmoothSettings,FeelSettings);var next=MovementPresets.Apply(new(SmoothSettings,FeelSettings),values);
  if(MovementPresets.Same(before,next))return;
  movementUndo.Add(before);if(movementUndo.Count>100)movementUndo.RemoveAt(0);movementRedo.Clear();NoteUndoable(2);RestoreMovementPreset(next);
 }
 void RestoreMovementPreset(MovementPresetValues values)
 {
  var next=MovementPresets.Apply(new(SmoothSettings,FeelSettings),values);var s=next.Smooth;
  project.SmoothView=new CineSmoothView{Enabled=s.Enabled,Tightness=s.Tightness,Stabilization=s.Stabilization,StrafeTilt=s.StrafeTiltDeg,TrueAimCrosshair=s.TrueAimCrosshair};
  project.PovFeel=next.Feel.ToStored();dirty=true;SyncSmooth();feelPanel.Sync();movementPresets.Refresh();Refresh();
 }
 void UndoMovementPreset()
 {
  if(movementUndo.Count==0)return;movementRedo.Add(MovementPresets.Capture(SmoothSettings,FeelSettings));var prior=movementUndo[^1];movementUndo.RemoveAt(movementUndo.Count-1);RestoreMovementPreset(prior);Note("Movement preset undone.");
 }
 void RedoMovementPreset()
 {
  if(movementRedo.Count==0)return;movementUndo.Add(MovementPresets.Capture(SmoothSettings,FeelSettings));var next=movementRedo[^1];movementRedo.RemoveAt(movementRedo.Count-1);RestoreMovementPreset(next);Note("Movement preset restored.");
 }
 void SyncSmooth()
 {
  movementPresets?.Refresh();
  var s=SmoothAt(time);var before=updating;updating=true;
  try{smoothToggle.IsChecked=s.Enabled;smoothAim.IsChecked=s.TrueAimCrosshair;smoothTightness.SetValue(s.Tightness*100);smoothMix.SetValue(s.Stabilization*100);smoothTilt.SetValue(s.StrafeTiltDeg);foreach(var c in new FrameworkElement[]{smoothTightness,smoothMix,smoothTilt,smoothAim})c.IsEnabled=s.Enabled;}
  finally{updating=before;}movementKeys.Refresh();
 }
 string SmoothStatus()
 {
  var s=SmoothAt(time);if(!s.Enabled)return "Off · recorded view";var window=$"σ {s.SigmaMs:0} ms";
  if(tab!=1)return window+" · Player view only";if(Current is not {AimCamera:{ } aim} f)return window+" · recorded view here";
  if(lastSmooth.Bypass>=.999)return window+" · ADS: recorded view";var a=NativeStage.CameraBasis(aim).Forward;var b=NativeStage.CameraBasis(f.Camera).Forward;var off=Math.Acos(Math.Clamp(Vector3D.DotProduct(a,b),-1,1))*180/Math.PI;
  return window+$" · recorded aim {off:0.0}° away"+(lastSmooth.Bypass>0?$" · ADS {lastSmooth.Bypass*100:0}%":"");
 }
 internal void SeekTo(long t){if(rendering)return;t=Math.Clamp(t,0,match.DurationMs);if(playing&&RecordedPovRange() is { } recorded&&!recorded.ContainsFrame(t))StopPlayback();if(playing)RestartPlayClock(t);SetTime(t);UpdateAudioPreview(playing&&!rendering,t,speed,forceSeek:true);seq.Reveal(t,t);}
 void SetTime(long t){time=Math.Clamp(t,0,match.DurationMs);Refresh();}
 internal void Refresh()
 {
  if(rendering)return;
  SyncInteractionPreview();SyncCleanPlayback(false);
  try{Current=HeldFrame(FrameAt(time));gpu.AuthoredCamera=tab==0&&Current.ActorView is null;if(tab==0&&pathLinesStale){pathLinesStale=false;gpu.SetCampaths(editor.Shots,editor.Active.Id,SelectedKeyIndex);}gpu.SetReplayFrame(Current);}catch(Exception error){status.Text=error.Message;return;}
  var f=Current;var ow=viewport.ActualWidth;var oh=viewport.ActualHeight;var povView=tab==1||f.ActorView is not null;
  if(povView&&!cleanView&&feelPanel.ShowPivot&&f.FirstPersonWeapon&&f.Pov!=PovKind.None)pivotMarker.Show(f.Feel?.Pivot??PovFeel.Hinge(f),GeneralPovWeapon.ViewmodelFov(f));else pivotMarker.Clear();
  crosshair.Visibility=tab==1&&!cleanView&&showCrosshair.IsChecked==true&&f.Pov!=PovKind.None?Visibility.Visible:Visibility.Collapsed;crosshair.TrueAim=f.AimCamera is { } aim&&SmoothAt(f.TimeMs).TrueAimCrosshair?(f.Camera,aim):null;if(crosshair.Visibility==Visibility.Visible)crosshair.Style=CrosshairStyle.For(f);ShowTitles();
  if(!cleanView&&showGameHud.IsChecked==true){gameHud.Visibility=Visibility.Visible;gameHud.Update(f,match,player,tab==1,GunOutline,includeKillFeed:!Titles.KillFeed);}
  else if(gameHud.Visibility==Visibility.Visible){gameHud.Visibility=Visibility.Collapsed;gameHud.Clear();}
  if(tab==0&&!cleanView&&showTags.IsChecked==true&&ow>0){tags.Visibility=Visibility.Visible;tags.Update(f.Camera,ow,oh,VisibleTags(time));}else if(tags.Visibility==Visibility.Visible){tags.Visibility=Visibility.Collapsed;tags.Clear();}
  var noPov=tab==1&&f.Pov==PovKind.None&&!OutsideView;banner.Visibility=noPov?Visibility.Visible:Visibility.Collapsed;
  if(noPov)povBanner.Text=$"No recorded POV for {match.Players[player].Label} at {Clock(time)} (dead, between rounds or no movement samples). The view holds their last recorded camera.";
   objectGizmo?.InvalidateVisual();if(PropertyUiDue())RefreshPropertyUi();
   seq.Playhead=time;if(graphOn)graph.Playhead=time;UpdateAudioPreview(playing&&!rendering,time,speed);lookPreview?.Request(f);UpdateViewportTrace();
 }
  bool PropertyUiDue()
  {
   var now=Environment.TickCount64;if(CameraMoving&&now-lastPropertyUiMs<250)return false;lastPropertyUiMs=now;return true;
  }
  void RefreshPropertyUi(){if(!sceneKeys.Animation.IsEmpty){composition.Refresh();sceneEnvironment.Refresh();effectsPanel.Refresh();SyncSmooth();feelPanel.Sync();}if(!CameraMoving){objectPanel?.Refresh();skinPanel?.Sync();}UpdateReadouts();}
  void RefreshCameraPose()
  {
   if(Current is null||Current.TimeMs!=time||Current.ActorView is not null){Refresh();return;}
   var m=FreecamMeasure.Active;var c=m?Stopwatch.StartNew():null;double Lap(){if(c is null)return 0;var t=c.Elapsed.TotalMilliseconds;c.Restart();return t;}
   SyncInteractionPreview();Current=Current with{Camera=OutputFraming.ToOutput(ShotPose(time))};ShowPathLines();gpu.SetCameraPose(Current.Camera);FreecamMeasure.PoseMs+=Lap();
   if(!cleanView&&showTags.IsChecked==true&&viewport.ActualWidth>0)tags.Update(Current.Camera,viewport.ActualWidth,viewport.ActualHeight,VisibleTags(time));
   objectGizmo?.InvalidateVisual();FreecamMeasure.TagsMs+=Lap();if(!playing&&PropertyUiDue())UpdateReadouts();FreecamMeasure.ReadoutsMs+=Lap();lookPreview?.Request(Current);FreecamMeasure.LookMs+=Lap();UpdateViewportTrace();FreecamMeasure.TraceMs+=Lap();
  }
 void OnCompositionChanged(object? sender,EventArgs args)
 {if(rendering)return;dirty=true;SyncMatchFeed();composition.Refresh();sceneEnvironment.Refresh();seq.SetSceneKeys(SceneLanes());UpdateReadouts();gpu.Invalidate();if(Current is { } frame)lookPreview?.Request(frame,true);UpdateViewportTrace(true);}
 void CancelSidebarGesture(object token){if(sceneKeys.CancelGesture(token)){dirty=dirtyBeforeDrag;status.Text="Drag cancelled: nothing changed.";UpdateReadouts();}}
 void OnEffectsChanged(){if(rendering)return;dirty=true;lookPreview?.Cancel();Refresh();gpu.Invalidate();UpdateViewportTrace(true);status.Text="Effects updated. They apply to the viewport and every render; save the project to keep them.";}
 void OnSceneEnvironmentChanged(object? sender,EventArgs args)
 {if(rendering)return;dirty=true;lookPreview?.Cancel();composition.Refresh();seq.SetSceneKeys(SceneLanes());gpu.Invalidate();UpdateReadouts();UpdateViewportTrace(true);status.Text=sceneEnvironment.SelectedElement switch{0=>"Sun updated.",1=>"Fog updated.",_=>"Air updated (Lit previews shafts and dust; Rendered refines their lighting)."}+" Save the project to keep it.";}
 void OnSceneKeysChanged()
 {
  RenderSettings.SceneKeys=sceneKeys.Animation;SyncMatchFeed();objectPanel?.Refresh();objectGizmo?.InvalidateVisual();
  if(sceneKeys.Edits!=seenSceneEdits)
  {
   if(groupingSceneEdits){if(sceneKeys.Edits>seenSceneEdits)groupedSceneEdits+=sceneKeys.Edits-seenSceneEdits;}
   else if(sceneKeys.Edits>seenSceneEdits)NoteUndoable(1);
   else WithdrawUndoable();
   seenSceneEdits=sceneKeys.Edits;
  }
  composition.Refresh();sceneEnvironment.Refresh();effectsPanel.Refresh();seq.SetSceneKeys(SceneLanes());if(rendering)return;
  if(!loadingKeys){dirty=true;if(sceneKeys.LastMessage.Length>0)status.Text=sceneKeys.LastMessage;}SyncSmooth();feelPanel.Sync();lookPreview?.Cancel();if(!loadingKeys)Refresh();gpu.Invalidate();UpdateViewportTrace(true);UpdateReadouts();
 }
 IReadOnlyList<SceneLane> SceneLanes()=>[..sceneKeys.Tracks.Select(t=>{var c=SceneKeyCatalog.Get(t.Property);return new SceneLane(c.Id,c.Label,[..t.Keys.Select(k=>new SceneLaneKey(k.TimeMs,k.Ease,SceneKeyRows.Format(c,k.Value)))],!SceneKeyCatalog.GateOpen(KeyValues(),c));})];
 void NoteUndoable(int source)=>historyOrder.Record(source);
 // A cancelled scene-key drag took its step back (SceneKeyEditor.CancelGesture): the combined order returns to how it was before it.
 void WithdrawUndoable()=>historyOrder.Withdraw();
 internal (int Undo,int Redo) UndoOrderForChecks=>(undoOrder.Count,redoOrder.Count);
 const int UndoOrderLimit=400;
 void RecordCompositionPreset(PresetKind kind,CompositionSettings before,CompositionSettings after)
 {
  if(rendering||LookPresets.Same(before,after,kind))return;presetUndo.Add((kind,before));if(presetUndo.Count>100)presetUndo.RemoveAt(0);presetRedo.Clear();NoteUndoable(3);
 }
 void RestoreCompositionPreset((PresetKind Kind,CompositionSettings Values) value)
 {RenderSettings.Composition=LookPresets.Copy(RenderSettings.Composition,value.Values,LookPresets.Fields(value.Kind));OnCompositionChanged(null,EventArgs.Empty);}
 void UndoCompositionPreset()
 {
  if(presetUndo.Count==0)return;var prior=presetUndo[^1];presetRedo.Add((prior.Kind,RenderSettings.CaptureComposition()));presetUndo.RemoveAt(presetUndo.Count-1);RestoreCompositionPreset(prior);Note("Preset undone.");
 }
 void RedoCompositionPreset()
 {
  if(presetRedo.Count==0)return;var next=presetRedo[^1];presetUndo.Add((next.Kind,RenderSettings.CaptureComposition()));presetRedo.RemoveAt(presetRedo.Count-1);RestoreCompositionPreset(next);Note("Preset restored.");
 }
 void UndoCompoundScene()
 {
  if(compoundSceneUndo.Count==0)return;var count=compoundSceneUndo[^1];compoundSceneUndo.RemoveAt(compoundSceneUndo.Count-1);compoundSceneRedo.Add(count);
  for(var i=0;i<count&&sceneKeys.CanUndo;i++)sceneKeys.Undo();
  Note(sceneKeys.LastMessage);
 }
 void RedoCompoundScene()
 {
  if(compoundSceneRedo.Count==0)return;var count=compoundSceneRedo[^1];compoundSceneRedo.RemoveAt(compoundSceneRedo.Count-1);compoundSceneUndo.Add(count);
  for(var i=0;i<count&&sceneKeys.CanRedo;i++)sceneKeys.Redo();
  Note(sceneKeys.LastMessage);
 }
 internal void UndoAny()
 {
  if(rendering)return;
  // Each history keeps its own recent steps: an entry whose step that history has since dropped is skipped, so Undo goes straight on
  // to the other history instead of answering "Nothing to undo".
  if(historyOrder.TakeUndo(s=>s switch{7=>compoundSceneUndo.Count>0&&sceneKeys.CanUndo,6=>speedUndo.Count>0,5=>visibilityUndo.Count>0,4=>skinUndo.Count>0,3=>presetUndo.Count>0,2=>movementUndo.Count>0,1=>sceneKeys.CanUndo,_=>editor.CanUndo}) is not { } source){status.Text="Nothing to undo.";return;}
  if(source==7)UndoCompoundScene();else if(source==6)UndoSpeed();else if(source==5)UndoVisibility();else if(source==4)UndoSkins();else if(source==3)UndoCompositionPreset();else if(source==2)UndoMovementPreset();else if(source==1){sceneKeys.Undo();Note(sceneKeys.LastMessage);}else{editor.Undo();Note(editor.LastMessage);}
 }
 internal void RedoAny()
 {
  // Only the combined history knows which redo branch is still valid after a different kind of edit.
  if(rendering)return;if(historyOrder.TakeRedo(s=>s switch{7=>compoundSceneRedo.Count>0&&sceneKeys.CanRedo,6=>speedRedo.Count>0,5=>visibilityRedo.Count>0,4=>skinRedo.Count>0,3=>presetRedo.Count>0,2=>movementRedo.Count>0,1=>sceneKeys.CanRedo,_=>editor.CanRedo}) is not { } source){status.Text="Nothing to redo.";return;}
  if(source==7)RedoCompoundScene();else if(source==6)RedoSpeed();else if(source==5)RedoVisibility();else if(source==4)RedoSkins();else if(source==3)RedoCompositionPreset();else if(source==2)RedoMovementPreset();else if(source==1){sceneKeys.Redo();Note(sceneKeys.LastMessage);}else{editor.Redo();Note(editor.LastMessage);}
 }
 // Ctrl+K (rebindable): key every animated property at the playhead with the value shown.
 internal void KeyAllScene(){if(rendering)return;if(!movementKeys.KeyAll())status.Text="Nothing is animated yet: click ◇ beside a Scene, Look or Camera property to animate it.";}
 void SceneKeyMenu(string? id,long t)
 {
  var menu=new ContextMenu{PlacementTarget=seq};void M(string header,Action action,bool enabled=true,ItemsControl? parent=null){var m=new MenuItem{Header=header,IsEnabled=enabled};m.Click+=(s,e)=>Act(()=>{action();Note(sceneKeys.LastMessage);});(parent??menu).Items.Add(m);}
  var label=id is null?"every property":SceneKeyCatalog.Get(id).Label;
  M($"Go to {Clock(t)}",()=>SeekTo(t));M(id is null?$"Delete the keys at {Clock(t)}":$"Delete this {label} key",()=>{if(id is null)sceneKeys.DeleteKeysAt(t);else sceneKeys.DeleteKey(id,t);});
  var ease=new MenuItem{Header=id is null?"Ease of the keys here":"Ease of this key"};foreach(var name in SceneKeyEase.All){var n=name;M(SceneKeyEase.Label(n),()=>sceneKeys.SetEase(id,t,n),true,ease);}if(id is null||!SceneKeyCatalog.Get(id).Stepped)menu.Items.Add(ease);
  menu.Items.Add(new Separator());if(id is not null){M($"Show {label} in Properties",()=>ShowSceneProperty(id));M($"Stop animating {label}",()=>sceneKeys.RemoveTrack(id));}
  M("Key animated properties at the playhead",KeyAllScene);menu.IsOpen=true;
 }
 // Opens the property's page and section and scrolls its row into view.
 internal void ShowSceneProperty(string id)
 {
  if(ObjectKeyCatalog.Target(id) is { } target){properties.Select("objects");objectPanel?.Select(target);objectPanel?.BringIntoView();return;}
  if(id.StartsWith(EffectKeyCatalog.BlindsPrefix,StringComparison.Ordinal)){properties.Select("camera");SetTab(1);effectsPanel.Keys.ToggleForChecks(EffectKeyCatalog.Id(EffectSwitches.BlindsIndex,false)).BringIntoView();return;}
  if(EffectKeyCatalog.IsEffect(id)){properties.Select("overlays");effectsPanel.Keys.ToggleForChecks(id).BringIntoView();return;}
  if(MovementKeyCatalog.IsMovement(id))
  {
   properties.Select("camera");SetTab(1);FrameworkElement? field=id.StartsWith("pov.",StringComparison.Ordinal)?feelPanel.RevealKey(id):movementKeys.ToggleForChecks(id);
   for(DependencyObject? d=field;d is not null;d=LogicalTreeHelper.GetParent(d))if(d is Expander e)e.IsExpanded=true;UpdateLayout();field?.BringIntoView();return;
  }
  var look=id.StartsWith("look.",StringComparison.Ordinal)||id.StartsWith("lens.",StringComparison.Ordinal);properties.Select(look?"look":"scene");var toggle=(look?composition.Keys:sceneEnvironment.Keys).ToggleForChecks(id);
  for(DependencyObject? d=toggle;d is not null;d=LogicalTreeHelper.GetParent(d))if(d is Expander e)e.IsExpanded=true;UpdateLayout();toggle.BringIntoView();
 }
 internal LookPreviewController? LookPreview=>lookPreview;
 internal void SetCompositionForChecks(CompositionSettings settings){RenderSettings.Composition=settings;OnCompositionChanged(composition,EventArgs.Empty);}
  async Task FocusGunAsync()
  {
   if(rendering||tab!=1||Current is not {FirstPersonWeapon:true} frame||gpu.ViewmodelContent is not { } model){Note("Use Player view with a visible weapon to focus the gun.");return;}
   var fov=gpu.ViewmodelFov;var depth=await gpu.PickGunFocusAsync();
   if(rendering||tab!=1||Current is not { } shown||shown.TimeMs!=frame.TimeMs||shown.Camera!=frame.Camera||shown.PovCharacterGuid!=frame.PovCharacterGuid||shown.Equipment!=frame.Equipment||gpu.ViewmodelFov!=fov||!ReferenceEquals(model,gpu.ViewmodelContent)){Note("The view changed while measuring gun focus. Pause on the frame and try again.");return;}
   if(depth is not { } cm||!double.IsFinite(cm)||cm<10||cm>100000){Note("No visible weapon surface is inside the manual focus range.");return;}
   composition.SetFocusDistanceCm(cm);Note($"Gun focus set to {cm/100:0.000} m.");
  }
  void FocusSelectedPlayer()
  {
   if(Current is not { } frame||tab==1||match.Sample(player,time) is not {Alive:true} target){Note("Use Free camera and select a living player to focus on.");return;}
   var depth=Vector3D.DotProduct(target.NativeRootCm-new Point3D(frame.Camera.X,frame.Camera.Y,frame.Camera.Z),NativeStage.CameraBasis(frame.Camera).Forward);
   if(depth<10||depth>100000){Note("The selected player is behind the camera or outside the focus range.");return;}composition.SetFocusDistanceCm(depth);Note($"Focus set to {match.Players[player].Label} · {depth/100:0.00} m.");
  }
 // Focus aids are drawn over the live viewport only; renders, exports and previews never include them.
 string? focusAidNote;
 void OnFocusAidChanged(int mode)
 {
  gpu.FocusAid=cleanView?0:mode;gpu.Invalidate();
  if(mode>0){focusAidNote=mode switch{1=>"Focus aid: green is sharp.",2=>"Blur map: red is in front of focus, teal behind; brighter is blurrier.",_=>"Light and dark bars mark what is sharp."}+" Viewport only.";status.Text=focusAidNote;}
  else if(focusAidNote is not null&&status.Text==focusAidNote){status.Text="Focus aid off.";focusAidNote=null;}
 }
 void SearchProperties(){if(looking||flyMode||flying)return;if(uiHidden)ToggleUi();if(!propertiesShown){propertiesShown=true;FitPanels();}properties.FocusSearch();}
 internal void SearchPropertiesForChecks()=>SearchProperties();
 void UpdateTitle(){var title=$"{(dirty?"* ":"")}{project.Name} — Valorant Director";if(title!=lastTitle){Title=title;lastTitle=title;titleBarProject.Text=$"{(dirty?"• ":"")}{project.Name}";}}
 void UpdateReadouts()
 {
  FlushKeyLists();
   sceneEnvironment.RefreshCamera();composition.RefreshGunFocusAvailability();
  updating=true;
  try
  {
   if(!timeField.IsKeyboardFocusWithin)timeField.Text=Clock(time);var round=match.RoundAt(time);var roundText=sandboxFeed is { } sbRound?$"Clip · {Plural(sbRound.Kills.Count,"kill")}":TimelineFeed.RoundText(match,time);if(roundShown!=roundText)
   {
    roundShown=roundText;roundLabel.Text=ShortRound(roundText);roundLabel.TextTrimming=TextTrimming.CharacterEllipsis;roundLabel.ToolTip=sandboxFeed is null&&!match.TeamsKnown&&match.TeamsUnknownReason.Length>0?match.TeamsUnknownReason:roundText;
    (string,string)? Team(char team)=>sandboxFeed is null&&match.TeamsKnown?(match.TeamName(team),round is null||!MatchTeams.Known(round.Attackers)?"":round.Attackers==team?"attacks":"defends"):null;
    strip.SetTeams(Team('A'),Team('B'));
   }
   var pose=ShownCamera;double[] v=[pose.X,pose.Y,pose.Z,pose.Pitch,pose.Yaw,pose.Roll];for(var i=0;i<6;i++){if(!poseFields[i].IsKeyboardFocusWithin)poseFields[i].Text=v[i].ToString(i<3?"0.0":"0.00",System.Globalization.CultureInfo.InvariantCulture);poseFields[i].IsReadOnly=tab!=0;}
   lens.SetValue(pose.Fov);lens.IsEnabled=!rendering;var focal=18/Math.Tan(Math.Max(1,pose.Fov)*Math.PI/360);lensLabel.Text=$"Field of view {pose.Fov:0.#}°  ·  {focal:0} mm lens";SyncFrameShape();
   var p=match.Players[player];var kills=match.Kills.Count(k=>k.Killer==player);var deaths=match.Deaths.Count(k=>k.Victim==player);var band=match.PovKindAt(player,time);
   var agent=p.AgentNameInferred?$"{p.AgentName} (display name inferred from the codename)":p.AgentName==p.AgentCodename?$"{p.AgentName} (agent codename; display name not resolved in this build)":p.AgentName;
   var teamText=MatchTeams.Known(p.Team)?$"{match.TeamName(p.Team)}{(p.TeamInferred?" (inferred)":"")}":"Team unknown";
   playerInfo.Text=$"{p.Label}{(p.IsRecordingPlayer?"  ·  recording player":"")}\nAgent: {agent}  ·  {teamText}\nKills {kills}  ·  Deaths {deaths}\nPlayer view now: {(band switch{PovKind.CameraAndWeapon=>"POV + weapon (validated span)",PovKind.CameraOnly=>GeneralPovWeapon.Supports(match.EquipmentAt(player,time))?"recorded camera + animated weapon":"recorded camera (ability / no supported weapon)",_=>"no recorded POV"})}";
   var f=Current;var camera=tab==1?$"Camera: {f?.MotionEvidence}":followPath?$"Camera: {editor.Active.Name} (authored)":"Camera: your free camera (authored)";
   replayInfo.Text=f is null?"":$"{Clock(time)}  ·  {(round is null?"before round 1":$"round {round.Number}")}\n{(tab==1?$"Weapon: {PresentationBindings.EquipmentLabel(f)}{(f.Magazine>=0?$" ({f.Magazine}/{f.Reserve})":"")}":"Free camera (no player weapon layer)")}\n{camera}\n{MapInfoLine} Body animations and reconstructed POV weapon poses are inferred.";
   var q=RenderSettings.Quality;renderSummary.Text=$"{RenderSettings.Qualities[q].Label} · {RenderSettings.SizeLabel}"+(q>0?$" · {RenderSettings.Looks[RenderSettings.Look]} look":"")+$"\n{RenderSettings.Qualities[q].Detail}";
   modeChip.Text=tab==0?"SHOT CAMERA · "+editor.Active.Name.ToUpperInvariant():"PLAYER CAMERA · "+TimelineInk.Agent(p.Label).ToUpperInvariant()+" "+TimelineInk.Tag(p.Label)+(f?.AimCamera is not null?" · SMOOTHED":"")+(f?.Feel is not null?" · POV FEEL":"");
   var add=Keybinds.Describe(KeyAction.AddKey);
   viewportTip.Text=tab==0?(flyMode?$"Fly mode · {Keybinds.Describe(KeyAction.ToggleUi)} or Esc to leave":followPath?"Following keys":""):f?.AnimationRule==GeneralPovWeapon.Rule?GeneralPovWeapon.AbilitySelector?.Invoke(f) is not null?"Recorded camera + equipped ability":"Recorded camera + equipped weapon":band switch{PovKind.CameraAndWeapon=>"Recorded view + weapon",PovKind.CameraOnly=>"Recorded camera · ability or weapon pose unavailable",_=>"No recorded POV here"};
   followSwitch.IsChecked=followPath;var smoothText=SmoothStatus();if(smoothReadout.Text!=smoothText)smoothReadout.Text=smoothText;var povView=tab==1||f?.ActorView is not null;feelPanel.ShowLive(povView?f:null,lastFeel,povView);
   if(f?.ActorView is { } actorView)
   {
    var actorName=RenderSettings.Composition.Objects?.FirstOrDefault(o=>o.Id==actorView.Id)?.Name??actorView.Agent;
    if(tab==1)
    {
     var kdLine=sandboxFeed is { } sbInfo&&sbInfo.IndexOfActor(actorView.Id) is var sIdx and >=0?$"\nKills {sbInfo.Players[sIdx].Kills}  ·  Deaths {sbInfo.Players[sIdx].Deaths}":"";
     playerInfo.Text=$"{actorName}\n{actorView.Agent} · {SceneActors.WeaponName(actorView.Weapon)}{kdLine}";
     modeChip.Text="PLAYER CAMERA · "+actorName.ToUpperInvariant()+(f.Feel is not null?" · POV FEEL":"");viewportTip.Text="Actor POV";
    }
   }
   if(OutsideView){viewportTip.Text=PlayerCameraView==PlayerView.Follow?"Follow":"Wide";if(SelectedActor is { } followed)modeChip.Text="PLAYER CAMERA · "+followed.Name.ToUpperInvariant();}
   SyncWhatShows();SyncCameraOwner(round);undoButton.IsEnabled=undoOrder.Count>0;redoButton.IsEnabled=redoOrder.Count>0;
   var glyph=playing?pauseGlyph:playGlyph;if(!ReferenceEquals(playButton.Content,glyph))playButton.Content=glyph;
   UpdateTitle();
   lookAt?.Sync(editor.Active.LookAt);
   if(boneCamera is not null){boneCamera.SetOwner(editor.Active.Id);boneCamera.Sync(editor.Active.BoneAttachment,tab==0&&followPath,editor.AttachmentResolved,rendering||tab!=0);}Props.RefreshHeaders(cameraPageRoot);
   readout.Text=$"{Clock(time)} · {(tab==0?editor.Active.Name+" · "+Plural(editor.Active.Keys.Count,"key"):(f?.ActorView is { } av?RenderSettings.Composition.Objects?.FirstOrDefault(o=>o.Id==av.Id)?.Name:p.Label)+(f is null||OutsideView?"":" · "+PresentationBindings.EquipmentLabel(f)))} · speed {speed:0.##}x{(seq.ActiveLoop is not null?" · loop":seq.LoopEnabled?" · loop incomplete":"")}";
  }
  finally{updating=false;}
 }
 void SetTab(int t){if(rendering||t==tab)return;SetTabCore(t);dirty=true;}
 internal void SelectTab(int t)=>SetTab(t);internal void ToggleUiForChecks()=>ToggleUi();
 // Switching tabs never moves the free camera: it stays where the user left it ("Free camera from this player's view" copies the POV).
 void SetTabCore(int t)
 {
   if(rendering)return;tab=t;gpu.AuthoredCamera=t==0;project.ActiveTab=t==0?CineProject.TabShot:CineProject.TabPlayer;
   SyncCameraKind();SyncPanelSizes();
  if(t==1){StopFly();if(flyMode)ToggleUi();EndLook();pathPlayback=false;}
  UpdateCoverage();RebuildCampaths();RebuildKeys();Refresh();
 }
 void UpdateCoverage()
 {
  if(playing&&RecordedPovRange() is { } recorded&&!recorded.ContainsFrame(time))
   SeekTo(recorded.StartPlaying(time,project.WorkArea,seq.ActiveLoop));
  if(SelectedActor is { } actor){
   var list=new List<TimelineBand>();
   if(SceneActors.TrackSpan(actor) is { } span)list.Add(new(span.StartMs,span.EndMs,PovKind.CameraAndWeapon));
   else list.AddRange(editor.Shots.Where(s=>s.PovActorId==actor.Id&&s.Keys.Count>=2).Select(s=>new TimelineBand(s.Keys[0].TimeMs,s.Keys[^1].TimeMs,PovKind.CameraAndWeapon)));
   seq.SetCoverage(list,"POV · "+actor.Name);return;
  }
  seq.SetCoverage([..match.PovBands(player).Select(b=>new TimelineBand(b.StartMs,b.EndMs,b.Kind))],"POV · "+TimelineInk.Agent(match.Players[player].Label)+" "+TimelineInk.Tag(match.Players[player].Label));
 }
 internal void SelectPlayer(int index)
 {
  if(rendering||index<0||index>=match.Players.Count)return;player=index;project.SelectedActorId=null;project.SelectedPlayer=index;dirty=true;seq.SelectedPlayer=index;SyncPlayerStrip();momentsPanel.SetSelectedPlayer(index);UpdateCoverage();Refresh();
 }
 internal void TakeOverFromPlayer()
 {
  if(rendering)return;var view=tab==1&&Current is not null?ShownCamera:ActorPovAt(time)?.Camera??clip.SeekPov(match,player,time,project.PlayerCameraFov).Camera;
  freePose=view with{Fov=Math.Clamp(view.Fov,10,150),Roll=0};followPath=false;pathPlayback=false;cinematicReturn=null;if(tab!=0)SetTabCore(0);else Refresh();dirty=true;
  status.Text="Free camera starts from "+(SelectedActor?.Name??match.Players[player].Label)+"'s view.";
 }
 void MoveFree(CameraPose pose,bool refreshCamera=true)
 {
  if(tab!=0||rendering)return;if(followPath){followPath=false;pathPlayback=false;cinematicReturn=null;}
   CameraMath.ValidatePose(pose);if(freePose.Fov!=pose.Fov){project.ShotCameraFov=pose.Fov;dirty=true;}freePose=pose;if(refreshCamera)RefreshCameraPose();
 }
 void RestoreShotPose(CameraPose pose){CameraMath.ValidatePose(pose);dirty=true;if(tab==0)MoveFree(pose);else{freePose=pose;project.ShotCameraFov=pose.Fov;Refresh();}}
 bool tagsVisible=true,campathsVisible=true;
 void ChangeTags(bool on){if(updating||rendering)return;sceneKeys.ChangeValue(tagsVisible,on,v=>{tagsVisible=v;updating=true;try{showTags.IsChecked=v;}finally{updating=false;}Refresh();},"Player tags updated.");}
 void ChangeCampaths(bool on){if(updating||rendering)return;sceneKeys.ChangeValue(campathsVisible,on,v=>{campathsVisible=v;gpu.ShowCampaths=v&&!cleanView;updating=true;try{showCampaths.IsChecked=v;}finally{updating=false;}Refresh();},"Camera path overlay updated.");}
 // Clean playback (CleanPlayback.cs): a per-user Studio setting, not project content, so it is not an undo step and never marks the project unsaved.
 static string CleanPlaybackTip=>"While Play cinematic runs, hide camera path lines, player tags, the object gizmo, the focus aid and the mode chip. Pause, stop or the camera's end shows them again exactly as they were. Your overlay settings are not changed."+(CleanPlayback.Off?" (MVM_CLEAN_PLAYBACK_OFF=1 is set: overlays stay visible.)":"");
 MenuItem CleanPlaybackMenu(){cleanPlaybackItem=new MenuItem{Header="Hide overlays during cinematic",IsCheckable=true,IsChecked=autoHideOverlays,ToolTip=CleanPlaybackTip};cleanPlaybackItem.Click+=(s,e)=>SetAutoHideOverlays(cleanPlaybackItem.IsChecked);return cleanPlaybackItem;}
 void SetAutoHideOverlays(bool on)
 {
  if(updating)return;var error=on==autoHideOverlays?null:StudioPreferences.SetAutoHideOverlaysInCinematic(on);autoHideOverlays=on;
  updating=true;try{cleanPlaybackBox.IsChecked=on;if(cleanPlaybackItem is not null)cleanPlaybackItem.IsChecked=on;}finally{updating=false;}SyncCleanPlayback(true);
  status.Text=(on?"Overlays hide while a cinematic plays.":"Overlays stay visible while a cinematic plays.")+(error is null?"":" Not saved for next time: "+error);
 }
 // Applies the clean state when it changes. Overlays are hidden here and in Refresh; settings stay, so leaving it just redraws them.
 void SyncCleanPlayback(bool refresh)
 {
  var clean=CleanPlayback.Active(autoHideOverlays,playing,pathPlayback,rendering);if(clean==cleanView)return;cleanView=clean;
  gpu.ShowCampaths=campathsVisible&&!clean;gpu.FocusAid=clean?0:composition.FocusAid;if(objectGizmo is not null)objectGizmo.Visibility=clean?Visibility.Collapsed:Visibility.Visible;hint.Opacity=clean?0:1;hintClean=clean;
  // A notification still fading from before Play is cleared; new ones during the cinematic (a key added with Mouse 3) still show.
  if(clean){if(tags.Visibility==Visibility.Visible){tags.Visibility=Visibility.Collapsed;tags.Clear();}crosshair.Visibility=Visibility.Collapsed;if(gameHud.Visibility==Visibility.Visible){gameHud.Visibility=Visibility.Collapsed;gameHud.Clear();}pivotMarker.Clear();toast.BeginAnimation(OpacityProperty,null);toast.Opacity=0;}
  gpu.Invalidate();if(refresh&&!clean&&!rendering)Refresh();
 }
 void ChangeCrosshair(bool on){if(updating||rendering)return;sceneKeys.ChangeValue(project.Crosshair.Enabled,on,v=>{project.Crosshair.Enabled=v;dirty=true;updating=true;try{showCrosshair.IsChecked=v;}finally{updating=false;}Refresh();},"Crosshair updated.");}
 void ChangeGameHud(bool on){if(updating||rendering)return;sceneKeys.ChangeValue(project.ShowGameHud,on,v=>{project.ShowGameHud=v;dirty=true;updating=true;try{showGameHud.IsChecked=v;}finally{updating=false;}Refresh();},"Game HUD updated.");}
 internal double PlayerCameraFov=>project.PlayerCameraFov;
 internal string[] PropertySectionsForChecks=>properties.Ids;internal void ShowPropertySection(string id)=>properties.Select(id);
 internal PropertiesHost Properties=>properties;internal CompositionPanel Composition=>composition;internal SceneEnvironmentPanel SceneEnvironment=>sceneEnvironment;
 const double DefaultCameraFov=CineProject.DefaultFov;
 // Level view: roll 0 and the project's default lens on the live Free camera only. No key, no project field (ShotCameraFov keeps its value
 // until a save captures the live lens, as for any flight), no unsaved mark and no undo step. A campath being followed hands over at its
 // levelled view, as flying does. The Player view is the recorded view and is left alone.
 internal void LevelLiveView()
 {
  if(rendering)return;if(tab!=0){status.Text="Level view works on the Free camera; the Player view shows the recorded view.";return;}
  var shown=ShotPose(time);var level=CameraLevel.Of(shown);rollVelocity=0;
  if(level==shown&&!followPath){status.Text=$"The view is already level (roll 0°, {CineProject.DefaultFov:0.#}° lens).";return;}
  followPath=false;pathPlayback=false;cinematicReturn=null;freePose=level;RefreshCameraPose();UpdateReadouts();
  status.Text=$"View levelled: roll 0°, {CineProject.DefaultFov:0.#}° lens (was {shown.Roll:0.#}°, {shown.Fov:0.#}°). No key or undo step.";
 }
 const string BugReportUrl="https://github.com/Junjie222/val-director/issues/new/choose";
 void CopyDiagnosticDetails()
 {
  var details=CrashReporter.RedactPaths(CrashReporter.SystemSummary()+Environment.NewLine+"Replay: "+CrashReporter.ReplayText);
  CrashReporter.Copy(details);status.Text="Diagnostic details copied (paths redacted).";Toast("Diagnostic details copied");
 }
 void OpenLogsFolder()
 {
  var folder=CrashReporter.LogsFolder;
  try{Directory.CreateDirectory(folder);Process.Start(new ProcessStartInfo(folder){UseShellExecute=true})?.Dispose();status.Text="Opened logs folder.";}
  catch(Exception error)when(error is IOException or UnauthorizedAccessException or System.ComponentModel.Win32Exception or InvalidOperationException){status.Text="Could not open logs folder: "+error.Message;}
 }
 void ReportBug()
 {
  try{Process.Start(new ProcessStartInfo(BugReportUrl){UseShellExecute=true})?.Dispose();status.Text="Opened bug report page.";}
  catch(Exception error)when(error is System.ComponentModel.Win32Exception or InvalidOperationException or FileNotFoundException){status.Text="Could not open browser: "+error.Message;}
 }
 void ShowAbout()
 {
  var rev=CrashReporter.ReleaseRevision();var version=rev is null?AppVersion.Text:$"{AppVersion.Text} ({rev})";
  var text=$"Valorant Director {version}{Environment.NewLine}{Environment.NewLine}{CrashReporter.RedactPaths(CrashReporter.SystemSummary())}";
  if(NativePlacement.Offscreen){status.Text="Valorant Director "+version;return;}
  MessageBox.Show(this,text,"About Valorant Director",MessageBoxButton.OK,MessageBoxImage.Information);
 }
 void ApplyCameraDefaultsState(CameraDefaultsState v)
 {
  EffectSwitches.Current=EffectSwitches.Current with{Blinds=v.Blinds};
  project.PovFeel=v.Feel.ToStored();
  project.SmoothView=new CineSmoothView{Enabled=v.Smooth.Enabled,Tightness=v.Smooth.Tightness,Stabilization=v.Smooth.Stabilization,StrafeTilt=v.Smooth.StrafeTiltDeg,TrueAimCrosshair=v.Smooth.TrueAimCrosshair};
  project.PlayerCameraFov=v.PlayerFov;
  if(v.ResetFree)RestoreShotPose(v.FreePose);
  else dirty=true;
  effectsPanel.Refresh();OnMovementEdited();
 }
 internal void ResetCameraDefaults()
 {
  if(rendering)return;
  var cameraKeys=sceneKeys.Tracks
   .Where(t=>t.Property.StartsWith("smooth.",StringComparison.Ordinal)||t.Property.StartsWith("pov.",StringComparison.Ordinal)||t.Property.StartsWith(EffectKeyCatalog.BlindsPrefix,StringComparison.Ordinal))
   .SelectMany(t=>t.Keys.Select(k=>(t.Property,k.TimeMs)))
   .ToArray();
  var resetFree=tab==0;var beforePose=resetFree?ShownPose():freePose;var afterPose=resetFree?beforePose with{Fov=DefaultCameraFov,Roll=0}:freePose;
  var beforeState=new CameraDefaultsState(EffectSwitches.Current.Blinds,FeelSettings,SmoothSettings,project.PlayerCameraFov,resetFree,beforePose);
  var afterState=new CameraDefaultsState(EffectSwitches.Default.Blinds,FeelSettings.ResetRange(0,PovFeelSettings.Enable),SmoothViewSettings.Default,DefaultCameraFov,resetFree,afterPose);
  groupingSceneEdits=true;groupedSceneEdits=0;
  try
  {
   if(cameraKeys.Length>0)sceneKeys.DeleteMany(cameraKeys);
   if(beforeState!=afterState)sceneKeys.ChangeValue(beforeState,afterState,ApplyCameraDefaultsState,"Camera back to default.");
  }
  finally{groupingSceneEdits=false;}
  if(groupedSceneEdits==1)NoteUndoable(1);
  else if(groupedSceneEdits>1){compoundSceneUndo.Add(groupedSceneEdits);if(compoundSceneUndo.Count>100)compoundSceneUndo.RemoveAt(0);compoundSceneRedo.Clear();NoteUndoable(7);}
  groupedSceneEdits=0;
  OnMovementEdited();status.Text="Camera back to default.";
 }
 internal void SetLens(double fov)
 {
  if(rendering)return;fov=Math.Clamp(fov,10,150);if(tab==0&&followPath&&editor.Active.BoneAttachment is not null){editor.SetFollowedLens(time,fov,freePose);Refresh();return;}
  if(lens.DragGesture is not null&&!Equals(historyLensGesture,lens.DragGesture)){historyLensGesture=lens.DragGesture;dirtyBeforeDrag=dirty;}
  if(tab==0)sceneKeys.ChangeValue(ShownPose().Fov,fov,v=>{if(tab==0)MoveFree(ShownPose() with{Fov=v});else{freePose=freePose with{Fov=v};project.ShotCameraFov=v;dirty=true;Refresh();}},"Free camera lens updated.",lens.DragGesture);
  else sceneKeys.ChangeValue(project.PlayerCameraFov,fov,v=>{project.PlayerCameraFov=v;dirty=true;Refresh();},"Player view lens updated.",lens.DragGesture);
 }
 object? historyLensGesture;
 void SetFollow(bool on){if(rendering)return;if(on&&editor.Active.Keys.Count==0&&editor.Active.BoneAttachment is null){status.Text="This camera has no keys yet: press "+Keybinds.Describe(KeyAction.AddKey)+" to drop one.";return;}if(on&&!followPath)cinematicReturn=freePose;if(!on&&Current is { } f&&tab==0){freePose=f.Camera;cinematicReturn=null;}followPath=on;if(!on)pathPlayback=false;Refresh();}
 void FitRound(){if(sandboxFeed is { } sb)seq.Fit(sb.ClipStartMs,sb.ClipEndMs);else if(match.RoundAt(time) is { } r)seq.Fit(r.StartMs,r.EndMs);else seq.Fit(0,match.Rounds.Count>0?match.Rounds[0].EndMs:match.DurationMs);}
 void FitFull(){if(sandboxFeed is { } sb)seq.Fit(sb.ClipStartMs,sb.ClipEndMs);else seq.Fit(0,match.DurationMs);}
 static long? ParseTime(string text)
 {
  text=text.Trim().TrimEnd('s').Trim();var inv=System.Globalization.CultureInfo.InvariantCulture;
  if(text.Contains(':')){var parts=text.Split(':');if(parts.Length==2&&int.TryParse(parts[0],out var m)&&double.TryParse(parts[1],System.Globalization.NumberStyles.Float,inv,out var s))return(long)Math.Round((m*60+s)*1000);return null;}
  return double.TryParse(text,System.Globalization.NumberStyles.Float,inv,out var sec)?(long)Math.Round(sec*1000):null;
 }
 // A click on the viewport (or a mouse binding) applies a pose field the user edited, then gives the keyboard back to the camera.
 void LeaveFields(){if(Keyboard.FocusedElement is TextBox box&&poseFields.Contains(box)&&FieldsEdited())CommitPose();var wasTyping=Typing;FocusViewport();if(wasTyping)UpdateReadouts();}
 bool FieldsEdited(){var p=ShownCamera;double[] v=[p.X,p.Y,p.Z,p.Pitch,p.Yaw,p.Roll];for(var i=0;i<6;i++)if(poseFields[i].Text!=v[i].ToString(i<3?"0.0":"0.00",System.Globalization.CultureInfo.InvariantCulture))return true;return false;}
 void CommitPose()
 {
  if(tab!=0||!FieldsEdited())return;var v=new double[6];var inv=System.Globalization.CultureInfo.InvariantCulture;
  for(var i=0;i<6;i++)if(!double.TryParse(poseFields[i].Text,System.Globalization.NumberStyles.Float,inv,out v[i])){status.Text="Enter numbers only.";return;}
  var current=ShownPose();var next=new CameraPose(v[0],v[1],v[2],v[4],v[3],v[5],current.Fov);if(next!=current)Act(()=>{CameraMath.ValidatePose(next);sceneKeys.ChangeValue(current,next,RestoreShotPose,"Free camera transform updated.");});
 }
 // ---- playback
 RecordedPovPlayback? RecordedPovRange()=>tab==1&&!pathPlayback&&project.SelectedActorId is not null
  ?RecordedPovPlayback.For(SelectedActor,editor.Shots,match.DurationMs):null;
 internal void TogglePlay(){if(rendering)return;if(playing)StopPlayback();else StartPlayback();}
 void StartPlayback()
 {
   if(rendering)return;objectPanel?.StopDeathPreview();lookPreview?.Cancel();StopViewportTrace();
   if(RecordedPovRange() is { } recorded)time=recorded.StartPlaying(time,project.WorkArea,seq.ActiveLoop);
   else{if(time>=match.DurationMs)time=0;if(!pathPlayback&&seq.ActiveLoop is { } loop&&time>=loop.EndMs)time=loop.StartMs;}
   RestartPlayClock(time);if(!playing){playing=true;gpu.ExposureAdapting=true;}animations?.Suspend();UpdateAudioPreview(true,time,speed,forceSeek:true,resetListenerEpoch:false);SyncPresentationTimer();SyncInteractionPreview();SyncCleanPlayback(true);UpdateReadouts();
 }
  internal void StopPlayback(){PauseAudio();if(!playing)return;playing=false;gpu.ExposureAdapting=false;pathPlayback=false;SyncPresentationTimer();clock.Stop();SyncInteractionPreview();gpu.Invalidate();RefreshPropertyUi();SyncCleanPlayback(true);if(Current is { } f)lookPreview?.Request(f);UpdateViewportTrace();}
 long lastAdvance=-1;internal int PlaybackFramesForChecks {get;private set;}
 void OnPlaybackFrame()
 {
  var elapsed=clock.ElapsedMilliseconds;var advances=elapsed!=lastAdvance;
  // When playback advances, its new frame can present the new camera too.
  if(flying)OnFly(refreshCamera:!advances);
  if(!advances)return;var t=movie is null?playFrom+(long)Math.Round(elapsed*speed):movie.Advance((elapsed-Math.Max(0,lastAdvance))*speed).TimeMs;lastAdvance=elapsed;PlaybackFramesForChecks++;
  // Loop: at or past the out point playback goes back to the in point (Play cinematic owns the playhead; a scrub drag is never fought).
  var recorded=RecordedPovRange();
  if(recorded is not null&&seq.IsScrubbing)return;
  var activeLoop=recorded is { } span?span.IntersectLoop(seq.ActiveLoop):seq.ActiveLoop;
  if(!pathPlayback&&!seq.IsScrubbing&&activeLoop is { } loop&&PlaybackLoop.Advance(time,t,loop) is var wrapped&&wrapped!=t){RestartPlayClock(wrapped);LoopWraps++;SetTime(wrapped);UpdateAudioPreview(true,wrapped,speed,forceSeek:true);return;}
  var end=pathPlayback&&editor.Active.Keys.Count>=2?editor.Active.Keys[^1].TimeMs:recorded?.EndMs??match.DurationMs;if(t>=end){SetTime(end);var path=pathPlayback;StopPlayback();if(path)status.Text="Cinematic finished. "+Keybinds.Describe(KeyAction.Stop)+" gives the free camera back.";return;}SetTime(t);
 }
 internal void SetSpeed(double v){speed=v;if(playing)RestartPlayClock(time,keepRun:true);UpdateAudioPreview(playing&&!rendering,time,speed,forceSeek:true,resetListenerEpoch:false);SyncSpeedButtons();UpdateReadouts();}
 string roundShown="";
 // A speed without its own button shows beside them.
 void SyncSpeedButtons(){double[] all=[.25,.5,1,2,4];var listed=false;for(var i=0;i<speedButtons.Length;i++){var on=Math.Abs(all[i]-speed)<1e-9;listed|=on;speedButtons[i].FontWeight=on?FontWeights.SemiBold:FontWeights.Normal;speedButtons[i].Background=on?TimelineInk.B(0xFF1C4A82):Brushes.Transparent;}customSpeed.Text=ReplaySpeed.Number(speed);speedLabel.Text=listed?"▾":$"{speed:0.##}x ▾";}
 internal void PlayCinematic()
 {
  if(rendering)return;if(editor.Active.Keys.Count<2&&editor.Active.BoneAttachment is null){status.Text="A camera needs at least 2 keys to play: fly and press "+Keybinds.Describe(KeyAction.AddKey)+" at two moments.";return;}
  if(tab!=0){SetTabCore(0);dirty=true;}if(!followPath)cinematicReturn=freePose;followPath=true;pathPlayback=true;StopPlaybackOnly();if(editor.Active.Keys.Count>=2)time=editor.Active.Keys[0].TimeMs;StartPlayback();status.Text="Playing "+editor.Active.Name+".";
 }
  void StopPlaybackOnly(){PauseAudio();if(!playing)return;playing=false;gpu.ExposureAdapting=false;SyncPresentationTimer();clock.Stop();SyncInteractionPreview();SyncCleanPlayback(true);}
 // Stop / restore: stop playback and the cinematic and give the free camera back where it was before Play cinematic.
 internal void StopAndRestore(){if(rendering)return;var was=playing||followPath||pathPlayback;StopPlayback();var restored=false;if(followPath||pathPlayback){followPath=false;pathPlayback=false;if(cinematicReturn is { } r){freePose=r;restored=true;}cinematicReturn=null;}Refresh();status.Text=restored?"Stopped. Free camera back where it was.":was?"Stopped.":"Nothing to stop.";}
 void ReturnToPath(){if(rendering)return;if(editor.Active.Keys.Count==0&&editor.Active.BoneAttachment is null){status.Text="No keys yet.";return;}if(!followPath)cinematicReturn=freePose;followPath=true;Refresh();status.Text="Camera on its keys. Fly or "+Keybinds.Describe(KeyAction.Stop)+" to take over.";}
 // ---- loop, event navigation and moments
 void OnLoopChanged(CineLoop? state)
 {
  project.Loop=state;dirty=true;UpdateLoopUi();UpdateReadouts();string In()=>Keybinds.Describe(KeyAction.SetLoopIn);string Out()=>Keybinds.Describe(KeyAction.SetLoopOut);
  status.Text=state is null?"Loop cleared.":state.Range is { } r?(state.Enabled?$"Loop on: {Clock(r.StartMs)} – {Clock(r.EndMs)} ({r.DurationMs/1000d:0.###} s). Playback goes back to the in point at the out point; renders still use the work area.":$"Loop off (in {Clock(r.StartMs)}, out {Clock(r.EndMs)} kept).")
   :state is {StartMs:{ } a,EndMs:{ } b}?$"Loop in {Clock(a)} and out {Clock(b)} are under {PlaybackLoop.MinMs} ms apart; the loop will not run.":state.StartMs is { } s?$"Loop in at {Clock(s)}. Set the out point ({Out()}) to close it.":$"Loop out at {Clock(state.EndMs!.Value)}. Set the in point ({In()}) to close it.";
 }
 // The loop was switched on or its range set while on: a playhead outside it goes to the in point,
 // except while Play cinematic owns the playhead.
 void BringIntoLoop()
 {
  if(rendering||pathPlayback)return;
  var loop=RecordedPovRange() is { } recorded?recorded.IntersectLoop(seq.ActiveLoop):seq.ActiveLoop;
  if(loop is not null&&!loop.Contains(time))SeekTo(loop.StartMs);
 }
 void WorkAreaToLoop(){status.Text=seq.WorkAreaToLoop()?$"Work area set to the loop: {Clock(seq.WorkArea.StartMs)} – {Clock(seq.WorkArea.EndMs)}.":"No loop to copy: set its in and out points first.";}
 void UpdateLoopUi()
 {
  if(loopButton is null)return;
  if(seq.LoopEnabled){var running=seq.ActiveLoop is not null;loopButton.Foreground=running?Res("Play",76,194,90):new SolidColorBrush(Color.FromRgb(0xE8,0xB8,0x4A));loopButton.Background=new SolidColorBrush(running?Color.FromArgb(0x38,0x4C,0xC2,0x5A):Color.FromArgb(0x30,0xE8,0xB8,0x4A));}
  else{loopButton.ClearValue(ForegroundProperty);loopButton.ClearValue(BackgroundProperty);}
 }
 // Next / previous kill (selected player) or match event: the playhead goes 2 s before it, like a marker click.
 internal void StepEvent(bool kills,int direction)
 {
  if(rendering)return;
  if(sandboxFeed is { } sb)
  {
   var sel=SelectedSandboxIndex;
   var sbTimes=kills?sb.KillTimes(sel):sb.AllKillTimes();var sbWho=sb.Name(sel);
   if(sbTimes.Length==0){status.Text=$"{sbWho} has no kills in this clip.";return;}
   if(MatchMoments.Step(sbTimes,time,direction) is not { } st){status.Text=kills?$"No {(direction<0?"earlier":"later")} kill by {sbWho}.":$"No {(direction<0?"earlier":"later")} clip kill.";return;}
   SeekTo(Math.Max(0,st-MatchMoment.LeadMs));seq.Reveal(time,st);
   status.Text=$"Kill {Array.IndexOf(sbTimes,st)+1} of {sbTimes.Length}: {sb.KillText(st,sel,kills)} at {Clock(st)} · playhead 2 s before";
   return;
  }
  var times=kills?MatchMoments.KillTimes(match,player):MatchMoments.EventTimes(match);var who=MatchMoments.Name(match,player);
  if(times.Length==0){status.Text=$"{who} has no kills in this replay.";return;}
  if(MatchMoments.Step(times,time,direction) is not { } t){status.Text=kills?$"No {(direction<0?"earlier":"later")} kill by {who}.":$"No {(direction<0?"earlier":"later")} match event.";return;}
  SeekTo(Math.Max(0,t-MatchMoment.LeadMs));seq.Reveal(time,t);
  status.Text=$"{(kills?"Kill":"Event")} {Array.IndexOf(times,t)+1} of {times.Length}: {EventText(t,kills)} at {Clock(t)} · playhead 2 s before";
 }
 string EventText(long t,bool kills)
 {
  var k=match.Deaths.FirstOrDefault(k=>k.TimeMs==t&&(!kills||k.Killer==player));if(k is {Killer:<0})return MatchMoments.Name(match,k.Victim)+" died, killer unknown";if(k is not null)return $"{MatchMoments.Name(match,k.Killer)} › {MatchMoments.Name(match,k.Victim)} ({k.Weapon}{(k.Headshot?", headshot":"")})";
  var e=match.TimelineEvents.FirstOrDefault(e=>e.TimeMs==t);return e is null?"event":e.Kind switch{MatchEventKind.SpikePlant=>$"spike planted by {MatchMoments.Name(match,e.Player)}",MatchEventKind.SpikeDefuse=>$"spike defused by {MatchMoments.Name(match,e.Player)}",MatchEventKind.Ultimate=>$"ultimate by {MatchMoments.Name(match,e.Player)}",_=>e.Kind.ToString()};
 }
 // Frame stepping with the camera held (FrameStep.cs): playback pauses first; a campath being followed in the Free camera becomes the free
 // camera at the pose it shows, so the view does not move. The Player view keeps showing the recorded view at the new time.
 void HoldCamera()
 {
  if(playing)StopPlayback();if(tab!=0||!followPath)return;var shown=ShotPose(time);followPath=false;pathPlayback=false;cinematicReturn=null;
  if(freePose.Fov!=shown.Fov){project.ShotCameraFov=shown.Fov;dirty=true;}freePose=shown;
 }
 string Held=>tab==0?" · camera held":"";
 internal void StepFrame(int direction)
 {
  if(rendering)return;HoldCamera();var rate=RenderSettings.FrameRate;var ramp=TimeCurve.Active(RenderSettings.TimeCurve);var rateSpeed=ramp?1:RenderSettings.Speed;var anchor=seq.WorkArea.StartMs;
  if((StepPlan(direction,rate)??FrameStep.RenderFrame(time,direction,rate,rateSpeed,anchor,match.DurationMs)) is not { } stop){Refresh();status.Text=direction<0?"No earlier frame: the playhead is at the start of the replay.":"No later frame: the playhead is at the end of the replay.";return;}
  SeekTo(stop.TimeMs);seq.Reveal(time,time);var fps=rate.Value.ToString("0.###",System.Globalization.CultureInfo.InvariantCulture);
  status.Text=$"{Clock(time)} · frame {stop.Index:N0} from the work-area start at {fps} fps"+(rateSpeed!=1?$" ({ReplaySpeed.Display(rateSpeed)})":"")+Held;
 }
 internal void StepSample(int direction)
 {
  if(rendering)return;HoldCamera();var samples=match.SampleTimes(player);var who=MatchMoments.Name(match,player);
  if(FrameStep.RecordedSample(samples,time,direction,match.DurationMs) is not { } stop){Refresh();status.Text=$"No {(direction<0?"earlier":"later")} recorded sample for {who}.";return;}
  SeekTo(stop.TimeMs);seq.Reveal(time,time);status.Text=$"{Clock(time)} · recorded sample {stop.Index+1:N0} of {samples.Count:N0} for {who}"+Held;
 }
 void SelectMoment(MatchMoment m){momentsPanel.Select(m.Id);seq.SelectedMoment=m.Id;}
 // Double-click (Outliner) or a click on its timeline label: select its player, playhead 2 s before it.
 internal void GoToMoment(MatchMoment m)
 {
  if(rendering)return;
  if(sandboxFeed is not null){if(m.Player>=0&&m.Player!=SelectedSandboxIndex)SelectSandboxActor(m.Player);}
  else if(m.Player>=0&&m.Player!=player)SelectPlayer(m.Player);
  SeekTo(m.JumpMs);SelectMoment(m);seq.Reveal(m.JumpMs,m.EndMs);
  status.Text=$"{m.Title} · {Clock(m.StartMs)} · playhead 2 s before{(m.Derived?" · derived moment":"")}";
 }
 internal void SetWorkAreaToMoment(MatchMoment m){if(rendering)return;SelectMoment(m);var r=m.ClipRange(match.DurationMs);seq.SetWorkArea(r,true);status.Text=$"Work area set to {m.Title}: {Clock(r.StartMs)} – {Clock(r.EndMs)} (2 s before and after).";}
 internal void SetLoopToMoment(MatchMoment m){if(rendering)return;SelectMoment(m);seq.SetLoopRange(m.ClipRange(match.DurationMs),true);}
 // A new campath named after the moment, the playhead 2 s before it and the Free camera starting from the moment player's recorded view.
 internal void NewCampathAtMoment(MatchMoment m)
 {
  if(rendering)return;GoToMoment(m);var who=sandboxFeed is { } sb?sb.Name(m.Player):MatchMoments.Name(match,m.Player);var name=$"{who} {m.Badge} R{m.Round}";var shot=editor.NewShot(name);selectedKeyId=null;TakeOverFromPlayer();
  status.Text=$"{shot.Name} created at {Clock(time)} from {who}'s view. Press {Keybinds.Describe(KeyAction.AddKey)} to drop keys while it plays.";
 }
 void MomentMenu(MatchMoment m)
 {
  if(rendering)return;SelectMoment(m);var menu=new ContextMenu();void M(string h,Action a,bool bold=false){var i=new MenuItem{Header=h,FontWeight=bold?FontWeights.SemiBold:FontWeights.Normal};i.Click+=(s,e)=>Act(a);menu.Items.Add(i);}
  M("Go to moment (2 s before)",()=>GoToMoment(m),true);menu.Items.Add(new Separator());M("Set work area",()=>SetWorkAreaToMoment(m));M("Set loop",()=>SetLoopToMoment(m));M("New camera here",()=>NewCampathAtMoment(m));if(m.Player>=0)M("Render as a clip…",()=>RenderClipsAsync(m).Forget(this));
  if(sandboxFeed is { } sb){if(m.Player>=0&&m.Player!=SelectedSandboxIndex){menu.Items.Add(new Separator());M("Select "+sb.Name(m.Player),()=>SelectSandboxActor(m.Player));}}
  else if(m.Player>=0&&m.Player!=player){menu.Items.Add(new Separator());M("Select "+MatchMoments.Name(match,m.Player),()=>SelectPlayer(m.Player));}
  ShowMenu(menu);
 }
 // ---- campath keys
 internal void AddKey()
 {
  if(rendering)return;if(tab==1)TakeOverFromPlayer();
  var pose=ShotPose(time);editor.CaptureView(time,pose,followPath,freePose);selectedKeyId=editor.LastKeyId;var index=SelectedKeyIndex;
  var msg=$"◆ Key {index+1} · {Clock(time)}";Toast(msg);status.Text=msg+(playing?" · replay still playing":"")+$" · {Plural(editor.Active.Keys.Count,"key")} in {editor.Active.Name}";RebuildKeys();
 }
 void DeleteKey()
 {
  if(rendering)return;if(seq.DeleteSelectedSpeed())return;if(seq.KeySelection.Count>0){DeleteSelectedKeys();return;}if(editor.DeleteKeyAt(time,40)){Note(editor.LastMessage);selectedKeyId=null;return;}
  var i=SelectedKeyIndex;if(i>=0){editor.DeleteKeyAt(editor.Active.Keys[i].TimeMs,0);Note(editor.LastMessage);selectedKeyId=null;}else status.Text="No key at the playhead or selected.";
 }
 void DeleteSelectedKeys()
 {
  if(rendering)return;var ids=seq.KeySelection.ToArray();if(ids.Length==0)return;
  editor.DeleteKeys(ids);selectedKeyId=null;seq.ClearKeySelection();RebuildKeys();Note(editor.LastMessage);
 }
 // Camera graph: shown in place of the timeline lanes (the transport and time scroll bar stay).
 readonly CampathGraph graph=new(){Name="CampathGraph",Visibility=Visibility.Collapsed};FrameworkElement? timelineLanes;Button? graphButton;bool graphOn;
 internal CampathGraph GraphForChecks=>graph;internal bool GraphShown=>graphOn;
 internal void ToggleGraph()
 {
  graphOn=!graphOn;graph.Visibility=graphOn?Visibility.Visible:Visibility.Collapsed;if(timelineLanes is not null)timelineLanes.Visibility=graphOn?Visibility.Collapsed:Visibility.Visible;
  if(graphButton is not null)graphButton.Foreground=graphOn?Res("Accent",240,163,48):Res("Text",212,212,212);
  if(graphOn){graph.SetView(seq.ViewStart,seq.ViewEnd);graph.SetShot(editor.Active,match.DurationMs);graph.SelectedKeyId=selectedKeyId;graph.Playhead=time;}
  status.Text=graphOn?"Camera graph: drag a key to change its value or time. Click a channel on the left to work on it.":"Timeline lanes.";
 }
 void OnKeySelectionChanged()
 {
  selectedKeyId=seq.PrimarySelectedKeyId;RebuildKeys();gpu.SetCampaths(editor.Shots,editor.Active.Id,SelectedKeyIndex);
  status.Text=seq.KeySelection.Count>1?$"{seq.KeySelection.Count} camera keys selected. Drag one to move them all.":SelectedKeyIndex>=0?$"Key {SelectedKeyIndex+1} of {editor.Active.Keys.Count} selected · {Clock(editor.Active.Keys[SelectedKeyIndex].TimeMs)}":"Camera key selection cleared.";
 }
 void JumpKey(int direction){if(rendering)return;var keys=editor.Active.Keys;var k=direction<0?keys.LastOrDefault(x=>x.TimeMs<time-1):keys.FirstOrDefault(x=>x.TimeMs>time+1);if(k is null){status.Text=direction<0?"No earlier key.":"No later key.";return;}GoToKey(keys.IndexOf(k));}
 void GoToKey(int index)
 {
  if(rendering)return;var keys=editor.Active.Keys;if(index<0||index>=keys.Count)return;var k=keys[index];seq.SelectCameraKey(index);selectedKeyId=k.Id;if(tab!=0)SetTabCore(0);
  freePose=new CameraPose(k.X,k.Y,k.Z,k.Yaw,k.Pitch,k.Roll,k.Fov);followPath=false;pathPlayback=false;cinematicReturn=null;dirty=true;SeekTo(k.TimeMs);RebuildKeys();status.Text=$"Key {index+1} of {keys.Count} at {Clock(k.TimeMs)}.";
 }
 void KeyMenu(int index)
 {
  if(rendering)return;var keys=editor.Active.Keys;if(index<0||index>=keys.Count)return;var k=keys[index];if(!seq.KeySelection.Contains(k.Id))seq.SelectCameraKey(index);var menu=new ContextMenu();
  void M(string h,string gesture,string? tip,Action a){var m=new MenuItem{Header=h,InputGestureText=gesture,ToolTip=tip};m.Click+=(s,e)=>Act(a);menu.Items.Add(m);}
  M($"Go to key {index+1}","Double-click","Seeks to the key's time with its view",()=>GoToKey(index));
  M("Replace with current view",Keybinds.Describe(KeyAction.ReplaceKey),$"Writes the current view into this key at {Clock(k.TimeMs)}; the playhead stays",()=>ReplaceKey(index));
  M("Apply key view here",Keybinds.Describe(KeyAction.ApplyKeyView),"Moves the free camera to this key's view without seeking or changing keys",()=>ApplyKeyView(index));
  M(seq.KeySelection.Count>1?$"Copy {seq.KeySelection.Count} selected keys":"Copy key","Ctrl+C",null,CopyCameraKeys);if(copiedCameraKeys.Length>0)M(copiedCameraKeys.Length>1?$"Paste {copiedCameraKeys.Length} keys at playhead":"Paste key at playhead","Ctrl+V",null,PasteCameraKeys);
  M(seq.KeySelection.Count>1?$"Delete {seq.KeySelection.Count} selected keys":"Delete key",Keybinds.Describe(KeyAction.DeleteKey),"Undo restores all deleted keys in one step",DeleteSelectedKeys);ShowMenu(menu);
 }
 // Copied campath keys outlive the project, so a move can be reused in another one. Ctrl+V pastes what was copied last.
 static CameraKey[] copiedCameraKeys=[];
 internal void CopyCameraKeys()
 {
  var ids=seq.KeySelection;if(ids.Count==0){status.Text="Select the camera keys to copy first.";return;}copiedCameraKeys=editor.CopyKeys(ids);copiedSceneKeys=[];status.Text=$"{Plural(copiedCameraKeys.Length,"camera key")} copied. Ctrl+V pastes at the playhead.";
 }
 internal void PasteCameraKeys()
 {
  if(rendering)return;if(copiedCameraKeys.Length==0){status.Text="No camera keys were copied.";return;}if(tab!=0)SetTab(0);var added=editor.PasteKeys(copiedCameraKeys,time);selectedKeyId=editor.LastKeyId;RebuildKeys();seq.SelectCameraKeys(added);Note(editor.LastMessage);
 }
 // A click on a key (Keys list or timeline) only selects it: the playhead and the camera stay. Double-click or Go to key seeks.
 internal void SelectKey(int index)
 {
  if(rendering)return;seq.SelectCameraKey(index,(Keyboard.Modifiers&(ModifierKeys.Shift|ModifierKeys.Control))!=0);
 }
 bool SelectedKey(out int index){index=SelectedKeyIndex;if(index>=0)return true;status.Text="Select a key first: click it in the Keys list or on the timeline.";return false;}
 void ReplaceSelectedKey(){if(!rendering&&SelectedKey(out var i))ReplaceKey(i);}
 void ApplySelectedKeyView(){if(!rendering&&SelectedKey(out var i))ApplyKeyView(i);}
 // Replace selected key: the current view goes into the key at its own time (ID and cut kept), one undo step; the playhead stays. In the
 // Player view the recorded view is taken over into the Free camera first, as Add key does.
 void ReplaceKey(int index)
 {
  if(rendering)return;var keys=editor.Active.Keys;if(index<0||index>=keys.Count)return;var k=keys[index];if(tab==1)TakeOverFromPlayer();
  var changed=editor.ReplaceKeyView(k.Id,time,ShotPose(time),followPath,freePose);selectedKeyId=k.Id;RebuildKeys();
  if(!changed){status.Text=editor.LastMessage;return;}var msg=$"◆ Key {index+1} · {Clock(k.TimeMs)} replaced with the current view";Toast(msg);status.Text=msg+$" · playhead stays at {Clock(time)}";
 }
 // Apply key view here: the key's camera becomes the free camera at the current time; no seek, no key edit, no undo step.
 void ApplyKeyView(int index)
 {
  if(rendering)return;var keys=editor.Active.Keys;if(index<0||index>=keys.Count)return;var k=keys[index];var pose=new CameraPose(k.X,k.Y,k.Z,k.Yaw,k.Pitch,k.Roll,k.Fov);
  selectedKeyId=k.Id;followPath=false;pathPlayback=false;cinematicReturn=null;if(freePose.Fov!=pose.Fov)project.ShotCameraFov=pose.Fov;freePose=pose;dirty=true;
  if(tab!=0)SetTabCore(0);else{RebuildKeys();Refresh();}
  status.Text=$"Key {index+1}'s view at {Clock(time)} (key at {Clock(k.TimeMs)}); keys unchanged";
 }
 void OnEditorChanged()
 {
  dirty=true;if(editor.Edits!=seenCampathEdits){if(editor.Edits>seenCampathEdits)NoteUndoable(0);else WithdrawUndoable();seenCampathEdits=editor.Edits;}if(selectedKeyId is not null&&editor.Active.Keys.All(k=>k.Id!=selectedKeyId))selectedKeyId=null;
  if(CameraMoving&&tab==0&&!followPath){RebuildKeys();return;}
  RebuildCampaths();RebuildKeys();
  if(followPath&&editor.Active.Keys.Count==0&&editor.Active.BoneAttachment is null)followPath=false;Refresh();
 }
 // A key added in flight must not stop the flight. A full Refresh there draws one more frame from the position before the next flight step (the
 // camera stood still for a frame), and rebuilding the lists made the frame after it late. While the camera moves an edit only updates the
 // timeline; the next flight or playback frame draws the new path, and the lists follow once per edit.
 bool CameraMoving=>playing||flying||looking||flyMode;bool keyListsStale,pathLinesStale=true;
 internal bool KeyListsStaleForChecks=>keyListsStale;
 void QueueKeyLists()
 {
  pathLinesStale=true;if(keyListsStale)return;keyListsStale=true;Dispatcher.BeginInvoke(System.Windows.Threading.DispatcherPriority.Background,new Action(()=>{FlushKeyLists();if(!playing&&(!flying||flyVelocity==default))ShowPathLines();}));
 }
 void FlushKeyLists(){if(!keyListsStale)return;keyListsStale=false;RebuildCampaths();SyncKeyRows();}
 void ShowPathLines(){if(!pathLinesStale)return;pathLinesStale=false;if(tab==0)gpu.SetCampaths(editor.Shots,editor.Active.Id,SelectedKeyIndex);}
 void RebuildCampaths()
 {
  pathLinesStale=true;var before=updating;updating=true;
  try
  {
   campaths.Children.Clear();
   foreach(var shot in editor.Shots)
   {
    var id=shot.Id;var entry=new CameraRow("\uE722","Click to look through this camera · double-click to rename · right-click for options");var row=entry.Row;
    entry.Show(shot.Name,shot.Keys.Count==0?"No keys yet":Plural(shot.Keys.Count,"key"),0xFFF0A330,tab==0&&id==editor.Active.Id);
    row.MouseLeftButtonDown+=(o,e)=>{Act(()=>OpenCamera(id));if(e.ClickCount==2)RenameCampath();e.Handled=true;};
    row.MouseRightButtonUp+=(o,e)=>{Act(()=>{if(id!=editor.Active.Id){editor.Select(id);selectedKeyId=null;}});var m=new ContextMenu();void M(string h,Action a){var mi=new MenuItem{Header=h};mi.Click+=(x,y)=>Act(a);m.Items.Add(mi);}M("Rename…",RenameCampath);M("Duplicate",()=>editor.Duplicate());M("Delete",()=>editor.DeleteActive());AddRetimeEntries(m);ShowMenu(m);e.Handled=true;};
    campaths.Children.Add(row);
   }
   project.ActiveShotId=editor.Active.Id;
   interp.SelectedIndex=editor.Active.Interpolation switch{CameraInterpolation.Linear=>1,CameraInterpolation.EaseInOut=>2,CameraInterpolation.Cinematic=>3,_=>0};
  }
  finally{updating=before;}
 }
 void RebuildKeys()
 {
  pathLinesStale=true;seq.SetScopedKeys(editor.Active.Keys,editor.Active.Name,SelectedKeyIndex,editor.Active.Id);if(graphOn){graph.SetShot(editor.Active,match.DurationMs);graph.SelectedKeyId=selectedKeyId;}
  if(CameraMoving){QueueKeyLists();return;}
  SyncKeyRows();UpdateReadouts();
 }
 // One row per key, changed in place: a new key adds one row instead of building the whole list again.
 sealed record KeyRow(Grid Row,TextBlock Time,TextBlock Fov){internal bool Selected;}
 readonly List<KeyRow> keyRowViews=[];
 void SyncKeyRows()
 {
  var keys=editor.Active.Keys;keyHeader.Text=keys.Count==0?$"{(tab==0?"Fly to a view and press":"To start from this player's view, press")} {Keybinds.Describe(KeyAction.AddKey)}, or use the + above.":seq.KeySelection.Count>1?$"{seq.KeySelection.Count} of {keys.Count} selected":"";keyHeader.Visibility=keyHeader.Text.Length>0?Visibility.Visible:Visibility.Collapsed;
  if(keyRowViews.Count>keys.Count){keyRows.Children.RemoveRange(keys.Count,keyRowViews.Count-keys.Count);keyRowViews.RemoveRange(keys.Count,keyRowViews.Count-keys.Count);}
  while(keyRowViews.Count<keys.Count){var view=NewKeyRow(keyRowViews.Count);keyRowViews.Add(view);keyRows.Children.Add(view.Row);}
  for(var i=0;i<keys.Count;i++)
  {
   var k=keys[i];var view=keyRowViews[i];var timeText=Clock(k.TimeMs);var fovText=$"{k.Fov:0.#}°";var chosen=seq.KeySelection.Contains(k.Id);
   if(view.Time.Text!=timeText)view.Time.Text=timeText;if(view.Fov.Text!=fovText)view.Fov.Text=fovText;if(view.Selected!=chosen){view.Selected=chosen;view.Row.Background=chosen?Res("Selection",28,74,130):Brushes.Transparent;}
  }
 }
 KeyRow NewKeyRow(int index)
 {
   var row=new Grid{Background=Brushes.Transparent,Cursor=Cursors.Hand,Margin=new(0,1,0,1)};
   foreach(var (text,w) in new[]{($"◆  {index+1}",.7),("",1.7),("",.8)}){row.ColumnDefinitions.Add(new(){Width=new GridLength(w,GridUnitType.Star)});var t=new TextBlock{Text=text,FontSize=11.5,Padding=new(2)};if(row.Children.Count==0)t.Foreground=Res("Key",240,163,48);if(row.Children.Count==2){t.Foreground=Res("Muted",140,140,140);t.HorizontalAlignment=HorizontalAlignment.Right;}Grid.SetColumn(t,row.Children.Count);row.Children.Add(t);}
   row.ToolTip="Click: select · Shift/Ctrl-click: add or remove · double-click: go to this key · right-click: options · Delete: remove selected keys (time and field of view)";row.MouseLeftButtonDown+=(s,e)=>{if(e.ClickCount>=2)Act(()=>GoToKey(index));else Act(()=>SelectKey(index));e.Handled=true;};row.MouseRightButtonUp+=(s,e)=>{Act(()=>KeyMenu(index));e.Handled=true;};
   return new(row,(TextBlock)row.Children[1],(TextBlock)row.Children[2]);
 }
 internal Func<string,string,string,string?>? PromptForChecks {get;set;}internal Panel CampathRowsForChecks=>campaths;
 string? Prompt(string title,string label,string value,string action)
 {
  if(PromptForChecks is { } hook)return hook(title,label,value);
  var box=new TextBox{Text=value,Margin=new(16,4,16,10)};var ok=new Button{Content=action,IsDefault=true,Style=TryFindResource("Primary") as Style,MinWidth=90,Margin=new(6,0,0,0)};var cancel=new Button{Content="Cancel",IsCancel=true,MinWidth=90};
  var w=new Window{Owner=OwnedWindows.OfType<RenderDialog>().FirstOrDefault(d=>d.IsVisible) as Window??this,Title=title,Width=380,SizeToContent=SizeToContent.Height,ResizeMode=ResizeMode.NoResize,Background=Res("Panel",28,28,28),WindowStartupLocation=WindowStartupLocation.CenterOwner,ShowInTaskbar=false,
   Content=new StackPanel{Children={new TextBlock{Text=label,Margin=new(16,14,16,0)},box,new StackPanel{Orientation=Orientation.Horizontal,HorizontalAlignment=HorizontalAlignment.Right,Margin=new(16,0,16,14),Children={cancel,ok}}}}};
  if(NativePlacement.Offscreen){w.WindowStartupLocation=WindowStartupLocation.Manual;w.Left=NativePlacement.Left+60;w.Top=NativePlacement.Top+60;w.ShowActivated=false;}
  DarkTitle(w);ok.Click+=(s,e)=>w.DialogResult=true;w.Loaded+=(s,e)=>{box.Focus();box.SelectAll();};return w.ShowDialog()==true?box.Text:null;
 }
 // Retime the active campath (one undo step each): Fit puts its first..last key on the work area, Scale stretches its key times around
 // the playhead by a factor from a dialog. Key order, views and easing stay; disabled below two keys.
 MenuItem[] AddRetimeEntries(ItemsControl menu)
 {
  var two=editor.Active.Keys.Count>=2;MenuItem E(string h,string tip,Action a){var m=new MenuItem{Header=h,ToolTip=tip,IsEnabled=two};ToolTipService.SetShowOnDisabled(m,true);m.Click+=(s,e)=>Act(a);return m;}
  var items=new[]{E("Fit keys to work area","Moves the first key to the work area start and the last key to its end; the keys between keep their relative timing. Needs two keys.",FitCampathToWorkArea),
   E("Scale keys around playhead…","Stretches or squeezes the key times around the playhead by a factor (2 = twice as long, 0.5 = half as long). Needs two keys.",ScaleCampathAroundPlayhead)};
  menu.Items.Add(new Separator());foreach(var i in items)menu.Items.Add(i);return items;
 }
 void FitCampathToWorkArea(){var area=seq.WorkArea;editor.FitToRange(area.StartMs,area.EndMs);Note(editor.LastMessage);}
 void ScaleCampathAroundPlayhead()
 {
  if(editor.Active.Keys.Count<2){status.Text="Scale needs a camera with at least two keys.";return;}var pivot=time;
  if(Prompt("Scale keys",$"Time factor around the playhead at {Clock(pivot)} (2 = twice as long, 0.5 = half as long)","1","Scale") is not { } text)return;
  if(CinematicShotEditor.ParseScaleFactor(text) is not { } factor){status.Text=$"\"{text.Trim()}\" is not a scale factor: type a number such as 2, 0.5 or 50%.";return;}
  editor.ScaleAround(pivot,factor);Note(editor.LastMessage);
 }
 void RenameCampath(){if(Prompt("Rename camera","Camera name",editor.Active.Name,"Rename") is { } name)Act(()=>{editor.Rename(name);Note(editor.LastMessage);});}
 void ImportShot()
 {
  var picker=new Microsoft.Win32.OpenFileDialog{Title="Import camera",Filter="Free camera (*.mvmshot.json)|*.mvmshot.json"};if(picker.ShowDialog(this)!=true)return;
  Act(()=>{var shot=ReplayCinematicTake.ImportShot(picker.FileName,clip);editor.Add(shot);Note(editor.LastMessage);});
 }
 // ---- input
 bool Typing=>Keyboard.FocusedElement is TextBoxBase{IsReadOnly:false} or PasswordBox;
 bool EditingControlFocused=>Keyboard.FocusedElement is TextBoxBase or PasswordBox or Selector or ButtonBase or RangeBase or MenuItem or TabItem or TreeViewItem or ListBoxItem or Thumb;
 void OnKeyDown(object sender,KeyEventArgs e){if(HandleKey(Keybinds.RealKey(e),e.KeyboardDevice.Modifiers,e.IsRepeat))e.Handled=true;}
 // A key press with explicit modifiers through the same path as the keyboard (synthesised key events carry the real modifier state).
 internal bool KeyDownForChecks(Key key,ModifierKeys mods)=>HandleKey(key,mods,false);
 (string Id,long Offset,double[] Value,string Ease)[] copiedSceneKeys=[];
 // After Effects' keyframe shortcuts on the selected scene keys: F9 Easy Ease, Shift+F9 ease in, Ctrl+Shift+F9 ease out, Ctrl+Alt+H hold,
 // Delete, and Ctrl+C / Ctrl+V (paste lands at the playhead).
 bool SceneKeyShortcut(Key key,ModifierKeys mods)
 {
  var chosen=seq.SceneSelection;var ctrl=ModifierKeys.Control;var shift=ModifierKeys.Shift;bool Done(){Note(sceneKeys.LastMessage);return true;}
  if(key==Key.V&&mods==ctrl&&copiedSceneKeys.Length>0){sceneKeys.PasteKeys(copiedSceneKeys,time);return Done();}
  if(key==Key.V&&mods==ctrl&&copiedCameraKeys.Length>0){PasteCameraKeys();return true;}
  if(key==Key.C&&mods==ctrl&&chosen.Count==0&&seq.KeySelection.Count>0){CopyCameraKeys();return true;}
  if(chosen.Count==0)return false;var items=chosen.ToArray();
  if(key==Key.F9&&mods==ModifierKeys.None){sceneKeys.SetEaseMany(items,SceneKeyEase.Ease);return Done();}
  if(key==Key.F9&&mods==shift){sceneKeys.SetEaseMany(items,SceneKeyEase.EaseIn);return Done();}
  if(key==Key.F9&&mods==(ctrl|shift)){sceneKeys.SetEaseMany(items,SceneKeyEase.EaseOut);return Done();}
  if(key==Key.H&&mods==(ctrl|ModifierKeys.Alt)){sceneKeys.SetEaseMany(items,SceneKeyEase.Hold);return Done();}
  if(key==Key.Delete&&mods==ModifierKeys.None){sceneKeys.DeleteMany(items);seq.ClearSceneSelection();return Done();}
  if(key==Key.C&&mods==ctrl){copiedSceneKeys=sceneKeys.CopyKeys(items);copiedCameraKeys=[];status.Text=$"{copiedSceneKeys.Length} scene key{(copiedSceneKeys.Length==1?"":"s")} copied.";return true;}
  return false;
 }
 bool HandleKey(Key key,ModifierKeys mods,bool repeat)
 {
  if(key==Key.Escape)
  {
   // Esc first cancels a drag in progress (value field, sun map, colour picker, timeline key or work area); nothing of it is kept.
   if(DragCancel.CancelActive())return true;
   if(Typing||EditingControlFocused&&!rendering&&!looking&&!flyMode)return false;
   if(PaintActive){objectPanel!.SetPaintTool(SceneObjectsPanel.PaintTool.Off);return true;}
   if(flyMode)ToggleUi();else if(looking)EndLook();else if(rendering)progressOverlay.RequestCancel();else if(progressOverlay.Visibility==Visibility.Visible&&!progressOverlay.IsRunning)progressOverlay.Hide();else if(followPath||pathPlayback)StopAndRestore();
   return true;
  }
  if(rendering){KeyAction[] allowed=Typing?[]:Keybinds.Fired(key,mods,false).Where(RenderLock.AllowedWhileRendering).ToArray();if(!repeat)foreach(var a in allowed)Dispatch(a);return allowed.Length>0;}
  // A captured edit is one transaction. Do not insert camera/menu commands halfway through it; undo cancels that transaction.
  if(DragCancel.Active){if(Keybinds.Fired(key,mods,false).Any(a=>a is KeyAction.Undo or KeyAction.Redo))DragCancel.CancelActive();return true;}
  if(!Typing&&!repeat&&!looking&&!flyMode&&SceneKeyShortcut(key,mods))return true;
  var spacePlayPause=tab==1||!Keybinds.Fired(Key.Space,ModifierKeys.None,false).Any(a=>a!=KeyAction.PlayPause);
  if(key==Key.Space&&mods==ModifierKeys.None&&!looking&&!flyMode&&spacePlayPause)
  {
    // The fly timer can still be enabled for one tick after key-up; only active navigation reserves Space for ascent.
   // A numeric draft commits before playback. Ordinary text fields retain text-editing shortcuts.
   if(Typing)
   {
    ValueField? numeric=null;
    for(DependencyObject? d=Keyboard.FocusedElement as DependencyObject;d is not null;d=VisualTreeHelper.GetParent(d))if(d is ValueField field){numeric=field;break;}
    if(numeric is null)return false;
    if(!numeric.CommitPending())return true;
   }
   if(Keyboard.FocusedElement is ComboBox combo)combo.IsDropDownOpen=false;
   FocusViewport();if(!repeat)TogglePlay();return true;
  }
  if(Typing)return false;
  var global=Keybinds.Fired(key,mods,looking||flyMode).Where(Keybinds.IsGlobalCommand).ToArray();if(global.Length>0){if(!repeat)foreach(var action in global)Dispatch(action);return true;}
  if(!repeat&&!looking&&!flyMode&&mods==ModifierKeys.None&&(key is Key.G or Key.R)&&objectPanel?.SetTransformMode(key==Key.R)==true){FocusViewport();return true;}
  if(EditingControlFocused&&!looking&&!flyMode)return false;
  var handled=(looking||flyMode)&&key is Key.LeftAlt or Key.RightAlt;
  if(tab==1&&key==Key.Space&&mods==ModifierKeys.None){if(!repeat)TogglePlay();return true;}
  var fired=Keybinds.Fired(key,mods,looking||flyMode);
  foreach(var a in fired){if(Keybinds.IsHoldAction(a)){if(tab==0){if(!repeat)held.Add(key);StartFly();}}else if(!repeat)Dispatch(a);}
  return handled||fired.Length>0;
 }
 void OnMouseButton(object sender,MouseButtonEventArgs e)
 {
  if(e.ChangedButton is not(MouseButton.Middle or MouseButton.XButton1 or MouseButton.XButton2)||rendering||DragCancel.Active)return;LeaveFields();
  var fired=Keybinds.FiredMouse(e.ChangedButton,Keyboard.Modifiers,looking||flyMode);foreach(var a in fired){if(Keybinds.IsHoldAction(a)){if(tab==0)StartFly();}else Dispatch(a);}if(fired.Length>0)e.Handled=true;
 }
 internal void Dispatch(KeyAction a)
 {
  CrashReporter.Note("Key: "+Keybinds.Label(a));
  if(rendering&&RenderLock.AllowedWhileRendering(a)){SaveProject();return;}
  Act(()=>{switch(a)
  {
   case KeyAction.AddKey:AddKey();break;case KeyAction.DeleteKey:DeleteKey();break;case KeyAction.PreviousKey:JumpKey(-1);break;case KeyAction.NextKey:JumpKey(1);break;
   case KeyAction.SeekBack:SeekTo(time-1000);break;case KeyAction.SeekForward:SeekTo(time+1000);break;case KeyAction.PlayPause:TogglePlay();break;case KeyAction.PlayPath:PlayCinematic();break;
   case KeyAction.Stop:StopAndRestore();break;case KeyAction.ResetToPath:ReturnToPath();break;case KeyAction.SpeedUp:Keybinds.StepFlySpeed(1);SyncSpeed();break;case KeyAction.SpeedDown:Keybinds.StepFlySpeed(-1);SyncSpeed();break;
   case KeyAction.ToggleUi:ToggleUi();break;case KeyAction.Info:ShowInfo();break;case KeyAction.Controls:ShowKeybinds();break;case KeyAction.Render:RenderAsync().Forget(this);break;case KeyAction.RenderStill:RenderStillAsync().Forget(this);break;
   case KeyAction.Save:SaveProject();break;case KeyAction.FitTimeline:FitRound();break;case KeyAction.Undo:UndoAny();break;case KeyAction.Redo:RedoAny();break;
   case KeyAction.SetWorkAreaStart:seq.SetWorkAreaStart(time);break;case KeyAction.SetWorkAreaEnd:seq.SetWorkAreaEnd(time);break;case KeyAction.ResetWorkArea:seq.ResetWorkArea();break;case KeyAction.ToggleSmoothView:ToggleSmoothView();break;case KeyAction.TogglePovFeel:TogglePovFeel();break;
   case KeyAction.ToggleLoop:seq.ToggleLoop();break;case KeyAction.SetLoopIn:seq.SetLoopIn(time);break;case KeyAction.SetLoopOut:seq.SetLoopOut(time);break;
   case KeyAction.PreviousKill:StepEvent(true,-1);break;case KeyAction.NextKill:StepEvent(true,1);break;case KeyAction.PreviousEvent:StepEvent(false,-1);break;case KeyAction.NextEvent:StepEvent(false,1);break;
   case KeyAction.SearchProperties:SearchProperties();break;case KeyAction.FindCommand:FindCommand();break;
   case KeyAction.PreviousFrame:StepFrame(-1);break;case KeyAction.NextFrame:StepFrame(1);break;case KeyAction.PreviousSample:StepSample(-1);break;case KeyAction.NextSample:StepSample(1);break;
   case KeyAction.KeyScene:KeyAllScene();break;case KeyAction.ReplaceKey:ReplaceSelectedKey();break;case KeyAction.ApplyKeyView:ApplySelectedKeyView();break;case KeyAction.LevelView:LevelLiveView();break;case KeyAction.PaintTool:TogglePaintTool();break;case KeyAction.ToggleGraph:ToggleGraph();break;
  }});
 }
 void SyncSpeed(){updating=true;try{flySpeed.Value=Math.Log(Math.Clamp(Keybinds.FlySpeedCmS,10,20000));}finally{updating=false;}SyncSpeedText();}
 void SyncSpeedText()=>flySpeedText.Text=FormattableString.Invariant($"{Keybinds.FlySpeedCmS/100:0.0#} m/s");
  void FocusViewport(){var surface=gpu.RenderSurface;surface.Focusable=true;Keyboard.Focus(surface);}
 internal Action<int,int>? CursorWarpForChecks {get;set;}
 void RecenterCursor(Point screen){var x=(int)Math.Round(screen.X);var y=(int)Math.Round(screen.Y);if(CursorWarpForChecks is { } check)check(x,y);else SetCursorPos(x,y);}
  internal void BeginLook(FrameworkElement surface,Point at,bool fly)
 {
   if(rendering||tab!=0)return;FocusViewport();lookPreview?.Cancel();StopViewportTrace();flyMode=fly;looking=surface.CaptureMouse();captured=looking?surface:null;lastMouse=at;
  if(looking&&!NativePlacement.Offscreen){Mouse.OverrideCursor=Cursors.None;var screen=surface.PointToScreen(at);lockScreen=new Point(Math.Round(screen.X),Math.Round(screen.Y));lastMouse=surface.PointFromScreen(lockScreen.Value);if(fly)RecenterCursor(lockScreen.Value);}
  flyMode=fly&&(looking||NativePlacement.Offscreen);// off-screen windows cannot capture the mouse; the mode is still entered so checks can see it
  SyncInteractionPreview();
 }
 // Leaving fly mode by any route (Esc, Tab, losing the mouse, switching windows) brings the panels back.
  void EndLook(bool restorePanels=true){var wasFly=flyMode;var wasLooking=looking;looking=false;flyMode=false;lockScreen=null;Mouse.OverrideCursor=null;if(captured is {IsMouseCaptured:true} c)c.ReleaseMouseCapture();captured=null;SyncInteractionPreview();gpu.Invalidate();UpdateViewportTrace();if(wasFly&&restorePanels&&uiHidden)SetPanels(false);if(wasFly||wasLooking)RefreshPropertyUi();if(Current is { } f)lookPreview?.Request(f);}
 internal void ProcessLook(Point point,bool rightPressed)
 {
  if(!looking)return;if(!rightPressed&&!flyMode){EndLook();return;}var delta=point-lastMouse;
  if(lockScreen is { } screen&&captured is not null)
  {
   var anchor=captured.PointFromScreen(screen);delta=point-anchor;lastMouse=anchor;
   // SetCursorPos itself produces a mouse-move notification. A notification at the anchor is the completed recenter,
   // not another movement: warping it again keeps feeding the input queue while the physical mouse is stationary.
   if(Math.Abs(delta.X)+Math.Abs(delta.Y)<1e-6)return;
   RecenterCursor(screen);
  }
  else lastMouse=point;
  if(Math.Abs(delta.X)+Math.Abs(delta.Y)>0){LookBy(delta.X*Keybinds.LookSensitivity,delta.Y*Keybinds.LookSensitivity);PulsePresentation();}
 }
 internal void LookBy(double dx,double dy)=>Act(()=>MoveFree(CameraNavigation.Look(ShotPose(time),dx,dy)));
 // Held fly keys follow the keyboard's physical state on every tick. While frames are slow, Windows queues key-up messages behind rendering
 // (measured 50-650 ms, up to 1.2 s), so the camera kept flying after the key was released. MVM_FLY_KEYS_QUEUED=1 = the queued state only.
 [System.Runtime.InteropServices.DllImport("user32.dll")] static extern short GetAsyncKeyState(int virtualKey);
 static readonly bool flyKeysQueued=Environment.GetEnvironmentVariable("MVM_FLY_KEYS_QUEUED")=="1";
 internal static Func<Key,bool>? PhysicalKeyForChecks;
 static bool PhysicallyDown(Key k)=>PhysicalKeyForChecks?.Invoke(k)??(GetAsyncKeyState(KeyInterop.VirtualKeyFromKey(k))&0x8000)!=0;
 bool Down(Key k)
 {
  var modifier=k is Key.LeftCtrl or Key.RightCtrl or Key.LeftAlt or Key.RightAlt or Key.LeftShift or Key.RightShift;
  if(flyKeysQueued)return held.Contains(k)||modifier&&Keyboard.IsKeyDown(k);
  if(held.Contains(k)){if(PhysicallyDown(k))return true;held.Remove(k);return false;}
  return modifier&&PhysicallyDown(k);
 }
 internal Func<KeyAction,bool>? HeldForChecks {get;set;}
 bool H(KeyAction a)=>HeldForChecks?.Invoke(a)??Keybinds.IsHeld(a,Down,looking||flyMode);
 void SyncInteractionPreview()=>gpu.InteractionActive=playing||looking||flyMode||flying;
 // Idle warm-up of everything playback would otherwise load on first sight: weapon cosmetic models on a worker thread, then one GPU
 // material per idle tick. It never runs while playing, flying, looking or rendering, so it cannot add a stall to interaction.
 readonly System.Windows.Threading.DispatcherTimer prewarmTimer=new(System.Windows.Threading.DispatcherPriority.Background){Interval=TimeSpan.FromMilliseconds(120)};
 Task? prewarmModels;readonly CancellationTokenSource prewarmCancel=new();volatile bool prewarmPaused;bool prewarmFinalPass;
 internal bool PrewarmComplete {get;private set;}
 void PrewarmTick()
 {
  if(gpu.PlayerSource is not { } players)return;var busy=playing||flying||looking||flyMode||rendering||gpu.TraceBusy;prewarmPaused=busy;
  prewarmModels??=players.PrewarmWeaponCosmeticsAsync(prewarmCancel.Token,()=>prewarmPaused);if(busy)return;
  // Materials are built while models arrive; once every model is in, one last sweep must find nothing left to build.
  if(prewarmModels.IsCompleted&&!gpu.PrewarmMaterialsPending){if(prewarmFinalPass){PrewarmComplete=true;prewarmTimer.Stop();PreparedPictures.Clear();return;}prewarmFinalPass=true;}
  gpu.PrewarmStepRequested=true;gpu.Invalidate();
 }
 void PulsePresentation()=>PulsePresentation(false);
 void PulsePresentation(bool displayFrame)
 {
  // Flying and playback advance once per displayed WPF frame (CompositionTarget.Rendering, the monitor's refresh). A 16 ms
  // DispatcherTimer only fires on the 15.6 ms system tick behind render work, which held the free camera at 24-32 fps. The timer and
  // the active look event remain fallbacks when no frame has arrived recently; one shared gate prevents extra ticks.
  var now=presentationPulseClock.Elapsed.TotalMilliseconds;
  if(displayFrame){if(now-lastPresentationPulseMs<3)return;lastDisplayPulseMs=now;}
  else if(now-lastPresentationPulseMs<16||presentationFrameHooked&&now-lastDisplayPulseMs<50)return;
  lastPresentationPulseMs=now;
  if(playing)OnPlaybackFrame();else if(flying)OnFly(refreshCamera:true);
 }
 bool presentationFrameHooked;double lastDisplayPulseMs=double.NegativeInfinity;
 void OnPresentationFrame(object? sender,EventArgs e)
 {
  // A displayed-frame callback runs above Input priority. After an expensive tick, step out for one frame and rejoin at Input priority so
  // queued mouse and keyboard messages are handled between frames instead of waiting behind every render.
  var start=presentationPulseClock.Elapsed.TotalMilliseconds;PulsePresentation(true);
  if(presentationPulseClock.Elapsed.TotalMilliseconds-start<6||!presentationFrameHooked)return;
  System.Windows.Media.CompositionTarget.Rendering-=OnPresentationFrame;presentationFrameHooked=false;
  Dispatcher.BeginInvoke(System.Windows.Threading.DispatcherPriority.Input,new Action(SyncPresentationTimer));
 }
 void SyncPresentationTimer()
 {
  var active=playing||flying;if(active)presentationTimer.Start();else presentationTimer.Stop();
  // Paused flying draws a cheap frame per display refresh. During playback each frame costs 25-40 ms of CPU, and a per-refresh callback
  // there kept Windows input waiting 0.3-1.2 s (measured), so playback keeps the Input-priority timer. MVM_PRESENTATION_TIMER=1 = timer only.
  var hook=flying&&!playing&&Environment.GetEnvironmentVariable("MVM_PRESENTATION_TIMER")!="1";
  if(hook&&!presentationFrameHooked){System.Windows.Media.CompositionTarget.Rendering+=OnPresentationFrame;presentationFrameHooked=true;}
  else if(!hook&&presentationFrameHooked){System.Windows.Media.CompositionTarget.Rendering-=OnPresentationFrame;presentationFrameHooked=false;}
 }
  internal void StartFly(){if(flying||rendering)return;lookPreview?.Cancel();StopViewportTrace();flying=true;SyncInteractionPreview();flyClock.Restart();SyncPresentationTimer();}
  internal void StopFly(){held.Clear();flyVelocity=default;rollVelocity=0;if(!flying)return;flying=false;SyncPresentationTimer();SyncInteractionPreview();gpu.Invalidate();UpdateReadouts();if(Current is { } f)lookPreview?.Request(f);UpdateViewportTrace();}
 void OnFly(bool refreshCamera){if(!FreecamMeasure.Active){FlyStep(flyClock.Elapsed.TotalSeconds,refreshCamera);return;}var c=Stopwatch.StartNew();FlyStep(flyClock.Elapsed.TotalSeconds,refreshCamera);FreecamMeasure.FlyMs+=c.Elapsed.TotalMilliseconds;FreecamMeasure.Ticks++;}
 internal void FlyStep(double dt)=>FlyStep(dt,refreshCamera:true);
 internal void FlyStep(double dt,bool refreshCamera)
 {
  // One slow frame advances at most 100 ms of flight, so a stall cannot carry the camera on as though the key stayed held through it.
  flyClock.Restart();if(dt<=0||tab!=0||rendering)return;dt=Math.Min(dt,.1);
  var directionHeld=false;
  int Axis(KeyAction positive,KeyAction negative)
  {
   var plus=H(positive);var minus=H(negative);directionHeld|=plus||minus;
   return (plus?1:0)-(minus?1:0);
  }
  var f=Axis(KeyAction.MoveForward,KeyAction.MoveBack);var r=Axis(KeyAction.MoveRight,KeyAction.MoveLeft);var u=Axis(KeyAction.MoveUp,KeyAction.MoveDown);
  var roll=Axis(KeyAction.RollRight,KeyAction.RollLeft);var lx=Axis(KeyAction.LookRight,KeyAction.LookLeft);var ly=Axis(KeyAction.LookDown,KeyAction.LookUp);
  if(!directionHeld){StopFly();return;}
  // Opposite keys cancel motion. Keep tracking them so either can resume on release of the other.
  if(f==0&&r==0&&u==0&&roll==0&&lx==0&&ly==0){flyVelocity=default;rollVelocity=0;return;}
  var speedCm=Keybinds.FlySpeedCmS*(H(KeyAction.MoveFast)?4:1)*(H(KeyAction.MoveSlow)?.2:1);
  var start=ShotPose(time);var basis=NativeStage.CameraBasis(start);var side=Vector3D.CrossProduct(basis.Forward,new Vector3D(0,0,1));if(side.Length<1e-6)side=new Vector3D(1,0,0);side.Normalize();
  var target=basis.Forward*f+side*r+new Vector3D(0,0,u);if(target.Length>1)target.Normalize();target*=speedCm;
  var mx=CameraMotion.Integrate(flyVelocity.X,target.X,dt);var my=CameraMotion.Integrate(flyVelocity.Y,target.Y,dt);var mz=CameraMotion.Integrate(flyVelocity.Z,target.Z,dt);var mr=CameraMotion.Integrate(rollVelocity,roll*60,dt);
  flyVelocity=new(mx.Velocity,my.Velocity,mz.Velocity);rollVelocity=mr.Velocity;
  var step=new Vector3D(mx.Displacement,my.Displacement,mz.Displacement);var pose=start with{X=start.X+step.X,Y=start.Y+step.Y,Z=start.Z+step.Z,Roll=CameraMath.Wrap(start.Roll+mr.Displacement)};
  if(lx!=0||ly!=0)pose=CameraNavigation.Look(pose,lx*90*dt/.2,ly*90*dt/.2);
  if(step.Length>1e-4||Math.Abs(mr.Displacement)>1e-5||lx!=0||ly!=0)Act(()=>MoveFree(pose,refreshCamera));
 }
 // ---- Rendered shading: progressive path tracing of the still viewport (Blender's Rendered mode). Any change restarts it;
 // playback, flying and looking show the Lit raster instead. Renders and previews take the tracer over.
 readonly System.Windows.Threading.DispatcherTimer viewportTraceTimer=new(){Interval=TimeSpan.FromMilliseconds(140)};bool viewportTraceHooked;
 readonly System.Windows.Threading.DispatcherTimer meterTimer=new(System.Windows.Threading.DispatcherPriority.Background){Interval=TimeSpan.FromMilliseconds(250)};
 // Memory watchdog (MemoryWatchdog.cs): a reading every 5 s while idle and one as a render starts. It only ever shows a notification and the
 // status line (on the render card when a render starts); it never opens a dialog, delays or stops a render, or touches the project.
 readonly System.Windows.Threading.DispatcherTimer memoryTimer=new(System.Windows.Threading.DispatcherPriority.Background){Interval=MemoryWatchdog.PollInterval};readonly MemoryWatchdog memoryWatchdog=new();
 internal MemoryWatchdog MemoryWatchdogForChecks=>memoryWatchdog;internal bool MemoryTimerRunning=>memoryTimer.IsEnabled;internal TimeSpan MemoryTimerInterval=>memoryTimer.Interval;internal string? LastMemoryWarning {get;private set;}internal void MemoryTickForChecks()=>CheckMemory(false);internal string ToastTextForChecks=>toastText.Text;
 void CheckMemory(bool renderStarting)
 {
  // a memory notification still showing as a render starts would sit over the render card: the status line keeps it
  if(renderStarting&&LastMemoryWarning is { } shown&&toastText.Text==shown&&toast.Opacity>0){toast.BeginAnimation(OpacityProperty,null);toast.Opacity=0;}
  if(!MemoryWatchdog.Enabled(NativePlacement.Offscreen,MemoryWatchdog.ReaderForChecks is not null)||!renderStarting&&(rendering||playing))return;
  var available=MemoryWatchdog.Read();if(available is not { } free||!memoryWatchdog.Observe(free,MemoryWatchdog.Now()))return;
  var text=MemoryWatchdog.Message(free,renderStarting,dirty,Keybinds.Describe(KeyAction.Save));LastMemoryWarning=text;status.Text=text;
  if(renderStarting)progressOverlay.Note=text;else Toast(text,6000);
 }
 void NoteTracingMemory()
 {
  if(progressOverlay.Note is not null||!MemoryWatchdog.Enabled(NativePlacement.Offscreen,MemoryWatchdog.ReaderForChecks is not null))return;
  if(LowMemory.TracingNote(RenderSettings.PathTraced,gpu.TracerHeld,MemoryWatchdog.Read()) is { } note)progressOverlay.Note=note;
 }
 internal bool ViewportTracing=>gpu.ViewportTraceActive;
 void StopViewportTrace(){viewportTraceTimer.Stop();gpu.StopViewportTrace();traceBadge.Visibility=Visibility.Collapsed;}
 void UpdateViewportTrace(bool restart=false)
 {
  if(project.ViewportMode!=ViewportDisplayMode.Rendered||rendering||playing||flying||looking||flyMode||Current is null){StopViewportTrace();return;}
  if(RenderSettings.TracingProblem is { } traceless){StopViewportTrace();status.Text=traceless;return;}
  if(!restart&&gpu.ViewportTraceMatches(Current,RenderSettings.CompositionAt(Current.TimeMs)))return;
  gpu.StopViewportTrace(false);if(!viewportTraceHooked){viewportTraceHooked=true;viewportTraceTimer.Tick+=(s,e)=>{viewportTraceTimer.Stop();StartViewportTrace();};}viewportTraceTimer.Stop();viewportTraceTimer.Start();
 }
 void StartViewportTrace()
 {
  if(project.ViewportMode!=ViewportDisplayMode.Rendered||rendering||playing||flying||looking||flyMode||Current is not { } frame||gpu.TraceBusy)return;
  var dpi=VisualTreeHelper.GetDpi(this);var w=Math.Max(64,(int)(viewport.ActualWidth*dpi.DpiScaleX*ViewportTraceScale));var h=Math.Max(36,(int)(viewport.ActualHeight*dpi.DpiScaleY*ViewportTraceScale));
  var fit=Math.Min(1,Math.Min(1600d/w,1600d/h));if(OutputFraming.Scale==1)fit=Math.Min(fit,900d/h);int TraceSide(int side)=>fit==1?side:Math.Max(16,(int)Math.Round(side*fit));
  try{gpu.StartViewportTrace(frame,RenderSettings.CompositionAt(frame.TimeMs),TraceSide(w),TraceSide(h),ViewportTraceSamples);traceChip.Text="Rendering…";traceBadge.Visibility=Visibility.Visible;}
  catch(Exception error){status.Text="Rendered view unavailable: "+error.Message;}
 }
 internal static double ViewportTraceScale=.6;internal static int ViewportTraceSamples=256;
 void OnViewportTraceProgress(int samples,int total,bool done){traceChip.Text=done?$"Rendered · {samples} samples":$"Rendering · {samples} / {total} samples";traceBadge.Visibility=Visibility.Visible;}
 internal void RestartViewportTraceForChecks(){viewportTraceTimer.Stop();StartViewportTrace();}
 // ---- panels and dialogs
 // Tab = panel toggle: hides the panels; in the Free camera it also enters fly mode (mouse looks without holding a button,
 // cursor hidden; Ctrl/Alt/Shift steer). Tab or Esc leaves it.
 void ToggleUi()
 {
  if(!uiHidden){SetPanels(true);if(tab==0&&!rendering){var s=gpu.RenderSurface;UpdateLayout();BeginLook(s,new Point(s.ActualWidth/2,s.ActualHeight/2),true);hint.Visibility=flyMode?Visibility.Visible:Visibility.Collapsed;}}
  else{if(flyMode)EndLook(false);SetPanels(false);}
  UpdateReadouts();
 }
 void SyncPanelSizes(){ReadPanelWidths();ShowPanelSizes();}
 void ReadPanelWidths(){if(leftColumn.ActualWidth>=StudioLayout.MinLeft)leftWidth=leftColumn.ActualWidth;if(rightColumn.ActualWidth>=StudioLayout.MinRight)rightWidth=rightColumn.ActualWidth;}
 void ShowPanelSizes()
 {
  // The left panel is the same for both cameras. A key added in the Player view starts from that player's view and goes on in the Free camera.
  var showLeft=!uiHidden&&(tab==0?outlinerShown:outlinerInPlayer);var showRight=!uiHidden&&propertiesShown;
  foreach(var p in outlinerParts)p.Visibility=showLeft?Visibility.Visible:Visibility.Collapsed;foreach(var p in propertyParts)p.Visibility=showRight?Visibility.Visible:Visibility.Collapsed;
  leftColumn.MinWidth=showLeft?StudioLayout.MinLeft:0;leftColumn.Width=new GridLength(showLeft?leftWidth:0);rightColumn.MinWidth=showRight?StudioLayout.MinRight:0;rightColumn.Width=new GridLength(showRight?rightWidth:0);
  leftPanelButton.Opacity=showLeft?1:.45;rightPanelButton.Opacity=showRight?1:.45;UpdateTimelineBounds();
 }
 const double TimelineRest=StudioLayout.MinTimeline;double timelinePanelHeight=TimelineRest;
 void UpdateTimelineBounds()
 {
  if(uiHidden){timelineRow.MinHeight=0;timelineRow.Height=new(0);return;}
  if(Content is not Grid root||root.ActualHeight<=0)return;
  var chrome=root.RowDefinitions.Where((_,i)=>i!=2&&i!=4).Sum(r=>r.ActualHeight);var maximum=Math.Max(80,root.ActualHeight-chrome-180);var minimum=Math.Min(TimelineRest,maximum);
  timelineRow.MinHeight=0;timelineRow.MaxHeight=maximum;timelineRow.MinHeight=minimum;timelineRow.Height=new(Math.Clamp(timelinePanelHeight,minimum,maximum));
 }
 void SetPanels(bool hidden)
 {
  if(!uiHidden&&hidden&&timelineRow.ActualHeight>0)timelinePanelHeight=timelineRow.ActualHeight;uiHidden=hidden;var v=hidden?Visibility.Collapsed:Visibility.Visible;foreach(var p in sidePanels)p.Visibility=v;SyncPanelSizes();hint.Visibility=v;
 }
 void ShowKeybinds(){var d=new KeybindsDialog(this);if(NativePlacement.Offscreen){d.WindowStartupLocation=WindowStartupLocation.Manual;d.Left=NativePlacement.Left;d.Top=NativePlacement.Top;}d.ShowDialog();SyncSpeed();UpdateReadouts();}
 static T? AbilityInfoData<T>(Func<T> load) where T:class
 {
  try{return load();}
  catch(Exception error)when(error is IOException or UnauthorizedAccessException or JsonException or InvalidDataException or
                            ArgumentException or FormatException or InvalidOperationException or KeyNotFoundException){return null;}
 }
 string AbilityInfoText()
 {
  if(!ReferenceEquals(ReplayPacks.Active,replay))return "Ability presentation status is available for the active replay.";
  var lines=new List<string>();
  var facts=RecordedAbilityEffects.Available?AbilityInfoData(RecordedAbilityEffects.LoadBundled):null;
  if(replay.RecordedEffects is not null)
   lines.Add(facts is null?"Recorded effect data is unavailable.":$"This replay contains {Plural(facts.Effects.Count,"recorded effect event")}.");
  var world=replay.Abilities is { } layer&&File.Exists(layer.Path)?AbilityInfoData(AbilityData.LoadBundled):null;
  if(replay.Abilities is not null)
   lines.Add(world is null?"Recorded world-ability data is unavailable.":"Recorded world-ability data is available.");
  if(lines.Count==0)return "No recorded ability data is available for this replay.";
  if(!EffectSwitches.AbilitiesOn||Environment.GetEnvironmentVariable("MVM_ABILITIES_OFF")=="1")lines.Add("Ability presentation is turned off.");
  else
  {
   if(world is not null)lines.AddRange(EffectCoverage.Notes(replay.Build,EffectSets.Current,AbilityInfoData(()=>EffectCoverage.Current()!)));
   if(!replay.BuiltIn&&facts is {Effects.Count:>0})
   {
    var (status,bindings)=NativeVfxScene.RecordedWorldStatus(replay);
    lines.Add(status switch
    {
     NativeVfxScene.RecordedWorldAssetStatus.Disabled=>"Recorded third-person raster effects are turned off.",
     NativeVfxScene.RecordedWorldAssetStatus.NeedsPlayers=>"Recorded third-person raster effects require available player poses.",
     NativeVfxScene.RecordedWorldAssetStatus.Unconfigured=>"No pinned assets are configured for recorded third-person raster effects.",
     NativeVfxScene.RecordedWorldAssetStatus.Pending=>"Checks for the configured third-person raster assets are pending.",
     NativeVfxScene.RecordedWorldAssetStatus.NoBindings=>"The verified third-person raster assets match zero recorded effect windows.",
     NativeVfxScene.RecordedWorldAssetStatus.Bound=>$"Pinned third-person raster assets have {Plural(bindings,"binding")} to recorded effect windows. Visibility depends on the player pose and supported particle parts.",
     _=>"The configured third-person raster assets are unavailable for this replay."
    });
   }
  }
  return string.Join(" ",lines);
 }
 // Replay info and limits, derived from the open replay (counts, roster, loaded map and absent layers).
 internal string InfoText
 {
  get
  {
   if(replay.SourceMap is { } sourceMap&&project.Demo.SourceTake is { } take)
   {
    var actors=project.SceneObjects?.Count(o=>o.Kind=="actor")??0;
    return $"Your take on {sourceMap.Name}.\n{Path.GetFileName(replay.ReplayPath)} · {Clock(take.EndMs-take.StartMs)} · {actors} scene actor{(actors==1?"":"s")}"+(replay.MapPropsNote is { } missing?"\n"+missing:"");
   }
   var miks=match.Players.Any(p=>p.AgentCodename=="Iris");var self=match.Kills.Count(k=>k.Killer==k.Victim);
   string Count(int n,string one)=>n.ToString(System.Globalization.CultureInfo.InvariantCulture)+" "+one+(n==1?"":"s");
   var abilities=AbilityInfoText();
   var tail="";
   if(!replay.BuiltIn)
   {
    var map=ReplayPacks.MapFor(replay);var rec=match.RecordingPlayer>=0?match.Players[match.RecordingPlayer]:null;
    tail=(map is { Placeholder: false } m?(m.HasSourceLighting?$"The map is {m.Name} ({m.Codename}) with the recovered lighting layers its map pack holds; paired native footage is still needed to assess visual parity."+(m.Note.IndexOf("Not reproduced:",StringComparison.Ordinal) is var nr and >=0?" "+m.Note[nr..].TrimEnd():""):$"The map is {m.Name} ({m.Codename}) without recovered lighting (base colour, flat shading)."):map is {Flat:true}?$"{replay.MapName} is not prepared on this PC: the ground is a flat map made from the players' recorded paths, not the real map.":$"{replay.MapName} ({replay.MapCodename}) is not built yet: the ground is a placeholder footprint from recorded player positions, not map geometry.")+
     " No owned first-person clip exists for this replay; first-person arms are reconstructed for every player."+(rec is null?" No recording player is named for this replay.":$" Recording player: {rec.Label} ({replay.RecordingBasis.TrimEnd('.')}).")+
     (PresentationBindings.SkinsTold() is { } skins?" "+skins:"")+(PresentationBindings.AimNote() is { } aim?" "+aim:"")+string.Concat(new[]{"inspections","movement_state","muzzle"}.Where(k=>replay.Absent.ContainsKey(k)&&(k!="muzzle"||!NativeMuzzlePresentation.Available)).Select(k=>$" Off for this replay: {k.Replace('_',' ')} ({replay.AbsentReason(k)})."))+(SpikePresentation.Note() is { } spike?" "+spike:"");
   }
   var teamless=match.Players.Count(p=>!MatchTeams.Known(p.Team));var friendly=match.SameTeamKills;
   string[] apart=[..new[]{self>0?"a recorded self-kill":"",friendly>0?Count(friendly,"team kill"):""}.Where(x=>x.Length>0)];
   var teams=teamless==match.Players.Count?" Teams are unknown for this replay"+(match.TeamsUnknownReason.Length>0?": "+match.TeamsUnknownReason:"."):(match.Players.Any(p=>p.TeamInferred)?" Teams are inferred from spawn side and agree with every kill"+(apart.Length>0?" other than "+string.Join(" and ",apart):"")+".":" Teams are recorded in this replay's decoded data.")+(teamless>0?$" {Count(teamless,"player")} without a known team.":"");
   return $"Recorded data, whole match (0:00–{Clock(match.DurationMs)}): {Count(match.Rounds.Count,"round")}, {Count(match.Players.Count,"player")}, {Count(match.Kills.Count,"kill")}{(self>0?$" ({Count(self,"self-kill")})":"")}.\n\n"+
    "Player view follows recorded aim, equipment and firing. Reload, zoom and weapon cosmetic states are used where this replay's decoded layers provide them. Native rigs use the selected agent's own arms; unavailable weapon skins use the class default look. Animation blending, camera punch and some skin shaders remain reconstructed. "+abilities+" Dead players and gaps have no POV.\n\n"+
    "Free camera: your own camera over recorded player positions, equipment and life events. Bodies use native locomotion, firing and death clips. Animation graph, phase, attachments and corpse lifetime are reconstructed.\n\n"+
    "Agent display names come from the recorded agent codenames"+(miks?"; Miks is identified from the local cooked display-name string for Iris.":".")+teams+" Player names are not decoded. The crosshair is VALORANT's default (the player's own settings are not in the replay). Complex skin material effects, particle simulation and audio are incomplete. "+
    (replay.BuiltIn?MapInfoLine+" Paired native footage is still needed to assess exact visual parity.":tail);
  }
 }
 void ShowInfo()
 {
  if(infoWindow is not null){infoWindow.Activate();return;}
  string Details()=>InfoText+"\n\nSmooth View smooths recorded view angles for presentation; its true-aim crosshair marks recorded aim. POV feel adds authored camera motion, reconstructed weapon kick, bob, sway, weapon FOV, handedness and class pivots."+
   "\n\nSky, clouds, moon/night and rain are authored (no native source). Wet-film ratios and puddle colour translate measured native material parameters; the rest of the water appearance is authored.";
  var text=new TextBlock{Text=Details(),TextWrapping=TextWrapping.Wrap,Margin=new(16)};
  var content=new StackPanel();
  var window=new Window{Owner=this,Title="Replay info and limits",Width=560,Height=460,Background=Res("Panel",28,28,28),ShowInTaskbar=false,WindowStartupLocation=WindowStartupLocation.CenterOwner,Content=new ScrollViewer{Content=content}};
  if(!replay.BuiltIn&&replay.RecordedEffects is not null)
  {
   const string label="Refresh installed ability effects";
   var refresh=new Button{Content=label,HorizontalAlignment=HorizontalAlignment.Left,Margin=new(16,16,16,0),Padding=new(10,4,10,4)};
   refresh.Click+=async(_,_)=>
   {
    if(rendering){refresh.ToolTip="Finish the current render before refreshing ability effects.";return;}
    refresh.IsEnabled=false;refresh.Content="Checking installed ability effects…";refresh.ToolTip=null;
    try
    {
     var applied=await NativeVfxScene.RefreshRecordedWorldAsync(replay,()=>!rendering&&ReferenceEquals(infoWindow,window));
     if(applied){text.Text=Details();gpu.Invalidate();}
     else refresh.ToolTip="The check was interrupted. Refresh again when Studio is ready.";
    }
    catch(Exception error){refresh.ToolTip=error.Message;}
    finally{refresh.Content=label;refresh.IsEnabled=true;}
   };
   content.Children.Add(refresh);
  }
  content.Children.Add(text);infoWindow=window;DarkTitle(infoWindow);
  if(NativePlacement.Offscreen){infoWindow.WindowStartupLocation=WindowStartupLocation.Manual;infoWindow.Left=NativePlacement.Left;infoWindow.Top=NativePlacement.Top;}infoWindow.Closed+=(s,e)=>infoWindow=null;infoWindow.Show();
 }
 void OpenFolder(string? path){if(path is null||NativePlacement.Offscreen)return;try{Process.Start(new ProcessStartInfo("explorer.exe",File.Exists(path)?$"/select,\"{path}\"":$"\"{path}\""){UseShellExecute=true});}catch(Exception){}}
 // ---- project
 internal void SetViewportMode(ViewportDisplayMode mode)
 {
  if(rendering)return;ViewportDisplayModes.Validate(mode);project.ViewportMode=mode;gpu.DisplayMode=mode;var before=updating;updating=true;try{SyncShading();}finally{updating=before;}dirty=true;gpu.Invalidate();UpdateViewportTrace();
 }
 bool UseNativeAudio=>project.NativeAudioEnabled!=false&&project.Audio is not {Enabled:true}&&nativeAudioSession is {PlayableEventCount:>0};
 void LoadNativeAudio()
 {
  Func<NativeReplayAudioSession>? voices=replay.NativeAudio is not { } layer?null:()=>
  {
   var loaded=NativeReplayAudioSession.Load(layer.Path,replay.ReplaySha256,replay.Build);
   return string.Equals(loaded.ManifestSha256,layer.Sha256,StringComparison.OrdinalIgnoreCase)?loaded:throw new InvalidDataException("The replay audio manifest changed since it was prepared.");
  };
  var sounds=GunSoundBank.Load(voices,replay.ReplaySha256,replay.Build,match.DurationMs,Path.Combine(MatchData.DataDirectory,"gunfire.json"),()=>GunSoundBank.Find(ReplayPacks.AssetRoots(AppContext.BaseDirectory),AppContext.BaseDirectory),
   [(s,bank)=>RecordedWeaponState.Available?s.AddGunActions(bank,NativeReplayAudioSession.GunActions(match,RecordedWeaponState.LoadBundled(),NativeReplayAudioSession.RecordedSkins())):[],(s,bank)=>replay.MovementSounds is { } steps&&File.Exists(steps.Path)?[s.AddSteps(bank,steps,[..match.Players.Select(p=>(p.CharacterGuid,p.AgentCodename))])]:[],(s,bank)=>s.AddEffectSounds(bank,NativeReplayAudioSession.EffectSounds(match,replay)),
    ..NativeReplayAudioSession.Scene(match,replay,()=>RecordedWeaponState.Available?RecordedWeaponState.LoadBundled():null,NativeReplayAudioSession.RecordedSkins)]);
  nativeAudioSession=sounds.Session;nativeAudioProblem=sounds.VoiceProblem;gunSoundText=sounds.GunText;gunSounds=sounds.Guns;audioMixPanel.Status=gunSounds is null?gunSoundText:null;
 }
 MenuItem NativeAudioMenuItem()
 {
  nativeAudioMenu=new MenuItem{IsCheckable=true};ToolTipService.SetShowOnDisabled(nativeAudioMenu,true);SyncNativeAudioMenu();
  nativeAudioMenu.Click+=(_,_)=>{project.NativeAudioEnabled=nativeAudioMenu.IsChecked?null:false;dirty=true;SyncNativeAudio();UpdateAudioPreview(playing&&!rendering,time,speed,forceSeek:true);status.Text=nativeAudioMenu.IsChecked?"Replay sounds enabled.":"Replay sounds muted.";};
  return nativeAudioMenu;
 }
 void SyncNativeAudioMenu()
 {
  // A complete selected VO capture does not establish complete game-audio coverage.
  if(nativeAudioMenu is null)return;var partial=nativeAudioSession is not null;
  nativeAudioMenu.Header=partial?"Replay sounds (partial)":"Replay sounds";nativeAudioMenu.IsChecked=project.NativeAudioEnabled!=false;nativeAudioMenu.IsEnabled=!rendering&&nativeAudioSession is {PlayableEventCount:>0};
  var lines=new List<string>();if(project.Audio is {Enabled:true}&&nativeAudioSession is not null)lines.Add("The attached recording takes precedence over replay sounds.");
  if(nativeAudioPreview.Problem is { } problem)lines.Add("Replay sounds unavailable: "+problem);if(gunSoundText is not null)lines.Add(gunSoundText);
  if(nativeAudioProblem is { } voices)lines.Add("Voice lines could not be used: "+voices);else if(nativeAudioSession is {CapturedEventCount:>0} spoken)lines.Add(FormattableString.Invariant($"Voice lines: {spoken.VoiceEventCount:N0} of {spoken.CapturedEventCount:N0}")+(spoken.CaptureComplete&&spoken.ReachedEof?"":", from part of the match"));
  if(partial)lines.Add("Times are recorded. Loudness, sides and the choice between similar clips are a best guess.");
  nativeAudioMenu.ToolTip=lines.Count==0?"No sounds have been prepared for this replay.":string.Join("\n",lines);
 }
 NativeAudioListenerContext? audioPreviewListener;string? audioPreviewListenerKey;
 void RestoreAudioMix(AudioMix mix){project.AudioMix=mix.IsDefault?null:mix;audioMixPanel.Set(mix);dirty=true;nativeAudioPreview.SetMix(mix);UpdateAudioPreview(playing&&!rendering,time,speed,forceSeek:true,resetListenerEpoch:false);}
 void OnAudioMixChanged(AudioMix mix){if(rendering)return;sceneKeys.ChangeValue(project.AudioMix??AudioMix.Default,mix,RestoreAudioMix,"Sound levels updated.",audioMixPanel.Gesture);}
 void SyncNativeAudio(){nativeAudioPreview.SetSession(UseNativeAudio?nativeAudioSession:null);audioPreviewListener=null;audioPreviewListenerKey=null;lastNativeAudioProblem=null;SyncNativeAudioMenu();}
 NativeAudioListenerContext NativeListenerForCamera(bool authored,int who,Func<long,CameraPose?> cameraAt,string identity,bool dynamicPreview=false)
 {
  // Match tracks are immutable. Capture the match and player identity rather than reading WPF
  // controls from the audio worker; an authored camera never impersonates the selected player.
  var source=match;var owner=authored?null:source.Players[who];var fov=project.PlayerCameraFov;
  NativeAudioListenerFrame? Listener(double milliseconds)
  {
   var t=(long)Math.Clamp(milliseconds,0,source.DurationMs);var pose=cameraAt(t)??(authored?null:source.PovCameraOrLastValid(who,t,fov).Pose);
   return pose is null?null:new(owner?.CharacterGuid,owner?.Team??'?',pose.X,pose.Y,pose.Z,pose.Yaw);
  }
  NativeAudioEmitterFrame? Emitter(int actor,double milliseconds)
  {
   var t=(long)Math.Clamp(milliseconds,0,source.DurationMs);var index=source.IndexOfGuid(actor);
   if(index<0)
   {
    for(var i=0;i<source.Players.Count;i++)if(source.PossessedPawnAt(i,t)==actor)
    {if(index>=0)return null;index=i;}
   }
   if(index<0)return null;var player=source.Players[index];
   if(source.Sample(index,t) is not {} sample)return new(player.CharacterGuid,player.Team,double.NaN,double.NaN,double.NaN);
   var at=sample.NativeRootCm;return new(player.CharacterGuid,player.Team,at.X,at.Y,at.Z);
  }
  return new(identity,Listener,Emitter,dynamicPreview);
 }
 NativeAudioListenerContext PreviewNativeListener()
 {
  if(tab==1)
  {
   if(SelectedActor is { } actor)
   {
    var sourceId="actor:"+actor.Id+":"+editor.Edits;
    if(audioPreviewListenerKey==sourceId&&audioPreviewListener is not null)return audioPreviewListener;
    var frozenActor=actor;var frozenShots=editor.Shots.Where(s=>s.PovActorId==actor.Id).Select(CameraMath.CopyShot).ToArray();var actorFov=project.PlayerCameraFov;
    audioPreviewListenerKey=sourceId;return audioPreviewListener=NativeListenerForCamera(true,player,t=>SceneActors.CameraFor(frozenActor,frozenShots,t,actorFov),sourceId);
   }
   var who=player;var key="player:"+match.Players[who].CharacterGuid;
   if(audioPreviewListenerKey==key&&audioPreviewListener is not null)return audioPreviewListener;
   var source=match;var fov=project.PlayerCameraFov;
   audioPreviewListenerKey=key;return audioPreviewListener=NativeListenerForCamera(false,who,t=>source.PovCameraOrLastValid(who,t,fov).Pose,key);
  }
  var pose=freePose;
  if(followPath&&(editor.Active.Keys.Count>0||editor.Active.BoneAttachment is not null))
  {
   var key="campath:"+System.Runtime.CompilerServices.RuntimeHelpers.GetHashCode(editor)+":"+editor.Active.Id+":"+editor.Edits+":"+editor.Active.LookAt;
   if(audioPreviewListenerKey==key&&audioPreviewListener is not null)return audioPreviewListener;
   var path=NativeAudioCameraPath.Capture(editor.Active,pose);
   audioPreviewListenerKey=key;return audioPreviewListener=NativeListenerForCamera(true,player,path,key);
  }
  var freeKey=flying||looking?audioPreviewListenerKey??FormattableString.Invariant($"free:{Math.Round(pose.X/400):0},{Math.Round(pose.Y/400):0},{Math.Round(pose.Z/400):0},{Math.Round(pose.Yaw/45):0}"):FormattableString.Invariant($"free:{Math.Round(pose.X/400):0},{Math.Round(pose.Y/400):0},{Math.Round(pose.Z/400):0},{Math.Round(pose.Yaw/45):0}");
  if(audioPreviewListenerKey==freeKey&&audioPreviewListener is not null)return audioPreviewListener;
  audioPreviewListenerKey=freeKey;return audioPreviewListener=NativeListenerForCamera(true,player,_=>pose,freeKey,true);
 }
 void UpdateAudioPreview(bool transportPlaying,long replayTimeMs,double playbackRate,bool forceSeek=false,bool resetListenerEpoch=true)
 {
  var heard=(project.AudioMix??AudioMix.Default).ForSpeed(playbackRate);
  if(transportPlaying&&playing&&movie?.Current is { } stop){if(stop.Freeze is not null)transportPlaying=false;else playbackRate*=stop.Speed;}
  audioPreview.Update(transportPlaying,replayTimeMs,playbackRate,forceSeek);
  if(heard!=nativeAudioPreview.Mix){nativeAudioPreview.SetMix(heard);forceSeek=true;}
  nativeAudioPreview.UpdateListenerAware(UseNativeAudio&&transportPlaying,replayTimeMs,playbackRate,forceSeek,UseNativeAudio?PreviewNativeListener():null,resetListenerEpoch);
  if(UseNativeAudio&&nativeAudioPreview.Problem!=lastNativeAudioProblem){lastNativeAudioProblem=nativeAudioPreview.Problem;if(lastNativeAudioProblem is { } error)status.Text="Replay sounds unavailable: "+error;SyncNativeAudioMenu();}
 }
 void PauseAudio(){audioPreview.Pause();nativeAudioPreview.Pause();}
 internal void SetAudioTrackForChecks(ReplayAudioTrack? track){ReplayAudioTrack.Validate(track);project.Audio=track?.Copy();audioPreview.SetTrack(project.Audio);SyncNativeAudio();dirty=true;status.Text=track is null?"Audio recording removed.":"Audio recording attached. Playback and MP4 use its replay-time alignment.";}
 void AttachAudio()
 {
  var picker=new Microsoft.Win32.OpenFileDialog{Title="Attach a recorded game-audio track or soundtrack",Filter="WAV recording (*.wav)|*.wav"};if(picker.ShowDialog(this)!=true)return;
  var offset=Prompt("Audio alignment","Replay time in seconds where this recording begins",(project.Audio?.ReplayStartMs/1000d??0).ToString("0.###",System.Globalization.CultureInfo.InvariantCulture),"Attach");if(offset is null)return;
  if(!double.TryParse(offset,System.Globalization.NumberStyles.Float,System.Globalization.CultureInfo.InvariantCulture,out var seconds)||!double.IsFinite(seconds)||Math.Abs(seconds)>86400){status.Text="Use an audio start time between -86400 and 86400 seconds.";return;}
  SetAudioTrackForChecks(ReplayAudioTrack.FromWaveFile(picker.FileName,(long)Math.Round(seconds*1000)));
 }
 ReplayWorkArea InitialWorkArea()=>ReplayWorkArea.Full(0,match.DurationMs);
 StudioCheckpoints? checkpoints;
 CheckpointCapture CaptureCheckpoint()
 {
  var snapshot=project.Copy();Capture(snapshot);snapshot.ModifiedUtc=DateTimeOffset.UtcNow;
  return new(CineProjectStore.Serialize(snapshot),session?.PathName,session?.SavedHash,ScreenMedia.ProjectFolder??store.ProjectsFolder,store.ProjectsFolder,snapshot.ModifiedUtc);
 }
 internal bool SaveProject()
 {
  // While rendering every edit is locked and was committed when the render began, so the visible state is saved as it is.
  if(!rendering&&!CommitEnvironmentEdits())return false;if(session is null)return SaveProjectAs();
  try{Capture(session.Project);session.Save(DateTimeOffset.Now);checkpoints?.Reset();dirty=false;QueueThumbnail(session);store.TryTouch(session.PathName,session.Project);status.Text="Project saved: "+session.PathName;UpdateTitle();return true;}
  catch(Exception error){status.Text="Project not saved: "+error.Message;status.ToolTip=error.Message;return false;}
 }
 internal bool SaveProjectAs(string? forcedPath=null)
 {
  if(!rendering&&!CommitEnvironmentEdits())return false;var path=forcedPath;
  if(path is null){var picker=new Microsoft.Win32.SaveFileDialog{Title="Save project",Filter="Valorant Director project (*.mvmcine)|*.mvmcine",FileName=project.Name,InitialDirectory=store.ProjectsFolder,OverwritePrompt=false};if(picker.ShowDialog(this)!=true)return false;path=picker.FileName;}
  path=Path.GetFullPath(path);if(!path.EndsWith(CineProjectStore.Extension,StringComparison.OrdinalIgnoreCase))path+=CineProjectStore.Extension;
  if(session is not null&&string.Equals(path,Path.GetFullPath(session.PathName),StringComparison.OrdinalIgnoreCase))return SaveProject();
  if(File.Exists(path)){status.Text="A project with that name already exists there. Choose a new name (projects are never overwritten).";return false;}
  try
  {
   var created=store.Create(Path.GetDirectoryName(path)!,Path.GetFileNameWithoutExtension(path),replay.ReplaySha256,project.Demo.PathHint,match.DurationMs);var target=created.Project;
   target.Demo.SourceTake=project.Demo.SourceTake;
   if(target.Demo.SourceTake is not null)target.Demo.PathHint=replay.ReplayPath;
   target.Shots.Clear();target.Shots.AddRange(project.Shots.Select(s=>JsonSerializer.Deserialize<CameraShot>(JsonSerializer.Serialize(s))!));target.Notes=project.Notes;target.SelectedActorId=project.SelectedActorId;target.PlayerCameraFov=project.PlayerCameraFov;target.ShotCameraFov=freePose.Fov;target.Composition=project.Composition?.Clone();target.Weather=project.Weather?.Clone();target.WorkArea=project.WorkArea;target.Loop=project.Loop?.Copy();target.ViewportMode=project.ViewportMode;target.Audio=project.Audio?.Copy();target.NativeAudioEnabled=project.NativeAudioEnabled;target.AudioMix=project.AudioMix;target.SmoothView=project.SmoothView?.Copy();target.PovFeel=project.PovFeel is null?null:new(project.PovFeel,StringComparer.Ordinal);target.SkinOverrides=CopySkins(project.SkinOverrides);target.HiddenPlayers=project.HiddenPlayers is null?null:[..project.HiddenPlayers];var active=editor.Active.Id;
   // Keep the current session and undo histories until the new file is safely written.
   // A render in progress keeps its own reference to the previous editor, so rebinding here does not change what it draws.
   Capture(target);if(ScreenMedia.ProjectFolder is { } from){ScreenMedia.CarryTo(target.SceneObjects,from,Path.GetDirectoryName(path)!);SprayPaint.CarryTo(target.SceneObjects,from,Path.GetDirectoryName(path)!);}created.Save(DateTimeOffset.Now);Rebind(created,target);if(editor.Shots.Any(s=>s.Id==active))editor.Select(active);dirty=false;QueueThumbnail(created);store.TryTouch(created.PathName,target);
   RebuildCampaths();RebuildKeys();status.Text="Project saved: "+created.PathName;UpdateTitle();return true;
  }
  catch(Exception error){status.Text="Project not saved: "+error.Message;status.ToolTip=error.Message;return false;}
 }
 // Outliner > Scene objects > +: lights, screens (Add > Screen) and the native prop picker.
 internal ContextMenu ObjectAddMenu(FrameworkElement target)
 {
  var menu=new ContextMenu{PlacementTarget=target,Placement=System.Windows.Controls.Primitives.PlacementMode.Bottom};
  MenuItem M(string header,Action a){var m=new MenuItem{Header=header};m.Click+=(s,e)=>{CrashReporter.Note("Menu: Add "+header);properties.Select("objects");Act(a);};return m;}
  menu.Items.Add(M("Point light",()=>objectPanel?.Add("point")));menu.Items.Add(M("Spotlight",()=>objectPanel?.Add("spot")));menu.Items.Add(M("Area light",()=>objectPanel?.Add("rect")));menu.Items.Add(M("Downward spotlight",()=>objectPanel?.AddDownwardSpotlight()));menu.Items.Add(new Separator());menu.Items.Add(M("Actor",()=>objectPanel?.AddActor()));
  var screen=new MenuItem{Header="Screen"};screen.Items.Add(M("CRT TV",()=>objectPanel?.AddScreen(ScreenSettings.Crt)));screen.Items.Add(M("Flat screen",()=>objectPanel?.AddScreen(ScreenSettings.Flat)));screen.Items.Add(M("Floating panel",()=>objectPanel?.AddScreen(ScreenSettings.Panel)));screen.Items.Add(M("From your model (.glb)…",()=>objectPanel?.AddCustomScreenFromMenu()));menu.Items.Add(screen);
  menu.Items.Add(new Separator());menu.Items.Add(M("Spray group",()=>objectPanel?.NewPaintGroup()));menu.Items.Add(M("Image spray…",()=>{if(tab!=0)SetTab(0);objectPanel?.ChooseBrushImage();}));
  menu.Items.Add(new Separator());menu.Items.Add(M("Native prop…",()=>objectPanel?.OpenEditor()));return menu;
 }
 // Screen media and own models live next to the open project file (the projects folder until it has one).
 void UseScreenFolder()=>ScreenMedia.ProjectFolder=session is { } open?Path.GetDirectoryName(Path.GetFullPath(open.PathName)):store.ProjectsFolder;
 void Rebind(CineProjectSession? s,CineProject p){checkpoints?.Reset();editor.Changed-=OnEditorChanged;session=s;project=p;UseScreenFolder();editor=NewEditor();editor.Changed+=OnEditorChanged;selectedKeyId=null;seenCampathEdits=editor.Edits;historyOrder.Clear();movementUndo.Clear();movementRedo.Clear();presetUndo.Clear();presetRedo.Clear();compoundSceneUndo.Clear();compoundSceneRedo.Clear();skinUndo.Clear();skinRedo.Clear();ClearVisibilityHistory();ClearSpeedHistory();SyncHidden();movementPresets.ForgetActive();}
 internal CineProject SnapshotForChecks(){var s=project.Copy();Capture(s);return s;}
 // For a crash (CrashReporter): the open project with the editor's visible state as Save would write it (on this window's thread), and
 // the document as it is when that thread does not answer.
 CrashReporter.ProjectState CrashState()=>new(session?.PathName,project.Name,store.ProjectsFolder,dirty,()=>{var s=project.Copy();Capture(s);s.ModifiedUtc=DateTimeOffset.UtcNow;return CineProjectStore.Serialize(s);},()=>CineProjectStore.Serialize(project),Dispatcher);
 void Capture(CineProject p)
 {
  p.ShotCameraFov=freePose.Fov;p.PlayerCameraFov=project.PlayerCameraFov;p.ActiveShotId=editor.Active.Id;p.PlayheadMs=time;p.ActiveTab=tab==0?CineProject.TabShot:CineProject.TabPlayer;p.SelectedPlayer=player;p.SelectedActorId=project.SelectedActorId;p.Crosshair.Enabled=showCrosshair.IsChecked==true;p.ShowGameHud=showGameHud.IsChecked==true;if(!ReferenceEquals(p,project)){p.SmoothView=project.SmoothView?.Copy();p.PlayerView=project.PlayerView;p.LookShader=project.LookShader;p.Titles=project.Titles;p.PovFeel=project.PovFeel is null?null:new(project.PovFeel,StringComparer.Ordinal);p.SkinOverrides=CopySkins(project.SkinOverrides);p.HiddenPlayers=project.HiddenPlayers is null?null:[..project.HiddenPlayers];}
  p.Render.Quality=RenderSettings.ChosenQuality;p.Render.SampleBudget=RenderSettings.CustomSampleBudget;p.Render.Size=RenderSettings.Size;p.Render.CustomWidth=RenderSettings.CustomSize?.Width;p.Render.CustomHeight=RenderSettings.CustomSize?.Height;p.Render.Rate=RenderSettings.Rate;p.Render.Look=RenderSettings.Look;p.Render.Focus=RenderSettings.Focus;p.Render.OutputFolder=RenderSettings.OutputFolder;
  p.Render.FrameRate=RenderSettings.CustomFrameRate;p.Render.Speed=RenderSettings.Speed==1?null:RenderSettings.Speed;p.Render.MotionBlurSamples=RenderSettings.MotionBlurSamples==MotionBlurSettings.DefaultSamples?null:RenderSettings.MotionBlurSamples;p.Render.ShutterAngle=Math.Abs(RenderSettings.ShutterAngle-MotionBlurSettings.DefaultShutterDeg)<1e-6?null:RenderSettings.ShutterAngle;p.Render.MotionBlurSplitSamples=RenderSettings.MotionBlurSplitSamples?null:false;p.Render.TimeCurve=RenderSettings.TimeCurve is {Length:>0} timeCurve?timeCurve:null;p.Render.Freezes=RenderSettings.Freezes is {Length:>0} freezes?freezes:null;p.Render.Video=RenderSettings.Video;
  p.Render.Format=RenderSettings.Format is ExportFormat.H264 or ExportFormat.Png8?null:ExportFormats.Of(RenderSettings.Format).Id;p.Render.StillFormat=RenderSettings.StillFormat==ExportFormat.Png8?null:ExportFormats.Of(RenderSettings.StillFormat).Id;
  p.Render.VideoLevels=RenderSettings.Range==VideoRange.Limited?null:ExportFormats.RangeId(RenderSettings.Range);p.Render.TransparentSky=RenderSettings.TransparentSky?true:null;p.Render.CameraData=RenderSettings.CameraData?true:null;p.WorkArea=project.WorkArea;p.Loop=project.Loop?.Copy();p.ViewportMode=project.ViewportMode;p.Audio=project.Audio?.Copy();p.NativeAudioEnabled=project.NativeAudioEnabled;
  p.Render.Passes=RenderPassSettings.ForProject(RenderSettings.Passes);p.Effects=EffectSwitches.ForProject(EffectSwitches.Current);p.AudioMix=project.AudioMix;
  p.Composition=CompositionState.Merge(p.Composition,RenderSettings.CaptureComposition());
  p.SceneKeys=sceneKeys.Export();p.SceneObjects=RenderSettings.Composition.Objects is {Count:>0} objects?[..SceneObjects.Copy(objects)]:null;
 }
 // A save during a render leaves the GPU to the render: its thumbnail is captured once the render ends.
 readonly List<CineProjectSession> pendingThumbnails=[];
 Task<(byte[] Pixels,int Width,int Height)>? thumbnailReadback;
 async Task<(byte[] Pixels,int Width,int Height)> ReadThumbnailFrameAsync()
 {
  var pending=thumbnailReadback;
  if(pending is null||pending.IsCompleted)thumbnailReadback=pending=gpu.CaptureGpuPixelsAsync().WaitAsync(TimeSpan.FromSeconds(10));
  try{return await pending;}
  finally{if(ReferenceEquals(thumbnailReadback,pending))thumbnailReadback=null;}
 }
 internal void EnsureProjectThumbnail()
 {
  if(session is { } opened)
   opened.EnsureThumbnailAsync(()=>IsLoaded&&!rendering&&ReferenceEquals(session,opened),ReadThumbnailFrameAsync).Forget(this);
 }
 void QueueThumbnail(CineProjectSession s){if(!rendering){SaveThumbnailAsync(s).Forget(this);return;}pendingThumbnails.RemoveAll(p=>string.Equals(p.PathName,s.PathName,StringComparison.OrdinalIgnoreCase));pendingThumbnails.Add(s);}
 Task SaveThumbnailAsync(CineProjectSession s)=>SaveThumbnailsAsync([s]);
 // One readback for every project saved during a render: the viewport allows one pending readback at a time.
 async Task SaveThumbnailsAsync(CineProjectSession[] sessions){try{var visible=session;var (pixels,w,h)=await ReadThumbnailFrameAsync();if(!ReferenceEquals(session,visible))return;foreach(var s in sessions)try{s.SaveThumbnail(pixels,w,h);}catch(Exception){}}catch(Exception){}}
 // The project's picture shows the view it was left in: every save takes one, and so does closing, unless the changes were thrown away.
 bool discarded;internal static bool LeavePictureForChecks;
 bool LeavesPicture=>session is not null&&!discarded&&!rendering&&GpuFailure is null&&IsVisible&&WindowState!=WindowState.Minimized&&(!NativePlacement.Offscreen||LeavePictureForChecks);
 // The empty map from above, once per prepared map, for the start screen's Demos. It waits until nothing plays or renders.
 bool mapPictureAsked;
 internal async Task EnsureMapPictureAsync()
 {
  var map=gpu.SourceScene.SourceMap;if(mapPictureAsked||map is {Placeholder:true}||map?.Flat==true||replay.SourceMap is not null||MapPictures.PathOf(replay.MapName) is not { } path)return;mapPictureAsked=true;
  try
  {
   if(!await Task.Run(()=>MapPictures.Missing(path)))return;
   var roots=new List<Point3D>();for(var t=0L;t<match.DurationMs;t+=4000)for(var i=0;i<match.Players.Count;i++)if(match.Sample(i,t) is {Alive:true} at)roots.Add(at.NativeRootCm);
   if(MapPictures.View(roots) is not { } pose)return;var everyone=PlayerVisibility.For([..Enumerable.Range(0,match.Players.Count)],match);
   for(var attempt=0;attempt<60&&IsLoaded;attempt++)
   {
    await Task.Delay(NativePlacement.Offscreen?500:4000);if(!IsLoaded)return;if(rendering||playing||WindowState==WindowState.Minimized||LookShaders.Current is not null)continue;
    try
    {
     using var limit=new CancellationTokenSource(TimeSpan.FromSeconds(15));
     var pixels=await gpu.CaptureMapPictureAsync(new ReplayFrame(0,pose,-1,-1,false,false,"Map picture",FirstPersonWeapon:false,Pov:PovKind.None){Hidden=everyone},MapPictures.Width,MapPictures.Height,limit.Token);
     await Task.Run(()=>{Directory.CreateDirectory(Path.GetDirectoryName(path)!);var image=BitmapSource.Create(MapPictures.Width,MapPictures.Height,96,96,PixelFormats.Bgr32,null,pixels,MapPictures.Width*4);var png=new PngBitmapEncoder();png.Frames.Add(BitmapFrame.Create(image));var temporary=path+"."+Guid.NewGuid().ToString("N")+".partial";try{using(var file=new FileStream(temporary,FileMode.CreateNew,FileAccess.Write,FileShare.None))png.Save(file);File.Move(temporary,path,true);}finally{if(File.Exists(temporary))File.Delete(temporary);}});return;
    }
    catch(Exception error)when(error is InvalidOperationException or OperationCanceledException){}// the renderer was busy
   }
  }
  catch(Exception error)when(error is IOException or UnauthorizedAccessException or NotSupportedException or System.Runtime.InteropServices.ExternalException){System.Diagnostics.Trace.WriteLine("Map picture not saved: "+error.Message);}
 }
 bool ConfirmDiscard()
 {
  discarded=false;if(!dirty||NativePlacement.Offscreen)return true;var answer=MessageBox.Show(this,$"Save changes to {project.Name}?","Valorant Director",MessageBoxButton.YesNoCancel,MessageBoxImage.Question);
  discarded=answer==MessageBoxResult.No;return discarded||answer==MessageBoxResult.Yes&&SaveProject();
 }
 internal void SwitchTo(CineProjectSession s)
 {
  if(s.Project.Demo.Sha256!=replay.ReplaySha256||s.Project.Demo.SourceTake!=project.Demo.SourceTake)throw new InvalidDataException("Open that recording from the start screen to load its scene and timeline.");
  StopPlayback();StopFly();EndLook();Rebind(s,s.Project);ApplyProject(s.Project,true);store.TryTouch(s.PathName,s.Project);status.Text="Opened "+s.PathName;
  EnsureProjectThumbnail();
 }
 void NewProject()
 {
  if(!ConfirmDiscard())return;var name=Prompt("New project","Project name (saved in "+store.ProjectsFolder+")",store.SuggestName(),"Create");if(name is null)return;
  if(CineProjectStore.NameProblem(name) is { } problem){status.Text=problem;return;}
  if(project.Demo.SourceTake is { } binding)
  {
   var created=store.Create(store.ProjectsFolder,name.Trim(),replay.ReplaySha256,replay.ReplayPath,match.DurationMs);
   created.Project.Demo.SourceTake=binding;created.Project.WorkArea=new(binding.StartMs,binding.EndMs);created.Project.HiddenPlayers=[0];
   created.Save(DateTimeOffset.Now);SwitchTo(created);return;
  }
  SwitchTo(StudioStartup.CreateProject(store,store.ProjectsFolder,name.Trim(),ReplayViewerLauncher.BundledReplay));
 }
 void OpenProject()
 {
  var picker=new Microsoft.Win32.OpenFileDialog{Title="Open project",Filter=OpenableFiles.ProjectFilter,InitialDirectory=store.ProjectsFolder};if(picker.ShowDialog(this)==true)_=OpenFileAsync(picker.FileName);
 }
 // Closes this editor (the game sandbox needs the graphics memory) and opens Play yourself at the spot the camera shows.
 void PlayFromHere()
 {
  if(!ConfirmDiscard())return;var map=replay.SourceMap??ReplayPacks.MapFor(replay);
  var agent=project.Demo.SourceTake is null?null:project.SceneObjects?.FirstOrDefault(o=>o.Kind=="actor"&&o.Actor is {IsBot:not true})?.Actor?.Agent;
  LoaderLaunch.RequestPlay(new(map?.Codename,PlayStart.FromCamera(ShownPose()),agent));dirty=false;ReturnToStart=true;Close();
 }
 bool openingFile;
 // A project on the open recording switches in place. Anything else closes this editor and opens through the loading screen.
 internal async Task OpenFileAsync(string path)
 {
  if(openingFile)return;if(rendering){status.Text="Finish or cancel the render before opening another file.";return;}
  openingFile=true;
  try
  {
   var kind=OpenableFiles.Kind(path);
   if(kind==OpenableKind.Take){status.Text="Reading "+Path.GetFileName(path)+"…";path=await Task.Run(()=>TakeImport.Import(store,path).ProjectPath);}
   if(kind is OpenableKind.Take or OpenableKind.Project)
   {
    var next=await Task.Run(()=>CineProjectStore.Read(path));if(rendering)throw new InvalidOperationException("Finish or cancel the render before opening another file.");
    if(next.Demo.Sha256==replay.ReplaySha256&&next.Demo.SourceTake==project.Demo.SourceTake){if(ConfirmDiscard())SwitchTo(store.Open(path,match.DurationMs));return;}
   }
   if(kind==OpenableKind.None||!ConfirmDiscard())return;
   dirty=false;OpenNext=path;ReturnToStart=true;Close();
  }
  catch(Exception error)when(error is not OutOfMemoryException){status.Text="Could not open "+Path.GetFileName(path)+": "+error.Message;status.ToolTip=error.ToString();}
  finally{openingFile=false;}
 }
 async Task FillRecentAsync(MenuItem recent)
 {
  recent.Items.Clear();recent.Items.Add(new MenuItem{Header="(loading…)",IsEnabled=false});IReadOnlyList<RecentProject> list;try{list=await Task.Run(store.Recent);}catch(Exception error){list=[];status.Text=error.Message;}
  recent.Items.Clear();if(list.Count==0){recent.Items.Add(new MenuItem{Header="(no recent projects)",IsEnabled=false});return;}
  foreach(var r in list){var path=r.Path;var m=new MenuItem{Header=Path.GetFileNameWithoutExtension(path),ToolTip=path};m.Click+=(s,e)=>_=OpenFileAsync(path);recent.Items.Add(m);}
 }
 void FillVersions(MenuItem menu)
 {
  menu.Items.Clear();IReadOnlyList<ProjectVersions.Version> list=[];if(session is { } open)try{list=store.Versions?.List(open.PathName)??[];}catch(Exception error)when(error is IOException or UnauthorizedAccessException){status.Text=error.Message;}
  if(list.Count==0){menu.Items.Add(new MenuItem{Header=session is null?"(save the project first)":"(no earlier versions yet)",IsEnabled=false});return;}
  foreach(var v in list){var version=v;var m=new MenuItem{Header=v.SavedUtc.ToLocalTime().ToString("g"),ToolTip="Open this version as its own project"};m.Click+=(s,e)=>Act(()=>_=OpenFileAsync(ProjectVersions.Restore(version,session!.PathName)));menu.Items.Add(m);}
 }
 void CloseToStart(){if(rendering||!ConfirmDiscard())return;dirty=false;ReturnToStart=true;Close();}
 internal void CloseToStartForChecks()=>CloseToStart();
 internal void AbortOpen(){dirty=false;discarded=true;ReturnToStart=false;Close();}
 bool checkpointClosePending,checkpointCloseReady;
 void OnClosing(object? sender,System.ComponentModel.CancelEventArgs e)
 {
  if(checkpointCloseReady)return;
  if(checkpointClosePending){e.Cancel=true;return;}
  if(rendering){progressOverlay.RequestCancel();e.Cancel=true;status.Text="Cancelling the render. Close again once it stops.";return;}
  if(!ReturnToStart&&!ConfirmDiscard()){e.Cancel=true;return;}
  if(checkpoints is null&&!LeavesPicture)return;
  // The decision has been accepted. Keep this dispatcher alive for the durable retirement fence, then resume without prompting again.
  e.Cancel=true;checkpointClosePending=true;IsEnabled=false;_=FinishCheckpointCloseAsync();
 }
 async Task FinishCheckpointCloseAsync()
 {
  await System.Windows.Threading.Dispatcher.Yield(System.Windows.Threading.DispatcherPriority.Background);// let the cancelled Closing return even when there is nothing to drain
  try
  {
   if(LeavesPicture&&session is { } left)await Task.WhenAny(SaveThumbnailAsync(left),Task.Delay(2000));
   if(checkpoints is not null&&!await checkpoints.DrainForCloseAsync(TimeSpan.FromSeconds(3)))
    MessageBox.Show(this,"Recovery cleanup could not finish. An older checkpoint may be offered next time; your saved project is unchanged.\n\n"+checkpoints.LastError,"Valorant Director",MessageBoxButton.OK,MessageBoxImage.Warning);
  }
  finally{checkpointCloseReady=true;IsEnabled=true;Close();}
 }
 // ---- rendering (every editing control is locked while a render runs; Save and Save As stay usable, see RenderLock)
 string RenderLabel=>RenderSettings.PathTraced?$"path traced, {RenderSettings.Qualities[RenderSettings.Quality].Label}":"live renderer";
 (long Start,long End) PovRange(){var a=(long)Math.Clamp(seq.ViewStart,0,match.DurationMs-1000);var b=(long)Math.Min(match.DurationMs,seq.ViewEnd);if(b-a>120_000)b=a+120_000;return(a,Math.Min(match.DurationMs,Math.Max(a+1000,b)));}
 // A Shot render runs from the first to the last campath key; the end is exclusive, so one millisecond past the last key keeps
 // that key's own frame. A Player POV render, and a campath with fewer than two keys, take the work area.
 // MVM_SHOT_RANGE_WORK_AREA=1 gives Shot renders the work area again. Command-line checks other than --verify-shot-range also
 // keep the work area: they mark short work areas inside longer campaths to stay small.
 internal static bool ShotRangeFromKeys=Environment.GetEnvironmentVariable("MVM_SHOT_RANGE_WORK_AREA")!="1";
 internal (long Start,long End) SequenceRange(bool authored)
 {
  var keys=editor.Active.Keys;
  if(authored&&ShotRangeFromKeys&&keys.Count>=2){var first=Math.Clamp(keys[0].TimeMs,0,match.DurationMs);var last=Math.Min(match.DurationMs,keys[^1].TimeMs+1);if(last>first)return(first,last);}
  var area=seq.WorkArea;area.Validate(0,match.DurationMs);return(area.StartMs,area.EndMs);
 }
 internal async Task RenderAsync()
 {
  if(rendering||!CommitEnvironmentEdits())return;StopPlayback();var keys=editor.Active.Keys;var (pa,pb)=SequenceRange(false);var (sa,sb)=SequenceRange(true);var pl=match.Players[player];
  using var preparationPause=AutomaticReplayImport.PauseForRender();
  var warpedRange=TimeCurve.Active(RenderSettings.TimeCurve)||RenderSettings.Freezes is {Length:>0};
  static int WarpedFrames(VideoFrameRate fps,double speed,long a,long b)=>FrozenMoment.Build(TimeCurve.Active(RenderSettings.TimeCurve)?TimeCurve.FrameTimes(RenderSettings.TimeCurve!,fps,a,b):fps.FrameTimes(a,b,speed),RenderSettings.Freezes,fps,a,b).Times.Length;
  var dialog=new RenderDialog(this,$"{editor.Active.Name} · {Clock(sa)}–{Clock(sb)}",sb-sa,
   $"{SelectedActor?.Name??pl.Label} · {Clock(pa)}–{Clock(pb)}",pb-pa,true,
   windowDescription:SelectedActor is null?"Render this player's recorded view between the timeline work-area markers.":"Render the selected actor’s POV over the work area.",shotDescription:keys.Count>=2&&ShotRangeFromKeys?"From the first camera key to the last, with the Free camera.":null,allowBoth:true,crosshairOption:project.Crosshair.Enabled,initial:tab==0?RenderDialog.Target.Shot:RenderDialog.Target.Window,thumbnailAvailable:true,photographicAvailable:true)
   {PresetPrompt=value=>Prompt("Save render preset","Preset name",value,"Save"),CurveSetsSpeed=TimeCurve.Active(RenderSettings.TimeCurve),TimeCurveFrames=warpedRange?(fps,speed)=>WarpedFrames(fps,speed,pa,pb):null,ShotTimeCurveFrames=warpedRange?(fps,speed)=>WarpedFrames(fps,speed,sa,sb):null};
  if(NativePlacement.Offscreen){dialog.WindowStartupLocation=WindowStartupLocation.Manual;dialog.Left=NativePlacement.Left;dialog.Top=NativePlacement.Top;}
  dialog.SetTraceMetrics(gpu.FrameTraceMetrics);
  void Preview(object? sender,RenderPreviewRequest request){StopViewportTrace();if(Current is { } frame&&lookPreview is { } preview)preview.RequestExplicit(OutputFraming.Reframe(frame,request.Width,request.Height),request,(text,busy)=>{dialog.SetPreviewStatus(text,busy);if(!busy)dialog.SetTraceMetrics(gpu.FrameTraceMetrics);},dialog.SetPreviewImage).Forget(this);}
  void CancelPreview(object? sender,EventArgs args)=>lookPreview?.Cancel();
  void DraftChanged(object? sender,EventArgs args){lookPreview?.Cancel();dialog.ClearPreviewImage();dialog.SetPreviewStatus("Settings changed. Preview frame to update.");}
  StopViewportTrace();dialog.PreviewRenderRequested+=Preview;dialog.PreviewCancelRequested+=CancelPreview;dialog.DraftChanged+=DraftChanged;
  bool? accepted;try{accepted=dialog.ShowDialog();}finally{dialog.PreviewRenderRequested-=Preview;dialog.PreviewCancelRequested-=CancelPreview;dialog.DraftChanged-=DraftChanged;lookPreview?.Cancel();}
  if(dialog.PhotographicRequested){try{await RenderPhotographicStillAsync(dialog.PhotographicSettings);}finally{UpdateViewportTrace();}return;}
  if(accepted!=true){composition.Refresh();UpdateReadouts();UpdateViewportTrace();return;}dirty=true;LayoutViewport();composition.Refresh();UpdateReadouts();
  switch(dialog.Choice){case RenderDialog.Target.Still:await RenderStillAsync(dialog.IncludeCrosshair);break;case RenderDialog.Target.Thumbnail:await RenderThumbnailAsync();break;case RenderDialog.Target.Shot:await RenderSequenceAsync(true,false);break;default:await RenderSequenceAsync(false,dialog.IncludeCrosshair);break;}
 }
 readonly RenderEta renderEta=new();
 bool BeginRender(string title,string subtitle,string unit)
 {
  if(rendering||!CommitEnvironmentEdits())return false;if(LookShaderProblem is { } shaderProblem){status.Text=shaderProblem;return false;}renderEta.Reset();StopPlayback();StopFly();if(flyMode)ToggleUi();EndLook();objectPanel?.PaintCancel();paintCursor?.Clear();rendering=true;animations?.Suspend();LookShaders.Held=true;AutomaticReplayImport.SetRendering(true);if(objectGizmo is not null)objectGizmo.IsEnabled=false;lookPreview?.Cancel();StopViewportTrace();renderCts=new();foreach(var c in lockable)c.IsEnabled=false;SyncNativeAudioMenu();progressOverlay.Begin(title,subtitle,unit);if(MemoryRelease.BeforeRender(RenderSettings.PathTraced,HostMemory.Read()?.Available))MemoryRelease.Collect(false);CheckMemory(true);NoteTracingMemory();return true;
 }
 bool CommitEnvironmentEdits()
 {var worldReady=sceneEnvironment.CommitPendingEdits();if(worldReady&&(objectPanel?.Commit()??true))return true;properties.Select(worldReady?"objects":"scene");status.Text="Check the highlighted value on the "+(worldReady?"Objects":"World")+" page before saving or rendering.";return false;}
 void EndRender(string message,bool success,bool folder){progressOverlay.Hint=null;rendering=false;LookShaders.Held=false;AutomaticReplayImport.SetRendering(false);if(objectGizmo is not null)objectGizmo.IsEnabled=true;gpu.EndExposureSequence();gpu.RequestExportTargetRelease();renderCts?.Dispose();renderCts=null;foreach(var c in lockable)c.IsEnabled=true;SyncNativeAudioMenu();gpu.AuthoredCamera=tab==0;progressOverlay.End(message,success,folder);status.Text=message;Refresh();
  if(pendingThumbnails.Count>0){SaveThumbnailsAsync([..pendingThumbnails]).Forget(this);pendingThumbnails.Clear();}
  else EnsureProjectThumbnail();}
 void SetRenderFailureActions(int generation,CineProject origin,Action? retry,string heading,string message,string? details)
 {
  Action? safeRetry=retry is null?null:()=>
  {
   if(rendering||progressOverlay.JobGeneration!=generation)return;
   if(!ReferenceEquals(project,origin)){status.Text="The source project changed. Render again from the current project.";return;}
   retry();
  };
  var cleanMessage=CrashReporter.RedactPaths(message);
  var cleanDetails=CrashReporter.RedactPaths(string.IsNullOrWhiteSpace(details)?CrashReporter.SystemSummary():CrashReporter.SystemSummary()+Environment.NewLine+Environment.NewLine+details);
  progressOverlay.SetFailureActions(generation,safeRetry,()=>ErrorDialog.Show(this,heading,cleanMessage,cleanDetails));
 }
 TimeSpan? Remaining(TimeSpan elapsed,double done,double total){renderEta.Observe((int)done,(int)total,elapsed);return renderEta.Remaining(elapsed);}
 string SampleHint(int frame,int frames,int sample,int spp,TimeSpan elapsed){if(RenderSettings.Composition.AdaptiveSampling)return $"Frame {frame+1} of {frames} · adaptive pass {sample} · maximum {spp}";var left=renderEta.Remaining(elapsed);return $"Frame {frame+1} of {frames} · sample {sample} of {spp}"+(left is { } l?$" · about {RenderSettings.Duration(l.TotalSeconds)} left":"");}
 RenderLog BeginRenderLog(string path,object job)
 {
  var snapshot=project.Copy();Capture(snapshot);
  return RenderLog.Start(path,new{Job=job,Project=snapshot,ProjectFile=session?.PathName,LastSavedProjectSha256=session?.SavedHash,UnsavedChanges=dirty,
   Sources=new{replay.Title,replay.Build,replay.ReplaySha256,replay.MatchDataSha256,replay.TracksSha256,replay.GunfireSha256,replay.ManifestSha256,replay.MapName,replay.MapCodename,SceneSha256=gpu.SourceScene.SourceSha256},
   Renderer=new{QualityIndex=RenderSettings.Quality,Quality=RenderSettings.Qualities[RenderSettings.Quality].Label,PathTraced=RenderSettings.PathTraced,SampleBudget=RenderSettings.Samples,
    Width=RenderSettings.ExportWidth,Height=RenderSettings.ExportHeight,FrameRate=RenderSettings.FrameRate.FfmpegValue,RasterSupersample=GpuReplayViewport.ExportSupersample,MsaaSamples=GpuReplayViewport.MsaaSamples,
    VideoLevels=ExportFormats.RangeId(RenderSettings.Range),LegacyH264=VideoEncoding.LegacyH264,Gpu=gpu.GpuName},
   Composition=RenderSettings.CaptureComposition(),Objects=RenderSettings.Composition.Objects,Effects=EffectSwitches.Current,SmoothView=SmoothSettings,PovFeel=FeelSettings.ToStored()});
 }
 static object RenderCompositionLog(CompositionSettings settings)=>new{Values=settings,Objects=settings.Objects};
 bool HasMovementKeys(string prefix)=>sceneKeys.Tracks.Any(t=>t.Property.StartsWith(prefix,StringComparison.Ordinal)&&t.Keys.Count>1);
 object RenderMovementLog(long timeMs){var values=MovementAt(timeMs);return new{TimeMs=timeMs,SmoothView=values.Smooth,PovFeel=values.Feel.ToStored()};}
 object RenderFrameMeasurements(ReplayFrame frame,CompositionSettings look,bool traced,bool weapon,FrameDepth depth,object? capturedMovement=null)
 {
  var settings=FocusTracking.Apply(look,frame.Camera,frame.SampleTimeMs);var tracked=!ReferenceEquals(settings,look);return new
 {
  Movement=capturedMovement??RenderMovementLog(frame.TimeMs),
  ViewmodelFov=weapon?(double?)gpu.ViewmodelFov:null,FocusMode=!settings.DepthOfField?"off":tracked?"follow":settings.AutoFocus?"screen_centre":"manual",
  StoredManualFocusDistanceCm=look.FocusDistanceCm,ManualFocusDistanceUsed=settings.DepthOfField&&!settings.AutoFocus&&!tracked,
  ActualFocusDistanceCm=!settings.DepthOfField?null:!settings.AutoFocus?(double?)settings.FocusDistanceCm:traced&&gpu.TraceFocusCm>0?gpu.TraceFocusCm:null,
  FocusMeasurementNote=settings.DepthOfField&&settings.AutoFocus&&!traced?"Raster autofocus is computed on the GPU; no CPU measurement was taken.":null,
  TraceLensRadiusCm=traced&&settings.DepthOfField?(double?)gpu.TraceLensRadiusCm:null,
  ExposureEv=depth==FrameDepth.SceneLinear?null:!settings.AutoExposure?(double?)settings.ExposureEv:!traced?gpu.LastExportExposureEv:null,
  ExposureMeasurementNote=depth==FrameDepth.SceneLinear?"Scene-linear export does not apply display exposure.":settings.AutoExposure&&traced?"The traced exposure result was not retained by this render path.":null,
  Sun=traced?gpu.LastTracedSun:gpu.LastExportSun,TraceMetrics=traced?gpu.TraceMetrics:null,TraceTextures=traced?gpu.TraceTextureAllocations:null,TraceReadbacks=traced?gpu.TraceOutputReadbacks:null
 };
 }
 static string RenderLogWarning(RenderLog? log)=>log?.Problem is { } problem?" · "+problem:"";
 internal async Task RenderStillAsync(bool? withCrosshair=null)
 {
  var frame=FrameAt(time);var stillTab=tab;var stillTime=time;var cross=(withCrosshair??project.Crosshair.Enabled)&&stillTab==1&&frame.Pov!=PovKind.None;int w=RenderSettings.ExportWidth,h=RenderSettings.ExportHeight;var spp=RenderSettings.Samples;
  var format=RenderSettings.StillFormat;var info=ExportFormats.Of(format);var transparent=RenderSettings.TransparentFor(format);var cameraData=RenderSettings.CameraData;
  if(!BeginRender("Rendering still",$"{Clock(stillTime)} · {(stillTab==0?editor.Active.Name:(SelectedActor?.Name??match.Players[player].Label))} · {w}×{h} · {RenderLabel}",RenderSettings.PathTraced?"Sample":"Frame"))return;
  var generation=progressOverlay.JobGeneration;var origin=project;
  var watch=Stopwatch.StartNew();RenderLog? renderLog=null;
  try
  {
   var weapon=frame.FirstPersonWeapon;byte[] pixels;gpu.AuthoredCamera=!weapon&&stillTab==0;
   var evaluated=RenderSettings.CompositionAt(stillTime);Directory.CreateDirectory(RenderSettings.OutputFolder);
   var file=Path.Combine(RenderSettings.OutputFolder,string.Create(System.Globalization.CultureInfo.InvariantCulture,$"Still {stillTime/1000d:0.000}s {(stillTab==0?"Shot":"POV")} {RenderSettings.Qualities[RenderSettings.Quality].Label} {w}x{h}{(format==ExportFormat.Png16?" 16-bit":"")} {DateTime.Now:yyyyMMdd-HHmmss-fff}{info.Extension}"));
   renderLog=BeginRenderLog(file+".render.json",new{Kind="still",Output=file,Format=info.Id,TimeMs=stillTime,Camera=stillTab==0?"shot":"player",Player=frame.ActorView is null?player:-1,PlayerLabel=(frame.ActorView is null?match.Players[player].Label:SelectedActor?.Name),Frame=frame,Composition=RenderCompositionLog(evaluated),IncludeFirstPersonOverlay=weapon,Crosshair=cross,TransparentSky=transparent});
   if(lookPreview is { } preview)await preview.CancelAndWaitAsync();
   PassFrame? stillPasses=null;
   if(!RenderSettings.Passes.IsEmpty){progressOverlay.Report(0,1,RenderSettings.PathTraced?"Sample":"Frame",watch.Elapsed,null,null,0,0);stillPasses=await gpu.CapturePassesAsync(frame,w,h,RenderSettings.Passes,renderCts!.Token,weapon,RenderSettings.PathTraced?n=>Dispatcher.BeginInvoke(()=>progressOverlay.Report(n,spp,"Sample",watch.Elapsed,Remaining(watch.Elapsed,n,spp),null,0,0)):null,evaluated,preserveExposure:SidecarsPreserveExposure(info.Depth));}
   if(info.Depth!=FrameDepth.Display8)
   {
    Action<int>? sampled=RenderSettings.PathTraced?n=>Dispatcher.BeginInvoke(()=>progressOverlay.Report(n,spp,"Sample",watch.Elapsed,Remaining(watch.Elapsed,n,spp),null,0,0)):null;if(!RenderSettings.PathTraced)progressOverlay.Report(0,1,"Frame",watch.Elapsed,null,null,0,0);
    var deep=await gpu.CaptureDeepFrameAsync(frame,w,h,info.Depth,renderCts!.Token,weapon,sampled,evaluated,transparent);if(cross)DrawCrosshair(deep,frame);DrawGameHud(deep,frame,player,stillTab==1,!Titles.KillFeed);DrawTitles(deep,Titles,stillTime,TitlesPlayer);
    var deepFile=file;
    var encoded=await Task.Run(()=>format==ExportFormat.Exr?OpenExr.Encode(deep.Linear!,w,h,ExrAttributes(stillTime,RenderSettings.PathTraced,deep.Transparent)):Png16.Encode(deep.Rgba16!,w,h,deep.Transparent));NativeStage.WriteAtomicFile(deepFile,s=>s.Write(encoded));
    if(cameraData)CameraDataExport.Write(RenderSettings.OutputFolder,Path.GetFileNameWithoutExtension(deepFile)+".",Path.GetFileNameWithoutExtension(deepFile),[new(0,stillTime,frame.Camera)],w,h,RenderSettings.FrameRate);
    if(stillPasses is not null){var writer=new RenderPassWriter(Path.ChangeExtension(deepFile,null)+" passes",RenderSettings.Passes,w,h,1);await writer.WriteFrameAsync(0,stillTime,stillPasses,EncodePng,renderCts!.Token);writer.Complete(new{Kind="still",MainOutput=Path.GetFileName(deepFile),TimeMs=stillTime,Composition=RenderSettings.CaptureComposition(),Effects=EffectSwitches.Current,Crosshair="never drawn on passes"});}
    renderLog.Frame(0,stillTime,frame,RenderCompositionLog(evaluated),RenderFrameMeasurements(frame,evaluated,RenderSettings.PathTraced,weapon,info.Depth));renderLog.Finish("complete",deepFile,new{FileBytes=new FileInfo(deepFile).Length,RenderSeconds=watch.Elapsed.TotalSeconds});
    LastRenderPath=deepFile;var shown=deep.PreviewBgra();progressOverlay.Report(1,1,"Frame",watch.Elapsed,TimeSpan.Zero,shown.Bgra,shown.Width,shown.Height);EndRender($"Still saved in {Format(watch.Elapsed)}: {deepFile}"+RenderLogWarning(renderLog),true,true);if(RenderSettings.OpenFolderWhenDone)OpenFolder(deepFile);return;
   }
   if(stillPasses is not null)pixels=(byte[])stillPasses.Layers[RenderLayer.Everything].Beauty!.Clone();
   else if(RenderSettings.PathTraced)pixels=await gpu.CapturePathTracedFrameAsync(frame,w,h,spp,n=>Dispatcher.BeginInvoke(()=>progressOverlay.Report(n,spp,"Sample",watch.Elapsed,Remaining(watch.Elapsed,n,spp),null,0,0)),weapon,evaluated).WaitAsync(renderCts!.Token);
   else{progressOverlay.Report(0,1,"Frame",watch.Elapsed,null,null,0,0);pixels=await gpu.CaptureExportFrameAsync(frame,w,h,renderCts!.Token,includeFirstPersonOverlay:weapon,composition:evaluated);}
   string? stillPassRoot=null;
   if(cross)DrawCrosshair(pixels,w,h,frame);DrawGameHud(pixels,w,h,frame,player,stillTab==1,!Titles.KillFeed);DrawTitles(pixels,w,h,Titles,stillTime,TitlesPlayer);
   if(stillPasses is not null){stillPassRoot=Path.ChangeExtension(file,null)+" passes";var writer=new RenderPassWriter(stillPassRoot,RenderSettings.Passes,w,h,1);await writer.WriteFrameAsync(0,stillTime,stillPasses,EncodePng,renderCts!.Token);writer.Complete(new{Kind="still",MainOutput=Path.GetFileName(file),Camera=stillTab==0?"shot":"player",TimeMs=stillTime,Renderer=RenderSettings.PathTraced?"software_compute_path_tracer":"raster",Samples=spp,Composition=RenderSettings.CaptureComposition(),Effects=EffectSwitches.Current,Crosshair="never drawn on passes"});}
   var encodedPng=await Task.Run(()=>EncodePng(pixels,w,h),renderCts!.Token);NativeStage.WriteAtomicFile(file,s=>s.Write(encodedPng));LastRenderPath=file;if(cameraData)CameraDataExport.Write(RenderSettings.OutputFolder,Path.GetFileNameWithoutExtension(file)+".",Path.GetFileNameWithoutExtension(file),[new(0,stillTime,frame.Camera)],w,h,RenderSettings.FrameRate);
   renderLog.Frame(0,stillTime,frame,RenderCompositionLog(evaluated),RenderFrameMeasurements(frame,evaluated,RenderSettings.PathTraced,weapon,info.Depth));renderLog.Finish("complete",file,new{FileBytes=new FileInfo(file).Length,RenderSeconds=watch.Elapsed.TotalSeconds});
   progressOverlay.Report(1,1,"Frame",watch.Elapsed,TimeSpan.Zero,pixels,w,h);EndRender($"Still saved in {Format(watch.Elapsed)}: {file}"+RenderLogWarning(renderLog),true,true);if(RenderSettings.OpenFolderWhenDone)OpenFolder(file);
  }
  catch(OperationCanceledException)
  {
   gpu.CancelTrace();renderLog?.Finish("cancelled");var msg="Still render cancelled."+RenderLogWarning(renderLog);
   EndRender(msg,false,false);
   SetRenderFailureActions(generation,origin,()=>RenderStillAsync(withCrosshair).Forget(this),"Still render cancelled",msg,null);
  }
  catch(Exception error)
  {
   renderLog?.Finish("failed",result:RenderSettings.PathTraced?new{TraceTextures=gpu.TraceTextureAllocations,TraceReadbacks=gpu.TraceOutputReadbacks}:null,error:error);
   var msg="Still render stopped: "+LowMemory.Plain(error)+RenderLogWarning(renderLog);
   EndRender(msg,false,false);
   SetRenderFailureActions(generation,origin,()=>RenderStillAsync(withCrosshair).Forget(this),"Still render diagnostics",msg,error.ToString());
  }
 }
 // Exports use the same recovered player presentation as the viewport. Tags remain an editor overlay.
 CampathRenderInfo CampathInfo(long start,long end)
 {
  if(gpu.PlayersEnabled)return new CampathRenderInfo(RenderSettings.PathTraced?"in_house_path_tracer":"opengl_preview_renderer_offscreen",SceneLabel+" + alive players at recorded roots with recorded equipment; body animation, facing and hand attachment inferred",replay.TracksSha256,[],false,null,gpu.SourceScene.SourceSha256);
  var actor=actorShown&&replay.BuiltIn&&start<=RecordedSecondActor.EndMs&&end>=RecordedSecondActor.StartMs;
  return new CampathRenderInfo(RenderSettings.PathTraced?"in_house_path_tracer":"opengl_preview_renderer_offscreen",actor?"static "+SceneLabel+" + actor 968 recorded root track (run/idle pose and facing inferred); match data not drawn":"static "+SceneLabel+"; match data not drawn",actor?RecordedSecondActor.TrackSha256:null,[],false,null,gpu.SourceScene.SourceSha256);
 }
 // `clip` renders one clip of a batch (StudioClips.cs) instead of the work area: its own range, file name and folder.
 internal async Task<string?> RenderSequenceAsync(bool authored,bool withCrosshair,ClipJob? clipJob=null)
 {
  if(rendering||!CommitEnvironmentEdits())return null;clipCancelled=false;var (start,end)=clipJob is null?SequenceRange(authored):(clipJob.Plan.StartMs,clipJob.Plan.EndMs);var folder=clipJob?.Folder??RenderSettings.OutputFolder;var details=clipJob is null?folder:Path.Combine(folder,"Render details");var rate=RenderSettings.FrameRate;var clipSpeed=RenderSettings.Speed;var curve=TimeCurve.Active(RenderSettings.TimeCurve)?RenderSettings.TimeCurve:null;if(curve is not null)clipSpeed=1;var times=curve is not null?TimeCurve.FrameTimes(curve,rate,start,end):rate.FrameTimes(start,end,clipSpeed);var freezes=RenderSettings.Freezes is {Length:>0} heldMoments?heldMoments:null;var plan=FrozenMoment.Build(times,freezes,rate,start,end);times=plan.Times;var warped=curve is not null||freezes is not null;var exactTimes=!warped?rate.ExactFrameTimes(start,end,clipSpeed):times.Select(x=>(double)x).ToArray();var realTimeFrames=rate.FrameTimes(start,end).Length;var who=player;var settings=RenderSettings.CaptureComposition();var animation=RenderSettings.SceneKeys;var animatedKeys=sceneKeys.Export();var shotEditor=editor;var w=RenderSettings.ExportWidth;var h=RenderSettings.ExportHeight;var traced=RenderSettings.PathTraced;var samples=RenderSettings.Samples;
  var blurSamples=RenderSettings.MotionBlurSamples;var shutterAngle=RenderSettings.ShutterAngle;var splitBlurSamples=RenderSettings.MotionBlurSplitSamples;var subSpp=traced?MotionBlurSettings.SubframePathSamples(samples,blurSamples,splitBlurSamples):0;
  var format=RenderSettings.Format;var info=ExportFormats.Of(format);var video=info.Movie;var transparent=RenderSettings.TransparentFor(format);var encoding=video?new VideoEncoding(format,RenderSettings.Range):null;var cameraRows=RenderSettings.CameraData?new List<CameraDataExport.Sample>():null;
  var label=authored?shotEditor.Active.Name:(SelectedActor?.Name??TimelineInk.Agent(match.Players[who].Label))+" POV";var kind=format switch{ExportFormat.H264=>"MP4",ExportFormat.Png8=>"PNG sequence",_=>info.Label};
  var passes=RenderSettings.Passes;var withPasses=!passes.IsEmpty;if(withPasses)kind+=" + passes";
  var blurBanner=blurSamples>1?$" · {MotionBlurSettings.PresetLabel(blurSamples,shutterAngle)} motion blur":"";
  if(!BeginRender(clipJob is null?"Rendering work area":$"Clip {clipJob.Number} of {clipJob.Total}",$"{label} · {Clock(start)}–{Clock(end)} · {times.Length} frames · {rate} fps{(clipSpeed==1?"":" · "+ReplaySpeed.Display(clipSpeed))}{blurBanner}{(curve is null?"":" · speed ramp")}{(freezes is null?"":" · frozen moments")} · {w}×{h} · {kind} · {RenderLabel}","Frame"))return null;
  var generation=progressOverlay.JobGeneration;var origin=project;
  var watch=Stopwatch.StartNew();string? output=null,audioPath=null,screenAudioPath=null,slowAudioPath=null,warpAudioPath=null,finalAudioPath=null,passRoot=null;bool keepNativeMaster=false;VideoExport? encoder=null;RenderPassWriter? passWriter=null;RenderLog? renderLog=null;Task? pendingWrite=null;var done=0;var smoothing=!authored&&(SmoothSettings.Active||SmoothSettings.Enabled&&HasMovementKeys("smooth."));var feeling=!authored&&(FeelSettings.Active||FeelSettings.Enabled&&HasMovementKeys("pov."));var aims=new List<int[]?>();
  try
  {
   if(lookPreview is { } preview)await preview.CancelAndWaitAsync();PauseAudio();await nativeAudioPreview.CancelAndWaitAsync();Directory.CreateDirectory(folder);Directory.CreateDirectory(details);
   var stem=clipJob?.Plan.Name??ClipPlanner.FileName(project.Name+" "+label)+" "+DateTime.Now.ToString("yyyy-MM-dd HH.mm.ss")+" "+Guid.NewGuid().ToString("N")[..4];output=Path.Combine(folder,stem+(video?info.Extension:""));
   if(!video)Directory.CreateDirectory(output);
   renderLog=BeginRenderLog(video?Path.Combine(details,Path.GetFileName(output)+".render.json"):Path.Combine(output,"render.json"),new{Kind="work_area",Output=output,Format=info.Id,StartMs=start,EndMs=end,EndExclusive=true,PlannedFrames=times.Length,FrameRate=rate.FfmpegValue,Speed=clipSpeed,MotionBlur=blurSamples>1?new{Preset=MotionBlurSettings.PresetLabel(blurSamples,shutterAngle),Samples=blurSamples,ShutterAngleDeg=shutterAngle,SplitPathTraceSamples=splitBlurSamples,SubframePathTraceSamples=traced?(int?)subSpp:null}:null,TimeCurve=curve,Freezes=freezes,AudioFollowsSpeed=warped,Camera=authored?"shot":"player",Player=authored||SelectedActor is not null?-1:who,PlayerLabel=authored?null:SelectedActor?.Name??match.Players[who].Label,AuthoredShot=authored?shotEditor.Active.Name:null,Crosshair=!authored&&withCrosshair,TransparentSky=transparent,Encoding=encoding});
   ReplayAudioMixResult? mix=null;NativeAudioWaveRenderResult? nativeMix=null;object? audioSource=null;
   if(video&&project.Audio is {Enabled:true} audio){audioPath=Path.Combine(folder,"."+stem+".audio.wav");progressOverlay.Hint="Preparing the aligned audio recording…";mix=await ReplayAudioMixer.RenderWaveAsync(audio,audioPath,start,end,cancellationToken:renderCts!.Token,exactOutputFrames:ReplayAudioSampleClock.ForVideoFrames(realTimeFrames,rate.Numerator,rate.Denominator));}
   if(mix is not null)audioSource=new{Kind="user_attached_recording",mix.SourceSha256,mix.AudibleFrames};
   else if(video&&UseNativeAudio&&nativeAudioSession is { } native)
   {
    long Frame(long ms)=>checked((long)decimal.Round(ms*(decimal)native.TimelineSampleRate/1000,0,MidpointRounding.AwayFromZero));
    var first=Frame(start);var last=Math.Min(native.DurationFrames,Frame(end));
    if(first<last)
    {
     audioPath=Path.Combine(folder,stem+".audio-master.wav");progressOverlay.Hint="Preparing original replay sounds…";
     // The audio worker receives a frozen camera path, never the live editor or WPF state.
     var actorListener=authored?null:SelectedActor;var audioCameraAt=NativeAudioCameraPath.Capture(authored?shotEditor.Active:null,freePose);
     if(actorListener is not null)
     {
      var objects=RenderSettings.Composition;var frozenShots=shotEditor.Shots.Where(s=>s.PovActorId==actorListener.Id).Select(CameraMath.CopyShot).ToArray();
      var capturedFov=project.PlayerCameraFov;audioCameraAt=t=>SceneActors.CameraFor(animation.Sample(objects,t).Objects!.First(o=>o.Id==actorListener.Id),frozenShots,t,capturedFov);
     }
     var audioPlan=new NativeAudioRenderPlan(first,last,48_000,ReplayAudioSampleClock.ForVideoFrames(realTimeFrames,rate.Numerator,rate.Denominator))
      {Listener=NativeListenerForCamera(authored||actorListener is not null,who,audioCameraAt,"render-"+stem),Mix=(project.AudioMix??AudioMix.Default).ForSpeed(clipSpeed)};
     nativeMix=await NativeAudioWaveRenderer.RenderAsync(native,audioPlan,audioPath,renderCts!.Token);
     // Gunfire fades out where a ramp goes below real time, so those parts need a second mix without it.
     if(curve is not null&&audioPlan.Mix.ForSpeed(curve.Min(p=>p.Speed)) is var slowed&&slowed!=audioPlan.Mix){slowAudioPath=Path.Combine(folder,"."+stem+".slow.wav");_=await NativeAudioWaveRenderer.RenderAsync(native,audioPlan with{Mix=slowed},slowAudioPath,renderCts!.Token);}
     mix=new(nativeMix.WavePath,nativeMix.Frames,nativeMix.SampleRate,nativeMix.Channels,start,1,nativeMix.SessionSha256,nativeMix.AudibleFrames,32,"pcm_f32le",nativeMix.PeakAmplitude);
     audioSource=new{Kind="source_native_reconstructed",Master=clipJob is null?Path.GetFileName(audioPath):null,nativeMix.WaveSha256,nativeMix.SessionSha256,nativeMix.BankSha256,nativeMix.CapturedEventsSha256,nativeMix.ResolutionPolicyId,nativeMix.ListenerPolicyId,nativeMix.AudibleFrames,nativeMix.PeakAmplitude,native.CaptureComplete,native.ReachedEof,native.CaptureCutoffDeliveryMs,native.CapturedEventCount,native.PlayableEventCount,native.WeaponBankSha256,native.GunfireSha256,GunSounds=gunSoundText,Diagnostics=nativeMix.Diagnostics};
    }
   }
   // Screen props whose sound is on are mixed over the render's audio (ScreenAudio.cs); muted screens leave it untouched.
   if(video&&ScreenAudio.Wanted(settings.Objects))
   {
    screenAudioPath=Path.Combine(folder,"."+stem+".screens.wav");progressOverlay.Hint="Mixing screen sound…";var under=mix?.WavePath;var objects=settings.Objects;var wave=screenAudioPath;var screenFrames=ReplayAudioSampleClock.ForVideoFrames(realTimeFrames,rate.Numerator,rate.Denominator);
    var screenMix=await Task.Run(()=>ScreenAudio.Mix(objects,t=>animation.Sample(settings,t),under,wave,start,screenFrames,renderCts!.Token));
    if(screenMix is not null){mix=new(screenMix.WavePath,screenMix.Frames,ScreenAudio.SampleRate,2,start,1,mix?.SourceSha256??"",screenMix.AudibleFrames,32,"pcm_f32le",screenMix.Peak);audioSource=new{Kind="screen_media_mixed",Under=audioSource,screenMix.Screens,screenMix.MediaSha256,screenMix.AudibleFrames};}
    if(slowAudioPath is { } quiet){var over=quiet+".screens.wav";if(await Task.Run(()=>ScreenAudio.Mix(objects,t=>animation.Sample(settings,t),quiet,over,start,screenFrames,renderCts!.Token)) is not null){File.Delete(quiet);File.Move(over,quiet);}}
   }
   // A fade is laid over the finished sound in movie time, so that sound is brought to movie time first.
   var fading=Titles is var shade&&shade.FadeIn+shade.FadeOut>0;var finish=video&&fading&&mix is not null;
   if((warped||finish&&clipSpeed!=1)&&mix is not null)
   {
    warpAudioPath=Path.Combine(folder,"."+stem+".speed.wav");progressOverlay.Hint="Fitting the sound to the speed ramp…";var real=mix.WavePath;var quiet=slowAudioPath;var wave=warpAudioPath;var warpFrames=ReplayAudioSampleClock.ForVideoFrames(times.Length,rate.Numerator,rate.Denominator);
    TimeCurvePoint[]? along=curve??(clipSpeed!=1?[new(0,clipSpeed)]:null);var holds=AudioWarp.PlannedFreezes(freezes,rate,start,end);var warp=await Task.Run(()=>AudioWarp.Render(real,quiet,wave,along,holds,start,warpFrames,renderCts!.Token));
    mix=mix with{WavePath=warp.WavePath,Frames=warp.Frames,SampleRate=AudioWarp.SampleRate,Channels=2,AudibleFrames=warp.AudibleFrames,BitsPerSample=32,Encoding="pcm_f32le",PeakAmplitude=warp.Peak};audioSource=new{Kind="speed_ramp",Under=audioSource,warp.AudibleFrames};
   }
   if(finish&&mix is not null)
   {
    finalAudioPath=Path.Combine(folder,"."+stem+".final.wav");progressOverlay.Hint="Fading the sound…";var under=mix.WavePath;var wave=finalAudioPath;var movieFrames=ReplayAudioSampleClock.ForVideoFrames(times.Length,rate.Numerator,rate.Denominator);
    var sound=await Task.Run(()=>MovieSound.Render(under,shade.FadeIn,shade.FadeOut,wave,movieFrames,renderCts!.Token));
    mix=new(sound.WavePath,sound.Frames,MovieSound.SampleRate,2,start,1,mix.SourceSha256,sound.AudibleFrames,32,"pcm_f32le",sound.Peak);audioSource=new{Kind="faded",Under=audioSource,shade.FadeIn,shade.FadeOut,sound.AudibleFrames,sound.Peak};
   }
   if(video)encoder=await VideoExport.StartAsync(output,w,h,rate,encoding!,mix?.WavePath,renderCts!.Token);else Directory.CreateDirectory(output);if(encoder is not null)encoder.AudioSpeed=warped||finish?1:clipSpeed;
   if(withPasses){passRoot=Path.Combine(folder,stem+" passes");passWriter=new RenderPassWriter(passRoot,passes,w,h,times.Length);}
   gpu.AuthoredCamera=authored&&shotEditor.Active.PovActorId is null;gpu.BeginExposureSequence((clipSpeed/rate.Value)/(traced?1:Math.Max(1,blurSamples)));
   var exactCenter=blurSamples==1&&!warped&&SelectedActor is not null;var titles=Titles;var titlesWho=TitlesPlayer;var secondsRate=rate.Numerator/(double)rate.Denominator;
   var lastThumbMs=-1000d;var lastYieldMs=0d;
   for(var i=0;i<times.Length;i++)
   {
    renderCts!.Token.ThrowIfCancellationRequested();var index=i;var t=times[i];var centerMs=exactTimes[i];
    var frameSpeed=plan.Held(i)?1:(curve is null?clipSpeed:TimeCurve.SpeedAt(curve,t));
    var blurHere=blurSamples>1&&!(plan.Held(i)&&freezes![plan.Freeze[i]].OrbitDeg==0);
    if(warped||blurSamples>1)gpu.SetExposureFrameSeconds((frameSpeed/rate.Value)/(blurHere&&!traced?blurSamples:1));
    var frame=exactCenter?(authored?ShotFrameExact(shotEditor,shotEditor.Active,centerMs,freePose):PovFrameExact(who,centerMs)):(authored?ShotFrame(t,shotEditor.PathPose(t,freePose)??freePose,shotEditor.Active):PovFrame(who,t));
    if(plan.Held(i)){var held=freezes![plan.Freeze[i]];frame=frame with{Camera=FrozenMoment.HeldCamera(frame.Camera,held,plan.Hold[i]),FirstPersonWeapon=frame.FirstPersonWeapon&&held.OrbitDeg==0};}
    var evaluated=exactCenter?animation.Sample(settings,centerMs):animation.Sample(settings,t);
    var totalTraceSpp=blurHere?subSpp*blurSamples:Math.Max(1,samples);
    Action<int>? sampled=traced?n=>Dispatcher.BeginInvoke(()=>progressOverlay.Hint=SampleHint(index,times.Length,n,totalTraceSpp,watch.Elapsed)):null;
    byte[]? px=null;int pw=w,ph=h;DeepFrame? deepOut=null;
    PassFrame? pf=null;if(passWriter is not null){pf=await gpu.CapturePassesAsync(frame,w,h,passes,renderCts.Token,frame.FirstPersonWeapon,sampled,evaluated,preserveExposure:SidecarsPreserveExposure(info.Depth));await passWriter.WriteFrameAsync(i,t,pf,EncodePng,renderCts.Token);}
    var skipPreflight=i>0;
    if(!blurHere)
    {
     if(info.Depth==FrameDepth.Display8)
     {
      px=pf is not null?(byte[])pf.Layers[RenderLayer.Everything].Beauty!.Clone():await gpu.CaptureExportFrameAsync(frame,w,h,renderCts.Token,includeFirstPersonOverlay:frame.FirstPersonWeapon,sampleProgress:sampled,composition:evaluated,skipPreflight:skipPreflight);
      if(!authored&&withCrosshair&&frame.Pov!=PovKind.None)DrawCrosshair(px,w,h,frame);
     }
     else
     {
      deepOut=await gpu.CaptureDeepFrameAsync(frame,w,h,info.Depth,renderCts.Token,frame.FirstPersonWeapon,sampled,evaluated,transparent,skipPreflight:skipPreflight);
      if(!authored&&withCrosshair&&frame.Pov!=PovKind.None)DrawCrosshair(deepOut,frame);
     }
    }
    else
    {
     var frameDtMs=1000d*frameSpeed/rate.Value;
     var subTimes=MotionBlurSettings.SubframeTimes(centerMs,frameDtMs,blurSamples,shutterAngle,0,match.DurationMs);
     var heldFreeze=plan.Held(i)?freezes![plan.Freeze[i]]:null;
     var holdSpan=heldFreeze is not null?Math.Max(1d,heldFreeze.Seconds*1000d):1d;
     var subPairs=new (ReplayFrame Frame,CompositionSettings Composition)[subTimes.Length];
     for(var s=0;s<subTimes.Length;s++)
     {
      var subMs=subTimes[s];
      ReplayFrame subFrame;
      if(heldFreeze is not null)
      {
       var holdU=Math.Clamp(plan.Hold[i]+(((s+.5)/subTimes.Length-.5)*(shutterAngle/360d)*(1000d/rate.Value)/holdSpan),0,1);
       var baseFrame=authored?ShotFrame(t,shotEditor.PathPose(t,freePose)??freePose,shotEditor.Active):PovFrame(who,t);
       subFrame=baseFrame with{Camera=FrozenMoment.HeldCamera(baseFrame.Camera,heldFreeze,holdU),FirstPersonWeapon=baseFrame.FirstPersonWeapon&&heldFreeze.OrbitDeg==0};
      }
      else subFrame=authored?ShotFrameExact(shotEditor,shotEditor.Active,subMs,freePose):PovFrameExact(who,subMs);
      subPairs[s]=(subFrame,animation.Sample(settings,heldFreeze is not null?t:subMs));
     }
     if(info.Depth==FrameDepth.Display8)
     {
      px=traced
       ?await gpu.CapturePathTracedMotionBlurAsync(frame,evaluated,subPairs,w,h,subSpp,renderCts.Token,sampled,skipPreflight:skipPreflight)
       :await gpu.CaptureRasterMotionBlurAsync(frame,evaluated,subPairs,w,h,renderCts.Token);
      if(!authored&&withCrosshair&&frame.Pov!=PovKind.None)DrawCrosshair(px,w,h,frame);
     }
     else
     {
      deepOut=traced
       ?await gpu.CaptureDeepPathTracedMotionBlurAsync(frame,evaluated,subPairs,w,h,info.Depth,subSpp,renderCts.Token,sampled,transparent,skipPreflight:skipPreflight)
       :await gpu.CaptureDeepRasterMotionBlurAsync(frame,evaluated,subPairs,w,h,info.Depth,renderCts.Token);
      if(!authored&&withCrosshair&&frame.Pov!=PovKind.None)DrawCrosshair(deepOut,frame);
     }
    }
    if(px is not null)DrawGameHud(px,w,h,frame,who,!authored,!titles.KillFeed);else if(deepOut is not null)DrawGameHud(deepOut,frame,who,!authored,!titles.KillFeed);
    var light=titles.Light(i,times.Length,secondsRate);if(px is not null)DrawTitles(px,w,h,titles,centerMs,titlesWho,light);else if(deepOut is not null)DrawTitles(deepOut,titles,centerMs,titlesWho,light);
    // Pipeline the previous frame's encode/write while the GPU renders the next frame.
    if(pendingWrite is not null){await pendingWrite;pendingWrite=null;}
    var writeIdx=i;var writeTime=t;
    if(info.Depth==FrameDepth.Display8)
    {
     var framePx=px!;
     if(encoder is not null)pendingWrite=encoder.WriteFrameAsync(framePx,renderCts.Token);
     else pendingWrite=Task.Run(()=>{var file=Path.Combine(output,$"frame-{writeIdx:0000}.png");NativeStage.WriteAtomicFile(file,s=>s.Write(EncodePng(framePx,w,h)));},renderCts.Token);
    }
    else
    {
     var frameDeep=deepOut!;
     if(encoder is not null)pendingWrite=encoder.WriteFrameAsync(frameDeep.Rgba16!,renderCts.Token);
     else pendingWrite=Task.Run(()=>{var file=Path.Combine(output,$"frame-{writeIdx:0000}{info.Extension}");var bytes=format==ExportFormat.Exr?OpenExr.Encode(frameDeep.Linear!,w,h,ExrAttributes(writeTime,traced,frameDeep.Transparent)):Png16.Encode(frameDeep.Rgba16!,w,h,frameDeep.Transparent);NativeStage.WriteAtomicFile(file,s=>s.Write(bytes));},renderCts.Token);
    }
    if(smoothing)aims.Add(frame.AimCamera is null?null:SmoothView.AimPixels(frame,w,h) is { } o?new[]{o.X,o.Y}:null);
    cameraRows?.Add(new(i,t,frame.Camera));
    renderLog.Frame(i,t,frame,RenderCompositionLog(evaluated),RenderFrameMeasurements(frame,evaluated,traced,frame.FirstPersonWeapon,info.Depth));
    done=i+1;
    var nowMs=watch.Elapsed.TotalMilliseconds;
    var showThumb=done==1||done==times.Length||nowMs-lastThumbMs>=150;
    if(showThumb)
    {
     lastThumbMs=nowMs;
     if(px is null&&deepOut is not null)(px,pw,ph)=deepOut.PreviewBgra();
     progressOverlay.Report(done,times.Length,"Frame",watch.Elapsed,Remaining(watch.Elapsed,done,times.Length),px,pw,ph);
    }
    else progressOverlay.Report(done,times.Length,"Frame",watch.Elapsed,Remaining(watch.Elapsed,done,times.Length),null,0,0);
    if(nowMs-lastYieldMs>=40){lastYieldMs=nowMs;await System.Windows.Threading.Dispatcher.Yield(System.Windows.Threading.DispatcherPriority.Input);}
   }
   if(pendingWrite is not null){await pendingWrite;pendingWrite=null;}
   if(encoder is not null){progressOverlay.Hint=format==ExportFormat.H264?"Finishing the MP4 video…":"Finishing the movie…";await encoder.CompleteAsync(renderCts!.Token);keepNativeMaster=nativeMix is not null&&clipJob is null;}
   var cameraFiles=cameraRows is null?null:CameraDataExport.Write(video?details:output,video?Path.GetFileNameWithoutExtension(output)+".":"",label,cameraRows,w,h,rate);
   var proof=new{Complete=true,Kind=video?"work_area_mp4":"work_area_png_sequence",SourceReplaySha256=replay.ReplaySha256,SceneSha256=gpu.SourceScene.SourceSha256,StartMs=start,EndMs=end,EndExclusive=true,Fps=rate.FfmpegValue,FrameTimesMs=times,Camera=authored?"shot":"player",Player=authored?-1:who,Width=w,Height=h,AudioSource=audioSource,Composition=settings,Renderer=traced?"software_compute_path_tracer":"raster",Samples=samples,TraceMetrics=traced?gpu.TraceMetrics:null,MovieSha256=video?ProjectSession.Hash(output):null};
   if(passWriter is not null)passWriter.Complete(new{Kind=proof.Kind,MainOutput=Path.GetFileName(output),proof.Camera,proof.Player,proof.StartMs,proof.EndMs,proof.EndExclusive,proof.Fps,proof.FrameTimesMs,proof.Renderer,proof.Samples,proof.SourceReplaySha256,proof.SceneSha256,Composition=settings,Effects=EffectSwitches.Current,Crosshair="never drawn on passes"});
   // Proofs of 8-bit PNG sequences and legacy H.264 movies (MVM_MOVIE_LEGACY=1) without camera data keep their established shape;
   // other deliveries, the default Rec.709 MP4 included, record format and contents.
   var proofOptions=new JsonSerializerOptions{WriteIndented=true};var proofPath=video?Path.Combine(details,Path.GetFileName(output)+".json"):Path.Combine(output,"proof.json");
   if((format==ExportFormat.Png8||encoding is {Legacy:true})&&cameraFiles is null&&!smoothing&&!feeling&&animatedKeys is null&&clipSpeed==1&&blurSamples==1&&titles.IsDefault&&(!authored||shotEditor.Active is {BoneAttachment:null,LookAt:null}))WriteProof(proofPath,proof,passRoot);
   else
   {
    var node=JsonSerializer.SerializeToNode(proof,proofOptions)!.AsObject();if(format is not (ExportFormat.H264 or ExportFormat.Png8))node["Kind"]=video?"work_area_movie":"work_area_image_sequence";node["Format"]=info.Id;node["Contents"]=FormatContents(format,traced,transparent,encoding);
    if(cameraFiles is not null)node["CameraData"]=JsonSerializer.SerializeToNode(new{Csv=Path.GetFileName(cameraFiles.Csv),Blender=Path.GetFileName(cameraFiles.Blender),AfterEffects=Path.GetFileName(cameraFiles.AfterEffects),Units="MVM world cm (right-handed, Z up = Unreal X, -Unreal Y, Z); Blender metres; After Effects 1 px per cm"});
    if(smoothing){node["SmoothView"]=SmoothProof();node["AimOffsetsPx"]=JsonSerializer.SerializeToNode(aims);}
    if(clipSpeed!=1)node["Speed"]=clipSpeed;if(!titles.IsDefault)node["Titles"]=JsonSerializer.SerializeToNode(titles);
    if(blurSamples>1)node["MotionBlur"]=JsonSerializer.SerializeToNode(new{Samples=blurSamples,ShutterAngleDeg=shutterAngle,SplitPathTraceSamples=splitBlurSamples,SubframePathTraceSamples=traced?(int?)subSpp:null});
    if(feeling)node["PovFeel"]=FeelProof();
    if(authored&&shotEditor.Active.LookAt is { } looking)node["LookAt"]=JsonSerializer.SerializeToNode(looking);
    if(authored&&shotEditor.Active.BoneAttachment is not null)node["BoneCamera"]=JsonSerializer.SerializeToNode(new{Attachment=shotEditor.Active.BoneAttachment,Fallback=shotEditor.Active.BoneFallback,PoseSource="evaluated presentation rig at each replay time; missing poses use authored fallback"});
    if(animatedKeys is not null){node["SceneKeys"]=JsonSerializer.SerializeToNode(animatedKeys);node["SceneKeySampling"]="Every frame samples scene keys at its FrameTimesMs; the first value holds before the keys and the last value holds after them. A single key holds at all times.";}
    WriteProof(proofPath,node,passRoot);
   }
   renderLog.Finish("complete",output,new{Frames=done,RenderSeconds=watch.Elapsed.TotalSeconds,FramesPerSecond=done/Math.Max(.0001,watch.Elapsed.TotalSeconds),AudioSource=audioSource});
   LastRenderPath=output;EndRender($"{kind} saved in {Format(watch.Elapsed)}: {output}"+RenderLogWarning(renderLog),true,true);if(clipJob is null&&RenderSettings.OpenFolderWhenDone)OpenFolder(output);return output;
  }
  catch(OperationCanceledException)
  {
   clipCancelled=true;gpu.CancelTrace();renderLog?.Finish("cancelled",output,new{Frames=done,RenderSeconds=watch.Elapsed.TotalSeconds});LastRenderPath=!video?output:null;
   var msg=(video?$"Render cancelled. No incomplete {(format==ExportFormat.H264?"MP4":"movie")} was published.":$"Render cancelled. Finished {(format==ExportFormat.Exr?"EXR":"PNG")} frames are kept.")+RenderLogWarning(renderLog);
   EndRender(msg,false,!video&&output is not null);
   SetRenderFailureActions(generation,origin,clipJob is null?()=>RenderSequenceAsync(authored,withCrosshair).Forget(this):null,"Render cancelled",msg,null);
   return null;
  }
  catch(Exception error)
  {
   renderLog?.Finish("failed",output,new{Frames=done,RenderSeconds=watch.Elapsed.TotalSeconds,Trace=RenderSettings.PathTraced?new{Textures=gpu.TraceTextureAllocations,Readbacks=gpu.TraceOutputReadbacks}:null},error);
   LastRenderPath=output is not null&&(File.Exists(output)||Directory.Exists(output))?output:null;
   var msg="Render stopped: "+LowMemory.Plain(error)+RenderLogWarning(renderLog);
   EndRender(msg,false,LastRenderPath is not null);
   SetRenderFailureActions(generation,origin,clipJob is null?()=>RenderSequenceAsync(authored,withCrosshair).Forget(this):null,"Render diagnostics",msg,error.ToString());
   return null;
  }
  finally{if(pendingWrite is not null)try{await pendingWrite;}catch(Exception){}if(encoder is not null)await encoder.DisposeAsync();if(!keepNativeMaster&&audioPath is not null&&File.Exists(audioPath))File.Delete(audioPath);foreach(var extra in new[]{screenAudioPath,slowAudioPath,warpAudioPath,finalAudioPath})if(extra is not null&&File.Exists(extra))File.Delete(extra);}
 }
 internal async Task<string?> RenderCampathAsync()
 {
  var shotEditor=editor;var keys=shotEditor.Active.Keys;if(keys.Count<2){status.Text="A camera needs at least 2 keys to render.";return null;}
  var fps=RenderSettings.Fps;var frames=ReplaySequenceExport.CampathFrameTimes(keys[0].TimeMs,keys[^1].TimeMs,fps).Length;int w=RenderSettings.ExportWidth,h=RenderSettings.ExportHeight;var spp=Math.Max(1,RenderSettings.Samples);var traced=RenderSettings.PathTraced;
  if(!BeginRender("Rendering "+shotEditor.Active.Name,$"{frames} frames · {fps} fps · {w}×{h} · {RenderLabel}","Frame"))return null;
  var watch=Stopwatch.StartNew();byte[]? last=null;var done=0;
  try
  {
   if(lookPreview is { } preview)await preview.CancelAndWaitAsync();
   Directory.CreateDirectory(RenderSettings.OutputFolder);gpu.AuthoredCamera=shotEditor.Active.PovActorId is null;gpu.BeginExposureSequence(1d/fps);
   var folder=await shotEditor.ExportAsync(this,RenderSettings.OutputFolder,fps,(d,total)=>{done=d;progressOverlay.Report(d,total,"Frame",watch.Elapsed,Remaining(watch.Elapsed,d,total),last,w,h);},renderCts!.Token,
    async f=>{var shown=ShotFrame(f.TimeMs,f.Camera,shotEditor.Active);var px=await gpu.CaptureExportFrameAsync(shown,w,h,renderCts!.Token,includeFirstPersonOverlay:shown.FirstPersonWeapon,traced?n=>Dispatcher.BeginInvoke(()=>progressOverlay.Hint=SampleHint(done,frames,n,spp,watch.Elapsed)):null);last=px;return px;},CampathInfo(keys[0].TimeMs,keys[^1].TimeMs) with{SceneObjects=RenderSettings.Composition.Objects,SceneKeys=RenderSettings.Composition.Objects is {Count:>0}?sceneKeys.Export():null});
   LastRenderPath=folder;EndRender($"Camera shot rendered in {Format(watch.Elapsed)}: {folder}",true,true);if(RenderSettings.OpenFolderWhenDone)OpenFolder(folder);return folder;
  }
  catch(OperationCanceledException){gpu.CancelTrace();LastRenderPath=shotEditor.LastExportFolder;EndRender("Render cancelled. Finished frames are kept.",false,shotEditor.LastExportFolder is not null);return null;}
  catch(Exception error){EndRender("Render stopped: "+LowMemory.Plain(error),false,false);return null;}
 }
 internal async Task<string?> RenderPovAsync(long start,long end,bool? withCrosshair=null)
 {
  var who=player;var pl=match.Players[who];var fps=RenderSettings.Fps;var times=ReplaySequenceExport.CampathFrameTimes(start,end,fps);int w=RenderSettings.ExportWidth,h=RenderSettings.ExportHeight;var cross=withCrosshair??project.Crosshair.Enabled;
  var spp=Math.Max(1,RenderSettings.Samples);var traced=RenderSettings.PathTraced;
  if(!BeginRender("Rendering "+(SelectedActor?.Name??pl.Label)+" POV",$"{times.Length} frames · {fps} fps · {Clock(start)}–{Clock(end)} · {RenderLabel}","Frame"))return null;
  var watch=Stopwatch.StartNew();string? folder=null;Task? pending=null;
  try
  {
   if(lookPreview is { } preview)await preview.CancelAndWaitAsync();
   Directory.CreateDirectory(RenderSettings.OutputFolder);folder=Path.Combine(RenderSettings.OutputFolder,$"Player POV {(SelectedActor is { } chosenActor?"Actor-"+chosenActor.Id[..8]:TimelineInk.Agent(pl.Label))} {TimelineInk.Tag(pl.Label).TrimStart('#')} {DateTime.Now:yyyyMMdd-HHmmss}-{Guid.NewGuid().ToString("N")[..6]}");Directory.CreateDirectory(folder);
   gpu.AuthoredCamera=false;gpu.BeginExposureSequence(1d/fps);// the recorded POV, whatever tab the render was started from
   var rows=new (long T,string Pov,bool Weapon,bool Cross,string Sha)[times.Length];var smoothing=SmoothSettings.Active||SmoothSettings.Enabled&&HasMovementKeys("smooth.");var feeling=FeelSettings.Active||FeelSettings.Enabled&&HasMovementKeys("pov.");var aims=new int[]?[times.Length];
   for(var i=0;i<times.Length;i++)
   {
    renderCts!.Token.ThrowIfCancellationRequested();var t=times[i];var frame=PovFrame(who,t);var index=i;if(smoothing)aims[i]=frame.AimCamera is null?null:SmoothView.AimPixels(frame,w,h) is { } o?new[]{o.X,o.Y}:null;
    var px=await gpu.CaptureExportFrameAsync(frame,w,h,renderCts.Token,includeFirstPersonOverlay:frame.FirstPersonWeapon,traced?n=>Dispatcher.BeginInvoke(()=>progressOverlay.Hint=SampleHint(index,times.Length,n,spp,watch.Elapsed)):null);
    var weaponDrawn=frame.FirstPersonWeapon&&gpu.ViewmodelAssetSequence is not null&&!(traced&&Environment.GetEnvironmentVariable("MVM_RENDER_NO_VIEWMODEL")=="1");var c=cross&&frame.Pov!=PovKind.None&&DrawCrosshair(px,w,h,frame);DrawGameHud(px,w,h,frame,who,true,!Titles.KillFeed);
    if(pending is not null)await pending;// one PNG encode in flight on a worker while the GPU renders the next frame
    var file=Path.Combine(folder,$"frame-{i:0000}.png");var pov=frame.Pov.ToString();
    pending=Task.Run(()=>{var bytes=EncodePng(px,w,h);File.WriteAllBytes(file+".tmp",bytes);File.Move(file+".tmp",file);rows[index]=(t,pov,weaponDrawn,c,Convert.ToHexString(SHA256.HashData(bytes)).ToLowerInvariant());});
    progressOverlay.Report(i+1,times.Length,"Frame",watch.Elapsed,Remaining(watch.Elapsed,i+1,times.Length),px,w,h);await System.Windows.Threading.Dispatcher.Yield(System.Windows.Threading.DispatcherPriority.Background);
   }
   if(pending is not null)await pending;pending=null;
   var proof=new{Complete=true,Kind=SelectedActor is null?"exported_recorded_player_pov":"exported_actor_pov",LiveCapture=false,Player=SelectedActor?.Name??pl.Label,PlayerIsRecording=SelectedActor is null&&pl.IsRecordingPlayer,SourceReplaySha256=replay.ReplaySha256,MatchDataSha256=replay.MatchDataSha256,PlayerTracksSha256=replay.TracksSha256,SceneSha256=gpu.SourceScene.SourceSha256,
    StartMs=start,EndMs=end,Fps=fps,Width=w,Height=h,Shading=traced?$"path_traced_{RenderSettings.Samples}spp_denoised":"raster",CrosshairNote=cross?CrosshairOverlay.Note:null,
    Scope=SelectedActor is not null?"Captured actor camera and equipped first-person rig.":"The player's recorded camera. Recorder spans keep their validated viewmodel; other known weapons use reconstructed camera-relative gun poses. Weapon=true means a weapon was drawn; Pov describes source coverage. Pov=None frames hold the last recorded camera.",
    Frames=rows.Select((r,i)=>new{Index=i,TimeMs=r.T,Pov=r.Pov,Weapon=r.Weapon,Crosshair=r.Cross,Sha256=r.Sha}).ToArray()};
   if(smoothing||feeling){var node=JsonSerializer.SerializeToNode(proof)!;if(smoothing){node["SmoothView"]=SmoothProof();var frames=node["Frames"]!.AsArray();for(var i=0;i<frames.Count;i++)frames[i]!["AimOffsetPx"]=JsonSerializer.SerializeToNode(aims[i]);}if(feeling)node["PovFeel"]=FeelProof();WriteProof(Path.Combine(folder,"proof.json"),node);}
   else SceneObjectProof.Write(Path.Combine(folder,"proof.json"),proof,RenderSettings.Composition.Objects,RenderSettings.Composition.Objects is {Count:>0}?sceneKeys.Export():null);
   LastRenderPath=folder;EndRender($"Player POV rendered in {Format(watch.Elapsed)}: {folder}",true,true);if(RenderSettings.OpenFolderWhenDone)OpenFolder(folder);return folder;
  }
  catch(OperationCanceledException){if(pending is not null)try{await pending;}catch(Exception){}gpu.CancelTrace();LastRenderPath=folder;EndRender("Render cancelled. Finished frames are kept; no proof was written.",false,folder is not null);return null;}
  catch(Exception error){if(pending is not null)try{await pending;}catch(Exception){}EndRender("Render stopped: "+LowMemory.Plain(error),false,false);return null;}
 }
 // Proof additions only when Smooth View shaped the frames, so renders without it keep their exact proof bytes.
 // Proof addition only when POV feel shaped the frames: the settings that differ from native and what is authored.
 System.Text.Json.Nodes.JsonNode FeelProof()=>JsonSerializer.SerializeToNode(new{Kind="authored_pov_feel_presentation",Settings=FeelSettings.ToStored(),Note=PovFeel.Note,Inputs="Recorded shots (the scaled kick is the studio's reconstruction: native kick parameters on the recorded shots, timing inferred; the optional extra kick is authored), speed of the recorded movement on the reconstructed (inferred) stride phase (walk bob; assumed 300 cm stride), recorded view-angle samples (look sway); hand-held motion is closed-form noise of replay time"})!;
 System.Text.Json.Nodes.JsonNode SmoothProof(){var s=SmoothSettings;return JsonSerializer.SerializeToNode(new{Kind="smoothed_presentation_of_recorded_view_angles",s.Tightness,KernelSigmaMs=s.SigmaMs,s.Stabilization,StrafeTiltDeg=s.StrafeTiltDeg,s.TrueAimCrosshair,Note=SmoothView.Note,AimOffset="Recorded aim (unsmoothed presented camera centre) projected into the shown camera, whole pixels from the frame centre, x right, y down; null = not smoothed at that frame or off-frame"})!;}
 void WriteProof(string path,System.Text.Json.Nodes.JsonNode node)=>SceneObjectProof.Write(path,node,RenderSettings.Composition.Objects,RenderSettings.Composition.Objects is {Count:>0}?sceneKeys.Export():null);
 static string Format(TimeSpan t)=>RenderSettings.Duration(t.TotalSeconds);
 internal static bool SidecarsPreserveExposure(FrameDepth depth)=>depth==FrameDepth.Display16;
 static IReadOnlyList<(string Name,string Value)> ExrAttributes(long timeMs,bool traced,bool transparent)=>[("comments",(traced?"Path traced scene-linear Rec.709 radiance, exposure applied, before bloom, tonemap and grade. ":"Raster linear Rec.709, exposure applied, before bloom, tonemap and grade: shaded surfaces are scene-linear radiance; display-referred surfaces and the flat background are linearized display values, not radiance. ")+(transparent?"Alpha is sky coverage (premultiplied).":"Opaque.")),("mvmReplayMs",timeMs.ToString(System.Globalization.CultureInfo.InvariantCulture))];
 static string FormatContents(ExportFormat format,bool traced,bool transparent,VideoEncoding? encoding)=>format switch
 {
  ExportFormat.Exr=>(traced?"Path-traced scene-linear Rec.709 radiance (half float, exposure applied) before bloom, tonemap and grade; ":"Raster linear Rec.709 (half float, exposure applied) before bloom, tonemap and grade: shaded surfaces are scene-linear radiance, display-referred surfaces and the flat background are linearized display values, not radiance; ")+(transparent?"premultiplied alpha = sky coverage.":"opaque."),
  ExportFormat.Png16=>"16-bit sRGB display frame (tonemap and grade at 16 bits); "+(transparent?"straight alpha = sky coverage.":"opaque."),
  ExportFormat.Png8=>"8-bit sRGB display frame.",
  _ when encoding is {Legacy:true}=>"8-bit 4:2:0 H.264 (legacy, MVM_MOVIE_LEGACY=1): ffmpeg's default BT.601 conversion, limited range, no colour tags.",
  _=>$"{ExportFormats.Of(format).Detail}; {encoding!.PixelFormat}, Rec.709 matrix/primaries/transfer tags, {(encoding.EffectiveRange==VideoRange.Full?"full":"limited")} range"+(format==ExportFormat.ProRes4444?(transparent?"; straight alpha = sky coverage.":"; opaque alpha."):".")
 };
 // A render with default effect switches and no passes keeps its proof byte-identical to earlier builds.
 static void WriteProof(string path,object proof,string? passRoot)
 {
  var options=new JsonSerializerOptions{WriteIndented=true};if(passRoot is null&&EffectSwitches.Current.IsDefault){SceneObjectProof.Write(path,proof,RenderSettings.Composition.Objects);return;}
  var node=JsonSerializer.SerializeToNode(proof)!.AsObject();if(!EffectSwitches.Current.IsDefault)node["Effects"]=JsonSerializer.SerializeToNode(EffectSwitches.Current);if(passRoot is not null)node["Passes"]=Path.GetFileName(passRoot);
  SceneObjectProof.Write(path,node,RenderSettings.Composition.Objects);
 }
 static byte[] EncodePng(byte[] bgra,int w,int h){var bitmap=BitmapSource.Create(w,h,96,96,PixelFormats.Bgra32,null,bgra,w*4);bitmap.Freeze();var encoder=new PngBitmapEncoder();encoder.Frames.Add(BitmapFrame.Create(bitmap));using var ms=new MemoryStream();encoder.Save(ms);return ms.ToArray();}
}
static class TaskForget
{
 // Fire-and-forget for UI entry points: failures reach the window's status bar instead of vanishing.
 internal static void Forget(this Task task,Window owner)=>task.ContinueWith(t=>{if(t.Exception is { } e){var m=e.GetBaseException().Message;if(owner is StudioWindow s)s.ReportError(m);else if(!NativePlacement.Offscreen)ErrorDialog.Show(owner,"Valorant Director",m,e.GetBaseException());}},TaskScheduler.FromCurrentSynchronizationContext());
}
// Opens the studio editor for the validated replay (whole-match data) with a project session (or an untitled project).
static class StudioLauncher
{
 internal static async Task<StudioWindow> CreateSourceAsync(ReplayPack pack,CineProjectStore store,CineProjectSession session)
 {
  var map=pack.SourceMap??throw new InvalidDataException("The recorded Source map could not be resolved.");
  ReplayPacks.Activate(pack);
  System.Windows.Media.RenderOptions.ProcessRenderMode=System.Windows.Interop.RenderMode.SoftwareOnly;
  var scene=await ReplayViewerLauncher.LoadMapSceneAsync(map);
  return new StudioWindow(ReplayClip.MatchOnly(map,scene.ScopeNote),pack.SourceMatch!,scene,store,session,session.Project);
 }
 // The replay pack for a path: the bundled first replay by path (no hashing on the default start), otherwise by the file's SHA-256.
 internal static ReplayPack ResolvePack(string replayPath)=>ResolvePackVerified(replayPath,null);
 internal static ReplayPack ResolvePackVerified(string replayPath,string? verifiedSha)
 {
  if(string.Equals(Path.GetFullPath(replayPath),Path.GetFullPath(ReplayPacks.Pearl.ReplayPath),StringComparison.OrdinalIgnoreCase))return ReplayPacks.Pearl;
  var sha=verifiedSha??ProjectSession.Hash(replayPath);
  return ReplayPacks.ForSha(sha)??throw new InvalidDataException("This replay has no validated data pack. Wait for preparation before opening it.");
 }
 internal static async Task<StudioWindow> CreateAsync(string replayPath,CineProjectStore store,CineProjectSession? session,string? importShot=null,ReplayPack? resolvedPack=null,string? verifiedSha=null)
 {
  var pack=resolvedPack??ResolvePackVerified(replayPath,verifiedSha);ReplayPacks.Activate(pack);CrashReporter.NoteReplay(pack);
  if(!pack.BuiltIn)return await CreatePackAsync(pack,replayPath,store,session,verifiedSha);
  System.Windows.Media.RenderOptions.ProcessRenderMode=System.Windows.Interop.RenderMode.SoftwareOnly;
  // Parallel startup (startup pass): the GLB import, actor and renderer inputs start before the replay check; MVM_STARTUP_LEGACY=1 = old order.
  InitProfile.Mark("open replay");var import=ReplayViewerLauncher.StartLoads(true);var clip=await ReplayClip.OpenReplayAsync(replayPath);InitProfile.Mark("replay opened");
  var matchTask=Task.Run(MatchData.LoadBundled);var scene=await ReplayViewerLauncher.LoadSceneAsync(clip,import);InitProfile.Mark("scene loaded");GpuWorldRenderer.PrefetchLeaves(scene);var match=await matchTask;InitProfile.Mark("match data loaded");
  var project=session?.Project??CineProject.CreateNew("Untitled project",ReplayClip.ExpectedReplaySha256,replayPath);
  var window=new StudioWindow(clip,match,scene,store,session,project);InitProfile.Mark("viewer built");
  if(importShot is not null){try{window.Editor.Add(ReplayCinematicTake.ImportShot(importShot,clip));}catch(Exception error){_=window.Dispatcher.BeginInvoke(()=>ErrorDialog.Show(window,"Could not import the camera",error.Message,error));}}
  return window;
 }
 // Another replay (no owned first-person clip): its map pack's scene, match data and fail-soft layers; the "clip" is match-only.
 static async Task<StudioWindow> CreatePackAsync(ReplayPack pack,string replayPath,CineProjectStore store,CineProjectSession? session,string? verifiedSha=null)
 {
  System.Windows.Media.RenderOptions.ProcessRenderMode=System.Windows.Interop.RenderMode.SoftwareOnly;
  var map=ReplayPacks.MapFor(pack)??throw new InvalidDataException($"The {pack.MapName} map ({pack.MapCodename}) is not built yet: no map pack was found.");
  InitProfile.Mark("open replay");
  await Task.Run(()=>
  {
   using(var source=new FileStream(replayPath,FileMode.Open,FileAccess.Read,FileShare.Read)){if(source.Length!=pack.ReplayBytes)throw new InvalidDataException("This replay file does not match its data pack.");}
   var sha=verifiedSha??ProjectSession.Hash(replayPath);
   if(!string.Equals(sha,pack.ReplaySha256,StringComparison.OrdinalIgnoreCase))throw new InvalidDataException("This replay file does not match its data pack.");
  });
  InitProfile.Mark("replay opened");
  var matchTask=Task.Run(MatchData.LoadBundled);var scene=await ReplayViewerLauncher.LoadMapSceneAsync(map);InitProfile.Mark("scene loaded");GpuWorldRenderer.PrefetchLeaves(scene);var match=await matchTask;InitProfile.Mark("match data loaded");
  var clip=ReplayClip.MatchOnly(map,scene.ScopeNote);
  var project=session?.Project??CineProject.CreateNew("Untitled project",pack.ReplaySha256,replayPath);
  var window=new StudioWindow(clip,match,scene,store,session,project);InitProfile.Mark("viewer built");return window;
 }
 // Facts shown on the loader's demo card, derived from the replay pack (recorded length, rounds, players, kills; first-person spans exist
 // only for the first replay's owned clip). Map names: Pearl = Pitt, Corrode = Rook (public names of the map codenames).
 internal static DemoInfo Bundled()=>Card(ReplayPacks.Pearl);
 internal static DemoInfo Card(ReplayPack pack)=>Card(pack,null);
 internal static DemoInfo Card(ReplayPack pack,string? actualPath)
 {
  var path=actualPath??pack.ReplayPath;var exists=File.Exists(path);var size=exists?new FileInfo(path).Length:0;var c=pack.Counts;var map=ReplayPacks.MapFor(pack);
  var hasMap=map is not null&&(!map.Placeholder||map.Flat);var title=hasMap?map!.Describe:pack.MapName;var minutes=pack.DurationMs/60000;var seconds=pack.DurationMs/1000%60;
  // Movement and shots are part of every accepted pack; the rest depends on what the replay recorded and what was prepared.
  IReadOnlyList<(string,bool)> layers=[("Movement",true),("Shots",true),("Abilities",pack.Abilities is not null),("Death animations",pack.Deaths is not null),("Game sounds",pack.NativeAudio is not null)];
  var automatic=pack.Root is { } root&&AutomaticReplayImport.IsCached(root);
  string? reason=!exists?(actualPath is not null?"This replay file is missing.":pack.BuiltIn?"The bundled replay is missing.":"The replay copy in its data pack is missing."):
   !hasMap?(ReplayPacks.MapFor(pack.MapCodename) is {Placeholder:false} existingMap&&File.Exists(existingMap.ScenePath)?"This match was read with other map files.":$"The {pack.MapName} map is not on this PC yet."):
   !File.Exists(map!.ScenePath)?$"Files of the {pack.MapName} map are missing.":null;
  var older=reason is null?AutomaticReplayImport.Older(pack):(null,false);if(exists&&!hasMap){var setUp=AutomaticReplayImport.SetUp(pack);reason+=setUp.Text;older=(null,setUp.CanPrepare);}var note=reason is null?string.Join(" ",new[]{StandInNote(pack,map!),older.Note}.OfType<string>()):"";
  return new DemoInfo(path,title,$"Game version {BuildLabel(pack.Build)}",[("Length",$"{minutes}:{seconds:00}"),("Rounds",c.Rounds.ToString(System.Globalization.CultureInfo.InvariantCulture)),("Players",c.Players.ToString(System.Globalization.CultureInfo.InvariantCulture)),("Kills",c.Kills.ToString(System.Globalization.CultureInfo.InvariantCulture)),("File",$"{size/1048576d:0.0} MB")],reason is null,reason){DurationMs=pack.BuiltIn?0:pack.DurationMs,Map=pack.MapName,Sha256=pack.ReplaySha256,PreparationState=automatic?ReplayPreparationState.Ready:null,Layers=reason is null?layers:[],Note=note.Length>0?note:null,CanPrepareAgain=older.CanPrepare,NeedsAssets=exists&&reason is not null};
 }
 // One short line per thing that is not the real one in this match, with what to do about it.
 internal static string? StandInNote(ReplayPack pack,MapPack map)
 {
  var notes=new List<string>();
  if(!pack.VersionTested)notes.Add("Not tested with this game version.");
  if(map.Flat)notes.Add($"{pack.MapName} is not prepared on this PC, so the match opens on a flat map. Choose Prepare this match to make the real one.");
  else if(pack.StandIns?.FlatMap is not null&&!ReplayPacks.MapSupports(map,pack.Build))notes.Add($"{map.Name} is shown from another game version. Choose Prepare this match to make the one for this replay.");
  if(pack.StandIns?.Agents is {Count:>0} agents)notes.Add($"Not prepared for this game version: {string.Join(", ",agents.Select(AgentDisplayNames.Name))}. Shown with an older look or a plain grey one.");
  return notes.Count==0?null:string.Join(" ",notes);
 }
 static string BuildLabel(string build){var i=build.LastIndexOf("release-",StringComparison.Ordinal);return i>=0?build[(i+8)..]:build;}
 // A missing pack is unresolved, never a request to substitute another replay.
 internal static string? ProjectDemoPath(string projectPath)
 {
  try{var project=CineProjectStore.Read(projectPath);return project.Demo.SourceTake is null?ReplayPacks.ForSha(project.Demo.Sha256)?.ReplayPath:SourceTakeSession.Locate(project,projectPath);}
  catch(Exception error)when(error is IOException or InvalidDataException or JsonException or UnauthorizedAccessException){return null;}// the open itself reports it
 }
 internal static async Task<(CineProject Project,string DemoPath)> ResolveSavedProjectAsync(string projectPath,Action<ReplayPreparationItem?>? progress,CancellationToken cancellationToken)
 {
  var project=await Task.Run(()=>CineProjectStore.Read(projectPath),cancellationToken).ConfigureAwait(false);
  if(project.Demo.SourceTake is not null)return(project,await Task.Run(()=>SourceTakeSession.Locate(project,projectPath),cancellationToken).ConfigureAwait(false));
  var replay=await AutomaticReplayImport.ResolveSavedReplayAsync(project.Demo.Sha256,project.Demo.PathHint,progress,cancellationToken).ConfigureAwait(false);
  if(replay is null)throw new InvalidDataException($"The demo this project was made with is not available here (SHA-256 {project.Demo.Sha256[..12]}…). Its saved replay copy must validate before the project can open.");
  var pin=await ReplayPreparationPaths.HashAsync(replay,cancellationToken).ConfigureAwait(false);
  if(!string.Equals(pin,project.Demo.Sha256,StringComparison.OrdinalIgnoreCase))throw new InvalidDataException("The saved project's replay copy does not match its exact SHA-256. The project was not opened.");
  return(project,replay);
 }
 // Every replay this build can open: the first replay where this copy has it, then each discovered replay pack.
 internal static List<DemoInfo> Cards()=>DemoDiscovery.Merge([],AutomaticReplayImport.RecoveringCards(),ReplayPacks.All.Where(p=>!p.BuiltIn||File.Exists(p.ReplayPath)).Select(Card));
 internal static DemoDiscovery WatchInstalledDemos(string folder,TimeSpan interval,Func<bool>? canRefresh=null)=>
  new(folder,Inspect,interval,()=>AutomaticReplayImport.PollInstalledPacks(canRefresh),InspectPath);
 internal static DemoInfo Inspect(string path)=>InspectPath(path,null);
 // A browsed alias keeps its inspected identity and path while installed assets change.
 // Opening the replay still verifies its contents; this UI refresh does not rehash it.
 internal static DemoInfo RefreshInstalledAlias(DemoInfo demo)=>demo.Sha256 is {Length:>0} sha&&ReplayPacks.ForSha(sha) is { } pack?
  Card(pack,demo.Path):AutomaticReplayImport.Update(demo);
 static DemoInfo InspectPath(string path,string? sha)
 {
  try
  {
   if(!File.Exists(path))return new(path,Path.GetFileName(path),"Missing file",[],false,"The file does not exist."){InspectionPending=true};
   if(sha is null){using var s=File.OpenRead(path);sha=Convert.ToHexStringLower(SHA256.HashData(s));}
   return ReplayPacks.ForSha(sha) is { } pack?Card(pack,path):AutomaticReplayImport.Pending(path,sha);
  }
  catch(Exception error){return new(path,Path.GetFileName(path),"Unreadable",[],false,error.Message){InspectionPending=true};}
 }
}
// Normal launch: the start screen (own thread) -> open or create a project -> studio editor, with the loading screen kept above the
// editor until its first GPU frame. A direct .mvmcine / .mvmshot.json argument skips the Home page. "Close project" returns here.
static class StudioStartup
{
 // A project named on the start screen is written at once, so it exists (and stays in Recent) even if the editor is closed unedited.
 // A new project starts with the default Look and Scene presets when the user chose them (Look > Preset menu); otherwise it is unchanged.
 internal static CineProjectSession CreateProject(CineProjectStore store,string folder,string name,string demoPath)=>CreateProjectWithPack(store,folder,name,demoPath,StudioLauncher.ResolvePack(demoPath));
 internal static CineProjectSession CreateProjectWithPack(CineProjectStore store,string folder,string name,string demoPath,ReplayPack pack)
 {
  var s=store.Create(folder,name,pack.ReplaySha256,demoPath,pack.DurationMs);var (look,applied,problems)=LookPresets.NewProjectDefaults();
  s.Project.PovFeel=PovFeelSettings.NewProjectDefault.ToStored();
  if(applied.Count>0)s.Project.Composition=CompositionState.Merge(s.Project.Composition,look);s.Save(DateTimeOffset.Now);
  LookPresets.LastNewProjectNote=problems.Count>0?"Default preset not applied: "+string.Join("; ",problems):applied.Count>0?"New project uses the default "+string.Join(" and ",applied.Select(a=>a.Replace(":"," preset “",StringComparison.Ordinal)+"”"))+".":null;return s;
 }
 static StudioWindow? openEditor;
 // A second start of the app: its file opens here, in whichever window is showing. Null = only bring that window forward.
 internal static void OpenFromOutside(string? path)
 {
  if(LoaderLaunch.IsOpen){try{_=LoaderLaunch.OnLoaderAsync(w=>{w.BringForward(path);return 0;});}catch(InvalidOperationException){}return;}
  if(openEditor is not { } w)return;if(w.WindowState==WindowState.Minimized)w.WindowState=WindowState.Normal;w.Activate();if(path is not null)_=w.OpenFileAsync(path);
 }
 internal static Task RunAsync(Application app,string? argument)=>RunAsync(app,argument,code=>app.Shutdown(code),null);
 // exit and opened are for checks: they replace Shutdown and run once the editor shows its first frame.
 internal static async Task RunAsync(Application app,string? argument,Action<int> exit,Func<StudioWindow,Task>? opened)
 {
  app.ShutdownMode=ShutdownMode.OnExplicitShutdown;var store=LoaderLaunch.Store;var bundled=StudioLauncher.Bundled();const StringComparison ic=StringComparison.OrdinalIgnoreCase;
  if(opened is null&&(!NativePlacement.Offscreen||StartupChecks.RunForChecks))AutomaticReplayImport.Start(app);
  string? projectArg=argument?.EndsWith(CineProjectStore.Extension,ic)==true?argument:null,shotArg=argument?.EndsWith(".mvmshot.json",ic)==true?argument:null,demoArg=argument?.EndsWith(".vrf",ic)==true?argument:null,takeArg=OpenableFiles.Kind(argument)==OpenableKind.Take?argument:null;
  var studioOpen=false;Action onClosed=()=>app.Dispatcher.BeginInvoke(()=>{if(!studioOpen)exit(0);});LoaderLaunch.Closed+=onClosed;
  try{await Loop();}finally{LoaderLaunch.Closed-=onClosed;AutomaticReplayImport.Stop();}
  async Task Loop()
  {
  var direct=projectArg is not null||shotArg is not null||takeArg is not null;string? pendingError=null;var fallback=false;
  while(true)
  {
   LoaderChoice? choice;
   if(direct)
   {
    direct=false;
    if(projectArg is null&&takeArg is null)
    {
     // A camera take was made with the first replay, which only a development copy holds.
     if(!bundled.Supported){pendingError="This camera take belongs to a replay that is not in this copy of Director. Open the project it was saved in instead.";shotArg=null;continue;}
     choice=new LoaderChoice(bundled.Path,null,null,null);
    }
    else
    {
     using var opening=new CancellationTokenSource();Action closeOpening=()=>opening.Cancel();LoaderLaunch.Closed+=closeOpening;
     try
     {
      var showing=LoaderLaunch.ShowAsync(StudioLauncher.Cards(),StudioLauncher.Inspect);
      await LoaderLaunch.OnLoaderAsync(w=>{w.ShowReplayPreparation(takeArg is null?"Opening saved project":"Opening recording",takeArg is null?"Checking the project’s recording…":"Reading the movement…",()=>opening.Cancel());return 0;});
      if(showing.IsFaulted)await showing;
      if(takeArg is { } take){takeArg=null;projectArg=(await Task.Run(()=>TakeImport.Import(store,take),opening.Token)).ProjectPath;}
      IProgress<ReplayPreparationItem?> progress=new Progress<ReplayPreparationItem?>(item=>
      {
       if(opening.IsCancellationRequested)return;
       try{_=LoaderLaunch.OnLoaderAsync(w=>{if(!opening.IsCancellationRequested)w.ShowReplayPreparation("Opening saved project",item?.Message??"Waiting for replay validation…",()=>opening.Cancel());return 0;});}catch(InvalidOperationException){}
      });
      var resolved=await StudioLauncher.ResolveSavedProjectAsync(projectArg!,progress.Report,opening.Token);
      opening.Token.ThrowIfCancellationRequested();choice=new LoaderChoice(resolved.DemoPath,projectArg,null,null);
     }
     catch(OperationCanceledException)
     {if(!LoaderLaunch.IsOpen){exit(0);return;}await LoaderLaunch.OnLoaderAsync(w=>{w.EndReplayPreparation();return 0;});continue;}
     catch(Exception error)
     {
      if(!LoaderLaunch.IsOpen){if(!NativePlacement.Offscreen)ErrorDialog.Show(null,"Could not open the saved project",error.Message,error);exit(1);return;}
      pendingError="Could not open the saved project: "+error.Message;continue;
     }
     finally
     {
      LoaderLaunch.Closed-=closeOpening;opening.Cancel();
      if(LoaderLaunch.IsOpen)try{await LoaderLaunch.OnLoaderAsync(w=>{w.FinishReplayPreparationWait();return 0;});}catch(InvalidOperationException){}
     }
    }
   }
   else
   {
    var demos=StudioLauncher.Cards();
    var requested=demoArg is not null&&!demos.Any(d=>string.Equals(Path.GetFullPath(demoArg),Path.GetFullPath(d.Path),ic))?StudioLauncher.Inspect(demoArg):null;
    if(requested is {NeedsRead:true}){AutomaticReplayImport.Read(requested.Path);requested=AutomaticReplayImport.Update(requested);}
    try{var shown=LoaderLaunch.ShowAsync(demos,StudioLauncher.Inspect,requested);if(pendingError is not null){LoaderLaunch.Fail(pendingError);pendingError=null;}choice=await shown;}
    catch(OperationCanceledException){return;}
    catch(InvalidOperationException error)
    {
     if(projectArg is not null||!bundled.Supported){if(!NativePlacement.Offscreen)ErrorDialog.Show(null,"Could not open the start screen",error.Message,error);exit(1);return;}
     choice=new LoaderChoice(bundled.Path,null,null,null);fallback=true;}// No saved project may fall back to an unrelated replay.
    if(choice is null){exit(0);return;}
   }
   StudioWindow? window=null;
   try
   {
    CineProjectSession? session=null;
    var saved=choice.ProjectPath is null?null:CineProjectStore.Read(choice.ProjectPath);
    ReplayPack pack;string? verifiedSha=null;
    if(saved?.Demo.SourceTake is { } binding)
    {
     pack=await Task.Run(()=>SourceTakeSession.Open(saved,choice.ProjectPath!));LowMemory.RequireRoom(pack,choice.DemoPath);
     session=store.Open(choice.ProjectPath!,pack.DurationMs);
     if(session.Project.Demo.SourceTake!=binding||session.Project.Demo.Sha256!=pack.ReplaySha256)throw new InvalidDataException("The project changed while its Source take was opening.");
    }
    else
    {
     var demo=StudioLauncher.Inspect(choice.DemoPath);if(!demo.Supported)throw new InvalidDataException(demo.UnsupportedReason??"This demo is not supported.");
     verifiedSha=demo.Sha256;pack=StudioLauncher.ResolvePackVerified(choice.DemoPath,verifiedSha);LowMemory.RequireRoom(pack,choice.DemoPath);
     if(choice.ProjectPath is not null)
     {
      session=store.Open(choice.ProjectPath,pack.DurationMs);
      if(session.Project.Demo.Sha256!=pack.ReplaySha256)throw new InvalidDataException("This project belongs to a different demo.");
     }
     else if(choice.NewProjectName is not null)session=CreateProjectWithPack(store,choice.NewProjectFolder??store.ProjectsFolder,choice.NewProjectName,choice.DemoPath,pack);
    }
    CrashReporter.Note(choice.ProjectPath is not null?"Home: open project "+choice.ProjectPath:choice.NewProjectName is not null?"Home: new project "+choice.NewProjectName:"Home: open replay "+choice.DemoPath);
    LoaderLaunch.BeginLoading(session?.Project.Name??"Opening the replay");
    if(pack.SourceMap is not null)window=await StudioLauncher.CreateSourceAsync(pack,store,session!);
    else window=await StudioLauncher.CreateAsync(choice.DemoPath,store,session,shotArg,pack,verifiedSha);
    shotArg=null;
    if(NativePlacement.Offscreen){window.ShowActivated=false;window.WindowStartupLocation=WindowStartupLocation.Manual;window.Left=NativePlacement.Left;window.Top=NativePlacement.Top;}else window.WindowStartupLocation=WindowStartupLocation.CenterScreen;
    var closed=new TaskCompletionSource();window.Closed+=(s,e)=>{openEditor=null;closed.TrySetResult();};openEditor=window;
    if(LoaderLaunch.IsOpen)LoaderLaunch.KeepAbove(window);window.Show();studioOpen=true;
    for(var i=0;i<1200&&window.Gpu.RenderCallbacks<2&&window.GpuFailure is null;i++)await Task.Delay(50);
    if(window.GpuFailure is { } gpuError)throw new InvalidOperationException(StartupChecks.RendererFailure(gpuError),gpuError);
    if(window.Gpu.RenderCallbacks<2)throw new TimeoutException("The renderer did not draw a first frame in 60 s.");
    await MemoryRelease.AfterOpeningAsync();
    InitProfile.Mark("first frame");if(session is not null){store.TryTouch(session.PathName,session.Project);window.EnsureProjectThumbnail();}
    await LoaderLaunch.FinishAsync();window.TakeOverLayout();window.EnsureMapPictureAsync().Forget(window);if(opened is not null)await opened(window);
    await closed.Task;studioOpen=false;
    if(!window.ReturnToStart){exit(0);return;}
    if(window.OpenNext is { } next)
    {
     var kind=OpenableFiles.Kind(next);projectArg=kind==OpenableKind.Project?next:null;demoArg=kind==OpenableKind.Replay?next:null;direct=projectArg is not null;
    }
   }
   catch(Exception error)
   {
    if(window is not null){studioOpen=false;window.AbortOpen();}
    if(fallback&&!LoaderLaunch.IsOpen){if(!NativePlacement.Offscreen)ErrorDialog.Show(null,"Could not open Valorant Director",error.Message,error);exit(1);return;}
    var problem="Could not open: "+LowMemory.Plain(error);if(LoaderLaunch.IsOpen)LoaderLaunch.Fail(problem,error.ToString());else pendingError=problem;
   }
  }
  }
 }
}
