using System.Text.Json;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Media.Media3D;
namespace ValorantMvm;

// Actual studio controls, GPU frames and traced output, isolated from user projects/preferences/renders.
static class AnimationStudioVerification
{
 static void Png(byte[] pixels,int width,int height,string file){var bitmap=BitmapSource.Create(width,height,96,96,PixelFormats.Bgra32,null,pixels,width*4);var encoder=new PngBitmapEncoder();encoder.Frames.Add(BitmapFrame.Create(bitmap));NativeStage.WriteAtomicFile(file,encoder.Save);}
 static int Changed(byte[] a,byte[] b){var n=0;for(var i=0;i<a.Length;i+=4)if(a[i]!=b[i]||a[i+1]!=b[i+1]||a[i+2]!=b[i+2])n++;return n;}
 internal static async Task RunAsync(string root)
 {
  if(File.Exists(root)||Directory.Exists(root))throw new IOException("Verification folder must be new.");if(!NativePlacement.Offscreen)throw new InvalidOperationException("Run offscreen.");
  Directory.CreateDirectory(root);var checks=new List<string>();var stats=new Dictionary<string,object>();void Check(bool value,string text){if(!value)throw new InvalidDataException(text);checks.Add(text);}
  var sandbox=Path.Combine(root,"sandbox");var store=new CineProjectStore(Path.Combine(sandbox,"Projects"),Path.Combine(sandbox,"recent.json"));Keybinds.StorageFolder=Path.Combine(sandbox,"keys");RenderSettings.RestoreComposition(new(){TracedPreview=false});RenderSettings.OpenFolderWhenDone=false;RenderSettings.OutputFolder=Path.Combine(root,"renders");RenderSettings.Quality=0;
  var session=StudioStartup.CreateProject(store,store.ProjectsFolder,"Animation studio check",ReplayViewerLauncher.BundledReplay);var w=await StudioLauncher.CreateAsync(ReplayViewerLauncher.BundledReplay,store,session);
  w.ShowActivated=false;w.ShowInTaskbar=false;w.WindowStartupLocation=WindowStartupLocation.Manual;w.Left=NativePlacement.Left;w.Top=NativePlacement.Top;w.Width=1600;w.Height=930;w.Show();
  try
  {
   w.SetCompositionForChecks(new(){TracedPreview=false});await PlayerVisibilityVerification.Settle(w);Check(w.GpuFailure is null,"Studio draws GPU frames.");
   var match=MatchData.LoadBundled();var shots=ShotEvents.LoadBundled();var source=w.Gpu.PlayerSource!;
   Check(match.Players.Single(p=>p.AgentCodename=="Iris").AgentName=="Miks","Iris assets use Miks as the displayed player name.");
   Check(!w.Timeline.CoverageVisible&&!w.Timeline.AllKillsVisible&&!w.Timeline.PlayersExpanded,"Default timeline hides detailed coverage/all-player tracks and global kill clutter.");
   var starting=w.FreePose;await DollyVerification.CaptureAsync(w,Path.Combine(root,"studio-default.png"));
   Check(w.Properties.Ids.SequenceEqual(new[]{"camera","look","scene","objects","skins","overlays","sound"}),"Properties offers Camera, Look, World, Objects, Skins, Overlays and Sound pages.");
   foreach(var id in w.Properties.Ids){w.Properties.Select(id);Check(w.Properties.Selected==id,"The "+id+" properties page opens from its tab.");}w.Properties.Select("camera");
   var agents=new List<object>();w.SelectTab(1);
   foreach(var p in match.Players.DistinctBy(p=>p.AgentCodename))
   {
    var t=match.SampleTimes(p.Index).Where((_,i)=>i%250==0).First(t=>match.PovKindAt(p.Index,t)!=PovKind.None&&GeneralPovWeapon.EquipmentCode(match.EquipmentAt(p.Index,t)) is { } code&&code!="Melee"&&t-match.EquipmentStartAt(p.Index,t)>1700);
    w.SelectPlayer(p.Index);w.SeekTo(t);var frame=w.Current!;Check(frame.FirstPersonWeapon,$"{p.AgentName} has a supported first-person weapon.");
    var info=GeneralPovWeapon.PoseInfo(frame);Check(info is not null&&info.Agent==p.AgentCodename&&info.ArmParts>0&&info.GunParts>0,$"{p.AgentName} uses its own first-person arms with matching gun parts.");
    var pixels=await w.Gpu.CaptureExportFrameAsync(frame,640,360,CancellationToken.None,true);Png(pixels,640,360,Path.Combine(root,$"arms-{p.AgentCodename}.png"));agents.Add(new{p.AgentName,p.AgentCodename,p.CharacterGuid,Time=t,frame.Equipment,Info=info});
   }
   stats["AgentArms"]=agents;
   var wideLens=await w.Gpu.CaptureExportFrameAsync(w.Current!,640,360,CancellationToken.None,false);w.SetLens(75);Check(w.Current!.Camera.Fov==75,"Player-camera FOV changes through the shared lens control.");var tightLens=await w.Gpu.CaptureExportFrameAsync(w.Current!,640,360,CancellationToken.None,false);Check(Changed(wideLens,tightLens)>10000,"Player-camera lens adjustment visibly changes the rendered world projection.");w.SelectTab(0);w.SetLens(90);w.SelectTab(1);Check(w.Current!.Camera.Fov==75,"Player FOV remains independent from Shot camera FOV.");
   Check(w.SaveProject(),"Project saves with independent FOV.");Check(store.Open(session.PathName,match.DurationMs).Project.PlayerCameraFov==75,"Player FOV survives save/reopen.");
   var classes=new List<object>();
   var firing=shots.All.Where(s=>match.Sample(s.Shooter,s.TimeMs+8) is {Alive:true}&&GeneralPovWeapon.EquipmentCode(match.EquipmentAt(s.Shooter,s.TimeMs+8))==GeneralPovWeapon.EquipmentCode(s.Weapon)).DistinctBy(s=>GeneralPovWeapon.EquipmentCode(s.Weapon)).ToArray();
   foreach(var shot in firing)
   {
    w.SelectPlayer(shot.Shooter);w.SeekTo(shot.TimeMs+8);var frame=w.Current!;var pixels=await w.Gpu.CaptureExportFrameAsync(frame,640,360,CancellationToken.None,true);var muzzle=w.Gpu.LastPovShotMuzzlesDrawn;
    Environment.SetEnvironmentVariable("MVM_SHOT_EFFECTS_OFF","1");byte[] noEffects;try{noEffects=await w.Gpu.CaptureExportFrameAsync(frame,640,360,CancellationToken.None,true);}finally{Environment.SetEnvironmentVariable("MVM_SHOT_EFFECTS_OFF",null);}
    var changed=Changed(pixels,noEffects);Check(muzzle>0&&changed>0,$"{shot.Weapon} recorded shot shows a visible first-person muzzle effect.");Png(pixels,640,360,Path.Combine(root,$"firing-{GeneralPovWeapon.EquipmentCode(shot.Weapon)}.png"));
    classes.Add(new{shot.Weapon,shot.TimeMs,Muzzle=muzzle,ChangedPixels=changed,Pose=GeneralPovWeapon.PoseInfo(frame)});
   }
   Check(classes.Count>=13,"All thirteen gun classes with recorded shots are exercised.");stats["FiringClasses"]=classes;
   var lmg=match.Players.SelectMany(p=>match.SampleTimes(p.Index).Select(t=>(Player:p,Time:t))).First(x=>match.PovKindAt(x.Player.Index,x.Time)!=PovKind.None&&GeneralPovWeapon.EquipmentCode(match.EquipmentAt(x.Player.Index,x.Time))=="LMG"&&x.Time-match.EquipmentStartAt(x.Player.Index,x.Time)>400);w.SelectPlayer(lmg.Player.Index);w.SeekTo(lmg.Time);var lmgFrame=w.Current!;var lmgImage=await w.Gpu.CaptureExportFrameAsync(lmgFrame,640,360,CancellationToken.None,true);var lmgWorld=await w.Gpu.CaptureExportFrameAsync(lmgFrame,640,360,CancellationToken.None,false);Check(GeneralPovWeapon.PoseInfo(lmgFrame) is {Weapon:"LMG",ArmParts:>0,GunParts:>0}&&Changed(lmgImage,lmgWorld)>1000,"LMG, which has no recorded firing event, visibly has its matching arms and animated rig.");Png(lmgImage,640,360,Path.Combine(root,"lmg-equip.png"));
   var tracedShot=firing.First(s=>GeneralPovWeapon.EquipmentCode(s.Weapon)=="DMR");w.SelectPlayer(tracedShot.Shooter);w.SeekTo(tracedShot.TimeMs+8);var tracedShotFrame=w.Current!;var tracedFlash=await w.Gpu.CapturePathTracedFrameAsync(tracedShotFrame,640,360,8,null,true);Environment.SetEnvironmentVariable("MVM_SHOT_EFFECTS_OFF","1");byte[] tracedNoFlash;try{tracedNoFlash=await w.Gpu.CapturePathTracedFrameAsync(tracedShotFrame,640,360,8,null,true);}finally{Environment.SetEnvironmentVariable("MVM_SHOT_EFFECTS_OFF",null);}Check(Changed(tracedFlash,tracedNoFlash)>0,"Source-timed muzzle effects also visibly appear in path-traced output.");Png(tracedFlash,640,360,Path.Combine(root,"firing-DMR-traced.png"));
   var reyna=match.Players.First(p=>p.CharacterGuid==760);var knifeTime=match.SampleTimes(reyna.Index).Where((_,i)=>i%50==0).First(t=>match.PovKindAt(reyna.Index,t)!=PovKind.None&&GeneralPovWeapon.EquipmentCode(match.EquipmentAt(reyna.Index,t))=="Melee"&&t-match.EquipmentStartAt(reyna.Index,t)>2200);
   w.SelectPlayer(reyna.Index);w.SeekTo(knifeTime);Check(GeneralPovWeapon.PoseInfo(w.Current!) is {Agent:"Vampire",Weapon:"Melee",ArmParts:>0},"Reyna's knife has her arms and a matching animated melee rig.");var knife=await w.Gpu.CaptureExportFrameAsync(w.Current!,640,360,CancellationToken.None,true);var noKnife=await w.Gpu.CaptureExportFrameAsync(w.Current!,640,360,CancellationToken.None,false);Check(Changed(knife,noKnife)>1000,"Settled melee animation visibly shows arms and knife in the actual camera frustum.");Png(knife,640,360,Path.Combine(root,"reyna-knife.png"));
   var skyShot=tracedShotFrame with{Camera=tracedShotFrame.Camera with{Pitch=80}};var flashSky=await w.Gpu.CapturePathTracedFrameAsync(skyShot,640,360,8,null,true);Environment.SetEnvironmentVariable("MVM_SHOT_EFFECTS_OFF","1");byte[] cleanSky;try{cleanSky=await w.Gpu.CapturePathTracedFrameAsync(skyShot,640,360,8,null,true);}finally{Environment.SetEnvironmentVariable("MVM_SHOT_EFFECTS_OFF",null);}Check(Changed(flashSky,cleanSky)>20,"Transparent traced muzzle emission remains visible against rays that miss the world.");Png(flashSky,640,360,Path.Combine(root,"firing-sky-traced.png"));
   // Real death clips at a recorded root, viewed from the most open of eight nearby angles.
   var kill=match.Kills.First(k=>source.AnimationAt(k.Victim,k.TimeMs+1000) is {IsDead:true});var corpse=source.Sample(kill.TimeMs+1000).Single(p=>p.Player==kill.Victim&&p.IsDead);var target=corpse.Root;
   w.SelectTab(0);w.SeekTo(kill.TimeMs+1000);CameraPose? deathCamera=null;var best=0;
   Environment.SetEnvironmentVariable("MVM_PLAYERS_ONLY_GUID",corpse.Guid.ToString(System.Globalization.CultureInfo.InvariantCulture));
   try
   {
   for(var i=0;i<8;i++)
   {
    var angle=i*Math.PI/4;var x=target.X+Math.Cos(angle)*270;var y=target.Y+Math.Sin(angle)*270;var pose=new CameraPose(x,y,target.Z+110,Math.Atan2(target.X-x,target.Y-y)*180/Math.PI,-6,0,65);w.SetFreePoseForChecks(pose);var frame=w.Current!;
    var withBodies=await w.Gpu.CaptureExportFrameAsync(frame,640,360,CancellationToken.None,false);Environment.SetEnvironmentVariable("MVM_PLAYERS_OFF","1");byte[] without;
    try{without=await w.Gpu.CaptureExportFrameAsync(frame,640,360,CancellationToken.None,false);}finally{Environment.SetEnvironmentVariable("MVM_PLAYERS_OFF",null);}
    var difference=Changed(withBodies,without);if(difference>best){best=difference;deathCamera=pose;}
   }
   Check(deathCamera is not null&&best>200,"The selected corpse itself visibly appears in a GPU scene without bystanders.");
   byte[]? firstDeath=null;foreach(var age in new long[]{100,700,1800,5000,7000}){w.SeekTo(kill.TimeMs+age);w.SetFreePoseForChecks(deathCamera!);var pixels=await w.Gpu.CaptureExportFrameAsync(w.Current!,640,360,CancellationToken.None,false);if(age==100)firstDeath=pixels;if(age==700)Check(Changed(firstDeath!,pixels)>1000,"The isolated death body visibly changes from the initial hit to its collapsed pose.");Png(pixels,640,360,Path.Combine(root,$"death-{age}.png"));}
   Check(!source.Sample(kill.TimeMs+RecordedPlayers.DeathLifetimeMs).Any(p=>p.Player==kill.Victim&&p.IsDead),"Selected death body expires at its bounded lifetime.");
   }
   finally{Environment.SetEnvironmentVariable("MVM_PLAYERS_ONLY_GUID",null);}
   // Camera paths are world-space guides; they are displayed in the viewport and omitted from export.
   w.SeekTo(460000);w.SetFreePoseForChecks(starting);var basis=NativeStage.CameraBasis(starting);var right=Vector3D.CrossProduct(basis.Forward,basis.Up);right.Normalize();var eye=new Point3D(starting.X,starting.Y,starting.Z);
   for(var i=0;i<3;i++){var p=eye+basis.Forward*(220+i*60)+right*((i-1)*80)+basis.Up*40;w.Editor.Capture(460000+i*1000,starting with{X=p.X,Y=p.Y,Z=p.Z},0);}
   w.Refresh();var pathFrame=w.Current!;var withPaths=await w.Gpu.CaptureGpuPixelsAsync();Check(w.Gpu.LastCampathLinesDrawn>0,"Authored campaths and key-camera frustums draw in the world.");
   w.Gpu.ShowCampaths=false;var withoutPaths=await w.Gpu.CaptureGpuPixelsAsync();Check(Changed(withPaths.Pixels,withoutPaths.Pixels)>30,"World campath guides visibly change the preview.");
   var cleanA=await w.Gpu.CaptureExportFrameAsync(pathFrame,640,360,CancellationToken.None,false);w.Gpu.ShowCampaths=true;var cleanB=await w.Gpu.CaptureExportFrameAsync(pathFrame,640,360,CancellationToken.None,false);Check(cleanA.SequenceEqual(cleanB),"Authoring campaths never contaminate exported images.");await DollyVerification.CaptureAsync(w,Path.Combine(root,"studio-world-campaths.png"));
   var look=new CompositionSettings{Temperature=.55,ExposureEv=.3,Contrast=1.08,Vignette=.25,LetterboxAspect=2.39,TracedPreview=false};w.SetCompositionForChecks(look);var graded=await w.Gpu.CaptureExportFrameAsync(pathFrame,640,360,CancellationToken.None,false);Check(Changed(cleanA,graded)>10000,"Warm/exposure/vignette/letterbox controls change the rendered frame.");Check(graded[0]==0&&graded[1]==0&&graded[2]==0,"Letterbox is visible in the final frame.");Png(graded,640,360,Path.Combine(root,"composition-warm.png"));
   Check(w.SaveProject(),"Project saves its composition.");var restored=store.Open(session.PathName,match.DurationMs).Project;Check(CompositionState.Read(restored.Composition)==look,"Full composition survives save/reopen.");
   var previewCount=w.LookPreview!.CompletedPreviews;w.SetCompositionForChecks(new(){DepthOfField=true,AutoFocus=false,FocusDistanceCm=350,ApertureFStop=1.4,PreviewEnabled=true,TracedPreview=true,PreviewSamples=8});
   Check(!w.LookPreview.IsVisible&&w.LookPreview.CompletedPreviews==previewCount,"Changing composition, including a legacy auto-preview preference, never queues a render preview.");
   await w.LookPreview.RequestExplicit(w.Current!,RenderPreviewRequest.Create(RenderSettings.CaptureComposition(),1,640,360)).WaitAsync(TimeSpan.FromMinutes(3));Check(w.LookPreview is {IsVisible:true},"An explicit paused DOF preview completes using the real path tracer.");await DollyVerification.CaptureAsync(w,Path.Combine(root,"studio-dof-preview.png"));
   Check(w.Gpu.LastCampathLinesDrawn>0,"Campath guides remain available over the traced look preview.");
   previewCount=w.LookPreview.CompletedPreviews;w.TogglePlay();Check(!w.LookPreview.IsVisible,"Playback immediately clears a rendered preview.");await Task.Delay(150);w.StopPlayback();await Task.Delay(500);Check(!w.LookPreview.IsVisible&&w.LookPreview.CompletedPreviews==previewCount,"Pausing playback retains the live renderer without automatically tracing.");
   await w.LookPreview.RequestExplicit(w.Current!,RenderPreviewRequest.Create(RenderSettings.CaptureComposition(),0,640,360)).WaitAsync(TimeSpan.FromMinutes(3));Check(w.LookPreview.IsVisible,"A new explicit Draft preview is available after playback.");previewCount=w.LookPreview.CompletedPreviews;w.StartFly();Check(!w.LookPreview.IsVisible,"Flying immediately clears the rendered preview.");w.StopFly();await Task.Delay(500);Check(!w.LookPreview.IsVisible&&w.LookPreview.CompletedPreviews==previewCount,"Stopping camera flight retains the live renderer without automatically tracing.");
   await w.LookPreview.RequestExplicit(w.Current!,RenderPreviewRequest.Create(RenderSettings.CaptureComposition(),0,640,360)).WaitAsync(TimeSpan.FromMinutes(3));Check(w.LookPreview.IsVisible,"A new explicit Draft preview is available after flight.");previewCount=w.LookPreview.CompletedPreviews;RenderSettings.Quality=0;var still=w.RenderStillAsync(false);Check(!w.LookPreview.IsVisible,"Rendering clears the paused preview before capturing the final image.");await still.WaitAsync(TimeSpan.FromMinutes(3));Check(w.LastRenderPath is { } rendered&&File.Exists(rendered),"A still exports from the actual studio render workflow.");await Task.Delay(500);Check(!w.LookPreview.IsVisible&&w.LookPreview.CompletedPreviews==previewCount,"Completing a render retains the live renderer without automatically tracing.");
   // Do not yield between queuing a preview and starting the final render: the old request must still own the GPU surface.
   w.SetCompositionForChecks(new(){TracedPreview=false});RenderSettings.Quality=0;var cancellationRaces=new List<object>();
   async Task PreviewThenFinal(bool traced)
   {
    var before=w.LastRenderPath;var completedBefore=w.LookPreview.CompletedPreviews;
    var preview=w.LookPreview.RequestExplicit(w.Current!,RenderPreviewRequest.Create(RenderSettings.CaptureComposition(),traced?3:0,640,360));
    Check(!preview.IsCompleted,traced?"A traced preview is still pending when cancellation is requested.":"A Draft preview is still pending when final rendering starts.");
    if(traced){Check(w.Gpu.TraceBusy,"The cancellation regression owns a real pending GPU trace.");w.LookPreview.Cancel();}
    var final=w.RenderStillAsync(false);await Task.WhenAll(preview,final).WaitAsync(TimeSpan.FromMinutes(3));
    var file=w.LastRenderPath;Check(file is not null&&file!=before&&File.Exists(file),traced?"Cancelling a pending traced preview immediately before a final Draft still produces a new image.":"A final Draft still drains a pending Draft preview and produces a new image.");
    using var stream=File.OpenRead(file!);var decoded=BitmapDecoder.Create(stream,BitmapCreateOptions.PreservePixelFormat,BitmapCacheOption.OnLoad).Frames[0];
    Check(decoded.PixelWidth==RenderSettings.ExportWidth&&decoded.PixelHeight==RenderSettings.ExportHeight,"The cancellation-race output decodes at the selected final resolution.");
    var converted=new FormatConvertedBitmap(decoded,PixelFormats.Bgra32,null,0);var pixels=new byte[converted.PixelWidth*converted.PixelHeight*4];converted.CopyPixels(pixels,converted.PixelWidth*4,0);
    var varied=0;for(var i=4;i<pixels.Length;i+=4)if(pixels[i]!=pixels[0]||pixels[i+1]!=pixels[1]||pixels[i+2]!=pixels[2])varied++;
    Check(varied>1000&&!w.Gpu.TraceBusy&&!w.LookPreview.IsVisible&&w.LookPreview.CompletedPreviews==completedBefore,"Cancelled previews leave a detailed final GPU image, no pending trace, and no stale preview result.");
    cancellationRaces.Add(new{Preview=traced?"traced-256-spp":"draft-raster",Final="draft-raster",File=Path.GetRelativePath(root,file!),decoded.PixelWidth,decoded.PixelHeight,NonUniformPixels=varied});
   }
   await PreviewThenFinal(false);await PreviewThenFinal(true);stats["PreviewCancellationRaces"]=cancellationRaces;
   var legacy=StudioStartup.CreateProject(store,store.ProjectsFolder,"Legacy neutral check",ReplayViewerLauncher.BundledReplay);w.SwitchTo(legacy);
   var switched=RenderSettings.CaptureComposition();var defaults=new CompositionSettings();
   stats["LegacyCompositionDifferences"]=typeof(CompositionSettings).GetProperties().Where(p=>!Equals(p.GetValue(switched),p.GetValue(defaults))).Select(p=>new{Name=p.Name,Actual=p.GetValue(switched),Default=p.GetValue(defaults)}).ToArray();
   // Project application attaches an empty runtime object snapshot; every persisted look/focus field must still reset exactly.
   Check((switched with{Objects=null})==defaults&&switched.Objects is null or {Count:0},"Opening a project without composition clears the previous grade and focus settings.");w.SetCompositionForChecks(new(){TracedPreview=false});
   w.LookPreview!.Cancel();RenderSettings.RestoreComposition(new(){TracedPreview=false});var traceCounts=new List<int>();
   for(var i=0;i<5;i++){await w.Gpu.CapturePathTracedFrameAsync(pathFrame,320,180,1,null,false).WaitAsync(TimeSpan.FromMinutes(3));traceCounts.Add(w.Gpu.TraceMaterialCount);Check(w.Gpu.TracePlayerBodiesDrawn>0,"Traced frame has independently counted player geometry.");}
   Check(traceCounts.Distinct().Count()==1,"Repeated traced frames reuse dynamic materials without table growth.");stats["TraceMaterialCounts"]=traceCounts;
   var alive=w.Current!;var pending=w.Gpu.CapturePathTracedFrameAsync(alive,320,180,64,null,false);w.Gpu.FailForDiagnostic();var completed=await Task.WhenAny(pending,Task.Delay(3000));Check(completed==pending&&pending.IsFaulted,"GPU failure completes an outstanding trace instead of hanging.");
  }
  finally{w.Close();}
  NativeStage.WriteAtomicFile(Path.Combine(root,"animation-studio-verification.json"),s=>JsonSerializer.Serialize(s,new{Passed=true,Checks=checks,Stats=stats,Scope="Actual native studio offscreen, decoded rigs/clips, source shot/death times, GPU raster and path tracing. Physical input and exact game animation graph/state remain unverified."},new JsonSerializerOptions{WriteIndented=true}));
 }
}
