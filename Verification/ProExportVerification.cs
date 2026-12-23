using System.Diagnostics;
using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Media.Media3D;

namespace ValorantMvm;

// --verify-pro-export <new-dir>: delivery formats end to end. CPU: Rec.709 colour bars through every movie codec decoded back with an
// independent Y'CbCr→RGB conversion (plus the 601 counter-test and ffprobe tags), 16-bit PNG and OpenEXR round trips through ffmpeg
// (and Blender's OpenEXR reader on request), camera data round trips (CSV, the Blender script executed in Blender, the After Effects
// script executed in After Effects; both only with MVM_VERIFY_EXTERNAL_APPS), the MVM_MOVIE_LEGACY H.264 path against the a19fb4b build's
// movie hashes. GPU: the real Studio Render command in every format, raster and path traced, compared against the established 8-bit
// output, plus the Render dialog at its default size and project persistence.
static class ProExportVerification
{
 static readonly JsonSerializerOptions Json=new(){WriteIndented=true};
 sealed class Log
 {
  public readonly List<object> Checks=[];public readonly Dictionary<string,object?> Stats=[];public int Failed;
  public void Check(bool ok,string name,object? detail=null){Checks.Add(new{Name=name,Passed=ok,Detail=detail});if(!ok)Failed++;}
  public void Require(bool ok,string name,object? detail=null){Check(ok,name,detail);if(!ok)throw new InvalidDataException(name);}
 }
 // scope "media": encoders, image writers and camera data only (no scene, no GPU); "all" adds the Studio renders.
 internal static async Task RunAsync(string root,string scope="all")
 {
  if(scope is not ("all" or "media"))throw new ArgumentException("Scope must be all or media.");
  if(File.Exists(root)||Directory.Exists(root))throw new IOException("Pro export verification needs a new output directory.");if(!NativePlacement.Offscreen)throw new InvalidOperationException("Pro export verification requires MVM_OFFSCREEN=1.");
  Directory.CreateDirectory(root);var log=new Log();string? failure=null;var complete=false;var studioChecksRun=false;
  try
  {
   await MovieChecksAsync(Path.Combine(root,"movies"),log);
   await LegacyChecksAsync(Path.Combine(root,"legacy-video"),log);
   await ImageChecksAsync(Path.Combine(root,"images"),log);
   await CameraChecksAsync(Path.Combine(root,"camera"),log);
   if(scope=="all"){studioChecksRun=true;await StudioChecksAsync(Path.Combine(root,"studio"),log);}
   complete=log.Failed==0;
  }
  catch(Exception error){failure=error.ToString();}
  finally
  {
   NativeStage.WriteAtomicFile(Path.Combine(root,"pro-export-verification.json"),s=>JsonSerializer.Serialize(s,new{Passed=complete,Complete=complete&&failure is null,Failure=failure,FailedChecks=log.Failed,RequestedScope=scope,StudioChecksRun=studioChecksRun,BuildSha256=ProjectSession.Hash(typeof(ProExportVerification).Assembly.Location),Encoder=VideoExport.FindEncoder(),Checks=log.Checks,Stats=log.Stats,
    Scope="Bundled ffmpeg encoders (libx264, libx265, prores_ks) with Rec.709 conversion and tags, in-process 16-bit PNG and OpenEXR writers, and camera data files. "+(studioChecksRun?"The real offscreen Studio Render command was exercised in raster and path-traced quality. ":"Media-only scope: no Studio or GPU checks were run. ")+"Blender/After Effects checks execute the generated scripts in the locally installed applications only when requested (MVM_VERIFY_EXTERNAL_APPS). MVM_MOVIE_LEGACY reproduces the earlier H.264 movie bytes. No claim of native game shader parity, hardware RT, or colour management beyond the stated tags."},Json));
  }
  if(!complete)throw new InvalidDataException(failure??$"{log.Failed} pro export checks failed.");
 }

 // ---------- external tools
 sealed record ToolResult(int Exit,byte[] Output,string Error);
 static async Task<ToolResult> Run(string exe,IEnumerable<string> args,TimeSpan? timeout=null)
 {
  var info=new ProcessStartInfo(exe){UseShellExecute=false,CreateNoWindow=true,RedirectStandardOutput=true,RedirectStandardError=true};foreach(var a in args)info.ArgumentList.Add(a);
  using var p=Process.Start(info)??throw new IOException("Could not start "+exe);var error=p.StandardError.ReadToEndAsync();using var output=new MemoryStream();var copy=p.StandardOutput.BaseStream.CopyToAsync(output);
  using var stop=new CancellationTokenSource(timeout??TimeSpan.FromMinutes(5));
  try{await p.WaitForExitAsync(stop.Token);}catch(OperationCanceledException){try{p.Kill(true);}catch(InvalidOperationException){}throw new TimeoutException(Path.GetFileName(exe)+" did not finish in time.");}
  await copy;return new(p.ExitCode,output.ToArray(),await error);
 }
 static string Ffmpeg=>VideoExport.FindEncoder();
 static string Ffprobe=>Path.Combine(Path.GetDirectoryName(Ffmpeg)!,"ffprobe.exe");
 static async Task<JsonElement> ProbeVideo(string file)
 {
  var r=await Run(Ffprobe,["-v","error","-select_streams","v:0","-count_frames","-show_entries","stream=codec_name,codec_tag_string,profile,pix_fmt,width,height,color_range,color_space,color_transfer,color_primaries,r_frame_rate,nb_read_frames","-of","json",file]);
  if(r.Exit!=0)throw new IOException(r.Error);using var doc=JsonDocument.Parse(r.Output);return doc.RootElement.GetProperty("streams")[0].Clone();
 }
 static string S(JsonElement e,string name)=>e.TryGetProperty(name,out var v)?v.ValueKind==JsonValueKind.String?v.GetString()??"":v.ToString():"";
 static async Task<byte[]> DecodeRaw(string file,string pixelFormat,int frame=0)
 {
  var r=await Run(Ffmpeg,["-v","error","-i",file,"-vf",$"select=eq(n\\,{frame})","-frames:v","1","-f","rawvideo","-pix_fmt",pixelFormat,"pipe:1"]);if(r.Exit!=0)throw new IOException(r.Error);return r.Output;
 }
 static string? Find(string pattern,string relative)
 {
  var root=Path.GetDirectoryName(pattern)!;var mask=Path.GetFileName(pattern);if(!Directory.Exists(root))return null;
  return Directory.EnumerateDirectories(root,mask).OrderByDescending(d=>d,StringComparer.OrdinalIgnoreCase).Select(d=>Path.Combine(d,relative)).FirstOrDefault(File.Exists);
 }
 // External applications run only on request (MVM_VERIFY_EXTERNAL_APPS=blender,aftereffects or all): After Effects can show its splash
 // screen and touches its own preferences and licensing, so a default run never starts it.
 static bool External(string app)=>Environment.GetEnvironmentVariable("MVM_VERIFY_EXTERNAL_APPS") is { } v&&v.Split(',',StringSplitOptions.TrimEntries).Any(s=>s=="all"||s==app);
 static string? Blender=>External("blender")?Find(@"C:\Program Files\Blender Foundation\Blender*","blender.exe"):null;
 static string? AfterEffects=>External("aftereffects")?Find(@"C:\Program Files\Adobe\Adobe After Effects*",@"Support Files\AfterFX.com"):null;

 // ---------- Y'CbCr decoding (independent of ffmpeg's own conversion)
 sealed record Planes(int Width,int Height,int Bits,int ShiftX,int ShiftY,bool Alpha,int[] Y,int[] U,int[] V,int[]? A)
 {
  public (double R,double G,double B) Rgb(int x,int y,bool full,bool bt709)
  {
   var scale=1<<(Bits-8);var cx=x>>ShiftX;var cy=y>>ShiftY;var cw=(Width+(1<<ShiftX)-1)>>ShiftX;double yy=Y[y*Width+x],u=U[cy*cw+cx],v=V[cy*cw+cx];
   double ey,cb,cr;if(full){var max=(1<<Bits)-1d;ey=yy/max;cb=(u-(1<<(Bits-1)))/max;cr=(v-(1<<(Bits-1)))/max;}else{ey=(yy-16*scale)/(219d*scale);cb=(u-128*scale)/(224d*scale);cr=(v-128*scale)/(224d*scale);}
   return bt709?(ey+1.5748*cr,ey-.187324*cb-.468124*cr,ey+1.8556*cb):(ey+1.402*cr,ey-.344136*cb-.714136*cr,ey+1.772*cb);
  }
 }
 static Planes ReadPlanes(byte[] raw,string format,int w,int h)
 {
  var (bits,sx,sy,alpha)=format switch{"yuv420p" or "yuvj420p"=>(8,1,1,false),"yuv420p10le"=>(10,1,1,false),"yuv422p10le"=>(10,1,0,false),"yuva444p12le"=>(12,0,0,true),"yuv444p12le"=>(12,0,0,false),"yuva444p10le"=>(10,0,0,true),_=>throw new InvalidDataException("Unexpected decoded pixel format "+format)};
  var bytes=bits>8?2:1;var cw=(w+(1<<sx)-1)>>sx;var ch=(h+(1<<sy)-1)>>sy;var o=0;
  int[] Plane(int pw,int ph){var p=new int[pw*ph];for(var i=0;i<p.Length;i++){p[i]=bytes==1?raw[o]:raw[o]|raw[o+1]<<8;o+=bytes;}return p;}
  var y=Plane(w,h);var u=Plane(cw,ch);var v=Plane(cw,ch);var a=alpha?Plane(w,h):null;if(o!=raw.Length)throw new InvalidDataException($"Decoded {format} frame has {raw.Length} bytes, expected {o}.");
  return new(w,h,bits,sx,sy,alpha,y,u,v,a);
 }

 // ---------- movies: colour bars through every codec
 static readonly (string Name,byte R,byte G,byte B)[] Bars=[("white",255,255,255),("yellow",255,255,0),("cyan",0,255,255),("green",0,255,0),("magenta",255,0,255),("red",255,0,0),("blue",0,0,255),("black",0,0,0)];
 const int BarW=320,BarH=96,BarWidth=40,BarRows=64;
 static byte Ramp(int x)=>(byte)Math.Round(x*255d/(BarW-1));
 static (byte R,byte G,byte B,ushort A) BarPixel(int x,int y){if(y<BarRows){var b=Bars[x/BarWidth];return(b.R,b.G,b.B,65535);}var g=(byte)(x/32*255/9);return(g,g,g,(ushort)(Ramp(x)*257));}
 static byte[] BarsBgra(){var p=new byte[BarW*BarH*4];for(var y=0;y<BarH;y++)for(var x=0;x<BarW;x++){var (r,g,b,_)=BarPixel(x,y);var i=(y*BarW+x)*4;p[i]=b;p[i+1]=g;p[i+2]=r;p[i+3]=255;}return p;}
 static ushort[] BarsRgba16(bool alpha){var p=new ushort[BarW*BarH*4];for(var y=0;y<BarH;y++)for(var x=0;x<BarW;x++){var (r,g,b,a)=BarPixel(x,y);var i=(y*BarW+x)*4;p[i]=(ushort)(r*257);p[i+1]=(ushort)(g*257);p[i+2]=(ushort)(b*257);p[i+3]=alpha?a:(ushort)65535;}return p;}
 static async Task MovieChecksAsync(string folder,Log log)
 {
  Directory.CreateDirectory(folder);var fps=VideoFrameRate.Parse("24");var results=new List<object>();
  foreach(var (format,range,name) in new[]{(ExportFormat.H264,VideoRange.Limited,"h264-limited"),(ExportFormat.H264,VideoRange.Full,"h264-full"),(ExportFormat.H265,VideoRange.Limited,"h265-limited"),(ExportFormat.H265,VideoRange.Full,"h265-full"),(ExportFormat.ProRes422HQ,VideoRange.Limited,"prores422hq"),(ExportFormat.ProRes4444,VideoRange.Limited,"prores4444")})
  {
   var encoding=new VideoEncoding(format,range);var hashes=new List<string>();string file="";
   for(var run=0;run<2;run++)
   {
    file=Path.Combine(folder,$"bars-{name}{(run==0?"":"-repeat")}{encoding.Info.Extension}");
    await using(var writer=await VideoExport.StartAsync(file,BarW,BarH,fps,encoding))
    {
     for(var i=0;i<3;i++){if(encoding.Deep)await writer.WriteFrameAsync(BarsRgba16(format==ExportFormat.ProRes4444));else await writer.WriteFrameAsync(BarsBgra());}
     var done=await writer.CompleteAsync();log.Check(done.Format==format&&done.Range==encoding.EffectiveRange&&done.Frames==3,name+(run==0?"":" (repeat)")+": encoder reports the requested codec, levels and frame count");
    }
    hashes.Add(ProjectSession.Hash(file));
   }
   file=Path.Combine(folder,$"bars-{name}{encoding.Info.Extension}");log.Check(hashes[0]==hashes[1],name+": encoding the same frames twice is byte-identical (deterministic export)",hashes);
   var probe=await ProbeVideo(file);File.WriteAllText(Path.ChangeExtension(file,".ffprobe.json"),probe.ToString());
   var full=encoding.EffectiveRange==VideoRange.Full;var codec=format switch{ExportFormat.H264=>"h264",ExportFormat.H265=>"hevc",_=>"prores"};
   var decodedFormat=S(probe,"pix_fmt");
   var expectedFormat=format switch{ExportFormat.H264=>full?"yuvj420p":"yuv420p",ExportFormat.H265=>"yuv420p10le",ExportFormat.ProRes422HQ=>"yuv422p10le",_=>"yuva444p12le"};
   var expectedTag=format switch{ExportFormat.H264=>"avc1",ExportFormat.H265=>"hvc1",ExportFormat.ProRes422HQ=>"apch",_=>"ap4h"};
   log.Check(S(probe,"codec_name")==codec&&decodedFormat==expectedFormat&&S(probe,"codec_tag_string")==expectedTag&&S(probe,"nb_read_frames")=="3"&&S(probe,"width")==BarW.ToString(CultureInfo.InvariantCulture),name+": ffprobe codec, tag, pixel format and frames",new{Codec=S(probe,"codec_name"),Tag=S(probe,"codec_tag_string"),Profile=S(probe,"profile"),PixelFormat=decodedFormat,Frames=S(probe,"nb_read_frames")});
   log.Check(S(probe,"color_space")=="bt709"&&S(probe,"color_transfer")=="bt709"&&S(probe,"color_primaries")=="bt709"&&S(probe,"color_range")==(full?"pc":"tv"),name+": Rec.709 matrix, transfer and primaries tags with "+(full?"full (pc)":"limited (tv)")+" range",new{Space=S(probe,"color_space"),Transfer=S(probe,"color_transfer"),Primaries=S(probe,"color_primaries"),Range=S(probe,"color_range")});
   if(format==ExportFormat.H265)log.Check(S(probe,"profile")=="Main 10",name+": HEVC Main 10 profile");
   if(format==ExportFormat.ProRes422HQ)log.Check(S(probe,"profile")=="HQ",name+": ProRes 422 HQ profile");
   if(format==ExportFormat.ProRes4444)log.Check(S(probe,"profile")=="4444",name+": ProRes 4444 profile");
   // Independent decode: raw planes → BT.709 inverse at the tagged range. The 601 inverse on the same planes must be visibly wrong.
   var planes=ReadPlanes(await DecodeRaw(file,decodedFormat),decodedFormat,BarW,BarH);var bars=new List<object>();double worst=0,worst601=0;
   foreach(var (bar,k) in Bars.Select((b,k)=>(b,k)))
   {
    double r=0,g=0,b=0,r6=0,g6=0,b6=0;var n=0;for(var y=20;y<44;y++)for(var x=k*BarWidth+12;x<k*BarWidth+28;x++){var c=planes.Rgb(x,y,full,true);r+=c.R;g+=c.G;b+=c.B;var d=planes.Rgb(x,y,full,false);r6+=d.R;g6+=d.G;b6+=d.B;n++;}
    var rgb=new[]{r/n*255,g/n*255,b/n*255};var rgb601=new[]{r6/n*255,g6/n*255,b6/n*255};var src=new double[]{bar.R,bar.G,bar.B};
    var err=src.Select((v,i)=>Math.Abs(v-rgb[i])).Max();var err601=src.Select((v,i)=>Math.Abs(v-rgb601[i])).Max();worst=Math.Max(worst,err);worst601=Math.Max(worst601,err601);
    bars.Add(new{bar.Name,Source=src,Decoded709=rgb.Select(v=>Math.Round(v,2)),Decoded601=rgb601.Select(v=>Math.Round(v,2)),Error=Math.Round(err,3),Error601=Math.Round(err601,3)});
   }
   var scale=1<<(planes.Bits-8);double Yat(int x,int y)=>planes.Y[y*BarW+x];var white=Yat(20,32);var black=Yat(7*BarWidth+20,32);
   var whiteExpected=full?(1<<planes.Bits)-1:235*scale;var blackExpected=full?0:16*scale;
   var tolerance=format==ExportFormat.H264?2.0:1.25;
   log.Check(worst<=tolerance,name+$": colour bars decode to the source RGB within {tolerance}/255 with the BT.709 inverse",new{WorstError=Math.Round(worst,3),Bars=bars});
   log.Check(worst601>=10,name+": the same planes read with the BT.601 inverse are off by ≥10/255 (the matrix really is 709)",new{Worst601=Math.Round(worst601,2)});
   log.Check(Math.Abs(white-whiteExpected)<=scale&&Math.Abs(black-blackExpected)<=scale,name+$": luma code values white {whiteExpected} / black {blackExpected} ({planes.Bits}-bit {(full?"full":"limited")})",new{White=white,Black=black});
   // A tag-driven decode (what a player does with the stream's own tags) also returns the source colours.
   var player=await DecodeRaw(file,"rgb24");double pworst=0;foreach(var (bar,k) in Bars.Select((b,k)=>(b,k))){var i=(32*BarW+k*BarWidth+20)*3;pworst=Math.Max(pworst,Math.Max(Math.Abs(player[i]-bar.R),Math.Max(Math.Abs(player[i+1]-bar.G),Math.Abs(player[i+2]-bar.B))));}
   log.Check(pworst<=3,name+": ffmpeg's tag-driven RGB decode matches the bars within 3/255",new{Worst=pworst});
   if(format==ExportFormat.ProRes4444)
   {
    var alphaWorst=0d;var max=(1<<planes.Bits)-1d;for(var x=4;x<BarW-4;x+=8){var a=planes.A![80*BarW+x]/max*255;alphaWorst=Math.Max(alphaWorst,Math.Abs(a-Ramp(x)));}
    var opaque=planes.A![32*BarW+20]/max;log.Check(alphaWorst<=1&&opaque>=.999,name+": the alpha ramp survives the 4444 round trip (≤1/255) and opaque bars stay opaque",new{AlphaWorst=Math.Round(alphaWorst,3),Opaque=opaque});
   }
   results.Add(new{Name=name,File=Path.GetFileName(file),Sha256=hashes[0],Probe=JsonSerializer.Deserialize<JsonElement>(probe.ToString())});
  }
  // Audio rides along: AAC in MP4 (established), PCM in QuickTime.
  var wav=Path.Combine(folder,"tone.wav");WriteWave(wav);var mov=Path.Combine(folder,"prores-with-audio.mov");
  await using(var writer=await VideoExport.StartAsync(mov,BarW,BarH,fps,new VideoEncoding(ExportFormat.ProRes422HQ),wav)){for(var i=0;i<12;i++)await writer.WriteFrameAsync(BarsRgba16(false));var done=await writer.CompleteAsync();log.Check(done.AudioIncluded&&done.Frames==12,"ProRes movie with an attached recording completes");}
  var streams=await Run(Ffprobe,["-v","error","-show_entries","stream=codec_type,codec_name,duration","-of","json",mov]);using(var doc=JsonDocument.Parse(streams.Output)){var s=doc.RootElement.GetProperty("streams").EnumerateArray().ToArray();var a=s.Single(x=>S(x,"codec_type")=="audio");log.Check(S(a,"codec_name")=="pcm_s16le"&&Math.Abs(double.Parse(S(a,"duration"),CultureInfo.InvariantCulture)-.5)<.002,"QuickTime audio is 16-bit PCM trimmed to the movie duration",new{Codec=S(a,"codec_name"),Duration=S(a,"duration")});}
  log.Check(await Throws(()=>VideoExport.StartAsync(Path.Combine(folder,"wrong.mp4"),64,48,fps,new VideoEncoding(ExportFormat.ProRes422HQ)))&&await Throws(()=>VideoExport.StartAsync(Path.Combine(folder,"wrong.mov"),64,48,fps,new VideoEncoding(ExportFormat.Png16))),"Movie containers are enforced (.mov for ProRes) and image formats are refused by the movie encoder");
  log.Stats["Movies"]=results;
 }
 // ---------- MVM_MOVIE_LEGACY=1: the earlier H.264 movie byte for byte. The hashes are the movies the a19fb4b build (DLL 079f6508…8a4b)
 // wrote for the unchanged --verify-video suite; the same suite on the legacy path must match.
 static readonly (string File,string Sha256)[] LegacyMovies=[("rational-motion.mp4","2d488af6b65c1d1f4dfd63a2ee97feed90affe6b6d6f1f3a88b4e4f2cfd4d853"),("slow-three-frames.mp4","15842d604e891a8430a08e68474bfc053a2524210dc512652c6340b42dade38f"),("with-audio.mp4","9043d29d41793eb135d133e575a58edeeef455f77af1c3a440ddf647190933eb"),("padded-audio.mp4","c6d0fb96202b145f2e945bf42e1328400e59df77c43e29702d270d96f046d41f")];
 static readonly (string File,string Sha256)[] LegacyVideoStreams=[("with-audio.mp4","a1b65eeaaab1c37791dea4733f36a024808821e2264546c7e33fc9fe166fdd97"),("padded-audio.mp4","767c3497d6fc1a915cf86eda334e8ebc4bba57068241b5aa1ae98810a750d1c9")];
 // The a19fb4b build's Studio work-area MP4 proof fields, in order.
 const string LegacyProofKeys="Complete,Kind,SourceReplaySha256,SceneSha256,StartMs,EndMs,EndExclusive,Fps,FrameTimesMs,Camera,Player,Width,Height,AudioSource,Composition,Renderer,Samples,TraceMetrics,MovieSha256";
 static async Task LegacyChecksAsync(string folder,Log log)
 {
  var prior=VideoEncoding.LegacyH264;
  try
  {
   VideoEncoding.LegacyH264=true;
   var full=new VideoEncoding(ExportFormat.H264,VideoRange.Full);var h265=new VideoEncoding(ExportFormat.H265);
   log.Check(full.Legacy&&full.EffectiveRange==VideoRange.Limited&&string.Join(' ',full.CodecArguments())=="-c:v libx264 -preset veryfast -crf 18 -pix_fmt yuv420p -threads 2"&&!h265.Legacy&&h265.CodecArguments().Contains("zscale=matrixin=gbr:rangein=full:primariesin=709:transferin=709:matrix=709:primaries=709:transfer=709:range=limited,format=yuv420p10le,setparams=range=tv:color_primaries=bt709:color_trc=bt709:colorspace=bt709"),
    "MVM_MOVIE_LEGACY applies to H.264 only: the earlier libx264 arguments, always limited range; H.265/ProRes keep the Rec.709 path");
   var passed=await VideoExportVerification.RunAsync(folder);
   var got=new List<(string File,string Expected,string Actual)>();
   foreach(var m in LegacyMovies){var path=Path.Combine(folder,m.File);var actual=!File.Exists(path)?"missing":ProjectSession.Hash(path);got.Add((m.File,m.Sha256,actual));}
   // The AAC encoder's floating-point result depends on the processor, so a movie with sound may instead match in every video packet.
   foreach(var (file,video) in LegacyVideoStreams){var i=got.FindIndex(g=>g.File==file);if(got[i].Actual is "missing"||got[i].Actual==got[i].Expected)continue;var hash=await Run(Ffmpeg,["-v","error","-i",Path.Combine(folder,file),"-map","0:v","-c","copy","-f","streamhash","-hash","sha256","-"]);got[i]=(file+" (video stream)",video,System.Text.Encoding.ASCII.GetString(hash.Output).Trim().Split('=').Last().ToLowerInvariant());}
   log.Check(passed&&got.All(g=>g.Expected==g.Actual),"MVM_MOVIE_LEGACY=1 reproduces the a19fb4b build's H.264 movies (the established --verify-video suite): plain and slow-writer byte for byte, AAC-muxed byte for byte or in every video packet",got.Select(g=>new{g.File,g.Expected,g.Actual}).ToArray());
   var probe=await ProbeVideo(Path.Combine(folder,"rational-motion.mp4"));
   log.Check(S(probe,"pix_fmt")=="yuv420p"&&S(probe,"color_space")==""&&S(probe,"color_primaries")==""&&S(probe,"color_transfer")=="","The legacy H.264 movie carries no colour tags, as before",new{Space=S(probe,"color_space"),Primaries=S(probe,"color_primaries"),Transfer=S(probe,"color_transfer"),Range=S(probe,"color_range")});
  }
  finally{VideoEncoding.LegacyH264=prior;}
  log.Check(new VideoEncoding().Legacy==prior,"The legacy switch is restored after the check");
 }
 static async Task<bool> Throws(Func<Task> action){try{await action();return false;}catch(InvalidDataException){return true;}}
 static void WriteWave(string file)
 {
  const int rate=48000,samples=24000;using var writer=new BinaryWriter(File.Create(file));writer.Write("RIFF"u8);writer.Write(36+samples*2);writer.Write("WAVEfmt "u8);writer.Write(16);writer.Write((short)1);writer.Write((short)1);writer.Write(rate);writer.Write(rate*2);writer.Write((short)2);writer.Write((short)16);writer.Write("data"u8);writer.Write(samples*2);
  for(var i=0;i<samples;i++)writer.Write((short)(Math.Sin(i*2*Math.PI*440/rate)*2000));
 }

 // ---------- images: 16-bit PNG and OpenEXR
 static async Task ImageChecksAsync(string folder,Log log)
 {
  Directory.CreateDirectory(folder);const int w=97,h=61;var rng=new Random(12345);
  foreach(var alpha in new[]{false,true})
  {
   var src=new ushort[w*h*4];for(var i=0;i<src.Length;i++)src[i]=(ushort)rng.Next(65536);if(!alpha)for(var i=3;i<src.Length;i+=4)src[i]=65535;
   var bytes=Png16.Encode(src,w,h,alpha);var file=Path.Combine(folder,alpha?"rgba16.png":"rgb16.png");File.WriteAllBytes(file,bytes);
   var decoder=new PngBitmapDecoder(new MemoryStream(bytes),BitmapCreateOptions.PreservePixelFormat,BitmapCacheOption.OnLoad);var f=decoder.Frames[0];var wpf=new ushort[w*h*(alpha?4:3)];f.CopyPixels(wpf,w*(alpha?8:6),0);
   var wpfExact=true;for(int p=0,q=0;p<src.Length;p+=4)for(var c=0;c<(alpha?4:3);c++,q++)wpfExact&=wpf[q]==src[p+c];
   log.Check(f.Format==(alpha?PixelFormats.Rgba64:PixelFormats.Rgb48)&&wpfExact,$"16-bit PNG ({(alpha?"RGBA":"RGB")}) decodes bit-exactly with the Windows PNG codec",new{Format=f.Format.ToString()});
   var raw=await DecodeRaw(file,alpha?"rgba64le":"rgb48le");var ffExact=raw.Length==w*h*(alpha?8:6);for(int p=0,q=0;ffExact&&p<src.Length;p+=4)for(var c=0;c<(alpha?4:3);c++,q+=2)ffExact&=(raw[q]|raw[q+1]<<8)==src[p+c];
   var probe=await ProbeVideo(file);log.Check(ffExact&&S(probe,"pix_fmt")==(alpha?"rgba64be":"rgb48be"),$"16-bit PNG ({(alpha?"RGBA":"RGB")}) decodes bit-exactly with ffmpeg ({S(probe,"pix_fmt")})");
   log.Check(Encoding.ASCII.GetString(bytes).Contains("sRGB")&&Png16.Encode(src,w,h,alpha).SequenceEqual(bytes),"16-bit PNG is tagged sRGB and encodes deterministically");
  }
  // EXR: values across the half range including HDR highlights, tiny values and a premultiplied alpha ramp.
  const int ew=67,eh=37;var linear=new float[ew*eh*4];
  for(var y=0;y<eh;y++)for(var x=0;x<ew;x++){var i=(y*ew+x)*4;linear[i]=(float)Math.Pow(2,(x-30)/3.0);linear[i+1]=(float)(y/(eh-1.0)*4);linear[i+2]=(float)((x*7+y*13)%97/97.0*.01);linear[i+3]=(float)(x/(ew-1.0));}
  linear[0]=1000f;linear[1]=6.1e-5f;linear[2]=0;
  var exr=OpenExr.Encode(linear,ew,eh,[("comments","verification pattern"),("mvmReplayMs","123")]);var exrFile=Path.Combine(folder,"pattern.exr");File.WriteAllBytes(exrFile,exr);
  var expected=linear.Select(v=>(float)BitConverter.UInt16BitsToHalf(OpenExr.Half(v))).ToArray();
  var planar=await DecodeRaw(exrFile,"gbrapf16le");var n=ew*eh;var exact=planar.Length==n*8;var worst=0d;
  for(var p=0;exact&&p<n;p++){float G(int plane)=>(float)BitConverter.UInt16BitsToHalf(BitConverter.ToUInt16(planar,(plane*n+p)*2));var got=new[]{G(2),G(0),G(1),G(3)};for(var c=0;c<4;c++){var d=Math.Abs(got[c]-expected[p*4+c]);worst=Math.Max(worst,d);exact&=d==0;}}
  var exrProbe=await ProbeVideo(exrFile);
  log.Check(exact&&S(exrProbe,"codec_name")=="exr",$"OpenEXR (half, ZIP) decodes with ffmpeg to exactly the half-rounded source values, HDR 1000.0 included",new{Worst=worst,PixelFormat=S(exrProbe,"pix_fmt")});
  log.Check(OpenExr.Encode(linear,ew,eh,[("comments","verification pattern"),("mvmReplayMs","123")]).SequenceEqual(exr)&&exr.Length<n*8,"OpenEXR encodes deterministically and ZIP actually compresses",new{Bytes=exr.Length,Raw=n*8});
  log.Stats["ExrPattern"]=new{File=exrFile,Width=ew,Height=eh,Bytes=exr.Length};
  BlenderExrFile=exrFile;BlenderExrExpected=expected;BlenderExrSize=(ew,eh);
  // Crosshair over a transparent sky (straight alpha): only the sprite gains coverage, and its straight colour composited over the sky
  // reproduces the crosshair drawn on the opaque frame.
  const int cw=320,ch=180;ushort[] Sky(ushort a){var p=new ushort[cw*ch*4];for(var i=0;i<p.Length;i+=4){p[i]=191*257;p[i+1]=203*257;p[i+2]=208*257;p[i+3]=a;}return p;}
  var clear=DeepFrame.Display(Sky(0),cw,ch,true);var solid=DeepFrame.Display(Sky(65535),cw,ch);DeepOverlays.Crosshair(clear,CrosshairStyle.ValorantDefault);DeepOverlays.Crosshair(solid,CrosshairStyle.ValorantDefault);
  var sprite=CrosshairRaster.Sprite(cw,ch,CrosshairStyle.ValorantDefault);var spritePixels=0;for(var i=3;i<sprite.Pbgra.Length;i+=4)if(sprite.Pbgra[i]>0)spritePixels++;
  int covered=0,partial=0;double crossWorst=0;var cd=clear.Rgba16!;var sd=solid.Rgba16!;ushort[] sky=[191*257,203*257,208*257];
  for(var i=0;i<cd.Length;i+=4){var a=cd[i+3]/65535d;if(a>0)covered++;if(a is >0 and <1)partial++;for(var c=0;c<3;c++)crossWorst=Math.Max(crossWorst,Math.Abs(cd[i+c]*a+sky[c]*(1-a)-sd[i+c])/257);}
  log.Check(spritePixels>0&&covered==spritePixels&&crossWorst<=.01,"Crosshair over a transparent sky is straight alpha: only crosshair pixels gain coverage, and composited over the sky they match the opaque crosshair within 0.01/255",new{SpritePixels=spritePixels,Covered=covered,Partial=partial,Worst=crossWorst});
 }
 static string? BlenderExrFile;static float[]? BlenderExrExpected;static (int W,int H) BlenderExrSize;

 // ---------- camera data
 static List<CameraDataExport.Sample> SyntheticPath()
 {
  var list=new List<CameraDataExport.Sample>();
  for(var i=0;i<48;i++)
  {
   var t=i/47.0;var yaw=CameraMath.Wrap(150+t*80);var pitch=-70+t*150;if(pitch>85)pitch=85;var roll=Math.Sin(t*6)*35;var fov=30+t*90;
   list.Add(new(i,500_000+i*33,new CameraPose(1200*Math.Cos(t*3),-800+t*1600,150+t*400,yaw,pitch,roll,fov)));
  }
  return list;
 }
 static (double X,double Y) ProjectApp(CameraPose pose,Vector3D point,int w,int h)
 {
  var (f,u,r)=CameraDataExport.Basis(pose);var d=point-new Vector3D(pose.X,pose.Y,pose.Z);var depth=Vector3D.DotProduct(d,f);var tanH=Math.Tan(pose.Fov*Math.PI/360);var tanV=tanH*h/w;
  return(w/2.0*(1+Vector3D.DotProduct(d,r)/depth/tanH),h/2.0*(1-Vector3D.DotProduct(d,u)/depth/tanV));
 }
 static double Angle(Vector3D a,Vector3D b){a.Normalize();b.Normalize();return Math.Acos(Math.Clamp(Vector3D.DotProduct(a,b),-1,1));}
 static async Task CameraChecksAsync(string folder,Log log)
 {
  Directory.CreateDirectory(folder);const int w=1920,h=1080;var fps=VideoFrameRate.Parse("30000/1001");var samples=SyntheticPath();
  var files=CameraDataExport.Write(folder,"","Synthetic path \"check\"",samples,w,h,fps);
  // A shot name outside ASCII: the After Effects script stays pure ASCII with \u escapes that decode back to the name; the Blender script
  // keeps UTF-8 (Python's source default) with the name verbatim.
  const string unicodeName="Clutch – Ünïcode 字 😀";var unicode=CameraDataExport.Write(Path.Combine(folder,"unicode-name"),"",unicodeName,samples.Take(2).ToList(),w,h,fps);
  var jsxBytes=File.ReadAllBytes(unicode.AfterEffects);var aeName=Regex.Match(Encoding.ASCII.GetString(jsxBytes),"var NAME = \"([^\"]*)\"").Groups[1].Value;
  log.Check(jsxBytes.All(b=>b is >=9 and <=126)&&Regex.Unescape(aeName)==unicodeName&&File.ReadAllText(unicode.Blender,Encoding.UTF8).Contains("NAME = \""+unicodeName+"\""),"Camera scripts keep a non-ASCII shot name: the After Effects script is pure ASCII (\\u escapes decode to the name), the Blender script is UTF-8",new{AfterEffectsName=aeName});
  var lines=File.ReadAllLines(files.Csv);log.Check(lines[0]==CameraDataExport.CsvHeader&&lines.Length==samples.Count+1,"camera.csv has the documented header and one row per rendered frame");
  double posErr=0,angErr=0,basisErr=0,fovErr=0;
  foreach(var (s,i) in samples.Select((s,i)=>(s,i)))
  {
   var c=lines[i+1].Split(',').Select(v=>double.Parse(v,CultureInfo.InvariantCulture)).ToArray();var p=s.Pose;var (f,u,_)=CameraDataExport.Basis(p);
   posErr=Math.Max(posErr,new[]{Math.Abs(c[3]-p.X),Math.Abs(c[4]-p.Y),Math.Abs(c[5]-p.Z)}.Max());angErr=Math.Max(angErr,new[]{Math.Abs(c[6]-p.Yaw),Math.Abs(c[7]-p.Pitch),Math.Abs(c[8]-p.Roll),Math.Abs(c[9]-p.Fov)}.Max());
   basisErr=Math.Max(basisErr,Math.Max(Angle(new(c[13],c[14],c[15]),f),Angle(new(c[16],c[17],c[18]),u)));
   fovErr=Math.Max(fovErr,Math.Abs(2*Math.Atan(Math.Tan(c[9]*Math.PI/360)/c[11])*180/Math.PI-c[10]));
   log.Stats["CsvRow0"]=lines[1];if(c[0]!=s.Frame||c[1]!=s.TimeMs||Math.Abs(c[2]-s.Frame*1001/30000.0)>1e-8)posErr=double.PositiveInfinity;
  }
  log.Check(posErr<=1e-4&&angErr<=1e-6&&basisErr<=1e-7&&fovErr<=1e-5,"camera.csv round trip: frame, time, position, angles, FOV and the forward/up basis",new{posErr,angErr,basisErr,fovErr});
  // Blender script numbers rebuild the same camera: axes from the XYZ Euler, lens from the 36 mm horizontal sensor; projections agree.
  var py=File.ReadAllText(files.Blender);var rows=Regex.Matches(py,@"^\s+\((\d+), ([^)]*)\),$",RegexOptions.Multiline).Select(m=>m.Groups[2].Value.Split(", ").Select(v=>double.Parse(v,CultureInfo.InvariantCulture)).ToArray()).ToArray();
  // Points inside each render camera's view (0.5–50 m away, across the frame): the comparisons measure real image positions.
  Vector3D[] Points(CameraPose p){var (f,u,r)=CameraDataExport.Basis(p);var tanH=Math.Tan(p.Fov*Math.PI/360);var tanV=tanH*h/w;var eye=new Vector3D(p.X,p.Y,p.Z);return[..from d in new[]{50.0,700,5000} from x in new[]{-.95,0,.6} from y in new[]{-.9,.3,.95} select eye+d*(f+x*tanH*r+y*tanV*u)];}
  double bAxis=0,bProj=0,bJump=0;var projected=0;
  for(var i=0;i<rows.Length;i++)
  {
   var r=rows[i];var p=samples[i].Pose;var (f,u,_)=CameraDataExport.Basis(p);var (right,up,back)=CameraDataExport.BlenderAxes(r[3],r[4],r[5]);
   bAxis=Math.Max(bAxis,Math.Max(Angle(-back,f),Angle(up,u)));if(i>0)for(var k=3;k<6;k++)bJump=Math.Max(bJump,Math.Abs(r[k]-rows[i-1][k]));
   var hfov=2*Math.Atan(CameraDataExport.SensorMm/2/r[6])*180/Math.PI;var eye=new Vector3D(r[0]*100,r[1]*100,r[2]*100);
   foreach(var point in Points(p))
   {
    var d=point-eye;var depth=-Vector3D.DotProduct(d,back);if(depth<=1)continue;var a=ProjectApp(p,point,w,h);var t=Math.Tan(hfov*Math.PI/360);
    var bx=w/2.0*(1+Vector3D.DotProduct(d,right)/depth/t);var by=h/2.0*(1-Vector3D.DotProduct(d,up)/depth/(t*h/w));bProj=Math.Max(bProj,Math.Max(Math.Abs(bx-a.X),Math.Abs(by-a.Y)));projected++;
   }
  }
  log.Check(rows.Length==samples.Count&&bAxis<=1e-6&&bProj<=.01&&projected==samples.Count*27,"Blender script numbers: camera axes within 1e-6 rad and projected points within 0.01 px of the render camera",new{bAxis,bProj,projected});
  log.Check(bJump<Math.PI/2,"Blender Euler keys are continuous (no ±180° flips between frames)",new{MaxStepRad=bJump});
  // After Effects script numbers: two-node camera (point of interest, x axis level, Z rotation roll), AE axes back to MVM axes.
  var jsx=File.ReadAllText(files.AfterEffects);var keys=Regex.Matches(jsx,@"^\s+\[([-0-9., ]+)\],$",RegexOptions.Multiline).Select(m=>m.Groups[1].Value.Split(", ").Select(v=>double.Parse(v,CultureInfo.InvariantCulture)).ToArray()).ToArray();
  double aAxis=0,aProj=0,aTime=0;var aProjected=0;
  for(var i=0;i<keys.Length;i++)
  {
   var k=keys[i];var p=samples[i].Pose;var (f,u,_)=CameraDataExport.Basis(p);aProjected+=27;var (af,au,ar)=AeModel(new(k[1],k[2],k[3]),new(k[4],k[5],k[6]),k[7]);
   aAxis=Math.Max(aAxis,Math.Max(Angle(CameraDataExport.FromAe(af),f),Angle(CameraDataExport.FromAe(au),u)));aTime=Math.Max(aTime,Math.Abs(k[0]-i*1001/30000.0));
   foreach(var point in Points(p))
   {
    var d=CameraDataExport.ToAe(point)-new Vector3D(k[1],k[2],k[3]);var z=Vector3D.DotProduct(d,af);if(z<=1)continue;var a=ProjectApp(p,point,w,h);
    // AE image: x right, y down; zoom is the distance to the image plane in comp pixels.
    var ax=w/2.0+k[8]*Vector3D.DotProduct(d,ar)/z;var ay=h/2.0-k[8]*Vector3D.DotProduct(d,au)/z;aProj=Math.Max(aProj,Math.Max(Math.Abs(ax-a.X),Math.Abs(ay-a.Y)));
   }
  }
  log.Check(keys.Length==samples.Count&&aAxis<=1e-6&&aProj<=.01&&aTime<=1e-8,"After Effects script numbers: camera axes, comp times and points projected through Zoom match the render camera within 0.01 px",new{aAxis,aProj,aTime,aProjected});
  // Blender frame rate: render.fps is a short limited to 1..32767 and clamps silently (60000 reads back as 32767), so every rate the
  // Render window accepts is written as an integer fps over a fractional base; Blender keeps fps_base as a 32-bit float.
  var rateRows=new List<object>();var ratesOk=true;
  foreach(var text in new[]{"1","23.976","24","25","29.97","30","33.333","33.333333","48","50","59.94","60","120","239.999999","240","24000/1001","30000/1001","60000/1001","120000/1001","240000/1001"})
  {
   var r=VideoFrameRate.Parse(text);var (bf,bb)=CameraDataExport.BlenderRate(r);var exact=Math.Abs(bf/bb-r.Value)/r.Value;var stored=Math.Abs(bf/(double)(float)bb-r.Value)/r.Value;
   var ok=bf is >=1 and <=32767&&exact<=1e-12&&stored<=1e-7;ratesOk&=ok;rateRows.Add(new{Rate=r.ToString(),Fps=bf,FpsBase=CameraDataExport.PyFloat(bb),ExactRelative=exact,Float32Relative=stored,Ok=ok});
  }
  log.Check(ratesOk,"Blender frame rate for every kind of rate the Render window accepts (presets, decimals, ratios up to 240000/1001): an integer fps within Blender's 1..32767 over a fractional base, within 1e-12 of the exact rate (1e-7 after Blender's 32-bit fps_base)",rateRows);
  var fps60=VideoFrameRate.Parse("60000/1001");var files60=CameraDataExport.Write(Path.Combine(folder,"60000-1001"),"","Preset 60000/1001",samples.Take(6).ToList(),w,h,fps60);
  var py60=File.ReadAllText(files60.Blender);var rate60=Regex.Match(py60,@"^FPS, FPS_BASE = (\d+), ([0-9.]+)\r?$",RegexOptions.Multiline);var ae60=Regex.Match(File.ReadAllText(files60.AfterEffects),@"FPS = (\d+) / (\d+),").Groups;
  var csv60=File.ReadAllLines(files60.Csv).Skip(1).Select(l=>double.Parse(l.Split(',')[2],CultureInfo.InvariantCulture)).ToArray();
  log.Check(rate60.Success&&rate60.Groups[1].Value=="60"&&rate60.Groups[2].Value=="1.001"&&Math.Abs(60/1.001-60000/1001d)<=1e-12&&ae60[1].Value=="60000"&&ae60[2].Value=="1001"&&csv60.Length==6&&csv60.Select((v,i)=>Math.Abs(v-i*1001/60000d)).Max()<=1e-9,
   "The 60000/1001 preset writes Blender FPS, FPS_BASE = 60, 1.001 (59.94006 fps; 60000 would clamp to 32767), After Effects 60000 / 1001 and camera.csv output times of frame x 1001/60000 s",new{Blender=rate60.Value,AfterEffects=ae60[0].Value});
  await BlenderCheckAsync(folder,files,samples,w,h,fps,log);
  await BlenderCheckAsync(Path.Combine(folder,"60000-1001"),files60,samples.Take(6).ToList(),w,h,fps60,log,loadExr:false);
  await AfterEffectsCheckAsync(folder,files,samples,w,h,fps,log);
 }
 // AE's two-node camera: z toward the point of interest, x level (perpendicular to AE's vertical y), then Z rotation about the view axis.
 static (Vector3D Forward,Vector3D Up,Vector3D Right) AeModel(Vector3D position,Vector3D poi,double zRotationDeg)
 {
  var f=poi-position;f.Normalize();var r=Vector3D.CrossProduct(f,new Vector3D(0,-1,0));r.Normalize();var u=Vector3D.CrossProduct(r,f);u.Normalize();
  var g=zRotationDeg*Math.PI/180;var up=u*Math.Cos(g)+r*Math.Sin(g);var right=r*Math.Cos(g)-u*Math.Sin(g);return(f,up,right);
 }
 static async Task BlenderCheckAsync(string folder,CameraDataExport.Files files,List<CameraDataExport.Sample> samples,int w,int h,VideoFrameRate fps,Log log,bool loadExr=true)
 {
  if(Blender is not { } blender){log.Stats["Blender"]=External("blender")?"not installed: script checked only by the numeric model":"not requested (MVM_VERIFY_EXTERNAL_APPS): script checked only by the numeric model";return;}
  var wrapper=Path.Combine(folder,"blender-check.py");var output=Path.Combine(folder,"blender-result.json");
  File.WriteAllText(wrapper,"""
   import bpy, sys, runpy, json
   camera_script, exr_path, out_path = sys.argv[sys.argv.index("--") + 1:]
   runpy.run_path(camera_script, run_name="__main__")
   scene = bpy.context.scene
   cam = scene.camera
   r = {"version": bpy.app.version_string, "fps": scene.render.fps, "fps_base": scene.render.fps_base, "resolution": [scene.render.resolution_x, scene.render.resolution_y],
        "frame_start": scene.frame_start, "frame_end": scene.frame_end, "camera": cam.name, "sensor_fit": cam.data.sensor_fit, "frames": []}
   for f in range(scene.frame_start, scene.frame_end + 1):
       scene.frame_set(f)
       m = cam.matrix_world
       r["frames"].append({"frame": f, "location": list(m.translation), "forward": list(-m.col[2].xyz), "up": list(m.col[1].xyz), "angle_x": cam.data.angle_x})
   if exr_path != "-":
       img = bpy.data.images.load(exr_path)
       r["exr"] = {"size": list(img.size), "is_float": img.is_float, "channels": img.channels, "colorspace": img.colorspace_settings.name, "pixels": list(img.pixels[:])}
   with open(out_path, "w") as fh:
       json.dump(r, fh)
   """);
  var run=await Run(blender,["-b","--factory-startup","--python-exit-code","3","--python",wrapper,"--",files.Blender,loadExr?BlenderExrFile??"-":"-",output],TimeSpan.FromMinutes(4));
  if(run.Exit!=0||!File.Exists(output)){log.Check(false,"Blender executes the generated camera script",new{run.Exit,Error=run.Error.Length>2000?run.Error[^2000..]:run.Error});return;}
  using var doc=JsonDocument.Parse(File.ReadAllBytes(output));var root=doc.RootElement;var frames=root.GetProperty("frames").EnumerateArray().ToArray();
  double pos=0,axis=0,fov=0;
  for(var i=0;i<frames.Length&&i<samples.Count;i++)
  {
   var fr=frames[i];var p=samples[i].Pose;var (f,u,_)=CameraDataExport.Basis(p);Vector3D V(string n){var a=fr.GetProperty(n).EnumerateArray().Select(e=>e.GetDouble()).ToArray();return new(a[0],a[1],a[2]);}
   var loc=V("location")*100;pos=Math.Max(pos,(loc-new Vector3D(p.X,p.Y,p.Z)).Length);axis=Math.Max(axis,Math.Max(Angle(V("forward"),f),Angle(V("up"),u)));fov=Math.Max(fov,Math.Abs(fr.GetProperty("angle_x").GetDouble()*180/Math.PI-p.Fov));
  }
  // Blender reads back the integer fps exactly and fps_base as a 32-bit float, so the scene rate is compared within 1e-7 relative.
  var readFps=root.GetProperty("fps").GetInt32();var readBase=root.GetProperty("fps_base").GetDouble();var sceneRate=readFps/readBase;var fpsOk=readFps==CameraDataExport.BlenderRate(fps).Fps&&Math.Abs(sceneRate-fps.Value)/fps.Value<=1e-7;var res=root.GetProperty("resolution").EnumerateArray().Select(e=>e.GetInt32()).ToArray();
  log.Check(frames.Length==samples.Count&&root.GetProperty("frame_start").GetInt32()==1&&pos<=.01&&axis<=1e-5&&fov<=1e-4&&fpsOk&&res[0]==w&&res[1]==h&&root.GetProperty("sensor_fit").GetString()=="HORIZONTAL",
   $"Blender {root.GetProperty("version").GetString()} runs camera.blender.py at {fps} fps: every keyed frame's matrix_world, horizontal angle, scene fps/fps_base and resolution match the render camera",new{Frames=frames.Length,MaxPositionCm=pos,MaxAxisRad=axis,MaxFovDeg=fov,SceneFps=readFps,SceneFpsBase=readBase,SceneRate=sceneRate,Expected=fps.Value,Fps=fpsOk});
  if(root.TryGetProperty("exr",out var exr)&&BlenderExrExpected is { } expected)
  {
   var size=exr.GetProperty("size").EnumerateArray().Select(e=>e.GetInt32()).ToArray();var px=exr.GetProperty("pixels").EnumerateArray().Select(e=>e.GetSingle()).ToArray();var (ew,eh)=BlenderExrSize;var worst=0d;
   // Blender stores rows bottom-up; EXR is written top-down. Blender un-premultiplies nothing for float EXR buffers.
   for(var y=0;y<eh;y++)for(var x=0;x<ew;x++)for(var c=0;c<4;c++)worst=Math.Max(worst,Math.Abs(px[((eh-1-y)*ew+x)*4+c]-expected[(y*ew+x)*4+c]));
   log.Check(size[0]==ew&&size[1]==eh&&exr.GetProperty("is_float").GetBoolean()&&worst<=1e-6,"Blender's OpenEXR reader (the reference library) loads the exported EXR with identical float values",new{Worst=worst,ColorSpace=exr.GetProperty("colorspace").GetString()});
  }
  log.Stats["Blender"+(loadExr?"":"-"+fps.ToString().Replace('/','-'))]=new{Executable=blender,Version=root.GetProperty("version").GetString(),SceneFps=readFps,SceneFpsBase=readBase};
 }
 static async Task AfterEffectsCheckAsync(string folder,CameraDataExport.Files files,List<CameraDataExport.Sample> samples,int w,int h,VideoFrameRate fps,Log log)
 {
  if(AfterEffects is not { } ae){log.Stats["AfterEffects"]=External("aftereffects")?"not installed: script checked only by the numeric model":"not requested (MVM_VERIFY_EXTERNAL_APPS): script checked only by the numeric model";return;}
  var wrapper=Path.Combine(folder,"ae-check.jsx");var output=Path.Combine(folder,"ae-result.txt");string Js(string p)=>p.Replace("\\","/");
  File.WriteAllText(wrapper,$$"""
   (function () {
     var lines = [];
     try {
       var comp = $.evalFile(new File("{{Js(files.AfterEffects)}}"));
       if (!(comp instanceof CompItem)) { for (var i = 1; i <= app.project.numItems; i++) if (app.project.item(i) instanceof CompItem) comp = app.project.item(i); }
       lines.push("comp," + comp.width + "," + comp.height + "," + comp.frameRate + "," + comp.duration + "," + app.version);
       var cam = null; for (var j = 1; j <= comp.numLayers; j++) if (comp.layer(j) instanceof CameraLayer) cam = comp.layer(j);
       function probe(local) { var n = comp.layers.addNull(); n.threeDLayer = true; n.transform.position.expression = 'thisComp.layer("' + cam.name + '").toWorld(' + local + ')'; return n.transform.position; }
       var o = probe("[0,0,0]"), f = probe("[0,0,1000]"), u = probe("[0,-1000,0]");
       var pos = cam.transform.position;
       for (var k = 1; k <= pos.numKeys; k++) {
         var t = pos.keyTime(k), a = o.valueAtTime(t, false), b = f.valueAtTime(t, false), c = u.valueAtTime(t, false);
         lines.push(["key", t, a[0], a[1], a[2], b[0], b[1], b[2], c[0], c[1], c[2], cam.cameraOption.zoom.valueAtTime(t, false)].join(","));
       }
       // Halfway between keys: with linear spatial and temporal keys the camera sits at the straight-line midpoint.
       var poiProp = cam.transform.pointOfInterest, linear = 0, keyed = 0;
       for (var m = 1; m < pos.numKeys; m++) {
         var tm = (pos.keyTime(m) + pos.keyTime(m + 1)) / 2, v = pos.valueAtTime(tm, false), w = poiProp.valueAtTime(tm, false);
         var p0 = pos.keyValue(m), p1 = pos.keyValue(m + 1), q0 = poiProp.keyValue(m), q1 = poiProp.keyValue(m + 1);
         lines.push(["mid", tm, v[0] - (p0[0] + p1[0]) / 2, v[1] - (p0[1] + p1[1]) / 2, v[2] - (p0[2] + p1[2]) / 2, w[0] - (q0[0] + q1[0]) / 2, w[1] - (q0[1] + q1[1]) / 2, w[2] - (q0[2] + q1[2]) / 2].join(","));
       }
       var all = [pos, poiProp, cam.transform.zRotation, cam.cameraOption.zoom];
       for (var j = 0; j < all.length; j++) for (var n = 1; n <= all[j].numKeys; n++) { keyed++; if (all[j].keyInInterpolationType(n) == KeyframeInterpolationType.LINEAR && all[j].keyOutInterpolationType(n) == KeyframeInterpolationType.LINEAR && (!all[j].isSpatial || !all[j].keySpatialAutoBezier(n))) linear++; }
       lines.push("interp," + linear + "," + keyed);
     } catch (e) { lines.push("error," + e.toString() + " line " + e.line); }
     var out = new File("{{Js(output)}}"); out.encoding = "UTF-8"; out.open("w"); out.write(lines.join("\n")); out.close();
     app.project.close(CloseOptions.DO_NOT_SAVE_CHANGES);
     app.quit();
   })();
   """);
  ToolResult run;try{run=await Run(ae,["-noui","-r",wrapper],TimeSpan.FromMinutes(5));}catch(TimeoutException timeout){log.Check(false,"After Effects executes the generated camera script",timeout.Message);return;}
  if(!File.Exists(output)){log.Check(false,"After Effects executes the generated camera script",new{run.Exit,run.Error});return;}
  var lines=File.ReadAllLines(output);var error=lines.FirstOrDefault(l=>l.StartsWith("error,",StringComparison.Ordinal));if(error is not null){log.Check(false,"After Effects executes the generated camera script",error);return;}
  var comp=lines[0].Split(',');var keys=lines.Where(l=>l.StartsWith("key,",StringComparison.Ordinal)).Select(l=>l.Split(',').Skip(1).Select(v=>double.Parse(v,CultureInfo.InvariantCulture)).ToArray()).ToArray();
  double pos=0,axis=0,fov=0,time=0;
  for(var i=0;i<keys.Length&&i<samples.Count;i++)
  {
   var k=keys[i];var p=samples[i].Pose;var (f,u,_)=CameraDataExport.Basis(p);var o=new Vector3D(k[1],k[2],k[3]);
   pos=Math.Max(pos,(CameraDataExport.FromAe(o)-new Vector3D(p.X,p.Y,p.Z)).Length);axis=Math.Max(axis,Math.Max(Angle(CameraDataExport.FromAe(new Vector3D(k[4],k[5],k[6])-o),f),Angle(CameraDataExport.FromAe(new Vector3D(k[7],k[8],k[9])-o),u)));
   fov=Math.Max(fov,Math.Abs(2*Math.Atan(w/2.0/k[10])*180/Math.PI-p.Fov));time=Math.Max(time,Math.Abs(k[0]-i*(double)fps.Denominator/fps.Numerator));
  }
  log.Check(keys.Length==samples.Count&&comp[1]==w.ToString(CultureInfo.InvariantCulture)&&comp[2]==h.ToString(CultureInfo.InvariantCulture)&&Math.Abs(double.Parse(comp[3],CultureInfo.InvariantCulture)-fps.Value)<1e-3&&pos<=.01&&axis<=1e-5&&fov<=1e-4&&time<=1e-3,
   $"After Effects {comp[5]} runs camera.aftereffects.jsx: its own toWorld() of the camera on every key matches the render camera's position, forward, up and horizontal FOV",new{Keys=keys.Length,MaxPositionCm=pos,MaxAxisRad=axis,MaxFovDeg=fov,MaxTimeS=time,Comp=lines[0]});
  var mids=lines.Where(l=>l.StartsWith("mid,",StringComparison.Ordinal)).Select(l=>l.Split(',').Skip(2).Select(v=>Math.Abs(double.Parse(v,CultureInfo.InvariantCulture))).Max()).ToArray();var interp=lines.FirstOrDefault(l=>l.StartsWith("interp,",StringComparison.Ordinal))?.Split(',');
  log.Check(mids.Length==samples.Count-1&&mids.Max()<=1e-3&&interp is {Length:3}&&interp[1]==interp[2]&&interp[2]==(samples.Count*4).ToString(CultureInfo.InvariantCulture),
   "After Effects keys are linear in time and space: halfway between frames the camera position and point of interest sit on the straight segment (within 0.001 cm), as Blender's LINEAR keys do",new{Midpoints=mids.Length,MaxMidpointCm=mids.Length>0?mids.Max():double.NaN,Interp=interp is null?null:string.Join(",",interp)});
  log.Stats["AfterEffects"]=new{Executable=ae,Version=comp[5]};
 }

 // ---------- Studio: the real Render command in every format
 static (int W,int H,byte[] Bgra) ReadPng8(string file){using var s=File.OpenRead(file);var f=BitmapDecoder.Create(s,BitmapCreateOptions.PreservePixelFormat,BitmapCacheOption.OnLoad).Frames[0];var b=new FormatConvertedBitmap(f,PixelFormats.Bgra32,null,0);var px=new byte[b.PixelWidth*b.PixelHeight*4];b.CopyPixels(px,b.PixelWidth*4,0);return(b.PixelWidth,b.PixelHeight,px);}
 static (int W,int H,ushort[] Rgba,PixelFormat Format) ReadPng16(string file)
 {
  using var s=File.OpenRead(file);var f=BitmapDecoder.Create(s,BitmapCreateOptions.PreservePixelFormat,BitmapCacheOption.OnLoad).Frames[0];var alpha=f.Format==PixelFormats.Rgba64;var ch=alpha?4:3;var raw=new ushort[f.PixelWidth*f.PixelHeight*ch];f.CopyPixels(raw,f.PixelWidth*ch*2,0);
  var rgba=new ushort[f.PixelWidth*f.PixelHeight*4];for(int p=0,q=0;p<rgba.Length;p+=4,q+=ch){rgba[p]=raw[q];rgba[p+1]=raw[q+1];rgba[p+2]=raw[q+2];rgba[p+3]=alpha?raw[q+3]:(ushort)65535;}return(f.PixelWidth,f.PixelHeight,rgba,f.Format);
 }
 static async Task<(int W,int H,float[] Rgba)> ReadExr(string file,int w,int h)
 {
  // ffmpeg's half→float32 conversion clamps; read the decoder's native half planes (G, B, R, A) and widen them exactly.
  var planar=await DecodeRaw(file,"gbrapf16le");var n=w*h;if(planar.Length!=n*8)throw new InvalidDataException("EXR decode size mismatch.");var rgba=new float[n*4];
  float H(int plane,int p)=>(float)BitConverter.UInt16BitsToHalf(BitConverter.ToUInt16(planar,(plane*n+p)*2));
  for(var p=0;p<n;p++){rgba[p*4]=H(2,p);rgba[p*4+1]=H(0,p);rgba[p*4+2]=H(1,p);rgba[p*4+3]=H(3,p);}return(w,h,rgba);
 }
 static double Percentile(List<double> values,double q){if(values.Count==0)return 0;values.Sort();return values[Math.Min(values.Count-1,(int)(q*values.Count))];}
 static async Task StudioChecksAsync(string root,Log log)
 {
  Directory.CreateDirectory(root);StudioWindow? window=null;var stats=new Dictionary<string,object?>();log.Stats["Studio"]=stats;
  try
  {
   var sandbox=Path.Combine(root,"sandbox");var store=new CineProjectStore(Path.Combine(sandbox,"Projects"),Path.Combine(sandbox,"recent.json"));Keybinds.StorageFolder=Path.Combine(sandbox,"keys");
   RenderSettings.OpenFolderWhenDone=false;RenderSettings.OutputFolder=Path.Combine(root,"renders");RenderSettings.RestoreComposition(new());RenderSettings.Quality=0;RenderSettings.Size=0;RenderSettings.CustomFrameRate="30000/1001";RenderSettings.Format=ExportFormat.H264;RenderSettings.StillFormat=ExportFormat.Png8;RenderSettings.Range=VideoRange.Limited;RenderSettings.TransparentSky=false;RenderSettings.CameraData=false;
   var session=StudioStartup.CreateProject(store,store.ProjectsFolder,"Pro export check",ReplayViewerLauncher.BundledReplay);var match=MatchData.LoadBundled();
   // Persistence: an untouched project never writes the new fields; non-default delivery settings survive save/reopen.
   session.Save();var plain=File.ReadAllText(session.PathName);
   log.Check(!plain.Contains("\"StillFormat\"")&&!plain.Contains("\"VideoLevels\"")&&!plain.Contains("\"CameraData\"")&&!plain.Contains("\"TransparentSky\"")&&!Regex.IsMatch(plain,"\"Format\": \"(h265|prores|png16|exr)"),"Projects with default delivery settings save without any new fields (byte-compatible with earlier builds)");
   var w=await StudioLauncher.CreateAsync(ReplayViewerLauncher.BundledReplay,store,session);window=w;
   w.ShowActivated=false;w.ShowInTaskbar=false;w.WindowStartupLocation=WindowStartupLocation.Manual;w.Left=NativePlacement.Left;w.Top=NativePlacement.Top;w.Width=1600;w.Height=930;w.Show();await PlayerVisibilityVerification.Settle(w);await PlayerVisibilityVerification.Settle(w);
   log.Require(w.GpuFailure is null&&w.Gpu.RenderCallbacks>=2,"The real studio presents offscreen GPU frames");
   RenderSettings.CustomFrameRate="30000/1001";RenderSettings.OpenFolderWhenDone=false;RenderSettings.OutputFolder=Path.Combine(root,"renders");RenderSettings.Quality=0;RenderSettings.Size=0;
   RenderSettings.Format=ExportFormat.ProRes4444;RenderSettings.StillFormat=ExportFormat.Exr;RenderSettings.Range=VideoRange.Full;RenderSettings.TransparentSky=true;RenderSettings.CameraData=true;
   log.Check(w.SaveProject(),"The project saves its delivery settings");var reopened=store.Open(session.PathName,match.DurationMs).Project.Render;
   log.Check(reopened.Format=="prores4444"&&reopened.StillFormat=="exr"&&reopened.VideoLevels=="full"&&reopened.TransparentSky==true&&reopened.CameraData==true&&reopened.Video,"Clip format, still format, video levels, alpha and camera data survive save/reopen");
   var bad=JsonNode.Parse(File.ReadAllText(session.PathName))!.AsObject();bad["Render"]!["Format"]="h266";log.Check(Refused(bad),"An unknown clip format is refused, not repaired");
   bad=JsonNode.Parse(File.ReadAllText(session.PathName))!.AsObject();bad["Render"]!["Video"]=false;log.Check(Refused(bad),"A clip format that contradicts the movie flag is refused");
   bad=JsonNode.Parse(File.ReadAllText(session.PathName))!.AsObject();bad["Render"]!["StillFormat"]="h264";log.Check(Refused(bad),"A movie codec is refused as a still format");
   bool Refused(JsonObject o){try{CineProjectStore.Parse(Encoding.UTF8.GetBytes(o.ToJsonString()),match.DurationMs);return false;}catch(InvalidDataException){return true;}}
   RenderSettings.Format=ExportFormat.H264;RenderSettings.StillFormat=ExportFormat.Png8;RenderSettings.Range=VideoRange.Limited;RenderSettings.TransparentSky=false;RenderSettings.CameraData=false;w.SaveProject();
   await DialogChecksAsync(w,root,log);
   // A shot that sees sky: the recorded POV pose at 462 s, tilted up, moving over three frames.
   w.SelectTab(0);w.SeekTo(462000);await PlayerVisibilityVerification.Settle(w);var pose=w.FreePose with{Pitch=Math.Min(60,w.FreePose.Pitch+12),Fov=90};
   w.Editor.Capture(461900,pose,0);w.Editor.Capture(462200,pose with{X=pose.X+60,Yaw=pose.Yaw+6},0);w.SetCompositionForChecks(new());w.Timeline.SetWorkArea(new(462000,462100),true);
   var times=VideoFrameRate.Parse("30000/1001").FrameTimes(462000,462100);stats["FrameTimes"]=times;
   async Task<string> Clip(ExportFormat format,bool camera=false,VideoRange range=VideoRange.Limited,bool transparent=false,bool pov=false)
   {
    RenderSettings.Format=format;RenderSettings.Range=range;RenderSettings.CameraData=camera;RenderSettings.TransparentSky=transparent;
    var output=await w.RenderSequenceAsync(!pov,pov).WaitAsync(TimeSpan.FromMinutes(10));log.Require(output is not null&&(File.Exists(output)||Directory.Exists(output)),$"Studio renders the work area as {ExportFormats.Of(format).Label}"+(transparent?" with transparent sky":""),w.StatusTextForChecks);return output!;
   }
   // ---- Draft (raster)
   RenderSettings.Quality=0;
   var png8=await Clip(ExportFormat.Png8);var png16=await Clip(ExportFormat.Png16,camera:true);var exr=await Clip(ExportFormat.Exr);
   var h264=await Clip(ExportFormat.H264);var h265=await Clip(ExportFormat.H265);var prores=await Clip(ExportFormat.ProRes422HQ);var prores4444=await Clip(ExportFormat.ProRes4444);
   foreach(var (file,codec,pix,range) in new[]{(h264,"h264","yuv420p","tv"),(h265,"hevc","yuv420p10le","tv"),(prores,"prores","yuv422p10le","tv"),(prores4444,"prores","yuva444p12le","tv")})
   {
    var probe=await ProbeVideo(file);log.Check(S(probe,"codec_name")==codec&&S(probe,"pix_fmt")==pix&&S(probe,"nb_read_frames")=="3"&&S(probe,"width")=="1280"&&S(probe,"r_frame_rate")=="30000/1001"&&S(probe,"color_space")=="bt709"&&S(probe,"color_transfer")=="bt709"&&S(probe,"color_primaries")=="bt709"&&S(probe,"color_range")==range,
     $"Studio {Path.GetExtension(file)} ({codec}) is {pix}, 3 frames at 30000/1001, Rec.709 tagged, limited range",new{Codec=S(probe,"codec_name"),Pix=S(probe,"pix_fmt"),Frames=S(probe,"nb_read_frames"),Space=S(probe,"color_space"),Range=S(probe,"color_range")});
    using var proof=JsonDocument.Parse(File.ReadAllBytes(file+".json"));var p=proof.RootElement;log.Check(p.GetProperty("MovieSha256").GetString()==ProjectSession.Hash(file)&&(codec=="h264"||p.GetProperty("Format").GetString() is "h265" or "prores422hq" or "prores4444"),$"Studio {codec} proof records the movie hash and format");
   }
   // Real Studio renders are deterministic for the new codecs too (x265 with pinned frame threads, prores_ks): render again, compare.
   var h265Again=await Clip(ExportFormat.H265);var proresAgain=await Clip(ExportFormat.ProRes4444);
   log.Check(ProjectSession.Hash(h265Again)==ProjectSession.Hash(h265)&&ProjectSession.Hash(proresAgain)==ProjectSession.Hash(prores4444),"Rendering the same Studio work area again gives byte-identical H.265 and ProRes 4444 movies",new{H265=ProjectSession.Hash(h265),ProRes4444=ProjectSession.Hash(prores4444)});
   // MVM_MOVIE_LEGACY=1 in the Studio: the earlier untagged H.264 movie and proof shape (no Format/Contents); the default MP4 records both.
   VideoEncoding.LegacyH264=true;string legacy;try{legacy=await Clip(ExportFormat.H264);}finally{VideoEncoding.LegacyH264=false;}
   var legacyProbe=await ProbeVideo(legacy);using(var lp=JsonDocument.Parse(File.ReadAllBytes(legacy+".json")))using(var dp=JsonDocument.Parse(File.ReadAllBytes(h264+".json")))
   {
    string Keys(JsonElement e)=>string.Join(",",e.EnumerateObject().Select(p=>p.Name));
    log.Check(S(legacyProbe,"pix_fmt")=="yuv420p"&&S(legacyProbe,"color_space")==""&&S(legacyProbe,"color_primaries")==""&&lp.RootElement.GetProperty("Kind").GetString()=="work_area_mp4"&&Keys(lp.RootElement)==LegacyProofKeys&&lp.RootElement.GetProperty("MovieSha256").GetString()==ProjectSession.Hash(legacy)&&ProjectSession.Hash(legacy)!=ProjectSession.Hash(h264),
     "Studio MVM_MOVIE_LEGACY render: untagged yuv420p H.264 with the earlier proof fields only (the default Rec.709 MP4 of the same frames differs)",new{Keys=Keys(lp.RootElement),Default=Keys(dp.RootElement)});
    log.Check(dp.RootElement.GetProperty("Format").GetString()=="h264"&&dp.RootElement.GetProperty("Contents").GetString()!.Contains("Rec.709"),"The default Studio MP4 proof records its Rec.709 format and contents");
   }
   // An attached recording rides along through the stream-copy mux: the colour tags (and hvc1) survive, AAC in MP4, PCM in QuickTime.
   var tone=Path.Combine(root,"attached-recording.wav");WriteWave(tone);w.SetAudioTrackForChecks(ReplayAudioTrack.FromWaveFile(tone,461950));var withAudio=new List<object>();
   try
   {
    foreach(var (format,codec,pix,tag,audioCodec) in new[]{(ExportFormat.H264,"h264","yuv420p","avc1","aac"),(ExportFormat.H265,"hevc","yuv420p10le","hvc1","aac"),(ExportFormat.ProRes422HQ,"prores","yuv422p10le","apch","pcm_s16le"),(ExportFormat.ProRes4444,"prores","yuva444p12le","ap4h","pcm_s16le")})
    {
     var file=await Clip(format);var probe=await ProbeVideo(file);var listing=await Run(Ffprobe,["-v","error","-show_entries","stream=codec_type,codec_name","-of","json",file]);
     using var streams=JsonDocument.Parse(listing.Output);var audio=streams.RootElement.GetProperty("streams").EnumerateArray().Where(s=>S(s,"codec_type")=="audio").Select(s=>S(s,"codec_name")).ToArray();
     using var proof=JsonDocument.Parse(File.ReadAllBytes(file+".json"));var tags=new{Codec=S(probe,"codec_name"),Tag=S(probe,"codec_tag_string"),Pix=S(probe,"pix_fmt"),Space=S(probe,"color_space"),Transfer=S(probe,"color_transfer"),Primaries=S(probe,"color_primaries"),Range=S(probe,"color_range"),Audio=audio};withAudio.Add(tags);
     log.Check(tags.Codec==codec&&tags.Tag==tag&&tags.Pix==pix&&tags.Space=="bt709"&&tags.Transfer=="bt709"&&tags.Primaries=="bt709"&&tags.Range=="tv"&&audio.SequenceEqual([audioCodec])&&proof.RootElement.GetProperty("AudioSource").ValueKind==JsonValueKind.Object&&proof.RootElement.GetProperty("MovieSha256").GetString()==ProjectSession.Hash(file),
      $"Studio {codec} ({tag}) with an attached recording keeps its Rec.709 tags through the audio mux and carries {audioCodec}",tags);
    }
   }
   finally{w.SetAudioTrackForChecks(null);}
   stats["MoviesWithAudio"]=withAudio;
   // 4444 from raster is opaque: alpha plane at maximum everywhere.
   var a4444=ReadPlanes(await DecodeRaw(prores4444,"yuva444p12le"),"yuva444p12le",1280,720);log.Check(a4444.A!.All(v=>v>=4095-1),"Draft ProRes 4444 carries an opaque alpha plane (raster has no coverage)");
   // 16-bit display vs the established 8-bit output of the same frames.
   var (pw,ph,p8)=ReadPng8(Path.Combine(png8,"frame-0000.png"));var p16=ReadPng16(Path.Combine(png16,"frame-0000.png"));
   var q=DeepFrame.Display(p16.Rgba,pw,ph).QuantizedBgra();int maxDiff=0;long within1=0,samples=0,notMultiple=0;
   for(var i=0;i<q.Length;i+=4)for(var c=0;c<3;c++){var d=Math.Abs(q[i+c]-p8[i+c]);maxDiff=Math.Max(maxDiff,d);if(d<=1)within1++;samples++;}
   foreach(var v in p16.Rgba)if(v%257!=0)notMultiple++;
   log.Check(p16.Format==PixelFormats.Rgb48&&within1>=samples*.995&&maxDiff<=8,"Draft 16-bit PNG rounds to the 8-bit render (99.5% within 1/255; blends now happen at 16 bits)",new{MaxDifference=maxDiff,Within1=(double)within1/samples});
   log.Check(notMultiple>p16.Rgba.Length*.4,"Draft 16-bit PNG carries real precision beyond 8 bits (most samples are not 8-bit values ×257)",new{Fraction=(double)notMultiple/p16.Rgba.Length});
   var rasterExr=await ReadExr(Path.Combine(exr,"frame-0000.exr"),1280,720);var diffs=new List<double>();double maxLinear=0;var negative=0;
   for(var i=0;i<rasterExr.Rgba.Length;i+=4)
   {
    // Each raster surface is either tonemapped radiance (the ACES curve maps it back) or a linearized display value (sRGB encode
    // maps it back); the background is the latter. Translucent blends and supersampled edges average in linear light instead.
    var m=AcesTonemap.Map(rasterExr.Rgba[i],rasterExr.Rgba[i+1],rasterExr.Rgba[i+2]);maxLinear=Math.Max(maxLinear,Math.Max(rasterExr.Rgba[i],Math.Max(rasterExr.Rgba[i+1],rasterExr.Rgba[i+2])));if(rasterExr.Rgba[i]<0||rasterExr.Rgba[i+1]<0||rasterExr.Rgba[i+2]<0)negative++;
    var e=new[]{rasterExr.Rgba[i],rasterExr.Rgba[i+1],rasterExr.Rgba[i+2]}.Select(v=>{var c=Math.Clamp((double)v,0,1);return c<=.0031308?c*12.92:1.055*Math.Pow(c,1/2.4)-.055;}).ToArray();
    diffs.Add(Math.Min(Math.Max(Math.Abs(m[0]*255-p8[i+2]),Math.Max(Math.Abs(m[1]*255-p8[i+1]),Math.Abs(m[2]*255-p8[i]))),Math.Max(Math.Abs(e[0]*255-p8[i+2]),Math.Max(Math.Abs(e[1]*255-p8[i+1]),Math.Abs(e[2]*255-p8[i])))));
   }
   var median=Percentile(diffs,.5);var p90=Percentile(diffs,.9);
   var over3=diffs.Count(d=>d>3)/(double)diffs.Count;
   log.Check(median<=1&&p90<=3&&negative==0,"Draft EXR is the pre-tonemap buffer: the ACES tonemap (or, for display-referred surfaces and the background, the sRGB encode) of its linear values reproduces the 8-bit render (median ≤1/255, 90th percentile ≤3/255; the rest are translucent blends and edges averaged in linear light)",new{Median=median,P90=p90,P95=Percentile(diffs,.95),P99=Percentile(diffs,.99),FractionOver3=over3,Negative=negative});
   log.Check(maxLinear>1,"Draft EXR holds values above 1.0 (scene-linear HDR, not display values)",new{MaxLinear=maxLinear});
   stats["DraftExr"]=new{Median=median,P90=p90,FractionOver3=over3,MaxLinear=maxLinear};
   // Camera data written with the render matches the shot camera at every frame time.
   var csv=File.ReadAllLines(Path.Combine(png16,"camera.csv"));var camErr=0d;
   for(var i=0;i<times.Length;i++){var c=csv[i+1].Split(',').Select(v=>double.Parse(v,CultureInfo.InvariantCulture)).ToArray();var expected=w.Editor.PathPose(times[i])!;camErr=Math.Max(camErr,new[]{Math.Abs(c[1]-times[i]),Math.Abs(c[3]-expected.X),Math.Abs(c[4]-expected.Y),Math.Abs(c[5]-expected.Z),Math.Abs(c[6]-expected.Yaw),Math.Abs(c[7]-expected.Pitch),Math.Abs(c[9]-expected.Fov)}.Max());}
   log.Check(csv.Length==times.Length+1&&camErr<=1e-3&&File.Exists(Path.Combine(png16,"camera.blender.py"))&&File.Exists(Path.Combine(png16,"camera.aftereffects.jsx")),"Studio camera data: camera.csv (+ Blender/After Effects scripts) beside the frames match the shot camera at each rendered time",new{camErr});
   using(var proof=JsonDocument.Parse(File.ReadAllBytes(Path.Combine(png16,"proof.json"))))log.Check(proof.RootElement.GetProperty("Format").GetString()=="png16"&&proof.RootElement.GetProperty("CameraData").GetProperty("Csv").GetString()=="camera.csv","16-bit sequence proof records its format and camera data");
   using(var proof=JsonDocument.Parse(File.ReadAllBytes(Path.Combine(png8,"proof.json"))))log.Check(!proof.RootElement.TryGetProperty("Format",out _)&&!proof.RootElement.TryGetProperty("CameraData",out _),"8-bit PNG sequence proofs keep their established fields");
   // Deep raster capture is deterministic.
   var frame=w.FrameAtForChecks(462000);var d1=await w.Gpu.CaptureDeepFrameAsync(frame,640,360,FrameDepth.SceneLinear,CancellationToken.None,false);var d2=await w.Gpu.CaptureDeepFrameAsync(frame,640,360,FrameDepth.SceneLinear,CancellationToken.None,false);
   log.Check(d1.Linear!.AsSpan().SequenceEqual(d2.Linear!),"Repeated scene-linear raster captures of one frame are identical");
   // EXR progress thumbnails use the ACES tonemap, so they look like the final frame instead of clipped radiance.
   var plain8=await w.Gpu.CaptureExportFrameAsync(frame,640,360,CancellationToken.None,false,composition:new());var thumb=d1.PreviewBgra();var thumbErr=new List<double>();var clampErr=new List<double>();
   for(var i=0;i<plain8.Length;i+=4){double e=0,c=0;for(var k=0;k<3;k++){e=Math.Max(e,Math.Abs(thumb.Bgra[i+k]-plain8[i+k]));var v=Math.Clamp(d1.Linear![i+2-k],0f,1f);c=Math.Max(c,Math.Abs((v<=.0031308?v*12.92:1.055*Math.Pow(v,1/2.4)-.055)*255-plain8[i+k]));}thumbErr.Add(e);clampErr.Add(c);}
   var thumbMedian=Percentile(thumbErr,.5);var clampMedian=Percentile(clampErr,.5);
   log.Check(thumb.Width==640&&thumbMedian<=2&&thumbMedian<clampMedian,"EXR progress thumbnails show the tonemapped look (median within 2/255 of the 8-bit render; a plain clamp + sRGB encode is further off)",new{TonemapMedian=thumbMedian,TonemapP90=Percentile(thumbErr,.9),ClampMedian=clampMedian});
   // 4K Draft EXR (2×2 SSAA, a 7680×4320 half-float target): the supersampled frame is reduced while it is read back in bands, so the
   // managed allocation stays near the 3840×2160 result instead of the ~1.2 GB a full readback plus a flipped copy needed.
   GC.Collect();GC.WaitForPendingFinalizers();var before=GC.GetTotalAllocatedBytes(true);var clock=Stopwatch.StartNew();
   var uhd=await w.Gpu.CaptureDeepFrameAsync(frame,3840,2160,FrameDepth.SceneLinear,CancellationToken.None,false);var captureMs=clock.Elapsed.TotalMilliseconds;var allocated=GC.GetTotalAllocatedBytes(true)-before;
   clock.Restart();var uhdExr=OpenExr.Encode(uhd.Linear!,3840,2160,[("comments","4K check")]);var encodeMs=clock.Elapsed.TotalMilliseconds;File.WriteAllBytes(Path.Combine(root,"draft-4k.exr"),uhdExr);
   var resultBytes=3840L*2160*4*4;var ssaa=GpuReplayViewport.ExportSupersample;
   log.Check(uhd.Width==3840&&uhd.Height==2160&&uhd.Linear!.All(float.IsFinite)&&allocated<resultBytes+(96L<<20),$"4K Draft EXR frame ({ssaa}×{ssaa} SSAA) captures with {allocated/1048576.0:0} MB of managed allocation (result {resultBytes/1048576} MB)",new{SupersampledTarget=$"{3840*ssaa}×{2160*ssaa}",AllocatedMB=Math.Round(allocated/1048576.0,1),CaptureMs=Math.Round(captureMs),EncodeMs=Math.Round(encodeMs),ExrMB=Math.Round(uhdExr.Length/1048576.0,1),PeakWorkingSetMB=Process.GetCurrentProcess().PeakWorkingSet64>>20});
   stats["Draft4kExr"]=new{AllocatedMB=Math.Round(allocated/1048576.0,1),CaptureMs=Math.Round(captureMs),EncodeMs=Math.Round(encodeMs),ExrMB=Math.Round(uhdExr.Length/1048576.0,1)};
   // A graded 16-bit frame still follows the 8-bit grade (16-bit composition texture vs the 8-bit one).
   w.SetCompositionForChecks(new(){Temperature=.4,Vignette=.35,Contrast=1.15});var g8=await w.Gpu.CaptureExportFrameAsync(frame,640,360,CancellationToken.None,false,composition:RenderSettings.Composition);var g16=await w.Gpu.CaptureDeepFrameAsync(frame,640,360,FrameDepth.Display16,CancellationToken.None,false,composition:RenderSettings.Composition);
   var gq=g16.QuantizedBgra();var gmax=0;long gwithin=0;for(var i=0;i<gq.Length;i+=4)for(var c=0;c<3;c++){var d=Math.Abs(gq[i+c]-g8[i+c]);gmax=Math.Max(gmax,d);if(d<=1)gwithin++;}
   log.Check(gwithin>=gq.Length*3/4*.99&&gmax<=10,"Graded 16-bit raster frames match the graded 8-bit frame (99% within 1/255)",new{Max=gmax,Within1=gwithin/(gq.Length*.75)});w.SetCompositionForChecks(new());
   // Player POV with the first-person weapon and the crosshair: deep frames carry both, like the 8-bit render.
   w.SelectTab(1);await PlayerVisibilityVerification.Settle(w);
   var pov8=await Clip(ExportFormat.Png8,pov:true);var pov16=await Clip(ExportFormat.Png16,pov:true,camera:true);var povExr=await Clip(ExportFormat.Exr,pov:true);
   var (_,_,v8)=ReadPng8(Path.Combine(pov8,"frame-0000.png"));var v16=ReadPng16(Path.Combine(pov16,"frame-0000.png"));var vq=DeepFrame.Display(v16.Rgba,1280,720).QuantizedBgra();long vwithin=0;var vmax=0;
   for(var i=0;i<vq.Length;i+=4)for(var c=0;c<3;c++){var d=Math.Abs(vq[i+c]-v8[i+c]);vmax=Math.Max(vmax,d);if(d<=1)vwithin++;}
   var sprite=CrosshairRaster.Sprite(1280,720,CrosshairStyle.ValorantDefault);var crossMax=0;var crossPixels=0;
   for(var y=0;y<sprite.Height;y++)for(var x=0;x<sprite.Width;x++){if(sprite.Pbgra[(y*sprite.Width+x)*4+3]<128)continue;crossPixels++;var i=((sprite.Y+y)*1280+sprite.X+x)*4;for(var c=0;c<3;c++)crossMax=Math.Max(crossMax,Math.Abs(vq[i+c]-v8[i+c]));}
   var povRows=File.ReadAllLines(Path.Combine(pov16,"camera.csv")).Length-1;
   log.Check(vwithin>=vq.Length*3/4*.995&&crossMax<=1&&crossPixels>4&&povRows==times.Length,"Player POV 16-bit PNG (first-person weapon + crosshair) rounds to the 8-bit POV render (99.5% within 1/255, crosshair pixels within 1/255) and writes the recorded camera",new{Max=vmax,Within1=vwithin/(vq.Length*.75),CrosshairMax=crossMax,CrosshairPixels=crossPixels,CameraRows=povRows});
   var vl=await ReadExr(Path.Combine(povExr,"frame-0000.exr"),1280,720);log.Check(vl.Rgba.Where((v,i)=>i%4!=3).Max()>1&&vl.Rgba.All(float.IsFinite),"Player POV EXR renders finite scene-linear values with HDR range");
   w.SelectTab(0);await PlayerVisibilityVerification.Settle(w);
   // ---- Path traced (Preview quality, one frame)
   RenderSettings.Quality=1;w.Timeline.SetWorkArea(new(462000,462033),true);
   var t8=await Clip(ExportFormat.Png8);var t16=await Clip(ExportFormat.Png16);var tExr=await Clip(ExportFormat.Exr);var tExrA=await Clip(ExportFormat.Exr,transparent:true);var t16A=await Clip(ExportFormat.Png16,transparent:true);var t4444=await Clip(ExportFormat.ProRes4444,transparent:true);
   var (_,_,tp8)=ReadPng8(Path.Combine(t8,"frame-0000.png"));var tp16=ReadPng16(Path.Combine(t16,"frame-0000.png"));var tq=DeepFrame.Display(tp16.Rgba,1280,720).QuantizedBgra();var tmax=0;
   for(var i=0;i<tq.Length;i+=4)for(var c=0;c<3;c++)tmax=Math.Max(tmax,Math.Abs(tq[i+c]-tp8[i+c]));
   log.Check(tmax<=1,"Path-traced 16-bit PNG is the same resolve at 16 bits: it rounds to the 8-bit trace within 1/255",new{Max=tmax});
   var tl=await ReadExr(Path.Combine(tExr,"frame-0000.exr"),1280,720);var ta=await ReadExr(Path.Combine(tExrA,"frame-0000.exr"),1280,720);
   var bg=GpuWorldRenderer.BackgroundLinear;double solidWorst=0,skyWorst=0,skyAdded=0,recomposed=0,maxHdr=0;var solid=0;var sky=0;var partial=0;
   for(var p=0;p<1280*720;p++)
   {
    var i=p*4;var alpha=ta.Rgba[i+3];maxHdr=Math.Max(maxHdr,tl.Rgba[i]);
    for(var c=0;c<3;c++)recomposed=Math.Max(recomposed,Math.Abs(ta.Rgba[i+c]+bg[c]*(1-alpha)-tl.Rgba[i+c])/Math.Max(1,tl.Rgba[i+c]));
    if(alpha>=.999f){var m=AcesTonemap.Map(tl.Rgba[i],tl.Rgba[i+1],tl.Rgba[i+2]);solidWorst=Math.Max(solidWorst,Math.Max(Math.Abs(m[0]*255-tp8[i+2]),Math.Max(Math.Abs(m[1]*255-tp8[i+1]),Math.Abs(m[2]*255-tp8[i]))));solid++;}
    // Sky: the premultiplied colour at alpha 0 is the light added in front of the background (dust, shafts, additive cards); the
    // resolve shows background + aces(background + added) - aces(background).
    else if(alpha<=.001f){var a=AcesTonemap.Map(bg[0]+ta.Rgba[i],bg[1]+ta.Rgba[i+1],bg[2]+ta.Rgba[i+2]);var b0=AcesTonemap.Map(bg[0],bg[1],bg[2]);double[] flat=[191,203,208];for(var c=0;c<3;c++)skyWorst=Math.Max(skyWorst,Math.Abs(flat[c]+(a[c]-b0[c])*255-tp8[i+2-c]));skyAdded=Math.Max(skyAdded,Math.Max(ta.Rgba[i],Math.Max(ta.Rgba[i+1],ta.Rgba[i+2])));sky++;}else partial++;
   }
   log.Check(solidWorst<=1.5&&solid>1280*720/4,"Path-traced EXR is the HDR buffer before tonemap: the ACES tonemap of every geometry pixel reproduces the 8-bit trace within 1.5/255",new{solidWorst,solid});
   log.Check(sky>1280*720/200&&skyWorst<=1.5,"Path-traced transparent EXR: sky pixels have alpha 0 and carry exactly the light added in front of the background (the 8-bit trace's sky is rebuilt from it within 1.5/255)",new{sky,partial,skyWorst,MaxAddedLinear=skyAdded});
   log.Check(recomposed<=2e-3,"Transparent EXR is premultiplied: foreground + background × (1 − alpha) rebuilds the opaque EXR",new{recomposed});
   log.Check(maxHdr>1,"Path-traced EXR holds HDR values above 1.0",new{maxHdr});
   // Straight alpha: opaque pixels are the 8-bit trace at 16 bits; fully transparent pixels keep the trace's sky colour (light added in
   // front of the sky has no coverage, so a straight-alpha composite drops it, as in any straight-alpha renderer output); edge pixels
   // over the flat background are compared as a distribution.
   var t16a=ReadPng16(Path.Combine(t16A,"frame-0000.png"));double straightWorst=0;var edgeErrors=new List<double>();
   for(var i=0;i<t16a.Rgba.Length;i+=4)
   {
    var a=t16a.Rgba[i+3]/65535d;double[] flat=[191/255d,203/255d,208/255d];
    if(a>=.999||a<=.001){for(var c=0;c<3;c++)straightWorst=Math.Max(straightWorst,Math.Abs(t16a.Rgba[i+c]/257d-tp8[i+2-c]));}
    else{var e=0d;for(var c=0;c<3;c++)e=Math.Max(e,Math.Abs((t16a.Rgba[i+c]/65535d*a+flat[c]*(1-a))*255-tp8[i+2-c]));edgeErrors.Add(e);}
   }
   var edgeMedian=Percentile(edgeErrors,.5);
   log.Check(t16a.Format==PixelFormats.Rgba64&&straightWorst<=1.01&&edgeMedian<=2,"Path-traced RGBA 16-bit PNG is straight alpha: opaque and transparent pixels hold the 8-bit trace's colour within 1/255; edges over the flat background have a median error of at most 2/255",new{straightWorst,EdgePixels=edgeErrors.Count,EdgeMedian=edgeMedian,EdgeP90=Percentile(edgeErrors,.9)});
   var pr=ReadPlanes(await DecodeRaw(t4444,"yuva444p12le"),"yuva444p12le",1280,720);var transparentPixels=pr.A!.Count(v=>v<=8);var opaquePixels=pr.A!.Count(v=>v>=4087);
   log.Check(transparentPixels>1280*720/200&&opaquePixels>1280*720/4&&Math.Abs(transparentPixels-sky)<=sky*.05+200,"Path-traced ProRes 4444 alpha is the sky matte (the same pixels as the EXR's alpha 0)",new{transparentPixels,opaquePixels,ExrSky=sky});
   stats["Traced"]=new{tmax,solidWorst,skyWorst,skyAdded,sky,partial,maxHdr,straightWorst,edgeMedian,transparentPixels};
   // Graded traced frames: 16-bit PNG goes through DeepOverlays.Compose (16-bit CPU grade), the 8-bit trace through
   // CompositionProcessor.ApplyBgra. With bloom, vignette, letterbox and a colour grade on, both must agree to 8-bit precision.
   var graded=new CompositionSettings{Bloom=.8,Vignette=1,LetterboxAspect=2.39,ExposureEv=.25,Temperature=.3,Contrast=1.1};w.SetCompositionForChecks(graded);
   var gt8=await Clip(ExportFormat.Png8);var gt16=await Clip(ExportFormat.Png16);w.SetCompositionForChecks(new());
   var (_,_,gp8)=ReadPng8(Path.Combine(gt8,"frame-0000.png"));var gp16=ReadPng16(Path.Combine(gt16,"frame-0000.png"));var gtq=DeepFrame.Display(gp16.Rgba,1280,720).QuantizedBgra();
   int gtMax=0;long gtWithin=0,gtSamples=0,barPixels=0,barWrong=0;double cornerGraded=0,cornerPlain=0;var barRows=(int)Math.Round((720-1280/2.39)/2);
   for(var y=0;y<720;y++)for(var x=0;x<1280;x++)
   {
    var i=(y*1280+x)*4;if(y<barRows-1||y>719-barRows+1){barPixels++;if(gp8[i]+gp8[i+1]+gp8[i+2]!=0||gp16.Rgba[i]+gp16.Rgba[i+1]+gp16.Rgba[i+2]!=0)barWrong++;}
    for(var c=0;c<3;c++){var d=Math.Abs(gtq[i+c]-gp8[i+c]);gtMax=Math.Max(gtMax,d);if(d<=1)gtWithin++;gtSamples++;}
    if(x<64&&y>=barRows+8&&y<barRows+72){cornerGraded+=gp8[i]+gp8[i+1]+gp8[i+2];cornerPlain+=tp8[i]+tp8[i+1]+tp8[i+2];}
   }
   log.Check(gtWithin>=gtSamples*.99&&gtMax<=3&&barPixels>1280*100&&barWrong==0&&cornerGraded<cornerPlain*.8,"Graded path-traced 16-bit PNG (bloom, vignette, 2.39 letterbox, exposure, temperature, contrast) rounds to the graded 8-bit trace (99% within 1/255, max 3/255); letterbox bars are black in both and the vignette darkens the corner",new{Max=gtMax,Within1=(double)gtWithin/gtSamples,BarPixels=barPixels,BarWrong=barWrong,CornerRatio=cornerGraded/Math.Max(1,cornerPlain)});
   stats["TracedGraded"]=new{Max=gtMax,Within1=(double)gtWithin/gtSamples,gt8,gt16};
   // The authored sky is a per-pixel background. The actual Studio PNG16 path must use the same background subtraction as PNG8,
   // including geometry/sky edge samples, rather than the old uniform background embedded in the deep-resolve source replacement.
   try
   {
    w.SetCompositionForChecks(new(){Clouds=true,CloudCoverage=.65,CloudShadows=0});
    var sky8Path=await Clip(ExportFormat.Png8);var sky16Path=await Clip(ExportFormat.Png16);var skyAlphaPath=await Clip(ExportFormat.Png16,transparent:true);
    var (_,_,sky8)=ReadPng8(Path.Combine(sky8Path,"frame-0000.png"));var sky16=ReadPng16(Path.Combine(sky16Path,"frame-0000.png"));var skyAlpha=ReadPng16(Path.Combine(skyAlphaPath,"frame-0000.png"));var skyQuantized=DeepFrame.Display(sky16.Rgba,1280,720).QuantizedBgra();
    var skyColours=new HashSet<int>();int skyPixels=0,skyChanged=0,mixedPixels=0,authoredMax=0,solidPixels=0,solidAlphaMax=0;
    for(var i=0;i<sky8.Length;i+=4)
    {
     var alpha=skyAlpha.Rgba[i+3];if(alpha==0){skyPixels++;skyColours.Add(sky8[i]|sky8[i+1]<<8|sky8[i+2]<<16);if(Math.Abs(sky8[i]-tp8[i])+Math.Abs(sky8[i+1]-tp8[i+1])+Math.Abs(sky8[i+2]-tp8[i+2])>6)skyChanged++;}
     else if(alpha<65535)mixedPixels++;else{solidPixels++;for(var c=0;c<3;c++)solidAlphaMax=Math.Max(solidAlphaMax,Math.Abs((int)Math.Round(skyAlpha.Rgba[i+c]/257d)-sky8[i+2-c]));}
     for(var c=0;c<3;c++)authoredMax=Math.Max(authoredMax,Math.Abs(skyQuantized[i+c]-sky8[i+c]));
    }
    var authored=new{sky8Path,sky16Path,skyAlphaPath,skyPixels,skyChanged,DistinctSkyColours=skyColours.Count,mixedPixels,solidPixels,Max=authoredMax,solidAlphaMax};stats["TracedAuthoredSky"]=authored;
    log.Check(skyPixels>1280*720/200&&skyChanged>1000&&skyColours.Count>32&&mixedPixels>10&&solidPixels>1280*720/4,"Traced authored-sky fixture has a changing per-pixel sky, opaque geometry and mixed geometry/sky edge coverage",authored);
    log.Check(sky16.Format==PixelFormats.Rgb48&&authoredMax<=1,"Actual Studio traced PNG16 preserves the authored per-pixel background and foreground resolve within 1/255 of PNG8",authored);
    log.Check(skyAlpha.Format==PixelFormats.Rgba64&&solidAlphaMax<=1,"Traced authored-sky RGBA16 retains native sky coverage and the same opaque foreground colour within 1/255",authored);
   }
   finally{w.SetCompositionForChecks(new());RenderSettings.TransparentSky=false;}
   // Contact sheets for review: what each delivery holds, side by side (half size).
   byte[] HalfSize(Func<int,(double R,double G,double B)> pixel){var o=new byte[640*360*4];for(var y=0;y<360;y++)for(var x=0;x<640;x++){double r=0,g=0,b=0;foreach(var (dx,dy) in new[]{(0,0),(1,0),(0,1),(1,1)}){var c=pixel((y*2+dy)*1280+x*2+dx);r+=c.R;g+=c.G;b+=c.B;}var i=(y*640+x)*4;o[i]=(byte)Math.Round(Math.Clamp(b/4,0,1)*255);o[i+1]=(byte)Math.Round(Math.Clamp(g/4,0,1)*255);o[i+2]=(byte)Math.Round(Math.Clamp(r/4,0,1)*255);o[i+3]=255;}return o;}
   (double,double,double) From8(byte[] px,int p)=>(px[p*4+2]/255d,px[p*4+1]/255d,px[p*4]/255d);
   (double,double,double) Tonemapped(float[] l,int p,double scale){var m=AcesTonemap.Map(l[p*4]*scale,l[p*4+1]*scale,l[p*4+2]*scale);return(m[0],m[1],m[2]);}
   (double,double,double) Checker(ushort[] rgba,int p){var a=rgba[p*4+3]/65535d;var x=p%1280;var y=p/1280;var k=((x/24+y/24)&1)==0?.85:.6;return(rgba[p*4]/65535d*a+k*(1-a),rgba[p*4+1]/65535d*a+k*(1-a),rgba[p*4+2]/65535d*a+k*(1-a));}
   Sheet(Path.Combine(root,"traced-contact-sheet.png"),[HalfSize(p=>From8(tp8,p)),HalfSize(p=>Tonemapped(tl.Rgba,p,1)),HalfSize(p=>{var a=pr.A![p]/4095d;return(a,a,a);}),HalfSize(p=>Checker(t16a.Rgba,p))]);
   Sheet(Path.Combine(root,"draft-contact-sheet.png"),[HalfSize(p=>From8(p8,p)),HalfSize(p=>Tonemapped(rasterExr.Rgba,p,1)),HalfSize(p=>Tonemapped(rasterExr.Rgba,p,.25)),HalfSize(p=>{var v=p16.Rgba[p*4]/65535d;return(v,p16.Rgba[p*4+1]/65535d,p16.Rgba[p*4+2]/65535d);})]);
   // Stills: the still format applies to the current-frame command.
   RenderSettings.Quality=0;RenderSettings.CameraData=true;foreach(var still in ExportFormats.Stills)
   {
    RenderSettings.StillFormat=still;await w.RenderStillAsync(false).WaitAsync(TimeSpan.FromMinutes(5));var path=w.LastRenderPath;var info=ExportFormats.Of(still);
    log.Check(path is not null&&path.EndsWith(info.Extension,StringComparison.Ordinal)&&File.Exists(path)&&File.Exists(Path.Combine(Path.GetDirectoryName(path)!,Path.GetFileNameWithoutExtension(path)+".camera.csv")),$"Still render writes {info.Label.Replace(" sequence","")} with its camera data",path);
   }
   RenderSettings.CameraData=false;RenderSettings.StillFormat=ExportFormat.Png8;RenderSettings.Format=ExportFormat.H264;RenderSettings.TransparentSky=false;w.SaveProject();
   stats["Outputs"]=new{png8,png16,exr,h264,h265,prores,prores4444,t8,t16,tExr,tExrA,t16A,t4444};
  }
  finally{if(window is { } w){w.StopPlayback();w.AbortOpen();}}
 }
 static async Task DialogChecksAsync(StudioWindow w,string root,Log log)
 {
  // The dialog as the Studio opens it (crosshair option included), at its default size: the screenshots show what users see.
  RenderSettings.Quality=2;var dialog=new RenderDialog(w,"Work area",100,"Selected player",100,allowBoth:true,crosshairOption:true){ShowActivated=false,ShowInTaskbar=false,WindowStartupLocation=WindowStartupLocation.Manual,Left=NativePlacement.Left+40,Top=NativePlacement.Top+40};Exception? failure=null;
  dialog.Loaded+=(s,e)=>dialog.Dispatcher.BeginInvoke(()=>
  {
   try
   {
    T C<T>(string name) where T:FrameworkElement=>Descendants<T>(dialog).Single(c=>c.Name==name);
    var format=C<ComboBox>("RenderFormat");var still=C<ComboBox>("RenderStillFormat");var channels=C<ComboBox>("RenderChannels");var levels=C<ComboBox>("RenderVideoLevels");var detail=C<TextBlock>("RenderFormatDetail");var quality=C<ComboBox>("RenderQuality");
    log.Check(format.Items.Count==7&&still.Items.Count==3&&C<CheckBox>("RenderCameraData").IsVisible,"Render dialog lists the seven clip formats, three still formats and the camera data option");
    // Nothing below the fold at the default size: neither column scrolls and the last rows are inside the window, for still and clip targets.
    var fits=new List<object>();var allFit=true;
    void Fit(string state)
    {
     dialog.UpdateLayout();var a=C<ScrollViewer>("RenderSettingsScroll");var b=C<ScrollViewer>("RenderFileScroll");var client=((FrameworkElement)dialog.Content).ActualHeight;
     double Bottom(FrameworkElement e)=>e.TranslatePoint(new Point(0,e.ActualHeight),(FrameworkElement)dialog.Content).Y;
     var rows=new[]{"RenderOutputFolder","RenderCameraData","RenderSamplingSection","RenderPassesSection"}.Select(n=>(n,C<FrameworkElement>(n))).Select(x=>new{Name=x.n,x.Item2.IsVisible,Bottom=Math.Round(Bottom(x.Item2),1)}).ToArray();
     var ok=a.ScrollableHeight<=0&&b.ScrollableHeight<=0&&rows.All(r=>r.IsVisible&&r.Bottom<=client);allFit&=ok;fits.Add(new{State=state,Ok=ok,Settings=Math.Round(a.ScrollableHeight,1),File=Math.Round(b.ScrollableHeight,1),Client=Math.Round(client,1),Rows=rows});
    }
    Fit("current frame");Png(dialog,Path.Combine(root,"render-dialog-default.png"));C<RadioButton>("RenderTargetShot").IsChecked=true;Fit("shot · H.264");
    log.Check(allFit&&Math.Abs(dialog.ActualHeight-Math.Min(740,dialog.MaxHeight))<1,$"At its default size ({dialog.ActualWidth:0}×{dialog.ActualHeight:0}) Render shows Folder, camera data and the Sampling header without scrolling",fits);
    C<RadioButton>("RenderTargetStill").IsChecked=true;dialog.UpdateLayout();
    C<RadioButton>("RenderTargetShot").IsChecked=true;format.SelectedIndex=(int)ExportFormat.ProRes4444;dialog.UpdateLayout();
    log.Check(channels.IsEnabled&&!levels.IsEnabled&&!still.IsEnabled&&detail.Text.Contains("alpha"),"ProRes 4444 at a path-traced quality offers alpha; levels are fixed (ProRes is always limited); still format is idle for clips",detail.Text);
    channels.SelectedIndex=1;Fit("shot · ProRes 4444 RGBA");Png(dialog,Path.Combine(root,"render-dialog-prores4444.png"));
    format.SelectedIndex=(int)ExportFormat.H265;dialog.UpdateLayout();var levelsOffered=levels.IsEnabled;levels.SelectedIndex=1;dialog.UpdateLayout();log.Check(levelsOffered&&levels.SelectedIndex==1&&!channels.IsEnabled,"H.265 offers video levels (full chosen) and no alpha");
    format.SelectedIndex=(int)ExportFormat.Exr;quality.SelectedIndex=0;dialog.UpdateLayout();var levelsNone=C<ComboBox>("RenderVideoLevelsNone");log.Check(!channels.IsEnabled&&channels.SelectedIndex==0&&detail.Text.Contains("display-referred")&&detail.Text.Contains("not radiance"),"Draft EXR: no alpha (the raster has no coverage) and Channels shows RGB; the note says display-referred surfaces are linearized, not radiance",detail.Text);
    log.Check(!levels.IsVisible&&levelsNone.IsVisible&&!levelsNone.IsEnabled&&(levelsNone.SelectedItem as string)=="None · image format","An image sequence shows Video levels as not applicable (the kept movie choice is not displayed)",levelsNone.SelectedItem);
    quality.SelectedIndex=1;dialog.UpdateLayout();var tracedNote=detail.Text;quality.SelectedIndex=0;dialog.UpdateLayout();log.Check(tracedNote.Contains("radiance")&&!tracedNote.Contains("display-referred"),"A path-traced EXR is described as scene-linear radiance",tracedNote);Fit("shot · EXR draft");Png(dialog,Path.Combine(root,"render-dialog-exr-draft.png"));
    C<RadioButton>("RenderTargetStill").IsChecked=true;still.SelectedIndex=1;dialog.UpdateLayout();var stillDetail=C<TextBlock>("RenderStillDetail");log.Check(still.IsEnabled&&!format.IsEnabled&&stillDetail.Text.Contains("16")&&!levels.IsVisible&&levelsNone.IsVisible,"Current frame uses the still format (16-bit PNG); Video levels reads as not applicable",stillDetail.Text);Fit("current frame · 16-bit PNG");Png(dialog,Path.Combine(root,"render-dialog-still-png16.png"));
    C<RadioButton>("RenderTargetShot").IsChecked=true;format.SelectedIndex=(int)ExportFormat.ProRes422HQ;quality.SelectedIndex=1;C<CheckBox>("RenderCameraData").IsChecked=true;dialog.UpdateLayout();log.Check(!levels.IsEnabled&&levels.SelectedIndex==0&&levels.IsVisible&&!levelsNone.IsVisible,"ProRes 422 HQ shows its fixed limited levels while the full-range H.265 choice is kept");Fit("shot · ProRes 422 HQ + camera data");Png(dialog,Path.Combine(root,"render-dialog-prores422.png"));
    log.Check(allFit,"Every Render dialog state checked here fits its default size without scrolling",fits);
    C<Button>("RenderConfirm").RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
   }
   catch(Exception error){failure=error;dialog.Close();}
  });
  var accepted=dialog.ShowDialog();if(failure is not null)throw failure;
  log.Check(accepted==true&&dialog.Choice==RenderDialog.Target.Shot&&RenderSettings.Format==ExportFormat.ProRes422HQ&&RenderSettings.StillFormat==ExportFormat.Png16&&RenderSettings.CameraData&&RenderSettings.TransparentSky&&RenderSettings.Range==VideoRange.Full&&!RenderSettings.TransparentFor(ExportFormat.ProRes422HQ),"Confirming the dialog stores clip/still formats, levels, alpha preference and camera data (alpha stays off for 422; the kept full-range choice is stored)");
  RenderSettings.Format=ExportFormat.H264;RenderSettings.StillFormat=ExportFormat.Png8;RenderSettings.CameraData=false;RenderSettings.TransparentSky=false;RenderSettings.Range=VideoRange.Limited;RenderSettings.Quality=0;
  // The legacy viewer (NativeStageWindow) writes 8-bit PNG only: its Render window shows that fixed format, not the delivery choices.
  var legacy=new RenderDialog(w,"0.000–2.000 s",2000,"window 5",2000,true,deliveryFormats:false){ShowActivated=false,ShowInTaskbar=false,WindowStartupLocation=WindowStartupLocation.Manual,Left=NativePlacement.Left+40,Top=NativePlacement.Top+40};legacy.Show();
  try
  {
   legacy.UpdateLayout();T L<T>(string name) where T:FrameworkElement=>Descendants<T>(legacy).Single(c=>c.Name==name);var hiddenRows=new[]{"RenderFormat","RenderFormatDetail","RenderStillFormat","RenderStillDetail","RenderChannels","RenderVideoLevels","RenderVideoLevelsNone","RenderCameraData"}.Where(n=>L<FrameworkElement>(n).IsVisible).ToArray();
   L<RadioButton>("RenderTargetShot").IsChecked=true;legacy.UpdateLayout();hiddenRows=[..hiddenRows,..new[]{"RenderFormat","RenderFormatDetail","RenderStillDetail"}.Where(n=>L<FrameworkElement>(n).IsVisible)];
   var fixedFormat=L<TextBlock>("RenderFixedFormat");log.Check(hiddenRows.Length==0&&fixedFormat.IsVisible&&fixedFormat.Text.Contains("8-bit")&&L<TextBox>("RenderOutputFolder").IsVisible,"The legacy viewer's Render window shows its fixed 8-bit PNG format instead of delivery formats it would ignore",new{Visible=hiddenRows,Fixed=fixedFormat.Text});
   Png(legacy,Path.Combine(root,"render-dialog-legacy-viewer.png"));
  }
  finally{legacy.Close();}
  await Task.Yield();
 }
 // 2×2 grid of 640×360 BGRA panels with a 4 px gap.
 static void Sheet(string path,byte[][] panels)
 {
  const int pw=640,ph=360,gap=4;var w=pw*2+gap;var h=ph*2+gap;var o=new byte[w*h*4];for(var i=3;i<o.Length;i+=4)o[i]=255;
  for(var k=0;k<panels.Length;k++){var ox=k%2*(pw+gap);var oy=k/2*(ph+gap);for(var y=0;y<ph;y++)Buffer.BlockCopy(panels[k],y*pw*4,o,((oy+y)*w+ox)*4,pw*4);}
  var image=BitmapSource.Create(w,h,96,96,PixelFormats.Bgra32,null,o,w*4);var e=new PngBitmapEncoder();e.Frames.Add(BitmapFrame.Create(image));NativeStage.WriteAtomicFile(path,e.Save);
 }
 static IEnumerable<T> Descendants<T>(DependencyObject root) where T:DependencyObject
 {if(root is T found)yield return found;for(var i=0;i<VisualTreeHelper.GetChildrenCount(root);i++)foreach(var child in Descendants<T>(VisualTreeHelper.GetChild(root,i)))yield return child;}
 static void Png(Window window,string path){window.UpdateLayout();var image=new RenderTargetBitmap((int)Math.Ceiling(window.ActualWidth),(int)Math.Ceiling(window.ActualHeight),96,96,PixelFormats.Pbgra32);image.Render(window);var encoder=new PngBitmapEncoder();encoder.Frames.Add(BitmapFrame.Create(image));NativeStage.WriteAtomicFile(path,encoder.Save);}
}
