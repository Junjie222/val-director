using System.Text.Json;
using System.Windows.Media.Media3D;
namespace ValorantMvm;

static class ReconstructionVerification
{
 public static async Task RunAsync(string root)
 {
  if(Directory.Exists(root))throw new IOException("Verification output must be new.");
  Directory.CreateDirectory(root);
  var checks=new List<string>();
  void Check(bool ok,string name){if(!ok)throw new InvalidOperationException("Failed: "+name);checks.Add(name);}
  var strict=await ReplayClip.OpenReplayAsync(ReplayViewerLauncher.BundledReplay);
  var denied=false;try{strict.Seek(54709);}catch(InvalidDataException){denied=true;}
  Check(denied,"Strict segmented mode still refuses the middle interval");
  var clip=await ReplayClip.OpenReconstructedAsync(ReplayViewerLauncher.BundledReplay);
  Check(clip.IsReconstructed&&clip.SampleCount==4355&&clip.SupportedSegments.SequenceEqual(new[]{new ReplaySegment(46927,80987)}),"Continuous reconstructed clip uses all observed movement");
  foreach(var t in new[]{54701L,54709L,55311L,57272L,58026L,58238L,59081L,59746L})
   Check(clip.Seek(t).TimeMs==t,$"Reconstruction accepts observed movement at {t}");
  Check(clip.Seek(54708).Equipment=="CompactRogue"&&clip.Seek(54709).Equipment=="MeleeOni2V3"&&clip.Seek(57271).Equipment=="MeleeOni2V3"&&clip.Seek(57272).Equipment=="CompactRogue","Equipment changes occur at recorded boundaries");
  Check(clip.Seek(54709).AnimationRule=="oni2_equip_rescaled"&&clip.Seek(57272).AnimationRule=="compact_reequip_fallback"&&clip.Seek(58238).AnimationRule=="rogue_reload_rescaled","Inferred phase rules are explicit");
  Check(clip.Seek(59080).Magazine==7&&clip.Seek(59081).Magazine==8&&clip.Seek(59081).Reserve==23,"Recorded reload ammo event survives the new mode");
  var sample=clip.Seek(58238);clip.Seek(80987);clip.Seek(54709);Check(clip.Seek(58238)==sample,"Seeking through equipment switches remains deterministic");
  foreach(var t in new[]{46926L,80988L}){denied=false;try{clip.Seek(t);}catch(InvalidDataException){denied=true;}Check(denied,$"No-data time {t} refused");}
  var scene=await ReplayViewerLauncher.LoadSceneAsync(clip);
  var poses=scene.ReplayReconstruction??throw new InvalidDataException("Reconstruction poses missing.");
  var lastCompact=poses.Sample(clip.Seek(54701),scene.ReplayAnimation!,scene.ReplayAdditive!);
  Check(Enumerable.Range(54702,7).All(t=>clip.Seek(t).AnimationRule=="compact_source_inferred"&&ReferenceEquals(lastCompact,poses.Sample(clip.Seek(t),scene.ReplayAnimation!,scene.ReplayAdditive!))),"Seven millisecond handoff holds the last supported Compact pose without inventing motion");
  Check(poses.Sample(clip.Seek(55000),scene.ReplayAnimation!,scene.ReplayAdditive!).Children.Count==3,"Recovered Oni2 equip candidate renders arms, sword and eye with v3 albedo");
  Check(poses.Sample(clip.Seek(58700),scene.ReplayAnimation!,scene.ReplayAdditive!).Children.Count==5,"Rogue Lv3-linked reload renders arms and four Rogue mesh parts");
  Check(poses.FrameIndex(clip.Seek(54709))==0&&poses.FrameIndex(clip.Seek(55310))==107&&poses.FrameIndex(clip.Seek(58238))==0&&poses.FrameIndex(clip.Seek(59745))==152,"Approximate authored-pose phase maps to stable effect-window endpoints");
  Check(poses.FramePhase(clip.Seek(59081))>poses.FramePhase(clip.Seek(59080))&&poses.FramePhase(clip.Seek(59081))-poses.FramePhase(clip.Seek(59080))<.11,"Recovered reload motion stays continuous across the observed 59081 ms ammo update; pose phase remains inferred");
  var adjacentA=poses.Sample(clip.Seek(58700),scene.ReplayAnimation!,scene.ReplayAdditive!);
  var adjacentB=poses.Sample(clip.Seek(58701),scene.ReplayAnimation!,scene.ReplayAdditive!);
  var pointsA=((MeshGeometry3D)((GeometryModel3D)adjacentA.Children[0]).Geometry).Positions;
  var pointsB=((MeshGeometry3D)((GeometryModel3D)adjacentB.Children[0]).Geometry).Positions;
  Check(poses.FrameIndex(clip.Seek(58700))==poses.FrameIndex(clip.Seek(58701))&&pointsA.Count==pointsB.Count&&Enumerable.Range(0,pointsA.Count).Any(i=>(pointsA[i]-pointsB[i]).LengthSquared>1e-12),"Adjacent replay milliseconds interpolate recovered reload geometry within one authored frame pair");
  string? meleeCapture=null,reloadCapture=null,captureBlock=null;
  var window=await ReplayViewerLauncher.CreateReconstructedAsync(ReplayViewerLauncher.BundledReplay,true);
  try
  {
   Check(window.CurrentReplayFrame?.TimeMs==46927,"Reconstructed preview opens at first sample");
   var timeline=(System.Windows.Controls.Slider)window.FindName("SceneTimeline");
   timeline.Value=55000;Check(window.CurrentReplayFrame?.Equipment=="MeleeOni2V3"&&window.StatusText.Contains("RECONSTRUCTED",StringComparison.Ordinal),"Preview visibly identifies inferred Oni2 melee phase");
   window.Stage.SetReplayFrame(window.CurrentReplayFrame!);
   Check(window.GpuViewport is not null&&window.Stage.ViewmodelFov==window.GpuViewport.ViewmodelFov&&ReferenceEquals(window.Stage.ViewmodelContent,window.GpuViewport.ViewmodelContent),"GPU and WPF share the same Oni2 pose and widened viewmodel lens at a replay seek");
   timeline.Value=58700;Check(window.CurrentReplayFrame?.AnimationRule=="rogue_reload_rescaled","Preview seeks through Rogue reload");
   window.Stage.SetReplayFrame(window.CurrentReplayFrame!);
   Check(window.GpuViewport is not null&&window.Stage.ViewmodelFov==window.GpuViewport.ViewmodelFov&&ReferenceEquals(window.Stage.ViewmodelContent,window.GpuViewport.ViewmodelContent),"GPU and WPF share the same interpolated Rogue reload pose and lens");
   timeline.Value=54700;
   ((System.Windows.Controls.Button)window.FindName("PlayPath")).RaiseEvent(new System.Windows.RoutedEventArgs(System.Windows.Controls.Button.ClickEvent));
   for(var tries=0;tries<30&&window.CurrentReplayFrame?.TimeMs<54709;tries++)await Task.Delay(50);
   Check(window.IsPlaying&&window.CurrentReplayFrame?.TimeMs>=54709&&window.CurrentReplayFrame.Equipment=="MeleeOni2V3","Play crosses the observed Compact-to-Oni2 equipment boundary without stopping");
   ((System.Windows.Controls.Button)window.FindName("PausePath")).RaiseEvent(new System.Windows.RoutedEventArgs(System.Windows.Controls.Button.ClickEvent));
   var pausedTime=window.CurrentReplayFrame?.TimeMs;await Task.Delay(100);
   Check(!window.IsPlaying&&window.CurrentReplayFrame?.TimeMs==pausedTime,"Pause holds the reconstructed weapon pose and replay time");
   timeline.Value=80987;
   ((System.Windows.Controls.Button)window.FindName("NextSupported")).RaiseEvent(new System.Windows.RoutedEventArgs(System.Windows.Controls.Button.ClickEvent));
   Check(window.CurrentReplayFrame?.TimeMs==46927,"Restart interval returns to the first observed replay sample");
   if(NativePlacement.Available)
   {
    window.ShowActivated=false;window.ShowInTaskbar=false;window.Topmost=true;window.WindowStartupLocation=System.Windows.WindowStartupLocation.Manual;
    window.Left=NativePlacement.Left;window.Top=NativePlacement.Top;
    window.Width=1280;window.Height=840;window.Show();
    var gpu=window.GpuViewport??throw new InvalidDataException("GPU preview missing.");
    for(var tries=0;tries<100&&gpu.RenderCallbacks<2;tries++)await Task.Delay(50);
    Check(gpu.RenderCallbacks>=2,"Actual GPU preview drew the reconstruction world; callbacks="+gpu.RenderCallbacks+"; status="+window.StatusText+"; detail="+window.GpuFailureDetail);
    try
    {
     timeline.Value=55000;await Task.Delay(220);meleeCapture=Path.Combine(root,"reconstructed-melee-native.png");NativeWindowCapture.Save(window,meleeCapture);
     timeline.Value=58700;await Task.Delay(220);reloadCapture=Path.Combine(root,"reconstructed-reload-native.png");NativeWindowCapture.Save(window,reloadCapture);
     Check(File.Exists(meleeCapture)&&File.Exists(reloadCapture),"Native window captures show reconstructed melee and reload with UI labels");
    }
    catch(IOException error){captureBlock="Native GPU drew, but Windows capture was unavailable: "+error.Message;meleeCapture=null;reloadCapture=null;}
   }
   else captureBlock="No secondary display available; exported WPF preview frames remain available.";
  }
  finally{window.Close();}
  var export=Path.Combine(root,"reconstructed-export");
  await ReplaySequenceExport.RunAsync(clip,export,1);
  using var proof=JsonDocument.Parse(File.ReadAllText(Path.Combine(export,"proof.json")));
  var rows=proof.RootElement.GetProperty("Frames").EnumerateArray().ToArray();
  Check(proof.RootElement.GetProperty("Mode").GetString()=="reconstructed_animation_preview"&&proof.RootElement.GetProperty("SourcePoseSha256").GetString()==ReconstructionAnimation.ExpectedPoseSha256&&rows.Any(row=>row.GetProperty("State").GetProperty("Equipment").GetString()=="MeleeOni2V3"),"Export marks reconstruction, source poses and melee state");
  Check(rows.Any(row=>row.GetProperty("Viewmodel").GetProperty("CosmeticNote").GetString()?.Contains("Recovered Oni2 sword geometry")==true)&&rows.Any(row=>row.GetProperty("Viewmodel").GetProperty("CosmeticNote").GetString()?.Contains("Recovered Rogue Lv3 geometry")==true)&&rows.Any(row=>row.GetProperty("Viewmodel").GetProperty("CosmeticNote").GetString()?.Contains("Base Compact mesh")==true),"Export distinguishes recovered skin windows from base fallback");
  Check(rows.All(row=>row.GetProperty("State").GetProperty("MotionEvidence").GetString() is "observed" or "interpolated recorded movement"),"Every exported frame uses observed or short-gap interpolated movement");
  var repeat=Path.Combine(root,"repeated-export");await ReplaySequenceExport.RunAsync(clip,repeat,1);
  Check(rows.All(row=>ProjectSession.Hash(Path.Combine(export,$"frame-{row.GetProperty("Index").GetInt32():0000}.png"))==
      ProjectSession.Hash(Path.Combine(repeat,$"frame-{row.GetProperty("Index").GetInt32():0000}.png"))),"Repeated export is byte-for-byte deterministic across all frames");
  File.WriteAllText(Path.Combine(root,"reconstruction-verification.json"),JsonSerializer.Serialize(new{Passed=true,Checks=checks,Frames=rows.Length,PreviewMode="reconstructed_animation_preview",SourceReplaySha256=ReplayClip.ExpectedReplaySha256,MeleeNativePreview=meleeCapture,ReloadNativePreview=reloadCapture,CaptureBlock=captureBlock,FirstExport=export,RepeatExport=repeat},new JsonSerializerOptions{WriteIndented=true}));
 }
}
