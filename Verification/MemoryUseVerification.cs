using System.Runtime.CompilerServices;
namespace ValorantMvm;
// CPU only, made-up data: what is no longer used goes back to Windows, and the app says plainly when there is too little memory.
static class MemoryUseVerification
{
 public static IReadOnlyList<string> Run()
 {
  var checks=new List<string>();void Require(bool ok,string name){if(!ok)throw new InvalidOperationException(name);checks.Add(name);}
  HandingBack(Require);return checks;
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
