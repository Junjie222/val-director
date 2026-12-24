namespace ValorantMvm;
// What the app says when memory is too short to open a match or to trace a picture, instead of a type name or minutes of a frozen window.
static class LowMemory
{
 // Working memory of whole matches right after opening, measured: about 5 GB on a real map, 3.5 GB on the flat map; tracing adds about 2 GB.
 internal const ulong RealMapNeeds=5UL<<30,FlatMapNeeds=7UL<<29,TracingAdds=2UL<<30;
 static string? refused;
 // Windows can move the idle memory of other programs to disk, so half of the need still opens in fair time; below that it takes minutes.
 // Only the first try is stopped: who opens the same match again wants it anyway.
 internal static string? OpeningProblem(string replay,bool flatMap,ulong? available)
 {
  var needs=flatMap?FlatMapNeeds:RealMapNeeds;var again=string.Equals(refused,replay,StringComparison.OrdinalIgnoreCase);refused=null;
  if(again||available is not { } free||free>=needs/2)return null;
  refused=replay;return $"This match needs about {MemoryWatchdog.Gb(needs)} of memory and only {MemoryWatchdog.Gb(free)} is free. Close other programs, then open it again. A second try goes ahead anyway, but can be very slow.";
 }
 internal static void RequireRoom(ReplayPack pack,string replay)
 {
  if(!MemoryWatchdog.Enabled(NativePlacement.Offscreen,MemoryWatchdog.ReaderForChecks is not null))return;
  if(OpeningProblem(replay,ReplayPacks.MapFor(pack)?.Flat==true,MemoryWatchdog.Read()) is { } problem)throw new InvalidOperationException(problem);
 }
 // For the render card, when the tracer has yet to build its copy of the map.
 internal static string? TracingNote(bool traced,bool tracerHeld,ulong? available)=>
  !traced||tracerHeld||available is not { } free||free>=TracingAdds+(512UL<<20)?null:$"Path tracing takes about {MemoryWatchdog.Gb(TracingAdds)} more memory and only {MemoryWatchdog.Gb(free)} is free, so this render can be very slow. Closing other programs helps.";
 internal static bool Is(Exception error)=>OfComputer(error)||OfGraphicsCard(error);
 static IEnumerable<Exception> Chain(Exception error){for(Exception? e=error;e is not null;e=e.InnerException)yield return e;}
 static bool OfComputer(Exception error)=>Chain(error).Any(e=>e is OutOfMemoryException);
 // OpenGL reports it by name only.
 static bool OfGraphicsCard(Exception error)=>!OfComputer(error)&&Chain(error).Any(e=>e.Message.Contains("OutOfMemory",StringComparison.Ordinal));
 internal static string Plain(Exception error)=>OfComputer(error)?"there was not enough free memory. Close other programs and try again.":OfGraphicsCard(error)?"the graphics card ran out of memory. Close other programs or choose a smaller size, and try again.":error.Message;
}
