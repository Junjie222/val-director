using System.Diagnostics;
using System.Globalization;
using System.Text;

namespace ValorantMvm;

// A rational clock avoids silently turning 30000/1001 into 30 fps during video encoding.
readonly record struct VideoFrameRate
{
 // Frame times land on the millisecond replay clock, so 1000 fps is the highest rate where every frame is a distinct moment.
 internal const int MaxFps=1000;
 public int Numerator {get;}
 public int Denominator {get;}
 public double Value=>Numerator/(double)Denominator;
 public string FfmpegValue=>$"{Numerator}/{Denominator}";
 VideoFrameRate(int numerator,int denominator){Numerator=numerator;Denominator=denominator;}
 public static VideoFrameRate Parse(string text)=>TryParse(text,out var value)?value:throw new InvalidDataException("Frame rate must be 1–1000 fps, for example 24, 29.97 or 30000/1001.");
 public static VideoFrameRate FromDouble(double value)=>Parse(value.ToString("0.######",CultureInfo.InvariantCulture));
 public static bool TryParse(string? text,out VideoFrameRate value)
 {
  value=default;if(string.IsNullOrWhiteSpace(text))return false;text=text.Trim();long n,d;
  var slash=text.IndexOf('/');
  if(slash>=0)
  {
   if(text.LastIndexOf('/')!=slash||!long.TryParse(text[..slash].Trim(),NumberStyles.None,CultureInfo.InvariantCulture,out n)||!long.TryParse(text[(slash+1)..].Trim(),NumberStyles.None,CultureInfo.InvariantCulture,out d))return false;
  }
  else
  {
   if(!decimal.TryParse(text,NumberStyles.AllowDecimalPoint,CultureInfo.InvariantCulture,out var number)||number<1||number>MaxFps)return false;
   // Six decimal places is more precise than the millisecond replay source clock; reject extra precision rather than round it.
   var scaled=number*1_000_000m;if(decimal.Truncate(scaled)!=scaled)return false;n=(long)scaled;d=1_000_000;
  }
  if(n<=0||d<=0||n/(double)d is <1 or >MaxFps)return false;
  var gcd=Gcd(n,d);n/=gcd;d/=gcd;if(n>int.MaxValue||d>int.MaxValue)return false;
  value=new((int)n,(int)d);return true;
 }
 static long Gcd(long a,long b){while(b!=0){var t=b;b=a%b;a=t;}return a;}
 internal void Validate(){if(Numerator<=0||Denominator<=0||Value is <1 or >MaxFps)throw new InvalidDataException("Frame rate must be 1–1000 fps.");}
 public override string ToString()=>Denominator==1?Numerator.ToString(CultureInfo.InvariantCulture):FfmpegValue;
 // Work-area end is exclusive: a 1 second, 24 fps work area produces 24 frames and a 1 second movie.
 // speed below 1 is slow motion: frames sit closer together on the replay clock, so the movie runs longer than its work area.
 public long[] FrameTimes(long startMs,long endMs,double speed=1)
 {
  Validate();if(startMs<0||endMs<=startMs)throw new InvalidDataException("The render work area must have an end after its start.");
  if(!ReplaySpeed.Valid(speed))throw new InvalidDataException(ReplaySpeed.Range);var step=(decimal)speed;var countDecimal=decimal.Ceiling((endMs-(decimal)startMs)*Numerator/(1000m*Denominator*step));
  if(countDecimal>int.MaxValue)throw new InvalidDataException("The render work area contains too many frames.");
  var count=(int)countDecimal;var frames=new long[count];
  for(var i=0;i<count;i++)frames[i]=startMs+(long)decimal.Floor(i*1000m*Denominator*step/Numerator);
  return frames;
 }
 // Exact sub-millisecond frame timestamps matching FrameTimes length, for smooth motion blur and high-FPS resampling.
 public double[] ExactFrameTimes(long startMs,long endMs,double speed=1)
 {
  Validate();if(startMs<0||endMs<=startMs)throw new InvalidDataException("The render work area must have an end after its start.");
  if(!ReplaySpeed.Valid(speed))throw new InvalidDataException(ReplaySpeed.Range);var step=(decimal)speed;var countDecimal=decimal.Ceiling((endMs-(decimal)startMs)*Numerator/(1000m*Denominator*step));
  if(countDecimal>int.MaxValue)throw new InvalidDataException("The render work area contains too many frames.");
  var count=(int)countDecimal;var frames=new double[count];
  for(var i=0;i<count;i++)frames[i]=startMs+(double)(i*1000m*Denominator*step/Numerator);
  return frames;
 }
}

// Speed of the replay against real time, for playback and slow-motion renders. Typed as 0.1 or 0.1x.
static class ReplaySpeed
{
 internal const double Min=.01,Max=4;internal const string Range="Speed must be 0.01x to 4x.";
 internal static bool Valid(double speed)=>double.IsFinite(speed)&&speed is >=Min and <=Max;
 internal static bool TryParse(string? text,out double speed){speed=0;text=text?.Trim().TrimEnd('x','X').TrimEnd();return double.TryParse(text,NumberStyles.AllowDecimalPoint,CultureInfo.InvariantCulture,out speed)&&Valid(speed);}
 internal static string Number(double speed)=>speed.ToString("0.###",CultureInfo.InvariantCulture);
 internal static string Display(double speed)=>Number(speed)+"x";
}

sealed record VideoExportResult(string OutputPath,long Frames,VideoFrameRate Fps,int Width,int Height,bool AudioIncluded,ExportFormat Format=ExportFormat.H264,VideoRange Range=VideoRange.Limited)
{
 public double DurationSeconds=>Frames/Fps.Value;
}

// Movie codec choice. Every movie converts RGB to Y'CbCr with the Rec.709 matrix and carries Rec.709 primaries/transfer/matrix and
// range tags (limited by default; full only for H.264/H.265). ProRes is always limited range. Deep movies take 16-bit RGBA input.
// MVM_MOVIE_LEGACY=1 restores the H.264 movie of earlier builds byte for byte: plain libx264 yuv420p through ffmpeg's default swscale
// conversion (BT.601 matrix, limited range) with no colour tags, and the established work-area proof. Other codecs are new and unaffected.
sealed record VideoEncoding(ExportFormat Format=ExportFormat.H264,VideoRange Range=VideoRange.Limited)
{
 internal static bool LegacyH264 {get;set;}=Environment.GetEnvironmentVariable("MVM_MOVIE_LEGACY")=="1";
 public bool Legacy {get;init;}=Format==ExportFormat.H264&&LegacyH264;
 public ExportFormats.Info Info=>ExportFormats.Of(Format);
 public bool Deep=>Info.Depth==FrameDepth.Display16;
 public bool ProRes=>Format is ExportFormat.ProRes422HQ or ExportFormat.ProRes4444;
 public VideoRange EffectiveRange=>ProRes||Legacy?VideoRange.Limited:Range;
 public string PixelFormat=>Format switch{ExportFormat.H264=>"yuv420p",ExportFormat.H265=>"yuv420p10le",ExportFormat.ProRes422HQ=>"yuv422p10le",ExportFormat.ProRes4444=>"yuva444p10le",_=>throw new InvalidDataException("Not a movie format.")};
 public void Validate(){if(!Info.Movie)throw new InvalidDataException("Choose a movie format for a movie export.");if(!Enum.IsDefined(Range))throw new InvalidDataException("Unknown video range.");if(Legacy&&Format!=ExportFormat.H264)throw new InvalidDataException("The legacy movie path is H.264 only.");}
 internal IEnumerable<string> CodecArguments()
 {
  if(Legacy){foreach(var a in new[]{"-c:v","libx264","-preset","veryfast","-crf","18","-pix_fmt","yuv420p","-threads","2"})yield return a;yield break;}
  var range=EffectiveRange==VideoRange.Full?"full":"limited";
  // zimg performs the RGB→Y'CbCr conversion (Rec.709 matrix, rounding, no dither): swscale's 16-bit→10-bit path measured a 0.35% gain
  // error on colour bars. Transfer and primaries are declared identical on both sides, so code values pass through unconverted.
  // format= keeps ffmpeg from inserting its own converter; setparams stamps the frames, which current ffmpeg uses for the stream tags.
  yield return "-vf";yield return $"zscale=matrixin=gbr:rangein=full:primariesin=709:transferin=709:matrix=709:primaries=709:transfer=709:range={range},format={PixelFormat},setparams=range={(EffectiveRange==VideoRange.Full?"pc":"tv")}:color_primaries=bt709:color_trc=bt709:colorspace=bt709";
  var x265Threads=Math.Clamp(Environment.ProcessorCount/2,2,8);
  foreach(var a in Format switch
  {
   ExportFormat.H264=>new[]{"-c:v","libx264","-preset","veryfast","-crf","18","-threads","0"},
   ExportFormat.H265=>["-c:v","libx265","-preset","fast","-crf","18","-profile:v","main10","-tag:v","hvc1","-x265-params",$"log-level=error:frame-threads={x265Threads}"],
   ExportFormat.ProRes422HQ=>["-c:v","prores_ks","-profile:v","3","-vendor","apl0"],
   _=>["-c:v","prores_ks","-profile:v","4","-alpha_bits","16","-vendor","apl0"]
  })yield return a;
  foreach(var a in new[]{"-pix_fmt",PixelFormat,"-color_range",EffectiveRange==VideoRange.Full?"pc":"tv","-colorspace","bt709","-color_primaries","bt709","-color_trc","bt709"})yield return a;
 }
}

// Streams tightly packed BGRA (or 16-bit RGBA for deep codecs) into the bundled encoder. A completed movie is published atomically
// only after the muxer exits.
sealed class VideoExport : IAsyncDisposable
{
 readonly Process process=null!;readonly SystemMovie? system;readonly string temporaryPath,outputPath;readonly int width,height,frameBytes;readonly VideoFrameRate fps;readonly string? audioPath;readonly CancellationToken jobToken;readonly VideoEncoding encoding;
 volatile Process? muxProcess;string? muxTemporaryPath;
 readonly StringBuilder errors=new();readonly Task readErrors=Task.CompletedTask;readonly CancellationTokenRegistration cancellation;long frames;int writing;bool completed,disposed;byte[]? deepWriteBuffer;
 VideoExport(Process process,string temporaryPath,string outputPath,int width,int height,VideoFrameRate fps,string? audioPath,VideoEncoding encoding,CancellationToken ct)
 {
  this.process=process;this.temporaryPath=temporaryPath;this.outputPath=outputPath;this.width=width;this.height=height;this.encoding=encoding;frameBytes=checked(width*height*(encoding.Deep?8:4));this.fps=fps;this.audioPath=audioPath;jobToken=ct;
  readErrors=ReadErrorsAsync(process,errors);cancellation=ct.Register(AbortProcess);
 }
 // Without ffmpeg: Windows' own H.264 encoder writes picture and sound in one pass.
 VideoExport(SystemMovie system,string temporaryPath,string outputPath,int width,int height,VideoFrameRate fps,string? audioPath,VideoEncoding encoding,CancellationToken ct)
 {this.system=system;this.temporaryPath=temporaryPath;this.outputPath=outputPath;this.width=width;this.height=height;this.encoding=encoding;frameBytes=checked(width*height*4);this.fps=fps;this.audioPath=audioPath;jobToken=ct;}
 // Which encoder a movie of this format would use now: ffmpeg when there is one, else Windows for H.264. Null when nothing can write it.
 internal static string? EncoderFor(ExportFormat format)=>TryFindEncoder() is not null?"ffmpeg":format==ExportFormat.H264&&SystemMovie.Available?"Windows":null;
 // A slow-motion movie gets its real-time audio slowed with it (pitch falls, like tape), so sound stays on its frames.
 internal double AudioSpeed {get;set;}=1;
 public long FramesWritten=>frames;
 public string OutputPath=>outputPath;
 public VideoEncoding Encoding=>encoding;
 static readonly object encoderCacheGate=new();
 static bool encoderCacheKnown;
 static string? encoderCachePath;
 internal static void InvalidateEncoderCache(){lock(encoderCacheGate){encoderCacheKnown=false;encoderCachePath=null;}}
 // media\ffmpeg.exe beside the app, else the one chosen in Setup, else the first ffmpeg.exe on PATH; null when there is none.
 // Result is cached across UI updates; MVM_FFMPEG_OFF is always checked live so runtime overrides take effect immediately.
 internal static string? TryFindEncoder()
 {
  if(Environment.GetEnvironmentVariable("MVM_FFMPEG_OFF")=="1")return null;
  lock(encoderCacheGate){if(encoderCacheKnown)return encoderCachePath;}
  var found=TryFindEncoder(AppContext.BaseDirectory,Environment.GetEnvironmentVariable("PATH"),new PhotographicSettings().LoadFfmpeg());
  lock(encoderCacheGate){encoderCachePath=found;encoderCacheKnown=true;return found;}
 }
 internal static string? TryFindEncoder(string baseDirectory,string? path,string? chosen=null)
 {
  var bundled=Path.Combine(baseDirectory,"media","ffmpeg.exe");if(File.Exists(bundled))return bundled;if(chosen is not null&&Path.IsPathFullyQualified(chosen)&&File.Exists(chosen))return chosen;
  foreach(var folder in (path??"").Split(Path.PathSeparator,StringSplitOptions.RemoveEmptyEntries))
  {
   try{var file=Path.Combine(folder.Trim().Trim('"'),"ffmpeg.exe");if(File.Exists(file))return Path.GetFullPath(file);}catch(ArgumentException){}catch(NotSupportedException){}
  }
  return null;
 }
 public static string FindEncoder()=>TryFindEncoder()??throw new FileNotFoundException("This needs ffmpeg. Open Setup on the start screen and choose Locate ffmpeg.");
 public static Task<VideoExport> StartAsync(string path,int width,int height,VideoFrameRate fps,string? audioPath=null,CancellationToken ct=default)=>StartAsync(path,width,height,fps,new VideoEncoding(),audioPath,ct);
 public static Task<VideoExport> StartAsync(string path,int width,int height,VideoFrameRate fps,VideoEncoding encoding,string? audioPath=null,CancellationToken ct=default)
 {
  ct.ThrowIfCancellationRequested();fps.Validate();ArgumentNullException.ThrowIfNull(encoding);encoding.Validate();var extension=encoding.Info.Extension;
  if(width<=0||height<=0||(width&1)!=0||(height&1)!=0)throw new InvalidDataException("Movie dimensions must be positive even numbers for chroma-subsampled playback.");
  _=checked(width*height*8);var output=Path.GetFullPath(path);
  if(!string.Equals(Path.GetExtension(output),extension,StringComparison.OrdinalIgnoreCase))throw new InvalidDataException($"The movie output must have an {extension} extension.");
  if(File.Exists(output))throw new IOException("A movie already exists at the selected output path.");
  if(audioPath is not null){audioPath=Path.GetFullPath(audioPath);if(!File.Exists(audioPath))throw new FileNotFoundException("The mixed game audio WAV was not found.",audioPath);}
  var executable=encoding.Format==ExportFormat.H264&&!encoding.Legacy&&TryFindEncoder() is null&&SystemMovie.Available?null:FindEncoder();Directory.CreateDirectory(Path.GetDirectoryName(output)!);
  var temporary=Path.Combine(Path.GetDirectoryName(output)!,"."+Path.GetFileNameWithoutExtension(output)+"-"+Guid.NewGuid().ToString("N")+".encoding"+extension);
  if(executable is null)return Task.Run(()=>new VideoExport(new SystemMovie(temporary,width,height,fps,encoding.EffectiveRange==VideoRange.Full,audioPath),temporary,output,width,height,fps,audioPath,encoding,ct),ct);
  var info=new ProcessStartInfo(executable){UseShellExecute=false,CreateNoWindow=true,RedirectStandardInput=true,RedirectStandardError=true,RedirectStandardOutput=false};
  void Add(params string[] args){foreach(var arg in args)info.ArgumentList.Add(arg);}
  Add("-hide_banner","-loglevel","error","-nostats","-n","-f","rawvideo","-pixel_format",encoding.Deep?"rgba64le":"bgra","-video_size",$"{width}x{height}","-framerate",fps.FfmpegValue,"-i","pipe:0");
  Add("-map","0:v:0");Add([..encoding.CodecArguments()]);Add("-fps_mode","passthrough","-movflags",encoding.ProRes?"+faststart+write_colr":"+faststart");
  // Audio must wait until the final frame count is known. With a slow stdin producer, -shortest can buffer almost a second of apad
  // beyond a three-frame movie before noticing video EOF. A separate stream-copy mux has an explicit frame-derived duration.
  Add("-an");
  Add(temporary);
  var p=new Process{StartInfo=info};
  try{if(!p.Start())throw new IOException("Could not start the movie encoder.");return Task.FromResult(new VideoExport(p,temporary,output,width,height,fps,audioPath,encoding,ct));}
  catch{p.Dispose();throw;}
 }
 static async Task ReadErrorsAsync(Process target,StringBuilder sink)
 {
  var buffer=new char[2048];int count;
  while((count=await target.StandardError.ReadAsync(buffer).ConfigureAwait(false))>0)lock(sink){sink.Append(buffer,0,count);if(sink.Length>32768)sink.Remove(0,sink.Length-32768);}
 }
 string EncoderError(){lock(errors)return errors.ToString().Trim();}
 IOException Failed(string prefix,Exception? inner=null){var detail=EncoderError();return new IOException(prefix+(detail.Length==0?"":Environment.NewLine+detail),inner);}
 static void Kill(Process target){try{if(!target.HasExited)target.Kill(entireProcessTree:true);}catch(InvalidOperationException){}catch(System.ComponentModel.Win32Exception){}}
 void AbortProcess(){if(system is not null)return;Kill(process);if(muxProcess is { } mux)Kill(mux);}
 void CheckCancellation(CancellationToken ct){jobToken.ThrowIfCancellationRequested();ct.ThrowIfCancellationRequested();}
 // 16-bit RGBA (deep codecs): little-endian samples, the rawvideo rgba64le layout.
 public Task WriteFrameAsync(ushort[] rgba16,CancellationToken ct=default)
 {
  ArgumentNullException.ThrowIfNull(rgba16);if(!encoding.Deep)throw new InvalidDataException("This movie takes 8-bit BGRA frames.");if(!BitConverter.IsLittleEndian)throw new PlatformNotSupportedException();
  return WriteRawAsync(null,ct,rgba16);
 }
 public Task WriteFrameAsync(byte[] bgra,CancellationToken ct=default)
 {
  ArgumentNullException.ThrowIfNull(bgra);if(encoding.Deep)throw new InvalidDataException("This movie takes 16-bit RGBA frames.");return WriteRawAsync(bgra,ct);
 }
 async Task WriteRawAsync(byte[]? bgra,CancellationToken ct,ushort[]? rgba16=null)
 {
  ObjectDisposedException.ThrowIf(disposed,this);if(completed)throw new InvalidOperationException("The movie has already been completed.");
  if((bgra?.LongLength??rgba16!.LongLength*2)!=frameBytes)throw new InvalidDataException($"A movie frame must contain exactly {frameBytes} tightly packed {(encoding.Deep?"RGBA64":"BGRA")} bytes.");
  if(Interlocked.CompareExchange(ref writing,1,0)!=0)throw new InvalidOperationException("Wait for the previous movie frame to finish before writing another.");
  try
  {
   CheckCancellation(ct);if(system is not null){await Task.Run(()=>{system.AudioSpeed=AudioSpeed;system.Write(bgra!);},CancellationToken.None).ConfigureAwait(false);frames++;return;}
   if(process.HasExited){await readErrors.ConfigureAwait(false);CheckCancellation(ct);throw Failed("The movie encoder stopped before all frames were written.");}
   if(bgra is not null)await process.StandardInput.BaseStream.WriteAsync(bgra,ct).ConfigureAwait(false);
   else
   {
    // Deep frames are already retained as ushorts. A second full-frame byte
    // array costs another 63.3 MiB at 4K; reuse a bounded transport buffer.
    var buffer=deepWriteBuffer??=new byte[Math.Min(frameBytes,64*1024)];
    for(var offset=0;offset<frameBytes;offset+=buffer.Length)
    {
     CheckCancellation(ct);var count=Math.Min(buffer.Length,frameBytes-offset);Buffer.BlockCopy(rgba16!,offset,buffer,0,count);
     await process.StandardInput.BaseStream.WriteAsync(buffer.AsMemory(0,count),ct).ConfigureAwait(false);
    }
   }
   frames++;
  }
  catch(OperationCanceledException){AbortProcess();throw;}
  catch(IOException error)when(system is null){AbortProcess();await process.WaitForExitAsync(CancellationToken.None).ConfigureAwait(false);await readErrors.ConfigureAwait(false);CheckCancellation(ct);throw Failed("Could not send the rendered frame to the movie encoder.",error);}
  finally{Interlocked.Exchange(ref writing,0);}
 }
 public async Task<VideoExportResult> CompleteAsync(CancellationToken ct=default)
 {
  ObjectDisposedException.ThrowIf(disposed,this);if(completed)throw new InvalidOperationException("The movie has already been completed.");if(Volatile.Read(ref writing)!=0)throw new InvalidOperationException("The final movie frame is still being written.");
  if(frames==0)throw new InvalidDataException("The movie contains no rendered frames.");
  try
  {
   CheckCancellation(ct);if(system is not null){await Task.Run(system.Finish,CancellationToken.None).ConfigureAwait(false);CheckCancellation(ct);system.Dispose();File.Move(temporaryPath,outputPath,overwrite:false);completed=true;return new(outputPath,frames,fps,width,height,audioPath is not null,encoding.Format,encoding.EffectiveRange);}
   process.StandardInput.Close();await process.WaitForExitAsync(ct).ConfigureAwait(false);await readErrors.ConfigureAwait(false);CheckCancellation(ct);
   if(process.ExitCode!=0)throw Failed($"The movie encoder exited with code {process.ExitCode}.");
   if(!File.Exists(temporaryPath)||new FileInfo(temporaryPath).Length==0)throw Failed("The movie encoder did not produce a playable movie.");
   var ready=audioPath is null?temporaryPath:await MuxAudioAsync(ct).ConfigureAwait(false);CheckCancellation(ct);
   if(audioPath is not null)File.Delete(temporaryPath);File.Move(ready,outputPath,overwrite:false);completed=true;return new(outputPath,frames,fps,width,height,audioPath is not null,encoding.Format,encoding.EffectiveRange);
  }
  catch(OperationCanceledException){AbortProcess();throw;}
 }
 async Task<string> MuxAudioAsync(CancellationToken ct)
 {
  var exactDuration=frames*(decimal)fps.Denominator/fps.Numerator;var audioSamples=ReplayAudioSampleClock.ForVideoFrames(frames,fps.Numerator,fps.Denominator);
  muxTemporaryPath=Path.Combine(Path.GetDirectoryName(outputPath)!,"."+Path.GetFileNameWithoutExtension(outputPath)+"-"+Guid.NewGuid().ToString("N")+".muxing"+encoding.Info.Extension);
  var info=new ProcessStartInfo(FindEncoder()){UseShellExecute=false,CreateNoWindow=true,RedirectStandardError=true};void Add(params string[] args){foreach(var arg in args)info.ArgumentList.Add(arg);}
  Add("-hide_banner","-loglevel","error","-nostats","-n","-i",temporaryPath,"-i",audioPath!,"-map","0:v:0","-map","1:a:0","-c:v","copy");if(encoding.ProRes)Add("-c:a","pcm_s16le");else Add("-c:a","aac","-b:a","192k");Add("-ar","48000","-ac","2","-af",$"aresample=48000,{(AudioSpeed==1?"":$"asetrate={Math.Round(48000*AudioSpeed).ToString(CultureInfo.InvariantCulture)},aresample=48000,")}apad=whole_len={audioSamples.ToString(CultureInfo.InvariantCulture)},atrim=end_sample={audioSamples.ToString(CultureInfo.InvariantCulture)}","-t",exactDuration.ToString("0.################",CultureInfo.InvariantCulture),"-movflags",encoding.ProRes?"+faststart+write_colr":"+faststart",muxTemporaryPath);
  using var mux=new Process{StartInfo=info};var log=new StringBuilder();Task? read=null;var started=false;muxProcess=mux;
  using var stop=ct.Register(AbortProcess);
  try
  {
   CheckCancellation(ct);if(!mux.Start())throw new IOException("Could not start the movie audio muxer.");started=true;read=ReadErrorsAsync(mux,log);
   CheckCancellation(ct);await mux.WaitForExitAsync(ct).ConfigureAwait(false);await read.ConfigureAwait(false);CheckCancellation(ct);
   if(mux.ExitCode!=0){string detail;lock(log)detail=log.ToString().Trim();throw new IOException($"The movie audio muxer exited with code {mux.ExitCode}."+(detail.Length==0?"":Environment.NewLine+detail));}
   if(!File.Exists(muxTemporaryPath)||new FileInfo(muxTemporaryPath).Length==0)throw new IOException("The movie audio muxer did not produce a movie.");return muxTemporaryPath;
  }
  finally
  {
   if(started){Kill(mux);await mux.WaitForExitAsync(CancellationToken.None).ConfigureAwait(false);if(read is not null)await read.ConfigureAwait(false);}muxProcess=null;
  }
 }
 public async ValueTask DisposeAsync()
 {
  if(disposed)return;disposed=true;if(system is not null){await Task.Run(system.Dispose).ConfigureAwait(false);if(!completed&&File.Exists(temporaryPath))File.Delete(temporaryPath);return;}
  cancellation.Dispose();
  if(!completed)AbortProcess();
  try{process.StandardInput.Close();}catch(InvalidOperationException){}catch(IOException){}
  try{await process.WaitForExitAsync(CancellationToken.None).ConfigureAwait(false);await readErrors.ConfigureAwait(false);}finally{process.Dispose();if(!completed&&File.Exists(temporaryPath))File.Delete(temporaryPath);if(muxTemporaryPath is not null&&File.Exists(muxTemporaryPath))File.Delete(muxTemporaryPath);}
 }
}
