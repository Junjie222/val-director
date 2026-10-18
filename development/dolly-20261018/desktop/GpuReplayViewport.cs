using System.Diagnostics;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Media3D;
using OpenTK.Wpf;
using OpenTK.Graphics.OpenGL4;

namespace ValorantMvm;

// Experimental replay surface. The offscreen export uses this same GL context and renderer.
sealed class GpuReplayViewport : Grid
{
 readonly GltfScene scene;
 bool authoredCamera;Viewport3D? vmView;
 // Studio shot-camera mode reuses this viewport (no second renderer): authored camera = no player POV weapon layer.
 internal bool AuthoredCamera{get=>authoredCamera;set{if(authoredCamera==value)return;authoredCamera=value;if(vmView is not null)vmView.Visibility=value||profileHideViewmodel||profileGpuViewmodel?Visibility.Collapsed:Visibility.Visible;if(current is not null)SetReplayFrame(current);Invalidate();}}
 readonly GpuWorldRenderer renderer;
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
 bool stopped,failed;
 bool presentationProbe;
 readonly bool profileFreezeViewmodel=Environment.GetEnvironmentVariable("MVM_PROFILE_FREEZE_VIEWMODEL")=="1";
 readonly bool profileHideViewmodel=Environment.GetEnvironmentVariable("MVM_PROFILE_HIDE_VIEWMODEL")=="1";
 readonly bool profileSkipWorld=Environment.GetEnvironmentVariable("MVM_PROFILE_SKIP_WORLD")=="1";
 readonly bool profileGlContinuous=Environment.GetEnvironmentVariable("MVM_PROFILE_GL_CONTINUOUS")=="1";
 readonly bool profileGpuViewmodel=Environment.GetEnvironmentVariable("MVM_PROFILE_GPU_VIEWMODEL")=="1";
 int presentationProbeDraws;
 int markerId;
 readonly Stopwatch drawClock=new();
 TaskCompletionSource<(byte[] Pixels,int Width,int Height)>? requestedReadback;
 TaskCompletionSource<byte[]>? requestedExport;
 bool exportIncludesFirstPersonOverlay;
 int exportWidth,exportHeight,allocatedWidth,allocatedHeight,exportFramebuffer,exportTexture,exportDepth;bool exportTextureIsRenderbuffer;
 public event Action<Exception>? Failed;
 public int RenderCallbacks {get;private set;}
 public int WorldModels=>renderer.WorldModels;
 internal int NormalMappedWorldModels=>renderer.NormalMappedWorldModels;
 internal int LastNormalMappedModelsDrawn=>renderer.LastNormalMappedModelsDrawn;
 internal string GpuName=>renderer.Vendor+" / "+renderer.Renderer;
 // Multisample anti-aliasing for preview and export (MVM_GPU_MSAA=0|1 disables, default 4).
 internal static int ExportSupersample=>int.TryParse(Environment.GetEnvironmentVariable("MVM_GPU_EXPORT_SSAA"),out var n)?Math.Clamp(n,1,3):2;
 static byte[] Downsample(byte[] big,int width,int height,int ss)
 {
  var result=new byte[width*height*4];var bw=width*ss;var n=ss*ss;
  for(var y=0;y<height;y++)for(var x=0;x<width;x++)for(var c=0;c<4;c++)
  {var sum=0;for(var yy=0;yy<ss;yy++)for(var xx=0;xx<ss;xx++)sum+=big[((y*ss+yy)*bw+(x*ss+xx))*4+c];result[(y*width+x)*4+c]=(byte)((sum+n/2)/n);}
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
 internal bool SourceShadowsEnabled=>renderer.SourceShadowsEnabled;
 internal bool SourceMraEnabled=>renderer.SourceMraEnabled;
 internal bool SourceFogEnabled=>renderer.SourceFogEnabled;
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
 sealed class TraceJob(ReplayFrame frame,int width,int height,int samples,Action<int>? progress)
 {public bool Viewmodel {get;init;}public ReplayFrame Frame=>frame;public int Width=>width;public int Height=>height;public int Samples=>samples;public Action<int>? Progress=>progress;public bool Started;public TaskCompletionSource<byte[]> Result {get;}=new(TaskCreationOptions.RunContinuationsAsynchronously);}
 TraceJob? traceJob;
 internal int TraceTriangles=>renderer.TraceTriangles;internal int TraceBvhNodes=>renderer.TraceBvhNodes;internal double TraceBuildMs=>renderer.TraceBuildMs;
 // Offline path-traced frame (BGRA, top-down) of the world at this replay frame. World only: no viewmodel or actor yet.
 internal void CancelTrace(){if(traceJob is { } job){traceJob=null;job.Result.TrySetCanceled();}}
 internal static bool PathTraceExports=>RenderSettings.PathTraced;
 internal static int ExportSamples=>RenderSettings.Samples;
 internal Task<byte[]> CapturePathTracedFrameAsync(ReplayFrame frame,int width,int height,int samples,Action<int>? progress=null,bool? viewmodel=null)
 {
  if(stopped||failed)throw new InvalidOperationException("Path tracing requires a live GPU preview.");
  if(width is <16 or >3840||height is <16 or >2160||samples is <1 or >65536)throw new ArgumentOutOfRangeException(nameof(width),"Unsupported path trace settings.");
  if(traceJob is not null)throw new InvalidOperationException("A path-traced frame is already pending.");
  SetReplayFrame(frame);var job=new TraceJob(frame,width,height,samples,progress){Viewmodel=(viewmodel??!authoredCamera)&&Environment.GetEnvironmentVariable("MVM_RENDER_NO_VIEWMODEL")!="1"};traceJob=job;Invalidate();return job.Result.Task;
 }
 internal async Task<byte[]> CaptureExportFrameAsync(ReplayFrame frame,int width,int height,CancellationToken cancellation,bool? includeFirstPersonOverlay=null,Action<int>? sampleProgress=null)
 {
  if(!profileGpuViewmodel||stopped||failed)throw new InvalidOperationException("GPU viewmodel export requires a live GPU preview with MVM_PROFILE_GPU_VIEWMODEL=1.");
  if(width is <320 or >4096||height is <240 or >2160)throw new ArgumentOutOfRangeException(nameof(width),"Unsupported export dimensions.");
  if(requestedExport is not null)throw new InvalidOperationException("A GPU export frame is already pending.");
  cancellation.ThrowIfCancellationRequested();
  if(PathTraceExports){var traced=CapturePathTracedFrameAsync(frame,width,height,ExportSamples,sampleProgress,includeFirstPersonOverlay??!authoredCamera);try{return await traced.WaitAsync(cancellation);}catch(OperationCanceledException){traceJob=null;throw;}}
  SetReplayFrame(frame);
  if(failed)throw new InvalidOperationException("GPU replay pose sampling failed.");
  var request=new TaskCompletionSource<byte[]>(TaskCreationOptions.RunContinuationsAsynchronously);
  var ss=ExportSupersample;requestedExport=request;exportWidth=width*ss;exportHeight=height*ss;
  exportIncludesFirstPersonOverlay=includeFirstPersonOverlay??!authoredCamera;Invalidate();
  try{var pixels=await request.Task.WaitAsync(cancellation);return ss>1?Downsample(pixels,width,height,ss):pixels;}
  catch{if(ReferenceEquals(requestedExport,request))requestedExport=null;throw;}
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
 void DeleteExportFramebuffer()
 {
  if(exportFramebuffer!=0)GL.DeleteFramebuffer(exportFramebuffer);
  if(exportDepth!=0)GL.DeleteRenderbuffer(exportDepth);
  if(exportTexture!=0){if(exportTextureIsRenderbuffer)GL.DeleteRenderbuffer(exportTexture);else GL.DeleteTexture(exportTexture);}
  exportFramebuffer=exportDepth=exportTexture=allocatedWidth=allocatedHeight=0;
 }

 public GpuReplayViewport(GltfScene source,bool authoredCamera=false)
 {
  scene=source;this.authoredCamera=authoredCamera;renderer=new(source,
   Environment.GetEnvironmentVariable("MVM_SOURCE_ACTOR_968")=="1"?RecordedSecondActor.LoadBundled():null);
  Background=new SolidColorBrush(Color.FromRgb(191,203,208));
  RowDefinitions.Add(new(){Height=new GridLength(72)});RowDefinitions.Add(new(){Height=new GridLength(1,GridUnitType.Star)});RowDefinitions.Add(new(){Height=new GridLength(32)});
  var heading=new Border{Background=new SolidColorBrush(Color.FromRgb(28,27,25)),Padding=new Thickness(12,7,12,5)};
  heading.Child=new StackPanel{Children={new TextBlock{Text=authoredCamera?"AUTHORED CAMERA OVER OWNED REPLAY - SOURCE-GATED TAKE":source.ReplayReconstruction is null?"RECORDED REPLAY POV - SOURCE-GATED COMPACT + BASEPISTOL + AK WINDOWS":"RECONSTRUCTED ANIMATION PREVIEW - APPROXIMATE POSES / 46.927-80.987",Foreground=new SolidColorBrush(Color.FromRgb(210,164,83)),FontSize=12},new TextBlock{Text=source.ScopeNote,Foreground=new SolidColorBrush(Color.FromRgb(210,164,83)),FontSize=11,TextWrapping=TextWrapping.Wrap,MaxHeight=43}}};
  Children.Add(heading);
  var surface=new Grid{Background=Background};SetRow(surface,1);Children.Add(surface);surface.Children.Add(gl);
  var vm=new Viewport3D{Camera=viewmodelCamera,IsHitTestVisible=false,Visibility=authoredCamera||profileHideViewmodel||profileGpuViewmodel?Visibility.Collapsed:Visibility.Visible};var light=new Model3DGroup();light.Children.Add(new AmbientLight(Color.FromRgb(90,90,90)));light.Children.Add(new DirectionalLight(Color.FromRgb(190,190,190),new(1,0,0)));vm.Children.Add(new ModelVisual3D{Content=light});vm.Children.Add(viewmodelVisual);surface.Children.Add(vm);vmView=vm;
  var footer=new Border{Background=new SolidColorBrush(Color.FromRgb(28,27,25)),Child=readout};SetRow(footer,2);Children.Add(footer);
  var markerLayer=new Grid{IsHitTestVisible=false};markerLayer.Children.Add(marker);Children.Add(markerLayer);
  gl.Render+=OnRender;
  gl.Start(new GLWpfControlSettings{MajorVersion=4,MinorVersion=Environment.GetEnvironmentVariable("MVM_GL_41")=="1"?1:6,RenderContinuously=profileGlContinuous,Samples=MsaaSamples>1?MsaaSamples:0});
  gl.SizeChanged+=(sender,args)=>Invalidate();
  IsVisibleChanged+=(sender,args)=>{if(IsVisible)Invalidate();};
 }

 public void EnablePresentationMarker(){marker.Background=new SolidColorBrush(Color.FromRgb(0,80,160));marker.Visibility=Visibility.Visible;}
 public void SetReplayFrame(ReplayFrame frame)
 {
  if(stopped||failed)return;
  try
  {
   current=frame;if(!profileFreezeViewmodel||viewmodelVisual.Content is null)viewmodelCamera.FieldOfView=frame.Reconstructed&&frame.Equipment=="MeleeOni2V3"?Math.Min(130,frame.Camera.Fov+12):frame.Camera.Fov;
   var poseClock=Stopwatch.StartNew();
   if(authoredCamera||!frame.FirstPersonWeapon){viewmodelVisual.Content=null;ViewmodelAssetSequence=null;}
   else if(!profileFreezeViewmodel||viewmodelVisual.Content is null)
   {
    var firing=scene.ReplayAnimation!.IsFiring(frame.TimeMs);
    if(!frame.Reconstructed&&frame.Equipment.StartsWith("AK",StringComparison.Ordinal)&&scene.ReplayAk is not null)
    {viewmodelVisual.Content=scene.ReplayAk.Sample(frame.TimeMs);ViewmodelAssetSequence=scene.ReplayAk.SequenceName(frame.TimeMs);}
    else if(!frame.Reconstructed&&frame.Equipment.StartsWith("BasePistol",StringComparison.Ordinal)&&scene.ReplayBasePistol is not null)
    {viewmodelVisual.Content=scene.ReplayBasePistol.Sample(frame.TimeMs);ViewmodelAssetSequence=scene.ReplayBasePistol.SequenceName(frame.TimeMs);}
    else if(frame.Reconstructed&&scene.ReplayReconstruction is not null)
    {viewmodelVisual.Content=scene.ReplayReconstruction.Sample(frame,scene.ReplayAnimation,scene.ReplayAdditive!);ViewmodelAssetSequence=scene.ReplayReconstruction.SequenceName(frame);}
    else{viewmodelVisual.Content=firing?scene.ReplayAnimation.Sample(frame.TimeMs):scene.ReplayAdditive!.Sample(frame.TimeMs);ViewmodelAssetSequence=firing?scene.ReplayAnimation.SequenceName(frame.TimeMs):scene.ReplayAdditive!.SequenceName(frame.TimeMs);}
   }
   poseClock.Stop();LastPoseSampleMs=poseClock.Elapsed.TotalMilliseconds;if(presentationProbe)PoseSamples.Add(LastPoseSampleMs);
   readout.Text=(frame.Reconstructed?FormattableString.Invariant($"RECONSTRUCTED {frame.TimeMs/1000d:0.000}s | {frame.Equipment} {frame.Magazine}/{frame.Reserve} | {frame.AnimationRule} ({frame.AnimationConfidence}) | inferred phase"):
    FormattableString.Invariant($"{(authoredCamera?"Authored camera over replay":"Replay")} {frame.TimeMs/1000d:0.000}s | {frame.Equipment} {frame.Magazine}/{frame.Reserve} | Bolt {(frame.BoltPresent?"present":"absent")} | {frame.MotionEvidence} | pose phase inferred"))+
    (Environment.GetEnvironmentVariable("MVM_SOURCE_ACTOR_968")=="1"&&frame.TimeMs is >=RecordedSecondActor.StartMs and <=RecordedSecondActor.EndMs?
     " | actor 968 source root / inferred Core RunN or idle pose / facing from source view yaw / material approximate":"");
   if(marker.Visibility==Visibility.Visible){markerId++;marker.Background=new SolidColorBrush(Color.FromRgb((byte)(markerId%250+1),80,160));}
   Invalidate();
  }
  catch(Exception error){Fail(error);}
 }
 public void Invalidate(){if(!stopped&&!failed)gl.InvalidateVisual();}
 void OnRender(TimeSpan delta)
 {
  if(stopped||failed||current is null)return;
  try
  {
   if(renderer.WorldModels==0)renderer.Initialize();
   var nowMs=callbackClock.Elapsed.TotalMilliseconds;LastCallbackGapMs=nowMs-lastCallbackMs;lastCallbackMs=nowMs;
   if(gpuQuery==0)gpuQuery=GL.GenQuery();
   if(gpuQueryPending){GL.GetQueryObject(gpuQuery,GetQueryObjectParam.QueryResultAvailable,out int ready);if(ready!=0){GL.GetQueryObject(gpuQuery,GetQueryObjectParam.QueryResult,out long ns);LastGpuFrameMs=ns/1e6;gpuQueryPending=false;}}
   var timing=!gpuQueryPending;if(timing)GL.BeginQuery(QueryTarget.TimeElapsed,gpuQuery);
   drawClock.Restart();var width=Math.Max(1,(int)gl.ActualWidth);var height=Math.Max(1,(int)gl.ActualHeight);
   if(profileSkipWorld){GL.Viewport(0,0,width,height);GL.ClearColor(191f/255,203f/255,208f/255,1);GL.Clear(ClearBufferMask.ColorBufferBit|ClearBufferMask.DepthBufferBit);}
   else renderer.Draw(current,width,height);
   if(profileGpuViewmodel&&!authoredCamera&&current.FirstPersonWeapon)renderer.DrawViewmodel(viewmodelVisual.Content,viewmodelCamera.FieldOfView,width,height,current.Camera);
   if(timing){GL.EndQuery(QueryTarget.TimeElapsed);gpuQueryPending=true;}
   if(requestedReadback is { } pending){requestedReadback=null;pending.TrySetResult((renderer.ReadbackBgra(width,height),width,height));}
   if(requestedExport is { } export)
   {
    requestedExport=null;GL.GetInteger(GetPName.FramebufferBinding,out var priorFramebuffer);
    try
    {
     EnsureExportFramebuffer(exportWidth,exportHeight);
     GL.BindFramebuffer(FramebufferTarget.Framebuffer,exportFramebuffer);
     renderer.Draw(current,exportWidth,exportHeight);
     if(exportIncludesFirstPersonOverlay&&current.FirstPersonWeapon)renderer.DrawViewmodel(viewmodelVisual.Content,viewmodelCamera.FieldOfView,exportWidth,exportHeight,current.Camera);
     GL.ReadBuffer(ReadBufferMode.ColorAttachment0);
     export.TrySetResult(renderer.ReadbackBgra(exportWidth,exportHeight));
    }
    catch(Exception error){export.TrySetException(error);throw;}
    finally{GL.BindFramebuffer(FramebufferTarget.Framebuffer,priorFramebuffer);GL.Viewport(0,0,width,height);}
   }
   if(traceJob is { } job)
   {
    try
    {
     if(!job.Started){renderer.BeginTrace(job.Width,job.Height);renderer.SetTraceDynamics(job.Frame,job.Viewmodel?viewmodelVisual.Content:null,viewmodelCamera.FieldOfView);job.Started=true;}
     var budget=Stopwatch.StartNew();
     while(renderer.TraceSamplesDone<job.Samples&&budget.ElapsedMilliseconds<250)renderer.TraceSample(job.Frame);
     job.Progress?.Invoke(renderer.TraceSamplesDone);
     if(renderer.TraceSamplesDone>=job.Samples){traceJob=null;job.Result.TrySetResult(renderer.ResolveTrace());}
     else Dispatcher.BeginInvoke(new Action(Invalidate),System.Windows.Threading.DispatcherPriority.Background);// a nested InvalidateVisual does not schedule another callback
    }
    catch(Exception error){traceJob=null;job.Result.TrySetException(error);}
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
 void Fail(Exception error)
 {
  if(failed)return;failed=true;requestedExport?.TrySetException(error);requestedExport=null;requestedReadback?.TrySetException(error);requestedReadback=null;Dispatcher.BeginInvoke(()=>Failed?.Invoke(error));
 }
 internal void FailForDiagnostic()=>Fail(new InvalidOperationException("Diagnostic GPU surface failure"));
 public void Stop()
 {
  if(stopped)return;stopped=true;requestedExport?.TrySetCanceled();requestedExport=null;requestedReadback?.TrySetCanceled();requestedReadback=null;gl.Render-=OnRender;if(gl is IDisposable disposable)disposable.Dispose();
 }
}
