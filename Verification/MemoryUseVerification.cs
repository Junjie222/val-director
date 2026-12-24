using System.Runtime.CompilerServices;
namespace ValorantMvm;
// CPU only, made-up data: what is no longer used goes back to Windows, and the app says plainly when there is too little memory.
static class MemoryUseVerification
{
 public static IReadOnlyList<string> Run()
 {
  var checks=new List<string>();void Require(bool ok,string name){if(!ok)throw new InvalidOperationException(name);checks.Add(name);}
  HandingBack(Require);Tracer(Require);TooLittle(Require);return checks;
 }
 static void TooLittle(Action<bool,string> require)
 {
  const ulong gb=1UL<<30;const string one="C:/made-up/one.vrf",two="C:/made-up/two.vrf";
  require(LowMemory.OpeningProblem(one,false,8*gb) is null&&LowMemory.OpeningProblem(one,false,LowMemory.RealMapNeeds/2) is null&&LowMemory.OpeningProblem(one,false,null) is null,"With half of what a match needs, or without a reading, it opens");
  var said=LowMemory.OpeningProblem(one,false,2*gb);
  require(said=="This match needs about 5.0 GB of memory and only 2.0 GB is free. Close other programs, then open it again. A second try goes ahead anyway, but can be very slow.","Below that it says what is needed and what is free: "+said);
  require(LowMemory.OpeningProblem(one,false,2*gb) is null&&LowMemory.OpeningProblem(one,false,2*gb) is not null,"The second try of the same match goes ahead, once");
  require(LowMemory.OpeningProblem(two,false,2*gb) is not null&&LowMemory.OpeningProblem(two,false,8*gb) is null,"Another match is stopped on its own first try");
  require(LowMemory.OpeningProblem(one,true,2*gb) is null&&LowMemory.OpeningProblem(one,true,gb)!.Contains("3.5 GB",StringComparison.Ordinal)&&LowMemory.OpeningProblem(one,true,gb) is null,"On the flat map a match needs less");
  require(LowMemory.TracingNote(true,false,2*gb)!.Contains("2.0 GB more",StringComparison.Ordinal)&&LowMemory.TracingNote(true,true,2*gb) is null&&LowMemory.TracingNote(false,false,2*gb) is null&&LowMemory.TracingNote(true,false,4*gb) is null&&LowMemory.TracingNote(true,false,null) is null,"A traced render says so when its copy of the map has no room");
  require(LowMemory.Plain(new InvalidOperationException("outer",new OutOfMemoryException())).StartsWith("there was not enough free memory",StringComparison.Ordinal),"Too little memory is named in plain words wherever it was noticed");
  require(LowMemory.Plain(new InvalidDataException("made up"))=="made up"&&!LowMemory.Is(new InvalidDataException("made up")),"Any other failure keeps its own words");
 }
 // Making the tracer's copy of the map is a counter here.
 static void Tracer(Action<bool,string> require)
 {
  const ulong gb=1UL<<30;var made=0;var start=new TraceInitialization();start.Reset();start.Run(()=>made++);start.Run(()=>made++);
  require(made==1&&start.IsReady,"The tracer's copy of the map is made once and kept from picture to picture");
  start.Reset();require(!start.IsReady,"Given back, it is no longer there");start.Run(()=>made++);start.Run(()=>made++);
  require(made==2&&start.IsReady,"The next traced picture makes it again, once");
  var broken=new TraceInitialization();var tries=0;string Fails(){try{broken.Run(()=>{tries++;throw new InvalidOperationException("made up");});return "";}catch(InvalidOperationException error){return error.Message;}}
  var first=Fails();broken.Reset();require(first.Contains("made up",StringComparison.Ordinal)&&Fails()==first&&tries==1&&!broken.IsReady,"A start that failed stays failed and says the same again");
  var tight=new TraceInitialization();tries=0;string Short(){try{tight.Run(()=>{if(++tries<2)throw new InvalidOperationException("Path tracer upload failed: OutOfMemory");});return "";}catch(InvalidOperationException error){return LowMemory.Plain(error);}}
  require(Short().StartsWith("the graphics card ran out of memory",StringComparison.Ordinal)&&!tight.IsReady&&Short()==""&&tight.IsReady,"A start that found too little memory may try again");
  static TimeSpan S(double seconds)=>TimeSpan.FromSeconds(seconds);
  require(!TraceInitialization.GiveBack(S(59),gb)&&TraceInitialization.GiveBack(S(60),gb),"With little free memory it is given back after a minute without a traced picture");
  require(!TraceInitialization.GiveBack(S(599),8*gb)&&!TraceInitialization.GiveBack(S(599),null)&&TraceInitialization.GiveBack(S(600),8*gb)&&TraceInitialization.GiveBack(S(600),null),"With enough memory, or without a reading, after ten");
 }
 [MethodImpl(MethodImplOptions.NoInlining)] static WeakReference Leave(){var large=new byte[96<<20];for(var i=0;i<large.Length;i+=4096)large[i]=1;return new(large);}
 static void HandingBack(Action<bool,string> require)
 {
  const ulong gb=1UL<<30;var kept=new byte[2<<20];new Random(3).NextBytes(kept);var copy=(byte[])kept.Clone();var gone=Leave();
  Task.Run(()=>MemoryRelease.Collect(true)).GetAwaiter().GetResult();
  require(!gone.IsAlive,"A large block that nothing uses is gone afterwards");
  require(kept.AsSpan().SequenceEqual(copy),"A block still in use keeps its content when it is moved");
  require(MemoryRelease.BeforeRender(true,3*gb)&&!MemoryRelease.BeforeRender(true,6*gb)&&!MemoryRelease.BeforeRender(false,gb)&&!MemoryRelease.BeforeRender(true,null),"Only a traced render with little free memory hands it back before it starts");
 }
}
