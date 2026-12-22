using System.Buffers.Binary;
using System.IO;
namespace ValorantMvm;

// Sound for a render with speed ramps or frozen moments: the finished real-time mix is read along the movie clock (MovieClock.cs), so it
// slows, speeds up and stands still with the picture. Pitch follows the speed, as it does at a constant clip speed. A frozen moment is
// silent, and so is anything near a standstill, where only a rumble would be left. A second mix without gunfire takes over below 1x
// when one is given (AudioMix.MutesWeapons).
static class AudioWarp
{
 internal const int SampleRate=48_000;const int Block=4096;
 internal sealed record Result(string WavePath,long Frames,long AudibleFrames,double Peak);
 // The freezes of the frame plan, held for exactly as many frames as the plan holds them.
 internal static FreezePoint[] PlannedFreezes(IReadOnlyList<FreezePoint>? freezes,VideoFrameRate rate,long startMs,long endMs)=>
  [..(freezes??[]).Where(f=>f.TimeMs>=startMs&&f.TimeMs<endMs).Select(f=>f with{Seconds=Math.Clamp(Math.Max(1,Math.Round(f.Seconds*rate.Value))/rate.Value,FrozenMoment.MinSeconds,FrozenMoment.MaxSeconds)})];
 static double Smooth(double a,double b,double x){var u=Math.Clamp((x-a)/(b-a),0,1);return u*u*(3-2*u);}
 internal static Result Render(string wave,string? slowWave,string output,IReadOnlyList<TimeCurvePoint>? curve,IReadOnlyList<FreezePoint>? freezes,long startMs,long frames,CancellationToken token=default)
 {
  output=Path.GetFullPath(output);if(File.Exists(output))throw new IOException("The audio output already exists.");if(frames<=0||frames>14_400L*SampleRate)throw new ArgumentOutOfRangeException(nameof(frames));
  using var full=ReplayAudioWave.Open(wave);using var slow=slowWave is null?null:ReplayAudioWave.Open(slowWave);
  var clock=new MovieClock(curve,freezes,startMs);var staging=output+".partial-"+Guid.NewGuid().ToString("N");var bytes=checked(frames*8);long audible=0;double peak=0,gain=1;var glide=1-Math.Exp(-1/(.004*SampleRate));
  static (double L,double R) Read(ReplayAudioWave w,double ms,double speed)
  {
   // Above 1x several source samples fall on one output sample: their average keeps the pitch-up from aliasing.
   var n=Math.Max(1,(int)Math.Ceiling(speed));var step=speed*w.SampleRate/SampleRate/n;var at=ms*w.SampleRate/1000;double l=0,r=0;for(var i=0;i<n;i++){var s=w.Sample(at+i*step);l+=s.Left;r+=s.Right;}return(l/n,r/n);
  }
  try
  {
   using(var file=new FileStream(staging,FileMode.CreateNew,FileAccess.Write,FileShare.None,64*1024))
   {
    Span<byte> header=stackalloc byte[44];"RIFF"u8.CopyTo(header);BinaryPrimitives.WriteUInt32LittleEndian(header[4..],checked((uint)bytes+36));"WAVEfmt "u8.CopyTo(header[8..]);BinaryPrimitives.WriteInt32LittleEndian(header[16..],16);
    BinaryPrimitives.WriteInt16LittleEndian(header[20..],3);BinaryPrimitives.WriteInt16LittleEndian(header[22..],2);BinaryPrimitives.WriteInt32LittleEndian(header[24..],SampleRate);BinaryPrimitives.WriteInt32LittleEndian(header[28..],SampleRate*8);
    BinaryPrimitives.WriteInt16LittleEndian(header[32..],8);BinaryPrimitives.WriteInt16LittleEndian(header[34..],32);"data"u8.CopyTo(header[36..]);BinaryPrimitives.WriteUInt32LittleEndian(header[40..],checked((uint)bytes));file.Write(header);
    var block=new byte[Block*8];var stop=clock.Current;
    for(long first=0;first<frames;first+=Block)
    {
     token.ThrowIfCancellationRequested();var count=(int)Math.Min(Block,frames-first);
     for(var i=0;i<count;i++)
     {
      var ms=stop.ReplayMs-startMs;gain+=((stop.Freeze is null?Smooth(.05,.15,stop.Speed):0)-gain)*glide;double l=0,r=0;
      if(gain>1e-5)
      {
       var fast=slow is null?1:Smooth(.8,.999,stop.Speed);if(fast>0){var s=Read(full,ms,stop.Speed);l=s.L*fast;r=s.R*fast;}if(fast<1){var s=Read(slow!,ms,stop.Speed);l+=s.L*(1-fast);r+=s.R*(1-fast);}
       l*=gain;r*=gain;
      }
      BinaryPrimitives.WriteInt32LittleEndian(block.AsSpan(i*8),BitConverter.SingleToInt32Bits((float)l));BinaryPrimitives.WriteInt32LittleEndian(block.AsSpan(i*8+4),BitConverter.SingleToInt32Bits((float)r));
      if(l!=0||r!=0)audible++;peak=Math.Max(peak,Math.Max(Math.Abs(l),Math.Abs(r)));stop=clock.Advance(1000d/SampleRate);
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
