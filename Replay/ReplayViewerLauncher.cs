using System.Windows;
namespace ValorantMvm;
static class ReplayViewerLauncher
{
 public static string BundledReplay=>Path.Combine(ReplayClip.DataDirectory,"owned.vrf");
 static string BundledScene=>Path.Combine(ReplayClip.DataDirectory,"B Site Replay Slice.glb");
 // Fast start: the replay check, the bundled scene import, actor 968's meshes and the renderer's hash-pinned inputs run at
 // the same time. No window opens before the replay is verified, and the early import is used only when the verified clip
 // names that same scene file (the scene hash gate below still applies). MVM_STARTUP_LEGACY=1 keeps the old serial order.
 // Other launchers (the studio) call StartLoads before their replay check and pass its task to LoadSceneAsync, then call
 // GpuWorldRenderer.PrefetchLeaves(scene). InitProfile marks name each step (the loader shows them as progress).
 internal static Task<GltfScene>? StartLoads(bool gpu)
 {
  if(GltfScene.StartupLegacy)return null;
  if(gpu&&Environment.GetEnvironmentVariable("MVM_SOURCE_ACTOR_968")=="1")RecordedSecondActor.Preload();
  if(gpu)GpuWorldRenderer.PrefetchSourceInputs();
  var path=BundledScene;var import=Task.Run(()=>GltfScene.Load(path,100,null,null,null,InitProfile.Mark,ReplayPacks.Pitt));
  _=import.ContinueWith(t=>_=t.Exception,CancellationToken.None,TaskContinuationOptions.OnlyOnFaulted,TaskScheduler.Default);// a refused import surfaces through LoadSceneAsync
  InitProfile.Mark("loads started");return import;
 }
 public static async Task<NativeStageWindow> CreateAsync(string replay,bool experimentalGpu=false)
 {
  if(experimentalGpu)System.Windows.Media.RenderOptions.ProcessRenderMode=System.Windows.Interop.RenderMode.SoftwareOnly;
  InitProfile.Mark("open replay");var import=StartLoads(experimentalGpu);var clip=await ReplayClip.OpenReplayAsync(replay);InitProfile.Mark("replay opened");var scene=await LoadSceneAsync(clip,import);InitProfile.Mark("scene loaded");
  if(experimentalGpu)GpuWorldRenderer.PrefetchLeaves(scene);
  var window=new NativeStageWindow(clip.CameraEnvelope(),scene,null,clip,experimentalGpu){Title=experimentalGpu?"Valorant Director - GPU Compact + BasePistol + AK POV (experimental)":"Valorant Director - replay POV",ShowActivated=false};
  InitProfile.Mark("window built");return window;
 }
 internal static (NativeStageWindow Window,ReplayCinematicTake Take) CreateCinematic(ReplayClip clip,GltfScene scene,long time,string path,GpuReplayViewport? shared=null)
 {
  var take=ReplayCinematicTake.Create(clip,time,path);
  return CreateCinematicWindow(clip,scene,take,shared);
 }
 internal static NativeStageWindow CreateCinematicFromFile(ReplayClip clip,GltfScene scene,string path,GpuReplayViewport? shared=null)=>CreateCinematicWindow(clip,scene,ReplayCinematicTake.Load(clip,path),shared).Window;
 internal static async Task<NativeStageWindow> OpenCinematicAsync(string path)
 {
  var import=StartLoads(true);var clip=await ReplayClip.OpenReplayAsync(BundledReplay);var scene=await LoadSceneAsync(clip,import);GpuWorldRenderer.PrefetchLeaves(scene);
  return CreateCinematicWindow(clip,scene,ReplayCinematicTake.Load(clip,path)).Window;
 }
 // A shared viewport (the open replay window's renderer) makes the shot camera open without building a second GPU world.
 static (NativeStageWindow Window,ReplayCinematicTake Take) CreateCinematicWindow(ReplayClip clip,GltfScene scene,ReplayCinematicTake take,GpuReplayViewport? shared=null)
 {
  var window=new NativeStageWindow(take.Shot,scene,take.CreateBridge(),clip,true,true,shared)
   {Title="Valorant Director - authored camera over owned replay",ShowActivated=false};
  return(window,take);
 }
 public static async Task<NativeStageWindow> CreateReconstructedAsync(string replay,bool experimentalGpu=false)
 {
  if(experimentalGpu)System.Windows.Media.RenderOptions.ProcessRenderMode=System.Windows.Interop.RenderMode.SoftwareOnly;
  var import=StartLoads(experimentalGpu);var clip=await ReplayClip.OpenReconstructedAsync(replay);var scene=await LoadSceneAsync(clip,import);if(experimentalGpu)GpuWorldRenderer.PrefetchLeaves(scene);
  return new NativeStageWindow(clip.CameraEnvelope(),scene,null,clip,experimentalGpu){Title="Valorant Director - RECONSTRUCTED ANIMATION PREVIEW (approximate)",ShowActivated=false};
 }
 internal static Task<GltfScene> LoadSceneAsync(ReplayClip clip,Task<GltfScene>? import=null)=>GltfScene.StartupLegacy?Task.Run(()=>
 {
  var scene=GltfScene.Load(clip.ScenePath,100,null,null,map:ReplayPacks.Pitt);InitProfile.Mark("glb parsed");
  if(scene.SourceSha256!=ReplayClip.ExpectedSceneSha256||scene.ReplayBoltModel.Children.Count!=2||scene.CameraRelativeTriangleCount!=17393)throw new InvalidDataException("Replay scene does not match this validated slice.");
  scene.UseReplayScopeNote(clip.ScopeNote);
  scene.ReplayAnimation=ViewmodelAnimation.Load(clip.AnimationDataPath,scene,clip.ShotTimesMs);
  scene.ReplayAdditive=ViewmodelAdditive.Load(Path.GetDirectoryName(clip.ScenePath)!,scene.ReplayAnimation);
  scene.ReplayBasePistol=BasePistolViewmodel.Load(Path.GetDirectoryName(clip.ScenePath)!,scene);
  if(!clip.IsReconstructed)scene.ReplayAk=AkViewmodel.Load(Path.GetDirectoryName(clip.ScenePath)!,scene,clip.AkShotTimesMs);
  if(clip.IsReconstructed)scene.ReplayReconstruction=ReconstructionAnimation.Load(Path.GetDirectoryName(clip.ScenePath)!,scene);
  return scene;
 }):Task.Run(async()=>
 {
  var scene=import is not null&&string.Equals(clip.ScenePath,BundledScene,StringComparison.Ordinal)?await import:GltfScene.Load(clip.ScenePath,100,null,null,null,InitProfile.Mark,ReplayPacks.Pitt);InitProfile.Mark("glb parsed");
  if(scene.SourceSha256!=ReplayClip.ExpectedSceneSha256||scene.ReplayBoltModel.Children.Count!=2||scene.CameraRelativeTriangleCount!=17393)throw new InvalidDataException("Replay scene does not match this validated slice.");
  scene.UseReplayScopeNote(clip.ScopeNote);
  // The four viewmodel loaders only read the frozen scene, so they run together; results are taken in the old order.
  var directory=Path.GetDirectoryName(clip.ScenePath)!;
  var firing=Task.Run(()=>{var animation=ViewmodelAnimation.Load(clip.AnimationDataPath,scene,clip.ShotTimesMs);return(animation,ViewmodelAdditive.Load(directory,animation));});
  var pistol=Task.Run(()=>BasePistolViewmodel.Load(directory,scene));
  var ak=clip.IsReconstructed?null:Task.Run(()=>AkViewmodel.Load(directory,scene,clip.AkShotTimesMs));
  var reconstruction=clip.IsReconstructed?Task.Run(()=>ReconstructionAnimation.Load(directory,scene)):null;
  (scene.ReplayAnimation,scene.ReplayAdditive)=await firing;scene.ReplayBasePistol=await pistol;
  if(ak is not null)scene.ReplayAk=await ak;if(reconstruction is not null)scene.ReplayReconstruction=await reconstruction;
  InitProfile.Mark("viewmodels loaded");return scene;
 });
 // Another replay's world: its map pack's scene (SHA-256 pinned by the pack) without the first replay's clip/viewmodel layers.
 internal static Task<GltfScene> LoadMapSceneAsync(MapPack map)=>Task.Run(()=>
 {
  var scene=GltfScene.Load(map.ScenePath,100,map.Name,null,(map.SceneSha256,"The "+map.Name+" map scene changed. Restore its map pack."),InitProfile.Mark,map);InitProfile.Mark("glb parsed");
  if(map.Leaves is { } leaves&&scene.Model.Children.Count!=leaves)throw new InvalidDataException("The "+map.Name+" map scene does not have its pack's "+leaves+" world leaves.");
  scene.MatchWorld=true;if(map.Note.Length is >0 and <=512&&!map.Note.Any(char.IsControl))scene.UseReplayScopeNote(map.Note);InitProfile.Mark("viewmodels loaded");return scene;
 });
 internal const string MapGeometryCheckSchema="mvm-map-geometry-desktop-check-1";
 internal static async Task<object> ValidateMapGeometryAsync(string manifest)
 {
  var map=ReplayPacks.ReadMap(manifest);
  if(map.Placeholder)throw new InvalidDataException("A placeholder does not supply native world geometry.");
  var scene=await LoadMapSceneAsync(map);
  var bounds=scene.Bounds;
  return new{Schema=MapGeometryCheckSchema,Status="passed",MapCodename=map.Codename,map.ManifestSha256,SceneSha256=scene.SourceSha256,
   Triangles=scene.TriangleCount,Leaves=scene.Model.Children.Count,FarVistaLeaves=scene.FarVistaModels.Count,
   SecondaryUvLeaves=scene.MapSecondaryUvs.Count,SecondaryUvVertices=scene.MapSecondaryUvs.Values.Sum(uv=>uv.Length),
   NearMinCm=new[]{bounds.X,bounds.Y,bounds.Z},NearMaxCm=new[]{bounds.X+bounds.SizeX,bounds.Y+bounds.SizeY,bounds.Z+bounds.SizeZ},
   Basis="Studio CPU world geometry loader"};
 }
 public static async Task ShowAsync(string path)
 {
  try{var window=await CreateAsync(path,true);window.Show();}
  catch(Exception error){var window=new ReplayOpenWindow(error.Message);window.Show();}
 }
}
sealed class ReplayOpenWindow : Window
{
 public ReplayOpenWindow(string message)
 {
  Title="Valorant Director - open replay";Width=700;Height=280;Background=(System.Windows.Media.Brush)Application.Current.Resources["Base"];ShowActivated=false;
  var panel=new System.Windows.Controls.StackPanel{Margin=new(24)};Content=panel;panel.Children.Add(new System.Windows.Controls.TextBlock{Text="Open your replay",FontSize=22});panel.Children.Add(new System.Windows.Controls.TextBlock{Text=message,TextWrapping=TextWrapping.Wrap,Margin=new(0,12,0,20)});
  var button=new System.Windows.Controls.Button{Content="Open replay",Style=(Style)Application.Current.Resources["Primary"],HorizontalAlignment=HorizontalAlignment.Left};panel.Children.Add(button);
  button.Click+=async(s,e)=>{var picker=new Microsoft.Win32.OpenFileDialog{Title="Open replay",Filter="VALORANT replay (*.vrf)|*.vrf"};if(picker.ShowDialog(this)!=true)return;button.IsEnabled=false;try{var viewer=await ReplayViewerLauncher.CreateAsync(picker.FileName,true);viewer.Show();Close();}catch(Exception error){((System.Windows.Controls.TextBlock)panel.Children[1]).Text=error.Message;}finally{button.IsEnabled=true;}};
 }
}
