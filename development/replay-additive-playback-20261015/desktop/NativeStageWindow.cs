using System.Diagnostics;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
namespace ValorantMvm;
public sealed class NativeStageWindow : Window
{
 readonly PreviewBridge? bridge;CameraShot shot;readonly Slider timeline,lens;readonly CheckBox cut;readonly TextBlock status=new();readonly TextBlock timeLabel,lensLabel;readonly Button play,pause,capture,save,export,cancelExport;readonly StackPanel tools;
 readonly ReplayClip? replay;
 public ReplayFrame? CurrentReplayFrame {get;private set;}
 public bool IsPlaying=>timer.IsEnabled;
 readonly Stopwatch clock=new();readonly DispatcherTimer timer=new(){Interval=TimeSpan.FromMilliseconds(1000d/30)};
 bool updating,navigating,exporting,looking;long resume;Point lastMouse;CancellationTokenSource? exportCancellation;
 public NativeStage Stage {get;}
 public bool HasUncapturedView=>navigating;
 public NativeStageWindow(CameraShot source,GltfScene? imported=null,PreviewBridge? edit=null,ReplayClip? replaySource=null)
 {
  NameScope.SetNameScope(this,new NameScope());shot=CameraMath.CopyShot(source);bridge=edit;replay=replaySource;
  Title="Local camera studio - "+shot.Name;Width=1280;Height=840;MinWidth=900;MinHeight=640;
  Stage=new NativeStage(shot,imported,replay is not null);var root=new DockPanel{Background=Brush("Base",28,27,25)};Content=root;
  var toolbar=new StackPanel{Orientation=Orientation.Horizontal,Margin=new(12,8,12,8)};DockPanel.SetDock(toolbar,Dock.Top);root.Children.Add(toolbar);
  if(replay is not null){var open=Button("OpenReplay","Open replay",()=>{});open.Click+=async(s,e)=>{var picker=new Microsoft.Win32.OpenFileDialog{Title="Open replay",Filter="VALORANT replay (*.vrf)|*.vrf"};if(picker.ShowDialog(this)==true)await OpenReplayAsync(picker.FileName);};toolbar.Children.Add(open);}
  play=Button("PlayPath",replay is null?"Play path":"Play replay",()=>{RefreshPath();resume=Stage.TimeMs>=shot.Keys[^1].TimeMs?shot.Keys[0].TimeMs:Stage.TimeMs;SetTime(resume);clock.Restart();timer.Start();if(replay is not null)status.Text="Playing recorded replay clip.";});
  pause=Button("PausePath","Pause",Stop);save=Button("SaveCapturedProject","Save project",()=>{if(bridge is null)return;bridge.Save();status.Text="Project saved. Captured camera keys are retained.";});
  export=Button("ExportFrames","Export PNGs",()=>{});export.Click+=async(s,e)=>await ExportAsync();
  cancelExport=Button("CancelExport","Cancel export",()=>{});cancelExport.Click+=(s,e)=>exportCancellation?.Cancel();
  toolbar.Children.Add(play);toolbar.Children.Add(pause);if(replay is null)toolbar.Children.Add(save);toolbar.Children.Add(export);toolbar.Children.Add(cancelExport);if(replay is not null)toolbar.Children.Add(Button("CameraTools","Camera tools",()=>{var path=Path.Combine(AppContext.BaseDirectory,"sample-project","B Site static snapshot.mvmproject");var main=new MainWindow(ProjectSession.Open(path)){Title="Cinematic camera tools - camera time, separate from replay"};main.ShowAuthoring();main.Show();}));toolbar.Children.Add(new TextBlock{Text=replay is null?"LOCAL CAMERA STUDIO":"RECORDED REPLAY CLIP",Foreground=Brush("Muted",154,147,138),FontSize=11,Margin=new(12,0,0,0),VerticalAlignment=VerticalAlignment.Center});
  var footer=new StackPanel{Margin=new(12,8,12,8)};DockPanel.SetDock(footer,Dock.Bottom);root.Children.Add(footer);var scrub=new Grid();scrub.ColumnDefinitions.Add(new(){Width=new GridLength(1,GridUnitType.Star)});scrub.ColumnDefinitions.Add(new(){Width=GridLength.Auto});footer.Children.Add(scrub);
  timeline=new Slider{Name="SceneTimeline",Minimum=shot.Keys[0].TimeMs,Maximum=shot.Keys[^1].TimeMs,SmallChange=1,LargeChange=1000,TickFrequency=1,IsSnapToTickEnabled=true,IsMoveToPointEnabled=true,Margin=new(0,0,12,0)};RegisterName(timeline.Name,timeline);scrub.Children.Add(timeline);
  timeLabel=new TextBlock{FontFamily=new("Consolas"),FontSize=11,MinWidth=145,VerticalAlignment=VerticalAlignment.Center};Grid.SetColumn(timeLabel,1);scrub.Children.Add(timeLabel);
  status=new TextBlock{Text="Move the camera, then Capture key. Scrub to another time and repeat.",Foreground=Brush("Accent",210,164,83),FontSize=11,Margin=new(0,5,0,0),TextTrimming=TextTrimming.CharacterEllipsis};footer.Children.Add(status);
  var body=new Grid();body.ColumnDefinitions.Add(new(){Width=new GridLength(1,GridUnitType.Star)});body.ColumnDefinitions.Add(new(){Width=new GridLength(236)});root.Children.Add(body);body.Children.Add(Stage);
  tools=new StackPanel();var panel=new Border{Background=Brush("Panel",36,35,32),BorderBrush=Brush("Line",58,55,47),BorderThickness=new(1),CornerRadius=new(6),Padding=new(12),Margin=new(12,0,12,0),Child=new ScrollViewer{Content=tools,VerticalScrollBarVisibility=ScrollBarVisibility.Auto,HorizontalScrollBarVisibility=ScrollBarVisibility.Disabled}};Grid.SetColumn(panel,1);body.Children.Add(panel);
  tools.Children.Add(new TextBlock{Text=replay is null?"CAMERA VIEW":"REPLAY POV",FontWeight=FontWeights.SemiBold});tools.Children.Add(new TextBlock{Text=shot.Name,Foreground=Brush("Muted",154,147,138),FontSize=11,TextWrapping=TextWrapping.Wrap,Margin=new(0,6,0,12)});
  tools.Children.Add(new TextBlock{Text=replay is not null?"Replay time drives movement and scene state.\n\nUse Play replay / Pause or scrub the timeline.\n\nCamera tools open a separate authored-camera workspace.":"RMB drag to look\nWASD move · Q/E lower/raise\nShift moves faster · wheel adjusts FOV",Foreground=Brush("Muted",154,147,138),FontSize=11,TextWrapping=TextWrapping.Wrap,Margin=new(0,0,0,12)});
  var movement=new Grid();movement.ColumnDefinitions.Add(new());movement.ColumnDefinitions.Add(new());for(var row=0;row<3;row++)movement.RowDefinitions.Add(new(){Height=GridLength.Auto});
  void MoveButton(string name,string label,int row,int column,double forward,double right,double up){var control=Button(name,label,()=>FreePose(CameraNavigation.Move(Stage.CurrentPose,forward,right,up,CameraNavigation.SceneStep(Stage.SceneBounds))));Grid.SetRow(control,row);Grid.SetColumn(control,column);control.Margin=new(0,0,column==0?6:0,6);movement.Children.Add(control);}
  MoveButton("MoveForward","Forward",0,0,1,0,0);MoveButton("MoveBack","Back",0,1,-1,0,0);MoveButton("MoveLeft","Left",1,0,0,-1,0);MoveButton("MoveRight","Right",1,1,0,1,0);MoveButton("MoveDown","Down",2,0,0,0,-1);MoveButton("MoveUp","Up",2,1,0,0,1);tools.Children.Add(movement);
  tools.Children.Add(Button("FrameView","Frame view",()=>FreePose(CameraNavigation.Frame(Stage.SceneBounds,Stage.CurrentPose.Fov))));tools.Children.Add(Button("ResetView","Reset to path",()=>SetTime(Stage.TimeMs)));
  lensLabel=new TextBlock{FontFamily=new("Consolas"),FontSize=11,Margin=new(0,16,0,4)};tools.Children.Add(lensLabel);lens=new Slider{Name="PreviewFov",Minimum=0,Maximum=180,SmallChange=1,LargeChange=5,IsMoveToPointEnabled=true};RegisterName(lens.Name,lens);tools.Children.Add(lens);
  cut=new CheckBox{Name="CaptureCut",Content="Cut into this key",Margin=new(0,14,0,8)};RegisterName(cut.Name,cut);tools.Children.Add(cut);
  capture=Button("CaptureKey","Capture key",()=>{Stop();if(bridge is null)return;var path=bridge.Capture(Stage.TimeMs,Stage.CurrentPose,cut.IsEnabled&&cut.IsChecked==true);ReplacePath(path);SetTime(Stage.TimeMs);status.Text="Camera pose captured at this time. Save project to retain it.";});capture.Style=TryFindResource("Primary") as Style;tools.Children.Add(capture);
  tools.Children.Add(new TextBlock{Text=replay is not null?"Validated owned-replay clip only.\n\nPartial scene; bound idle-base fallback and shot-timed fire. Selection/phase inferred; locomotion and reload unavailable.\n\n21 source textures; linear-space tint fixed. Stone layer proxy; native lighting/shaders and cosmetics incomplete.":"Capture replaces a key at this time or inserts a new key.\n\nPreview and PNG export share a 16:9 camera. PNGs: 1280 × 720, 24 FPS, up to 30 seconds.\n\nImported content is static. No replay actors or game camera are controlled.",Foreground=Brush("Muted",154,147,138),FontSize=11,TextWrapping=TextWrapping.Wrap,Margin=new(0,12,0,0)});
  timeline.ValueChanged+=(s,e)=>{if(updating||exporting)return;Stop();SetTime((long)Math.Round(e.NewValue));};lens.ValueChanged+=(s,e)=>{if(!updating&&!exporting)Act(()=>FreePose(CameraNavigation.Lens(Stage.CurrentPose,e.NewValue)));};
  timer.Tick+=(s,e)=>{var time=Math.Min(shot.Keys[^1].TimeMs,resume+clock.ElapsedMilliseconds);SetTime(time);if(time==shot.Keys[^1].TimeMs)Stop();};
  var surface=Stage.NavigationSurface;surface.MouseRightButtonDown+=(s,e)=>{if(exporting||replay is not null)return;looking=surface.CaptureMouse();lastMouse=e.GetPosition(surface);surface.Cursor=looking?Cursors.SizeAll:Cursors.Arrow;e.Handled=true;};surface.MouseRightButtonUp+=(s,e)=>{ResetInput();e.Handled=true;};surface.LostMouseCapture+=(s,e)=>ResetInput();
  surface.MouseMove+=(s,e)=>ProcessLookPoint(e.GetPosition(surface),e.RightButton==MouseButtonState.Pressed);surface.MouseWheel+=(s,e)=>{if(exporting)return;Act(()=>FreePose(CameraNavigation.Lens(Stage.CurrentPose,Stage.CurrentPose.Fov-e.Delta/120d*2)));e.Handled=true;};
  PreviewKeyDown+=Keys;Deactivated+=(s,e)=>ResetInput();Activated+=(s,e)=>{if(!navigating&&!exporting&&bridge is not null)Act(RefreshPath);};Closing+=(s,e)=>{if(exporting){exportCancellation?.Cancel();e.Cancel=true;status.Text="Canceling export. Close again after it stops.";}};Closed+=(s,e)=>{Stop();ResetInput();};SetTime(replay is null?shot.Keys[0].TimeMs:50834);UpdateControls();
 }
 Brush Brush(string key,byte r,byte g,byte b)=>TryFindResource(key) as Brush??new SolidColorBrush(Color.FromRgb(r,g,b));
 Button Button(string name,string label,Action action){var button=new Button{Name=name,Content=label,Margin=new(0,0,6,6)};RegisterName(name,button);button.Click+=(s,e)=>Act(action);return button;}
 void Act(Action action){try{if(!exporting)action();}catch(Exception error){status.Text=error.Message;status.ToolTip=error.Message;}}
 void Stop(){timer.Stop();clock.Stop();if(replay is not null)status.Text="Paused. Scrub replay time or Play replay. Supported clip 00:48.005-00:53.998.";}
 void ResetInput(){looking=false;var surface=Stage.NavigationSurface;if(surface.IsMouseCaptured)surface.ReleaseMouseCapture();surface.Cursor=Cursors.Arrow;}
 internal void ProcessLookPoint(Point point,bool rightPressed){if(!looking||exporting)return;if(!rightPressed){ResetInput();return;}var delta=point-lastMouse;lastMouse=point;Act(()=>LookCamera(delta.X,delta.Y));}
 void Keys(object sender,KeyEventArgs e)
 {
  if(replay is not null&&e.Key==Key.Space){if(timer.IsEnabled)Stop();else play.RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Button.ClickEvent));e.Handled=true;return;}e.Handled=ProcessMovementKey(e.Key,Keyboard.FocusedElement,e.KeyboardDevice.Modifiers);
 }
 internal bool ProcessMovementKey(Key key,IInputElement? focus,ModifierKeys modifiers)
 {
  if(replay is not null||exporting||focus is TextBoxBase or PasswordBox||focus is ComboBox {IsEditable:true}||modifiers.HasFlag(ModifierKeys.Control)||modifiers.HasFlag(ModifierKeys.Alt))return false;var forward=0d;var right=0d;var up=0d;
  switch(key){case Key.W:forward=1;break;case Key.S:forward=-1;break;case Key.A:right=-1;break;case Key.D:right=1;break;case Key.Q:up=-1;break;case Key.E:up=1;break;case Key.Home:Act(()=>FreePose(CameraNavigation.Frame(Stage.SceneBounds,Stage.CurrentPose.Fov)));return true;default:return false;}
  Act(()=>FreePose(CameraNavigation.Move(Stage.CurrentPose,forward,right,up,CameraNavigation.SceneStep(Stage.SceneBounds)*(modifiers.HasFlag(ModifierKeys.Shift)?4:1))));return true;
 }
 void FreePose(CameraPose pose){if(replay is not null)return;Stop();Stage.SetPose(pose,Stage.TimeMs);navigating=true;UpdateUi();status.Text="Uncaptured view. Capture key at this time, or Reset to path.";}
 internal void LookCamera(double dx,double dy)=>FreePose(CameraNavigation.Look(Stage.CurrentPose,dx,dy));
 void SetTime(long time){navigating=false;if(replay is not null){CurrentReplayFrame=replay.Seek(time);Stage.SetReplayFrame(CurrentReplayFrame);}else Stage.SetTime(time);UpdateUi();status.Text=replay is null?(timer.IsEnabled?"Playing captured path.":"Captured path view. Move the camera, then Capture key to keep a new pose."):(timer.IsEnabled?"Playing recorded replay clip.":"Paused. Scrub the replay timeline or Play replay.")+" Supported 00:48.005-00:53.998; partial scene / approximate pose.";}
 void UpdateUi()
 {
  updating=true;try{timeline.Value=Stage.TimeMs;lens.Value=Stage.CurrentPose.Fov;timeLabel.Text=FormattableString.Invariant($"{Stage.TimeMs/1000d:0.000}s / {shot.Keys[^1].TimeMs/1000d:0.000}s");lensLabel.Text=FormattableString.Invariant($"Horizontal FOV {Stage.CurrentPose.Fov:0.##}°");if(!navigating)cut.IsChecked=shot.Keys.FirstOrDefault(k=>k.TimeMs==Stage.TimeMs)?.Cut==true;}finally{updating=false;}UpdateControls();
 }
 void UpdateControls(){tools.IsEnabled=!exporting&&replay is null;timeline.IsEnabled=!exporting;play.IsEnabled=!exporting;pause.IsEnabled=!exporting;capture.IsEnabled=bridge is not null&&!exporting;save.IsEnabled=bridge is not null&&!exporting&&!navigating;export.IsEnabled=(bridge is not null||replay is not null)&&!exporting&&!navigating;cancelExport.Visibility=exporting?Visibility.Visible:Visibility.Collapsed;cancelExport.IsEnabled=exporting;cut.IsEnabled=bridge is not null&&!exporting&&Stage.TimeMs>shot.Keys[0].TimeMs;}
 void ReplacePath(CameraShot path){shot=CameraMath.CopyShot(path);Stage.ReplaceShot(shot);updating=true;try{timeline.Minimum=shot.Keys[0].TimeMs;timeline.Maximum=shot.Keys[^1].TimeMs;}finally{updating=false;}}
 void RefreshPath(){if(bridge is null)return;var time=Stage.TimeMs;ReplacePath(bridge.Refresh());SetTime(Math.Clamp(time,shot.Keys[0].TimeMs,shot.Keys[^1].TimeMs));}
 async Task ExportAsync()
 {
  if((bridge is null&&replay is null)||exporting||navigating)return;Stop();ResetInput();exportCancellation=new();exporting=true;UpdateControls();status.Text="Choose a parent folder for a new PNG sequence.";
  try{string? directory;if(replay is not null){var picker=new Microsoft.Win32.OpenFolderDialog{Title="Export replay PNGs to a parent folder"};directory=null;if(picker.ShowDialog(this)==true){directory=Path.Combine(picker.FolderName,"MVM Replay PNGs "+DateTime.UtcNow.ToString("yyyyMMdd-HHmmss")+"-"+Guid.NewGuid().ToString("N")[..8]);await ReplaySequenceExport.RunAsync(replay,directory,24,(done,total)=>status.Text=$"Exporting replay PNGs: {done}/{total}",exportCancellation.Token);}}else directory=await bridge!.Export(this,(done,total)=>status.Text=$"Exporting clean PNGs: {done}/{total}",exportCancellation.Token);status.Text=directory is null?"Export canceled.":"PNG sequence saved: "+directory;status.ToolTip=status.Text;}
  catch(OperationCanceledException){status.Text="Export canceled. Completed frames are retained; no complete proof was written.";}
  catch(Exception error){status.Text="Export stopped: "+error.Message;status.ToolTip=status.Text;}
  finally{exporting=false;exportCancellation.Dispose();exportCancellation=null;UpdateControls();}
 }
 internal async Task<NativeStageWindow?> OpenReplayAsync(string path,bool show=true)
 {
  Stop();status.Text="Opening replay...";try{var next=await ReplayViewerLauncher.CreateAsync(path);if(show)next.Show();Close();return next;}catch(Exception error){status.Text="Replay was not opened: "+error.Message+" The current view is preserved.";status.ToolTip=status.Text;return null;}
 }
}

