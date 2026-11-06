using System.Buffers.Binary;
using System.IO;
using System.Security.Cryptography;
namespace ValorantMvm;

sealed record NativeAudioWaveRenderResult(string WavePath,long Frames,int SampleRate,int Channels,int BitsPerSample,string WaveSha256,string ReplaySha256,string SessionSha256,string BankSha256,string CapturedEventsSha256,string ResolutionPolicyId,string ListenerPolicyId,NativeAudioRenderPlan Plan,double PeakAmplitude,long AudibleFrames,IReadOnlyList<string> ContributingEventIds,IReadOnlyList<NativeAudioDiagnostic> Diagnostics)
{internal double DurationSeconds=>Frames/(double)SampleRate;internal string? ListenerIdentity=>Plan.Listener?.Identity;}

// Preview chunks and lossless movie masters share this exact evaluator/writer. A source-native mix policy is explicit in the session.
static class NativeAudioWaveRenderer
{
 internal const int BlockFrames=4096;
 internal static Task<NativeAudioWaveRenderResult> RenderAsync(NativeReplayAudioSession session,NativeAudioRenderPlan plan,string newOutputPath,CancellationToken cancellationToken=default)
 {
  ArgumentNullException.ThrowIfNull(session);ArgumentNullException.ThrowIfNull(plan);
  return Task.Run(()=>Render(session,plan,newOutputPath,cancellationToken),cancellationToken);
 }
 static NativeAudioWaveRenderResult Render(NativeReplayAudioSession session,NativeAudioRenderPlan plan,string outputPath,CancellationToken token)
 {
  token.ThrowIfCancellationRequested();
  if(plan.ExactOutputFrames<=0||plan.OutputSampleRate is <8000 or >192000)throw new ArgumentOutOfRangeException(nameof(plan),"Native audio output clock is invalid.");
  var dataBytes=checked(plan.ExactOutputFrames*8);
  // Float WAV includes fmt, fact and data chunks. Refuse before allocating or evaluating any samples.
  if(dataBytes>uint.MaxValue-48L)throw new InvalidDataException("The native audio master exceeds RIFF's size limit.");
  _=session.EvaluateBlock(plan,0,0); // Validate the entire plan before creating any file.
  outputPath=Path.GetFullPath(outputPath);if(File.Exists(outputPath))throw new IOException("The native audio output already exists.");
  Directory.CreateDirectory(Path.GetDirectoryName(outputPath)!);
  var staging=outputPath+".partial-"+Guid.NewGuid().ToString("N");var published=false;
  try
  {
   using var hash=IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
   using(var output=new FileStream(staging,FileMode.CreateNew,FileAccess.Write,FileShare.None,64*1024,FileOptions.SequentialScan))
   {
    Span<byte> header=stackalloc byte[56];header.Clear();"RIFF"u8.CopyTo(header);BinaryPrimitives.WriteUInt32LittleEndian(header[4..],checked((uint)(dataBytes+48)));"WAVEfmt "u8.CopyTo(header[8..]);BinaryPrimitives.WriteUInt32LittleEndian(header[16..],16);BinaryPrimitives.WriteUInt16LittleEndian(header[20..],3);BinaryPrimitives.WriteUInt16LittleEndian(header[22..],2);BinaryPrimitives.WriteInt32LittleEndian(header[24..],plan.OutputSampleRate);BinaryPrimitives.WriteInt32LittleEndian(header[28..],checked(plan.OutputSampleRate*8));BinaryPrimitives.WriteUInt16LittleEndian(header[32..],8);BinaryPrimitives.WriteUInt16LittleEndian(header[34..],32);"fact"u8.CopyTo(header[36..]);BinaryPrimitives.WriteUInt32LittleEndian(header[40..],4);BinaryPrimitives.WriteUInt32LittleEndian(header[44..],checked((uint)plan.ExactOutputFrames));"data"u8.CopyTo(header[48..]);BinaryPrimitives.WriteUInt32LittleEndian(header[52..],checked((uint)dataBytes));output.Write(header);hash.AppendData(header);
    var bytes=new byte[BlockFrames*8];var contributors=new HashSet<string>(StringComparer.Ordinal);var diagnostics=new HashSet<(string EventId,string Code)>();long audible=0;double peak=0;
    for(long first=0;first<plan.ExactOutputFrames;first+=BlockFrames)
    {
     token.ThrowIfCancellationRequested();var count=(int)Math.Min(BlockFrames,plan.ExactOutputFrames-first);var block=session.EvaluateBlock(plan,first,count);token.ThrowIfCancellationRequested();
     if(block.InterleavedStereo.Length!=count*2)throw new InvalidDataException("Native audio evaluator returned an invalid block length.");
     foreach(var id in block.ContributingEventIds)contributors.Add(id);foreach(var diagnostic in block.Diagnostics)diagnostics.Add((diagnostic.EventId,diagnostic.Code));
     for(var frame=0;frame<count;frame++)
     {
      var audibleFrame=false;
      for(var channel=0;channel<2;channel++)
      {
       var sample=block.InterleavedStereo[frame*2+channel];
       if(!double.IsFinite(sample)||Math.Abs(sample)>float.MaxValue)throw new InvalidDataException("Native audio contains a sample that cannot be represented as finite Float32.");
       peak=Math.Max(peak,Math.Abs(sample));var encoded=(float)sample;audibleFrame|=encoded!=0;BinaryPrimitives.WriteInt32LittleEndian(bytes.AsSpan(frame*8+channel*4),BitConverter.SingleToInt32Bits(encoded));
      }
      if(audibleFrame)audible++;
     }
     output.Write(bytes,0,count*8);hash.AppendData(bytes.AsSpan(0,count*8));
    }
    output.Flush(true);token.ThrowIfCancellationRequested();output.Close();File.Move(staging,outputPath,false);published=true;
    var digest=Convert.ToHexString(hash.GetHashAndReset()).ToLowerInvariant();
    return new(outputPath,plan.ExactOutputFrames,plan.OutputSampleRate,2,32,digest,session.ReplaySha256,session.ManifestSha256,session.BankSha256,session.CapturedEventsSha256,session.ResolutionPolicyId,plan.Listener is null?session.ListenerPolicyId:NativeAudioAudibility.PolicyId,plan,peak,audible,Array.AsReadOnly(contributors.Order(StringComparer.Ordinal).ToArray()),Array.AsReadOnly(diagnostics.OrderBy(d=>d.EventId,StringComparer.Ordinal).ThenBy(d=>d.Code,StringComparer.Ordinal).Select(d=>new NativeAudioDiagnostic(d.EventId,d.Code)).ToArray()));
   }
  }
  finally{if(!published&&File.Exists(staging))File.Delete(staging);}
 }
}
