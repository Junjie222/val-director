using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Media.Media3D;
using OpenTK.Graphics.OpenGL4;
using GlPixelFormat=OpenTK.Graphics.OpenGL4.PixelFormat;

namespace ValorantMvm;

// Actual 1P geometry, actual native weapon lens, explicit focus action and world/gun depth; no synthetic gun card.
public static class PovDofVerification
{
 static IEnumerable<T> Find<T>(DependencyObject node)where T:DependencyObject{if(node is T value)yield return value;foreach(var child in LogicalTreeHelper.GetChildren(node).OfType<DependencyObject>())foreach(var found in Find<T>(child))yield return found;}
 static void Save(byte[] pixels,int width,int height,string path){var image=BitmapSource.Create(width,height,96,96,PixelFormats.Bgra32,null,pixels,width*4);var encoder=new PngBitmapEncoder();encoder.Frames.Add(BitmapFrame.Create(image));using var file=File.Create(path);encoder.Save(file);}
 public static async Task RunAsync(string root,string snapshot)
 {
  if(Directory.Exists(root)||File.Exists(root))throw new IOException("POV DOF output must be new.");if(!NativePlacement.Offscreen)throw new InvalidOperationException("Run with MVM_OFFSCREEN=1.");Directory.CreateDirectory(root);Environment.SetEnvironmentVariable("MVM_PROFILE_GPU_VIEWMODEL","1");
  var checks=new List<string>();var records=new List<object>();void Require(bool value,string message){if(!value)throw new InvalidDataException(message);checks.Add(message);}
  foreach(var map in new[]{"Corrode","Pearl"})
  {
   var folder=Path.Combine(root,map.ToLowerInvariant());Directory.CreateDirectory(folder);var sandbox=Path.Combine(folder,"sandbox");var store=new CineProjectStore(Path.Combine(sandbox,"Projects"),Path.Combine(sandbox,"recent-projects.json"));Directory.CreateDirectory(store.ProjectsFolder);Keybinds.StorageFolder=Path.Combine(sandbox,"keybinds");LookPresets.Folder=Path.Combine(sandbox,"presets");
   var pack=ReplayPacks.All.First(p=>p.MapName==map);ReplayPacks.Activate(pack);CineProjectSession session;
   if(map=="Corrode"){var copy=Path.Combine(store.ProjectsFolder,"Favorite copy.mvmcine");File.Copy(snapshot,copy);session=store.Open(copy);}
   else session=StudioStartup.CreateProject(store,store.ProjectsFolder,"Pearl POV focus",pack.ReplayPath);
   var w=await StudioLauncher.CreateAsync(pack.ReplayPath,store,session);w.ShowActivated=false;w.ShowInTaskbar=false;w.WindowStartupLocation=WindowStartupLocation.Manual;w.Left=NativePlacement.Left;w.Top=NativePlacement.Top;w.Width=1600;w.Height=930;w.Show();
   try
   {
    for(var i=0;i<1200&&w.Gpu.RenderCallbacks<2&&w.GpuFailure is null;i++)await Task.Delay(50);Require(w.GpuFailure is null&&w.Gpu.RenderCallbacks>=2,map+": actual native replay viewport is ready.");
    RenderSettings.Quality=0;RenderSettings.Size=0;RenderSettings.OutputFolder=Path.Combine(folder,"renders");RenderSettings.OpenFolderWhenDone=false;w.SetViewportMode(ViewportDisplayMode.Lit);w.SelectTab(1);w.SelectPlayer(w.MatchForChecks.RecordingPlayer);w.SeekTo(map=="Corrode"?286263:508762);
    async Task Settle(){var start=w.Gpu.RenderCallbacks;w.Gpu.Invalidate();for(var i=0;i<100&&w.Gpu.RenderCallbacks<start+2;i++)await Task.Delay(30);}
    await Settle();var frame=w.Current!;Require(frame.FirstPersonWeapon&&w.Gpu.ViewmodelContent is not null,map+": real first-person weapon is present.");var favorite=RenderSettings.CaptureComposition();var model=w.Gpu.ViewmodelContent!;var fov=w.Gpu.ViewmodelFov;
    if(map=="Corrode")Require(Math.Abs(fov-71.6)<.001,"Corrode: focus picking respects the saved 71.6-degree weapon lens.");
    var lens=favorite with{DepthOfField=true,AutoFocus=true,ApertureFStop=2.8,BlurStrength=1,PreviewEnabled=true,CustomFog=true,FogEnabled=false,ShaftAmount=0,DustAmount=0,Clouds=false,Weather=0,CustomLighting=false,Night=0,ExposureEv=0,Temperature=0,Tint=0,Contrast=1,Saturation=1,Bloom=0,Vignette=0,LetterboxAspect=0,GrainAmount=0,ChromaticAberration=0,LensFlare=false};
    w.SetCompositionForChecks(lens);await Settle();w.Composition.RefreshGunFocusAvailability();var button=Find<Button>(w.Composition).Single(b=>b.Name=="CompositionFocusGun");Require(button.IsEnabled,map+": Focus gun is available in Player camera.");button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
    for(var i=0;i<200&&RenderSettings.Composition.AutoFocus;i++)await Task.Delay(20);var manual=RenderSettings.CaptureComposition();Require(!manual.AutoFocus&&manual.FocusDistanceCm is >10 and <150,map+": Focus gun switches to reachable manual centimetre focus.");
    var focus=manual.FocusDistanceCm;var direct=await w.Gpu.PickGunFocusAsync();Require(direct is{} cm&&Math.Abs(cm-focus)<.001,map+": the native action uses the actual visible model depth pick.");
    var field=w.Composition.FieldForChecks("CompositionFocusDistance");Require(Math.Abs(field.Value-focus/100)<1e-8,map+": manual focus field retains the exact selected value.");
    const int width=960,height=540;var capture=await w.Gpu.RunOnGlForChecksAsync(r=>r.CapturePovDofForChecks(frame,model,fov,width,height,manual));Save(capture.Sharp,width,height,Path.Combine(folder,"pov-lens-off.png"));Save(capture.Blurred,width,height,Path.Combine(folder,"pov-gun-focus-lit.png"));Save(capture.Zebra,width,height,Path.Combine(folder,"pov-gun-focus-zebra.png"));
    var gunFocused=0;var gunPeak=0;var background=0;long backgroundDifference=0;var gunPixels=0;
    for(var i=0;i<capture.GunDepthCm.Length;i++)
    {
     var k=i*4;var difference=Math.Max(Math.Abs(capture.Sharp[k]-capture.Blurred[k]),Math.Max(Math.Abs(capture.Sharp[k+1]-capture.Blurred[k+1]),Math.Abs(capture.Sharp[k+2]-capture.Blurred[k+2])));
     if(double.IsFinite(capture.GunDepthCm[i])){gunPixels++;if(Math.Abs(LookLens.CocWidthFraction(capture.GunDepthCm[i],focus,frame.Camera.Fov,manual.ApertureFStop,manual.BlurStrength)*width)<=.5){gunFocused++;gunPeak=Math.Max(gunPeak,difference);}}
     else if(Math.Abs(LookLens.CocWidthFraction(capture.WorldDepthCm[i],focus,frame.Camera.Fov,manual.ApertureFStop,manual.BlurStrength)*width)>1){background++;backgroundDifference+=difference;}
    }
    Require(gunPixels>1000&&gunFocused>500&&gunPeak<=1,map+": actual focused weapon surfaces retain sharp detail within one byte.");Require(background>width*height/20&&backgroundDifference/(double)background>.1,map+": actual background detail blurs while the weapon focus plane stays sharp.");
    var fast=await w.Gpu.CaptureExportFrameAsync(frame,width,height,CancellationToken.None,true,null,manual);Save(fast,width,height,Path.Combine(folder,"pov-gun-focus-fast.png"));
    if(map=="Corrode"){var favoriteAuto=await w.Gpu.CaptureExportFrameAsync(frame,width,height,CancellationToken.None,true,null,favorite);Save(favoriteAuto,width,height,Path.Combine(folder,"favorite-look-centre-focus-fast.png"));}
    var favoriteManual=favorite with{DepthOfField=true,AutoFocus=false,FocusDistanceCm=focus};var favoriteFast=await w.Gpu.CaptureExportFrameAsync(frame,width,height,CancellationToken.None,true,null,favoriteManual);Save(favoriteFast,width,height,Path.Combine(folder,"favorite-look-gun-focus-fast.png"));
    records.Add(new{Map=map,frame.TimeMs,frame.Player,frame.Camera,ViewmodelFov=fov,FocusCm=focus,Aperture=manual.ApertureFStop,manual.BlurStrength,GunPixels=gunPixels,GunFocusedPixels=gunFocused,GunFocusedPeakDifference=gunPeak,BackgroundPixels=background,BackgroundMeanDifference=backgroundDifference/(double)background,OriginalFavoriteAutoFocus=favorite.AutoFocus,OriginalFavoriteIgnoredManualCm=favorite.FocusDistanceCm,OriginalFavoriteAperture=favorite.ApertureFStop,OriginalFavoriteStrength=favorite.BlurStrength});
   }
   finally{w.AbortOpen();}
  }
  File.WriteAllText(Path.Combine(root,"verification.json"),JsonSerializer.Serialize(new{Complete=true,Checks=checks,NativePov=records},new JsonSerializerOptions{WriteIndented=true}));
 }
}

sealed partial class GpuWorldRenderer
{
 internal sealed record PovDofCapture(byte[] Sharp,byte[] Blurred,byte[] Zebra,double[] WorldDepthCm,double[] GunDepthCm);
 internal PovDofCapture CapturePovDofForChecks(ReplayFrame frame,Model3D model,double modelFov,int width,int height,CompositionSettings settings)
 {
  GL.GetInteger(GetPName.DrawFramebufferBinding,out var draw);GL.GetInteger(GetPName.ReadFramebufferBinding,out var read);var viewport=new int[4];GL.GetInteger(GetPName.Viewport,viewport);var target=Target("pov-dof-check",width,height,PixelInternalFormat.Rgba8);var depth=GL.GenRenderbuffer();
  try
  {
   GL.BindFramebuffer(FramebufferTarget.Framebuffer,target.Framebuffer);GL.BindRenderbuffer(RenderbufferTarget.Renderbuffer,depth);GL.RenderbufferStorage(RenderbufferTarget.Renderbuffer,RenderbufferStorage.DepthComponent24,width,height);GL.FramebufferRenderbuffer(FramebufferTarget.Framebuffer,FramebufferAttachment.DepthAttachment,RenderbufferTarget.Renderbuffer,depth);GL.DrawBuffer(DrawBufferMode.ColorAttachment0);GL.ReadBuffer(ReadBufferMode.ColorAttachment0);
   Draw(frame,width,height,settings);var world=new float[width*height];GL.ReadPixels(0,0,width,height,GlPixelFormat.DepthComponent,PixelType.Float,world);DrawViewmodel(model,modelFov,width,height,frame.Camera);var gun=new float[world.Length];GL.ReadPixels(0,0,width,height,GlPixelFormat.DepthComponent,PixelType.Float,gun);var sharp=ReadbackBgra(width,height);
   Draw(frame,width,height,settings);ApplyRasterLens(width,height,frame.Camera,settings,frame.TimeMs);CaptureFocusDepth(width,height,3,settings);DrawViewmodel(model,modelFov,width,height,frame.Camera);ApplyRasterViewmodelLens(width,height,frame.Camera,settings);var blurred=ReadbackBgra(width,height);DrawFocusAid(width,height,3,frame.Camera,settings,false,width);var zebra=ReadbackBgra(width,height);var worldCm=new double[world.Length];var gunCm=new double[gun.Length];
   for(var y=0;y<height;y++)for(var x=0;x<width;x++){var at=(height-1-y)*width+x;var i=y*width+x;var wd=world[at];var gd=gun[at];worldCm[i]=wd>=1?double.PositiveInfinity:100000d/(50001-(wd*2d-1)*49999);gunCm[i]=gd>=1?double.PositiveInfinity:100d/(1000.05-(gd*2d-1)*999.95);}
   return new(sharp,blurred,zebra,worldCm,gunCm);
  }
  finally{GL.BindFramebuffer(FramebufferTarget.Framebuffer,target.Framebuffer);GL.FramebufferRenderbuffer(FramebufferTarget.Framebuffer,FramebufferAttachment.DepthAttachment,RenderbufferTarget.Renderbuffer,0);GL.DeleteRenderbuffer(depth);GL.BindFramebuffer(FramebufferTarget.DrawFramebuffer,draw);GL.BindFramebuffer(FramebufferTarget.ReadFramebuffer,read);GL.Viewport(viewport[0],viewport[1],viewport[2],viewport[3]);}
 }
}
