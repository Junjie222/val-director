using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Media.Media3D;
namespace ValorantMvm;
static class ActorPlaybackVerification
{
 static void Click(ActorDiagnosticWindow window,string name)=>((Button)window.FindName(name)).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
 static byte[] Pixels(BitmapSource image){var pixels=new byte[image.PixelWidth*image.PixelHeight*4];image.CopyPixels(pixels,image.PixelWidth*4,0);return pixels;}
 static void SavePng(BitmapSource image,string path){var encoder=new PngBitmapEncoder();encoder.Frames.Add(BitmapFrame.Create(image));using var output=new FileStream(path,FileMode.CreateNew,FileAccess.Write);encoder.Save(output);}
 static void Screenshot(FrameworkElement element,string path,int width,int height){element.Measure(new Size(width,height));element.Arrange(new Rect(0,0,width,height));element.UpdateLayout();var bitmap=new RenderTargetBitmap(width,height,96,96,PixelFormats.Pbgra32);bitmap.Render(element);SavePng(bitmap,path);}
 static Point3D Point(JsonElement element){var a=element.EnumerateArray().Select(v=>v.GetDouble()).ToArray();return new(a[0],a[1],a[2]);}
 static bool Near(double a,double b)=>Math.Abs(a-b)<1e-7;
 public static async Task RunAsync(string root,Action<bool,string> check)
 {
  var directory=ActorFixtureCatalog.DirectoryPath;var catalog=ActorFixtureCatalog.Load();var harbor=ActorPlayback.Load(Path.Combine(directory,"harbor.json"));var observed=harbor.Seek(134,1121).Pose;
  check(observed is not null&&observed.PositionCm==new Point3D(2182.22,-10517.9,400.3),"Native diagnostic adapter reads the actual Harbor GUID 134 position at 1121 ms");
  check(observed!.NativePosition==new Point3D(-10517.9,2182.22,400.3)&&observed.ViewYawDeg==122.552490234375&&observed.Evidence=="observed","Captured Harbor centimetres swap UE X/Y into the native handedness without scaling or body-pose inference");
  var middle=harbor.Seek(134,1125).Pose;check(middle is not null&&Near(middle.PositionCm.X,2182.17)&&Near(middle.PositionCm.Y,-10517.82)&&Near(middle.PositionCm.Z,400.3)&&middle.Evidence=="interpolated","Native Harbor midpoint matches the independent captured regression expectation");
  var results=new List<object>();var totalSamples=0;var totalOracles=0;
  foreach(var entry in catalog)
  {
   var file=Path.Combine(directory,entry.File);var data=ActorPlayback.Load(file);var samples=0;
   foreach(var track in data.Tracks.Values)foreach(var sample in track.Samples)
   {
    var pose=data.Seek(track.Guid,sample.TimeMs).Pose;
    if(sample.Active&&(pose is null||pose.PositionCm!=sample.PositionCm||pose.ViewYawDeg!=sample.ViewYawDeg||pose.ViewPitchDeg!=sample.ViewPitchDeg||pose.Evidence!="observed"||pose.NativePosition!=new Point3D(sample.PositionCm.Y,sample.PositionCm.X,sample.PositionCm.Z)))throw new Exception($"Observed capture mismatch: {entry.Name}, GUID {track.Guid}, t={sample.TimeMs}");
    if(!sample.Active&&pose is not null)throw new Exception($"Inactive capture shown: {entry.Name}, GUID {track.Guid}, t={sample.TimeMs}");samples++;
   }
   check(samples==entry.SampleCount,$"Every normalized captured record is sought exactly: {entry.Name} ({samples})");
   using var document=JsonDocument.Parse(File.ReadAllBytes(file));var oracles=document.RootElement.GetProperty("seek_oracles").EnumerateArray().Select(o=>o.Clone()).ToArray();var mismatches=0;
   // Expected poses came from the existing Python normalizer/seek, not the native adapter.
   foreach(var oracle in oracles.Reverse())
   {
    var guid=oracle.GetProperty("guid").GetUInt32();var time=oracle.GetProperty("time_ms").GetInt64();var expected=oracle.GetProperty("pose");var found=data.Seek(guid,time).Pose;
    if(expected.ValueKind==JsonValueKind.Null){if(found is not null)mismatches++;continue;}
    var point=Point(expected.GetProperty("position_cm"));if(found is null||!Near(found.PositionCm.X,point.X)||!Near(found.PositionCm.Y,point.Y)||!Near(found.PositionCm.Z,point.Z)||!Near(found.ViewYawDeg,expected.GetProperty("view_yaw_deg").GetDouble())||!Near(found.ViewPitchDeg,expected.GetProperty("view_pitch_deg").GetDouble())||found.Evidence!=expected.GetProperty("evidence").GetString()||found.ActorClassPath!=expected.GetProperty("actor_class_path").GetString())mismatches++;
   }
   check(mismatches==0,$"Native reverse seeks agree with independent Python captured-data oracles: {entry.Name} ({oracles.Length})");var anchor=oracles[oracles.Length/2];var g=anchor.GetProperty("guid").GetUInt32();var t=anchor.GetProperty("time_ms").GetInt64();var first=data.Seek(g,t);data.Seek(g,entry.DurationMs);data.Seek(g,0);check(first==data.Seek(g,t),"Captured seek is independent of previous timeline direction: "+entry.Name);
   var view=new ActorDiagnosticView(data);foreach(var time in oracles.Select(o=>o.GetProperty("time_ms").GetInt64()).Distinct())
   {view.SetTime(time);if(view.VisibleGuids.Any(guid=>!data.Tracks[guid].HasCharacterSamples||!ActorPlayback.IsCharacterClass(data.Seek(guid,time).Pose?.ActorClassPath)))throw new Exception("Non-character marker rendered: "+entry.Name);}
   check(view.VisibleGuids.Count<=entry.CharacterTrackCount,"Diagnostic rendering never promotes helper/unresolved tracks to character markers: "+entry.Name);
   results.Add(new{entry.Name,entry.Build,entry.SourceSha256,entry.ParseStatus,entry.UnsupportedFields,NormalizedSamples=samples,PythonOracleChecks=oracles.Length,CharacterTracks=entry.CharacterTrackCount,WithheldTracks=entry.TrackCount-entry.CharacterTrackCount});totalSamples+=samples;totalOracles+=oracles.Length;
  }
  check(catalog.Select(e=>e.Build).Distinct().Order().SequenceEqual(new[]{"++Ares-Core+release-12.08","++Ares-Core+release-12.10","++Ares-Core+release-12.11","++Ares-Core+release-13.00","++Ares-Core+release-13.01"}),"Native data coverage is exactly the five captured branch versions, never inferred current-client support");
  check(catalog.All(e=>e.Build!="++Ares-Core+release-13.08"&&e.SourceSha256!="a7d26c1ed2a01dcc16070b87085a10a76ff4de0b2a0c5be4368b7e1582ba143c"),"Owned 13.08 source cannot match a bundled public diagnostic fixture");
  check(catalog.Where(e=>e.UnsupportedFields.Count>0).All(e=>e.ParseStatus=="completed_with_warnings"&&e.UnsupportedFields.SequenceEqual(new[]{"RoundResults"})&&(e.Build.EndsWith("12.10")||e.Build.EndsWith("12.11"))),"Only the two audited older RoundResults warnings are admitted with explicit diagnostic scope");
  var omen=ActorPlayback.Load(Path.Combine(directory,"omen.json"));var viper=ActorPlayback.Load(Path.Combine(directory,"viper_wall.json"));check(omen.Seek(134,10432).Pose is null&&omen.Seek(134,10428).Pose is not null&&omen.Seek(134,10436).Pose is not null,"Actual captured Omen displacement is hidden between its observed endpoints");
  check(harbor.Seek(134,76879).Pose is null&&harbor.Seek(134,76875).Pose is not null,"Actual captured Harbor round boundary prevents interpolation");check(viper.Seek(134,66262).Pose is null&&viper.Seek(134,66243).Pose is not null,"Actual captured Viper-file destroyed actor is absent at its close boundary");
  var viperView=new ActorDiagnosticView(viper);var helperTime=viper.Tracks[234].Samples.First(s=>s.Active).TimeMs;viperView.SetTime(helperTime);check(viper.Seek(234,helperTime).Pose is not null&&!viperView.VisibleGuids.Contains(234u)&&!viper.Tracks[234].HasCharacterSamples,"Captured Rift ability-targeting GUID 234 has real movement but never becomes a character glyph");
  var harborView=new ActorDiagnosticView(harbor);harborView.SetTime(1121);check(harborView.RenderedOrigin(134)==new Point3D(-10517.9,2182.22,400.3),"Actual native glyph transform retains the hand-checked source centimetres and handedness");
  var image=Pixels(harborView.RenderDiagnosticFrame(640,360));var colored=0;for(var i=0;i<image.Length;i+=4)if(image[i]!=24||image[i+1]!=20||image[i+2]!=15)colored++;check(colored>=80,"Diagnostic character glyph remains visibly legible at 640x360 (colored pixels: "+colored+")");var far=harbor.Tracks[134].Samples.Where(s=>s.Active).MaxBy(s=>(s.PositionCm-observed.PositionCm).Length)!;harborView.SetTime(far.TimeMs);check(!image.SequenceEqual(Pixels(harborView.RenderDiagnosticFrame(640,360))),"Real captured actor displacement changes native diagnostic pixels");harborView.SetTime(0);check(harborView.VisibleGuids.Count==0,"Before captured coverage the native view displays no invented or held actor pose");harborView.SetTime(1121);check(image.SequenceEqual(Pixels(harborView.RenderDiagnosticFrame(640,360))),"Reverse native diagnostic seek restores byte-identical glyph pixels");
  var corrupt=Path.Combine(root,"synthetic-corrupt-diagnostic-cache");Directory.CreateDirectory(corrupt);File.Copy(Path.Combine(directory,"catalog.json"),Path.Combine(corrupt,"catalog.json"));File.Copy(Path.Combine(directory,"harbor.json"),Path.Combine(corrupt,"harbor.json"));File.AppendAllText(Path.Combine(corrupt,"harbor.json")," ");var refused=false;try{ActorPlayback.Load(Path.Combine(corrupt,"harbor.json"));}catch(InvalidDataException){refused=true;}check(refused,"Altered derived motion cache is refused by its pinned fixture hash");File.AppendAllText(Path.Combine(corrupt,"catalog.json")," ");refused=false;try{ActorFixtureCatalog.Load(corrupt);}catch(InvalidDataException){refused=true;}check(refused,"Altered fixture catalog cannot relabel public motion as an owned replay");
  var window=new ActorDiagnosticWindow();try
  {
   await window.Ready;check(window.View?.Data.Fixture.Name=="harbor"&&window.SourceStatus.Contains("REAL PUBLIC CAPTURE"),"Actual native diagnostic window opens explicit captured-public data status");var timeline=(Slider)window.FindName("DiagnosticTimeline");timeline.Value=1121;check(window.CurrentTimeMs==1121&&window.View!.RenderedOrigin(134)==new Point3D(-10517.9,2182.22,400.3),"Actual diagnostic timeline shares exact global replay milliseconds with actor transforms");
   Click(window,"DiagnosticPlay");await Task.Delay(95);Click(window,"DiagnosticPause");var paused=window.CurrentTimeMs;check(paused>1121&&paused<harbor.Fixture.DurationMs,"Actual diagnostic Play advances captured timeline time");await Task.Delay(65);check(window.CurrentTimeMs==paused,"Actual diagnostic Pause holds the global actor time");timeline.Value=0;check(window.View!.VisibleGuids.Count==0,"Actual reverse timeline reports missing coverage and removes actor glyphs");Click(window,"PreviousObservation");check(window.CurrentTimeMs==0,"Previous observation at the start never advances into future captured data");timeline.Value=harbor.Fixture.DurationMs;Click(window,"NextObservation");check(window.CurrentTimeMs==harbor.Fixture.DurationMs,"Next observation at the end never moves the timeline backward");timeline.Value=1121;Screenshot((FrameworkElement)window.Content,Path.Combine(root,"native-diagnostic-harbor.png"),1280,840);Screenshot((FrameworkElement)window.Content,Path.Combine(root,"native-diagnostic-minimum.png"),1000,680);
   var picker=(ComboBox)window.FindName("DiagnosticFixture");var choices=(IEnumerable<ActorFixtureEntry>)picker.ItemsSource;picker.SelectedItem=choices.First(e=>e.Name=="omen");picker.SelectedItem=choices.First(e=>e.Name=="viper_wall");await window.Ready;check(window.View?.Data.Fixture.Name=="viper_wall"&&!window.View.VisibleGuids.Contains(234u),"Rapid actual fixture selection keeps the newest capture and excludes its ability helper");Screenshot((FrameworkElement)window.Content,Path.Combine(root,"native-diagnostic-viper.png"),1280,840);
   picker.SelectedItem=((IEnumerable<ActorFixtureEntry>)picker.ItemsSource).First(e=>e.Build.EndsWith("12.10"));await window.Ready;check(window.SourceStatus.Contains("SCOPED WARNING")&&window.SourceStatus.Contains("RoundResults"),"Actual diagnostic window displays the admitted older-field warning scope");   foreach(var choice in choices)
   {
    picker.SelectedItem=choice;await window.Ready;var start=window.CurrentTimeMs;Click(window,"DiagnosticPlay");await Task.Delay(75);Click(window,"DiagnosticPause");var time=window.CurrentTimeMs;check(window.View?.Data.Fixture.Name==choice.Name&&time>start&&window.View.States.All(s=>window.View.Data.Seek(s.Guid,time)==s),"Actual native Play/Pause uses one global captured-data time for fixture: "+choice.Name);var held=time;await Task.Delay(40);check(window.CurrentTimeMs==held,"Actual native pause remains fixed for fixture: "+choice.Name);
   }
  }finally{window.Close();}
  File.WriteAllText(Path.Combine(root,"native-diagnostic-coverage.json"),JsonSerializer.Serialize(new{RealPublicCapturedMotion=true,SyntheticCharacterMotion=false,ParserCommit=ActorFixtureCatalog.ParserCommit,NormalizerSha256=ActorFixtureCatalog.NormalizerSha256,TotalNormalizedSamples=totalSamples,IndependentPythonOracleSeeks=totalOracles,Fixtures=results,CoordinateMap="Native centimetres=(UE Y,UE X,UE Z)",Visuals="Original diagnostic glyphs only; no character meshes/body animation/map alignment",Owned13_08Supported=false,ForegroundWindowShown=false},new JsonSerializerOptions{WriteIndented=true}));
 }
}





