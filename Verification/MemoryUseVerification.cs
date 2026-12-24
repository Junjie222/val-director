using System.Runtime.CompilerServices;
namespace ValorantMvm;
// CPU only, made-up data: what is no longer used goes back to Windows, and the app says plainly when there is too little memory.
static class MemoryUseVerification
{
 public static IReadOnlyList<string> Run()
 {
  var checks=new List<string>();void Require(bool ok,string name){if(!ok)throw new InvalidOperationException(name);checks.Add(name);}
  HandingBack(Require);Tracer(Require);return checks;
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
