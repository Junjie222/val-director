using System.Buffers.Binary;
using System.IO;
using System.Security.Cryptography;
namespace ValorantMvm;

sealed record ReplayAudioMixResult(string WavePath,long Frames,int SampleRate,int Channels,long SourceStartMs,double PlaybackRate,string SourceSha256,long AudibleFrames)
{public double DurationSeconds=>Frames/(double)SampleRate;}

static class ReplayAudioMixer
{
 internal const int SampleRate=48_000,Channels=2;
 // Render [startMs,endMs); exactDurationSeconds should be videoFrameCount/fps so audio matches its encoded duration.
 // Playback-rate changes alter pitch as well as duration, consistently with source-time resampling.
 internal static Task<ReplayAudioMixResult?> RenderWaveAsync(ReplayAudioTrack? track,string outputWave,long startMs,long endMs,double playbackRate=1,double? exactDurationSeconds=null,CancellationToken cancellationToken=default)
 {
  if(track is null||!track.Enabled)return Task.FromResult<ReplayAudioMixResult?>(null);
  var snapshot=track.Copy();ReplayAudioTrack.Validate(snapshot);
  return Task.Run<ReplayAudioMixResult?>(()=>Render(snapshot,outputWave,startMs,endMs,playbackRate,exactDurationSeconds,cancellationToken),cancellationToken);
 }
 static ReplayAudioMixResult Render(ReplayAudioTrack track,string outputWave,long startMs,long endMs,double rate,double? exactDuration,CancellationToken token)
 {
  if(startMs<0||endMs<=startMs||!double.IsFinite(rate)||rate is <.1 or >4)throw new ArgumentOutOfRangeException(nameof(startMs),"Audio work area/rate is invalid.");
  var duration=exactDuration??(endMs-startMs)/1000.0/rate;
  if(!double.IsFinite(duration)||duration<=0||duration>14_400)throw new ArgumentOutOfRangeException(nameof(exactDuration),"Audio exports are limited to four hours.");
  var frames=checked((long)Math.Ceiling(duration*SampleRate));var bytes=checked(frames*4);
  if(bytes>uint.MaxValue-36)throw new InvalidDataException("This WAV export exceeds RIFF's size limit.");
  outputWave=Path.GetFullPath(outputWave);if(File.Exists(outputWave))throw new IOException("The audio output already exists.");
  var staging=outputWave+".partial-"+Guid.NewGuid().ToString("N");var created=false;
  try
  {
   token.ThrowIfCancellationRequested();string hash;
   using(var source=new FileStream(track.FilePath,FileMode.Open,FileAccess.Read,FileShare.Read)){hash=Convert.ToHexString(SHA256.HashData(source)).ToLowerInvariant();}
   if(track.Sha256 is { } expected&&hash!=expected)throw new InvalidDataException("The soundtrack file changed since it was attached. Attach it again before rendering.");
   using var wave=ReplayAudioWave.Open(track.FilePath);using(var output=new FileStream(staging,FileMode.CreateNew,FileAccess.Write,FileShare.None,64*1024,FileOptions.SequentialScan))
   {
    Span<byte> header=stackalloc byte[44];header.Clear();"RIFF"u8.CopyTo(header);BinaryPrimitives.WriteUInt32LittleEndian(header[4..],checked((uint)bytes+36));"WAVEfmt "u8.CopyTo(header[8..]);BinaryPrimitives.WriteInt32LittleEndian(header[16..],16);BinaryPrimitives.WriteInt16LittleEndian(header[20..],1);BinaryPrimitives.WriteInt16LittleEndian(header[22..],Channels);BinaryPrimitives.WriteInt32LittleEndian(header[24..],SampleRate);BinaryPrimitives.WriteInt32LittleEndian(header[28..],SampleRate*4);BinaryPrimitives.WriteInt16LittleEndian(header[32..],4);BinaryPrimitives.WriteInt16LittleEndian(header[34..],16);"data"u8.CopyTo(header[36..]);BinaryPrimitives.WriteUInt32LittleEndian(header[40..],(uint)bytes);output.Write(header);
    var block=new byte[4096*4];long audible=0;
    for(long first=0;first<frames;first+=4096)
    {
     token.ThrowIfCancellationRequested();var count=(int)Math.Min(4096,frames-first);
     for(var i=0;i<count;i++)
     {
      var replayTime=startMs+(first+i)*1000.0/SampleRate*rate;
      var sample=replayTime>=endMs?(0.0,0.0):wave.Sample((replayTime-track.ReplayStartMs)*wave.SampleRate/1000);
      var l=ConvertSample(sample.Item1*track.Gain);var r=ConvertSample(sample.Item2*track.Gain);if(l!=0||r!=0)audible++;
      BinaryPrimitives.WriteInt16LittleEndian(block.AsSpan(i*4),l);BinaryPrimitives.WriteInt16LittleEndian(block.AsSpan(i*4+2),r);
     }
     output.Write(block,0,count*4);
    }
    output.Flush(true);token.ThrowIfCancellationRequested();output.Close();File.Move(staging,outputWave,false);created=true;
    return new(outputWave,frames,SampleRate,Channels,startMs,rate,hash,audible);
   }
  }
  finally{if(!created&&File.Exists(staging))File.Delete(staging);}
 }
 static short ConvertSample(double v)=>checked((short)Math.Clamp(Math.Round(v*32768,MidpointRounding.AwayFromZero),short.MinValue,short.MaxValue));
}
