using System.Text.Json;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Media.Media3D;
using OpenTK.Graphics.OpenGL4;
namespace ValorantMvm;

// Uses the production DrawViewmodel pass with crossing opaque/glass parts. A
// mesh-count assertion cannot detect transparent geometry incorrectly writing depth.
internal static class ViewmodelTransparencyVerification
{
 const int Width=256,Height=256;
 static GeometryModel3D Plate(double x,double left,double right,double bottom,double top,Material material)
 {
  var mesh=new MeshGeometry3D{Positions=new Point3DCollection{new(x,left,bottom),new(x,right,bottom),new(x,right,top),new(x,left,top)},Normals=new Vector3DCollection{new(-1,0,0),new(-1,0,0),new(-1,0,0),new(-1,0,0)},TriangleIndices=new Int32Collection{0,1,2,0,2,3}};
  mesh.Freeze();var part=new GeometryModel3D(mesh,material){BackMaterial=material};part.Freeze();return part;
 }
 static Material Paint(byte alpha,byte red,byte green,byte blue)
 {var brush=new SolidColorBrush(Color.FromArgb(alpha,red,green,blue));brush.Freeze();var material=new EmissiveMaterial(brush);material.Freeze();return material;}
 static void Png(byte[] pixels,string path)
 =>Png(pixels,Width,Height,path);
 static void Png(byte[] pixels,int width,int height,string path)
 {var image=BitmapSource.Create(width,height,96,96,PixelFormats.Bgra32,null,pixels,width*4);var encoder=new PngBitmapEncoder();encoder.Frames.Add(BitmapFrame.Create(image));NativeStage.WriteAtomicFile(path,encoder.Save);}
 sealed record DifferenceStats(int BeforeWidth,int BeforeHeight,int AfterWidth,int AfterHeight,bool SameSize,int? ChangedPixels,int MaximumChannelDelta,double? MeanAbsoluteRgbaDelta,int[]? Bounds);
 static DifferenceStats Difference((byte[] Pixels,int Width,int Height) a,(byte[] Pixels,int Width,int Height) b)
 {
  var sameSize=a.Width==b.Width&&a.Height==b.Height;var changed=0;long delta=0;var max=0;var minX=a.Width;var minY=a.Height;var maxX=-1;var maxY=-1;
  if(sameSize)for(var y=0;y<a.Height;y++)for(var x=0;x<a.Width;x++){var at=(y*a.Width+x)*4;var d=0;for(var c=0;c<4;c++){var channel=Math.Abs(a.Pixels[at+c]-b.Pixels[at+c]);d+=channel;max=Math.Max(max,channel);}if(d>0){changed++;minX=Math.Min(minX,x);minY=Math.Min(minY,y);maxX=Math.Max(maxX,x);maxY=Math.Max(maxY,y);delta+=d;}}
  return new(a.Width,a.Height,b.Width,b.Height,sameSize,sameSize?changed:null,max,sameSize?delta/(4d*a.Width*a.Height):null,changed>0?new[]{minX,minY,maxX,maxY}:null);
 }
 static int[] Pixel(byte[] image,int x,int y){var p=(y*Width+x)*4;return [image[p+2],image[p+1],image[p],image[p+3]];}
 internal static async Task RunAsync(StudioWindow window,string directory)
 {
  if(File.Exists(directory)||Directory.Exists(directory))throw new IOException("Transparency verification output must be new.");
  if(!NativePlacement.Offscreen||window.IsPlaying||window.IsRendering||window.Gpu.TraceBusy||RenderSettings.PathTraced)throw new InvalidOperationException("Run the transparency check in a paused, idle offscreen studio with Draft raster output.");
  // A preceding dialog close or timeline lane toggle may still have a layout
  // pass queued. Establish the final live surface before taking its baseline.
  window.UpdateLayout();await PlayerVisibilityVerification.Settle(window);
  Directory.CreateDirectory(directory);var checks=new List<string>();void Check(bool pass,string label){if(!pass)throw new InvalidDataException(label);checks.Add(label);}
  using var cancellation=new CancellationTokenSource(TimeSpan.FromMinutes(2));var scene=window.Gpu.SourceScene;var frame=window.Current??throw new InvalidOperationException("A replay frame is required.");var model=window.Gpu.ViewmodelContent;var fov=window.Gpu.ViewmodelFov;var composition=RenderSettings.CaptureComposition();
  var opaqueBlue=Paint(255,0,0,255);var opaqueWhite=Paint(255,255,255,255);var farRed=Paint(128,255,0,0);var nearGreen=Paint(128,0,255,0);
  var background=Plate(100,-50,50,-50,50,opaqueBlue);var occluder=Plate(60,12,28,-8,8,opaqueWhite);var red=Plate(90,-45,45,-45,45,farRed);var green=Plate(80,-40,40,-40,40,nearGreen);
  Model3DGroup Group(params Model3D[] parts){var group=new Model3DGroup();foreach(var part in parts)group.Children.Add(part);group.Freeze();return group;}
  // Both lists deliberately put transparent geometry before the opaque surface.
  // The second also reverses the far/near glass submission order.
  var first=Group(green,red,background,occluder);var second=Group(red,green,occluder,background);
  scene.GpuBlendMaterials.Add(farRed);scene.GpuBlendMaterials.Add(nearGreen);scene.GpuOpaqueAlphaMaterials.Add(opaqueBlue);scene.GpuOpaqueAlphaMaterials.Add(opaqueWhite);
  byte[]? a=null,b=null;object? stats=null;
  try
  {
   var before=await window.Gpu.CaptureGpuPixelsAsync().WaitAsync(cancellation.Token);
   var beforeRepeat=await window.Gpu.CaptureGpuPixelsAsync().WaitAsync(cancellation.Token);
   Png(before.Pixels,before.Width,before.Height,Path.Combine(directory,"live-before.png"));Png(beforeRepeat.Pixels,beforeRepeat.Width,beforeRepeat.Height,Path.Combine(directory,"live-before-repeat.png"));
   const int exportWidth=640,exportHeight=360;var exportBefore=await window.Gpu.CaptureExportFrameAsync(frame,exportWidth,exportHeight,cancellation.Token,frame.FirstPersonWeapon,composition:composition);Png(exportBefore,exportWidth,exportHeight,Path.Combine(directory,"export-before.png"));
   a=await window.Gpu.CaptureViewmodelTransparencyForChecksAsync(first,Width,Height,cancellation.Token);
   b=await window.Gpu.CaptureViewmodelTransparencyForChecksAsync(second,Width,Height,cancellation.Token);
   Png(a,Path.Combine(directory,"near-before-far.png"));Png(b,Path.Combine(directory,"far-before-near.png"));
   Check(a.SequenceEqual(b),"Reversing source glass/opaque submission order produces the same GPU pixels.");
   var center=Pixel(a,128,128);Check(Math.Abs(center[0]-64)<=2&&Math.Abs(center[1]-128)<=2&&Math.Abs(center[2]-63)<=2,"Two 128/255 glass cards composite red then green over the opaque blue receiver.");
   var front=Pixel(a,85,128);Check(front.Take(3).All(v=>v>=253),"An opaque foreground part occludes both glass cards regardless of source order.");
   var after=await window.Gpu.CaptureGpuPixelsAsync().WaitAsync(cancellation.Token);
   var afterRepeat=await window.Gpu.CaptureGpuPixelsAsync().WaitAsync(cancellation.Token);
   Png(after.Pixels,after.Width,after.Height,Path.Combine(directory,"live-after.png"));Png(afterRepeat.Pixels,afterRepeat.Width,afterRepeat.Height,Path.Combine(directory,"live-after-repeat.png"));
   var exportAfter=await window.Gpu.CaptureExportFrameAsync(frame,exportWidth,exportHeight,cancellation.Token,frame.FirstPersonWeapon,composition:composition);Png(exportAfter,exportWidth,exportHeight,Path.Combine(directory,"export-after.png"));
   var baseline=Difference(before,beforeRepeat);var restoration=Difference(before,after);var afterVariation=Difference(after,afterRepeat);var exportRestoration=Difference((exportBefore,exportWidth,exportHeight),(exportAfter,exportWidth,exportHeight));
   NativeStage.WriteAtomicFile(Path.Combine(directory,"live-restoration-diagnostics.json"),stream=>JsonSerializer.Serialize(stream,new{BeforeRepeat=baseline,Restoration=restoration,SettledRestoration=Difference(beforeRepeat,afterRepeat),AfterRepeat=afterVariation,ExportRestoration=exportRestoration,FrameUnchanged=window.Current==frame,ViewmodelUnchanged=ReferenceEquals(window.Gpu.ViewmodelContent,model),FovBefore=fov,FovAfter=window.Gpu.ViewmodelFov,CompositionUnchanged=RenderSettings.Composition==composition},new JsonSerializerOptions{WriteIndented=true}));
   Check(exportBefore.SequenceEqual(exportAfter),"The deterministic raster export restores byte-identical pixels with the same replay camera, selected viewmodel, native 1P FOV and composition.");
   // Actual offscreen live MSAA readback already varied before the fixture by
   // one code value in 76 of 526048 pixels. Bound that observed live path noise;
   // exact restoration is established independently by the export above.
   bool LiveNoiseOnly(DifferenceStats d)=>d.SameSize&&d.MaximumChannelDelta<=1&&d.ChangedPixels is{} changed&&changed<=d.BeforeWidth*d.BeforeHeight*.001;
   Check(LiveNoiseOnly(baseline)&&LiveNoiseOnly(restoration)&&LiveNoiseOnly(afterVariation),"Live restoration stays within one channel code value and 0.1% of pixels, including the independent pre-fixture baseline variation.");
   Check(window.Current==frame&&ReferenceEquals(window.Gpu.ViewmodelContent,model)&&window.Gpu.ViewmodelFov==fov&&RenderSettings.Composition==composition,"Replay frame, selected viewmodel, 1P FOV and composition remain unchanged.");
   stats=new{CenterRgba=center,OpaqueForegroundRgba=front,Width,Height,LiveWidth=after.Width,LiveHeight=after.Height,ExportWidth=exportWidth,ExportHeight=exportHeight,ReplayTimeMs=frame.TimeMs,WorldCamera=frame.Camera,NativeFirstPersonFov=fov,Composition=composition,ExportRestoration=exportRestoration,LiveRestoration=restoration,LiveBaseline=baseline};
  }
  finally{scene.GpuBlendMaterials.Remove(farRed);scene.GpuBlendMaterials.Remove(nearGreen);scene.GpuOpaqueAlphaMaterials.Remove(opaqueBlue);scene.GpuOpaqueAlphaMaterials.Remove(opaqueWhite);window.Gpu.Invalidate();}
  NativeStage.WriteAtomicFile(Path.Combine(directory,"verification.json"),stream=>JsonSerializer.Serialize(stream,new{Passed=true,Checks=checks,Stats=stats,Scope="Actual production GPU DrawViewmodel ordering and depth-write behavior. Synthetic colours isolate compositing; native proprietary glass/refraction graphs remain outside this check."},new JsonSerializerOptions{WriteIndented=true}));
 }
}

sealed partial class GpuWorldRenderer
{
 internal byte[] CaptureViewmodelTransparencyForChecks(Model3D model,int width,int height)
 {
  if(width!=256||height!=256)throw new ArgumentOutOfRangeException(nameof(width));
  GL.GetInteger(GetPName.DrawFramebufferBinding,out var draw);GL.GetInteger(GetPName.ReadFramebufferBinding,out var read);GL.GetInteger(GetPName.CurrentProgram,out var priorProgram);GL.GetInteger(GetPName.VertexArrayBinding,out var priorVao);GL.GetInteger(GetPName.ActiveTexture,out var activeTexture);GL.GetInteger(GetPName.RenderbufferBinding,out var priorRenderbuffer);GL.GetInteger(GetPName.DepthFunc,out var depthFunction);
  GL.GetInteger(GetPName.BlendSrcRgb,out var srcRgb);GL.GetInteger(GetPName.BlendDstRgb,out var dstRgb);GL.GetInteger(GetPName.BlendSrcAlpha,out var srcAlpha);GL.GetInteger(GetPName.BlendDstAlpha,out var dstAlpha);
  var viewport=new int[4];GL.GetInteger(GetPName.Viewport,viewport);var clear=new float[4];GL.GetFloat(GetPName.ColorClearValue,clear);GL.GetBoolean(GetPName.DepthWritemask,out bool depthWrite);
  var caps=new[]{EnableCap.DepthTest,EnableCap.CullFace,EnableCap.Blend,EnableCap.ScissorTest,EnableCap.FramebufferSrgb,EnableCap.Dither};var enabled=caps.Select(GL.IsEnabled).ToArray();
  GL.ActiveTexture(TextureUnit.Texture0);GL.GetInteger(GetPName.TextureBinding2D,out var priorTexture0);GL.ActiveTexture(TextureUnit.Texture1);GL.GetInteger(GetPName.TextureBinding2D,out var priorTexture1);
  int framebuffer=0,texture=0,depth=0;
  try
  {
   texture=GL.GenTexture();GL.ActiveTexture(TextureUnit.Texture0);GL.BindTexture(TextureTarget.Texture2D,texture);GL.TexImage2D(TextureTarget.Texture2D,0,PixelInternalFormat.Rgba8,width,height,0,OpenTK.Graphics.OpenGL4.PixelFormat.Rgba,PixelType.UnsignedByte,IntPtr.Zero);GL.TexParameter(TextureTarget.Texture2D,TextureParameterName.TextureMinFilter,(int)TextureMinFilter.Nearest);GL.TexParameter(TextureTarget.Texture2D,TextureParameterName.TextureMagFilter,(int)TextureMagFilter.Nearest);
   depth=GL.GenRenderbuffer();GL.BindRenderbuffer(RenderbufferTarget.Renderbuffer,depth);GL.RenderbufferStorage(RenderbufferTarget.Renderbuffer,RenderbufferStorage.DepthComponent24,width,height);
   framebuffer=GL.GenFramebuffer();GL.BindFramebuffer(FramebufferTarget.Framebuffer,framebuffer);GL.FramebufferTexture2D(FramebufferTarget.Framebuffer,FramebufferAttachment.ColorAttachment0,TextureTarget.Texture2D,texture,0);GL.FramebufferRenderbuffer(FramebufferTarget.Framebuffer,FramebufferAttachment.DepthAttachment,RenderbufferTarget.Renderbuffer,depth);if(GL.CheckFramebufferStatus(FramebufferTarget.Framebuffer)!=FramebufferErrorCode.FramebufferComplete)throw new InvalidOperationException("Transparency probe framebuffer is incomplete.");
   foreach(var cap in caps)GL.Disable(cap);GL.Enable(EnableCap.DepthTest);GL.DepthFunc(DepthFunction.Lequal);GL.Enable(EnableCap.Blend);GL.BlendFunc(BlendingFactor.SrcAlpha,BlendingFactor.OneMinusSrcAlpha);GL.DepthMask(true);GL.Viewport(0,0,width,height);GL.ClearColor(0,0,0,1);GL.Clear(ClearBufferMask.ColorBufferBit|ClearBufferMask.DepthBufferBit);
   GL.UseProgram(program);GL.Uniform1(actorEnabledLoc,0);if(volume is not null)GL.Uniform1(volumeLitLoc,0);DrawViewmodel(model,90,width,height);GL.ReadBuffer(ReadBufferMode.ColorAttachment0);var pixels=ReadbackBgra(width,height);GL.GetBoolean(GetPName.DepthWritemask,out bool restoredDepth);if(!restoredDepth)throw new InvalidDataException("Viewmodel transparency left depth writes disabled.");return pixels;
  }
  finally
  {
   GL.BindFramebuffer(FramebufferTarget.DrawFramebuffer,draw);GL.BindFramebuffer(FramebufferTarget.ReadFramebuffer,read);if(framebuffer!=0)GL.DeleteFramebuffer(framebuffer);if(depth!=0)GL.DeleteRenderbuffer(depth);if(texture!=0)GL.DeleteTexture(texture);
   GL.BindRenderbuffer(RenderbufferTarget.Renderbuffer,priorRenderbuffer);GL.ActiveTexture(TextureUnit.Texture0);GL.BindTexture(TextureTarget.Texture2D,priorTexture0);GL.ActiveTexture(TextureUnit.Texture1);GL.BindTexture(TextureTarget.Texture2D,priorTexture1);GL.ActiveTexture((TextureUnit)activeTexture);GL.UseProgram(priorProgram);GL.BindVertexArray(priorVao);GL.DepthFunc((DepthFunction)depthFunction);GL.DepthMask(depthWrite);GL.BlendFuncSeparate((BlendingFactorSrc)srcRgb,(BlendingFactorDest)dstRgb,(BlendingFactorSrc)srcAlpha,(BlendingFactorDest)dstAlpha);GL.ClearColor(clear[0],clear[1],clear[2],clear[3]);for(var i=0;i<caps.Length;i++){if(enabled[i])GL.Enable(caps[i]);else GL.Disable(caps[i]);}GL.Viewport(viewport[0],viewport[1],viewport[2],viewport[3]);ResetDrawState();
  }
 }
}
