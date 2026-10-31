using System.Text.Json;
using System.Text.Json.Nodes;
using System.Windows.Media.Media3D;
using OpenTK.Graphics.OpenGL4;
using GlPixelFormat=OpenTK.Graphics.OpenGL4.PixelFormat;

namespace ValorantMvm;

public static class DofVerification
{
 public static Task RunAsync(string root,string? specPath=null)=>AtmosphereVerification.RunDofAsync(root,specPath);
 public static void RunCpu(string root)
 {
  Directory.CreateDirectory(root);var checks=new List<string>();void Require(bool ok,string text){if(!ok)throw new InvalidDataException(text);checks.Add(text);}
  var old=JsonSerializer.Deserialize<CompositionSettings>("{}")!;old.Validate();Require(old.BlurStrength==1,"Projects without BlurStrength retain the physical 1x lens.");
  Require(!CompositionState.Merge(null,old).GetRawText().Contains("BlurStrength",StringComparison.Ordinal),"An unused blur multiplier adds no field to older project output.");
  var boosted=old with{DepthOfField=true,AutoFocus=false,FocusDistanceCm=2900,ApertureFStop=2.4,BlurStrength=20};var saved=CompositionState.Merge(null,boosted);Require(CompositionState.Read(saved)==boosted,"Authored blur strength round-trips through the project composition schema.");
  Require(LookPresets.Copy(old,boosted,LookPresets.Fields(PresetKind.Look)) is {BlurStrength:20,FocusDistanceCm:1000},"Look presets carry lens strength while preserving the shot focus distance.");
  foreach(var value in new[]{0.0,100.0001,double.NaN,double.PositiveInfinity}){var refused=false;try{(old with{BlurStrength=value}).Validate();}catch(InvalidDataException){refused=true;}Require(refused,"Invalid blur strength is refused: "+value);}
  foreach(var fov in new[]{50d,75d,103d})
  {
   var physical=LookLens.CocWidthFraction(double.PositiveInfinity,2900,fov,2.4);var artistic=LookLens.CocWidthFraction(double.PositiveInfinity,2900,fov,2.4,20);
   Require(Math.Abs(artistic-physical*20)<1e-10,"The explicit boost scales raster/tracer CoC linearly at FOV "+fov);
   Require(LookLens.CocWidthFraction(2900,2900,fov,2.4,100)==0,"Even 100x strength keeps the selected physical focus plane sharp at FOV "+fov);
  }
  File.WriteAllText(Path.Combine(root,"dof-cpu-verification.json"),JsonSerializer.Serialize(new{Complete=true,Checks=checks},new JsonSerializerOptions{WriteIndented=true}));
 }
}

// Bounded real-map/player evidence, deliberately separate from the checker-card smoke test.
static partial class AtmosphereVerification
{
 public static async Task RunDofAsync(string root,string? specPath=null)
 {
  if(Directory.Exists(root)||File.Exists(root))throw new IOException("DOF output must be new.");if(!NativePlacement.Offscreen)throw new InvalidOperationException("Run with MVM_OFFSCREEN=1.");
  var spec=specPath is null?new JsonObject():JsonNode.Parse(File.ReadAllText(specPath))!.AsObject();Directory.CreateDirectory(root);DofVerification.RunCpu(root);StudioWindow? window=null;var checks=new List<string>();var stats=new JsonObject();
  void Require(bool value,string name){if(!value)throw new InvalidDataException(name);checks.Add(name);}
  try
  {
   var (w,settle,_,_)=await OpenStudio(root,"Real player depth of field");window=w;var time=(long?)spec["TimeMs"]??508762;var match=MatchData.LoadBundled();var player=(int?)spec["Player"]??match.Players.First(p=>p.AgentName=="Iso").Index;
   w.SelectPlayer(player);w.SelectTab(1);w.SeekTo(time);await settle();var recorded=w.Current!.Camera;CameraPose pose;
   if(spec["Pose"] is JsonArray array)pose=Pose(array);
   else
   {
    // This front/side view of Iso at 508762 ms was verified against actual map visibility. A camera displaced behind the
    // recording player's POV sits inside a wall at this time and cannot prove foreground-player focus.
    var body=match.Sample(player,time)??throw new InvalidDataException("The selected player has no recorded position.");var radians=-body.ViewYawDeg*Math.PI/180;var direction=new Vector3D(Math.Cos(radians),Math.Sin(radians),0);var right=new Vector3D(-direction.Y,direction.X,0);
    var eye=body.NativeRootCm+direction*430+right*140+new Vector3D(0,0,50);var delta=body.NativeRootCm-eye;pose=new(eye.X,eye.Y,eye.Z,Math.Atan2(delta.X,delta.Y)*180/Math.PI,Math.Atan2(delta.Z,Math.Sqrt(delta.X*delta.X+delta.Y*delta.Y))*180/Math.PI,0,50);
   }
   w.SelectTab(0);w.SetFreePoseForChecks(pose);w.SeekTo(time);await settle();var frame=w.Current!;
   var sample=match.Sample(player,time)??throw new InvalidDataException("The selected player has no recorded position.");var target=sample.NativeRootCm;var forward=NativeStage.CameraBasis(pose).Forward;
   var selectedFocus=Vector3D.DotProduct(target-new Point3D(pose.X,pose.Y,pose.Z),forward);var focus=(double?)spec["FocusCm"]??selectedFocus;
   Require(focus>=10&&focus<=100000,"Real-player focus distance is within the persisted lens range.");
   var width=(int?)spec["Width"]??960;var height=(int?)spec["Height"]??540;var aperture=(double?)spec["Aperture"]??2.4;
   var settings=Apply(new CompositionSettings{CustomFog=true,FogEnabled=false,ShaftAmount=0,DustAmount=0,DepthOfField=true,AutoFocus=false,FocusDistanceCm=focus,ApertureFStop=aperture,BlurStrength=8},spec["Settings"] as JsonObject);
   var capture=await w.Gpu.RunOnGlForChecksAsync(r=>r.CaptureDofForChecks(frame,width,height,settings));
   Save(capture.Sharp,width,height,Path.Combine(root,"real-player-dof-off.png"));Save(capture.Blurred,width,height,Path.Combine(root,"real-player-dof-on.png"));
   var depthBgra=new byte[width*height*4];var focusBgra=new byte[depthBgra.Length];var focused=0;var blurred=0;long focusDifference=0,blurDifference=0;var focusedPeak=0;
   for(var y=0;y<height;y++)for(var x=0;x<width;x++)
   {
    var i=y*width+x;var k=i*4;var z=capture.ForwardDepthCm[i];var coc=LookLens.CocWidthFraction(z,focus,pose.Fov,aperture,settings.BlurStrength)*width;var c=(byte)Math.Clamp(Math.Round(double.IsFinite(z)?z/10000*255:255),0,255);depthBgra[k]=depthBgra[k+1]=depthBgra[k+2]=c;depthBgra[k+3]=focusBgra[k+3]=255;
    var difference=Math.Max(Math.Abs(capture.Sharp[k]-capture.Blurred[k]),Math.Max(Math.Abs(capture.Sharp[k+1]-capture.Blurred[k+1]),Math.Abs(capture.Sharp[k+2]-capture.Blurred[k+2])));
    if(Math.Abs(coc)<=.5){focused++;focusDifference+=difference;focusedPeak=Math.Max(focusedPeak,difference);focusBgra[k+1]=255;}
    else{focusBgra[k+(coc>0?0:2)]=255;if(Math.Abs(coc)>1.5){blurred++;blurDifference+=difference;}}
   }
   Save(depthBgra,width,height,Path.Combine(root,"real-world-forward-depth.png"));Save(focusBgra,width,height,Path.Combine(root,"real-world-focus-mask.png"));
   Require(capture.DepthPreserved,"The actual map and player depth buffer is unchanged by lens composition.");Require(focused>0,"The actual scene contains pixels within half a pixel of the selected focus plane.");
   Require(focusedPeak<=1,"Every physically focused actual-scene pixel retains its sharp source colour (within one byte).");
   Require(blurred>width*height/100,"The actual scene exercises a defocused region wider than 1.5 pixels.");Require(blurDifference/(double)Math.Max(1,blurred)>1,"Actual defocused scene detail changes visibly.");
   var matrix=new JsonArray();
   foreach(var fov in new[]{50d,75d,103d})
   {
    var strength=Math.Clamp(settings.BlurStrength*Math.Pow(Math.Tan(fov*Math.PI/360)/Math.Tan(pose.Fov*Math.PI/360),2),1,100);var lens=settings with{BlurStrength=strength};
    var shot=fov==pose.Fov&&strength==settings.BlurStrength?capture:await w.Gpu.RunOnGlForChecksAsync(r=>r.CaptureDofForChecks(frame with{Camera=pose with{Fov=fov}},width,height,lens));
    var focusedCount=0;var peak=0;var changedCount=0;
    for(var i=0;i<shot.ForwardDepthCm.Length;i++)
    {
     var k=i*4;var difference=Math.Max(Math.Abs(shot.Sharp[k]-shot.Blurred[k]),Math.Max(Math.Abs(shot.Sharp[k+1]-shot.Blurred[k+1]),Math.Abs(shot.Sharp[k+2]-shot.Blurred[k+2])));if(difference>3)changedCount++;
     if(Math.Abs(LookLens.CocWidthFraction(shot.ForwardDepthCm[i],focus,fov,aperture,strength)*width)<=.5){focusedCount++;peak=Math.Max(peak,difference);}
    }
    Save(shot.Sharp,width,height,Path.Combine(root,$"native-fov-{fov:0}-dof-off.png"));Save(shot.Blurred,width,height,Path.Combine(root,$"native-fov-{fov:0}-dof-on.png"));
    Require(shot.DepthPreserved&&focusedCount>0&&peak<=1,"Native player/map focused pixels stay sharp at FOV "+fov);Require(changedCount>width*height/100,"Native map detail changes at FOV "+fov+" with explicit lens strength "+strength.ToString("0.0",System.Globalization.CultureInfo.InvariantCulture));
    matrix.Add(new JsonObject{["Fov"]=fov,["Aperture"]=aperture,["BlurStrength"]=strength,["PhysicalFarLimitCocPx"]=LookLens.CocWidthFraction(double.PositiveInfinity,focus,fov,aperture)*width,["ArtisticFarLimitCocPx"]=LookLens.CocWidthFraction(double.PositiveInfinity,focus,fov,aperture,strength)*width,["FocusedPixels"]=focusedCount,["FocusedPeakDifference"]=peak,["ChangedPixels"]=changedCount});
   }
   // Focus selection uses the existing transaction: no new project field or changed old-file defaults.
   w.SetCompositionForChecks(settings with{AutoFocus=true});w.Composition.SetFocusDistanceCm(focus);Require(!RenderSettings.Composition.AutoFocus&&Math.Abs(RenderSettings.Composition.FocusDistanceCm-focus)<.0001,"Selecting focus writes the exact manual distance through the existing settings transaction.");
   stats["Camera"]=JsonSerializer.SerializeToNode(pose);stats["SelectedPlayer"]=player;stats["SelectedPlayerPosition"]=JsonSerializer.SerializeToNode(target);stats["FocusCm"]=focus;stats["Aperture"]=aperture;stats["BlurStrength"]=settings.BlurStrength;stats["SelectedPlayerCocPx"]=LookLens.CocWidthFraction(selectedFocus,focus,pose.Fov,aperture,settings.BlurStrength)*width;
   stats["FarLimitCocPx"]=LookLens.CocWidthFraction(double.PositiveInfinity,focus,pose.Fov,aperture,settings.BlurStrength)*width;stats["FocusedPixels"]=focused;stats["FocusedPeakDifference"]=focusedPeak;stats["FocusedMeanDifference"]=focusDifference/(double)Math.Max(1,focused);stats["DefocusedPixels"]=blurred;stats["DefocusedMeanDifference"]=blurDifference/(double)Math.Max(1,blurred);stats["FovMatrix"]=matrix;
   File.WriteAllText(Path.Combine(root,"verification.json"),JsonSerializer.Serialize(new{Complete=true,TimeMs=time,Width=width,Height=height,Checks=checks,Stats=stats},new JsonSerializerOptions{WriteIndented=true}));
  }
  finally{window?.AbortOpen();}
 }
}

sealed partial class GpuWorldRenderer
{
 internal sealed record DofCapture(byte[] Sharp,byte[] Blurred,double[] ForwardDepthCm,bool DepthPreserved);
 internal DofCapture CaptureDofForChecks(ReplayFrame frame,int width,int height,CompositionSettings settings)
 {
  GL.GetInteger(GetPName.DrawFramebufferBinding,out var draw);GL.GetInteger(GetPName.ReadFramebufferBinding,out var read);var viewport=new int[4];GL.GetInteger(GetPName.Viewport,viewport);var framebuffer=GL.GenFramebuffer();var colour=GL.GenTexture();var depth=GL.GenRenderbuffer();
  try
  {
   GL.BindTexture(TextureTarget.Texture2D,colour);GL.TexImage2D(TextureTarget.Texture2D,0,PixelInternalFormat.Rgba8,width,height,0,GlPixelFormat.Rgba,PixelType.UnsignedByte,IntPtr.Zero);GL.BindFramebuffer(FramebufferTarget.Framebuffer,framebuffer);GL.FramebufferTexture2D(FramebufferTarget.Framebuffer,FramebufferAttachment.ColorAttachment0,TextureTarget.Texture2D,colour,0);
   GL.BindRenderbuffer(RenderbufferTarget.Renderbuffer,depth);GL.RenderbufferStorage(RenderbufferTarget.Renderbuffer,RenderbufferStorage.Depth24Stencil8,width,height);GL.FramebufferRenderbuffer(FramebufferTarget.Framebuffer,FramebufferAttachment.DepthStencilAttachment,RenderbufferTarget.Renderbuffer,depth);GL.DrawBuffer(DrawBufferMode.ColorAttachment0);GL.ReadBuffer(ReadBufferMode.ColorAttachment0);
   if(GL.CheckFramebufferStatus(FramebufferTarget.Framebuffer)!=FramebufferErrorCode.FramebufferComplete)throw new InvalidOperationException("Real scene DOF target is incomplete.");
   Draw(frame,width,height,settings);var before=new float[width*height];GL.ReadPixels(0,0,width,height,GlPixelFormat.DepthComponent,PixelType.Float,before);var sharp=ReadbackBgra(width,height);
   ApplyRasterLens(width,height,frame.Camera,settings,frame.TimeMs,forExport:true);var after=new float[before.Length];GL.ReadPixels(0,0,width,height,GlPixelFormat.DepthComponent,PixelType.Float,after);var blurred=ReadbackBgra(width,height);var depths=new double[before.Length];
   for(var y=0;y<height;y++)for(var x=0;x<width;x++){var d=before[(height-1-y)*width+x];depths[y*width+x]=d>=1?double.PositiveInfinity:100000d/(50001-(d*2d-1)*49999);}
   return new(sharp,blurred,depths,before.SequenceEqual(after));
  }
  finally{GL.BindFramebuffer(FramebufferTarget.DrawFramebuffer,draw);GL.BindFramebuffer(FramebufferTarget.ReadFramebuffer,read);GL.Viewport(viewport[0],viewport[1],viewport[2],viewport[3]);GL.DeleteFramebuffer(framebuffer);GL.DeleteRenderbuffer(depth);GL.DeleteTexture(colour);}
 }
}
