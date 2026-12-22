using System.Buffers.Binary;
using System.IO;
using System.Runtime.InteropServices;
namespace ValorantMvm;

// Turns any sound file Windows can play (MP3, M4A/AAC, FLAC, WMA, WAV of any width) into a 16-bit stereo or mono WAV through Media Foundation,
// at the file's own sample rate. More than two channels are folded down to stereo.
static class MediaDecode
{
 const uint Version=0x00020070,FirstAudio=0xFFFFFFFD,AllStreams=0xFFFFFFFE;const int EndOfStream=2,TypeChanged=0x20;internal const double MaxSeconds=3600;
 static readonly Guid Major=new("48eba18e-f8c9-4687-bf11-0a74c9f96a8f"),Sub=new("f7e34c9a-42e8-4714-b74b-cb29d72c35e5"),Audio=new("73647561-0000-0010-8000-00aa00389b71"),Pcm=new("00000001-0000-0010-8000-00aa00389b71"),Float=new("00000003-0000-0010-8000-00aa00389b71"),
  Channels=new("37e48bf5-645e-4c5b-89de-ada9e29b696a"),Rate=new("5faeeae7-0290-4c31-9e8a-c534f68d9dba"),Bits=new("f2deb57f-40fa-4764-aa33-ed4f2d1ff669");
 [DllImport("mfplat.dll",ExactSpelling=true)] static extern int MFStartup(uint version,uint flags);
 [DllImport("mfplat.dll",ExactSpelling=true)] static extern int MFShutdown();
 [DllImport("mfplat.dll",ExactSpelling=true)] static extern int MFCreateMediaType(out IMFMediaType type);
 [DllImport("mfreadwrite.dll",ExactSpelling=true)] static extern int MFCreateSourceReaderFromURL([MarshalAs(UnmanagedType.LPWStr)] string url,IntPtr attributes,out IMFSourceReader reader);
 // Interface slots in order; the ones this file never calls are only placeholders.
 [ComImport,Guid("44ae0fa8-ea31-4109-8d2e-4cae4997c555"),InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
 interface IMFMediaType
 {
  void GetItem();void GetItemType();void CompareItem();void Compare();[PreserveSig] int GetUINT32(in Guid key,out int value);void GetUINT64();void GetDouble();[PreserveSig] int GetGUID(in Guid key,out Guid value);void GetStringLength();void GetString();void GetAllocatedString();void GetBlobSize();void GetBlob();void GetAllocatedBlob();void GetUnknown();
  void SetItem();void DeleteItem();void DeleteAllItems();void SetUINT32();void SetUINT64();void SetDouble();[PreserveSig] int SetGUID(in Guid key,in Guid value);
 }
 [ComImport,Guid("c40a00f2-b93a-4d80-ae8c-5a1c634f58e4"),InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
 interface IMFSample
 {
  void A0();void A1();void A2();void A3();void A4();void A5();void A6();void A7();void A8();void A9();void A10();void A11();void A12();void A13();void A14();void A15();void A16();void A17();void A18();void A19();void A20();void A21();void A22();void A23();void A24();void A25();void A26();void A27();void A28();void A29();
  void GetSampleFlags();void SetSampleFlags();void GetSampleTime();void SetSampleTime();void GetSampleDuration();void SetSampleDuration();void GetBufferCount();void GetBufferByIndex();[PreserveSig] int ConvertToContiguousBuffer(out IMFMediaBuffer buffer);
 }
 [ComImport,Guid("045fa593-8799-42b8-bc8d-8968c6453507"),InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
 interface IMFMediaBuffer{[PreserveSig] int Lock(out IntPtr data,out int max,out int current);[PreserveSig] int Unlock();}
 [ComImport,Guid("70ae66f2-c809-4e4f-8915-bdcb406b7993"),InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
 interface IMFSourceReader
 {
  void GetStreamSelection();[PreserveSig] int SetStreamSelection(uint stream,[MarshalAs(UnmanagedType.Bool)] bool on);void GetNativeMediaType();[PreserveSig] int GetCurrentMediaType(uint stream,out IMFMediaType type);[PreserveSig] int SetCurrentMediaType(uint stream,IntPtr reserved,IMFMediaType type);void SetCurrentPosition();
  [PreserveSig] int ReadSample(uint stream,uint control,out uint actual,out int flags,out long time,out IMFSample? sample);
 }
 static void Free(object? com){if(com is not null&&Marshal.IsComObject(com))Marshal.ReleaseComObject(com);}
 static Exception Unreadable(string path,int code)=>new InvalidDataException($"Windows cannot decode {Path.GetFileName(path)} (0x{code:X8}). Use an MP3, M4A, FLAC or WAV file.");
 // Writes `wave` (which must not exist) and returns its length in seconds. Runs on a worker thread.
 internal static double ToWave(string source,string wave,CancellationToken token)
 {
  if(!File.Exists(source))throw new FileNotFoundException("The song file is missing: "+source,source);int hr;try{hr=MFStartup(Version,1);}catch(DllNotFoundException error){throw new InvalidDataException("This Windows has no Media Foundation, so only WAV files can be used.",error);}
  if(hr<0)throw Unreadable(source,hr);IMFSourceReader? reader=null;IMFMediaType? wanted=null,actual=null;var staging=wave+".partial-"+Guid.NewGuid().ToString("N");
  try
  {
   if((hr=MFCreateSourceReaderFromURL(source,IntPtr.Zero,out reader))<0)throw Unreadable(source,hr);_=reader.SetStreamSelection(AllStreams,false);if((hr=reader.SetStreamSelection(FirstAudio,true))<0)throw new InvalidDataException(Path.GetFileName(source)+" has no sound in it.");
   MFCreateMediaType(out wanted);wanted.SetGUID(Major,Audio);wanted.SetGUID(Sub,Float);hr=reader.SetCurrentMediaType(FirstAudio,IntPtr.Zero,wanted);if(hr<0){wanted.SetGUID(Sub,Pcm);hr=reader.SetCurrentMediaType(FirstAudio,IntPtr.Zero,wanted);}if(hr<0)throw Unreadable(source,hr);
   (int Channels,int Rate,int Bits,bool Float) Format(){Free(actual);if((hr=reader.GetCurrentMediaType(FirstAudio,out actual))<0)throw Unreadable(source,hr);_=actual.GetUINT32(Channels,out var c);_=actual.GetUINT32(Rate,out var r);_=actual.GetUINT32(Bits,out var b);_=actual.GetGUID(Sub,out var s);if(c is <1 or >16||r is <8000 or >192000||s!=Float&&s!=Pcm||(s==Float?b!=32:b is not (8 or 16 or 24 or 32)))throw Unreadable(source,0);return(c,r,b,s==Float);}
   var format=Format();var outputs=Math.Min(2,format.Channels);long frames=0;
   using(var file=new FileStream(staging,FileMode.CreateNew,FileAccess.Write,FileShare.None,256*1024))
   {
    file.Write(new byte[44]);var raw=Array.Empty<byte>();var packed=Array.Empty<byte>();
    while(true)
    {
     token.ThrowIfCancellationRequested();if((hr=reader.ReadSample(FirstAudio,0,out _,out var flags,out _,out var sample))<0){Free(sample);throw Unreadable(source,hr);}
     if((flags&TypeChanged)!=0){var next=Format();if(next.Channels!=format.Channels||next.Rate!=format.Rate){Free(sample);throw new InvalidDataException(Path.GetFileName(source)+" changes its sound format part way. Save it again as WAV or MP3.");}format=next;}
     if(sample is not null)
     {
      try
      {
       if((hr=sample.ConvertToContiguousBuffer(out var buffer))<0)throw Unreadable(source,hr);
       try
       {
        if((hr=buffer.Lock(out var data,out _,out var bytes))<0)throw Unreadable(source,hr);try{if(raw.Length<bytes)raw=new byte[bytes];Marshal.Copy(data,raw,0,bytes);}finally{buffer.Unlock();}
        var align=format.Channels*format.Bits/8;var count=bytes/align;if(packed.Length<count*outputs*2)packed=new byte[count*outputs*2];
        for(var i=0;i<count;i++)
        {
         double At(int c)=>c<format.Channels?Sample(raw.AsSpan(i*align+c*format.Bits/8),format.Bits,format.Float):0;double l=At(0),r=outputs==2?At(1):0;
         if(format.Channels>2){var centre=At(2)*.7071;l=(l+centre+At(4)*.7071)/2.4142;r=(r+centre+At(5)*.7071)/2.4142;}
         BinaryPrimitives.WriteInt16LittleEndian(packed.AsSpan(i*outputs*2),Short(l));if(outputs==2)BinaryPrimitives.WriteInt16LittleEndian(packed.AsSpan(i*4+2),Short(r));
        }
        file.Write(packed,0,count*outputs*2);frames+=count;if(frames>MaxSeconds*format.Rate)throw new InvalidDataException("Songs can be up to an hour long.");
       }
       finally{Free(buffer);}
      }
      finally{Free(sample);}
     }
     if((flags&EndOfStream)!=0)break;
    }
    if(frames==0)throw new InvalidDataException(Path.GetFileName(source)+" has no sound in it.");var dataBytes=checked((uint)(frames*outputs*2));Span<byte> head=stackalloc byte[44];
    "RIFF"u8.CopyTo(head);BinaryPrimitives.WriteUInt32LittleEndian(head[4..],dataBytes+36);"WAVEfmt "u8.CopyTo(head[8..]);BinaryPrimitives.WriteInt32LittleEndian(head[16..],16);BinaryPrimitives.WriteInt16LittleEndian(head[20..],1);BinaryPrimitives.WriteInt16LittleEndian(head[22..],(short)outputs);BinaryPrimitives.WriteInt32LittleEndian(head[24..],format.Rate);
    BinaryPrimitives.WriteInt32LittleEndian(head[28..],format.Rate*outputs*2);BinaryPrimitives.WriteInt16LittleEndian(head[32..],(short)(outputs*2));BinaryPrimitives.WriteInt16LittleEndian(head[34..],16);"data"u8.CopyTo(head[36..]);BinaryPrimitives.WriteUInt32LittleEndian(head[40..],dataBytes);file.Position=0;file.Write(head);
   }
   File.Move(staging,wave,false);return frames/(double)format.Rate;
  }
  finally{Free(actual);Free(wanted);Free(reader);_=MFShutdown();if(File.Exists(staging))File.Delete(staging);}
 }
 static short Short(double v)=>(short)Math.Clamp(Math.Round(v*32767),-32768,32767);
 static double Sample(ReadOnlySpan<byte> s,int bits,bool real)=>real?BinaryPrimitives.ReadSingleLittleEndian(s):bits switch{8=>(s[0]-128)/128d,16=>BinaryPrimitives.ReadInt16LittleEndian(s)/32768d,24=>((s[0]|s[1]<<8|s[2]<<16)<<8>>8)/8388608d,_=>BinaryPrimitives.ReadInt32LittleEndian(s)/2147483648d};
}
