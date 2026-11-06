using System.Diagnostics;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Threading;
namespace ValorantMvm;
public sealed class ActorDiagnosticWindow:Window
{
 readonly ComboBox fixturePicker;readonly Slider timeline;readonly TextBlock sourceStatus,frameStatus,timeLabel;readonly StackPanel inspector;readonly Border host;readonly Button play,pause,previous,next,frame;
 readonly DispatcherTimer timer=new(){Interval=TimeSpan.FromMilliseconds(1000d/30)};readonly Stopwatch clock=new();long resume;bool updating,loading,closed;int generation;long[] observations=[];
 public ActorDiagnosticView? View {get;private set;}
 public Task Ready {get;private set;}=Task.CompletedTask;
 public string SourceStatus=>sourceStatus.Text;
 public long CurrentTimeMs=>View?.TimeMs??0;
 public ActorDiagnosticWindow()
 {
  NameScope.SetNameScope(this,new NameScope());Resources.MergedDictionaries.Add(new ResourceDictionary{Source=new Uri("/"+typeof(ActorDiagnosticWindow).Assembly.GetName().Name+";component/ActorDiagnosticTheme.xaml",UriKind.Relative)});Title="Public replay motion diagnostics";Width=1280;Height=840;MinWidth=1000;MinHeight=680;
  var root=new DockPanel{Background=new SolidColorBrush(Color.FromRgb(28,27,25)),Margin=new(12)};Content=root;
  var header=new StackPanel();DockPanel.SetDock(header,Dock.Top);root.Children.Add(header);header.Children.Add(new TextBlock{Text="PUBLIC REPLAY MOTION · DIAGNOSTIC GLYPHS",Foreground=ColorBrush(210,164,83),FontSize=16,FontWeight=FontWeights.SemiBold});
  header.Children.Add(new TextBlock{Text="Captured positions and view direction. Character meshes, body animation and map alignment are unavailable.",Foreground=ColorBrush(154,147,138),FontSize=11,TextWrapping=TextWrapping.Wrap,Margin=new(0,5,0,8)});
  fixturePicker=new ComboBox{Name="DiagnosticFixture",Style=(Style)FindResource("DiagnosticFixturePicker"),Margin=new(0,0,0,8),MinHeight=30};RegisterName(fixturePicker.Name,fixturePicker);header.Children.Add(fixturePicker);
  sourceStatus=new TextBlock{Name="DiagnosticDataStatus",TextWrapping=TextWrapping.Wrap,Foreground=ColorBrush(210,164,83),FontSize=11,Margin=new(0,0,0,10)};RegisterName(sourceStatus.Name,sourceStatus);header.Children.Add(sourceStatus);
  var bottom=new StackPanel{Margin=new(0,8,0,0)};DockPanel.SetDock(bottom,Dock.Bottom);root.Children.Add(bottom);var toolbar=new StackPanel{Orientation=Orientation.Horizontal};bottom.Children.Add(toolbar);
  play=Button("DiagnosticPlay","Play",()=>{if(View is null||loading)return;resume=CurrentTimeMs>=View.Data.Fixture.DurationMs?0:CurrentTimeMs;SetTime(resume);clock.Restart();timer.Start();});pause=Button("DiagnosticPause","Pause",Stop);previous=Button("PreviousObservation","Previous observation",()=>Step(-1));next=Button("NextObservation","Next observation",()=>Step(1));frame=Button("DiagnosticFrame","Frame tracks",()=>View?.FrameView());foreach(var button in new[]{play,pause,previous,next,frame})toolbar.Children.Add(button);
  timeLabel=new TextBlock{FontFamily=new("Consolas"),FontSize=11,Margin=new(12,0,0,0),VerticalAlignment=VerticalAlignment.Center};toolbar.Children.Add(timeLabel);
  timeline=new Slider{Name="DiagnosticTimeline",Minimum=0,Maximum=1,SmallChange=1,LargeChange=1000,TickFrequency=1,IsSnapToTickEnabled=true,IsMoveToPointEnabled=true,Margin=new(0,6,0,4)};RegisterName(timeline.Name,timeline);bottom.Children.Add(timeline);frameStatus=new TextBlock{Foreground=ColorBrush(210,164,83),FontSize=11,TextWrapping=TextWrapping.Wrap};bottom.Children.Add(frameStatus);
  var body=new Grid();body.ColumnDefinitions.Add(new(){Width=new GridLength(1,GridUnitType.Star)});body.ColumnDefinitions.Add(new(){Width=new GridLength(300)});root.Children.Add(body);host=new Border{Background=Brushes.Black};body.Children.Add(host);inspector=new StackPanel();var side=new Border{Background=ColorBrush(36,35,32),BorderBrush=ColorBrush(58,55,47),BorderThickness=new(1),Padding=new(12),Margin=new(12,0,0,0),Child=new ScrollViewer{Content=inspector,VerticalScrollBarVisibility=ScrollBarVisibility.Auto}};Grid.SetColumn(side,1);body.Children.Add(side);
  timeline.ValueChanged+=(s,e)=>{if(updating||loading)return;Stop();SetTime((long)Math.Round(e.NewValue));};timer.Tick+=(s,e)=>{if(View is null)return;var time=Math.Min(View.Data.Fixture.DurationMs,resume+clock.ElapsedMilliseconds);SetTime(time);if(time==View.Data.Fixture.DurationMs)Stop();};
  fixturePicker.SelectionChanged+=(s,e)=>{Stop();if(fixturePicker.SelectedItem is ActorFixtureEntry entry)Ready=LoadSelectedAsync(entry);};Closed+=(s,e)=>{closed=true;generation++;Stop();};
  var catalog=ActorFixtureCatalog.Load();fixturePicker.ItemsSource=catalog;fixturePicker.SelectedItem=catalog.First(entry=>entry.Name=="harbor");
 }
 static Brush ColorBrush(byte r,byte g,byte b)=>new SolidColorBrush(Color.FromRgb(r,g,b));
 Button Button(string name,string label,Action action){var button=new Button{Name=name,Content=label,Margin=new(0,0,6,0)};RegisterName(name,button);button.Click+=(s,e)=>{if(!loading)action();};return button;}
 void Stop(){timer.Stop();clock.Stop();}
 async Task LoadSelectedAsync(ActorFixtureEntry entry)
 {
  var request=++generation;loading=true;View=null;host.Child=null;inspector.Children.Clear();UpdateControls();sourceStatus.Text="Loading hash-verified public diagnostic data: "+entry.Label;
  try
  {
   var data=await Task.Run(()=>ActorPlayback.Load(Path.Combine(ActorFixtureCatalog.DirectoryPath,entry.File)));if(closed||request!=generation)return;View=new ActorDiagnosticView(data);host.Child=View;observations=data.Tracks.Values.Where(t=>t.HasCharacterSamples).SelectMany(t=>t.Samples).Where(s=>s.Active&&ActorPlayback.IsCharacterClass(s.ActorClassPath)).Select(s=>s.TimeMs).Distinct().Order().ToArray();
   sourceStatus.Text=$"REAL PUBLIC CAPTURE · {entry.Build.Replace("++Ares-Core+release-","")} · {entry.SampleCount:N0} normalized movement records · {entry.CharacterTrackCount} character tracks / {entry.TrackCount-entry.CharacterTrackCount} helper or unresolved tracks withheld"+(entry.UnsupportedFields.Count>0?"\nSCOPED WARNING: RoundResults remains raw/unsupported; this view uses audited movement only.":"\nCompleted export with no parser diagnostics; gameplay/visual completeness is not established.");sourceStatus.ToolTip=$"Source SHA-256 {entry.SourceSha256}\nParser {ActorFixtureCatalog.ParserCommit}\n{entry.SourceUrl}";
   loading=false;updating=true;timeline.Maximum=entry.DurationMs;updating=false;SetTime(observations[0]);UpdateControls();
  }
  catch(Exception error){if(!closed&&request==generation){loading=false;sourceStatus.Text="Diagnostic data unavailable: "+error.Message;UpdateControls();}}
 }
 void UpdateControls(){var enabled=!loading&&View is not null;foreach(var button in new[]{play,pause,previous,next,frame})button.IsEnabled=enabled;timeline.IsEnabled=enabled;}
 void Step(int direction)
 {
  if(View is null)return;Stop();var index=Array.BinarySearch(observations,CurrentTimeMs);index=index>=0?index+(direction>0?1:-1):direction>0?~index:(~index)-1;if(index<0||index>=observations.Length)return;SetTime(observations[index]);
 }
 void SetTime(long time)
 {
  if(View is null)return;View.SetTime(time);updating=true;timeline.Value=time;updating=false;timeLabel.Text=FormattableString.Invariant($"{time/1000d:0.000}s / {View.Data.Fixture.DurationMs/1000d:0.000}s");
  var candidates=View.States.Where(state=>View.Data.Tracks[state.Guid].HasCharacterSamples).ToArray();var visible=View.VisibleGuids.Count;frameStatus.Text=$"Global replay time {time} ms · {visible}/{candidates.Length} character glyphs visible · {candidates.Count(s=>s.Pose is null)} missing/cut/inactive · positions between samples are estimates";
  inspector.Children.Clear();inspector.Children.Add(new TextBlock{Text="CAPTURED ACTOR STATUS",FontWeight=FontWeights.SemiBold,Margin=new(0,0,0,10)});
  foreach(var state in View.States)
  {
   var track=View.Data.Tracks[state.Guid];var actorClass=state.Pose?.ActorClassPath??track.Samples.First().ActorClassPath??"Unresolved";var text=$"GUID {state.Guid} · {actorClass.Split('/').Last()}\n";
   if(!track.HasCharacterSamples)text+="Helper/unresolved class withheld";else if(state.Pose is not ActorPose pose)text+=state.Status;else
   {
    var raw=pose.PositionCm;var native=View.RenderedOrigin(state.Guid);var direction=View.RenderedDirection(state.Guid);text+=FormattableString.Invariant($"{state.Status}\nUE cm ({raw.X:0.##}, {raw.Y:0.##}, {raw.Z:0.##})\nNative cm ({native?.X:0.##}, {native?.Y:0.##}, {native?.Z:0.##})\nView yaw/pitch {pose.ViewYawDeg:0.##} / {pose.ViewPitchDeg:0.##}°");
    var label=new TextBlock{Text=text,FontSize=11,TextWrapping=TextWrapping.Wrap,Foreground=ColorBrush(237,230,216),Margin=new(0,0,0,14),ToolTip="Captured class: "+actorClass+"\nNative glyph view vector: "+direction};inspector.Children.Add(label);continue;
   }inspector.Children.Add(new TextBlock{Text=text,FontSize=11,TextWrapping=TextWrapping.Wrap,Foreground=ColorBrush(154,147,138),Margin=new(0,0,0,14)});
  }
  inspector.Children.Add(new TextBlock{Text="Glyph size is a visibility aid. GUIDs identify replicated actors within this capture; player identity, teams and body animation are not inferred.\n\nNative Z-up centimetres use (UE Y, UE X, UE Z). This view does not align these coordinates with an imported GLB.",FontSize=11,TextWrapping=TextWrapping.Wrap,Foreground=ColorBrush(154,147,138)});
 }
}


