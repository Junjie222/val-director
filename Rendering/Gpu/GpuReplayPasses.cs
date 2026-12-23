using System.Windows.Media.Media3D;
using OpenTK.Graphics.OpenGL4;
using GlPixelFormat=OpenTK.Graphics.OpenGL4.PixelFormat;
namespace ValorantMvm;

// Render passes on the live GPU context (RenderPasses.cs). Raster: every requested layer variant is drawn in one callback into the
// supersampled export target (colour) or a float data target (normal, depth, group). Path traced: a pass trace job traces the
// Everything frame once with the pass AOV, resolves it with and without the additive light of effects and players, and traces the
// World plate when a World stream is requested.
sealed partial class GpuReplayViewport
{
 sealed class RasterPassJob(ReplayFrame frame,int width,int height,int supersample,CompositionSettings composition,RenderPassSettings settings,bool firstPerson,Model3D? viewmodel,double viewmodelFov)
 {
  public ReplayFrame Frame=>frame;public int Width=>width;public int Height=>height;public int Supersample=>supersample;public CompositionSettings Composition=>composition;public RenderPassSettings Settings=>settings;
  public bool FirstPerson=>firstPerson;public Model3D? Viewmodel=>viewmodel;public double ViewmodelFov=>viewmodelFov;
  public TaskCompletionSource<RasterPassRaw> Result {get;}=new(TaskCreationOptions.RunContinuationsAsynchronously);
 }
 RasterPassJob? requestedPasses;
 int passFramebuffer,passData,passDepth,passWidth,passHeight;
 // The export frame's draw sequence (also the Everything beauty of a pass render).
 void DrawExportScene(ReplayFrame frame,int w,int h,CompositionSettings? composition,bool firstPerson,Model3D? viewmodel,double viewmodelFov,bool inspection,int supersample)
 {
  renderer.Draw(frame,w,h,composition);
  renderer.DrawShotEffects(frame);renderer.DrawNativeVfx(frame);renderer.ApplyLookWorld(w,h,frame,supersample);
  // The lens and air passes of the ordinary export (depth of field, light shafts, dust): a pass render's main picture used to lack them.
  var settings=composition??RenderSettings.CompositionAt(frame.TimeMs);renderer.ApplyRasterLens(w,h,frame.Camera,settings,frame.TimeMs,forExport:true);renderer.ApplyNearsight(frame,w,h);var sun=renderer.ProbeWorldSun(frame.Camera,settings,w,h);LastExportWorldSun=sun;
  var gunDrawn=firstPerson&&(frame.FirstPersonWeapon||inspection)&&renderer.DrawViewmodel(viewmodel,viewmodelFov,w,h,frame.Camera);if(gunDrawn)sun=renderer.SunPastViewmodel(sun,w,h);LastExportSun=sun;
  if(firstPerson&&frame.FirstPersonWeapon&&!inspection)renderer.DrawPovShotEffects(frame,viewmodelFov,w,h,viewmodel);
  if(firstPerson&&frame.FirstPersonWeapon&&!inspection)renderer.DrawPovHandVfx(frame,viewmodelFov,w,h,viewmodel);
  if(firstPerson&&!inspection)renderer.DrawPovNativeVfx(frame,w,h);
  if(gunDrawn)renderer.ApplyRasterViewmodelLens(w,h,frame.Camera,settings,forExport:true);
  renderer.ApplyComposition(w,h,settings,new LookFrame(frame.TimeMs,null,sun),null,grid=>ExportExposure(AutoExposureMath.TargetEv(AutoExposureMath.MeteredLog2(grid),settings.AutoExposureCompensation),settings),supersample);LastExportExposureEv=settings.AutoExposure?renderer.LastAutoExposureEv:null;renderer.DrawScreenEffects(frame,w,h);renderer.ApplyLookFinal(w,h,frame,gunDrawn,supersample);
 }
 internal static bool NeedsColour(RenderPassSettings s,RenderLayer layer)=>s.Has(layer,RenderPass.Beauty)||layer is not (RenderLayer.Everything or RenderLayer.World)&&s.Has(layer,RenderPass.Matte);
 internal static bool NeedsData(RenderPassSettings s,RenderLayer layer)=>s.Has(layer,RenderPass.Depth)||s.Has(layer,RenderPass.Normal)||layer is RenderLayer.Everything or RenderLayer.World&&s.Has(layer,RenderPass.Matte);
 // One frame of every requested pass. The Everything beauty is always produced: it is the ordinary export frame.
 internal async Task<PassFrame> CapturePassesAsync(ReplayFrame frame,int width,int height,RenderPassSettings settings,CancellationToken cancellation,bool? includeFirstPersonOverlay=null,Action<int>? sampleProgress=null,CompositionSettings? composition=null,bool preserveExposure=false)
 {
  var state=exportExposure;var before=state?.Current;
  try{return await CapturePassesCoreAsync(frame,width,height,settings,cancellation,includeFirstPersonOverlay,sampleProgress,composition);}
  finally{if(preserveExposure)state?.Restore(before);}
 }
 async Task<PassFrame> CapturePassesCoreAsync(ReplayFrame frame,int width,int height,RenderPassSettings settings,CancellationToken cancellation,bool? includeFirstPersonOverlay,Action<int>? sampleProgress,CompositionSettings? composition)
 {
  if(!profileGpuViewmodel||stopped||failed)throw new InvalidOperationException("Render passes need a live GPU preview with MVM_PROFILE_GPU_VIEWMODEL=1.");
  if(width<OutputFraming.MinWidth||height<OutputFraming.MinHeight||!OutputFraming.Fits(width,height))throw new ArgumentOutOfRangeException(nameof(width),"Unsupported export dimensions.");
  settings.Validate();cancellation.ThrowIfCancellationRequested();var look=(composition??RenderSettings.CompositionAt(frame.TimeMs)) with{};look.Validate();var firstPerson=includeFirstPersonOverlay??!authoredCamera;
  if(PathTraceExports)return await CaptureTracedPassesAsync(frame,width,height,ExportSamples,settings,look,firstPerson,sampleProgress,cancellation);
  if(requestedExport is not null||requestedPasses is not null)throw new InvalidOperationException("A GPU export frame is already pending.");
  SetReplayFrame(frame);if(failed)throw new InvalidOperationException("GPU replay pose sampling failed.");
  var job=new RasterPassJob(frame,width,height,ExportSupersample,look,settings,firstPerson,viewmodelVisual.Content,viewmodelCamera.FieldOfView);requestedPasses=job;Invalidate();
  RasterPassRaw raw;try{raw=await job.Result.Task.WaitAsync(cancellation);}catch{if(ReferenceEquals(requestedPasses,job))requestedPasses=null;throw;}
  return await Task.Run(()=>RenderPassComposer.Raster(raw,settings,look),cancellation);
 }
 void RenderRasterPasses(RasterPassJob job,int viewWidth,int viewHeight)
 {
  using var effects=EffectSwitches.ForFrame(job.Frame.TimeMs);
  GL.GetInteger(GetPName.FramebufferBinding,out var prior);
  try
  {
   int w=job.Width*job.Supersample,h=job.Height*job.Supersample;var frame=job.Frame;var raw=new RasterPassRaw{Width=job.Width,Height=job.Height,Supersample=job.Supersample,FrameKey=frame.TimeMs};var fp=job.FirstPerson&&frame.FirstPersonWeapon;
   const int W=1<<GpuWorldRenderer.LayerWorld,P=1<<GpuWorldRenderer.LayerPlayers,F=1<<GpuWorldRenderer.LayerFirstPerson,V=1<<GpuWorldRenderer.LayerEffects;
   EnsureExportFramebuffer(w,h);
   foreach(var layer in RenderPassNames.Layers)
   {
    if(layer!=RenderLayer.Everything&&!NeedsColour(job.Settings,layer))continue;
    GL.BindFramebuffer(FramebufferTarget.Framebuffer,exportFramebuffer);
    try
    {
     switch(layer)
     {
      case RenderLayer.Everything:renderer.ActiveLayerMask=null;DrawExportScene(frame,w,h,job.Composition,job.FirstPerson,job.Viewmodel,job.ViewmodelFov,false,job.Supersample);break;
      case RenderLayer.World:renderer.ActiveLayerMask=new(W);renderer.Draw(frame,w,h,job.Composition);renderer.ApplyRasterLens(w,h,frame.Camera,job.Composition,frame.TimeMs,forExport:true);renderer.ApplyComposition(w,h,job.Composition,new LookFrame(frame.TimeMs,LastExportExposureEv,renderer.ProbeWorldSun(frame.Camera,job.Composition,w,h)),supersample:job.Supersample);break;
      case RenderLayer.Players:renderer.ActiveLayerMask=new(P,W,LayerAlpha:true);renderer.Draw(frame,w,h,job.Composition);break;
      case RenderLayer.FirstPerson:renderer.ActiveLayerMask=new(F,LayerAlpha:true);renderer.Draw(frame,w,h,job.Composition);if(fp)renderer.DrawViewmodel(job.Viewmodel,job.ViewmodelFov,w,h,frame.Camera);break;
      default:
       renderer.ActiveLayerMask=new(V,W|P,LayerAlpha:true,EraseFirstPerson:true);renderer.Draw(frame,w,h,job.Composition);renderer.DrawShotEffects(frame);renderer.DrawNativeVfx(frame);
       if(fp){renderer.DrawViewmodel(job.Viewmodel,job.ViewmodelFov,w,h,frame.Camera);renderer.DrawPovShotEffects(frame,job.ViewmodelFov,w,h,job.Viewmodel);renderer.DrawPovHandVfx(frame,job.ViewmodelFov,w,h,job.Viewmodel);}if(job.FirstPerson)renderer.DrawPovNativeVfx(frame,w,h);break;
     }
     GL.ReadBuffer(ReadBufferMode.ColorAttachment0);raw.Colour[layer]=renderer.ReadbackBgra(w,h);
    }
    finally{renderer.ActiveLayerMask=null;}
   }
   if(RenderPassNames.Layers.Any(l=>NeedsData(job.Settings,l)))
   {
    EnsurePassFramebuffer(w,h);
    foreach(var layer in RenderPassNames.Layers)
    {
     if(!NeedsData(job.Settings,layer))continue;
     GL.BindFramebuffer(FramebufferTarget.Framebuffer,passFramebuffer);GL.DrawBuffer(DrawBufferMode.ColorAttachment0);
     try
     {
      switch(layer)
      {
       case RenderLayer.Everything:renderer.ActiveLayerMask=new(W|P|F|V,Data:true);renderer.Draw(frame,w,h,job.Composition);renderer.DrawNativeVfx(frame);if(fp)renderer.DrawViewmodel(job.Viewmodel,job.ViewmodelFov,w,h,frame.Camera);break;
       case RenderLayer.World:renderer.ActiveLayerMask=new(W,Data:true);renderer.Draw(frame,w,h,job.Composition);break;
       case RenderLayer.Players:renderer.ActiveLayerMask=new(P,W,Data:true);renderer.Draw(frame,w,h,job.Composition);break;
       case RenderLayer.FirstPerson:renderer.ActiveLayerMask=new(F,Data:true);renderer.Draw(frame,w,h,job.Composition);if(fp)renderer.DrawViewmodel(job.Viewmodel,job.ViewmodelFov,w,h,frame.Camera);break;
       // the gun overwrites effect data with its own group, so Effects depth/normal stop under it like the Effects matte
       default:renderer.ActiveLayerMask=new(V,W|P,Data:true);renderer.Draw(frame,w,h,job.Composition);renderer.DrawNativeVfx(frame);if(fp)renderer.DrawViewmodel(job.Viewmodel,job.ViewmodelFov,w,h,frame.Camera);break;
      }
      raw.Data[layer]=ReadPassData(w,h);
     }
     finally{renderer.ActiveLayerMask=null;GL.Enable(EnableCap.Blend);}
    }
   }
   job.Result.TrySetResult(raw);
  }
  catch(Exception error){job.Result.TrySetException(error);throw;}
  finally{renderer.ActiveLayerMask=null;GL.BindFramebuffer(FramebufferTarget.Framebuffer,prior);GL.Viewport(0,0,viewWidth,viewHeight);}
 }
 void EnsurePassFramebuffer(int width,int height)
 {
  if(passFramebuffer!=0&&passWidth==width&&passHeight==height)return;DeletePassFramebuffer();
  int Texture(PixelInternalFormat format,GlPixelFormat pixel,PixelType type){var t=GL.GenTexture();GL.BindTexture(TextureTarget.Texture2D,t);GL.TexImage2D(TextureTarget.Texture2D,0,format,width,height,0,pixel,type,IntPtr.Zero);GL.TexParameter(TextureTarget.Texture2D,TextureParameterName.TextureMinFilter,(int)TextureMinFilter.Nearest);GL.TexParameter(TextureTarget.Texture2D,TextureParameterName.TextureMagFilter,(int)TextureMagFilter.Nearest);return t;}
  passData=Texture(PixelInternalFormat.Rgba32f,GlPixelFormat.Rgba,PixelType.Float);
  passDepth=GL.GenRenderbuffer();GL.BindRenderbuffer(RenderbufferTarget.Renderbuffer,passDepth);GL.RenderbufferStorage(RenderbufferTarget.Renderbuffer,RenderbufferStorage.DepthComponent24,width,height);
  passFramebuffer=GL.GenFramebuffer();GL.BindFramebuffer(FramebufferTarget.Framebuffer,passFramebuffer);
  GL.FramebufferTexture2D(FramebufferTarget.Framebuffer,FramebufferAttachment.ColorAttachment0,TextureTarget.Texture2D,passData,0);
  GL.FramebufferRenderbuffer(FramebufferTarget.Framebuffer,FramebufferAttachment.DepthAttachment,RenderbufferTarget.Renderbuffer,passDepth);GL.DrawBuffer(DrawBufferMode.ColorAttachment0);
  if(GL.CheckFramebufferStatus(FramebufferTarget.Framebuffer)!=FramebufferErrorCode.FramebufferComplete)throw new InvalidOperationException("Render pass data framebuffer is incomplete.");
  passWidth=width;passHeight=height;
 }
 void DeletePassFramebuffer()
 {
  if(passFramebuffer!=0)GL.DeleteFramebuffer(passFramebuffer);if(passData!=0)GL.DeleteTexture(passData);if(passDepth!=0)GL.DeleteRenderbuffer(passDepth);
  passFramebuffer=passData=passDepth=passWidth=passHeight=0;
 }
 static (float[] Data,byte[] Group) ReadPassData(int w,int h)
 {
  var data=new float[w*h*4];var group=new byte[w*h];GL.ReadBuffer(ReadBufferMode.ColorAttachment0);GL.ReadPixels(0,0,w,h,GlPixelFormat.Rgba,PixelType.Float,data);
  // A unit normal's magnitude carries group+1. This keeps one colour attachment, required by dual-source smoke blending.
  for(var i=0;i<group.Length;i++){var k=i*4;if(data[k+3]<0)continue;var length=MathF.Sqrt(data[k]*data[k]+data[k+1]*data[k+1]+data[k+2]*data[k+2]);var tag=(int)MathF.Round(length);if(tag is <1 or >4)continue;group[i]=(byte)tag;data[k]/=tag;data[k+1]/=tag;data[k+2]/=tag;}
  // GL rows run bottom-up; passes are top-down like every exported image
  var flippedData=new float[data.Length];var flippedGroup=new byte[group.Length];
  for(var y=0;y<h;y++){Array.Copy(data,y*w*4,flippedData,(h-1-y)*w*4,w*4);Array.Copy(group,y*w,flippedGroup,(h-1-y)*w,w);}
  return(flippedData,flippedGroup);
 }

 // ---- path traced
 sealed class TracedPassJob(ReplayFrame frame,int width,int height,int samples,Action<int>? progress,CompositionSettings composition,RenderPassSettings settings,Model3D? model,double modelFov)
 {
  public ReplayFrame Frame=>frame;public int Width=>width;public int Height=>height;public int Samples=>samples;public Action<int>? Progress=>progress;public CompositionSettings Composition=>composition;public RenderPassSettings Settings=>settings;
  public Model3D? Model=>model;public double ModelFov=>modelFov;public int Phase;public bool Started;public LookFrame Look=LookFrame.None;
  public readonly TracedPassRaw Raw=new(){Width=width,Height=height};
  public TaskCompletionSource<TracedPassRaw> Result {get;}=new(TaskCreationOptions.RunContinuationsAsynchronously);
 }
 TracedPassJob? tracePasses;bool releaseTracePassAovs;
 internal bool TracePassesBusy=>tracePasses is not null;internal bool TracePassAovsActive=>renderer.TracePassAovs;internal long TracePassAovBytes=>renderer.TracePassAovBytes;internal int TraceSharedWorldMaterialParts=>renderer.TraceSharedWorldMaterialParts;
 async Task<PassFrame> CaptureTracedPassesAsync(ReplayFrame frame,int width,int height,int samples,RenderPassSettings settings,CompositionSettings composition,bool firstPerson,Action<int>? progress,CancellationToken cancellation)
 {
  if(!OutputFraming.Fits(width,height)||samples is <1 or >65536)throw new ArgumentOutOfRangeException(nameof(width),"Unsupported path trace settings.");
  if(traceJob is not null||tracePasses is not null)throw new InvalidOperationException("A path-traced frame is already pending.");
  StopViewportTrace();SetReplayFrame(frame);if(failed)throw new InvalidOperationException("GPU replay pose sampling failed before tracing.");
  var model=firstPerson&&Environment.GetEnvironmentVariable("MVM_RENDER_NO_VIEWMODEL")!="1"?viewmodelVisual.Content:null;
  var job=new TracedPassJob(frame,width,height,samples,progress,composition,settings,model,viewmodelCamera.FieldOfView);tracePasses=job;Invalidate();
  TracedPassRaw raw;try{raw=await job.Result.Task.WaitAsync(cancellation);}catch{if(ReferenceEquals(tracePasses,job))AbandonTracePasses(null);throw;}
  return await Task.Run(()=>TracedPassComposer.Compose(raw,settings),cancellation);
 }
 internal void CancelTracePasses()=>AbandonTracePasses(null);
 // Cancel, GPU failure or shutdown: complete the job and switch the AOV kernel off at once (no GL call: this can run outside the GL
 // callback); the AOV buffer itself is freed at the start of the next GL callback.
 void AbandonTracePasses(Exception? error)
 {
  if(tracePasses is not { } job)return;tracePasses=null;renderer.DisableTracePasses();releaseTracePassAovs=true;
  if(error is null)job.Result.TrySetCanceled();else job.Result.TrySetException(error);
  if(!stopped&&!failed)Invalidate();
 }
 void ReleaseAbandonedTracePasses(){if(!releaseTracePassAovs)return;releaseTracePassAovs=false;if(tracePasses is not {Started:true})renderer.EndTracePasses();}
 void StepTracedPasses(TracedPassJob job)
 {
  using var effects=EffectSwitches.ForFrame(job.Frame.TimeMs);
  try
  {
   var everything=job.Phase==0;
   if(!job.Started){renderer.BeginTrace(job.Width,job.Height);renderer.BeginTracePasses(job.Width,job.Height);renderer.SetTraceDynamics(job.Frame,job.Model,job.ModelFov,job.Composition,everything?-1:1<<GpuWorldRenderer.LayerWorld);job.Started=true;}
   var budget=System.Diagnostics.Stopwatch.StartNew();
   while(renderer.TraceSamplesDone<job.Samples&&!renderer.TraceConverged&&budget.ElapsedMilliseconds<30&&renderer.TraceSample(job.Frame,composition:job.Composition)){}
   job.Progress?.Invoke(renderer.TraceSamplesDone);
   if(renderer.TraceSamplesDone<job.Samples&&!renderer.TraceConverged){Dispatcher.BeginInvoke(new Action(Invalidate),System.Windows.Threading.DispatcherPriority.Background);return;}
   var raw=job.Raw;var s=job.Settings;
   if(everything)
   {
    var resolved=renderer.ResolveTrace(job.Composition);job.Look=TracedLook(job.Frame,job.Composition,resolved,job.Width,job.Height,false);var graded=CompositionProcessor.ApplyBgra(resolved,job.Width,job.Height,job.Composition,job.Look);raw.Graded=graded;
    var shown=(byte[])graded.Clone();AgentKitStates.ApplyBgra(shown,job.Width,job.Height,job.Frame);raw.Everything=CompositionProcessor.ApplyFilm(shown,job.Width,job.Height,job.Composition,job.Frame.TimeMs);
    raw.Aov=renderer.ReadTracePassAovs();raw.Samples=renderer.ReadTraceSampleCounts();raw.TraceMetrics=renderer.TraceMetrics;frameTraceMetrics=raw.TraceMetrics;
    if(RenderPassNames.Layers.Any(l=>l is RenderLayer.Players or RenderLayer.FirstPerson or RenderLayer.Effects&&NeedsColour(s,l)))
    {
     raw.NoEffects=CompositionProcessor.ApplyBgra(renderer.ResolveTraceWithout(raw.Aov,true,false,job.Composition),job.Width,job.Height,job.Composition,job.Look);
     raw.NoAdditive=CompositionProcessor.ApplyBgra(renderer.ResolveTraceWithout(raw.Aov,true,true,job.Composition),job.Width,job.Height,job.Composition,job.Look);
    }
    if(s.HasLayer(RenderLayer.World)){job.Phase=1;job.Started=false;Dispatcher.BeginInvoke(new Action(Invalidate),System.Windows.Threading.DispatcherPriority.Background);return;}
   }
   else{raw.World=CompositionProcessor.ApplyBgra(renderer.ResolveTrace(job.Composition),job.Width,job.Height,job.Composition,job.Look);raw.WorldAov=renderer.ReadTracePassAovs();raw.WorldSamples=renderer.ReadTraceSampleCounts();}
   tracePasses=null;renderer.EndTracePasses();job.Result.TrySetResult(raw);Dispatcher.BeginInvoke(new Action(Invalidate),System.Windows.Threading.DispatcherPriority.Background);
  }
  catch(Exception error){tracePasses=null;renderer.EndTracePasses();job.Result.TrySetException(error);}
 }
}

sealed class TracedPassRaw
{
 public required int Width,Height;
 public byte[]? Everything,Graded,NoEffects,NoAdditive,World;public float[]? Aov,Samples,WorldAov,WorldSamples;public object? TraceMetrics;
}
static class TracedPassComposer
{
 const int V4=GpuWorldRenderer.PassAovVec4*4;
 internal static PassFrame Compose(TracedPassRaw raw,RenderPassSettings settings)
 {
  int w=raw.Width,h=raw.Height,n=w*h;var frame=new PassFrame(w,h){Metrics=raw.TraceMetrics};var aov=raw.Aov!;var samples=raw.Samples!;
  frame.Layer(RenderLayer.Everything).Beauty=raw.Everything;
  var groups=new byte[n*4];for(var i=0;i<n;i++)for(var k=0;k<4;k++)groups[i*4+k]=(byte)Math.Round(Math.Clamp(samples[i]>0?aov[i*V4+k]/samples[i]:0,0,1)*255);frame.EverythingGroups=groups;
  if(settings.HasLayer(RenderLayer.Everything)){var e=frame.Layer(RenderLayer.Everything);(e.Matte,e.Depth,e.Normal,e.Surface)=Reduce(aov,samples,n,-1);}
  foreach(var layer in new[]{RenderLayer.Players,RenderLayer.FirstPerson,RenderLayer.Effects})
  {
   if(!settings.HasLayer(layer))continue;var image=frame.Layer(layer);var g=RenderPassNames.Group(layer);
   var alpha=new float[n];
   for(var i=0;i<n;i++)
   {
    var N=samples[i];var b=i*V4;float cP=aov[b+1],cF=aov[b+2],cV=aov[b+3];
    // alphas normalised for the over stack World < Players < First-person < Effects
    var denominator=layer switch{RenderLayer.Players=>N-cV-cF,RenderLayer.FirstPerson=>N-cV,_=>N};var count=layer switch{RenderLayer.Players=>cP,RenderLayer.FirstPerson=>cF,_=>cV};
    alpha[i]=denominator>.5f?Math.Clamp(count/denominator,0,1):0;
   }
   var matte=new byte[n];var fine=new ushort[n];for(var i=0;i<n;i++){matte[i]=(byte)Math.Round(alpha[i]*255);fine[i]=(ushort)Math.Round(alpha[i]*65535);}image.Matte=matte;image.Matte16=fine;
   if(VisibleColour(settings,layer))
   {
    var cut=raw.NoAdditive!;var beauty=new byte[n*4];
    for(var i=0;i<n;i++)
    {
     var a=alpha[i];
     for(var c=0;c<3;c++)
     {
      double v=cut[i*4+c]*a;
      if(layer==RenderLayer.Effects)v+=Math.Max(0,raw.Graded![i*4+c]-raw.NoEffects![i*4+c]);// effects glows: colour without alpha
      else if(layer==RenderLayer.Players)v+=Math.Max(0,raw.NoEffects![i*4+c]-cut[i*4+c]);
      beauty[i*4+c]=(byte)Math.Clamp(Math.Round(v),0,255);
     }
     beauty[i*4+3]=matte[i];
    }
    if(settings.Has(layer,RenderPass.Beauty))image.Beauty=beauty;
   }
   (_,image.Depth,image.Normal,_)=Reduce(aov,samples,n,g);image.Surface=matte;
  }
  if(settings.HasLayer(RenderLayer.World)&&raw.World is { } world)
  {
   var image=frame.Layer(RenderLayer.World);image.Beauty=settings.Has(RenderLayer.World,RenderPass.Beauty)?world:null;(image.Matte,image.Depth,image.Normal,image.Surface)=Reduce(raw.WorldAov!,raw.WorldSamples!,n,-1);
  }
  return frame;
 }
 static bool VisibleColour(RenderPassSettings s,RenderLayer layer)=>s.Has(layer,RenderPass.Beauty);
 // Coverage of the group's primary surfaces (any group when group<0), its mean planar depth and the mean camera-space normal.
 static (byte[] Matte,float[] Depth,float[] Normal,byte[] Surface) Reduce(float[] aov,float[] samples,int n,int group)
 {
  var matte=new byte[n];var depth=new float[n];var normal=new float[n*3];
  Parallel.For(0,n,i=>
  {
   var b=i*V4;float count,sum;if(group<0){count=aov[b]+aov[b+1]+aov[b+2]+aov[b+3];sum=aov[b+4]+aov[b+5]+aov[b+6]+aov[b+7];}else{count=aov[b+group];sum=aov[b+4+group];}
   matte[i]=(byte)Math.Round(Math.Clamp(samples[i]>0?count/samples[i]:0,0,1)*255);depth[i]=count>0?sum/count:float.PositiveInfinity;
   double x=aov[b+8],y=aov[b+9],z=aov[b+10];var len=Math.Sqrt(x*x+y*y+z*z);if(count>0&&len>1e-9){normal[i*3]=(float)(x/len);normal[i*3+1]=(float)(y/len);normal[i*3+2]=(float)(z/len);}
  });
  return(matte,depth,normal,(byte[])matte.Clone());
 }
}
