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
 readonly SequencerTimeline seq=new();readonly PlayersStrip strip=new();readonly CameraTabs tabs=new();readonly CrosshairOverlay crosshair=new();readonly PlayerTagsOverlay tags=new();readonly RenderProgressOverlay progressOverlay=new();
 readonly Grid viewport,viewportHost;readonly TextBlock status=new(),readout=new(),modeChip=new(),viewportTip=new(),povBanner=new(),roundLabel=new(),lensLabel=new(),playerInfo=new(),replayInfo=new(),renderSummary=new(),toastText=new(),keyHeader=new();
 readonly Border hint,banner,toast;readonly TextBox timeField=new(){Width=96};readonly TextBox[] poseFields=new TextBox[6];readonly Slider lens=new(){Minimum=10,Maximum=150,SmallChange=1,LargeChange=5,IsMoveToPointEnabled=true},flySpeed=new(){Minimum=Math.Log(10),Maximum=Math.Log(20000),IsMoveToPointEnabled=true};
 readonly ComboBox campaths=new(){MinWidth=150},interp=new(){Margin=new(0,0,0,8)};readonly StackPanel keyRows=new();readonly Button playButton,followButton,renderButton;readonly TextBlock playGlyph=Glyph(""),pauseGlyph=Glyph(""),flySpeedText=new();
 readonly CheckBox showTags=new(){Content="Player tags (recorded positions)",IsChecked=true},showCrosshair=new(){Content="Crosshair (VALORANT default)"};
 readonly ColumnDefinition leftColumn,rightColumn;readonly RowDefinition timelineRow;readonly UIElement[] sidePanels;readonly FrameworkElement[] lockable;readonly Button[] speedButtons;readonly Menu menu;
 int tab;int player;long time;bool playing;double speed=1;readonly Stopwatch clock=new();long playFrom;bool pathPlayback;CameraPose? cinematicReturn;
 CameraPose freePose=new(0,0,0,0,0,0,PovFov);bool followPath;string? selectedKeyId;bool dirty;bool rendering;CancellationTokenSource? renderCts;bool uiHidden;bool updating;Window? infoWindow;
 bool looking,flyMode;Point lastMouse;Point? lockScreen;FrameworkElement? captured;readonly HashSet<Key> held=[];bool flying;readonly Stopwatch flyClock=new();Vector3D flyVelocity;double rollVelocity;
 readonly Action keybindsChanged;string lastTitle="";
 internal ReplayFrame? Current {get;private set;}
 internal int Tab=>tab;internal int SelectedPlayer=>player;internal long TimeMs=>time;internal bool IsPlaying=>playing;internal bool FollowPath=>followPath;internal CameraPose FreePose=>freePose;internal bool IsRendering=>rendering;internal bool FlyMode=>flyMode;
 internal CinematicShotEditor Editor=>editor;internal GpuReplayViewport Gpu=>gpu;internal CineProject Project=>project;internal CineProjectSession? Session=>session;internal bool Dirty=>dirty;internal string StatusText=>status.Text;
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
  editor=NewEditor();ApplyProject(project,false);
  var muted=Res("Muted",140,140,140);
  var root=new Grid();Content=root;
  foreach(var h in new[]{GridLength.Auto,GridLength.Auto,new GridLength(1,GridUnitType.Star),new GridLength(4)})root.RowDefinitions.Add(new(){Height=h});
  timelineRow=new RowDefinition{Height=new GridLength(300),MinHeight=150};root.RowDefinitions.Add(timelineRow);root.RowDefinitions.Add(new(){Height=GridLength.Auto});
  // ---- menu
  menu=new Menu{Padding=new(4,2,4,2)};Grid.SetRow(menu,0);root.Children.Add(menu);
  MenuItem Item(string header,string gesture,Action action){var m=new MenuItem{Header=header,InputGestureText=gesture};m.Click+=(s,e)=>Act(action);return m;}
  MenuItem Top(string header,params object[] items){var m=new MenuItem{Header=header};foreach(var i in items)m.Items.Add(i);menu.Items.Add(m);return m;}
  string G(KeyAction a)=>Keybinds.Describe(a);
  var recent=new MenuItem{Header="Open recent"};recent.Items.Add(new MenuItem{Header="(loading…)",IsEnabled=false});recent.SubmenuOpened+=async(s,e)=>{if(e.OriginalSource!=recent)return;await FillRecentAsync(recent);};
  Top("File",Item("New project…","",NewProject),Item("Open project…","",OpenProject),recent,new Separator(),Item("Save project","Ctrl+S",()=>SaveProject()),Item("Save project as…","",()=>SaveProjectAs()),new Separator(),
   Item("Import shot camera (.mvmshot.json)…","",ImportShot),new Separator(),Item("Close project (start screen)","",CloseToStart),Item("Exit","Alt+F4",Close));
  Top("Edit",Item("Undo","Ctrl+Z",()=>{editor.Undo();Note(editor.LastMessage);}),Item("Redo","Ctrl+Y",()=>{editor.Redo();Note(editor.LastMessage);}),new Separator(),Item("Add / update key at playhead",G(KeyAction.AddKey),AddKey),Item("Delete key",G(KeyAction.DeleteKey),DeleteKey),
   Item("Previous key",G(KeyAction.PreviousKey),()=>JumpKey(-1)),Item("Next key",G(KeyAction.NextKey),()=>JumpKey(1)),new Separator(),Item("New campath","",()=>editor.NewShot()),Item("Duplicate campath","",()=>editor.Duplicate()),Item("Rename campath…","",RenameCampath),Item("Delete campath","",()=>editor.DeleteActive()),
   new Separator(),Item("Controls & keybinds…","F1",ShowKeybinds));
  Top("View",Item("Shot camera","",()=>SetTab(0)),Item("Player camera","",()=>SetTab(1)),Item("Shot camera from this player's view","",TakeOverFromPlayer),new Separator(),Item("Fly mode / hide panels","Tab",ToggleUi),Item("Fit timeline to this round","F",FitRound),Item("Show every player's row","",()=>seq.PlayersExpanded=!seq.PlayersExpanded));
  Top("Render",Item("Render…","F12",()=>RenderAsync().Forget(this)),Item("Render current frame (last settings)","Ctrl+F12",()=>RenderStillAsync().Forget(this)));
  Top("Help",Item("Controls & keybinds","F1",ShowKeybinds),Item("Replay info and limits","I",ShowInfo));
  // ---- toolbar
  var toolbar=new DockPanel{Background=Res("PanelHeader",38,38,38),LastChildFill=false};var toolbarBorder=new Border{Child=toolbar,BorderBrush=Res("Divider",10,10,10),BorderThickness=new(0,1,0,1),Padding=new(6,3,6,3)};Grid.SetRow(toolbarBorder,1);root.Children.Add(toolbarBorder);
  var left=new StackPanel{Orientation=Orientation.Horizontal};DockPanel.SetDock(left,Dock.Left);toolbar.Children.Add(left);var right=new StackPanel{Orientation=Orientation.Horizontal};DockPanel.SetDock(right,Dock.Right);toolbar.Children.Add(right);
  tabs.Selected=tab;tabs.SelectionChanged+=i=>{if(!updating)Act(()=>SetTab(i));};tabs.SetToolTip(0,"Your own free camera: fly with RMB + WASD (or Tab for fly mode); "+G(KeyAction.AddKey)+" drops a key while the replay keeps playing");tabs.SetToolTip(1,"The selected player's recorded view");left.Children.Add(tabs);
  left.Children.Add(new Border{Width=1,Background=Res("Line",56,56,56),Margin=new(10,2,10,2)});
  var campathTools=new StackPanel{Orientation=Orientation.Horizontal};left.Children.Add(campathTools);
  campathTools.Children.Add(new TextBlock{Text="Campath",Foreground=muted,VerticalAlignment=VerticalAlignment.Center,Margin=new(0,0,6,0)});campathTools.Children.Add(campaths);
  campaths.SelectionChanged+=(s,e)=>{if(!updating&&campaths.SelectedItem is ComboBoxItem {Tag:string id})Act(()=>{editor.Select(id);selectedKeyId=null;});};
  Button Tool(object content,string tip,Action action,string? style="Tool"){var b=new Button{Content=content,ToolTip=tip,Margin=new(2,0,0,0)};if(style is not null)b.Style=TryFindResource(style) as Style;b.Click+=(s,e)=>Act(action);return b;}
  campathTools.Children.Add(Tool(Glyph(""),"New campath",()=>editor.NewShot()));campathTools.Children.Add(Tool(Glyph(""),"Duplicate campath",()=>editor.Duplicate()));campathTools.Children.Add(Tool(Glyph(""),"Rename campath",RenameCampath));campathTools.Children.Add(Tool(Glyph(""),"Delete campath",()=>editor.DeleteActive()));
  campathTools.Children.Add(Tool(IconLabel("","Play cinematic",Res("Play",76,194,90)),"Play the active campath from its first key ("+G(KeyAction.PlayPath)+"); "+G(KeyAction.Stop)+" stops and gives the free camera back",PlayCinematic));
  renderButton=Tool(IconLabel("","Render…",Brushes.White),"Render a still or an image sequence (F12)",()=>RenderAsync().Forget(this),"Primary");right.Children.Add(renderButton);
  right.Children.Add(Tool(Glyph(""),"Controls & keybinds (F1)",ShowKeybinds));right.Children.Add(Tool(Glyph(""),"Replay info and limits (I)",ShowInfo));
  // ---- main: campaths | viewport | details
  var main=new Grid();Grid.SetRow(main,2);root.Children.Add(main);
  leftColumn=new ColumnDefinition{Width=new GridLength(270),MinWidth=180};rightColumn=new ColumnDefinition{Width=new GridLength(320),MinWidth=230};
  main.ColumnDefinitions.Add(leftColumn);main.ColumnDefinitions.Add(new(){Width=new GridLength(4)});main.ColumnDefinitions.Add(new(){Width=new GridLength(1,GridUnitType.Star)});main.ColumnDefinitions.Add(new(){Width=new GridLength(4)});main.ColumnDefinitions.Add(rightColumn);
  var ls=new GridSplitter{HorizontalAlignment=HorizontalAlignment.Stretch,ResizeBehavior=GridResizeBehavior.PreviousAndNext};Grid.SetColumn(ls,1);main.Children.Add(ls);var rs=new GridSplitter{HorizontalAlignment=HorizontalAlignment.Stretch,ResizeBehavior=GridResizeBehavior.PreviousAndNext};Grid.SetColumn(rs,3);main.Children.Add(rs);
  Border Panel(string title,UIElement content){var head=new Border{Background=Res("PanelHeader",38,38,38),Padding=new(10,6,10,6),BorderBrush=Res("Divider",10,10,10),BorderThickness=new(0,0,0,1),Child=new TextBlock{Text=title,FontWeight=FontWeights.SemiBold}};var dock=new DockPanel();DockPanel.SetDock(head,Dock.Top);dock.Children.Add(head);dock.Children.Add(new ScrollViewer{Content=content,VerticalScrollBarVisibility=ScrollBarVisibility.Auto,HorizontalScrollBarVisibility=ScrollBarVisibility.Disabled});return new Border{Background=Res("Panel",28,28,28),Child=dock};}
  var campathPanel=new StackPanel{Margin=new(10,8,10,8)};
  campathPanel.Children.Add(new TextBlock{Text=$"Fly with the right mouse button + WASD, or press Tab for fly mode (no button needed). Space up, Ctrl down, {G(KeyAction.RollLeft)} / {G(KeyAction.RollRight)} tilt. {G(KeyAction.AddKey)} drops a key at the current replay time: the replay keeps playing, so keep flying and drop the next one. {G(KeyAction.PlayPath)} plays the campath, {G(KeyAction.Stop)} stops it.",TextWrapping=TextWrapping.Wrap,Foreground=muted,FontSize=11.5,Margin=new(0,0,0,8)});
  var keyButtons=new UniformGrid{Columns=3,Margin=new(0,0,0,6)};keyButtons.Children.Add(Tool("◀ Prev",G(KeyAction.PreviousKey),()=>JumpKey(-1),null));keyButtons.Children.Add(Tool("Next ▶",G(KeyAction.NextKey),()=>JumpKey(1),null));keyButtons.Children.Add(Tool("Delete",G(KeyAction.DeleteKey),DeleteKey,null));campathPanel.Children.Add(keyButtons);
  var addButton=Tool(IconLabel("","Add / update key here",Brushes.White),G(KeyAction.AddKey),AddKey,"Primary");addButton.HorizontalAlignment=HorizontalAlignment.Stretch;addButton.Margin=new(0,0,0,8);campathPanel.Children.Add(addButton);
  interp.ItemsSource=new[]{"Smooth (spline)","Linear","Ease in / out"};interp.SelectionChanged+=(s,e)=>{if(!updating&&interp.SelectedIndex>=0)Act(()=>editor.SetInterpolation(interp.SelectedIndex switch{1=>CameraInterpolation.Linear,2=>CameraInterpolation.EaseInOut,_=>CameraInterpolation.Spline}));};
  campathPanel.Children.Add(new TextBlock{Text="Motion between keys",Foreground=muted,FontSize=11});campathPanel.Children.Add(interp);
  keyHeader.FontSize=11;keyHeader.Foreground=muted;campathPanel.Children.Add(keyHeader);campathPanel.Children.Add(keyRows);
  var leftPanel=Panel("Campaths",campathPanel);Grid.SetColumn(leftPanel,0);main.Children.Add(leftPanel);
  viewportHost=new Grid{Background=new SolidColorBrush(Color.FromRgb(8,8,8)),ClipToBounds=true};Grid.SetColumn(viewportHost,2);main.Children.Add(viewportHost);
  viewport=new Grid{HorizontalAlignment=HorizontalAlignment.Center,VerticalAlignment=VerticalAlignment.Center,ClipToBounds=true};viewportHost.Children.Add(viewport);
  gpu=new GpuReplayViewport(scene,authoredCamera:tab==0);gpu.UseMinimalChrome();gpu.Failed+=error=>{GpuFailure=error;status.Text="GPU preview stopped: "+error.Message;status.ToolTip=error.ToString();};viewport.Children.Add(gpu);
  tags.IsHitTestVisible=false;viewport.Children.Add(tags);crosshair.IsHitTestVisible=false;viewport.Children.Add(crosshair);
  modeChip.FontWeight=FontWeights.SemiBold;modeChip.FontSize=11;modeChip.Foreground=Brushes.White;viewportTip.FontSize=11;viewportTip.Foreground=new SolidColorBrush(Color.FromArgb(220,220,220,220));viewportTip.Margin=new(10,0,0,0);
  hint=new Border{Background=new SolidColorBrush(Color.FromArgb(150,0,0,0)),CornerRadius=new(3),Padding=new(8,4,8,4),Margin=new(8),HorizontalAlignment=HorizontalAlignment.Left,VerticalAlignment=VerticalAlignment.Top,IsHitTestVisible=false,Child=new StackPanel{Orientation=Orientation.Horizontal,Children={modeChip,viewportTip}}};viewport.Children.Add(hint);
  povBanner.Foreground=Brushes.White;povBanner.FontSize=13;povBanner.TextWrapping=TextWrapping.Wrap;povBanner.TextAlignment=TextAlignment.Center;
  banner=new Border{Background=new SolidColorBrush(Color.FromArgb(185,10,10,10)),CornerRadius=new(4),Padding=new(16,10,16,10),HorizontalAlignment=HorizontalAlignment.Center,VerticalAlignment=VerticalAlignment.Center,MaxWidth=560,IsHitTestVisible=false,Child=povBanner,Visibility=Visibility.Collapsed};viewport.Children.Add(banner);
  toastText.Foreground=Brushes.White;toastText.FontSize=15;toastText.FontWeight=FontWeights.SemiBold;
  toast=new Border{Background=new SolidColorBrush(Color.FromArgb(200,14,112,224)),CornerRadius=new(4),Padding=new(14,7,14,7),Margin=new(0,0,0,24),HorizontalAlignment=HorizontalAlignment.Center,VerticalAlignment=VerticalAlignment.Bottom,IsHitTestVisible=false,Child=toastText,Opacity=0};viewport.Children.Add(toast);
  viewport.Children.Add(progressOverlay);progressOverlay.CancelRequested+=()=>{renderCts?.Cancel();gpu.CancelTrace();};progressOverlay.OpenFolderRequested+=()=>OpenFolder(LastRenderPath);
  viewportHost.SizeChanged+=(s,e)=>{var w=e.NewSize.Width;var h=e.NewSize.Height;var vw=Math.Max(16,Math.Min(w,h*16/9d));viewport.Width=vw;viewport.Height=vw*9/16;Refresh();};
  // details
  var details=new StackPanel();var rightPanel=Panel("Details",details);Grid.SetColumn(rightPanel,4);main.Children.Add(rightPanel);
  var poseGrid=new Grid{Margin=new(0,0,0,4)};poseGrid.ColumnDefinitions.Add(new(){Width=new GridLength(64)});for(var c=0;c<3;c++)poseGrid.ColumnDefinitions.Add(new());poseGrid.RowDefinitions.Add(new());poseGrid.RowDefinitions.Add(new(){Height=new GridLength(6)});poseGrid.RowDefinitions.Add(new());
  string[] axis=["X","Y","Z","Pitch","Yaw","Roll (tilt)"];
  for(var i=0;i<6;i++){var r=i<3?0:2;if(i%3==0){var label=new TextBlock{Text=i==0?"Location":"Rotation",Foreground=muted,VerticalAlignment=VerticalAlignment.Center};Grid.SetRow(label,r);poseGrid.Children.Add(label);}var f=new TextBox{ToolTip=axis[i]+(i<3?" (cm)":" (degrees)")+" · Enter applies, Esc reverts",Margin=new(0,0,i%3==2?0:3,0)};Grid.SetRow(f,r);Grid.SetColumn(f,1+i%3);poseGrid.Children.Add(f);poseFields[i]=f;f.KeyDown+=(s,e)=>{if(e.Key==Key.Enter){CommitPose();Keyboard.ClearFocus();UpdateReadouts();e.Handled=true;}else if(e.Key==Key.Escape){Keyboard.ClearFocus();UpdateReadouts();e.Handled=true;}};}
  lensLabel.Foreground=muted;lensLabel.Margin=new(0,8,0,2);lens.ValueChanged+=(s,e)=>{if(!updating)Act(()=>MoveFree(ShownPose() with{Fov=e.NewValue}));};
  details.Children.Add(new Expander{Header="Camera",Content=new StackPanel{Children={poseGrid,lensLabel,lens}}});
  flySpeedText.Foreground=muted;flySpeedText.Margin=new(0,0,0,2);flySpeed.ValueChanged+=(s,e)=>{if(updating)return;Keybinds.FlySpeedCmS=Math.Exp(e.NewValue);SyncSpeedText();};
  followButton=Tool("Follow campath: off","On: the camera shows the campath at the playhead instead of your free camera ("+G(KeyAction.ResetToPath)+" turns it on, "+G(KeyAction.Stop)+" or flying turns it off)",()=>SetFollow(!followPath),null);followButton.HorizontalAlignment=HorizontalAlignment.Stretch;followButton.Margin=new(0,6,0,0);
  details.Children.Add(new Expander{Header="Free camera",Content=new StackPanel{Children={flySpeedText,flySpeed,followButton}}});
  playerInfo.TextWrapping=TextWrapping.Wrap;playerInfo.FontSize=11.5;details.Children.Add(new Expander{Header="Player",Content=playerInfo});
  showTags.Checked+=(s,e)=>Refresh();showTags.Unchecked+=(s,e)=>Refresh();showCrosshair.Checked+=(s,e)=>{if(updating)return;project.Crosshair.Enabled=true;dirty=true;Refresh();};showCrosshair.Unchecked+=(s,e)=>{if(updating)return;project.Crosshair.Enabled=false;dirty=true;Refresh();};
  var bodyNote=actorShown?"Only Clove (#968) has a recovered body, 7:38.8–7:50.2 (run/idle pose and facing inferred). Tags mark every player's recorded position.":"Player bodies are off in this launch (MVM_SOURCE_ACTOR_968 not set). Tags mark every player's recorded position.";
  details.Children.Add(new Expander{Header="View",Content=new StackPanel{Children={showTags,new TextBlock{Text=bodyNote,TextWrapping=TextWrapping.Wrap,Foreground=muted,FontSize=11,Margin=new(21,0,0,6)},showCrosshair,new TextBlock{Text=CrosshairOverlay.Note,TextWrapping=TextWrapping.Wrap,Foreground=muted,FontSize=11,Margin=new(21,0,0,0)}}}});
  replayInfo.TextWrapping=TextWrapping.Wrap;replayInfo.FontSize=11.5;details.Children.Add(new Expander{Header="Replay",Content=replayInfo});
  renderSummary.TextWrapping=TextWrapping.Wrap;renderSummary.FontSize=11.5;renderSummary.Margin=new(0,0,0,6);var renderMore=Tool("Render…","F12",()=>RenderAsync().Forget(this),null);renderMore.HorizontalAlignment=HorizontalAlignment.Stretch;details.Children.Add(new Expander{Header="Render",Content=new StackPanel{Children={renderSummary,renderMore}}});
  // ---- timeline
  var tsplit=new GridSplitter{HorizontalAlignment=HorizontalAlignment.Stretch,VerticalAlignment=VerticalAlignment.Stretch,ResizeDirection=GridResizeDirection.Rows,ResizeBehavior=GridResizeBehavior.PreviousAndNext};Grid.SetRow(tsplit,3);root.Children.Add(tsplit);
  var tpanel=new DockPanel{Background=Res("Panel",28,28,28)};Grid.SetRow(tpanel,4);root.Children.Add(tpanel);
  var transport=new DockPanel{Background=Res("PanelHeader",38,38,38),LastChildFill=false};var tb=new Border{Child=transport,Padding=new(6,3,6,3),BorderBrush=Res("Divider",10,10,10),BorderThickness=new(0,0,0,1)};DockPanel.SetDock(tb,Dock.Top);tpanel.Children.Add(tb);
  var tl=new StackPanel{Orientation=Orientation.Horizontal};DockPanel.SetDock(tl,Dock.Left);transport.Children.Add(tl);
  tl.Children.Add(Tool(Glyph(""),"Round start",()=>SeekTo(match.RoundAt(time)?.StartMs??0)));tl.Children.Add(Tool(Glyph(""),"Previous key ("+G(KeyAction.PreviousKey)+")",()=>JumpKey(-1)));
  playButton=Tool(playGlyph,"Play / pause ("+G(KeyAction.PlayPause)+"; Space in the Player camera)",TogglePlay);playButton.Foreground=Res("Play",76,194,90);tl.Children.Add(playButton);
  tl.Children.Add(Tool(Glyph(""),"Next key ("+G(KeyAction.NextKey)+")",()=>JumpKey(1)));tl.Children.Add(Tool(Glyph(""),"Round end",()=>SeekTo(match.RoundAt(time)?.EndMs??match.DurationMs)));
  timeField.Margin=new(10,0,4,0);timeField.ToolTip="Replay time (m:ss.fff or seconds); Enter jumps, Esc reverts";timeField.KeyDown+=(s,e)=>{if(e.Key==Key.Enter){if(ParseTime(timeField.Text) is long t)Act(()=>SeekTo(t));else status.Text="Type a time like 7:42.5 or 462.5.";Keyboard.ClearFocus();UpdateReadouts();e.Handled=true;}else if(e.Key==Key.Escape){Keyboard.ClearFocus();UpdateReadouts();e.Handled=true;}};tl.Children.Add(timeField);
  roundLabel.Foreground=muted;roundLabel.VerticalAlignment=VerticalAlignment.Center;roundLabel.Margin=new(4,0,12,0);tl.Children.Add(roundLabel);
  double[] speeds=[.25,.5,1,2,4];speedButtons=new Button[speeds.Length];for(var i=0;i<speeds.Length;i++){var v=speeds[i];speedButtons[i]=Tool(v<1?$"{v:0.##}x":$"{v:0}x","Playback speed",()=>SetSpeed(v));speedButtons[i].MinWidth=34;tl.Children.Add(speedButtons[i]);}
  var tr=new StackPanel{Orientation=Orientation.Horizontal};DockPanel.SetDock(tr,Dock.Right);transport.Children.Add(tr);
  tr.Children.Add(new TextBlock{Text="Wheel zoom · right-drag pan · drag a key to move it · double-click fit",Foreground=muted,FontSize=11,VerticalAlignment=VerticalAlignment.Center,Margin=new(0,0,10,0)});
  tr.Children.Add(Tool(IconLabel("","Players"),"Show a row for every player",()=>seq.PlayersExpanded=!seq.PlayersExpanded));tr.Children.Add(Tool(IconLabel("","Fit round"),"Fit the timeline to this round (F)",FitRound));
  strip.Height=40;strip.Margin=new(0,2,0,2);DockPanel.SetDock(strip,Dock.Top);tpanel.Children.Add(strip);
  tpanel.Children.Add(new ScrollViewer{Content=seq,VerticalScrollBarVisibility=ScrollBarVisibility.Auto,HorizontalScrollBarVisibility=ScrollBarVisibility.Disabled});
  // ---- status bar
  var sb=new DockPanel{Background=Res("PanelHeader",38,38,38)};var sbb=new Border{Child=sb,Padding=new(8,3,8,3),BorderBrush=Res("Divider",10,10,10),BorderThickness=new(0,1,0,0)};Grid.SetRow(sbb,5);root.Children.Add(sbb);
  readout.FontSize=11;readout.Foreground=muted;readout.TextTrimming=TextTrimming.CharacterEllipsis;readout.MaxWidth=760;DockPanel.SetDock(readout,Dock.Right);sb.Children.Add(readout);status.FontSize=11.5;status.TextTrimming=TextTrimming.CharacterEllipsis;sb.Children.Add(status);
  sidePanels=[leftPanel,ls,rightPanel,rs,tsplit,tpanel];lockable=[menu,toolbarBorder,leftPanel,rightPanel,tpanel];
  // ---- timeline data
  seq.SetRange(0,match.DurationMs,true);seq.SetMatch(TimelineFeed.Rounds(match),TimelineFeed.Players(match),TimelineFeed.Markers(match),player);strip.SetPlayers(TimelineFeed.Players(match),player);
  seq.Scrub+=ms=>Act(()=>SeekTo(ms));seq.KeyClicked+=i=>Act(()=>GoToKey(i));seq.KeyMoved+=(i,ms)=>Act(()=>{editor.MoveKey(i,ms);selectedKeyId=editor.LastKeyId??selectedKeyId;RebuildKeys();Note(editor.LastMessage);});seq.KeyContext+=i=>Act(()=>KeyMenu(i));
  seq.MarkerClicked+=m=>Act(()=>{if(m.Player!=player&&m.OtherPlayer!=player&&m.Player>=0)SelectPlayer(m.Player);SeekTo(Math.Max(0,m.TimeMs-2000));});seq.PlayerSelected+=i=>Act(()=>SelectPlayer(i));strip.PlayerSelected+=i=>Act(()=>SelectPlayer(i));
  editor.Changed+=OnEditorChanged;keybindsChanged=()=>Dispatcher.BeginInvoke(()=>{SyncSpeed();UpdateReadouts();});Keybinds.Changed+=keybindsChanged;
  // ---- input
  PreviewKeyDown+=OnKeyDown;PreviewKeyUp+=(s,e)=>{if(held.Remove(Keybinds.RealKey(e)))e.Handled=true;};PreviewMouseDown+=OnMouseButton;
  var surface=gpu.RenderSurface;
  surface.PreviewMouseDown+=(s,e)=>LeaveFields();
  surface.MouseRightButtonDown+=(s,e)=>{if(rendering)return;if(flyMode){e.Handled=true;return;}if(tab==1)Act(TakeOverFromPlayer);BeginLook(surface,e.GetPosition(surface),false);e.Handled=true;};
  surface.MouseRightButtonUp+=(s,e)=>{if(looking&&!flyMode){EndLook();e.Handled=true;}};surface.LostMouseCapture+=(s,e)=>{if(looking)EndLook();};surface.MouseMove+=(s,e)=>{if(looking)ProcessLook(e.GetPosition(surface),e.RightButton==MouseButtonState.Pressed);};
  surface.MouseWheel+=(s,e)=>{if(tab!=0||rendering)return;Act(()=>{var p=ShownPose();MoveFree(p with{Fov=Math.Clamp(p.Fov-e.Delta/120d*2,10,150)});});e.Handled=true;};
  Deactivated+=(s,e)=>{EndLook();StopFly();};Closing+=OnClosing;Closed+=(s,e)=>{StopPlayback();StopFly();Keybinds.Changed-=keybindsChanged;editor.Changed-=OnEditorChanged;infoWindow?.Close();gpu.Stop();};
  if(Keybinds.LoadWarning is { } warning)status.Text=warning;
  SyncSpeed();RebuildCampaths();SetTabCore(tab);FitRound();
 }
 CinematicShotEditor NewEditor()=>new(project.Shots,ReplayClip.ExpectedReplaySha256,match.DurationMs,t=>clip.SeekWorld(match,t) with{MotionEvidence="authored campath camera over the recorded world (no player weapon layer)"});
 // Applies a project's saved state (used at start and when another project is opened in this window).
 void ApplyProject(CineProject p,bool rebuild)
 {
  player=p.SelectedPlayer>=0&&p.SelectedPlayer<match.Players.Count?p.SelectedPlayer:match.RecordingPlayer;tab=p.ActiveTab==CineProject.TabPlayer?1:0;
  time=Math.Clamp(p.PlayheadMs>0?p.PlayheadMs:460000,0,match.DurationMs);freePose=match.PovCameraOrLastValid(match.RecordingPlayer,time,PovFov).Pose;followPath=false;pathPlayback=false;selectedKeyId=null;
  RenderSettings.Quality=Math.Clamp(p.Render.Quality,0,RenderSettings.Qualities.Length-1);RenderSettings.Size=NativePlacement.Offscreen?0:Math.Clamp(p.Render.Size,0,RenderSettings.Sizes.Length-1);RenderSettings.Rate=Math.Clamp(p.Render.Rate,0,RenderSettings.Rates.Length-1);
  RenderSettings.Look=Math.Clamp(p.Render.Look,0,RenderSettings.Looks.Length-1);RenderSettings.Focus=Math.Clamp(p.Render.Focus,0,RenderSettings.Focuses.Length-1);if(!NativePlacement.Offscreen)RenderSettings.OutputFolder=string.IsNullOrWhiteSpace(p.Render.OutputFolder)?RenderSettings.DefaultOutputFolder:p.Render.OutputFolder;cinematicReturn=null;
  updating=true;try{showCrosshair.IsChecked=p.Crosshair.Enabled;}finally{updating=false;}
  if(p.ActiveShotId is { } id&&editor.Shots.Any(s=>s.Id==id))editor.Select(id);
  if(!rebuild)return;
  seq.SelectedPlayer=player;strip.SetPlayers(TimelineFeed.Players(match),player);RebuildCampaths();SetTabCore(tab);FitRound();dirty=false;UpdateReadouts();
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
 ReplayFrame FrameAt(long t)=>tab==1?clip.SeekPov(match,player,t,PovFov):clip.SeekWorld(match,t) with{Camera=ShotPose(t)};
 internal void SeekTo(long t){if(rendering)return;t=Math.Clamp(t,0,match.DurationMs);if(playing){playFrom=t;clock.Restart();}SetTime(t);}
 void SetTime(long t){time=Math.Clamp(t,0,match.DurationMs);Refresh();}
 internal void Refresh()
 {
  if(rendering)return;
  try{Current=FrameAt(time);gpu.SetReplayFrame(Current);}catch(Exception error){status.Text=error.Message;return;}
  var f=Current;var ow=viewport.ActualWidth;var oh=viewport.ActualHeight;
  crosshair.Visibility=tab==1&&showCrosshair.IsChecked==true&&f.Pov!=PovKind.None?Visibility.Visible:Visibility.Collapsed;
  if(tab==0&&showTags.IsChecked==true&&ow>0){tags.Visibility=Visibility.Visible;tags.Update(f.Camera,ow,oh,match.Tags(time));}else if(tags.Visibility==Visibility.Visible){tags.Visibility=Visibility.Collapsed;tags.Clear();}
  var noPov=tab==1&&f.Pov==PovKind.None;banner.Visibility=noPov?Visibility.Visible:Visibility.Collapsed;
  if(noPov)povBanner.Text=$"No recorded POV for {match.Players[player].Label} at {Clock(time)} (dead, between rounds or no movement samples). The view holds their last recorded camera.";
  seq.Playhead=time;UpdateReadouts();
 }
 void UpdateReadouts()
 {
  updating=true;
  try
  {
   if(!timeField.IsKeyboardFocusWithin)timeField.Text=Clock(time);var round=match.RoundAt(time);var roundText=round is null?"before round 1":$"Round {round.Number} of {match.Rounds.Count}";if(roundLabel.Text!=roundText)roundLabel.Text=roundText;
   var pose=Current?.Camera??freePose;double[] v=[pose.X,pose.Y,pose.Z,pose.Pitch,pose.Yaw,pose.Roll];for(var i=0;i<6;i++){if(!poseFields[i].IsKeyboardFocusWithin)poseFields[i].Text=v[i].ToString(i<3?"0.0":"0.00",System.Globalization.CultureInfo.InvariantCulture);poseFields[i].IsReadOnly=tab!=0;}
   lens.Value=Math.Clamp(pose.Fov,lens.Minimum,lens.Maximum);lens.IsEnabled=tab==0;var focal=18/Math.Tan(Math.Max(1,pose.Fov)*Math.PI/360);lensLabel.Text=$"Field of view {pose.Fov:0.#}°  ·  {focal:0} mm lens";
   var p=match.Players[player];var kills=match.Kills.Count(k=>k.Killer==player);var deaths=match.Kills.Count(k=>k.Victim==player);var band=match.PovKindAt(player,time);
   var agent=p.AgentNameInferred?$"{p.AgentName} (display name inferred from the codename)":p.AgentName==p.AgentCodename?$"{p.AgentName} (agent codename; display name not resolved in this build)":p.AgentName;
   playerInfo.Text=$"{p.Label}{(p.IsRecordingPlayer?"  ·  recording player":"")}\nAgent: {agent}  ·  Team {p.Team}{(p.TeamInferred?" (inferred)":"")}\nKills {kills}  ·  Deaths {deaths}\nPlayer camera now: {(band switch{PovKind.CameraAndWeapon=>"POV + weapon (validated span)",PovKind.CameraOnly=>"camera only (weapon not rebuilt)",_=>"no recorded POV"})}";
   var f=Current;var camera=tab==1?$"Camera: {f?.MotionEvidence}":followPath?$"Camera: campath {editor.Active.Name} (authored)":"Camera: your free camera (authored)";
   replayInfo.Text=f is null?"":$"{Clock(time)}  ·  {(round is null?"before round 1":$"round {round.Number}")}\n{(tab==1?$"Weapon: {f.Equipment}{(f.Magazine>=0?$" ({f.Magazine}/{f.Reserve})":"")}":"Shot camera (no player weapon layer)")}\n{camera}\nMap: partial B Site extraction; players outside it appear as tags only.";
   var q=RenderSettings.Quality;renderSummary.Text=$"{RenderSettings.Qualities[q].Label} · {RenderSettings.Sizes[RenderSettings.Size].Label}"+(q>0?$" · {RenderSettings.Looks[RenderSettings.Look]} look":"")+$"\n{RenderSettings.Qualities[q].Detail}";
   modeChip.Text=tab==0?"SHOT CAMERA · "+editor.Active.Name.ToUpperInvariant():"PLAYER CAMERA · "+TimelineInk.Agent(p.Label).ToUpperInvariant()+" "+TimelineInk.Tag(p.Label);
   var add=Keybinds.Describe(KeyAction.AddKey);
   viewportTip.Text=tab==0?(flyMode?$"Fly mode · mouse looks · {Keybinds.Describe(KeyAction.ToggleUi)} or Esc to leave":followPath?"Following the campath · fly or "+Keybinds.Describe(KeyAction.Stop)+" to take over":playing?"Replay playing · RMB + WASD flies · "+add+" drops a key":"RMB + WASD to fly (Tab: fly mode) · "+add+" drops a key"):band switch{PovKind.CameraAndWeapon=>"Recorded view + weapon",PovKind.CameraOnly=>"Recorded camera only · weapon not rebuilt here",_=>"No recorded POV here"};
   followButton.Content=followPath?"Follow campath: on":"Follow campath: off";
   var glyph=playing?pauseGlyph:playGlyph;if(!ReferenceEquals(playButton.Content,glyph))playButton.Content=glyph;
   var title=$"{(dirty?"* ":"")}{project.Name} — VALORANT Movie Maker";if(title!=lastTitle){Title=title;lastTitle=title;}
   readout.Text=$"{Clock(time)} · {(tab==0?editor.Active.Name+" · "+Plural(editor.Active.Keys.Count,"key"):p.Label+" · "+(f?.Equipment??""))} · speed {speed:0.##}x";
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
  if(rendering)return;var view=tab==1&&Current is { } f?f.Camera:clip.SeekPov(match,player,time,PovFov).Camera;
  freePose=view with{Fov=Math.Clamp(view.Fov,10,150),Roll=0};followPath=false;pathPlayback=false;cinematicReturn=null;if(tab!=0)SetTabCore(0);else Refresh();dirty=true;
  status.Text="Shot camera starts from "+match.Players[player].Label+"'s recorded view.";
 }
 void MoveFree(CameraPose pose)
 {
  if(tab!=0||rendering)return;if(followPath){followPath=false;pathPlayback=false;cinematicReturn=null;}
  CameraMath.ValidatePose(pose);freePose=pose;if(!playing)Refresh();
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
  if(rendering)return;if(time>=match.DurationMs)time=0;playFrom=time;clock.Restart();if(!playing){playing=true;CompositionTarget.Rendering+=OnPlaybackFrame;}UpdateReadouts();
 }
 internal void StopPlayback(){if(!playing)return;playing=false;pathPlayback=false;CompositionTarget.Rendering-=OnPlaybackFrame;clock.Stop();UpdateReadouts();}
 long lastAdvance=-1;
 void OnPlaybackFrame(object? sender,EventArgs e)
 {
  var elapsed=clock.ElapsedMilliseconds;if(elapsed==lastAdvance)return;lastAdvance=elapsed;var t=playFrom+(long)Math.Round(elapsed*speed);
  var end=pathPlayback&&editor.Active.Keys.Count>=2?editor.Active.Keys[^1].TimeMs:match.DurationMs;if(t>=end){SetTime(end);var path=pathPlayback;StopPlayback();if(path)status.Text="Campath finished. "+Keybinds.Describe(KeyAction.Stop)+" gives the free camera back.";return;}SetTime(t);
 }
 void SetSpeed(double v){speed=v;if(playing){playFrom=time;clock.Restart();}double[] all=[.25,.5,1,2,4];for(var i=0;i<speedButtons.Length;i++)speedButtons[i].FontWeight=Math.Abs(all[i]-v)<1e-9?FontWeights.Bold:FontWeights.Normal;UpdateReadouts();}
 internal void PlayCinematic()
 {
  if(rendering)return;if(editor.Active.Keys.Count<2){status.Text="A campath needs at least 2 keys to play: fly and press "+Keybinds.Describe(KeyAction.AddKey)+" at two moments.";return;}
  if(tab!=0){SetTabCore(0);dirty=true;}if(!followPath)cinematicReturn=freePose;followPath=true;pathPlayback=true;StopPlaybackOnly();time=editor.Active.Keys[0].TimeMs;StartPlayback();status.Text="Playing "+editor.Active.Name+".";
 }
 void StopPlaybackOnly(){if(!playing)return;playing=false;CompositionTarget.Rendering-=OnPlaybackFrame;clock.Stop();}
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
  dirty=true;if(selectedKeyId is not null&&editor.Active.Keys.All(k=>k.Id!=selectedKeyId))selectedKeyId=null;RebuildCampaths();RebuildKeys();
  if(followPath&&editor.Active.Keys.Count==0)followPath=false;Refresh();
 }
 void RebuildCampaths()
 {
  updating=true;
  try
  {
   campaths.Items.Clear();foreach(var s in editor.Shots)campaths.Items.Add(new ComboBoxItem{Content=$"{s.Name}  ({Plural(s.Keys.Count,"key")})",Tag=s.Id});campaths.SelectedIndex=editor.ActiveIndex;project.ActiveShotId=editor.Active.Id;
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
   foreach(var (text,w) in new[]{($"◆ Camera {i+1:00}",1.4),(Clock(k.TimeMs),1.4),($"{k.Fov:0.#}°",.8),($"{k.Roll:0.#}°",.8)}){row.ColumnDefinitions.Add(new(){Width=new GridLength(w,GridUnitType.Star)});var t=new TextBlock{Text=text,FontSize=11.5,Padding=new(2)};if(row.Children.Count==0)t.Foreground=Res("Key",240,163,48);Grid.SetColumn(t,row.Children.Count);row.Children.Add(t);}
   row.ToolTip="Click: go to this key · right-click: options (columns: time, FOV, tilt)";row.MouseLeftButtonUp+=(s,e)=>Act(()=>GoToKey(index));row.MouseRightButtonUp+=(s,e)=>{Act(()=>KeyMenu(index));e.Handled=true;};keyRows.Children.Add(row);
  }
  seq.SetKeys(keys,editor.Active.Name,selected);UpdateReadouts();
 }
 string? Prompt(string title,string label,string value,string action)
 {
  var box=new TextBox{Text=value,Margin=new(16,4,16,10)};var ok=new Button{Content=action,IsDefault=true,Style=TryFindResource("Primary") as Style,MinWidth=90,Margin=new(6,0,0,0)};var cancel=new Button{Content="Cancel",IsCancel=true,MinWidth=90};
  var w=new Window{Owner=this,Title=title,Width=380,SizeToContent=SizeToContent.Height,ResizeMode=ResizeMode.NoResize,Background=Res("Panel",28,28,28),WindowStartupLocation=WindowStartupLocation.CenterOwner,ShowInTaskbar=false,
   Content=new StackPanel{Children={new TextBlock{Text=label,Margin=new(16,14,16,0)},box,new StackPanel{Orientation=Orientation.Horizontal,HorizontalAlignment=HorizontalAlignment.Right,Margin=new(16,0,16,14),Children={cancel,ok}}}}};
  DarkTitle(w);ok.Click+=(s,e)=>w.DialogResult=true;w.Loaded+=(s,e)=>{box.Focus();box.SelectAll();};return w.ShowDialog()==true?box.Text:null;
 }
 void RenameCampath(){if(Prompt("Rename campath","Campath name",editor.Active.Name,"Rename") is { } name)Act(()=>{editor.Rename(name);Note(editor.LastMessage);});}
 void ImportShot()
 {
  var picker=new Microsoft.Win32.OpenFileDialog{Title="Import shot camera",Filter="Shot camera (*.mvmshot.json)|*.mvmshot.json"};if(picker.ShowDialog(this)!=true)return;
  Act(()=>{var shot=ReplayCinematicTake.ImportShot(picker.FileName,clip);editor.Add(shot);Note(editor.LastMessage);});
 }
 // ---- input
 bool Typing=>Keyboard.FocusedElement is TextBoxBase or PasswordBox;
 void OnKeyDown(object sender,KeyEventArgs e)
 {
  var key=Keybinds.RealKey(e);var mods=e.KeyboardDevice.Modifiers;
  if(key==Key.Escape)
  {
   if(Typing)return;e.Handled=true;
   if(flyMode)ToggleUi();else if(looking)EndLook();else if(rendering)progressOverlay.RequestCancel();else if(progressOverlay.Visibility==Visibility.Visible&&!progressOverlay.IsRunning)progressOverlay.Hide();else if(followPath||pathPlayback)StopAndRestore();
   return;
  }
  if(Typing||rendering)return;
  if((looking||flyMode)&&key is Key.LeftAlt or Key.RightAlt)e.Handled=true;
  if(tab==1&&key==Key.Space&&mods==ModifierKeys.None){if(!e.IsRepeat)TogglePlay();e.Handled=true;return;}
  var fired=Keybinds.Fired(key,mods,looking||flyMode);
  foreach(var a in fired){if(Keybinds.IsHoldAction(a)){if(tab==0){if(!e.IsRepeat)held.Add(key);StartFly();}}else if(!e.IsRepeat)Dispatch(a);}
  if(fired.Length>0)e.Handled=true;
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
   case KeyAction.Save:SaveProject();break;case KeyAction.FitTimeline:FitRound();break;case KeyAction.Undo:editor.Undo();Note(editor.LastMessage);break;case KeyAction.Redo:editor.Redo();Note(editor.LastMessage);break;
  }});
 }
 void SyncSpeed(){updating=true;try{flySpeed.Value=Math.Log(Math.Clamp(Keybinds.FlySpeedCmS,10,20000));}finally{updating=false;}SyncSpeedText();}
 void SyncSpeedText()=>flySpeedText.Text=$"Fly speed {Keybinds.FlySpeedCmS:0} cm/s  ({Keybinds.Describe(KeyAction.SpeedUp)} / {Keybinds.Describe(KeyAction.SpeedDown)})";
 internal void BeginLook(FrameworkElement surface,Point at,bool fly)
 {
  if(rendering||tab!=0)return;flyMode=fly;looking=surface.CaptureMouse();captured=looking?surface:null;lastMouse=at;
  if(looking&&!NativePlacement.Offscreen){Mouse.OverrideCursor=Cursors.None;lockScreen=surface.PointToScreen(at);if(fly){SetCursorPos((int)Math.Round(lockScreen.Value.X),(int)Math.Round(lockScreen.Value.Y));lastMouse=surface.PointFromScreen(lockScreen.Value);}}
  flyMode=fly&&(looking||NativePlacement.Offscreen);// off-screen windows cannot capture the mouse; the mode is still entered so checks can see it
 }
 // Leaving fly mode by any route (Esc, Tab, losing the mouse, switching windows) brings the panels back.
 void EndLook(bool restorePanels=true){var wasFly=flyMode;looking=false;flyMode=false;lockScreen=null;Mouse.OverrideCursor=null;if(captured is {IsMouseCaptured:true} c)c.ReleaseMouseCapture();captured=null;if(wasFly&&restorePanels&&uiHidden)SetPanels(false);}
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
 internal void StartFly(){if(flying||rendering)return;flying=true;flyClock.Restart();CompositionTarget.Rendering+=OnFly;}
 internal void StopFly(){held.Clear();flyVelocity=default;rollVelocity=0;if(!flying)return;flying=false;CompositionTarget.Rendering-=OnFly;}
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
 // ---- panels and dialogs
 // Tab = panel toggle: hides the panels; in the Shot camera it also enters fly mode (mouse looks without holding a button,
 // cursor hidden; Ctrl/Alt/Shift steer). Tab or Esc leaves it.
 void ToggleUi()
 {
  if(!uiHidden){SetPanels(true);if(tab==0&&!rendering){var s=gpu.RenderSurface;UpdateLayout();BeginLook(s,new Point(s.ActualWidth/2,s.ActualHeight/2),true);hint.Visibility=flyMode?Visibility.Visible:Visibility.Collapsed;}}
  else{if(flyMode)EndLook(false);SetPanels(false);}
  UpdateReadouts();
 }
 void SetPanels(bool hidden)
 {
  uiHidden=hidden;var v=hidden?Visibility.Collapsed:Visibility.Visible;foreach(var p in sidePanels)p.Visibility=v;leftColumn.Width=hidden?new GridLength(0):new GridLength(270);rightColumn.Width=hidden?new GridLength(0):new GridLength(320);leftColumn.MinWidth=hidden?0:180;rightColumn.MinWidth=hidden?0:230;timelineRow.Height=hidden?new GridLength(0):new GridLength(300);timelineRow.MinHeight=hidden?0:150;hint.Visibility=v;
 }
 void ShowKeybinds(){var d=new KeybindsDialog(this);if(NativePlacement.Offscreen){d.WindowStartupLocation=WindowStartupLocation.Manual;d.Left=NativePlacement.Left;d.Top=NativePlacement.Top;}d.ShowDialog();SyncSpeed();UpdateReadouts();}
 void ShowInfo()
 {
  if(infoWindow is not null){infoWindow.Activate();return;}var rec=match.Players[match.RecordingPlayer];
  var text=$"Recorded data, whole match (0:00–{Clock(match.DurationMs)}): 9 rounds, 10 players, 70 kills.\n\n"+
   $"Player camera: {rec.Label} (the recording player) has the full first-person view with the weapon only in 16 validated spans (175 s). Everywhere else, and for every other player, the view is the recorded camera only; the weapon is not rebuilt. Where a player is dead, between rounds or has no movement samples there is no POV.\n\n"+
   "Shot camera: your own (authored) camera over the recorded world. Players are shown as tags at their recorded positions; "+(actorShown?"only Clove (#968) has a recovered body, 7:38.8–7:50.2 (run/idle pose and facing inferred).":"bodies are off in this launch.")+"\n\n"+
   "Agent names: Gekko, Sova, Reyna, Jett, Clove, Iso and Sage come from codenames; the codename-only agent (Iris) is shown as a codename. Teams are inferred from spawn side and agree with every kill. Player names are not decoded. The crosshair is VALORANT's default (the player's own settings are not in the replay). Weapon cosmetics are unverified. The map is a partial B Site extraction.";
  infoWindow=new Window{Owner=this,Title="Replay info and limits",Width=560,Height=460,Background=Res("Panel",28,28,28),ShowInTaskbar=false,WindowStartupLocation=WindowStartupLocation.CenterOwner,Content=new ScrollViewer{Content=new TextBlock{Text=text,TextWrapping=TextWrapping.Wrap,Margin=new(16)}}};DarkTitle(infoWindow);
  if(NativePlacement.Offscreen){infoWindow.WindowStartupLocation=WindowStartupLocation.Manual;infoWindow.Left=NativePlacement.Left;infoWindow.Top=NativePlacement.Top;}infoWindow.Closed+=(s,e)=>infoWindow=null;infoWindow.Show();
 }
 void OpenFolder(string? path){if(path is null||NativePlacement.Offscreen)return;try{Process.Start(new ProcessStartInfo("explorer.exe",File.Exists(path)?$"/select,\"{path}\"":$"\"{path}\""){UseShellExecute=true});}catch(Exception){}}
 // ---- project
 internal bool SaveProject()
 {
  if(rendering)return false;if(session is null)return SaveProjectAs();
  try{Capture(session.Project);session.Save(DateTimeOffset.Now);dirty=false;SaveThumbnailAsync(session).Forget(this);store.TryTouch(session.PathName,session.Project);status.Text="Project saved: "+session.PathName;UpdateReadouts();return true;}
  catch(Exception error){status.Text="Project not saved: "+error.Message;status.ToolTip=error.Message;return false;}
 }
 internal bool SaveProjectAs(string? forcedPath=null)
 {
  if(rendering)return false;var path=forcedPath;
  if(path is null){var picker=new Microsoft.Win32.SaveFileDialog{Title="Save project",Filter="VALORANT Movie Maker project (*.mvmcine)|*.mvmcine",FileName=project.Name,InitialDirectory=store.ProjectsFolder,OverwritePrompt=false};if(picker.ShowDialog(this)!=true)return false;path=picker.FileName;}
  path=Path.GetFullPath(path);if(!path.EndsWith(CineProjectStore.Extension,StringComparison.OrdinalIgnoreCase))path+=CineProjectStore.Extension;
  if(session is not null&&string.Equals(path,Path.GetFullPath(session.PathName),StringComparison.OrdinalIgnoreCase))return SaveProject();
  if(File.Exists(path)){status.Text="A project with that name already exists there. Choose a new name (projects are never overwritten).";return false;}
  try
  {
   var created=store.Create(Path.GetDirectoryName(path)!,Path.GetFileNameWithoutExtension(path),ReplayClip.ExpectedReplaySha256,project.Demo.PathHint,match.DurationMs);var target=created.Project;
   target.Shots.Clear();target.Shots.AddRange(project.Shots.Select(s=>JsonSerializer.Deserialize<CameraShot>(JsonSerializer.Serialize(s))!));target.Notes=project.Notes;var active=editor.Active.Id;
   Rebind(created,target);if(editor.Shots.Any(s=>s.Id==active))editor.Select(active);Capture(target);created.Save(DateTimeOffset.Now);dirty=false;SaveThumbnailAsync(created).Forget(this);store.TryTouch(created.PathName,target);
   RebuildCampaths();RebuildKeys();status.Text="Project saved: "+created.PathName;return true;
  }
  catch(Exception error){status.Text="Project not saved: "+error.Message;status.ToolTip=error.Message;return false;}
 }
 void Rebind(CineProjectSession? s,CineProject p){editor.Changed-=OnEditorChanged;session=s;project=p;editor=NewEditor();editor.Changed+=OnEditorChanged;selectedKeyId=null;}
 void Capture(CineProject p)
 {
  p.ActiveShotId=editor.Active.Id;p.PlayheadMs=time;p.ActiveTab=tab==0?CineProject.TabShot:CineProject.TabPlayer;p.SelectedPlayer=player;p.Crosshair.Enabled=showCrosshair.IsChecked==true;
  p.Render.Quality=RenderSettings.Quality;p.Render.Size=RenderSettings.Size;p.Render.Rate=RenderSettings.Rate;p.Render.Look=RenderSettings.Look;p.Render.Focus=RenderSettings.Focus;p.Render.OutputFolder=RenderSettings.OutputFolder;
 }
 async Task SaveThumbnailAsync(CineProjectSession s){try{var (pixels,w,h)=await gpu.CaptureGpuPixelsAsync().WaitAsync(TimeSpan.FromSeconds(10));s.SaveThumbnail(pixels,w,h);}catch(Exception){}}
 bool ConfirmDiscard()
 {
  if(!dirty||NativePlacement.Offscreen)return true;var answer=MessageBox.Show(this,$"Save changes to {project.Name}?","VALORANT Movie Maker",MessageBoxButton.YesNoCancel,MessageBoxImage.Question);
  return answer==MessageBoxResult.No||answer==MessageBoxResult.Yes&&SaveProject();
 }
 void SwitchTo(CineProjectSession s)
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
 internal async Task RenderAsync()
 {
  if(rendering)return;StopPlayback();var keys=editor.Active.Keys;var (pa,pb)=PovRange();var pl=match.Players[player];
  var dialog=new RenderDialog(this,keys.Count>=2?$"{editor.Active.Name} · {Clock(keys[0].TimeMs)}–{Clock(keys[^1].TimeMs)}":null,keys.Count>=2?keys[^1].TimeMs-keys[0].TimeMs:0,
   $"{TimelineInk.Agent(pl.Label)} {TimelineInk.Tag(pl.Label)} · {Clock(pa)}–{Clock(pb)} (visible timeline)",pb-pa,true,shotUnavailable:"Add at least 2 keys to the active campath first ("+Keybinds.Describe(KeyAction.AddKey)+").",
   windowDescription:"Image sequence of this player's recorded view over the visible part of the timeline (up to 2 minutes).",allowBoth:true,crosshairOption:project.Crosshair.Enabled,initial:tab==0&&keys.Count>=2?RenderDialog.Target.Shot:tab==1?RenderDialog.Target.Window:null);
  if(NativePlacement.Offscreen){dialog.WindowStartupLocation=WindowStartupLocation.Manual;dialog.Left=NativePlacement.Left;dialog.Top=NativePlacement.Top;}
  if(dialog.ShowDialog()!=true){UpdateReadouts();return;}dirty=true;UpdateReadouts();
  switch(dialog.Choice){case RenderDialog.Target.Still:await RenderStillAsync(dialog.IncludeCrosshair);break;case RenderDialog.Target.Shot:await RenderCampathAsync();break;default:await RenderPovAsync(pa,pb,dialog.IncludeCrosshair);break;}
 }
 bool BeginRender(string title,string subtitle,string unit)
 {
  if(rendering)return false;StopPlayback();StopFly();if(flyMode)ToggleUi();EndLook();rendering=true;renderCts=new();foreach(var c in lockable)c.IsEnabled=false;progressOverlay.Begin(title,subtitle,unit);return true;
 }
 void EndRender(string message,bool success,bool folder){progressOverlay.Hint=null;rendering=false;renderCts?.Dispose();renderCts=null;foreach(var c in lockable)c.IsEnabled=true;gpu.AuthoredCamera=tab==0;progressOverlay.End(message,success,folder);status.Text=message;Refresh();}
 static TimeSpan? Remaining(TimeSpan elapsed,double done,double total)=>done>0?TimeSpan.FromSeconds(elapsed.TotalSeconds/done*Math.Max(0,total-done)):null;
 static string SampleHint(int frame,int frames,int sample,int spp,TimeSpan elapsed){var done=frame+sample/(double)Math.Max(1,spp);var left=Remaining(elapsed,done,frames);return $"Frame {frame+1} of {frames} · sample {sample} of {spp}"+(left is { } l?$" · about {RenderSettings.Duration(l.TotalSeconds)} left":"");}
 internal async Task RenderStillAsync(bool? withCrosshair=null)
 {
  var frame=FrameAt(time);var stillTab=tab;var stillTime=time;var cross=(withCrosshair??project.Crosshair.Enabled)&&stillTab==1&&frame.Pov!=PovKind.None;int w=RenderSettings.ExportWidth,h=RenderSettings.ExportHeight;var spp=RenderSettings.Samples;
  if(!BeginRender("Rendering still",$"{Clock(stillTime)} · {(stillTab==0?editor.Active.Name:match.Players[player].Label)} · {w}×{h} · {RenderLabel}",RenderSettings.PathTraced?"Sample":"Frame"))return;
  var watch=Stopwatch.StartNew();
  try
  {
   var weapon=stillTab==1&&frame.FirstPersonWeapon;byte[] pixels;gpu.AuthoredCamera=!weapon&&stillTab==0;
   if(RenderSettings.PathTraced)pixels=await gpu.CapturePathTracedFrameAsync(frame,w,h,spp,n=>Dispatcher.BeginInvoke(()=>progressOverlay.Report(n,spp,"Sample",watch.Elapsed,Remaining(watch.Elapsed,n,spp),null,0,0)),weapon).WaitAsync(renderCts!.Token);
   else{progressOverlay.Report(0,1,"Frame",watch.Elapsed,null,null,0,0);pixels=await gpu.CaptureExportFrameAsync(frame,w,h,renderCts!.Token,includeFirstPersonOverlay:weapon);}
   if(cross)CrosshairRaster.Draw(pixels,w,h,CrosshairStyle.ValorantDefault);
   Directory.CreateDirectory(RenderSettings.OutputFolder);var file=Path.Combine(RenderSettings.OutputFolder,string.Create(System.Globalization.CultureInfo.InvariantCulture,$"MVM Still {stillTime/1000d:0.000}s {(stillTab==0?"Shot":"POV")} {RenderSettings.Qualities[RenderSettings.Quality].Label} {w}x{h} {DateTime.Now:yyyyMMdd-HHmmss-fff}.png"));
   File.WriteAllBytes(file+".tmp",EncodePng(pixels,w,h));File.Move(file+".tmp",file);LastRenderPath=file;progressOverlay.Report(1,1,"Frame",watch.Elapsed,TimeSpan.Zero,pixels,w,h);EndRender($"Still saved in {Format(watch.Elapsed)}: {file}",true,true);if(RenderSettings.OpenFolderWhenDone)OpenFolder(file);
  }
  catch(OperationCanceledException){gpu.CancelTrace();EndRender("Still render cancelled.",false,false);}
  catch(Exception error){EndRender("Still render stopped: "+error.Message,false,false);}
 }
 // What a campath frame really shows: the static scene plus, when enabled, actor 968's recorded root track (its pose is inferred).
 // Match data (tags, other players) is never drawn into exports.
 CampathRenderInfo CampathInfo(long start,long end)
 {
  var actor=actorShown&&start<=RecordedSecondActor.EndMs&&end>=RecordedSecondActor.StartMs;
  return new CampathRenderInfo(RenderSettings.PathTraced?"in_house_path_tracer":"opengl_preview_renderer_offscreen",actor?"static B Site scene + actor 968 recorded root track (run/idle pose and facing inferred); match data not drawn":"static B Site scene; match data not drawn",actor?RecordedSecondActor.TrackSha256:null,[],false,null,gpu.SourceScene.SourceSha256);
 }
 internal async Task<string?> RenderCampathAsync()
 {
  var keys=editor.Active.Keys;if(keys.Count<2){status.Text="A campath needs at least 2 keys to render.";return null;}
  var fps=RenderSettings.Fps;var frames=ReplaySequenceExport.CampathFrameTimes(keys[0].TimeMs,keys[^1].TimeMs,fps).Length;int w=RenderSettings.ExportWidth,h=RenderSettings.ExportHeight;var spp=Math.Max(1,RenderSettings.Samples);var traced=RenderSettings.PathTraced;
  if(!BeginRender("Rendering "+editor.Active.Name,$"{frames} frames · {fps} fps · {w}×{h} · {RenderLabel}","Frame"))return null;
  var watch=Stopwatch.StartNew();byte[]? last=null;var done=0;
  try
  {
   Directory.CreateDirectory(RenderSettings.OutputFolder);gpu.AuthoredCamera=true;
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
   Directory.CreateDirectory(RenderSettings.OutputFolder);folder=Path.Combine(RenderSettings.OutputFolder,$"MVM Player POV {TimelineInk.Agent(pl.Label)} {TimelineInk.Tag(pl.Label).TrimStart('#')} {DateTime.Now:yyyyMMdd-HHmmss}-{Guid.NewGuid().ToString("N")[..6]}");Directory.CreateDirectory(folder);
   gpu.AuthoredCamera=false;// the recorded POV, whatever tab the render was started from
   var rows=new (long T,string Pov,bool Weapon,bool Cross,string Sha)[times.Length];
   for(var i=0;i<times.Length;i++)
   {
    renderCts!.Token.ThrowIfCancellationRequested();var t=times[i];var frame=clip.SeekPov(match,who,t,PovFov);var index=i;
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
    Scope="The player's recorded camera. Weapon=true only where the first-person weapon was actually drawn (recording player inside a validated span); Pov=None frames hold the last recorded camera.",
    Frames=rows.Select((r,i)=>new{Index=i,TimeMs=r.T,Pov=r.Pov,Weapon=r.Weapon,Crosshair=r.Cross,Sha256=r.Sha}).ToArray()};
   NativeStage.WriteAtomicFile(Path.Combine(folder,"proof.json"),s=>JsonSerializer.Serialize(s,proof,new JsonSerializerOptions{WriteIndented=true}));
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
 internal static CineProjectSession CreateProject(CineProjectStore store,string folder,string name,string demoPath){var s=store.Create(folder,name,ReplayClip.ExpectedReplaySha256,demoPath,MatchData.ExpectedDurationMs);s.Save(DateTimeOffset.Now);return s;}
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
