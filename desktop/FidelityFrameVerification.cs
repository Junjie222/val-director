using System.Diagnostics;
using System.Reflection;
using System.Security.Cryptography;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Media.Media3D;
namespace ValorantMvm;

// Actual native renderer evidence. Source-colour A/B runs must use separate processes because texture bindings are cached at startup.
// This runner never changes that startup flag, closes only its sandbox studio, and never shuts down the caller's Application.
static class FidelityFrameVerification
{
 const int Width=1280,Height=720;
 static readonly JsonSerializerOptions Json=new(){WriteIndented=true};
 static readonly CompositionSettings Neutral=new(){PreviewEnabled=false,TracedPreview=false};
 sealed record Region(string Name,int X,int Y,int Width,int Height);
 sealed record Check(string Name,bool Passed);
 sealed record ImageSample(string Label,byte[] Pixels,int Width,int Height);
 sealed record MotionProbe(string Name,int Player,long[] Times,bool RequireMotion,bool RecordedFiring=false);
 sealed class Audit(string root,string mode)
 {
  internal readonly List<Check> Checks=[];internal readonly List<object> Frames=[];internal readonly List<object> Comparisons=[];internal readonly List<object> Sequences=[];
  internal string? Failure;internal bool Complete;internal string? Gpu;
  internal void Require(bool okay,string name){Checks.Add(new(name,okay));if(!okay)throw new InvalidDataException(name);}
  internal void Save()=>WriteJson(Path.Combine(root,"fidelity-frame-verification.json"),new{Mode=mode,Complete,Passed=Complete&&Checks.All(c=>c.Passed)&&Failure is null,Failure,Gpu,SourceReplaySha256=ReplayClip.ExpectedReplaySha256,MatchDataSha256=MatchData.MatchDataSha256,TracksSha256=MatchData.TracksSha256,SourceColourOff=Environment.GetEnvironmentVariable("MVM_SOURCE_COLOUR_OFF")=="1",SourceColourManifest=SourceTextureBindings.ColourManifestSha256,Flags=Flags(),Checks,Frames,Comparisons,Sequences,
   Scope="Offscreen native studio and actual GPU readback/export. Recorded cameras, event times and equipment; reconstructed animation selection, phase, material graphs and ability simulation remain partially inferred. Regional image statistics are review areas, not segmented material measurements or a comparison to game pixels. Contact sheets contain the actual exported frames, not simulated images. No physical-input, playback-performance or 1:1 game-fidelity claim."});
 }
 sealed class EnvironmentValue(string name,string? value):IDisposable
 {readonly string? previous=Environment.GetEnvironmentVariable(name);internal void Apply()=>Environment.SetEnvironmentVariable(name,value);public void Dispose()=>Environment.SetEnvironmentVariable(name,previous);}
 static Dictionary<string,string?> Flags()=>new[]{"MVM_SOURCE_COLOUR_OFF","MVM_SOURCE_TEXTURES_OFF","MVM_SOURCE_LIGHTMAPS_OFF","MVM_SOURCE_MRA_OFF","MVM_SOURCE_FOG_OFF","MVM_ABILITIES_OFF","MVM_ABILITY_ORBS_OFF","MVM_ABILITY_REALM_OFF","MVM_SHOT_EFFECTS_OFF","MVM_PLAYERS_OFF","MVM_PROFILE_GPU_VIEWMODEL","MVM_RENDER_NO_VIEWMODEL","MVM_PROFILE_HIDE_VIEWMODEL","MVM_GPU_EXPORT_SSAA","MVM_GPU_MSAA","MVM_EXPORT_PATHTRACE","MVM_EXPORT_SPP"}.ToDictionary(n=>n,Environment.GetEnvironmentVariable);
 static void NewRoot(string root){if(File.Exists(root)||Directory.Exists(root))throw new IOException("Fidelity frame output must be a new directory.");if(!NativePlacement.Offscreen)throw new InvalidOperationException("Fidelity frame verification requires MVM_OFFSCREEN=1.");if(Application.Current?.ShutdownMode!=ShutdownMode.OnExplicitShutdown)throw new InvalidOperationException("The CLI caller must select OnExplicitShutdown before opening its audit window.");Directory.CreateDirectory(root);}
 static void WriteJson(string path,object value)=>NativeStage.WriteAtomicFile(path,s=>JsonSerializer.Serialize(s,value,Json));
 static BitmapSource Bitmap(byte[] pixels,int width,int height){var bitmap=BitmapSource.Create(width,height,96,96,PixelFormats.Bgra32,null,pixels,width*4);bitmap.Freeze();return bitmap;}
 static void Png(byte[] pixels,int width,int height,string path){if(pixels.Length!=checked(width*height*4))throw new InvalidDataException("GPU readback returned an incomplete frame.");var encoder=new PngBitmapEncoder();encoder.Frames.Add(BitmapFrame.Create(Bitmap(pixels,width,height)));NativeStage.WriteAtomicFile(path,encoder.Save);}
 static string Hash(byte[] pixels)=>Convert.ToHexString(SHA256.HashData(pixels)).ToLowerInvariant();
 static Region[] Regions(int width,int height)=>[new("Full frame",0,0,width,height),new("Center scene review area",(int)(width*.30),(int)(height*.12),(int)(width*.27),(int)(height*.50)),new("Right scene review area",(int)(width*.60),(int)(height*.10),(int)(width*.34),(int)(height*.56)),new("Lower viewmodel review area",(int)(width*.18),(int)(height*.55),(int)(width*.70),(int)(height*.44))];
 static object Statistics(byte[] pixels,int width,Region region)
 {
  long r=0,g=0,b=0,black=0;var lo=255;var hi=0;
  for(var y=region.Y;y<region.Y+region.Height;y++)for(var x=region.X;x<region.X+region.Width;x++){var i=(y*width+x)*4;var red=pixels[i+2];var green=pixels[i+1];var blue=pixels[i];r+=red;g+=green;b+=blue;var peak=Math.Max(red,Math.Max(green,blue));if(peak<=8)black++;lo=Math.Min(lo,Math.Min(red,Math.Min(green,blue)));hi=Math.Max(hi,peak);}
  var count=(long)region.Width*region.Height;return new{region.Name,region.X,region.Y,region.Width,region.Height,Pixels=count,MeanRed=r/(double)count,MeanGreen=g/(double)count,MeanBlue=b/(double)count,MeanEncodedLuma=(.2126*r+.7152*g+.0722*b)/count,NearBlackPixels=black,NearBlackFraction=black/(double)count,MinimumChannel=lo,MaximumChannel=hi};
 }
 static (int Pixels,double MeanAbsoluteChannelDifference) Difference(byte[] a,byte[] b,int width,Region region)
 {
  var count=0;long sum=0;for(var y=region.Y;y<region.Y+region.Height;y++)for(var x=region.X;x<region.X+region.Width;x++){var i=(y*width+x)*4;var delta=Math.Abs(a[i]-b[i])+Math.Abs(a[i+1]-b[i+1])+Math.Abs(a[i+2]-b[i+2]);if(delta>0)count++;sum+=delta;}return(count,sum/(3d*region.Width*region.Height));
 }
 static int OverlayChange(byte[] a,byte[] aWorld,byte[] b,byte[] bWorld)
 {var changed=0;for(var i=0;i<a.Length;i+=4)if(Math.Abs((a[i]-aWorld[i])-(b[i]-bWorld[i]))+Math.Abs((a[i+1]-aWorld[i+1])-(b[i+1]-bWorld[i+1]))+Math.Abs((a[i+2]-aWorld[i+2])-(b[i+2]-bWorld[i+2]))>6)changed++;return changed;}
 static bool HasImageDetail(byte[] pixels){var colors=new HashSet<int>();for(var i=0;i<pixels.Length;i+=4){colors.Add(pixels[i]|pixels[i+1]<<8|pixels[i+2]<<16);if(colors.Count>32)return true;}return false;}
 static object? PoseIdentity(ReplayFrame frame)
 {var info=GeneralPovWeapon.PoseInfo(frame);return info is null?null:new{info.Agent,info.Weapon,info.State,info.ArmClip,info.GunClip,info.ArmFrame,info.GunFrame,info.ArmSubframe,info.GunSubframe,info.SpeedCmPerSecond,info.GaitCycle,info.ActiveFireImpulses,info.ArmParts,info.GunParts,info.Muzzle,info.CosmeticKey,info.Evidence};}
 static object? OptionalCounter(GpuReplayViewport gpu,string name)=>typeof(GpuReplayViewport).GetProperty(name,BindingFlags.Instance|BindingFlags.Public|BindingFlags.NonPublic)?.GetValue(gpu);
 static object Counters(GpuReplayViewport gpu,bool traced=false)=>new{gpu.LastWorldModelsDrawn,gpu.LastPlayerBodiesDrawn,gpu.LastPlayerGunsDrawn,PlayerGuids=gpu.LastPlayerGuids.ToArray(),gpu.LastPovShotMuzzlesDrawn,gpu.LastShotMuzzlesDrawn,gpu.LastShotTracersDrawn,gpu.LastShotImpactsDrawn,Trace=traced?new{gpu.TracePlayerBodiesDrawn,gpu.TraceTriangles,gpu.TraceMaterialCount}:null,AbilityOrbs=OptionalCounter(gpu,"LastAbilityOrbsDrawn"),AbilityRealm=OptionalCounter(gpu,"LastAbilityRealmDrawn"),AbilityShields=OptionalCounter(gpu,"LastAbilityShieldsDrawn"),gpu.RenderCallbacks,gpu.LastGpuFrameMs};
 static object FrameIdentity(StudioWindow w,ReplayFrame frame)=>new{frame.TimeMs,frame.Player,frame.PovCharacterGuid,ProjectSelectedPlayer=w.Project.SelectedPlayer,frame.Camera,WorldCameraFov=frame.Camera.Fov,ViewmodelCameraFov=w.Gpu.ViewmodelFov,SourceSceneSha256=w.Gpu.SourceScene.SourceSha256,frame.Equipment,frame.FirstPersonWeapon,Pov=frame.Pov.ToString(),frame.AnimationRule,frame.MotionEvidence,Pose=PoseIdentity(frame)};
 static async Task<byte[]> Capture(StudioWindow w,Audit audit,string folder,string name,ReplayFrame frame,int width,int height,int samples=0,bool? overlay=null)
 {
  Directory.CreateDirectory(folder);var watch=Stopwatch.StartNew();w.Gpu.AuthoredCamera=false;
  byte[] pixels;
  try{pixels=samples>0?await w.Gpu.CapturePathTracedFrameAsync(frame,width,height,samples,null,overlay??frame.FirstPersonWeapon,Neutral).WaitAsync(TimeSpan.FromMinutes(12)):await w.Gpu.CaptureExportFrameAsync(frame,width,height,CancellationToken.None,overlay??frame.FirstPersonWeapon,composition:Neutral).WaitAsync(TimeSpan.FromMinutes(2));}
  catch{w.Gpu.CancelTrace();throw;}
  audit.Require(pixels.Length==checked(width*height*4),name+" returns a complete actual GPU frame");var path=Path.Combine(folder,name+".png");Png(pixels,width,height,path);
  audit.Frames.Add(new{Name=name,File=path,Width=width,Height=height,Renderer=samples>0?"path traced":"raster export",Samples=samples,Seconds=watch.Elapsed.TotalSeconds,RawPixelSha256=Hash(pixels),PngSha256=ProjectSession.Hash(path),Frame=FrameIdentity(w,frame),Draws=Counters(w.Gpu,samples>0),Regions=Regions(width,height).Select(r=>Statistics(pixels,width,r)).ToArray()});return pixels;
 }
 static void ContactSheet(IReadOnlyList<ImageSample> images,string path,int columns=3)
 {
  if(images.Count==0)return;var tileWidth=images[0].Width;var tileHeight=images[0].Height+28;var rows=(images.Count+columns-1)/columns;var visual=new DrawingVisual();
  using(var dc=visual.RenderOpen()){dc.DrawRectangle(new SolidColorBrush(Color.FromRgb(24,24,24)),null,new Rect(0,0,columns*tileWidth,rows*tileHeight));for(var i=0;i<images.Count;i++){var x=i%columns*tileWidth;var y=i/columns*tileHeight;var sample=images[i];dc.DrawImage(Bitmap(sample.Pixels,sample.Width,sample.Height),new Rect(x,y,tileWidth,images[0].Height));var label=new FormattedText(sample.Label,TimelineInk.Inv,FlowDirection.LeftToRight,new Typeface("Segoe UI"),12,Brushes.White,1){MaxTextWidth=tileWidth-14,MaxLineCount=1,Trimming=TextTrimming.CharacterEllipsis};dc.DrawText(label,new Point(x+7,y+images[0].Height+5));}}
  var bitmap=new RenderTargetBitmap(columns*tileWidth,rows*tileHeight,96,96,PixelFormats.Pbgra32);bitmap.Render(visual);var encoder=new PngBitmapEncoder();encoder.Frames.Add(BitmapFrame.Create(bitmap));NativeStage.WriteAtomicFile(path,encoder.Save);
 }
 internal static async Task<StudioWindow> Open(string root)
 {
  var sandbox=Path.Combine(root,"sandbox");var store=new CineProjectStore(Path.Combine(sandbox,"Projects"),Path.Combine(sandbox,"recent.json"));Keybinds.StorageFolder=Path.Combine(sandbox,"keys");RenderSettings.Quality=0;RenderSettings.Size=0;RenderSettings.OpenFolderWhenDone=false;RenderSettings.OutputFolder=Path.Combine(root,"renders");RenderSettings.RestoreComposition(Neutral);
  var session=StudioStartup.CreateProject(store,store.ProjectsFolder,"Fidelity frame audit",ReplayViewerLauncher.BundledReplay);var window=await StudioLauncher.CreateAsync(ReplayViewerLauncher.BundledReplay,store,session);try{window.ShowActivated=false;window.ShowInTaskbar=false;window.WindowStartupLocation=WindowStartupLocation.Manual;window.Left=NativePlacement.Left;window.Top=NativePlacement.Top;window.Width=1600;window.Height=930;window.Show();window.SetCompositionForChecks(Neutral);window.LookPreview?.Cancel();window.Gpu.ShowCampaths=false;await PlayerVisibilityVerification.Settle(window);return window;}catch{window.Close();throw;}
 }
 static async Task Colour(StudioWindow w,Audit audit,string root,long timeMs)
 {
  var match=MatchData.LoadBundled();audit.Require(match.Players[7].AgentName=="Clove","Exact reported POV is Clove player 7");w.SelectTab(1);w.SelectPlayer(7);w.SetLens(103);w.SeekTo(timeMs);var frame=w.Current??throw new InvalidDataException("Clove frame missing.");audit.Require(frame.TimeMs==timeMs&&frame.Player==7&&frame.Pov!=PovKind.None,"Clove exact timestamp has recorded POV");audit.Require(frame.FirstPersonWeapon&&GeneralPovWeapon.PoseInfo(frame) is {Agent:"Smonk",ArmParts:>0,GunParts:>0},"Exact Clove frame has its matching first-person arms and recorded weapon rig");
  var folder=Path.Combine(root,"colour");var raster=await Capture(w,audit,folder,$"clove7-{timeMs}-raster",frame,Width,Height);var world=await Capture(w,audit,folder,$"clove7-{timeMs}-world-raster",frame,Width,Height,overlay:false);var repeat=await Capture(w,audit,folder,$"clove7-{timeMs}-raster-repeat",frame,Width,Height);audit.Require(raster.SequenceEqual(repeat),"Paused exact Clove raster capture is deterministic");
  var traced=await Capture(w,audit,folder,$"clove7-{timeMs}-traced64",frame,Width,Height,64);var tracedWorld=await Capture(w,audit,folder,$"clove7-{timeMs}-world-traced64",frame,Width,Height,64,false);audit.Require(HasImageDetail(raster)&&HasImageDetail(traced)&&w.Gpu.TraceTriangles>0,"Exact Clove raster and traced captures contain actual non-uniform scene detail");var rasterContribution=Difference(raster,world,Width,Regions(Width,Height)[0]).Pixels;var traceContribution=Difference(traced,tracedWorld,Width,Regions(Width,Height)[0]).Pixels;audit.Require(rasterContribution>50&&traceContribution>50,"Clove's first-person layer visibly contributes to both actual raster and traced output");
  audit.Comparisons.Add(new{Kind="same recorded frame, distinct renderer",TimeMs=timeMs,Frame=FrameIdentity(w,frame),RasterVsTraced=Regions(Width,Height).Select(r=>{var diff=Difference(raster,traced,Width,r);return new{r.Name,ChangedPixels=diff.Pixels,diff.MeanAbsoluteChannelDifference};}).ToArray(),RasterViewmodelContributionPixels=rasterContribution,TracedViewmodelContributionPixels=traceContribution,Limit="Raster/path-traced differences are measured, not a fidelity score. Startup source-colour ON/OFF comparison requires separate process runs with identical camera and scene identity."});
  w.Refresh();await PlayerVisibilityVerification.Settle(w);await DollyVerification.CaptureAsync(w,Path.Combine(folder,$"studio-clove7-{timeMs}.png"));
  WriteJson(Path.Combine(folder,"same-camera.json"),new{TimeMs=timeMs,PlayerIndex=7,CharacterGuid=match.Players[7].CharacterGuid,Camera=frame.Camera,WorldFov=frame.Camera.Fov,ViewmodelFov=w.Gpu.ViewmodelFov,Width,Height,SceneSha256=w.Gpu.SourceScene.SourceSha256,MatchDataSha256=MatchData.MatchDataSha256,SourceColourOff=Environment.GetEnvironmentVariable("MVM_SOURCE_COLOUR_OFF")=="1",TotalSourceMaterialBindings=SourceTextureBindings.Materials().Count,Composition=Neutral,Flags=Flags(),RegionDefinitions=Regions(Width,Height),RegionCaution="Fixed image review rectangles are not material masks. Binding count includes the base source texture set. Compare process outputs only after checking exact camera/scene/settings identity."});
 }
 static async Task Motion(StudioWindow w,Audit audit,string root)
 {
  // CPU-selected, continuous recorded windows; no shots within 500 ms of the movement probes. No artificial gait or weapon-state forcing.
  MotionProbe[] probes=[new("clove-start",7,[80775,80850,80925,81000,81075],true),new("clove-stop",7,[79475,79550,79625,79700,79775],true),new("clove-walk",7,[110425,110500,110575,110650,110725],true),new("sova-start",0,[20700,20775,20850,20925,21000],true),new("reyna-run",5,[8600,8675,8750,8825,8900],true),new("clove-isolated-tap",7,[73327,73427,73445,73487,73607,74027],true,true),new("sova-four-shot-burst",0,[260759,260859,260877,260919,261143,261305,261375],true,true)];
  var match=MatchData.LoadBundled();var shots=ShotEvents.LoadBundled();var motion=new PovMotion(match);
  foreach(var probe in probes)
  {
   var folder=Path.Combine(root,"motion",probe.Name);var tiles=new List<ImageSample>();var rows=new List<object>();byte[]? previous=null,previousWorld=null;var changed=new List<int>();var stableWeapon=GeneralPovWeapon.EquipmentCode(match.EquipmentAt(probe.Player,probe.Times[0]));var maxFireImpulses=0;var muzzleFrames=0;
   audit.Require(stableWeapon is not null&&probe.Times.All(t=>match.PovKindAt(probe.Player,t)!=PovKind.None&&GeneralPovWeapon.EquipmentCode(match.EquipmentAt(probe.Player,t))==stableWeapon),probe.Name+" uses continuous alive POV with one recorded weapon class");if(!probe.RecordedFiring)audit.Require(!shots.ForPlayer(probe.Player).Any(s=>s.TimeMs>=probe.Times[0]-500&&s.TimeMs<=probe.Times[^1]+500),probe.Name+" isolates movement from recorded shots");
   w.SelectTab(1);w.SelectPlayer(probe.Player);w.SetLens(103);
   foreach(var time in probe.Times)
   {
    w.SeekTo(time);var frame=w.Current??throw new InvalidDataException("Motion sample has no frame.");audit.Require(frame.TimeMs==time&&frame.Player==probe.Player&&frame.PovCharacterGuid==match.Players[probe.Player].CharacterGuid,probe.Name+" "+time+" presents the exact requested player and recorded timestamp");var info=GeneralPovWeapon.PoseInfo(frame);audit.Require(frame.FirstPersonWeapon&&info is {ArmParts:>0,GunParts:>0}&&info.Agent==match.Players[probe.Player].AgentCodename,probe.Name+" "+time+" uses the selected agent's own renderable arms and weapon");
    var pixels=await Capture(w,audit,folder,$"{time}",frame,640,360);if(w.Gpu.LastPovShotMuzzlesDrawn>0)muzzleFrames++;maxFireImpulses=Math.Max(maxFireImpulses,info!.ActiveFireImpulses);var world=await Capture(w,audit,folder,$"{time}-world",frame,640,360,overlay:false);var contribution=Difference(pixels,world,640,Regions(640,360)[0]).Pixels;audit.Require(contribution>50,probe.Name+" "+time+" has a visible first-person contribution");if(previous is not null){changed.Add(OverlayChange(previous,previousWorld!,pixels,world));}previous=pixels;previousWorld=world;var plan=motion.Sample(probe.Player,time);rows.Add(new{TimeMs=time,Pose=PoseIdentity(frame),MotionPlan=plan,FirstPersonContributionPixels=contribution});tiles.Add(new($"{match.Players[probe.Player].AgentName} · {time/1000d:0.000}s · {info!.State}",pixels,640,360));
   }
   if(probe.RequireMotion)audit.Require(changed.Any(n=>n>20),probe.Name+" visibly changes the viewmodel contribution across real sampled frames");if(probe.RecordedFiring)audit.Require(maxFireImpulses>0&&muzzleFrames>0,probe.Name+" contains source-timed firing impulses and actual GPU muzzle submissions");ContactSheet(tiles,Path.Combine(folder,"contact-sheet.png"));audit.Sequences.Add(new{probe.Name,PlayerIndex=probe.Player,Player=match.Players[probe.Player],SourceTimesMs=probe.Times,Frames=rows,SuccessiveViewmodelContributionChanges=changed,MaximumActiveFireImpulses=maxFireImpulses,MuzzleFrames=muzzleFrames,RecordedShots=shots.ForPlayer(probe.Player).Where(s=>s.TimeMs>=probe.Times[0]&&s.TimeMs<=probe.Times[^1]).ToArray(),Limit="Difference isolates with/without-first-person pixel contribution at each actual frame. World lighting/occlusion can affect that contribution; source animation graph and phase fidelity remain unverified."});
  }
 }
 static IEnumerable<FrameworkElement> Elements(DependencyObject root)
 {
  if(root is FrameworkElement element)yield return element;for(var i=0;i<VisualTreeHelper.GetChildrenCount(root);i++)foreach(var child in Elements(VisualTreeHelper.GetChild(root,i)))yield return child;
 }
 static void NativeUiPng(Window window,string file)
 {
  var content=(FrameworkElement)window.Content;content.UpdateLayout();var bitmap=new RenderTargetBitmap((int)Math.Ceiling(content.ActualWidth),(int)Math.Ceiling(content.ActualHeight),96,96,PixelFormats.Pbgra32);var visual=new DrawingVisual();using(var dc=visual.RenderOpen()){dc.DrawRectangle(window.Background,null,new Rect(0,0,content.ActualWidth,content.ActualHeight));dc.DrawRectangle(new VisualBrush(content),null,new Rect(0,0,content.ActualWidth,content.ActualHeight));}bitmap.Render(visual);var encoder=new PngBitmapEncoder();encoder.Frames.Add(BitmapFrame.Create(bitmap));NativeStage.WriteAtomicFile(file,encoder.Save);
 }
 static async Task EditorScreenshots(StudioWindow w,Audit audit,string root)
 {
  var folder=Path.Combine(root,"native-editor");Directory.CreateDirectory(folder);var match=MatchData.LoadBundled();var iso=match.Players.Single(p=>p.AgentName=="Iso").Index;w.SelectTab(1);w.SelectPlayer(iso);const long selectedTime=218340;var round=match.Rounds.Single(r=>r.StartMs<=selectedTime&&r.EndMs>=selectedTime);w.SeekTo(selectedTime);w.Timeline.CoverageVisible=false;w.Timeline.PlayersExpanded=false;w.Timeline.AllKillsVisible=false;w.Timeline.Fit(round.StartMs,round.EndMs);w.Refresh();
  var selected=w.Timeline.SelectedEventsForChecks;var expected=match.Kills.Where(k=>k.Killer==iso||k.Victim==iso).ToArray();audit.Require(selected.Count==13&&selected.Count(e=>e.Kind=="Kill")==7&&selected.Count(e=>e.Kind=="Death")==6&&selected.All(e=>e.Killer==iso||e.Victim==iso)&&selected.Select(e=>(e.TimeMs,e.Killer,e.Victim)).SequenceEqual(expected.Select(k=>(k.TimeMs,k.Killer,k.Victim))),"Native selected Iso timeline contains exactly his source-backed seven kills and six deaths");audit.Require(selected.All(e=>e.Label.StartsWith(e.Kind+": ",StringComparison.Ordinal)&&e.Color==(e.Kind=="Kill"?SequencerTimeline.KillArgb:SequencerTimeline.DeathArgb)),"Native Iso timeline uses selected-perspective Kill/Death labels and stable teal/red semantics");await PlayerVisibilityVerification.Settle(w);var timelineFile=Path.Combine(folder,"studio-iso-round-timeline.png");await DollyVerification.CaptureAsync(w,timelineFile);var header=w.Timeline.SelectedHeaderForChecks;
  w.Timeline.AllKillsVisible=true;audit.Require(w.Timeline.SelectedEventsForChecks.SequenceEqual(selected)&&w.Timeline.MatchEventMarksForChecks==match.Kills.Count,"Native optional Match events lane leaves Iso's selected-player lane unchanged");w.Refresh();await PlayerVisibilityVerification.Settle(w);var globalFile=Path.Combine(folder,"studio-iso-with-match-events.png");await DollyVerification.CaptureAsync(w,globalFile);w.Timeline.AllKillsVisible=false;
  var before=w.LookPreview?.CompletedPreviews??0;var dialog=new RenderDialog(w,null,0,"Iso · visible round",round.EndMs-round.StartMs,true,shotUnavailable:"Add two keys to render a campath.",allowBoth:true,crosshairOption:false,initial:RenderDialog.Target.Still){ShowActivated=false,ShowInTaskbar=false,WindowStartupLocation=WindowStartupLocation.Manual,Left=NativePlacement.Left,Top=NativePlacement.Top};
  try
  {
   dialog.Show();dialog.UpdateLayout();await Task.Delay(100);var content=(FrameworkElement)dialog.Content;var bounds=new List<object>();
   foreach(var name in new[]{"RenderConfirm","RenderQuality","RenderResolution","RenderOutputFolder","CompositionRenderPreview","CompositionExposureValue","CompositionTemperatureValue"})
   {
    var control=Elements(content).Single(e=>e.Name==name);var at=control.TranslatePoint(new Point(0,0),content);var rect=new Rect(at,new Size(control.ActualWidth,control.ActualHeight));audit.Require(control.IsVisible&&control.IsEnabled&&control.ActualWidth>=20&&control.ActualHeight>=16&&new Rect(0,0,content.ActualWidth,content.ActualHeight).Contains(rect),"Native Render dialog keeps "+name+" readable and reachable inside its client area");bounds.Add(new{Name=name,X=at.X,Y=at.Y,Width=control.ActualWidth,Height=control.ActualHeight});
   }
   var request=dialog.CreatePreviewRequest();audit.Require(request.Quality==0&&request.Samples==0&&request.Width==1280&&request.Height==720,"Native Render dialog's explicit preview command describes its selected Draft renderer and output size");audit.Require((w.LookPreview?.CompletedPreviews??0)==before&&w.LookPreview?.IsVisible!=true,"Opening the native Render dialog never queues a preview render");var file=Path.Combine(folder,"render-dialog-native.png");NativeUiPng(dialog,file);audit.Sequences.Add(new{Name="native-editor-layout",SelectedPlayer=iso,SelectedHeader=header,TimelineRound=round.Number,TimelineViewStart=w.Timeline.ViewStart,TimelineViewEnd=w.Timeline.ViewEnd,SelectedEvents=selected.Select(e=>new{e.TimeMs,e.Kind,e.Label,e.Color,e.Killer,e.Victim}).ToArray(),TimelineFile=timelineFile,OptionalMatchEventsFile=globalFile,RenderDialogFile=file,RenderDialogBounds=bounds,Limit="Actual native client controls and actual GPU-composited editor screenshot rendered offscreen; physical pointer interaction and monitor display remain unverified."});
  }
  finally{dialog.Close();}
 }
 static async Task Abilities(StudioWindow w,Audit audit,string root)
 {
  var match=MatchData.LoadBundled();audit.Require(AbilityData.Available,"Recorded ability data is staged and enabled");var data=AbilityData.LoadBundled();
  // The source Equip clip starts at the recorded 512043 edge and lasts 1.4666667 seconds at 30 fps.
  // Its first frame need not put hands in the frustum. Inspect actual unforced poses before selecting a visibility assertion.
  w.SelectTab(1);w.SelectPlayer(2);w.SetLens(103);var equipPoses=new List<(long Time,int Visible,object Evidence)>();
  foreach(var time in new long[]{512043,512143,512343,513043})
  {
   w.SeekTo(time);var frame=w.Current??throw new InvalidDataException("Iso equip CPU sample has no frame.");var request=GeneralPovWeapon.AbilitySelector?.Invoke(frame);var pose=PovRigAnimation.LoadBundled().Sample(frame)??throw new InvalidDataException("Iso equip native pose is unavailable.");
   audit.Require(frame.TimeMs==time&&frame.Player==2&&frame.PovCharacterGuid==1204&&request is{LibraryWeapon:"Iso_X",State:"equip",StartMs:512043}&&pose.Info is{Agent:"Sequoia",State:"equip",ArmParts:>0},"Iso "+time+" samples the actual recorded equip anchor and unforced native source clip");
   var points=pose.Model.Children.Take(pose.Info.ArmParts).OfType<GeometryModel3D>().SelectMany(p=>((MeshGeometry3D)p.Geometry).Positions).ToArray();var tangent=Math.Tan(GeneralPovWeapon.ViewmodelFov(frame)*Math.PI/360);var visible=points.Count(p=>p.X>1&&Math.Abs(p.Y/p.X)<tangent&&Math.Abs(p.Z/p.X)<tangent*Height/Width);
   audit.Require(points.Length>0&&points.All(p=>double.IsFinite(p.X)&&double.IsFinite(p.Y)&&double.IsFinite(p.Z)),"Iso "+time+" has finite actual camera-relative arm vertices");equipPoses.Add((time,visible,new{TimeMs=time,Pose=PoseIdentity(frame),NativeEquipAgeSeconds=(time-512043)/1000d,ArmVertices=points.Length,CpuVerticesInsideFrustum=visible,ViewmodelFov=GeneralPovWeapon.ViewmodelFov(frame),Bounds=new{MinX=points.Min(p=>p.X),MaxX=points.Max(p=>p.X),MinY=points.Min(p=>p.Y),MaxY=points.Max(p=>p.Y),MinZ=points.Min(p=>p.Z),MaxZ=points.Max(p=>p.Z)}}));
  }
  var settled=equipPoses.Where(p=>p.Time is 512343 or 513043).OrderByDescending(p=>p.Visible).ThenBy(p=>p.Time).First();audit.Sequences.Add(new{Name="iso-equip-native-cpu-frustum",SourceEquipAnchorMs=512043,SourceClipLengthSeconds=1.4666667,SourceClipRate=30,Frames=equipPoses.Select(p=>p.Evidence).ToArray(),SelectedSettledTimeMs=settled.Time,Selection="The most CPU-visible actual source pose among recorded +300/+1000 ms samples; no forced phase or altered camera. CPU frustum vertices predict possible visibility and do not replace the GPU pixel check."});audit.Require(settled.Visible>=20,"A source-timed settled Iso equip sample has arm geometry inside the actual first-person frustum");
  var probes=new[]{(Name:"iso-ability-equip-first-frame",Time:512043L,Toggle:"MVM_ABILITIES_OFF",RequireVisible:false),(Name:"iso-ability-equip",Time:settled.Time,Toggle:"MVM_ABILITIES_OFF",RequireVisible:true),(Name:"iso-realm",Time:526000L,Toggle:"MVM_ABILITY_REALM_OFF",RequireVisible:true),(Name:"iso-orb",Time:248900L,Toggle:"MVM_ABILITY_ORBS_OFF",RequireVisible:true)};
  foreach(var probe in probes)
  {
   var folder=Path.Combine(root,"abilities",probe.Name);w.SelectTab(1);w.SelectPlayer(2);w.SetLens(103);w.SeekTo(probe.Time);var frame=w.Current??throw new InvalidDataException("Ability sample has no frame.");audit.Require(frame.TimeMs==probe.Time&&frame.Player==2&&frame.Pov!=PovKind.None&&frame.PovCharacterGuid==1204,probe.Name+" uses Iso's exact requested recorded timestamp and camera");var presented=await Capture(w,audit,folder,"present",frame,Width,Height);var counters=Counters(w.Gpu);byte[] absent;
   using(var flag=new EnvironmentValue(probe.Toggle,"1")){flag.Apply();var control=GeneralPovWeapon.ForPresentation(w.ClipForChecks.SeekPov(match,2,probe.Time,103));absent=await Capture(w,audit,folder,"presentation-disabled-control",control,Width,Height);}
   var differences=Regions(Width,Height).Select(r=>{var delta=Difference(presented,absent,Width,r);return new{r.Name,ChangedPixels=delta.Pixels,delta.MeanAbsoluteChannelDifference};}).ToArray();var changed=Difference(presented,absent,Width,Regions(Width,Height)[0]).Pixels;audit.Comparisons.Add(new{Kind="ability presentation enabled/disabled",probe.Name,probe.Time,probe.Toggle,Frame=FrameIdentity(w,frame),ChangedPixels=changed,PositiveVisibilityRequired=probe.RequireVisible,Regions=differences,EnabledDraws=counters,RecordedObjects=data.At(probe.Time),RecordedEquipment=data.EquippedAt(2,probe.Time),Realm=data.RealmAt(2,probe.Time),Limit=probe.RequireVisible?"The control removes a rendering layer only; it does not establish exact game particle/material/animation reconstruction.":"Initial recorded equip frame is retained even when its actual contribution is zero. No hands-visibility assertion or inferred explanation is substituted for the measured image."});if(probe.RequireVisible)audit.Require(changed>0,probe.Name+" visibly changes actual GPU output versus its presentation-disabled control");
  }
 }
 static async Task RunCore(string root,long timeMs,bool full)
 {
  NewRoot(root);var audit=new Audit(root,full?"--verify-fidelity":"--render-fidelity-colour");StudioWindow? window=null;var quality=RenderSettings.Quality;var size=RenderSettings.Size;var rate=RenderSettings.Rate;var composition=RenderSettings.CaptureComposition();var output=RenderSettings.OutputFolder;var open=RenderSettings.OpenFolderWhenDone;var keys=Keybinds.StorageFolder;
  using var gpuMode=new EnvironmentValue("MVM_PROFILE_GPU_VIEWMODEL","1");using var glMode=new EnvironmentValue("MVM_GL_46","1");gpuMode.Apply();glMode.Apply();
  try{window=await Open(root);audit.Gpu=window.Gpu.GpuName;audit.Require(window.GpuFailure is null,"Native studio presents actual offscreen GPU frames");await Colour(window,audit,root,timeMs);if(full){await EditorScreenshots(window,audit,root);var transparency=Path.Combine(root,"viewmodel-transparency");await ViewmodelTransparencyVerification.RunAsync(window,transparency);audit.Require(File.Exists(Path.Combine(transparency,"verification.json")),"Production viewmodel transparency and depth restoration have separate actual GPU evidence");audit.Sequences.Add(new{Name="viewmodel-transparency",Report=Path.Combine(transparency,"verification.json"),Scope="Synthetic overlapping cards isolate production GPU ordering/compositing/depth behavior; they are not native skin appearance fixtures."});await Motion(window,audit,root);await Abilities(window,audit,root);}audit.Complete=true;}
  catch(Exception error){audit.Failure=error.ToString();throw;}
  finally{try{window?.Close();}finally{try{audit.Save();}finally{RenderSettings.Quality=quality;RenderSettings.Size=size;RenderSettings.Rate=rate;RenderSettings.RestoreComposition(composition);RenderSettings.OutputFolder=output;RenderSettings.OpenFolderWhenDone=open;Keybinds.StorageFolder=keys;}}}
 }
 internal static Task RunAsync(string newDirectory)=>RunCore(Path.GetFullPath(newDirectory),390772,true);
 internal static Task RenderColourAsync(string newDirectory,long timeMs=390772)=>RunCore(Path.GetFullPath(newDirectory),timeMs,false);
}
