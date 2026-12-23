using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Media.Media3D;
namespace ValorantMvm;
// --verify-render-passes <new-dir>: render passes and effect switches, off-screen with the real GPU renderer.
//  Encoders: 8/16-bit PNG and float EXR round trips (EXR also through the bundled ffmpeg decoder). Settings/project persistence.
//  Raster passes on a recorded first-person firing frame: Everything is the ordinary export frame byte for byte; the World plate is
//  the frame with every other group switched off byte for byte; per-group holdouts against Everything's primary visibility;
//  depth/normal sanity; the premultiplied over-stack recomposes Everything; determinism.
//  A graded Look (exposure, white balance, contrast, saturation, vignette, letterbox) still recomposes. Opaque ability geometry:
//  Iso's Kill Contract arena/covers in her POV and Sova's recon bolt (holdouts by map and players, cut under the gun, Effects data).
//  A close third-person player (large Players layer; the plate's missing player shadow measured).
//  Path-traced passes (shot frame, Iso arena fixed and adaptive): Everything matches the ordinary traced frame, layers are the traced
//  beauty's own pixels (noise matches), mattes agree with raster, the stack recomposes, determinism. Cancelling or failing a traced
//  pass job leaves no pass AOV state behind.
//  Effect switches: each family off/strength in the viewport and in renders, environment overrides, persistence.
//  A real work-area render job (PNG and MP4) writes synced streams + passes.json. UI: the Passes grid and the Effects section.
static class RenderPassesVerification
{
 static void Png(byte[] bgra,int w,int h,string file){var b=BitmapSource.Create(w,h,96,96,PixelFormats.Bgra32,null,bgra,w*4);b.Freeze();var e=new PngBitmapEncoder();e.Frames.Add(BitmapFrame.Create(b));using var s=new FileStream(file,FileMode.CreateNew);e.Save(s);}
 static IEnumerable<T> Descendants<T>(DependencyObject root) where T:DependencyObject
 {for(var i=0;i<VisualTreeHelper.GetChildrenCount(root);i++){var c=VisualTreeHelper.GetChild(root,i);if(c is T t)yield return t;foreach(var d in Descendants<T>(c))yield return d;}}
 static void WindowPng(Window window,string path){window.UpdateLayout();var image=new RenderTargetBitmap((int)Math.Ceiling(window.ActualWidth),(int)Math.Ceiling(window.ActualHeight),96,96,PixelFormats.Pbgra32);var v=new DrawingVisual();using(var dc=v.RenderOpen()){dc.DrawRectangle(window.Background,null,new Rect(0,0,window.ActualWidth,window.ActualHeight));dc.DrawRectangle(new VisualBrush((Visual)window.Content),null,new Rect(0,0,window.ActualWidth,window.ActualHeight));}image.Render(v);var encoder=new PngBitmapEncoder();encoder.Frames.Add(BitmapFrame.Create(image));using var s=new FileStream(path,FileMode.CreateNew);encoder.Save(s);}
 static (int Pixels,int Max,double Mean) Diff(byte[] a,byte[] b,int threshold=0)
 {var n=0;var max=0;long sum=0;for(var i=0;i<Math.Min(a.Length,b.Length);i+=4){var d=Math.Max(Math.Abs(a[i]-b[i]),Math.Max(Math.Abs(a[i+1]-b[i+1]),Math.Abs(a[i+2]-b[i+2])));sum+=Math.Abs(a[i]-b[i])+Math.Abs(a[i+1]-b[i+1])+Math.Abs(a[i+2]-b[i+2]);if(d>threshold)n++;max=Math.Max(max,d);}return(n,max,sum/(a.Length/4*3.0));}
 // premultiplied over: top + bottom x (1 - top alpha)
 static byte[] Over(byte[] top,byte[] bottom){var r=new byte[top.Length];for(var i=0;i<top.Length;i+=4){var k=1-top[i+3]/255d;for(var c=0;c<4;c++)r[i+c]=(byte)Math.Clamp(Math.Round(top[i+c]+bottom[i+c]*k),0,255);}return r;}
 static int Count(byte[]? v,Func<byte,bool> test){if(v is null)return 0;var n=0;foreach(var x in v)if(test(x))n++;return n;}
 static int VisibleRgba(byte[]? bgra){if(bgra is null)return 0;var n=0;for(var i=0;i<bgra.Length;i+=4)if(bgra[i+3]>0||bgra[i]+bgra[i+1]+bgra[i+2]>0)n++;return n;}
 // An independent EXR decode: the bundled ffmpeg reads the file as 32-bit float grey.
 static async Task<(int Exit,float[] Samples,string Error)> FfmpegGray(string file)
 {
  var ff=new System.Diagnostics.ProcessStartInfo(VideoExport.FindEncoder()){RedirectStandardOutput=true,RedirectStandardError=true,UseShellExecute=false,CreateNoWindow=true};foreach(var a in new[]{"-hide_banner","-loglevel","error","-i",file,"-f","rawvideo","-pix_fmt","grayf32le","-"})ff.ArgumentList.Add(a);
  using var p=System.Diagnostics.Process.Start(ff)!;using var ms=new MemoryStream();var copy=p.StandardOutput.BaseStream.CopyToAsync(ms);var err=p.StandardError.ReadToEndAsync();await copy;await p.WaitForExitAsync();
  var samples=new float[ms.Length/4];Buffer.BlockCopy(ms.ToArray(),0,samples,0,samples.Length*4);return(p.ExitCode,samples,await err);
 }
 // Per-pixel holdout bookkeeping of a raster pass frame against Everything's primary visibility (EverythingGroups: world, players,
 // first-person, effects; 255 = every supersample of the pixel sees that group's opaque surface). Effects data (depth/normal
 // coverage) is opaque effect geometry only; the Effects matte also carries translucent effects.
 internal sealed record HoldoutCounts(int WorldFull,int WorldLeak,int PlayerFull,int PlayerMiss,int FpFull,int FpMiss,int FpNone,int FpLeak,int FxFull,int FxMiss,int FxNone,int FxDataMiss,int FxDataLeak,int FxDepthBad,int FxUnderGun,int FxOpaqueOverHidden,int PlateMiss,int DepthWorldFull,int DepthSame,int InFront,int InFrontBad);
 static HoldoutCounts Holdouts(PassFrame f)
 {
  var g=f.EverythingGroups!;var e=f.Layers[RenderLayer.Everything];var world=f.Layers[RenderLayer.World];var players=f.Layers[RenderLayer.Players];var fp=f.Layers[RenderLayer.FirstPerson];var fx=f.Layers[RenderLayer.Effects];
  int worldFull=0,worldLeak=0,playerFull=0,playerMiss=0,fpFull=0,fpMiss=0,fpNone=0,fpLeak=0,fxFull=0,fxMiss=0,fxNone=0,fxDataMiss=0,fxDataLeak=0,fxDepthBad=0,fxUnderGun=0,fxOpaque=0,plateMiss=0,depthWorldFull=0,depthSame=0,inFront=0,inFrontBad=0;
  for(var i=0;i<f.Width*f.Height;i++)
  {
   if(g[i*4]==255){worldFull++;if(players.Matte![i]>0)worldLeak++;depthWorldFull++;if(e.Depth![i]==world.Depth![i])depthSame++;if(world.Matte![i]!=255)plateMiss++;}
   if(g[i*4+1]==255){playerFull++;if(players.Matte![i]!=255)playerMiss++;}
   if(g[i*4+2]==255){fpFull++;if(fp.Matte![i]!=255)fpMiss++;if(fx.Matte![i]>8)fxUnderGun++;}
   if(g[i*4+2]==0){fpNone++;if(fp.Matte![i]>8)fpLeak++;}
   if(g[i*4+3]==255){fxFull++;if(fx.Matte![i]!=255)fxMiss++;if(fx.Surface![i]!=255)fxDataMiss++;else if(Math.Abs(fx.Depth![i]-e.Depth![i])>.5f)fxDepthBad++;}
   if(g[i*4+3]==0){fxNone++;if(fx.Surface![i]>0)fxDataLeak++;}
   if((g[i*4]==255||g[i*4+1]==255)&&fx.Matte![i]==255)fxOpaque++;
   if(players.Matte![i]==255&&float.IsFinite(players.Depth![i])&&float.IsFinite(world.Depth![i])){inFront++;if(players.Depth[i]>world.Depth[i]+.5f)inFrontBad++;}
  }
  return new(worldFull,worldLeak,playerFull,playerMiss,fpFull,fpMiss,fpNone,fpLeak,fxFull,fxMiss,fxNone,fxDataMiss,fxDataLeak,fxDepthBad,fxUnderGun,fxOpaque,plateMiss,depthWorldFull,depthSame,inFront,inFrontBad);
 }
 static byte[] Stack(PassFrame f)=>Over(f.Layers[RenderLayer.Effects].Beauty!,Over(f.Layers[RenderLayer.FirstPerson].Beauty!,Over(f.Layers[RenderLayer.Players].Beauty!,f.Layers[RenderLayer.World].Beauty!)));
 static RenderPassSettings All(bool exr=true){var s=new RenderPassSettings{DepthExr=exr};foreach(var l in RenderPassNames.Layers)foreach(var p in RenderPassNames.Passes)s=s.With(l,p,true);return s;}
 static bool SameFrame(PassFrame a,PassFrame b)
 {
  foreach(var (layer,x) in a.Layers){if(!b.Layers.TryGetValue(layer,out var y))return false;
   if(!Same(x.Beauty,y.Beauty)||!Same(x.Matte,y.Matte)||!Same(x.Surface,y.Surface)||!SameF(x.Depth,y.Depth)||!SameF(x.Normal,y.Normal))return false;}
  return a.Layers.Count==b.Layers.Count;
  static bool Same(byte[]? p,byte[]? q)=>p is null?q is null:q is not null&&p.AsSpan().SequenceEqual(q);
  static bool SameF(float[]? p,float[]? q)=>p is null?q is null:q is not null&&System.Runtime.InteropServices.MemoryMarshal.AsBytes(p.AsSpan()).SequenceEqual(System.Runtime.InteropServices.MemoryMarshal.AsBytes(q.AsSpan()));
 }
 // A review sheet: each layer's beauty over a checkerboard, then Everything's depth, normal and every matte.
 static void Sheet(PassFrame f,RenderPassSettings s,string file,string title)
 {
  int w=f.Width,h=f.Height;const int tw=480;var th=tw*h/w;var visual=new DrawingVisual();var cols=4;var tiles=new List<(string Label,BitmapSource Image)>();
  BitmapSource Bgra(byte[] px,bool checker){var copy=(byte[])px.Clone();if(checker)for(var y=0;y<h;y++)for(var x=0;x<w;x++){var i=(y*w+x)*4;var bg=((x/24+y/24)&1)==0?70:110;var k=1-copy[i+3]/255d;for(var c=0;c<3;c++)copy[i+c]=(byte)Math.Clamp(Math.Round(copy[i+c]+bg*k),0,255);copy[i+3]=255;}var b=BitmapSource.Create(w,h,96,96,PixelFormats.Bgra32,null,copy,w*4);b.Freeze();return b;}
  BitmapSource Gray(byte[] g){var b=BitmapSource.Create(w,h,96,96,PixelFormats.Gray8,null,g,w);b.Freeze();return b;}
  foreach(var layer in RenderPassNames.Layers)if(f.Layers.TryGetValue(layer,out var image)&&image.Beauty is { } beauty)tiles.Add((RenderPassNames.Label(layer)+" · beauty",Bgra(beauty,layer is not (RenderLayer.Everything or RenderLayer.World))));
  if(f.Layers.TryGetValue(RenderLayer.Everything,out var e)&&e.Depth is { } depth){var g=new byte[w*h];for(var i=0;i<g.Length;i++)g[i]=float.IsFinite(depth[i])?(byte)Math.Round(255*Math.Clamp(depth[i]/(s.DepthFarM*100),0,1)):(byte)255;tiles.Add(("Everything · depth",Gray(g)));}
  if(e?.Normal is { } normal){var px=new byte[w*h*4];for(var i=0;i<w*h;i++){px[i*4+2]=(byte)Math.Round((normal[i*3]*.5+.5)*255);px[i*4+1]=(byte)Math.Round((normal[i*3+1]*.5+.5)*255);px[i*4]=(byte)Math.Round((normal[i*3+2]*.5+.5)*255);px[i*4+3]=255;}tiles.Add(("Everything · normal",Bgra(px,false)));}
  foreach(var layer in RenderPassNames.Layers)if(f.Layers.TryGetValue(layer,out var image)&&image.Matte is { } matte)tiles.Add((RenderPassNames.Label(layer)+" · matte",Gray(matte)));
  var rows=(tiles.Count+cols-1)/cols;using(var dc=visual.RenderOpen())
  {
   dc.DrawRectangle(new SolidColorBrush(Color.FromRgb(24,24,24)),null,new Rect(0,0,cols*(tw+8)+8,rows*(th+26)+40));
   dc.DrawText(new FormattedText(title,System.Globalization.CultureInfo.InvariantCulture,FlowDirection.LeftToRight,new Typeface("Segoe UI"),15,Brushes.White,1),new Point(10,9));
   for(var i=0;i<tiles.Count;i++){var x=8+i%cols*(tw+8);var y=36+i/cols*(th+26);dc.DrawImage(tiles[i].Image,new Rect(x,y,tw,th));dc.DrawText(new FormattedText(tiles[i].Label,System.Globalization.CultureInfo.InvariantCulture,FlowDirection.LeftToRight,new Typeface("Segoe UI"),12,Brushes.Gainsboro,1),new Point(x,y+th+3));}
  }
  var bmp=new RenderTargetBitmap(cols*(tw+8)+8,rows*(th+26)+40,96,96,PixelFormats.Pbgra32);bmp.Render(visual);var enc=new PngBitmapEncoder();enc.Frames.Add(BitmapFrame.Create(bmp));using var stream=new FileStream(file,FileMode.CreateNew);enc.Save(stream);
 }
 public static async Task RunAsync(string root)
 {
  if(Directory.Exists(root)||File.Exists(root))throw new IOException("Render pass verification output must be new.");if(!NativePlacement.Offscreen)throw new InvalidOperationException("Run with MVM_OFFSCREEN=1.");
  Directory.CreateDirectory(root);var checks=new List<string>();var stats=new Dictionary<string,object>();void Require(bool ok,string label){if(!ok)throw new InvalidOperationException("Failed: "+label);checks.Add(label);}
  var passed=false;string? failure=null;StudioWindow? w=null;
  try
  {
   // ---- encoders
   {
    var rng=new Random(7);int ew=37,eh=21;var values=new float[ew*eh];for(var i=0;i<values.Length;i++)values[i]=i%11==0?PassEncoders.ExrNoSurface:(float)(rng.NextDouble()*20000-50);
    var exr=PassEncoders.Exr(values,ew,eh);var back=PassEncoders.ReadExr(exr,out var bw,out var bh,out var exrChannels);var backY=PassEncoders.ReadExr(exr,out _,out _,"Y");
    Require(exrChannels.SequenceEqual(["Y","depth.Z"])&&bw==ew&&bh==eh&&back.AsSpan().SequenceEqual(values)&&backY.AsSpan().SequenceEqual(values),"The EXR writer stores depth in channels Y and depth.Z and round-trips every float exactly (ZIP blocks)");
    var smooth=new float[256*64];for(var i=0;i<smooth.Length;i++)smooth[i]=1000+i*.25f;var sb=PassEncoders.Exr(smooth,256,64);Require(sb.Length<smooth.Length*4&&PassEncoders.ReadExr(sb,out _,out _).AsSpan().SequenceEqual(smooth),"Smooth depth compresses and still round-trips exactly");
    // independent decoder: the job's own channel layout (Y + Z), read back by the bundled ffmpeg as grey
    var yFile=Path.Combine(root,"exr-ffmpeg-probe.exr");var probe=new float[64*32];for(var i=0;i<probe.Length;i++)probe[i]=(float)(i%64)/63f*(1+(i/64)%4);File.WriteAllBytes(yFile,PassEncoders.Exr(probe,64,32));
    var decoded=await FfmpegGray(yFile);var maxError=decoded.Samples.Length==probe.Length?probe.Select((v,i)=>Math.Abs(v-decoded.Samples[i])).Max():float.MaxValue;stats["FfmpegExr"]=new{decoded.Exit,Samples=decoded.Samples.Length,MaxError=maxError,decoded.Error};
    // why not a bare Z (the previous layout): the same ffmpeg refuses it (recorded, not required)
    var zFile=Path.Combine(root,"exr-ffmpeg-probe-z-only.exr");File.WriteAllBytes(zFile,PassEncoders.Exr(probe,64,32,["Z"]));var zOnly=await FfmpegGray(zFile);stats["FfmpegZOnlyExr"]=new{zOnly.Exit,Samples=zOnly.Samples.Length,Error=zOnly.Error.Split('\n')[0].Trim()};
    Require(decoded.Exit==0&&decoded.Samples.Length==probe.Length&&maxError<1e-6,"The bundled ffmpeg decodes a Y + depth.Z EXR (the job layout) to the same floats");
    var d16=PassEncoders.Depth16([0,250,500,float.PositiveInfinity,1000],5,1,500);var img=new PngBitmapDecoder(new MemoryStream(d16),BitmapCreateOptions.PreservePixelFormat,BitmapCacheOption.OnLoad).Frames[0];var px16=new ushort[5];img.CopyPixels(px16,10,0);
    Require(img.Format==PixelFormats.Gray16&&px16.SequenceEqual(new ushort[]{0,32768,65535,65535,65535}),"16-bit depth PNG decodes to the documented linear values (0 = camera, 65535 = far or none)");
    var n16=PassEncoders.Normal16([0,0,1,1,0,0],[255,0],2,1);var nimg=new PngBitmapDecoder(new MemoryStream(n16),BitmapCreateOptions.PreservePixelFormat,BitmapCacheOption.OnLoad).Frames[0];Require(nimg.Format==PixelFormats.Rgba64&&nimg.PixelWidth==2,"Normals encode as 16-bit RGBA");
    var g8=PassEncoders.Gray8([0,128,255],3,1);var gimg=new PngBitmapDecoder(new MemoryStream(g8),BitmapCreateOptions.PreservePixelFormat,BitmapCacheOption.OnLoad).Frames[0];var gp=new byte[3];gimg.CopyPixels(gp,3,0);Require(gp.SequenceEqual(new byte[]{0,128,255}),"Mattes encode as 8-bit gray");
   }
   // ---- settings and persistence models
   {
    var s=new RenderPassSettings().With(RenderLayer.Players,RenderPass.Matte,true).With(RenderLayer.Everything,RenderPass.Beauty,true);
    Require(s.Streams.SequenceEqual(["everything.beauty","players.matte"])&&s.Has(RenderLayer.Players,RenderPass.Matte)&&!s.Has(RenderLayer.Players,RenderPass.Beauty),"Pass streams are stored in grid order");
    {
     // straight + glow encoding: straight over, then the glow added, reproduces the premultiplied over (8-bit rounding)
     var rng=new Random(11);var premul=new byte[4096*4];for(var i=0;i<premul.Length;i+=4){var a=rng.Next(4)==0?0:rng.Next(4)==0?255:rng.Next(256);premul[i+3]=(byte)a;for(var c=0;c<3;c++)premul[i+c]=(byte)Math.Min(255,rng.Next(a+1)+(rng.Next(3)==0?rng.Next(120):0));}
     var st=PassEncoders.Straight(premul);var gl=PassEncoders.GlowOf(premul);var worst=0;
     for(var i=0;i<premul.Length;i+=4)for(var c=0;c<3;c++){var bg=(i/4*37+c*91)%256;var a=premul[i+3]/255d;var reference=premul[i+c]+bg*(1-a);var straightOver=st[i+c]*a+bg*(1-a)+gl[i+c];worst=Math.Max(worst,(int)Math.Ceiling(Math.Abs(reference-straightOver)-1e-9));}
     var alphaSame=true;for(var i=3;i<premul.Length;i+=4)if(st[i]!=premul[i])alphaSame=false;
     stats["StraightGlowWorst"]=worst;Require(worst<=1&&alphaSame,"Straight + glow: straight over plus the added glow equals the premultiplied over within one 8-bit level, alpha unchanged");
     Require(RenderPassSettings.ForProject(new RenderPassSettings{StraightAlpha=true}) is not null&&new RenderPassSettings{StraightAlpha=true}.With(RenderLayer.Effects,RenderPass.Beauty,true).Count==2,"Layer alpha is stored when not the default and counts one glow stream per layer beauty");
    }
    Require(RenderPassSettings.ForProject(new())is null&&RenderPassSettings.ForProject(s)is not null,"An empty Passes grid is not stored");
    var badRejected=false;try{(s with{Streams=["players.colour"]}).Validate();}catch(InvalidDataException){badRejected=true;}Require(badRejected,"Unknown pass streams are refused");
    var e=EffectSwitches.Default with{Muzzle=new(true,.5),Abilities=new(false,1)};Require(EffectSwitches.Default.IsDefault&&!e.IsDefault&&EffectSwitches.ForProject(EffectSwitches.Default) is null,"Default effect switches are not stored");
    var rejected=false;try{(e with{Tracers=new(true,2.5)}).Validate();}catch(InvalidDataException){rejected=true;}Require(rejected,"Effect strength above 200 % is refused");
    var project=CineProject.CreateNew("Passes check",ReplayClip.ExpectedReplaySha256,"demo.vrf",DateTimeOffset.UnixEpoch);var plain=System.Text.Encoding.UTF8.GetString(CineProjectStore.Serialize(project));
    Require(!plain.Contains("\"Effects\"")&&!plain.Contains("\"Passes\""),"A project with default switches and no passes serializes without Effects or Passes (older files round-trip unchanged)");
    project.Effects=e;project.Render.Passes=s;var json=CineProjectStore.Serialize(project);var copy=JsonSerializer.Deserialize<CineProject>(json,CineProjectStore.Options)!;
    Require(copy.Effects==e&&copy.Render.Passes!.Streams.SequenceEqual(s.Streams),"Effect switches and the Passes grid round-trip through the project file");
   }
   // ---- studio
   var sandbox=Path.Combine(root,"sandbox");var store=new CineProjectStore(Path.Combine(sandbox,"Projects"),Path.Combine(sandbox,"recent-projects.json"));Keybinds.StorageFolder=Path.Combine(sandbox,"keybinds");RenderSettings.OutputFolder=Path.Combine(root,"renders");RenderSettings.OpenFolderWhenDone=false;
   RenderSettings.Quality=0;RenderSettings.Size=0;RenderSettings.Passes=new();EffectSwitches.Current=EffectSwitches.Default;
   var session=StudioStartup.CreateProject(store,store.ProjectsFolder,"Passes check",ReplayViewerLauncher.BundledReplay);w=await StudioLauncher.CreateAsync(ReplayViewerLauncher.BundledReplay,store,session);
   w.ShowActivated=false;w.ShowInTaskbar=false;w.WindowStartupLocation=WindowStartupLocation.Manual;w.Left=NativePlacement.Left;w.Top=NativePlacement.Top;w.Width=1600;w.Height=930;w.Show();
   for(var i=0;i<400&&w.Gpu.RenderCallbacks<2;i++)await Task.Delay(50);w.SetViewportMode(ViewportDisplayMode.Lit);
   var match=MatchData.LoadBundled();var events=ShotEvents.LoadBundled();var look=RenderSettings.CaptureComposition();const int W=1280,H=720;var all=All();
   // a recorded first-person shot that hits a player: gun, muzzle flash, tracer, hit sparks and the victim in one frame
   PassFrame? frame=null;ReplayFrame? source=null;ShotEvents.Shot? chosen=null;
   foreach(var shot in events.All.Where(s=>s.Impacts.Any(i=>i.VictimPlayer>=0&&!i.Killed)).Take(60))
   {
    w.SelectPlayer(shot.Shooter);w.SelectTab(1);w.SeekTo(shot.TimeMs+20);await PlayerVisibilityVerification.Settle(w);var f=w.Current!;if(!f.FirstPersonWeapon||f.Pov==PovKind.None)continue;
    var pf=await w.Gpu.CapturePassesAsync(f,W,H,all,CancellationToken.None,true,null,look);
    var fp=Count(pf.Layers[RenderLayer.FirstPerson].Matte,v=>v>0);var pl=Count(pf.Layers[RenderLayer.Players].Matte,v=>v>0);var fx=VisibleRgba(pf.Layers[RenderLayer.Effects].Beauty);
    if(fp>3000&&pl>80&&fx>40){frame=pf;source=f;chosen=shot;stats["ShotFrame"]=new{shot.TimeMs,shot.Shooter,shot.Weapon,FrameMs=f.TimeMs,FirstPersonPixels=fp,PlayerPixels=pl,EffectPixels=fx,w.Gpu.LastShotMuzzlesDrawn,w.Gpu.LastPovShotMuzzlesDrawn,w.Gpu.LastShotTracersDrawn,w.Gpu.LastShotImpactsDrawn};break;}
   }
   Require(frame is not null&&source is not null,"A recorded first-person firing frame shows the gun, a player and shot effects");var F0=source!;
   Sheet(frame!,all,Path.Combine(root,"raster-passes-sheet.png"),$"Raster passes · {F0.TimeMs/1000d:0.000} s · player {chosen!.Shooter} POV");
   var e0=frame!.Layers[RenderLayer.Everything];var world0=frame.Layers[RenderLayer.World];var players0=frame.Layers[RenderLayer.Players];var fp0=frame.Layers[RenderLayer.FirstPerson];var fx0=frame.Layers[RenderLayer.Effects];
   foreach(var l in RenderPassNames.Layers){var x=frame.Layers[l];Require(x.Beauty?.Length==W*H*4&&x.Matte?.Length==W*H&&x.Depth?.Length==W*H&&x.Normal?.Length==W*H*3,$"Raster {RenderPassNames.Label(l)}: beauty, depth, normal and matte at {W}x{H}");}
   // Everything is the ordinary export frame
   var ordinary=await w.Gpu.CaptureExportFrameAsync(F0,W,H,CancellationToken.None,true,null,look);Require(ordinary.AsSpan().SequenceEqual(e0.Beauty),"Raster Everything beauty is byte-identical to the ordinary export frame");
   // determinism
   var again=await w.Gpu.CapturePassesAsync(F0,W,H,all,CancellationToken.None,true,null,look);Require(SameFrame(frame,again),"Raster passes are deterministic: a second capture is identical in every stream");
   // holdouts against Everything's primary visibility (4 bytes: world, players, first-person, effects)
   // (this frame has shot effects only, which are translucent/additive: the opaque-effect holdouts are checked on ability frames below)
   var g=frame.EverythingGroups!;var hs=Holdouts(frame);stats["RasterHoldouts"]=hs;
   Require(hs.WorldFull>W*H/10&&hs.WorldLeak==0,"Players hold out behind the map: no player alpha where Everything sees only the map");
   Require(hs.PlayerFull>0&&hs.PlayerMiss<=hs.PlayerFull/50,"Players layer is opaque where Everything sees only the player");
   Require(hs.FpFull>3000&&hs.FpMiss<=hs.FpFull/200&&hs.FpLeak<=hs.FpNone/500,"First-person layer coverage equals Everything's gun/arms coverage");
   Require(hs.FxUnderGun<=hs.FpFull/200,"The Effects layer is cut under the first-person gun (its own muzzle light is alpha-free)");
   Require(hs.PlateMiss==0&&hs.DepthSame>=hs.DepthWorldFull*999/1000,"The World plate keeps every map pixel and its exact depth where Everything sees only the map");
   Require(hs.InFront>0&&hs.InFrontBad<=hs.InFront/200,"Visible player surfaces are in front of the World plate's surfaces at the same pixel");
   // normals and depth ranges
   // facing: the normal points against the pixel's camera ray (camera space looks down -z); map pixels use the world camera's lens
   var tanH=Math.Tan(F0.Camera.Fov*Math.PI/360);var tanV=tanH*H/W;int unit=0,surf=0,facing=0,mapPixels=0;
   for(var i=0;i<W*H;i++)
   {
    if(e0.Surface![i]==0)continue;surf++;double x=e0.Normal![i*3],y=e0.Normal[i*3+1],z=e0.Normal[i*3+2];var len=Math.Sqrt(x*x+y*y+z*z);if(Math.Abs(len-1)<1e-3)unit++;
    if(g[i*4]!=255)continue;mapPixels++;double sx=((i%W)+.5)/W*2-1,sy=((i/W)+.5)/H*2-1;if(x*sx*tanH-y*sy*tanV-z<.05)facing++;
   }
   stats["Normals"]=new{surf,unit,mapPixels,facing};Require(surf>W*H/2&&unit>=surf*999/1000&&facing>=mapPixels*99/100,"Everything normals are unit camera-space vectors facing the camera ray");
   var fpDepth=Enumerable.Range(0,W*H).Where(i=>fp0.Matte![i]==255).Select(i=>fp0.Depth![i]).ToArray();Require(fpDepth.Length>0&&fpDepth.All(d=>d is >0 and <200),"First-person depth is the gun's own near camera space (under 2 m)");
   stats["DepthRange"]=new{EverythingMinCm=e0.Depth!.Where(float.IsFinite).Min(),EverythingMaxCm=e0.Depth!.Where(float.IsFinite).Max(),FirstPersonMaxCm=fpDepth.Max()};
   // over stack
   var stack=Stack(frame);var comp=Diff(stack,e0.Beauty!,6);Png(stack,W,H,Path.Combine(root,"raster-recomposed.png"));Png(e0.Beauty!,W,H,Path.Combine(root,"raster-everything.png"));
   stats["RasterRecompose"]=new{comp.Mean,comp.Max,Over6=comp.Pixels};Require(comp.Mean<1.5&&comp.Pixels<W*H/50,"World, Players, First-person and Effects recompose the Everything frame (premultiplied over)");
   // World plate = the frame with every other group switched off
   EffectSwitches.Current=new(){Abilities=new(false),Muzzle=new(false),Tracers=new(false),Impacts=new(false),AgentStates=new(false)};Environment.SetEnvironmentVariable("MVM_PLAYERS_OFF","1");
   try
   {
    var bare=await w.Gpu.CaptureExportFrameAsync(F0 with{FirstPersonWeapon=false},W,H,CancellationToken.None,false,null,look);var d=Diff(bare,world0.Beauty!);stats["WorldPlateVsEverythingOff"]=new{d.Pixels,d.Max};
    Require(d.Pixels==0,"Raster World plate is byte-identical to the frame rendered with players, gun and every effect switched off");
    var empty=await w.Gpu.CapturePassesAsync(F0,W,H,all,CancellationToken.None,true,null,look);Require(VisibleRgba(empty.Layers[RenderLayer.Players].Beauty)==0&&VisibleRgba(empty.Layers[RenderLayer.Effects].Beauty)==0,"With players and every effect off, the Players and Effects layers are empty");
   }
   finally{Environment.SetEnvironmentVariable("MVM_PLAYERS_OFF",null);EffectSwitches.Current=EffectSwitches.Default;}
   // effect switches change render passes
   {
    var noMuzzle=EffectSwitches.Default with{Muzzle=new(false)};EffectSwitches.Current=noMuzzle;var pf=await w.Gpu.CapturePassesAsync(F0,W,H,all,CancellationToken.None,true,null,look);EffectSwitches.Current=EffectSwitches.Default;
    var before=VisibleRgba(fx0.Beauty);var after=VisibleRgba(pf.Layers[RenderLayer.Effects].Beauty);stats["MuzzleOffEffectsPixels"]=new{before,after};Require(after<before,"Turning the muzzle flash off removes it from the Effects pass");
   }
   // ---- graded Look: the group layers are graded on the CPU (premultiplied, RenderPassComposer), Everything and World on the GPU
   {
    var graded=look with{ExposureEv=.35,Temperature=.2,Tint=-.08,Contrast=1.25,Saturation=1.3,Vignette=.45,LetterboxAspect=2.39};
    var gf=await w.Gpu.CapturePassesAsync(F0,W,H,all,CancellationToken.None,true,null,graded);var gEverything=gf.Layers[RenderLayer.Everything].Beauty!;
    var gOrdinary=await w.Gpu.CaptureExportFrameAsync(F0,W,H,CancellationToken.None,true,null,graded);Require(gOrdinary.AsSpan().SequenceEqual(gEverything),"With a graded Look (exposure, white balance, contrast, saturation, vignette, letterbox) raster Everything is still the ordinary export frame");
    var gstack=Stack(gf);var gc=Diff(gstack,gEverything,6);Png(gstack,W,H,Path.Combine(root,"graded-recomposed.png"));Png(gEverything,W,H,Path.Combine(root,"graded-everything.png"));
    var bar=(int)Math.Floor(H*(1-Math.Min(1,W/(2.39*H)))/2);var barAlpha=0;for(var y=0;y<bar;y++)for(var x=0;x<W;x++)foreach(var l in new[]{RenderLayer.Players,RenderLayer.FirstPerson,RenderLayer.Effects})if(gf.Layers[l].Beauty![(y*W+x)*4+3]!=0||gf.Layers[l].Beauty![((H-1-y)*W+x)*4+3]!=0)barAlpha++;
    stats["GradedRecompose"]=new{graded.ExposureEv,graded.Temperature,graded.Tint,graded.Contrast,graded.Saturation,graded.Vignette,graded.LetterboxAspect,gc.Mean,gc.Max,Over6=gc.Pixels,LetterboxRows=bar,BarAlpha=barAlpha};
    Require(bar>0&&barAlpha==0&&gc.Mean<1.5&&gc.Pixels<W*H/50,"Graded group layers recompose the graded Everything frame (premultiplied over), letterbox bars included");
   }
   // ---- traced passes (small): Everything = the ordinary trace, layers carry the beauty's own pixels, mattes agree with raster,
   // the stack recomposes, group coverages partition Everything
   const int tw=640,th=360;
   async Task<(PassFrame Frame,byte[] Plain)> TracedPasses(string name,string label,ReplayFrame f,PassFrame raster,CompositionSettings tlook,bool determinism,double fpIou,double playersIou,double fxIou)
   {
    var fpOn=f.FirstPersonWeapon;var tf=await w.Gpu.CapturePassesAsync(f,tw,th,all,CancellationToken.None,fpOn,null,tlook);
    Sheet(tf,all,Path.Combine(root,name+"-passes-sheet.png"),$"Path-traced passes · {label} · {(tlook.AdaptiveSampling?"adaptive, up to ":"")}{RenderSettings.Samples} spp · {f.TimeMs/1000d:0.000} s");
    var plain=await w.Gpu.CapturePathTracedFrameAsync(f,tw,th,RenderSettings.Samples,null,fpOn,tlook);var te=tf.Layers[RenderLayer.Everything];var dd=Diff(plain,te.Beauty!,2);
    var st=new Dictionary<string,object>();stats["Traced:"+name]=st;st["EverythingVsOrdinary"]=new{Identical=plain.AsSpan().SequenceEqual(te.Beauty),dd.Pixels,dd.Max,dd.Mean};
    Require(dd.Pixels<=tw*th/200&&dd.Max<=24,$"{label}: traced Everything matches the ordinary traced frame (same samples)");
    if(determinism){var again=await w.Gpu.CapturePassesAsync(f,tw,th,all,CancellationToken.None,fpOn,null,tlook);Require(SameFrame(tf,again),$"{label}: traced passes are deterministic, a second trace is identical in every stream");}
    // noise match: where a layer fully owns a pixel its colour is the traced beauty's pixel
    var tp=tf.Layers[RenderLayer.Players];var tfp=tf.Layers[RenderLayer.FirstPerson];var tfx=tf.Layers[RenderLayer.Effects];
    bool Same(byte[] a,byte[] b,int i,int tolerance)=>Math.Abs(a[i*4]-b[i*4])<=tolerance&&Math.Abs(a[i*4+1]-b[i*4+1])<=tolerance&&Math.Abs(a[i*4+2]-b[i*4+2])<=tolerance;
    int owned=0,same=0,fxOwned=0,fxSame=0;
    for(var i=0;i<tw*th;i++){foreach(var layer in new[]{tp,tfp}){if(layer.Matte![i]!=255)continue;owned++;if(Same(layer.Beauty!,te.Beauty!,i,1))same++;}if(tfx.Matte![i]==255){fxOwned++;if(Same(tfx.Beauty!,te.Beauty!,i,2))fxSame++;}}
    st["NoiseMatch"]=new{owned,same,fxOwned,fxSame};
    if(owned>500)Require(same>=owned*95/100,$"{label}: traced Players/First-person layers carry the beauty's own pixels where they own them (noise matches)");
    if(fxOwned>500)Require(fxSame>=fxOwned*95/100,$"{label}: the traced Effects layer carries the beauty's own pixels where it owns them");
    // traced mattes agree with raster mattes (downscaled raster coverage)
    double Iou(byte[] traced,byte[] r){int both=0,either=0;for(var y=0;y<th;y++)for(var x=0;x<tw;x++){var a=traced[y*tw+x]>127;var b=r[(y*2)*W+x*2]>127;if(a&&b)both++;if(a||b)either++;}return either==0?1:both/(double)either;}
    int RasterCount(RenderLayer l)=>Count(raster.Layers[l].Matte,v=>v>127);
    var iou=new{FirstPerson=Iou(tfp.Matte!,raster.Layers[RenderLayer.FirstPerson].Matte!),Players=Iou(tp.Matte!,raster.Layers[RenderLayer.Players].Matte!),Effects=Iou(tfx.Matte!,raster.Layers[RenderLayer.Effects].Matte!),
     RasterPixels=new{FirstPerson=RasterCount(RenderLayer.FirstPerson),Players=RasterCount(RenderLayer.Players),Effects=RasterCount(RenderLayer.Effects)}};st["MatteIoU"]=iou;
    Require(iou.FirstPerson>=fpIou&&iou.Players>=playersIou&&iou.Effects>=fxIou,$"{label}: traced and raster mattes agree (intersection over union: first-person {iou.FirstPerson:0.000}, players {iou.Players:0.000}, effects {iou.Effects:0.000})");
    // raster and traced Everything see the same surfaces: where one map/player/effect group fully owns a traced pixel, the raster
    // depth (best of the 2x2 block) is within 5 % and the normal within ~25 degrees (first-person depth uses the gun's own space)
    {
     var rd=raster.Layers[RenderLayer.Everything].Depth!;var rn=raster.Layers[RenderLayer.Everything].Normal!;var cg=tf.EverythingGroups!;int solid=0,depthOk=0,normalOk=0;
     for(var y=0;y<th;y++)for(var x=0;x<tw;x++)
     {
      var i=y*tw+x;if(te.Matte![i]!=255||!(cg[i*4]==255||cg[i*4+1]==255||cg[i*4+3]==255))continue;var dt=te.Depth![i];if(!float.IsFinite(dt)||dt<=0)continue;solid++;
      double tx=te.Normal![i*3],ty=te.Normal[i*3+1],tz=te.Normal[i*3+2];var tl=Math.Sqrt(tx*tx+ty*ty+tz*tz);double bestDepth=double.MaxValue,bestDot=-1;
      for(var k=0;k<4;k++){var r=(y*2+k/2)*W+x*2+k%2;if(!float.IsFinite(rd[r]))continue;bestDepth=Math.Min(bestDepth,Math.Abs(rd[r]-dt)/dt);if(tl>1e-6)bestDot=Math.Max(bestDot,(rn[r*3]*tx+rn[r*3+1]*ty+rn[r*3+2]*tz)/tl);}
      if(bestDepth<=.05)depthOk++;if(bestDot>=.9)normalOk++;
     }
     st["RasterTracedData"]=new{solid,depthOk,normalOk};
     Require(solid>1000&&depthOk>=solid*9/10&&normalOk>=solid*85/100,$"{label}: raster and traced depth/normals see the same surfaces (depth within 5 % on {depthOk*100d/Math.Max(1,solid):0.0} %, normals on {normalOk*100d/Math.Max(1,solid):0.0} % of {solid} solid pixels)");
    }
    var tstack=Stack(tf);var tc=Diff(tstack,te.Beauty!,6);st["Recompose"]=new{tc.Mean,tc.Max,Over6=tc.Pixels};Png(tstack,tw,th,Path.Combine(root,name+"-recomposed.png"));
    Require(tc.Mean<4&&tc.Pixels<tw*th/10,$"{label}: traced layers recompose the traced Everything frame (premultiplied over)");
    var tg=tf.EverythingGroups!;var off=0;for(var i=0;i<tw*th;i++){var total=tg[i*4]+tg[i*4+1]+tg[i*4+2]+tg[i*4+3];if(Math.Abs(total-te.Matte![i])>4)off++;}Require(off==0,$"{label}: traced group coverages partition the Everything matte");
    st["SharedWorldMaterialParts"]=w.Gpu.TraceSharedWorldMaterialParts;
    return(tf,plain);
   }
   {
    RenderSettings.Quality=1;var tlook=look with{AdaptiveSampling=false};
    try
    {
     var (_,plain)=await TracedPasses("traced","Shot frame",F0,frame,tlook,true,.9,.6,0);
     // cancelling a traced pass render (the progress overlay's Cancel: the job's token, then the GPU trace) leaves no pass state
     RenderSettings.Quality=3;var started=new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);using var cts=new CancellationTokenSource();
     var pending=w.Gpu.CapturePassesAsync(F0,W,H,all,cts.Token,true,n=>{if(n>0)started.TrySetResult();},tlook);await started.Task.WaitAsync(TimeSpan.FromMinutes(3));
     var activeWhileTracing=w.Gpu.TracePassAovsActive;var bytesWhileTracing=w.Gpu.TracePassAovBytes;cts.Cancel();w.Gpu.CancelTrace();var activeAfterCancel=w.Gpu.TracePassAovsActive;
     var cancelled=false;try{await pending;}catch(OperationCanceledException){cancelled=true;}
     var callbacks=w.Gpu.RenderCallbacks;for(var k=0;k<200&&w.Gpu.RenderCallbacks<callbacks+2;k++){w.Gpu.Invalidate();await Task.Delay(20);}
     stats["TracedPassCancel"]=new{activeWhileTracing,bytesWhileTracing,cancelled,activeAfterCancel,BytesAfterNextFrame=w.Gpu.TracePassAovBytes,w.Gpu.TraceBusy,w.Gpu.TracePassesBusy};
     Require(activeWhileTracing&&bytesWhileTracing==(long)W*H*GpuWorldRenderer.PassAovVec4*16&&cancelled&&!activeAfterCancel&&w.Gpu.TracePassAovBytes==0&&!w.Gpu.TracePassesBusy,"Cancelling a path-traced pass render switches the pass AOV kernel off at once and frees its buffer on the next frame");
     RenderSettings.Quality=1;var after=await w.Gpu.CapturePathTracedFrameAsync(F0,tw,th,RenderSettings.Samples,null,true,tlook);
     Require(!w.Gpu.TracePassAovsActive&&after.AsSpan().SequenceEqual(plain),"After a cancelled pass render, ordinary traces run without the pass AOV variant and match the earlier traced frame byte for byte");
    }
    finally{RenderSettings.Quality=0;}
   }
   // ---- opaque ability geometry in front of the map/players and under the gun: Iso's Kill Contract arena and covers, her own POV
   {
    var iso=match.Players.Single(p=>p.CharacterGuid==1204).Index;w.SelectPlayer(iso);w.SelectTab(1);PassFrame? isoFrame=null;ReplayFrame? isoSource=null;
    foreach(var t in new long[]{525378,525900,526300,524000,522500})
    {
     w.SeekTo(t);await PlayerVisibilityVerification.Settle(w);var f=w.Current!;if(!f.FirstPersonWeapon||f.Pov==PovKind.None)continue;
     var pf=await w.Gpu.CapturePassesAsync(f,W,H,all,CancellationToken.None,true,null,look);var h=Holdouts(pf);
     if(h.FxFull>=2000&&h.FpFull>3000){isoFrame=pf;isoSource=f;stats["IsoFrame"]=new{f.TimeMs,Player=iso,w.Gpu.LastAbilityCoversDrawn,w.Gpu.LastAbilityRealmDrawn,h.FxFull,h.FpFull,h.PlayerFull};break;}
    }
    Require(isoFrame is not null&&isoSource is not null,"A recorded Iso POV frame shows opaque ability geometry (Kill Contract arena/covers) and her gun");
    var I=isoFrame!;var ih=Holdouts(I);stats["IsoRasterHoldouts"]=ih;Sheet(I,all,Path.Combine(root,"iso-raster-passes-sheet.png"),$"Raster passes · Iso Kill Contract · {isoSource!.TimeMs/1000d:0.000} s · Iso POV");
    Require(ih.FxFull>=2000&&ih.FxMiss<=ih.FxFull/50,$"Iso arena: the Effects layer is opaque wherever Everything sees opaque ability geometry ({ih.FxFull} pixels)");
    Require(ih.FxDataMiss<=ih.FxFull/100&&ih.FxDataLeak<=ih.FxNone/1000&&ih.FxDepthBad<=ih.FxFull/200,"Iso arena: Effects depth/normal coverage and depth equal Everything's opaque ability geometry (held out by map and players, cut under the gun)");
    // Owner camera/hand particles intentionally draw over the gun. Isolate them without changing the opaque arena, gun pose or
    // normal draw order; the original under-gun threshold still applies to the complete world-effects layer.
    var priorPovFilter=NativeVfxScene.PovSourceFilter;PassFrame worldOnly;string worldBefore,worldDuring;
    string WorldSignature()=>Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(NativeVfxScene.World(isoSource).Select(p=>new{p.Source,p.Vertices,p.Indices,p.Alpha,p.Additive,p.Lit,Material=p.Surface.Material,Texture=p.Surface.Key}))));
    var gun=GeneralPovWeapon.SampleShown(isoSource)!;var gunBounds=gun.Bounds;var gunPose=GeneralPovWeapon.PoseInfo(isoSource);var rig=PovRigAnimation.LoadBundled();var grip=rig.ArmBoneUe(gun,"R_WeaponPoint");
    var cameraParts=NativeVfxScene.Pov(isoSource);var equippedParts=NativeVfxScene.Hands(isoSource,gun);var containers=AbilityViewmodels.HandsOf(gun).Select(s=>s.Effect.Spec.Fxc).ToHashSet(StringComparer.Ordinal);
    var handParts=NativeVfxScene.PovHands(isoSource,b=>rig.ArmBoneUe(gun,b)).Where(p=>!containers.Any(c=>p.Source.StartsWith(c,StringComparison.Ordinal))).Concat(equippedParts).ToArray();
    var povSources=cameraParts.Concat(handParts).Select(p=>p.Source).Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal).ToArray();worldBefore=WorldSignature();
    try{NativeVfxScene.PovSourceFilter=_=>false;worldDuring=WorldSignature();worldOnly=await w.Gpu.CapturePassesAsync(isoSource,W,H,all,CancellationToken.None,true,null,look);}
    finally{NativeVfxScene.PovSourceFilter=priorPovFilter;}
    var wh=Holdouts(worldOnly);var restored=await w.Gpu.CapturePassesAsync(isoSource,W,H,all,CancellationToken.None,true,null,look);var restoredGun=GeneralPovWeapon.SampleShown(isoSource)!;
    var firstPersonSame=I.Layers[RenderLayer.FirstPerson].Beauty!.AsSpan().SequenceEqual(worldOnly.Layers[RenderLayer.FirstPerson].Beauty!)&&I.Layers[RenderLayer.FirstPerson].Matte!.AsSpan().SequenceEqual(worldOnly.Layers[RenderLayer.FirstPerson].Matte!);
    var overlapChanged=0;for(var p=0;p<W*H;p++)if(I.EverythingGroups![p*4+2]==255&&I.Layers[RenderLayer.Effects].Matte![p]>8&&worldOnly.Layers[RenderLayer.Effects].Matte![p]<=8)overlapChanged++;
    stats["IsoPovIsolation"]=new{Sources=povSources,CameraParts=cameraParts.Count,HandParts=handParts.Length,WorldBefore=worldBefore,WorldDuring=worldDuring,WorldAfter=WorldSignature(),FullUnderGun=ih.FxUnderGun,WorldUnderGun=wh.FxUnderGun,overlapChanged,firstPersonSame,GunPose=gunPose,GunBounds=gunBounds.ToString()};
    Sheet(worldOnly,all,Path.Combine(root,"iso-raster-world-effects-only-sheet.png"),"Iso arena · native owner POV effects isolated off");
    Require(worldBefore==worldDuring&&worldBefore==WorldSignature()&&firstPersonSame&&gunBounds==restoredGun.Bounds&&Equals(gunPose,GeneralPovWeapon.PoseInfo(isoSource))&&grip==rig.ArmBoneUe(restoredGun,"R_WeaponPoint"),"Iso arena: owner POV isolation preserves native world source geometry and the exact first-person gun pixels and pose");
    Require(wh.FxUnderGun<=wh.FpFull/200,"Iso arena: the world Effects layer is cut under the first-person gun");
    Require(povSources.Length>0&&cameraParts.Count+handParts.Length>0&&overlapChanged>1000,"Iso arena: nonempty native owner POV source paths account for the intended Effects overlap on the gun");
    Require(SameFrame(I,restored),"Iso arena: restoring the null owner POV filter restores every original pass byte");
    Require(ih.FxOpaqueOverHidden<=Math.Max(20,(ih.WorldFull+ih.PlayerFull)/500),"Iso arena: no opaque Effects alpha where Everything sees only the map or a player");
    Require(ih.WorldLeak==0&&ih.FpMiss<=ih.FpFull/200&&ih.FpLeak<=ih.FpNone/500,"Iso arena: players hold out behind the map and the first-person layer matches Everything");
    var ie=I.Layers[RenderLayer.Everything].Beauty!;var isoOrdinary=await w.Gpu.CaptureExportFrameAsync(isoSource,W,H,CancellationToken.None,true,null,look);Require(isoOrdinary.AsSpan().SequenceEqual(ie),"Iso arena: raster Everything beauty is byte-identical to the ordinary export frame");
    var istack=Stack(I);var ic=Diff(istack,ie,6);Png(istack,W,H,Path.Combine(root,"iso-raster-recomposed.png"));Png(ie,W,H,Path.Combine(root,"iso-raster-everything.png"));stats["IsoRasterRecompose"]=new{ic.Mean,ic.Max,Over6=ic.Pixels};
    Require(ic.Mean<1.5&&ic.Pixels<W*H/50,"Iso arena: World, Players, First-person and Effects recompose the Everything frame");
    RenderSettings.Quality=1;
    try
    {
     await TracedPasses("iso-traced","Iso arena",isoSource,I,look with{AdaptiveSampling=false},false,.9,ih.PlayerFull>200?.6:0,.9);
     // adaptive sampling is the default for traced renders: the AOV variant must not change which pixels settle
     await TracedPasses("iso-traced-adaptive","Iso arena, adaptive",isoSource,I,look with{AdaptiveSampling=true},true,.9,ih.PlayerFull>200?.6:0,.9);
    }
    finally{RenderSettings.Quality=0;}
   }
   // ---- effect switches in the viewport
   var panel=w.EffectsPanel;async Task<(byte[] Px,int W,int H,int M,int PM,int T,int I,int V)> View(){w.Refresh();await PlayerVisibilityVerification.Settle(w);var c=await w.Gpu.CaptureGpuPixelsAsync();return(c.Pixels,c.Width,c.Height,w.Gpu.LastShotMuzzlesDrawn,w.Gpu.LastPovShotMuzzlesDrawn,w.Gpu.LastShotTracersDrawn,w.Gpu.LastShotImpactsDrawn,w.Gpu.LastNativeVfxParts+w.Gpu.LastPovNativeVfxParts);}
   {
    // a third-person shot camera on the firing frame: tracers and impacts drawn in the world
    w.SelectTab(0);w.SeekTo(chosen.TimeMs+20);var impact=chosen.Impacts.First(i=>i.VictimPlayer>=0).PointCm;var origin=chosen.OriginCm;var mid=new Point3D((origin.X+impact.X)/2,(origin.Y+impact.Y)/2,(origin.Z+impact.Z)/2);
    var side=Vector3D.CrossProduct(impact-origin,new(0,0,1));side.Normalize();w.SetFreePoseForChecks(ReynaKitVerification.LookAt(mid+side*350+new Vector3D(0,0,120),mid,80));
    var on=await View();panel.SetForChecks(1,false,1);var noMuzzle=await View();panel.SetForChecks(1,true,1);panel.SetForChecks(2,false,1);var noTracer=await View();panel.SetForChecks(2,true,1);panel.SetForChecks(3,false,1);var noImpact=await View();panel.SetForChecks(3,true,1);
    stats["ShotSwitches"]=new{On=new{on.M,on.T,on.I},MuzzleOff=new{noMuzzle.M,noMuzzle.T},TracerOff=new{noTracer.T,noTracer.M},ImpactOff=new{noImpact.I,noImpact.T}};
    Require(on.T+on.M+on.I>0&&noMuzzle.M==0&&noTracer.T==0&&noImpact.I==0&&noMuzzle.T==on.T&&noTracer.M==on.M,"Muzzle, Tracers and Impacts switch off independently in the viewport");
    Png(on.Px,on.W,on.H,Path.Combine(root,"switch-shot-on.png"));Png(noTracer.Px,noTracer.W,noTracer.H,Path.Combine(root,"switch-shot-no-tracers.png"));
    panel.SetForChecks(2,true,.25);var dim=await View();panel.SetForChecks(2,true,1);var full=Diff(on.Px,noTracer.Px,6).Pixels;var dimmed=Diff(dim.Px,on.Px,6).Pixels;stats["TracerStrength25"]=new{ChangedFromFull=dimmed,FullVsOff=full};
    Require(dim.T==on.T&&dimmed>0,"Tracer strength scales the drawn tracers without removing them");
    Environment.SetEnvironmentVariable("MVM_SHOT_EFFECTS_OFF","1");try{panel.Refresh();var forced=await View();Require(forced.T==0&&forced.M==0&&!panel.Box(2).IsEnabled,"MVM_SHOT_EFFECTS_OFF=1 still forces shot effects off, and the panel shows it");}finally{Environment.SetEnvironmentVariable("MVM_SHOT_EFFECTS_OFF",null);panel.Refresh();}
   }
   {
    // a made-up flash and nearsight on a recorded player's own view: over the whole picture, never see-through, gone with the switch, and
    // not in the free camera
    var t=chosen.TimeMs+20;void Blind(string kind,long left)=>PlayerBlinds.CheckRows=PlayerBlinds.Read(JsonSerializer.SerializeToUtf8Bytes(new{schema=PlayerBlinds.Schema,source_replay_sha256=ReplayPacks.Active.ReplaySha256,blinds=new[]{new{player=chosen.Shooter,start_ms=t-1000,end_ms=t+left,kind,actor_class="/Game/Test/Blind"}}}),ReplayPacks.Active.ReplaySha256,ReplayPacks.Active.DurationMs,match.Players.Count);
    static int SeeThrough(byte[] px,byte[] plain){var n=0;for(var i=3;i<px.Length;i+=4)if(px[i]<plain[i])n++;return n;}
    static int Darker(byte[] px,byte[] plain){var n=0;for(var i=0;i<px.Length;i++)if(i%4!=3&&px[i]+2<plain[i])n++;return n;}
    try
    {
     w.SelectPlayer(chosen.Shooter);w.SelectTab(1);w.SeekTo(t);var plain=await View();var plainFrame=await w.Gpu.CaptureExportFrameAsync(w.Current!,W,H,CancellationToken.None,true,null,look);
     Blind("flash",150);var flash=await View();var flashFrame=await w.Gpu.CaptureExportFrameAsync(w.Current!,W,H,CancellationToken.None,true,null,look);var covered=Diff(flash.Px,plain.Px,6).Pixels;
     Require(covered>flash.W*flash.H/2&&Darker(flash.Px,plain.Px)==0&&Darker(flashFrame,plainFrame)<=W*H/1000,"A flash brightens the player's whole view, in the viewport and in a rendered frame");
     Require(SeeThrough(flash.Px,plain.Px)==0&&SeeThrough(flashFrame,plainFrame)==0,"A half faded flash leaves the picture as solid as it was");
     Blind("nearsight",2000);var near=await View();Require(w.Gpu.LastNearsightDrawn&&Diff(near.Px,plain.Px,6).Pixels>near.W*near.H/20&&SeeThrough(near.Px,plain.Px)==0,"A nearsight darkens what is far away in the player's view");
     Png(flash.Px,flash.W,flash.H,Path.Combine(root,"switch-flash.png"));Png(near.Px,near.W,near.H,Path.Combine(root,"switch-nearsight.png"));
     panel.SetForChecks(EffectSwitches.BlindsIndex,false,1);var off=await View();Require(off.Px.AsSpan().SequenceEqual(plain.Px),"The switch takes flash and nearsight off the player's view");panel.SetForChecks(EffectSwitches.BlindsIndex,true,1);
     w.SelectTab(0);var free=await View();PlayerBlinds.CheckRows=null;var freePlain=await View();Require(free.Px.AsSpan().SequenceEqual(freePlain.Px),"The free camera is never blinded");
     stats["Blinds"]=new{TimeMs=t,FlashPixels=covered,Pixels=flash.W*flash.H};
    }
    finally{PlayerBlinds.CheckRows=null;panel.SetForChecks(EffectSwitches.BlindsIndex,true,1);w.SelectTab(0);}
   }
   {
    // Sova's recon bolt in flight: native ability VFX
    var data=AbilityData.LoadBundled();var proj=data.WorldObjects.Where(o=>o.ClassPath.EndsWith("Projectile_Hunter_Q_RevealBolt",StringComparison.Ordinal)).OrderBy(o=>o.StartMs).First(o=>NativeVfxScene.ImpactFor(data,o) is not null);var impact=NativeVfxScene.ImpactFor(data,proj)!;
    var t=(proj.StartMs+impact.StartMs)/2;var at=NativeVfxScene.Flight(proj,impact,(t-proj.StartMs)/1000d);var arrow=new Point3D(at.Position.X,-at.Position.Y,at.Position.Z);w.SeekTo(t);w.SetFreePoseForChecks(ReynaKitVerification.LookAt(arrow+new Vector3D(-160,120,60),arrow,70));
    var on=await View();panel.SetForChecks(0,false,1);var off=await View();panel.SetForChecks(0,true,.3);var weak=await View();panel.SetForChecks(0,true,1);
    var changed=Diff(on.Px,off.Px,6).Pixels;var weakChanged=Diff(weak.Px,on.Px,6).Pixels;stats["AbilitySwitch"]=new{t,On=on.V,Off=off.V,Weak=weak.V,changed,weakChanged};
    Require(on.V>0&&off.V==0&&changed>50,"The Abilities switch removes the native ability VFX");Require(weak.V==on.V&&weakChanged>0,"Abilities strength 30 % dims the same native parts");
    Png(on.Px,on.W,on.H,Path.Combine(root,"switch-ability-on.png"));Png(weak.Px,weak.W,weak.H,Path.Combine(root,"switch-ability-30.png"));Png(off.Px,off.W,off.H,Path.Combine(root,"switch-ability-off.png"));
    // the same bolt as render passes: its native lit meshes are opaque effect geometry in front of the map
    var bf=w.Current!;var bp=await w.Gpu.CapturePassesAsync(bf,W,H,all,CancellationToken.None,false,null,look);var bh=Holdouts(bp);stats["BoltRasterHoldouts"]=bh;Sheet(bp,all,Path.Combine(root,"bolt-raster-passes-sheet.png"),$"Raster passes · Sova recon bolt · {bf.TimeMs/1000d:0.000} s · shot camera");
    Require(bh.FxFull>=100&&bh.FxMiss<=Math.Max(2,bh.FxFull/50),$"Sova bolt: the Effects layer is opaque wherever Everything sees the bolt's opaque native meshes ({bh.FxFull} pixels)");
    Require(bh.FxDataMiss<=Math.Max(2,bh.FxFull/100)&&bh.FxDataLeak<=bh.FxNone/1000&&bh.FxDepthBad<=Math.Max(2,bh.FxFull/200),"Sova bolt: Effects depth/normal coverage and depth equal Everything's opaque effect geometry (held out by the map)");
    Require(bh.FxOpaqueOverHidden<=Math.Max(20,(bh.WorldFull+bh.PlayerFull)/500)&&bh.WorldLeak==0,"Sova bolt: no opaque Effects alpha where Everything sees only the map, and players hold out behind the map");
    var bstack=Stack(bp);var bc=Diff(bstack,bp.Layers[RenderLayer.Everything].Beauty!,6);stats["BoltRasterRecompose"]=new{bc.Mean,bc.Max,Over6=bc.Pixels};Require(bc.Mean<1.5&&bc.Pixels<W*H/50,"Sova bolt: the raster layers recompose the Everything frame");
    // environment overrides: the Abilities row shows them (MVM_NATIVE_VFX_OFF alone leaves ability meshes on the switch)
    try
    {
     Environment.SetEnvironmentVariable("MVM_NATIVE_VFX_OFF","1");panel.Refresh();var partly=await View();
     Require(partly.V==0&&panel.Box(0).IsEnabled&&panel.Badge(0).Visibility==Visibility.Visible,"MVM_NATIVE_VFX_OFF=1 removes native VFX and marks the Abilities row as partly off");
     Environment.SetEnvironmentVariable("MVM_ABILITIES_OFF","1");panel.Refresh();Require(!panel.Box(0).IsEnabled&&!panel.Field(0).IsEnabled&&panel.Badge(0).Visibility==Visibility.Visible,"MVM_NATIVE_VFX_OFF=1 with MVM_ABILITIES_OFF=1 forces the whole Abilities row off, and the panel shows it");
    }
    finally{Environment.SetEnvironmentVariable("MVM_NATIVE_VFX_OFF",null);Environment.SetEnvironmentVariable("MVM_ABILITIES_OFF",null);panel.Refresh();}
    Require(panel.Box(0).IsEnabled&&panel.Badge(0).Visibility==Visibility.Collapsed,"Without overrides the Abilities row is plain again");
   }
   {
    // a close third-person player: a large Players layer. The World plate is the map alone, so the player's shadow on the map is not
    // in it (documented limit): the stack can differ from Everything on map-only pixels only by being brighter there.
    var victim=chosen.Impacts.First(i=>i.VictimPlayer>=0).VictimPlayer;var t=chosen.TimeMs-500;var r=match.Sample(victim,t)!.Value.NativeRootCm;w.SeekTo(t);
    PassFrame? close=null;HoldoutCounts? ch=null;object? offset=null;CameraPose? best=null;
    foreach(var (dx,dy) in new[]{(230,200),(-230,200),(230,-200),(-230,-200)})
    {
     var pose=ReynaKitVerification.LookAt(new Point3D(r.X+dx,r.Y+dy,r.Z+130),new Point3D(r.X,r.Y,r.Z-20),60);w.SetFreePoseForChecks(pose);await PlayerVisibilityVerification.Settle(w);
     var pf=await w.Gpu.CapturePassesAsync(w.Current!,W,H,all,CancellationToken.None,false,null,look);var h=Holdouts(pf);if(ch is null||h.PlayerFull>ch.PlayerFull){close=pf;ch=h;offset=new{dx,dy};best=pose;}
    }
    var C=close!;var cg=C.EverythingGroups!;var ce=C.Layers[RenderLayer.Everything].Beauty!;var cs=Stack(C);var cc=Diff(cs,ce,6);int mapDiff=0,brighter=0;
    for(var i=0;i<W*H;i++){if(cg[i*4]!=255)continue;var d=Math.Max(Math.Abs(cs[i*4]-ce[i*4]),Math.Max(Math.Abs(cs[i*4+1]-ce[i*4+1]),Math.Abs(cs[i*4+2]-ce[i*4+2])));if(d<=6)continue;mapDiff++;if(cs[i*4]+cs[i*4+1]+cs[i*4+2]>ce[i*4]+ce[i*4+1]+ce[i*4+2])brighter++;}
    stats["ClosePlayer"]=new{victim,TimeMs=t,Offset=offset,Holdouts=ch,Recompose=new{cc.Mean,cc.Max,Over6=cc.Pixels},MapPixelsDiffering=mapDiff,MapPixelsBrighterInStack=brighter};
    Sheet(C,all,Path.Combine(root,"close-player-passes-sheet.png"),$"Raster passes · close player {victim} · {t/1000d:0.000} s · shot camera");Png(cs,W,H,Path.Combine(root,"close-player-recomposed.png"));Png(ce,W,H,Path.Combine(root,"close-player-everything.png"));
    Require(ch!.PlayerFull>=15000&&ch.PlayerMiss<=ch.PlayerFull/50&&ch.WorldLeak==0&&ch.InFrontBad<=ch.InFront/200,$"A close player ({ch.PlayerFull} pixels): the Players layer is opaque over the body, held out by the map and in front of the plate");
    Require(mapDiff==0||brighter>=mapDiff*95/100,"At the close player, the raster stack differs from Everything on map-only pixels only where the World plate is brighter (a player shadow is never in the plate)");
    // path traced, players cast real shadows; the World trace has none: measured, documented as a limit
    RenderSettings.Quality=1;
    try
    {
     w.SetFreePoseForChecks(best!);await PlayerVisibilityVerification.Settle(w);var (ct,_)=await TracedPasses("close-traced","Close player",w.Current!,C,look with{AdaptiveSampling=false},false,0,.85,0);
     var tg2=ct.EverythingGroups!;var te2=ct.Layers[RenderLayer.Everything].Beauty!;var ts2=Stack(ct);int map2=0,diff2=0,bright2=0;long darkening=0;
     for(var i=0;i<tw*th;i++){if(tg2[i*4]!=255)continue;map2++;int a2=te2[i*4]+te2[i*4+1]+te2[i*4+2],b2=ts2[i*4]+ts2[i*4+1]+ts2[i*4+2];if(Math.Abs(a2-b2)<=36)continue;diff2++;if(b2>a2){bright2++;darkening+=b2-a2;}}
     stats["ClosePlayerTracedShadow"]=new{MapPixels=map2,DifferingBySumAbove36=diff2,PlateBrighter=bright2,MeanBrighterBy=bright2==0?0:darkening/(3.0*bright2)};
    }
    finally{RenderSettings.Quality=0;}
   }
   {
    // Reyna's Dismiss body: agent states
    var windows=AgentKitStates.All();var dismiss=windows.Where(x=>x.Kind=="dismiss").First(x=>match.Sample(x.Player,(x.StartMs+x.EndMs)/2) is {Alive:true});var t=(dismiss.StartMs+dismiss.EndMs)/2;var root3=match.Sample(dismiss.Player,t)!.Value.NativeRootCm;
    w.SeekTo(t);w.SetFreePoseForChecks(ReynaKitVerification.LookAt(new Point3D(root3.X+230,root3.Y+200,root3.Z+110),new Point3D(root3.X,root3.Y,root3.Z+20),60));
    var on=await View();var ghost=w.Gpu.PlayerSource!.Sample(t).Single(p=>p.Player==dismiss.Player).Effect;panel.SetForChecks(4,false,1);var off=await View();var plain=w.Gpu.PlayerSource!.Sample(t).Single(p=>p.Player==dismiss.Player).Effect;panel.SetForChecks(4,true,.4);var weak=await View();panel.SetForChecks(4,true,1);
    var changed=Diff(on.Px,off.Px,6).Pixels;var weakChanged=Diff(weak.Px,on.Px,6).Pixels;stats["AgentStateSwitch"]=new{t,dismiss.Player,ghost,plain,changed,weakChanged};
    Require(ghost=="reyna_dismiss"&&plain is null&&changed>100,"The Agent states switch turns Reyna's Dismiss body back to her normal body");Require(weakChanged>0,"Agent states strength 40 % changes the Dismiss body's look");
   }
   // ---- persistence through the studio
   {
    RenderSettings.Passes=new RenderPassSettings{DepthFarM=60}.With(RenderLayer.Players,RenderPass.Beauty,true).With(RenderLayer.Players,RenderPass.Matte,true);panel.SetForChecks(1,true,.6);panel.SetForChecks(0,false,1);
    Require(w.SaveProject(),"The project saves");var reopened=store.Open(session.PathName,match.DurationMs).Project;var text=File.ReadAllText(session.PathName);
    Require(reopened.Effects==EffectSwitches.Current&&reopened.Render.Passes is {DepthFarM:60}&&reopened.Render.Passes.Streams.SequenceEqual(["players.beauty","players.matte"])&&text.Contains("\"Effects\""),"Effect switches and the Passes grid survive save and reopen");
    panel.SetForChecks(1,true,1);panel.SetForChecks(0,true,1);RenderSettings.Passes=new();Require(w.SaveProject()&&!File.ReadAllText(session.PathName).Contains("\"Effects\"")&&!File.ReadAllText(session.PathName).Contains("\"Passes\""),"Back at defaults, the saved project holds no Effects or Passes members");
   }
   // ---- a real work-area render job: PNG sequence + every stream, then MP4 + a few streams
   {
    w.SelectPlayer(chosen.Shooter);w.SelectTab(1);w.SeekTo(chosen.TimeMs);w.Timeline.SetWorkArea(new(chosen.TimeMs,chosen.TimeMs+125),true);RenderSettings.CustomFrameRate="24";RenderSettings.Video=false;RenderSettings.Passes=all;
    var muzzleHalf=EffectSwitches.Default with{Muzzle=new(true,.5)};EffectSwitches.Current=muzzleHalf;var output=await w.RenderSequenceAsync(false,false)??throw new InvalidOperationException("The PNG pass render did not finish: "+w.StatusText);EffectSwitches.Current=EffectSwitches.Default;
    var passRoot=output+" passes";var manifest=JsonDocument.Parse(File.ReadAllText(Path.Combine(passRoot,"passes.json"))).RootElement;var frames=manifest.GetProperty("FrameCount").GetInt32();var streams=manifest.GetProperty("Streams").EnumerateArray().ToArray();
    Require(manifest.GetProperty("Complete").GetBoolean()&&frames==3&&streams.Length==25,"The job writes passes.json for 3 frames and 25 streams (20 PNG + 5 EXR)");
    var hashesOk=manifest.GetProperty("Frames").EnumerateArray().SelectMany(f=>f.GetProperty("Files").EnumerateArray()).All(f=>ProjectSession.Hash(Path.Combine(passRoot,f.GetProperty("File").GetString()!))==f.GetProperty("Sha256").GetString());
    Require(hashesOk&&streams.All(s=>Directory.GetFiles(Path.Combine(passRoot,s.GetProperty("Folder").GetString()!)).Length==frames),"Every stream has one file per frame and every file matches its recorded hash");
    var proof=File.ReadAllText(Path.Combine(output,"proof.json"));Require(proof.Contains("\"Effects\"")&&proof.Contains("\"Passes\""),"The render proof records the non-default effect switches and the passes folder");
    for(var i=0;i<frames;i++)
    {
     static byte[] Decode(string file){var f=new PngBitmapDecoder(new Uri(file),BitmapCreateOptions.PreservePixelFormat,BitmapCacheOption.OnLoad).Frames[0];BitmapSource b=f.Format==PixelFormats.Bgra32?f:new FormatConvertedBitmap(f,PixelFormats.Bgra32,null,0);var px=new byte[b.PixelWidth*b.PixelHeight*4];b.CopyPixels(px,b.PixelWidth*4,0);return px;}
     var main=Decode(Path.Combine(output,$"frame-{i:0000}.png"));var beauty=Decode(Path.Combine(passRoot,"everything_beauty",$"everything_beauty.{i:0000}.png"));Require(main.AsSpan().SequenceEqual(beauty),$"Frame {i}: the main sequence frame equals the Everything beauty stream");
     var exr=PassEncoders.ReadExr(File.ReadAllBytes(Path.Combine(passRoot,"everything_depth_raw",$"everything_depth.{i:0000}.exr")),out var ew,out var eh);var dpng=new PngBitmapDecoder(new Uri(Path.Combine(passRoot,"everything_depth",$"everything_depth.{i:0000}.png")),BitmapCreateOptions.PreservePixelFormat,BitmapCacheOption.OnLoad).Frames[0];var d16=new ushort[ew*eh];dpng.CopyPixels(d16,ew*2,0);
     var far=manifest.GetProperty("DepthFarCm").GetDouble();var bad=0;for(var k=0;k<d16.Length;k++){var z=exr[k];var expected=z>=PassEncoders.ExrNoSurface?65535:(ushort)Math.Round(Math.Clamp(z/far,0,1)*65535);if(Math.Abs(expected-d16[k])>1)bad++;}
     Require(ew==W&&eh==H&&bad==0,$"Frame {i}: the 16-bit depth PNG is the EXR's raw depth normalised to the job's range");
     if(i==0)
     {
      // the job's own EXR through the independent decoder: ffmpeg reads its Y channel as grey, and Y equals Z
      var exrFile=Path.Combine(passRoot,"everything_depth_raw","everything_depth.0000.exr");var y=PassEncoders.ReadExr(File.ReadAllBytes(exrFile),out _,out _,out var names,"Y");var ffJob=await FfmpegGray(exrFile);
      var ffBad=ffJob.Samples.Length==exr.Length?exr.Where((v,k)=>v!=ffJob.Samples[k]).Count():-1;stats["FfmpegJobExr"]=new{File=Path.GetRelativePath(root,exrFile),Channels=names,ffJob.Exit,Samples=ffJob.Samples.Length,Mismatched=ffBad,ffJob.Error};
      Require(names.SequenceEqual(["Y","depth.Z"])&&y.AsSpan().SequenceEqual(exr)&&ffJob.Exit==0&&ffBad==0,"A job's depth EXR holds identical Y and depth.Z channels, and the bundled ffmpeg decodes it to exactly those floats");
     }
    }
    stats["PngJob"]=new{Output=Path.GetRelativePath(root,output),Passes=Path.GetRelativePath(root,passRoot),frames,Streams=streams.Length};
    RenderSettings.Video=true;RenderSettings.Passes=new RenderPassSettings().With(RenderLayer.Players,RenderPass.Beauty,true).With(RenderLayer.FirstPerson,RenderPass.Matte,true).With(RenderLayer.Everything,RenderPass.Depth,true);w.Timeline.SetWorkArea(new(chosen.TimeMs,chosen.TimeMs+84),true);
    var movie=await w.RenderSequenceAsync(false,false)??throw new InvalidOperationException("The MP4 pass render did not finish: "+w.StatusText);var mp4Passes=Path.ChangeExtension(movie,null)+" passes";var m2=JsonDocument.Parse(File.ReadAllText(Path.Combine(mp4Passes,"passes.json"))).RootElement;
    Require(File.Exists(movie)&&m2.GetProperty("Complete").GetBoolean()&&m2.GetProperty("FrameCount").GetInt32()==JsonDocument.Parse(File.ReadAllText(movie+".json")).RootElement.GetProperty("FrameTimesMs").GetArrayLength()&&m2.GetProperty("Streams").GetArrayLength()==4,"An MP4 render writes its movie plus the selected pass streams in sync");
    RenderSettings.Passes=new RenderPassSettings{StraightAlpha=true}.With(RenderLayer.FirstPerson,RenderPass.Beauty,true).With(RenderLayer.FirstPerson,RenderPass.Matte,true);await w.RenderStillAsync(false);var still=w.LastRenderPath??"";var stillPasses=Path.ChangeExtension(still,null)+" passes";
    var sm=JsonDocument.Parse(File.ReadAllText(Path.Combine(stillPasses,"passes.json"))).RootElement;
    Require(File.Exists(still)&&File.Exists(Path.Combine(stillPasses,"firstperson_matte","firstperson_matte.0000.png"))&&sm.GetProperty("Complete").GetBoolean(),"A still render writes its PNG plus the selected passes for that frame");
    {
     static byte[] Rgba(string file){var f=new PngBitmapDecoder(new Uri(file),BitmapCreateOptions.PreservePixelFormat,BitmapCacheOption.OnLoad).Frames[0];BitmapSource b=f.Format==PixelFormats.Bgra32?f:new FormatConvertedBitmap(f,PixelFormats.Bgra32,null,0);var px=new byte[b.PixelWidth*b.PixelHeight*4];b.CopyPixels(px,b.PixelWidth*4,0);return px;}
     var straightPx=Rgba(Path.Combine(stillPasses,"firstperson_beauty","firstperson_beauty.0000.png"));var glowPx=Rgba(Path.Combine(stillPasses,"firstperson_glow","firstperson_glow.0000.png"));
     var mattePng=new PngBitmapDecoder(new Uri(Path.Combine(stillPasses,"firstperson_matte","firstperson_matte.0000.png")),BitmapCreateOptions.PreservePixelFormat,BitmapCacheOption.OnLoad).Frames[0];var m8=new byte[straightPx.Length/4];mattePng.CopyPixels(m8,mattePng.PixelWidth,0);
     var alphaOk=Enumerable.Range(0,m8.Length).All(i=>straightPx[i*4+3]==m8[i]);var covered=m8.Count(v=>v==255);stats["StraightStill"]=new{Covered=covered,AlphaEqualsMatte=alphaOk,Streams=sm.GetProperty("Streams").GetArrayLength()};
     Require(sm.GetProperty("Conventions").GetProperty("LayerAlpha").GetString()=="straight+glow"&&sm.GetProperty("Streams").GetArrayLength()==3&&alphaOk&&covered>3000&&glowPx.Length==straightPx.Length,"Straight + glow: a still writes the straight beauty (alpha = its matte) and the layer's glow stream, and passes.json says how to composite them");
    }
    RenderSettings.Passes=new();RenderSettings.Video=false;
   }
   // ---- UI: the Passes grid in Render and the Effects section in Overlays
   {
    RenderSettings.Passes=new();var dialog=new RenderDialog(w,"Work area",100,"Selected player",100,allowBoth:true){ShowActivated=false,ShowInTaskbar=false,WindowStartupLocation=WindowStartupLocation.Manual,Left=NativePlacement.Left+40,Top=NativePlacement.Top+40};Exception? uiFailure=null;
    dialog.Loaded+=(s,e)=>dialog.Dispatcher.BeginInvoke(()=>
    {
     try
     {
      var section=Descendants<Expander>(dialog).Single(x=>x.Name=="RenderPassesSection");Require(!section.IsExpanded,"The Passes section starts collapsed while no pass is selected");section.IsExpanded=true;dialog.UpdateLayout();
      var boxes=Descendants<CheckBox>(dialog).Where(b=>b.Name.StartsWith("RenderPass",StringComparison.Ordinal)&&b.Name!="RenderPassDepthExr").ToArray();Require(boxes.Length==20&&boxes.All(b=>b.IsChecked==false),"Render shows a 5 x 4 Passes grid, empty by default");
      void Click(string name)=>Descendants<Button>(dialog).Single(b=>b.Name==name).RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));
      Click("RenderPassColumnMatte");Require(dialog.Passes.Streams.Length==5&&RenderPassNames.Layers.All(l=>dialog.Passes.Has(l,RenderPass.Matte)),"Clicking a pass header toggles that pass for every layer");
      Click("RenderPassRowPlayers");Require(RenderPassNames.Passes.All(p=>dialog.Passes.Has(RenderLayer.Players,p))&&dialog.Passes.Streams.Length==8,"Clicking a layer name toggles its row");
      boxes.Single(b=>b.Name=="RenderPassEverythingDepth").IsChecked=true;Require(dialog.Passes.Has(RenderLayer.Everything,RenderPass.Depth),"Each cell toggles one stream");
      var summary=Descendants<TextBlock>(dialog).Single(t=>t.Name=="RenderPassesSummary").Text;Require(summary.Contains("11 streams"),"The grid summary counts the streams (EXR depth included): "+summary);
      var alphaMode=Descendants<ComboBox>(dialog).Single(x=>x.Name=="RenderPassAlpha");Require(alphaMode.SelectedIndex==0,"Layer alpha starts premultiplied");alphaMode.SelectedIndex=1;
      var straightSummary=Descendants<TextBlock>(dialog).Single(t=>t.Name=="RenderPassesSummary").Text;Require(dialog.Passes.StraightAlpha&&straightSummary.Contains("12 streams"),"Straight + glow adds a glow stream for each selected layer beauty: "+straightSummary);
      var scroll=Descendants<ScrollViewer>(dialog).Single(x=>x.Name=="RenderPassesScroll");scroll.ScrollToEnd();dialog.UpdateLayout();
      var summaryBlock=Descendants<TextBlock>(dialog).Single(t=>t.Name=="RenderPassesSummary");var bottom=summaryBlock.TransformToAncestor(scroll).Transform(new Point(0,summaryBlock.ActualHeight)).Y;var headerBlock=Descendants<Expander>(dialog).Single(x=>x.Name=="RenderPassesSection");var top=headerBlock.TransformToAncestor(scroll).Transform(new Point(0,0)).Y;
      Require(bottom<=scroll.ViewportHeight+1&&top>=-1,$"The expanded Passes section shows whole, from its header to its stream count (header {top:0} px, count bottom {bottom:0} of {scroll.ViewportHeight:0} px)");
      WindowPng(dialog,Path.Combine(root,"render-dialog-passes.png"));
      Descendants<Button>(dialog).Single(b=>b.Name=="RenderConfirm").RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));
     }
     catch(Exception error){uiFailure=error;dialog.Close();}
    });
    var accepted=dialog.ShowDialog();if(uiFailure is not null)throw uiFailure;Require(accepted==true&&RenderSettings.Passes.Streams.Length==9&&RenderSettings.Passes.Has(RenderLayer.Everything,RenderPass.Depth)&&RenderSettings.Passes.StraightAlpha,"Confirming Render applies the Passes grid and layer alpha to the next render");
    RenderSettings.Passes=new();
    w.ProgressOverlay.Hide();for(var k=0;k<60&&w.ProgressOverlay.Visibility==Visibility.Visible;k++)await Task.Delay(25);w.SeekTo(chosen.TimeMs+20);w.SelectTab(1);w.ShowPropertySection("overlays");panel.SetForChecks(2,true,.5);panel.SetForChecks(3,false,1);await PlayerVisibilityVerification.Settle(w);
    var rows=Descendants<ValueField>(w).Count(f=>f.Name.StartsWith("Effect",StringComparison.Ordinal));Require(rows==5&&panel.Field(3).IsEnabled==false&&Math.Abs(panel.Field(2).Value-50)<1e-9,"Overlays > Effects shows five switches with strength fields (disabled when off)");
    await DollyVerification.CaptureAsync(w,Path.Combine(root,"studio-overlays-effects.png"));panel.SetForChecks(2,true,1);panel.SetForChecks(3,true,1);
   }
   // ---- last (it ends the GPU viewport): a GPU failure during a traced pass render completes the job instead of hanging it
   {
    RenderSettings.Quality=1;var pending=w.Gpu.CapturePassesAsync(w.Current!,640,360,all,CancellationToken.None,true,null,look with{AdaptiveSampling=false});RenderSettings.Quality=0;
    w.Gpu.FailForDiagnostic();var completed=await Task.WhenAny(pending,Task.Delay(5000));stats["TracedPassFailure"]=new{Completed=completed==pending,pending.IsFaulted,w.Gpu.TracePassAovsActive,w.Gpu.TracePassesBusy};
    Require(completed==pending&&pending.IsFaulted&&!w.Gpu.TracePassAovsActive&&!w.Gpu.TracePassesBusy,"A GPU failure completes an outstanding path-traced pass render (faulted, no pass state left) instead of hanging it");
   }
   passed=true;
  }
  catch(Exception error){failure=error.ToString();throw;}
  finally
  {
   Environment.SetEnvironmentVariable("MVM_PLAYERS_OFF",null);Environment.SetEnvironmentVariable("MVM_SHOT_EFFECTS_OFF",null);EffectSwitches.Current=EffectSwitches.Default;RenderSettings.Passes=new();RenderSettings.Quality=0;
   File.WriteAllText(Path.Combine(root,"render-passes-verification.json"),JsonSerializer.Serialize(new{Passed=passed,Complete=passed,Failure=failure,BuildSha256=ProjectSession.Hash(typeof(RenderPassesVerification).Assembly.Location),Checks=checks,Stats=stats,
    Scope="Layer groups are the renderer's own draw groups (map, recorded players and actor 968, first-person viewmodel, abilities/native VFX/shot effects). Raster layers are separate holdout draws; path-traced layers are cut from one trace by its primary-visibility AOV and normalised for the over stack. No native-game pixel parity is claimed."},new JsonSerializerOptions{WriteIndented=true,NumberHandling=System.Text.Json.Serialization.JsonNumberHandling.AllowNamedFloatingPointLiterals}));
   if(w is not null){w.StopPlayback();w.AbortOpen();}
  }
 }
}
