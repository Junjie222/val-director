using System.Text.Json;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using OpenTK.Graphics.OpenGL4;
using OpenTK.Wpf;
using GlPixelFormat=OpenTK.Graphics.OpenGL4.PixelFormat;

namespace ValorantMvm;

// A short, asset-free GPU regression for the visible Lit feedback. Removing the raster pass, ignoring depth/focus,
// or dropping either air control fails on the rendered pixels, rather than on implementation details.
static class PreviewFeedbackVerification
{
 const int Width=640,Height=360;
 static void Save(string path,byte[] pixels)
 {
  var image=BitmapSource.Create(Width,Height,96,96,PixelFormats.Bgra32,null,pixels,Width*4);
  var encoder=new PngBitmapEncoder();encoder.Frames.Add(BitmapFrame.Create(image));using var file=File.Create(path);encoder.Save(file);
 }
 static double Contrast(byte[] p,int x0,int x1)
 {
  double mean=0,sq=0;var n=0;
  for(var y=45;y<Height-45;y++)for(var x=x0;x<x1;x++){var v=p[(y*Width+x)*4+1];mean+=v;sq+=v*v;n++;}
  return Math.Sqrt(Math.Max(0,sq/n-mean/n*(mean/n)));
 }
 static (int Changed,double Mean,int Peak) Difference(byte[] a,byte[] b,int x0=0,int x1=Width,int y0=0,int y1=Height)
 {
  var changed=0;double sum=0;var peak=0;var n=0;
  for(var y=y0;y<y1;y++)for(var x=x0;x<x1;x++)
  {
   var i=(y*Width+x)*4;var d=Math.Max(Math.Abs(a[i]-b[i]),Math.Max(Math.Abs(a[i+1]-b[i+1]),Math.Abs(a[i+2]-b[i+2])));
   if(d>4)changed++;sum+=d;peak=Math.Max(peak,d);n++;
  }
  return(changed,sum/n,peak);
 }
 public static async Task RunAsync(string root)
 {
  if(Directory.Exists(root)||File.Exists(root))throw new IOException("Preview-feedback output must be a new path.");
  Directory.CreateDirectory(root);var completed=new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
  var control=new GLWpfControl();var window=new Window{Title="Valorant Director isolated preview feedback checks",Content=control,Width=660,Height=400,ShowActivated=false,ShowInTaskbar=false,WindowStartupLocation=WindowStartupLocation.Manual,Left=NativePlacement.Left,Top=NativePlacement.Top};
  var ran=false;var checks=new List<string>();var stats=new Dictionary<string,object>();
  void Require(bool ok,string label){if(!ok)throw new InvalidDataException(label);checks.Add(label);}
  Require(GpuWorldRenderer.InteractiveTraceRows(8,100)==8,"An expensive trace band reduces to the eight-row floor.");
  Require(GpuWorldRenderer.InteractiveTraceRows(8,.01)==64,"A cheap trace band stays within the sixty-four-row cap.");
  Require(GpuWorldRenderer.InteractiveTraceRows(32,12)==16,"Trace band sizing adapts to the six-millisecond target.");
  control.Render+=delta=>
  {
   if(ran)return;ran=true;var framebuffer=0;var color=0;var depth=0;GL.GetInteger(GetPName.DrawFramebufferBinding,out var previous);
   try
   {
    var renderer=new GpuWorldRenderer(new GltfScene());framebuffer=GL.GenFramebuffer();color=GL.GenTexture();depth=GL.GenRenderbuffer();
    GL.BindTexture(TextureTarget.Texture2D,color);GL.TexImage2D(TextureTarget.Texture2D,0,PixelInternalFormat.Rgba8,Width,Height,0,GlPixelFormat.Bgra,PixelType.UnsignedByte,IntPtr.Zero);
    GL.BindFramebuffer(FramebufferTarget.Framebuffer,framebuffer);GL.FramebufferTexture2D(FramebufferTarget.Framebuffer,FramebufferAttachment.ColorAttachment0,TextureTarget.Texture2D,color,0);
    GL.BindRenderbuffer(RenderbufferTarget.Renderbuffer,depth);GL.RenderbufferStorage(RenderbufferTarget.Renderbuffer,RenderbufferStorage.Depth24Stencil8,Width,Height);GL.FramebufferRenderbuffer(FramebufferTarget.Framebuffer,FramebufferAttachment.DepthStencilAttachment,RenderbufferTarget.Renderbuffer,depth);
    Require(GL.CheckFramebufferStatus(FramebufferTarget.Framebuffer)==FramebufferErrorCode.FramebufferComplete,"Synthetic depth/card framebuffer is complete.");
    GL.Viewport(0,0,Width,Height);GL.Disable(EnableCap.FramebufferSrgb);GL.Disable(EnableCap.ScissorTest);GL.Disable(EnableCap.Blend);GL.Disable(EnableCap.DepthTest);GL.DepthMask(true);
    var camera=new CameraPose(0,0,0,0,0,0,50);var off=new CompositionSettings{ShaftAmount=0,DustAmount=0,AutoFocus=false,FocusDistanceCm=100,ApertureFStop=.4};
    float Depth(double cm,double near=1,double far=50000)=>(float)((far+near)/(far-near)-2d*far*near/((far-near)*cm))*.5f+.5f;
    void Fill(bool checker,bool cards,bool blockSun=false,bool foreground=false)
    {
     GL.BindFramebuffer(FramebufferTarget.Framebuffer,framebuffer);GL.BindTexture(TextureTarget.Texture2D,color);var p=new byte[Width*Height*4];
     for(var y=0;y<Height;y++)for(var x=0;x<Width;x++){var i=(y*Width+x)*4;var c=checker?((x/4+y/4)%2==0?35:225):35;p[i]=p[i+1]=p[i+2]=(byte)c;p[i+3]=255;}
     GL.TexSubImage2D(TextureTarget.Texture2D,0,0,0,Width,Height,GlPixelFormat.Bgra,PixelType.UnsignedByte,p);GL.DepthMask(true);GL.Disable(EnableCap.ScissorTest);GL.ClearDepth(blockSun?Depth(2000):1);GL.Clear(ClearBufferMask.DepthBufferBit);
     if(cards){GL.Enable(EnableCap.ScissorTest);for(var k=0;k<3;k++){GL.Scissor(k*Width/3,0,(k+1)*Width/3-k*Width/3,Height);GL.ClearDepth(Depth(k==0?24:k==1?100:1500));GL.Clear(ClearBufferMask.DepthBufferBit);}GL.Disable(EnableCap.ScissorTest);}
     if(foreground){GL.Enable(EnableCap.ScissorTest);GL.Scissor(Width/3,Height/3,Width/3,Height/3);GL.ClearDepth(Depth(20));GL.Clear(ClearBufferMask.DepthBufferBit);GL.Disable(EnableCap.ScissorTest);}
    }
    byte[] Render(CompositionSettings s,long time=1000){renderer.ApplyRasterLens(Width,Height,camera,s,time);GL.BindFramebuffer(FramebufferTarget.Framebuffer,framebuffer);return renderer.ReadbackBgra(Width,Height);}
    float[] DepthPixels(){var z=new float[Width*Height];GL.ReadPixels(0,0,Width,Height,GlPixelFormat.DepthComponent,PixelType.Float,z);return z;}
    Fill(true,true);var sharp=Render(off);Fill(true,true);var worldDepth=DepthPixels();var blurred=Render(off with{DepthOfField=true});
    Require(DepthPixels().SequenceEqual(worldDepth),"Lit DOF preserves every world-depth pixel for the focus aid and later rendering.");
    Save(Path.Combine(root,"dof-off.png"),sharp);Save(Path.Combine(root,"dof-on.png"),blurred);
    var nearOff=Contrast(sharp,40,175);var nearOn=Contrast(blurred,40,175);var farOff=Contrast(sharp,465,600);var farOn=Contrast(blurred,465,600);var focus=Difference(sharp,blurred,255,385,45,315);
    stats["Dof"]=new{NearContrastOff=nearOff,NearContrastOn=nearOn,FarContrastOff=farOff,FarContrastOn=farOn,FocusMeanError=focus.Mean};
    Require(nearOn<nearOff*.65&&farOn<farOff*.65,$"Lit DOF visibly reduces near/far detail contrast (near {nearOff:0.0}->{nearOn:0.0}, far {farOff:0.0}->{farOn:0.0}).");
    Require(focus.Mean<.5,"Lit DOF retains detail on the physical focus plane.");
    Fill(true,true);var hiddenLook=Render(off with{DepthOfField=true,PreviewEnabled=false});Require(hiddenLook.SequenceEqual(sharp),"Hiding the Look preview disables lens blur.");
    Fill(true,true);var stopped=Render(off with{DepthOfField=true,ApertureFStop=32});Require(Contrast(stopped,465,600)>farOn*1.3,"Stopping down the physical aperture reduces the Lit blur.");
    Fill(true,true);var automatic=Render(off with{DepthOfField=true,AutoFocus=true,FocusDistanceCm=1500});Require(Difference(blurred,automatic).Mean<1,"Raster autofocus uses the centre world depth, matching manual focus at that plane.");
    // Live motion blur: a turn smears everything along its movement, a sideways step only what is near, and the depth stays as it was.
    byte[] Smear(CameraPose from,double strength=1){Fill(true,true);renderer.DrawLiveMotionBlur(Width,Height,new(from,camera,1/60d,[]),strength);GL.BindFramebuffer(FramebufferTarget.Framebuffer,framebuffer);return renderer.ReadbackBgra(Width,Height);}
    var turned=Smear(camera with{Yaw=-1.5});Require(DepthPixels().SequenceEqual(worldDepth),"Live motion blur leaves the world depth alone.");var (_,sideways,_)=LiveMotion.Axes(camera);
    var stepped=Smear(camera with{X=-sideways.X*1.2,Y=-sideways.Y*1.2,Z=-sideways.Z*1.2});var faint=Smear(camera with{Yaw=-1.5},.25);Save(Path.Combine(root,"motion-turn.png"),turned);Save(Path.Combine(root,"motion-step.png"),stepped);Save(Path.Combine(root,"motion-turn-quarter.png"),faint);
    stats["LiveMotion"]=new{NearOff=nearOff,NearTurn=Contrast(turned,40,175),FarTurn=Contrast(turned,465,600),NearStep=Contrast(stepped,40,175),FarStep=Contrast(stepped,465,600),FarQuarter=Contrast(faint,465,600)};
    Require(Contrast(turned,40,175)<nearOff*.5&&Contrast(turned,465,600)<farOff*.5,"A turning camera blurs near and far alike.");
    Require(Contrast(stepped,40,175)<nearOff*.5&&Contrast(stepped,465,600)>farOff*.9,"A camera moving sideways blurs what is near and leaves the distance sharp.");
    Require(Contrast(faint,465,600)>Contrast(turned,465,600)*1.2,"A lower strength blurs less.");
    Fill(true,true);renderer.ResetLiveMotion();var stillFrame=renderer.ReadbackBgra(Width,Height);renderer.DrawLiveMotionBlur(Width,Height,new(camera,camera,1/60d,[]),1);GL.BindFramebuffer(FramebufferTarget.Framebuffer,framebuffer);Require(renderer.ReadbackBgra(Width,Height).SequenceEqual(stillFrame),"Without movement every pixel stays the same.");
    byte[] GunPass(bool autoFocus,out byte[] before,double worldFov=50,double aperture=.4,double focusCm=100,double gunCm=24)
    {
     var setting=off with{DepthOfField=true,AutoFocus=autoFocus,ApertureFStop=aperture,FocusDistanceCm=autoFocus?1500:focusCm};var gunCamera=camera with{Fov=worldFov};Fill(true,true);renderer.ApplyRasterLens(Width,Height,gunCamera,setting,1000);
     // DrawViewmodel clears the world depth, then places only the near-field gun in its .05..1000 cm projection.
     GL.BindFramebuffer(FramebufferTarget.Framebuffer,framebuffer);GL.Disable(EnableCap.ScissorTest);GL.DepthMask(true);GL.ClearDepth(1);GL.Clear(ClearBufferMask.DepthBufferBit);
     const int gx=220,gy=20,gw=200,gh=120;var gun=new byte[gw*gh*4];for(var y=0;y<gh;y++)for(var x=0;x<gw;x++){var i=(y*gw+x)*4;var c=(x/4+y/4)%2==0?35:225;gun[i]=gun[i+1]=gun[i+2]=(byte)c;gun[i+3]=255;}
     GL.BindTexture(TextureTarget.Texture2D,color);GL.TexSubImage2D(TextureTarget.Texture2D,0,gx,gy,gw,gh,GlPixelFormat.Bgra,PixelType.UnsignedByte,gun);
     GL.Enable(EnableCap.ScissorTest);GL.Scissor(gx,gy,gw,gh);GL.ClearDepth(Depth(gunCm,.05,1000));GL.Clear(ClearBufferMask.DepthBufferBit);GL.Disable(EnableCap.ScissorTest);
     before=renderer.ReadbackBgra(Width,Height);renderer.ApplyRasterViewmodelLens(Width,Height,gunCamera,setting);return renderer.ReadbackBgra(Width,Height);
    }
    var blurredGun=GunPass(false,out var sharpGun);Save(Path.Combine(root,"viewmodel-dof-off.png"),sharpGun);Save(Path.Combine(root,"viewmodel-dof-on.png"),blurredGun);
    var gunChange=Difference(sharpGun,blurredGun,245,395,240,325);Require(gunChange.Changed>1000&&gunChange.Mean>15,"The near-field viewmodel receives the same physical DOF as traced output.");
    Require(Difference(sharpGun,blurredGun,0,Width,0,190).Mean<.5,"Viewmodel DOF skips cleared-depth world pixels, avoiding a second world blur.");
    Require(renderer.WorldDepthSkyFractionForChecks()==0,"The viewmodel lens retains the separate world-depth copy for focus aids.");
    var autofocusGun=GunPass(true,out _);Require(Difference(blurredGun,autofocusGun).Mean<1,"Viewmodel autofocus retains the GPU-cached world focus after gun depth replaces the framebuffer.");
    var defaultGun=GunPass(false,out var defaultSharp,103,2.8,1000,40);Save(Path.Combine(root,"viewmodel-default-dof-off.png"),defaultSharp);Save(Path.Combine(root,"viewmodel-default-dof-on.png"),defaultGun);var defaultGunDiff=Difference(defaultSharp,defaultGun,245,395,240,325);stats["ViewmodelDefault"]=new{Fov=103,ApertureFStop=2.8,FocusCm=1000,GunDepthCm=40,defaultGunDiff.Changed,defaultGunDiff.Mean};
    Require(defaultGunDiff.Changed>1000&&defaultGunDiff.Mean>2,$"The default 103-degree f/2.8 lens shows measurable near-gun blur ({defaultGunDiff.Changed} pixels, mean {defaultGunDiff.Mean:0.0}).");
    Fill(false,false,true);var blockedOff=Render(off);var sun=SceneEnvironmentEdits.PlaceSun(off,camera,15,9) with{SunIntensity=1,CustomFog=true,FogDensity=1,ShaftAmount=12};
    var projectedSun=LookLens.Project(camera,-GpuWorldRenderer.EnvironmentSunDirection(sun,new(0,0,-1)),Width,Height);
    Require(projectedSun is {U:>0 and <1,V:>0 and <1},"The authored fixture sun projects inside the camera frame.");stats["SunProjection"]=new{sun.SunAzimuth,sun.SunElevation,U=projectedSun!.Value.U,V=projectedSun.Value.V};
    Fill(false,false);var airOff=Render(off);Fill(false,false);var shafts=Render(sun);Save(Path.Combine(root,"shafts-off.png"),airOff);Save(Path.Combine(root,"shafts-on.png"),shafts);var shaftsDiff=Difference(airOff,shafts);stats["Shafts"]=new{shaftsDiff.Changed,shaftsDiff.Mean,shaftsDiff.Peak};
    Require(shaftsDiff.Changed>Width*Height/10&&shaftsDiff.Mean>3,$"Sun shafts make a broad, perceptible Lit image change ({shaftsDiff.Changed} pixels, mean {shaftsDiff.Mean:0.0}, peak {shaftsDiff.Peak}).");
    Fill(false,false);var shaftsHiddenLook=Render(sun with{PreviewEnabled=false});Require(shaftsHiddenLook.SequenceEqual(shafts),"Scene shafts remain byte-identical when the Look preview is hidden.");
    Fill(false,false,true);var blocked=Render(sun);Require(Difference(blockedOff,blocked).Mean<.5,"World-depth occlusion blocks the projected sun shafts.");
    var dust=sun with{ShaftAmount=0,DustAmount=5,DustSizeMm=10,DustRangeM=10,DustBrightness=20};
    Fill(false,false,false,true);var dustOff=Render(off);Fill(false,false,false,true);var motes=Render(dust);Save(Path.Combine(root,"dust-off.png"),dustOff);Save(Path.Combine(root,"dust-on.png"),motes);var dustDiff=Difference(dustOff,motes);stats["Dust"]=new{dustDiff.Changed,dustDiff.Mean,dustDiff.Peak};
    Require(dustDiff.Changed>200&&dustDiff.Peak>16,$"Lit dust produces clearly visible localized motes ({dustDiff.Changed} pixels, peak {dustDiff.Peak}).");
    Fill(false,false,false,true);var dustHiddenLook=Render(dust with{PreviewEnabled=false});Require(dustHiddenLook.SequenceEqual(motes),"Scene dust remains byte-identical when the Look preview is hidden.");
    Require(Difference(dustOff,motes,Width/3+2,Width*2/3-2,Height/3+2,Height*2/3-2).Peak<=1,"World foreground depth occludes Lit dust motes.");
    Fill(false,false,false,true);var repeat=Render(dust);Require(repeat.SequenceEqual(motes),"A fixed replay time reproduces the same dust field.");
    Fill(false,false,false,true);var moved=Render(dust,2000);Require(Difference(motes,moved).Changed>100,"Dust drifts with replay time.");
    Fill(false,false);var noFog=Render(sun with{FogEnabled=false});Require(Difference(airOff,noFog).Mean<.5,"Disabling custom fog disables sun shafts, matching the traced setting.");
    Fill(false,false);GL.Enable(EnableCap.DepthTest);GL.Enable(EnableCap.CullFace);GL.DepthFunc(DepthFunction.Greater);GL.DepthMask(false);GL.Viewport(7,11,Width-21,Height-27);GL.ActiveTexture(TextureUnit.Texture3);GL.BlendFuncSeparate(BlendingFactorSrc.SrcAlpha,BlendingFactorDest.OneMinusSrcAlpha,BlendingFactorSrc.Zero,BlendingFactorDest.One);
    Render(dust);GL.GetInteger(GetPName.DrawFramebufferBinding,out var restored);GL.GetInteger(GetPName.ActiveTexture,out var activeTexture);GL.GetInteger(GetPName.DepthFunc,out var depthFunction);GL.GetInteger(GetPName.DepthWritemask,out var depthWrite);GL.GetInteger(GetPName.BlendSrcRgb,out var sourceBlend);GL.GetInteger(GetPName.BlendDstRgb,out var targetBlend);var viewport=new int[4];GL.GetInteger(GetPName.Viewport,viewport);
    Require(restored==framebuffer&&!GL.IsEnabled(EnableCap.ScissorTest)&&GL.IsEnabled(EnableCap.DepthTest)&&GL.IsEnabled(EnableCap.CullFace)&&!GL.IsEnabled(EnableCap.Blend)&&depthFunction==(int)DepthFunction.Greater&&depthWrite==0&&activeTexture==(int)TextureUnit.Texture3&&viewport.SequenceEqual(new[]{7,11,Width-21,Height-27})&&sourceBlend==(int)BlendingFactorSrc.SrcAlpha&&targetBlend==(int)BlendingFactorDest.OneMinusSrcAlpha,"Raster feedback restores caller framebuffer, viewport, texture unit, depth/cull state and blend factors.");
    var error=GL.GetError();Require(error==ErrorCode.NoError,"Synthetic GPU regression completes without OpenGL errors: "+error);
    File.WriteAllText(Path.Combine(root,"verification.json"),JsonSerializer.Serialize(new{Complete=true,AssetFree=true,Width,Height,Gpu=GL.GetString(StringName.Renderer),Checks=checks,Stats=stats},new JsonSerializerOptions{WriteIndented=true}));completed.TrySetResult(true);
   }
   catch(Exception e){File.WriteAllText(Path.Combine(root,"failure.txt"),e.ToString());completed.TrySetException(e);}
   finally{GL.BindFramebuffer(FramebufferTarget.Framebuffer,previous);if(depth!=0)GL.DeleteRenderbuffer(depth);if(color!=0)GL.DeleteTexture(color);if(framebuffer!=0)GL.DeleteFramebuffer(framebuffer);}
  };
  try{control.Start(new GLWpfControlSettings{MajorVersion=4,MinorVersion=1,RenderContinuously=false});window.Show();control.InvalidateVisual();await completed.Task.WaitAsync(TimeSpan.FromSeconds(30));}
  finally{window.Close();}
 }
}
