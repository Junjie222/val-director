using System.Buffers.Binary;
namespace ValorantMvm;

// Screen sound in movie renders: muted unless a screen's "Include sound in movie renders" is on. Each sounding screen's media audio
// (extracted once by ffmpeg) plays at the media's timing (start, speed, loop), times its volume, while the screen is visible and keyed
// on (sampled every 10 ms), summed over the render's own audio (attached recording or original replay sounds) into one float WAV whose
// sample i is replay time start + i/48 kHz (the same clock as those mixes).
static class ScreenAudio
{
 internal const int SampleRate=48_000;
 internal static bool Wanted(IReadOnlyList<SceneObject>? objects)=>objects?.Any(o=>o.Screen is {Audio:true,Media:not null,IsImage:false}&&o.Screen.Volume>0)==true;
 internal sealed record Result(string WavePath,long Frames,int Screens,long AudibleFrames,double Peak,string[] MediaSha256);
 internal static Result? Mix(IReadOnlyList<SceneObject>? objects,Func<long,CompositionSettings> at,string? baseWave,string output,long startMs,long frames,CancellationToken token=default)
 {
  var sounding=new List<(string Id,ScreenSettings S,ReplayAudioWave Wave,double Duration)>();
  try
  {
   foreach(var o in objects??[])
   {
    if(o.Screen is not {Audio:true,Media:not null,IsImage:false} s||s.Volume<=0)continue;var path=ScreenMedia.Resolve(s.Media,s.MediaSha256);if(path is null)continue;
    var video=ScreenMedia.Probe(path);var wave=ScreenMedia.AudioWave(path,s.MediaSha256!);if(wave is null)continue;sounding.Add((o.Id,s,ReplayAudioWave.Open(wave),video.DurationSeconds));
   }
   if(sounding.Count==0)return null;
   output=Path.GetFullPath(output);if(File.Exists(output))throw new IOException("The audio output already exists.");if(frames<=0||frames>14_400L*SampleRate)throw new ArgumentOutOfRangeException(nameof(frames));
   using var under=baseWave is null?null:ReplayAudioWave.Open(baseWave);
   // Visibility and keyed power per 10 ms of replay time.
   var gates=new Dictionary<long,HashSet<string>>();HashSet<string> Live(double ms){var bucket=(long)Math.Floor(ms/10);if(gates.TryGetValue(bucket,out var g))return g;if(gates.Count>4096)gates.Clear();var c=at(bucket*10);g=[..(c.Objects??[]).Where(o=>!o.Hidden&&o.Screen is {On:true}).Select(o=>o.Id)];gates[bucket]=g;return g;}
   var staging=output+".partial-"+Guid.NewGuid().ToString("N");var bytes=checked(frames*8);long audible=0;double peak=0;
   try
   {
    using(var file=new FileStream(staging,FileMode.CreateNew,FileAccess.Write,FileShare.None,64*1024))
    {
     Span<byte> header=stackalloc byte[44];"RIFF"u8.CopyTo(header);BinaryPrimitives.WriteUInt32LittleEndian(header[4..],checked((uint)bytes+36));"WAVEfmt "u8.CopyTo(header[8..]);BinaryPrimitives.WriteInt32LittleEndian(header[16..],16);BinaryPrimitives.WriteInt16LittleEndian(header[20..],3);BinaryPrimitives.WriteInt16LittleEndian(header[22..],2);BinaryPrimitives.WriteInt32LittleEndian(header[24..],SampleRate);BinaryPrimitives.WriteInt32LittleEndian(header[28..],SampleRate*8);BinaryPrimitives.WriteInt16LittleEndian(header[32..],8);BinaryPrimitives.WriteInt16LittleEndian(header[34..],32);"data"u8.CopyTo(header[36..]);BinaryPrimitives.WriteUInt32LittleEndian(header[40..],(uint)bytes);file.Write(header);
     var block=new byte[4096*8];
     for(long first=0;first<frames;first+=4096)
     {
      token.ThrowIfCancellationRequested();var count=(int)Math.Min(4096,frames-first);
      for(var i=0;i<count;i++)
      {
       var n=first+i;var ms=startMs+n*1000.0/SampleRate;double l=0,r=0;
       if(under is not null){var b=under.Sample(n*(double)under.SampleRate/SampleRate);l=b.Left;r=b.Right;}
       var live=Live(ms);foreach(var (id,s,wave,duration) in sounding){if(!live.Contains(id)||ScreenTiming.AudioSeconds(s,ms,duration) is not { } t)continue;var a=wave.Sample(t*wave.SampleRate);l+=a.Left*s.Volume;r+=a.Right*s.Volume;}
       BinaryPrimitives.WriteInt32LittleEndian(block.AsSpan(i*8),BitConverter.SingleToInt32Bits((float)l));BinaryPrimitives.WriteInt32LittleEndian(block.AsSpan(i*8+4),BitConverter.SingleToInt32Bits((float)r));
       if(l!=0||r!=0)audible++;peak=Math.Max(peak,Math.Max(Math.Abs(l),Math.Abs(r)));
      }
      file.Write(block,0,count*8);
     }
     file.Flush(true);
    }
    File.Move(staging,output,false);
   }
   finally{if(File.Exists(staging))File.Delete(staging);}
   return new(output,frames,sounding.Count,audible,peak,[..sounding.Select(x=>x.S.MediaSha256!)]);
  }
  finally{foreach(var s in sounding)s.Wave.Dispose();}
 }
}
