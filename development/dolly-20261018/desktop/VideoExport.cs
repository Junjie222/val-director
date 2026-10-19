using System.Diagnostics;
using System.Globalization;
using System.Text;

namespace ValorantMvm;

// A rational clock avoids silently turning 30000/1001 into 30 fps during video encoding.
readonly record struct VideoFrameRate
{
 public int Numerator {get;}
 public int Denominator {get;}
 public double Value=>Numerator/(double)Denominator;
 public string FfmpegValue=>$"{Numerator}/{Denominator}";
 VideoFrameRate(int numerator,int denominator){Numerator=numerator;Denominator=denominator;}
 public static VideoFrameRate Parse(string text)=>TryParse(text,out var value)?value:throw new InvalidDataException("Frame rate must be 1–240 fps, for example 24, 29.97 or 30000/1001.");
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
   if(!decimal.TryParse(text,NumberStyles.AllowDecimalPoint,CultureInfo.InvariantCulture,out var number)||number<1||number>240)return false;
   // Six decimal places is more precise than the millisecond replay source clock; reject extra precision rather than round it.
   var scaled=number*1_000_000m;if(decimal.Truncate(scaled)!=scaled)return false;n=(long)scaled;d=1_000_000;
  }
  if(n<=0||d<=0||n/(double)d is <1 or >240)return false;
  var gcd=Gcd(n,d);n/=gcd;d/=gcd;if(n>int.MaxValue||d>int.MaxValue)return false;
  value=new((int)n,(int)d);return true;
 }
 static long Gcd(long a,long b){while(b!=0){var t=b;b=a%b;a=t;}return a;}
 internal void Validate(){if(Numerator<=0||Denominator<=0||Value is <1 or >240)throw new InvalidDataException("Frame rate must be 1–240 fps.");}
 public override string ToString()=>Denominator==1?Numerator.ToString(CultureInfo.InvariantCulture):FfmpegValue;
 // Work-area end is exclusive: a 1 second, 24 fps work area produces 24 frames and a 1 second movie.
 public long[] FrameTimes(long startMs,long endMs)
 {
  Validate();if(startMs<0||endMs<=startMs)throw new InvalidDataException("The render work area must have an end after its start.");
  var countDecimal=decimal.Ceiling((endMs-(decimal)startMs)*Numerator/(1000m*Denominator));
  if(countDecimal>int.MaxValue)throw new InvalidDataException("The render work area contains too many frames.");
  var count=(int)countDecimal;var frames=new long[count];
  for(var i=0;i<count;i++)frames[i]=startMs+(long)decimal.Floor(i*1000m*Denominator/Numerator);
  return frames;
 }
}

sealed record VideoExportResult(string OutputPath,long Frames,VideoFrameRate Fps,int Width,int Height,bool AudioIncluded)
{
 public double DurationSeconds=>Frames/Fps.Value;
}

// Streams tightly packed BGRA into the bundled encoder. A completed movie is published atomically only after the muxer exits.
sealed class VideoExport : IAsyncDisposable
{
 readonly Process process;readonly string temporaryPath,outputPath;readonly int width,height,frameBytes;readonly VideoFrameRate fps;readonly string? audioPath;readonly CancellationToken jobToken;
 volatile Process? muxProcess;string? muxTemporaryPath;
 readonly StringBuilder errors=new();readonly Task readErrors;readonly CancellationTokenRegistration cancellation;long frames;int writing;bool completed,disposed;
 VideoExport(Process process,string temporaryPath,string outputPath,int width,int height,VideoFrameRate fps,string? audioPath,CancellationToken ct)
 {
  this.process=process;this.temporaryPath=temporaryPath;this.outputPath=outputPath;this.width=width;this.height=height;frameBytes=checked(width*height*4);this.fps=fps;this.audioPath=audioPath;jobToken=ct;
  readErrors=ReadErrorsAsync(process,errors);cancellation=ct.Register(AbortProcess);
 }
 public long FramesWritten=>frames;
 public string OutputPath=>outputPath;
 public static string FindEncoder()
 {
  var bundled=Path.Combine(AppContext.BaseDirectory,"media","ffmpeg.exe");if(File.Exists(bundled))return bundled;
  foreach(var folder in (Environment.GetEnvironmentVariable("PATH")??"").Split(Path.PathSeparator,StringSplitOptions.RemoveEmptyEntries))
  {
   try{var file=Path.Combine(folder.Trim().Trim('"'),"ffmpeg.exe");if(File.Exists(file))return Path.GetFullPath(file);}catch(ArgumentException){}catch(NotSupportedException){}
  }
  throw new FileNotFoundException("The MP4 encoder is missing. Restore media/ffmpeg.exe from the VALORANT Movie Maker package.");
 }
 public static Task<VideoExport> StartAsync(string path,int width,int height,VideoFrameRate fps,string? audioPath=null,CancellationToken ct=default)
 {
  ct.ThrowIfCancellationRequested();fps.Validate();
  if(width<=0||height<=0||(width&1)!=0||(height&1)!=0)throw new InvalidDataException("MP4 dimensions must be positive even numbers for H.264 playback.");
  _=checked(width*height*4);var output=Path.GetFullPath(path);
  if(!string.Equals(Path.GetExtension(output),".mp4",StringComparison.OrdinalIgnoreCase))throw new InvalidDataException("The movie output must have an .mp4 extension.");
  if(File.Exists(output))throw new IOException("A movie already exists at the selected output path.");
  if(audioPath is not null){audioPath=Path.GetFullPath(audioPath);if(!File.Exists(audioPath))throw new FileNotFoundException("The mixed game audio WAV was not found.",audioPath);}
  var executable=FindEncoder();Directory.CreateDirectory(Path.GetDirectoryName(output)!);
  var temporary=Path.Combine(Path.GetDirectoryName(output)!,"."+Path.GetFileNameWithoutExtension(output)+"-"+Guid.NewGuid().ToString("N")+".encoding.mp4");
  var info=new ProcessStartInfo(executable){UseShellExecute=false,CreateNoWindow=true,RedirectStandardInput=true,RedirectStandardError=true,RedirectStandardOutput=false};
  void Add(params string[] args){foreach(var arg in args)info.ArgumentList.Add(arg);}
  Add("-hide_banner","-loglevel","error","-nostats","-n","-f","rawvideo","-pixel_format","bgra","-video_size",$"{width}x{height}","-framerate",fps.FfmpegValue,"-i","pipe:0");
  Add("-map","0:v:0","-c:v","libx264","-preset","veryfast","-crf","18","-pix_fmt","yuv420p","-threads","2","-fps_mode","passthrough","-movflags","+faststart");
  // Audio must wait until the final frame count is known. With a slow stdin producer, -shortest can buffer almost a second of apad
  // beyond a three-frame movie before noticing video EOF. A separate stream-copy mux has an explicit frame-derived duration.
  Add("-an");
  Add(temporary);
  var p=new Process{StartInfo=info};
  try{if(!p.Start())throw new IOException("Could not start the MP4 encoder.");return Task.FromResult(new VideoExport(p,temporary,output,width,height,fps,audioPath,ct));}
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
 void AbortProcess(){Kill(process);if(muxProcess is { } mux)Kill(mux);}
 void CheckCancellation(CancellationToken ct){jobToken.ThrowIfCancellationRequested();ct.ThrowIfCancellationRequested();}
 public async Task WriteFrameAsync(byte[] bgra,CancellationToken ct=default)
 {
  ObjectDisposedException.ThrowIf(disposed,this);if(completed)throw new InvalidOperationException("The movie has already been completed.");ArgumentNullException.ThrowIfNull(bgra);
  if(bgra.Length!=frameBytes)throw new InvalidDataException($"A movie frame must contain exactly {frameBytes} tightly packed BGRA bytes.");
  if(Interlocked.CompareExchange(ref writing,1,0)!=0)throw new InvalidOperationException("Wait for the previous movie frame to finish before writing another.");
  try
  {
   CheckCancellation(ct);if(process.HasExited){await readErrors.ConfigureAwait(false);CheckCancellation(ct);throw Failed("The MP4 encoder stopped before all frames were written.");}
   await process.StandardInput.BaseStream.WriteAsync(bgra,ct).ConfigureAwait(false);frames++;
  }
  catch(OperationCanceledException){AbortProcess();throw;}
  catch(IOException error){AbortProcess();await process.WaitForExitAsync(CancellationToken.None).ConfigureAwait(false);await readErrors.ConfigureAwait(false);CheckCancellation(ct);throw Failed("Could not send the rendered frame to the MP4 encoder.",error);}
  finally{Interlocked.Exchange(ref writing,0);}
 }
 public async Task<VideoExportResult> CompleteAsync(CancellationToken ct=default)
 {
  ObjectDisposedException.ThrowIf(disposed,this);if(completed)throw new InvalidOperationException("The movie has already been completed.");if(Volatile.Read(ref writing)!=0)throw new InvalidOperationException("The final movie frame is still being written.");
  if(frames==0)throw new InvalidDataException("The movie contains no rendered frames.");
  try
  {
   CheckCancellation(ct);process.StandardInput.Close();await process.WaitForExitAsync(ct).ConfigureAwait(false);await readErrors.ConfigureAwait(false);CheckCancellation(ct);
   if(process.ExitCode!=0)throw Failed($"The MP4 encoder exited with code {process.ExitCode}.");
   if(!File.Exists(temporaryPath)||new FileInfo(temporaryPath).Length==0)throw Failed("The MP4 encoder did not produce a playable movie.");
   var ready=audioPath is null?temporaryPath:await MuxAudioAsync(ct).ConfigureAwait(false);CheckCancellation(ct);
   if(audioPath is not null)File.Delete(temporaryPath);File.Move(ready,outputPath,overwrite:false);completed=true;return new(outputPath,frames,fps,width,height,audioPath is not null);
  }
  catch(OperationCanceledException){AbortProcess();throw;}
 }
 async Task<string> MuxAudioAsync(CancellationToken ct)
 {
  var exactDuration=frames*(decimal)fps.Denominator/fps.Numerator;var audioSamples=decimal.Round(exactDuration*48000,0,MidpointRounding.AwayFromZero);
  muxTemporaryPath=Path.Combine(Path.GetDirectoryName(outputPath)!,"."+Path.GetFileNameWithoutExtension(outputPath)+"-"+Guid.NewGuid().ToString("N")+".muxing.mp4");
  var info=new ProcessStartInfo(FindEncoder()){UseShellExecute=false,CreateNoWindow=true,RedirectStandardError=true};void Add(params string[] args){foreach(var arg in args)info.ArgumentList.Add(arg);}
  Add("-hide_banner","-loglevel","error","-nostats","-n","-i",temporaryPath,"-i",audioPath!,"-map","0:v:0","-map","1:a:0","-c:v","copy","-c:a","aac","-b:a","192k","-ar","48000","-ac","2","-af",$"aresample=48000,apad=whole_len={audioSamples.ToString(CultureInfo.InvariantCulture)},atrim=end_sample={audioSamples.ToString(CultureInfo.InvariantCulture)}","-t",exactDuration.ToString("0.################",CultureInfo.InvariantCulture),"-movflags","+faststart",muxTemporaryPath);
  using var mux=new Process{StartInfo=info};var log=new StringBuilder();Task? read=null;var started=false;muxProcess=mux;
  using var stop=ct.Register(AbortProcess);
  try
  {
   CheckCancellation(ct);if(!mux.Start())throw new IOException("Could not start the MP4 audio muxer.");started=true;read=ReadErrorsAsync(mux,log);
   CheckCancellation(ct);await mux.WaitForExitAsync(ct).ConfigureAwait(false);await read.ConfigureAwait(false);CheckCancellation(ct);
   if(mux.ExitCode!=0){string detail;lock(log)detail=log.ToString().Trim();throw new IOException($"The MP4 audio muxer exited with code {mux.ExitCode}."+(detail.Length==0?"":Environment.NewLine+detail));}
   if(!File.Exists(muxTemporaryPath)||new FileInfo(muxTemporaryPath).Length==0)throw new IOException("The MP4 audio muxer did not produce a movie.");return muxTemporaryPath;
  }
  finally
  {
   if(started){Kill(mux);await mux.WaitForExitAsync(CancellationToken.None).ConfigureAwait(false);if(read is not null)await read.ConfigureAwait(false);}muxProcess=null;
  }
 }
 public async ValueTask DisposeAsync()
 {
  if(disposed)return;disposed=true;cancellation.Dispose();
  if(!completed)AbortProcess();
  try{process.StandardInput.Close();}catch(InvalidOperationException){}catch(IOException){}
  try{await process.WaitForExitAsync(CancellationToken.None).ConfigureAwait(false);await readErrors.ConfigureAwait(false);}finally{process.Dispose();if(!completed&&File.Exists(temporaryPath))File.Delete(temporaryPath);if(muxTemporaryPath is not null&&File.Exists(muxTemporaryPath))File.Delete(muxTemporaryPath);}
 }
}
