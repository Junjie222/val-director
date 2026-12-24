using System.Runtime;
namespace ValorantMvm;
// Loading a map leaves about a gigabyte behind that nothing uses any more: the bytes of its file, decoded pictures and light maps that are on the
// graphics card by then. They are large blocks, which .NET neither moves nor hands back to Windows by itself. Handing them back stops the app
// for about a second, so it is only done where nobody waits for a picture: behind the loading screen and as a traced render starts.
static class MemoryRelease
{
 internal const ulong ShortBelow=4UL<<30;
 // Pictures hold native memory until their finalizers ran; only a worker thread waits for those.
 internal static void Collect(bool waitForFinalizers)
 {
  if(waitForFinalizers){GC.Collect(GC.MaxGeneration,GCCollectionMode.Forced,true);GC.WaitForPendingFinalizers();}
  GCSettings.LargeObjectHeapCompactionMode=GCLargeObjectHeapCompactionMode.CompactOnce;GC.Collect(GC.MaxGeneration,GCCollectionMode.Aggressive,true,true);
 }
 internal static Task AfterOpeningAsync()=>Task.Run(()=>Collect(true));
 // A traced render builds its own copy of the map; when little is free, what is no longer used goes first.
 internal static bool BeforeRender(bool traced,ulong? available)=>traced&&available is { } free&&free<ShortBelow;
}
