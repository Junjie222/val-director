using System.Buffers.Binary;
using System.IO;
namespace ValorantMvm;

enum ReplayAudioSampleFormat{Pcm16,Pcm24,Pcm32,Float32}

static class ReplayAudioSampleClock
{
 // The movie mux and PCM renderer share one rounded sample boundary, including fractional frame rates.
 internal static long ForVideoFrames(long frameCount,int fpsNumerator,int fpsDenominator,int sampleRate=48_000)
 {
  if(frameCount<0||fpsNumerator<=0||fpsDenominator<=0||sampleRate is <8000 or >192000)throw new ArgumentOutOfRangeException(nameof(frameCount),"Audio frame clock is invalid.");
  return checked((long)decimal.Round(frameCount*(decimal)fpsDenominator*sampleRate/fpsNumerator,0,MidpointRounding.AwayFromZero));
 }
 internal static long ForDuration(double seconds,int sampleRate)
 {
  if(!double.IsFinite(seconds)||seconds<=0||seconds>14_400)throw new ArgumentOutOfRangeException(nameof(seconds),"Audio exports are limited to four hours.");
  return checked((long)decimal.Round((decimal)seconds*sampleRate,0,MidpointRounding.AwayFromZero));
 }
}

sealed record ReplayAudioMixResult(string WavePath,long Frames,int SampleRate,int Channels,long SourceStartMs,double PlaybackRate,string SourceSha256,long AudibleFrames,int BitsPerSample=16,string Encoding="pcm_s16le",double PeakAmplitude=0)
{public double DurationSeconds=>Frames/(double)SampleRate;}

static class ReplayAudioMixer
{
 internal const int SampleRate=48_000,Channels=2;
 // Render [startMs,endMs). Rational movie callers pass exactOutputFrames from ReplayAudioSampleClock.
 // PCM16/48 kHz remains the attached-recording delivery default; lossless masters explicitly choose their source rate/precision.
 // Playback-rate changes alter pitch as well as duration, consistently with source-time resampling.
 internal static Task<ReplayAudioMixResult?> RenderWaveAsync(ReplayAudioTrack? track,string outputWave,long startMs,long endMs,double playbackRate=1,double? exactDurationSeconds=null,CancellationToken cancellationToken=default,long? exactOutputFrames=null,int outputSampleRate=SampleRate,ReplayAudioSampleFormat sampleFormat=ReplayAudioSampleFormat.Pcm16)
 {
  if(track is null||!track.Enabled)return Task.FromResult<ReplayAudioMixResult?>(null);
  var snapshot=track.Copy();ReplayAudioTrack.Validate(snapshot);
  return Task.Run<ReplayAudioMixResult?>(()=>Render(snapshot,outputWave,startMs,endMs,playbackRate,exactDurationSeconds,exactOutputFrames,outputSampleRate,sampleFormat,cancellationToken),cancellationToken);
 }
 static ReplayAudioMixResult Render(ReplayAudioTrack track,string outputWave,long startMs,long endMs,double rate,double? exactDuration,long? exactFrames,int sampleRate,ReplayAudioSampleFormat sampleFormat,CancellationToken token)
 {
  if(startMs<0||endMs<=startMs||!double.IsFinite(rate)||rate is <.1 or >4||sampleRate is <8000 or >192000||!Enum.IsDefined(sampleFormat))throw new ArgumentOutOfRangeException(nameof(startMs),"Audio work area/rate/format is invalid.");
  if(exactDuration is not null&&exactFrames is not null)throw new ArgumentException("Specify an exact audio sample count or duration, not both.");
  var frames=exactFrames??ReplayAudioSampleClock.ForDuration(exactDuration??(endMs-startMs)/1000.0/rate,sampleRate);
  if(frames<=0||frames>14_400L*sampleRate)throw new ArgumentOutOfRangeException(nameof(exactFrames),"Audio exports are limited to four hours.");
  var bits=sampleFormat==ReplayAudioSampleFormat.Pcm16?16:sampleFormat==ReplayAudioSampleFormat.Pcm24?24:32;var align=Channels*(bits/8);var bytes=checked(frames*align);
  if(bytes>uint.MaxValue-36)throw new InvalidDataException("This WAV export exceeds RIFF's size limit.");
  outputWave=Path.GetFullPath(outputWave);if(File.Exists(outputWave))throw new IOException("The audio output already exists.");
  var staging=outputWave+".partial-"+Guid.NewGuid().ToString("N");var created=false;
  try
  {
   token.ThrowIfCancellationRequested();using var wave=ReplayAudioWave.Open(track.FilePath);var hash=wave.ComputeSha256();
   if(track.Sha256 is { } expected&&hash!=expected)throw new InvalidDataException("The soundtrack file changed since it was attached. Attach it again before rendering.");
   using(var output=new FileStream(staging,FileMode.CreateNew,FileAccess.Write,FileShare.None,64*1024,FileOptions.SequentialScan))
   {
    Span<byte> header=stackalloc byte[44];header.Clear();"RIFF"u8.CopyTo(header);BinaryPrimitives.WriteUInt32LittleEndian(header[4..],checked((uint)bytes+36));"WAVEfmt "u8.CopyTo(header[8..]);BinaryPrimitives.WriteInt32LittleEndian(header[16..],16);BinaryPrimitives.WriteInt16LittleEndian(header[20..],(short)(sampleFormat==ReplayAudioSampleFormat.Float32?3:1));BinaryPrimitives.WriteInt16LittleEndian(header[22..],Channels);BinaryPrimitives.WriteInt32LittleEndian(header[24..],sampleRate);BinaryPrimitives.WriteInt32LittleEndian(header[28..],sampleRate*align);BinaryPrimitives.WriteInt16LittleEndian(header[32..],(short)align);BinaryPrimitives.WriteInt16LittleEndian(header[34..],(short)bits);"data"u8.CopyTo(header[36..]);BinaryPrimitives.WriteUInt32LittleEndian(header[40..],(uint)bytes);output.Write(header);
    var block=new byte[4096*align];long audible=0;double peak=0;
    for(long first=0;first<frames;first+=4096)
    {
     token.ThrowIfCancellationRequested();var count=(int)Math.Min(4096,frames-first);
     for(var i=0;i<count;i++)
     {
      var replayTime=startMs+(first+i)*1000.0/sampleRate*rate;
      var sample=replayTime>=endMs?(0.0,0.0):wave.Sample((replayTime-track.ReplayStartMs)*wave.SampleRate/1000);
      var left=sample.Item1*track.Gain;var right=sample.Item2*track.Gain;peak=Math.Max(peak,Math.Max(Math.Abs(left),Math.Abs(right)));
      var at=i*align;var l=WriteSample(block.AsSpan(at,bits/8),left,sampleFormat);var r=WriteSample(block.AsSpan(at+bits/8,bits/8),right,sampleFormat);if(l||r)audible++;
     }
     output.Write(block,0,count*align);
    }
    output.Flush(true);token.ThrowIfCancellationRequested();output.Close();File.Move(staging,outputWave,false);created=true;
    var encoding=sampleFormat switch{ReplayAudioSampleFormat.Pcm16=>"pcm_s16le",ReplayAudioSampleFormat.Pcm24=>"pcm_s24le",ReplayAudioSampleFormat.Pcm32=>"pcm_s32le",_=>"pcm_f32le"};
    return new(outputWave,frames,sampleRate,Channels,startMs,rate,hash,audible,bits,encoding,peak);
   }
  }
  finally{if(!created&&File.Exists(staging))File.Delete(staging);}
 }
 static bool WriteSample(Span<byte> destination,double value,ReplayAudioSampleFormat format)
 {
  switch(format)
  {
   case ReplayAudioSampleFormat.Pcm16:var s16=checked((short)Math.Clamp(Math.Round(value*32768,MidpointRounding.AwayFromZero),short.MinValue,short.MaxValue));BinaryPrimitives.WriteInt16LittleEndian(destination,s16);return s16!=0;
   case ReplayAudioSampleFormat.Pcm24:var s24=checked((int)Math.Clamp(Math.Round(value*8388608,MidpointRounding.AwayFromZero),-8388608,8388607));destination[0]=(byte)s24;destination[1]=(byte)(s24>>8);destination[2]=(byte)(s24>>16);return s24!=0;
   case ReplayAudioSampleFormat.Pcm32:var s32=checked((int)Math.Clamp(Math.Round(value*2147483648,MidpointRounding.AwayFromZero),int.MinValue,int.MaxValue));BinaryPrimitives.WriteInt32LittleEndian(destination,s32);return s32!=0;
   default:var f32=(float)value;BinaryPrimitives.WriteInt32LittleEndian(destination,BitConverter.SingleToInt32Bits(f32));return f32!=0;
  }
 }
}
