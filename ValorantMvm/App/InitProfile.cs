namespace ValorantMvm;

// Diagnostic: MVM_PROFILE_INIT=<file> appends "step seconds-since-process-start" lines.
// Marked is raised on every Mark (with or without the file) so the loader can show real startup progress.
// A throwing subscriber never breaks the step that marked. Seconds is anchored to the process start once, then advanced by a
// monotonic Stopwatch, so wall-clock changes (NTP, DST) never make the loader's times jump.
static class InitProfile
{
 static readonly string? file=Environment.GetEnvironmentVariable("MVM_PROFILE_INIT");
 static readonly long anchor=System.Diagnostics.Stopwatch.GetTimestamp();
 static readonly double origin=Math.Max(0,(DateTime.Now-System.Diagnostics.Process.GetCurrentProcess().StartTime).TotalSeconds);
 public static event Action<string,double>? Marked;
 public static double Seconds=>origin+System.Diagnostics.Stopwatch.GetElapsedTime(anchor).TotalSeconds;
 public static void Mark(string step)
 {
  var t=Seconds;
  if(!string.IsNullOrEmpty(file))lock(typeof(InitProfile))File.AppendAllText(file,$"{step} {t:F2}{Environment.NewLine}");
  if(Marked is not { } handlers)return;
  foreach(var handler in handlers.GetInvocationList().Cast<Action<string,double>>())try{handler(step,t);}catch(Exception){}
 }
}
