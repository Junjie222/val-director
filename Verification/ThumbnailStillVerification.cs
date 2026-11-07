using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Media.Media3D;
namespace ValorantMvm;
// --verify-thumbnail-still <new.json>: CPU only. The Thumbnail still's fixed pass set, the sole-visible-player rule, the 16-bit matte
// (raster from the supersampled alpha, traced from the sample fraction) and its PNG, the cut-out (plate RGB, matte alpha), the folder
// writer and its manifest, and that projects and the saved pass choice carry nothing new.
// --verify-thumbnail-still-render <new-dir>: the Studio on the bundled replay. Raster and traced thumbnails through the real render
// workflow and the real Render dialog: the plate equals an ordinary still, the cut-out alpha is the Players matte pass, "Show only
// this player" isolates that player, a first-person frame works, and the saved pass selection is untouched.
static class ThumbnailStillVerification
{
 static (int W,int H,byte[] Bgra) Decode(string file){var f=new PngBitmapDecoder(new Uri(file),BitmapCreateOptions.PreservePixelFormat,BitmapCacheOption.OnLoad).Frames[0];BitmapSource b=f.Format==PixelFormats.Bgra32?f:new FormatConvertedBitmap(f,PixelFormats.Bgra32,null,0);var px=new byte[b.PixelWidth*b.PixelHeight*4];b.CopyPixels(px,b.PixelWidth*4,0);return(b.PixelWidth,b.PixelHeight,px);}
 static (PixelFormat Format,ushort[] Values) Decode16(string file){var f=new PngBitmapDecoder(new Uri(file),BitmapCreateOptions.PreservePixelFormat,BitmapCacheOption.OnLoad).Frames[0];var v=new ushort[f.PixelWidth*f.PixelHeight];if(f.Format==PixelFormats.Gray16)f.CopyPixels(v,f.PixelWidth*2,0);return(f.Format,v);}
 static byte[] EncodePng(byte[] bgra,int w,int h){var bitmap=BitmapSource.Create(w,h,96,96,PixelFormats.Bgra32,null,bgra,w*4);bitmap.Freeze();var encoder=new PngBitmapEncoder();encoder.Frames.Add(BitmapFrame.Create(bitmap));using var ms=new MemoryStream();encoder.Save(ms);return ms.ToArray();}
 public static void Run(string output)
 {
  if(File.Exists(output)||Directory.Exists(output))throw new IOException("Output must be new.");
  var passed=new List<string>();var stats=new Dictionary<string,object>();var ok=false;void Check(bool good,string name){if(!good)throw new InvalidOperationException("Check failed: "+name);passed.Add(name);}
  bool Throws<T>(Action a) where T:Exception{try{a();return false;}catch(T){return true;}}
  var scratch=output+".files";
  try
  {
   // the fixed pass set
   var p=ThumbnailStill.Passes;p.Validate();
   Check(p.Streams.SequenceEqual(["players.matte"])&&!p.DepthExr&&!p.StraightAlpha&&p.Count==1,"the thumbnail asks the renderer for the Players matte pass only (the plate is the Everything beauty every pass render makes)");
   // the sole visible player
   Check(ThumbnailStill.Subject(null,10) is null&&ThumbnailStill.Subject([1,2],10) is null,"with several players visible there is no single subject");
   Check(ThumbnailStill.Subject(PlayerVisibility.ShowOnly(3,10),10)==3&&ThumbnailStill.Subject([0,1,2,3,4,5,6,7,8],10)==9&&ThumbnailStill.Subject([1,2,3,4,5,6,7,8,9],10)==0,"Show only this player makes that player the subject");
   Check(ThumbnailStill.Subject([0,1,2,3,4,5,6,7,8,9],10) is null&&ThumbnailStill.Subject(null,1)==0&&ThumbnailStill.Subject([0,1,2,3,4,5,6,7,8,12],10) is null,"everyone hidden, or a list that does not leave exactly one, has no subject; a one-player match is its own subject");
   // 16-bit PNG
   const int W=64,H=48;var ramp=new ushort[W*H];for(var i=0;i<ramp.Length;i++)ramp[i]=(ushort)(i*21+(i%7)*3);ramp[^1]=65535;
   Directory.CreateDirectory(scratch);var rampFile=Path.Combine(scratch,"ramp16.png");File.WriteAllBytes(rampFile,ThumbnailStill.Gray16(ramp,W,H));var rampBack=Decode16(rampFile);
   Check(rampBack.Format==PixelFormats.Gray16&&rampBack.Values.SequenceEqual(ramp),"the matte PNG is 16-bit grey and decodes (WPF) to exactly the written values");
   // cut-out
   var rng=new Random(7);var plate=new byte[W*H*4];rng.NextBytes(plate);for(var i=0;i<W*H;i++)plate[i*4+3]=255;var matte=new byte[W*H];rng.NextBytes(matte);for(var i=0;i<200;i++){matte[i]=0;matte[W*H-1-i]=255;}
   var cut=ThumbnailStill.Cutout(plate,matte);Check(Enumerable.Range(0,W*H).All(i=>cut[i*4]==plate[i*4]&&cut[i*4+1]==plate[i*4+1]&&cut[i*4+2]==plate[i*4+2]&&cut[i*4+3]==matte[i])&&plate.Where((v,i)=>i%4==3).All(v=>v==255),"the cut-out is the plate's colour with the matte as straight alpha; the plate is untouched");
   Check(Throws<ArgumentException>(()=>ThumbnailStill.Cutout(plate,new byte[3])),"a matte of another size is refused");
   // 16-bit matte from a pass layer: Matte16 when the composer filled it, else the 8-bit matte widened
   var layer=new PassLayerImage{Matte=matte};var widened=ThumbnailStill.Matte16(layer,W*H);Check(Enumerable.Range(0,W*H).All(i=>widened[i]==matte[i]*257),"without a 16-bit matte the 8-bit pass is widened exactly (x257)");
   var fine=new ushort[W*H];for(var i=0;i<fine.Length;i++)fine[i]=(ushort)(matte[i]*257);fine[5]=9362;layer.Matte16=fine;Check(ReferenceEquals(ThumbnailStill.Matte16(layer,W*H),fine),"a composer's 16-bit matte is used as is");
   Check(Throws<InvalidDataException>(()=>ThumbnailStill.Matte16(new PassLayerImage(),W*H)),"a frame without the Players matte is refused");
   // raster composer: 16-bit Players matte from the 2x2 supersampled alpha, agreeing with the 8-bit pass
   {
    const int ss=2;var raw=new RasterPassRaw{Width=W,Height=H,Supersample=ss,FrameKey=1};var big=new byte[W*ss*H*ss*4];rng.NextBytes(big);for(var i=0;i<big.Length/4;i++)big[i*4+3]=255;raw.Colour[RenderLayer.Everything]=big;
    var players=new byte[big.Length];for(var i=0;i<players.Length/4;i++){var a=(byte)(i%5==0?0:i%5==1?255:rng.Next(256));players[i*4+3]=a;for(var c=0;c<3;c++)players[i*4+c]=(byte)rng.Next(a+1);}
    raw.Colour[RenderLayer.Players]=players;var frame=RenderPassComposer.Raster(raw,p,new CompositionSettings());var image=frame.Layers[RenderLayer.Players];
    Check(image.Matte is { } m8&&image.Matte16 is { } m16&&m8.Length==W*H&&m16.Length==W*H,"raster: the Players layer carries an 8-bit and a 16-bit matte");
    var bad=0;var finer=0;var bw=W*ss;
    for(var y=0;y<H;y++)for(var x=0;x<W;x++)
    {
     var sum=0;for(var yy=0;yy<ss;yy++)for(var xx=0;xx<ss;xx++)sum+=players[((y*ss+yy)*bw+x*ss+xx)*4+3];var o=y*W+x;var expected=image.Matte![o]==0?0:(int)Math.Round(sum*65535d/(ss*ss*255),MidpointRounding.AwayFromZero);
     if(image.Matte16![o]!=expected||Math.Abs(image.Matte16[o]/257d-image.Matte[o])>1)bad++;if(image.Matte16[o]%257!=0)finer++;
    }
    stats["RasterMatte16Finer"]=finer;Check(bad==0,"raster: the 16-bit matte is the supersampled alpha mean, zero where the 8-bit pass is zero, and within one 8-bit step of it");
    Check(frame.Layers[RenderLayer.Everything].Beauty!.SequenceEqual(RenderPassComposer.Raster(raw,new RenderPassSettings(),new CompositionSettings()).Layers[RenderLayer.Everything].Beauty!),"raster: the plate (Everything beauty) is the same with or without the thumbnail's matte");
   }
   // traced composer: the 16-bit matte keeps the sample fraction the 8-bit pass rounds
   {
    const int n=W*H;var V4=GpuWorldRenderer.PassAovVec4*4;var aov=new float[n*V4];var samples=new float[n];
    for(var i=0;i<n;i++){var N=7+i%9;samples[i]=N;var cp=i%(N+1);var cw=N-cp;aov[i*V4]=cw;aov[i*V4+1]=cp;aov[i*V4+4]=cw*900;aov[i*V4+5]=cp*400;aov[i*V4+10]=1;}
    var raw=new TracedPassRaw{Width=W,Height=H,Everything=plate,Aov=aov,Samples=samples};var frame=TracedPassComposer.Compose(raw,p);var image=frame.Layers[RenderLayer.Players];
    var bad=0;var finer=0;for(var i=0;i<n;i++){var alpha=aov[i*V4+1]/samples[i];if(image.Matte16![i]!=(ushort)Math.Round(alpha*65535)||image.Matte![i]!=(byte)Math.Round(alpha*255))bad++;if(image.Matte16[i]%257!=0)finer++;}
    stats["TracedMatte16Finer"]=finer;Check(bad==0&&finer>n/4,"traced: the 16-bit matte is the players' sample fraction at 16-bit precision (finer than the 8-bit pass)");
    Check(ReferenceEquals(frame.Layers[RenderLayer.Everything].Beauty,plate),"traced: the plate is the traced Everything frame");
   }
   // folder writer
   {
    var frame=new PassFrame(W,H);frame.Layer(RenderLayer.Everything).Beauty=plate;var pl=frame.Layer(RenderLayer.Players);pl.Matte=matte;pl.Matte16=fine;
    var folder=Path.Combine(scratch,"MVM Thumbnail test");ThumbnailStill.CreateFolder(folder);Check(Throws<IOException>(()=>ThumbnailStill.CreateFolder(folder)),"an existing thumbnail folder is refused");
    var result=ThumbnailStill.Write(folder,frame,EncodePng,3,"Jett · Test",new{Kind="check"});
    var files=Directory.GetFiles(folder).Select(Path.GetFileName).Order(StringComparer.Ordinal).ToArray();stats["Files"]=files;
    Check(files.SequenceEqual(new[]{ThumbnailStill.CutoutFile,ThumbnailStill.PlateFile,ThumbnailStill.MatteFile,ThumbnailStill.ManifestFile}.Order(StringComparer.Ordinal)),"one folder holds the plate, the 16-bit matte, the cut-out and thumbnail.json, nothing else");
    var plateBack=Decode(Path.Combine(folder,ThumbnailStill.PlateFile));Check(plateBack.W==W&&plateBack.H==H&&plateBack.Bgra.SequenceEqual(plate),"plate.png is the plate pixels exactly");
    var matteBack=Decode16(Path.Combine(folder,ThumbnailStill.MatteFile));Check(matteBack.Format==PixelFormats.Gray16&&matteBack.Values.SequenceEqual(fine),"players_matte.png is the 16-bit matte exactly");
    var cutBack=Decode(Path.Combine(folder,ThumbnailStill.CutoutFile));Check(cutBack.Bgra.SequenceEqual(ThumbnailStill.Cutout(plate,matte)),"cutout.png decodes to plate RGB with the 8-bit pass as straight alpha");
    var manifest=JsonDocument.Parse(File.ReadAllText(Path.Combine(folder,ThumbnailStill.ManifestFile))).RootElement;
    Check(manifest.GetProperty("Format").GetString()=="mvm-thumbnail-1"&&manifest.GetProperty("Width").GetInt32()==W&&manifest.GetProperty("Subject").GetProperty("Player").GetInt32()==3&&manifest.GetProperty("Subject").GetProperty("Label").GetString()=="Jett · Test"&&manifest.GetProperty("Job").GetProperty("Kind").GetString()=="check","thumbnail.json records the size, the isolated player and the job");
    var hashes=manifest.GetProperty("Files").EnumerateArray().ToArray();Check(hashes.Length==3&&hashes.All(f=>ProjectSession.Hash(Path.Combine(folder,f.GetProperty("File").GetString()!))==f.GetProperty("Sha256").GetString()),"thumbnail.json lists the three images with matching hashes");
    Check(result.CoveredPixels==matte.Count(v=>v>0)&&result.SolidPixels==matte.Count(v=>v==255)&&manifest.GetProperty("CoveredPixels").GetInt32()==result.CoveredPixels,"the result and manifest count the matte's covered and solid pixels");
    var none=Path.Combine(scratch,"MVM Thumbnail everyone");ThumbnailStill.CreateFolder(none);ThumbnailStill.Write(none,frame,EncodePng,null,null,new{Kind="check"});
    Check(JsonDocument.Parse(File.ReadAllText(Path.Combine(none,ThumbnailStill.ManifestFile))).RootElement.GetProperty("Subject").ValueKind==JsonValueKind.Null,"with several players visible thumbnail.json has no subject");
    var empty=new PassFrame(W,H);empty.Layer(RenderLayer.Everything).Beauty=plate;var bare=Path.Combine(scratch,"MVM Thumbnail no matte");ThumbnailStill.CreateFolder(bare);
    Check(Throws<InvalidDataException>(()=>ThumbnailStill.Write(bare,empty,EncodePng,null,null,new{}))&&Directory.GetFiles(bare).Length==0,"a frame without the Players matte writes nothing");
   }
   // nothing new is saved: a project and the saved pass choice keep their exact bytes
   {
    var project=CineProject.CreateNew("Cut-out check",new string('b',64),"C:\\demo.vrf",new DateTimeOffset(2026,11,7,0,0,0,TimeSpan.Zero));var bytes=CineProjectStore.Serialize(project);
    Check(!System.Text.Encoding.UTF8.GetString(bytes).Contains("Thumbnail\"",StringComparison.Ordinal)&&CineProjectStore.Serialize(CineProjectStore.Parse(bytes)).SequenceEqual(bytes),"a project writes no thumbnail field and round-trips byte-identical");
    Check(RenderPassSettings.ForProject(new RenderPassSettings()) is null,"an empty pass choice is still omitted from projects (the thumbnail's matte is never stored as a pass choice)");
   }
   ok=true;
  }
  finally{File.WriteAllText(output,JsonSerializer.Serialize(new{Passed=ok,Checks=passed,Stats=stats},new JsonSerializerOptions{WriteIndented=true}));}
 }

 // ---- GPU: the Studio
 static T[] Descendants<T>(DependencyObject root) where T:DependencyObject{var list=new List<T>();void Walk(DependencyObject d){if(d is T t)list.Add(t);foreach(var c in LogicalTreeHelper.GetChildren(d).OfType<DependencyObject>())Walk(c);}Walk(root);return[..list];}
 static void WindowPng(Window window,string path){window.UpdateLayout();var e=(FrameworkElement)window.Content;var bmp=new RenderTargetBitmap((int)Math.Ceiling(e.ActualWidth),(int)Math.Ceiling(e.ActualHeight),96,96,PixelFormats.Pbgra32);bmp.Render(e);var enc=new PngBitmapEncoder();enc.Frames.Add(BitmapFrame.Create(bmp));using var f=new FileStream(path,FileMode.CreateNew);enc.Save(f);}
 static void SaveMask(ushort[] m,int w,int h,string path){var px=new byte[w*h*4];for(var i=0;i<m.Length;i++){px[i*4]=px[i*4+1]=px[i*4+2]=(byte)(m[i]>>8);px[i*4+3]=255;}File.WriteAllBytes(path,EncodePng(px,w,h));}
 // the cut-out over a checkerboard, for looking at
 static void SaveOverChecker(byte[] cut,int w,int h,string path){var px=new byte[cut.Length];for(var i=0;i<w*h;i++){int x=i%w,y=i/w;var bg=((x>>4)+(y>>4))%2==0?70:110;var a=cut[i*4+3];for(var c=0;c<3;c++)px[i*4+c]=(byte)((cut[i*4+c]*a+bg*(255-a)+127)/255);px[i*4+3]=255;}File.WriteAllBytes(path,EncodePng(px,w,h));}
 public static async Task RunAsync(string root)
 {
  if(Directory.Exists(root)||File.Exists(root))throw new IOException("Output must be new.");if(!NativePlacement.Offscreen)throw new InvalidOperationException("Run with MVM_OFFSCREEN=1.");Directory.CreateDirectory(root);
  var passed=new List<string>();var stats=new Dictionary<string,object>();void Check(bool good,string name,string detail=""){stats["Last"]=name+" "+detail;if(!good)throw new InvalidOperationException("Check failed: "+name+" "+detail);passed.Add(name);}
  var sandbox=Path.Combine(root,"sandbox");var store=new CineProjectStore(Path.Combine(sandbox,"Projects"),Path.Combine(sandbox,"recent-projects.json"));Keybinds.StorageFolder=Path.Combine(sandbox,"keybinds");LookPresets.Folder=Path.Combine(sandbox,"presets");
  RenderSettings.OutputFolder=Path.Combine(root,"renders");RenderSettings.OpenFolderWhenDone=false;RenderSettings.Size=0;RenderSettings.Quality=0;RenderSettings.CustomSampleBudget=null;RenderSettings.StillFormat=ExportFormat.Png8;RenderSettings.CameraData=false;
  var session=StudioStartup.CreateProject(store,store.ProjectsFolder,"Thumbnail still",ReplayViewerLauncher.BundledReplay);var w=await StudioLauncher.CreateAsync(ReplayViewerLauncher.BundledReplay,store,session);
  w.ShowActivated=false;w.ShowInTaskbar=false;w.WindowStartupLocation=WindowStartupLocation.Manual;w.Left=NativePlacement.Left;w.Top=NativePlacement.Top;w.Width=1600;w.Height=930;w.Show();
  async Task Settle(){var start=w.Gpu.RenderCallbacks;w.Gpu.Invalidate();for(var i=0;i<100&&w.Gpu.RenderCallbacks<start+2;i++)await Task.Delay(30);await Task.Delay(150);}
  var ok=false;
  try
  {
   for(var i=0;i<400&&w.Gpu.RenderCallbacks<2;i++)await Task.Delay(50);if(w.Gpu.RenderCallbacks<2)throw new InvalidOperationException("Studio did not present GPU frames off-screen.");
   var match=MatchData.LoadBundled();var none=new CompositionSettings();
   async Task<byte[]> Matte(ReplayFrame f,int width,int height,CompositionSettings? look=null)=>(await w.Gpu.CapturePassesAsync(f,width,height,ThumbnailStill.Passes,CancellationToken.None,false,null,look??none)).Layers[RenderLayer.Players].Matte!;
   // a shot camera on a player among at least two others (PlayerToggleGpuVerification's search)
   var candidates=new List<(long T,int Subject,int[] Group,CameraPose Pose)>();
   for(var t=300000L;t<Math.Min(match.DurationMs-1000,900000);t+=3000)
    foreach(var pl in match.Players)
    {
     if(match.Sample(pl.Index,t) is not {Alive:true} s)continue;var near=match.Players.Where(q=>q.Index!=pl.Index&&match.Sample(q.Index,t) is {Alive:true} o&&Math.Pow(o.NativeRootCm.X-s.NativeRootCm.X,2)+Math.Pow(o.NativeRootCm.Y-s.NativeRootCm.Y,2)<900d*900&&Math.Abs(o.NativeRootCm.Z-s.NativeRootCm.Z)<250).Select(q=>q.Index).ToArray();
     if(near.Length<2)continue;var c=new Point3D(near.Append(pl.Index).Average(i=>match.Sample(i,t)!.Value.NativeRootCm.X),near.Append(pl.Index).Average(i=>match.Sample(i,t)!.Value.NativeRootCm.Y),s.NativeRootCm.Z);
     var angle=-s.ViewYawDeg*Math.PI/180;var forward=new Vector3D(Math.Cos(angle),Math.Sin(angle),0);var right=new Vector3D(-forward.Y,forward.X,0);var eye=c+forward*650+right*160+new Vector3D(0,0,110);var delta=c-eye;
     candidates.Add((t,pl.Index,near,new CameraPose(eye.X,eye.Y,eye.Z,Math.Atan2(delta.X,delta.Y)*180/Math.PI,Math.Atan2(delta.Z,Math.Sqrt(delta.X*delta.X+delta.Y*delta.Y))*180/Math.PI,0,80)));
    }
   (long T,int Subject,int[] Group,CameraPose Pose)? chosen=null;var tried=0;
   foreach(var c in candidates.OrderByDescending(c=>c.Group.Length).ThenBy(c=>c.T).Take(24))
   {
    tried++;w.SelectTab(0);w.SetFreePoseForChecks(c.Pose);w.SeekTo(c.T);await Settle();var f=w.FrameAtForChecks(c.T);
    var mAll=await Matte(f,640,360);var mOne=await Matte(f with{Hidden=PlayerVisibility.For(PlayerVisibility.ShowOnly(c.Subject,match.Players.Count),match)},640,360);
    var subjectPixels=mOne.Count(v=>v==255);var others=mAll.Count(v=>v==255)-subjectPixels;if(subjectPixels>400&&others>800){chosen=c;break;}
   }
   stats["CandidatesTried"]=tried;Check(chosen is not null,"a shot camera shows the subject and other players");var (time,subject,group,pose)=chosen!.Value;
   stats["TimeMs"]=time;stats["Subject"]=match.Players[subject].Label;stats["Group"]=group.Select(i=>match.Players[i].Label).ToArray();
   w.SelectTab(0);w.SetFreePoseForChecks(pose);w.SeekTo(time);await Settle();
   var savedPasses=RenderPassPresets.Apply("depth",new RenderPassSettings());RenderSettings.Passes=savedPasses;
   int W=RenderSettings.ExportWidth,H=RenderSettings.ExportHeight;stats["Size"]=$"{W}x{H}";
   (string Folder,byte[] Plate,ushort[] Matte16,byte[] Cut,JsonElement Manifest) Read(string? folder)
   {
    Check(folder is not null&&Directory.Exists(folder),"the thumbnail render returns its folder",folder??"null");
    var names=Directory.GetFiles(folder!).Select(Path.GetFileName).Order(StringComparer.Ordinal).ToArray();
    Check(names.SequenceEqual(new[]{ThumbnailStill.CutoutFile,ThumbnailStill.PlateFile,ThumbnailStill.MatteFile,ThumbnailStill.LogFile,ThumbnailStill.ManifestFile}.Order(StringComparer.Ordinal))&&Directory.GetDirectories(folder!).Length==0,"one new folder holds plate, 16-bit matte, cut-out, thumbnail.json and the render log, nothing else",string.Join(",",names));
    var plate=Decode(Path.Combine(folder!,ThumbnailStill.PlateFile));var m=Decode16(Path.Combine(folder!,ThumbnailStill.MatteFile));var cut=Decode(Path.Combine(folder!,ThumbnailStill.CutoutFile));
    Check(plate.W==W&&plate.H==H&&cut.W==W&&cut.H==H&&m.Format==PixelFormats.Gray16&&m.Values.Length==W*H,"plate and cut-out are the dialog size; the matte is 16-bit grey at that size");
    var rgbSame=Enumerable.Range(0,W*H).All(i=>cut.Bgra[i*4]==plate.Bgra[i*4]&&cut.Bgra[i*4+1]==plate.Bgra[i*4+1]&&cut.Bgra[i*4+2]==plate.Bgra[i*4+2]);var near=Enumerable.Range(0,W*H).All(i=>Math.Abs(m.Values[i]/257d-cut.Bgra[i*4+3])<=1&&(cut.Bgra[i*4+3]>0||m.Values[i]==0));
    stats["PlateNonOpaquePixels "+Path.GetFileName(folder!)]=plate.Bgra.Where((v,i)=>i%4==3).Count(v=>v!=255);
    Check(rgbSame&&near,"the cut-out is the plate's colour with the matte as alpha (16-bit matte within one 8-bit step)");
    var manifest=JsonDocument.Parse(File.ReadAllText(Path.Combine(folder!,ThumbnailStill.ManifestFile))).RootElement.Clone();
    Check(manifest.GetProperty("Files").EnumerateArray().All(f=>ProjectSession.Hash(Path.Combine(folder!,f.GetProperty("File").GetString()!))==f.GetProperty("Sha256").GetString()),"thumbnail.json hashes match the files");
    return(folder!,plate.Bgra,m.Values,cut.Bgra,manifest);
   }
   // ---- raster, everyone visible
   var allFolder=await w.RenderThumbnailAsync();var all=Read(allFolder);var frameAll=w.FrameAtForChecks(time);
   Check(RenderSettings.Passes==savedPasses,"a thumbnail leaves the saved Extra files choice as it was");
   Check(all.Manifest.GetProperty("Subject").ValueKind==JsonValueKind.Null&&all.Manifest.GetProperty("Job").GetProperty("Renderer").GetString()=="raster","with everyone visible there is no subject; the raster renderer is recorded");
   var passMatte=await Matte(frameAll,W,H,RenderSettings.CompositionAt(time));var alphaIsPass=Enumerable.Range(0,W*H).All(i=>all.Cut[i*4+3]==passMatte[i]);
   Check(alphaIsPass,"raster: the cut-out alpha is exactly the Players matte pass of the frame");
   var allSolid=passMatte.Count(v=>v==255);stats["RasterAllSolidPixels"]=allSolid;Check(allSolid>1600,"raster: the players cover part of the frame",allSolid.ToString());
   RenderSettings.Passes=new();await w.RenderStillAsync(false);var ordinary=Decode(w.LastRenderPath!);RenderSettings.Passes=savedPasses;
   Check(ordinary.Bgra.SequenceEqual(all.Plate),"raster: plate.png is byte-for-byte the ordinary PNG still of the same frame");
   File.WriteAllBytes(Path.Combine(root,"raster-all-plate.png"),File.ReadAllBytes(Path.Combine(all.Folder,ThumbnailStill.PlateFile)));SaveMask(all.Matte16,W,H,Path.Combine(root,"raster-all-matte.png"));SaveOverChecker(all.Cut,W,H,Path.Combine(root,"raster-all-cutout-on-checker.png"));
   // ---- Show only this player: the cut-out isolates them
   var menu=w.Strip.OpenMenuForChecks(subject)!;menu.Items.OfType<MenuItem>().First().RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));await Settle();
   Check(w.HiddenPlayersForChecks.Count==match.Players.Count-1,"Show only this player leaves one visible player");
   var oneFolder=await w.RenderThumbnailAsync();var one=Read(oneFolder);var subjectJson=one.Manifest.GetProperty("Subject");
   Check(subjectJson.ValueKind==JsonValueKind.Object&&subjectJson.GetProperty("Player").GetInt32()==subject&&subjectJson.GetProperty("Label").GetString()==match.Players[subject].Label&&Path.GetFileName(one.Folder).Contains(TimelineInk.Agent(match.Players[subject].Label),StringComparison.Ordinal),"the only visible player is the thumbnail's subject, named in thumbnail.json and the folder");
   var hiddenPx=Enumerable.Range(0,W*H).Count(i=>all.Cut[i*4+3]==255&&one.Cut[i*4+3]==0);var subjectSolid=one.Cut.Where((v,i)=>i%4==3).Count(v=>v==255);var outside=Enumerable.Range(0,W*H).Count(i=>one.Cut[i*4+3]>0&&all.Cut[i*4+3]==0);
   stats["IsolatedSolidPixels"]=subjectSolid;stats["OtherPlayersPixelsRemoved"]=hiddenPx;stats["IsolatedOutsideAll"]=outside;
   Check(subjectSolid>400&&hiddenPx>800&&outside<=W*H/2000,"the cut-out keeps the subject and drops every other player",$"{subjectSolid} kept, {hiddenPx} removed, {outside} outside");
   File.WriteAllBytes(Path.Combine(root,"raster-subject-plate.png"),File.ReadAllBytes(Path.Combine(one.Folder,ThumbnailStill.PlateFile)));SaveMask(one.Matte16,W,H,Path.Combine(root,"raster-subject-matte.png"));SaveOverChecker(one.Cut,W,H,Path.Combine(root,"raster-subject-cutout-on-checker.png"));
   // ---- a Render dialog without the thumbnail (the legacy viewer's) does not offer it
   {var plain=new RenderDialog(w,"Work area",100,"Selected player",100,allowBoth:true);try{var r=Descendants<RadioButton>(plain).Single(x=>x.Name=="RenderTargetThumbnail");Check(r.Visibility==Visibility.Collapsed&&!r.IsEnabled,"a Render dialog opened without the thumbnail option hides it");}finally{plain.Close();}}
   // ---- path traced, subject only, through the real Render dialog
   RenderSettings.Quality=1;RenderSettings.CustomSampleBudget=32;var composition=RenderSettings.CaptureComposition();RenderSettings.RestoreComposition(composition with{AdaptiveSampling=false});
   Exception? uiFailure=null;var dialogSeen=false;
   var polls=0;
   void Drive()
   {
    try
    {
     var dialog=Application.Current.Windows.OfType<RenderDialog>().SingleOrDefault();
     if(dialog is null||!dialog.IsLoaded){if(++polls>400)throw new TimeoutException("The Render dialog did not open.");_=w.Dispatcher.BeginInvoke(System.Windows.Threading.DispatcherPriority.Background,new Action(Drive));return;}
     dialogSeen=true;
     var thumb=Descendants<RadioButton>(dialog).Single(r=>r.Name=="RenderTargetThumbnail");Check(thumb.IsEnabled&&thumb.Visibility==Visibility.Visible&&thumb.IsChecked!=true,"Render > Output offers Thumbnail beside Current frame");
     Check(thumb.ToolTip is string tip&&tip.Length>20,"the Thumbnail choice has a tooltip");
     stats["DialogTargets"]=Descendants<RadioButton>(dialog).Select(r=>$"{r.Name}:{(r.IsEnabled?"enabled":"disabled")}").ToArray();
     thumb.IsChecked=true;dialog.UpdateLayout();
     Check(!Descendants<ComboBox>(dialog).Single(c=>c.Name=="RenderStillFormat").IsEnabled&&!Descendants<ComboBox>(dialog).Single(c=>c.Name=="RenderFormat").IsEnabled&&!Descendants<TextBox>(dialog).Single(c=>c.Name=="RenderFrameRate").IsEnabled,"a thumbnail is one PNG frame: clip and still formats and frame rate are off");
     Check(!Descendants<Expander>(dialog).Single(x=>x.Name=="RenderPassesSection").IsEnabled,"the Extra files section is off for a thumbnail (its files are fixed)");
     var est=Descendants<TextBlock>(dialog).Select(t=>t.Text).FirstOrDefault(t=>t.StartsWith("1 frame",StringComparison.Ordinal)||t.Contains(" 1 frame",StringComparison.Ordinal))??"";stats["DialogEstimate"]=est;Check(est.Length>0,"the estimate counts one frame",est);
     WindowPng(dialog,Path.Combine(root,"render-dialog-thumbnail.png"));
     Descendants<Button>(dialog).Single(b=>b.Name=="RenderConfirm").RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));
    }
    catch(Exception error){uiFailure=error;foreach(var d in Application.Current.Windows.OfType<RenderDialog>().ToArray())d.Close();}
   }
   _=w.Dispatcher.BeginInvoke(System.Windows.Threading.DispatcherPriority.Background,new Action(Drive));
   await w.RenderAsync();if(uiFailure is not null)throw uiFailure;Check(dialogSeen,"the real Render dialog opened");
   var traced=Read(w.LastRenderPath);Check(Path.GetFileName(traced.Folder).StartsWith("MVM Thumbnail",StringComparison.Ordinal)&&traced.Manifest.GetProperty("Job").GetProperty("Renderer").GetString()=="path_traced"&&traced.Manifest.GetProperty("Subject").GetProperty("Player").GetInt32()==subject,"confirming Render with Thumbnail renders a traced thumbnail of the subject");
   var finer=traced.Matte16.Count(v=>v%257!=0);var tracedSolid=traced.Cut.Where((v,i)=>i%4==3).Count(v=>v>=250);stats["TracedMatteFinerThan8Bit"]=finer;stats["TracedSolidPixels"]=tracedSolid;
   var overlap=Enumerable.Range(0,W*H).Count(i=>traced.Cut[i*4+3]>=128&&one.Cut[i*4+3]>=128);var union=Enumerable.Range(0,W*H).Count(i=>traced.Cut[i*4+3]>=128||one.Cut[i*4+3]>=128);stats["TracedRasterMatteIoU"]=overlap/(double)Math.Max(1,union);
   Check(finer>50&&overlap>.7*union,"traced: the 16-bit matte carries finer than 8-bit coverage and covers the same player as raster",$"{finer} finer px, IoU {overlap/(double)Math.Max(1,union):0.00}");
   Check(RenderSettings.Passes==savedPasses&&RenderSettings.Quality==1,"confirming a thumbnail keeps the saved Extra files choice and applies the dialog's quality");
   File.WriteAllBytes(Path.Combine(root,"traced-subject-plate.png"),File.ReadAllBytes(Path.Combine(traced.Folder,ThumbnailStill.PlateFile)));SaveMask(traced.Matte16,W,H,Path.Combine(root,"traced-subject-matte.png"));SaveOverChecker(traced.Cut,W,H,Path.Combine(root,"traced-subject-cutout-on-checker.png"));
   RenderSettings.Quality=0;RenderSettings.CustomSampleBudget=null;RenderSettings.RestoreComposition(composition);
   // ---- a first-person frame: the gun is not a player, so it never enters the matte
   menu=w.Strip.OpenMenuForChecks(subject)!;menu.Items.OfType<MenuItem>().Last().RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));await Settle();
   var pov=match.Players.Select(q=>q.Index).First(i=>match.Sample(i,time) is {Alive:true});w.SelectPlayer(pov);w.SelectTab(1);w.SeekTo(time);await Settle();
   var povFolder=await w.RenderThumbnailAsync();var povThumb=Read(povFolder);var povFrame=w.Current!;
   var fp=(await w.Gpu.CapturePassesAsync(povFrame,W,H,new RenderPassSettings().With(RenderLayer.FirstPerson,RenderPass.Matte,true),CancellationToken.None,true,null,none)).Layers[RenderLayer.FirstPerson].Matte!;
   var gunPx=fp.Count(v=>v==255);var playersOnly=povThumb.Cut.Where((v,i)=>i%4==3).Count(v=>v>0);var gunOnly=Enumerable.Range(0,W*H).Count(i=>fp[i]==255&&povThumb.Cut[i*4+3]==0);stats["PovGunPixels"]=gunPx;stats["PovPlayersCovered"]=playersOnly;stats["PovGunPixelsOutsideMatte"]=gunOnly;
   Check(povFrame.FirstPersonWeapon&&gunPx>2000&&gunOnly>gunPx*9/10&&povThumb.Manifest.GetProperty("Job").GetProperty("Camera").GetString()=="player","a Player camera thumbnail renders and its matte leaves the first-person gun out",$"{gunOnly}/{gunPx}");
   SaveOverChecker(povThumb.Cut,W,H,Path.Combine(root,"pov-cutout-on-checker.png"));File.WriteAllBytes(Path.Combine(root,"pov-plate.png"),File.ReadAllBytes(Path.Combine(povThumb.Folder,ThumbnailStill.PlateFile)));
   // ---- the project carries nothing new
   Check(w.SaveProject(),"the project saves");var text=File.ReadAllText(w.Session!.PathName);Check(!text.Contains("Thumbnail\"",StringComparison.Ordinal),"the saved project has no thumbnail field");
   ok=true;
  }
  finally{File.WriteAllText(Path.Combine(root,"thumbnail-still-render.json"),JsonSerializer.Serialize(new{Passed=ok,Checks=passed,Stats=stats},new JsonSerializerOptions{WriteIndented=true}));RenderSettings.Passes=new();RenderSettings.Quality=0;RenderSettings.CustomSampleBudget=null;w.StopPlayback();w.AbortOpen();}
 }
}
