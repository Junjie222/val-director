using System.Diagnostics;
using System.Globalization;
using System.Text.RegularExpressions;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
namespace ValorantMvm;

// Screen media and models live next to the project: <project folder>/screen-media/<sha256>.<ext> and screen-models/<sha256>.glb,
// content-addressed (re-adding the same bytes reuses the copy), copied through a temporary file whose length and hash are checked
// before the move, and hash-checked again whenever they are used. Video frames are decoded by the ffmpeg the app already finds
// (media\ffmpeg.exe or PATH) in short chunks, cached in memory; renders decode exactly the frame asked for, the live viewport decodes
// at a lower resolution in the background and shows the nearest decoded frame meanwhile.
static class ScreenMedia
{
 public const string MediaFolder="screen-media",ModelFolder="screen-models";
 public const long MaxMediaBytes=4L*1024*1024*1024;
 public const int PreviewSide=480,RenderSide=1280;
 // The folder holding the open project (set by the Studio when a project opens or is saved elsewhere; checks set their own).
 static string? projectFolder;
 internal static string? ProjectFolder{get=>Volatile.Read(ref projectFolder);set=>Volatile.Write(ref projectFolder,value is null?null:Path.GetFullPath(value));}
 // Extracted media audio for renders; per user, outside the project.
 static string? cacheFolder;
 internal static string CacheFolder{get=>cacheFolder??Path.Combine(LinkPaths.Local,"VALORANT Movie Maker","screen-cache");set=>cacheFolder=Path.GetFullPath(value);}
 // Raised (on a worker thread) when a background preview decode finished, so the viewport can redraw.
 internal static event Action? FrameDecoded;
 internal static string Kind(string path)=>ScreenSettings.ImageExtensions.Contains(Path.GetExtension(path).ToLowerInvariant())?"image":ScreenSettings.VideoExtensions.Contains(Path.GetExtension(path).ToLowerInvariant())?"video":throw new InvalidDataException("Choose an MP4, MOV, WebM, MKV video or a PNG/JPG image.");
 static bool Linked(string path)=>LinkPaths.HasLink(path);
 // Copies a file into <folder>/<sub>/<sha256><ext>; returns the relative path and hash. Never overwrites, never mutates the original.
 internal static (string Relative,string Sha256) Import(string source,string folder,string sub,string[] extensions)
 {
  source=Path.GetFullPath(source);var ext=Path.GetExtension(source).ToLowerInvariant();if(!extensions.Contains(ext))throw new InvalidDataException("This file type is not supported here.");
  var info=new FileInfo(source);if(!info.Exists)throw new FileNotFoundException("The file was not found.",source);if(info.Length is 0 or >MaxMediaBytes)throw new InvalidDataException("Files up to 4 GiB can be added.");
  var sha=ProjectSession.Hash(source);var target=Path.Combine(Path.GetFullPath(folder),sub);Directory.CreateDirectory(target);if(Linked(target))throw new InvalidDataException("Linked media folders are not supported.");
  var relative=sub+"/"+sha+ext;var final=Path.Combine(target,sha+ext);
  if(File.Exists(final)){if(ProjectSession.Hash(final)==sha)return(relative,sha);throw new InvalidDataException("A different file already sits at "+relative+"; remove it and add the media again.");}
  var temporary=final+"."+Guid.NewGuid().ToString("N")+".tmp";
  try{File.Copy(source,temporary,false);if(new FileInfo(temporary).Length!=info.Length||ProjectSession.Hash(temporary)!=sha)throw new InvalidDataException("The file changed while it was being copied; nothing was added.");File.Move(temporary,final,false);}
  finally{if(File.Exists(temporary))File.Delete(temporary);}
  return(relative,sha);
 }
 internal static (string Relative,string Sha256) ImportMedia(string source,string folder)=>Import(source,folder,MediaFolder,[..ScreenSettings.VideoExtensions,..ScreenSettings.ImageExtensions]);
 internal static (string Relative,string Sha256) ImportModel(string source,string folder)=>Import(source,folder,ModelFolder,[".glb"]);
 // The absolute path of a project-relative media file whose bytes still hash to `sha`; null when it is missing, linked or changed.
 internal static string? Resolve(string? relative,string? sha,string? folder=null)
 {
  folder??=ProjectFolder;if(folder is null||relative is null||sha is null)return null;
  if(Path.IsPathRooted(relative)||relative.Contains("..",StringComparison.Ordinal)||relative.Contains('\\'))return null;
  var path=Path.GetFullPath(Path.Combine(folder,relative.Replace('/',Path.DirectorySeparatorChar)));if(!path.StartsWith(Path.GetFullPath(folder).TrimEnd(Path.DirectorySeparatorChar)+Path.DirectorySeparatorChar,StringComparison.OrdinalIgnoreCase))return null;
  try{if(!File.Exists(path)||Linked(Path.GetDirectoryName(path)!)||LinkPaths.IsLink(path))return null;return CineProjectStore.HashFile(path)==sha?path:null;}catch(IOException){return null;}catch(UnauthorizedAccessException){return null;}
 }
 // Copies the media and models a project uses into another folder (Save project as…); files already there are reused.
 internal static int CarryTo(IEnumerable<SceneObject>? objects,string from,string to)
 {
  var n=0;if(objects is null||string.Equals(Path.GetFullPath(from),Path.GetFullPath(to),StringComparison.OrdinalIgnoreCase))return 0;
  foreach(var s in objects.Select(o=>o.Screen).OfType<ScreenSettings>())
   foreach(var (rel,sha) in new[]{(s.Media,s.MediaSha256),(s.ModelFile,s.ModelSha256)})
    if(rel is not null&&sha is not null&&Resolve(rel,sha,to) is null&&Resolve(rel,sha,from) is { } src){var sub=rel[..rel.IndexOf('/')];Import(src,to,sub,[Path.GetExtension(src).ToLowerInvariant()]);n++;}
  return n;
 }
 internal static string Encoder()=>VideoExport.FindEncoder();

 // ---- video
 internal sealed class Video
 {
  public required string Path {get;init;}public int Width {get;init;}public int Height {get;init;}public int FpsNumerator {get;init;}public int FpsDenominator {get;init;}
  public long Frames {get;init;}public double DurationSeconds {get;init;}public bool HasAudio {get;init;}
  readonly Dictionary<(int Side,long Chunk),byte[][]> chunks=[];readonly LinkedList<(int,long)> order=new();readonly HashSet<(int,long)> pending=[];readonly object gate=new();
  internal int Decodes {get;private set;}
  public (int W,int H) Size(int side){var s=Math.Min(1.0,side/(double)Math.Max(Width,Height));return(Math.Max(2,(int)Math.Round(Width*s/2)*2),Math.Max(2,(int)Math.Round(Height*s/2)*2));}
  int ChunkFrames(int side){var (w,h)=Size(side);return Math.Clamp(24*1024*1024/(w*h*4),4,48);}
  int Keep(int side)=>side<=PreviewSide?6:3;
  // The decoded BGRA frame (top row first) at the size for `side`. wait=false never blocks: it starts a background decode and returns
  // the nearest decoded frame of that size (or null).
  public byte[]? Frame(long index,int side,bool wait)
  {
   index=Math.Clamp(index,0,Math.Max(0,Frames-1));var per=ChunkFrames(side);var chunk=index/per;var key=(side,chunk);
   lock(gate)
   {
    if(chunks.TryGetValue(key,out var hit)){Touch(key);if(!wait&&(index%per)*2>=per&&chunk+1<=(Frames-1)/per)Prefetch((side,chunk+1),per);return hit[Math.Min(hit.Length-1,(int)(index%per))];}
    if(!wait){Prefetch(key,per);return Nearest(side,index,per);}
   }
   var frames=Decode(side,chunk,per);lock(gate){Store(key,frames);return frames[Math.Min(frames.Length-1,(int)(index%per))];}
  }
  void Touch((int,long) key){order.Remove(key);order.AddFirst(key);}
  void Store((int Side,long) key,byte[][] frames){chunks[key]=frames;Touch(key);while(order.Count(k=>k.Item1==key.Side)>Keep(key.Side)){var last=order.Last(k=>k.Item1==key.Side);order.Remove(last);chunks.Remove(last);}}
  byte[]? Nearest(int side,long index,int per)
  {
   byte[]? best=null;long distance=long.MaxValue;foreach(var (k,frames) in chunks){if(k.Side!=side)continue;for(var i=0;i<frames.Length;i++){var d=Math.Abs(k.Chunk*per+i-index);if(d<distance){distance=d;best=frames[i];}}}return best;
  }
  void Prefetch((int Side,long Chunk) key,int per)
  {
   if(chunks.ContainsKey(key)||!pending.Add(key))return;
   Task.Run(()=>{try{var f=Decode(key.Side,key.Chunk,per);lock(gate)Store(key,f);}catch(Exception e)when(e is IOException or InvalidDataException or System.ComponentModel.Win32Exception){}finally{lock(gate)pending.Remove(key);}FrameDecoded?.Invoke();});
  }
  // One ffmpeg run: seek to half a frame before the chunk's first frame (accurate input seek drops everything before it), then the
  // chunk's frames in decode order at a fixed size. Constant-frame-rate media maps frame n to n x the frame duration exactly.
  byte[][] Decode(int side,long chunk,int per)
  {
   var (w,h)=Size(side);var first=chunk*per;var count=(int)Math.Min(per,Frames-first);if(count<=0)throw new InvalidDataException("Frame is past the end of the media.");
   var seek=first==0?0m:(first-.5m)*FpsDenominator/FpsNumerator;
   var info=new ProcessStartInfo(Encoder()){UseShellExecute=false,CreateNoWindow=true,RedirectStandardOutput=true,RedirectStandardError=true};
   foreach(var a in new[]{"-hide_banner","-loglevel","error","-nostdin","-ss",seek.ToString("0.######",CultureInfo.InvariantCulture),"-i",Path,"-map","0:v:0","-frames:v",count.ToString(CultureInfo.InvariantCulture),"-fps_mode","passthrough","-vf",$"scale={w}:{h}:flags=bicubic","-pix_fmt","bgra","-f","rawvideo","pipe:1"})info.ArgumentList.Add(a);
   using var p=Process.Start(info)??throw new IOException("Could not start ffmpeg.");try{p.PriorityClass=ProcessPriorityClass.BelowNormal;}catch(InvalidOperationException){}
   var errors=p.StandardError.ReadToEndAsync();var size=w*h*4;var list=new List<byte[]>();var stream=p.StandardOutput.BaseStream;
   while(list.Count<count){var f=new byte[size];var read=0;while(read<size){var n=stream.Read(f,read,size-read);if(n==0)break;read+=n;}if(read<size)break;list.Add(f);}
   stream.CopyTo(Stream.Null);p.WaitForExit();lock(gate)Decodes++;
   if(list.Count==0)throw new InvalidDataException("ffmpeg returned no frames: "+errors.Result.Trim());
   for(var i=0;i<list.Count;i++){var f=list[i];for(var k=3;k<f.Length;k+=4)f[k]=255;}
   return [..list];
  }
 }
 readonly record struct ProbeKey(string Path,long LastWriteUtcTicks,string FfmpegPath);
 sealed class ProbeKeyComparer : IEqualityComparer<ProbeKey>
 {
  public static readonly ProbeKeyComparer Instance=new();
  public bool Equals(ProbeKey x,ProbeKey y)=>x.LastWriteUtcTicks==y.LastWriteUtcTicks&&StringComparer.OrdinalIgnoreCase.Equals(x.Path,y.Path)&&StringComparer.OrdinalIgnoreCase.Equals(x.FfmpegPath,y.FfmpegPath);
  public int GetHashCode(ProbeKey obj)=>HashCode.Combine(StringComparer.OrdinalIgnoreCase.GetHashCode(obj.Path),obj.LastWriteUtcTicks,StringComparer.OrdinalIgnoreCase.GetHashCode(obj.FfmpegPath));
 }
 internal enum ProbeStatus{Ready,Pending,Failed}
 static readonly TimeSpan ProbeTimeout=TimeSpan.FromSeconds(10);
 static readonly object probeGate=new();
 static readonly Dictionary<ProbeKey,Video> videos=new(ProbeKeyComparer.Instance);
 static readonly Dictionary<ProbeKey,(string Kind,string Message)> probeFailures=new(ProbeKeyComparer.Instance);
 static readonly HashSet<ProbeKey> probePending=new(ProbeKeyComparer.Instance);
 static readonly Dictionary<ProbeKey,List<Action>> probeCallbacks=new(ProbeKeyComparer.Instance);
 static ProbeKey ProbeKeyOf(string path)
 {
  string full;try{full=Path.GetFullPath(path);}catch(Exception e)when(e is ArgumentException or NotSupportedException or PathTooLongException){full=path;}
  long mtime=0;try{if(File.Exists(full))mtime=File.GetLastWriteTimeUtc(full).Ticks;}catch(IOException){}catch(UnauthorizedAccessException){}
  return new(full,mtime,VideoExport.TryFindEncoder()??"");
 }
 static Exception RebuildProbeFailure((string Kind,string Message) fail)=>fail.Kind switch{"data"=>new InvalidDataException(fail.Message),"missing"=>new FileNotFoundException(fail.Message),_=>new IOException(fail.Message)};
 static void CacheProbeFailure(ProbeKey key,Exception error)
 {
  var kind=error is InvalidDataException?"data":error is FileNotFoundException?"missing":"io";
  lock(probeGate){if(probeFailures.Count>=256)probeFailures.Clear();probeFailures[key]=(kind,error.Message);}
 }
 static void TryKill(Process p){try{if(!p.HasExited)p.Kill(entireProcessTree:true);}catch(InvalidOperationException){}catch(System.ComponentModel.Win32Exception){}}
 static async Task<string> ReadBoundedAsync(StreamReader reader,int maxChars,CancellationToken ct)
 {
  var sb=new System.Text.StringBuilder();var buf=new char[4096];int n;
  while((n=await reader.ReadAsync(buf.AsMemory(),ct).ConfigureAwait(false))>0)
  {
   if(maxChars<=0)continue;
   if(sb.Length+n<=maxChars)sb.Append(buf,0,n);
   else
   {
    var headLen=Math.Min(sb.Length,maxChars/2);var tailBudget=maxChars-headLen;
    var tail=sb.ToString(headLen,sb.Length-headLen)+new string(buf,0,n);
    sb.Length=headLen;sb.Append(tail.Length>tailBudget?tail[^tailBudget..]:tail);
   }
  }
  return sb.ToString();
 }
 // Non-blocking probe lookup for UI refresh loops: returns cached metadata/error immediately, or starts one deduplicated background probe.
 internal static ProbeStatus TryProbeNonBlocking(string path,out Video? video,out string? error,Action? onComplete=null)
 {
  var key=ProbeKeyOf(path);
  lock(probeGate)
  {
   if(videos.TryGetValue(key,out video)){error=null;return ProbeStatus.Ready;}
   if(probeFailures.TryGetValue(key,out var fail)){video=null;error=fail.Message;return ProbeStatus.Failed;}
   if(onComplete is not null){if(!probeCallbacks.TryGetValue(key,out var list))probeCallbacks[key]=list=[];list.Add(onComplete);}
   if(probePending.Add(key))
   {
    Task.Run(()=>
    {
     try{Probe(path);}
     catch(Exception e)when(e is IOException or InvalidDataException or System.ComponentModel.Win32Exception or UnauthorizedAccessException){}
     finally
     {
      List<Action>? callbacks=null;
      lock(probeGate){probePending.Remove(key);if(probeCallbacks.Remove(key,out var list))callbacks=list;}
      if(callbacks is not null)foreach(var cb in callbacks)cb();
      FrameDecoded?.Invoke();
     }
    });
   }
  }
  video=null;error=null;return ProbeStatus.Pending;
 }
 // ffmpeg reports the first video stream's size and rate and whether there is audio; a stream copy to null counts the video frames.
 internal static Video Probe(string path)
 {
  var key=ProbeKeyOf(path);
  lock(probeGate)
  {
   if(videos.TryGetValue(key,out var hit))return hit;
   if(probeFailures.TryGetValue(key,out var fail))throw RebuildProbeFailure(fail);
  }
  try
  {
   if(string.IsNullOrEmpty(key.FfmpegPath))throw new FileNotFoundException("This needs ffmpeg. Open Setup on the start screen and choose Locate ffmpeg.");
   if(!File.Exists(path))throw new FileNotFoundException("The media file was not found.",path);
   var info=new ProcessStartInfo(key.FfmpegPath){UseShellExecute=false,CreateNoWindow=true,RedirectStandardError=true,RedirectStandardOutput=true};foreach(var a in new[]{"-hide_banner","-nostdin","-i",path,"-map","0:v:0","-c","copy","-f","null","-"})info.ArgumentList.Add(a);
   using var p=Process.Start(info)??throw new IOException("Could not start ffmpeg.");
   using var cts=new CancellationTokenSource(ProbeTimeout);
   string text;
   try
   {
    var errTask=ReadBoundedAsync(p.StandardError,512*1024,cts.Token);
    var outTask=ReadBoundedAsync(p.StandardOutput,0,cts.Token);
    var exitTask=p.WaitForExitAsync(cts.Token);
    Task.WhenAll(errTask,outTask,exitTask).GetAwaiter().GetResult();
    text=errTask.Result;
   }
   catch(OperationCanceledException)
   {
    TryKill(p);
    throw new IOException("ffmpeg timed out while reading the video.");
   }
   var video=text.Split('\n').FirstOrDefault(l=>l.Contains("Stream #",StringComparison.Ordinal)&&l.Contains(": Video:",StringComparison.Ordinal))??throw new InvalidDataException("The file has no video stream.");
   var size=Regex.Match(video,@"[ ,](\d{2,5})x(\d{2,5})[ ,\]]");var rate=Regex.Match(video,@"([\d.]+) fps");if(!rate.Success)rate=Regex.Match(video,@"([\d.]+) tbr");var dur=Regex.Match(text,@"Duration: (\d+):(\d\d):(\d\d(?:\.\d+)?)");
   if(!size.Success||!rate.Success)throw new InvalidDataException("ffmpeg could not read the video's size or rate.");
   int w=int.Parse(size.Groups[1].Value,CultureInfo.InvariantCulture),h=int.Parse(size.Groups[2].Value,CultureInfo.InvariantCulture);
   if(Regex.Match(text,@"rotation of (-?[\d.]+)") is {Success:true} rot&&Math.Abs(Math.Abs(double.Parse(rot.Groups[1].Value,CultureInfo.InvariantCulture))-90)<1)(w,h)=(h,w);
   var (num,den)=Rate(double.Parse(rate.Groups[1].Value,CultureInfo.InvariantCulture));
   var seconds=dur.Success?int.Parse(dur.Groups[1].Value,CultureInfo.InvariantCulture)*3600+int.Parse(dur.Groups[2].Value,CultureInfo.InvariantCulture)*60+double.Parse(dur.Groups[3].Value,CultureInfo.InvariantCulture):0;
   // The video stream's own frame count (a stream copy counts its packets); the container duration also covers longer audio.
   var counted=Regex.Matches(text,@"frame=\s*(\d+)");var frames=counted.Count>0?long.Parse(counted[^1].Groups[1].Value,CultureInfo.InvariantCulture):0;if(frames<=0)frames=Math.Max(1,(long)Math.Round(seconds*num/den));
   var result=new Video{Path=path,Width=w,Height=h,FpsNumerator=num,FpsDenominator=den,Frames=frames,DurationSeconds=frames*(double)den/num,HasAudio=text.Contains(": Audio:",StringComparison.Ordinal)};
   if(w is <2 or >16384||h is <2 or >16384||num<=0)throw new InvalidDataException("Unsupported video size or rate.");
   lock(probeGate){probeFailures.Remove(key);videos[key]=result;}
   return result;
  }
  catch(Exception e)when(e is IOException or InvalidDataException or System.ComponentModel.Win32Exception or UnauthorizedAccessException)
  {
   CacheProbeFailure(key,e);
   throw;
  }
 }
 // NTSC rates come back rounded; everything else as an exact thousandth.
 internal static (int Num,int Den) Rate(double fps)
 {
  foreach(var n in new[]{24,30,48,60,120})if(Math.Abs(fps-n*1000/1001.0)<.006)return(n*1000,1001);
  if(Math.Abs(fps-Math.Round(fps))<.001)return((int)Math.Round(fps),1);var k=(int)Math.Round(fps*1000);var g=(int)Gcd(k,1000);return(k/g,1000/g);
  static long Gcd(long a,long b){while(b!=0)(a,b)=(b,a%b);return a;}
 }

 // ---- images
 static readonly Dictionary<(string,int),(byte[] Px,int W,int H)> images=[];
 internal static (byte[] Px,int W,int H) Image(string path,int side)
 {
  lock(images)if(images.TryGetValue((path,side),out var hit))return hit;
  BitmapSource b;using(var s=File.OpenRead(path)){var d=BitmapDecoder.Create(s,BitmapCreateOptions.PreservePixelFormat|BitmapCreateOptions.IgnoreColorProfile,BitmapCacheOption.OnLoad);b=d.Frames[0];}
  if(b.PixelWidth*(long)b.PixelHeight>64_000_000)throw new InvalidDataException("Images up to 64 megapixels are supported.");
  var scale=Math.Min(1.0,side/(double)Math.Max(b.PixelWidth,b.PixelHeight));if(scale<1)b=new TransformedBitmap(b,new ScaleTransform(scale,scale));
  if(b.Format!=PixelFormats.Bgra32)b=new FormatConvertedBitmap(b,PixelFormats.Bgra32,null,0);
  var px=new byte[b.PixelWidth*b.PixelHeight*4];b.CopyPixels(px,b.PixelWidth*4,0);var result=(px,b.PixelWidth,b.PixelHeight);lock(images){if(images.Count>16)images.Clear();images[(path,side)]=result;}return result;
 }

 // ---- placeholder cards: "NO MEDIA" (nothing chosen) and "MEDIA MISSING" (file gone or changed), colour bars with a caption.
 static readonly Dictionary<bool,(byte[],int,int)> cards=[];
 internal static (byte[] Px,int W,int H) Placeholder(bool missing)
 {
  lock(cards)if(cards.TryGetValue(missing,out var hit))return hit;const int w=640,h=480;var px=new byte[w*h*4];
  Color[] bars=[Color.FromRgb(192,192,192),Color.FromRgb(192,192,0),Color.FromRgb(0,192,192),Color.FromRgb(0,192,0),Color.FromRgb(192,0,192),Color.FromRgb(192,0,0),Color.FromRgb(0,0,192)];
  for(var y=0;y<h;y++)for(var x=0;x<w;x++){var c=y<h*2/3?bars[x*7/w]:(x/40+y/40)%2==0?Color.FromRgb(24,24,24):Color.FromRgb(40,40,40);var i=(y*w+x)*4;px[i]=c.B;px[i+1]=c.G;px[i+2]=c.R;px[i+3]=255;}
  // The caption needs WPF text (any STA thread); a worker thread gets the bars alone.
  if(Thread.CurrentThread.GetApartmentState()==ApartmentState.STA)
  {
   var visual=new DrawingVisual();using(var dc=visual.RenderOpen())
   {
    dc.DrawImage(BitmapSource.Create(w,h,96,96,PixelFormats.Bgra32,null,px,w*4),new Rect(0,0,w,h));dc.DrawRectangle(new SolidColorBrush(Color.FromArgb(220,10,10,10)),null,new Rect(70,190,500,100));
    var text=new FormattedText(missing?"MEDIA MISSING":"NO MEDIA",CultureInfo.InvariantCulture,FlowDirection.LeftToRight,new Typeface(new FontFamily("Segoe UI"),FontStyles.Normal,FontWeights.Bold,FontStretches.Normal),56,missing?new SolidColorBrush(Color.FromRgb(255,96,80)):Brushes.White,1.0);
    dc.DrawText(text,new Point((w-text.Width)/2,240-text.Height/2));
   }
   var target=new RenderTargetBitmap(w,h,96,96,PixelFormats.Pbgra32);target.Render(visual);target.CopyPixels(px,w*4,0);
  }
  var card=(px,w,h);lock(cards)cards[missing]=card;return card;
 }

 // ---- audio: the media's sound as 48 kHz stereo float WAV in the cache folder, keyed by the media hash.
 internal static string? AudioWave(string path,string sha)
 {
  var video=Probe(path);if(!video.HasAudio)return null;Directory.CreateDirectory(CacheFolder);var wave=System.IO.Path.Combine(CacheFolder,sha+".audio.wav");if(File.Exists(wave))return wave;
  var temporary=wave+"."+Guid.NewGuid().ToString("N")+".partial.wav";
  var info=new ProcessStartInfo(Encoder()){UseShellExecute=false,CreateNoWindow=true,RedirectStandardError=true};foreach(var a in new[]{"-hide_banner","-loglevel","error","-nostdin","-n","-i",path,"-map","0:a:0","-vn","-ac","2","-ar","48000","-c:a","pcm_f32le","-f","wav",temporary})info.ArgumentList.Add(a);
  using var p=Process.Start(info)??throw new IOException("Could not start ffmpeg.");var errors=p.StandardError.ReadToEnd();p.WaitForExit();
  try{if(p.ExitCode!=0||!File.Exists(temporary))throw new IOException("ffmpeg could not extract the media's sound: "+errors.Trim());File.Move(temporary,wave,false);}finally{if(File.Exists(temporary))File.Delete(temporary);}
  return wave;
 }
}
