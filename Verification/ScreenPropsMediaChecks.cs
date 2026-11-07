using System.Buffers.Binary;
using System.Diagnostics;
using System.Text.Json.Nodes;
namespace ValorantMvm;

// Video sampling, composition and sound for --verify-screen-props. Test videos are generated here with the app's ffmpeg: each frame
// carries its own index as eight black/white blocks, so a decoded frame proves which frame it is.
static partial class ScreenPropsVerification
{
 internal const int CodeW=320,CodeH=240;
 internal static byte[] CodedFrame(int index,int w=CodeW,int h=CodeH)
 {
  var p=new byte[w*h*4];for(var y=0;y<h;y++)for(var x=0;x<w;x++)
  {
   var i=(y*w+x)*4;byte r,g,b;
   if(y<h/3){var bit=(index>>(7-x*8/w))&1;r=g=b=(byte)(bit==1?255:0);}
   else{r=(byte)((x+index*7)%256);g=(byte)(y*255/h);b=(byte)((index*29)%256);}
   p[i]=b;p[i+1]=g;p[i+2]=r;p[i+3]=255;
  }
  return p;
 }
 internal static int ReadCode(byte[] f,int w,int h){var n=0;for(var b=0;b<8;b++){var x=(int)((b+.5)*w/8);var y=h/6;var i=(y*w+x)*4;var luma=(f[i]+f[i+1]+f[i+2])/3;n=n<<1|(luma>127?1:0);}return n;}
 internal static void WriteTone(string path,double seconds,double hz,double amplitude)
 {
  const int rate=48000;var frames=(int)(seconds*rate);using var f=new FileStream(path,FileMode.CreateNew);Span<byte> h=stackalloc byte[44];"RIFF"u8.CopyTo(h);BinaryPrimitives.WriteUInt32LittleEndian(h[4..],(uint)(36+frames*4));"WAVEfmt "u8.CopyTo(h[8..]);
  BinaryPrimitives.WriteInt32LittleEndian(h[16..],16);BinaryPrimitives.WriteInt16LittleEndian(h[20..],1);BinaryPrimitives.WriteInt16LittleEndian(h[22..],2);BinaryPrimitives.WriteInt32LittleEndian(h[24..],rate);BinaryPrimitives.WriteInt32LittleEndian(h[28..],rate*4);BinaryPrimitives.WriteInt16LittleEndian(h[32..],4);BinaryPrimitives.WriteInt16LittleEndian(h[34..],16);"data"u8.CopyTo(h[36..]);BinaryPrimitives.WriteUInt32LittleEndian(h[40..],(uint)(frames*4));f.Write(h);
  var buf=new byte[frames*4];for(var i=0;i<frames;i++){var s=(short)Math.Round(Math.Sin(2*Math.PI*hz*i/rate)*amplitude*32767);BinaryPrimitives.WriteInt16LittleEndian(buf.AsSpan(i*4),s);BinaryPrimitives.WriteInt16LittleEndian(buf.AsSpan(i*4+2),s);}f.Write(buf);
 }
 // A coded test video: `frames` frames at num/den fps (keyframe every 30), optionally with a tone.
 internal static void WriteCodedVideo(string path,int frames,string rate,string? tone)
 {
  var info=new ProcessStartInfo(VideoExport.FindEncoder()){UseShellExecute=false,CreateNoWindow=true,RedirectStandardInput=true,RedirectStandardError=true};
  var args=new List<string>{"-hide_banner","-loglevel","error","-f","rawvideo","-pixel_format","bgra","-video_size",$"{CodeW}x{CodeH}","-framerate",rate,"-i","pipe:0"};
  if(tone is not null)args.AddRange(["-i",tone,"-map","0:v","-map","1:a","-c:a","aac","-b:a","128k","-shortest"]);
  args.AddRange(["-c:v","libx264","-preset","veryfast","-crf","12","-g","30","-pix_fmt","yuv420p","-fps_mode","passthrough",path]);foreach(var a in args)info.ArgumentList.Add(a);
  using var p=Process.Start(info)!;var err=p.StandardError.ReadToEndAsync();for(var i=0;i<frames;i++)p.StandardInput.BaseStream.Write(CodedFrame(i));p.StandardInput.Close();p.WaitForExit();
  if(p.ExitCode!=0||!File.Exists(path))throw new InvalidDataException("Test video encode failed: "+err.Result);
 }
 static void VideoChecks(string output)
 {
  var folder=Path.Combine(output,"video-project");Directory.CreateDirectory(folder);ScreenMedia.ProjectFolder=folder;
  var tone=Path.Combine(output,"tone.wav");WriteTone(tone,3.2,440,.5);var src=Path.Combine(output,"coded-30fps.mp4");WriteCodedVideo(src,96,"30",tone);
  var (rel,sha)=ScreenMedia.ImportMedia(src,folder);var path=ScreenMedia.Resolve(rel,sha)!;var v=ScreenMedia.Probe(path);
  stats["CodedVideo"]=new JsonObject{["Width"]=v.Width,["Height"]=v.Height,["Fps"]=$"{v.FpsNumerator}/{v.FpsDenominator}",["Frames"]=v.Frames,["Audio"]=v.HasAudio};
  Check(v.Width==CodeW&&v.Height==CodeH&&v.FpsNumerator==30&&v.FpsDenominator==1&&v.Frames==96&&v.HasAudio,"ffmpeg probe: 320x240, 30 fps, 96 frames, with sound");
  // Media time from replay time.
  var s=new ScreenSettings{Media=rel,MediaSha256=sha,MediaName="coded.mp4",StartMs=10_000,Loop=false};
  long F(ScreenSettings x,long t)=>ScreenTiming.FrameAt(x,t,v.FpsNumerator,v.FpsDenominator,v.Frames);
  Check(F(s,10_000)==0&&F(s,10_033)==0&&F(s,10_034)==1&&F(s,11_000)==30&&F(s,13_166)==94&&F(s,13_167)==95,"Frame n shows from start + n/30 s (exact edges)");
  Check(F(s,9_000)==0&&F(s,20_000)==95,"Without loop the first frame holds before the start and the last after the end");
  var loop=s with{Loop=true};Check(F(loop,13_200)==0&&F(loop,13_234)==1&&F(loop,9_967)==95&&F(loop,10_000-3_200)==0,"Looping wraps after the end and before the start");
  var fast=s with{Speed=2};var slow=s with{Speed=.5};Check(F(fast,10_500)==30&&F(slow,12_000)==30&&F(slow,10_066)==0,"Speed scales media time");
  // 60 fps render times: each media frame twice, in order, none skipped.
  var times=Enumerable.Range(0,60).Select(i=>10_000+(long)Math.Floor(i*1000/60.0)).ToArray();var seq=times.Select(t=>F(s,t)).ToArray();Check(seq.Zip(seq.Skip(1)).All(p=>p.Second-p.First is 0 or 1)&&seq.Distinct().Count()==30,"A 60 fps render shows all 30 media frames of a second, each twice, never skipping one");
  // Decoded frames carry their own index: render size, out of order, across chunk edges and keyframe gaps.
  var probe=new List<long>{0,1,29,30,31,46,47,48,49,59,60,94,95,5,47,2,88,48};var decodedAt=new JsonArray();
  foreach(var i in probe){var px=v.Frame(i,ScreenMedia.RenderSide,true)!;var (w,h)=v.Size(ScreenMedia.RenderSide);var code=ReadCode(px,w,h);decodedAt.Add(new JsonArray(i,code));Check(code==i,$"Render decode: frame {i} is frame {i}");}
  stats["DecodedFrames"]=decodedAt;stats["DecodeRuns"]=v.Decodes;
  // Render times through the runtime: the frame a render at time t shows is the one ScreenTiming names.
  foreach(var t in new long[]{10_000,10_517,11_983,12_600,13_150,15_000})
  {
   var srcAt=ScreenRuntime.Source(s,t,false);var (w,h)=v.Size(ScreenMedia.RenderSide);Check(srcAt.Px is not null&&ReadCode(srcAt.Px,w,h)==F(s,t)&&srcAt.Frame==F(s,t),$"Render at {t} ms shows media frame {F(s,t)}");
  }
  // A smaller decode (preview size) still shows the exact frame; a non-blocking request returns at once and fills in.
  var small=v.Size(160);var px160=v.Frame(70,160,true)!;Check(small==(160,120)&&ReadCode(px160,160,120)==70,"A scaled decode shows the same frame");
  var clock=Stopwatch.StartNew();var first=v.Frame(12,ScreenMedia.PreviewSide,false);var immediate=clock.ElapsedMilliseconds;byte[]? later=null;while(clock.ElapsedMilliseconds<20000){later=v.Frame(12,ScreenMedia.PreviewSide,false);if(later is not null&&ReadCode(later,CodeW,CodeH)==12)break;Thread.Sleep(50);}
  stats["PreviewFirstCallMs"]=immediate;Check(immediate<200&&later is not null&&ReadCode(later,CodeW,CodeH)==12,"Preview decodes never block: the first call returns at once, the exact frame follows from the background");
  // Same frame, same bytes, from a fresh decoder on a copy.
  var copy=Path.Combine(output,"coded-copy.mp4");File.Copy(src,copy);var v2=ScreenMedia.Probe(copy);Check(v2.Frame(47,ScreenMedia.RenderSide,true)!.SequenceEqual(v.Frame(47,ScreenMedia.RenderSide,true)!),"Decoding is deterministic (fresh decoder, same bytes)");
  // NTSC rate.
  var ntsc=Path.Combine(output,"coded-ntsc.mp4");WriteCodedVideo(ntsc,48,"24000/1001",null);var vn=ScreenMedia.Probe(ntsc);var sn=new ScreenSettings{StartMs=0,Loop=false};
  Check(vn.FpsNumerator==24000&&vn.FpsDenominator==1001&&vn.Frames==48&&!vn.HasAudio,"An NTSC 23.976 fps video probes as 24000/1001");
  foreach(var t in new long[]{0,41,42,1000,1001,1960}){var n=ScreenTiming.FrameAt(sn,t,vn.FpsNumerator,vn.FpsDenominator,vn.Frames);Check(ReadCode(vn.Frame(n,ScreenMedia.RenderSide,true)!,CodeW,CodeH)==n&&n==Math.Min(47,(long)Math.Floor(t*24000/1001000.0+1e-6)),$"NTSC: {t} ms shows frame {n}");}
  Check(ScreenMedia.Rate(29.97)==(30000,1001)&&ScreenMedia.Rate(25)==(25,1)&&ScreenMedia.Rate(12.5)==(25,2)&&ScreenMedia.Rate(59.94)==(60000,1001),"Frame rates map to exact rationals");
 }
 static void CompositionChecks(string output)
 {
  var src=Poster(400,300);var plain=new ScreenSettings{Fit=ScreenSettings.StretchMode};
  var a=ScreenImage.Compose(src,400,300,plain,4/3d,400,0);Check(a.Width==400&&a.Height==300,"The picture has the screen's aspect");
  int Diff(byte[] x,byte[] y){var n=0;for(var i=0;i<x.Length;i+=4)if(Math.Abs(x[i]-y[i])+Math.Abs(x[i+1]-y[i+1])+Math.Abs(x[i+2]-y[i+2])>3)n++;return n;}
  Check(Diff(a.Bgra,src)==0,"Stretch with no CRT look is the media itself");
  Check(ScreenImage.Compose(src,400,300,plain,4/3d,400,0).Bgra.SequenceEqual(a.Bgra),"Composition is deterministic");
  var wide=new ScreenSettings{Fit=ScreenSettings.FitMode};var fit=ScreenImage.Compose(src,400,300,wide,16/9d,640,0);bool Black(byte[] p,int w,int x,int y){var i=(y*w+x)*4;return p[i]+p[i+1]+p[i+2]==0;}
  Check(Black(fit.Bgra,fit.Width,5,fit.Height/2)&&Black(fit.Bgra,fit.Width,fit.Width-5,fit.Height/2)&&!Black(fit.Bgra,fit.Width,fit.Width/2,fit.Height/2)&&!Black(fit.Bgra,fit.Width,fit.Width/2,2),"Fit: 4:3 media on a 16:9 screen gets side bars");
  var fill=ScreenImage.Compose(src,400,300,wide with{Fit=ScreenSettings.FillMode},16/9d,640,0);Check(!Black(fill.Bgra,fill.Width,5,fill.Height/2)&&!Black(fill.Bgra,fill.Width,fill.Width-5,fill.Height/2),"Fill: no bars (the media is cropped)");
  Check(ScreenImage.MediaRect(ScreenSettings.FillMode,16/9d,4/3d) is {Y:<0,X:0,W:1}&&ScreenImage.MediaRect(ScreenSettings.FitMode,4/3d,16/9d) is {X:0,Y:>0,W:1},"Fill crops top and bottom of 4:3 on 16:9; fit letterboxes 16:9 on 4:3");
  double Mean(byte[] p){double s=0;for(var i=0;i<p.Length;i+=4)s+=p[i]+p[i+1]+p[i+2];return s/(p.Length/4*3);}
  var lines=ScreenImage.Compose(src,400,300,plain with{Scanlines=1},4/3d,1024,0);var flat=ScreenImage.Compose(src,400,300,plain,4/3d,1024,0);
  double Row(byte[] p,int w,int y){double s=0;for(var x=0;x<w;x++)s+=p[(y*w+x)*4+1];return s/w;}var rows=Enumerable.Range(300,32).Select(y=>Row(lines.Bgra,lines.Width,y)/Math.Max(1,Row(flat.Bgra,flat.Width,y))).ToArray();
  Check(rows.Max()-rows.Min()>.4&&Mean(lines.Bgra)<Mean(flat.Bgra)*.85,"Scanlines darken alternate lines");
  var small=ScreenImage.Compose(src,400,300,plain with{Scanlines=1},4/3d,512,0);Check(Math.Abs(Mean(small.Bgra)/Mean(lines.Bgra)-1)<.03,"Scanlines keep the same brightness at preview and render size (no aliasing)");
  var curved=ScreenImage.Compose(src,400,300,plain with{Curvature=1},4/3d,640,0);var straight=ScreenImage.Compose(src,400,300,plain,4/3d,640,0);var mid=(240*640+320)*4;
  Check(Black(curved.Bgra,640,1,1)&&Black(curved.Bgra,640,638,478)&&!Black(straight.Bgra,640,1,1)&&Math.Abs(curved.Bgra[mid]-straight.Bgra[mid])+Math.Abs(curved.Bgra[mid+1]-straight.Bgra[mid+1])<=4,"Curvature rounds the corners to black and leaves the middle");
  var spot=new byte[200*150*4];for(var i=3;i<spot.Length;i+=4)spot[i]=255;for(var y=65;y<85;y++)for(var x=90;x<110;x++){var i=(y*200+x)*4;spot[i]=spot[i+1]=spot[i+2]=255;}
  var noGlow=ScreenImage.Compose(spot,200,150,plain,4/3d,400,0);var glow=ScreenImage.Compose(spot,200,150,plain with{Glow=1},4/3d,400,0);int At(byte[] p,int x,int y)=>p[(y*400+x)*4+1];
  Check(At(glow.Bgra,228,150)>At(noGlow.Bgra,228,150)+10&&At(noGlow.Bgra,228,150)==0,"Glow spreads light around bright areas");
  var crt=ScreenSettings.For(ScreenSettings.Crt);var e1=ScreenImage.Emission(crt,1000);var e2=ScreenImage.Emission(crt,1017);var es=Enumerable.Range(0,120).Select(i=>ScreenImage.Emission(crt,i*17)).ToArray();
  Check(e1==ScreenImage.Emission(crt,1000)&&es.Distinct().Count()>20&&es.All(x=>x<=crt.Brightness&&x>crt.Brightness*.7)&&ScreenImage.Emission(crt with{Flicker=0},1000)==crt.Brightness,"Flicker dips the brightness frame to frame, the same at the same replay time");
  var roll1=ScreenImage.Compose(src,400,300,crt,4/3d,512,1000);var roll2=ScreenImage.Compose(src,400,300,crt,4/3d,512,2500);Check(Diff(roll1.Bgra,roll2.Bgra)>500&&ScreenImage.Compose(src,400,300,crt,4/3d,512,1000).Bgra.SequenceEqual(roll1.Bgra),"Flicker rolls a bright band down the picture over replay time, deterministically");
  WritePng(Path.Combine(output,"compose-crt.png"),ScreenImage.Compose(src,400,300,crt,4/3d,1024,1000).Bgra,1024,768);WritePng(Path.Combine(output,"compose-fit-16x9.png"),fit.Bgra,fit.Width,fit.Height);
  Check(a.R>0&&a.G>0&&a.B>0,"The picture's average colour (for the raster screen light) is measured");
  // Off: no picture.
  var o=new SceneObject{Kind="screen",Name="S",Screen=ScreenSettings.For(ScreenSettings.Flat) with{On=false}};Check(ScreenRuntime.Evaluate(o,0,false).Picture is null&&ScreenRuntime.Evaluate(o with{Screen=o.Screen! with{On=true,Brightness=0}},0,false).Picture is null,"A screen switched off (or at zero brightness) shows no picture");
  var onState=ScreenRuntime.Evaluate(o with{Screen=o.Screen! with{On=true}},0,false);Check(onState.Picture is {Width:ScreenRuntime.RenderWidth}&&onState.Status=="No media","A screen without media shows the 'no media' card at render width");
 }
 static void AudioChecks(string output)
 {
  var folder=ScreenMedia.ProjectFolder!;var path=Directory.GetFiles(Path.Combine(folder,"screen-media"),"*.mp4")[0];var sha=Path.GetFileNameWithoutExtension(path);
  var s=new ScreenSettings{Media="screen-media/"+sha+".mp4",MediaSha256=sha,MediaName="coded.mp4",StartMs=1000,Loop=false};var o=new SceneObject{Kind="screen",Name="TV",Screen=s};
  Check(!ScreenAudio.Wanted([o])&&ScreenAudio.Mix([o],t=>new CompositionSettings{Objects=[o]},null,Path.Combine(output,"muted.wav"),0,48000)==null,"Screen sound is muted by default (nothing is mixed)");
  var loud=o with{Screen=s with{Audio=true}};CompositionSettings At(long t)=>new(){Objects=[loud]};
  var r=ScreenAudio.Mix([loud],At,null,Path.Combine(output,"screen.wav"),0,48000*6)!;using var w=ReplayAudioWave.Open(r.WavePath);
  double Rms(ReplayAudioWave x,double from,double to){double sum=0;var n=0;for(var f=(long)(from*48000);f<(long)(to*48000);f+=7){var v=x.Sample(f);sum+=v.Left*v.Left;n++;}return Math.Sqrt(sum/Math.Max(1,n));}
  stats["ScreenAudioRms"]=new JsonArray(Rms(w,0,.9),Rms(w,1.1,4),Rms(w,4.4,6));
  Check(r.Frames==48000*6&&w.SampleRate==48000&&w.Channels==2,"The screen sound mix is 48 kHz stereo at the render's length");
  Check(Rms(w,0,.9)==0&&Rms(w,1.1,4)>.25&&Rms(w,4.4,6)==0,"The media's sound plays from the screen's start for the media's length (silent before and after without loop)");
  var half=ScreenAudio.Mix([loud with{Screen=loud.Screen! with{Volume=.5}}],t=>new(){Objects=[loud with{Screen=loud.Screen! with{Volume=.5}}]},null,Path.Combine(output,"half.wav"),0,48000*3)!;using var hw=ReplayAudioWave.Open(half.WavePath);Check(Math.Abs(Rms(hw,1.1,2.9)/Rms(w,1.1,2.9)-.5)<.02,"Volume scales the sound");
  var off=ScreenAudio.Mix([loud],t=>new(){Objects=[t<2000?loud:loud with{Screen=loud.Screen! with{On=false}}]},null,Path.Combine(output,"keyed-off.wav"),0,48000*3)!;using var ow=ReplayAudioWave.Open(off.WavePath);Check(Rms(ow,1.1,1.9)>.25&&Rms(ow,2.05,2.9)==0,"A screen keyed off falls silent (10 ms resolution)");
  var hidden=ScreenAudio.Mix([loud],t=>new(){Objects=[loud with{Hidden=true}]},null,Path.Combine(output,"hidden.wav"),0,48000)!;using var hiw=ReplayAudioWave.Open(hidden.WavePath);Check(Rms(hiw,0,1)==0,"A hidden screen is silent");
  // Over the render's own audio (a quiet DC level here): the two add.
  var under=Path.Combine(output,"under.wav");WriteTone(under,3,0,0);var bytes=File.ReadAllBytes(under);for(var i=44;i<bytes.Length;i+=2)BinaryPrimitives.WriteInt16LittleEndian(bytes.AsSpan(i),3277);File.WriteAllBytes(under,bytes);
  var sum=ScreenAudio.Mix([loud],At,under,Path.Combine(output,"over.wav"),0,48000*3)!;using var sw=ReplayAudioWave.Open(sum.WavePath);var a0=sw.Sample(48000*.5);var a1=sw.Sample(48000*1.5);var s1=w.Sample(48000*1.5);
  Check(Math.Abs(a0.Left-.1)<.001&&Math.Abs(a1.Left-(s1.Left+.1))<.001,"Screen sound is added over the render's own audio");
  var loop=ScreenAudio.Mix([loud with{Screen=loud.Screen! with{Loop=true}}],t=>new(){Objects=[loud with{Screen=loud.Screen! with{Loop=true}}]},null,Path.Combine(output,"loop.wav"),0,48000*6)!;using var lw=ReplayAudioWave.Open(loop.WavePath);Check(Rms(lw,4.4,6)>.25&&Rms(lw,0,.9)>.25,"Looping sound repeats with the video");
 }
}
