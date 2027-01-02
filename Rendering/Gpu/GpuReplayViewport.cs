using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Media3D;
using OpenTK.Wpf;
using OpenTK.Graphics.OpenGL4;

namespace ValorantMvm;

// Experimental replay surface. The offscreen export uses this same GL context and renderer.
sealed partial class GpuReplayViewport : Grid
{
 readonly GltfScene scene;
 bool authoredCamera;Viewport3D? vmView;
 // Studio shot-camera mode reuses this viewport (no second renderer): authored camera = no player POV weapon layer.
 internal bool AuthoredCamera{get=>authoredCamera;set{if(authoredCamera==value)return;authoredCamera=value;if(vmView is not null)vmView.Visibility=value||profileHideViewmodel||profileGpuViewmodel?Visibility.Collapsed:Visibility.Visible;if(current is not null)SetReplayFrame(current);Invalidate();}}
 readonly GpuWorldRenderer renderer;internal GpuWorldRenderer? Renderer=>renderer;
 readonly GLWpfControl gl=new();
 readonly PerspectiveCamera viewmodelCamera=new(){Position=new(0,0,0),LookDirection=new(1,0,0),UpDirection=new(0,0,1),NearPlaneDistance=.05,FarPlaneDistance=1000};
 readonly ModelVisual3D viewmodelVisual=new();
 readonly TextBlock readout=new(){FontFamily=new("Consolas"),FontSize=11,Foreground=Brushes.White,Margin=new(12,6,12,6)};
 // Minimal cinematic chrome: the host window shows heading/readout in its own overlay instead of these bars.
 internal void UseMinimalChrome(){RowDefinitions[0].Height=new GridLength(0);RowDefinitions[2].Height=new GridLength(0);foreach(UIElement child in Children)if(child is Border b&&GetRow(b) is 0 or 2)b.Visibility=Visibility.Collapsed;}
 internal string HeadingText=>string.Join("\n",Children.OfType<Border>().Where(b=>GetRow(b)==0).SelectMany(b=>Texts(b.Child)));
 internal string ReadoutText=>readout.Text;
 static IEnumerable<string> Texts(object? node)=>node switch{TextBlock t=>[t.Text],Panel p=>p.Children.Cast<object>().SelectMany(Texts),Border b=>Texts(b.Child),_=>[]};

 readonly Border marker=new(){Width=32,Height=32,Visibility=Visibility.Collapsed,HorizontalAlignment=HorizontalAlignment.Left,VerticalAlignment=VerticalAlignment.Top,Margin=new(4),IsHitTestVisible=false};
 ReplayFrame? current;
 bool stopped,failed,glDisposed;
 nint glContext,glDc;
 bool externalRenderPaused;
 internal void PauseForExternalRenderer(bool paused){externalRenderPaused=paused;if(!paused)Invalidate();}
 bool presentationProbe;
 readonly bool profileFreezeViewmodel=Environment.GetEnvironmentVariable("MVM_PROFILE_FREEZE_VIEWMODEL")=="1";
 readonly bool profileHideViewmodel=Environment.GetEnvironmentVariable("MVM_PROFILE_HIDE_VIEWMODEL")=="1";
 readonly bool profileSkipWorld=Environment.GetEnvironmentVariable("MVM_PROFILE_SKIP_WORLD")=="1";
 readonly bool profileGlContinuous=Environment.GetEnvironmentVariable("MVM_PROFILE_GL_CONTINUOUS")=="1";
 readonly bool profileGpuViewmodel=Environment.GetEnvironmentVariable("MVM_PROFILE_GPU_VIEWMODEL")=="1";
 int presentationProbeDraws;
 int markerId;
 int retainedRasterWidth,retainedRasterHeight;
 readonly Stopwatch drawClock=new();
 TaskCompletionSource<(byte[] Pixels,int Width,int Height)>? requestedReadback;
 TaskCompletionSource<byte[]>? requestedExport;
 PhotographicPlate? exportPhotographicPlate;PhotographicDrawState? exportPhotographicState;
 TaskCompletionSource<DeepFrame>? requestedDeep;FrameDepth deepExportDepth;int deepSupersample=1;int deepFramebuffer,deepTexture,deepDepth,deepWidth,deepHeight;FrameDepth deepFormat;
 ReplayFrame? exportFrame;CompositionSettings? exportComposition;Model3D? exportViewmodel;double exportViewmodelFov;bool exportInspection;float? exportLayer;
 bool exportIncludesFirstPersonOverlay;
 int exportTargetWidth,exportTargetHeight;bool exportGpuDownsample;
 sealed record RasterSubframe(ReplayFrame Frame,CompositionSettings Composition,Model3D? Viewmodel,double ViewmodelFov,bool IncludeFirstPerson);
 sealed class RasterMotionBlurJob(IReadOnlyList<RasterSubframe> subframes,int width,int height,int supersample,FrameDepth depth)
 {
  public IReadOnlyList<RasterSubframe> Subframes=>subframes;
  public int Width=>width;public int Height=>height;public int Supersample=>supersample;public FrameDepth Depth=>depth;
  public TaskCompletionSource<byte[]>? BgraResult {get;}=depth==FrameDepth.Display8?new(TaskCreationOptions.RunContinuationsAsynchronously):null;
  public TaskCompletionSource<DeepFrame>? DeepResult {get;}=depth==FrameDepth.Display8?null:new(TaskCreationOptions.RunContinuationsAsynchronously);
  public void Cancel(){BgraResult?.TrySetCanceled();DeepResult?.TrySetCanceled();}
  public void Error(Exception error){BgraResult?.TrySetException(error);DeepResult?.TrySetException(error);}
 }
 RasterMotionBlurJob? requestedMotionBlur;
 // Look tools: auto exposure adapts across live frames while playing (snaps when paused) and across exported sequence frames at the
 // sequence frame duration (stills snap), so exports are deterministic. Focus aids are drawn in the live viewport only.
 readonly AutoExposureState liveExposure=new();readonly Stopwatch liveExposureClock=Stopwatch.StartNew();double liveExposureLast;AutoExposureState? exportExposure;double exportFrameSeconds;
 internal bool ExposureAdapting {get;set;}
 internal bool InteractionActive {get;set;}
 internal int FocusAid {get;set;}
 internal string? FocusAidProblem=>renderer.FocusAidProblem;
 internal double? LiveAutoExposureEv=>liveExposure.Current;
 internal void BeginExposureSequence(double frameSeconds){exportExposure=new();exportFrameSeconds=frameSeconds>0&&double.IsFinite(frameSeconds)?frameSeconds:1/30d;}
 internal void SetExposureFrameSeconds(double frameSeconds){if(frameSeconds>0&&double.IsFinite(frameSeconds))exportFrameSeconds=frameSeconds;}
 internal void EndExposureSequence()=>exportExposure=null;
 double LiveExposure(float[] grid)
 {
  var s=RenderSettings.Composition;var target=AutoExposureMath.TargetEv(AutoExposureMath.MeteredLog2(grid),s.AutoExposureCompensation);var now=liveExposureClock.Elapsed.TotalSeconds;var dt=Math.Clamp(now-liveExposureLast,0,.25);liveExposureLast=now;
  return liveExposure.Next(target,dt,s.AutoExposureSpeed,snap:!ExposureAdapting);
 }
 double ExportExposure(double target,CompositionSettings s,bool commitState=true)
  =>commitState?exportExposure?.Next(target,exportFrameSeconds,s.AutoExposureSpeed)??target
   :exportExposure?.Current is { } current?AutoExposureMath.Adapt(current,target,exportFrameSeconds,s.AutoExposureSpeed):target;
 // Traced frames: the sun from the tracer's own sky hits and the exposure metered on the resolved frame.
 LookFrame TracedLook(ReplayFrame frame,CompositionSettings s,byte[] resolved,int width,int height,bool live,bool commitState=true)
 {
  var sun=s.FlareActive?renderer.TracedSun(frame.Camera,s):null;if(commitState)LastTracedSun=sun;double? ev=null;
  if(s.AutoExposure){var target=AutoExposureMath.TargetEv(AutoExposureMath.MeteredLog2(AutoExposureMath.MeterGrid(resolved,width,height)),s.AutoExposureCompensation);ev=live?(commitState?liveExposure.Next(target,0,s.AutoExposureSpeed,snap:true):target):ExportExposure(target,s,commitState);}
  return new LookFrame(frame.TimeMs,ev,sun);
 }
 // Checks: the sun the last traced frame and the last raster export flared from (the live viewport's is the renderer's LastSun).
 internal LookSun? LastTracedSun {get;private set;}internal LookSun? LastExportSun {get;private set;}internal LookSun? LastExportWorldSun {get;private set;}internal double? LastExportExposureEv {get;private set;}
 internal string? LastLookStages=>renderer.LastLookStages;
 byte[] FinishTraced(ReplayFrame frame,CompositionSettings s,byte[] resolved,int width,int height,bool live,bool gun)
 {
  using var effects=EffectSwitches.ForFrame(frame.TimeMs);
  var pixels=FinishTracedImage(frame,s,resolved,width,height,TracedLook(frame,s,resolved,width,height,live),AgentKitStates.ScreenLayers(frame),p=>renderer.ApplyLookTraced(p,width,height,OpenTK.Graphics.OpenGL4.PixelFormat.Bgra,PixelType.UnsignedByte,frame,s,gun));
  renderer.RecordTraceComposition(pixels);return pixels;
 }
 // The CPU half of a traced frame (no GL, no shared state): safe on a worker thread.
 static byte[] FinishTracedImage(ReplayFrame frame,CompositionSettings s,byte[] resolved,int width,int height,LookFrame look,(System.Windows.Media.Color Tint,float Center,float Edge)[] screen,Func<byte[],byte[]>? shader=null)
 {
  var pixels=CompositionProcessor.ApplyBgra(resolved,width,height,s,look);AgentKitStates.ApplyScreen(pixels,width,height,screen);if(shader is not null)pixels=shader(pixels);
  return s.HasFinishEffects?CompositionProcessor.ApplyFilm(pixels,width,height,s,frame.TimeMs):pixels;
 }
 int exportSupersample=1,exportWidth,exportHeight,allocatedWidth,allocatedHeight,exportFramebuffer,exportTexture,exportDepth;bool exportTextureIsRenderbuffer;
 public event Action<Exception>? Failed;
 public int RenderCallbacks {get;private set;}
 public int WorldModels=>renderer.WorldModels;
 internal int NormalMappedWorldModels=>renderer.NormalMappedWorldModels;
 internal int LastNormalMappedModelsDrawn=>renderer.LastNormalMappedModelsDrawn;
 internal int SurfaceMaskUnit=>renderer.SurfaceMaskUnit;
 internal string GpuName=>renderer.Vendor+" / "+renderer.Renderer;
 internal IReadOnlyList<(SceneObjectPose Pose,ScreenRuntime.State State)> ScreenStatesForChecks=>renderer.ScreenStatesForChecks;internal IReadOnlyList<(SceneObjectPose Pose,ScreenRuntime.State State)> LiveScreenStatesForChecks=>renderer.LiveScreenStatesForChecks;internal int ScreenUploadsForChecks=>renderer.ScreenUploads;
 // Multisample anti-aliasing for preview and export (MVM_GPU_MSAA=0|1 disables, default 4).
 internal static int ExportSupersample=>int.TryParse(Environment.GetEnvironmentVariable("MVM_GPU_EXPORT_SSAA"),out var n)?Math.Clamp(n,1,3):2;
 internal static byte[] DownsampleBgra(byte[] big,int width,int height,int ss)=>Downsample(big,width,height,ss);
 static byte[] Downsample(byte[] big,int width,int height,int ss)
 {
  var result=new byte[width*height*4];var bw=width*ss;var n=ss*ss;var half=n/2;
  Parallel.For(0,height,y=>
  {
   var rowBase=y*width*4;var sy0=y*ss;
   for(var x=0;x<width;x++)
   {
    int b=0,g=0,r=0,a=0;var sx0=x*ss;
    for(var yy=0;yy<ss;yy++)
    {
     var row=((sy0+yy)*bw+sx0)*4;
     for(var xx=0;xx<ss;xx++,row+=4){b+=big[row];g+=big[row+1];r+=big[row+2];a+=big[row+3];}
    }
    var o=rowBase+x*4;result[o]=(byte)((b+half)/n);result[o+1]=(byte)((g+half)/n);result[o+2]=(byte)((r+half)/n);result[o+3]=(byte)((a+half)/n);
   }
  });
  return result;
 }
 internal static int MsaaSamples=>int.TryParse(Environment.GetEnvironmentVariable("MVM_GPU_MSAA"),out var n)?Math.Clamp(n,0,8):4;
 internal long LastTrianglesDrawn=>renderer.LastTrianglesDrawn;
 internal int LastShadowCasters=>renderer.LastShadowCastersDrawn;
 internal int LastWorldDrawn=>renderer.LastWorldModelsDrawn;
 internal int DrawItems=>renderer.DrawItems;
 internal double LastGpuFrameMs {get;private set;}
 internal double LastCallbackGapMs {get;private set;}
 int gpuQuery;bool gpuQueryPending;readonly Stopwatch callbackClock=Stopwatch.StartNew();double lastCallbackMs;
 internal int SourceNormalWorldModels=>renderer.SourceNormalWorldModels;
 internal SourceLighting.Light? SourceLight=>renderer.SourceLight;
 internal bool SourceSunEnabled=>renderer.SourceSunEnabled;
 internal int LastRecordedMapProps=>renderer.LastRecordedMapProps;
 internal bool SourceShadowsEnabled=>renderer.SourceShadowsEnabled;
 internal bool SourceMraEnabled=>renderer.SourceMraEnabled;
 internal bool SourceFogEnabled=>renderer.SourceFogEnabled;
 internal int LastAbilityOrbsDrawn=>renderer.LastAbilityOrbsDrawn;
 internal int LastAbilityShieldsDrawn=>renderer.LastAbilityShieldsDrawn;
 internal bool LastAbilityRealmDrawn=>renderer.LastAbilityRealmDrawn;
 internal int LastAbilityCoversDrawn=>renderer.LastAbilityCoversDrawn;
 internal AbilityPresentation? AbilitySource=>renderer.AbilitySource;
 internal bool SourceAlphaEnabled=>renderer.SourceAlphaEnabled;
 internal bool SourceIblEnabled=>renderer.SourceIblEnabled;
 internal bool SourceLightmapsEnabled=>renderer.SourceLightmapsEnabled;internal bool SourceVolumeEnabled=>renderer.SourceVolumeEnabled;internal int VolumeSamples=>renderer.VolumeSamples;internal float[]? LastActorVolumeSh=>renderer.LastActorVolumeSh;internal float[]? LastViewVolumeSh=>renderer.LastViewVolumeSh;internal int LightmappedWorldModels=>renderer.LightmappedWorldModels;internal int LastLightmappedModelsDrawn=>renderer.LastLightmappedModelsDrawn;internal int LightmapTextures=>renderer.LightmapTextures;internal (int Width,int Height) LightmapAtlasSize=>renderer.LightmapAtlasSize;
 internal bool SourceTexturesEnabled=>renderer.SourceTexturesEnabled;
 internal bool AnisoEnabled=>renderer.AnisoEnabled;
 internal int SourceTextureWorldModels=>renderer.SourceTextureWorldModels;
 internal float AnisoLevel=>renderer.AnisoLevel;
 internal int SourceAlphaWorldModels=>renderer.SourceAlphaWorldModels;
 internal int LastSourceTranslucentDrawn=>renderer.LastSourceTranslucentDrawn;
 internal int LastSourceCutoutDrawn=>renderer.LastSourceCutoutDrawn;
 internal SourceFog.Fog? Fog=>renderer.Fog;
 internal int SourceMraWorldModels=>renderer.SourceMraWorldModels;
 internal int LastMraModelsDrawn=>renderer.LastMraModelsDrawn;
 internal int LastShadowCastersDrawn=>renderer.LastShadowCastersDrawn;
 internal int LastSourceNormalModelsDrawn=>renderer.LastSourceNormalModelsDrawn;
 internal IReadOnlyDictionary<string,int> LastSourceNormalDrawsByMaterial=>renderer.LastSourceNormalDrawsByMaterial;
 internal int BlendWorldModels=>renderer.BlendWorldModels;
 internal int LastBlendWorldModelsDrawn=>renderer.LastBlendWorldModelsDrawn;
 internal int LastSecondActorModelsDrawn=>renderer.LastSecondActorModelsDrawn;
 internal bool PlayersEnabled=>renderer.PlayersEnabled;
 internal RecordedPlayers? PlayerSource=>renderer.PlayerSource;
 // Set by the Studio while idle: the next render builds one prewarmed weapon material before drawing (GL context current).
 internal bool PrewarmStepRequested {get;set;}internal bool PrewarmMaterialsPending {get;private set;}=true;
 internal int LastPlayerNativeCosmeticsDrawn=>renderer.LastPlayerNativeCosmeticsDrawn;
 internal IReadOnlyList<string> LastPlayerNativeCosmeticKeys=>renderer.LastPlayerNativeCosmeticKeys;
 internal int LastPlayerBodiesDrawn=>renderer.LastPlayerBodiesDrawn;
 internal bool SkyDomeLoaded=>renderer.SkyDomeLoaded;internal bool LastSkyDomeDrawn=>renderer.LastSkyDomeDrawn;internal int SkyDomeTriangles=>renderer.SkyDomeTriangles;internal (int Width,int Height) SkyDomeTextureSize=>renderer.SkyDomeTextureSize;internal (float R,float G,float B) SkyDomeEmission=>renderer.SkyDomeEmission;internal int LastSkyDomeBackgroundPixels=>renderer.LastSkyDomeBackgroundPixels;
 internal int LastPlayerGunsDrawn=>renderer.LastPlayerGunsDrawn;
 internal IReadOnlyList<int> LastPlayerGuids=>renderer.LastPlayerGuids;
 internal bool ShowCampaths {get;set;}=true;
 internal ViewportDisplayMode DisplayMode {get;set;}=ViewportDisplayMode.Lit;
 internal object TraceMetrics=>renderer.TraceMetrics;
 // The last completed export or preview frame (traced jobs and passes), never the banded Rendered viewport: the Render dialog calibrates
 // its estimate from it. MVM_RENDER_ESTIMATE_OFF=1 makes FrameTraceMetrics the last trace of any kind, as before.
 internal object? FrameTraceMetrics=>Environment.GetEnvironmentVariable("MVM_RENDER_ESTIMATE_OFF")=="1"?renderer.TraceMetrics:frameTraceMetrics;object? frameTraceMetrics;
 internal object TraceTextureAllocations=>renderer.TraceTextureAllocations;
 internal object TraceOutputReadbacks=>renderer.TraceOutputReadbacks;
 internal int LastCampathLinesDrawn=>renderer.LastCampathLinesDrawn;
 internal void SetLookPreview(byte[]? pixels,int width,int height){renderer.SetTracePreview(pixels,width,height);Invalidate();}
 internal int TraceMaterialCount=>renderer.TraceMaterialCount;
 internal int TracePlayerBodiesDrawn=>renderer.TracePlayerBodiesDrawn;
 internal int LastShotMuzzlesDrawn=>renderer.LastShotMuzzlesDrawn;
 internal int LastNativeVfxParts=>renderer.LastNativeVfxParts;internal int LastPovNativeVfxParts=>renderer.LastPovNativeVfxParts;internal int LastHandNativeVfxParts=>renderer.LastHandNativeVfxParts;internal int LastPovHandVfxParts=>renderer.LastPovHandVfxParts;internal IReadOnlyList<string> LastNativeVfxSources=>renderer.LastNativeVfxSources;
 internal (int Linear,int BackdropCopies,int Plain) LastSmokeDraws=>(renderer.LastSmokeLinearDraws,renderer.LastSmokeBackdropCopies,renderer.LastSmokePlainDraws);
 internal int LastShotTracersDrawn=>renderer.LastShotTracersDrawn;internal bool LastNearsightDrawn=>renderer.LastNearsightDrawn;
 internal int LastShotImpactsDrawn=>renderer.LastShotImpactsDrawn;
 internal int LastPovShotMuzzlesDrawn=>renderer.LastPovShotMuzzlesDrawn;
 internal void SetCampaths(IReadOnlyList<CameraShot> shots,string activeShotId,int selectedKeyIndex){if(renderer.SetCampaths(shots,activeShotId,selectedKeyIndex))Invalidate();}
 internal int LastSecondActorPoseIndex=>renderer.LastSecondActorPoseIndex;
 internal Point3D? LastSecondActorRoot=>renderer.LastSecondActorRoot;
 internal int LastWorldModelsDrawn=>renderer.LastWorldModelsDrawn;
 public int WorldTriangles=>renderer.WorldTriangles;
 public double LastCpuDrawSubmissionMs {get;private set;}
 internal double MaxCpuDrawSubmissionMs {get;set;}
 public double LastPoseSampleMs {get;private set;}
 internal List<double> CpuDrawSamples {get;}=[];
 internal List<double> PoseSamples {get;}=[];
 internal Stopwatch? PresentationClock {get;set;}
 internal List<(double WallMs,int Id)> PresentationDraws {get;}=[];
 public FrameworkElement RenderSurface=>gl;
 public Border DiagnosticMarker=>marker;
 public ReplayFrame? CurrentFrame=>current;
 public string? ViewmodelAssetSequence {get;private set;}
 internal bool FirstPersonOverlayEnabled=>!authoredCamera;
 internal int PresentationProbeDraws=>presentationProbeDraws;
 internal bool ProfileFreezeViewmodel=>profileFreezeViewmodel;
 internal bool ProfileHideViewmodel=>profileHideViewmodel;
 internal bool ProfileSkipWorld=>profileSkipWorld;
 internal bool ProfileGlContinuous=>profileGlContinuous;
 internal bool ProfileGpuViewmodel=>profileGpuViewmodel;
 internal GltfScene SourceScene=>scene;
 internal void EnablePresentationProbe(){presentationProbe=true;Invalidate();}
 internal Task<(byte[] Pixels,int Width,int Height)> CaptureGpuPixelsAsync()
 {
  if(requestedReadback is not null)throw new InvalidOperationException("A GPU readback is already pending.");
  requestedReadback=new(TaskCreationOptions.RunContinuationsAsynchronously);
  Invalidate();return requestedReadback.Task;
 }
 internal double ViewmodelFov=>viewmodelCamera.FieldOfView;
 internal Model3D? ViewmodelContent=>viewmodelVisual.Content;
 sealed record TraceSubframe(ReplayFrame Frame,CompositionSettings Composition,Model3D? Model,double ModelFov,int Samples);
 sealed class TraceJob(ReplayFrame frame,int width,int height,int samples,Action<int>? progress,CompositionSettings composition,Model3D? model,double modelFov,FrameDepth depth=FrameDepth.Display8,bool transparentSky=false,bool skipPreflight=false,TraceSubframe[]? subframes=null)
 {public FrameDepth Depth=>depth;public bool HasGun=>model is not null||subframes is {Length:>0}&&subframes[0].Model is not null;public bool TransparentSky=>transparentSky;public bool SkipPreflight=>skipPreflight;public TraceSubframe[]? Subframes=>subframes;
  public int SubframeIndex,SubframeSamplesDone;
  public TaskCompletionSource<DeepFrame>? DeepResult {get;}=depth==FrameDepth.Display8?null:new(TaskCreationOptions.RunContinuationsAsynchronously);
  public void Cancel(){Result.TrySetCanceled();DeepResult?.TrySetCanceled();}public void Error(Exception error){Result.TrySetException(error);DeepResult?.TrySetException(error);}
  public ReplayFrame Frame=>frame;public CompositionSettings Composition=>composition;public Model3D? Model=>model;public double ModelFov=>modelFov;public int Width=>width;public int Height=>height;public int Samples=>samples;public Action<int>? Progress=>progress;public bool Started,ValidatedOutput;public TaskCompletionSource<byte[]> Result {get;}=new(TaskCreationOptions.RunContinuationsAsynchronously);}
 TraceJob? traceJob;
 bool TracerInUse=>traceJob is not null||tracePasses is not null||viewportTrace is not null;
 // Asked every few seconds while the Studio does nothing; the deletion itself waits for a draw, which has the GL context.
 readonly Stopwatch tracerUnused=Stopwatch.StartNew();bool tracerReleaseRequested,exportTargetsReleaseRequested;internal bool TracerHeld=>renderer.TracerHeld;
 internal void GiveBackTracer(ulong? available){if(TracerInUse){tracerUnused.Restart();return;}if(renderer.TracerHeld&&TraceInitialization.GiveBack(tracerUnused.Elapsed,available))RequestTracerRelease();}
 internal void RequestTracerRelease(){tracerReleaseRequested=true;Invalidate();}
 internal void RequestExportTargetRelease(){exportTargetsReleaseRequested=true;Invalidate();}
 internal bool TraceBusy=>traceJob is not null;
 internal double TraceFocusCm=>renderer.TraceFocusCm;internal double TraceLensRadiusCm=>renderer.TraceLensRadiusCm; internal int TraceTriangles=>renderer.TraceTriangles;internal int TraceBvhNodes=>renderer.TraceBvhNodes;internal double TraceCompileMs=>renderer.TraceMetrics.CompileMs;internal double TraceBuildMs=>renderer.TraceBuildMs;
 // Offline path-traced frame (BGRA, top-down) of the world at this replay frame. World only: no viewmodel or actor yet.
 internal void CancelTrace(){if(traceJob is { } job){traceJob=null;job.Cancel();}CancelTracePasses();}
 // Rendered shading: a progressive trace of one still frame for the live viewport. It yields to any export/preview TraceJob.
 sealed class ViewportTraceState(ReplayFrame frame,CompositionSettings composition,int width,int height,int samples,Model3D? model,double modelFov)
 {public ReplayFrame Frame=>frame;public CompositionSettings Composition=>composition;public int Width=>width;public int Height=>height;public int Samples=>samples;public Model3D? Model=>model;public double ModelFov=>modelFov;public bool Started,Done,HasImage,FinalQueued;public int Shown;public readonly Stopwatch Clock=new();public double LastShownMs=-1e9;}
 ViewportTraceState? viewportTrace;bool resolveBusy;
 // Checks: the Rendered view's refreshes, split into the UI-thread part (trace read-back, sun, meter) and the worker part (the CPU look).
 internal double MaxViewportResolveUiMs {get;private set;}internal double MaxViewportResolveWorkerMs {get;private set;}internal int ViewportResolves {get;private set;}internal int ViewportResolvesOnUiThread {get;private set;}
 internal void ResetViewportResolveStats(){MaxViewportResolveUiMs=MaxViewportResolveWorkerMs=0;ViewportResolves=ViewportResolvesOnUiThread=0;}
 internal event Action<int,int,bool>? ViewportTraceProgress;internal event Action<Exception>? ViewportTraceFailed;
 internal bool ViewportTraceActive=>viewportTrace is not null;internal bool ViewportTraceDone=>viewportTrace?.Done==true;internal int ViewportTraceShown=>viewportTrace?.Shown??0;
 internal bool ViewportTraceMatches(ReplayFrame frame,CompositionSettings composition)=>viewportTrace is { } v&&v.Frame==frame&&v.Composition==composition;
 internal void StartViewportTrace(ReplayFrame frame,CompositionSettings composition,int width,int height,int samples)
 {
  if(stopped||failed)throw new InvalidOperationException("The GPU viewport is not running.");if(traceJob is not null||tracePasses is not null)return;
  if(!OutputFraming.Fits(width,height)||samples is <1 or >65536)throw new ArgumentOutOfRangeException(nameof(width));composition.Validate();
  var model=!authoredCamera&&frame.FirstPersonWeapon&&Environment.GetEnvironmentVariable("MVM_RENDER_NO_VIEWMODEL")!="1"?viewmodelVisual.Content:null;
  viewportTrace=new(frame,composition with{},width,height,samples,model,viewmodelCamera.FieldOfView);Invalidate();
 }
 internal void StopViewportTrace(bool clear=true){var had=viewportTrace is not null;viewportTrace=null;if(clear&&had){renderer.SetTracePreview(null,0,0);Invalidate();}}
 internal static bool PathTraceExports=>RenderSettings.PathTraced;
 internal static int ExportSamples=>RenderSettings.Samples;
 internal Task<byte[]> CapturePathTracedFrameAsync(ReplayFrame frame,int width,int height,int samples,Action<int>? progress=null,bool? viewmodel=null,CompositionSettings? composition=null,bool skipPreflight=false)
 {
  if(stopped||failed)throw new InvalidOperationException("Path tracing requires a live GPU preview.");
  if(!OutputFraming.Fits(width,height)||samples is <1 or >65536)throw new ArgumentOutOfRangeException(nameof(width),"Unsupported path trace settings.");
  if(traceJob is not null||tracePasses is not null)throw new InvalidOperationException("A path-traced frame is already pending.");
  return StartTraceJob(frame,width,height,samples,progress,viewmodel,composition,FrameDepth.Display8,false,skipPreflight).Result.Task;
 }
 TraceJob StartTraceJob(ReplayFrame frame,int width,int height,int samples,Action<int>? progress,bool? viewmodel,CompositionSettings? composition,FrameDepth depth,bool transparentSky,bool skipPreflight=false)
 {
  StopViewportTrace();var includeVm=viewmodel??!authoredCamera;var (model,vmFov)=SampleViewmodelForExport(frame,includeVm);if(failed)throw new InvalidOperationException("GPU replay pose sampling failed before tracing.");var settings=(composition??RenderSettings.CompositionAt(frame.TimeMs)) with{};settings.Validate();var traceModel=includeVm&&Environment.GetEnvironmentVariable("MVM_RENDER_NO_VIEWMODEL")!="1"?model:null;var job=new TraceJob(frame,width,height,samples,progress,settings,traceModel,vmFov,depth,transparentSky,skipPreflight);traceJob=job;Invalidate();return job;
 }
 // True GPU-accumulated path-traced motion blur: traces all subframes into one linear GPU accumulation buffer,
 // then runs the denoiser, resolve, readback and display grade ONCE per output frame.
 internal async Task<byte[]> CapturePathTracedMotionBlurAsync(ReplayFrame centerFrame,CompositionSettings centerComposition,IReadOnlyList<(ReplayFrame Frame,CompositionSettings Composition)> subframes,int width,int height,int samplesPerSubframe,CancellationToken cancellation,Action<int>? progress=null,bool skipPreflight=false)
 {
  if(stopped||failed)throw new InvalidOperationException("Path tracing requires a live GPU preview.");
  if(!OutputFraming.Fits(width,height)||samplesPerSubframe is <1 or >65536||subframes.Count==0)throw new ArgumentOutOfRangeException(nameof(width),"Unsupported path trace settings.");
  if(traceJob is not null||tracePasses is not null)throw new InvalidOperationException("A path-traced frame is already pending.");
  cancellation.ThrowIfCancellationRequested();
  var job=StartMotionBlurTraceJob(centerFrame,centerComposition,subframes,width,height,samplesPerSubframe,progress,FrameDepth.Display8,false,skipPreflight);
  try{return await job.Result.Task.WaitAsync(cancellation);}catch(OperationCanceledException){if(ReferenceEquals(traceJob,job))CancelTrace();throw;}
 }
 internal async Task<DeepFrame> CaptureDeepPathTracedMotionBlurAsync(ReplayFrame centerFrame,CompositionSettings centerComposition,IReadOnlyList<(ReplayFrame Frame,CompositionSettings Composition)> subframes,int width,int height,FrameDepth depth,int samplesPerSubframe,CancellationToken cancellation,Action<int>? progress=null,bool transparentSky=false,bool skipPreflight=false)
 {
  if(depth==FrameDepth.Display8)throw new ArgumentOutOfRangeException(nameof(depth));
  if(stopped||failed)throw new InvalidOperationException("Path tracing requires a live GPU preview.");
  if(!OutputFraming.Fits(width,height)||samplesPerSubframe is <1 or >65536||subframes.Count==0)throw new ArgumentOutOfRangeException(nameof(width),"Unsupported path trace settings.");
  if(traceJob is not null||tracePasses is not null)throw new InvalidOperationException("A path-traced frame is already pending.");
  cancellation.ThrowIfCancellationRequested();
  var job=StartMotionBlurTraceJob(centerFrame,centerComposition,subframes,width,height,samplesPerSubframe,progress,depth,transparentSky,skipPreflight);
  try{return await job.DeepResult!.Task.WaitAsync(cancellation);}catch(OperationCanceledException){if(ReferenceEquals(traceJob,job))CancelTrace();throw;}
 }
 TraceJob StartMotionBlurTraceJob(ReplayFrame centerFrame,CompositionSettings centerComposition,IReadOnlyList<(ReplayFrame Frame,CompositionSettings Composition)> subframes,int width,int height,int samplesPerSubframe,Action<int>? progress,FrameDepth depth,bool transparentSky,bool skipPreflight)
 {
  StopViewportTrace();
  var noVm=Environment.GetEnvironmentVariable("MVM_RENDER_NO_VIEWMODEL")=="1";
  var prepared=new TraceSubframe[subframes.Count];
  var totalSamples=0;
  for(var i=0;i<subframes.Count;i++)
  {
   var (sf,sc)=subframes[i];
   var sCopy=sc with{};sCopy.Validate();
   var includeVm=sf.FirstPersonWeapon&&!authoredCamera;
   var (model,vmFov)=SampleViewmodelForExport(sf,includeVm);
   if(failed)throw new InvalidOperationException("GPU replay pose sampling failed before tracing.");
   prepared[i]=new(sf,sCopy,includeVm&&!noVm?model:null,vmFov,samplesPerSubframe);
   totalSamples+=samplesPerSubframe;
  }
  current=centerFrame;
  var cSettings=centerComposition with{};cSettings.Validate();
  var job=new TraceJob(centerFrame,width,height,totalSamples,progress,cSettings,prepared[0].Model,prepared[0].ModelFov,depth,transparentSky,skipPreflight,prepared);
  traceJob=job;Invalidate();return job;
 }
 // Deep export frame (16-bit display or scene-linear HDR) through the same raster or path-traced export path as the 8-bit frames.
 // transparentSky applies to path tracing only (sky coverage alpha); raster deep frames are opaque.
 internal async Task<DeepFrame> CaptureDeepFrameAsync(ReplayFrame frame,int width,int height,FrameDepth depth,CancellationToken cancellation,bool? includeFirstPersonOverlay=null,Action<int>? sampleProgress=null,CompositionSettings? composition=null,bool transparentSky=false,int? samplesOverride=null,bool skipPreflight=false)
 {
  if(depth==FrameDepth.Display8)throw new ArgumentOutOfRangeException(nameof(depth),"8-bit frames use CaptureExportFrameAsync.");
  if(!profileGpuViewmodel||stopped||failed)throw new InvalidOperationException("GPU export requires a live GPU preview with MVM_PROFILE_GPU_VIEWMODEL=1.");
  if(!OutputFraming.Fits(width,height))throw new ArgumentOutOfRangeException(nameof(width),"Unsupported export dimensions.");
  cancellation.ThrowIfCancellationRequested();
  if(PathTraceExports)
  {
   var traceSamples=samplesOverride??ExportSamples;
   if(traceSamples is <1 or >65536)throw new ArgumentOutOfRangeException(nameof(width),"Unsupported path trace settings.");if(traceJob is not null||tracePasses is not null)throw new InvalidOperationException("A path-traced frame is already pending.");
   var job=StartTraceJob(frame,width,height,traceSamples,sampleProgress,includeFirstPersonOverlay??!authoredCamera,composition,depth,transparentSky,skipPreflight);
   try{return await job.DeepResult!.Task.WaitAsync(cancellation);}catch(OperationCanceledException){if(ReferenceEquals(traceJob,job))CancelTrace();throw;}
  }
  if(requestedExport is not null||requestedDeep is not null||requestedMotionBlur is not null)throw new InvalidOperationException("A GPU export frame is already pending.");
  var includeFp=includeFirstPersonOverlay??!authoredCamera;
  var (vmModel,vmFov)=SampleViewmodelForExport(frame,includeFp);if(failed)throw new InvalidOperationException("GPU replay pose sampling failed.");
  var request=new TaskCompletionSource<DeepFrame>(TaskCreationOptions.RunContinuationsAsynchronously);var ss=ExportSupersample;
  exportWidth=width*ss;exportHeight=height*ss;exportFrame=frame;exportComposition=(composition??RenderSettings.CompositionAt(frame.TimeMs)) with{};exportComposition.Validate();exportViewmodel=vmModel;exportViewmodelFov=vmFov;
  exportInspection=false;exportIncludesFirstPersonOverlay=includeFp;deepExportDepth=depth;deepSupersample=ss;requestedDeep=request;Invalidate();
  try
  {
   // The render callback already box-reduced the supersampled frame during readback.
   var f=await request.Task.WaitAsync(cancellation);
   if(f.Rgba16 is { } d){for(var i=3;i<d.Length;i+=4)d[i]=65535;return DeepFrame.Display(CompositionProcessor.ApplyFilm(d,width,height,exportComposition!,frame.TimeMs),width,height);}
   var l=f.Linear!;for(var i=3;i<l.Length;i+=4)l[i]=1;return DeepFrame.SceneLinear(l,width,height);
  }
  catch{if(ReferenceEquals(requestedDeep,request))requestedDeep=null;throw;}
 }
 internal async Task<byte[]> CaptureExportFrameAsync(ReplayFrame frame,int width,int height,CancellationToken cancellation,bool? includeFirstPersonOverlay=null,Action<int>? sampleProgress=null,CompositionSettings? composition=null,int? samplesOverride=null,bool skipPreflight=false)
 {
  if(!profileGpuViewmodel||stopped||failed)throw new InvalidOperationException("GPU viewmodel export requires a live GPU preview with MVM_PROFILE_GPU_VIEWMODEL=1.");
  if(width<OutputFraming.MinWidth||height<OutputFraming.MinHeight||!OutputFraming.Fits(width,height))throw new ArgumentOutOfRangeException(nameof(width),"Unsupported export dimensions.");
  cancellation.ThrowIfCancellationRequested();
  if(PathTraceExports){var traced=CapturePathTracedFrameAsync(frame,width,height,samplesOverride??ExportSamples,sampleProgress,includeFirstPersonOverlay??!authoredCamera,composition,skipPreflight);try{return await traced.WaitAsync(cancellation);}catch(OperationCanceledException){if(ReferenceEquals(traceJob?.Result.Task,traced))CancelTrace();throw;}}
  return await CaptureRasterFrameAsync(frame,width,height,cancellation,includeFirstPersonOverlay,composition);
 }
 // Single-callback GPU linear-light motion blur for Fast (raster) renders: renders and accumulates all subframes on the GPU,
 // then performs ONE readback and ONE film pass per output frame.
 internal async Task<byte[]> CaptureRasterMotionBlurAsync(ReplayFrame centerFrame,CompositionSettings centerComposition,IReadOnlyList<(ReplayFrame Frame,CompositionSettings Composition)> subframes,int width,int height,CancellationToken cancellation)
 {
  if(stopped||failed||!profileGpuViewmodel)throw new InvalidOperationException("A raster render requires a live GPU viewport.");
  if(requestedExport is not null||requestedDeep is not null||requestedMotionBlur is not null)throw new InvalidOperationException("A GPU export frame is already pending.");
  if(subframes.Count==0)throw new ArgumentOutOfRangeException(nameof(subframes));
  cancellation.ThrowIfCancellationRequested();
  var prepared=PrepareRasterSubframes(subframes);
  current=centerFrame;
  var ss=subframes.Count>=4&&Environment.GetEnvironmentVariable("MVM_GPU_EXPORT_SSAA") is null?1:ExportSupersample;
  var job=new RasterMotionBlurJob(prepared,width,height,ss,FrameDepth.Display8);
  requestedMotionBlur=job;Invalidate();
  var settings=centerComposition with{};settings.Validate();
  try
  {
   var pixels=await job.BgraResult!.Task.WaitAsync(cancellation);
   return settings.HasFinishEffects?CompositionProcessor.ApplyFilm(pixels,width,height,settings,centerFrame.TimeMs):pixels;
  }
  catch{if(ReferenceEquals(requestedMotionBlur,job))requestedMotionBlur=null;throw;}
 }
 internal async Task<DeepFrame> CaptureDeepRasterMotionBlurAsync(ReplayFrame centerFrame,CompositionSettings centerComposition,IReadOnlyList<(ReplayFrame Frame,CompositionSettings Composition)> subframes,int width,int height,FrameDepth depth,CancellationToken cancellation)
 {
  if(depth==FrameDepth.Display8)throw new ArgumentOutOfRangeException(nameof(depth));
  if(stopped||failed||!profileGpuViewmodel)throw new InvalidOperationException("A raster render requires a live GPU viewport.");
  if(requestedExport is not null||requestedDeep is not null||requestedMotionBlur is not null)throw new InvalidOperationException("A GPU export frame is already pending.");
  if(subframes.Count==0)throw new ArgumentOutOfRangeException(nameof(subframes));
  cancellation.ThrowIfCancellationRequested();
  var prepared=PrepareRasterSubframes(subframes);
  current=centerFrame;
  var ss=subframes.Count>=4&&Environment.GetEnvironmentVariable("MVM_GPU_EXPORT_SSAA") is null?1:ExportSupersample;
  var job=new RasterMotionBlurJob(prepared,width,height,ss,depth);
  requestedMotionBlur=job;Invalidate();
  var settings=centerComposition with{};settings.Validate();
  try
  {
   var f=await job.DeepResult!.Task.WaitAsync(cancellation);
   if(f.Rgba16 is { } d){for(var i=3;i<d.Length;i+=4)d[i]=65535;return DeepFrame.Display(settings.HasFinishEffects?CompositionProcessor.ApplyFilm(d,width,height,settings,centerFrame.TimeMs):d,width,height);}
   var l=f.Linear!;for(var i=3;i<l.Length;i+=4)l[i]=1;return DeepFrame.SceneLinear(l,width,height);
  }
  catch{if(ReferenceEquals(requestedMotionBlur,job))requestedMotionBlur=null;throw;}
 }
 RasterSubframe[] PrepareRasterSubframes(IReadOnlyList<(ReplayFrame Frame,CompositionSettings Composition)> subframes)
 {
  var list=new RasterSubframe[subframes.Count];
  for(var i=0;i<subframes.Count;i++)
  {
   var (sf,sc)=subframes[i];
   var copy=sc with{};copy.Validate();
   var includeFp=sf.FirstPersonWeapon&&!authoredCamera;
   var (vm,vmFov)=SampleViewmodelForExport(sf,includeFp);
   if(failed)throw new InvalidOperationException("GPU replay pose sampling failed.");
   list[i]=new(sf,copy,vm,vmFov,includeFp);
  }
  return list;
 }
 internal async Task<byte[]> CapturePreviewFrameAsync(ReplayFrame frame,RenderPreviewRequest request,CancellationToken cancellation,Action<int>? progress=null)
 {
  cancellation.ThrowIfCancellationRequested();
  var grade=RenderSettings.Animate(request.Composition,frame.TimeMs);// the dialog's draft is the baseline; scene keys apply at the frame's time
  if(request.Samples==0)return await CaptureRasterFrameAsync(frame,request.Width,request.Height,cancellation,frame.FirstPersonWeapon,grade);
  var task=CapturePathTracedFrameAsync(frame,request.Width,request.Height,request.Samples,progress,frame.FirstPersonWeapon,grade);
  try{return await task.WaitAsync(cancellation);}catch(OperationCanceledException){if(ReferenceEquals(traceJob?.Result.Task,task))CancelTrace();throw;}
 }
 // Sample the visible first-person layer only when the user requests a manual gun focus distance.
 internal Task<double?> PickGunFocusAsync()
 {
  var frame=current;var model=viewmodelVisual.Content;var fov=viewmodelCamera.FieldOfView;
  if(stopped||failed||frame is null||!frame.FirstPersonWeapon||model is null)return Task.FromResult<double?>(null);
  return RunOnGlForChecksAsync(renderer=>renderer.PickViewmodelFocusCm(model,fov,frame.Camera));
 }
 // Run `body` on the renderer inside the next GL callback (context current), then redraw the live scene.
 internal async Task<T> RunOnGlForChecksAsync<T>(Func<GpuWorldRenderer,T> body)
 {
  if(stopped||failed)throw new InvalidOperationException("The GL check needs a live GPU viewport.");var result=new TaskCompletionSource<T>(TaskCreationOptions.RunContinuationsAsynchronously);Action<TimeSpan>? draw=null;
  draw=delta=>{gl.Render-=draw;try{result.TrySetResult(body(renderer));}catch(Exception error){result.TrySetException(error);}finally{Invalidate();}};
  gl.Render+=draw;Invalidate();try{return await result.Task.WaitAsync(TimeSpan.FromSeconds(60));}finally{gl.Render-=draw;}
 }
 // Diagnostic-only capture on the same context as the normal viewport. No replay,
 // lens or export request is changed; the following callback redraws the live scene.
 internal async Task<byte[]> CaptureViewmodelTransparencyForChecksAsync(Model3D model,int width,int height,CancellationToken cancellation)
 {
  if(stopped||failed||TraceBusy||requestedExport is not null)throw new InvalidOperationException("The transparency check requires an idle live GPU viewport.");
  var result=new TaskCompletionSource<byte[]>(TaskCreationOptions.RunContinuationsAsynchronously);Action<TimeSpan>? draw=null;
  draw=delta=>{gl.Render-=draw;try{cancellation.ThrowIfCancellationRequested();result.TrySetResult(renderer.CaptureViewmodelTransparencyForChecks(model,width,height));}catch(Exception error){result.TrySetException(error);}finally{Invalidate();}};
  gl.Render+=draw;Invalidate();try{return await result.Task.WaitAsync(cancellation);}finally{gl.Render-=draw;}
 }
 // Checks only: the export frame's first-person layer (viewmodel, its shot effects, hand and POV effects) alone on a flat grey background
 // (0 = black, 1 = white). The world is drawn and then cleared, so every per-frame renderer state is the export's; world effects, grading
 // and screen effects are left out. Pixels that differ from the background on black or on white are the layer's coverage.
 internal Task<byte[]> CaptureFirstPersonLayerForChecksAsync(ReplayFrame frame,int width,int height,float background,CancellationToken cancellation)=>CaptureRasterFrameAsync(frame,width,height,cancellation,true,null,background);
 internal Task<byte[]> CapturePhotographicFrameAsync(ReplayFrame frame,PhotographicPlate plate,CancellationToken cancellation,CompositionSettings composition,bool? includeFirstPersonOverlay=null,PhotographicDrawState? capturedState=null)
  =>CaptureRasterFrameAsync(frame,plate.Width,plate.Height,cancellation,includeFirstPersonOverlay,composition,photographicPlate:plate,capturedState:capturedState);
 // The start screen's picture of a map: the plain look, whatever the open project uses.
 internal Task<byte[]> CaptureMapPictureAsync(ReplayFrame frame,int width,int height,CancellationToken cancellation)=>CaptureRasterFrameAsync(frame,width,height,cancellation,false,new CompositionSettings());
 async Task<byte[]> CaptureRasterFrameAsync(ReplayFrame frame,int width,int height,CancellationToken cancellation,bool? includeFirstPersonOverlay,CompositionSettings? composition,float? layerBackground=null,PhotographicPlate? photographicPlate=null,PhotographicDrawState? capturedState=null)
 {
  if(stopped||failed||!profileGpuViewmodel)throw new InvalidOperationException("A raster preview requires a live GPU viewport.");
  if(requestedExport is not null||requestedDeep is not null||requestedMotionBlur is not null)throw new InvalidOperationException("A GPU export frame is already pending.");
  cancellation.ThrowIfCancellationRequested();
  var includeFp=includeFirstPersonOverlay??!authoredCamera;
  var (vmModel,vmFov)=SampleViewmodelForExport(frame,includeFp);
  if(failed)throw new InvalidOperationException("GPU replay pose sampling failed.");
  var request=new TaskCompletionSource<byte[]>(TaskCreationOptions.RunContinuationsAsynchronously);
  var ss=ExportSupersample;requestedExport=request;exportWidth=width*ss;exportHeight=height*ss;exportSupersample=ss;exportTargetWidth=width;exportTargetHeight=height;
  exportGpuDownsample=ss==2&&layerBackground is null;
  exportFrame=frame;exportComposition=(composition??RenderSettings.CompositionAt(frame.TimeMs)) with{};exportComposition.Validate();exportViewmodel=vmModel;exportViewmodelFov=vmFov;
  exportInspection=false;exportLayer=layerBackground;exportPhotographicPlate=photographicPlate;exportPhotographicState=capturedState;exportIncludesFirstPersonOverlay=includeFp;Invalidate();
  var settings=exportComposition;
  var cpuDownsample=ss>1&&!exportGpuDownsample;
  try{var pixels=await request.Task.WaitAsync(cancellation);pixels=cpuDownsample?Downsample(pixels,width,height,ss):pixels;return settings is {HasFinishEffects:true}?CompositionProcessor.ApplyFilm(pixels,width,height,settings,frame.TimeMs):pixels;}
  catch{if(ReferenceEquals(requestedExport,request))requestedExport=null;throw;}
  finally{if(ReferenceEquals(exportPhotographicPlate,photographicPlate)){exportPhotographicPlate=null;exportPhotographicState=null;}}
 }
 // Diagnostic asset inspection only: an explicitly authored pose over a recorded
 // scene context. It must never change or masquerade as the displayed replay pose.
 internal async Task<byte[]> CaptureAuthoredViewmodelInspectionAsync(ReplayFrame context,Model3D authoredModel,double viewmodelFov,int width,int height,CancellationToken cancellation,CompositionSettings? composition=null)
 {
  if(stopped||failed||!profileGpuViewmodel||TraceBusy||requestedExport is not null||requestedMotionBlur is not null)throw new InvalidOperationException("Authored asset inspection requires an idle GPU viewport.");
  if(!authoredModel.IsFrozen||width<=0||height<=0||!double.IsFinite(viewmodelFov)||viewmodelFov<=0||viewmodelFov>=180)throw new ArgumentException("Authored inspection needs a frozen model and valid projection.");
  cancellation.ThrowIfCancellationRequested();var settings=(composition??RenderSettings.CompositionAt(context.TimeMs)) with{};settings.Validate();
  var request=new TaskCompletionSource<byte[]>(TaskCreationOptions.RunContinuationsAsynchronously);var ss=ExportSupersample;
  exportWidth=checked(width*ss);exportHeight=checked(height*ss);exportSupersample=ss;exportTargetWidth=width;exportTargetHeight=height;exportGpuDownsample=false;exportFrame=context;exportComposition=settings;exportViewmodel=authoredModel;exportViewmodelFov=viewmodelFov;exportIncludesFirstPersonOverlay=true;exportInspection=true;exportLayer=null;requestedExport=request;Invalidate();
  try{var pixels=await request.Task.WaitAsync(cancellation);return ss>1?Downsample(pixels,width,height,ss):pixels;}
  finally{if(ReferenceEquals(requestedExport,request))requestedExport=null;exportInspection=false;}
 }

 void EnsureExportFramebuffer(int width,int height)
 {
  if(exportFramebuffer!=0&&allocatedWidth==width&&allocatedHeight==height)return;
  DeleteExportFramebuffer();
  var samples=0;// exports use deterministic supersampling (MSAA resolve was not bit-exact)
  if(samples>0)
  {
   // Multisampled colour/depth; ReadbackBgra resolves through a blit before reading.
   exportTexture=GL.GenRenderbuffer();GL.BindRenderbuffer(RenderbufferTarget.Renderbuffer,exportTexture);GL.RenderbufferStorageMultisample(RenderbufferTarget.Renderbuffer,samples,RenderbufferStorage.Rgba8,width,height);
   exportDepth=GL.GenRenderbuffer();GL.BindRenderbuffer(RenderbufferTarget.Renderbuffer,exportDepth);GL.RenderbufferStorageMultisample(RenderbufferTarget.Renderbuffer,samples,RenderbufferStorage.DepthComponent24,width,height);
   exportFramebuffer=GL.GenFramebuffer();GL.BindFramebuffer(FramebufferTarget.Framebuffer,exportFramebuffer);
   GL.FramebufferRenderbuffer(FramebufferTarget.Framebuffer,FramebufferAttachment.ColorAttachment0,RenderbufferTarget.Renderbuffer,exportTexture);exportTextureIsRenderbuffer=true;
  }
  else
  {
  exportTexture=GL.GenTexture();GL.BindTexture(TextureTarget.Texture2D,exportTexture);
  GL.TexImage2D(TextureTarget.Texture2D,0,PixelInternalFormat.Rgba8,width,height,0,OpenTK.Graphics.OpenGL4.PixelFormat.Rgba,PixelType.UnsignedByte,IntPtr.Zero);
  GL.TexParameter(TextureTarget.Texture2D,TextureParameterName.TextureMinFilter,(int)TextureMinFilter.Linear);
  GL.TexParameter(TextureTarget.Texture2D,TextureParameterName.TextureMagFilter,(int)TextureMagFilter.Linear);
  exportDepth=GL.GenRenderbuffer();GL.BindRenderbuffer(RenderbufferTarget.Renderbuffer,exportDepth);
  GL.RenderbufferStorage(RenderbufferTarget.Renderbuffer,RenderbufferStorage.DepthComponent24,width,height);
  exportFramebuffer=GL.GenFramebuffer();GL.BindFramebuffer(FramebufferTarget.Framebuffer,exportFramebuffer);
  GL.FramebufferTexture2D(FramebufferTarget.Framebuffer,FramebufferAttachment.ColorAttachment0,TextureTarget.Texture2D,exportTexture,0);exportTextureIsRenderbuffer=false;
  }
  GL.FramebufferRenderbuffer(FramebufferTarget.Framebuffer,FramebufferAttachment.DepthAttachment,RenderbufferTarget.Renderbuffer,exportDepth);
  GL.DrawBuffer(DrawBufferMode.ColorAttachment0);
  if(GL.CheckFramebufferStatus(FramebufferTarget.Framebuffer)!=FramebufferErrorCode.FramebufferComplete)throw new InvalidOperationException("Offscreen GL framebuffer is incomplete.");
  allocatedWidth=width;allocatedHeight=height;
 }
 // Deep raster target: RGBA16 (16-bit display) or RGBA16F (scene-linear), single-sample, with its own depth buffer.
 void EnsureDeepFramebuffer(int width,int height,FrameDepth depth)
 {
  if(deepFramebuffer!=0&&deepWidth==width&&deepHeight==height&&deepFormat==depth)return;
  DeleteDeepFramebuffer();
  var linear=depth==FrameDepth.SceneLinear;deepTexture=GL.GenTexture();GL.BindTexture(TextureTarget.Texture2D,deepTexture);
  GL.TexImage2D(TextureTarget.Texture2D,0,linear?PixelInternalFormat.Rgba16f:PixelInternalFormat.Rgba16,width,height,0,OpenTK.Graphics.OpenGL4.PixelFormat.Rgba,linear?PixelType.Float:PixelType.UnsignedShort,IntPtr.Zero);
  GL.TexParameter(TextureTarget.Texture2D,TextureParameterName.TextureMinFilter,(int)TextureMinFilter.Nearest);GL.TexParameter(TextureTarget.Texture2D,TextureParameterName.TextureMagFilter,(int)TextureMagFilter.Nearest);
  deepDepth=GL.GenRenderbuffer();GL.BindRenderbuffer(RenderbufferTarget.Renderbuffer,deepDepth);GL.RenderbufferStorage(RenderbufferTarget.Renderbuffer,RenderbufferStorage.DepthComponent24,width,height);
  deepFramebuffer=GL.GenFramebuffer();GL.BindFramebuffer(FramebufferTarget.Framebuffer,deepFramebuffer);GL.FramebufferTexture2D(FramebufferTarget.Framebuffer,FramebufferAttachment.ColorAttachment0,TextureTarget.Texture2D,deepTexture,0);
  GL.FramebufferRenderbuffer(FramebufferTarget.Framebuffer,FramebufferAttachment.DepthAttachment,RenderbufferTarget.Renderbuffer,deepDepth);GL.DrawBuffer(DrawBufferMode.ColorAttachment0);
  if(GL.CheckFramebufferStatus(FramebufferTarget.Framebuffer)!=FramebufferErrorCode.FramebufferComplete)throw new InvalidOperationException("Deep offscreen GL framebuffer is incomplete.");
  deepWidth=width;deepHeight=height;deepFormat=depth;
 }
 void DeleteDeepFramebuffer()
 {
  if(deepFramebuffer!=0)GL.DeleteFramebuffer(deepFramebuffer);
  if(deepDepth!=0)GL.DeleteRenderbuffer(deepDepth);
  if(deepTexture!=0)GL.DeleteTexture(deepTexture);
  deepFramebuffer=deepDepth=deepTexture=deepWidth=deepHeight=0;
 }
 void DeleteExportFramebuffer()
 {
  if(exportFramebuffer!=0)GL.DeleteFramebuffer(exportFramebuffer);
  if(exportDepth!=0)GL.DeleteRenderbuffer(exportDepth);
  if(exportTexture!=0){if(exportTextureIsRenderbuffer)GL.DeleteRenderbuffer(exportTexture);else GL.DeleteTexture(exportTexture);}
  exportFramebuffer=exportDepth=exportTexture=allocatedWidth=allocatedHeight=0;
 }
 void ReleaseExportTargetsOnGl()
 {
  DeleteExportFramebuffer();
  DeleteDeepFramebuffer();
  DeletePassFramebuffer();
  renderer.ReleaseExportTargets();
 }

 public GpuReplayViewport(GltfScene source,bool authoredCamera=false)
 {
  scene=source;this.authoredCamera=authoredCamera;renderer=new(source,
   Environment.GetEnvironmentVariable("MVM_SOURCE_ACTOR_968")=="1"&&ReplayPacks.Active.BuiltIn?RecordedSecondActor.LoadBundled():null);
  Background=new SolidColorBrush(Color.FromRgb(191,203,208));
  RowDefinitions.Add(new(){Height=new GridLength(72)});RowDefinitions.Add(new(){Height=new GridLength(1,GridUnitType.Star)});RowDefinitions.Add(new(){Height=new GridLength(32)});
  var heading=new Border{Background=new SolidColorBrush(Color.FromRgb(28,27,25)),Padding=new Thickness(12,7,12,5)};
  heading.Child=new StackPanel{Children={new TextBlock{Text=authoredCamera?"AUTHORED CAMERA OVER OWNED REPLAY - SOURCE-GATED TAKE":source.ReplayReconstruction is null?"RECORDED REPLAY POV - SOURCE-GATED COMPACT + BASEPISTOL + AK WINDOWS":"RECONSTRUCTED ANIMATION PREVIEW - APPROXIMATE POSES / 46.927-80.987",Foreground=new SolidColorBrush(Color.FromRgb(210,164,83)),FontSize=12},new TextBlock{Text=source.ScopeNote,Foreground=new SolidColorBrush(Color.FromRgb(210,164,83)),FontSize=11,TextWrapping=TextWrapping.Wrap,MaxHeight=43}}};
  Children.Add(heading);
  var surface=new Grid{Background=Background};SetRow(surface,1);Children.Add(surface);surface.Children.Add(gl);
  var vm=new Viewport3D{Camera=viewmodelCamera,IsHitTestVisible=false,Visibility=authoredCamera||profileHideViewmodel||profileGpuViewmodel?Visibility.Collapsed:Visibility.Visible};var light=new Model3DGroup();light.Children.Add(new AmbientLight(Color.FromRgb(90,90,90)));light.Children.Add(new DirectionalLight(Color.FromRgb(190,190,190),new(1,0,0)));vm.Children.Add(new ModelVisual3D{Content=light});vm.Children.Add(viewmodelVisual);surface.Children.Add(vm);vmView=vm;
  var footer=new Border{Background=new SolidColorBrush(Color.FromRgb(28,27,25)),Child=readout};SetRow(footer,2);Children.Add(footer);
  var markerLayer=new Grid{IsHitTestVisible=false};markerLayer.Children.Add(marker);Children.Add(markerLayer);
  gl.Render+=OnRender;ScreenMedia.FrameDecoded+=OnScreenDecoded;
  gl.Start(new GLWpfControlSettings{MajorVersion=4,MinorVersion=Environment.GetEnvironmentVariable("MVM_GL_41")=="1"?1:6,RenderContinuously=profileGlContinuous,Samples=MsaaSamples>1?MsaaSamples:0});
  gl.SizeChanged+=(sender,args)=>Invalidate();
  IsVisibleChanged+=(sender,args)=>{if(IsVisible)Invalidate();};
  Unloaded+=(sender,args)=>{if(stopped&&!glDisposed)DisposeGlResources();};
 }

 public void EnablePresentationMarker(){marker.Background=new SolidColorBrush(Color.FromRgb(0,80,160));marker.Visibility=Visibility.Visible;}
 (Model3D? Model,double Fov) SampleViewmodelForExport(ReplayFrame frame,bool includeFirstPerson)
 {
  if(stopped||failed)return(null,viewmodelCamera.FieldOfView);
  try
  {
   current=frame;
   var fov=!profileFreezeViewmodel||viewmodelVisual.Content is null?GeneralPovWeapon.ViewmodelFov(frame):viewmodelCamera.FieldOfView;
   viewmodelCamera.FieldOfView=fov;
   if(!includeFirstPerson||authoredCamera||!frame.FirstPersonWeapon){ViewmodelAssetSequence=null;return(null,fov);}
   if(profileFreezeViewmodel&&viewmodelVisual.Content is { } frozen)return(frozen,fov);
   Model3D? content;
   var firing=scene.ReplayAnimation?.IsFiring(frame.TimeMs)??false;
   if(frame.AnimationRule==GeneralPovWeapon.Rule){content=GeneralPovWeapon.Sample(frame,scene);ViewmodelAssetSequence=GeneralPovWeapon.SequenceName(frame);}
   else if(!frame.Reconstructed&&frame.Equipment.StartsWith("AK",StringComparison.Ordinal)&&scene.ReplayAk is not null){content=scene.ReplayAk.Sample(frame.TimeMs);ViewmodelAssetSequence=scene.ReplayAk.SequenceName(frame.TimeMs);}
   else if(!frame.Reconstructed&&frame.Equipment.StartsWith("BasePistol",StringComparison.Ordinal)&&scene.ReplayBasePistol is not null){content=scene.ReplayBasePistol.Sample(frame.TimeMs);ViewmodelAssetSequence=scene.ReplayBasePistol.SequenceName(frame.TimeMs);}
   else if(frame.Reconstructed&&scene.ReplayReconstruction is not null&&scene.ReplayAnimation is not null){content=scene.ReplayReconstruction.Sample(frame,scene.ReplayAnimation,scene.ReplayAdditive!);ViewmodelAssetSequence=scene.ReplayReconstruction.SequenceName(frame);}
   else if(scene.ReplayAnimation is null){content=null;ViewmodelAssetSequence=null;}
   else{content=firing?scene.ReplayAnimation.Sample(frame.TimeMs):scene.ReplayAdditive!.Sample(frame.TimeMs);ViewmodelAssetSequence=firing?scene.ReplayAnimation.SequenceName(frame.TimeMs):scene.ReplayAdditive!.SequenceName(frame.TimeMs);}
   if(frame.Feel is not null)content=PovFeelModels.For(frame,content);
   viewmodelVisual.Content=content;
   return(content,fov);
  }
  // Report a bad authored cosmetic to the export that requested it. The GL surface is still usable.
  catch(InvalidDataException)when(frame.AuthoredCosmeticKey is not null){throw;}
  catch(Exception error){Fail(error);return(null,viewmodelCamera.FieldOfView);}
 }
 public void SetReplayFrame(ReplayFrame frame)
 {
  using var effects=EffectSwitches.ForFrame(frame.TimeMs);
  if(stopped||failed)return;
  try
  {
   current=frame;if(!profileFreezeViewmodel||viewmodelVisual.Content is null)viewmodelCamera.FieldOfView=GeneralPovWeapon.ViewmodelFov(frame);
   var poseClock=Stopwatch.StartNew();
   if(authoredCamera||!frame.FirstPersonWeapon){viewmodelVisual.Content=null;ViewmodelAssetSequence=null;}
   else if(!profileFreezeViewmodel||viewmodelVisual.Content is null)
   {
    var firing=scene.ReplayAnimation?.IsFiring(frame.TimeMs)??false;
    if(frame.AnimationRule==GeneralPovWeapon.Rule)
    {
     try{viewmodelVisual.Content=GeneralPovWeapon.Sample(frame,scene);ViewmodelAssetSequence=GeneralPovWeapon.SequenceName(frame);}
     catch(InvalidDataException error)when(frame.AuthoredCosmeticKey is not null)
     {
      viewmodelVisual.Content=null;
      ViewmodelAssetSequence=null;
      System.Diagnostics.Trace.WriteLine($"Unable to pose {frame.AuthoredCosmeticKey} at {frame.TimeMs} ms: {error.Message}");
     }
    }
    else if(!frame.Reconstructed&&frame.Equipment.StartsWith("AK",StringComparison.Ordinal)&&scene.ReplayAk is not null)
    {viewmodelVisual.Content=scene.ReplayAk.Sample(frame.TimeMs);ViewmodelAssetSequence=scene.ReplayAk.SequenceName(frame.TimeMs);}
    else if(!frame.Reconstructed&&frame.Equipment.StartsWith("BasePistol",StringComparison.Ordinal)&&scene.ReplayBasePistol is not null)
    {viewmodelVisual.Content=scene.ReplayBasePistol.Sample(frame.TimeMs);ViewmodelAssetSequence=scene.ReplayBasePistol.SequenceName(frame.TimeMs);}
    else if(frame.Reconstructed&&scene.ReplayReconstruction is not null&&scene.ReplayAnimation is not null)
    {viewmodelVisual.Content=scene.ReplayReconstruction.Sample(frame,scene.ReplayAnimation,scene.ReplayAdditive!);ViewmodelAssetSequence=scene.ReplayReconstruction.SequenceName(frame);}
    else if(scene.ReplayAnimation is null){viewmodelVisual.Content=null;ViewmodelAssetSequence=null;}// match-only world: no owned clip layers
    else{viewmodelVisual.Content=firing?scene.ReplayAnimation.Sample(frame.TimeMs):scene.ReplayAdditive!.Sample(frame.TimeMs);ViewmodelAssetSequence=firing?scene.ReplayAnimation.SequenceName(frame.TimeMs):scene.ReplayAdditive!.SequenceName(frame.TimeMs);}
    // POV feel: the authored viewmodel transform rides on the drawn model for raster, traced and effect paths alike (null feel = native).
    if(frame.Feel is not null)viewmodelVisual.Content=PovFeelModels.For(frame,viewmodelVisual.Content);
   }
   poseClock.Stop();LastPoseSampleMs=poseClock.Elapsed.TotalMilliseconds;if(presentationProbe)PoseSamples.Add(LastPoseSampleMs);
   readout.Text=(frame.Reconstructed?FormattableString.Invariant($"RECONSTRUCTED {frame.TimeMs/1000d:0.000}s | {frame.Equipment} {frame.Magazine}/{frame.Reserve} | {frame.AnimationRule} ({frame.AnimationConfidence}) | inferred phase"):
    FormattableString.Invariant($"{(authoredCamera?"Authored camera over replay":"Replay")} {frame.TimeMs/1000d:0.000}s | {frame.Equipment} {frame.Magazine}/{frame.Reserve} | Bolt {(frame.BoltPresent?"present":"absent")} | {frame.MotionEvidence} | pose phase inferred"))+
    (Environment.GetEnvironmentVariable("MVM_SOURCE_ACTOR_968")=="1"&&ReplayPacks.Active.BuiltIn&&frame.TimeMs is >=RecordedSecondActor.StartMs and <=RecordedSecondActor.EndMs?
     " | actor 968 source root / inferred Core RunN or idle pose / facing from source view yaw / material approximate":"");
   if(marker.Visibility==Visibility.Visible){markerId++;marker.Background=new SolidColorBrush(Color.FromRgb((byte)(markerId%250+1),80,160));}
   Invalidate();
  }
  catch(Exception error){Fail(error);}
 }
 public void Invalidate(){if(!stopped&&!failed)gl.InvalidateVisual();}
 // The view draws only when something changed, so the last blurred picture of a movement is drawn once more, sharp.
 System.Windows.Threading.DispatcherTimer? sharpen;
 void SharpenWhenStill()
 {
  if(sharpen is null){sharpen=new(System.Windows.Threading.DispatcherPriority.Background,Dispatcher){Interval=TimeSpan.FromMilliseconds(90)};sharpen.Tick+=(_,_)=>{sharpen.Stop();Invalidate();};}
  sharpen.Stop();sharpen.Start();
 }
 // A screen prop's background preview decode finished: show the new frame.
 void OnScreenDecoded()=>Dispatcher.BeginInvoke(new Action(Invalidate),System.Windows.Threading.DispatcherPriority.Background);
  // A free-camera edit changes only the view over the same recorded frame; keep sampled world/weapon state intact.
  internal void SetCameraPose(CameraPose pose){if(stopped||failed||current is null)return;current=current with{Camera=pose};Invalidate();}
 void OnRender(TimeSpan delta)
 {
  var currentContext=wglGetCurrentContext();
  if(currentContext!=0){glContext=currentContext;glDc=wglGetCurrentDC();}
  if(stopped||failed||current is null||externalRenderPaused)return;
  try
  {
   if(renderer.WorldModels==0)renderer.Initialize();
   if(PrewarmStepRequested&&!InteractionActive){PrewarmStepRequested=false;PrewarmMaterialsPending=renderer.PrewarmPlayerMaterials(1);}
    using var captureQuality=renderer.UseAtmosphereInteraction(false);
    if(viewportTrace is null&&traceJob is null&&tracePasses is null)renderer.CancelTraceChunks();
   if(TracerInUse)tracerUnused.Restart();else if(tracerReleaseRequested)renderer.ReleaseTracer();
   tracerReleaseRequested=false;
   ReleaseAbandonedTracePasses();
   if(exportTargetsReleaseRequested&&requestedExport is null&&requestedDeep is null&&requestedMotionBlur is null&&requestedPasses is null)
   {
    exportTargetsReleaseRequested=false;
    ReleaseExportTargetsOnGl();
   }
   var nowMs=callbackClock.Elapsed.TotalMilliseconds;LastCallbackGapMs=nowMs-lastCallbackMs;lastCallbackMs=nowMs;
   if(gpuQuery==0)gpuQuery=GL.GenQuery();
   if(gpuQueryPending){GL.GetQueryObject(gpuQuery,GetQueryObjectParam.QueryResultAvailable,out int ready);if(ready!=0){GL.GetQueryObject(gpuQuery,GetQueryObjectParam.QueryResult,out long ns);LastGpuFrameMs=ns/1e6;gpuQueryPending=false;}}
   var timing=!gpuQueryPending;if(timing)GL.BeginQuery(QueryTarget.TimeElapsed,gpuQuery);
   drawClock.Restart();var width=Math.Max(1,(int)gl.ActualWidth);var height=Math.Max(1,(int)gl.ActualHeight);
   // An offline render owns the GPU until completion. Reuse the last gameplay surface instead of redrawing
   // the entire map, players and shaders before every path-tracing sample batch.
   // A readback (thumbnail, screenshot) captures what the viewport shows, including the traced image.
   var tracedView=traceJob is null&&tracePasses is null&&DisplayMode==ViewportDisplayMode.Rendered&&viewportTrace is {HasImage:true}&&!presentationProbe;
     var waitingFirstTrace=DisplayMode==ViewportDisplayMode.Rendered&&viewportTrace is {Started:true,HasImage:false}&&retainedRasterWidth==width&&retainedRasterHeight==height;
    var offlineExport=traceJob is not null||tracePasses is not null||requestedMotionBlur is not null||requestedExport is not null||requestedDeep is not null;
    var drawLive=(!offlineExport&&!waitingFirstTrace||requestedReadback is not null||presentationProbe)&&!tracedView;
   if(tracedView){GL.Viewport(0,0,width,height);GL.ClearColor(0,0,0,1);GL.Clear(ClearBufferMask.ColorBufferBit|ClearBufferMask.DepthBufferBit);renderer.DrawTracePreview(width,height);if(viewportTrace is { } traced&&traced.Composition.PreviewEnabled)renderer.ApplyLookTraced(width,height,traced.Frame,traced.Composition,traced.Model is not null);if(FocusAid>0&&viewportTrace is { } shown)renderer.DrawFocusAid(width,height,FocusAid,shown.Frame.Camera,shown.Composition,true,RenderSettings.ExportWidth);}
   if(drawLive)
   {
    using var effects=EffectSwitches.ForFrame(current.TimeMs);
     using var liveQuality=renderer.UseAtmosphereInteraction(InteractionActive);using var liveScreens=renderer.UseLiveScreens();
    using var display=renderer.UseViewportDisplayMode(DisplayMode==ViewportDisplayMode.Rendered?ViewportDisplayMode.Lit:DisplayMode);
    if(profileSkipWorld){GL.Viewport(0,0,width,height);GL.ClearColor(191f/255,203f/255,208f/255,1);GL.Clear(ClearBufferMask.ColorBufferBit|ClearBufferMask.DepthBufferBit);}
    else renderer.Draw(current,width,height);FreecamMeasure.Lap("rain-end");
    renderer.DrawShotEffects(current);renderer.DrawNativeVfx(current);FreecamMeasure.Lap("shot-and-native-vfx");
    // The sun probe and the focus-aid depth read the world depth here: the viewmodel below clears depth for the gun.
    var lookShown=DisplayMode is ViewportDisplayMode.Lit or ViewportDisplayMode.Rendered;var previewShown=false;var look=RenderSettings.CompositionAt(current.TimeMs);
     var shaderShown=lookShown&&look.PreviewEnabled&&!profileSkipWorld;if(shaderShown)renderer.ApplyLookWorld(width,height,current);
     if(lookShown)renderer.ApplyRasterLens(width,height,current.Camera,look,current.TimeMs);
     renderer.ApplyLiveMotionBlur(width,height,current,lookShown&&look.PreviewEnabled&&!profileSkipWorld?look.LiveMotionBlur:0,nowMs);if(renderer.LastLiveMotionBlur)SharpenWhenStill();
     if(lookShown&&!authoredCamera)renderer.ApplyNearsight(current,width,height);
     var liveSun=lookShown&&look.PreviewEnabled?(InteractionActive?renderer.ProbeWorldSunInteractive(current.Camera,look,width,height):renderer.ProbeWorldSun(current.Camera,look,width,height)):null;if(lookShown)renderer.CaptureFocusDepth(width,height,FocusAid,look);
     var gunDrawn=profileGpuViewmodel&&!authoredCamera&&current.FirstPersonWeapon&&renderer.DrawViewmodel(viewmodelVisual.Content,viewmodelCamera.FieldOfView,width,height,current.Camera);
      if(gunDrawn)liveSun=InteractionActive?renderer.SunPastViewmodelInteractive(liveSun,width,height):renderer.SunPastViewmodel(liveSun,width,height);
    if(profileGpuViewmodel&&!authoredCamera&&current.FirstPersonWeapon)renderer.DrawPovShotEffects(current,viewmodelCamera.FieldOfView,width,height,viewmodelVisual.Content);
    if(profileGpuViewmodel&&!authoredCamera&&current.FirstPersonWeapon)renderer.DrawPovHandVfx(current,viewmodelCamera.FieldOfView,width,height,viewmodelVisual.Content);
    if(!authoredCamera)renderer.DrawPovNativeVfx(current,width,height);renderer.ReleaseUploadedVfxCpuPixels();FreecamMeasure.Lap("lens-viewmodel-pov");
     if(gunDrawn&&lookShown&&look.PreviewEnabled&&look.DepthOfField)renderer.ApplyRasterViewmodelLens(width,height,current.Camera,look);
      if(gunDrawn&&lookShown)renderer.CaptureViewmodelFocusDepth(width,height,FocusAid,look);
    if(lookShown){if(look.PreviewEnabled)renderer.ApplyComposition(width,height,look,new LookFrame(current.TimeMs,null,liveSun),null,LiveExposure);if(DisplayMode==ViewportDisplayMode.Lit)previewShown=renderer.DrawTracePreview(width,height);}
    renderer.DrawScreenEffects(current,width,height);if(shaderShown&&!previewShown)renderer.ApplyLookFinal(width,height,current,gunDrawn);FreecamMeasure.Lap("composition-screen");
    // Rain on the lens is a Scene effect: it shows with the Look preview off too; grain stays last.
    if(lookShown&&!previewShown)renderer.ApplyRainLens(width,height,look,current.TimeMs);
    if(lookShown&&!previewShown&&look.PreviewEnabled)renderer.ApplyFilmGrain(width,height,look,current.TimeMs);
    if(lookShown&&FocusAid>0)renderer.DrawFocusAid(width,height,FocusAid,current.Camera,look,false,RenderSettings.ExportWidth);
    if(authoredCamera&&ShowCampaths)renderer.DrawCampaths(current,width,height);
     retainedRasterWidth=width;retainedRasterHeight=height;
   }
   if(timing){GL.EndQuery(QueryTarget.TimeElapsed);gpuQueryPending=true;}
   if(requestedReadback is { } pending){requestedReadback=null;pending.TrySetResult((renderer.ReadbackBgra(width,height),width,height));}
   if(requestedExport is { } export)
   {
    requestedExport=null;GL.GetInteger(GetPName.FramebufferBinding,out var priorFramebuffer);
    try
    {
     EnsureExportFramebuffer(exportWidth,exportHeight);
     GL.BindFramebuffer(FramebufferTarget.Framebuffer,exportFramebuffer);
     var frame=exportFrame??throw new InvalidOperationException("Export frame snapshot is missing.");
     // The captured project state goes first: the frame effects are sampled from it.
     using var capturedState=exportPhotographicState?.Enter();using var effects=EffectSwitches.ForFrame(frame.TimeMs);
     using var photographic=exportPhotographicPlate is { } plate?renderer.UsePhotographicPlate(plate.Rgba,plate.Width,plate.Height):null;
     renderer.Draw(frame,exportWidth,exportHeight,exportComposition);
     if(exportLayer is { } layer){var prior=new float[4];GL.GetFloat(GetPName.ColorClearValue,prior);GL.ClearColor(layer,layer,layer,1);GL.Clear(ClearBufferMask.ColorBufferBit);GL.ClearColor(prior[0],prior[1],prior[2],prior[3]);}
     else{renderer.DrawShotEffects(frame);renderer.DrawNativeVfx(frame);renderer.ApplyLookWorld(exportWidth,exportHeight,frame,exportSupersample);}
     var exportSettings=exportComposition??RenderSettings.Composition;if(exportLayer is null){renderer.ApplyRasterLens(exportWidth,exportHeight,frame.Camera,exportSettings,frame.TimeMs,forExport:true);renderer.ApplyNearsight(frame,exportWidth,exportHeight);}
     var exportSun=renderer.ProbeWorldSun(frame.Camera,exportSettings,exportWidth,exportHeight);LastExportWorldSun=exportSun;// world depth, before the viewmodel clears it
     var exportGunDrawn=exportIncludesFirstPersonOverlay&&(frame.FirstPersonWeapon||exportInspection)&&renderer.DrawViewmodel(exportViewmodel,exportViewmodelFov,exportWidth,exportHeight,frame.Camera);if(exportGunDrawn)exportSun=renderer.SunPastViewmodel(exportSun,exportWidth,exportHeight);
     LastExportSun=exportSun;
     if(exportIncludesFirstPersonOverlay&&frame.FirstPersonWeapon&&!exportInspection)renderer.DrawPovShotEffects(frame,exportViewmodelFov,exportWidth,exportHeight,exportViewmodel);
     if(exportIncludesFirstPersonOverlay&&frame.FirstPersonWeapon&&!exportInspection)renderer.DrawPovHandVfx(frame,exportViewmodelFov,exportWidth,exportHeight,exportViewmodel);
     if(exportIncludesFirstPersonOverlay&&!exportInspection)renderer.DrawPovNativeVfx(frame,exportWidth,exportHeight);
     renderer.ReleaseUploadedVfxCpuPixels();
     if(exportLayer is null&&exportGunDrawn)renderer.ApplyRasterViewmodelLens(exportWidth,exportHeight,frame.Camera,exportSettings,forExport:true);
     if(exportLayer is null){renderer.ApplyComposition(exportWidth,exportHeight,exportSettings,new LookFrame(frame.TimeMs,null,exportSun),null,grid=>ExportExposure(AutoExposureMath.TargetEv(AutoExposureMath.MeteredLog2(grid),exportSettings.AutoExposureCompensation),exportSettings),exportSupersample);LastExportExposureEv=exportSettings.AutoExposure?renderer.LastAutoExposureEv:null;renderer.DrawScreenEffects(frame,exportWidth,exportHeight);renderer.ApplyLookFinal(exportWidth,exportHeight,frame,exportGunDrawn,exportSupersample);}
     GL.ReadBuffer(ReadBufferMode.ColorAttachment0);
     export.TrySetResult(exportGpuDownsample?renderer.BlitDownsampleBgra(exportFramebuffer,exportWidth,exportHeight,exportTargetWidth,exportTargetHeight):renderer.ReadbackBgra(exportWidth,exportHeight));
    }
    catch(Exception error){export.TrySetException(error);throw;}
    finally{GL.BindFramebuffer(FramebufferTarget.Framebuffer,priorFramebuffer);GL.Viewport(0,0,width,height);}
   }
   if(requestedMotionBlur is { } mbJob)
   {
    requestedMotionBlur=null;GL.GetInteger(GetPName.FramebufferBinding,out var priorFramebuffer);
    var linear=mbJob.Depth==FrameDepth.SceneLinear;var isDeep=mbJob.Depth!=FrameDepth.Display8;
    var rw=mbJob.Width*mbJob.Supersample;var rh=mbJob.Height*mbJob.Supersample;
    try
    {
     renderer.BeginRasterMotionBlur(mbJob.Width,mbJob.Height,mbJob.Depth);
     if(isDeep)EnsureDeepFramebuffer(rw,rh,mbJob.Depth);else EnsureExportFramebuffer(rw,rh);
     var srcFbo=isDeep?deepFramebuffer:exportFramebuffer;
     for(var s=0;s<mbJob.Subframes.Count;s++)
     {
      var sf=mbJob.Subframes[s];using var effects=EffectSwitches.ForFrame(sf.Frame.TimeMs);
      GL.BindFramebuffer(FramebufferTarget.Framebuffer,srcFbo);
      renderer.HdrOutput=linear;renderer.DeepDisplayOutput=mbJob.Depth==FrameDepth.Display16;
      renderer.Draw(sf.Frame,rw,rh,sf.Composition);
      renderer.DrawShotEffects(sf.Frame);renderer.DrawNativeVfx(sf.Frame);renderer.ApplyLookWorld(rw,rh,sf.Frame,mbJob.Supersample,linear);
      renderer.ApplyRasterLens(rw,rh,sf.Frame.Camera,sf.Composition,sf.Frame.TimeMs,forExport:true,depth:mbJob.Depth);renderer.ApplyNearsight(sf.Frame,rw,rh);
      var sun=linear?null:renderer.ProbeWorldSun(sf.Frame.Camera,sf.Composition,rw,rh);LastExportWorldSun=sun;
      var gunDrawn=sf.IncludeFirstPerson&&sf.Frame.FirstPersonWeapon&&renderer.DrawViewmodel(sf.Viewmodel,sf.ViewmodelFov,rw,rh,sf.Frame.Camera);
      if(gunDrawn&&!linear)sun=renderer.SunPastViewmodel(sun,rw,rh);LastExportSun=sun;
      if(sf.IncludeFirstPerson&&sf.Frame.FirstPersonWeapon){renderer.DrawPovShotEffects(sf.Frame,sf.ViewmodelFov,rw,rh,sf.Viewmodel);renderer.DrawPovHandVfx(sf.Frame,sf.ViewmodelFov,rw,rh,sf.Viewmodel);}
      if(sf.IncludeFirstPerson)renderer.DrawPovNativeVfx(sf.Frame,rw,rh);
      renderer.ReleaseUploadedVfxCpuPixels();
      if(gunDrawn)renderer.ApplyRasterViewmodelLens(rw,rh,sf.Frame.Camera,sf.Composition,forExport:true,depth:mbJob.Depth);
      if(!linear){renderer.ApplyComposition(rw,rh,sf.Composition,new LookFrame(sf.Frame.TimeMs,null,sun),null,grid=>ExportExposure(AutoExposureMath.TargetEv(AutoExposureMath.MeteredLog2(grid),sf.Composition.AutoExposureCompensation),sf.Composition),mbJob.Supersample,deep:mbJob.Depth==FrameDepth.Display16);LastExportExposureEv=sf.Composition.AutoExposure?renderer.LastAutoExposureEv:null;}
      renderer.DrawScreenEffects(sf.Frame,rw,rh);renderer.ApplyLookFinal(rw,rh,sf.Frame,gunDrawn,mbJob.Supersample,linear);
      renderer.HdrOutput=false;renderer.DeepDisplayOutput=false;
      renderer.AccumulateRasterSubframe(srcFbo,rw,rh,mbJob.Width,mbJob.Height,mbJob.Depth);
     }
     if(mbJob.BgraResult is { } br)br.TrySetResult(renderer.ResolveRasterMotionBlurBgra(mbJob.Width,mbJob.Height,mbJob.Subframes.Count));
     else mbJob.DeepResult!.TrySetResult(renderer.ResolveRasterMotionBlurDeep(mbJob.Width,mbJob.Height,mbJob.Subframes.Count,mbJob.Depth));
    }
    catch(Exception error){mbJob.Error(error);throw;}
    finally{renderer.HdrOutput=false;renderer.DeepDisplayOutput=false;GL.BindFramebuffer(FramebufferTarget.Framebuffer,priorFramebuffer);GL.Viewport(0,0,width,height);}
   }
   if(requestedDeep is { } deepRequest)
   {
    requestedDeep=null;GL.GetInteger(GetPName.FramebufferBinding,out var priorFramebuffer);var linear=deepExportDepth==FrameDepth.SceneLinear;
    try
    {
     EnsureDeepFramebuffer(exportWidth,exportHeight,deepExportDepth);GL.BindFramebuffer(FramebufferTarget.Framebuffer,deepFramebuffer);
     var frame=exportFrame??throw new InvalidOperationException("Export frame snapshot is missing.");using var effects=EffectSwitches.ForFrame(frame.TimeMs);renderer.HdrOutput=linear;renderer.DeepDisplayOutput=!linear;
     renderer.Draw(frame,exportWidth,exportHeight,exportComposition);
     renderer.DrawShotEffects(frame);renderer.DrawNativeVfx(frame);renderer.ApplyLookWorld(exportWidth,exportHeight,frame,deepSupersample,linear);
     var deepSettings=exportComposition!;renderer.ApplyRasterLens(exportWidth,exportHeight,frame.Camera,deepSettings,frame.TimeMs,forExport:true,depth:deepExportDepth);renderer.ApplyNearsight(frame,exportWidth,exportHeight);
     var sun=linear?null:renderer.ProbeWorldSun(frame.Camera,deepSettings,exportWidth,exportHeight);LastExportWorldSun=sun;
     var deepGunDrawn=exportIncludesFirstPersonOverlay&&frame.FirstPersonWeapon&&renderer.DrawViewmodel(exportViewmodel,exportViewmodelFov,exportWidth,exportHeight,frame.Camera);if(deepGunDrawn)sun=renderer.SunPastViewmodel(sun,exportWidth,exportHeight);LastExportSun=sun;
     if(exportIncludesFirstPersonOverlay&&frame.FirstPersonWeapon){renderer.DrawPovShotEffects(frame,exportViewmodelFov,exportWidth,exportHeight,exportViewmodel);renderer.DrawPovHandVfx(frame,exportViewmodelFov,exportWidth,exportHeight,exportViewmodel);}
     if(exportIncludesFirstPersonOverlay)renderer.DrawPovNativeVfx(frame,exportWidth,exportHeight);
     renderer.ReleaseUploadedVfxCpuPixels();
     if(deepGunDrawn)renderer.ApplyRasterViewmodelLens(exportWidth,exportHeight,frame.Camera,deepSettings,forExport:true,depth:deepExportDepth);
     // Scene-linear frames stop before the display grade; the screen tint is blended in linear light instead.
     if(!linear){renderer.ApplyComposition(exportWidth,exportHeight,deepSettings,new LookFrame(frame.TimeMs,null,sun),null,grid=>ExportExposure(AutoExposureMath.TargetEv(AutoExposureMath.MeteredLog2(grid),deepSettings.AutoExposureCompensation),deepSettings),deepSupersample,deep:true);LastExportExposureEv=deepSettings.AutoExposure?renderer.LastAutoExposureEv:null;}renderer.DrawScreenEffects(frame,exportWidth,exportHeight);renderer.ApplyLookFinal(exportWidth,exportHeight,frame,deepGunDrawn,deepSupersample,linear);
     GL.ReadBuffer(ReadBufferMode.ColorAttachment0);
     var ss=deepSupersample;int ow=exportWidth/ss,oh=exportHeight/ss;deepRequest.TrySetResult(linear?DeepFrame.SceneLinear(renderer.ReadbackRgbaFloat(ow,oh,ss),ow,oh):DeepFrame.Display(renderer.ReadbackRgba16(ow,oh,ss),ow,oh));
    }
    catch(Exception error){deepRequest.TrySetException(error);throw;}
    finally{renderer.HdrOutput=false;renderer.DeepDisplayOutput=false;GL.BindFramebuffer(FramebufferTarget.Framebuffer,priorFramebuffer);GL.Viewport(0,0,width,height);}
   }
   if(requestedPasses is { } passes){requestedPasses=null;RenderRasterPasses(passes,width,height);}
   if(traceJob is { } job)
   {
    try
    {
     var multi=job.Subframes is {Length:>1};
     if(!job.Started)
     {
      renderer.BeginTrace(job.Width,job.Height,forceFixedSampling:multi);
      if(!multi)renderer.SetTraceDynamics(job.Frame,job.Model,job.ModelFov,job.Composition);
      job.Started=true;
     }
     var budget=Stopwatch.StartNew();
     if(multi)
     {
      var subs=job.Subframes!;
      while(job.SubframeIndex<subs.Length&&!renderer.TraceConverged&&budget.ElapsedMilliseconds<85)
      {
       var sf=subs[job.SubframeIndex];
       if(job.SubframeSamplesDone==0)
       {
        // The game's own shaders are laid once over the finished picture, so they cannot blur over the shutter; what rays meet does.
        using(EffectLooks.Classic())renderer.SetTraceDynamics(sf.Frame,sf.Model,sf.ModelFov,sf.Composition);
        if(job.SubframeIndex>0&&renderer.SkyDomeLoaded)renderer.RefreshTraceSkyDome(sf.Frame.Camera,measureCoverage:false);
       }
       if(!renderer.TraceSample(sf.Frame,composition:sf.Composition,measureSkyCoverage:!job.SkipPreflight&&job.SubframeIndex==0))break;
       job.SubframeSamplesDone++;
       if(!job.SkipPreflight&&!job.ValidatedOutput&&renderer.TraceSamplesDone>0){ValidateTraceJobOutput(job);job.ValidatedOutput=true;}
       if(job.SubframeSamplesDone>=sf.Samples){job.SubframeIndex++;job.SubframeSamplesDone=0;}
      }
      job.Progress?.Invoke(renderer.TraceSamplesDone);
      var done=job.SubframeIndex>=subs.Length||renderer.TraceConverged;
      if(done&&job.DeepResult is { } deepResult){traceJob=null;frameTraceMetrics=renderer.TraceMetrics;deepResult.TrySetResult(FinishDeep(job));Dispatcher.BeginInvoke(new Action(Invalidate),System.Windows.Threading.DispatcherPriority.Input);}
      else if(done){traceJob=null;frameTraceMetrics=renderer.TraceMetrics;var finished=FinishTraced(job.Frame,job.Composition,renderer.ResolveTrace(job.Composition),job.Width,job.Height,false,job.HasGun);job.Result.TrySetResult(finished);Dispatcher.BeginInvoke(new Action(Invalidate),System.Windows.Threading.DispatcherPriority.Input);}
      else Dispatcher.BeginInvoke(new Action(Invalidate),System.Windows.Threading.DispatcherPriority.Input);
     }
     else
     {
      while(renderer.TraceSamplesDone<job.Samples&&!renderer.TraceConverged&&budget.ElapsedMilliseconds<85)
      {
       if(!renderer.TraceSample(job.Frame,composition:job.Composition,measureSkyCoverage:!job.SkipPreflight))break;// its program is still compiling: poll again next frame
       // Exercise the actual format/readback and the full-size 8-bit CPU finish before
       // spending the remaining sample budget. A valid dark camera is still accepted.
       if(!job.SkipPreflight&&!job.ValidatedOutput&&renderer.TraceSamplesDone>0){ValidateTraceJobOutput(job);job.ValidatedOutput=true;}
      }
      job.Progress?.Invoke(renderer.TraceSamplesDone);
      if((renderer.TraceSamplesDone>=job.Samples||renderer.TraceConverged)&&job.DeepResult is { } deepResult){traceJob=null;frameTraceMetrics=renderer.TraceMetrics;deepResult.TrySetResult(FinishDeep(job));Dispatcher.BeginInvoke(new Action(Invalidate),System.Windows.Threading.DispatcherPriority.Input);}
      else if(renderer.TraceSamplesDone>=job.Samples||renderer.TraceConverged){traceJob=null;frameTraceMetrics=renderer.TraceMetrics;var finished=FinishTraced(job.Frame,job.Composition,renderer.ResolveTrace(job.Composition),job.Width,job.Height,false,job.HasGun);job.Result.TrySetResult(finished);Dispatcher.BeginInvoke(new Action(Invalidate),System.Windows.Threading.DispatcherPriority.Input);}
      else Dispatcher.BeginInvoke(new Action(Invalidate),System.Windows.Threading.DispatcherPriority.Input);// a nested InvalidateVisual does not schedule another callback
     }
    }
    catch(Exception error){traceJob=null;job.Error(error);}
   }
   if(traceJob is null&&tracePasses is { } passTrace)StepTracedPasses(passTrace);
   if(traceJob is null&&tracePasses is null&&viewportTrace is { } vt&&!vt.Done)
   {
    try
    {
     if(!vt.Started){renderer.BeginTrace(vt.Width,vt.Height);renderer.SetTraceDynamics(vt.Frame,vt.Model,vt.ModelFov,vt.Composition);vt.Started=true;vt.Clock.Restart();}
      var sampleComplete=renderer.TraceSamplesDone>=vt.Samples||renderer.TraceConverged||renderer.StepTraceSample(vt.Frame,composition:vt.Composition);
     var finished=renderer.TraceSamplesDone>=vt.Samples||renderer.TraceConverged;var now=vt.Clock.Elapsed.TotalMilliseconds;var samplesDone=renderer.TraceSamplesDone;
     // First image fast, then a calmer refresh while samples accumulate. The CPU look (tens of ms with flare, grain and aberration) runs on a
     // worker, one at a time; its image is shown when it arrives, and Done follows the final image rather than the last sample.
      if(sampleComplete&&!resolveBusy&&!vt.FinalQueued&&(finished||now-vt.LastShownMs>=(vt.Shown<2?60:vt.Shown<6?220:600)))
     {
      var uiClock=Stopwatch.StartNew();var resolved=renderer.ResolveTrace(vt.Composition);var look=TracedLook(vt.Frame,vt.Composition,resolved,vt.Width,vt.Height,true);var screen=AgentKitStates.ScreenLayers(vt.Frame);
      MaxViewportResolveUiMs=Math.Max(MaxViewportResolveUiMs,uiClock.Elapsed.TotalMilliseconds);resolveBusy=true;vt.FinalQueued=finished;vt.LastShownMs=now;var uiThread=Environment.CurrentManagedThreadId;
      Task.Run(()=>{var clock=Stopwatch.StartNew();var image=FinishTracedImage(vt.Frame,vt.Composition,resolved,vt.Width,vt.Height,look,screen);return(Image:image,Ms:clock.Elapsed.TotalMilliseconds,Thread:Environment.CurrentManagedThreadId);}).ContinueWith(t=>Dispatcher.BeginInvoke(()=>
      {
       resolveBusy=false;
       if(t.Exception is null){ViewportResolves++;if(t.Result.Thread==uiThread)ViewportResolvesOnUiThread++;MaxViewportResolveWorkerMs=Math.Max(MaxViewportResolveWorkerMs,t.Result.Ms);}
       if(ReferenceEquals(viewportTrace,vt))
       {
        if(t.Exception is { } error){viewportTrace=null;renderer.SetTracePreview(null,0,0);ViewportTraceFailed?.Invoke(error.GetBaseException());}
        else{renderer.SetTracePreview(t.Result.Image,vt.Width,vt.Height);vt.HasImage=true;vt.Shown++;if(finished){vt.Done=true;ViewportTraceProgress?.Invoke(samplesDone,vt.Samples,true);}}
       }
       Invalidate();
      }),TaskScheduler.Default);
     }
     Dispatcher.BeginInvoke(()=>{if(ReferenceEquals(viewportTrace,vt))ViewportTraceProgress?.Invoke(samplesDone,vt.Samples,vt.Done);});
     if(!finished)Dispatcher.BeginInvoke(new Action(Invalidate),System.Windows.Threading.DispatcherPriority.Background);
    }
    catch(Exception error){viewportTrace=null;renderer.SetTracePreview(null,0,0);Dispatcher.BeginInvoke(()=>ViewportTraceFailed?.Invoke(error));}
   }
   if(presentationProbe&&height>=20)
   {
    var id=++presentationProbeDraws;GL.Enable(EnableCap.ScissorTest);GL.Scissor(4,height-12,8,8);
    GL.ClearColor((id%250+1)/255f,((id/250)%250+1)/255f,123f/255f,1);GL.Clear(ClearBufferMask.ColorBufferBit);GL.Disable(EnableCap.ScissorTest);
   }
   drawClock.Stop();LastCpuDrawSubmissionMs=drawClock.Elapsed.TotalMilliseconds;RenderCallbacks++;MaxCpuDrawSubmissionMs=Math.Max(MaxCpuDrawSubmissionMs,LastCpuDrawSubmissionMs);
   if(presentationProbe)CpuDrawSamples.Add(LastCpuDrawSubmissionMs);
   if(presentationProbe&&PresentationClock is not null)PresentationDraws.Add((PresentationClock.Elapsed.TotalMilliseconds,presentationProbeDraws));
  }
  catch(Exception error){Fail(error);}
 }
 void ValidateTraceJobOutput(TraceJob job)
 {
  var resolved=renderer.ValidateTraceOutput(job.Composition,job.Depth,job.TransparentSky);
  if(resolved is not byte[] pixels)return;
  // Predict exposure without consuming a sequence step or replacing the last completed
  // frame's sun measurement. FinishTracedImage is the same path as the eventual output.
  var look=TracedLook(job.Frame,job.Composition,pixels,job.Width,job.Height,false,commitState:false);
  var finished=FinishTracedImage(job.Frame,job.Composition,pixels,job.Width,job.Height,look,AgentKitStates.ScreenLayers(job.Frame));
  renderer.RecordTraceComposition(finished,preflight:true);
 }
 // Deep traced frames: 16-bit display frames take the same CPU grade and screen tint as the 8-bit trace; scene-linear frames none.
 DeepFrame FinishDeep(TraceJob job)
 {
  var deep=renderer.ResolveTraceDeep(job.Composition,job.Depth,job.TransparentSky);
  if(deep.Rgba16 is { } d)deep=DeepFrame.Display(DeepOverlays.Compose(d,job.Width,job.Height,job.Composition,TracedLook(job.Frame,job.Composition,deep.QuantizedBgra(),job.Width,job.Height,false)),job.Width,job.Height,deep.Transparent);
  DeepOverlays.ScreenTint(deep,job.Frame);
  if(deep.Rgba16 is { } graded)deep=DeepFrame.Display(renderer.ApplyLookTraced(graded,job.Width,job.Height,OpenTK.Graphics.OpenGL4.PixelFormat.Rgba,PixelType.UnsignedShort,job.Frame,job.Composition,job.HasGun),job.Width,job.Height,deep.Transparent);
  else if(deep.Linear is { } light)deep=DeepFrame.SceneLinear(renderer.ApplyLookTraced(light,job.Width,job.Height,OpenTK.Graphics.OpenGL4.PixelFormat.Rgba,PixelType.Float,job.Frame,job.Composition,job.HasGun,true),job.Width,job.Height,deep.Transparent);
  return deep.Rgba16 is { } display?DeepFrame.Display(CompositionProcessor.ApplyFilm(display,job.Width,job.Height,job.Composition,job.Frame.TimeMs),job.Width,job.Height,deep.Transparent):deep;
 }
 void Fail(Exception error)
 {
  if(failed)return;failed=true;requestedPasses?.Result.TrySetException(error);requestedPasses=null;AbandonTracePasses(error);traceJob?.Error(error);traceJob=null;requestedExport?.TrySetException(error);requestedExport=null;requestedMotionBlur?.Error(error);requestedMotionBlur=null;requestedDeep?.TrySetException(error);requestedDeep=null;requestedReadback?.TrySetException(error);requestedReadback=null;Dispatcher.BeginInvoke(()=>Failed?.Invoke(error));
 }
 internal void FailForDiagnostic()=>Fail(new InvalidOperationException("Diagnostic GPU surface failure"));
 [DllImport("opengl32.dll")] static extern nint wglGetCurrentContext();
 [DllImport("opengl32.dll")] static extern nint wglGetCurrentDC();
 [DllImport("opengl32.dll")] [return:MarshalAs(UnmanagedType.Bool)] static extern bool wglMakeCurrent(nint hdc,nint hglrc);
 void DisposeGlResources()
 {
  if(glDisposed)return;
  var priorContext=wglGetCurrentContext();
  var priorDc=priorContext!=0?wglGetCurrentDC():0;
  var madeCurrent=false;
  try
  {
   if(priorContext==0)
   {
    if(glContext==0||glDc==0||!wglMakeCurrent(glDc,glContext))return;
    madeCurrent=true;
   }
   glDisposed=true;
   ReleaseExportTargetsOnGl();
   if(gpuQuery!=0){GL.DeleteQuery(gpuQuery);gpuQuery=0;gpuQueryPending=false;}
   renderer.Dispose();
  }
  catch(Exception){}
  finally
  {
   if(madeCurrent)wglMakeCurrent(priorDc,priorContext);
  }
 }
 public void Stop()
 {
  if(stopped)return;stopped=true;sharpen?.Stop();requestedPasses?.Result.TrySetCanceled();requestedPasses=null;AbandonTracePasses(null);traceJob?.Cancel();traceJob=null;requestedExport?.TrySetCanceled();requestedExport=null;requestedMotionBlur?.Cancel();requestedMotionBlur=null;requestedDeep?.TrySetCanceled();requestedDeep=null;requestedReadback?.TrySetCanceled();requestedReadback=null;viewportTrace=null;gl.Render-=OnRender;ScreenMedia.FrameDecoded-=OnScreenDecoded;
  DisposeGlResources();
  viewmodelVisual.Content=null;current=null;exportFrame=null;exportViewmodel=null;exportComposition=null;exportPhotographicPlate=null;exportPhotographicState=null;
  glContext=0;glDc=0;
  if(gl is IDisposable disposable)disposable.Dispose();
 }
}
