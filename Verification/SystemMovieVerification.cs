using System.Buffers.Binary;
using System.Diagnostics;
using System.IO;
using System.Text.Json;
namespace ValorantMvm;

// The MP4 path that needs no ffmpeg: colour, length, sound and joining. Decoding the result back needs an ffmpeg and is skipped without one.
static class SystemMovieVerification
{
 const int W=640,H=360;
 public static IReadOnlyList<string> Run()
 {
  var lines=new List<string>();void Check(bool ok,string what){if(!ok)throw new InvalidDataException(what);lines.Add(what);}
  var white=new byte[W*H*4];Array.Fill(white,(byte)255);var planes=new byte[W*H*3/2];SystemMovie.Convert(white,W,H,false,planes);Check(planes.Take(W*H).All(v=>v==235)&&planes.Skip(W*H).All(v=>v==128),"White is luma 235 without colour");
  SystemMovie.Convert(new byte[W*H*4],W,H,false,planes);Check(planes.Take(W*H).All(v=>v==16)&&planes.Skip(W*H).All(v=>v==128),"Black is luma 16 without colour");SystemMovie.Convert(white,W,H,true,planes);Check(planes.Take(W*H).All(v=>v==255),"Full levels reach 255");
  SystemMovie.Convert(Flat(0,0,255),W,H,false,planes);Check(planes[0]==63&&planes[W*H]==102&&planes[W*H+1]==240,"Red uses the Rec.709 matrix");
  if(!SystemMovie.Available){lines.Add("skipped: this Windows has no H.264 encoder");return lines;}
  var folder=Path.Combine(Path.GetTempPath(),"vd-system-movie-"+Guid.NewGuid().ToString("N"));Directory.CreateDirectory(folder);
  try
  {
   var fps=VideoFrameRate.Parse("30000/1001");var wave=Path.Combine(folder,"tone.wav");Tone(wave,.4);var first=Path.Combine(folder,"first.mp4");var second=Path.Combine(folder,"second.mp4");var silent=Path.Combine(folder,"silent.mp4");var joined=Path.Combine(folder,"joined.mp4");
   VideoExportResult Write(string path,int count,string? sound,int shift)
   {
    return Task.Run(async()=>{await using var writer=await Begin(path,fps,sound);for(var i=0;i<count;i++)await writer.WriteFrameAsync(Bars(i+shift));return await writer.CompleteAsync();}).GetAwaiter().GetResult();
   }
   var previous=Environment.GetEnvironmentVariable("MVM_FFMPEG_OFF");var tool=VideoExport.TryFindEncoder();Environment.SetEnvironmentVariable("MVM_FFMPEG_OFF","1");
   try
   {
    Check(VideoExport.EncoderFor(ExportFormat.H264)=="Windows"&&VideoExport.EncoderFor(ExportFormat.H265) is null&&VideoExport.EncoderFor(ExportFormat.ProRes4444) is null,"Without ffmpeg, H.264 goes to Windows and H.265 and ProRes ask for ffmpeg");
    var a=Write(first,45,wave,0);var b=Write(second,30,wave,45);Write(silent,10,null,0);Check(a.Frames==45&&a.AudioIncluded&&b.Frames==30&&new FileInfo(first).Length>10_000,"Movies with and without sound are written");
    Check(Directory.GetFiles(folder,".*").Length==0,"Nothing half-written is left beside a finished movie");
    ClipMovie.JoinAsync([first,second],joined,CancellationToken.None).GetAwaiter().GetResult();Check(new FileInfo(joined).Length>new FileInfo(first).Length,"Two clips join into one movie");
    var gone=Path.Combine(folder,"gone.mp4");Task.Run(async()=>{await using var writer=await Begin(gone,fps,null);await writer.WriteFrameAsync(Bars(0));}).GetAwaiter().GetResult();Check(!File.Exists(gone)&&Directory.GetFiles(folder,".*").Length==0,"A cancelled movie leaves nothing");
   }
   finally{Environment.SetEnvironmentVariable("MVM_FFMPEG_OFF",previous);}
   if(tool is null){lines.Add("skipped: no ffmpeg to decode the movies with");return lines;}
   byte[] Decode(string file,params string[] arguments)
   {
    using var p=Process.Start(new ProcessStartInfo(tool){RedirectStandardOutput=true,UseShellExecute=false,CreateNoWindow=true}.With(["-v","error","-i",file,..arguments,"pipe:1"]))!;using var bytes=new MemoryStream();p.StandardOutput.BaseStream.CopyTo(bytes);p.WaitForExit();return bytes.ToArray();
   }
   int Count(string file)=>Decode(file,"-map","0:v:0","-fps_mode","passthrough","-pix_fmt","gray","-f","rawvideo").Length/(W*H);
   var shown=Decode(first,"-map","0:v:0","-frames:v","1","-vf","zscale=matrixin=709:rangein=limited:matrix=gbr:range=full,format=gbrp,format=bgra","-pix_fmt","bgra","-f","rawvideo");var want=Bars(0);double worst=0;
   for(var bar=0;bar<8;bar++){var at=(180*W+bar*80+40)*4;for(var c=0;c<3;c++)worst=Math.Max(worst,Math.Abs(shown[at+c]-want[at+c]));}Check(worst<=4,$"Colour bars come back within 4/255 (worst {worst:0})");
   Check(Count(first)==45&&Count(second)==30&&Count(silent)==10,"Every frame is in the movie");Check(Count(joined)==75,"The joined movie has the frames of both clips");
   var sound=Decode(first,"-map","0:a:0","-f","s16le","-ac","2","-ar","48000");var seconds=sound.Length/4/48000d;Check(Math.Abs(seconds-45/fps.Value)<.05,$"The sound is as long as the picture ({seconds:0.000} s for {45/fps.Value:0.000} s)");
   double Level(double from,double to){double sum=0;int n=0;for(var i=(int)(from*48000);i<(int)(to*48000);i++){var v=BinaryPrimitives.ReadInt16LittleEndian(sound.AsSpan(i*4))/32768d;sum+=v*v;n++;}return Math.Sqrt(sum/n);}
   Check(Level(.1,.3)>.2&&Level(.6,1.2)<.01,"The tone is heard, then silence after the sound file ends");
   var both=Decode(joined,"-map","0:a:0","-f","s16le","-ac","2","-ar","48000");sound=both;var start=45/fps.Value;Check(Level(start+.1,start+.3)>.2&&Level(start-.3,start-.05)<.01,"The second clip's sound starts with its picture");
   var probe=Path.Combine(Path.GetDirectoryName(tool)!,"ffprobe.exe");if(!File.Exists(probe)){lines.Add("skipped: no ffprobe for the colour tags");return lines;}
   using var info=Process.Start(new ProcessStartInfo(probe){RedirectStandardOutput=true,UseShellExecute=false,CreateNoWindow=true}.With(["-v","error","-show_streams","-show_format","-of","json",first]))!;using var json=JsonDocument.Parse(info.StandardOutput.ReadToEnd());var video=json.RootElement.GetProperty("streams").EnumerateArray().First(s=>s.GetProperty("codec_type").GetString()=="video");
   string Tag(string name)=>video.TryGetProperty(name,out var v)?v.ToString():"";lines.Add($"Stream: {Tag("codec_name")} {Tag("profile")} {Tag("pix_fmt")} {Tag("r_frame_rate")} matrix={Tag("color_space")} range={Tag("color_range")} B-frames={Tag("has_b_frames")} {Tag("bit_rate")} bit/s");
   Check(Tag("codec_name")=="h264"&&Tag("pix_fmt")=="yuv420p","The movie is H.264 4:2:0 ("+lines[^1]+")");
  }
  finally{try{Directory.Delete(folder,true);}catch(IOException){}}
  return lines;
 }
 static Task<VideoExport> Begin(string path,VideoFrameRate fps,string? sound)=>VideoExport.StartAsync(path,W,H,fps,new VideoEncoding{Legacy=false},sound);
 static ProcessStartInfo With(this ProcessStartInfo info,string[] arguments){foreach(var a in arguments)info.ArgumentList.Add(a);return info;}
 static byte[] Flat(byte b,byte g,byte r){var f=new byte[W*H*4];for(var i=0;i<f.Length;i+=4){f[i]=b;f[i+1]=g;f[i+2]=r;f[i+3]=255;}return f;}
 static byte[] Bars(int frame)
 {
  var f=new byte[W*H*4];(byte R,byte G,byte B)[] bars=[(191,191,191),(191,191,0),(0,191,191),(0,191,0),(191,0,191),(191,0,0),(0,0,191),(40,90,200)];
  for(var y=0;y<H;y++)for(var x=0;x<W;x++){var i=(y*W+x)*4;var c=bars[x/80];if(y<40&&Math.Abs(x-frame*8%W)<12)c=(255,255,255);f[i]=c.B;f[i+1]=c.G;f[i+2]=c.R;f[i+3]=255;}return f;
 }
 static void Tone(string path,double seconds)
 {
  var n=(int)(seconds*48000);var b=new byte[44+n*4];"RIFF"u8.CopyTo(b);BinaryPrimitives.WriteInt32LittleEndian(b.AsSpan(4),b.Length-8);"WAVEfmt "u8.CopyTo(b.AsSpan(8));BinaryPrimitives.WriteInt32LittleEndian(b.AsSpan(16),16);BinaryPrimitives.WriteInt16LittleEndian(b.AsSpan(20),1);BinaryPrimitives.WriteInt16LittleEndian(b.AsSpan(22),2);
  BinaryPrimitives.WriteInt32LittleEndian(b.AsSpan(24),48000);BinaryPrimitives.WriteInt32LittleEndian(b.AsSpan(28),192000);BinaryPrimitives.WriteInt16LittleEndian(b.AsSpan(32),4);BinaryPrimitives.WriteInt16LittleEndian(b.AsSpan(34),16);"data"u8.CopyTo(b.AsSpan(36));BinaryPrimitives.WriteInt32LittleEndian(b.AsSpan(40),n*4);
  for(var i=0;i<n;i++){var v=(short)(Math.Sin(i*2*Math.PI*440/48000)*16000);BinaryPrimitives.WriteInt16LittleEndian(b.AsSpan(44+i*4),v);BinaryPrimitives.WriteInt16LittleEndian(b.AsSpan(46+i*4),v);}File.WriteAllBytes(path,b);
 }
}
