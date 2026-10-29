using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
namespace ValorantMvm;
// Studio editor (UE5-style): menu bar, toolbar, Outliner (cameras, players, replay windows), letterboxed 16:9 viewport,
// Details (camera, keyframes, replay, render), Sequencer-style timeline and status bar. The shot camera (camera take) opens
// inside the same window and reuses this window's GPU renderer.
public sealed class NativeStageWindow : Window
{
 static string WindowList(ReplayClip clip)=>string.Join(", ",clip.SupportedSegments.Select(window=>FormattableString.Invariant($"{window.StartMs/1000d:0.000}-{window.EndMs/1000d:0.000} s")));
 [DllImport("user32.dll")]static extern bool SetCursorPos(int x,int y);
 readonly PreviewBridge? bridge;CameraShot shot;readonly Slider timeline,lens;readonly CheckBox cut;readonly TextBlock status=new();readonly TextBlock timeLabel,lensLabel,readoutLine;readonly Button play,pause,capture,save,export,cancelExport;readonly StackPanel tools;
 readonly Grid viewport,viewportHost;readonly Border hint;readonly StackPanel keyRows=new();bool uiHidden;
 readonly SequencerTimeline seq=new();readonly ListBox camerasList=new(),playersList=new(),windowsList=new();readonly TextBox timeField;readonly TextBox[] poseFields=new TextBox[6];
 readonly TextBlock modeChip,viewportTip,detailsMode,keyHint,replayInfo,renderSummary;readonly Button deleteKey,previousKey,nextKey,resetView;readonly ProgressBar progress;
 readonly ColumnDefinition leftColumn,rightColumn;readonly RowDefinition timelineRow;readonly UIElement[] sidePanels;bool updatingLists;Window? infoWindow;
 readonly ReplayClip? replay;readonly bool experimentalGpu,cinematicReplay,sharedGpu;readonly GltfScene? sourceScene;
 internal GpuReplayViewport? GpuViewport {get;private set;}
 public ReplayFrame? CurrentReplayFrame {get;private set;}
 internal bool IsCinematicReplay=>cinematicReplay;
 public bool IsPlaying=>timer.IsEnabled||renderingClockActive;
 internal long DiagnosticPlayRequestedFromMs {get;private set;}=-1;internal long DiagnosticPlayResumeMs {get;private set;}=-1;internal long DiagnosticPlayClockMs=>clock.ElapsedMilliseconds;
 internal int DiagnosticTickCount {get;private set;}
 internal int DiagnosticRenderingAdvances {get;private set;}
 internal List<double> DiagnosticTickDurations {get;}=[];
 internal string DiagnosticTimerPriority=>Environment.GetEnvironmentVariable("MVM_PROFILE_TIMER_NORMAL")=="1"?"ExplicitNormal":"DefaultConstructor";
 internal double DiagnosticTimerIntervalMs=>timer.Interval.TotalMilliseconds;
 internal double LastShotOpenMs {get;private set;}
 readonly bool diagnosticTicks=Environment.GetEnvironmentVariable("MVM_PROFILE_TICKS")=="1";
 readonly bool profileRenderingClock=Environment.GetEnvironmentVariable("MVM_PLAYBACK_TIMER")!="1";
 internal bool ProfileRenderingClock=>profileRenderingClock;
 readonly Stopwatch clock=new();readonly DispatcherTimer timer=Environment.GetEnvironmentVariable("MVM_PROFILE_TIMER_NORMAL")=="1"?new DispatcherTimer(DispatcherPriority.Normal){Interval=TimeSpan.FromMilliseconds(1000d/30)}:new DispatcherTimer(){Interval=TimeSpan.FromMilliseconds(1000d/30)};
 bool renderingClockActive;long lastRenderingAdvanceMs;
 bool updating,navigating,exporting,looking;long resume;Point lastMouse;Point? lockScreen;FrameworkElement? capturedSurface;CancellationTokenSource? exportCancellation;string? gpuFallbackReason;Action? unwireGpuSurface;
 public NativeStage Stage {get;}
 public bool HasUncapturedView=>navigating;
 internal string StatusText=>status.Text;
 internal string? GpuFailureDetail=>status.ToolTip?.ToString();
 Brush Brush(string key,byte r,byte g,byte b)=>TryFindResource(key) as Brush??new SolidColorBrush(Color.FromRgb(r,g,b));
 static TextBlock Glyph(string glyph,double size=13)=>new(){Text=glyph,FontFamily=new("Segoe MDL2 Assets"),FontSize=size,VerticalAlignment=VerticalAlignment.Center};
 static StackPanel IconLabel(string glyph,string label,Brush? iconBrush=null){var i=Glyph(glyph);if(iconBrush is not null)i.Foreground=iconBrush;return new StackPanel{Orientation=Orientation.Horizontal,Children={i,new TextBlock{Text=label,Margin=new(6,0,0,0),VerticalAlignment=VerticalAlignment.Center}}};}
 internal NativeStageWindow(CameraShot source,GltfScene? imported=null,PreviewBridge? edit=null,ReplayClip? replaySource=null,bool experimentalGpu=false,bool cinematicReplay=false,GpuReplayViewport? sharedGpuViewport=null)
 {
  if(cinematicReplay&&(replaySource is null||imported is null||edit is null))throw new InvalidDataException("Authored replay camera requires a source-gated replay and an isolated camera take.");
  NameScope.SetNameScope(this,new NameScope());shot=CameraMath.CopyShot(source);bridge=edit;replay=replaySource;this.cinematicReplay=cinematicReplay;sourceScene=imported;this.experimentalGpu=experimentalGpu&&replaySource is not null;sharedGpu=sharedGpuViewport is not null;
  if(int.TryParse(Environment.GetEnvironmentVariable("MVM_PROFILE_TIMER_INTERVAL_MS"),out var diagnosticInterval)&&diagnosticInterval is >=10 and <=33)timer.Interval=TimeSpan.FromMilliseconds(diagnosticInterval);
  Title="VALORANT Movie Maker - "+shot.Name;Width=1440;Height=900;MinWidth=1100;MinHeight=700;Background=Brush("Base",21,21,21);
  Stage=new NativeStage(shot,imported,replay is not null,authoredCamera:cinematicReplay);Stage.UseMinimalChrome();
  var muted=Brush("Muted",140,140,140);var accent=Brush("Accent",14,112,224);
  // ---- shell grid
  var root=new Grid();Content=root;
  root.RowDefinitions.Add(new(){Height=GridLength.Auto});root.RowDefinitions.Add(new(){Height=GridLength.Auto});root.RowDefinitions.Add(new(){Height=new GridLength(1,GridUnitType.Star)});
  root.RowDefinitions.Add(new(){Height=new GridLength(4)});timelineRow=new RowDefinition{Height=new GridLength(190),MinHeight=120};root.RowDefinitions.Add(timelineRow);root.RowDefinitions.Add(new(){Height=GridLength.Auto});
  // ---- buttons (names are part of the automated checks)
  play=Button("PlayPath","",()=>StartPlayback());play.Content=Glyph("");play.Foreground=Brush("Play",76,194,90);play.ToolTip=cinematicReplay?"Play the shot camera (Space)":"Play the replay (Space)";play.Style=TryFindResource("Tool") as Style;
  pause=Button("PausePath","",Stop);pause.Content=Glyph("");pause.ToolTip="Pause (Space)";pause.Style=play.Style;
  save=Button("SaveCapturedProject","",()=>{if(bridge is null)return;bridge.Save();status.Text=cinematicReplay?"Shot camera saved.":"Project saved. Captured camera keys are retained.";});save.Content=IconLabel("","Save");save.ToolTip="Save the shot camera (Ctrl+S)";save.Style=play.Style;
  export=Button("ExportFrames","",()=>{});export.Click+=async(s,e)=>await RenderAsync();export.Content=IconLabel("","Render…",Brushes.White);export.ToolTip="Render a still image or an image sequence (F12)";export.Style=TryFindResource("Primary") as Style;
  cancelExport=Button("CancelExport","Cancel render",()=>{});cancelExport.Click+=(s,e)=>{exportCancellation?.Cancel();GpuViewport?.CancelTrace();};
  capture=Button("CaptureKey","",AddOrUpdateKey);capture.Style=TryFindResource("Primary") as Style;capture.HorizontalAlignment=HorizontalAlignment.Stretch;
  // ---- menu bar
  var menu=new Menu{Padding=new(4,2,4,2)};Grid.SetRow(menu,0);root.Children.Add(menu);
  MenuItem Item(string header,string gesture,Action action,bool enabled=true){var m=new MenuItem{Header=header,InputGestureText=gesture,IsEnabled=enabled};m.Click+=(s,e)=>Act(action);return m;}
  MenuItem Top(string header,params object[] items){var m=new MenuItem{Header=header};foreach(var i in items)m.Items.Add(i);menu.Items.Add(m);return m;}
  Top("File",Item("Open replay…","",()=>_=OpenReplayDialogAsync(),replay is not null&&!cinematicReplay),Item("Open shot camera…","",()=>_=OpenTakeDialogAsync(),replay is not null&&!cinematicReplay),Item("Save shot camera","Ctrl+S",()=>save.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent)),bridge is not null),new Separator(),Item("Exit","Alt+F4",()=>(host??this).Close()));
  Top("Edit",Item("Add / update key at playhead","K",AddOrUpdateKey,bridge is not null),Item("Delete key at playhead","Delete",DeleteKeyAtPlayhead,bridge?.Delete is not null),new Separator(),Item("Previous key",",",()=>JumpKey(-1),bridge is not null),Item("Next key",".",()=>JumpKey(1),bridge is not null),new Separator(),Item("Reset view to camera path","Backspace",()=>SetTime(Stage.TimeMs),bridge is not null));
  Top("View",Item("Player POV","",()=>host?.ExitTake(),cinematicReplay),Item("Shot camera","",OpenShotCamera,replay is not null&&!cinematicReplay&&!replay.IsReconstructed),new Separator(),Item("Toggle panels","Tab",ToggleUi),Item("Fit timeline","F",()=>FitTimeline(true)));
  Top("Render",Item("Render…","F12",()=>_=RenderAsync()),Item("Render current frame (High, still)","Ctrl+F12",()=>_=RenderStillAsync()));
  Top("Help",Item("Controls","F1",ShowControls),Item("Replay info and limits","I",ToggleInfo));
  // ---- toolbar
  var toolbar=new DockPanel{Background=Brush("PanelHeader",38,38,38),LastChildFill=false};var toolbarBorder=new Border{Child=toolbar,BorderBrush=Brush("Divider",10,10,10),BorderThickness=new(0,1,0,1),Padding=new(6,4,6,4)};Grid.SetRow(toolbarBorder,1);root.Children.Add(toolbarBorder);
  var leftTools=new StackPanel{Orientation=Orientation.Horizontal};DockPanel.SetDock(leftTools,Dock.Left);toolbar.Children.Add(leftTools);var rightTools=new StackPanel{Orientation=Orientation.Horizontal};DockPanel.SetDock(rightTools,Dock.Right);toolbar.Children.Add(rightTools);
  if(replay is not null&&!cinematicReplay){var open=Button("OpenReplay","",()=>_=OpenReplayDialogAsync());open.Content=IconLabel("","Open");open.ToolTip="Open a replay (.vrf)";open.Style=play.Style;leftTools.Children.Add(open);}
  if(bridge is not null)leftTools.Children.Add(save);
  leftTools.Children.Add(new Border{Width=1,Background=Brush("Line",56,56,56),Margin=new(6,2,6,2)});
  if(cinematicReplay){backToReplay=Button("BackToReplay","",()=>host?.ExitTake());backToReplay.Content=IconLabel("","Player POV");backToReplay.ToolTip="Back to the recorded player view (Esc)";backToReplay.Style=play.Style;backToReplay.Visibility=Visibility.Collapsed;leftTools.Children.Add(backToReplay);}
  if(replay is not null&&!cinematicReplay&&!replay.IsReconstructed){var tools2=Button("CameraTools","",OpenShotCamera);tools2.Content=IconLabel("","Shot camera",accent);tools2.ToolTip="Fly your own camera over this moment and keyframe it";tools2.Style=play.Style;leftTools.Children.Add(tools2);}
  rightTools.Children.Add(cancelExport);rightTools.Children.Add(export);
  var infoButton=Button("InfoToggle","",ToggleInfo);infoButton.Content=Glyph("");infoButton.ToolTip="Replay info and limits (I)";infoButton.Style=play.Style;rightTools.Children.Add(infoButton);
  // ---- main area: Outliner | viewport | Details
  var main=new Grid();Grid.SetRow(main,2);root.Children.Add(main);
  leftColumn=new ColumnDefinition{Width=new GridLength(250),MinWidth=160};rightColumn=new ColumnDefinition{Width=new GridLength(310),MinWidth=220};
  main.ColumnDefinitions.Add(leftColumn);main.ColumnDefinitions.Add(new(){Width=new GridLength(4)});main.ColumnDefinitions.Add(new(){Width=new GridLength(1,GridUnitType.Star)});main.ColumnDefinitions.Add(new(){Width=new GridLength(4)});main.ColumnDefinitions.Add(rightColumn);
  var leftSplit=new GridSplitter{HorizontalAlignment=HorizontalAlignment.Stretch,ResizeBehavior=GridResizeBehavior.PreviousAndNext};Grid.SetColumn(leftSplit,1);main.Children.Add(leftSplit);
  var rightSplit=new GridSplitter{HorizontalAlignment=HorizontalAlignment.Stretch,ResizeBehavior=GridResizeBehavior.PreviousAndNext};Grid.SetColumn(rightSplit,3);main.Children.Add(rightSplit);
  Border PanelFrame(string title,UIElement content){var head=new Border{Background=Brush("PanelHeader",38,38,38),Padding=new(10,6,10,6),BorderBrush=Brush("Divider",10,10,10),BorderThickness=new(0,0,0,1),Child=new TextBlock{Text=title,FontWeight=FontWeights.SemiBold}};var dock=new DockPanel();DockPanel.SetDock(head,Dock.Top);dock.Children.Add(head);dock.Children.Add(new ScrollViewer{Content=content,VerticalScrollBarVisibility=ScrollBarVisibility.Auto,HorizontalScrollBarVisibility=ScrollBarVisibility.Disabled});return new Border{Background=Brush("Panel",28,28,28),Child=dock};}
  // Outliner
  var outliner=new StackPanel();foreach(var list in new[]{camerasList,playersList,windowsList}){ScrollViewer.SetHorizontalScrollBarVisibility(list,ScrollBarVisibility.Disabled);ScrollViewer.SetVerticalScrollBarVisibility(list,ScrollBarVisibility.Disabled);list.BorderThickness=new(0);list.Background=Brushes.Transparent;}
  outliner.Children.Add(new Expander{Header="Cameras",Content=camerasList});
  outliner.Children.Add(new Expander{Header="Players",Content=playersList});
  if(replay is not null)outliner.Children.Add(new Expander{Header="Replay windows",Content=windowsList});
  var leftPanel=PanelFrame("Outliner",outliner);Grid.SetColumn(leftPanel,0);main.Children.Add(leftPanel);
  BuildOutliner();
  // viewport (letterboxed 16:9) with a UE-style corner label
  viewportHost=new Grid{Background=new SolidColorBrush(Color.FromRgb(8,8,8)),ClipToBounds=true};Grid.SetColumn(viewportHost,2);main.Children.Add(viewportHost);
  viewport=new Grid{HorizontalAlignment=HorizontalAlignment.Center,VerticalAlignment=VerticalAlignment.Center,ClipToBounds=true};viewportHost.Children.Add(viewport);viewport.Children.Add(Stage);
  modeChip=new TextBlock{FontWeight=FontWeights.SemiBold,FontSize=11,Foreground=Brushes.White};viewportTip=new TextBlock{FontSize=11,Foreground=new SolidColorBrush(Color.FromArgb(220,220,220,220)),Margin=new(10,0,0,0)};
  hint=new Border{Background=new SolidColorBrush(Color.FromArgb(150,0,0,0)),CornerRadius=new(3),Padding=new(8,4,8,4),Margin=new(8),HorizontalAlignment=HorizontalAlignment.Left,VerticalAlignment=VerticalAlignment.Top,IsHitTestVisible=false,Child=new StackPanel{Orientation=Orientation.Horizontal,Children={modeChip,viewportTip}}};
  Panel.SetZIndex(hint,10);viewport.Children.Add(hint);
  viewportHost.SizeChanged+=(s,e)=>{var w=e.NewSize.Width;var h=e.NewSize.Height;var vw=Math.Max(16,Math.Min(w,h*16/9d));viewport.Width=vw;viewport.Height=vw*9/16;};
  if(this.experimentalGpu&&imported is not null)
  {
   try
   {
    if(sharedGpuViewport is not null){GpuViewport=sharedGpuViewport;GpuViewport.Failed+=OnGpuFailed;Stage.Visibility=Visibility.Collapsed;}
    else{GpuViewport=new GpuReplayViewport(imported,cinematicReplay);GpuViewport.UseMinimalChrome();GpuViewport.Failed+=OnGpuFailed;Stage.Visibility=Visibility.Collapsed;viewport.Children.Insert(1,GpuViewport);}
   }
   catch(Exception error){gpuFallbackReason="GPU preview unavailable; using the basic preview.";status.Text=gpuFallbackReason;status.ToolTip=error.ToString();}
  }
  // Details
  var details=new StackPanel();var rightPanel=PanelFrame("Details",details);Grid.SetColumn(rightPanel,4);main.Children.Add(rightPanel);
  detailsMode=new TextBlock{TextWrapping=TextWrapping.Wrap,Foreground=muted,FontSize=11.5,Margin=new(0,0,0,8)};
  var cameraBox=new StackPanel{Children={detailsMode}};
  var poseGrid=new Grid();poseGrid.ColumnDefinitions.Add(new(){Width=new GridLength(64)});for(var c=0;c<3;c++)poseGrid.ColumnDefinitions.Add(new());poseGrid.RowDefinitions.Add(new());poseGrid.RowDefinitions.Add(new(){Height=new GridLength(6)});poseGrid.RowDefinitions.Add(new());
  string[] axis=["X","Y","Z","Pitch","Yaw","Roll"];
  for(var i=0;i<6;i++)
  {
   var r=i<3?0:2;if(i%3==0){var label=new TextBlock{Text=i==0?"Location":"Rotation",Foreground=muted,VerticalAlignment=VerticalAlignment.Center};Grid.SetRow(label,r);poseGrid.Children.Add(label);}
   var field=new TextBox{ToolTip=axis[i]+(i<3?" (cm)":" (degrees)"),Margin=new(0,0,i%3==2?0:3,0)};Grid.SetRow(field,r);Grid.SetColumn(field,1+i%3);poseGrid.Children.Add(field);poseFields[i]=field;
   field.KeyDown+=(s,e)=>{if(e.Key==Key.Enter){CommitPoseFields();e.Handled=true;}};
  }
  cameraBox.Children.Add(poseGrid);
  lensLabel=new TextBlock{Foreground=muted,Margin=new(0,10,0,2)};cameraBox.Children.Add(lensLabel);lens=new Slider{Name="PreviewFov",Minimum=0,Maximum=180,SmallChange=1,LargeChange=5,IsMoveToPointEnabled=true};RegisterName(lens.Name,lens);cameraBox.Children.Add(lens);
  resetView=Button("ResetView","Reset view to camera path",()=>SetTime(Stage.TimeMs));resetView.Margin=new(0,8,0,0);resetView.HorizontalAlignment=HorizontalAlignment.Stretch;resetView.ToolTip="Discard the unkeyed camera move (Backspace)";cameraBox.Children.Add(resetView);
  details.Children.Add(new Expander{Header="Camera",Content=cameraBox});
  tools=new StackPanel();
  keyHint=new TextBlock{TextWrapping=TextWrapping.Wrap,Foreground=muted,FontSize=11.5,Margin=new(0,0,0,8)};tools.Children.Add(keyHint);
  tools.Children.Add(capture);
  var nav=new Grid{Margin=new(0,6,0,0)};for(var c=0;c<3;c++)nav.ColumnDefinitions.Add(new());
  previousKey=Button("PreviousKey","◀ Prev",()=>JumpKey(-1));nextKey=Button("NextKey","Next ▶",()=>JumpKey(1));deleteKey=Button("DeleteKey","Delete",DeleteKeyAtPlayhead);
  previousKey.ToolTip="Previous key (,)";nextKey.ToolTip="Next key (.)";deleteKey.ToolTip="Delete the key at the playhead (Delete)";Grid.SetColumn(nextKey,1);Grid.SetColumn(deleteKey,2);deleteKey.Margin=new(0);nav.Children.Add(previousKey);nav.Children.Add(nextKey);nav.Children.Add(deleteKey);tools.Children.Add(nav);
  cut=new CheckBox{Name="CaptureCut",Content="Hard cut into this key",Margin=new(0,10,0,2),ToolTip="Jump straight to this key instead of moving smoothly from the previous one (an editing cut)."};RegisterName(cut.Name,cut);tools.Children.Add(cut);
  tools.Children.Add(new TextBlock{Text="Off: the camera glides from the previous key. On: it cuts instantly, like a film edit.",TextWrapping=TextWrapping.Wrap,Foreground=muted,FontSize=11,Margin=new(21,0,0,8)});
  var keyHead=new Grid{Margin=new(0,4,0,2)};foreach(var (text,width) in new[]{("Key",1.0),("Time",1.3),("FOV",.9),("Cut",.6)}){keyHead.ColumnDefinitions.Add(new(){Width=new GridLength(width,GridUnitType.Star)});var t=new TextBlock{Text=text,FontSize=11,Foreground=muted};Grid.SetColumn(t,keyHead.Children.Count);keyHead.Children.Add(t);}tools.Children.Add(keyHead);tools.Children.Add(keyRows);
  // movement buttons stay available to automation only; the visible way to move is RMB + WASD in the viewport
  var hidden=new StackPanel{Visibility=Visibility.Collapsed};tools.Children.Add(hidden);
  void MoveButton(string name,double forward,double right,double up)=>hidden.Children.Add(Button(name,name,()=>FreePose(CameraNavigation.Move(Stage.CurrentPose,forward,right,up,NavigationStep()))));
  MoveButton("MoveForward",1,0,0);MoveButton("MoveBack",-1,0,0);MoveButton("MoveLeft",0,-1,0);MoveButton("MoveRight",0,1,0);MoveButton("MoveDown",0,0,-1);MoveButton("MoveUp",0,0,1);
  hidden.Children.Add(Button("FrameView","Frame view",()=>FreePose(CameraNavigation.Frame(Stage.SceneBounds,Stage.CurrentPose.Fov))));
  if(cinematicReplay||replay is null)details.Children.Add(new Expander{Header="Keyframes",Content=tools});
  else
  {
   var create=new Button{Content=IconLabel("","Create shot camera here",Brushes.White),Style=TryFindResource("Primary") as Style,HorizontalAlignment=HorizontalAlignment.Stretch,Margin=new(0,6,0,0)};create.Click+=(s,e)=>Act(OpenShotCamera);
   details.Children.Add(new Expander{Header="Shot camera",Content=new StackPanel{Children={new TextBlock{Text="The viewport shows the recorded player view. To film your own angle, create a shot camera (or just hold the right mouse button in the viewport), fly with WASD, and add keys over time.",TextWrapping=TextWrapping.Wrap,Foreground=muted,FontSize=11.5},create}}});
  }
  replayInfo=new TextBlock{TextWrapping=TextWrapping.Wrap,FontSize=11.5};details.Children.Add(new Expander{Header=replay is null?"Scene":"Replay",Content=replayInfo});
  renderSummary=new TextBlock{TextWrapping=TextWrapping.Wrap,FontSize=11.5,Margin=new(0,0,0,6)};var renderButton=new Button{Content="Render…",HorizontalAlignment=HorizontalAlignment.Stretch};renderButton.Click+=async(s,e)=>await RenderAsync();
  details.Children.Add(new Expander{Header="Render",Content=new StackPanel{Children={renderSummary,renderButton}}});
  // ---- timeline (Sequencer)
  var timelineSplit=new GridSplitter{HorizontalAlignment=HorizontalAlignment.Stretch,VerticalAlignment=VerticalAlignment.Stretch,ResizeDirection=GridResizeDirection.Rows,ResizeBehavior=GridResizeBehavior.PreviousAndNext};Grid.SetRow(timelineSplit,3);root.Children.Add(timelineSplit);
  var timelinePanel=new DockPanel{Background=Brush("Panel",28,28,28)};Grid.SetRow(timelinePanel,4);root.Children.Add(timelinePanel);
  var transport=new DockPanel{Background=Brush("PanelHeader",38,38,38),LastChildFill=false};var transportBorder=new Border{Child=transport,Padding=new(6,3,6,3),BorderBrush=Brush("Divider",10,10,10),BorderThickness=new(0,0,0,1)};DockPanel.SetDock(transportBorder,Dock.Top);timelinePanel.Children.Add(transportBorder);
  var transportLeft=new StackPanel{Orientation=Orientation.Horizontal};DockPanel.SetDock(transportLeft,Dock.Left);transport.Children.Add(transportLeft);
  Button ToolIcon(string glyph,string tip,Action action){var b=new Button{Content=Glyph(glyph),ToolTip=tip,Style=play.Style};b.Click+=(s,e)=>Act(action);return b;}
  transportLeft.Children.Add(ToolIcon("",cinematicReplay?"Go to first key (Home)":"Go to window start (Home)",()=>JumpEdge(-1)));
  if(bridge is not null)transportLeft.Children.Add(ToolIcon("","Previous key (,)",()=>JumpKey(-1)));
  transportLeft.Children.Add(play);transportLeft.Children.Add(pause);
  if(bridge is not null)transportLeft.Children.Add(ToolIcon("","Next key (.)",()=>JumpKey(1)));
  transportLeft.Children.Add(ToolIcon("",cinematicReplay?"Go to last key (End)":"Go to window end (End)",()=>JumpEdge(1)));
  if(replay is not null&&!cinematicReplay){var next=Button("NextSupported","",()=>{Stop();SetTime(replay.NextSegmentStart(CurrentReplayFrame?.TimeMs??replay.StartMs)??replay.StartMs);FitTimeline(true);});next.Content=IconLabel("",replay.IsReconstructed?"Restart":"Next window");next.ToolTip=replay.IsReconstructed?"Restart interval":"Jump to the next replay window with recorded data";next.Style=play.Style;transportLeft.Children.Add(next);}
  timeField=new TextBox{Width=86,Margin=new(10,0,4,0),ToolTip="Current time in seconds (type and press Enter)"};timeField.KeyDown+=(s,e)=>{if(e.Key==Key.Enter&&double.TryParse(timeField.Text.Replace("s","").Trim(),System.Globalization.NumberStyles.Float,System.Globalization.CultureInfo.InvariantCulture,out var seconds)){timeline!.Value=Math.Round(seconds*1000);Keyboard.ClearFocus();e.Handled=true;}};
  transportLeft.Children.Add(timeField);timeLabel=new TextBlock{Foreground=muted,VerticalAlignment=VerticalAlignment.Center};transportLeft.Children.Add(timeLabel);
  var transportRight=new StackPanel{Orientation=Orientation.Horizontal};DockPanel.SetDock(transportRight,Dock.Right);transport.Children.Add(transportRight);
  transportRight.Children.Add(new TextBlock{Text="Wheel zoom · middle-drag pan · double-click fit",Foreground=muted,FontSize=11,VerticalAlignment=VerticalAlignment.Center,Margin=new(0,0,10,0)});
  var fit=new Button{Content=IconLabel("","Fit"),Style=play.Style,ToolTip="Fit the timeline (F)"};fit.Click+=(s,e)=>FitTimeline(true);transportRight.Children.Add(fit);
  timeline=new Slider{Name="SceneTimeline",Minimum=shot.Keys[0].TimeMs,Maximum=shot.Keys[^1].TimeMs,SmallChange=1,LargeChange=1000,TickFrequency=1,IsSnapToTickEnabled=true,IsMoveToPointEnabled=true,Visibility=Visibility.Collapsed};RegisterName(timeline.Name,timeline);
  var seqHost=new Grid();seqHost.Children.Add(timeline);seqHost.Children.Add(seq);timelinePanel.Children.Add(seqHost);
  seq.Scrub+=ms=>{if(!exporting)timeline.Value=ms;};seq.KeyClicked+=i=>{if(!exporting&&i<shot.Keys.Count)timeline.Value=shot.Keys[i].TimeMs;};
  // ---- status bar
  var statusBar=new DockPanel{Background=Brush("PanelHeader",38,38,38)};var statusBorder=new Border{Child=statusBar,Padding=new(8,3,8,3),BorderBrush=Brush("Divider",10,10,10),BorderThickness=new(0,1,0,0)};Grid.SetRow(statusBorder,5);root.Children.Add(statusBorder);
  readoutLine=new TextBlock{FontSize=11,Foreground=muted,TextTrimming=TextTrimming.CharacterEllipsis,MaxWidth=620};DockPanel.SetDock(readoutLine,Dock.Right);statusBar.Children.Add(readoutLine);
  progress=new ProgressBar{Width=160,Height=8,Margin=new(10,0,10,0),Visibility=Visibility.Collapsed,Foreground=accent,Background=Brush("Field",15,15,15),BorderThickness=new(0)};DockPanel.SetDock(progress,Dock.Right);statusBar.Children.Add(progress);
  status.FontSize=11.5;status.TextTrimming=TextTrimming.CharacterEllipsis;status.VerticalAlignment=VerticalAlignment.Center;statusBar.Children.Add(status);
  sidePanels=[leftPanel,leftSplit,rightPanel,rightSplit,timelineSplit,timelinePanel];
  // ---- wiring
  timeline.ValueChanged+=(s,e)=>{if(updating||exporting)return;Stop();var wanted=(long)Math.Round(e.NewValue);if(replay is not null&&!cinematicReplay&&replay.SegmentAt(wanted) is null){var nearest=replay.SupportedSegments.SelectMany(g=>new[]{g.StartMs,g.EndMs}).MinBy(x=>Math.Abs(x-wanted));wanted=nearest;}try{SetTime(wanted);}catch(InvalidDataException error) when(replay is not null){UpdateUi();status.Text=error.Message;status.ToolTip=error.Message;}};lens.ValueChanged+=(s,e)=>{if(!updating&&!exporting)Act(()=>FreePose(CameraNavigation.Lens(Stage.CurrentPose,e.NewValue)));};
  timer.Tick+=(s,e)=>{var watch=diagnosticTicks?Stopwatch.StartNew():null;AdvancePlayback();if(watch is not null){watch.Stop();DiagnosticTickCount++;DiagnosticTickDurations.Add(watch.Elapsed.TotalMilliseconds);}};
  WireCameraSurface(Stage.NavigationSurface);if(GpuViewport is not null&&(cinematicReplay||replay is not null))unwireGpuSurface=WireCameraSurface(GpuViewport.RenderSurface);
  PreviewKeyDown+=Keys;PreviewKeyUp+=(s,e)=>{var target=ActiveTake??this;if(target.held.Remove(e.Key))e.Handled=true;};Deactivated+=(s,e)=>{ResetInput();StopFly();ActiveTake?.ResetInput();ActiveTake?.StopFly();};Activated+=(s,e)=>{if(!navigating&&!exporting&&bridge is not null)Act(RefreshPath);};StateChanged+=(s,e)=>{if(WindowState==WindowState.Normal)GpuViewport?.Invalidate();};SizeChanged+=(s,e)=>GpuViewport?.Invalidate();Closing+=(s,e)=>{if(ActiveTake is {exporting:true} busy){busy.exportCancellation?.Cancel();e.Cancel=true;return;}if(exporting){exportCancellation?.Cancel();e.Cancel=true;status.Text="Canceling render. Close again after it stops.";}};Closed+=(s,e)=>{if(ActiveTake is { } open){ActiveTake=null;open.ShutdownEmbedded();}Stop();ResetInput();StopFly();if(!sharedGpu)GpuViewport?.Stop();infoWindow?.Close();};
  ApplyEditableRange();SetTime(shot.Keys[0].TimeMs);FitTimeline(true);UpdateControls();
 }
 void OnGpuFailed(Exception error)
 {
  if(GpuViewport is null)return;GpuViewport.Visibility=Visibility.Collapsed;GpuViewport.Stop();Stage.Visibility=Visibility.Visible;if(CurrentReplayFrame is not null)Stage.SetReplayFrame(CurrentReplayFrame);gpuFallbackReason=Environment.GetEnvironmentVariable("MVM_SOURCE_ACTOR_968")=="1"?"GPU preview unavailable; the second player is not shown in the basic preview.":"GPU preview unavailable; using the basic preview.";status.Text=gpuFallbackReason;status.ToolTip=error.ToString();
 }
 // ---- outliner
 static FrameworkElement Row(string glyph,string title,string subtitle,Brush? glyphBrush=null){var icon=Glyph(glyph,12);icon.Margin=new(0,1,8,0);icon.VerticalAlignment=VerticalAlignment.Top;if(glyphBrush is not null)icon.Foreground=glyphBrush;var text=new StackPanel{Children={new TextBlock{Text=title},new TextBlock{Text=subtitle,FontSize=10.5,Foreground=new SolidColorBrush(Color.FromRgb(140,140,140)),TextWrapping=TextWrapping.Wrap}}};return new DockPanel{Children={icon,text}};}
 void BuildOutliner()
 {
  var blue=Brush("Accent",14,112,224);var orange=Brush("Key",240,163,48);
  camerasList.Items.Clear();
  if(replay is not null){camerasList.Items.Add(new ListBoxItem{Content=Row("","Player POV","Recorded view of the recording player"),Tag="pov"});if(!replay.IsReconstructed)camerasList.Items.Add(new ListBoxItem{Content=Row("","Shot camera",cinematicReplay?$"{shot.Keys.Count} keys · your own camera":"Not created yet · click to create",blue),Tag="shot"});}
  else camerasList.Items.Add(new ListBoxItem{Content=Row("",shot.Name,$"{shot.Keys.Count} keys",blue),Tag="studio"});
  updatingLists=true;try{camerasList.SelectedIndex=replay is null?0:cinematicReplay?1:0;}finally{updatingLists=false;}
  camerasList.SelectionChanged-=OnCameraPicked;camerasList.SelectionChanged+=OnCameraPicked;
  playersList.Items.Clear();
  if(replay is not null)
  {
   playersList.Items.Add(new ListBoxItem{Content=Row("","You · recording player","First-person view and weapon"),Tag="pov"});
   playersList.Items.Add(new ListBoxItem{Content=Row("","Smonk · actor 968",$"Visible {RecordedSecondActor.StartMs/1000d:0.0}–{RecordedSecondActor.EndMs/1000d:0.0} s (recorded position, body recovered). Double-click to go there.",orange),Tag="968"});
   playersList.Items.Add(new ListBoxItem{Content=Row("","8 other players","Positions are recorded; bodies not recovered yet"),IsEnabled=false});
   playersList.MouseDoubleClick-=OnPlayerDoubleClick;playersList.MouseDoubleClick+=OnPlayerDoubleClick;
  }
  else playersList.Items.Add(new ListBoxItem{Content=Row("","No replay players","Static scene"),IsEnabled=false});
  windowsList.Items.Clear();
  if(replay is not null)
  {
   var list=cinematicReplay&&replay.SegmentAt(shot.Keys[0].TimeMs) is { } own?new[]{own}:replay.SupportedSegments.ToArray();
   for(var i=0;i<list.Length;i++){var g=list[i];var index=replay.SupportedSegments.ToList().IndexOf(g)+1;windowsList.Items.Add(new ListBoxItem{Content=Row("",FormattableString.Invariant($"Window {index}"),FormattableString.Invariant($"{g.StartMs/1000d:0.000}–{g.EndMs/1000d:0.000} s · {(g.EndMs-g.StartMs)/1000d:0.0} s")),Tag=g});}
   windowsList.SelectionChanged-=OnWindowPicked;windowsList.SelectionChanged+=OnWindowPicked;
  }
 }
 void OnCameraPicked(object sender,SelectionChangedEventArgs e)
 {
  if(updatingLists||camerasList.SelectedItem is not ListBoxItem {Tag:string tag})return;
  if(tag=="shot"&&!cinematicReplay)Act(OpenShotCamera);else if(tag=="pov"&&cinematicReplay)host?.ExitTake();
 }
 void OnPlayerDoubleClick(object sender,MouseButtonEventArgs e){if(playersList.SelectedItem is ListBoxItem {Tag:"968"}&&replay is not null&&!cinematicReplay&&!exporting){timeline.Value=Math.Max(RecordedSecondActor.StartMs,replay.SegmentAt(RecordedSecondActor.StartMs)?.StartMs??RecordedSecondActor.StartMs)+200;FitTimeline(true);}}
 void OnWindowPicked(object sender,SelectionChangedEventArgs e){if(updatingLists||exporting||windowsList.SelectedItem is not ListBoxItem {Tag:ReplaySegment g})return;if(!cinematicReplay){timeline.Value=g.StartMs;FitTimeline(true);}}
 void SyncOutliner()
 {
  if(replay is null)return;var now=CurrentReplayFrame?.TimeMs??Stage.TimeMs;var active=replay.SegmentAt(now);updatingLists=true;
  try{windowsList.SelectedItem=windowsList.Items.OfType<ListBoxItem>().FirstOrDefault(i=>Equals(i.Tag,active));}finally{updatingLists=false;}
 }
 // ---- timeline
 void ApplyEditableRange()
 {
  if(bridge?.EditableRange is { } range){var (a,b)=range();updating=true;try{timeline.Minimum=a;timeline.Maximum=b;}finally{updating=false;}seq.SetRange(a,b,false);}
  else{seq.SetRange((long)timeline.Minimum,(long)timeline.Maximum,false);}
 }
 void FitTimeline(bool toContext)
 {
  var now=CurrentReplayFrame?.TimeMs??Stage.TimeMs;
  if(cinematicReplay||replay is null){if(toContext)seq.Fit(shot.Keys[0].TimeMs,shot.Keys[^1].TimeMs);}
  else if(replay.SegmentAt(now) is { } g)seq.Fit(g.StartMs,g.EndMs);
  else seq.Fit(seq.Min,seq.Max);
 }
 void UpdateTimeline()
 {
  var now=CurrentReplayFrame?.TimeMs??Stage.TimeMs;var keyIndex=shot.Keys.FindIndex(k=>k.TimeMs==now);
  var windows=replay is null?Array.Empty<ReplaySegment>():replay.SupportedSegments.ToArray();
  (long,long)? range=bridge?.EditableRange is { } er?er():null;
  seq.SetTracks(windows,cinematicReplay||replay is null?shot.Keys:[],cinematicReplay?"Shot camera":replay is null?shot.Name:null,keyIndex,range);seq.Playhead=now;
  if(!cinematicReplay&&replay is not null&&replay.SegmentAt(now) is { } g&&(now<seq.ViewStart||now>seq.ViewEnd))seq.Fit(g.StartMs,g.EndMs);
 }
 void JumpEdge(int direction)
 {
  var now=CurrentReplayFrame?.TimeMs??Stage.TimeMs;
  if(cinematicReplay||replay is null)timeline.Value=direction<0?shot.Keys[0].TimeMs:shot.Keys[^1].TimeMs;
  else if(replay.SegmentAt(now) is { } g)timeline.Value=direction<0?g.StartMs:g.EndMs;
 }
 void RebuildKeys()
 {
  keyRows.Children.Clear();var now=CurrentReplayFrame?.TimeMs??Stage.TimeMs;
  for(var i=0;i<shot.Keys.Count;i++)
  {
   var key=shot.Keys[i];var row=new Grid{Background=key.TimeMs==now?Brush("Selection",28,74,130):Brushes.Transparent,Cursor=Cursors.Hand,Margin=new(0,1,0,1)};
   foreach(var (text,width) in new[]{(FormattableString.Invariant($"◆ {i+1}"),1.0),(FormattableString.Invariant($"{key.TimeMs/1000d:0.000} s"),1.3),(FormattableString.Invariant($"{key.Fov:0.#}°"),.9),(key.Cut?"cut":"",.6)}){row.ColumnDefinitions.Add(new(){Width=new GridLength(width,GridUnitType.Star)});var t=new TextBlock{Text=text,FontSize=11.5,Padding=new(2,2,2,2)};if(row.Children.Count==0)t.Foreground=Brush("Key",240,163,48);Grid.SetColumn(t,row.Children.Count);row.Children.Add(t);}
   var time=key.TimeMs;row.MouseLeftButtonUp+=(s,e)=>{if(!exporting)timeline.Value=time;};keyRows.Children.Add(row);
  }
 }
 void JumpKey(int direction){var now=CurrentReplayFrame?.TimeMs??Stage.TimeMs;var key=direction<0?shot.Keys.LastOrDefault(k=>k.TimeMs<now):shot.Keys.FirstOrDefault(k=>k.TimeMs>now);if(key is not null)timeline.Value=key.TimeMs;}
 void AddOrUpdateKey(){Stop();if(bridge is null)return;var path=bridge.Capture(Stage.TimeMs,Stage.CurrentPose,cut.IsEnabled&&cut.IsChecked==true);ReplacePath(path);SetTime(Stage.TimeMs);status.Text="Key set at "+FormattableString.Invariant($"{Stage.TimeMs/1000d:0.000} s")+". Save to keep it (Ctrl+S).";}
 void DeleteKeyAtPlayhead(){if(bridge?.Delete is null||exporting)return;Stop();var now=Stage.TimeMs;ReplacePath(bridge.Delete(now));SetTime(Math.Clamp(now,(long)timeline.Minimum,(long)timeline.Maximum));status.Text="Key deleted.";}
 void CommitPoseFields()
 {
  if(!(cinematicReplay||replay is null)||exporting)return;var p=Stage.CurrentPose;var v=new double[6];
  for(var i=0;i<6;i++)if(!double.TryParse(poseFields[i].Text,System.Globalization.NumberStyles.Float,System.Globalization.CultureInfo.InvariantCulture,out v[i])){status.Text="Enter numbers only.";return;}
  Act(()=>FreePose(new CameraPose(v[0],v[1],v[2],v[4],v[3],v[5],p.Fov)));
 }
 // ---- panels and dialogs
 void ToggleUi(){uiHidden=!uiHidden;var v=uiHidden?Visibility.Collapsed:Visibility.Visible;foreach(var p in sidePanels)p.Visibility=v;leftColumn.Width=uiHidden?new GridLength(0):new GridLength(250);rightColumn.Width=uiHidden?new GridLength(0):new GridLength(310);leftColumn.MinWidth=uiHidden?0:160;rightColumn.MinWidth=uiHidden?0:220;timelineRow.Height=uiHidden?new GridLength(0):new GridLength(190);timelineRow.MinHeight=uiHidden?0:120;hint.Visibility=v;}
 internal void ToggleInfo()
 {
  if(infoWindow is not null){infoWindow.Close();infoWindow=null;return;}
  var heading=GpuViewport?.HeadingText??Stage.HeadingText;
  var notes=cinematicReplay?"Shot camera over one recorded replay window. Fly with RMB + WASD, add keys over time, then Render. The camera is yours; players, weapon state and time come from the recording. Skin, pose phase and unrendered effects are not verified. The take stays inside one replay window (at most 10 s).":replay is not null?$"Recorded replay windows: {WindowList(replay)}. Between windows there is no reliable recorded data, so playback skips the gaps.\n\nWeapon cosmetics are unverified; first-person animation phase is inferred; reload and effect motion are unavailable. The map is a partial B Site extraction, not a full match. One other player (Smonk) has a recovered body; the other 8 have recorded positions only.":"Capture replaces a key at this time or inserts a new key. Preview and export share a 16:9 camera. Imported content is static.";
  if(replay?.IsReconstructed==true)notes="RECONSTRUCTED ANIMATION PREVIEW 00:46.927-01:20.987. Movement, equipment boundaries and ammo are recorded; playback phase is inferred.";
  var panel=new StackPanel{Margin=new(16)};panel.Children.Add(new TextBlock{Text=heading,TextWrapping=TextWrapping.Wrap,Foreground=Brush("Key",240,163,48),Margin=new(0,0,0,10)});panel.Children.Add(new TextBlock{Text=notes,TextWrapping=TextWrapping.Wrap});
  infoWindow=new Window{Owner=host??this,Title="Replay info and limits",Width=520,Height=420,Background=Brush("Panel",28,28,28),Content=new ScrollViewer{Content=panel,VerticalScrollBarVisibility=ScrollBarVisibility.Auto},ShowInTaskbar=false,WindowStartupLocation=WindowStartupLocation.CenterOwner};
  if(NativePlacement.Offscreen){infoWindow.WindowStartupLocation=WindowStartupLocation.Manual;infoWindow.Left=NativePlacement.Left;infoWindow.Top=NativePlacement.Top;}
  infoWindow.Closed+=(s,e)=>infoWindow=null;infoWindow.Show();
 }
 void ShowControls()
 {
  var text="Viewport\n  Hold right mouse      look around (creates a shot camera from the player view)\n  W A S D / Q E         fly forward/left/back/right, down/up (Shift = 4× faster)\n  Mouse wheel           field of view\n  Backspace             reset view to the camera path\n\nTimeline\n  Click / drag          scrub\n  Wheel / middle-drag   zoom / pan\n  Space                 play / pause\n  Home / End            start / end\n  , and .               previous / next key\n  K                     add or update key at the playhead\n  Delete                delete key\n\nOther\n  F12                   Render window\n  Ctrl+S                save shot camera\n  Esc                   back to player POV\n  Tab                   hide panels\n  I                     replay info and limits";
  var w=new Window{Owner=host??this,Title="Controls",Width=560,Height=520,Background=Brush("Panel",28,28,28),ShowInTaskbar=false,WindowStartupLocation=WindowStartupLocation.CenterOwner,Content=new TextBlock{Text=text,FontFamily=new("Consolas"),Margin=new(16)}};w.Show();
 }
 Button Button(string name,string label,Action action){var button=new Button{Name=name,Content=label,Margin=new(0,0,4,0)};RegisterName(name,button);button.Click+=(s,e)=>Act(action);return button;}
 void Act(Action action){try{if(!exporting)action();}catch(Exception error){status.Text=error.Message;status.ToolTip=error.Message;}}
 // ---- playback
 void StartPlayback()
 {
  RefreshPath();var now=CurrentReplayFrame?.TimeMs??Stage.TimeMs;resume=cinematicReplay||replay is null?(now>=shot.Keys[^1].TimeMs?shot.Keys[0].TimeMs:now):(now>=replay.SegmentEndFor(now)?replay.NextSegmentStart(now)??replay.StartMs:now);DiagnosticPlayRequestedFromMs=now;DiagnosticPlayResumeMs=resume;SetTime(resume);clock.Restart();
  if(profileRenderingClock&&replay is not null){lastRenderingAdvanceMs=-1000;renderingClockActive=true;CompositionTarget.Rendering+=OnRenderingClock;}else timer.Start();
  if(replay is not null)status.Text=cinematicReplay?"Playing the shot camera over recorded replay time.":replay.IsReconstructed?"RECONSTRUCTED ANIMATION PREVIEW: movement recorded, pose phase inferred.":"Playing recorded replay windows; gaps without data are skipped.";
 }
 void AdvancePlayback(){var time=cinematicReplay||replay is null?Math.Min(shot.Keys[^1].TimeMs,resume+clock.ElapsedMilliseconds):replay.AdvanceSupported(resume,clock.ElapsedMilliseconds);SetTime(time);if(time==(cinematicReplay?shot.Keys[^1].TimeMs:replay?.EndMs??shot.Keys[^1].TimeMs))Stop();}
 void OnRenderingClock(object? sender,EventArgs args){if(!renderingClockActive)return;var elapsed=clock.ElapsedMilliseconds;if(elapsed==lastRenderingAdvanceMs)return;lastRenderingAdvanceMs=elapsed;var watch=diagnosticTicks?Stopwatch.StartNew():null;AdvancePlayback();if(watch is not null){watch.Stop();DiagnosticRenderingAdvances++;DiagnosticTickDurations.Add(watch.Elapsed.TotalMilliseconds);}}
 void Stop(){timer.Stop();if(renderingClockActive){renderingClockActive=false;CompositionTarget.Rendering-=OnRenderingClock;}clock.Stop();if(replay is not null)status.Text=(cinematicReplay?"Paused. Hold RMB to fly, K to add a key.":replay.IsReconstructed?"Paused RECONSTRUCTED preview: 46.927-80.987 s; animation phase approximate.":$"Paused. {replay.SupportedSegments.Count} recorded windows; gaps have no data.")+(gpuFallbackReason is null?"":" "+gpuFallbackReason);}
 // ---- mouse look: cursor hidden and held in place while the right button is down
 Action WireCameraSurface(FrameworkElement surface)
 {
  MouseButtonEventHandler down=(s,e)=>
  {
   if(exporting)return;
   if(replay is not null&&!cinematicReplay)
   {
    if(ActiveTake is not null||replay.IsReconstructed)return;
    // Right-click in the player view starts a shot camera from this exact view and keeps looking.
    Act(OpenShotCamera);ActiveTake?.BeginLook(surface,e.GetPosition(surface));e.Handled=true;return;
   }
   if(host is not null&&host.ActiveTake!=this)return;
   BeginLook(surface,e.GetPosition(surface));e.Handled=true;
  };
  MouseButtonEventHandler up=(s,e)=>{if(looking){ResetInput();e.Handled=true;}};
  MouseEventHandler lost=(s,e)=>{if(looking)ResetInput();};
  MouseEventHandler move=(s,e)=>{if(looking)ProcessLookPoint(e.GetPosition(surface),e.RightButton==MouseButtonState.Pressed);};
  MouseWheelEventHandler wheel=(s,e)=>{if(exporting||(replay is not null&&!cinematicReplay)||(host is not null&&host.ActiveTake!=this))return;Act(()=>FreePose(CameraNavigation.Lens(Stage.CurrentPose,Stage.CurrentPose.Fov-e.Delta/120d*2)));e.Handled=true;};
  surface.MouseRightButtonDown+=down;surface.MouseRightButtonUp+=up;surface.LostMouseCapture+=lost;surface.MouseMove+=move;surface.MouseWheel+=wheel;
  return()=>{surface.MouseRightButtonDown-=down;surface.MouseRightButtonUp-=up;surface.LostMouseCapture-=lost;surface.MouseMove-=move;surface.MouseWheel-=wheel;};
 }
 internal void BeginLook(FrameworkElement surface,Point at)
 {
  if(exporting)return;looking=surface.CaptureMouse();capturedSurface=looking?surface:null;lastMouse=at;
  if(looking&&!NativePlacement.Offscreen){Mouse.OverrideCursor=Cursors.None;var screen=surface.PointToScreen(at);lockScreen=screen;}
 }
 void ResetInput(){looking=false;lockScreen=null;Mouse.OverrideCursor=null;if(capturedSurface is {IsMouseCaptured:true} surface)surface.ReleaseMouseCapture();capturedSurface=null;}
 internal void ProcessLookPoint(Point point,bool rightPressed)
 {
  if(!looking||exporting)return;if(!rightPressed){ResetInput();return;}var delta=point-lastMouse;
  if(lockScreen is { } screen&&capturedSurface is not null){SetCursorPos((int)Math.Round(screen.X),(int)Math.Round(screen.Y));lastMouse=capturedSurface.PointFromScreen(screen);}else lastMouse=point;
  if(Math.Abs(delta.X)+Math.Abs(delta.Y)>0)Act(()=>LookCamera(delta.X,delta.Y));
 }
 readonly HashSet<Key> held=[];readonly Stopwatch flyClock=new();bool flying;System.Windows.Media.Media3D.Vector3D flyVelocity;
 static readonly Key[] FlyKeys=[Key.W,Key.A,Key.S,Key.D,Key.Q,Key.E];
 bool CanFly(IInputElement? focus,ModifierKeys modifiers)=>!((replay is not null&&!cinematicReplay)||exporting||focus is TextBoxBase or PasswordBox||focus is ComboBox {IsEditable:true}||modifiers.HasFlag(ModifierKeys.Control)||modifiers.HasFlag(ModifierKeys.Alt));
 void StartFly(){if(flying)return;flying=true;flyClock.Restart();CompositionTarget.Rendering+=OnFly;}
 void StopFly(){held.Clear();flyVelocity=default;if(!flying)return;flying=false;CompositionTarget.Rendering-=OnFly;}
 void OnFly(object? sender,EventArgs e)
 {
  var dt=Math.Min(.1,flyClock.Elapsed.TotalSeconds);flyClock.Restart();if(dt<=0)return;
  double f=(held.Contains(Key.W)?1:0)-(held.Contains(Key.S)?1:0),r=(held.Contains(Key.D)?1:0)-(held.Contains(Key.A)?1:0),u=(held.Contains(Key.E)?1:0)-(held.Contains(Key.Q)?1:0);
  var speed=(cinematicReplay?400:NavigationStep()*12)*(Keyboard.Modifiers.HasFlag(ModifierKeys.Shift)?4:1);var target=new System.Windows.Media.Media3D.Vector3D(f,r,u);if(target.Length>0){target.Normalize();target*=speed;}
  flyVelocity+=(target-flyVelocity)*Math.Min(1,dt*12);
  if(held.Count==0&&flyVelocity.Length<1){StopFly();return;}
  var step=flyVelocity*dt;if(step.Length<1e-3)return;var length=step.Length;
  Act(()=>FreePose(CameraNavigation.Move(Stage.CurrentPose,step.X/length,step.Y/length,step.Z/length,length)));
 }
 // ---- shot camera inside this window (shares this window's GPU renderer: opens without building a second one)
 NativeStageWindow? host;UIElement? embeddedRoot;Grid? hostGrid;string? viewerTitle;Button? backToReplay;
 internal NativeStageWindow? ActiveTake {get;private set;}
 internal bool IsEmbedded=>host is not null;
 internal UIElement? EmbeddedRootForChecks=>embeddedRoot;
 internal Window DialogOwner=>host??this;
 void OpenShotCamera(){if(replay is null||cinematicReplay||replay.IsReconstructed||sourceScene is null)return;var watch=Stopwatch.StartNew();var result=ReplayViewerLauncher.CreateCinematic(replay,sourceScene,CurrentReplayFrame?.TimeMs??replay.StartMs,ReplayCinematicTake.DefaultPath(),GpuViewport);EmbedTake(result.Window);LastShotOpenMs=watch.Elapsed.TotalMilliseconds;}
 async Task OpenTakeDialogAsync()
 {
  if(replay is null||sourceScene is null)return;var picker=new Microsoft.Win32.OpenFileDialog{Title="Open shot camera",Filter="Shot camera (*.mvmshot.json)|*.mvmshot.json"};if(picker.ShowDialog(this)!=true)return;
  await Task.Yield();EmbedTake(ReplayViewerLauncher.CreateCinematicFromFile(replay,sourceScene,picker.FileName,GpuViewport));
 }
 internal void EmbedTake(NativeStageWindow take)
 {
  if(ActiveTake is not null)ExitTake();if(ActiveTake is not null)return;Stop();ResetInput();StopFly();
  var takeRoot=(UIElement)take.Content;take.Content=null;take.host=this;take.embeddedRoot=takeRoot;
  if(take.sharedGpu&&GpuViewport is not null&&ReferenceEquals(take.GpuViewport,GpuViewport)){viewport.Children.Remove(GpuViewport);take.viewport.Children.Insert(1,GpuViewport);GpuViewport.AuthoredCamera=true;if(take.CurrentReplayFrame is not null)GpuViewport.SetReplayFrame(take.CurrentReplayFrame);}
  if(hostGrid is null){var own=(UIElement)Content;Content=null;hostGrid=new Grid();hostGrid.Children.Add(own);Content=hostGrid;}
  hostGrid.Children.Add(takeRoot);ActiveTake=take;viewerTitle=Title;Title=take.Title;if(take.backToReplay is not null)take.backToReplay.Visibility=Visibility.Visible;
  take.GpuViewport?.Invalidate();
 }
 internal void ExitTake()
 {
  if(ActiveTake is not { } take)return;
  if(take.exporting){take.exportCancellation?.Cancel();take.status.Text="Canceling render. Return to the player view after it stops.";return;}
  var time=take.CurrentReplayFrame?.TimeMs;hostGrid!.Children.Remove(take.embeddedRoot!);
  if(take.sharedGpu&&GpuViewport is not null&&ReferenceEquals(take.GpuViewport,GpuViewport)){take.viewport.Children.Remove(GpuViewport);viewport.Children.Insert(1,GpuViewport);GpuViewport.AuthoredCamera=false;}
  take.ShutdownEmbedded();ActiveTake=null;if(viewerTitle is not null)Title=viewerTitle;
  if(time is long t&&replay?.SegmentAt(t) is not null){updating=true;try{timeline.Value=t;}finally{updating=false;}SetTime(t);}else if(CurrentReplayFrame is not null)SetTime(CurrentReplayFrame.TimeMs);
  GpuViewport?.Invalidate();
 }
 void ShutdownEmbedded(){Stop();ResetInput();StopFly();unwireGpuSurface?.Invoke();unwireGpuSurface=null;if(sharedGpu){if(GpuViewport is not null)GpuViewport.Failed-=OnGpuFailed;}else GpuViewport?.Stop();host=null;embeddedRoot=null;Close();}
 void Keys(object sender,KeyEventArgs e)
 {
  if(ActiveTake is { } active){if(e.Key==Key.Escape){ExitTake();e.Handled=true;return;}active.Keys(sender,e);return;}
  var typing=Keyboard.FocusedElement is TextBoxBase;var none=e.KeyboardDevice.Modifiers==ModifierKeys.None;
  if(FlyKeys.Contains(e.Key)&&CanFly(Keyboard.FocusedElement,e.KeyboardDevice.Modifiers)){if(!e.IsRepeat){held.Add(e.Key);StartFly();}e.Handled=true;return;}
  if(!typing&&none)
  {
   switch(e.Key)
   {
    case Key.Tab:ToggleUi();e.Handled=true;return;
    case Key.I:ToggleInfo();e.Handled=true;return;
    case Key.F1:ShowControls();e.Handled=true;return;
    case Key.F12:_=RenderAsync();e.Handled=true;return;
    case Key.F:FitTimeline(true);e.Handled=true;return;
    case Key.K when bridge is not null:Act(AddOrUpdateKey);e.Handled=true;return;
    case Key.Delete when bridge?.Delete is not null:Act(DeleteKeyAtPlayhead);e.Handled=true;return;
    case Key.OemComma when bridge is not null:JumpKey(-1);e.Handled=true;return;
    case Key.OemPeriod when bridge is not null:JumpKey(1);e.Handled=true;return;
    case Key.Back when bridge is not null:Act(()=>SetTime(Stage.TimeMs));e.Handled=true;return;
    case Key.End:JumpEdge(1);e.Handled=true;return;
   }
  }
  if(!typing&&e.Key==Key.F12&&e.KeyboardDevice.Modifiers==ModifierKeys.Control){_=RenderStillAsync();e.Handled=true;return;}
  if(!typing&&e.Key==Key.S&&e.KeyboardDevice.Modifiers==ModifierKeys.Control&&bridge is not null){save.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));e.Handled=true;return;}
  if(replay is not null&&e.Key==Key.Space&&!typing){if(IsPlaying)Stop();else play.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));e.Handled=true;return;}
  if(!typing&&none&&e.Key==Key.Home&&replay is not null){JumpEdge(-1);e.Handled=true;return;}
  e.Handled=ProcessMovementKey(e.Key,Keyboard.FocusedElement,e.KeyboardDevice.Modifiers);
 }
 internal bool ProcessMovementKey(Key key,IInputElement? focus,ModifierKeys modifiers)
 {
  if((replay is not null&&!cinematicReplay)||exporting||focus is TextBoxBase or PasswordBox||focus is ComboBox {IsEditable:true}||modifiers.HasFlag(ModifierKeys.Control)||modifiers.HasFlag(ModifierKeys.Alt))return false;var forward=0d;var right=0d;var up=0d;
  switch(key){case Key.W:forward=1;break;case Key.S:forward=-1;break;case Key.A:right=-1;break;case Key.D:right=1;break;case Key.Q:up=-1;break;case Key.E:up=1;break;case Key.Home:Act(()=>FreePose(CameraNavigation.Frame(Stage.SceneBounds,Stage.CurrentPose.Fov)));return true;default:return false;}
  Act(()=>FreePose(CameraNavigation.Move(Stage.CurrentPose,forward,right,up,NavigationStep()*(modifiers.HasFlag(ModifierKeys.Shift)?4:1))));return true;
 }
 double NavigationStep()=>cinematicReplay?25:CameraNavigation.SceneStep(Stage.SceneBounds);
 void FreePose(CameraPose pose){if(replay is not null&&!cinematicReplay)return;Stop();if(cinematicReplay){var frame=replay!.Seek(CurrentReplayFrame?.TimeMs??Stage.TimeMs) with{Camera=pose};CurrentReplayFrame=frame;Stage.SetReplayFrame(frame);if(GpuViewport is not null&&Stage.Visibility==Visibility.Collapsed)GpuViewport.SetReplayFrame(frame);}else Stage.SetPose(pose,Stage.TimeMs);navigating=true;UpdateUi();status.Text="Camera moved (not keyed). Press K to add a key here, or Backspace to go back to the path.";}
 internal void LookCamera(double dx,double dy)=>FreePose(CameraNavigation.Look(Stage.CurrentPose,dx,dy));
 void SetTime(long time)
 {
  navigating=false;
  if(replay is not null){var frame=replay.Seek(time);CurrentReplayFrame=cinematicReplay?frame with{Camera=CameraMath.Sample(shot,time)}:frame;if(cinematicReplay||Stage.Visibility==Visibility.Visible)Stage.SetReplayFrame(CurrentReplayFrame);if(GpuViewport is not null&&Stage.Visibility==Visibility.Collapsed)GpuViewport.SetReplayFrame(CurrentReplayFrame);}else Stage.SetTime(time);
  UpdateUi();
  var active=replay is not null&&CurrentReplayFrame is not null?replay.SegmentAt(CurrentReplayFrame.TimeMs):null;
  status.Text=cinematicReplay?$"{(IsPlaying?"Playing":"Paused")} · shot camera {shot.Keys[0].TimeMs/1000d:0.000}–{shot.Keys[^1].TimeMs/1000d:0.000} s · {CurrentReplayFrame!.Equipment}":replay is null?(IsPlaying?"Playing captured path.":"Move the camera, then press K to keep a new pose."):replay.IsReconstructed?$"RECONSTRUCTED | {CurrentReplayFrame!.Equipment} | {CurrentReplayFrame.AnimationRule} ({CurrentReplayFrame.AnimationConfidence}) | phase inferred":(IsPlaying?"Playing recorded windows; gaps skipped.":"Paused.")+$" Window {replay.SupportedSegments.ToList().IndexOf(active!)+1} of {replay.SupportedSegments.Count} ({active!.StartMs/1000d:0.000}–{active.EndMs/1000d:0.000} s).";
  if(gpuFallbackReason is not null)status.Text+=" "+gpuFallbackReason;
  readoutLine.Text=GpuViewport is {Visibility:Visibility.Visible} gpu?gpu.ReadoutText:Stage.ReadoutText;RebuildKeys();UpdateTimeline();SyncOutliner();
 }
 void UpdateUi()
 {
  var shownTime=CurrentReplayFrame?.TimeMs??Stage.TimeMs;var shownPose=CurrentReplayFrame?.Camera??Stage.CurrentPose;
  updating=true;
  try
  {
   timeline.Value=shownTime;lens.Value=shownPose.Fov;timeField.Text=FormattableString.Invariant($"{shownTime/1000d:0.000}");
   timeLabel.Text=replay is not null&&!cinematicReplay?FormattableString.Invariant($"s  /  {replay.EndMs/1000d:0.000} s"):FormattableString.Invariant($"s  ·  keys {shot.Keys[0].TimeMs/1000d:0.000}–{shot.Keys[^1].TimeMs/1000d:0.000} s");
   var focal=18/Math.Tan(Math.Max(1,shownPose.Fov)*Math.PI/360);lensLabel.Text=FormattableString.Invariant($"Field of view {shownPose.Fov:0.#}°  ·  {focal:0} mm lens");
   double[] values=[shownPose.X,shownPose.Y,shownPose.Z,shownPose.Pitch,shownPose.Yaw,shownPose.Roll];for(var i=0;i<6;i++)if(!poseFields[i].IsKeyboardFocusWithin)poseFields[i].Text=values[i].ToString(i<3?"0.0":"0.00",System.Globalization.CultureInfo.InvariantCulture);
   if(!navigating)cut.IsChecked=shot.Keys.FirstOrDefault(k=>k.TimeMs==shownTime)?.Cut==true;
  }
  finally{updating=false;}
  var editable=cinematicReplay||replay is null;foreach(var f in poseFields)f.IsReadOnly=!editable;
  var keyHere=shot.Keys.Any(k=>k.TimeMs==shownTime);
  capture.Content=IconLabel("",keyHere?"Update key here  (K)":"Add key at playhead  (K)",Brushes.White);
  modeChip.Text=cinematicReplay?"SHOT CAMERA":replay is null?"CAMERA":"PLAYER POV";
  viewportTip.Text=cinematicReplay?(navigating?"Not keyed — press K to keep this view":"Hold right mouse + WASD to fly · wheel = FOV"):replay is not null?"Hold right mouse to fly your own camera":"Hold right mouse + WASD to fly";
  detailsMode.Text=cinematicReplay?"Your shot camera. Fly it in the viewport (hold right mouse + WASD) or type values. Changes become permanent when you add a key.":replay is not null?"Recorded first-person view of the recording player (read-only).":"Studio camera.";
  keyHint.Text=cinematicReplay?$"Keys are camera positions over time. This shot camera started with two keys at {shot.Keys[0].TimeMs/1000d:0.000} s and {shot.Keys[^1].TimeMs/1000d:0.000} s (the start and end, both at the recorded view). Move the playhead, fly to a new view and add a key; the camera moves smoothly between keys. Up to 10 s inside this replay window.":"Keys are camera positions over time.";
  if(replay is not null&&CurrentReplayFrame is { } f2){var seg=replay.SegmentAt(f2.TimeMs);var idx=seg is null?0:replay.SupportedSegments.ToList().IndexOf(seg)+1;var smonk=f2.TimeMs>=RecordedSecondActor.StartMs&&f2.TimeMs<=RecordedSecondActor.EndMs;replayInfo.Text=FormattableString.Invariant($"Window {idx} of {replay.SupportedSegments.Count}: {seg?.StartMs/1000d:0.000}–{seg?.EndMs/1000d:0.000} s\nWeapon: {f2.Equipment} ({f2.Magazine}/{f2.Reserve})\nOther players shown: {(smonk?"Smonk (actor 968)":"none in this window")}\nMap: partial B Site extraction");}
  else replayInfo.Text="Static imported scene.";
  var qi=RenderSettings.Quality;renderSummary.Text=$"{RenderSettings.Qualities[qi].Label} · {RenderSettings.Sizes[RenderSettings.Size].Label}"+(qi>0?$" · {RenderSettings.Looks[RenderSettings.Look]} look":"")+$"\n{RenderSettings.Qualities[qi].Detail}";
  UpdateControls();
 }
 void UpdateControls()
 {
  tools.IsEnabled=!exporting&&(replay is null||cinematicReplay);timeline.IsEnabled=!exporting;play.IsEnabled=!exporting;pause.IsEnabled=!exporting;capture.IsEnabled=bridge is not null&&!exporting;save.IsEnabled=bridge is not null&&!exporting&&!navigating;export.IsEnabled=(bridge is not null||replay is not null)&&!exporting&&!navigating;cancelExport.Visibility=exporting?Visibility.Visible:Visibility.Collapsed;cancelExport.IsEnabled=exporting;cut.IsEnabled=bridge is not null&&!exporting&&Stage.TimeMs>shot.Keys[0].TimeMs;
  var now=CurrentReplayFrame?.TimeMs??Stage.TimeMs;deleteKey.IsEnabled=bridge?.Delete is not null&&!exporting&&shot.Keys.Count>2&&shot.Keys.Any(k=>k.TimeMs==now);resetView.IsEnabled=navigating&&!exporting;progress.Visibility=exporting?Visibility.Visible:Visibility.Collapsed;
 }
 void ReplacePath(CameraShot path){shot=CameraMath.CopyShot(path);Stage.ReplaceShot(shot);updating=true;try{timeline.Minimum=shot.Keys[0].TimeMs;timeline.Maximum=shot.Keys[^1].TimeMs;}finally{updating=false;}ApplyEditableRange();BuildOutliner();UpdateTimeline();}
 void RefreshPath(){if(bridge is null)return;var time=Stage.TimeMs;ReplacePath(bridge.Refresh());SetTime(Math.Clamp(time,(long)timeline.Minimum,(long)timeline.Maximum));}
 // ---- rendering
 string RenderLabel=>RenderSettings.PathTraced?$"path traced, {RenderSettings.Qualities[RenderSettings.Quality].Label}":"live renderer";
 string Progress(Stopwatch watch,string what,int done,int total){progress.Maximum=Math.Max(1,total);progress.Value=done;if(done<=0||done>=total)return $"{what} ({RenderLabel}): {done}/{total}";var left=TimeSpan.FromSeconds(watch.Elapsed.TotalSeconds/done*(total-done));return $"{what} ({RenderLabel}): {done}/{total}, about {RenderSettings.Duration(left.TotalSeconds)} left";}
 void OpenFolder(string path){if(!RenderSettings.OpenFolderWhenDone||NativePlacement.Offscreen)return;try{Process.Start(new ProcessStartInfo("explorer.exe",File.Exists(path)?$"/select,\"{path}\"":$"\"{path}\""){UseShellExecute=true});}catch(Exception){}}
 async Task RenderAsync()
 {
  if(exporting||navigating&&!cinematicReplay)return;
  if(replay is null){await ExportAsync();return;}
  var window=CurrentReplayFrame is null?null:replay.SegmentAt(CurrentReplayFrame.TimeMs);
  var windowLabel=window is null?"current window":FormattableString.Invariant($"window {replay.SupportedSegments.ToList().IndexOf(window)+1} ({window.StartMs/1000d:0.0}–{window.EndMs/1000d:0.0} s)");
  var dialog=new RenderDialog(DialogOwner,cinematicReplay?FormattableString.Invariant($"{shot.Keys[0].TimeMs/1000d:0.000}–{shot.Keys[^1].TimeMs/1000d:0.000} s"):null,shot.Keys[^1].TimeMs-shot.Keys[0].TimeMs,windowLabel,window is null?0:window.EndMs-window.StartMs,GpuViewport is not null,deliveryFormats:false,passesAvailable:false);
  if(NativePlacement.Offscreen){dialog.WindowStartupLocation=WindowStartupLocation.Manual;dialog.Left=NativePlacement.Left;dialog.Top=NativePlacement.Top;}
  if(dialog.ShowDialog()!=true){UpdateUi();return;}UpdateUi();
  if(dialog.Choice==RenderDialog.Target.Still){await RenderStillAsync();return;}
  Stop();ResetInput();exportCancellation=new();exporting=true;UpdateControls();var watch=Stopwatch.StartNew();
  try
  {
   Directory.CreateDirectory(RenderSettings.OutputFolder);string? directory=null;
   if(dialog.Choice==RenderDialog.Target.Shot&&bridge?.ExportTo is { } exportTo)directory=await exportTo(DialogOwner,RenderSettings.OutputFolder,RenderSettings.Fps,(done,total)=>status.Text=Progress(watch,"Rendering shot camera",done,total),exportCancellation.Token);
   else if(GpuViewport is {ProfileGpuViewmodel:true} gpu&&window is not null)
   {
    directory=Path.Combine(RenderSettings.OutputFolder,"MVM Player POV "+DateTime.Now.ToString("yyyyMMdd-HHmmss")+"-"+Guid.NewGuid().ToString("N")[..6]);
    await ReplaySequenceExport.RunGpuAsync(replay,gpu,directory,RenderSettings.Fps,(done,total)=>status.Text=Progress(watch,"Rendering player POV",done,total),exportCancellation.Token,window);
   }
   status.Text=directory is null?"Render canceled.":"Image sequence saved: "+directory;status.ToolTip=status.Text;if(directory is not null)OpenFolder(directory);
  }
  catch(OperationCanceledException){status.Text="Render canceled. Finished frames are kept.";}
  catch(Exception error){status.Text="Render stopped: "+error.Message;status.ToolTip=status.Text;}
  finally{if(CurrentReplayFrame is not null&&GpuViewport is {ProfileGpuViewmodel:true} g&&Stage.Visibility==Visibility.Collapsed)g.SetReplayFrame(CurrentReplayFrame);exporting=false;exportCancellation?.Dispose();exportCancellation=null;UpdateControls();}
 }
 internal async Task RenderStillAsync()
 {
  if(exporting||GpuViewport is not {ProfileGpuViewmodel:true} gpu||CurrentReplayFrame is not { } frame){status.Text="Still renders need the GPU viewport.";return;}
  Stop();ResetInput();exportCancellation=new();exporting=true;UpdateControls();var watch=Stopwatch.StartNew();
  try
  {
   int w=RenderSettings.ExportWidth,h=RenderSettings.ExportHeight;var spp=RenderSettings.Samples;var overlay=!cinematicReplay;
   byte[] pixels=RenderSettings.PathTraced
    ?await gpu.CapturePathTracedFrameAsync(frame,w,h,spp,n=>{progress.Maximum=spp;progress.Value=n;status.Text=$"Rendering still ({RenderLabel}): {n}/{spp} samples, {watch.Elapsed.TotalSeconds:0} s";},overlay).WaitAsync(exportCancellation.Token)
    :await gpu.CaptureExportFrameAsync(frame,w,h,exportCancellation.Token,includeFirstPersonOverlay:overlay);
   Directory.CreateDirectory(RenderSettings.OutputFolder);
   var file=Path.Combine(RenderSettings.OutputFolder,FormattableString.Invariant($"MVM Still {frame.TimeMs/1000d:0.000}s {RenderSettings.Qualities[RenderSettings.Quality].Label} {w}x{h} {DateTime.Now:yyyyMMdd-HHmmss}.png"));
   var bitmap=System.Windows.Media.Imaging.BitmapSource.Create(w,h,96,96,PixelFormats.Bgra32,null,pixels,w*4);var encoder=new System.Windows.Media.Imaging.PngBitmapEncoder();encoder.Frames.Add(System.Windows.Media.Imaging.BitmapFrame.Create(bitmap));NativeStage.WriteAtomicFile(file,encoder.Save);
   status.Text=$"Still saved ({watch.Elapsed.TotalSeconds:0} s): {file}";status.ToolTip=status.Text;LastStillPath=file;OpenFolder(file);
  }
  catch(OperationCanceledException){status.Text="Still render canceled.";}
  catch(Exception error){status.Text="Still render stopped: "+error.Message;status.ToolTip=status.Text;}
  finally{if(GpuViewport is {ProfileGpuViewmodel:true} g&&CurrentReplayFrame is not null)g.SetReplayFrame(CurrentReplayFrame);exporting=false;exportCancellation?.Dispose();exportCancellation=null;UpdateControls();}
 }
 internal string? LastStillPath {get;private set;}
 internal SequencerTimeline SequencerForChecks=>seq;internal bool PanelsHidden=>uiHidden;
 async Task ExportAsync()
 {
  if(bridge is null||exporting||navigating)return;Stop();ResetInput();exportCancellation=new();exporting=true;UpdateControls();status.Text="Choose a parent folder for a new PNG sequence.";var watch=Stopwatch.StartNew();
  try{var directory=await bridge.Export(DialogOwner,(done,total)=>status.Text=Progress(watch,"Exporting clean PNGs",done,total),exportCancellation.Token);status.Text=directory is null?"Export canceled.":"PNG sequence saved: "+directory;status.ToolTip=status.Text;}
  catch(OperationCanceledException){status.Text="Export canceled. Completed frames are retained; no complete proof was written.";}
  catch(Exception error){status.Text="Export stopped: "+error.Message;status.ToolTip=status.Text;}
  finally{exporting=false;exportCancellation.Dispose();exportCancellation=null;UpdateControls();}
 }
 async Task OpenReplayDialogAsync(){var picker=new Microsoft.Win32.OpenFileDialog{Title="Open replay",Filter="VALORANT replay (*.vrf)|*.vrf"};if(picker.ShowDialog(this)==true)await OpenReplayAsync(picker.FileName);}
 internal async Task<NativeStageWindow?> OpenReplayAsync(string path,bool show=true)
 {
  Stop();status.Text="Opening replay...";try{var next=replay?.IsReconstructed==true?await ReplayViewerLauncher.CreateReconstructedAsync(path,experimentalGpu):await ReplayViewerLauncher.CreateAsync(path,experimentalGpu);if(show)next.Show();Close();return next;}catch(Exception error){status.Text="Replay was not opened: "+error.Message+" The current view is preserved.";status.ToolTip=status.Text;return null;}
 }
}
