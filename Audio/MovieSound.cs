using System.Buffers.Binary;
using System.IO;
namespace ValorantMvm;

// The last step of a movie's sound, in movie time: the replay's finished mix (or nothing) with the song over it, kept below full scale, and the
// same fade in and out as the picture.
static class MovieSound
{
 internal const int SampleRate=48_000;const int Block=4096;const double Knee=.88;
 internal sealed record Song(string Wave,double AtStart,double Volume);internal sealed record Result(string WavePath,long Frames,long AudibleFrames,double Peak);
 // Untouched up to the knee, then rounded off so that loud passages bend instead of clipping.
 internal static double Limit(double v){var a=Math.Abs(v);return a<=Knee?v:Math.Sign(v)*(Knee+(1-Knee)*Math.Tanh((a-Knee)/(1-Knee)));}
 // Four-point interpolation: 44.1 kHz songs keep their top end at 48 kHz.
 internal static (double Left,double Right) Read(ReplayAudioWave w,double at)
 {
  if(at<0||at>=w.Frames)return default;var i=Math.Floor(at);var t=at-i;if(t<1e-9)return w.Sample(i);var a=w.Sample(Math.Max(0,i-1));var b=w.Sample(i);var c=w.Sample(Math.Min(w.Frames-1,i+1));var d=w.Sample(Math.Min(w.Frames-1,i+2));
  double Curve(double p,double q,double r,double s)=>q+.5*t*(r-p+t*(2*p-5*q+4*r-s+t*(3*(q-r)+s-p)));return(Curve(a.Left,b.Left,c.Left,d.Left),Curve(a.Right,b.Right,c.Right,d.Right));
 }
 internal static Result Render(string? under,double underVolume,Song? song,double fadeIn,double fadeOut,string output,long frames,CancellationToken token=default)
 {
  output=Path.GetFullPath(output);if(File.Exists(output))throw new IOException("The audio output already exists.");if(frames<=0||frames>14_400L*SampleRate)throw new ArgumentOutOfRangeException(nameof(frames));
  using var game=under is null?null:ReplayAudioWave.Open(under);using var music=song is null?null:ReplayAudioWave.Open(song.Wave);var titles=new CineTitles{FadeIn=fadeIn,FadeOut=fadeOut};var staging=output+".partial-"+Guid.NewGuid().ToString("N");var bytes=checked(frames*8);long audible=0;double peak=0;var step=game is null?0:game.SampleRate/(double)SampleRate;
  try
  {
   using(var file=new FileStream(staging,FileMode.CreateNew,FileAccess.Write,FileShare.None,64*1024))
   {
    Span<byte> header=stackalloc byte[44];"RIFF"u8.CopyTo(header);BinaryPrimitives.WriteUInt32LittleEndian(header[4..],checked((uint)bytes+36));"WAVEfmt "u8.CopyTo(header[8..]);BinaryPrimitives.WriteInt32LittleEndian(header[16..],16);
    BinaryPrimitives.WriteInt16LittleEndian(header[20..],3);BinaryPrimitives.WriteInt16LittleEndian(header[22..],2);BinaryPrimitives.WriteInt32LittleEndian(header[24..],SampleRate);BinaryPrimitives.WriteInt32LittleEndian(header[28..],SampleRate*8);
    BinaryPrimitives.WriteInt16LittleEndian(header[32..],8);BinaryPrimitives.WriteInt16LittleEndian(header[34..],32);"data"u8.CopyTo(header[36..]);BinaryPrimitives.WriteUInt32LittleEndian(header[40..],checked((uint)bytes));file.Write(header);var block=new byte[Block*8];
    for(long first=0;first<frames;first+=Block)
    {
     token.ThrowIfCancellationRequested();var count=(int)Math.Min(Block,frames-first);
     for(var i=0;i<count;i++)
     {
      var n=first+i;double l=0,r=0;if(game is not null){var s=step==1?game.Sample(n):Read(game,n*step);l=s.Left*underVolume;r=s.Right*underVolume;}
      if(music is not null){var s=Read(music,(song!.AtStart+n/(double)SampleRate)*music.SampleRate);l=Limit(l+s.Left*song.Volume);r=Limit(r+s.Right*song.Volume);}
      if(fadeIn>0||fadeOut>0){var light=titles.Light((int)n,(int)frames,SampleRate);l*=light;r*=light;}
      BinaryPrimitives.WriteSingleLittleEndian(block.AsSpan(i*8),(float)l);BinaryPrimitives.WriteSingleLittleEndian(block.AsSpan(i*8+4),(float)r);if(l!=0||r!=0)audible++;peak=Math.Max(peak,Math.Max(Math.Abs(l),Math.Abs(r)));
     }
     file.Write(block,0,count*8);
    }
    file.Flush(true);
   }
   File.Move(staging,output,false);
  }
  finally{if(File.Exists(staging))File.Delete(staging);}
  return new(output,frames,audible,peak);
 }
}
