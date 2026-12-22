using System.Buffers.Binary;
using System.IO;
using System.Runtime.InteropServices;
namespace ValorantMvm;

// Writes H.264 + AAC MP4 movies with the encoder that comes with Windows, so movie export works before anyone has found an ffmpeg.
// Frames are converted here to 4:2:0 Rec.709 with left-sited chroma, the same choice the ffmpeg path makes. Everything runs on worker threads.
sealed class SystemMovie : IDisposable
{
 const uint Version=0x00020070,FirstVideo=0xFFFFFFFC,FirstAudio=0xFFFFFFFD,AllStreams=0xFFFFFFFE;const int EndOfStream=2;internal const int AudioRate=48_000,Quality=92;
 static Guid Media(uint code)=>new(code,0,0x10,0x80,0,0,0xaa,0,0x38,0x9b,0x71);
 static readonly Guid Major=new("48eba18e-f8c9-4687-bf11-0a74c9f96a8f"),Sub=new("f7e34c9a-42e8-4714-b74b-cb29d72c35e5"),Video=Media(0x73646976),Audio=Media(0x73647561),H264=Media(0x34363248),Nv12=Media(0x3231564e),Aac=Media(0x1610),Pcm=Media(1),
  Bitrate=new("20332624-fb0d-4d9e-bd0d-cbf6786c102e"),Interlace=new("e2724bb8-e676-4806-b4b2-a8d6efb44ccd"),Size=new("1652c33d-d6b2-4012-b834-72030849a37d"),Rate=new("c459a2e8-3d2c-4e44-b132-fee5156c7bb0"),Aspect=new("c6376a1e-8d0a-4027-be45-6d9a0ad39bb6"),Profile=new("ad76a80b-2d5c-4e0b-b375-64e520137036"),
  Primaries=new("dbfbe4d7-0740-4ee0-8192-850ab0e21935"),Transfer=new("5fb0fce9-be5c-4935-a811-ec838f8eed93"),Matrix=new("3e23d450-2c75-4d25-a00e-b91670d12327"),Range=new("c21b8ee5-b956-4071-8daf-325edf5cab11"),Siting=new("65df2370-c773-4c33-aa64-843e068efb0c"),
  Channels=new("37e48bf5-645e-4c5b-89de-ada9e29b696a"),SamplesPerSecond=new("5faeeae7-0290-4c31-9e8a-c534f68d9dba"),SampleBits=new("f2deb57f-40fa-4764-aa33-ed4f2d1ff669"),BytesPerSecond=new("1aab75c8-cfef-451c-ab95-ac034b8e1731"),Align=new("322de230-9eeb-43bd-ab7a-ff412251541d"),
  Hardware=new("a634a91c-822b-41b9-a494-4de4643612b0"),RateMode=new("1c0608e9-370c-4710-8a58-cb6181c42423"),RateQuality=new("fcbf57a3-7ea5-4b0c-9644-69b40c39c391"),BFrames=new("8d390aac-dc5c-4200-b57f-814d04babab2"),Encoders=new("f79eac7d-e545-4387-bdee-d647d7bde42a");
 [DllImport("mfplat.dll",ExactSpelling=true)] static extern int MFStartup(uint version,uint flags);
 [DllImport("mfplat.dll",ExactSpelling=true)] static extern int MFShutdown();
 [DllImport("mfplat.dll",ExactSpelling=true)] static extern int MFCreateMediaType(out IMFAttributes type);
 [DllImport("mfplat.dll",ExactSpelling=true)] static extern int MFCreateAttributes(out IMFAttributes attributes,uint size);
 [DllImport("mfplat.dll",ExactSpelling=true)] static extern int MFCreateSample(out IMFSample sample);
 [DllImport("mfplat.dll",ExactSpelling=true)] static extern int MFCreateMemoryBuffer(int bytes,out IMFMediaBuffer buffer);
 [DllImport("mfplat.dll",ExactSpelling=true)] static extern int MFTEnumEx(Guid category,uint flags,IntPtr input,in TypeInfo output,out IntPtr activates,out uint count);
 [DllImport("mfreadwrite.dll",ExactSpelling=true)] static extern int MFCreateSinkWriterFromURL([MarshalAs(UnmanagedType.LPWStr)] string url,IntPtr stream,IMFAttributes? attributes,out IMFSinkWriter writer);
 [DllImport("mfreadwrite.dll",ExactSpelling=true)] static extern int MFCreateSourceReaderFromURL([MarshalAs(UnmanagedType.LPWStr)] string url,IntPtr attributes,out IMFSourceReader reader);
 [StructLayout(LayoutKind.Sequential)] readonly struct TypeInfo(Guid major,Guid sub){readonly Guid a=major,b=sub;}
 // Interface slots in order; the ones this file never calls are only placeholders. A media type is a set of attributes and is only used as one.
 [ComImport,Guid("2cd2d921-c447-44a7-a13c-4adabfc247e3"),InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
 interface IMFAttributes
 {
  void GetItem();void GetItemType();void CompareItem();void Compare();[PreserveSig] int GetUINT32(in Guid key,out int value);[PreserveSig] int GetUINT64(in Guid key,out long value);void GetDouble();[PreserveSig] int GetGUID(in Guid key,out Guid value);void GetStringLength();void GetString();void GetAllocatedString();void GetBlobSize();void GetBlob();void GetAllocatedBlob();void GetUnknown();
  void SetItem();void DeleteItem();void DeleteAllItems();[PreserveSig] int SetUINT32(in Guid key,int value);[PreserveSig] int SetUINT64(in Guid key,long value);void SetDouble();[PreserveSig] int SetGUID(in Guid key,in Guid value);
 }
 [ComImport,Guid("c40a00f2-b93a-4d80-ae8c-5a1c634f58e4"),InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
 interface IMFSample
 {
  void A0();void A1();void A2();void A3();void A4();void A5();void A6();void A7();void A8();void A9();void A10();void A11();void A12();void A13();void A14();void A15();void A16();void A17();void A18();void A19();void A20();void A21();void A22();void A23();void A24();void A25();void A26();void A27();void A28();void A29();
  void GetSampleFlags();void SetSampleFlags();void GetSampleTime();[PreserveSig] int SetSampleTime(long time);[PreserveSig] int GetSampleDuration(out long time);[PreserveSig] int SetSampleDuration(long time);void GetBufferCount();void GetBufferByIndex();void ConvertToContiguousBuffer();[PreserveSig] int AddBuffer(IMFMediaBuffer buffer);
 }
 [ComImport,Guid("045fa593-8799-42b8-bc8d-8968c6453507"),InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
 interface IMFMediaBuffer{[PreserveSig] int Lock(out IntPtr data,out int max,out int current);[PreserveSig] int Unlock();void GetCurrentLength();[PreserveSig] int SetCurrentLength(int bytes);}
 [ComImport,Guid("3137f1cd-fe5e-4805-a5d8-fb477448cb3d"),InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
 interface IMFSinkWriter
 {
  [PreserveSig] int AddStream(IMFAttributes type,out int stream);[PreserveSig] int SetInputMediaType(int stream,IMFAttributes type,IMFAttributes? encoding);[PreserveSig] int BeginWriting();[PreserveSig] int WriteSample(int stream,IMFSample sample);
  void SendStreamTick();void PlaceMarker();void NotifyEndOfSegment();void Flush();[PreserveSig] int Finish();
 }
 [ComImport,Guid("70ae66f2-c809-4e4f-8915-bdcb406b7993"),InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
 interface IMFSourceReader
 {
  void GetStreamSelection();[PreserveSig] int SetStreamSelection(uint stream,[MarshalAs(UnmanagedType.Bool)] bool on);[PreserveSig] int GetNativeMediaType(uint stream,uint index,out IMFAttributes type);void GetCurrentMediaType();void SetCurrentMediaType();void SetCurrentPosition();
  [PreserveSig] int ReadSample(uint stream,uint control,out uint actual,out int flags,out long time,out IMFSample? sample);
 }
 static void Free(object? com){if(com is not null&&Marshal.IsComObject(com))Marshal.ReleaseComObject(com);}
 static void Ok(int code,string what){if(code<0)throw new IOException($"{what} (0x{code:X8}). Choose an image sequence, or locate ffmpeg in Setup.");}
 static void Start(){int code;try{code=MFStartup(Version,0);}catch(DllNotFoundException error){throw new IOException("This Windows has no media features. Add the Media Feature Pack, or locate ffmpeg in Setup.",error);}Ok(code,"Windows could not start its media features");}
 // Whether this Windows has an H.264 encoder at all. Editions without the media features have none.
 static readonly Lazy<bool> present=new(()=>
 {
  try{if(MFStartup(Version,0)<0)return false;}catch(DllNotFoundException){return false;}catch(EntryPointNotFoundException){return false;}
  try
  {
   if(MFTEnumEx(Encoders,0x47,IntPtr.Zero,new TypeInfo(Video,H264),out var list,out var count)<0)return false;
   for(var i=0;i<count;i++){var one=Marshal.ReadIntPtr(list,i*IntPtr.Size);if(one!=IntPtr.Zero)Marshal.Release(one);}
   if(list!=IntPtr.Zero)Marshal.FreeCoTaskMem(list);return count>0;
  }
  catch(EntryPointNotFoundException){return false;}
  finally{_=MFShutdown();}
 },LazyThreadSafetyMode.ExecutionAndPublication);
 internal static bool Available=>Environment.GetEnvironmentVariable("MVM_SYSTEM_ENCODER_OFF")!="1"&&present.Value;

 readonly IMFSinkWriter writer;readonly int width,height,videoStream,audioStream=-1;readonly VideoFrameRate fps;readonly bool full;readonly ReplayAudioWave? sound;byte[] planes;byte[] block=[];long samples;long frames;bool finished,disposed;
 // How the encoder was opened, for the check and the diagnostics.
 internal bool HardwareEncoder {get;}internal bool ConstantQuality {get;}
 internal double AudioSpeed {get;set;}=1;
 // `temporary` must not exist. The sound is written along with the frames, so its length follows the frames exactly.
 internal SystemMovie(string temporary,int width,int height,VideoFrameRate fps,bool full,string? audioPath)
 {
  this.width=width;this.height=height;this.fps=fps;this.full=full;planes=new byte[checked(width*height*3/2)];Start();
  try
  {
   if(audioPath is not null)sound=ReplayAudioWave.Open(audioPath);var last=0;
   // Windows' own encoder first: it is on every PC and gives the same picture everywhere. Larger pictures than it takes go to the graphics card.
   foreach(var (card,quality) in new[]{(false,true),(false,false),(true,true),(true,false)})
   {
    IMFSinkWriter? made=null;if(File.Exists(temporary))File.Delete(temporary);
    if((last=Open(temporary,card,quality,out made,out var v,out var a))>=0){writer=made!;videoStream=v;audioStream=a;HardwareEncoder=card;ConstantQuality=quality;return;}
    Free(made);
   }
   Ok(last,$"Windows cannot encode a {width} × {height} movie at {fps.Value:0.##} fps");throw new IOException("Windows has no usable H.264 encoder.");
  }
  catch{sound?.Dispose();if(File.Exists(temporary))try{File.Delete(temporary);}catch(IOException){}_=MFShutdown();throw;}
 }
 static long Pair(int high,int low)=>(long)high<<32|(uint)low;
 IMFAttributes VideoType(Guid format)
 {
  Ok(MFCreateMediaType(out var t),"Windows could not describe the movie");t.SetGUID(Major,Video);t.SetGUID(Sub,format);t.SetUINT32(Interlace,2);t.SetUINT64(Size,Pair(width,height));t.SetUINT64(Rate,Pair(fps.Numerator,fps.Denominator));t.SetUINT64(Aspect,Pair(1,1));
  t.SetUINT32(Primaries,2);t.SetUINT32(Transfer,5);t.SetUINT32(Matrix,1);t.SetUINT32(Range,full?1:2);t.SetUINT32(Siting,5);return t;
 }
 IMFAttributes AudioType(Guid format,int bytesPerSecond,int align)
 {
  Ok(MFCreateMediaType(out var t),"Windows could not describe the movie's sound");t.SetGUID(Major,Audio);t.SetGUID(Sub,format);t.SetUINT32(Channels,2);t.SetUINT32(SamplesPerSecond,AudioRate);t.SetUINT32(SampleBits,16);t.SetUINT32(BytesPerSecond,bytesPerSecond);t.SetUINT32(Align,align);return t;
 }
 int Open(string path,bool card,bool quality,out IMFSinkWriter? made,out int video,out int audio)
 {
  made=null;video=0;audio=-1;IMFAttributes? options=null,target=null,input=null,settings=null,voice=null,pcm=null;
  try
  {
   var code=MFCreateAttributes(out options,2);if(code<0)return code;options.SetUINT32(Hardware,card?1:0);
   if((code=MFCreateSinkWriterFromURL(path,IntPtr.Zero,options,out var writer))<0)return code;made=writer;
   target=VideoType(H264);target.SetUINT32(Profile,100);target.SetUINT32(Bitrate,(int)Math.Clamp(width*(double)height*fps.Value*.16,4e6,240e6));if((code=writer.AddStream(target,out video))<0)return code;
   if(quality){MFCreateAttributes(out settings,3);settings.SetUINT32(RateMode,3);settings.SetUINT32(RateQuality,Quality);settings.SetUINT32(BFrames,0);}
   input=VideoType(Nv12);if((code=writer.SetInputMediaType(video,input,settings))<0)return code;
   if(sound is not null)
   {
    voice=AudioType(Aac,24_000,1);if((code=writer.AddStream(voice,out audio))<0)return code;
    pcm=AudioType(Pcm,AudioRate*4,4);if((code=writer.SetInputMediaType(audio,pcm,null))<0)return code;
   }
   return writer.BeginWriting();
  }
  finally{Free(options);Free(target);Free(input);Free(settings);Free(voice);Free(pcm);}
 }
 // Frame times come from the frame number, so a long movie at 29.97 does not drift.
 long Clock(long frame)=>(long)decimal.Round(frame*10_000_000m*fps.Denominator/fps.Numerator,0,MidpointRounding.AwayFromZero);
 internal void Write(byte[] bgra)
 {
  Convert(bgra,width,height,full,planes);var start=Clock(frames);Send(writer,videoStream,planes,planes.Length,start,Clock(frames+1)-start);frames++;
  if(sound is not null)WriteSound(ReplayAudioSampleClock.ForVideoFrames(frames,fps.Numerator,fps.Denominator,AudioRate));
 }
 // Movie sound up to a sample position: the finished mix, silence after its end, and slowed down like tape for a slow-motion movie.
 void WriteSound(long until)
 {
  var step=sound!.SampleRate*AudioSpeed/AudioRate;
  while(samples<until)
  {
   var count=(int)Math.Min(4096,until-samples);if(block.Length<count*4)block=new byte[4096*4];
   for(var i=0;i<count;i++)
   {
    var s=MovieSound.Read(sound,(samples+i)*step);BinaryPrimitives.WriteInt16LittleEndian(block.AsSpan(i*4),Short(s.Left));BinaryPrimitives.WriteInt16LittleEndian(block.AsSpan(i*4+2),Short(s.Right));
   }
   var start=(long)decimal.Round(samples*10_000_000m/AudioRate);Send(writer,audioStream,block,count*4,start,(long)decimal.Round((samples+count)*10_000_000m/AudioRate)-start);samples+=count;
  }
 }
 static short Short(double v)=>(short)Math.Clamp(Math.Round(v*32767),-32768,32767);
 static void Send(IMFSinkWriter writer,int stream,byte[] data,int bytes,long start,long duration)
 {
  IMFSample? sample=null;IMFMediaBuffer? buffer=null;
  try
  {
   Ok(MFCreateMemoryBuffer(bytes,out buffer),"Windows ran out of memory for the movie");Ok(buffer.Lock(out var at,out _,out _),"The movie frame could not be handed over");try{Marshal.Copy(data,0,at,bytes);}finally{buffer.Unlock();}
   buffer.SetCurrentLength(bytes);Ok(MFCreateSample(out sample),"The movie frame could not be handed over");sample.AddBuffer(buffer);sample.SetSampleTime(start);sample.SetSampleDuration(duration);Ok(writer.WriteSample(stream,sample),"Windows stopped encoding the movie");
  }
  finally{Free(sample);Free(buffer);}
 }
 internal void Finish(){if(finished)return;Ok(writer.Finish(),"Windows could not finish the movie file");finished=true;}
 public void Dispose(){if(disposed)return;disposed=true;Free(writer);sound?.Dispose();_=MFShutdown();planes=[];}

 // Packed BGRA to NV12 with the Rec.709 matrix. Colour is averaged over two rows and weighted 1-2-1 across, which puts it on the left column.
 internal static void Convert(byte[] bgra,int width,int height,bool full,byte[] nv12)
 {
  double yScale=full?1:219/255d,cScale=full?1:224/255d;const int One=1<<16;int F(double v)=>(int)Math.Round(v*One);
  int yr=F(.2126*yScale),yb=F(.0722*yScale),yg=F(yScale)-yr-yb,yo=(full?0:16)*One+One/2;double cb=cScale/1.8556,cr=cScale/1.5748;
  int br=F(-.2126*cb),bb=F(.9278*cb),bg=-br-bb,rr=F(.7874*cr),rb=F(-.0722*cr),rg=-rr-rb;var stride=width*4;
  Parallel.For(0,height/2,row=>
  {
   var top=bgra.AsSpan(row*2*stride,stride);var low=bgra.AsSpan((row*2+1)*stride,stride);var y0=nv12.AsSpan(row*2*width,width);var y1=nv12.AsSpan((row*2+1)*width,width);var uv=nv12.AsSpan(width*height+row*width,width);
   for(int x=0,p=0;x<width;x++,p+=4){y0[x]=(byte)(yr*top[p+2]+yg*top[p+1]+yb*top[p]+yo>>16);y1[x]=(byte)(yr*low[p+2]+yg*low[p+1]+yb*low[p]+yo>>16);}
   for(var x=0;x<width;x+=2)
   {
    int here=x*4,left=Math.Max(0,x-1)*4,right=here+4;int At(ReadOnlySpan<byte> a,ReadOnlySpan<byte> c,int k)=>a[left+k]+c[left+k]+2*(a[here+k]+c[here+k])+a[right+k]+c[right+k];
    int b=At(top,low,0),g=At(top,low,1),r=At(top,low,2);uv[x]=(byte)Math.Clamp(((long)br*r+(long)bg*g+(long)bb*b+(128L*8*One)+4*One)>>19,0,255);uv[x+1]=(byte)Math.Clamp(((long)rr*r+(long)rg*g+(long)rb*b+(128L*8*One)+4*One)>>19,0,255);
   }
  });
 }
 // Puts finished clips of one size and format after each other without encoding them again. `output` must not exist.
 internal static void Join(IReadOnlyList<string> clips,string output,CancellationToken token)
 {
  Start();IMFSinkWriter? writer=null;long offset=0;int video=-1,audio=-1;var done=false;
  try
  {
   Ok(MFCreateSinkWriterFromURL(output,IntPtr.Zero,null,out writer),"Windows could not join the clips");
   foreach(var clip in clips)
   {
    IMFSourceReader? reader=null;
    try
    {
     Ok(MFCreateSourceReaderFromURL(clip,IntPtr.Zero,out reader),"Windows could not open "+Path.GetFileName(clip));_=reader.SetStreamSelection(AllStreams,false);
     int Track(uint kind,int known)
     {
      if(reader.SetStreamSelection(kind,true)<0||reader.GetNativeMediaType(kind,0,out var type)<0)return -1;
      try{if(known>=0||offset>0)return known;Ok(writer.AddStream(type,out var stream),"Windows could not join the clips");Ok(writer.SetInputMediaType(stream,type,null),"Windows could not join the clips");return stream;}finally{Free(type);}
     }
     var v=Track(FirstVideo,video);var a=Track(FirstAudio,audio);if(offset==0){video=v;audio=a;Ok(writer.BeginWriting(),"Windows could not join the clips");}if(v<0)throw new InvalidDataException(Path.GetFileName(clip)+" has no picture in it.");
     // Picture and sound are read turn by turn, by time, so the file stays readable while it plays.
     long pictureEnd=0,videoAt=0,audioAt=a<0?long.MaxValue:0;bool pictures=true,sounds=a>=0;
     while(pictures||sounds)
     {
      token.ThrowIfCancellationRequested();var picture=pictures&&(!sounds||videoAt<=audioAt);IMFSample? sample=null;
      try
      {
       Ok(reader.ReadSample(picture?FirstVideo:FirstAudio,0,out _,out var flags,out var time,out sample),"Windows could not read "+Path.GetFileName(clip));
       if(sample is not null)
       {
        if(sample.GetSampleDuration(out var length)<0)length=0;sample.SetSampleTime(offset+time);Ok(writer.WriteSample(picture?video:audio,sample),"Windows could not join the clips");if(picture){videoAt=time+length;pictureEnd=Math.Max(pictureEnd,videoAt);}else audioAt=time+length;
       }
       if((flags&EndOfStream)!=0){if(picture)pictures=false;else sounds=false;}
      }
      finally{Free(sample);}
     }
     offset+=pictureEnd;
    }
    finally{Free(reader);}
   }
   Ok(writer.Finish(),"Windows could not finish the joined movie");done=true;
  }
  finally{Free(writer);_=MFShutdown();if(!done&&File.Exists(output))File.Delete(output);}
 }
}
