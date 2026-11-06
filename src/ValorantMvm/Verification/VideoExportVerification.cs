using System.Diagnostics;
using System.Security.Cryptography;
using System.Text.Json;

namespace ValorantMvm;

// CPU/encoder verification: real MP4 encode, metadata, seeking, cancellation and failure paths. No scene/GPU allocation.
static class VideoExportVerification
{
 internal static async Task<bool> RunAsync(string outputFolder)
 {
  var root=Path.GetFullPath(outputFolder);if(Directory.Exists(root))throw new IOException("Use a new video verification folder.");Directory.CreateDirectory(root);
  var checks=new List<object>();var passed=true;
  void Check(string name,bool ok,object? detail=null){checks.Add(new{Name=name,Passed=ok,Detail=detail});passed&=ok;}
  static async Task<bool> Throws<T>(Func<Task> action) where T:Exception{try{await action();return false;}catch(T){return true;}}
  var fps=VideoFrameRate.Parse("30000/1001");
  Check("rational_and_decimal_fps",fps.Numerator==30000&&fps.Denominator==1001&&VideoFrameRate.Parse("29.97").FfmpegValue=="2997/100"&&VideoFrameRate.Parse("240").Value==240&&VideoFrameRate.Parse("300").Value==300&&VideoFrameRate.Parse("1000").Value==1000&&VideoFrameRate.Parse("1").Value==1);
  Check("invalid_fps_rejected",new[]{"0","1001","0/1","24/0","1/2","1/0/2","NaN","24fps","29.9700001","-24",""}.All(s=>!VideoFrameRate.TryParse(s,out _))&&!VideoFrameRate.TryParse(null,out _));
  var times=VideoFrameRate.Parse("24").FrameTimes(1000,2000);var rational=fps.FrameTimes(0,1001);
  Check("exclusive_work_area_clock",times.Length==24&&times[0]==1000&&times[^1]==1958&&rational.Length==30&&rational[0]==0&&rational[^1]==967&&VideoFrameRate.Parse("60").FrameTimes(0,17).SequenceEqual(new long[]{0,16}));
  Check("invalid_frame_areas_rejected",await Throws<InvalidDataException>(()=>Task.FromResult(fps.FrameTimes(5,5)))&&await Throws<InvalidDataException>(()=>Task.FromResult(fps.FrameTimes(-1,1000))));
  Check("odd_dimension_rejected",await Throws<InvalidDataException>(()=>VideoExport.StartAsync(Path.Combine(root,"odd.mp4"),63,48,fps))&&!File.Exists(Path.Combine(root,"odd.mp4")));
  var mp4=Path.Combine(root,"rational-motion.mp4");VideoExportResult movie;
  await using(var writer=await VideoExport.StartAsync(mp4,64,48,fps))
  {
   Check("incomplete_movie_is_private",!File.Exists(mp4));
   Check("wrong_frame_length_rejected",await Throws<InvalidDataException>(()=>writer.WriteFrameAsync(new byte[16])));
   for(var i=0;i<30;i++)await writer.WriteFrameAsync(Frame(i));
   movie=await writer.CompleteAsync();Check("completion_only_after_mux",File.Exists(mp4)&&movie.Frames==30&&Math.Abs(movie.DurationSeconds-1.001)<1e-9&&writer.FramesWritten==30);
   Check("completed_writer_rejects_frames",await Throws<InvalidOperationException>(()=>writer.WriteFrameAsync(Frame(0))));
  }
  var probe=Path.Combine(Path.GetDirectoryName(VideoExport.FindEncoder())!,"ffprobe.exe");
  var metadata=await Capture(probe,["-v","error","-show_streams","-show_format","-of","json",mp4]);File.WriteAllBytes(Path.Combine(root,"rational-motion.ffprobe.json"),metadata);
  using(var doc=JsonDocument.Parse(metadata))
  {
   var stream=doc.RootElement.GetProperty("streams")[0];Check("mp4_h264_yuv420p_rational_metadata",stream.GetProperty("codec_name").GetString()=="h264"&&stream.GetProperty("pix_fmt").GetString()=="yuv420p"&&stream.GetProperty("width").GetInt32()==64&&stream.GetProperty("height").GetInt32()==48&&stream.GetProperty("r_frame_rate").GetString()=="30000/1001"&&stream.GetProperty("nb_frames").GetString()=="30");
   Check("mp4_duration",Math.Abs(double.Parse(doc.RootElement.GetProperty("format").GetProperty("duration").GetString()!,System.Globalization.CultureInfo.InvariantCulture)-1.001)<.002);
  }
  var sought=await Capture(VideoExport.FindEncoder(),["-v","error","-ss","0.7","-i",mp4,"-frames:v","1","-f","rawvideo","-pix_fmt","bgra","pipe:1"]);
  File.WriteAllBytes(Path.Combine(root,"seek-700ms.bgra"),sought);Check("movie_seek_decodes_frame",sought.Length==64*48*4&&sought.Where((_,i)=>i%4==2).Average(v=>(double)v)>90);
  var wav=Path.Combine(root,"audio-input.wav");WriteWave(wav);var av=Path.Combine(root,"with-audio.mp4");
  await using(var writer=await VideoExport.StartAsync(av,64,48,VideoFrameRate.Parse("24"),wav))
  {
   for(var i=0;i<12;i++)await writer.WriteFrameAsync(Frame(i));var result=await writer.CompleteAsync();Check("audio_mux_complete",result.AudioIncluded&&result.Frames==12&&Math.Abs(result.DurationSeconds-.5)<1e-9);
  }
  var avmeta=await Capture(probe,["-v","error","-show_streams","-show_format","-of","json",av]);File.WriteAllBytes(Path.Combine(root,"with-audio.ffprobe.json"),avmeta);
  using(var doc=JsonDocument.Parse(avmeta)){var streams=doc.RootElement.GetProperty("streams").EnumerateArray().ToArray();Check("aac_audio_track_muxed",streams.Length==2&&streams.Any(s=>s.GetProperty("codec_type").GetString()=="audio"&&s.GetProperty("codec_name").GetString()=="aac"));}
  async Task VerifyAudioDuration(string file,double seconds,string name)
  {
   var encoded=await Capture(probe,["-v","error","-show_streams","-show_format","-of","json",file]);File.WriteAllBytes(Path.Combine(root,name+".ffprobe.json"),encoded);
   using var doc=JsonDocument.Parse(encoded);var audio=doc.RootElement.GetProperty("streams").EnumerateArray().Single(s=>s.GetProperty("codec_type").GetString()=="audio");
   double Number(JsonElement value)=>double.Parse(value.GetString()!,System.Globalization.CultureInfo.InvariantCulture);
   var streamDuration=Number(audio.GetProperty("duration"));var containerDuration=Number(doc.RootElement.GetProperty("format").GetProperty("duration"));
   var decoded=await Capture(VideoExport.FindEncoder(),["-v","error","-i",file,"-map","0:a:0","-f","s16le","-acodec","pcm_s16le","-ar","48000","-ac","2","pipe:1"]);var decodedSeconds=decoded.Length/(48000d*2*2);
   Check(name+"_stream_and_container_duration",Math.Abs(streamDuration-seconds)<=1/48000d+.001&&Math.Abs(containerDuration-seconds)<=.0011,new{Expected=seconds,Audio=streamDuration,Container=containerDuration});
   Check(name+"_decoded_audio_within_one_aac_frame",decodedSeconds>=seconds-1/48000d&&decodedSeconds<=seconds+1024/48000d+1/48000d,new{Expected=seconds,Decoded=decodedSeconds,DecodedBytes=decoded.Length});
  }
  await VerifyAudioDuration(av,.5,"half_second");
  // Reproduces a slow renderer: the original stdin/audio -shortest path produced ~0.98 s AAC for just 0.1001 s video.
  var shortMovie=Path.Combine(root,"slow-three-frames.mp4");await using(var writer=await VideoExport.StartAsync(shortMovie,64,48,fps,wav))
  {
   for(var i=0;i<3;i++){await writer.WriteFrameAsync(Frame(i));await Task.Delay(200);}await writer.CompleteAsync();
  }
  await VerifyAudioDuration(shortMovie,3/fps.Value,"slow_three_frames");
  // A short recording must be padded to a longer selected work area, with no trailing AAC beyond that movie.
  var paddedMovie=Path.Combine(root,"padded-audio.mp4");await using(var writer=await VideoExport.StartAsync(paddedMovie,64,48,VideoFrameRate.Parse("24"),wav))
  {
   for(var i=0;i<116;i++)await writer.WriteFrameAsync(Frame(i%30));await writer.CompleteAsync();
  }
  await VerifyAudioDuration(paddedMovie,116/24d,"padded_audio");
  var slowTimes=VideoFrameRate.Parse("24").FrameTimes(1000,2000,.5);Check("slow_motion_frame_clock",slowTimes.Length==48&&slowTimes[0]==1000&&slowTimes[1]==1020&&slowTimes[^1]<2000&&slowTimes.Distinct().Count()==48&&VideoFrameRate.Parse("24").FrameTimes(1000,2000,1).SequenceEqual(times)&&VideoFrameRate.Parse("120").FrameTimes(0,1000,2).Length==60);
  Check("playback_speed_input",ReplaySpeed.TryParse("0.1",out var typedSpeed)&&typedSpeed==.1&&ReplaySpeed.TryParse(" 0.05x",out typedSpeed)&&typedSpeed==.05&&ReplaySpeed.TryParse("4X",out typedSpeed)&&typedSpeed==4&&new[]{"0.005","5","0","-1","NaN","slow",""}.All(t=>!ReplaySpeed.TryParse(t,out _))&&!ReplaySpeed.TryParse(null,out _)&&ReplaySpeed.Display(.25)=="0.25x");
  var slowMovie=Path.Combine(root,"slow-audio.mp4");await using(var writer=await VideoExport.StartAsync(slowMovie,64,48,VideoFrameRate.Parse("24"),wav))
  {
   writer.AudioSpeed=.5;for(var i=0;i<60;i++)await writer.WriteFrameAsync(Frame(i%30));await writer.CompleteAsync();
  }
  await VerifyAudioDuration(slowMovie,60/24d,"slow_motion_audio");
  var oldHash=Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(mp4)));Check("existing_movie_preserved",await Throws<IOException>(()=>VideoExport.StartAsync(mp4,64,48,fps))&&Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(mp4)))==oldHash);
  var cancelled=Path.Combine(root,"cancelled.mp4");using(var stop=new CancellationTokenSource())
  {
   await using(var writer=await VideoExport.StartAsync(cancelled,64,48,fps,ct:stop.Token)){await writer.WriteFrameAsync(Frame(0));stop.Cancel();Check("cancelled_mux_reports_cancellation",await Throws<OperationCanceledException>(()=>writer.CompleteAsync()));}
  }
  Check("cancelled_movie_not_published",!File.Exists(cancelled));
  var empty=Path.Combine(root,"empty.mp4");await using(var writer=await VideoExport.StartAsync(empty,64,48,fps)){Check("empty_movie_rejected",await Throws<InvalidDataException>(()=>writer.CompleteAsync()));}
  Check("empty_movie_not_published",!File.Exists(empty));
  var broken=Path.Combine(root,"broken.wav");File.WriteAllText(broken,"This is deliberately not an audio file.");var failed=Path.Combine(root,"failed.mp4");
  await using(var writer=await VideoExport.StartAsync(failed,64,48,fps,broken))
  {
   Check("encoder_failure_reported",await Throws<IOException>(async()=>{await writer.WriteFrameAsync(Frame(0));await writer.CompleteAsync();}));
  }
  Check("failed_movie_not_published_and_temps_cleaned",!File.Exists(failed)&&!Directory.EnumerateFiles(root,"*.encoding.mp4").Any()&&!Directory.EnumerateFiles(root,"*.muxing.mp4").Any());
  File.WriteAllText(Path.Combine(root,"verification.json"),JsonSerializer.Serialize(new{Passed=passed,Encoder=VideoExport.FindEncoder(),Checks=checks,Output=movie,EncodedSha256=oldHash},new JsonSerializerOptions{WriteIndented=true}));return passed;
 }
 static byte[] Frame(int index)
 {
  var pixels=new byte[64*48*4];for(var y=0;y<48;y++)for(var x=0;x<64;x++){var p=(y*64+x)*4;pixels[p]=(byte)(x*3);pixels[p+1]=(byte)(y*4);pixels[p+2]=(byte)(30+index*6);pixels[p+3]=255;}return pixels;
 }
 static void WriteWave(string file)
 {
  const int rate=48000,samples=36000;using var writer=new BinaryWriter(File.Create(file));writer.Write("RIFF"u8);writer.Write(36+samples*2);writer.Write("WAVEfmt "u8);writer.Write(16);writer.Write((short)1);writer.Write((short)1);writer.Write(rate);writer.Write(rate*2);writer.Write((short)2);writer.Write((short)16);writer.Write("data"u8);writer.Write(samples*2);
  for(var i=0;i<samples;i++)writer.Write((short)(Math.Sin(i*2*Math.PI*440/rate)*2000));
 }
 static async Task<byte[]> Capture(string executable,string[] args)
 {
  var info=new ProcessStartInfo(executable){UseShellExecute=false,CreateNoWindow=true,RedirectStandardOutput=true,RedirectStandardError=true};foreach(var arg in args)info.ArgumentList.Add(arg);
  using var process=Process.Start(info)??throw new IOException("Could not start the media verifier.");var error=process.StandardError.ReadToEndAsync();using var output=new MemoryStream();await process.StandardOutput.BaseStream.CopyToAsync(output);await process.WaitForExitAsync();if(process.ExitCode!=0)throw new IOException(await error);await error;return output.ToArray();
 }
}
