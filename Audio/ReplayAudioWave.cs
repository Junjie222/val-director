using System.Buffers.Binary;
using System.IO;
using System.Security.Cryptography;
namespace ValorantMvm;

// Bounded RIFF/WAVE reader: mono/stereo PCM 8/16/24/32-bit and IEEE float 32-bit.
// No codec download, shell command or attempt to decode protected game banks.
sealed class ReplayAudioWave:IDisposable
{
 readonly FileStream stream;readonly int bytesPerSample,format;readonly long dataOffset;readonly byte[] cache;long cacheStart=-1;int cacheFrames;
 internal int SampleRate {get;}internal int Channels {get;}internal int BitsPerSample {get;}internal int BlockAlign {get;}internal long Frames {get;}
 internal double DurationSeconds=>Frames/(double)SampleRate;
 // Hash the same open, read-shared handle used for samples; do not validate one path opening and decode another.
 internal string ComputeSha256()
 {
  var position=stream.Position;try{stream.Position=0;return Convert.ToHexString(SHA256.HashData(stream)).ToLowerInvariant();}finally{stream.Position=position;}
 }
 ReplayAudioWave(FileStream file,int rate,int channels,int bits,int encoding,int align,long offset,long bytes)
 {stream=file;SampleRate=rate;Channels=channels;BitsPerSample=bits;format=encoding;BlockAlign=align;bytesPerSample=bits/8;dataOffset=offset;Frames=bytes/align;cache=new byte[align*8192];}
 internal static ReplayAudioWave Open(string path)
 {
  var file=new FileStream(path,FileMode.Open,FileAccess.Read,FileShare.Read,64*1024,FileOptions.RandomAccess);
  try
  {
   if(file.Length<44||file.Length>4_294_967_303L)throw new InvalidDataException("Use a RIFF WAV audio file smaller than 4 GiB.");
   Span<byte> header=stackalloc byte[12];file.ReadExactly(header);
   if(!header[..4].SequenceEqual("RIFF"u8)||!header[8..12].SequenceEqual("WAVE"u8))throw new InvalidDataException("Audio must be a PCM or float WAV file.");
   var end=Math.Min(file.Length,BinaryPrimitives.ReadUInt32LittleEndian(header[4..])+8L);int rate=0,channels=0,bits=0,format=0,align=0;long data=-1,size=0;int chunks=0;
   Span<byte> chunk=stackalloc byte[8];
   while(file.Position+8<=end)
   {
    if(++chunks>4096)throw new InvalidDataException("The WAV file has too many chunks.");
    file.ReadExactly(chunk);var count=BinaryPrimitives.ReadUInt32LittleEndian(chunk[4..]);var at=file.Position;
    if(count>end-at)throw new InvalidDataException("The WAV file is truncated.");
    if(chunk[..4].SequenceEqual("fmt "u8))
    {
     if(count<16||count>65536)throw new InvalidDataException("Unsupported WAV format chunk.");
     var bytes=new byte[count];file.ReadExactly(bytes);format=BinaryPrimitives.ReadUInt16LittleEndian(bytes);channels=BinaryPrimitives.ReadUInt16LittleEndian(bytes.AsSpan(2));rate=BinaryPrimitives.ReadInt32LittleEndian(bytes.AsSpan(4));align=BinaryPrimitives.ReadUInt16LittleEndian(bytes.AsSpan(12));bits=BinaryPrimitives.ReadUInt16LittleEndian(bytes.AsSpan(14));
     if(format==0xfffe)
     {
      if(count<40||BinaryPrimitives.ReadUInt16LittleEndian(bytes.AsSpan(16))<22)throw new InvalidDataException("Unsupported extensible WAV format.");
      // Standard KSDATAFORMAT_SUBTYPE_PCM / IEEE_FLOAT only; reject arbitrary GUIDs.
      ReadOnlySpan<byte> tail=[0,0,0x10,0,0x80,0,0,0xaa,0,0x38,0x9b,0x71];
      if(!bytes.AsSpan(28,12).SequenceEqual(tail))throw new InvalidDataException("Unsupported WAV codec.");
      format=BinaryPrimitives.ReadInt32LittleEndian(bytes.AsSpan(24));
      var valid=BinaryPrimitives.ReadUInt16LittleEndian(bytes.AsSpan(18));if(valid!=0&&valid!=bits)throw new InvalidDataException("WAV valid bits must match its sample container.");
     }
    }
    else if(chunk[..4].SequenceEqual("data"u8)&&data<0){data=at;size=count;}
    file.Position=at+count+(count&1);
   }
   if(data<0||size==0||channels is <1 or >2||rate is <8000 or >192000||bits is not (8 or 16 or 24 or 32)||align!=channels*(bits/8)||size%align!=0||format is not (1 or 3)||format==3&&bits!=32)throw new InvalidDataException("Use mono/stereo PCM 8/16/24/32-bit or float 32-bit WAV audio (8–192 kHz).");
   return new(file,rate,channels,bits,format,align,data,size);
  }
  catch{file.Dispose();throw;}
 }
 internal (double Left,double Right) Sample(double frame)
 {
  if(!double.IsFinite(frame)||frame<0||frame>=Frames)return (0,0);
  var a=(long)Math.Floor(frame);var fraction=frame-a;var left=At(a,0);var right=Channels==1?left:At(a,1);
  if(fraction<=0)return(left,right);
  // Extend the last valid sample to the end of its frame; samples outside the file are silent.
  var b=Math.Min(a+1,Frames-1);var nextLeft=At(b,0);var nextRight=Channels==1?nextLeft:At(b,1);
  return(left+(nextLeft-left)*fraction,right+(nextRight-right)*fraction);
 }
 double At(long frame,int channel)
 {
  if(cacheStart<0||frame<cacheStart||frame>=cacheStart+cacheFrames)
  {cacheStart=frame;cacheFrames=(int)Math.Min(8192,Frames-frame);stream.Position=dataOffset+frame*BlockAlign;stream.ReadExactly(cache.AsSpan(0,cacheFrames*BlockAlign));}
  var at=checked((int)(frame-cacheStart)*BlockAlign+channel*bytesPerSample);var s=cache.AsSpan(at,bytesPerSample);double sample;
  if(format==3)sample=BitConverter.Int32BitsToSingle(BinaryPrimitives.ReadInt32LittleEndian(s));
  else sample=BitsPerSample switch{8=>(s[0]-128)/128.0,16=>BinaryPrimitives.ReadInt16LittleEndian(s)/32768.0,24=>((s[0]|s[1]<<8|s[2]<<16)<<8>>8)/8388608.0,32=>BinaryPrimitives.ReadInt32LittleEndian(s)/2147483648.0,_=>0};
  // Float WAV can carry mix headroom above unity. Keep finite source precision until the chosen output quantizer.
  return double.IsFinite(sample)?sample:0;
 }
 public void Dispose()=>stream.Dispose();
}
