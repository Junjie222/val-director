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
// Shot camera = a free camera (Dolly "playback free-cam"): flying never stops playback and mouse 3 drops a campath key at the current
// replay time; the camera follows the campath only during Play cinematic / Follow campath. Player camera = the selected player's recorded
// POV ("POV + weapon" only for the recording player inside the 16 validated spans; "camera only" where the player is alive with recorded
// movement; "no POV" elsewhere). Campaths, playhead and render settings live in a *.mvmcine project. While a render runs every editing
// control is locked, so nothing can change the camera, player or tab of the frames being written.
sealed class StudioWindow : Window
{
 [DllImport("user32.dll")]static extern bool SetCursorPos(int x,int y);
 [DllImport("dwmapi.dll")]static extern int DwmSetWindowAttribute(nint hwnd,int attribute,ref int value,int size);
 internal const double PovFov=103;
 static readonly bool actorShown=Environment.GetEnvironmentVariable("MVM_SOURCE_ACTOR_968")=="1";
 readonly ReplayClip clip;readonly MatchData match;readonly GpuReplayViewport gpu;readonly CineProjectStore store;CineProjectSession? session;CineProject project;CinematicShotEditor editor;
 readonly CompositionPanel composition=new();readonly SceneEnvironmentPanel sceneEnvironment;readonly SequencerTimeline seq=new();readonly PlayersStrip strip=new();readonly CameraTabs tabs=new();readonly CrosshairOverlay crosshair=new();readonly PlayerTagsOverlay tags=new();readonly RenderProgressOverlay progressOverlay=new();
 LookPreviewController? lookPreview;
 readonly ReplayAudioPreview audioPreview=new();readonly Segmented shading=new("ViewportDisplayMode");readonly PropertiesHost properties=new();readonly TextBlock traceChip=new();Border traceBadge=null!;UIElement[] outlinerParts=[],propertyParts=[];bool outlinerShown=true,propertiesShown=true;
 readonly Grid viewport,viewportHost;readonly TextBlock status=new(),readout=new(),modeChip=new(),viewportTip=new(),povBanner=new(),roundLabel=new(),lensLabel=new(),playerInfo=new(),replayInfo=new(),renderSummary=new(),toastText=new(),keyHeader=new();
 readonly Border hint,banner,toast;readonly TextBox timeField=new(){Width=96};readonly TextBox[] poseFields=new TextBox[6];readonly ValueField lens=new("CameraFov",10,150,.5,1,"°");readonly Slider flySpeed=new(){Minimum=Math.Log(10),Maximum=Math.Log(20000),IsMoveToPointEnabled=true};
 readonly StackPanel campaths=new(){Name="CampathList"};readonly ComboBox interp=new(){Margin=new(0,0,0,8)};readonly StackPanel keyRows=new();readonly Button playButton,followButton,renderButton;readonly TextBlock playGlyph=Glyph(""),pauseGlyph=Glyph(""),flySpeedText=new();
 readonly CheckBox showCampaths=new(){Content="Show campaths",IsChecked=true};readonly CheckBox showTags=new(){Content="Player tags (recorded positions)",IsChecked=true},showCrosshair=new(){Content="Crosshair (VALORANT default)"};
 readonly ColumnDefinition leftColumn,rightColumn;readonly RowDefinition timelineRow;readonly UIElement[] sidePanels;readonly FrameworkElement[] lockable;readonly Button[] speedButtons;readonly Menu menu;
 int tab;int player;long time;bool playing;double speed=1;readonly Stopwatch clock=new();long playFrom;bool pathPlayback;CameraPose? cinematicReturn;
 CameraPose freePose=new(0,0,0,0,0,0,PovFov);bool followPath;string? selectedKeyId;bool dirty;bool rendering;CancellationTokenSource? renderCts;bool uiHidden;bool updating;Window? infoWindow;
 bool looking,flyMode;Point lastMouse;Point? lockScreen;FrameworkElement? captured;readonly HashSet<Key> held=[];bool flying;readonly Stopwatch flyClock=new();Vector3D flyVelocity;double rollVelocity;
 readonly Action keybindsChanged;string lastTitle="";StackPanel cameraPageRoot=null!;
 // Scene keys (scene-keys pass): the project's animated Scene/Look properties, with their own undo history. Edit › Undo walks campath
 // and scene-key edits in the order they were made.
 readonly SceneKeyEditor sceneKeys=new();bool loadingKeys;readonly List<int> undoOrder=[],redoOrder=[];int seenCampathEdits,seenSceneEdits;
 readonly ListBox objectList=new(){Name="SceneObjectOutliner",MaxHeight=210,BorderThickness=new(0),Margin=new(4)};SceneObjectsPanel? objectPanel;SceneObjectGizmo? objectGizmo;
 // The combined undo order before the latest step (a cancelled drag withdraws its step) and whether the project was unsaved before a drag.
 (int[] Undo,int[] Redo)? orderBefore;bool dirtyBeforeDrag;
 internal SceneKeyEditor SceneKeys=>sceneKeys;
 internal SceneObjectsPanel ObjectPanel=>objectPanel!;
 internal ReplayFrame? Current {get;private set;}
 internal int Tab=>tab;internal int SelectedPlayer=>player;internal long TimeMs=>time;internal bool IsPlaying=>playing;internal bool FollowPath=>followPath;internal CameraPose FreePose=>freePose;internal bool IsRendering=>rendering;internal bool FlyMode=>flyMode;
 internal CinematicShotEditor Editor=>editor;internal GpuReplayViewport Gpu=>gpu;internal CineProject Project=>project;internal CineProjectSession? Session=>session;internal bool Dirty=>dirty;internal string StatusText=>status.Text;
 internal ReplayClip ClipForChecks=>clip;
 internal void SetFreePoseForChecks(CameraPose pose)=>MoveFree(pose);
 internal SequencerTimeline Timeline=>seq;internal PlayersStrip Strip=>strip;internal RenderProgressOverlay ProgressOverlay=>progressOverlay;internal bool PanelsHidden=>uiHidden;internal string? LastRenderPath {get;private set;}
 internal bool CrosshairShown=>crosshair.Visibility==Visibility.Visible;internal int TagsShown=>tags.Visibility==Visibility.Visible?tags.VisibleTags.Count:0;internal string BannerText=>banner.Visibility==Visibility.Visible?povBanner.Text:"";
 internal string ReplayInfoText=>replayInfo.Text;internal int SelectedKeyIndex=>selectedKeyId is null?-1:editor.Active.Keys.FindIndex(k=>k.Id==selectedKeyId);internal Exception? GpuFailure {get;private set;}
 internal bool ReturnToStart {get;private set;}internal string? OpenNext {get;private set;}
 Brush Res(string key,byte r,byte g,byte b)=>TryFindResource(key) as Brush??new SolidColorBrush(Color.FromRgb(r,g,b));
 static TextBlock Glyph(string glyph,double size=13)=>new(){Text=glyph,FontFamily=new("Segoe MDL2 Assets"),FontSize=size,VerticalAlignment=VerticalAlignment.Center};
 static StackPanel IconLabel(string glyph,string label,Brush? brush=null){var i=Glyph(glyph);if(brush is not null)i.Foreground=brush;return new StackPanel{Orientation=Orientation.Horizontal,Children={i,new TextBlock{Text=label,Margin=new(6,0,0,0),VerticalAlignment=VerticalAlignment.Center}}};}
 static string Clock(long ms)=>TimelineInk.Clock(ms);
 static string Plural(int n,string one)=>$"{n} {one}{(n==1?"":"s")}";
 internal static void DarkTitle(Window w)=>w.SourceInitialized+=(s,e)=>{try{var on=1;_=DwmSetWindowAttribute(new WindowInteropHelper(w).Handle,20,ref on,sizeof(int));}catch(Exception){}};
 internal StudioWindow(ReplayClip clip,MatchData match,GltfScene scene,CineProjectStore store,CineProjectSession? session,CineProject project)
 {
  this.clip=clip;this.match=match;this.store=store;this.session=session;this.project=project;DarkTitle(this);
  Title="VALORANT Movie Maker";Width=1600;Height=930;MinWidth=1100;MinHeight=700;Background=Res("Base",21,21,21);
  sceneEnvironment=new SceneEnvironmentPanel(ShownPose);editor=NewEditor();ApplyProject(project,false);
  var muted=Res("Muted",140,140,140);
  var root=new Grid();Content=root;
  foreach(var h in new[]{GridLength.Auto,GridLength.Auto,new GridLength(1,GridUnitType.Star),new GridLength(4)})root.RowDefinitions.Add(new(){Height=h});
  timelineRow=new RowDefinition{Height=new GridLength(246),MinHeight=50};root.RowDefinitions.Add(timelineRow);root.RowDefinitions.Add(new(){Height=GridLength.Auto});
  // ---- menu
  menu=new Menu{Padding=new(4,2,4,2)};Grid.SetRow(menu,0);root.Children.Add(menu);
  MenuItem Item(string header,string gesture,Action action){var m=new MenuItem{Header=header,InputGestureText=gesture};m.Click+=(s,e)=>Act(action);return m;}
  MenuItem Top(string header,params object[] items){var m=new MenuItem{Header=header};foreach(var i in items)m.Items.Add(i);menu.Items.Add(m);return m;}
  string G(KeyAction a)=>Keybinds.Describe(a);
  var recent=new MenuItem{Header="Open recent"};recent.Items.Add(new MenuItem{Header="(loading…)",IsEnabled=false});recent.SubmenuOpened+=async(s,e)=>{if(e.OriginalSource!=recent)return;await FillRecentAsync(recent);};
  Top("File",Item("New project…","",NewProject),Item("Open project…","",OpenProject),recent,new Separator(),Item("Save project","Ctrl+S",()=>SaveProject()),Item("Save project as…","",()=>SaveProjectAs()),new Separator(),
   Item("Import shot camera (.mvmshot.json)…","",ImportShot),Item("Attach audio recording (.wav)…","",AttachAudio),Item("Remove audio recording","",()=>SetAudioTrackForChecks(null)),new Separator(),Item("Close project (start screen)","",CloseToStart),Item("Exit","Alt+F4",Close));
  Top("Edit",Item("Undo","Ctrl+Z",UndoAny),Item("Redo","Ctrl+Y",RedoAny),new Separator(),Item("Add / update key at playhead",G(KeyAction.AddKey),AddKey),Item("Delete key",G(KeyAction.DeleteKey),DeleteKey),
   Item("Previous key",G(KeyAction.PreviousKey),()=>JumpKey(-1)),Item("Next key",G(KeyAction.NextKey),()=>JumpKey(1)),new Separator(),Item("New campath","",()=>editor.NewShot()),Item("Duplicate campath","",()=>editor.Duplicate()),Item("Rename campath…","",RenameCampath),Item("Delete campath","",()=>editor.DeleteActive()),
   new Separator(),Item("Key animated scene properties",G(KeyAction.KeyScene),KeyAllScene),Item("Remove all scene keys","",()=>{if(sceneKeys.Tracks.Count>0&&(NativePlacement.Offscreen||MessageBox.Show(this,$"Stop animating every Scene and Look property? This removes {sceneKeys.KeyCount} keys. Undo restores them.","Remove all scene keys",MessageBoxButton.OKCancel,MessageBoxImage.Question)==MessageBoxResult.OK))sceneKeys.RemoveAll();}),
   new Separator(),Item("Controls & keybinds…","F1",ShowKeybinds));
  Top("View",Item("Shot camera","",()=>SetTab(0)),Item("Player camera","",()=>SetTab(1)),Item("Shot camera from this player's view","",TakeOverFromPlayer),new Separator(),Item("Fly mode / hide panels","Tab",ToggleUi),Item("Fit timeline to this round","F",FitRound),Item("Show every player's row","",()=>seq.PlayersExpanded=!seq.PlayersExpanded),Item("Show POV coverage","",()=>seq.CoverageVisible=!seq.CoverageVisible),Item("Show match events","",()=>seq.AllKillsVisible=!seq.AllKillsVisible),new Separator(),Item("Outliner","",()=>{outlinerShown=!outlinerShown;SyncPanelSizes();}),Item("Properties","",()=>{propertiesShown=!propertiesShown;SyncPanelSizes();}));
  Top("Render",Item("Render…","F12",()=>RenderAsync().Forget(this)),Item("Render current frame (last settings)","Ctrl+F12",()=>RenderStillAsync().Forget(this)));
  Top("Help",Item("Controls & keybinds","F1",ShowKeybinds),Item("Replay info and limits","I",ShowInfo));
  // ---- toolbar
  var toolbar=new DockPanel{Background=Res("PanelHeader",38,38,38),LastChildFill=false};var toolbarBorder=new Border{Child=toolbar,BorderBrush=Res("Divider",10,10,10),BorderThickness=new(0,1,0,1),Padding=new(6,3,6,3)};Grid.SetRow(toolbarBorder,1);root.Children.Add(toolbarBorder);
  var left=new StackPanel{Orientation=Orientation.Horizontal};DockPanel.SetDock(left,Dock.Left);toolbar.Children.Add(left);var right=new StackPanel{Orientation=Orientation.Horizontal};DockPanel.SetDock(right,Dock.Right);toolbar.Children.Add(right);
  tabs.Focusable=false;tabs.Selected=tab;tabs.SelectionChanged+=i=>{if(!updating)Act(()=>SetTab(i));};tabs.SetToolTip(0,"Your own free camera: fly with RMB + WASD (or Tab for fly mode); "+G(KeyAction.AddKey)+" drops a key while the replay keeps playing");tabs.SetToolTip(1,"The selected player's recorded view");left.Children.Add(tabs);
  left.Children.Add(new Border{Width=1,Background=Res("Line",56,56,56),Margin=new(10,2,10,2)});
  Button Tool(object content,string tip,Action action,string? style="Tool"){var b=new Button{Content=content,ToolTip=tip,Margin=new(2,0,0,0),Focusable=false};if(style is not null)b.Style=TryFindResource(style) as Style;b.Click+=(s,e)=>Act(action);return b;}
  left.Children.Add(Tool(IconLabel("\uE768","Play cinematic",Res("Play",76,194,90)),"Play the active campath from its first key ("+G(KeyAction.PlayPath)+"); "+G(KeyAction.Stop)+" stops and gives the free camera back",PlayCinematic));
  foreach(var choice in ViewportDisplayModes.Choices)shading.Add(choice.Label,choice.Detail,"Shading"+choice.Mode);
  shading.Selected=Array.FindIndex(ViewportDisplayModes.Choices,v=>v.Mode==project.ViewportMode);shading.SelectionChanged+=i=>{if(!updating)Act(()=>SetViewportMode(ViewportDisplayModes.Choices[i].Mode));};
  shading.VerticalAlignment=VerticalAlignment.Center;shading.Margin=new(0,0,10,0);right.Children.Add(shading);
  renderButton=Tool(IconLabel("\uE714","Render…",Brushes.White),"Render a still or video (F12)",()=>RenderAsync().Forget(this),"Primary");right.Children.Add(renderButton);
  right.Children.Add(Tool(Glyph("\uE765"),"Controls & keybinds (F1)",ShowKeybinds));right.Children.Add(Tool(Glyph("\uE946"),"Replay info and limits (I)",ShowInfo));
  // ---- main: outliner | viewport | properties
  var main=new Grid();Grid.SetRow(main,2);root.Children.Add(main);
  leftColumn=new ColumnDefinition{Width=new GridLength(260),MinWidth=200};rightColumn=new ColumnDefinition{Width=new GridLength(350),MinWidth=290};
  main.ColumnDefinitions.Add(leftColumn);main.ColumnDefinitions.Add(new(){Width=new GridLength(4)});main.ColumnDefinitions.Add(new(){Width=new GridLength(1,GridUnitType.Star)});main.ColumnDefinitions.Add(new(){Width=new GridLength(4)});main.ColumnDefinitions.Add(rightColumn);
  var ls=new GridSplitter{HorizontalAlignment=HorizontalAlignment.Stretch,ResizeBehavior=GridResizeBehavior.PreviousAndNext,Background=Res("Divider",10,10,10),Focusable=false};Grid.SetColumn(ls,1);main.Children.Add(ls);var rs=new GridSplitter{HorizontalAlignment=HorizontalAlignment.Stretch,ResizeBehavior=GridResizeBehavior.PreviousAndNext,Background=Res("Divider",10,10,10),Focusable=false};Grid.SetColumn(rs,3);main.Children.Add(rs);
  // outliner: campaths and the active campath's keys
  var outliner=new DockPanel{Name="Outliner",Background=Res("Panel",28,28,28)};var leftPanel=new Border{Child=outliner};Grid.SetColumn(leftPanel,0);main.Children.Add(leftPanel);
  var campathMenu=new ContextMenu();void MenuEntry(string header,Action action){var m=new MenuItem{Header=header};m.Click+=(s,e)=>Act(action);campathMenu.Items.Add(m);}
  MenuEntry("New campath",()=>editor.NewShot());MenuEntry("Duplicate",()=>editor.Duplicate());MenuEntry("Rename…",RenameCampath);MenuEntry("Delete",()=>editor.DeleteActive());
  Button? more=null;more=StudioChrome.Icon("\uE712","Campath options",()=>{campathMenu.PlacementTarget=more;campathMenu.Placement=PlacementMode.Bottom;campathMenu.IsOpen=true;});
  var campathHead=StudioChrome.Header("Campaths",StudioChrome.Icon("\uE710","New campath",()=>Act(()=>editor.NewShot()),"NewCampath"),more);DockPanel.SetDock(campathHead,Dock.Top);outliner.Children.Add(campathHead);
  campaths.Margin=new(0,2,0,4);DockPanel.SetDock(campaths,Dock.Top);outliner.Children.Add(campaths);
  var objectHead=StudioChrome.Header("Scene objects",StudioChrome.Icon("\uE710","Add scene object",()=>properties.Select("scene"),"SceneObjectAdd"));DockPanel.SetDock(objectHead,Dock.Top);outliner.Children.Add(objectHead);DockPanel.SetDock(objectList,Dock.Top);outliner.Children.Add(objectList);
  var keysHead=StudioChrome.Header("Keys",StudioChrome.Icon("\uE76B","Previous key ("+G(KeyAction.PreviousKey)+")",()=>Act(()=>JumpKey(-1))),StudioChrome.Icon("\uE76C","Next key ("+G(KeyAction.NextKey)+")",()=>Act(()=>JumpKey(1))),StudioChrome.Icon("\uE74D","Delete key ("+G(KeyAction.DeleteKey)+")",()=>Act(DeleteKey)));DockPanel.SetDock(keysHead,Dock.Top);outliner.Children.Add(keysHead);
  var keyPanel=new StackPanel{Margin=new(8,6,8,8)};
  var addButton=Tool(IconLabel("\uE710","Add key at playhead",Brushes.White),"Add or update a key at the playhead ("+G(KeyAction.AddKey)+"); playback keeps running",AddKey,"Primary");addButton.HorizontalAlignment=HorizontalAlignment.Stretch;addButton.Margin=new(0,0,0,6);keyPanel.Children.Add(addButton);
  interp.ItemsSource=new[]{"Smooth (spline)","Linear","Ease in / out"};interp.Focusable=false;interp.Margin=new(0);interp.SelectionChanged+=(s,e)=>{if(!updating&&interp.SelectedIndex>=0)Act(()=>editor.SetInterpolation(interp.SelectedIndex switch{1=>CameraInterpolation.Linear,2=>CameraInterpolation.EaseInOut,_=>CameraInterpolation.Spline}));};
  var interpRow=new DockPanel{Margin=new(0,0,0,6)};var interpLabel=new TextBlock{Text="Motion",Foreground=muted,Width=52,VerticalAlignment=VerticalAlignment.Center};interpRow.Children.Add(interpLabel);interpRow.Children.Add(interp);keyPanel.Children.Add(interpRow);
  keyHeader.FontSize=11;keyHeader.Foreground=muted;keyHeader.Margin=new(0,2,0,2);keyPanel.Children.Add(keyHeader);keyPanel.Children.Add(keyRows);
  outliner.Children.Add(new ScrollViewer{Content=keyPanel,VerticalScrollBarVisibility=ScrollBarVisibility.Auto,HorizontalScrollBarVisibility=ScrollBarVisibility.Disabled});
  viewportHost=new Grid{Background=new SolidColorBrush(Color.FromRgb(8,8,8)),ClipToBounds=true};Grid.SetColumn(viewportHost,2);main.Children.Add(viewportHost);
  viewport=new Grid{HorizontalAlignment=HorizontalAlignment.Center,VerticalAlignment=VerticalAlignment.Center,ClipToBounds=true};viewportHost.Children.Add(viewport);
  gpu=new GpuReplayViewport(scene,authoredCamera:tab==0);gpu.UseMinimalChrome();gpu.Failed+=error=>{GpuFailure=error;status.Text="GPU preview stopped: "+error.Message;status.ToolTip=error.ToString();};viewport.Children.Add(gpu);gpu.ViewportTraceProgress+=OnViewportTraceProgress;gpu.ViewportTraceFailed+=error=>{traceBadge.Visibility=Visibility.Collapsed;status.Text="Rendered view stopped: "+error.Message;};
  meterTimer.Tick+=(s,e)=>composition.ShowMeteredExposure(RenderSettings.Composition.AutoExposure?gpu.LiveAutoExposureEv:null);meterTimer.Start();
  lookPreview=new LookPreviewController(gpu,()=>!playing&&!rendering&&!looking&&!flyMode&&!flying,(m,b)=>{});composition.SettingsChanged+=OnCompositionChanged;sceneEnvironment.SettingsChanged+=OnSceneEnvironmentChanged;
  string? PresetName(string title,string value)=>Prompt(title,"Preset name",value,title.StartsWith("Rename",StringComparison.Ordinal)?"Rename":"Save");bool PresetSure(string message)=>NativePlacement.Offscreen||MessageBox.Show(this,message,"VALORANT Movie Maker",MessageBoxButton.OKCancel,MessageBoxImage.Question)==MessageBoxResult.OK;
  composition.PresetPrompt=PresetName;composition.PresetConfirm=PresetSure;sceneEnvironment.PresetPrompt=PresetName;sceneEnvironment.PresetConfirm=PresetSure;composition.Message+=Note;sceneEnvironment.Message+=Note;composition.FocusAidChanged+=OnFocusAidChanged;
  tags.IsHitTestVisible=false;viewport.Children.Add(tags);crosshair.IsHitTestVisible=false;viewport.Children.Add(crosshair);
  modeChip.FontWeight=FontWeights.SemiBold;modeChip.FontSize=11;modeChip.Foreground=Brushes.White;viewportTip.FontSize=11;viewportTip.Foreground=new SolidColorBrush(Color.FromArgb(220,220,220,220));viewportTip.Margin=new(10,0,0,0);
  hint=new Border{Background=new SolidColorBrush(Color.FromArgb(150,0,0,0)),CornerRadius=new(3),Padding=new(8,4,8,4),Margin=new(8),HorizontalAlignment=HorizontalAlignment.Left,VerticalAlignment=VerticalAlignment.Top,IsHitTestVisible=false,Child=new StackPanel{Orientation=Orientation.Horizontal,Children={modeChip,viewportTip}}};viewport.Children.Add(hint);
  traceChip.Foreground=Brushes.White;traceChip.FontSize=11;traceBadge=new Border{Background=new SolidColorBrush(Color.FromArgb(150,0,0,0)),CornerRadius=new(3),Padding=new(8,4,8,4),Margin=new(8),HorizontalAlignment=HorizontalAlignment.Right,VerticalAlignment=VerticalAlignment.Top,IsHitTestVisible=false,Child=traceChip,Visibility=Visibility.Collapsed};viewport.Children.Add(traceBadge);
  povBanner.Foreground=Brushes.White;povBanner.FontSize=13;povBanner.TextWrapping=TextWrapping.Wrap;povBanner.TextAlignment=TextAlignment.Center;
  banner=new Border{Background=new SolidColorBrush(Color.FromArgb(185,10,10,10)),CornerRadius=new(4),Padding=new(16,10,16,10),HorizontalAlignment=HorizontalAlignment.Center,VerticalAlignment=VerticalAlignment.Center,MaxWidth=560,IsHitTestVisible=false,Child=povBanner,Visibility=Visibility.Collapsed};viewport.Children.Add(banner);
  toastText.Foreground=Brushes.White;toastText.FontSize=15;toastText.FontWeight=FontWeights.SemiBold;
  toast=new Border{Background=new SolidColorBrush(Color.FromArgb(200,14,112,224)),CornerRadius=new(4),Padding=new(14,7,14,7),Margin=new(0,0,0,24),HorizontalAlignment=HorizontalAlignment.Center,VerticalAlignment=VerticalAlignment.Bottom,IsHitTestVisible=false,Child=toastText,Opacity=0};viewport.Children.Add(toast);
  viewport.Children.Add(progressOverlay);progressOverlay.CancelRequested+=()=>{renderCts?.Cancel();gpu.CancelTrace();};progressOverlay.OpenFolderRequested+=()=>OpenFolder(LastRenderPath);
  viewportHost.SizeChanged+=(s,e)=>{var w=e.NewSize.Width;var h=e.NewSize.Height;var vw=Math.Max(16,Math.Min(w,h*16/9d));viewport.Width=vw;viewport.Height=vw*9/16;Refresh();};
  // properties: Camera | Scene | Look | Overlays
  var rightPanel=new Border{Child=properties};Grid.SetColumn(rightPanel,4);main.Children.Add(rightPanel);
  var cameraPage=new StackPanel{Name="CameraPage"};cameraPageRoot=cameraPage;
  string Cm(double v)=>(v/100).ToString("0.0",System.Globalization.CultureInfo.InvariantCulture);
  var transform=Props.Section(cameraPage,"Transform",true,"CameraTransformSection",()=>{var p=Current?.Camera??freePose;return $"{Cm(p.X)}, {Cm(p.Y)}, {Cm(p.Z)} m · yaw {p.Yaw:0}°";});
  var poseGrid=new Grid{Margin=new(0,0,0,2)};poseGrid.ColumnDefinitions.Add(new(){Width=new GridLength(Props.LabelWidth)});for(var c=0;c<3;c++)poseGrid.ColumnDefinitions.Add(new());poseGrid.RowDefinitions.Add(new());poseGrid.RowDefinitions.Add(new(){Height=new GridLength(4)});poseGrid.RowDefinitions.Add(new());
  string[] axis=["X","Y","Z","Pitch","Yaw","Roll (tilt)"];
  for(var i=0;i<6;i++){var r=i<3?0:2;if(i%3==0){var label=new TextBlock{Text=i==0?"Location":"Rotation",Foreground=muted,FontSize=11.5,VerticalAlignment=VerticalAlignment.Center,TextAlignment=TextAlignment.Right,Margin=new(0,0,8,0)};Grid.SetRow(label,r);poseGrid.Children.Add(label);}var f=new TextBox{ToolTip=axis[i]+(i<3?" (cm)":" (degrees)")+" · Enter applies, Esc reverts",Margin=new(0,0,i%3==2?0:3,0),FontSize=11.5};Grid.SetRow(f,r);Grid.SetColumn(f,1+i%3);poseGrid.Children.Add(f);poseFields[i]=f;f.KeyDown+=(s,e)=>{if(e.Key==Key.Enter){CommitPose();Keyboard.ClearFocus();UpdateReadouts();e.Handled=true;}else if(e.Key==Key.Escape){Keyboard.ClearFocus();UpdateReadouts();e.Handled=true;}};}
  poseGrid.SetValue(Props.SearchLabelProperty,"Location and rotation");transform.Children.Add(poseGrid);
  var lensBody=Props.Section(cameraPage,"Lens",true,"CameraLensSection",()=>{var p=Current?.Camera??freePose;return $"{p.Fov:0.#}° · {18/Math.Tan(Math.Max(1,p.Fov)*Math.PI/360):0} mm";});Props.Row(lensBody,"Field of view",lens,"Horizontal field of view (mouse wheel in the viewport)");lens.ValueChanged+=v=>{if(!updating)Act(()=>SetLens(v));};lensLabel.Foreground=muted;lensLabel.FontSize=10.5;lensLabel.Margin=new(Props.LabelWidth,0,0,4);lensBody.Children.Add(lensLabel);
  var navigation=Props.Section(cameraPage,"Navigation",true,"CameraNavigationSection",()=>$"{Keybinds.FlySpeedCmS:0} cm/s"+(followPath?" · following campath":""));
  flySpeed.ValueChanged+=(s,e)=>{if(updating)return;Keybinds.FlySpeedCmS=Math.Exp(e.NewValue);SyncSpeedText();};flySpeed.Focusable=false;Props.Row(navigation,"Fly speed",flySpeed);flySpeedText.Foreground=muted;flySpeedText.FontSize=10.5;flySpeedText.Margin=new(Props.LabelWidth,0,0,4);navigation.Children.Add(flySpeedText);
  followButton=Tool("Follow campath: off","On: the camera shows the campath at the playhead instead of your free camera ("+G(KeyAction.ResetToPath)+" turns it on, "+G(KeyAction.Stop)+" or flying turns it off)",()=>SetFollow(!followPath),null);followButton.Margin=new(Props.LabelWidth,2,0,4);navigation.Children.Add(followButton);
  properties.Add("camera","\uE722","Camera",cameraPage);properties.Add("scene","\uE706","Scene",sceneEnvironment);properties.Add("look","\uE790","Look",composition);
  var overlaysPage=new StackPanel{Name="OverlaysPage"};var overlayBody=Props.Section(overlaysPage,"Viewport overlays",true,"OverlaysSection",()=>string.Join(" · ",new[]{(showCampaths,"campaths"),(showTags,"tags"),(showCrosshair,"crosshair")}.Where(o=>o.Item1.IsChecked==true).Select(o=>o.Item2).DefaultIfEmpty("none")));
  foreach(var box in new[]{showCampaths,showTags,showCrosshair}){box.Focusable=false;box.Margin=new(10,4,0,2);overlayBody.Children.Add(box);if(box==showTags)overlayBody.Children.Add(new TextBlock{Text="Bodies follow recorded positions and equipment; body animation and attachments are inferred.",TextWrapping=TextWrapping.Wrap,Foreground=muted,FontSize=10.5,Margin=new(31,0,8,4)});if(box==showCrosshair)overlayBody.Children.Add(new TextBlock{Text="VALORANT's default crosshair; the player's own settings are not in the replay.",TextWrapping=TextWrapping.Wrap,Foreground=muted,FontSize=10.5,Margin=new(31,0,8,4)});}
  properties.Add("overlays","\uE890","Overlays",overlaysPage);
  showTags.Checked+=(s,e)=>Refresh();showTags.Unchecked+=(s,e)=>Refresh();showCrosshair.Checked+=(s,e)=>{if(updating)return;this.project.Crosshair.Enabled=true;dirty=true;Refresh();};showCrosshair.Unchecked+=(s,e)=>{if(updating)return;this.project.Crosshair.Enabled=false;dirty=true;Refresh();};
  showCampaths.Checked+=(s,e)=>{gpu.ShowCampaths=true;Refresh();};showCampaths.Unchecked+=(s,e)=>{gpu.ShowCampaths=false;Refresh();};
  // ---- timeline (fixed below the viewport; fills its height)
  var tsplit=new GridSplitter{HorizontalAlignment=HorizontalAlignment.Stretch,VerticalAlignment=VerticalAlignment.Stretch,ResizeDirection=GridResizeDirection.Rows,ResizeBehavior=GridResizeBehavior.PreviousAndNext,Background=Res("Divider",10,10,10),Focusable=false};Grid.SetRow(tsplit,3);root.Children.Add(tsplit);
  var tpanel=new DockPanel{Name="TimelinePanel",Background=Res("Panel",28,28,28)};var bottomPanel=new Border{Child=tpanel};Grid.SetRow(bottomPanel,4);root.Children.Add(bottomPanel);
  var transport=new DockPanel{Background=Res("PanelHeader",38,38,38),LastChildFill=false};var tb=new Border{Child=transport,Padding=new(6,3,6,3),BorderBrush=Res("Divider",10,10,10),BorderThickness=new(0,0,0,1)};DockPanel.SetDock(tb,Dock.Top);tpanel.Children.Add(tb);
  var tl=new StackPanel{Orientation=Orientation.Horizontal};DockPanel.SetDock(tl,Dock.Left);transport.Children.Add(tl);
  tl.Children.Add(Tool(Glyph("\uE892"),"Round start",()=>SeekTo(match.RoundAt(time)?.StartMs??0)));tl.Children.Add(Tool(Glyph("\uE76B"),"Previous key ("+G(KeyAction.PreviousKey)+")",()=>JumpKey(-1)));
  playButton=Tool(playGlyph,"Play / pause ("+G(KeyAction.PlayPause)+"; Space in the Player camera)",TogglePlay);playButton.Foreground=Res("Play",76,194,90);tl.Children.Add(playButton);
  tl.Children.Add(Tool(Glyph("\uE76C"),"Next key ("+G(KeyAction.NextKey)+")",()=>JumpKey(1)));tl.Children.Add(Tool(Glyph("\uE893"),"Round end",()=>SeekTo(match.RoundAt(time)?.EndMs??match.DurationMs)));
  timeField.Margin=new(10,0,4,0);timeField.ToolTip="Replay time (m:ss.fff or seconds); Enter jumps, Esc reverts";timeField.KeyDown+=(s,e)=>{if(e.Key==Key.Enter){if(ParseTime(timeField.Text) is long t)Act(()=>SeekTo(t));else status.Text="Type a time like 7:42.5 or 462.5.";Keyboard.ClearFocus();UpdateReadouts();e.Handled=true;}else if(e.Key==Key.Escape){Keyboard.ClearFocus();UpdateReadouts();e.Handled=true;}};tl.Children.Add(timeField);
  roundLabel.Foreground=muted;roundLabel.VerticalAlignment=VerticalAlignment.Center;roundLabel.Margin=new(4,0,12,0);tl.Children.Add(roundLabel);
  double[] speeds=[.25,.5,1,2,4];speedButtons=new Button[speeds.Length];for(var i=0;i<speeds.Length;i++){var v=speeds[i];speedButtons[i]=Tool(v<1?$"{v:0.##}x":$"{v:0}x","Playback speed",()=>SetSpeed(v));speedButtons[i].MinWidth=34;tl.Children.Add(speedButtons[i]);}
  var tr=new StackPanel{Orientation=Orientation.Horizontal};DockPanel.SetDock(tr,Dock.Right);transport.Children.Add(tr);
  var tracks=Tool("Tracks ▾","Choose which timeline details to show",()=>{},null);var trackMenu=new ContextMenu();
  void TrackToggle(string label,Func<bool> get,Action<bool> set){var item=new MenuItem{Header=label,IsCheckable=true};item.Click+=(s,e)=>Act(()=>set(item.IsChecked));trackMenu.Opened+=(s,e)=>item.IsChecked=get();trackMenu.Items.Add(item);}
  TrackToggle("All player rows",()=>seq.PlayersExpanded,v=>seq.PlayersExpanded=v);TrackToggle("POV coverage",()=>seq.CoverageVisible,v=>seq.CoverageVisible=v);TrackToggle("Match events",()=>seq.AllKillsVisible,v=>seq.AllKillsVisible=v);
  tracks.Click+=(s,e)=>{trackMenu.PlacementTarget=tracks;trackMenu.Placement=PlacementMode.Bottom;trackMenu.IsOpen=true;};tr.Children.Add(tracks);Button? workMenu=null;workMenu=Tool("Work area ▾","Render range: drag the bar on the ruler, or use these commands",()=>{var m=new ContextMenu();void Add(string label,Action action){var item=new MenuItem{Header=label};item.Click+=(s,e)=>Act(action);m.Items.Add(item);}Add("Start at playhead  "+G(KeyAction.SetWorkAreaStart),()=>seq.SetWorkAreaStart(time));Add("End at playhead  "+G(KeyAction.SetWorkAreaEnd),()=>seq.SetWorkAreaEnd(time));Add("Fit work area",()=>seq.Fit(seq.WorkArea.StartMs,seq.WorkArea.EndMs));if(editor.Active.Keys.Count>=2)Add("Use active campath range",()=>seq.SetWorkArea(new(editor.Active.Keys[0].TimeMs,editor.Active.Keys[^1].TimeMs),true));Add("Use this round",()=>{if(match.RoundAt(time) is { } r)seq.SetWorkArea(new(r.StartMs,r.EndMs),true);});Add("Whole replay",seq.ResetWorkArea);m.PlacementTarget=workMenu;m.Placement=PlacementMode.Bottom;m.IsOpen=true;},null);tr.Children.Add(workMenu);tr.Children.Add(Tool(IconLabel("\uE740","Fit round"),"Fit the timeline to this round (F)",FitRound));
  strip.Height=40;strip.Margin=new(0,2,0,2);DockPanel.SetDock(strip,Dock.Top);tpanel.Children.Add(strip);
  var timelineScroller=new ScrollViewer{Name="TimelineScroller",Content=seq,VerticalScrollBarVisibility=ScrollBarVisibility.Auto,HorizontalScrollBarVisibility=ScrollBarVisibility.Disabled,Focusable=false};tpanel.Children.Add(timelineScroller);
  timelineScroller.SizeChanged+=(s,e)=>seq.MinHeight=Math.Max(0,timelineScroller.ViewportHeight);timelineScroller.ScrollChanged+=(s,e)=>{if(e.ViewportHeightChange!=0)seq.MinHeight=Math.Max(0,timelineScroller.ViewportHeight);};
  // ---- status bar
  var sb=new DockPanel{Background=Res("PanelHeader",38,38,38)};var sbb=new Border{Child=sb,Padding=new(8,3,8,3),BorderBrush=Res("Divider",10,10,10),BorderThickness=new(0,1,0,0)};Grid.SetRow(sbb,5);root.Children.Add(sbb);
  readout.FontSize=11;readout.Foreground=muted;readout.TextTrimming=TextTrimming.CharacterEllipsis;readout.MaxWidth=760;DockPanel.SetDock(readout,Dock.Right);sb.Children.Add(readout);status.FontSize=11.5;status.TextTrimming=TextTrimming.CharacterEllipsis;sb.Children.Add(status);
  sidePanels=[leftPanel,ls,rightPanel,rs,tsplit,bottomPanel];lockable=[menu,toolbarBorder,leftPanel,rightPanel,bottomPanel];outlinerParts=[leftPanel,ls];propertyParts=[rightPanel,rs];
  SyncPanelSizes();
  // ---- timeline data
  seq.SetRange(0,match.DurationMs,true);project.WorkArea??=InitialWorkArea();seq.SetWorkArea(project.WorkArea);gpu.DisplayMode=project.ViewportMode;seq.WorkAreaChanged+=area=>{this.project.WorkArea=area;dirty=true;UpdateReadouts();};seq.SetMatch(TimelineFeed.Rounds(match),TimelineFeed.Players(match),TimelineFeed.Markers(match),player);strip.SetPlayers(TimelineFeed.Players(match),player);
  seq.Scrub+=ms=>Act(()=>SeekTo(ms));seq.KeyClicked+=i=>Act(()=>GoToKey(i));seq.KeyMoved+=(i,ms)=>Act(()=>{editor.MoveKey(i,ms);selectedKeyId=editor.LastKeyId??selectedKeyId;RebuildKeys();Note(editor.LastMessage);});seq.KeyContext+=i=>Act(()=>KeyMenu(i));
  seq.MarkerClicked+=m=>Act(()=>{if(m.Player!=player&&m.OtherPlayer!=player&&m.Player>=0)SelectPlayer(m.Player);SeekTo(Math.Max(0,m.TimeMs-2000));});seq.PlayerSelected+=i=>Act(()=>SelectPlayer(i));strip.PlayerSelected+=i=>Act(()=>SelectPlayer(i));
  editor.Changed+=OnEditorChanged;keybindsChanged=()=>Dispatcher.BeginInvoke(()=>{SyncSpeed();UpdateReadouts();});Keybinds.Changed+=keybindsChanged;
  // ---- scene keys: panels key at the playhead; the timeline shows a Scene keys lane per animated property
  var keyBinding=new SceneKeyBinding(sceneKeys,()=>time,t=>Act(()=>SeekTo(t)));composition.Keys.Bind(keyBinding);sceneEnvironment.Keys.Bind(keyBinding);composition.Keys.Failed+=m=>status.Text=m;sceneEnvironment.Keys.Failed+=m=>status.Text=m;
  objectPanel=new(keyBinding,ShownPose,match,scene,objectList);sceneEnvironment.Children.Insert(1,objectPanel);objectPanel.Message+=Note;objectPanel.Changed+=()=>{OnCompositionChanged(objectPanel,EventArgs.Empty);objectGizmo?.InvalidateVisual();};objectPanel.SelectionChanged+=()=>{properties.Select("scene");objectGizmo?.InvalidateVisual();};objectGizmo=new(objectPanel,()=>Current);viewport.Children.Add(objectGizmo);
  foreach(var rows in new[]{composition.Keys,sceneEnvironment.Keys}){rows.GestureStarted+=()=>dirtyBeforeDrag=dirty;rows.GestureCancelled+=()=>{dirty=dirtyBeforeDrag;status.Text="Drag cancelled: nothing changed.";UpdateReadouts();};}
  seq.DragStarted+=()=>dirtyBeforeDrag=dirty;seq.DragCancelled+=()=>{dirty=dirtyBeforeDrag;status.Text="Drag cancelled: nothing changed.";UpdateReadouts();};
  sceneKeys.Changed+=OnSceneKeysChanged;seq.SceneKeyClicked+=t=>Act(()=>SeekTo(t));seq.SceneKeyMoved+=(id,from,to)=>Act(()=>{sceneKeys.Move(id,from,to);Note(sceneKeys.LastMessage);});seq.SceneKeyContext+=(id,t)=>Act(()=>SceneKeyMenu(id,t));seq.ScenePropertyClicked+=id=>Act(()=>ShowSceneProperty(id));
  loadingKeys=true;try{OnSceneKeysChanged();}finally{loadingKeys=false;}
  // ---- input
  PreviewKeyDown+=OnKeyDown;PreviewKeyUp+=(s,e)=>{if(held.Remove(Keybinds.RealKey(e)))e.Handled=true;};PreviewMouseDown+=OnMouseButton;
  var surface=gpu.RenderSurface;
  surface.PreviewMouseDown+=(s,e)=>LeaveFields();
  surface.MouseRightButtonDown+=(s,e)=>{if(rendering)return;if(flyMode){e.Handled=true;return;}if(tab==1)Act(TakeOverFromPlayer);BeginLook(surface,e.GetPosition(surface),false);e.Handled=true;};
  surface.MouseRightButtonUp+=(s,e)=>{if(looking&&!flyMode){EndLook();e.Handled=true;}};surface.LostMouseCapture+=(s,e)=>{if(looking)EndLook();};surface.MouseMove+=(s,e)=>{if(looking)ProcessLook(e.GetPosition(surface),e.RightButton==MouseButtonState.Pressed);};
  surface.MouseWheel+=(s,e)=>{if(tab!=0||rendering)return;Act(()=>{var p=ShownPose();MoveFree(p with{Fov=Math.Clamp(p.Fov-e.Delta/120d*2,10,150)});});e.Handled=true;};
  Deactivated+=(s,e)=>{EndLook();StopFly();};Closing+=OnClosing;Closed+=(s,e)=>{lookPreview?.Dispose();StopPlayback();StopFly();audioPreview.Dispose();Keybinds.Changed-=keybindsChanged;editor.Changed-=OnEditorChanged;composition.SettingsChanged-=OnCompositionChanged;sceneEnvironment.SettingsChanged-=OnSceneEnvironmentChanged;sceneKeys.Changed-=OnSceneKeysChanged;RenderSettings.SceneKeys=SceneKeyAnimation.Empty;RenderSettings.Composition=RenderSettings.Composition with{Objects=[]};viewportTraceTimer.Stop();meterTimer.Stop();infoWindow?.Close();gpu.Stop();};
  if(Keybinds.LoadWarning is { } warning)status.Text=warning;if(LookPresets.LastNewProjectNote is { } presetNote){status.Text=presetNote;LookPresets.LastNewProjectNote=null;}
  SyncSpeed();RebuildCampaths();SetTabCore(tab);FitRound();
 }
 CinematicShotEditor NewEditor()=>new(project.Shots,ReplayClip.ExpectedReplaySha256,match.DurationMs,t=>clip.SeekWorld(match,t) with{MotionEvidence="authored campath camera over the recorded world (no player weapon layer)"});
 // Applies a project's saved state (used at start and when another project is opened in this window).
 void ApplyProject(CineProject p,bool rebuild)
 {
  player=p.SelectedPlayer>=0&&p.SelectedPlayer<match.Players.Count?p.SelectedPlayer:match.RecordingPlayer;tab=p.ActiveTab==CineProject.TabPlayer?1:0;
  time=Math.Clamp(p.PlayheadMs>0?p.PlayheadMs:460000,0,match.DurationMs);freePose=match.PovCameraOrLastValid(match.RecordingPlayer,time,p.ShotCameraFov).Pose;followPath=false;pathPlayback=false;selectedKeyId=null;
  RenderSettings.Quality=Math.Clamp(p.Render.Quality,0,RenderSettings.Qualities.Length-1);RenderSettings.Size=NativePlacement.Offscreen?0:Math.Clamp(p.Render.Size,0,RenderSettings.Sizes.Length-1);RenderSettings.Rate=Math.Clamp(p.Render.Rate,0,RenderSettings.Rates.Length-1);
  RenderSettings.CustomFrameRate=p.Render.FrameRate;RenderSettings.Video=p.Render.Video;audioPreview.SetTrack(p.Audio);
  RenderSettings.RestoreComposition(null);RenderSettings.Look=Math.Clamp(p.Render.Look,0,RenderSettings.Looks.Length-1);RenderSettings.Focus=Math.Clamp(p.Render.Focus,0,RenderSettings.Focuses.Length-1);if(!NativePlacement.Offscreen)RenderSettings.OutputFolder=string.IsNullOrWhiteSpace(p.Render.OutputFolder)?RenderSettings.DefaultOutputFolder:p.Render.OutputFolder;cinematicReturn=null;
  if(CompositionState.Read(p.Composition) is { } savedLook)RenderSettings.RestoreComposition(savedLook);
  RenderSettings.Composition=RenderSettings.Composition with{Objects=SceneObjects.Copy(p.SceneObjects)};
  loadingKeys=true;try{sceneKeys.MaxTimeMs=match.DurationMs;sceneKeys.Load(p.SceneKeys);RenderSettings.SceneKeys=sceneKeys.Animation;}finally{loadingKeys=false;}undoOrder.Clear();redoOrder.Clear();seenSceneEdits=sceneKeys.Edits;
  composition.Refresh();sceneEnvironment.RestoreProjectSettings();
  objectPanel?.ProjectChanged();
  updating=true;try{showCrosshair.IsChecked=p.Crosshair.Enabled;}finally{updating=false;}
  if(p.ActiveShotId is { } id&&editor.Shots.Any(s=>s.Id==id))editor.Select(id);
  if(!rebuild)return;
  p.WorkArea??=InitialWorkArea();seq.SetWorkArea(p.WorkArea);SetViewportMode(p.ViewportMode);seq.SelectedPlayer=player;strip.SetPlayers(TimelineFeed.Players(match),player);RebuildCampaths();SetTabCore(tab);FitRound();dirty=false;UpdateReadouts();
 }
 void Act(Action action){if(rendering){status.Text="Rendering… Esc or Cancel render stops it.";return;}try{action();}catch(Exception error){status.Text=error.Message;status.ToolTip=error.ToString();}}
 void Note(string text){if(!string.IsNullOrEmpty(text))status.Text=text;}
 internal void ReportError(string text){status.Text=text;status.ToolTip=text;}
 void Toast(string text)
 {
  toastText.Text=text;var fade=new DoubleAnimationUsingKeyFrames();fade.KeyFrames.Add(new LinearDoubleKeyFrame(1,KeyTime.FromTimeSpan(TimeSpan.FromMilliseconds(80))));fade.KeyFrames.Add(new LinearDoubleKeyFrame(1,KeyTime.FromTimeSpan(TimeSpan.FromMilliseconds(1100))));fade.KeyFrames.Add(new LinearDoubleKeyFrame(0,KeyTime.FromTimeSpan(TimeSpan.FromMilliseconds(1500))));
  toast.BeginAnimation(OpacityProperty,fade);
 }
 // ---- time, frames and camera
 CameraPose ShotPose(long t)=>followPath&&editor.PathPose(t) is { } p?p:freePose;
 CameraPose ShownPose()=>tab==0?ShotPose(time):Current?.Camera??freePose;
 ReplayFrame FrameAt(long t)=>tab==1?GeneralPovWeapon.ForPresentation(clip.SeekPov(match,player,t,project.PlayerCameraFov)):clip.SeekWorld(match,t) with{Camera=ShotPose(t)};
 internal void SeekTo(long t){if(rendering)return;t=Math.Clamp(t,0,match.DurationMs);if(playing){playFrom=t;clock.Restart();}SetTime(t);}
 void SetTime(long t){time=Math.Clamp(t,0,match.DurationMs);Refresh();}
 internal void Refresh()
 {
  if(rendering)return;
  try{Current=FrameAt(time);gpu.SetCampaths(editor.Shots,editor.Active.Id,SelectedKeyIndex);gpu.SetReplayFrame(Current);}catch(Exception error){status.Text=error.Message;return;}
  var f=Current;var ow=viewport.ActualWidth;var oh=viewport.ActualHeight;
  crosshair.Visibility=tab==1&&showCrosshair.IsChecked==true&&f.Pov!=PovKind.None?Visibility.Visible:Visibility.Collapsed;
  if(tab==0&&showTags.IsChecked==true&&ow>0){tags.Visibility=Visibility.Visible;tags.Update(f.Camera,ow,oh,match.Tags(time));}else if(tags.Visibility==Visibility.Visible){tags.Visibility=Visibility.Collapsed;tags.Clear();}
  var noPov=tab==1&&f.Pov==PovKind.None;banner.Visibility=noPov?Visibility.Visible:Visibility.Collapsed;
  if(noPov)povBanner.Text=$"No recorded POV for {match.Players[player].Label} at {Clock(time)} (dead, between rounds or no movement samples). The view holds their last recorded camera.";
  if(!sceneKeys.Animation.IsEmpty){composition.Refresh();sceneEnvironment.Refresh();}objectPanel?.Refresh();objectGizmo?.InvalidateVisual();
  seq.Playhead=time;audioPreview.Update(playing&&!rendering,time,speed);UpdateReadouts();lookPreview?.Request(f);UpdateViewportTrace();
 }
 void OnCompositionChanged(object? sender,EventArgs args)
 {if(rendering)return;dirty=true;composition.Refresh();sceneEnvironment.Refresh();seq.SetSceneKeys(SceneLanes());UpdateReadouts();gpu.Invalidate();if(Current is { } frame)lookPreview?.Request(frame,true);UpdateViewportTrace(true);}
 void OnSceneEnvironmentChanged(object? sender,EventArgs args)
 {if(rendering)return;dirty=true;lookPreview?.Cancel();composition.Refresh();seq.SetSceneKeys(SceneLanes());gpu.Invalidate();UpdateReadouts();UpdateViewportTrace(true);status.Text=sceneEnvironment.SelectedElement switch{0=>"Sun updated.",1=>"Fog updated.",_=>"Air updated (shafts and dust show in Rendered view and traced renders)."}+" Save the project to keep it.";}
 void OnSceneKeysChanged()
 {
  RenderSettings.SceneKeys=sceneKeys.Animation;objectPanel?.Refresh();objectGizmo?.InvalidateVisual();if(sceneKeys.Edits!=seenSceneEdits){if(sceneKeys.Edits>seenSceneEdits)NoteUndoable(1);else WithdrawUndoable();seenSceneEdits=sceneKeys.Edits;}
  composition.Refresh();sceneEnvironment.Refresh();seq.SetSceneKeys(SceneLanes());if(rendering)return;
  if(!loadingKeys){dirty=true;if(sceneKeys.LastMessage.Length>0)status.Text=sceneKeys.LastMessage;}lookPreview?.Cancel();gpu.Invalidate();UpdateViewportTrace(true);UpdateReadouts();
 }
 IReadOnlyList<SceneLane> SceneLanes()=>[..sceneKeys.Tracks.Select(t=>{var c=SceneKeyCatalog.Get(t.Property);return new SceneLane(c.Id,c.Label,[..t.Keys.Select(k=>new SceneLaneKey(k.TimeMs,k.Ease,SceneKeyRows.Format(c,k.Value)))],!SceneKeyCatalog.GateOpen(RenderSettings.Composition,c));})];
 void NoteUndoable(int source){orderBefore=([..undoOrder],[..redoOrder]);undoOrder.Add(source);if(undoOrder.Count>UndoOrderLimit)undoOrder.RemoveAt(0);redoOrder.Clear();}
 // A cancelled scene-key drag took its step back (SceneKeyEditor.CancelGesture): the combined order returns to how it was before it.
 void WithdrawUndoable(){if(orderBefore is not { } o)return;orderBefore=null;undoOrder.Clear();undoOrder.AddRange(o.Undo);redoOrder.Clear();redoOrder.AddRange(o.Redo);}
 internal (int Undo,int Redo) UndoOrderForChecks=>(undoOrder.Count,redoOrder.Count);
 const int UndoOrderLimit=400;
 internal void UndoAny()
 {
  if(rendering)return;
  // Each history keeps its own last 100 steps: an entry whose step that history has since dropped is skipped, so Undo goes straight on
  // to the other history instead of answering "Nothing to undo".
  while(undoOrder.Count>0&&!(undoOrder[^1]==1?sceneKeys.CanUndo:editor.CanUndo))undoOrder.RemoveAt(undoOrder.Count-1);
  if(undoOrder.Count==0){if(!editor.CanUndo&&sceneKeys.CanUndo){sceneKeys.Undo();Note(sceneKeys.LastMessage);}else{editor.Undo();Note(editor.LastMessage);}return;}var source=undoOrder[^1];undoOrder.RemoveAt(undoOrder.Count-1);redoOrder.Add(source);
  if(source==1){sceneKeys.Undo();Note(sceneKeys.LastMessage);}else{editor.Undo();Note(editor.LastMessage);}
 }
 internal void RedoAny()
 {
  if(rendering)return;if(redoOrder.Count==0){if(editor.CanRedo){editor.Redo();Note(editor.LastMessage);}else if(sceneKeys.CanRedo){sceneKeys.Redo();Note(sceneKeys.LastMessage);}else status.Text="Nothing to redo.";return;}
  var source=redoOrder[^1];redoOrder.RemoveAt(redoOrder.Count-1);undoOrder.Add(source);if(source==1){sceneKeys.Redo();Note(sceneKeys.LastMessage);}else{editor.Redo();Note(editor.LastMessage);}
 }
 // Ctrl+K (rebindable): key every animated property at the playhead with the value shown.
 internal void KeyAllScene(){if(rendering)return;if(!sceneEnvironment.Keys.KeyAll())status.Text="Nothing is animated yet: click ◇ beside a Scene or Look property to animate it.";}
 void SceneKeyMenu(string? id,long t)
 {
  var menu=new ContextMenu{PlacementTarget=seq};void M(string header,Action action,bool enabled=true,ItemsControl? parent=null){var m=new MenuItem{Header=header,IsEnabled=enabled};m.Click+=(s,e)=>Act(()=>{action();Note(sceneKeys.LastMessage);});(parent??menu).Items.Add(m);}
  var label=id is null?"every property":SceneKeyCatalog.Get(id).Label;
  M($"Go to {Clock(t)}",()=>SeekTo(t));M(id is null?$"Delete the keys at {Clock(t)}":$"Delete this {label} key",()=>{if(id is null)sceneKeys.DeleteKeysAt(t);else sceneKeys.DeleteKey(id,t);});
  var ease=new MenuItem{Header=id is null?"Ease of the keys here":"Ease of this key"};foreach(var name in SceneKeyEase.All){var n=name;M(SceneKeyEase.Label(n),()=>sceneKeys.SetEase(id,t,n),true,ease);}menu.Items.Add(ease);
  menu.Items.Add(new Separator());if(id is not null){M($"Show {label} in Properties",()=>ShowSceneProperty(id));M($"Stop animating {label}",()=>sceneKeys.RemoveTrack(id));}
  M("Key animated properties at the playhead",KeyAllScene);menu.IsOpen=true;
 }
 // Opens the property's page and section and scrolls its row into view.
 internal void ShowSceneProperty(string id)
 {
  if(ObjectKeyCatalog.Target(id) is { } target){properties.Select("scene");objectPanel?.Select(target);objectPanel?.BringIntoView();return;}
  var look=id.StartsWith("look.",StringComparison.Ordinal)||id.StartsWith("lens.",StringComparison.Ordinal);properties.Select(look?"look":"scene");var toggle=(look?composition.Keys:sceneEnvironment.Keys).ToggleForChecks(id);
  for(DependencyObject? d=toggle;d is not null;d=LogicalTreeHelper.GetParent(d))if(d is Expander e)e.IsExpanded=true;UpdateLayout();toggle.BringIntoView();
 }
 internal LookPreviewController? LookPreview=>lookPreview;
 internal void SetCompositionForChecks(CompositionSettings settings){RenderSettings.Composition=settings;OnCompositionChanged(composition,EventArgs.Empty);}
 // Focus aids are drawn over the live viewport only; renders, exports and previews never include them.
 string? focusAidNote;
 void OnFocusAidChanged(int mode)
 {
  gpu.FocusAid=mode;gpu.Invalidate();
  if(mode>0){focusAidNote=mode switch{1=>"Focus aid: magenta is sharp.",2=>"Blur map: orange is in front of focus, blue behind; brighter is blurrier.",_=>"Zebra stripes mark what is sharp."}+" Viewport only.";status.Text=focusAidNote;}
  else if(focusAidNote is not null&&status.Text==focusAidNote){status.Text="Focus aid off.";focusAidNote=null;}
 }
 void SearchProperties(){if(looking||flyMode||flying)return;if(uiHidden)ToggleUi();if(!propertiesShown){propertiesShown=true;SyncPanelSizes();}properties.FocusSearch();}
 internal void SearchPropertiesForChecks()=>SearchProperties();
 void UpdateReadouts()
 {
  sceneEnvironment.RefreshCamera();
  updating=true;
  try
  {
   if(!timeField.IsKeyboardFocusWithin)timeField.Text=Clock(time);var round=match.RoundAt(time);var roundText=round is null?"before round 1":$"Round {round.Number} of {match.Rounds.Count}";if(roundLabel.Text!=roundText)roundLabel.Text=roundText;
   var pose=Current?.Camera??freePose;double[] v=[pose.X,pose.Y,pose.Z,pose.Pitch,pose.Yaw,pose.Roll];for(var i=0;i<6;i++){if(!poseFields[i].IsKeyboardFocusWithin)poseFields[i].Text=v[i].ToString(i<3?"0.0":"0.00",System.Globalization.CultureInfo.InvariantCulture);poseFields[i].IsReadOnly=tab!=0;}
   lens.SetValue(pose.Fov);lens.IsEnabled=!rendering;var focal=18/Math.Tan(Math.Max(1,pose.Fov)*Math.PI/360);lensLabel.Text=$"Field of view {pose.Fov:0.#}°  ·  {focal:0} mm lens";
   var p=match.Players[player];var kills=match.Kills.Count(k=>k.Killer==player);var deaths=match.Kills.Count(k=>k.Victim==player);var band=match.PovKindAt(player,time);
   var agent=p.AgentNameInferred?$"{p.AgentName} (display name inferred from the codename)":p.AgentName==p.AgentCodename?$"{p.AgentName} (agent codename; display name not resolved in this build)":p.AgentName;
   playerInfo.Text=$"{p.Label}{(p.IsRecordingPlayer?"  ·  recording player":"")}\nAgent: {agent}  ·  Team {p.Team}{(p.TeamInferred?" (inferred)":"")}\nKills {kills}  ·  Deaths {deaths}\nPlayer camera now: {(band switch{PovKind.CameraAndWeapon=>"POV + weapon (validated span)",PovKind.CameraOnly=>GeneralPovWeapon.Supports(match.EquipmentAt(player,time))?"recorded camera + animated weapon":"recorded camera (ability / no supported weapon)",_=>"no recorded POV"})}";
   var f=Current;var camera=tab==1?$"Camera: {f?.MotionEvidence}":followPath?$"Camera: campath {editor.Active.Name} (authored)":"Camera: your free camera (authored)";
   replayInfo.Text=f is null?"":$"{Clock(time)}  ·  {(round is null?"before round 1":$"round {round.Number}")}\n{(tab==1?$"Weapon: {PresentationBindings.EquipmentLabel(f)}{(f.Magazine>=0?$" ({f.Magazine}/{f.Reserve})":"")}":"Shot camera (no player weapon layer)")}\n{camera}\nMap: partial B Site extraction; players outside it have no recovered environment. Body animations and reconstructed POV weapon poses are inferred.";
   var q=RenderSettings.Quality;renderSummary.Text=$"{RenderSettings.Qualities[q].Label} · {RenderSettings.Sizes[RenderSettings.Size].Label}"+(q>0?$" · {RenderSettings.Looks[RenderSettings.Look]} look":"")+$"\n{RenderSettings.Qualities[q].Detail}";
   modeChip.Text=tab==0?"SHOT CAMERA · "+editor.Active.Name.ToUpperInvariant():"PLAYER CAMERA · "+TimelineInk.Agent(p.Label).ToUpperInvariant()+" "+TimelineInk.Tag(p.Label);
   var add=Keybinds.Describe(KeyAction.AddKey);
   viewportTip.Text=tab==0?(flyMode?$"Fly mode · {Keybinds.Describe(KeyAction.ToggleUi)} or Esc to leave":followPath?"Following campath":""):f?.AnimationRule==GeneralPovWeapon.Rule?GeneralPovWeapon.AbilitySelector?.Invoke(f) is not null?"Recorded camera + equipped ability":"Recorded camera + equipped weapon":band switch{PovKind.CameraAndWeapon=>"Recorded view + weapon",PovKind.CameraOnly=>"Recorded camera · ability or weapon pose unavailable",_=>"No recorded POV here"};
   followButton.Content=followPath?"Follow campath: on":"Follow campath: off";
   var glyph=playing?pauseGlyph:playGlyph;if(!ReferenceEquals(playButton.Content,glyph))playButton.Content=glyph;
   var title=$"{(dirty?"* ":"")}{project.Name} — VALORANT Movie Maker";if(title!=lastTitle){Title=title;lastTitle=title;}
   Props.RefreshHeaders(cameraPageRoot);
   readout.Text=$"{Clock(time)} · {(tab==0?editor.Active.Name+" · "+Plural(editor.Active.Keys.Count,"key"):p.Label+" · "+(f is null?"":PresentationBindings.EquipmentLabel(f)))} · speed {speed:0.##}x";
  }
  finally{updating=false;}
 }
 void SetTab(int t){if(rendering||t==tab)return;SetTabCore(t);dirty=true;}
 internal void SelectTab(int t)=>SetTab(t);internal void ToggleUiForChecks()=>ToggleUi();
 // Switching tabs never moves the free camera: it stays where the user left it ("Shot camera from this player's view" copies the POV).
 void SetTabCore(int t)
 {
  if(rendering)return;tab=t;updating=true;try{tabs.Selected=t;}finally{updating=false;}gpu.AuthoredCamera=t==0;project.ActiveTab=t==0?CineProject.TabShot:CineProject.TabPlayer;
  if(t==1){StopFly();if(flyMode)ToggleUi();EndLook();pathPlayback=false;}
  UpdateCoverage();RebuildKeys();Refresh();
 }
 void UpdateCoverage()=>seq.SetCoverage([..match.PovBands(player).Select(b=>new TimelineBand(b.StartMs,b.EndMs,b.Kind))],"POV · "+TimelineInk.Agent(match.Players[player].Label)+" "+TimelineInk.Tag(match.Players[player].Label));
 internal void SelectPlayer(int index)
 {
  if(rendering||index<0||index>=match.Players.Count)return;player=index;project.SelectedPlayer=index;dirty=true;seq.SelectedPlayer=index;strip.SetPlayers(TimelineFeed.Players(match),index);UpdateCoverage();Refresh();
 }
 internal void TakeOverFromPlayer()
 {
  if(rendering)return;var view=tab==1&&Current is { } f?f.Camera:clip.SeekPov(match,player,time,project.PlayerCameraFov).Camera;
  freePose=view with{Fov=Math.Clamp(view.Fov,10,150),Roll=0};followPath=false;pathPlayback=false;cinematicReturn=null;if(tab!=0)SetTabCore(0);else Refresh();dirty=true;
  status.Text="Shot camera starts from "+match.Players[player].Label+"'s recorded view.";
 }
 void MoveFree(CameraPose pose)
 {
  if(tab!=0||rendering)return;if(followPath){followPath=false;pathPlayback=false;cinematicReturn=null;}
  CameraMath.ValidatePose(pose);if(freePose.Fov!=pose.Fov){project.ShotCameraFov=pose.Fov;dirty=true;}freePose=pose;if(!playing)Refresh();
 }
 internal double PlayerCameraFov=>project.PlayerCameraFov;
 internal string[] PropertySectionsForChecks=>properties.Ids;internal void ShowPropertySection(string id)=>properties.Select(id);
 internal PropertiesHost Properties=>properties;internal CompositionPanel Composition=>composition;internal SceneEnvironmentPanel SceneEnvironment=>sceneEnvironment;
 internal void SetLens(double fov)
 {
  if(rendering)return;fov=Math.Clamp(fov,10,150);if(tab==0)MoveFree(ShownPose() with{Fov=fov});else{project.PlayerCameraFov=fov;dirty=true;Refresh();}
 }
 void SetFollow(bool on){if(rendering)return;if(on&&editor.Active.Keys.Count==0){status.Text="This campath has no keys yet: press "+Keybinds.Describe(KeyAction.AddKey)+" to drop one.";return;}if(on&&!followPath)cinematicReturn=freePose;if(!on&&Current is { } f&&tab==0){freePose=f.Camera;cinematicReturn=null;}followPath=on;if(!on)pathPlayback=false;Refresh();}
 void FitRound(){if(match.RoundAt(time) is { } r)seq.Fit(r.StartMs,r.EndMs);else seq.Fit(0,match.Rounds.Count>0?match.Rounds[0].EndMs:match.DurationMs);}
 static long? ParseTime(string text)
 {
  text=text.Trim().TrimEnd('s').Trim();var inv=System.Globalization.CultureInfo.InvariantCulture;
  if(text.Contains(':')){var parts=text.Split(':');if(parts.Length==2&&int.TryParse(parts[0],out var m)&&double.TryParse(parts[1],System.Globalization.NumberStyles.Float,inv,out var s))return(long)Math.Round((m*60+s)*1000);return null;}
  return double.TryParse(text,System.Globalization.NumberStyles.Float,inv,out var sec)?(long)Math.Round(sec*1000):null;
 }
 // A click on the viewport (or a mouse binding) applies a pose field the user edited, then gives the keyboard back to the camera.
 void LeaveFields(){if(Keyboard.FocusedElement is TextBox box&&poseFields.Contains(box)&&FieldsEdited())CommitPose();if(Typing){Keyboard.ClearFocus();UpdateReadouts();}}
 bool FieldsEdited(){var p=Current?.Camera??freePose;double[] v=[p.X,p.Y,p.Z,p.Pitch,p.Yaw,p.Roll];for(var i=0;i<6;i++)if(poseFields[i].Text!=v[i].ToString(i<3?"0.0":"0.00",System.Globalization.CultureInfo.InvariantCulture))return true;return false;}
 void CommitPose()
 {
  if(tab!=0||!FieldsEdited())return;var v=new double[6];var inv=System.Globalization.CultureInfo.InvariantCulture;
  for(var i=0;i<6;i++)if(!double.TryParse(poseFields[i].Text,System.Globalization.NumberStyles.Float,inv,out v[i])){status.Text="Enter numbers only.";return;}
  var current=ShownPose();var next=new CameraPose(v[0],v[1],v[2],v[4],v[3],v[5],current.Fov);if(next!=current)Act(()=>MoveFree(next));
 }
 // ---- playback
 internal void TogglePlay(){if(rendering)return;if(playing)StopPlayback();else StartPlayback();}
 void StartPlayback()
 {
  if(rendering)return;lookPreview?.Cancel();StopViewportTrace();if(time>=match.DurationMs)time=0;playFrom=time;clock.Restart();if(!playing){playing=true;gpu.ExposureAdapting=true;CompositionTarget.Rendering+=OnPlaybackFrame;}UpdateReadouts();
 }
 internal void StopPlayback(){audioPreview.Pause();if(!playing)return;playing=false;gpu.ExposureAdapting=false;pathPlayback=false;CompositionTarget.Rendering-=OnPlaybackFrame;clock.Stop();UpdateReadouts();if(Current is { } f)lookPreview?.Request(f);UpdateViewportTrace();}
 long lastAdvance=-1;internal int PlaybackFramesForChecks {get;private set;}
 void OnPlaybackFrame(object? sender,EventArgs e)
 {
  var elapsed=clock.ElapsedMilliseconds;if(elapsed==lastAdvance)return;lastAdvance=elapsed;var t=playFrom+(long)Math.Round(elapsed*speed);PlaybackFramesForChecks++;
  var end=pathPlayback&&editor.Active.Keys.Count>=2?editor.Active.Keys[^1].TimeMs:match.DurationMs;if(t>=end){SetTime(end);var path=pathPlayback;StopPlayback();if(path)status.Text="Campath finished. "+Keybinds.Describe(KeyAction.Stop)+" gives the free camera back.";return;}SetTime(t);
 }
 void SetSpeed(double v){speed=v;if(playing){playFrom=time;clock.Restart();}double[] all=[.25,.5,1,2,4];for(var i=0;i<speedButtons.Length;i++)speedButtons[i].FontWeight=Math.Abs(all[i]-v)<1e-9?FontWeights.Bold:FontWeights.Normal;UpdateReadouts();}
 internal void PlayCinematic()
 {
  if(rendering)return;if(editor.Active.Keys.Count<2){status.Text="A campath needs at least 2 keys to play: fly and press "+Keybinds.Describe(KeyAction.AddKey)+" at two moments.";return;}
  if(tab!=0){SetTabCore(0);dirty=true;}if(!followPath)cinematicReturn=freePose;followPath=true;pathPlayback=true;StopPlaybackOnly();time=editor.Active.Keys[0].TimeMs;StartPlayback();status.Text="Playing "+editor.Active.Name+".";
 }
 void StopPlaybackOnly(){if(!playing)return;playing=false;gpu.ExposureAdapting=false;CompositionTarget.Rendering-=OnPlaybackFrame;clock.Stop();}
 // Stop / restore: stop playback and the cinematic and give the free camera back where it was before Play cinematic.
 internal void StopAndRestore(){if(rendering)return;var was=playing||followPath||pathPlayback;StopPlayback();var restored=false;if(followPath||pathPlayback){followPath=false;pathPlayback=false;if(cinematicReturn is { } r){freePose=r;restored=true;}cinematicReturn=null;}Refresh();status.Text=restored?"Stopped. Free camera back where it was.":was?"Stopped.":"Nothing to stop.";}
 void ReturnToPath(){if(rendering)return;if(editor.Active.Keys.Count==0){status.Text="No keys yet.";return;}if(!followPath)cinematicReturn=freePose;followPath=true;Refresh();status.Text="Camera on the campath. Fly or "+Keybinds.Describe(KeyAction.Stop)+" to take over.";}
 // ---- campath keys
 internal void AddKey()
 {
  if(rendering)return;if(tab==1)TakeOverFromPlayer();
  var pose=ShotPose(time);editor.Capture(time,pose);selectedKeyId=editor.LastKeyId;var index=SelectedKeyIndex;
  var msg=$"◆ Key {index+1} · {Clock(time)}";Toast(msg);status.Text=msg+(playing?" · replay still playing":"")+$" · {Plural(editor.Active.Keys.Count,"key")} in {editor.Active.Name}";RebuildKeys();
 }
 void DeleteKey()
 {
  if(rendering)return;if(editor.DeleteKeyAt(time,40)){Note(editor.LastMessage);selectedKeyId=null;return;}
  var i=SelectedKeyIndex;if(i>=0){editor.DeleteKeyAt(editor.Active.Keys[i].TimeMs,0);Note(editor.LastMessage);selectedKeyId=null;}else status.Text="No key at the playhead or selected.";
 }
 void JumpKey(int direction){if(rendering)return;var keys=editor.Active.Keys;var k=direction<0?keys.LastOrDefault(x=>x.TimeMs<time-1):keys.FirstOrDefault(x=>x.TimeMs>time+1);if(k is null){status.Text=direction<0?"No earlier key.":"No later key.";return;}GoToKey(keys.IndexOf(k));}
 void GoToKey(int index)
 {
  if(rendering)return;var keys=editor.Active.Keys;if(index<0||index>=keys.Count)return;var k=keys[index];selectedKeyId=k.Id;if(tab!=0)SetTabCore(0);
  freePose=new CameraPose(k.X,k.Y,k.Z,k.Yaw,k.Pitch,k.Roll,k.Fov);followPath=false;pathPlayback=false;cinematicReturn=null;dirty=true;SeekTo(k.TimeMs);RebuildKeys();status.Text=$"Key {index+1} of {keys.Count} at {Clock(k.TimeMs)}.";
 }
 void KeyMenu(int index)
 {
  if(rendering)return;var keys=editor.Active.Keys;if(index<0||index>=keys.Count)return;var k=keys[index];var menu=new ContextMenu();
  void M(string h,Action a){var m=new MenuItem{Header=h};m.Click+=(s,e)=>Act(a);menu.Items.Add(m);}
  M($"Go to key {index+1}",()=>GoToKey(index));M("Update this key to the current view",()=>{if(tab==1)TakeOverFromPlayer();editor.Capture(k.TimeMs,ShotPose(time),0);selectedKeyId=editor.LastKeyId;RebuildKeys();status.Text=$"Key {index+1} updated to the current view.";});M("Delete key",()=>{editor.DeleteKeyAt(k.TimeMs,0);selectedKeyId=null;Note(editor.LastMessage);});menu.IsOpen=true;
 }
 void OnEditorChanged()
 {
  dirty=true;if(editor.Edits!=seenCampathEdits){seenCampathEdits=editor.Edits;NoteUndoable(0);}if(selectedKeyId is not null&&editor.Active.Keys.All(k=>k.Id!=selectedKeyId))selectedKeyId=null;RebuildCampaths();RebuildKeys();
  if(followPath&&editor.Active.Keys.Count==0)followPath=false;Refresh();
 }
 void RebuildCampaths()
 {
  updating=true;
  try
  {
   campaths.Children.Clear();
   foreach(var shot in editor.Shots)
   {
    var id=shot.Id;var active=id==editor.Active.Id;var row=new DockPanel{Background=active?Res("Selection",28,74,130):Brushes.Transparent,Cursor=Cursors.Hand,Margin=new(4,1,4,1),ToolTip="Click to edit · double-click to rename · right-click for options"};
    var count=new TextBlock{Text=Plural(shot.Keys.Count,"key"),FontSize=11,Foreground=Res("Muted",140,140,140),Margin=new(6,3,8,3),VerticalAlignment=VerticalAlignment.Center};DockPanel.SetDock(count,Dock.Right);row.Children.Add(count);
    row.Children.Add(new TextBlock{Text="\uE722  "+shot.Name,FontFamily=new("Segoe UI, Segoe MDL2 Assets"),FontSize=12,Margin=new(8,3,0,3),TextTrimming=TextTrimming.CharacterEllipsis,FontWeight=active?FontWeights.SemiBold:FontWeights.Normal,VerticalAlignment=VerticalAlignment.Center});
    row.MouseLeftButtonDown+=(o,e)=>{if(e.ClickCount==2){Act(()=>{editor.Select(id);selectedKeyId=null;});RenameCampath();e.Handled=true;}else if(id!=editor.Active.Id)Act(()=>{editor.Select(id);selectedKeyId=null;});};
    row.MouseRightButtonUp+=(o,e)=>{Act(()=>{if(id!=editor.Active.Id){editor.Select(id);selectedKeyId=null;}});var m=new ContextMenu();void M(string h,Action a){var mi=new MenuItem{Header=h};mi.Click+=(x,y)=>Act(a);m.Items.Add(mi);}M("Rename…",RenameCampath);M("Duplicate",()=>editor.Duplicate());M("Delete",()=>editor.DeleteActive());m.IsOpen=true;e.Handled=true;};
    campaths.Children.Add(row);
   }
   project.ActiveShotId=editor.Active.Id;
   interp.SelectedIndex=editor.Active.Interpolation switch{CameraInterpolation.Linear=>1,CameraInterpolation.EaseInOut=>2,_=>0};
  }
  finally{updating=false;}
 }
 void RebuildKeys()
 {
  var keys=editor.Active.Keys;var selected=SelectedKeyIndex;keyRows.Children.Clear();keyHeader.Text=keys.Count==0?"No keys yet.":$"{Plural(keys.Count,"key")}  ·  {(keys.Count>=2?Clock(keys[0].TimeMs)+" – "+Clock(keys[^1].TimeMs):Clock(keys[0].TimeMs))}";
  for(var i=0;i<keys.Count;i++)
  {
   var k=keys[i];var index=i;var row=new Grid{Background=i==selected?Res("Selection",28,74,130):Brushes.Transparent,Cursor=Cursors.Hand,Margin=new(0,1,0,1)};
   foreach(var (text,w) in new[]{($"◆  {i+1:00}",.7),(Clock(k.TimeMs),1.5),($"{k.Fov:0.#}°",.8),($"{k.Roll:0.#}°",.7)}){row.ColumnDefinitions.Add(new(){Width=new GridLength(w,GridUnitType.Star)});var t=new TextBlock{Text=text,FontSize=11.5,Padding=new(2)};if(row.Children.Count==0)t.Foreground=Res("Key",240,163,48);Grid.SetColumn(t,row.Children.Count);row.Children.Add(t);}
   row.ToolTip="Click: go to this key · right-click: options (columns: time, FOV, tilt)";row.MouseLeftButtonUp+=(s,e)=>Act(()=>GoToKey(index));row.MouseRightButtonUp+=(s,e)=>{Act(()=>KeyMenu(index));e.Handled=true;};keyRows.Children.Add(row);
  }
  seq.SetKeys(keys,editor.Active.Name,selected);UpdateReadouts();
 }
 string? Prompt(string title,string label,string value,string action)
 {
  var box=new TextBox{Text=value,Margin=new(16,4,16,10)};var ok=new Button{Content=action,IsDefault=true,Style=TryFindResource("Primary") as Style,MinWidth=90,Margin=new(6,0,0,0)};var cancel=new Button{Content="Cancel",IsCancel=true,MinWidth=90};
  var w=new Window{Owner=this,Title=title,Width=380,SizeToContent=SizeToContent.Height,ResizeMode=ResizeMode.NoResize,Background=Res("Panel",28,28,28),WindowStartupLocation=WindowStartupLocation.CenterOwner,ShowInTaskbar=false,
   Content=new StackPanel{Children={new TextBlock{Text=label,Margin=new(16,14,16,0)},box,new StackPanel{Orientation=Orientation.Horizontal,HorizontalAlignment=HorizontalAlignment.Right,Margin=new(16,0,16,14),Children={cancel,ok}}}}};
  if(NativePlacement.Offscreen){w.WindowStartupLocation=WindowStartupLocation.Manual;w.Left=NativePlacement.Left+60;w.Top=NativePlacement.Top+60;w.ShowActivated=false;}
  DarkTitle(w);ok.Click+=(s,e)=>w.DialogResult=true;w.Loaded+=(s,e)=>{box.Focus();box.SelectAll();};return w.ShowDialog()==true?box.Text:null;
 }
 void RenameCampath(){if(Prompt("Rename campath","Campath name",editor.Active.Name,"Rename") is { } name)Act(()=>{editor.Rename(name);Note(editor.LastMessage);});}
 void ImportShot()
 {
  var picker=new Microsoft.Win32.OpenFileDialog{Title="Import shot camera",Filter="Shot camera (*.mvmshot.json)|*.mvmshot.json"};if(picker.ShowDialog(this)!=true)return;
  Act(()=>{var shot=ReplayCinematicTake.ImportShot(picker.FileName,clip);editor.Add(shot);Note(editor.LastMessage);});
 }
 // ---- input
 bool Typing=>Keyboard.FocusedElement is TextBoxBase{IsReadOnly:false} or PasswordBox;
 bool EditingControlFocused=>Keyboard.FocusedElement is TextBoxBase or PasswordBox or Selector or ButtonBase or RangeBase or MenuItem or TabItem or TreeViewItem or ListBoxItem or Thumb;
 void OnKeyDown(object sender,KeyEventArgs e){if(HandleKey(Keybinds.RealKey(e),e.KeyboardDevice.Modifiers,e.IsRepeat))e.Handled=true;}
 // A key press with explicit modifiers through the same path as the keyboard (synthesised key events carry the real modifier state).
 internal bool KeyDownForChecks(Key key,ModifierKeys mods)=>HandleKey(key,mods,false);
 bool HandleKey(Key key,ModifierKeys mods,bool repeat)
 {
  if(key==Key.Escape)
  {
   // Esc first cancels a drag in progress (value field, sun map, colour picker, timeline key or work area); nothing of it is kept.
   if(DragCancel.CancelActive())return true;
   if(Typing||EditingControlFocused&&!rendering&&!looking&&!flyMode)return false;
   if(flyMode)ToggleUi();else if(looking)EndLook();else if(rendering)progressOverlay.RequestCancel();else if(progressOverlay.Visibility==Visibility.Visible&&!progressOverlay.IsRunning)progressOverlay.Hide();else if(followPath||pathPlayback)StopAndRestore();
   return true;
  }
  if(Typing||rendering)return false;
  if(key==Key.Space&&EditingControlFocused&&Keyboard.FocusedElement is not ComboBox{IsDropDownOpen:true})Keyboard.ClearFocus();
  var global=Keybinds.Fired(key,mods,looking||flyMode).Where(Keybinds.IsGlobalCommand).ToArray();if(global.Length>0){if(!repeat)foreach(var action in global)Dispatch(action);return true;}
  if(EditingControlFocused&&!looking&&!flyMode)return false;
  var handled=(looking||flyMode)&&key is Key.LeftAlt or Key.RightAlt;
  if(tab==1&&key==Key.Space&&mods==ModifierKeys.None){if(!repeat)TogglePlay();return true;}
  var fired=Keybinds.Fired(key,mods,looking||flyMode);
  foreach(var a in fired){if(Keybinds.IsHoldAction(a)){if(tab==0){if(!repeat)held.Add(key);StartFly();}}else if(!repeat)Dispatch(a);}
  return handled||fired.Length>0;
 }
 void OnMouseButton(object sender,MouseButtonEventArgs e)
 {
  if(e.ChangedButton is not(MouseButton.Middle or MouseButton.XButton1 or MouseButton.XButton2)||rendering)return;LeaveFields();
  var fired=Keybinds.FiredMouse(e.ChangedButton,Keyboard.Modifiers,looking||flyMode);foreach(var a in fired){if(Keybinds.IsHoldAction(a)){if(tab==0)StartFly();}else Dispatch(a);}if(fired.Length>0)e.Handled=true;
 }
 internal void Dispatch(KeyAction a)
 {
  Act(()=>{switch(a)
  {
   case KeyAction.AddKey:AddKey();break;case KeyAction.DeleteKey:DeleteKey();break;case KeyAction.PreviousKey:JumpKey(-1);break;case KeyAction.NextKey:JumpKey(1);break;
   case KeyAction.SeekBack:SeekTo(time-1000);break;case KeyAction.SeekForward:SeekTo(time+1000);break;case KeyAction.PlayPause:TogglePlay();break;case KeyAction.PlayPath:PlayCinematic();break;
   case KeyAction.Stop:StopAndRestore();break;case KeyAction.ResetToPath:ReturnToPath();break;case KeyAction.SpeedUp:Keybinds.StepFlySpeed(1);SyncSpeed();break;case KeyAction.SpeedDown:Keybinds.StepFlySpeed(-1);SyncSpeed();break;
   case KeyAction.ToggleUi:ToggleUi();break;case KeyAction.Info:ShowInfo();break;case KeyAction.Controls:ShowKeybinds();break;case KeyAction.Render:RenderAsync().Forget(this);break;case KeyAction.RenderStill:RenderStillAsync().Forget(this);break;
   case KeyAction.Save:SaveProject();break;case KeyAction.FitTimeline:FitRound();break;case KeyAction.Undo:UndoAny();break;case KeyAction.Redo:RedoAny();break;case KeyAction.KeyScene:KeyAllScene();break;
   case KeyAction.SetWorkAreaStart:seq.SetWorkAreaStart(time);break;case KeyAction.SetWorkAreaEnd:seq.SetWorkAreaEnd(time);break;case KeyAction.ResetWorkArea:seq.ResetWorkArea();break;case KeyAction.SearchProperties:SearchProperties();break;
  }});
 }
 void SyncSpeed(){updating=true;try{flySpeed.Value=Math.Log(Math.Clamp(Keybinds.FlySpeedCmS,10,20000));}finally{updating=false;}SyncSpeedText();}
 void SyncSpeedText()=>flySpeedText.Text=$"Fly speed {Keybinds.FlySpeedCmS:0} cm/s  ({Keybinds.Describe(KeyAction.SpeedUp)} / {Keybinds.Describe(KeyAction.SpeedDown)})";
 internal void BeginLook(FrameworkElement surface,Point at,bool fly)
 {
  if(rendering||tab!=0)return;lookPreview?.Cancel();StopViewportTrace();flyMode=fly;looking=surface.CaptureMouse();captured=looking?surface:null;lastMouse=at;
  if(looking&&!NativePlacement.Offscreen){Mouse.OverrideCursor=Cursors.None;lockScreen=surface.PointToScreen(at);if(fly){SetCursorPos((int)Math.Round(lockScreen.Value.X),(int)Math.Round(lockScreen.Value.Y));lastMouse=surface.PointFromScreen(lockScreen.Value);}}
  flyMode=fly&&(looking||NativePlacement.Offscreen);// off-screen windows cannot capture the mouse; the mode is still entered so checks can see it
 }
 // Leaving fly mode by any route (Esc, Tab, losing the mouse, switching windows) brings the panels back.
 void EndLook(bool restorePanels=true){var wasFly=flyMode;looking=false;flyMode=false;lockScreen=null;Mouse.OverrideCursor=null;if(captured is {IsMouseCaptured:true} c)c.ReleaseMouseCapture();captured=null;UpdateViewportTrace();if(wasFly&&restorePanels&&uiHidden)SetPanels(false);if(Current is { } f)lookPreview?.Request(f);}
 internal void ProcessLook(Point point,bool rightPressed)
 {
  if(!looking)return;if(!rightPressed&&!flyMode){EndLook();return;}var delta=point-lastMouse;
  if(lockScreen is { } screen&&captured is not null){SetCursorPos((int)Math.Round(screen.X),(int)Math.Round(screen.Y));lastMouse=captured.PointFromScreen(screen);}else lastMouse=point;
  if(Math.Abs(delta.X)+Math.Abs(delta.Y)>0)LookBy(delta.X*Keybinds.LookSensitivity,delta.Y*Keybinds.LookSensitivity);
 }
 internal void LookBy(double dx,double dy)=>Act(()=>MoveFree(CameraNavigation.Look(ShotPose(time),dx,dy)));
 bool Down(Key k)=>held.Contains(k)||(k is Key.LeftCtrl or Key.RightCtrl or Key.LeftAlt or Key.RightAlt or Key.LeftShift or Key.RightShift)&&Keyboard.IsKeyDown(k);
 internal Func<KeyAction,bool>? HeldForChecks {get;set;}
 bool H(KeyAction a)=>HeldForChecks?.Invoke(a)??Keybinds.IsHeld(a,Down,looking||flyMode);
 internal void StartFly(){if(flying||rendering)return;lookPreview?.Cancel();StopViewportTrace();flying=true;flyClock.Restart();CompositionTarget.Rendering+=OnFly;}
 internal void StopFly(){held.Clear();flyVelocity=default;rollVelocity=0;if(!flying)return;flying=false;CompositionTarget.Rendering-=OnFly;if(Current is { } f)lookPreview?.Request(f);UpdateViewportTrace();}
 void OnFly(object? sender,EventArgs e)=>FlyStep(Math.Min(.1,flyClock.Elapsed.TotalSeconds));
 internal void FlyStep(double dt)
 {
  flyClock.Restart();if(dt<=0||tab!=0||rendering)return;
  double f=(H(KeyAction.MoveForward)?1:0)-(H(KeyAction.MoveBack)?1:0),r=(H(KeyAction.MoveRight)?1:0)-(H(KeyAction.MoveLeft)?1:0),u=(H(KeyAction.MoveUp)?1:0)-(H(KeyAction.MoveDown)?1:0);
  double roll=(H(KeyAction.RollRight)?1:0)-(H(KeyAction.RollLeft)?1:0),lx=(H(KeyAction.LookRight)?1:0)-(H(KeyAction.LookLeft)?1:0),ly=(H(KeyAction.LookDown)?1:0)-(H(KeyAction.LookUp)?1:0);
  var speedCm=Keybinds.FlySpeedCmS*(H(KeyAction.MoveFast)?4:1)*(H(KeyAction.MoveSlow)?.2:1);
  var start=ShotPose(time);var basis=NativeStage.CameraBasis(start);var side=Vector3D.CrossProduct(basis.Forward,new Vector3D(0,0,1));if(side.Length<1e-6)side=new Vector3D(1,0,0);side.Normalize();
  var target=basis.Forward*f+side*r+new Vector3D(0,0,u);if(target.Length>1)target.Normalize();target*=speedCm;flyVelocity+=(target-flyVelocity)*Math.Min(1,dt*12);
  rollVelocity+=(roll*60-rollVelocity)*Math.Min(1,dt*12);
  var idle=f==0&&r==0&&u==0&&roll==0&&lx==0&&ly==0;if(idle&&flyVelocity.Length<1&&Math.Abs(rollVelocity)<.5){StopFly();return;}
  var step=flyVelocity*dt;var pose=start with{X=start.X+step.X,Y=start.Y+step.Y,Z=start.Z+step.Z,Roll=CameraMath.Wrap(start.Roll+rollVelocity*dt)};
  if(lx!=0||ly!=0)pose=CameraNavigation.Look(pose,lx*90*dt/.2,ly*90*dt/.2);
  if(step.Length>1e-4||Math.Abs(rollVelocity*dt)>1e-5||lx!=0||ly!=0)Act(()=>MoveFree(pose));
 }
 // ---- Rendered shading: progressive path tracing of the still viewport (Blender's Rendered mode). Any change restarts it;
 // playback, flying and looking show the Lit raster instead. Renders and previews take the tracer over.
 readonly System.Windows.Threading.DispatcherTimer viewportTraceTimer=new(){Interval=TimeSpan.FromMilliseconds(140)};bool viewportTraceHooked;
 readonly System.Windows.Threading.DispatcherTimer meterTimer=new(System.Windows.Threading.DispatcherPriority.Background){Interval=TimeSpan.FromMilliseconds(250)};
 internal bool ViewportTracing=>gpu.ViewportTraceActive;
 void StopViewportTrace(){viewportTraceTimer.Stop();gpu.StopViewportTrace();traceBadge.Visibility=Visibility.Collapsed;}
 void UpdateViewportTrace(bool restart=false)
 {
  if(project.ViewportMode!=ViewportDisplayMode.Rendered||rendering||playing||flying||looking||flyMode||Current is null){StopViewportTrace();return;}
  if(!restart&&gpu.ViewportTraceMatches(Current,RenderSettings.CompositionAt(Current.TimeMs)))return;
  gpu.StopViewportTrace(false);if(!viewportTraceHooked){viewportTraceHooked=true;viewportTraceTimer.Tick+=(s,e)=>{viewportTraceTimer.Stop();StartViewportTrace();};}viewportTraceTimer.Stop();viewportTraceTimer.Start();
 }
 void StartViewportTrace()
 {
  if(project.ViewportMode!=ViewportDisplayMode.Rendered||rendering||playing||flying||looking||flyMode||Current is not { } frame||gpu.TraceBusy)return;
  var dpi=VisualTreeHelper.GetDpi(this);var w=Math.Max(64,(int)(viewport.ActualWidth*dpi.DpiScaleX*ViewportTraceScale));var h=Math.Max(36,(int)(viewport.ActualHeight*dpi.DpiScaleY*ViewportTraceScale));
  try{gpu.StartViewportTrace(frame,RenderSettings.CompositionAt(frame.TimeMs),Math.Min(w,1600),Math.Min(h,900),ViewportTraceSamples);traceChip.Text="Rendering…";traceBadge.Visibility=Visibility.Visible;}
  catch(Exception error){status.Text="Rendered view unavailable: "+error.Message;}
 }
 internal static double ViewportTraceScale=.6;internal static int ViewportTraceSamples=256;
 void OnViewportTraceProgress(int samples,int total,bool done){traceChip.Text=done?$"Rendered · {samples} samples":$"Rendering · {samples} / {total} samples";traceBadge.Visibility=Visibility.Visible;}
 internal void RestartViewportTraceForChecks(){viewportTraceTimer.Stop();StartViewportTrace();}
 // ---- panels and dialogs
 // Tab = panel toggle: hides the panels; in the Shot camera it also enters fly mode (mouse looks without holding a button,
 // cursor hidden; Ctrl/Alt/Shift steer). Tab or Esc leaves it.
 void ToggleUi()
 {
  if(!uiHidden){SetPanels(true);if(tab==0&&!rendering){var s=gpu.RenderSurface;UpdateLayout();BeginLook(s,new Point(s.ActualWidth/2,s.ActualHeight/2),true);hint.Visibility=flyMode?Visibility.Visible:Visibility.Collapsed;}}
  else{if(flyMode)EndLook(false);SetPanels(false);}
  UpdateReadouts();
 }
 void SyncPanelSizes()
 {
  var showLeft=!uiHidden&&outlinerShown;var showRight=!uiHidden&&propertiesShown;foreach(var p in outlinerParts)p.Visibility=showLeft?Visibility.Visible:Visibility.Collapsed;foreach(var p in propertyParts)p.Visibility=showRight?Visibility.Visible:Visibility.Collapsed;
  leftColumn.MinWidth=showLeft?200:0;leftColumn.Width=new GridLength(showLeft?Math.Max(leftColumn.ActualWidth>0?leftColumn.ActualWidth:260,200):0);rightColumn.MinWidth=showRight?290:0;rightColumn.Width=new GridLength(showRight?Math.Max(rightColumn.ActualWidth>0?rightColumn.ActualWidth:350,290):0);
  timelineRow.MinHeight=uiHidden?0:120;timelineRow.Height=new GridLength(uiHidden?0:timelineRow.ActualHeight>0?Math.Max(120,timelineRow.ActualHeight):250);
 }
 void SetPanels(bool hidden)
 {
  uiHidden=hidden;var v=hidden?Visibility.Collapsed:Visibility.Visible;foreach(var p in sidePanels)p.Visibility=v;SyncPanelSizes();hint.Visibility=v;
 }
 void ShowKeybinds(){var d=new KeybindsDialog(this);if(NativePlacement.Offscreen){d.WindowStartupLocation=WindowStartupLocation.Manual;d.Left=NativePlacement.Left;d.Top=NativePlacement.Top;}d.ShowDialog();SyncSpeed();UpdateReadouts();}
 void ShowInfo()
 {
  if(infoWindow is not null){infoWindow.Activate();return;}var rec=match.Players[match.RecordingPlayer];
  var text=$"Recorded data, whole match (0:00–{Clock(match.DurationMs)}): 9 rounds, 10 players, 70 kills.\n\n"+
   "Player camera follows recorded aim, equipment, firing, reload and zoom states. Native rigs use the selected agent's own arms and the carried weapon's recorded skin, level and colour, including pickups. Animation blending, camera punch and some skin shaders remain reconstructed. Iso's ultimate hands and recorded world effects are supported; other ability effects remain incomplete. Dead players and gaps have no POV.\n\n"+
   "Shot camera: your own camera over recorded player positions, equipment and life events. Bodies use native locomotion, firing and death clips. Animation graph, phase, attachments and corpse lifetime are reconstructed.\n\n"+
   "Agent display names come from the recorded agent codenames; Miks is identified from the local cooked display-name string for Iris. Teams are inferred from spawn side and agree with every kill. Player names are not decoded. The crosshair is VALORANT's default (the player's own settings are not in the replay). Complex skin material effects, particle simulation and audio are incomplete. The map is a partial B Site extraction; paired native footage is still needed to assess exact visual parity.";
  text+="\n\nSky, clouds, moon/night and rain are authored (no native source). Wet-film ratios and puddle colour translate measured native material parameters; the rest of the water appearance is authored.";
  infoWindow=new Window{Owner=this,Title="Replay info and limits",Width=560,Height=460,Background=Res("Panel",28,28,28),ShowInTaskbar=false,WindowStartupLocation=WindowStartupLocation.CenterOwner,Content=new ScrollViewer{Content=new TextBlock{Text=text,TextWrapping=TextWrapping.Wrap,Margin=new(16)}}};DarkTitle(infoWindow);
  if(NativePlacement.Offscreen){infoWindow.WindowStartupLocation=WindowStartupLocation.Manual;infoWindow.Left=NativePlacement.Left;infoWindow.Top=NativePlacement.Top;}infoWindow.Closed+=(s,e)=>infoWindow=null;infoWindow.Show();
 }
 void OpenFolder(string? path){if(path is null||NativePlacement.Offscreen)return;try{Process.Start(new ProcessStartInfo("explorer.exe",File.Exists(path)?$"/select,\"{path}\"":$"\"{path}\""){UseShellExecute=true});}catch(Exception){}}
 // ---- project
 internal void SetViewportMode(ViewportDisplayMode mode)
 {
  if(rendering)return;ViewportDisplayModes.Validate(mode);project.ViewportMode=mode;gpu.DisplayMode=mode;var before=updating;updating=true;try{shading.Selected=Array.FindIndex(ViewportDisplayModes.Choices,v=>v.Mode==mode);}finally{updating=before;}dirty=true;gpu.Invalidate();UpdateViewportTrace();
 }
 internal void SetAudioTrackForChecks(ReplayAudioTrack? track){ReplayAudioTrack.Validate(track);project.Audio=track?.Copy();audioPreview.SetTrack(project.Audio);dirty=true;status.Text=track is null?"Audio recording removed.":"Audio recording attached. Playback and MP4 use its replay-time alignment.";}
 void AttachAudio()
 {
  var picker=new Microsoft.Win32.OpenFileDialog{Title="Attach a recorded game-audio track or soundtrack",Filter="WAV recording (*.wav)|*.wav"};if(picker.ShowDialog(this)!=true)return;
  var offset=Prompt("Audio alignment","Replay time in seconds where this recording begins",(project.Audio?.ReplayStartMs/1000d??0).ToString("0.###",System.Globalization.CultureInfo.InvariantCulture),"Attach");if(offset is null)return;
  if(!double.TryParse(offset,System.Globalization.NumberStyles.Float,System.Globalization.CultureInfo.InvariantCulture,out var seconds)||!double.IsFinite(seconds)||Math.Abs(seconds)>86400){status.Text="Use an audio start time between -86400 and 86400 seconds.";return;}
  SetAudioTrackForChecks(ReplayAudioTrack.FromWaveFile(picker.FileName,(long)Math.Round(seconds*1000)));
 }
 ReplayWorkArea InitialWorkArea(){var keys=editor.Active.Keys;if(keys.Count>=2)return new ReplayWorkArea(keys[0].TimeMs,keys[^1].TimeMs).ClampTo(0,match.DurationMs);return new ReplayWorkArea(Math.Max(0,time-2000),Math.Min(match.DurationMs,time+5000)).ClampTo(0,match.DurationMs);}
 internal bool SaveProject()
 {
  if(rendering||!CommitEnvironmentEdits())return false;if(session is null)return SaveProjectAs();
  try{Capture(session.Project);session.Save(DateTimeOffset.Now);dirty=false;SaveThumbnailAsync(session).Forget(this);store.TryTouch(session.PathName,session.Project);status.Text="Project saved: "+session.PathName;UpdateReadouts();return true;}
  catch(Exception error){status.Text="Project not saved: "+error.Message;status.ToolTip=error.Message;return false;}
 }
 internal bool SaveProjectAs(string? forcedPath=null)
 {
  if(rendering||!CommitEnvironmentEdits())return false;var path=forcedPath;
  if(path is null){var picker=new Microsoft.Win32.SaveFileDialog{Title="Save project",Filter="VALORANT Movie Maker project (*.mvmcine)|*.mvmcine",FileName=project.Name,InitialDirectory=store.ProjectsFolder,OverwritePrompt=false};if(picker.ShowDialog(this)!=true)return false;path=picker.FileName;}
  path=Path.GetFullPath(path);if(!path.EndsWith(CineProjectStore.Extension,StringComparison.OrdinalIgnoreCase))path+=CineProjectStore.Extension;
  if(session is not null&&string.Equals(path,Path.GetFullPath(session.PathName),StringComparison.OrdinalIgnoreCase))return SaveProject();
  if(File.Exists(path)){status.Text="A project with that name already exists there. Choose a new name (projects are never overwritten).";return false;}
  try
  {
   var created=store.Create(Path.GetDirectoryName(path)!,Path.GetFileNameWithoutExtension(path),ReplayClip.ExpectedReplaySha256,project.Demo.PathHint,match.DurationMs);var target=created.Project;
   target.Shots.Clear();target.Shots.AddRange(project.Shots.Select(s=>JsonSerializer.Deserialize<CameraShot>(JsonSerializer.Serialize(s))!));target.Notes=project.Notes;target.PlayerCameraFov=project.PlayerCameraFov;target.ShotCameraFov=freePose.Fov;target.Composition=project.Composition?.Clone();target.Weather=project.Weather?.Clone();target.WorkArea=project.WorkArea;target.ViewportMode=project.ViewportMode;target.Audio=project.Audio?.Copy();var active=editor.Active.Id;
   Rebind(created,target);if(editor.Shots.Any(s=>s.Id==active))editor.Select(active);Capture(target);created.Save(DateTimeOffset.Now);dirty=false;SaveThumbnailAsync(created).Forget(this);store.TryTouch(created.PathName,target);
   RebuildCampaths();RebuildKeys();status.Text="Project saved: "+created.PathName;return true;
  }
  catch(Exception error){status.Text="Project not saved: "+error.Message;status.ToolTip=error.Message;return false;}
 }
 void Rebind(CineProjectSession? s,CineProject p){editor.Changed-=OnEditorChanged;session=s;project=p;editor=NewEditor();editor.Changed+=OnEditorChanged;selectedKeyId=null;seenCampathEdits=editor.Edits;undoOrder.Clear();redoOrder.Clear();}
 void Capture(CineProject p)
 {
  p.ShotCameraFov=freePose.Fov;p.PlayerCameraFov=project.PlayerCameraFov;p.ActiveShotId=editor.Active.Id;p.PlayheadMs=time;p.ActiveTab=tab==0?CineProject.TabShot:CineProject.TabPlayer;p.SelectedPlayer=player;p.Crosshair.Enabled=showCrosshair.IsChecked==true;
  p.Render.Quality=RenderSettings.Quality;p.Render.Size=RenderSettings.Size;p.Render.Rate=RenderSettings.Rate;p.Render.Look=RenderSettings.Look;p.Render.Focus=RenderSettings.Focus;p.Render.OutputFolder=RenderSettings.OutputFolder;
  p.Render.FrameRate=RenderSettings.CustomFrameRate;p.Render.Video=RenderSettings.Video;p.WorkArea=project.WorkArea;p.ViewportMode=project.ViewportMode;p.Audio=project.Audio?.Copy();
  p.Composition=CompositionState.Merge(p.Composition,RenderSettings.CaptureComposition());p.SceneKeys=sceneKeys.Export();p.SceneObjects=RenderSettings.Composition.Objects is {Count:>0} objects?[..SceneObjects.Copy(objects)]:null;
 }
 async Task SaveThumbnailAsync(CineProjectSession s){try{var (pixels,w,h)=await gpu.CaptureGpuPixelsAsync().WaitAsync(TimeSpan.FromSeconds(10));s.SaveThumbnail(pixels,w,h);}catch(Exception){}}
 bool ConfirmDiscard()
 {
  if(!dirty||NativePlacement.Offscreen)return true;var answer=MessageBox.Show(this,$"Save changes to {project.Name}?","VALORANT Movie Maker",MessageBoxButton.YesNoCancel,MessageBoxImage.Question);
  return answer==MessageBoxResult.No||answer==MessageBoxResult.Yes&&SaveProject();
 }
 internal void SwitchTo(CineProjectSession s)
 {
  if(s.Project.Demo.Sha256!=ReplayClip.ExpectedReplaySha256)throw new InvalidDataException("That project belongs to a different demo.");
  StopPlayback();StopFly();EndLook();Rebind(s,s.Project);ApplyProject(s.Project,true);store.TryTouch(s.PathName,s.Project);status.Text="Opened "+s.PathName;
 }
 void NewProject()
 {
  if(!ConfirmDiscard())return;var name=Prompt("New project","Project name (saved in "+store.ProjectsFolder+")",store.SuggestName(),"Create");if(name is null)return;
  if(CineProjectStore.NameProblem(name) is { } problem){status.Text=problem;return;}
  SwitchTo(StudioStartup.CreateProject(store,store.ProjectsFolder,name.Trim(),ReplayViewerLauncher.BundledReplay));
 }
 void OpenProject()
 {
  if(!ConfirmDiscard())return;var picker=new Microsoft.Win32.OpenFileDialog{Title="Open project",Filter="VALORANT Movie Maker project (*.mvmcine)|*.mvmcine",InitialDirectory=store.ProjectsFolder};if(picker.ShowDialog(this)!=true)return;
  SwitchTo(OpenChecked(picker.FileName));
 }
 CineProjectSession OpenChecked(string path){if(CineProjectStore.Read(path,match.DurationMs).Demo.Sha256!=ReplayClip.ExpectedReplaySha256)throw new InvalidDataException("That project belongs to a different demo.");return store.Open(path,match.DurationMs);}
 async Task FillRecentAsync(MenuItem recent)
 {
  recent.Items.Clear();recent.Items.Add(new MenuItem{Header="(loading…)",IsEnabled=false});IReadOnlyList<RecentProject> list;try{list=await Task.Run(store.Recent);}catch(Exception error){list=[];status.Text=error.Message;}
  recent.Items.Clear();if(list.Count==0){recent.Items.Add(new MenuItem{Header="(no recent projects)",IsEnabled=false});return;}
  foreach(var r in list){var path=r.Path;var m=new MenuItem{Header=Path.GetFileNameWithoutExtension(path),ToolTip=path};m.Click+=(s,e)=>Act(()=>{if(ConfirmDiscard())SwitchTo(OpenChecked(path));});recent.Items.Add(m);}
 }
 void CloseToStart(){if(rendering||!ConfirmDiscard())return;dirty=false;ReturnToStart=true;Close();}
 internal void CloseToStartForChecks()=>CloseToStart();
 internal void AbortOpen(){dirty=false;ReturnToStart=false;Close();}
 void OnClosing(object? sender,System.ComponentModel.CancelEventArgs e)
 {
  if(rendering){progressOverlay.RequestCancel();e.Cancel=true;status.Text="Cancelling the render. Close again once it stops.";return;}
  if(ReturnToStart)return;if(!ConfirmDiscard())e.Cancel=true;
 }
 // ---- rendering (every editing control is locked while a render runs)
 string RenderLabel=>RenderSettings.PathTraced?$"path traced, {RenderSettings.Qualities[RenderSettings.Quality].Label}":"live renderer";
 (long Start,long End) PovRange(){var a=(long)Math.Clamp(seq.ViewStart,0,match.DurationMs-1000);var b=(long)Math.Min(match.DurationMs,seq.ViewEnd);if(b-a>120_000)b=a+120_000;return(a,Math.Min(match.DurationMs,Math.Max(a+1000,b)));}
 internal (long Start,long End) SequenceRange(bool authored){var area=seq.WorkArea;area.Validate(0,match.DurationMs);return(area.StartMs,area.EndMs);}
 internal async Task RenderAsync()
 {
  if(rendering||!CommitEnvironmentEdits())return;StopPlayback();var keys=editor.Active.Keys;var (pa,pb)=SequenceRange(false);var (sa,sb)=SequenceRange(true);var pl=match.Players[player];
  var dialog=new RenderDialog(this,$"{editor.Active.Name} · {Clock(sa)}–{Clock(sb)}",sb-sa,
   $"{TimelineInk.Agent(pl.Label)} {TimelineInk.Tag(pl.Label)} · {Clock(pa)}–{Clock(pb)}",pb-pa,true,
   windowDescription:"Render this player's recorded view between the timeline work-area markers.",allowBoth:true,crosshairOption:project.Crosshair.Enabled,initial:tab==0?RenderDialog.Target.Shot:RenderDialog.Target.Window);
  if(NativePlacement.Offscreen){dialog.WindowStartupLocation=WindowStartupLocation.Manual;dialog.Left=NativePlacement.Left;dialog.Top=NativePlacement.Top;}
  void Preview(object? sender,RenderPreviewRequest request){StopViewportTrace();if(Current is { } frame&&lookPreview is { } preview)preview.RequestExplicit(frame,request,dialog.SetPreviewStatus,dialog.SetPreviewImage).Forget(this);}
  void CancelPreview(object? sender,EventArgs args)=>lookPreview?.Cancel();
  void DraftChanged(object? sender,EventArgs args){lookPreview?.Cancel();dialog.ClearPreviewImage();dialog.SetPreviewStatus("Settings changed. Preview frame to update.");}
  StopViewportTrace();dialog.PreviewRenderRequested+=Preview;dialog.PreviewCancelRequested+=CancelPreview;dialog.DraftChanged+=DraftChanged;
  bool? accepted;try{accepted=dialog.ShowDialog();}finally{dialog.PreviewRenderRequested-=Preview;dialog.PreviewCancelRequested-=CancelPreview;dialog.DraftChanged-=DraftChanged;lookPreview?.Cancel();}
  if(accepted!=true){composition.Refresh();UpdateReadouts();UpdateViewportTrace();return;}dirty=true;composition.Refresh();UpdateReadouts();
  switch(dialog.Choice){case RenderDialog.Target.Still:await RenderStillAsync(dialog.IncludeCrosshair);break;case RenderDialog.Target.Shot:await RenderSequenceAsync(true,false);break;default:await RenderSequenceAsync(false,dialog.IncludeCrosshair);break;}
 }
 bool BeginRender(string title,string subtitle,string unit)
 {
  if(rendering||!CommitEnvironmentEdits())return false;StopPlayback();StopFly();if(flyMode)ToggleUi();EndLook();rendering=true;if(objectGizmo is not null)objectGizmo.IsEnabled=false;lookPreview?.Cancel();StopViewportTrace();renderCts=new();foreach(var c in lockable)c.IsEnabled=false;progressOverlay.Begin(title,subtitle,unit);return true;
 }
 bool CommitEnvironmentEdits()
 {if(sceneEnvironment.CommitPendingEdits()&&(objectPanel?.Commit()??true))return true;properties.Select("scene");status.Text="Check the highlighted value in the Scene panel before saving or rendering.";return false;}
 void EndRender(string message,bool success,bool folder){progressOverlay.Hint=null;rendering=false;if(objectGizmo is not null)objectGizmo.IsEnabled=true;gpu.EndExposureSequence();renderCts?.Dispose();renderCts=null;foreach(var c in lockable)c.IsEnabled=true;gpu.AuthoredCamera=tab==0;progressOverlay.End(message,success,folder);status.Text=message;Refresh();}
 static TimeSpan? Remaining(TimeSpan elapsed,double done,double total)=>done>0?TimeSpan.FromSeconds(elapsed.TotalSeconds/done*Math.Max(0,total-done)):null;
 static string SampleHint(int frame,int frames,int sample,int spp,TimeSpan elapsed){if(RenderSettings.Composition.AdaptiveSampling)return $"Frame {frame+1} of {frames} · adaptive pass {sample} · maximum {spp}";var done=frame+sample/(double)Math.Max(1,spp);var left=frame==0?null:Remaining(elapsed,done,frames);return $"Frame {frame+1} of {frames} · sample {sample} of {spp}"+(left is { } l?$" · about {RenderSettings.Duration(l.TotalSeconds)} left":"");}
 internal async Task RenderStillAsync(bool? withCrosshair=null)
 {
  var frame=FrameAt(time);var stillTab=tab;var stillTime=time;var cross=(withCrosshair??project.Crosshair.Enabled)&&stillTab==1&&frame.Pov!=PovKind.None;int w=RenderSettings.ExportWidth,h=RenderSettings.ExportHeight;var spp=RenderSettings.Samples;
  if(!BeginRender("Rendering still",$"{Clock(stillTime)} · {(stillTab==0?editor.Active.Name:match.Players[player].Label)} · {w}×{h} · {RenderLabel}",RenderSettings.PathTraced?"Sample":"Frame"))return;
  var watch=Stopwatch.StartNew();
  try
  {
   var weapon=stillTab==1&&frame.FirstPersonWeapon;byte[] pixels;gpu.AuthoredCamera=!weapon&&stillTab==0;
   if(lookPreview is { } preview)await preview.CancelAndWaitAsync();
   if(RenderSettings.PathTraced)pixels=await gpu.CapturePathTracedFrameAsync(frame,w,h,spp,n=>Dispatcher.BeginInvoke(()=>progressOverlay.Report(n,spp,"Sample",watch.Elapsed,Remaining(watch.Elapsed,n,spp),null,0,0)),weapon).WaitAsync(renderCts!.Token);
   else{progressOverlay.Report(0,1,"Frame",watch.Elapsed,null,null,0,0);pixels=await gpu.CaptureExportFrameAsync(frame,w,h,renderCts!.Token,includeFirstPersonOverlay:weapon);}
   if(cross)CrosshairRaster.Draw(pixels,w,h,CrosshairStyle.ValorantDefault);
   Directory.CreateDirectory(RenderSettings.OutputFolder);var file=Path.Combine(RenderSettings.OutputFolder,string.Create(System.Globalization.CultureInfo.InvariantCulture,$"MVM Still {stillTime/1000d:0.000}s {(stillTab==0?"Shot":"POV")} {RenderSettings.Qualities[RenderSettings.Quality].Label} {w}x{h} {DateTime.Now:yyyyMMdd-HHmmss-fff}.png"));
   File.WriteAllBytes(file+".tmp",EncodePng(pixels,w,h));File.Move(file+".tmp",file);LastRenderPath=file;progressOverlay.Report(1,1,"Frame",watch.Elapsed,TimeSpan.Zero,pixels,w,h);EndRender($"Still saved in {Format(watch.Elapsed)}: {file}",true,true);if(RenderSettings.OpenFolderWhenDone)OpenFolder(file);
  }
  catch(OperationCanceledException){gpu.CancelTrace();EndRender("Still render cancelled.",false,false);}
  catch(Exception error){EndRender("Still render stopped: "+error.Message,false,false);}
 }
 // Exports use the same recovered player presentation as the viewport. Tags remain an editor overlay.
 CampathRenderInfo CampathInfo(long start,long end)
 {
  if(gpu.PlayersEnabled)return new CampathRenderInfo(RenderSettings.PathTraced?"in_house_path_tracer":"opengl_preview_renderer_offscreen","B Site scene + alive players at recorded roots with recorded equipment; body animation, facing and hand attachment inferred",MatchData.TracksSha256,[],false,null,gpu.SourceScene.SourceSha256);
  var actor=actorShown&&start<=RecordedSecondActor.EndMs&&end>=RecordedSecondActor.StartMs;
  return new CampathRenderInfo(RenderSettings.PathTraced?"in_house_path_tracer":"opengl_preview_renderer_offscreen",actor?"static B Site scene + actor 968 recorded root track (run/idle pose and facing inferred); match data not drawn":"static B Site scene; match data not drawn",actor?RecordedSecondActor.TrackSha256:null,[],false,null,gpu.SourceScene.SourceSha256);
 }
 internal async Task<string?> RenderSequenceAsync(bool authored,bool withCrosshair)
 {
  if(rendering||!CommitEnvironmentEdits())return null;var (start,end)=SequenceRange(authored);var rate=RenderSettings.FrameRate;var times=rate.FrameTimes(start,end);var who=player;var settings=RenderSettings.CaptureComposition();var animation=RenderSettings.SceneKeys;var animatedKeys=sceneKeys.Export();var video=RenderSettings.Video;var w=RenderSettings.ExportWidth;var h=RenderSettings.ExportHeight;var traced=RenderSettings.PathTraced;var samples=RenderSettings.Samples;
  var label=authored?editor.Active.Name:TimelineInk.Agent(match.Players[who].Label)+" POV";var kind=video?"MP4":"PNG sequence";
  if(!BeginRender("Rendering work area",$"{label} · {Clock(start)}–{Clock(end)} · {times.Length} frames · {rate} fps · {w}×{h} · {kind} · {RenderLabel}","Frame"))return null;
  var watch=Stopwatch.StartNew();string? output=null,audioPath=null;VideoExport? encoder=null;var done=0;
  try
  {
   if(lookPreview is { } preview)await preview.CancelAndWaitAsync();audioPreview.Pause();Directory.CreateDirectory(RenderSettings.OutputFolder);
   var stem="MVM Work area "+(authored?"Shot":"POV")+" "+DateTime.Now.ToString("yyyyMMdd-HHmmss")+"-"+Guid.NewGuid().ToString("N")[..6];output=Path.Combine(RenderSettings.OutputFolder,stem+(video?".mp4":""));
   ReplayAudioMixResult? mix=null;
   if(video&&project.Audio is {Enabled:true} audio){audioPath=Path.Combine(RenderSettings.OutputFolder,"."+stem+".audio.wav");progressOverlay.Hint="Preparing the aligned audio recording…";mix=await ReplayAudioMixer.RenderWaveAsync(audio,audioPath,start,end,exactDurationSeconds:times.Length/rate.Value,cancellationToken:renderCts!.Token);}
   if(video)encoder=await VideoExport.StartAsync(output,w,h,rate,mix?.WavePath,renderCts!.Token);else Directory.CreateDirectory(output);
   gpu.AuthoredCamera=authored;gpu.BeginExposureSequence(1/rate.Value);
   for(var i=0;i<times.Length;i++)
   {
    renderCts!.Token.ThrowIfCancellationRequested();var index=i;var t=times[i];var frame=authored?clip.SeekWorld(match,t) with{Camera=editor.PathPose(t)??freePose,FirstPersonWeapon=false}:GeneralPovWeapon.ForPresentation(clip.SeekPov(match,who,t,project.PlayerCameraFov));
    var px=await gpu.CaptureExportFrameAsync(frame,w,h,renderCts.Token,includeFirstPersonOverlay:!authored&&frame.FirstPersonWeapon,sampleProgress:traced?n=>Dispatcher.BeginInvoke(()=>progressOverlay.Hint=SampleHint(index,times.Length,n,Math.Max(1,samples),watch.Elapsed)):null,composition:animation.Sample(settings,t));
    if(!authored&&withCrosshair&&frame.Pov!=PovKind.None)CrosshairRaster.Draw(px,w,h,CrosshairStyle.ValorantDefault);
    if(encoder is not null)await encoder.WriteFrameAsync(px,renderCts.Token);else{var file=Path.Combine(output,$"frame-{i:0000}.png");var bytes=await Task.Run(()=>EncodePng(px,w,h),renderCts.Token);NativeStage.WriteAtomicFile(file,s=>s.Write(bytes));}
    done=i+1;progressOverlay.Report(done,times.Length,"Frame",watch.Elapsed,Remaining(watch.Elapsed,done,times.Length),px,w,h);await System.Windows.Threading.Dispatcher.Yield(System.Windows.Threading.DispatcherPriority.Background);
   }
   if(encoder is not null){progressOverlay.Hint="Finishing the MP4 video…";await encoder.CompleteAsync(renderCts!.Token);}
   var proof=new{Complete=true,Kind=video?"work_area_mp4":"work_area_png_sequence",SourceReplaySha256=ReplayClip.ExpectedReplaySha256,SceneSha256=gpu.SourceScene.SourceSha256,StartMs=start,EndMs=end,EndExclusive=true,Fps=rate.FfmpegValue,FrameTimesMs=times,Camera=authored?"shot":"player",Player=authored?-1:who,Width=w,Height=h,AudioSource=mix is null?null:new{Kind="user_attached_recording",mix.SourceSha256,mix.AudibleFrames},Composition=settings,Renderer=traced?"software_compute_path_tracer":"raster",Samples=samples,TraceMetrics=traced?gpu.TraceMetrics:null,MovieSha256=video?ProjectSession.Hash(output):null};
   SceneObjectProof.Write(video?output+".json":Path.Combine(output,"proof.json"),proof,settings.Objects,animatedKeys);
   LastRenderPath=output;EndRender($"{kind} saved in {Format(watch.Elapsed)}: {output}",true,true);if(RenderSettings.OpenFolderWhenDone)OpenFolder(output);return output;
  }
  catch(OperationCanceledException){gpu.CancelTrace();LastRenderPath=!video?output:null;EndRender(video?"Render cancelled. No incomplete MP4 was published.":"Render cancelled. Finished PNG frames are kept.",false,!video&&output is not null);return null;}
  catch(Exception error){LastRenderPath=output is not null&&(File.Exists(output)||Directory.Exists(output))?output:null;EndRender("Render stopped: "+error.Message,false,LastRenderPath is not null);return null;}
  finally{if(encoder is not null)await encoder.DisposeAsync();if(audioPath is not null&&File.Exists(audioPath))File.Delete(audioPath);}
 }
 internal async Task<string?> RenderCampathAsync()
 {
  var keys=editor.Active.Keys;if(keys.Count<2){status.Text="A campath needs at least 2 keys to render.";return null;}
  var fps=RenderSettings.Fps;var frames=ReplaySequenceExport.CampathFrameTimes(keys[0].TimeMs,keys[^1].TimeMs,fps).Length;int w=RenderSettings.ExportWidth,h=RenderSettings.ExportHeight;var spp=Math.Max(1,RenderSettings.Samples);var traced=RenderSettings.PathTraced;
  if(!BeginRender("Rendering "+editor.Active.Name,$"{frames} frames · {fps} fps · {w}×{h} · {RenderLabel}","Frame"))return null;
  var watch=Stopwatch.StartNew();byte[]? last=null;var done=0;
  try
  {
   if(lookPreview is { } preview)await preview.CancelAndWaitAsync();
   Directory.CreateDirectory(RenderSettings.OutputFolder);gpu.AuthoredCamera=true;gpu.BeginExposureSequence(1d/fps);
   var folder=await editor.ExportAsync(this,RenderSettings.OutputFolder,fps,(d,total)=>{done=d;progressOverlay.Report(d,total,"Frame",watch.Elapsed,Remaining(watch.Elapsed,d,total),last,w,h);},renderCts!.Token,
    async f=>{var px=await gpu.CaptureExportFrameAsync(f with{FirstPersonWeapon=false},w,h,renderCts!.Token,includeFirstPersonOverlay:false,traced?n=>Dispatcher.BeginInvoke(()=>progressOverlay.Hint=SampleHint(done,frames,n,spp,watch.Elapsed)):null);last=px;return px;},CampathInfo(keys[0].TimeMs,keys[^1].TimeMs));
   LastRenderPath=folder;EndRender($"Campath rendered in {Format(watch.Elapsed)}: {folder}",true,true);if(RenderSettings.OpenFolderWhenDone)OpenFolder(folder);return folder;
  }
  catch(OperationCanceledException){gpu.CancelTrace();LastRenderPath=editor.LastExportFolder;EndRender("Render cancelled. Finished frames are kept.",false,editor.LastExportFolder is not null);return null;}
  catch(Exception error){EndRender("Render stopped: "+error.Message,false,false);return null;}
 }
 internal async Task<string?> RenderPovAsync(long start,long end,bool? withCrosshair=null)
 {
  var who=player;var pl=match.Players[who];var fps=RenderSettings.Fps;var times=ReplaySequenceExport.CampathFrameTimes(start,end,fps);int w=RenderSettings.ExportWidth,h=RenderSettings.ExportHeight;var cross=withCrosshair??project.Crosshair.Enabled;
  var spp=Math.Max(1,RenderSettings.Samples);var traced=RenderSettings.PathTraced;
  if(!BeginRender("Rendering "+pl.Label+" POV",$"{times.Length} frames · {fps} fps · {Clock(start)}–{Clock(end)} · {RenderLabel}","Frame"))return null;
  var watch=Stopwatch.StartNew();string? folder=null;Task? pending=null;
  try
  {
   if(lookPreview is { } preview)await preview.CancelAndWaitAsync();
   Directory.CreateDirectory(RenderSettings.OutputFolder);folder=Path.Combine(RenderSettings.OutputFolder,$"MVM Player POV {TimelineInk.Agent(pl.Label)} {TimelineInk.Tag(pl.Label).TrimStart('#')} {DateTime.Now:yyyyMMdd-HHmmss}-{Guid.NewGuid().ToString("N")[..6]}");Directory.CreateDirectory(folder);
   gpu.AuthoredCamera=false;gpu.BeginExposureSequence(1d/fps);// the recorded POV, whatever tab the render was started from
   var rows=new (long T,string Pov,bool Weapon,bool Cross,string Sha)[times.Length];
   for(var i=0;i<times.Length;i++)
   {
    renderCts!.Token.ThrowIfCancellationRequested();var t=times[i];var frame=GeneralPovWeapon.ForPresentation(clip.SeekPov(match,who,t,project.PlayerCameraFov));var index=i;
    var px=await gpu.CaptureExportFrameAsync(frame,w,h,renderCts.Token,includeFirstPersonOverlay:frame.FirstPersonWeapon,traced?n=>Dispatcher.BeginInvoke(()=>progressOverlay.Hint=SampleHint(index,times.Length,n,spp,watch.Elapsed)):null);
    var weaponDrawn=frame.FirstPersonWeapon&&gpu.ViewmodelAssetSequence is not null&&!(traced&&Environment.GetEnvironmentVariable("MVM_RENDER_NO_VIEWMODEL")=="1");var c=cross&&frame.Pov!=PovKind.None;if(c)CrosshairRaster.Draw(px,w,h,CrosshairStyle.ValorantDefault);
    if(pending is not null)await pending;// one PNG encode in flight on a worker while the GPU renders the next frame
    var file=Path.Combine(folder,$"frame-{i:0000}.png");var pov=frame.Pov.ToString();
    pending=Task.Run(()=>{var bytes=EncodePng(px,w,h);File.WriteAllBytes(file+".tmp",bytes);File.Move(file+".tmp",file);rows[index]=(t,pov,weaponDrawn,c,Convert.ToHexString(SHA256.HashData(bytes)).ToLowerInvariant());});
    progressOverlay.Report(i+1,times.Length,"Frame",watch.Elapsed,Remaining(watch.Elapsed,i+1,times.Length),px,w,h);await System.Windows.Threading.Dispatcher.Yield(System.Windows.Threading.DispatcherPriority.Background);
   }
   if(pending is not null)await pending;pending=null;
   var proof=new{Complete=true,Kind="exported_recorded_player_pov",LiveCapture=false,Player=pl.Label,PlayerIsRecording=pl.IsRecordingPlayer,SourceReplaySha256=ReplayClip.ExpectedReplaySha256,MatchDataSha256=MatchData.MatchDataSha256,PlayerTracksSha256=MatchData.TracksSha256,SceneSha256=gpu.SourceScene.SourceSha256,
    StartMs=start,EndMs=end,Fps=fps,Width=w,Height=h,Shading=traced?$"path_traced_{RenderSettings.Samples}spp_denoised":"raster",CrosshairNote=cross?CrosshairOverlay.Note:null,
    Scope="The player's recorded camera. Recorder spans keep their validated viewmodel; other known weapons use reconstructed camera-relative gun poses. Weapon=true means a weapon was drawn; Pov describes source coverage. Pov=None frames hold the last recorded camera.",
    Frames=rows.Select((r,i)=>new{Index=i,TimeMs=r.T,Pov=r.Pov,Weapon=r.Weapon,Crosshair=r.Cross,Sha256=r.Sha}).ToArray()};
   SceneObjectProof.Write(Path.Combine(folder,"proof.json"),proof,RenderSettings.Composition.Objects,RenderSettings.Composition.Objects is {Count:>0}?sceneKeys.Export():null);
   LastRenderPath=folder;EndRender($"Player POV rendered in {Format(watch.Elapsed)}: {folder}",true,true);if(RenderSettings.OpenFolderWhenDone)OpenFolder(folder);return folder;
  }
  catch(OperationCanceledException){if(pending is not null)try{await pending;}catch(Exception){}gpu.CancelTrace();LastRenderPath=folder;EndRender("Render cancelled. Finished frames are kept; no proof was written.",false,folder is not null);return null;}
  catch(Exception error){if(pending is not null)try{await pending;}catch(Exception){}EndRender("Render stopped: "+error.Message,false,false);return null;}
 }
 static string Format(TimeSpan t)=>RenderSettings.Duration(t.TotalSeconds);
 static byte[] EncodePng(byte[] bgra,int w,int h){var bitmap=BitmapSource.Create(w,h,96,96,PixelFormats.Bgra32,null,bgra,w*4);bitmap.Freeze();var encoder=new PngBitmapEncoder();encoder.Frames.Add(BitmapFrame.Create(bitmap));using var ms=new MemoryStream();encoder.Save(ms);return ms.ToArray();}
}
static class TaskForget
{
 // Fire-and-forget for UI entry points: failures reach the window's status bar instead of vanishing.
 internal static void Forget(this Task task,Window owner)=>task.ContinueWith(t=>{if(t.Exception is { } e){var m=e.GetBaseException().Message;if(owner is StudioWindow s)s.ReportError(m);else if(!NativePlacement.Offscreen)MessageBox.Show(owner,m,"VALORANT Movie Maker");}},TaskScheduler.FromCurrentSynchronizationContext());
}
// Opens the studio editor for the validated replay (whole-match data) with a project session (or an untitled project).
static class StudioLauncher
{
 internal static async Task<StudioWindow> CreateAsync(string replayPath,CineProjectStore store,CineProjectSession? session,string? importShot=null)
 {
  System.Windows.Media.RenderOptions.ProcessRenderMode=System.Windows.Interop.RenderMode.SoftwareOnly;
  // Parallel startup (startup pass): the GLB import, actor and renderer inputs start before the replay check; MVM_STARTUP_LEGACY=1 = old order.
  InitProfile.Mark("open replay");var import=ReplayViewerLauncher.StartLoads(true);var clip=await ReplayClip.OpenReplayAsync(replayPath);InitProfile.Mark("replay opened");
  var matchTask=Task.Run(MatchData.LoadBundled);var scene=await ReplayViewerLauncher.LoadSceneAsync(clip,import);InitProfile.Mark("scene loaded");GpuWorldRenderer.PrefetchLeaves(scene);var match=await matchTask;InitProfile.Mark("match data loaded");
  var project=session?.Project??CineProject.CreateNew("Untitled project",ReplayClip.ExpectedReplaySha256,replayPath);
  var window=new StudioWindow(clip,match,scene,store,session,project);InitProfile.Mark("viewer built");
  if(importShot is not null){try{window.Editor.Add(ReplayCinematicTake.ImportShot(importShot,clip));}catch(Exception error){_=window.Dispatcher.BeginInvoke(()=>MessageBox.Show(window,"Could not import the shot camera: "+error.Message));}}
  return window;
 }
 // Facts shown on the loader's demo card. Length, rounds, players and kills are recorded; "Pearl" is the public name of the map codename Pitt.
 internal static DemoInfo Bundled()
 {
  var path=ReplayViewerLauncher.BundledReplay;var size=File.Exists(path)?new FileInfo(path).Length:0;
  return new DemoInfo(path,"Pearl (Pitt) · partial B Site","Owned replay · build 13.08",[("Length","16:56"),("Rounds","9"),("Players","10"),("Kills","70"),("First-person spans","175 s (16)"),("File",$"{size/1048576d:0.0} MB")],File.Exists(path),File.Exists(path)?null:"The bundled replay is missing.");
 }
 internal static DemoInfo Inspect(string path)
 {
  try
  {
   if(!File.Exists(path))return new(path,Path.GetFileName(path),"Missing file",[],false,"The file does not exist.");
   string sha;using(var s=File.OpenRead(path))sha=Convert.ToHexString(SHA256.HashData(s)).ToLowerInvariant();
   return sha==ReplayClip.ExpectedReplaySha256?Bundled() with{Path=path}:new(path,Path.GetFileName(path),"VALORANT replay",[("SHA-256",sha[..12]+"…")],false,"Not supported yet: this build only opens the one validated replay (other demos need their own map and data pass).");
  }
  catch(Exception error){return new(path,Path.GetFileName(path),"Unreadable",[],false,error.Message);}
 }
}
// Normal launch: the start screen (own thread) -> open or create a project -> studio editor, with the loading screen kept above the
// editor until its first GPU frame. A direct .mvmcine / .mvmshot.json argument skips the Home page. "Close project" returns here.
static class StudioStartup
{
 // A project named on the start screen is written at once, so it exists (and stays in Recent) even if the editor is closed unedited.
 // A new project starts with the default Look and Scene presets when the user chose them (Look > Preset menu); otherwise it is unchanged.
 internal static CineProjectSession CreateProject(CineProjectStore store,string folder,string name,string demoPath)
 {
  var s=store.Create(folder,name,ReplayClip.ExpectedReplaySha256,demoPath,MatchData.ExpectedDurationMs);var (look,applied,problems)=LookPresets.NewProjectDefaults();
  if(applied.Count>0)s.Project.Composition=CompositionState.Merge(s.Project.Composition,look);s.Save(DateTimeOffset.Now);
  LookPresets.LastNewProjectNote=problems.Count>0?"Default preset not applied: "+string.Join("; ",problems):applied.Count>0?"New project uses the default "+string.Join(" and ",applied.Select(a=>a.Replace(":"," preset “",StringComparison.Ordinal)+"”"))+".":null;return s;
 }
 internal static Task RunAsync(Application app,string? argument)=>RunAsync(app,argument,code=>app.Shutdown(code),null);
 // exit and opened are for checks: they replace Shutdown and run once the editor shows its first frame.
 internal static async Task RunAsync(Application app,string? argument,Action<int> exit,Func<StudioWindow,Task>? opened)
 {
  app.ShutdownMode=ShutdownMode.OnExplicitShutdown;var store=LoaderLaunch.Store;var bundled=StudioLauncher.Bundled();const StringComparison ic=StringComparison.OrdinalIgnoreCase;
  string? projectArg=argument?.EndsWith(CineProjectStore.Extension,ic)==true?argument:null,shotArg=argument?.EndsWith(".mvmshot.json",ic)==true?argument:null,demoArg=argument?.EndsWith(".vrf",ic)==true?argument:null;
  var studioOpen=false;Action onClosed=()=>app.Dispatcher.BeginInvoke(()=>{if(!studioOpen)exit(0);});LoaderLaunch.Closed+=onClosed;
  try{await Loop();}finally{LoaderLaunch.Closed-=onClosed;}
  async Task Loop()
  {
  var direct=projectArg is not null||shotArg is not null;string? pendingError=null;var fallback=false;
  while(true)
  {
   LoaderChoice? choice;
   if(direct){choice=new LoaderChoice(bundled.Path,projectArg,null,null);direct=false;}
   else
   {
    var demos=new List<DemoInfo>{bundled};if(demoArg is not null&&!string.Equals(Path.GetFullPath(demoArg),Path.GetFullPath(bundled.Path),ic))demos.Insert(0,StudioLauncher.Inspect(demoArg));
    try{var shown=LoaderLaunch.ShowAsync(demos,StudioLauncher.Inspect);if(pendingError is not null){LoaderLaunch.Fail(pendingError);pendingError=null;}choice=await shown;}
    catch(OperationCanceledException){return;}
    catch(InvalidOperationException){choice=new LoaderChoice(bundled.Path,null,null,null);fallback=true;}// the start screen could not open: go straight to the bundled replay
    if(choice is null){exit(0);return;}
   }
   StudioWindow? window=null;
   try
   {
    var demo=StudioLauncher.Inspect(choice.DemoPath);if(!demo.Supported)throw new InvalidDataException(demo.UnsupportedReason??"This demo is not supported.");
    CineProjectSession? session=null;
    if(choice.ProjectPath is not null)session=store.Open(choice.ProjectPath,MatchData.ExpectedDurationMs);
    else if(choice.NewProjectName is not null)session=CreateProject(store,choice.NewProjectFolder??store.ProjectsFolder,choice.NewProjectName,choice.DemoPath);
    if(session is not null&&session.Project.Demo.Sha256!=ReplayClip.ExpectedReplaySha256)throw new InvalidDataException("This project belongs to a different demo.");
    LoaderLaunch.BeginLoading(session?.Project.Name??"Opening the replay");
    window=await StudioLauncher.CreateAsync(choice.DemoPath,store,session,shotArg);shotArg=null;
    if(NativePlacement.Offscreen){window.ShowActivated=false;window.WindowStartupLocation=WindowStartupLocation.Manual;window.Left=NativePlacement.Left;window.Top=NativePlacement.Top;}else window.WindowStartupLocation=WindowStartupLocation.CenterScreen;
    var closed=new TaskCompletionSource();window.Closed+=(s,e)=>closed.TrySetResult();
    if(LoaderLaunch.IsOpen)LoaderLaunch.KeepAbove(window);window.Show();studioOpen=true;
    for(var i=0;i<1200&&window.Gpu.RenderCallbacks<2&&window.GpuFailure is null;i++)await Task.Delay(50);
    if(window.GpuFailure is { } gpuError)throw new InvalidOperationException("The renderer could not start: "+gpuError.Message);
    if(window.Gpu.RenderCallbacks<2)throw new TimeoutException("The renderer did not draw a first frame in 60 s.");
    InitProfile.Mark("first frame");if(session is not null)store.TryTouch(session.PathName,session.Project);
    await LoaderLaunch.FinishAsync();if(opened is not null)await opened(window);
    await closed.Task;studioOpen=false;
    if(!window.ReturnToStart){exit(0);return;}
   }
   catch(Exception error)
   {
    if(window is not null){studioOpen=false;window.AbortOpen();}
    if(fallback&&!LoaderLaunch.IsOpen){if(!NativePlacement.Offscreen)MessageBox.Show("Could not open VALORANT Movie Maker: "+error.Message,"VALORANT Movie Maker",MessageBoxButton.OK,MessageBoxImage.Error);exit(1);return;}
    if(LoaderLaunch.IsOpen){LoaderLaunch.Fail("Could not open: "+error.Message);}else pendingError="Could not open: "+error.Message;
   }
  }
  }
 }
}
